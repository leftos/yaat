"""Export the parsed textual ODPs into the ARTCC sidecars: one `Odps/{FAA ident}.json` per airport
(`{FAA ident}_.json` when the ident is a reserved Windows device name).

    uv run tools/odp/build_textual_odps.py export --legs <parse out>/<cycle> --artcc ZOA [--artcc ...] \
        [--cache-dir .tmp/odp] --out src/Yaat.Sim/Data/ARTCCs

The export reads every `{VOL}.legs.json` the parse command wrote for a cycle, keeps the airports the named
ARTCCs are responsible for (NASR), maps each clause to the Odps schema (camelCase, notes moved onto the fields
the sim flies), resolves "Use NAME DEPARTURE" referrals to SID ids and looks up the airway minimums for every
fix whose altitude is symbolic (MEA, MCA, MOCA). Output is LF, 2-space indent, fixed key order.
"""

from __future__ import annotations

import hashlib
import itertools
import json
import math
import re
import sys
from collections.abc import Iterable, Sequence
from dataclasses import dataclass, replace
from pathlib import Path
from typing import Any

import build_textual_odps as grammar  # the parser's own patterns, so the export reads the text as the parser does
import nasr

SCHEMA = 1
GROUP_KINDS = {
    "branch": "branch",
    "on_course_when": "onCourseWhen",
    "applies_to_courses": "appliesToCourses",
    "legs_for_other_courses": "legsForOtherCourses",
}
CONSUMED = frozenset(
    {
        "turn_on_course",
        "on_course_direction",
        "or_next_clause",
        "alternative",
        "alternative_fixes",
        "cross",
        "route_altitude",
        "assigned_heading",
        "heading_range",
        "heading_range_alternatives",
        "not_authorised",
        "intercept_after",
        "runway_heading",
        *GROUP_KINDS,
    }
)
NEEDED_VALUES = {"MEA": "mea", "MOCA": "moca"}  # an absent MCA means none is published, so it is never missing
COURSE_LEG_TYPES = frozenset({"CA", "CD", "CF", "CI", "CR", "FM"})
FULL_CIRCLE = 360
HALF_CIRCLE = 180
EARTH_RADIUS_NM = 3440.065
NAVAID_AT_FIX_NM = 0.01  # a fix this close to the navaid is the navaid: flown inbound
OFF_RADIAL_DEGREES = 5  # a fix further than this off its radial is reported off-radial
HEADING_LEG_TYPES = frozenset({"VA", "VD", "VI", "VM"})
FIXLESS_RADIAL_TYPES = frozenset({"CA", "CI"})
TURN_MIN_DEGREES = 15  # rule A: a coded course within this of the heading flown into the leg is a small intercept, never the wrong way
TURN_MAX_DEGREES = 165  # rule A: a larger one is a deliberate reversal (ALW 2)
INTERCEPT_MAX_DEGREES = 90  # rule B: an intercept wider than this reaches only the reciprocal
EXPLICIT_DIRECTION = re.compile(r"\b(?:inbound|outbound|north|south|east|west)", re.IGNORECASE)  # anywhere in the leg's text
DIRECTION_CUE = re.compile(  # what the parser reads after a radial: "R-061 inbound", "R- 350 (V-23) southbound", "radial 231 northeast bound"
    rf"(?<![\w]){grammar._radial('r')}(?:\s*\({grammar.AIRWAY}\))?\s+(?:inbound|outbound|{grammar.DIRECTION_WORD}(?:\s?bound)?)(?![\w])",
    re.IGNORECASE,
)
_TURN = r"(?P<turn>clockwise|CW|counterclockwise|CCW)"
SECTOR_PATTERNS = (
    re.compile(rf"R-?(?P<from>\d{{3}})°?\s+{_TURN}\s+R-?(?P<to>\d{{3}})", re.IGNORECASE),
    re.compile(rf"heading\s+(?P<from>\d{{3}})°?\s+{_TURN}\s+(?P<to>\d{{3}})°?", re.IGNORECASE),
    re.compile(rf"radials\s+(?P<from>\d{{3}})°?\s+{_TURN}\s+(?P<to>\d{{3}})°?", re.IGNORECASE),
)


class NoPositionError(LookupError):
    """NASR has no position for an ident a course check needs."""

    def __init__(self, ident: str) -> None:
        """Name the ident without a position.

        Args:
            ident: The airport, navaid or fix ident.
        """
        super().__init__(ident)
        self.ident = ident


@dataclass(frozen=True)
class CourseCheck:
    """One CF leg along a navaid's radial to a fix, with the course the parser gave and the one the export wrote."""

    airport: str
    runway: str
    fix: str
    navaid: str
    radial: int
    old: int
    new: int
    missing: str | None = None
    vcoa: bool = False
    off_radial: int | None = None
    rule: str | None = None
    leg_type: str = "CF"

    @classmethod
    def clause(cls, airport: str, runway: str, *, vcoa: bool = False) -> CourseCheck:
        """The airport, runway and VCOA mark a clause's checks share, its leg fields blank, for radial_flips.

        Args:
            airport: The departure airport's FAA ident.
            runway: The clause's runway.
            vcoa: True for the clause's visual climb over airport.

        Returns:
            The template check.
        """
        return cls(airport, runway, "", "", 0, 0, 0, vcoa=vcoa)


def _bearing(start: nasr.Position, end: nasr.Position) -> float:
    lat1, lat2 = math.radians(start[0]), math.radians(end[0])
    dlon = math.radians(end[1] - start[1])
    east = math.sin(dlon) * math.cos(lat2)
    north = math.cos(lat1) * math.sin(lat2) - math.sin(lat1) * math.cos(lat2) * math.cos(dlon)
    return math.degrees(math.atan2(east, north)) % FULL_CIRCLE


def _distance(start: nasr.Position, end: nasr.Position) -> float:
    lat1, lat2 = math.radians(start[0]), math.radians(end[0])
    half = math.sin((lat2 - lat1) / 2) ** 2 + math.cos(lat1) * math.cos(lat2) * math.sin(math.radians(end[1] - start[1]) / 2) ** 2
    return 2 * EARTH_RADIUS_NM * math.asin(math.sqrt(half))


def _position(found: nasr.Position | None, ident: str) -> nasr.Position:
    if found is None:
        raise NoPositionError(ident)
    return found


def intercept_course(leg: dict[str, Any], previous: str | None, airport: str, lookup: nasr.Nasr) -> int:
    """The course of a CF leg along a navaid's radial to a fix, from the side of the fix the aircraft comes from.

    A leg to the navaid itself (by ident, or a fix within 0.01 NM of it) flies the radial inbound (radial + 180)
    without looking up the previous fix. Otherwise the previous position P is projected on the line from the
    navaid through the fix; when P lies beyond the fix the aircraft flies the radial inbound, otherwise outbound
    (the radial).

    Args:
        leg: The leg record, with `navaid`, `radial` and `fix.ident`.
        previous: The fix of the clause's nearest earlier leg with one; None for the departure airport.
        airport: The departure airport's FAA ident; its position also picks among same-ident navaids and fixes.
        lookup: The NASR tables.

    Returns:
        The course in degrees, 0 to 359.

    Raises:
        NoPositionError: NASR has no position for the airport, the navaid, the fix or the previous fix.
    """
    radial = leg["radial"]
    inbound = (radial + HALF_CIRCLE) % FULL_CIRCLE
    if leg["fix"]["ident"] == leg["navaid"]:
        return inbound
    airport_at = _position(lookup.airport_position(airport), airport)
    navaid_at = _position(lookup.navaid_position(leg["navaid"], airport_at), leg["navaid"])
    fix_at = _position(lookup.fix_position(leg["fix"]["ident"], airport_at), leg["fix"]["ident"])
    if _distance(navaid_at, fix_at) < NAVAID_AT_FIX_NM:
        return inbound  # before the previous fix is looked up: a leg to the navaid needs no P
    previous_at = airport_at if previous is None else _position(lookup.fix_position(previous, airport_at), previous)
    axis = _bearing(navaid_at, fix_at)

    def along(at: nasr.Position) -> float:
        return _distance(navaid_at, at) * math.cos(math.radians(_bearing(navaid_at, at) - axis))

    return inbound if along(previous_at) > along(fix_at) else radial


def radial_offset(leg: dict[str, Any], airport: str, lookup: nasr.Nasr) -> float | None:
    """How many degrees the navaid-to-fix bearing differs from the radial's true bearing; None when not measurable.

    The radial's true bearing is the magnetic radial plus the navaid's NASR MAG_VARN (east positive). A leg to the
    navaid itself, a fix within 0.01 NM of it, or a navaid with no published variation has no measurable offset.

    Args:
        leg: The leg record, with `navaid`, `radial` and `fix.ident`.
        airport: The departure airport's FAA ident; its position also picks among same-ident navaids and fixes.
        lookup: The NASR tables.

    Returns:
        The unsigned difference in degrees, or None when there is nothing to compare.

    Raises:
        NoPositionError: NASR has no position for the airport, the navaid or the fix.
    """
    if leg["fix"]["ident"] == leg["navaid"]:
        return None
    airport_at = _position(lookup.airport_position(airport), airport)
    navaid_at = _position(lookup.navaid_position(leg["navaid"], airport_at), leg["navaid"])
    fix_at = _position(lookup.fix_position(leg["fix"]["ident"], airport_at), leg["fix"]["ident"])
    variation = lookup.navaid_variation(leg["navaid"], airport_at)
    if (variation is None) or (_distance(navaid_at, fix_at) < NAVAID_AT_FIX_NM):
        return None
    expected = (leg["radial"] + variation) % FULL_CIRCLE
    difference = abs(_bearing(navaid_at, fix_at) - expected) % FULL_CIRCLE
    return min(difference, FULL_CIRCLE - difference)


def _is_intercept(leg: dict[str, Any]) -> bool:
    return (leg["type"] == "CF") and bool(leg["navaid"]) and (leg["radial"] is not None) and bool((leg["fix"] or {}).get("ident"))


def has_direction_cue(leg: dict[str, Any]) -> bool:
    """True when the leg's source text gives its direction after the radial: inbound, outbound or a compass word."""
    return DIRECTION_CUE.search(leg.get("source") or "") is not None


def _off_radial_check(leg: dict[str, Any], check: CourseCheck, lookup: nasr.Nasr) -> CourseCheck | None:
    """The off-radial check of a direction-cued leg, when its fix lies over OFF_RADIAL_DEGREES off its radial."""
    try:
        offset = radial_offset(leg, check.airport, lookup)
    except NoPositionError:
        return None
    if (offset is None) or (offset <= OFF_RADIAL_DEGREES):
        return None
    return replace(check, off_radial=round(offset))


def _checked_leg(leg: dict[str, Any], previous: str | None, check: CourseCheck, lookup: nasr.Nasr) -> CourseCheck:
    """The check of a leg without a direction cue: its off-radial offset, or the intercept course it sets, or the missing ident."""
    try:
        offset = radial_offset(leg, check.airport, lookup)
        if (offset is not None) and (offset > OFF_RADIAL_DEGREES):
            return replace(check, off_radial=round(offset))
        leg["course"] = intercept_course(leg, previous, check.airport, lookup)
        return replace(check, new=leg["course"])
    except NoPositionError as error:
        return replace(check, missing=error.ident)


def _signed_turn(course: float, heading: float) -> float:
    """The turn from heading to course in degrees, -180 to +180, positive right."""
    return (course - heading + HALF_CIRCLE + FULL_CIRCLE) % FULL_CIRCLE - HALF_CIRCLE


def _is_fixless_radial(leg: dict[str, Any]) -> bool:
    """A CA/CI leg on a navaid's radial, coded outbound, whose text gives no direction."""
    return (
        (leg["type"] in FIXLESS_RADIAL_TYPES)
        and bool(leg["navaid"])
        and (leg["radial"] is not None)
        and (leg["fix"] is None)
        and (leg["course"] == leg["radial"])
        and EXPLICIT_DIRECTION.search(leg.get("source") or "") is None
    )


def _branch_layout(groups: Sequence[dict[str, Any]], count: int) -> tuple[frozenset[int], frozenset[int]]:
    """The first leg of each group, and the legs of each branch named by a direction ("Northbound departures"), whose
    radials fly the way the branch names whatever the angle."""
    directed: set[int] = set()
    for index, group in enumerate(groups):
        if group["kind"] == "branch" and EXPLICIT_DIRECTION.search(group["when"] or ""):
            # it ends where the next group starts, even at its own first leg: an empty branch ("Northbound departures
            # proceed on course. All others ...") claims none of the next group's legs
            end = min((later["leg"] for later in groups[index + 1 :] if later["leg"] >= group["leg"]), default=count)
            directed.update(range(group["leg"], end))
    return frozenset(group["leg"] for group in groups), frozenset(directed)


def _heading_into(legs: list[dict[str, Any]], index: int, before: int, runway_heading: float | None, *, vcoa: bool) -> float | None:
    """The heading flown into legs[index] from legs[before]: its heading or course, else the runway's when before is -1.

    None inside a VCOA's first leg (it climbs over the airport), after a leg to the radial's own navaid (the station is
    passed), and after any other leg.
    """
    if before < 0:
        return None if vcoa else runway_heading
    previous = legs[before]
    if (previous["fix"] or {}).get("ident") == legs[index]["navaid"]:
        return None
    if previous["type"] in HEADING_LEG_TYPES:
        return runway_heading if previous["heading"] is None else previous["heading"]
    return previous["course"] if previous["type"] in COURSE_LEG_TYPES else None


def _flip_rule(leg: dict[str, Any], heading: float | None, *, vcoa: bool) -> str | None:
    """Rule A (the published turn reaches only the reciprocal) or B (the intercept is wider than 90 deg); None to keep the leg."""
    if heading is None:
        return None
    turn = _signed_turn(leg["course"], heading)
    if leg["turn"] == "R":
        return "A" if -TURN_MAX_DEGREES < turn < -TURN_MIN_DEGREES else None
    if leg["turn"] == "L":
        return "A" if TURN_MIN_DEGREES < turn < TURN_MAX_DEGREES else None
    if leg["turn"] or vcoa:  # a VCOA leg climbs over the airport: its angle to the runway says nothing (VEL 35)
        return None
    return "B" if abs(turn) > INTERCEPT_MAX_DEGREES else None


def radial_flips(legs: list[dict[str, Any]], check: CourseCheck, lookup: nasr.Nasr, *, groups: Sequence[dict[str, Any]] = ()) -> list[CourseCheck]:
    """Flip each fix-less radial leg coded outbound whose turn or intercept angle reaches only the reciprocal (radial + 180).

    d is the signed turn from the heading flown into the leg (see _heading_into; the runway's is its NASR magnetic
    heading) to the coded course. Rule A: a published right turn with d between -165 and -15, or a left turn with d
    between +15 and +165. Rule B, with no turn word and outside a VCOA: |d| over 90. A leg whose text gives a direction,
    or that flies in a branch named by a direction, is kept. A later branch's first leg is flown into from the leg before the
    branches, not from the branch before it.

    Args:
        legs: The leg records, changed in place; CF courses already checked.
        check: The clause's airport, runway and VCOA mark; the other fields are replaced per flip.
        lookup: The NASR tables, for the runway heading.
        groups: The procedure's group records (`kind`, `when`, `leg`), for the branches.

    Returns:
        One check per flipped leg, its rule set.
    """
    runway_heading = lookup.runway_heading(check.airport, check.runway)
    starts, directed = _branch_layout(groups, len(legs))
    flips = []
    for index, leg in enumerate(legs):
        if not _is_fixless_radial(leg) or (index in directed):
            continue
        before = (min(starts) if index in starts else index) - 1  # the legs before the groups lead into each of them
        rule = _flip_rule(leg, _heading_into(legs, index, before, runway_heading, vcoa=check.vcoa), vcoa=check.vcoa)
        if rule is not None:
            old, leg["course"] = leg["course"], (leg["course"] + HALF_CIRCLE) % FULL_CIRCLE
            flips.append(replace(check, navaid=leg["navaid"], radial=leg["radial"], old=old, new=leg["course"], rule=rule, leg_type=leg["type"]))
    return flips


def check_courses(legs: list[dict[str, Any]], airport: str, runway: str, lookup: nasr.Nasr, *, vcoa: bool = False) -> list[CourseCheck]:
    """Set the course of each CF leg along a radial to a fix from NASR positions (see intercept_course).

    A leg whose text gives its direction keeps the parser's course and is not course-checked, but its fix is still
    checked against its radial and reported when it lies more than OFF_RADIAL_DEGREES off. A leg whose fix lies more
    than OFF_RADIAL_DEGREES off its radial keeps the parser's course and its check records the offset. A leg whose
    positions NASR lacks keeps the parser's course and its check names the missing ident.

    Args:
        legs: The clause's (or its VCOA's) leg records, changed in place; P starts at the airport for each list.
        airport: The departure airport's FAA ident.
        runway: The clause's runway, for the report.
        lookup: The NASR tables.
        vcoa: True for the legs of the clause's visual climb over airport, marked so in the report.

    Returns:
        One check per leg without a direction cue, and one per direction-cued leg whose fix lies off its radial, in leg order.
    """
    checks = []
    previous = None
    for leg in legs:
        if _is_intercept(leg):
            check = CourseCheck(airport, runway, leg["fix"]["ident"], leg["navaid"], leg["radial"], leg["course"], leg["course"], vcoa=vcoa)
            if has_direction_cue(leg):
                cued = _off_radial_check(leg, check, lookup)
                if cued is not None:
                    checks.append(cued)
            else:
                checks.append(_checked_leg(leg, previous, check, lookup))
        if (leg["fix"] or {}).get("ident"):
            previous = leg["fix"]["ident"]
    return checks


def course_lines(checks: Sequence[CourseCheck]) -> list[str]:
    """The stderr report: each leg left unchecked, the count line, then each reversed course, each off-radial leg and each flip."""
    flips = [check for check in checks if check.rule is not None]
    checks = [check for check in checks if check.rule is None]
    missing = [check for check in checks if check.missing is not None]
    off_radial = [check for check in checks if (check.missing is None) and (check.off_radial is not None)]
    reversed_ = [check for check in checks if (check.missing is None) and (check.off_radial is None) and (check.new != check.old)]
    return [
        *(f"odp-export: no position for {c.missing} ({c.airport} Rwy {c.runway}{_vcoa_mark(c)}); course left at {c.old}" for c in missing),
        (
            f"odp-export: {len(checks) - len(missing) - len(off_radial)} intercept legs checked, {len(reversed_)} course reversed, "
            f"{len(off_radial)} off-radial{f', {len(flips)} fix-less radial legs flipped' if flips else ''}"
        ),
        *(f"  {c.airport} Rwy {c.runway}{_vcoa_mark(c)} CF {c.fix} {c.navaid} R-{c.radial:03d}: {c.old:03d} -> {c.new:03d}" for c in reversed_),
        *(
            f"odp-export: {c.airport} Rwy {c.runway}{_vcoa_mark(c)} CF {c.fix} lies {c.off_radial} deg off {c.navaid} R-{c.radial:03d}"
            for c in off_radial
        ),
        *(
            f"odp-export: {c.airport} Rwy {c.runway}{_vcoa_mark(c)} {c.leg_type} {c.navaid} R-{c.radial:03d}: "
            f"{c.old:03d} -> {c.new:03d} (rule {c.rule})"
            for c in flips
        ),
    ]


def _vcoa_mark(check: CourseCheck) -> str:
    return " VCOA" if check.vcoa else ""


def _kind(note: dict[str, Any]) -> str:
    return next(iter(note))


def _values(notes: Sequence[dict[str, Any]], kind: str) -> list[Any]:
    return [note[kind] for note in notes if _kind(note) == kind]


def _first(notes: Sequence[dict[str, Any]], kind: str) -> Any:
    values = _values(notes, kind)
    return values[0] if values else None


def altitude_record(altitude: dict[str, Any] | None) -> dict[str, Any] | None:
    """An `{at_or_above, at_or_below}` altitude as `{atOrAbove, atOrBelow}`; feet stay ints, symbols stay strings."""
    if altitude is None:
        return None
    return {"atOrAbove": altitude.get("at_or_above"), "atOrBelow": altitude.get("at_or_below")}


def _fix(fix: dict[str, Any] | None) -> dict[str, Any] | None:
    if fix is None:
        return None
    return {"ident": fix.get("ident"), "navaid": fix.get("navaid"), "radial": fix.get("radial"), "dme": fix.get("dme")}


def _hold(hold: dict[str, Any] | None) -> dict[str, Any] | None:
    if hold is None:
        return None
    return {"inboundCourse": hold.get("inbound_course"), "turn": hold.get("turn"), "side": hold.get("side")}


def leg_record(leg: dict[str, Any]) -> dict[str, Any]:
    """One parsed leg in the Odps leg schema; `interceptAfter` and `interceptAirway` start unset."""
    return {
        "type": leg["type"],
        "turn": leg["turn"],
        "heading": leg["heading"],
        "course": leg["course"],
        "fix": _fix(leg["fix"]),
        "navaid": leg["navaid"],
        "radial": leg["radial"],
        "dme": leg["dme"],
        "altitude": altitude_record(leg["altitude"]),
        "hold": _hold(leg["hold"]),
        "speedMaxKias": leg["speed_max_kias"],
        "source": leg["source"],
        "interceptAfter": False,
        "interceptAirway": None,
    }


def heading_range_record(heading_range: dict[str, Any] | None) -> dict[str, Any] | None:
    """A parsed heading range in the Odps shape."""
    if heading_range is None:
        return None
    return {
        "from": heading_range["from"],
        "to": heading_range["to"],
        "clockwise": heading_range["clockwise"],
        "turn": heading_range.get("turn"),
        "altitude": altitude_record(heading_range.get("altitude")),
        "leg": heading_range.get("leg"),
        "speedMaxKias": heading_range.get("speed_max_kias"),
    }


def _cross(cross: dict[str, Any] | None) -> dict[str, Any] | None:
    return None if cross is None else {"fix": cross["fix"], "atOrAbove": cross["at_or_above"]}


def when_sectors(when: str | None) -> list[dict[str, Any]]:
    """Every radial or heading sector a group's `when` names ("R-091 CW R-140 and R-231 CW R-280"), in text order."""
    if when is None:
        return []
    matches = sorted((match for pattern in SECTOR_PATTERNS for match in pattern.finditer(when)), key=lambda found: found.start())
    return [{"from": int(m["from"]), "to": int(m["to"]), "clockwise": m["turn"].lower() in {"clockwise", "cw"}} for m in matches]


def group_record(kind: str, value: dict[str, Any]) -> dict[str, Any]:
    """A branch, on-course condition, course sector or other-courses note as an Odps group.

    The sector is the note's own `from`/`to` when it carries one, else the one its `when` names; a `when` naming two or
    more sectors writes them all as `sectors`, in text order, and no `sector`.
    """
    when = value.get("when", value.get("text"))
    sectors = [{"from": value["from"], "to": value["to"], "clockwise": value["clockwise"]}] if "from" in value else when_sectors(when)
    record = {
        "kind": GROUP_KINDS[kind],
        "when": when,
        "leg": value["leg"],
        "onCourse": True if kind == "on_course_when" else bool(value.get("on_course")),
        "turnOnCourse": value.get("turn_on_course"),
        "cross": _cross(value.get("cross")),
    }
    if len(sectors) > 1:
        record["sectors"] = sectors
    else:
        record["sector"] = sectors[0] if sectors else None
    return record


def _place_intercepts(legs: list[dict[str, Any]], notes: Sequence[dict[str, Any]]) -> set[int]:
    """Move `intercept_after` and `intercept_airway` onto their legs; return the indices of the airway notes placed."""
    for value in _values(notes, "intercept_after"):
        if 0 <= value["leg"] < len(legs):
            legs[value["leg"]]["interceptAfter"] = True
    placed = set()
    open_legs = (leg for leg in legs if leg["type"] in COURSE_LEG_TYPES and leg["course"] is None)
    for index, note in enumerate(notes):
        if _kind(note) == "intercept_airway":
            leg = next(open_legs, None)
            if leg is not None:
                leg["interceptAirway"] = note["intercept_airway"]
                placed.add(index)
    return placed


def _kept_notes(notes: Sequence[dict[str, Any]], placed: set[int]) -> list[dict[str, Any]]:
    authorised = not _values(notes, "not_authorised")
    return [
        note for index, note in enumerate(notes) if _kind(note) not in CONSUMED and index not in placed and (authorised or _kind(note) != "reason")
    ]


def vcoa_record(vcoa: dict[str, Any] | None) -> dict[str, Any] | None:
    """The clause's visual climb over airport, notes kept verbatim."""
    if vcoa is None:
        return None
    minimums = vcoa["minimums"]
    return {
        "airport": vcoa["airport"],
        "atOrAbove": vcoa["at_or_above"],
        "crossDirection": vcoa["cross_direction"],
        "minimums": None if minimums is None else {"ceilingFt": minimums["ceiling_ft"], "visibilitySm": minimums["visibility_sm"]},
        "text": vcoa["text"],
        "legs": [leg_record(leg) for leg in vcoa["legs"]],
        "onCourse": vcoa["on_course"],
        "notes": vcoa["notes"],
        "unparsed": vcoa["unparsed"],
    }


OVER_RE = re.compile(
    r"^(?P<ident>[A-Z0-9]{2,5})(?:\s+(?:VORTAC|VOR\s*/\s*DME|VOR|TACAN|NDB|LOM|INT))?"
    r"(?:\s*\((?P<nav>[A-Z0-9]{2,4})\s+(?P<radial>\d{3})\s*/\s*(?P<dme>\d+(?:\.\d+)?)\s*DME\))?$"
)  # what `vcoa.airport` names when the VCOA crosses a navaid or fix: "MARRG", "BLD VORTAC", "WAVOR (LHS 023/29 DME)"
REMAIN_WITHIN_RE = re.compile(r"remain\s+within\s+(?P<nm>\d+(?:\.\d+)?)\s*NM", re.IGNORECASE)


def _number(text: str) -> int | float:
    value = float(text)
    return int(value) if value.is_integer() else value


def vcoa_over(vcoa: dict[str, Any], airport: str | None, lookup: nasr.Nasr | None) -> dict[str, Any] | None:
    """The navaid or fix a VCOA climbs to cross, when `vcoa.airport` names one and NASR knows its ident near the airport.

    Args:
        vcoa: The VCOA record, its legs' courses checked.
        airport: The departure airport's FAA ident; its position picks among same-ident navaids and fixes.
        lookup: The NASR tables; without them there is nothing to look up.

    Returns:
        `{ident, navaid, radial, dme, course}`: the radial and DME of a fix the text defines from a navaid, and the course of
        the VCOA's first leg (None when it has no legs); None when the text names an airport or NASR does not know the ident.
    """
    found = OVER_RE.match((vcoa["airport"] or "").strip())
    if (found is None) or (lookup is None) or (airport is None):
        return None
    airport_at = lookup.airport_position(airport)
    ident = found["ident"]
    if (airport_at is None) or ((lookup.navaid_position(ident, airport_at) or lookup.fix_position(ident, airport_at)) is None):
        return None
    legs = vcoa["legs"]
    return {
        "ident": ident,
        "navaid": found["nav"],
        "radial": None if found["radial"] is None else int(found["radial"]),
        "dme": None if found["dme"] is None else _number(found["dme"]),
        "course": legs[0]["course"] if legs else None,
    }


def remain_within_nm(notes: Sequence[dict[str, Any]]) -> float | None:
    """The distance in NM the VCOA's `vcoa_remain_within` note publishes ("Remain within 4 NM of ..."); None without one."""
    note = _first(notes, "vcoa_remain_within")
    found = REMAIN_WITHIN_RE.search(note) if isinstance(note, str) else None
    return None if found is None else float(found["nm"])


def vcoa_crossing_fields(vcoa: dict[str, Any], airport: str | None, lookup: nasr.Nasr | None) -> dict[str, Any]:
    """The VCOA's `over` (`vcoa_over`) and `remainWithinNm` (`remain_within_nm`), each only when the data has it."""
    fields: dict[str, Any] = {}
    over = vcoa_over(vcoa, airport, lookup)
    if over is not None:
        fields["over"] = over
    within = remain_within_nm(vcoa["notes"])
    if within is not None:
        fields["remainWithinNm"] = within
    return fields


def _not_authorised(notes: Sequence[dict[str, Any]]) -> dict[str, Any] | None:
    if not any(_values(notes, "not_authorised")):
        return None
    return {"reason": _first(notes, "reason")}


def _assigned_heading(value: dict[str, Any] | None) -> dict[str, Any] | None:
    if value is None:
        return None
    return {"turn": value.get("turn"), "withinDme": value.get("within_dme"), "navaid": value.get("navaid")}


def symbolic_fixes(procedure: dict[str, Any]) -> list[tuple[str | None, str]]:
    """Each (fix, symbol) pair a leg, crossing or group crossing gives a symbolic altitude, first appearance first.

    A leg with no fix names its navaid (a CA on a radial); with neither the fix is None.
    """
    pairs: list[tuple[str | None, Any]] = []
    for leg in procedure["legs"]:
        fix = (leg["fix"] or {}).get("ident") or leg["navaid"]
        pairs.extend((fix, value) for value in (leg["altitude"] or {}).values())
    pairs.extend((cross["fix"], cross["atOrAbove"]) for cross in procedure["crossings"])
    pairs.extend((group["cross"]["fix"], group["cross"]["atOrAbove"]) for group in procedure["groups"] if group["cross"])
    return list(dict.fromkeys((fix, value) for fix, value in pairs if isinstance(value, str)))


def minimum_altitudes(procedure: dict[str, Any], lookup: nasr.Nasr | None) -> list[dict[str, Any]]:
    """The airway segments leaving each fix with a symbolic altitude; no segments means the minimum is unknown."""
    return [
        {
            "fix": fix,
            "symbol": symbol,
            "segments": [segment.record() for segment in lookup.segments_at(fix)] if (lookup is not None) and (fix is not None) else [],
        }
        for fix, symbol in symbolic_fixes(procedure)
    ]


def _referral(name: str | None, airport: str | None, lookup: nasr.Nasr | None) -> dict[str, Any] | None:
    if name is None:
        return None
    sid_id = lookup.sid_id(name, airport) if (lookup is not None) and (airport is not None) else None
    return {"name": name, "sidId": sid_id}


def fill_hold_courses(legs: list[dict[str, Any]]) -> None:
    """A hold the parser left without an inbound course (the standard pattern of a climb-in-hold whose pattern the text never
    gives) holds on the course of the leg reaching its fix, as the course checks left it."""
    for previous, leg in itertools.pairwise(legs):
        hold = leg["hold"]
        if (hold is None) or (hold["inboundCourse"] is not None):
            continue
        if (previous["fix"] or {}).get("ident") == (leg["fix"] or {}).get("ident"):
            hold["inboundCourse"] = previous["course"]


def procedure_record(
    clause: dict[str, Any], *, airport: str | None = None, lookup: nasr.Nasr | None = None, checks: list[CourseCheck] | None = None
) -> dict[str, Any]:
    """Map one parsed runway clause to an Odps procedure.

    Args:
        clause: A clause of a `.legs.json` airport.
        airport: The airport's FAA ident, for the referral lookup and the course checks.
        lookup: The NASR tables; without them referrals stay unresolved, minimums have no segments and CF courses
            along a radial stay the parser's.
        checks: Where the course checks of the clause's and its VCOA's legs are appended; required with a lookup and
            an airport, so no course is rewritten unreported.

    Raises:
        ValueError: A lookup and an airport are given without `checks`.

    Returns:
        The procedure with the fixed key order of the Odps schema.
    """
    notes = clause["notes"]
    legs = [leg_record(leg) for leg in clause["legs"]]
    placed = _place_intercepts(legs, notes)
    vcoa = vcoa_record(clause["vcoa"])
    groups = [group_record(_kind(note), note[_kind(note)]) for note in notes if _kind(note) in GROUP_KINDS]
    if (lookup is not None) and (airport is not None):
        if checks is None:
            raise ValueError("procedure_record: a lookup rewrites courses, so pass the checks list that reports them")
        checks.extend(check_courses(legs, airport, clause["runway"], lookup))
        checks.extend(radial_flips(legs, CourseCheck.clause(airport, clause["runway"]), lookup, groups=groups))
        if vcoa is not None:
            checks.extend(check_courses(vcoa["legs"], airport, clause["runway"], lookup, vcoa=True))
            checks.extend(radial_flips(vcoa["legs"], CourseCheck.clause(airport, clause["runway"], vcoa=True), lookup))
    fill_hold_courses(legs)
    if vcoa is not None:
        fill_hold_courses(vcoa["legs"])
        vcoa.update(vcoa_crossing_fields(vcoa, airport, lookup))
    record = {
        "runway": clause["runway"],
        "text": clause["text"],
        "textHash": hashlib.sha256(clause["text"].encode("utf-8")).hexdigest(),
        "status": clause["status"],
        "guards": clause["guards"],
        "unparsed": clause["unparsed"],
        "legs": legs,
        "onCourse": clause["on_course"],
        "onCourseTurn": _first(notes, "turn_on_course"),
        "onCourseDirection": _first(notes, "on_course_direction"),
        "headingRange": heading_range_record(clause["heading_range"]),
        "headingRangeAlternatives": [heading_range_record(value) for value in _values(notes, "heading_range")],
        "assignedHeading": _assigned_heading(_first(notes, "assigned_heading")),
        "referral": _referral(clause["referral"], airport, lookup),
        "notAuthorised": _not_authorised(notes),
        "orNextClause": bool(_values(notes, "or_next_clause")),
        "alternatives": _values(notes, "alternative"),
        "alternativeFixes": [fix for fixes in _values(notes, "alternative_fixes") for fix in fixes],
        "groups": groups,
        "crossings": [_cross(value) for value in _values(notes, "cross")],
        "routeAltitudes": [
            {"fix": value["fix"], "route": value["route"], "atOrAbove": value["at_or_above"]} for value in _values(notes, "route_altitude")
        ],
        "minimumAltitudes": [],
        "vcoa": vcoa,
        "notes": _kept_notes(notes, placed),
    }
    record["minimumAltitudes"] = minimum_altitudes(record, lookup)
    return record


def airport_document(
    airport: dict[str, Any], legs_document: dict[str, Any], artcc: str, lookup: nasr.Nasr | None, checks: list[CourseCheck]
) -> dict[str, Any]:
    """One airport's Odps file content; with a lookup, its course checks are appended to `checks`."""
    return {
        "schema": SCHEMA,
        "airport": airport["ident"],
        "icao": airport["icao"],
        "artcc": artcc,
        "cycle": legs_document["cycle"],
        "volume": legs_document["volume"],
        "procedures": [procedure_record(clause, airport=airport["ident"], lookup=lookup, checks=checks) for clause in airport["clauses"]],
    }


def dumps(document: dict[str, Any]) -> str:
    """The file text: UTF-8 JSON, 2-space indent, the record's own key order, LF and a final newline."""
    return json.dumps(document, indent=2, ensure_ascii=False) + "\n"


def read_legs(legs_dir: Path) -> list[dict[str, Any]]:
    """Every `{VOL}.legs.json` of a parse cycle directory, by file name."""
    paths = sorted(legs_dir.glob("*.legs.json"))
    if not paths:
        raise SystemExit(f"{legs_dir}: no <VOL>.legs.json files (from the parse command) to export")
    return [json.loads(path.read_text(encoding="utf-8")) for path in paths]


def documents_by_artcc(
    legs_documents: Iterable[dict[str, Any]], artccs: Sequence[str], lookup: nasr.Nasr, checks: list[CourseCheck]
) -> dict[str, list[dict[str, Any]]]:
    """The Odps documents of the named ARTCCs' airports, each ARTCC's sorted by FAA ident; an airport seen twice keeps its first.

    Every course check of the exported airports is appended to `checks`.
    """
    found: dict[str, list[dict[str, Any]]] = {artcc: [] for artcc in artccs}
    seen: set[str] = set()
    for legs_document in legs_documents:
        for airport in legs_document["airports"]:
            artcc = lookup.artcc_of(airport["ident"])
            if (artcc in found) and (airport["ident"] not in seen):
                seen.add(airport["ident"])
                found[artcc].append(airport_document(airport, legs_document, artcc, lookup, checks))
    return {artcc: sorted(documents, key=lambda document: document["airport"]) for artcc, documents in found.items()}


def minimum_known(minimum: dict[str, Any]) -> bool:
    """True when some segment at the fix gives every MEA or MOCA the symbol names (any segment, for an MCA-only symbol)."""
    needed = [NEEDED_VALUES[part] for part in minimum["symbol"].split("/") if part in NEEDED_VALUES]
    return any(all(segment[key] is not None for key in needed) for segment in minimum["segments"])


def summary_lines(artcc: str, documents: Sequence[dict[str, Any]]) -> list[str]:
    """The ARTCC's summary line, then each unresolved referral, unknown minimum altitude and VCOA without minimums."""
    procedures = [(document["airport"], procedure) for document in documents for procedure in document["procedures"]]
    referrals = [(ident, procedure) for ident, procedure in procedures if procedure["referral"]]
    unresolved = [
        f"  unresolved referral {ident} {procedure['runway']} {procedure['referral']['name']}"
        for ident, procedure in referrals
        if procedure["referral"]["sidId"] is None
    ]
    minimums = [(ident, procedure["runway"], minimum) for ident, procedure in procedures for minimum in procedure["minimumAltitudes"]]
    unknown = [
        f"  unknown minimum altitude {ident} {runway} {minimum['fix'] or '-'} {minimum['symbol']}"
        for ident, runway, minimum in minimums
        if not minimum_known(minimum)
    ]
    vcoas = [(ident, procedure) for ident, procedure in procedures if procedure.get("vcoa")]
    no_minimums = [f"  no VCOA minimums {ident} {procedure['runway']}" for ident, procedure in vcoas if procedure["vcoa"]["minimums"] is None]
    parsed = sum(1 for _, procedure in procedures if procedure["status"] == "parsed")
    head = (
        f"{artcc}: {len(documents)} airports, {len(procedures)} procedures, {parsed} parsed, "
        f"{len(referrals)} referrals ({len(unresolved)} unresolved), {len(minimums)} minimum altitudes ({len(unknown)} unknown), "
        f"{len(vcoas)} VCOAs ({len(no_minimums)} without minimums)"
    )
    return [head, *unresolved, *unknown, *no_minimums]


RESERVED_DEVICE_NAMES = frozenset({"CON", "PRN", "AUX", "NUL", *(f"COM{i}" for i in range(1, 10)), *(f"LPT{i}" for i in range(1, 10))})


def sidecar_file_name(ident: str) -> str:
    """The sidecar file name of an airport: `{IDENT}.json`, or `{IDENT}_.json` when the ident is a reserved Windows device name."""
    return f"{ident}_.json" if ident.upper() in RESERVED_DEVICE_NAMES else f"{ident}.json"


def write_artcc(artcc: str, documents: Sequence[dict[str, Any]], out_dir: Path) -> list[str]:
    """Write the ARTCC's Odps files and remove any other file in its Odps folder; return the removal lines."""
    folder = out_dir / artcc / "Odps"
    folder.mkdir(parents=True, exist_ok=True)
    written = set()
    for document in documents:
        path = folder / sidecar_file_name(document["airport"])
        path.write_text(dumps(document), encoding="utf-8", newline="\n")
        written.add(path.name)
    removed = []
    for path in sorted(folder.glob("*.json")):
        if path.name not in written:
            path.unlink()
            removed.append(f"  removed {path.as_posix()}")
    return removed


def dropped_lines(legs_documents: Iterable[dict[str, Any]], artccs: Sequence[str], lookup: nasr.Nasr) -> list[str]:
    """One stderr line per NASR ARTCC with airports in the parse output that the run was not asked to write."""
    chosen = set(artccs)
    dropped: dict[str, list[str]] = {}
    seen: set[str] = set()
    for legs_document in legs_documents:
        for airport in legs_document["airports"]:
            ident = airport["ident"]
            if ident in seen:
                continue
            seen.add(ident)
            artcc = lookup.artcc_of(ident)
            if artcc not in chosen:
                dropped.setdefault(artcc or "unknown", []).append(ident)
    return [f"odp-export: {len(idents)} airports of {artcc} not exported ({', '.join(sorted(idents))})" for artcc, idents in sorted(dropped.items())]


def export(legs_documents: Sequence[dict[str, Any]], artccs: Sequence[str], lookup: nasr.Nasr, out_dir: Path) -> list[str]:
    """Write every named ARTCC's Odps files, report courses and dropped ARTCCs on stderr and return the summary lines.

    Args:
        legs_documents: The parse command's `.legs.json` documents of one cycle.
        artccs: The ARTCC ids to export, e.g. ["ZOA"]; their stale files are removed.
        lookup: The NASR tables of the same cycle.
        out_dir: The ARTCCs data root; files go to `{out_dir}/{ARTCC}/Odps/` named by `sidecar_file_name`.

    Returns:
        Per ARTCC, the summary line, the unresolved referrals, the unknown minimums and the removed files.
    """
    lines = []
    checks: list[CourseCheck] = []
    requested = list(dict.fromkeys(artccs))
    for artcc, documents in documents_by_artcc(legs_documents, requested, lookup, checks).items():
        lines.extend(summary_lines(artcc, documents))
        lines.extend(write_artcc(artcc, documents, out_dir))
    report = [*course_lines(checks), *dropped_lines(legs_documents, requested, lookup)]
    print("\n".join(report), file=sys.stderr)
    return lines


def export_command(legs_dir: Path, artccs: Sequence[str], cache_dir: Path, out_dir: Path) -> list[str]:
    """The `export` subcommand: read the cycle's legs, fetch (or reuse) the cycle's NASR zip and export.

    Args:
        legs_dir: The parse command's cycle directory, e.g. `.tmp/odp/legs/2612`.
        artccs: The ARTCC ids to export.
        cache_dir: The download cache; the NASR zip goes to `{cache_dir}/{cycle}/`.
        out_dir: The ARTCCs data root.

    Returns:
        The summary lines.
    """
    legs_documents = read_legs(legs_dir)
    lookup = nasr.Nasr(nasr.fetch_zip(legs_documents[0]["cycle"], cache_dir))
    return export(legs_documents, checked_artccs(artccs, lookup), lookup, out_dir)


def checked_artccs(values: Sequence[str], lookup: nasr.Nasr) -> list[str]:
    """The ARTCC ids upper-cased; exit 2 on one NASR does not know, before anything is written or removed."""
    for value in values:
        if value.upper() not in lookup.artccs:
            print(f"unknown ARTCC {value}: not a RESP_ARTCC_ID in NASR", file=sys.stderr)
            raise SystemExit(2)
    return [value.upper() for value in values]
