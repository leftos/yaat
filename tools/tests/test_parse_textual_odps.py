"""Tests for the runway-clause parser of tools/odp/build_textual_odps.py (clauses into coded legs).

Every clause text here is copied from the cycle 2612 extractor output (.tmp/odp/out/2612/SW-2.json and SW-4.json),
never written by hand. Nothing here touches the network.
"""

from __future__ import annotations

import importlib.util
import sys
from pathlib import Path
from typing import Any

import pytest

TOOLS_DIR = Path(__file__).resolve().parents[1]


def _load_module() -> Any:
    spec = importlib.util.spec_from_file_location("build_textual_odps", TOOLS_DIR / "odp" / "build_textual_odps.py")
    assert spec is not None and spec.loader is not None
    module = importlib.util.module_from_spec(spec)
    sys.modules["build_textual_odps"] = module
    spec.loader.exec_module(module)
    return module


odps = _load_module()


def _compact(value: Any) -> Any:
    """Drop None values and leg sources, so an expectation names only what the text gives."""
    if isinstance(value, dict):
        return {key: _compact(item) for key, item in value.items() if item is not None and key != "source"}
    if isinstance(value, list):
        return [_compact(item) for item in value]
    return value


def _legs(runway: str, text: str) -> list[dict[str, Any]]:
    clause = odps.parse_clause(runway, text, None, None)
    assert clause["status"] == "parsed", clause["unparsed"]
    return _compact(clause["legs"])


def _alt(value: int | str) -> dict[str, Any]:
    return {"at_or_above": value}


# --- the core table, on the texts the brief names ------------------------------------------------

MER_13 = (
    "Rwy 13, climb heading 126\u00b0 to 2500 before turning left. For climb in visual conditions, cross "
    "Castle airport at or above 2200 before proceeding on course."
)
MER_31 = "Rwy 31, climb heading 306\u00b0 to 1100 before turning right."
BIH_26 = (
    "Rwys 26, 30, climbing right turn on heading 360, thence\u2026 \u2026all aircraft intercept BIH R-322 to NIKOL "
    "INT/BIH 38.46 DME. Aircraft departing NIKOL on V244 westbound cross NIKOL at or above 13100; "
    "aircraft departing NIKOL on V381 southeast bound cross NIKOL at or above 13000; aircraft departing "
    "NIKOL on T298 westbound or T259 westbound cross NIKOL at or above 12200; all other aircraft cross "
    "NIKOL at or above 11000."
)
BIH_35 = (
    "Rwy 35, climbing left turn on heading 290, thence\u2026 \u2026all aircraft intercept BIH R-322 to NIKOL "
    "INT/BIH 38.46 DME. Aircraft departing NIKOL on V244 westbound cross NIKOL at or above 13100; "
    "aircraft departing NIKOL on V381 southeast bound cross NIKOL at or above 13000; aircraft departing "
    "NIKOL on T298 westbound or T259 westbound cross NIKOL at or above 12200; all other aircraft cross "
    "NIKOL at or above 11000."
)
NUQ_32L = "Rwys 32L/R, climb on heading 322\u00b0 to 700 then climbing right turn heading 140\u00b0 to 4700 before proceeding on course."
NUQ_14L = "Rwys 14L/R, climbing right turn direct OSI VOR/DME at or above MEA for direction of flight before proceeding on course."
MRY_10L = (
    "Rwy 10L, climbing left turn heading 045.00 and SNS VORTAC R-225 to SNS VORTAC, climb in SNS holding "
    "pattern (hold W, LT, 084\u00b0 inbound) to cross SNS VORTAC at or above MEA/MCA for route of flight."
)
BAB_15 = "Rwy 15, climb on a hdg between 100\u00b0 CW to 325\u00b0 from DER."
O41_36 = "Rwy 36, climbing left turn via heading 320\u00b0 and ILA R-145 to ILA VORTAC before proceeding on course."
O41_18 = "Rwy 18, climb heading 185\u00b0 and ILA R-151 to EMBER INT/ILA 48 DME before proceeding on course."
ACV_1 = "Rwys 1, 32, climbing left turn to intercept ACV R-250 to HOCUT INT and continue climb to MEA on V27."
C80_12 = "Rwys 12, 30, use AVENAL DEPARTURE."
LND_22 = (
    "Rwy 22, climbing right turn to intercept RIW VOR R-220 to 8500 before proceeding on course. Do not exceed 240K until established direct RIW VOR."
)
RXE_35 = "Rwy 35, climbing left turn on heading 165\u00b0 and IDA VOR/DME R-015 to RIGBY INT to MEA for route of flight before proceeding on course."
RXE_17 = (
    "Rwy 17, climbing right turn on heading 215\u00b0 and IDA VOR/DME R-015 to RIGBY INT to MEA for route of flight, if not at MEA "
    "continue climb in RIGBY INT holding pattern (hold north, right turn, 195\u00b0 inbound) to cross RIGBY INT at or above MEA "
    "before proceeding on course."
)
MCG_17 = (
    "Rwy 17, climb on heading 167\u00b0 to 1700 then climbing left turn heading 021\u00b0,thence... ...climb to 4000 southeast bound on "
    "MCG R-104. Aircraft southeast bound (079\u00b0 CW 119\u00b0) continue climb on course to MEA for route of flight. All others "
    "reverse course on the MCG R-104 to MCG VORTAC, then continue climb on course to MEA for route of flight."
)
LOL_2 = (
    "Rwy 2, climb to 6500 then climbing left turn direct LLC VORTAC, thence... ...climb in LLC VORTAC holding pattern (north, left "
    "turn, 169\u00b0 inbound) to depart LLC VORTAC at or above 8800, continue climb on course to MEA or assigned altitude."
)
BDG_17 = "Rwy 17, climbing left turn heading 090\u00b0 to intercept DVC R-223 to DVC VORTAC, continue climb to MEA of intended route."


def test_climb_heading_to_altitude_before_turning_is_a_va_then_on_course() -> None:
    clause = odps.parse_clause("31", MER_31, None, None)
    assert _compact(clause["legs"]) == [{"type": "VA", "heading": 306, "altitude": _alt(1100)}]
    assert (clause["status"], clause["on_course"], clause["vcoa"], clause["heading_range"], clause["referral"]) == ("parsed", True, None, None, None)
    assert {"turn_on_course": "R"} in clause["notes"]


def test_inline_visual_climb_over_airport_is_the_vcoa() -> None:
    clause = odps.parse_clause("13", MER_13, None, None)
    assert _compact(clause["legs"]) == [{"type": "VA", "heading": 126, "altitude": _alt(2500)}]
    assert (clause["status"], clause["on_course"]) == ("parsed", True)
    assert (clause["vcoa"]["airport"], clause["vcoa"]["at_or_above"]) == ("Castle", 2200)
    assert {"turn_on_course": "L"} in clause["notes"]


@pytest.mark.parametrize(("runway", "text", "turn", "heading"), [("26", BIH_26, "R", 360), ("35", BIH_35, "L", 290)])
def test_heading_thence_shared_tail_intercepts_the_radial_to_the_dme_fix(runway: str, text: str, turn: str, heading: int) -> None:
    clause = odps.parse_clause(runway, text, None, None)
    nikol = {"ident": "NIKOL", "navaid": "BIH", "radial": 322, "dme": 38.46}
    assert clause["status"] == "parsed", clause["unparsed"]
    assert _compact(clause["legs"]) == [
        {"type": "VI", "turn": turn, "heading": heading},
        {"type": "CF", "course": 322, "fix": nikol, "navaid": "BIH", "radial": 322, "dme": 38.46, "altitude": _alt(11000)},
    ]
    routes = [note["route_altitude"] for note in clause["notes"] if "route_altitude" in note]
    assert [(r["route"], r["at_or_above"]) for r in routes] == [
        ("V244 westbound", 13100),
        ("V381 southeast bound", 13000),
        ("T298 westbound or T259 westbound", 12200),
    ]


def test_two_heading_legs_joined_by_then() -> None:
    assert _legs("32L", NUQ_32L) == [
        {"type": "VA", "heading": 322, "altitude": _alt(700)},
        {"type": "VA", "turn": "R", "heading": 140, "altitude": _alt(4700)},
    ]
    assert odps.parse_clause("32L", NUQ_32L, None, None)["on_course"] is True


def test_climbing_turn_direct_navaid_at_or_above_mea() -> None:
    assert _legs("14L", NUQ_14L) == [{"type": "DF", "turn": "R", "fix": {"ident": "OSI"}, "altitude": _alt("MEA")}]
    assert odps.parse_clause("14L", NUQ_14L, None, None)["on_course"] is True


def test_until_established_direct_turns_the_fix_less_radial_leg_inbound() -> None:
    legs = _legs("22", LND_22)
    assert len(legs) == 1
    leg = legs[0]
    fields = ("type", "turn", "course", "navaid", "radial", "speed_max_kias")
    assert tuple(leg[key] for key in fields) == ("CA", "R", 40, "RIW", 220, 240)


def test_radial_intercept_without_the_direct_note_stays_outbound() -> None:
    text = "Rwy 22, climbing right turn to intercept RIW VOR R-220 to 8500 before proceeding on course."
    assert [leg["course"] for leg in _legs("22", text)] == [220]


def test_established_direct_another_navaid_leaves_the_course() -> None:
    text = LND_22.replace("direct RIW VOR", "direct DNW VOR")
    assert [leg["course"] for leg in _legs("22", text)] == [220]


def test_established_direct_after_a_direct_leg_to_the_navaid_leaves_the_radial_leg_outbound() -> None:
    text = (
        "Rwy 22, climbing right turn to intercept RIW VOR R-220 to 8500, then climbing right turn direct RIW VOR "
        "before proceeding on course. Do not exceed 240K until established direct RIW VOR."
    )
    legs = _legs("22", text)
    assert [leg["type"] for leg in legs] == ["CA", "DF"]
    assert (legs[0]["course"], legs[0].get("speed_max_kias")) == (220, None)
    assert (legs[1]["fix"], legs[1].get("speed_max_kias")) == ({"ident": "RIW"}, 240)


def test_established_direct_is_read_case_insensitively() -> None:
    text = LND_22.replace("until established direct", "Until Established Direct")
    assert [leg["course"] for leg in _legs("22", text)] == [40]


def test_established_direct_leaves_a_radial_leg_ending_at_a_fix_alone() -> None:
    text = "Rwy 1, climbing left turn to intercept RIW VOR R-250 to HOCUT INT. Do not exceed 240K until established direct RIW VOR."
    legs = _legs("1", text)
    assert len(legs) == 1
    assert (legs[0]["type"], legs[0]["course"], legs[0]["fix"]["ident"]) == ("CF", 250, "HOCUT")


def test_established_direct_turns_a_branch_leg_from_the_branch_direction_to_inbound() -> None:
    text = "Rwy 9, climb heading 092\u00b0 to 2000. Eastbound aircraft climb on ABC R-090 to 5000."
    clause = odps.parse_clause("9", text, None, None)
    assert any("branch" in note for note in clause["notes"])
    assert [leg.get("course") for leg in _legs("9", text)] == [None, 90]
    legs = _legs("9", text + " Do not exceed 240K until established direct ABC VOR.")
    assert [(leg.get("course"), leg.get("speed_max_kias")) for leg in legs] == [(None, None), (270, 240)]


FBK_7 = (
    "Rwy 7, climbing right turn via hdg 186\u00b0 and FAI VORTAC R-090 to 5000 direct FAI (hold south, right turn, 348\u00b0 inbound) "
    "continue climb in hold to 5000, before proceeding on course."
)
SPZ_6 = (
    "Rwy 6, climb heading 056\u00b0 to intercept HZN R-220 to 8000. Continue climb in HZN VORTAC holding pattern (hold northeast, rt, "
    "211\u00b0 inbound) to cross HZN VORTAC at or above MEA for route of flight."
)
TIW_17 = "Rwy 17, turn right, climb via heading 230\u00b0 to intercept OLM R-009 then direct OLM VORTAC."
BLH_26 = "Rwy 26, turn left, climb to 1500 via heading 180\u00b0 and BLH R-120, then climbing left turn direct BLH VORTAC, MCA 2000."


def _fixless_radial_legs(runway: str, text: str) -> list[tuple[str, int, int]]:
    return [(leg["navaid"], leg["radial"], leg["course"]) for leg in _legs(runway, text) if leg.get("radial") is not None and "fix" not in leg]


@pytest.mark.parametrize(("runway", "text", "navaid", "radial"), [("7", FBK_7, "FAI", 90), ("6", SPZ_6, "HZN", 220), ("17", TIW_17, "OLM", 9)])
def test_fixless_radial_running_straight_into_direct_or_holding_at_its_navaid_is_inbound(runway: str, text: str, navaid: str, radial: int) -> None:
    assert _fixless_radial_legs(runway, text) == [(navaid, radial, (radial + 180) % 360)]


def test_fixless_radial_with_a_turn_before_the_direct_to_its_navaid_stays_outbound() -> None:
    assert _fixless_radial_legs("26", BLH_26) == [("BLH", 120, 120)]


def test_fixless_radial_into_a_direct_to_the_airport_own_navaid_stays_outbound() -> None:
    # synthetic: TWF's own VORTAC; rule C judges only a navaid away from the airport
    clause = odps.parse_clause(
        "26", "Rwy 26, climb via TWF R-240 to 6000, then direct TWF VORTAC.", None, None, context=odps.ClauseContext(airport="TWF")
    )
    assert [(leg["radial"], leg["course"]) for leg in clause["legs"] if leg["radial"] is not None] == [(240, 240)]


TWF_26_VCOA_ONFIELD = (
    "Rwy 26, climb heading 258\u00b0 to 6000 before proceeding on course, or for climb in visual conditions cross Joslin Field Magic "
    "Valley airport at or above 5000, then via TWF R-240 to 6000, then direct TWF VORTAC."
)


def test_vcoa_fixless_radial_into_a_direct_to_the_airport_own_navaid_stays_outbound() -> None:
    # synthetic: the own-navaid guard covers the VCOA's legs too
    clause = odps.parse_clause("26", TWF_26_VCOA_ONFIELD, None, None, context=odps.ClauseContext(airport="TWF"))
    assert [(leg["radial"], leg["course"]) for leg in clause["vcoa"]["legs"] if leg["radial"] is not None] == [(240, 240)]


def test_parse_airport_reads_the_own_navaid_guard_from_the_record_ident() -> None:
    # synthetic airport record: the clause has no airport of its own; the record's ident gives it
    text = "Rwy 26, climb via TWF R-240 to 6000, then direct TWF VORTAC."
    record = {
        "ident": "TWF",
        "icao": "KTWF",
        "referral": None,
        "sections": {},
        "departure_by_runway": {"26": [{"text": text, "takeoff_minimums": None}]},
    }
    (clause,) = odps.parse_airport(record)
    assert [(leg["radial"], leg["course"]) for leg in clause["legs"] if leg["radial"] is not None] == [(240, 240)]


def test_fixless_radial_with_turning_before_the_direct_stays_outbound() -> None:
    # synthetic: "turning left" is a turn word
    text = "Rwy 8, climb heading 078\u00b0 to intercept TWF R-120 to 6000, then turning left direct TWF VORTAC."
    clause = odps.parse_clause("8", text, None, None)
    assert [(leg["radial"], leg["course"]) for leg in clause["legs"] if leg["radial"] is not None] == [(120, 120)]


def test_heading_and_inbound_radial_then_climb_in_holding_pattern() -> None:
    assert _legs("10L", MRY_10L) == [
        {"type": "VI", "turn": "L", "heading": 45},
        {"type": "CF", "course": 45, "fix": {"ident": "SNS"}, "navaid": "SNS", "radial": 225},
        {"type": "HA", "fix": {"ident": "SNS"}, "hold": {"inbound_course": 84, "turn": "L", "side": "W"}, "altitude": _alt("MEA/MCA")},
    ]


def test_heading_range_leaves_the_heading_to_the_controller() -> None:
    clause = odps.parse_clause("15", BAB_15, None, None)
    assert (clause["status"], clause["legs"]) == ("parsed", [])
    assert _compact(clause["heading_range"]) == {"from": 100, "to": 325, "clockwise": True, "leg": 0}


def test_via_heading_and_radial_inbound_to_the_station() -> None:
    assert _legs("36", O41_36) == [
        {"type": "VI", "turn": "L", "heading": 320},
        {"type": "CF", "course": 325, "fix": {"ident": "ILA"}, "navaid": "ILA", "radial": 145},
    ]


def test_heading_and_radial_outbound_to_a_dme_fix() -> None:
    ember = {"ident": "EMBER", "navaid": "ILA", "radial": 151, "dme": 48}
    assert _legs("18", O41_18) == [
        {"type": "VI", "heading": 185},
        {"type": "CF", "course": 151, "fix": ember, "navaid": "ILA", "radial": 151, "dme": 48},
    ]


def test_intercept_radial_to_intersection_then_airway_kept_in_notes() -> None:
    clause = odps.parse_clause("1", ACV_1, None, None)
    assert clause["status"] == "parsed", clause["unparsed"]
    assert _compact(clause["legs"]) == [{"type": "CF", "turn": "L", "course": 250, "fix": {"ident": "HOCUT"}, "navaid": "ACV", "radial": 250}]
    assert {"airway": "V27", "climb_to": "MEA"} in clause["notes"]


def test_referral_inside_a_runway_clause() -> None:
    clause = odps.parse_clause("12", C80_12, None, None)
    assert (clause["status"], clause["referral"], clause["legs"]) == ("parsed", "AVENAL", [])


def test_airport_referral_is_an_all_runways_clause() -> None:
    record = {"ident": "AAT", "icao": "KAAT", "referral": "BACHS", "departure_by_runway": {}, "sections": {"vcoa": None}}
    clauses = odps.parse_airport(record)
    assert [(c["runway"], c["status"], c["referral"], c["legs"]) for c in clauses] == [("ALL", "parsed", "BACHS", [])]


# --- shapes met in the corpus: each rule cites real texts, from two airports or one with the note why ---------------


def _leg_sig(leg: dict[str, Any]) -> str:
    parts = [leg["type"] + (f"({leg['turn']})" if leg["turn"] else "")]
    parts += [f"{prefix}{leg[key]}" for key, prefix in (("heading", "h"), ("course", "c")) if leg[key] is not None]
    if leg["navaid"]:
        parts.append(leg["navaid"] + (f"R{leg['radial']}" if leg["radial"] is not None else ""))
    if leg["dme"] is not None:
        parts.append(f"d{leg['dme']}")
    if leg["fix"]:
        parts.append(f">{leg['fix']['ident']}")
    if leg["hold"]:
        parts.append(f"hold{leg['hold']['inbound_course']}{leg['hold']['turn']}")
    if leg["altitude"]:
        parts.append("@" + "/".join(str(value) for value in leg["altitude"].values() if value is not None))
    if leg["speed_max_kias"] is not None:
        parts.append(f"spd{leg['speed_max_kias']}")
    return " ".join(parts)


def _note_keys(notes: list[dict[str, Any]]) -> str:
    """Note keys, each with "@N" when the note names the leg index it starts at."""
    keys = set()
    for note in notes:
        for key, value in note.items():
            keys.add(f"{key}@{value['leg']}" if isinstance(value, dict) and "leg" in value else key)
    return ",".join(sorted(keys))


def _range_sig(heading_range: dict[str, Any]) -> str:
    text = f" RANGE {heading_range['from']}-{heading_range['to']}{'CW' if heading_range['clockwise'] else 'CCW'}"
    if heading_range["turn"]:
        text += f"({heading_range['turn']})"
    if heading_range["altitude"]:
        text += "@" + "/".join(str(value) for value in heading_range["altitude"].values() if value is not None)
    return text


def _vcoa_sig(vcoa: dict[str, Any]) -> str:
    text = f" VCOA@{vcoa['at_or_above']}"
    if vcoa["legs"]:
        text += "{" + " | ".join(_leg_sig(leg) for leg in vcoa["legs"]) + "}"
    if vcoa["on_course"]:
        text += "+OC"
    if vcoa["notes"]:
        text += "<" + _note_keys(vcoa["notes"]) + ">"
    return text


def _sig(clause: dict[str, Any]) -> str:
    """A one-line reading of a clause: legs, on course, heading range (turn, altitude), VCOA (legs, on course, notes), referral,
    note keys (with the leg index a note starts at) and the guards that made it partial."""
    text = " | ".join(_leg_sig(leg) for leg in clause["legs"])
    if clause["on_course"]:
        text += " +OC"
    if clause["heading_range"]:
        text += _range_sig(clause["heading_range"])
    if clause["vcoa"]:
        text += _vcoa_sig(clause["vcoa"])
    if clause["referral"]:
        text += f" REF {clause['referral']}"
    if clause["notes"]:
        text += " [" + _note_keys(clause["notes"]) + "]"
    if clause["guards"]:
        text += " !" + ",".join(clause["guards"])
    return text.strip()


def _runway(text: str) -> str:
    match = odps.HEAD_RE.match(text)
    return match.group().split()[1].rstrip(",:") if match and not text.startswith("All") else "ALL"


@pytest.mark.parametrize(
    ("text", "expected"),
    [
        pytest.param(
            (
                "Rwys 12, 18, climbing right turn, thence... ...climb direct CEC VORTAC. Aircraft departing CEC "
                "R-144 CW R-350 climb on course. All others continue climb in CEC VORTAC holding pattern (hold "
                "south, left turn, 346\u00b0 inbound) to cross CEC VORTAC at or above: R-351 CW R-048, 2900; R-049 CW "
                "R-113, 4300; R-114 CW R-143, 2900."
            ),
            "DF(R) >CEC | HA >CEC hold346L @4300 [branch@1,on_course_when@1,sector_altitudes]",
            id="sectors-CEC-12",
        ),
        pytest.param(
            (
                "Rwy 7, turn right. All aircraft, climb direct MTU VOR/DME. Aircraft departing MTU VOR/DME R-040 CW "
                "R-150, climb on course. All others continue climb in MTU holding pattern (NE, right turns, 213\u00b0 "
                "inbound) to cross MTU VOR/DME; R-151 CW R-290 at or above 8000; R-291 CW R-039 at or above 10000. "
                "Then climb on course."
            ),
            "DF(R) >MTU | HA >MTU hold213R @10000 +OC [branch@1,on_course_when@1,sector_altitudes]",
            id="sectors-74V-7",
        ),
        pytest.param(
            (
                "Rwy 25, climbing right turn. All aircraft continue climb direct to PDZ VORTAC. Aircraft departing "
                "PDZ R-091 CW R-140 and R-231 CW R-280 climb on course. All others continue climb in PDZ VORTAC "
                "holding pattern (hold northeast, right turns, 210\u00b0 inbound) to cross PDZ VORTAC at or above: R-141 "
                "CW R-230 4000, R-281 CW R-090 6700."
            ),
            "DF(R) >PDZ | HA >PDZ hold210R @6700 [branch@1,on_course_when@1,sector_altitudes]",
            id="sectors-AJO-25",
        ),
        pytest.param(
            (
                "Rwy 2, climb to 6500 then climbing left turn direct LLC VORTAC, thence... ...climb in LLC VORTAC "
                "holding pattern (north, left turn, 169\u00b0 inbound) to depart LLC VORTAC at or above 8800, continue "
                "climb on course to MEA or assigned altitude."
            ),
            "VA @6500 | DF(L) >LLC | HA >LLC hold169L @8800 +OC [climb_to,runway_heading]",
            id="cross_or_depart-LOL-2",
        ),
        pytest.param(
            (
                "Rwys 16L/R, climbing left turn on heading 053\u00b0 and VNY R-095 to DARTS INT, thence\u2026 ...aircraft "
                "eastbound on V186 and southeast bound on V459 climb on course, all others climb in DARTS holding "
                "pattern (hold W, right turns, 095\u00b0 inbound) to depart DARTS INT at or above 7100."
            ),
            "VI(L) h53 | CF c95 VNYR95 >DARTS | HA >DARTS hold95R @7100 [branch@2,on_course_when@2]",
            id="cross_or_depart-VNY-16L",
        ),
        pytest.param(
            "Rwy 4, climb on heading 036\u00b0 and BAM VORTAC R-036 outbound to 8200 before proceeding on course.",
            "VI h36 | CA c36 BAMR36 @8200 +OC",
            id="outbound-BAM-4",
        ),
        pytest.param(
            "Rwy 22, climb direct BAM VORTAC and proceed on BAM R-210 outbound to 10100 before proceeding on course.",
            "DF >BAM | CA c210 BAMR210 @10100 +OC",
            id="outbound-BAM-22",
        ),
        pytest.param(
            (
                "Rwy 15, climb on a heading between 129\u00b0 CW to 196\u00b0, thence... ...continue climb to assigned "
                "altitude for direction of flight."
            ),
            "+OC RANGE 129-196CW [climb_to]",
            id="climb_to_assigned-PUC-15",
        ),
        pytest.param(
            "Rwy 17, climbing left turn heading 090\u00b0 to intercept DVC R-223 to DVC VORTAC, continue climb to MEA of intended route.",
            "VI(L) h90 | CF c43 DVCR223 >DVC +OC [climb_to]",
            id="climb_to_assigned-BDG-17",
        ),
        pytest.param(
            (
                "Rwy 17, climbing left turn direct VEL VOR/DME, thence... ...on VEL VOR/DME R-142 to ENSEN INT/VEL "
                "9.7 DME and hold (hold SE, right turn, 322\u00b0 inbound). Continue climb-in-hold to the MEA/MCA for "
                "route of flight."
            ),
            "DF(L) >VEL | CF c142 VELR142 d9.7 >ENSEN | HA >ENSEN hold322R @MEA/MCA +OC",
            id="climb_to_assigned-VEL-17",
        ),
        pytest.param(
            (
                "Rwys 3L/R, climb hdg 033\u00b0 to LUF 4 DME, then climbing left turn on a hdg between 323\u00b0 CW to 003\u00b0 "
                "from DER. Expect RADAR vectors on course from Luke RAPCON."
            ),
            "VD h33 LUF d4 RANGE 323-3CW(L) [expect_radar_vectors]",
            id="expect_vectors_and_dme-LUF-3L",
        ),
        pytest.param(
            "Rwys 3L/R, climb hdg 040\u00b0, expect RADAR vectors passing 5400\u2019 MSL from RAPCON.",
            "VM h40 [expect_radar_vectors]",
            id="expect_vectors_and_dme-LSV-3L",
        ),
        pytest.param(
            (
                "Rwys 8, 12, 26, climbing left turn direct BVL VORTAC, thence\u2026 ...continue climb in holding pattern "
                "(hold NE, right turns, 253\u00b0 inbound) to cross BVL VORTAC at/above MEA for route of flight."
            ),
            "DF(L) >BVL | HA >BVL hold253R @MEA +OC",
            id="at_slash_above-ENV-8",
        ),
        pytest.param(
            ("Rwys 5, 35, climbing left turn heading 280\u00b0 to intercept TFD R-063, then via R-063 to TFD VORTAC before proceeding on course."),
            "VI(L) h280 | CF c243 TFDR63 >TFD +OC",
            id="course_named_twice-P08-5",
        ),
        pytest.param(
            (
                "Rwy 9, climbing right turn on heading 180\u00b0 thence... ... intercept BLD VORTAC R-150, continue climb "
                "to 7600 on BLD VORTAC R-150 to LYNSY INT/BLD 21 DME."
            ),
            "VI(R) h180 | CF c150 BLDR150 d21 >LYNSY @7600",
            id="course_named_twice-BVU-9",
        ),
        pytest.param(
            (
                "Rwy 10, climbing left turn via heading 020\u00b0 and LIN VOR/DME R-124 to WRAPS INT/LIN 16.66 DME. Climb "
                "in WRAPS holding pattern (Northwest, right turn, 124\u00b0 inbound) to cross WRAPS INT at or above MEA "
                "for direction of flight."
            ),
            "VI(L) h20 | CF c124 LINR124 d16.66 >WRAPS | HA >WRAPS hold124R @MEA +OC",
            id="hold_without_hold_word-O27-10",
        ),
        pytest.param(
            (
                "Rwy 6, climbing right turn. All aircraft climb direct PDZ VORTAC and hold (east, right turns, 258\u00b0, "
                "inbound), continue climb-in-hold to MEA for route of flight."
            ),
            "DF(R) >PDZ | HA >PDZ hold258R @MEA +OC",
            id="hold_without_hold_word-CCB-6",
        ),
        pytest.param(
            "Rwy 15, climb on hdg 327\u00b0 CW to 173\u00b0 from DER.",
            "RANGE 327-173CW",
            id="range_without_between-GTB-15",
        ),
        pytest.param(
            (
                "Rwy 7, climbing left turn on a heading between 256\u00ba clockwise to 054\u00ba from DER or climbing right "
                "turn on a heading between 179\u00ba clockwise to 254\u00ba from DER."
            ),
            "RANGE 256-54CW(L) [heading_range@0,heading_range_alternatives]",
            id="range_alternatives-SXQ-7",
        ),
        pytest.param(
            (
                "Rwy 26, climb on a heading between 313\u00b0 CW to 083\u00b0 or 219\u00b0 CCW to 083\u00b0 from DER. All other courses: "
                "climbing left turn, thence... ...direct DEN VOR/DME, climb in DEN VOR/DME holding pattern (hold "
                "South, right turns, 343\u00b0 inbound) to 16500 before proceeding on course."
            ),
            "DF(L) >DEN | HA >DEN hold343R @16500 +OC RANGE 313-83CW [heading_range@0,legs_for_other_courses@0]",
            id="range_alternatives-DEN-26",
        ),
        pytest.param(
            (
                "Rwy 13, climb on heading between 133\u00b0 CW to 185\u00b0 from DER or climb on heading between 313\u00b0 CW to "
                "133\u00b0 from DER to 2700 before proceeding on course or min. climb of 250\u2019 per NM to 2000 for all "
                "other courses."
            ),
            "+OC RANGE 133-185CW [climb_gradient,heading_range@0,heading_range_alternatives]",
            id="range_alternatives-SMD-13",
        ),
        pytest.param(
            "Rwy 30, diverse departures authorized 300\u00b0 to 120\u00b0 CW.",
            "RANGE 300-120CW [diverse_departure]",
            id="diverse_range-NSI-30",
        ),
        pytest.param(
            "Rwy 18, diverse departures authorized 131\u00b0 CW 184\u00b0.",
            "RANGE 131-184CW [diverse_departure]",
            id="diverse_range-NZY-18",
        ),
        pytest.param(
            (
                "Rwy 14, climb on a heading between 318\u00b0 CW to 151\u00b0 from DER, or min climb of 320\u2019 per NM to 5100 "
                "for all other courses."
            ),
            "RANGE 318-151CW [climb_gradient]",
            id="gradient-LSN-14",
        ),
        pytest.param(
            ("Rwy 1, climb on a heading between 338\u00b0 CW to 195\u00b0 from DER, or min climb of 235\u2019/NM to 3000 for all other headings."),
            "RANGE 338-195CW [climb_gradient]",
            id="gradient-DLG-1",
        ),
        pytest.param(
            "Rwy 14, std w/min climb gradient of 280\u2019/NM to 3800.",
            "[climb_gradient]",
            id="gradient-EIL-14",
        ),
        pytest.param(
            "Rwy 17, use TATALINA DEPARTURE (RNAV1).",
            "REF TATALINA",
            id="referral_qualifier-TLJ-17",
        ),
        pytest.param(
            (
                "Rwys 17L/R, climb on a heading between 350\u00b0 CW to 162\u00b0 from DER. All other courses: climbing left "
                "turn to intercept DEN VOR/DME R-199 to DEN VOR/DME, thence\u2026 \u2026climb in DEN VOR/DME holding pattern "
                "(hold south, right turns, 343\u00b0 inbound) to 16500 before proceeding on course."
            ),
            "CF(L) c19 DENR199 >DEN | HA >DEN hold343R @16500 +OC RANGE 350-162CW [legs_for_other_courses@0]",
            id="other_courses-APA-17L",
        ),
        pytest.param(
            (
                "Rwy 3, climb on a heading between 350\u00b0 CW to 160\u00b0 from DER. All other courses, climbing right turn "
                "heading 147\u00b0 to intercept DEN VOR/DME R-284 to DEN VOR/DME, thence... ...climb in DEN VOR/DME "
                "holding pattern (hold south, right turn, 343\u00b0 inbound) to 16500 before proceeding on course."
            ),
            "VI(R) h147 | CF c104 DENR284 >DEN | HA >DEN hold343R @16500 +OC RANGE 350-160CW [legs_for_other_courses@0]",
            id="other_courses-BJC-3",
        ),
        pytest.param(
            (
                "Rwy 8, climb to 2100, then climbing right turn via 281\u00b0 bearing to ILI NDB. Climb in ILI NDB/DME "
                "holding pattern (south, right turn, 006\u00b0 inbound) to 4500 before proceeding enroute."
            ),
            "VA @2100 | CF(R) c281 ILI >ILI | HA >ILI hold6R @4500 +OC [runway_heading]",
            id="bearing-ILI-8",
        ),
        pytest.param(
            ("Rwys 8, 17, 35, turn right, climb to 1500 via heading 180\u00b0 and BLH R-120, then climbing left turn direct BLH VORTAC, MCA 2000."),
            "VI(R) h180 | CA c120 BLHR120 @1500 | DF(L) >BLH @2000",
            id="mca-BLH-8",
        ),
        pytest.param(
            "Rwys 4, 22, climb straight ahead to 2300 then proceed on course.",
            "VA @2300 +OC [runway_heading]",
            id="straight_ahead-AVX-4",
        ),
        pytest.param(
            "Rwys 16, 31, 34, NA-Terrain.",
            "[not_authorised,reason]",
            id="na_reason-SWD-16",
        ),
        pytest.param(
            "Rwys 8, 26, NA-Environmental.",
            "[not_authorised,reason]",
            id="na_reason-OEL-26",
        ),
        pytest.param(
            "Diverse departures NA. CAUTION: Uncontrolled airspace below 700\u2019 AGL within 3 NM of Sparrevohn LRRS airport.",
            "[caution,diverse_departure]",
            id="caution-SVW-ALL",
        ),
        pytest.param(
            "Diverse departures NA. CAUTION: Uncontrolled airspace below 700\u2019 AGL within 4 NM of Indian Mountain LRRS airport.",
            "[caution,diverse_departure]",
            id="caution-UTO-ALL",
        ),
        pytest.param(
            (
                "Rwys 1L/R, 14L/R, 19L/R, climbing left turn direct CCR VOR/DME, thence... ...aircraft departing on "
                "CCR VOR/DME R-150 clockwise R-110, climb on course. All others, climb in CCR VOR/DME holding "
                "pattern (hold N, left turns, 191\u00b0 inbound) to cross CCR VOR/DME at or above 3400 before proceeding "
                "on course."
            ),
            "DF(L) >CCR | HA >CCR hold191L @3400 +OC [branch@1,on_course_when@1]",
            id="route_on_course-CCR-1L",
        ),
        pytest.param(
            (
                "Rwy 12, climbing right turn heading 134\u00b0 to intercept the PXN VORTAC R-061 to MENDO INT. Aircraft "
                "departing MENDO INT heading 230\u00b0 CW 150\u00b0, climb on course. All others, climb in MENDO INT holding "
                "pattern (hold NE, right turns, 241\u00b0 inbound) to cross MENDO INT at or above 3000 before proceeding "
                "on course."
            ),
            "VI(R) h134 | CF c61 PXNR61 >MENDO | HA >MENDO hold241R @3000 +OC [branch@2,on_course_when@2]",
            id="route_on_course-F34-12",
        ),
        pytest.param(
            ("Rwy 15, climb to 1000 then climbing left turn heading 100\u00b0 to intercept RBL VORTAC R-140 to 5000 before proceeding on course."),
            "VA @1000 | VI(L) h100 | CA c140 RBLR140 @5000 +OC [runway_heading]",
            id="climb_to_then-O37-15",
        ),
        pytest.param(
            "Rwy 13, climb runway heading to 3100, then climbing right turn via LIN R-085 to LIN VOR/DME.",
            "VA @3100 | CF(R) c265 LINR85 >LIN [intercept_after@1,runway_heading]",
            id="climb_to_then-CPU-13",
        ),
        pytest.param(
            "Rwy 23, climb runway heading to intercept TFD R-090, then via R-090 to TFD VORTAC before proceeding on course.",
            "VI | CF c270 TFDR90 >TFD +OC [runway_heading]",
            id="runway_heading-P08-23",
        ),
        pytest.param(
            "Rwys 13L/R, climbing right turn heading 230\u00b0 to intercept V-23/T-261.",
            "VI(R) h230 | FM [intercept_airway]",
            id="airway_intercept-CIC-13L",
        ),
        pytest.param(
            (
                "Rwys 10L/R, 12, 15, 30, climbing right turn to intercept V107-301, thence \u2026 \u2026to cross COMMO INT at "
                "or above 4000, continue climb-in-hold (hold E, right turns, 288\u00b0 inbound) to 4000 before proceeding "
                "on course."
            ),
            "CF(R) >COMMO @4000 | HA >COMMO hold288R @4000 +OC [intercept_airway]",
            id="airway_intercept-OAK-12",
        ),
        pytest.param(
            (
                "Rwy 27, climbing left turn on heading 140\u00b0. Do not exceed 200 KIAS until turn completion, thence... "
                "... intercept BLD VORTAC R-150, continue climb to 7600 on BLD VORTAC R-150 to LYNSY INT/BLD 21 DME."
            ),
            "VI(L) h140 spd200 | CF c150 BLDR150 d21 >LYNSY @7600 [speed_max_kias,until]",
            id="speed-BVU-27",
        ),
        pytest.param(
            (
                "Rwy 21, climbing right turn on a heading between 270\u00b0 CW to 030\u00b0 from DER to 1700 before proceeding "
                "on course. Do not exceed 150K until reaching 1700\u2019 MSL."
            ),
            "+OC RANGE 270-30CW(R)@1700 [speed_max_kias,until]",
            id="speed-12N-21",
        ),
        pytest.param(
            (
                "Rwy 25: climb on a heading between 260\u00b0 CW to 067\u00b0 from DER. VCOA all runways: obtain ATC approval "
                "for VCOA when requesting IFR clearance. Climb in visual conditions to cross Kokhanok airport at or "
                "above 2700 before proceeding on course."
            ),
            "RANGE 260-67CW VCOA@2700+OC [vcoa_atc_approval]",
            id="vcoa_approval-9K2-25",
        ),
        pytest.param(
            "Rwy 18, south and west departures (180\u00b0 CW 270\u00b0) climb to 2000 via runway heading before proceeding on course.",
            "VA @2000 +OC [applies_to_courses@0,runway_heading]",
            id="course_sector-AAO-18",
        ),
        pytest.param(
            ("Rwy 15, south and west departures (140\u00b0 CW 360\u00b0), climb via heading 130\u00b0 to 2400 before turning right on course."),
            "VA h130 @2400 +OC [applies_to_courses@0,turn_on_course]",
            id="course_sector-LWC-15",
        ),
        pytest.param(
            (
                "Rwy 9, climb runway heading to 10000, then climbing right turn. All aircraft proceed direct RLG "
                "VOR/DME. Continue climb to 13,000 in RLG holding pattern (hold SW, left turns, 051\u00b0 inbound)."
            ),
            "VA @10000 | DF(R) >RLG | HA >RLG hold51L @13000 [runway_heading]",
            id="climb_in_hold_to-20V-9",
        ),
        pytest.param(
            (
                "Rwy 18, climb heading 177\u00b0 to 7900 then climbing right turn to intercept and climb on SWR R-133 to "
                "SWR VOR/DME thence... ...proceed on course."
            ),
            "VA h177 @7900 | CF(R) c313 SWRR133 >SWR +OC [intercept_after@1]",
            id="intercept_and_climb_on-TVL-18",
        ),
        pytest.param(
            "Rwy 31, climb via heading 311\u00b0 to 3000, then climbing left turn via Linden (LIN) VOR/DME R-029 to LIN VOR/DME.",
            "VA h311 @3000 | CF(L) c209 LINR29 >LIN [intercept_after@1]",
            id="inbound_to_named_navaid-CPU-31",
        ),
        pytest.param(
            (
                "Rwy 5, climb on bearing 054\u00b0 from ADK NDB/DME to 4400, then climbing right turn direct ADK NDB/DME "
                "to 5600, continue climb in ADK NDB holding pattern (hold northeast, right turns, 234\u00b0 inbound) to "
                "cross ADK NDB/DME at or above MEA/MCA for route of flight."
            ),
            "CA c54 ADK @4400 | DF(R) >ADK @5600 | HA >ADK hold234R @MEA/MCA +OC",
            id="bearing-ADK-5",
        ),
        pytest.param(
            (
                "Rwy 30, obtain ATC approval for climb in visual conditions when requesting IFR clearance. Climb in "
                "visual conditions to cross M Graham Clark Downtown airport at or above 2200 before proceeding on "
                "course."
            ),
            "VCOA@2200+OC [vcoa_atc_approval]",
            id="vcoa_approval-PLK-30",
        ),
        pytest.param(
            "Rwy 27, northwest departures (270-050) climb heading 274\u00b0 to 2000 before proceeding on course.",
            "VA h274 @2000 +OC [applies_to_courses@0]",
            id="course_sector-EVM-27",
        ),
        pytest.param(
            (
                "Rwys 21L/R, climb hdg 213\u00b0 to LUF 8 DME, then climb on a hdg between 183\u00b0 CW to 225\u00b0 from DER. "
                "Expect RADAR vectors on course from Luke RAPCON."
            ),
            "VD h213 LUF d8 RANGE 183-225CW [expect_radar_vectors]",
            id="expect_vectors_and_dme-LUF-21L",
        ),
    ],
)
def test_corpus_shape(text: str, expected: str) -> None:
    clause = odps.parse_clause(_runway(text), text, None, None)
    assert clause["status"] == "parsed", clause["unparsed"]
    assert _sig(clause) == expected


@pytest.mark.parametrize(
    ("text", "absent"),
    [
        pytest.param(
            (
                "Rwy 14, climb direct HDF VOR, then climbing right turn on hdg between 155\u00b0 CW to 181\u00b0. Max airspeed "
                "250K. Use caution when departing, rapid rising terrain within 3.5 NM southeast of March ARB."
            ),
            "referral",
            id="referral-RIV-14",
        ),
        pytest.param(
            "Rwy 9, turn right. All aircraft climb direct LIN VOR/DME. Cross LIN VOR/DME at or above 5000.",
            "sector_altitudes",
            id="sector_altitudes-E45-9",
        ),
        pytest.param("Diverse departures NA.", "heading_range", id="heading_range-EHM-ALL"),
        pytest.param("Rwy 31, climb heading 306\u00b0 to 1100 before turning right.", "climb_to", id="climb_to-MER-31"),
        pytest.param(
            (
                "Rwy 10, climbing left turn to 6000 via heading 310\u00b0 and ENI R-073 to ENI VORTAC before proceeding "
                "on course, or for climb in visual conditions: cross Lampson Fld at or above 4400 MSL before "
                "proceeding on course."
            ),
            "heading_range_alternatives",
            id="heading_range_alternatives-1O2-10",
        ),
        pytest.param("Rwy 18, climb heading 185\u00b0 and ILA R-151 to EMBER INT/ILA 48 DME before proceeding on course.", "VD", id="VD-O41-18"),
        pytest.param(
            "Rwys 32L/R, climb on heading 322\u00b0 to 700 then climbing right turn heading 140\u00b0 to 4700 before proceeding on course.",
            "runway_heading",
            id="runway_heading-NUQ-32L",
        ),
    ],
)
def test_rule_does_not_fire_on_a_neighbouring_shape(text: str, absent: str) -> None:
    """Non-examples: each text is close to a rule's shape but must not produce what that rule produces."""
    clause = odps.parse_clause(_runway(text), text, None, None)
    found = {key for note in clause["notes"] for key in note} | {leg["type"] for leg in clause["legs"]}
    found |= {field for field in ("referral", "heading_range") if clause[field]}
    assert absent not in found


def test_text_the_parser_cannot_read_is_kept_as_the_remainder() -> None:
    clause = odps.parse_clause(
        "19",
        (
            "Rwy 19, climb heading 194\u00b0 to 1400, then climbing right turn on 025\u00b0 course to DYO NDB, cross DYO "
            "NDB at or above 6000, if not at 6000, depart DYO NDB on bearing 325\u00b0 to 6000 before proceeding on course. "
            "For climb in visual condition: cross Rutland/Southern Vermont Rgnl airport at or above 4300 before proceeding "
            "on course. When executing VCOA, notify ATC prior to departure."
        ),
        None,
        None,
    )
    assert (clause["status"], clause["unparsed"]) == ("partial", "depart DYO NDB on bearing 325\u00b0")


def test_remainder_pattern_hides_numbers_and_idents() -> None:
    assert odps.remainder_pattern("cross ALDER at or above 4000") == "cross ID at or above N"


def test_vcoa_section_crossing_with_a_hyphenated_direction() -> None:
    vcoa = odps.parse_vcoa(
        "Obtain ATC approval for VCOA when requesting IFR clearance. Climb in visual conditions to cross "
        "Oroville Muni airport south-westbound at or above 1000, then direct ILA VORTAC before proceeding on "
        "course."
    )
    assert (vcoa["airport"], vcoa["at_or_above"]) == ("Oroville Muni", 1000)


def test_vcoa_section_crossing_direction_is_the_compass_word_of_the_head() -> None:
    """OVE's VCOA crosses "south-westbound" and VCB 20's "eastbound"; the head keeps the word as written."""
    ove = odps.parse_vcoa(
        "Obtain ATC approval for VCOA when requesting IFR clearance. Climb in visual conditions to cross "
        "Oroville Muni airport south-westbound at or above 1000, then direct ILA VORTAC before proceeding on "
        "course."
    )
    vcb = odps.parse_vcoa(
        "Rwy 20, obtain ATC approval for VCOA when requesting IFR clearance. Climb in visual conditions to cross "
        "Nut Tree airport eastbound at or above 1300 then climb to 2000 on SAC R-242 TO SAC VORTAC, proceed on course."
    )
    assert (ove["cross_direction"], vcb["cross_direction"]) == ("south-westbound", "eastbound")


def test_vcoa_section_without_a_compass_word_has_no_crossing_direction() -> None:
    """Non-example: CCR's head names no direction."""
    vcoa = odps.parse_vcoa(
        "All Rwys, obtain ATC approval for VCOA when requesting IFR clearance. Climb in visual conditions to cross "
        "Buchanan Fld airport at or above 3600 before proceeding on course."
    )
    assert vcoa["cross_direction"] is None


def test_vcoa_section_atc_approval_before_the_head_is_a_vcoa_note() -> None:
    vcoa = odps.parse_vcoa(
        "All Rwys, obtain ATC approval for VCOA when requesting IFR clearance. Climb in visual conditions to cross "
        "Buchanan Fld airport at or above 3600 before proceeding on course."
    )
    assert vcoa["notes"] == [{"vcoa_atc_approval": True}]


def test_vcoa_section_atc_approval_for_climb_in_visual_conditions_is_a_vcoa_note() -> None:
    vcoa = odps.parse_vcoa(
        "Obtain ATC approval for climb in visual conditions when requesting IFR clearance. Climb in visual conditions "
        "to cross Monterey Rgnl at or above 1800, then on SNS VORTAC R-231 to SNS VORTAC. Climb in SNS holding pattern "
        "(hold W, LT, 084\u00b0 inbound) to cross SNS VORTAC at or above MEA/MCA for route of flight."
    )
    assert vcoa["notes"][0] == {"vcoa_atc_approval": True}


# --- VCOA minimums in the takeoff-minimums text ---------------------------------------------------------------
# Texts copied from the cycle 2612 extractor output of SW-2 (MER, MRY, OVE) and SW-4 (TVL).

MER_TAKEOFF_MINIMUMS = "Rwy 13, std w/min climb of 250\u2019 per NM to 2500 or 2200-3 for climb in visual conditions."
MRY_TAKEOFF_MINIMUMS = (
    "Rwy 10L, std w/min climb of 449\u2019 per NM to 1800, or 1700-2\u00bd for climb in visual conditions. Rwy 10R, std w/min "
    "climb of 459\u2019 per NM to 1800, or 1700-2\u00bd for climb in visual conditions. Rwy 28L, std w/min climb of 218\u2019 per "
    "NM to 3300, or 1700-2\u00bd for climb in visual conditions. Rwy 28R, std w/min climb of 205\u2019 per NM to 3300, or "
    "1700-2\u00bd for climb in visual conditions."
)
OVE_TAKEOFF_MINIMUMS = (
    "Rwy 2, std w/min climb of 280\u2019 per NM to 1500, or 1000-2\u00bd for VCOA. Rwy 31, 300-1\u215d or std w/min climb of 245\u2019 per NM to 600."
)
TVL_TAKEOFF_MINIMUMS = (
    "Rwy 18, std w/min climb of 810\u2019 per NM to 10800, or alternatively, 1600-3 w/min climb of 765\u2019 per NM to 10800, "
    "or 5100-5 for VCOA. Rwy 36, 300-1\u215c or std w/min climb of 755\u2019 per NM to 6500."
)


@pytest.mark.parametrize(
    ("text", "runway", "minimums"),
    [
        pytest.param(MER_TAKEOFF_MINIMUMS, "13", {"ceiling_ft": 2200, "visibility_sm": 3}, id="climb_in_visual_conditions-MER-13"),
        pytest.param(MRY_TAKEOFF_MINIMUMS, "10L", {"ceiling_ft": 1700, "visibility_sm": 2.5}, id="half_mile-MRY-10L"),
        pytest.param(MRY_TAKEOFF_MINIMUMS, "28R", {"ceiling_ft": 1700, "visibility_sm": 2.5}, id="half_mile-MRY-28R"),
        pytest.param(OVE_TAKEOFF_MINIMUMS, "2", {"ceiling_ft": 1000, "visibility_sm": 2.5}, id="for_vcoa-OVE-2"),
        pytest.param(OVE_TAKEOFF_MINIMUMS, "31", None, id="none_published-OVE-31"),
        pytest.param(OVE_TAKEOFF_MINIMUMS, "13", None, id="runway_not_named-OVE-13"),
        pytest.param(TVL_TAKEOFF_MINIMUMS, "18", {"ceiling_ft": 5100, "visibility_sm": 5}, id="not_the_alternative-TVL-18"),
    ],
)
def test_vcoa_minimums_come_from_the_runway_takeoff_minimums(text: str, runway: str, minimums: dict[str, Any] | None) -> None:
    by_runway = odps.vcoa_minimums_by_runway(text)
    assert (by_runway.get(runway) or by_runway.get("ALL")) == minimums


# The NAS VCOA minimums wording besides the hyphenated form: cycle 2612 extracts of NE-1 (ORE, M57, BML), NE-3 (JFZ),
# NE-4 (08N, IPT, 12V, W99), SC-2 (INJ), EC-3 (CMY), SW-1 (LMO), SC-4 (VKS) and NW-1 (SHN).

TAKEOFF_MINIMUMS_ORE = (
    "Rwy 1, std w/min climb of 325\u2019 per NM to 1800 or 1300-2\u00bd for climb in visual conditions. Rwy 14, "
    "400-1\u00bd w/min climb of 270\u2019 per NM to 1800 or std w/min climb of 500\u2019 per NM to 1200 or 1300-2 \u00bd "
    "for climb in visual conditions. Rwy 19, 300-1\u00be or std w/min climb of 240\u2019 per NM to 900. Rwy 32, 400-2 "
    "\u00bc w/min climb of 265\u2019 per NM to 1700 or std w/min climb of 340\u2019 per NM to 1700 or 1300-2 \u00bd for "
    "climb in visual conditions."
)
TAKEOFF_MINIMUMS_JFZ = (
    "Rwy 7, std w/min climb of 630\u2019 per NM to 3200 or 300-1\u00bd w/min climb of 235\u2019 per NM to 5000 or "
    "2000-2\u00bd for climb in visual conditions. Rwy 25, std w/min climb of 713\u2019 per NM to 2900 or 300-1 w/min climb "
    "of 220\u2019 per NM to 5000 or 2000-2 \u00bd for climb in visual conditions."
)
TAKEOFF_MINIMUMS_08N = (
    "Rwy 7, 500-3 w/min climb of 231\u2019 per NM to 1200 or 1500-2 \u00bd for climb in visual conditions. Rwy 25, "
    "800-3 w/min climb of 370\u2019 per NM to 1600 or 1500-2 \u00bd for climb in visual conditions."
)
TAKEOFF_MINIMUMS_INJ = "Rwy 16, 600-3 or std w/min climb of 250\u2019 per NM to 1500, or 1100-2 \u00bd for climb in visual conditions."
TAKEOFF_MINIMUMS_M57 = (
    "Rwy 6, std w/min climb of 442\u2019 per NM to 4700 or 2600- 2\u00bd for climb in visual conditions. Rwy 24, std "
    "w/min climb of 300\u2019 per NM to 3900 or 2600-2\u00bd for climb in visual conditions."
)
TAKEOFF_MINIMUMS_CMY = (
    "Rwy 1, 400-1\u00bd. Rwy 19, 500-2\u00be w/min climb of 217\u2019 per NM to 1800 or std w/min climb of 425\u2019 per "
    "NM to 1500, or 1100-2\u00bd, for climb in visual conditions."
)
TAKEOFF_MINIMUMS_LMO = "Rwy 29, std w/min climb of 370\u2019 per NM to 7000 or 7300 and 3 for VCOA."
TAKEOFF_MINIMUMS_VKS = (
    "Rwy 1, std w/min climb of 290\u2019 per NM to 800 or 900 2-1/2 for VCOA. Rwy 19, 300-2 or std w/min climb of 425\u2019 per NM to 400."
)
TAKEOFF_MINIMUMS_IPT = (
    "Rwy 9, std w/min climb of 300\u2019 per NM to 1500 or 2800-3 VCOA. Rwy 12, std w/min climb of 475\u2019 per NM to "
    "1000 or 2800-3 VCOA. Rwy 27, std w/min climb of 470\u2019 per NM to 1000 or 2800-3 VCOA. Rwy 30, std w/min climb "
    "of 375\u2019 per NM to 1500 or 2800-3 VCOA."
)
TAKEOFF_MINIMUMS_12V = "Rwys 7, 25, 1900-3 climb in visual conditions."
TAKEOFF_MINIMUMS_BML = (
    "Rwy 18, 300-1\u00bc w/min climb of 380\u2019 per NM to 7700 or std w/min climb of 447\u2019 per NM to 6700 or 3400-3 "
    "or VCOA. Rwy 36, std w/min climb of 311\u2019 per NM to 4200 or 3400-3 for VCOA."
)
TAKEOFF_MINIMUMS_W99 = "Rwys 13, 31, 2400-3 for climb in visual condition."
TAKEOFF_MINIMUMS_SHN = (
    "Rwy 5, std w/min climb of 312\u2019 per NM to 4000, or 1500-2\u00bd for a climb in visual conditions. Rwy 23, std "
    "w/min climb of 414\u2019 per NM to 4000, or 1500-2\u00bd for a climb in visual conditions."
)


@pytest.mark.parametrize(
    ("text", "runway", "minimums"),
    [
        pytest.param(TAKEOFF_MINIMUMS_ORE, "14", {"ceiling_ft": 1300, "visibility_sm": 2.5}, id="ORE-14"),
        pytest.param(TAKEOFF_MINIMUMS_ORE, "32", {"ceiling_ft": 1300, "visibility_sm": 2.5}, id="ORE-32"),
        pytest.param(TAKEOFF_MINIMUMS_JFZ, "25", {"ceiling_ft": 2000, "visibility_sm": 2.5}, id="JFZ-25"),
        pytest.param(TAKEOFF_MINIMUMS_08N, "7", {"ceiling_ft": 1500, "visibility_sm": 2.5}, id="08N-7"),
        pytest.param(TAKEOFF_MINIMUMS_08N, "25", {"ceiling_ft": 1500, "visibility_sm": 2.5}, id="08N-25"),
        pytest.param(TAKEOFF_MINIMUMS_INJ, "16", {"ceiling_ft": 1100, "visibility_sm": 2.5}, id="INJ-16"),
    ],
)
def test_vcoa_minimums_with_a_space_before_the_glyph_fraction(text: str, runway: str, minimums: dict[str, Any]) -> None:
    assert odps.vcoa_minimums_by_runway(text).get(runway) == minimums


@pytest.mark.parametrize(
    ("runway", "minimums"),
    [
        pytest.param("6", {"ceiling_ft": 2600, "visibility_sm": 2.5}, id="M57-6"),
        pytest.param("24", {"ceiling_ft": 2600, "visibility_sm": 2.5}, id="M57-24"),
    ],
)
def test_vcoa_minimums_with_a_space_after_the_hyphen(runway: str, minimums: dict[str, Any]) -> None:
    assert odps.vcoa_minimums_by_runway(TAKEOFF_MINIMUMS_M57).get(runway) == minimums


def test_vcoa_minimums_with_a_comma_before_for() -> None:
    assert odps.vcoa_minimums_by_runway(TAKEOFF_MINIMUMS_CMY).get("19") == {"ceiling_ft": 1100, "visibility_sm": 2.5}


def test_vcoa_minimums_with_and_for_the_hyphen() -> None:
    assert odps.vcoa_minimums_by_runway(TAKEOFF_MINIMUMS_LMO).get("29") == {"ceiling_ft": 7300, "visibility_sm": 3}


def test_vcoa_minimums_with_a_hyphenated_slash_fraction() -> None:
    assert odps.vcoa_minimums_by_runway(TAKEOFF_MINIMUMS_VKS).get("1") == {"ceiling_ft": 900, "visibility_sm": 2.5}


@pytest.mark.parametrize(
    ("text", "runway", "minimums"),
    [
        pytest.param(TAKEOFF_MINIMUMS_IPT, "9", {"ceiling_ft": 2800, "visibility_sm": 3}, id="IPT-9"),
        pytest.param(TAKEOFF_MINIMUMS_IPT, "12", {"ceiling_ft": 2800, "visibility_sm": 3}, id="IPT-12"),
        pytest.param(TAKEOFF_MINIMUMS_IPT, "27", {"ceiling_ft": 2800, "visibility_sm": 3}, id="IPT-27"),
        pytest.param(TAKEOFF_MINIMUMS_IPT, "30", {"ceiling_ft": 2800, "visibility_sm": 3}, id="IPT-30"),
        pytest.param(TAKEOFF_MINIMUMS_12V, "7", {"ceiling_ft": 1900, "visibility_sm": 3}, id="12V-7"),
        pytest.param(TAKEOFF_MINIMUMS_12V, "25", {"ceiling_ft": 1900, "visibility_sm": 3}, id="12V-25"),
    ],
)
def test_vcoa_minimums_without_for(text: str, runway: str, minimums: dict[str, Any]) -> None:
    assert odps.vcoa_minimums_by_runway(text).get(runway) == minimums


@pytest.mark.parametrize(
    ("runway", "minimums"),
    [
        pytest.param("18", {"ceiling_ft": 3400, "visibility_sm": 3}, id="BML-18"),
        pytest.param("36", {"ceiling_ft": 3400, "visibility_sm": 3}, id="BML-36"),
    ],
)
def test_vcoa_minimums_with_or_vcoa(runway: str, minimums: dict[str, Any]) -> None:
    assert odps.vcoa_minimums_by_runway(TAKEOFF_MINIMUMS_BML).get(runway) == minimums


@pytest.mark.parametrize("runway", ["13", "31"])
def test_vcoa_minimums_with_singular_condition(runway: str) -> None:
    assert odps.vcoa_minimums_by_runway(TAKEOFF_MINIMUMS_W99).get(runway) == {"ceiling_ft": 2400, "visibility_sm": 3}


@pytest.mark.parametrize("runway", ["5", "23"])
def test_vcoa_minimums_with_for_a_climb(runway: str) -> None:
    assert odps.vcoa_minimums_by_runway(TAKEOFF_MINIMUMS_SHN).get(runway) == {"ceiling_ft": 1500, "visibility_sm": 2.5}


# --- a fix at the crossing of two radials --------------------------------------------------------

RNM_9 = (
    "Rwy 9, climb via heading 088\u00b0 to 4000, then climbing left turn via heading 330\u00b0 and JLI VORTAC "
    "R-263/OCN VORTAC R-083 to ROBNN INT before proceeding on course, or for climb in visual conditions, cross Ramona "
    "airport at or above 5000 before proceeding on course. When executing VCOA, notify ATC prior to departure."
)


def test_two_radials_crossing_at_a_fix_flies_the_first_radial_to_the_fix() -> None:
    clause = odps.parse_clause("9", RNM_9, None, None)
    assert clause["status"] == "parsed", clause["unparsed"]
    assert _compact(clause["legs"]) == [
        {"type": "VA", "heading": 88, "altitude": _alt(4000)},
        {"type": "VI", "turn": "L", "heading": 330},
        {"type": "CF", "course": 263, "fix": {"ident": "ROBNN"}, "navaid": "JLI", "radial": 263},
    ]


# --- alternatives and takeoff-minimum notes ---------------------------------------------------------------------
# Texts copied from the cycle 2612 extractor output of AK-1 (BIG, CDB, YAK, 7KA), NE-1 (DDH) and NE-3 (NHK).

BIG_19 = (
    "Rwys 19, 29, climbing right turn via hdg 332\u00b0 and BIG VORTAC R-287 to 3500, thence... ...for V444 westbound "
    "departures continue on course, all others turn right direct BIG VORTAC or DJN NDB and proceed via airway "
    "radials/bearings on course."
)
CDB_TAIL = (
    " ...aircraft eastbound on G12 continue climb in ELF NDB holding pattern (hold Northwest, left turn, 148\u00b0 inbound) "
    "to 5000 before proceeding on course. All other aircraft continue climb on course to MEA or assigned altitude."
)
CDB_8 = (
    "Rwy 8, climb to 1000 on heading 083\u00b0 then climbing left turn on course 280\u00b0 to ELF NDB or to intercept CDB "
    "VORTAC R-090 to CDB VORTAC, thence..." + CDB_TAIL
)
CDB_15 = (
    "Rwy 15, climb to 1000 on heading 146\u00b0 then climbing left turn on course 315\u00b0 to ELF NDB or to intercept CDB "
    "VORTAC R-135 to CDB VORTAC, thence..." + CDB_TAIL
)
CDB_26 = "Rwy 26, climbing right turn direct ELF NDB or CDB VORTAC, thence\u2026" + CDB_TAIL
YAK_2 = (
    "Rwys 2, 11, 20, 29, all aircraft climb to airway MEA for direction of flight direct YAK VOR/DME or OCC NDB, continue "
    "climb to MEA via assigned airway."
)


@pytest.mark.parametrize(
    ("text", "fix", "alternatives"),
    [
        pytest.param(BIG_19, "BIG", ["DJN"], id="BIG-19"),
        pytest.param(CDB_26, "ELF", ["CDB"], id="CDB-26"),
        pytest.param(YAK_2, "YAK", ["OCC"], id="YAK-2"),
    ],
)
def test_direct_fix_or_fix_flies_the_first_and_notes_the_rest(text: str, fix: str, alternatives: list[str]) -> None:
    clause = odps.parse_clause(_runway(text), text, None, None)
    direct = [leg for leg in clause["legs"] if leg["type"] == "DF"]
    assert [leg["fix"]["ident"] for leg in direct] == [fix]
    assert {"alternative_fixes": alternatives} in clause["notes"]
    assert " or " not in f" {clause['unparsed']} "


@pytest.mark.parametrize(
    ("text", "alternative"), [(CDB_8, "to intercept CDB VORTAC R-090 to CDB VORTAC"), (CDB_15, "to intercept CDB VORTAC R-135 to CDB VORTAC")]
)
def test_or_to_intercept_after_a_fix_is_an_alternative_route(text: str, alternative: str) -> None:
    """CDB is the one airport; "<leg> to FIX or <route>" is the FAA's wording for a second way to the same point."""
    clause = odps.parse_clause(_runway(text), text, None, None)
    assert {"alternative": alternative} in clause["notes"]
    assert not any("alternative_fixes" in note for note in clause["notes"])
    assert [leg["fix"]["ident"] for leg in clause["legs"] if leg["type"] == "CF"][:1] == ["ELF"]
    assert "CDB" not in clause["unparsed"]


def test_or_closing_a_clause_points_to_the_next_clause_of_the_runway() -> None:
    """7KA is the one airport whose "or..." ends a clause; at DDH and HII the alternative follows in the same clause."""
    text = "Rwy 13, climbing right turn heading 146\u00b0 and JOH R-338 to JOH VOR/DME before proceeding on course or..."
    clause = odps.parse_clause("13", text, None, None)
    assert clause["status"] == "parsed", clause["unparsed"]
    assert _sig(clause) == "VI(R) h146 | CF c158 JOHR338 >JOH +OC [or_next_clause]"


def test_or_before_a_shared_vcoa_tail_is_not_a_next_clause() -> None:
    """Non-example: DDH's "or......for climb in visual conditions" is the VCOA in the same clause."""
    text = (
        "Rwy 13, climbing left turn direct CAM VOR/DME, continue climb-in-hold (North, right turns, 160\u00b0 inbound) to 4400 "
        "before proceeding on course or... ...for climb in visual conditions: cross William H Morse State airport at or above "
        "3300 before proceeding on course. When executing VCOA, notify ATC prior to departure."
    )
    clause = odps.parse_clause("13", text, None, None)
    assert clause["status"] == "parsed", clause["unparsed"]
    assert clause["vcoa"] is not None
    assert not any("or_next_clause" in note for note in clause["notes"])


def test_takeoff_minimums_from_the_extractor_are_a_note() -> None:
    minimums = (
        "std w/min climb of 214\u2019/NM to 500 or 300-1\u00bd; Alternatively, with std takeoff mins and a std 200\u2019/NM "
        "climb gradient takeoff must occur no later than 1400\u2019 prior to DER"
    )
    record = {
        "ident": "NHK",
        "icao": "KNHK",
        "referral": None,
        "departure_by_runway": {"24": [{"text": "Rwy 24,", "takeoff_minimums": minimums}]},
        "sections": {"vcoa": None},
    }
    (clause,) = odps.parse_airport(record)
    assert (clause["runway"], clause["status"], clause["legs"], clause["notes"]) == ("24", "parsed", [], [{"takeoff_minimums": minimums}])


def test_a_runway_with_two_clauses_gives_two_clause_records() -> None:
    record = {
        "ident": "SIV",
        "icao": "KSIV",
        "referral": None,
        "departure_by_runway": {
            "18": [
                {"text": "Rwy 18, climb runway heading to 1500 before turning west on course.", "takeoff_minimums": None},
                {"text": "Rwys 18, 36, climb runway heading to 1800 before turning east on course.", "takeoff_minimums": None},
            ]
        },
        "sections": {"vcoa": None},
    }
    clauses = odps.parse_airport(record)
    assert [(clause["runway"], clause["status"], clause["legs"][0]["altitude"]["at_or_above"]) for clause in clauses] == [
        ("18", "parsed", 1500),
        ("18", "parsed", 1800),
    ]


# --- the remainder of PC-1, SW-1, SW-3 and AK-1, and the NAS shapes it shares ------------------------------------
# Texts copied from the cycle 2612 extractor output. A rule with one airport says why its shape is general in README.md.


@pytest.mark.parametrize(
    ("text", "expected"),
    [
        pytest.param(
            (
                "Rwys 12, 17, 26, climbing right turn heading 300\u00b0 to 4000. Thence... Westbound aircraft intercept V248 "
                "until reaching 4000, then proceed on course. Eastbound aircraft intercept V248 upon reaching 4000 turn right "
                "direct EHF VORTAC, then proceed on course."
            ),
            "VA(R) h300 @4000 | CA @4000 | CA @4000 | DF(R) >EHF +OC [branch@1,branch@2,intercept_airway]",
            id="branch-MIT-12",
        ),
        pytest.param(
            (
                "Rwy 35, eastbound climb on heading 354\u00b0 to intercept MUE R-246 for assigned route; northwest bound climb "
                "heading 354\u00b0 to 500 then climbing left turn to assigned route."
            ),
            "VI h354 | FM c66 MUER246 | VA h354 @500 +OC [branch@0,branch@2,turn_on_course]",
            id="branch-KOA-35",
        ),
        pytest.param(
            (
                "Rwy 6, turn left. All aircraft climb direct GUP VORTAC. Departures via GUP R-190 CW R-242 climb on course. "
                "Departures via GUP R-243 CW R-189 climb in GUP holding pattern (SW, right turns, 047\u00b0 inbound) to cross "
                "GUP at or above 9000."
            ),
            "DF(L) >GUP | HA >GUP hold47R @9000 [branch@1,on_course_when@1]",
            id="branch-GUP-6",
        ),
        pytest.param(
            ("Rwy 9, climb heading 092\u00b0 to intercept SAF R-354. Northbound climbing to 11000 on V83. Southbound climbing to 9000 on V83."),
            "VI h92 | FM c354 SAFR354 [airway,branch@2]",
            id="branch-LAM-9",
        ),
        pytest.param(
            (
                "Rwy 26, climb heading 258\u00b0 to 1550, then join PXR R-260 (V16) westbound, climb to 5000. Westbound "
                "departures continue climb on PXR R-260. All others, climbing right turn direct PXR VORTAC."
            ),
            "VA h258 @1550 | CA c260 PXRR260 @5000 | FM c260 PXRR260 | DF(R) >PXR [airway,branch@2,branch@3,intercept_after@1]",
            id="branch-PHX-26",
        ),
        pytest.param(
            (
                "Takeoff Eastbound, fly heading 060\u00b0 until 800, then as assigned by ATC. Takeoff Westbound, fly heading "
                "240\u00b0 until 800, then as assigned by ATC."
            ),
            "VA h60 @800 | VA h240 @800 [branch@0,branch@1,then_as_assigned_by_atc]",
            id="branch-SXS-ALL",
        ),
        pytest.param(
            (
                "Rwys 8, 26, 35, turn right direct TNP VORTAC. Eastbound on V264 continue climb on course. All others climb in "
                "TNP holding pattern (E, left turns, 255\u00b0 inbound) to cross TNP VORTAC at or above 6000 before proceeding "
                "on course. Northeast bound on V514-538 cross TNP VORTAC at or above 7900."
            ),
            "DF(R) >TNP | HA >TNP hold255L @6000 | HA >TNP hold255L @7900 [branch@1,branch@2,on_course_when@1]",
            id="branch_cross-TNP-8",
        ),
        pytest.param(
            "Rwy 4, climbing right turn direct DMN VORTAC; then on assigned route.",
            "DF(R) >DMN +OC",
            id="assigned_route-DMN-4",
        ),
        pytest.param(
            (
                "All Rwys if not at MEA/MCA at TRM VORTAC, climb in TRM holding pattern (hold E, right turns, 289\u00b0 "
                "inbound) until reaching MEA/MCA for assigned route of flight. When executing VCOA, notify ATC prior to "
                "departure."
            ),
            "HA >TRM hold289R @MEA/MCA +OC [conditional,vcoa_notify_atc]",
            id="assigned_route-PSP-ALL",
        ),
        pytest.param(
            (
                "Rwys 13, 31, climbing right turn heading 218\u00b0 to 9700 to intercept CPN VOR/DME R-339 to CPN VOR/DME and "
                "hold, continue climb-in-hold (hold north, left turn, 166\u00b0 inbound) to cross CPN VOR/DME at or above MEA "
                "of intended route before proceeding on course, or for climb in visual conditions cross Deer Lodge-City-County "
                "airport at or above 6800 then proceed on CPN R-339 to CPN VOR/DME, continue climb-in-hold (hold north, left "
                "turn, 166\u00b0 inbound) to cross CPN VOR/DME at or above MEA of intended route before proceeding on course. "
                "When executing VCOA, notify ATC prior to departure."
            ),
            (
                "VA(R) h218 @9700 | CF c159 CPNR339 >CPN | HA >CPN hold166L @MEA +OC VCOA@6800{CF c159 CPNR339 >CPN | "
                "HA >CPN hold166L @MEA}+OC<vcoa_notify_atc> [intercept_after@1]"
            ),
            id="intended_route-38S-13",
        ),
        pytest.param(
            "Rwy 6, climb on hdg between 246\u00b0 CW 001\u00b0 from DER, maintain ATC assigned altitude.",
            "RANGE 246-1CW [climb_to]",
            id="assigned_altitude-EDF-6",
        ),
        pytest.param(
            ("Rwy 27: climb hdg 271\u00b0 to join UPP VORTAC R-154 to UPP, climb and maintain at or above 8000 before proceeding on course."),
            "VI h271 | CF c334 UPPR154 >UPP @8000 +OC",
            id="maintain_at_or_above-BSF-27",
        ),
        pytest.param(
            ("Rwy 8, climb via heading 080\u00b0. All aircraft, intercept LAA R-238 (V210) to LAA VOR/DME. When at or above 8000 proceed on course."),
            "VI h80 | CF c58 LAAR238 >LAA @8000 +OC [airway]",
            id="when_at_or_above-LHX-8",
        ),
        pytest.param(
            ("Rwy 17, climbing left turn on heading 123\u00b0 to at or above MEA for direction of flight before proceeding on course."),
            "VA(L) h123 @MEA +OC",
            id="to_at_or_above-LLJ-17",
        ),
        pytest.param(
            (
                "Rwy 11, climbing left turn heading 022\u00b0 to intercept GLL VOR/DME R-221 to 7000\u2026 \u2026all aircraft "
                "proceed on GLL VOR/DME R-221 to GLL VOR/DME. Cross GLL VOR/DME at or above the MEA/MCA for the route of "
                "flight."
            ),
            "VI(L) h22 | CF c41 GLLR221 >GLL @7000 +OC [cross]",
            id="cross-LMO-11",
        ),
        pytest.param(
            (
                "Rwy 2, climbing left turn; All aircraft, climb direct GLJ VOR, then continue climb to airway MEA via GLJ R-300 "
                "to intercept MQO R-137 to MQO VORTAC. Cross MQO VORTAC at or above MEA/MCA for assigned route of flight."
            ),
            "DF(L) >GLJ | CI c300 GLJR300 | CF c317 MQOR137 >MQO @MEA +OC [cross]",
            id="cross-SMX-2",
        ),
        pytest.param(
            (
                "Rwy 7, climbing left turn to BGQ VORTAC, thence..., or for climb in visual conditions cross Big Lake airport "
                "at or above 900 then proceed direct BGQ VORTAC, thence... ...climb in BGQ VORTAC holding pattern (hold S, left "
                "turn, 356\u00b0 inbound) to MCA/MEA for route of flight."
            ),
            "DF(L) >BGQ | HA >BGQ hold356L @MEA/MCA +OC VCOA@900{DF >BGQ | HA >BGQ hold356L @MEA/MCA}+OC",
            id="turn_to_fix-BGQ-7",
        ),
        pytest.param(
            (
                "Rwy 18, climbing left/right turn direct LAA VOR/DME, thence... Aircraft departing LAA R-048 CW R-118 climb on "
                "course. All others continue climb in LAA holding pattern (north, right turns, 169\u00b0 inbound) to 6000 "
                "before proceeding on course."
            ),
            "DF >LAA | HA >LAA hold169R @6000 +OC [branch@1,on_course_when@1,turn_either]",
            id="turn_either-LAA-18",
        ),
        pytest.param(
            "Rwys 2, 14, turn left/right.",
            "[turn_either]",
            id="turn_either-LVS-2",
        ),
        pytest.param(
            "Rwy 5, left turn.",
            "+OC [turn_on_course]",
            id="bare_turn-TTK-5",
        ),
        pytest.param(
            "Rwy 15, turn right;",
            "+OC [turn_on_course]",
            id="bare_turn-EIK-15",
        ),
        pytest.param(
            (
                "Rwy 4, climbing left turn to intercept TAS VORTAC R-100 to TAS VORTAC. Do not exceed 240K until TAS VORTAC. "
                "thence... ...climb in TAS VORTAC holding pattern (hold S, right turn, 353\u00b0 inbound) expect further "
                "clearance to 11700 before proceeding enroute."
            ),
            "CF(L) c280 TASR100 >TAS spd240 | HA >TAS hold353R @11700 +OC [expect_further_clearance,speed_max_kias,until]",
            id="expect_further_clearance-SKX-4",
        ),
        pytest.param(
            (
                "Rwys 2, 10, 33, climbing right turn direct SAF VORTAC, thence\u2026 ...continue climb in SAF VORTAC holding "
                "pattern (hold se, right turns, 332\u00b0 inbound) to cross SAF VORTAC at or above airway MEA/MCA for direction "
                "of flight. Pilots shall notify SAF Air Traffic Control Tower or Albuquerque Air Route Traffic Control Center "
                "prior to flying this departure procedure."
            ),
            "DF(R) >SAF | HA >SAF hold332R @MEA/MCA +OC [notify]",
            id="notify-SAF-2",
        ),
        pytest.param(
            (
                "Rwy 23, climb on course 234\u00b0 to ADK NDB/DME to 4600, then climbing left turn direct ADK NDB/DME to 5600, "
                "continue climb in ADK NDB holding pattern (hold northeast, right turns, 234\u00b0 inbound) to cross ADK "
                "NDB/DME at or above MEA/MCA for route of flight."
            ),
            "CF c234 >ADK @4600 | DF(L) >ADK @5600 | HA >ADK hold234R @MEA/MCA +OC",
            id="on_course_degrees-ADK-23",
        ),
        pytest.param(
            (
                "Rwy 3, diverse departures authorized 220\u00b0 to 270\u00b0 CW. Right turns on departure NA. Turn left to "
                "assigned hdg within 3 DME of NTD TACAN. Do not exceed 300K until established on assigned hdg."
            ),
            "RANGE 220-270CW [assigned_heading,diverse_departure,speed_max_kias,turn_not_authorised,until]",
            id="assigned_heading-NTD-3",
        ),
        pytest.param(
            (
                "Rwy 11, diverse departures authorized 131\u00b0 CW 184\u00b0. Make immediate right turn to assigned heading "
                "within 1.4 DME of NZY TACAN to avoid over flying the city of Coronado."
            ),
            "RANGE 131-184CW [assigned_heading,avoid,diverse_departure]",
            id="assigned_heading-NZY-11",
        ),
        pytest.param(
            "Rwy 10L, climb heading 102\u00b0 to 4600, then on assigned heading.",
            "VA h102 @4600 [assigned_heading]",
            id="assigned_heading-BIL-10L",
        ),
        pytest.param(
            "Rwy 4, diverse departures authorized 045\u00b0 CW 224\u00b0. Right turn to departure heading only.",
            "RANGE 45-224CW [assigned_heading,diverse_departure]",
            id="assigned_heading-NBG-4",
        ),
        pytest.param(
            (
                "Rwy 12, climb heading 119\u00b0 to 2500 then proceed on a heading between 304\u00b0 CW to 248\u00b0 from DER "
                "to avoid R-7105 and unmarked tethered balloon up to 15000 MSL."
            ),
            "VA h119 @2500 RANGE 304-248CW [avoid]",
            id="avoid-PSE-12",
        ),
        pytest.param(
            (
                "Rwy 14, climb direct HDF VOR, then climbing right turn on hdg between 155\u00b0 CW to 181\u00b0. Max airspeed "
                "250K. Use caution when departing, rapid rising terrain within 3.5 NM southeast of March ARB."
            ),
            "DF >HDF spd250 RANGE 155-181CW(R) [caution,speed_max_kias,until]",
            id="caution_decimal-RIV-14",
        ),
        pytest.param(
            (
                "Rwy 5, climbing left turn on heading 269\u00b0 and DSD R-047 to DSD VORTAC, thence\u2026 ...climb in DSD "
                "VORTAC holding pattern (hold north, right turn,168\u00b0 inbound) to cross DSD VORTAC at or above MEA/MCA for "
                "route of flight before proceeding on course."
            ),
            "VI(L) h269 | CF c227 DSDR47 >DSD | HA >DSD hold168R @MEA/MCA +OC",
            id="hold_detail-RDM-5",
        ),
        pytest.param(
            (
                "Rwy 10, climbing left turn direct GMA NDB thence... or for climb in visual conditions, cross Mount Washington "
                "Rgnl airport at or above 4000\u2019 MSL, then on course 250\u00b0 to GMA NDB, thence... ...climb in GMA NDB "
                "holding pattern (hold West, left turns, 104\u00b0 bearing inbound) to cross GMA NDB at or above 5500\u2019 MSL "
                "before proceeding on course."
            ),
            "DF(L) >GMA | HA >GMA hold104L @5500 +OC VCOA@4000{CF c250 >GMA | HA >GMA hold104L @5500}+OC",
            id="hold_detail-HIE-10",
        ),
        pytest.param(
            (
                "Rwy 17, climbing right turn, thence... or for climb in visual conditions cross Aurora State airport at or "
                "above 1500 thence... ...aircraft departing on V23 intercept BTG R-175 and climb on course. All others proceed "
                "direct UBG VOR/DME and hold (hold South, left turns, 003\u00b0 lnbound) continue climb in hold to cross UBG "
                "VOR/DME at or above MEA for direction of flight before proceeding on course."
            ),
            (
                "FM(R) c175 BTGR175 | DF(R) >UBG | HA >UBG hold3L @MEA +OC VCOA@1500{FM c175 BTGR175 | DF >UBG | "
                "HA >UBG hold3L @MEA}+OC<branch@0,branch@1> [branch@0,branch@1]"
            ),
            id="hold_detail-UAO-17",
        ),
        pytest.param(
            (
                "Rwy 15L, climb on heading 154\u00b0 to 2800, then climbing left turn direct GKN VOR/DME, thence... ...climb in "
                "holding pattern (GKN VOR/DME hold northwest, right turn, 113\u00b0 inbound), to cross GKN VOR/DME at or above "
                "MEA for route of flight."
            ),
            "VA h154 @2800 | DF(L) >GKN | HA >GKN hold113R @MEA +OC",
            id="hold_detail-GKN-15L",
        ),
        pytest.param(
            (
                "Rwys 17, 21, climbing right turn heading 325\u00b0, thence... ...all aircraft climb via VCV VOR/DME R-269 to "
                "ETHER INT. Continue climb in ETHER holding pattern (NE PMD VORTAC, left turn, 247\u00b0 inbound) to MEA for "
                "direction of flight."
            ),
            "VI(R) h325 | CF c269 VCVR269 >ETHER | HA >ETHER hold247L @MEA +OC",
            id="hold_detail-VCV-17",
        ),
        pytest.param(
            (
                "Rwy 3, climb heading 031\u00b0 to 1400 then climbing right turn heading 282\u00b0 to intercept GAL VOR/DME-072 "
                "to GAL VOR/DME, or for climb in visual conditions cross Ruby at or above 2400 before proceeding on course."
            ),
            "VA h31 @1400 | VI(R) h282 | CF c252 GALR72 >GAL +OC VCOA@2400+OC",
            id="radial_after_navaid-RBY-3",
        ),
        pytest.param(
            "Rwy 25, climb heading of 249\u00b0 to 1700 before turning right.",
            "VA h249 @1700 +OC [turn_on_course]",
            id="heading_of-02G-25",
        ),
        pytest.param(
            "See EBSIH DEPARTURE.",
            "REF EBSIH",
            id="see_referral-9A3-ALL",
        ),
        pytest.param(
            "See ASTORIA DEPARTURE.",
            "REF ASTORIA",
            id="see_referral-AST-ALL",
        ),
        pytest.param(
            (
                "Rwy 2, climb heading 024\u00b0 to 3500 before proceeding on course or for climb in visual conditions, cross "
                "Caledonia County airport at or above 3600. When executing the VCOA, notify ATC prior to departure."
            ),
            "VA h24 @3500 +OC VCOA@3600<vcoa_notify_atc>",
            id="vcoa_notify-CDA-2",
        ),
        pytest.param(
            "Rwy 11, obtain ATC approval when requesting IFR clearance.",
            "[vcoa_atc_approval]",
            id="vcoa_approval-7W6-11",
        ),
        pytest.param(
            (
                "Rwy 6, obtain ATC approval for VOCA when requesting IFR clearance. Climb in visual conditions to cross "
                "Shreveport Rgnl airport at or above 1000 before proceeding on course"
            ),
            "VCOA@1000+OC [vcoa_atc_approval]",
            id="vcoa_approval-SHV-6",
        ),
        pytest.param(
            "Rwy 5, climb on heading 051\u00b0 to 1500 before right turn.",
            "VA h51 @1500 +OC [turn_on_course]",
            id="before_turn-15J-5",
        ),
        pytest.param(
            "Rwy 13, climb to 1500 prior to left turn.",
            "VA @1500 +OC [runway_heading,turn_on_course]",
            id="before_turn-DRT-13",
        ),
        pytest.param(
            "Rwys 1, 19, climb runway heading to 1000 prior to turn.",
            "VA @1000 +OC [runway_heading]",
            id="before_turn-F51-1",
        ),
        pytest.param(
            "Rwy 36, climb to 1200 before turning left.",
            "VA @1200 +OC [runway_heading,turn_on_course]",
            id="before_turning-BRL-36",
        ),
        pytest.param(
            (
                "Rwy 3, climbing right turn, thence... ...all aircraft departing on ILR R-072 CW R-209, climb on course. All "
                "others climb on ILR R-123 within 10 NM to cross ILR VOR/ DME at or above 5000."
            ),
            "CF(R) c303 ILRR123 >ILR @5000 [branch@0,on_course_when@0,within_nm]",
            id="within_nm-BNO-3",
        ),
        pytest.param(
            (
                "Rwy 32, climb on heading 324\u00b0 to 3700 for courses between 255\u00b0 CW to 140\u00b0 from DER, or min "
                "climb of 244\u2019 per NM to 8800 for all other courses."
            ),
            "VA h324 @3700 [applies_to_courses@0,climb_gradient]",
            id="courses_between-RAP-32",
        ),
        pytest.param(
            (
                "Rwy 10, when departing on courses between 333\u00b0 CW to 162\u00b0 from DER climb on heading 103\u00b0 to "
                "6600 before turning right. All other courses, climbing left turn to intercept DEN VOR/DME R-194 to DEN "
                "VOR/DME, thence\u2026 \u2026climb in DEN VOR/DME holding pattern (hold south, right turns, 343\u00b0 inbound) "
                "to 16500 before proceeding on course."
            ),
            "VA h103 @6600 | CF(L) c14 DENR194 >DEN | HA >DEN hold343R @16500 +OC [applies_to_courses@0,legs_for_other_courses@1]",
            id="courses_between-APA-10",
        ),
    ],
)
def test_remainder_shape(text: str, expected: str) -> None:
    clause = odps.parse_clause(_runway(text), text, None, None)
    assert clause["status"] == "parsed", clause["unparsed"]
    assert _sig(clause) == expected


@pytest.mark.parametrize(
    ("text", "absent"),
    [
        pytest.param(
            (
                "Rwy 8, climb heading 081\u00b0 to 6900, then climbing left turn to BKE VOR/DME R-066 to BKE VOR/DME and hold, "
                "continue climb in BKE VOR/DME holding pattern (Hold S, right turns, 338\u00b0 inbound) to cross BKE VOR/DME at "
                "or above MEA/MCA for route of flight, or for climb in visual conditions, cross BKE VOR/DME at or above 6900, "
                "then climb-in-hold to at or above MEA/ MCA for route of flight."
            ),
            "DF",
            id="DF-BKE-8",
        ),  # a turn to a radial is not a turn to the fix
        pytest.param(
            "Rwy 23, right turn, climb to 2000 or above before turning east.",
            "turn_on_course",
            id="turn_on_course-TTK-23",
        ),  # before turning east is a direction
        pytest.param(
            (
                "Rwy 3, diverse departures authorized 220\u00b0 to 270\u00b0 CW. Right turns on departure NA. Turn left to "
                "assigned hdg within 3 DME of NTD TACAN. Do not exceed 300K until established on assigned hdg."
            ),
            "within_nm",
            id="within_nm-NTD-3",
        ),  # within N DME of a navaid belongs to the assigned heading
        pytest.param(
            (
                "Rwy 14, climb on a heading between 318\u00b0 CW to 151\u00b0 from DER, or min climb of 320\u2019 per NM to "
                "5100 for all other courses."
            ),
            "applies_to_courses",
            id="applies_to_courses-LSN-14",
        ),  # all other courses is not a course sector
    ],
)
def test_remainder_rule_does_not_fire_on_a_neighbouring_shape(text: str, absent: str) -> None:
    clause = odps.parse_clause(_runway(text), text, None, None)
    found = {key for note in clause["notes"] for key in note} | {leg["type"] for leg in clause["legs"]}
    assert absent not in found


def test_branch_records_where_its_legs_start() -> None:
    text = (
        "Rwys 12, 17, 26, climbing right turn heading 300\u00b0 to 4000. Thence... Westbound aircraft intercept V248 "
        "until reaching 4000, then proceed on course. Eastbound aircraft intercept V248 upon reaching 4000 turn right "
        "direct EHF VORTAC, then proceed on course."
    )
    branches = [note["branch"] for note in odps.parse_clause("12", text, None, None)["notes"] if "branch" in note]
    assert branches == [{"when": "Westbound aircraft", "leg": 1, "on_course": True}, {"when": "Eastbound aircraft", "leg": 2}]


@pytest.mark.parametrize(
    "text",
    [
        ("Rwy 36, OIS 40:1 evaluation at DER begins at 0\u2019, climbing left turn direct BGQ VORTAC. Maintain ATC assigned altitude."),
        "Rwy 6, climb on hdg between 246\u00b0 CW 001\u00b0 from DER, maintain ATC assigned altitude.",
    ],
)
def test_maintain_atc_assigned_altitude_is_a_climb_to_assigned(text: str) -> None:
    clause = odps.parse_clause(_runway(text), text, None, None)
    assert {"climb_to": "assigned"} in clause["notes"]
    assert "assigned" not in clause["unparsed"]


def test_if_not_at_altitude_by_a_fix_is_one_condition() -> None:
    text = (
        "Rwy 20, climb on CIM VORTAC R-040 southwest bound to airway MEA, if not at MEA by CIM VORTAC, turn south on "
        "V263-611 until reaching MEA, then on course to assigned altitude."
    )
    clause = odps.parse_clause("20", text, None, None)
    assert any("conditional" in note for note in clause["notes"])
    assert "CIM" not in clause["unparsed"]


def test_a_second_crossing_at_a_fix_whose_leg_has_an_altitude_is_a_cross_note() -> None:
    clause = odps.parse_clause(
        "17",
        (
            "Rwy 17, climb direct MOG NDB. Continue climb to 10000 in MOG holding pattern (hold N, right turns, "
            "176\u00b0 inbound). All aircraft depart MOG NDB at or above MEA for route of flight."
        ),
        None,
        None,
    )
    assert clause["status"] == "parsed", clause["unparsed"]
    assert {"cross": {"fix": "MOG", "at_or_above": "MEA"}} in clause["notes"]


# --- a climb to the MEA at the last leg's fix before proceeding on course is a crossing there ------------------------
# RXE 35 is cycle 2612's only clause of this shape; RXE 17's text differs by ", if not at MEA ..." and is coded by the HA rule.


def test_to_mea_at_the_last_leg_fix_before_proceeding_on_course_is_a_crossing() -> None:
    clause = odps.parse_clause("35", RXE_35, None, None)
    assert clause["status"] == "parsed", clause["unparsed"]
    assert _sig(clause) == "VI(L) h165 | CF c15 IDAR15 >RIGBY +OC [climb_to,cross]"
    assert {"cross": {"fix": "RIGBY", "at_or_above": "MEA"}} in clause["notes"]
    assert {"climb_to": "MEA"} in clause["notes"]


@pytest.mark.parametrize(
    ("runway", "text"),
    [
        pytest.param("17", MCG_17, id="MCG-17"),
        pytest.param("2", LOL_2, id="LOL-2"),
        pytest.param("17", BDG_17, id="BDG-17"),
        pytest.param("32", ACV_1, id="ACV-32"),
        pytest.param("17", RXE_17, id="RXE-17"),
    ],
)
def test_climb_to_mea_elsewhere_is_no_crossing(runway: str, text: str) -> None:
    clause = odps.parse_clause(runway, text, None, None)
    assert any(note.get("climb_to") == "MEA" for note in clause["notes"])
    assert not any("cross" in note for note in clause["notes"])


def test_rxe17_keeps_its_rigby_hold() -> None:
    clause = odps.parse_clause("17", RXE_17, None, None)
    legs = [leg for leg in _compact(clause["legs"]) if leg["type"] == "HA"]
    assert legs == [{"type": "HA", "fix": {"ident": "RIGBY"}, "altitude": _alt("MEA"), "hold": {"inbound_course": 195, "turn": "R", "side": "N"}}]


# --- fix round 1: VCOA legs, shared tails, ranges, heading legs before a direct fix, guards ---------------------------
# Texts copied from the cycle 2612 extractor output.


@pytest.mark.parametrize(
    ("text", "expected"),
    [
        pytest.param(
            (
                "Rwy 5, climbing right turn to intercept SEA R-230 to CARRO intersection. Or for climb in visual "
                "conditions: cross Sanderson Fld northeast bound at or above 1600, thence via SEA R-230 to cross CARRO "
                "intersection at or above 4000."
            ),
            "CF(R) c230 SEAR230 >CARRO VCOA@1600{CF c230 SEAR230 >CARRO @4000}",
            id="vcoa_legs-SHN-5",
        ),
        pytest.param(
            (
                "For climb in visual conditions, cross Grant County airport Northeast bound at or above 3200. Then climb "
                "to 5000 on ESL R-214 direct ESL VOR/DME. When executing VCOA, notify ATC prior to departure."
            ),
            "VCOA@3200{CF c34 ESLR214 >ESL @5000}<vcoa_notify_atc>",
            id="vcoa_only-W99-ALL",
        ),
        pytest.param(
            (
                "Rwy 6, climb via heading 064\u00b0 to 4000 then right turn direct PDZ VORTAC, or for climb in visual "
                "conditions cross Flabob airport Southwest bound at or above 2700 then via PDZ R-039 to PDZ VORTAC. All "
                "aircraft climb in PDZ VORTAC holding pattern (hold East, right turns, 258\u00b0 inbound) to cross PDZ "
                "VORTAC at or above MEA for direction of flight before proceeding on course."
            ),
            "VA h64 @4000 | DF(R) >PDZ | HA >PDZ hold258R @MEA +OC VCOA@2700{CF c219 PDZR39 >PDZ | HA >PDZ hold258R @MEA}+OC",
            id="vcoa_all_aircraft_tail-RIR-6",
        ),
        pytest.param(
            (
                "Rwy 17, climbing right turn heading 310\u00b0 to intercept LKV VORTAC R-158 to LKV VORTAC. Do not exceed "
                "240K until established on the LKV VORTAC R-158, or for climb in visual conditions, cross Lake County "
                "airport at or above 7200, then proceed on LKV VORTAC R-147 to LKV VORTAC. When executing VCOA, notify ATC "
                "prior to departure, thence... ...continue climb in holding pattern (hold NW, right turns, 148\u00b0 "
                "inbound) to cross LKV VORTAC at or above 9700."
            ),
            (
                "VI(R) h310 spd240 | CF c338 LKVR158 >LKV | HA >LKV hold148R @9700 VCOA@7200{CF c327 LKVR147 >LKV | "
                "HA >LKV hold148R @9700}<vcoa_notify_atc> [speed_max_kias,until]"
            ),
            id="vcoa_doubled_ellipsis_tail-LKV-17",
        ),
        pytest.param(
            (
                "Rwy 3, climb heading 031\u00b0 to 1400 then climbing right turn heading 282\u00b0 to intercept GAL "
                "VOR/DME-072 to GAL VOR/DME, or for climb in visual conditions cross Ruby at or above 2400 before "
                "proceeding on course."
            ),
            "VA h31 @1400 | VI(R) h282 | CF c252 GALR72 >GAL +OC VCOA@2400+OC",
            id="vcoa_shares_on_course-RBY-3",
        ),
        pytest.param(
            (
                "Rwy 19, climb via heading 188\u00b0 to 2000 or for climb in visual conditions; cross South Albany airport "
                "at or above 1700 before proceeding on course. Do not exceed 180K until crossing South Albany airport on "
                "course."
            ),
            "VA h188 @2000 +OC VCOA@1700+OC<speed_max_kias,until>",
            id="vcoa_shares_on_course-4B0-19",
        ),
        pytest.param(
            ("Rwy 2, climbing left turn to 2100 on a heading between 200\u00b0 CW to 305\u00b0 from DER before proceeding on course."),
            "+OC RANGE 200-305CW(L)@2100",
            id="range_takes_climb-STS-2",
        ),
        pytest.param(
            ("Rwy 14, climb to 2500 on a heading between 110\u00b0 CW to 315\u00b0 from DER before proceeding on course."),
            "+OC RANGE 110-315CW@2500",
            id="range_takes_climb-STS-14",
        ),
        pytest.param(
            ("Rwy 34, climb to 8800 on a heading between 336\u00b0 CCW to 177\u00b0 from DER before proceeding on course."),
            "+OC RANGE 336-177CCW@8800",
            id="range_takes_climb-7S0-34",
        ),
        pytest.param(
            ("Rwys 2, 31, climbing left turn to 5000 on heading 200\u00b0 direct ILA VORTAC before proceeding on course."),
            "VA(L) h200 @5000 | DF >ILA +OC",
            id="heading_then_direct-OVE-2",
        ),
        pytest.param(
            ("Rwys 13, 20, climbing right turn to 5000 on heading 210\u00b0 direct ILA VORTAC before proceeding on course."),
            "VA(R) h210 @5000 | DF >ILA +OC",
            id="heading_then_direct-OVE-13",
        ),
        pytest.param(
            (
                "Rwy 11, climbing right turn direct WATON LOM, or for climb in visual conditions, cross Arlington Muni at "
                "or above 1200 then proceed on 161\u00b0 course to WATON LOM, thence... ...aircraft departing WATON LOM on "
                "bearings 150\u00b0 CW 340\u00b0 from WATON LOM climb on course. Aircraft departing WATON LOM on bearings "
                "340\u00b0 CW 150\u00b0 from WATON LOM, climb in holding pattern (South, left turns, 342\u00b0 inbound) to "
                "cross WATON LOM at or above 4500 before proceeding on course."
            ),
            (
                "DF(R) >WATON | HA >WATON hold342L @4500 +OC VCOA@1200{CF c161 >WATON | "
                "HA >WATON hold342L @4500}+OC<branch@1,on_course_when@1> [branch@1,on_course_when@1]"
            ),
            id="hold_climb_in_branch-AWO-11",
        ),
        pytest.param(
            "Rwy 17, climb to 3700 before proceeding on course.",
            "VA @3700 +OC [runway_heading]",
            id="on_course_after_climb-ULS-17",
        ),
        pytest.param(
            "Rwys 18, 36, climb to 1400 before turning on course.",
            "VA @1400 +OC [runway_heading]",
            id="on_course_after_climb-H71-18",
        ),
        pytest.param(
            (
                "Rwy 17, climbing right turn, thence... or for climb in visual conditions cross Aurora State airport at or "
                "above 1500 thence... ...aircraft departing on V23 intercept BTG R-175 and climb on course. All others "
                "proceed direct UBG VOR/DME and hold (hold South, left turns, 003\u00b0 lnbound) continue climb in hold to "
                "cross UBG VOR/DME at or above MEA for direction of flight before proceeding on course."
            ),
            (
                "FM(R) c175 BTGR175 | DF(R) >UBG | HA >UBG hold3L @MEA +OC VCOA@1500{FM c175 BTGR175 | DF >UBG | "
                "HA >UBG hold3L @MEA}+OC<branch@0,branch@1> [branch@0,branch@1]"
            ),
            id="route_words_only-UAO-17",
        ),
        pytest.param(
            (
                "Rwy 31, climbing left turn heading 252\u00b0 to intercept JOH R-316 to JOH VOR/DME before proceeding on "
                "course. Do not exceed 180 KIAS until established on JOH R-316 or..."
            ),
            "VI(L) h252 spd180 | CF c136 JOHR316 >JOH +OC [or_next_clause,speed_max_kias,until]",
            id="speed_until_established-7KA-31",
        ),
        pytest.param(
            (
                "Rwy 22, climbing right turn heading 245\u00b0 to intercept HOM VOR/DME R\u00b7210 thence... ...northeast "
                "through southwest bound (020 CW 210) climb to 2600 on HOM VOR/DME R\u00b7210 then right turn direct HOM "
                "VOR/ DME cross HOM VOR/DME at or above 4000, then climb on course....southwest through northeast bound "
                "(211 CW 019) climb to 2600 on HOM VOR/DME R-210 outbound then climb on course."
            ),
            "VI(R) h245 | CI c210 HOMR210 | CA c210 HOMR210 @2600 | DF(R) >HOM @4000 | CA c210 HOMR210 @2600 +OC [branch@2,branch@4]",
            id="branch_boundary-HOM-22",
        ),
        pytest.param(
            "Rwy 14, climb on heading 141\u00b0 to 5000 and SNS R-355 to SNS VORTAC before proceeding on course.",
            "VA h141 @5000 | CF c175 SNSR355 >SNS +OC [intercept_after@1]",
            id="heading_altitude_then_radial-E16-14",
        ),
        pytest.param(
            "Rwy 22, climb on heading 218\u00b0 to 8000 and LHS R-023 to LHS VORTAC.",
            "VA h218 @8000 | CF c203 LHSR23 >LHS [intercept_after@1]",
            id="heading_altitude_then_radial-MHV-22",
        ),
        pytest.param(
            (
                "Rwy 9, climb on heading 088\u00b0 to intercept CVV VOR/DME R-166 to CVV VOR/DME, thence \u2026 ...climb "
                "in holding pattern (hold South, left turns, 346\u00b0 inbound) to cross CVV VOR/DME at or above MEA for "
                "route of flight."
            ),
            "VI h88 | CF c346 CVVR166 >CVV | HA >CVV hold346L @MEA +OC",
            id="heading_to_intercept_no_altitude-0S9-9",
        ),
        pytest.param(
            (
                "Rwy 8, climb heading 081\u00b0 to 6900, then climbing left turn to BKE VOR/DME R-066 to BKE VOR/DME and "
                "hold, continue climb in BKE VOR/DME holding pattern (Hold S, right turns, 338\u00b0 inbound) to cross BKE "
                "VOR/DME at or above MEA/MCA for route of flight, or for climb in visual conditions, cross BKE VOR/DME at "
                "or above 6900, then climb-in-hold to at or above MEA/ MCA for route of flight."
            ),
            "VA h81 @6900 | CF(L) c246 BKER66 >BKE | HA >BKE hold338R @MEA/MCA +OC VCOA@6900{HA >BKE hold338R @MEA/MCA}+OC [intercept_after@1]",
            id="vcoa_crosses_a_navaid-BKE-8",
        ),
        pytest.param(
            (
                "Rwys 3, 32, climbing right turn. All aircraft, climb direct SJN VORTAC. Aircraft departing SJN VORTAC "
                "R-240 CW to R-080 climb on course. All others continue climb in SJN VORTAC holding pattern (hold NE, "
                "right turns, 239\u00b0 inbound) to cross SJN VORTAC at or above 9000."
            ),
            "DF(R) >SJN | HA >SJN hold239R @9000 [branch@1,on_course_when@1]",
            id="route_radials_to-SJN-3",
        ),
        pytest.param(
            (
                "Rwy 7, climb direct to CHE VOR/DME, or for climb in visual conditions, cross Craig-Moffat airport at or "
                "above 8500 then proceed on CHE R-247 to CHE VOR/DME, thence.... ...aircraft departing CHE VOR/DME on "
                "radials 214\u00b0 CW 296\u00b0 climb on course. All other aircraft climb in holding pattern (hold NW, "
                "right turns, 108\u00b0 inbound) to cross CHE VOR/DME at or above; radials 297\u00b0 CW 076\u00b0 11500, "
                "radials 077\u00b0 CW 114\u00b0 10200, radials 115\u00b0 CW 213\u00b0 11600. When executing VCOA, notify "
                "ATC prior to departure."
            ),
            (
                "DF >CHE | HA >CHE hold108R @11600 VCOA@8500{CF c67 CHER247 >CHE | HA >CHE hold108R @11600}<bra"
                "nch@1,on_course_when@1,sector_altitudes,vcoa_notify_atc> [branch@1,on_course_when@1,sector_altitudes,vcoa_notify_atc]"
            ),
            id="vcoa_tail_after_a_stray_full_stop-CAG-7",
        ),
    ],
)
def test_fix_round_shape(text: str, expected: str) -> None:
    clause = odps.parse_clause(_runway(text), text, None, None)
    assert clause["status"] == "parsed", (clause["unparsed"], clause["guards"])
    assert _sig(clause) == expected


@pytest.mark.parametrize(
    ("text", "guard"),
    [
        pytest.param("Rwy 14, climb runway heading. All aircraft climb direct IPL VORTAC.", "vm_before_leg", id="vm_before_leg-IPL-14"),
        pytest.param(
            (
                "Rwy 30, climb heading 294\u00b0. All aircraft, climb direct GLJ VOR, then continue climb to airway MEA "
                "via GLJ R-300 to intercept MQO R-137 to MQO VORTAC. Cross MQO VORTAC at or above MEA/MCA for assigned "
                "route of flight."
            ),
            "vm_before_leg",
            id="vm_before_leg-SMX-30",
        ),
        pytest.param(
            "Rwy 17, climbing right turn heading 042\u00b0 thence \u2026 or for climb in visual conditions cross Dillon airport at or above "
            "9000 before proceeding on course. When executing VCOA, notify ATC prior to departure.",
            "dangling_thence",
            id="dangling_thence-DLN-17-without-its-tail",
        ),
    ],
)
def test_guard_marks_the_clause_partial(text: str, guard: str) -> None:
    clause = odps.parse_clause(_runway(text), text, None, None)
    assert (clause["status"], guard in clause["guards"]) == ("partial", True)


@pytest.mark.parametrize(
    "text",
    [
        pytest.param("Rwys 29L/R, climb runway heading.", id="vm_last-TOA-29L"),
        pytest.param("Rwy 27, climb on heading 273\u00b0 before turning north.", id="vm_last-EZI-27"),
        pytest.param(
            (
                "Rwys 17, 21, climbing right turn heading 325\u00b0, thence... ...all aircraft climb via VCV VOR/DME R-269 "
                "to ETHER INT. Continue climb in ETHER holding pattern (NE PMD VORTAC, left turn, 247\u00b0 inbound) to "
                "MEA for direction of flight."
            ),
            id="thence_with_tail-VCV-17",
        ),
        pytest.param(
            (
                "Rwy 11, climb heading 108\u00b0 and SNS VORTAC R-252 to SNS VORTAC, thence..., or for climb in visual "
                "conditions: cross Marina Muni airport at or above 2100, then proceed on SNS VORTAC R-261 to SNS VORTAC, "
                "thence... ...all aircraft continue climb in SNS holding pattern (west, left turns, 084\u00b0 inbound) to "
                "cross SNS VORTAC at or above MEA/ MCA for direction of flight before proceeding on course."
            ),
            id="thence_with_tail_after_vcoa-OAR-11",
        ),
    ],
)
def test_guard_does_not_fire_on_a_complete_clause(text: str) -> None:
    clause = odps.parse_clause(_runway(text), text, None, None)
    assert (clause["status"], clause["guards"]) == ("parsed", [])


def test_a_dme_fix_of_another_navaid_keeps_its_own_navaid() -> None:
    text = "Rwy 26, climb heading 264\u00b0 to 6000, intercept GVO VORTAC R-307 to ORCUT INT/MQO 30.00 DME."
    course = odps.parse_clause("26", text, None, None)["legs"][1]
    assert (course["navaid"], course["radial"], course["dme"]) == ("GVO", 307, None)
    assert course["fix"] == {"ident": "ORCUT", "navaid": "MQO", "radial": None, "dme": 30}


def test_a_dme_fix_of_the_leg_navaid_keeps_the_radial() -> None:
    """Non-example: EMBER is on ILA's own radial."""
    course = odps.parse_clause("18", O41_18, None, None)["legs"][1]
    assert course["fix"] == {"ident": "EMBER", "navaid": "ILA", "radial": 151, "dme": 48}


def test_a_hold_at_an_earlier_fix_keeps_the_hold_text_dme() -> None:
    text = (
        "Rwy 25, climbing left turn on heading 078\u00b0 and TAL VOR/DME R-081 to SATUE. All aircraft continue "
        "climb in SATUE/12.00 DME holding pattern (hold east, left turn, 261\u00b0 inbound) to cross SATUE at or "
        "above 4000 before proceeding on course."
    )
    hold = odps.parse_clause("25", text, None, None)["legs"][-1]
    assert (hold["type"], hold["fix"]["ident"], hold["fix"]["dme"]) == ("HA", "SATUE", 12)


def test_heading_range_and_course_notes_name_their_leg() -> None:
    clause = odps.parse_clause(
        "10",
        (
            "Rwy 10, when departing on courses between 333\u00b0 CW to 162\u00b0 from DER climb on heading 103\u00b0 "
            "to 6600 before turning right. All other courses, climbing left turn to intercept DEN VOR/DME R-194 to DEN "
            "VOR/DME, thence\u2026 \u2026climb in DEN VOR/DME holding pattern (hold south, right turns, 343\u00b0 "
            "inbound) to 16500 before proceeding on course."
        ),
        None,
        None,
    )
    notes = {key: value for note in clause["notes"] for key, value in note.items()}
    assert (notes["applies_to_courses"]["leg"], notes["applies_to_courses"]["on_course"], notes["applies_to_courses"]["turn_on_course"]) == (
        0,
        True,
        "R",
    )
    assert notes["legs_for_other_courses"] == {"leg": 1}


def test_vcoa_section_text_is_coded_into_vcoa_legs() -> None:
    vcoa = odps.parse_vcoa(
        "Obtain ATC approval for VCOA when requesting IFR clearance. Climb in visual conditions to cross "
        "Oroville Muni airport south-westbound at or above 1000, then direct ILA VORTAC before proceeding on "
        "course."
    )
    assert [leg["type"] for leg in vcoa["legs"]] == ["DF"]
    assert vcoa["on_course"] is True


def test_vcoa_section_crossing_the_airport_direct_a_navaid_is_a_df_leg() -> None:
    vcoa = odps.parse_vcoa(
        "Rwys 8, 13, obtain ATC approval for VCOA when requesting IFR clearance. Climb in visual conditions to cross "
        "Lewistown Muni airport direct LWT VOR/DME at or above 5900 before proceeding on course."
    )
    assert (vcoa["airport"], vcoa["at_or_above"], vcoa["cross_direction"], vcoa["on_course"], vcoa["unparsed"]) == (
        "Lewistown Muni",
        5900,
        None,
        True,
        "",
    )
    assert [(leg["type"], leg["fix"]) for leg in vcoa["legs"]] == [("DF", {"ident": "LWT", "navaid": None, "radial": None, "dme": None})]
    assert vcoa["legs"][0]["altitude"] is None


@pytest.mark.parametrize(
    "text",
    [
        pytest.param(
            (
                "All aircraft, climbing right turn direct EHF VORTAC. Aircraft departing EHF R-180 CW R-350 climb on course. "
                "All others continue climb northwest bound via EHF R-324, then climbing left turn to cross EHF VORTAC at or "
                "above: EHF R-110 CW R-179 3000; EHF R-351 CW R-109 4000."
            ),
            id="BFL-ALL",
        ),
        pytest.param(
            (
                "Rwy 17, climb on heading 167\u00b0 to 1700 then climbing left turn heading 021\u00b0,thence... ...climb to "
                "4000 southeast bound on MCG R-104. Aircraft southeast bound (079\u00b0 CW 119\u00b0) continue climb on course "
                "to MEA for route of flight. All others reverse course on the MCG R-104 to MCG VORTAC, then continue climb on "
                "course to MEA for route of flight."
            ),
            id="MCG-17",
        ),
    ],
)
def test_a_direction_a_radial_leg_flies_is_not_a_branch(text: str) -> None:
    """Non-examples: "northwest bound via EHF R-324" and "southeast bound on MCG R-104" are legs; only "All others" opens a branch."""
    clause = odps.parse_clause(_runway(text), text, None, None)
    whens = [note["branch"]["when"] for note in clause["notes"] if "branch" in note]
    assert whens == ["All others"]


# --- fix round 2: branches keep their own legs, direction words, closed courses, speeds on the leg they name ------------
# Texts copied from the cycle 2612 extractor output.


@pytest.mark.parametrize(
    ("text", "expected"),
    [
        pytest.param(
            (
                "Rwys 2, 11, 20, 29, all aircraft climb to airway MEA for direction of flight direct YAK VOR/DME or OCC "
                "NDB, continue climb to MEA via assigned airway."
            ),
            "DF >YAK @MEA +OC [alternative_fixes]",
            id="for_flight_qualifies_altitude-YAK-2",
        ),
        pytest.param(
            (
                "Rwy 16, climbing right turn direct EHF VORTAC, thence... ...aircraft departing EHF VORTAC R-180 CW R-360 "
                "climb on course, aircraft departing EHF VORTAC R-001 CW R-100 continue climb in EHF VORTAC holding "
                "pattern (hold NW, right turns, 144\u00b0 inbound) to cross EHF VORTAC at or above 5200 then proceed on "
                "course, aircraft departing EHF VORTAC R-101 CW R-179 continue climb in EHF VORTAC holding pattern (hold "
                "NW, right turns, 144\u00b0 inbound) to cross EHF VORTAC at or above 4100 then proceed on course."
            ),
            ("DF(R) >EHF | HA >EHF hold144R @5200 | HA >EHF hold144R @4100 +OC [branch@1,branch@2,on_course_when@1]"),
            id="branch_own_hold-L45-16",
        ),
        pytest.param(
            ("Rwy 1, climb on heading 353\u00b0 to intercept MPV VOR/DME R-088 westbound to 4700 before proceeding on course."),
            "VI h353 | CA c268 MPVR88 @4700 +OC",
            id="direction_word-5B9-1",
        ),
        pytest.param(
            "Rwy 5, climb via runway heading and VXV VORTAC R-231 northeast bound to 3100\u2019 before turning.",
            "VI | CA c51 VXVR231 @3100 +OC [runway_heading]",
            id="direction_word-MNV-5",
        ),
        pytest.param(
            "Rwy 23, climb via runway heading and VXV VORTAC R-231 southwest bound to 2700\u2019 before turning.",
            "VI | CA c231 VXVR231 @2700 +OC [runway_heading]",
            id="direction_word_agrees-MNV-23",
        ),
        pytest.param(
            ("Rwy 5, climb on heading 046\u00b0 to intercept OTH VOR/DME R-340 northwest bound to 1800 before proceeding on course."),
            "VI h46 | CA c340 OTHR340 @1800 +OC",
            id="direction_word_agrees-OTH-5",
        ),
        pytest.param(
            (
                "Rwy 26, climbing right turn on heading 330\u00b0 and BKE VOR/DME R-297 to 7200, then right turn to "
                "intercept BKE VOR/DME R-297 to BKE VOR/DME and hold, continue climb in BKE VOR/DME holding pattern (Hold "
                "S, right turns, 338\u00b0 inbound) to cross BKE VOR/DME at or above MEA/MCA for route of flight, or for "
                "climb in visual conditions, cross BKE VOR/DME at or above 6900, then climb-in-hold to at or above MEA/MCA "
                "for route of flight."
            ),
            ("VI(R) h330 | CA c297 BKER297 @7200 | CF(R) c117 BKER297 >BKE | HA >BKE hold338R @MEA/MCA +OC VCOA@6900{HA >BKE hold338R @MEA/MCA}+OC"),
            id="closed_course_is_not_reopened-BKE-26",
        ),
        pytest.param(
            (
                "Rwy 8, climbing left turn heading 260\u00b0 to 6000, intercept GVO VORTAC R-307 to ORCUT INT/MQO 30.00 "
                "DME. Do not exceed 150K until established on GVO VORTAC R-307."
            ),
            "VA(L) h260 @6000 | CF c307 GVOR307 >ORCUT spd150 [intercept_after@1,speed_max_kias,until]",
            id="speed_on_the_intercepting_leg-IZA-8",
        ),
        pytest.param(
            (
                "Rwy 1, climb to 6400 then climbing right turn on a heading between 144\u00b0 CW to 187\u00b0, maintain "
                "210 KIAS until completion of turn, thence... ...continue climb to assigned altitude for direction of "
                "flight."
            ),
            "VA @6400 +OC RANGE 144-187CW(R) [climb_to,runway_heading,speed_max_kias,until]",
            id="speed_on_the_turn-PUC-1",
        ),
        pytest.param(
            (
                "Rwys 13, 31,...for climb in visual conditions: cross Tatitlek airport at or above 3300 then via JOH R-336 "
                "to JOH VOR/DME before proceeding on course. Do not exceed 180 KIAS until established on JOH R-336 to JOH "
                "VOR/DME. NOTE: Rapidly rising terrain northwest of procedure."
            ),
            "VCOA@3300{CF c156 JOHR336 >JOH}+OC<caution,speed_max_kias,until>",
            id="speed_on_the_visual_climb-7KA-13",
        ),
    ],
)
def test_fix_round_2_shape(text: str, expected: str) -> None:
    clause = odps.parse_clause(_runway(text), text, None, None)
    assert clause["status"] == "parsed", (clause["unparsed"], clause["guards"])
    assert _sig(clause) == expected


@pytest.mark.parametrize(
    ("text", "guard"),
    [
        pytest.param(
            ("Rwy 27, climb direct ETL VOR/DME. For aircraft departing V-382 southeast bound, continue climb-in-hold to 14200."),
            "hold_without_pattern",
            id="hold_without_pattern_after_a_leg_without_a_course-TEX-27",
        ),
        pytest.param(
            (
                "Rwys 13L/R, climbing left turn heading 090\u00b0 to intercept TRM R-304 to TRM VORTAC or for climb in "
                "visual conditions cross Palm Springs Intl airport at or above 6300 then direct PSP VORTAC thence..."
            ),
            "dangling_thence",
            id="dangling_thence_in_vcoa-PSP-13L",
        ),
    ],
)
def test_fix_round_2_guard(text: str, guard: str) -> None:
    clause = odps.parse_clause(_runway(text), text, None, None)
    assert (clause["status"], guard in clause["guards"]) == ("partial", True)


def test_a_vcoa_section_heading_after_the_airport_is_its_first_leg() -> None:
    vcoa = odps.parse_vcoa(
        "Rwy 1, obtain ATC approval for VCOA when requesting IFR clearance. Climb in visual conditions to cross "
        "Dean Meml airport heading 353\u00b0 at or above 1500 to intercept MPV VOR/DME R-088 westbound to 4700 "
        "before proceeding on course."
    )
    assert (vcoa["airport"], vcoa["at_or_above"], vcoa["on_course"]) == ("Dean Meml", 1500, True)
    assert [(leg["type"], leg["heading"], leg["course"]) for leg in vcoa["legs"]] == [("VI", 353, None), ("CA", None, 268)]


def test_a_speed_limit_that_ends_on_the_first_radial_holds_on_the_visual_climb() -> None:
    vcoa = odps.parse_vcoa(
        "Rwy 5, obtain ATC approval for VCOA when requesting IFR clearance. Climb in visual conditions to cross "
        "Colonel Tommy C Stiner Airfield at or above 2600 then proceed on VXV R-336 to 3400 before proceeding on "
        "course. Do not exceed 210K until established on VXV R-336 southeast bound."
    )
    assert [(leg["type"], leg["course"], leg["speed_max_kias"]) for leg in vcoa["legs"]] == [("CA", 156, None)]
    assert {"speed_max_kias": 210, "until": "until established on VXV R-336 southeast bound"} in vcoa["notes"]


def test_a_speed_limit_until_the_turn_is_complete_holds_on_the_heading_range() -> None:
    clause = odps.parse_clause(
        "1",
        (
            "Rwy 1, climb to 6400 then climbing right turn on a heading between 144\u00b0 CW to 187\u00b0, maintain "
            "210 KIAS until completion of turn, thence... ...continue climb to assigned altitude for direction of "
            "flight."
        ),
        None,
        None,
    )
    assert (clause["heading_range"]["speed_max_kias"], clause["legs"][0]["speed_max_kias"]) == (210, None)


def test_a_speed_limit_that_ends_on_the_first_ifr_leg_holds_on_that_leg() -> None:
    """Non-example of the visual-climb rule: in the IFR path the turn to intercept is the first leg's own."""
    clause = odps.parse_clause(
        "29",
        (
            "Rwy 29, climbing left turn to intercept PUB R-274 to PUB VORTAC before proceeding on course. Do not "
            "exceed 210 KIAS until established on PUB R-274 eastbound."
        ),
        None,
        None,
    )
    assert [(leg["type"], leg["speed_max_kias"]) for leg in clause["legs"]] == [("CF", 210)]


# --- fix round 3: a direction branch sets its radial legs' course, a turn before the groups, crossings in a branch ----


def test_radial_leg_in_a_branch_named_by_a_direction_keeps_the_radial_outside_it() -> None:
    """Non-example: LAM 9's R-354 leg comes before its Northbound/Southbound branches, so the direction words do not touch it.
    2612 has no direction-named branch whose own radial leg agrees with the direction (KOA 35 is the only one with a radial)."""
    text = "Rwy 9, climb heading 092\u00b0 to intercept SAF R-354. Northbound climbing to 11000 on V83. Southbound climbing to 9000 on V83."
    assert [(leg["type"], leg["course"]) for leg in odps.parse_clause("9", text, None, None)["legs"]] == [("VI", None), ("FM", 354)]


def test_a_turn_after_shared_legs_goes_to_every_group() -> None:
    """Reviewer's probe (2612 has no real clause of this shape): the right turn after the shared VA is every group's first turn."""
    text = (
        "climb heading 100\u00b0 to 2000 then climbing right turn, thence... ...aircraft departing ABC R-001 CW R-090 climb on "
        "course. All others climb direct ABC"
    )
    clause = odps.parse_clause("ALL", text, None, None)
    assert _sig(clause) == "VA h100 @2000 | DF(R) >ABC [branch@1,on_course_when@1]"
    when = next(note["on_course_when"] for note in clause["notes"] if "on_course_when" in note)
    assert when["turn_on_course"] == "R"


def test_a_branch_crossing_at_a_fix_passed_by_a_direct_leg_is_a_cross_note() -> None:
    """Reviewer's probe: only a hold is copied into the branch; a fix already passed keeps a crossing note, not a second DF."""
    clause = odps.parse_clause("ALL", "climb direct TNP VORTAC. Westbound aircraft cross TNP VORTAC at or above 7900", None, None)
    assert _sig(clause) == "DF >TNP [branch@1]"
    assert next(note["branch"] for note in clause["notes"] if "branch" in note)["cross"] == {"fix": "TNP", "at_or_above": 7900}


# --- fix round 4: the case table, each group-scoped state against each group kind that can follow it --------------------
# Rows: the branch direction (decisions 1, 2), the shared pending turn (round 3, decision 4, A3/A4), the branch crossing note
# (decision 3, B) and the on-course turn (decision 4, A1/A2), each followed by another branch, a sector (applies_to_courses),
# an on_course_when group, all other courses, the shared tail and the end of the clause. Probe texts are not FAA text, except
# KOA 35 (2612). The reviewer's probes are a-f; A1-A4 are the orchestrator's rows for a sector or on_course_when group that
# opens after another group.


def _group_sig(clause: dict[str, Any]) -> str:
    """The clause's _sig, then each group note in text order with its on course, on-course turn and crossing."""
    parts = []
    for note in clause["notes"]:
        for key in odps.GROUP_NOTES:
            group = note.get(key)
            if isinstance(group, dict):
                text = f"{key}@{group['leg']}" + (" +OC" if group.get("on_course") else "")
                text += f" turn{group['turn_on_course']}" if group.get("turn_on_course") else ""
                text += f" x{group['cross']['fix']}@{group['cross']['at_or_above']}" if "cross" in group else ""
                parts.append(text)
    return _sig(clause) + (" / " + "; ".join(parts) if parts else "")


@pytest.mark.parametrize(
    ("text", "expected"),
    [
        pytest.param(
            (
                "Rwy 35, eastbound climb on heading 354\u00b0 to intercept MUE R-246 for assigned route; northwest bound climb "
                "heading 354\u00b0 to 500 then climbing left turn to assigned route."
            ),
            "VI h354 | FM c66 MUER246 | VA h354 @500 +OC [branch@0,branch@2,turn_on_course] / branch@0 +OC; branch@2",
            id="direction-own_branch_fixless_radial-KOA-35",
        ),
        pytest.param(
            "Rwy 35, eastbound climb on MUE R-246 to ABBEY INT; westbound climb heading 300\u00b0 to 2000.",
            "CF c246 MUER246 >ABBEY | VA h300 @2000 [branch@0,branch@1] / branch@0; branch@1",
            id="direction-own_branch_radial_to_fix-probe_c",
        ),
        pytest.param(
            "Rwy 35, eastbound climb heading 060\u00b0 to 2000. Aircraft departing on V23 climb on MUE R-200 to 5000.",
            "VA h60 @2000 | CA c200 MUER200 @5000 [branch@0,branch@1] / branch@0; branch@1",
            id="direction-branch-probe",
        ),
        pytest.param(
            (
                "Rwy 35, eastbound climb heading 354\u00b0 to intercept MUE R-246 for assigned route. South departures "
                "(150-210) climb on MUE R-200 to 5000."
            ),
            ("VI h354 | FM c66 MUER246 | CA c200 MUER200 @5000 [applies_to_courses@2,branch@0] / branch@0 +OC; applies_to_courses@2"),
            id="direction-sector-probe_a",
        ),
        pytest.param(
            ("Rwy 35, eastbound climb heading 060\u00b0 to 2000. For courses between 150\u00b0 CW 210\u00b0 climb on MUE R-200 to 5000."),
            "VA h60 @2000 | CA c200 MUER200 @5000 [applies_to_courses@1,branch@0] / branch@0; applies_to_courses@1",
            id="direction-courses_between-probe",
        ),
        pytest.param(
            "Rwy 35, eastbound climb heading 060\u00b0 to 2000. Aircraft departing V23 climb on course via MUE R-200.",
            "VA h60 @2000 | FM c200 MUER200 [branch@0,on_course_when@1] / branch@0; on_course_when@1",
            id="direction-on_course_when-probe",
        ),
        pytest.param(
            ("Rwy 35, eastbound climb heading 060\u00b0 to 2000 before turning right. All other courses climb on MUE R-200 to 5000."),
            ("VA h60 @2000 | CA c200 MUER200 @5000 [branch@0,legs_for_other_courses@1] / branch@0 +OC turnR; legs_for_other_courses@1"),
            id="direction-other_courses-probe",
        ),
        pytest.param(
            (
                "Rwy 35, westbound climb heading 300\u00b0 to 2000; eastbound climb heading 060\u00b0 to 2000, thence... ...all "
                "aircraft climb on MUE R-200 to 5000."
            ),
            ("VA h300 @2000 | VA h60 @2000 | CA c200 MUER200 @5000 [branch@0,branch@1,intercept_after@2] / branch@0; branch@1"),
            id="direction-shared_tail-probe_b",
        ),
        pytest.param(
            "Rwy 9, climb heading 092\u00b0 to 2000. Westbound aircraft climb on ABC R-090 to 5000.",
            "VA h92 @2000 | CA c270 ABCR90 @5000 [branch@1] / branch@1",
            id="direction-end_of_clause-probe_d",
        ),
        pytest.param(
            "Rwy 9, climb heading 092\u00b0 to 2000. Westbound departures climb on ABC R-090 to 5000.",
            "VA h92 @2000 | CA c270 ABCR90 @5000 [branch@1] / branch@1",
            id="direction-end_of_clause-departures",
        ),
        pytest.param(
            "Rwy 9, climb heading 092\u00b0 to 2000. For aircraft departing V-382 westbound, climb on ABC R-090 to 5000.",
            "VA h92 @2000 | CA c270 ABCR90 @5000 [branch@1] / branch@1",
            id="direction-end_of_clause-aircraft_departing",
        ),
        pytest.param(
            ("Rwy 9, climb heading 092\u00b0 to 2000. Westbound (270\u00b0 CW 360\u00b0) departures climb on ABC R-090 to 5000."),
            "VA h92 @2000 | CA c270 ABCR90 @5000 [branch@1] / branch@1",
            id="direction-end_of_clause-sector_in_name",
        ),
        pytest.param(
            (
                "Rwy 4, climb on heading 038\u00b0 to 2000, then climbing right turn heading 240\u00b0 to intercept and track outbound on "
                "HOM VOR/ DME R-210 thence... ...northeast through southwest bound (020 CW 210) climb to 2600 on HOM VOR/DME "
                "R\u00b7210 then right turn direct HOM VOR/ DME cross HOM VOR/DME at or above 4000, then climb on course....southwest "
                "through northeast bound (211 CW 019) climb to 2600 on HOM VOR/DME R-210 outbound then climb on course."
            ),
            (
                "VA h38 @2000 | VI(R) h240 | CI c210 HOMR210 | CA c210 HOMR210 @2600 | DF(R) >HOM @4000 | CA c210 HOMR210 @2600 "
                "+OC [branch@3,branch@5] / branch@3 +OC; branch@5"
            ),
            id="direction-non_example-HOM-4",
        ),
        pytest.param(
            (
                "Rwy 22, climbing right turn heading 245\u00b0 to intercept HOM VOR/DME R\u00b7210 thence... ...northeast through "
                "southwest bound (020 CW 210) climb to 2600 on HOM VOR/DME R\u00b7210 then right turn direct HOM VOR/ DME cross HOM "
                "VOR/DME at or above 4000, then climb on course....southwest through northeast bound (211 CW 019) climb to 2600 on "
                "HOM VOR/DME R-210 outbound then climb on course."
            ),
            (
                "VI(R) h245 | CI c210 HOMR210 | CA c210 HOMR210 @2600 | DF(R) >HOM @4000 | CA c210 HOMR210 @2600 +OC "
                "[branch@2,branch@4] / branch@2 +OC; branch@4"
            ),
            id="direction-non_example-HOM-22",
        ),
        pytest.param(
            (
                "Rwy 35, climbing right turn, thence... ...westbound aircraft climb on MUE R-270 to 5000; eastbound aircraft "
                "climb on MUE R-090 to 5000."
            ),
            "CA(R) c270 MUER270 @5000 | CA(R) c90 MUER90 @5000 [branch@0,branch@1] / branch@0; branch@1",
            id="shared_turn-branch-probe",
        ),
        pytest.param(
            ("Rwy 35, climbing right turn, thence... ...south departures (150-210) climb on MUE R-200 to 5000. All other courses climb direct MUE."),
            (
                "CA(R) c200 MUER200 @5000 | DF(R) >MUE [applies_to_courses@0,legs_for_other_courses@1] / applies_to_courses@0; "
                "legs_for_other_courses@1"
            ),
            id="shared_turn-sector_first-probe",
        ),
        pytest.param(
            (
                "Rwy 35, climbing right turn, thence... ...westbound aircraft climb on MUE R-270 to 5000. South departures "
                "(150-210) climb on MUE R-200 to 5000."
            ),
            ("CA(R) c270 MUER270 @5000 | CA(R) c200 MUER200 @5000 [applies_to_courses@1,branch@0] / branch@0; applies_to_courses@1"),
            id="shared_turn-sector_after_branch-A3",
        ),
        pytest.param(
            (
                "climb heading 100\u00b0 to 2000 then climbing right turn, thence... ...aircraft departing ABC R-001 CW R-090 "
                "climb on course. All others climb direct ABC"
            ),
            "VA h100 @2000 | DF(R) >ABC [branch@1,on_course_when@1] / on_course_when@1 turnR; branch@1",
            id="shared_turn-on_course_when_first-round3_probe",
        ),
        pytest.param(
            (
                "Rwy 35, climbing right turn, thence... ...westbound aircraft climb on MUE R-270 to 5000. Aircraft departing "
                "V23 climb on course. All others climb direct MUE."
            ),
            ("CA(R) c270 MUER270 @5000 | DF(R) >MUE [branch@0,branch@1,on_course_when@1] / branch@0; on_course_when@1 turnR; branch@1"),
            id="shared_turn-on_course_when_after_branch-A4",
        ),
        pytest.param(
            ("Rwy 35, climbing right turn, thence... ...westbound aircraft climb on MUE R-270 to 5000. All other courses climb direct MUE."),
            "CA(R) c270 MUER270 @5000 | DF(R) >MUE [branch@0,legs_for_other_courses@1] / branch@0; legs_for_other_courses@1",
            id="shared_turn-other_courses-probe",
        ),
        pytest.param(
            (
                "Rwy 35, climbing right turn, thence... ...westbound aircraft climb on MUE R-270 to 5000; eastbound aircraft "
                "climb on MUE R-090 to 5000, thence... ...all aircraft climb direct MUE."
            ),
            "CA(R) c270 MUER270 @5000 | CA(R) c90 MUER90 @5000 | DF >MUE [branch@0,branch@1] / branch@0; branch@1",
            id="shared_turn-shared_tail-probe",
        ),
        pytest.param(
            "Rwy 35, climbing right turn, thence... ...aircraft departing ABC R-001 CW R-090 climb on course.",
            "+OC [on_course_when@0,turn_on_course] / on_course_when@0",
            id="shared_turn-end_of_clause-probe",
        ),
        pytest.param(
            ("climb direct TNP VORTAC. Westbound aircraft cross TNP VORTAC at or above 7900. Eastbound aircraft cross TNP VORTAC at or above 7900"),
            "DF >TNP [branch@1] / branch@1 xTNP@7900; branch@1 xTNP@7900",
            id="cross-branch-probe_e",
        ),
        pytest.param(
            (
                "Westbound aircraft climb direct TNP VORTAC at or above 5000, cross TNP VORTAC at or above 7900. Eastbound "
                "aircraft climb direct TNP VORTAC at or above 6000, cross TNP VORTAC at or above 7900."
            ),
            "DF >TNP @5000 | DF >TNP @6000 [branch@0,branch@1] / branch@0 xTNP@7900; branch@1 xTNP@7900",
            id="cross-second_crossing_in_branches-probe",
        ),
        pytest.param(
            ("climb direct TNP VORTAC. Westbound aircraft climb heading 270\u00b0. South departures (150-210) cross TNP VORTAC at or above 7900."),
            "DF >TNP | VM h270 [applies_to_courses@2,branch@1] / branch@1; applies_to_courses@2 xTNP@7900",
            id="cross-sector-probe",
        ),
        pytest.param(
            ("climb direct TNP VORTAC. Westbound aircraft cross TNP VORTAC at or above 7900. Aircraft departing V23 climb on course."),
            "DF >TNP [branch@1,on_course_when@1] / branch@1 xTNP@7900; on_course_when@1",
            id="cross-on_course_when-probe",
        ),
        pytest.param(
            ("climb direct TNP VORTAC. Westbound aircraft cross TNP VORTAC at or above 7900. All other courses cross TNP VORTAC at or above 6000."),
            "DF >TNP [branch@1,legs_for_other_courses@1] / branch@1 xTNP@7900; legs_for_other_courses@1 xTNP@6000",
            id="cross-other_courses-probe",
        ),
        pytest.param(
            ("climb direct TNP VORTAC. Westbound aircraft climb heading 270\u00b0, thence... ...all aircraft cross TNP VORTAC at or above 7900."),
            "DF >TNP | VM h270 [branch@1,cross] / branch@1",
            id="cross-shared_tail-probe",
        ),
        pytest.param(
            "climb direct TNP VORTAC at or above 5000. Cross TNP VORTAC at or above 7900.",
            "DF >TNP @5000 [cross]",
            id="cross-no_group-probe",
        ),
        pytest.param(
            "Rwy 9, climb heading 092\u00b0 to 2000 before turning right. Westbound aircraft climb on ABC R-090 to 5000.",
            "VA h92 @2000 | CA(R) c270 ABCR90 @5000 [branch@1] / branch@1",
            id="on_course_turn-first_branch-probe",
        ),
        pytest.param(
            "Rwy 9, climb heading 092\u00b0 to 2000 before turning right. All other courses climb direct ABC.",
            "VA h92 @2000 | DF(R) >ABC [legs_for_other_courses@1] / legs_for_other_courses@1",
            id="on_course_turn-other_courses_first-probe",
        ),
        pytest.param(
            (
                "Rwy 9, climb heading 092\u00b0 to 2000 before turning right. For courses between 150\u00b0 CW 210\u00b0 climb on "
                "ABC R-200 to 5000. All other courses climb direct ABC."
            ),
            (
                "VA h92 @2000 | CA(R) c200 ABCR200 @5000 | DF(R) >ABC [applies_to_courses@1,legs_for_other_courses@2] / "
                "applies_to_courses@1; legs_for_other_courses@2"
            ),
            id="on_course_turn-sector_first_next_sentence-probe",
        ),
        pytest.param(
            ("Rwy 9, westbound aircraft climb heading 270\u00b0 to 2000 before turning right. Eastbound aircraft climb heading 090\u00b0 to 2000."),
            "VA h270 @2000 | VA h90 @2000 [branch@0,branch@1] / branch@0 +OC turnR; branch@1",
            id="on_course_turn-branch-probe",
        ),
        pytest.param(
            (
                "climb heading 270\u00b0 to 2000 before turning right for courses between 300\u00b0 CW 090\u00b0. All other "
                "courses climb heading 270\u00b0 to 4000 before turning."
            ),
            (
                "VA h270 @2000 | VA h270 @4000 +OC [applies_to_courses@1,legs_for_other_courses@1] / applies_to_courses@1 +OC "
                "turnR; legs_for_other_courses@1"
            ),
            id="on_course_turn-sector_first-probe_f",
        ),
        pytest.param(
            (
                "Rwy 9, westbound aircraft climb heading 270\u00b0 to 2000 before turning right. South departures (150-210) "
                "climb on ABC R-200 to 5000."
            ),
            ("VA h270 @2000 | CA c200 ABCR200 @5000 [applies_to_courses@1,branch@0] / branch@0 +OC turnR; applies_to_courses@1"),
            id="on_course_turn-sector_after_branch-A1",
        ),
        pytest.param(
            ("Rwy 9, climb heading 092\u00b0 to 2000 before turning right. Aircraft departing V23 climb on course. All others climb direct ABC."),
            "VA h92 @2000 | DF(R) >ABC [branch@1,on_course_when@1] / on_course_when@1 turnR; branch@1",
            id="on_course_turn-on_course_when_first-probe",
        ),
        pytest.param(
            (
                "Rwy 9, westbound aircraft climb heading 270\u00b0 to 2000 before turning right. Aircraft departing V23 climb "
                "on course. All others climb direct ABC."
            ),
            "VA h270 @2000 | DF >ABC [branch@0,branch@1,on_course_when@1] / branch@0 +OC turnR; on_course_when@1; branch@1",
            id="on_course_turn-on_course_when_after_branch-A2",
        ),
        pytest.param(
            ("Rwy 9, westbound aircraft climb heading 270\u00b0 to 2000 before turning right. All other courses climb direct ABC."),
            "VA h270 @2000 | DF >ABC [branch@0,legs_for_other_courses@1] / branch@0 +OC turnR; legs_for_other_courses@1",
            id="on_course_turn-other_courses-probe",
        ),
        pytest.param(
            ("Rwy 9, westbound aircraft climb heading 270\u00b0 to 2000 before turning right, thence... ...all aircraft climb direct ABC."),
            "VA h270 @2000 | DF(R) >ABC [branch@0] / branch@0",
            id="on_course_turn-shared_tail-probe",
        ),
        pytest.param(
            "Rwy 9, westbound aircraft climb heading 270\u00b0 to 2000 before turning right.",
            "VA h270 @2000 +OC [branch@0,turn_on_course] / branch@0",
            id="on_course_turn-end_of_clause-probe",
        ),
    ],
)
def test_group_scoped_state_case_table(text: str, expected: str) -> None:
    clause = odps.parse_clause(_runway(text), text, None, None)
    assert clause["status"] == "parsed", (clause["unparsed"], clause["guards"])
    assert _group_sig(clause) == expected


# --- VCOA minimums of a clause, ruling R-D (YAAT-3918): cycle 2612 records -------------------------------------------

VBG_TAKEOFF_MINIMUMS = "Rwy 12, 300-1\u00bc w/min climb of 310\u2019/NM to 3300 or std w/min climb of 330\u2019/NM to 3200."
VBG_VCOA = (
    "Rwys 12, 30, for climb in visual conditions 1700-2\u00bd. Obtain ATC approval for VCOA when requesting IFR clearance. Climb in "
    "visual conditions to cross Vandenberg airport at or above 1900 before proceeding on course. Remain within 4 NM of Vandenberg "
    "airport during climb in visual conditions. NOTE: Aircrews must notify ATC prior to executing this VCOA procedure."
)
VBG = {"30": "Rwy 30, use VANDENBERG THREE DEPARTURE."}
N23_TAKEOFF_MINIMUMS = (
    "Rwy 7, std w/min climb of 340\u2019 per NM to 2300 or 1600-3 for VCOA. Rwy 25, 600-2\u00bd w/min climb of 290\u2019 per NM to 2000 "
    "or std w/min climb of 550\u2019 per NM to 1800 or 1600-3 for VCOA."
)
N23 = {
    "7": "Rwy 7, climb heading 071\u00b0 to 2300 before proceeding on course.",
    "25": "Rwy 25, climb heading 251\u00b0 to 2000 before proceeding on course.",
    "ALL": (
        "All runways, obtain ATC approval for VCOA when requesting IFR clearance. Climb in visual conditions to cross Sidney Muni "
        "airport at or above 2500 before proceeding on course."
    ),
}
GAD_TAKEOFF_MINIMUMS = (
    "Rwy 6, std w/min climb of 245\u2019/NM to 1600, or 1300-3 for VCOA. Rwy 24, std w/min climb of 310\u2019/NM to 2200, or 1300-3 for VCOA."
)
GAD = {
    "ALL": (
        "All runways, obtain ATC approval for VCOA when requesting IFR clearance. Climb in visual conditions to cross Northeast "
        "Alabama Rgnl airport at or above 1700 before proceeding on course."
    )
}
EED_TAKEOFF_MINIMUMS = (
    "Rwy 11, std w/min climb of 235\u2019 per NM to 2800, or 2600-3 for climb in visual conditions. Rwy 20, std w/min climb of 420\u2019 "
    "per NM to 3700, or 2600-3 for climb in visual conditions. Rwy 29, std w/min climb of 390\u2019 per NM to 2200, or 2600-3 for climb "
    "in visual conditions."
)
EED = {
    "2": (
        "Rwy 2, climb heading 015\u00b0 to 1700, then climbing right turn direct EED VORTAC, thence... ...climb in EED holding pattern "
        "(hold NW, right turns, 139\u00b0 inbound) to cross EED VORTAC at or above MEA for route of flight before proceeding on course. "
        "Or for climb in visual conditions cross Needles airport at or above 3400 before proceeding on course. When executing VCOA, "
        "notify ATC prior to departure."
    )
}
OVE_VCOA = (
    "Obtain ATC approval for VCOA when requesting IFR clearance. Climb in visual conditions to cross Oroville Muni airport "
    "south-westbound at or above 1000, then direct ILA VORTAC before proceeding on course."
)
OVE_2_31 = "Rwys 2, 31, climbing left turn to 5000 on heading 200\u00b0 direct ILA VORTAC before proceeding on course."
OVE_13_20 = "Rwys 13, 20, climbing right turn to 5000 on heading 210\u00b0 direct ILA VORTAC before proceeding on course."
OVE = {"2": OVE_2_31, "13": OVE_13_20, "20": OVE_13_20, "31": OVE_2_31}
JWN_TAKEOFF_MINIMUMS = (
    "Rwy 2, std w/min climb of 207\u2019 per NM to 1500, or alternatively, with std takeoff minimums and a normal 200\u2019 per NM climb "
    "gradient, departure must occur no later than 1900\u2019 prior to DER."
)
JWN_VCOA = (
    "Rwy 2, obtain ATC approval for climb in visual conditions when requesting IFR clearance. Climb in visual conditions to cross "
    "John C Tune airport at or above 2300 before proceeding on course."
)
JWN = {
    "2": "Rwy 2, climb heading 018\u00b0 to 2300 before turning right.",
    "20": "Rwy 20, climb heading 198\u00b0 to 2400 before proceeding on course.",
}
LLN_TAKEOFF_MINIMUMS = "Rwy 35, 400-2\u00bc or std w/min climb of 251\u2019 per NM to 4000."
LLN = {"26": "Rwy 26, for climb in visual conditions cross Levelland Muni airport at or above 4400 before proceeding on course."}
ILI_TAKEOFF_MINIMUMS = "Rwy 36, std w/min climb of 400\u2019 per NM to 2900, or 3000-3 for climb in visual conditions."
ILI_VCOA = "Cross Iliamna airport at or above 2900 MSL before proceeding on course."
ILI_HOLD = "Climb in ILI NDB/DME holding pattern (south, right turn, 006\u00b0 inbound) to 4500 before proceeding enroute."
ILI = {
    "8": f"Rwy 8, climb to 2100, then climbing right turn via 281\u00b0 bearing to ILI NDB. {ILI_HOLD}",
    "18": f"Rwy 18, climb to 2100, then climbing left turn via 331\u00b0 bearing to ILI NDB. {ILI_HOLD}",
    "26": f"Rwy 26, climb heading 243\u00b0 to 2100, then climbing left turn via 044\u00b0 bearing to ILI NDB. {ILI_HOLD}",
    "36": f"Rwy 36, climb to 2900, then climbing left turn via 141\u00b0 bearing to ILI NDB. {ILI_HOLD}",
}


def _airport_record(departure_by_runway: dict[str, str], takeoff_minimums: str | None, vcoa: str | None) -> dict[str, Any]:
    return {
        "ident": "TEST",
        "icao": None,
        "referral": None,
        "departure_by_runway": {runway: [{"text": text, "takeoff_minimums": None}] for runway, text in departure_by_runway.items()},
        "sections": {"takeoff_minimums": takeoff_minimums, "vcoa": vcoa},
    }


def _clause_vcoa_minimums(record: dict[str, Any], runway: str) -> dict[str, Any] | None:
    (clause,) = [clause for clause in odps.parse_airport(record) if clause["runway"] == runway]
    assert clause["vcoa"] is not None, clause
    return clause["vcoa"]["minimums"]


@pytest.mark.parametrize(
    ("record", "runway", "minimums"),
    [
        pytest.param(_airport_record(VBG, VBG_TAKEOFF_MINIMUMS, VBG_VCOA), "30", {"ceiling_ft": 1700, "visibility_sm": 2.5}, id="d-VBG-30"),
        pytest.param(_airport_record(N23, N23_TAKEOFF_MINIMUMS, None), "ALL", {"ceiling_ft": 1600, "visibility_sm": 3}, id="e-N23-ALL"),
        pytest.param(_airport_record(GAD, GAD_TAKEOFF_MINIMUMS, None), "ALL", {"ceiling_ft": 1300, "visibility_sm": 3}, id="e-GAD-ALL"),
        pytest.param(_airport_record(EED, EED_TAKEOFF_MINIMUMS, None), "2", {"ceiling_ft": 2600, "visibility_sm": 3}, id="e-EED-2"),
        pytest.param(_airport_record(OVE, OVE_TAKEOFF_MINIMUMS, OVE_VCOA), "2", {"ceiling_ft": 1000, "visibility_sm": 2.5}, id="a-OVE-2"),
        pytest.param(_airport_record(OVE, OVE_TAKEOFF_MINIMUMS, OVE_VCOA), "13", {"ceiling_ft": 1000, "visibility_sm": 2.5}, id="e-OVE-13"),
        pytest.param(_airport_record(OVE, OVE_TAKEOFF_MINIMUMS, OVE_VCOA), "20", {"ceiling_ft": 1000, "visibility_sm": 2.5}, id="e-OVE-20"),
        pytest.param(_airport_record(OVE, OVE_TAKEOFF_MINIMUMS, OVE_VCOA), "31", None, id="b-OVE-31"),
        pytest.param(_airport_record(JWN, JWN_TAKEOFF_MINIMUMS, JWN_VCOA), "2", None, id="b-JWN-2"),
        pytest.param(_airport_record(LLN, LLN_TAKEOFF_MINIMUMS, None), "26", None, id="e_none-LLN-26"),
        pytest.param(_airport_record(ILI, ILI_TAKEOFF_MINIMUMS, ILI_VCOA), "8", {"ceiling_ft": 3000, "visibility_sm": 3}, id="e-ILI-8"),
        pytest.param(_airport_record(ILI, ILI_TAKEOFF_MINIMUMS, ILI_VCOA), "18", {"ceiling_ft": 3000, "visibility_sm": 3}, id="e-ILI-18"),
        pytest.param(_airport_record(ILI, ILI_TAKEOFF_MINIMUMS, ILI_VCOA), "26", {"ceiling_ft": 3000, "visibility_sm": 3}, id="e-ILI-26"),
        pytest.param(_airport_record(ILI, ILI_TAKEOFF_MINIMUMS, ILI_VCOA), "36", {"ceiling_ft": 3000, "visibility_sm": 3}, id="a-ILI-36"),
    ],
)
def test_clause_vcoa_minimums_follow_ruling_r_d(record: dict[str, Any], runway: str, minimums: dict[str, Any] | None) -> None:
    assert _clause_vcoa_minimums(record, runway) == minimums


def test_vbg_12_without_a_departure_clause_takes_the_minimums_of_its_vcoa_paragraph() -> None:
    """VBG 12 has a non-VCOA TAKEOFF MINIMUMS entry and no DEPARTURE clause; its VCOA paragraph gives 1700-2\u00bd (rules d before b)."""
    minimums = odps.vcoa_minimums_by_runway(VBG_TAKEOFF_MINIMUMS)
    assert odps.clause_vcoa_minimums("12", minimums, VBG_VCOA) == {"ceiling_ft": 1700, "visibility_sm": 2.5}


def test_vcoa_minimums_after_for_climb_in_visual_conditions() -> None:
    assert odps.vcoa_minimums("Rwys 12, 30, for climb in visual conditions 1700-2\u00bd. Obtain ATC approval") == {
        "ceiling_ft": 1700,
        "visibility_sm": 2.5,
    }


def test_two_different_vcoa_minimums_elsewhere_give_none() -> None:
    minimums = {"6": {"ceiling_ft": 1300, "visibility_sm": 3}, "24": {"ceiling_ft": 1500, "visibility_sm": 3}}
    assert odps.clause_vcoa_minimums("ALL", minimums, None) is None


# --- loader warnings: a hold's altitude from its sector crossings, a hold with no pattern, heading 000 -------------------

CAG_7 = (
    "Rwy 7, climb direct to CHE VOR/DME, or for climb in visual conditions, cross Craig-Moffat airport at or above "
    "8500 then proceed on CHE R-247 to CHE VOR/DME, thence.... ...aircraft departing CHE VOR/DME on radials "
    "214\u00b0 CW 296\u00b0 climb on course. All other aircraft climb in holding pattern (hold NW, right turns, "
    "108\u00b0 inbound) to cross CHE VOR/DME at or above; radials 297\u00b0 CW 076\u00b0 11500, radials 077\u00b0 "
    "CW 114\u00b0 10200, radials 115\u00b0 CW 213\u00b0 11600. When executing VCOA, notify ATC prior to departure."
)


SBD_6 = (
    "Rwy 6, climbing right turn. All aircraft climb direct PDZ VORTAC. Aircraft departing PDZ R-091 CW R-140 and "
    "R-231 CW R-280 climb on course. All others continue climb in PDZ holding pattern (Hold NE, right turns, "
    "210\u00b0 inbound) to cross PDZ VORTAC at or above: R-281 CW R-090, 7700; R-141 CW R-230, 4900."
)


REI_26 = (
    "Rwy 26, climbing left turn direct PDZ VORTAC. Aircraft departing PDZ VORTAC R-091 CW R-140 and R-231 CW R-280 "
    "climb on course. All others continue to PDZ VORTAC holding pattern (hold NE, right turns, 210\u00b0 inbound) "
    "to cross PDZ VORTAC at or above, R-281 CW R-090, 7700 and continue climb on course; R-141 CW R-230, 4900 and "
    "continue climb on course."
)


IGM_ALL = (
    "Climb northbound on IGM R-010 until reaching 6000; reverse course to the left and continue climb to 9000 "
    "direct to IGM. If unable to cross IGM at 9000 continue climb in IGM holding pattern (SW, left turns, "
    "027\u00b0 inbound)."
)


TEX_27 = (
    "Rwy 27, climb to 12000 on heading 276\u00b0 and the ETL R-096 to ETL VOR/DME. For aircraft departing V-382 "
    "southeast bound, continue climb-in-hold to 14200."
)


IWK_36 = "Rwy 36, climb on heading 000\u00b0 to 2000 before turning right."


def _holds(legs: list[dict[str, Any]]) -> list[dict[str, Any]]:
    return [leg for leg in legs if leg["type"] == "HA"]


def _sector_notes(clause: dict[str, Any]) -> list[dict[str, Any]]:
    return [note["sector_altitudes"] for note in clause["notes"] if "sector_altitudes" in note]


def test_craig_7_hold_climbs_to_the_highest_sector_crossing_in_the_ifr_path_and_the_vcoa() -> None:
    clause = odps.parse_clause("7", CAG_7, None, None)
    sectors = [{"from": 297, "to": 76, "at_or_above": 11500}, {"from": 77, "to": 114, "at_or_above": 10200}]
    sectors.append({"from": 115, "to": 213, "at_or_above": 11600})
    assert _sector_notes(clause) == [{"fix": "CHE", "sectors": sectors}]
    holds = _holds(clause["legs"]) + _holds(clause["vcoa"]["legs"])
    assert [hold["altitude"] for hold in holds] == [{"at_or_above": 11600, "at_or_below": None}] * 2


def test_san_bernardino_6_hold_climbs_to_the_highest_sector_crossing() -> None:
    clause = odps.parse_clause("6", SBD_6, None, None)
    sectors = [{"from": 281, "to": 90, "at_or_above": 7700}, {"from": 141, "to": 230, "at_or_above": 4900}]
    assert _sector_notes(clause) == [{"fix": "PDZ", "sectors": sectors}]
    assert [hold["altitude"]["at_or_above"] for hold in _holds(clause["legs"])] == [7700]


def test_rialto_26_reads_both_sectors_each_followed_by_continue_climb_on_course() -> None:
    clause = odps.parse_clause("26", REI_26, None, None)
    sectors = [{"from": 281, "to": 90, "at_or_above": 7700}, {"from": 141, "to": 230, "at_or_above": 4900}]
    assert _sector_notes(clause) == [{"fix": "PDZ", "sectors": sectors}]
    assert [hold["altitude"]["at_or_above"] for hold in _holds(clause["legs"])] == [7700]


def test_imperial_hold_if_unable_to_cross_climbs_to_the_crossing_altitude() -> None:
    clause = odps.parse_clause("ALL", IGM_ALL, None, None)
    assert [hold["altitude"]["at_or_above"] for hold in _holds(clause["legs"])] == [9000]


def _without_when(notes: list[dict[str, Any]]) -> list[dict[str, Any]]:
    return [{key: {k: v for k, v in value.items() if k != "when"} for key, value in note.items()} for note in notes]


def test_rialto_26_continue_to_the_holding_pattern_parses_as_san_bernardino_6_does() -> None:
    rialto, san_bernardino = odps.parse_clause("26", REI_26, None, None), odps.parse_clause("6", SBD_6, None, None)
    assert rialto["status"] == "parsed", rialto["unparsed"]
    assert _compact(rialto["legs"])[1:] == _compact(san_bernardino["legs"])[1:]
    assert _without_when(rialto["notes"]) == _without_when(san_bernardino["notes"])


def test_imperial_reverse_course_to_the_left_turns_the_direct_leg_left() -> None:
    clause = odps.parse_clause("ALL", IGM_ALL, None, None)
    assert clause["status"] == "parsed", clause["unparsed"]
    assert [(leg["type"], leg["turn"]) for leg in clause["legs"]] == [("CA", None), ("DF", "L"), ("HA", None)]


LVS_32 = (
    "Rwy 32, turn right. Departures via FTI VORTAC R-001 CW R-215 climb on course. Departures via FTI VORTAC R-216 CW "
    "R-360 proceed direct FTI VORTAC. Climb in FTI VORTAC holding pattern (hold north, left turn, 192\u00b0 inbound) to "
    "cross FTI at airway MEA/MCA. (NOTE: Climb in hold not authorized for turbojet aircraft)."
)


def test_las_vegas_32_climb_in_hold_not_authorised_for_turbojets_is_a_typed_note() -> None:
    clause = odps.parse_clause("32", LVS_32, None, None)
    assert clause["status"] == "parsed", clause["unparsed"]
    assert {"climb_in_hold_not_authorised": "turbojet"} in clause["notes"]
    assert not [note for note in clause["notes"] if "caution" in note]


def test_tex_27_climb_in_hold_without_a_pattern_holds_right_turns_and_leaves_the_course_to_the_export() -> None:
    clause = odps.parse_clause("27", TEX_27, None, None)
    assert [hold["hold"] for hold in _holds(clause["legs"])] == [{"inbound_course": None, "turn": "R", "side": None}]
    assert "hold_without_pattern" not in clause["guards"]


@pytest.mark.parametrize("text", ["for climb in visual conditions 1700-2500 MSL", "for climb in visual conditions 3000 12 NM"])
def test_minimums_after_for_climb_in_visual_conditions_end_at_a_boundary(text: str) -> None:
    assert odps.vcoa_minimums(text) is None


def test_an_all_runways_vcoa_entry_applies_to_a_runway_with_its_own_non_vcoa_entry() -> None:
    minimums = odps.vcoa_minimums_by_runway("Rwy 9, 300-1. All runways, 1000-3 for VCOA.")
    vcoa = "Rwy 9, climb in visual conditions to cross Example airport at or above 2000 before proceeding on course."
    assert odps.clause_vcoa_minimums("9", minimums, vcoa) == {"ceiling_ft": 1000, "visibility_sm": 3}


def test_heading_000_is_heading_360() -> None:
    assert [leg["heading"] for leg in odps.parse_clause("36", IWK_36, None, None)["legs"]] == [360]


# --- not a course: a radial/radial fix, crossing-altitude sectors, a turn point (YAAT-3962, YAAT-3963, YAAT-3964) -------------

RIV_32 = (
    "Rwy 32, climb left turn hdg between 150\u00b0 to 135\u00b0 CCW from der. Maximum 250K. For climb in visual conditions "
    "obtain ATC approval for VCOA when requesting IFR clearance. Climb in visual conditions. Within 4.5 NM of March ARB, to "
    "cross March ARB at or above 3700 MSL, then climb and maintain 6000 direct HDF VOR, then via HDF R-153 to HDF "
    "R-153/PDZ R-130, direct SKYES INT. Do not exceed 250K until passing SKYES. VCOA not available for Cat E aircraft."
)
TTD_7 = (
    "Rwy 7, climbing left turn to intercept BTG R-125 to BTG VORTAC. Continue climb on BTG R-329 within 10NM to cross BTG "
    "VORTAC at or above: BTG R-355 CW R-055 or R-085 CW R-115 5000. All others 2500."
)
TTD_VCOA = (
    "All runways, obtain ATC approval for VCOA when requesting IFR clearance. Climb in visual conditions to cross "
    "Portland-Troutdale airport northwest bound at or above 1300, then climb on BTG R-125 to BTG VORTAC. Continue climb on "
    "BTG R-329 within 10 NM to cross BTG VORTAC at or above: BTG R-355 CW R-055 or R-085 CW R-115 5000. All others 2500."
)
LAX_25 = (
    "Rwys 25L/R, turbojet climb to 2000 heading 251\u00b0, then climbing left turn, thence\u2026 non-turbojet climb to 2000 "
    "heading 251\u00b0, at the SMO R-154 turn left heading 200\u00b0, thence\u2026 ...climb direct SLI VORTAC, then climb on course."
)


def test_riverside_32_radial_radial_fix_ends_the_hdf_r153_leg_at_the_pdz_r130_crossing() -> None:
    clause = odps.parse_clause("32", RIV_32, None, None)
    legs = clause["legs"]
    assert [leg["type"] for leg in legs] == ["DF", "CR", "DF"]
    assert _compact(legs[1]) == {"type": "CR", "course": 153, "navaid": "PDZ", "radial": 130}
    assert "PDZ" not in clause["unparsed"]


def test_troutdale_r329_climb_is_a_right_turn_hold_at_btg_to_the_highest_sector() -> None:
    clause = odps.parse_clause("7", TTD_7, TTD_VCOA, None)
    sectors = [{"from": 355, "to": 55, "at_or_above": 5000}, {"from": 85, "to": 115, "at_or_above": 5000}]
    sectors += [{"from": 56, "to": 84, "at_or_above": 2500}, {"from": 116, "to": 354, "at_or_above": 2500}]
    assert _sector_notes(clause) == [{"fix": "BTG", "sectors": sectors}]
    assert _sector_notes(clause["vcoa"]) == [{"fix": "BTG", "sectors": sectors}]
    for part in (clause, clause["vcoa"]):
        legs = part["legs"]
        legs_read = [(leg["type"], leg["course"], leg["radial"], (leg["fix"] or {}).get("ident")) for leg in legs]
        assert legs_read == [("CF", 305, 125, "BTG"), ("HA", None, None, "BTG")]
        assert legs[1]["hold"] == {"inbound_course": 149, "turn": "R", "side": None}
        assert _compact(legs[1]["altitude"]) == _alt(5000)
        assert part["unparsed"] == ""
    assert "repeated_fix" not in clause["guards"]
    assert clause["status"] == "parsed"


def test_los_angeles_25_turn_point_is_a_heading_to_radial_leg_and_the_tail_after_the_engine_branches_is_guarded() -> None:
    clause = odps.parse_clause("25L", LAX_25, None, None)
    assert [note["branch"] for note in clause["notes"] if "branch" in note] == [
        {"when": "turbojet", "leg": 0},
        {"when": "non-turbojet", "leg": 1},
    ]
    assert _compact(clause["legs"][1:]) == [
        {"type": "VR", "heading": 251, "navaid": "SMO", "radial": 154, "altitude": _alt(2000)},
        {"type": "VM", "turn": "L", "heading": 200},
        {"type": "DF", "fix": {"ident": "SLI"}},
    ]
    assert "shared_tail_after_branches" in clause["guards"]
    assert clause["unparsed"] == "climbing left turn"  # the turbojet branch's turn, which the next branch drops
    assert clause["status"] == "partial"


# --- climb gradient "for" conditions --------------------------------------------------------------------------------

D76_24 = (
    "Rwy 24, climb on a heading between 110\u00b0 CW to 314\u00b0 from DER to 3700 before proceeding on course, or min climb of "
    "240\u2019 per NM to 2300 for a heading between 315\u00b0 CW to 063\u00b0, and min climb of 240\u2019 per NM to 2300 for a heading "
    "between 064\u00b0 CW to 109\u00b0."
)


def _gradients(clause: dict[str, Any]) -> list[dict[str, Any]]:
    return [note["climb_gradient"] for note in clause["notes"] if "climb_gradient" in note]


@pytest.mark.parametrize(
    ("text", "applies"),
    [
        pytest.param(
            (
                "Rwys 28L/R, climb on a heading between 256\u00b0 CW to 109\u00b0 from DER, or min climb of 230\u2019 per NM to 5000 "
                "for all other courses."
            ),
            {"kind": "other"},
            id="other-courses-MOD-28L",
        ),
        pytest.param(
            "Rwy 1, climb on a heading between 338\u00b0 CW to 195\u00b0 from DER, or min climb of 235\u2019/NM to 3000 for all other headings.",
            {"kind": "other"},
            id="other-headings-DLG-1",
        ),
        pytest.param(
            (
                "Rwy 8, climb on a heading between 258\u00b0 CW to 108\u00b0 from DER, or min climb of 352\u2019 per NM to 5000 for "
                "headings 109\u00b0 through 257\u00b0."
            ),
            {"kind": "headings", "headings": [{"from": 109, "to": 257}]},
            id="headings-through-SJU-8",
        ),
        pytest.param(
            (
                "Rwy 3, climb on a heading between 030\u00b0 CW 210\u00b0 from DER, or min. climb of 315\u2019 per NM to 3100 for "
                "headings from 211\u00b0 CW 029\u00b0."
            ),
            {"kind": "headings", "headings": [{"from": 211, "to": 29}]},
            id="headings-from-cw-TOG-3",
        ),
        pytest.param(
            (
                "Rwy 6, climbing left turn to a heading between 244\u00b0 CW to 286\u00b0 from DER to 3800 before proceeding on course, "
                "or min climb of 320\u2019 per NM to 2500 for a heading between 287\u00b0 CW to 243\u00b0."
            ),
            {"kind": "headings", "headings": [{"from": 287, "to": 243}]},
            id="heading-between-D76-6",
        ),
        pytest.param(
            "Rwy 2, diverse departures authorized only from 026\u00b0 CW to 206\u00b0, w/min climb of 302\u2019/NM to 600.",
            {"kind": "all"},
            id="null-NYG-2",
        ),
        pytest.param(
            (
                "Rwy 27, diverse departure NA. Departures authorized for military rotorcraft only. Climb on hdg 274\u00b0 to 2000 for "
                "vectors to assigned route w/min climb of 600\u2019/NM to 2000 for noise abatement."
            ),
            {"kind": "noise_abatement"},
            id="noise-abatement-NRS-27",
        ),
    ],
)
def test_climb_gradient_reads_who_it_applies_to(text: str, applies: dict[str, Any]) -> None:
    clause = odps.parse_clause(_runway(text), text, None, None)
    assert [gradient["applies"] for gradient in _gradients(clause)] == [applies]


def test_climb_gradient_keeps_the_raw_for_text_beside_applies() -> None:
    text = "Rwy 1, climb on a heading between 338\u00b0 CW to 195\u00b0 from DER, or min climb of 235\u2019/NM to 3000 for all other headings."
    gradient = _gradients(odps.parse_clause("1", text, None, None))[0]
    assert (gradient["ft_per_nm"], gradient["to"], gradient["for"]) == (235, 3000, "all other headings")


def test_climb_gradient_glued_two_heading_ranges_split_into_two_notes() -> None:
    clause = odps.parse_clause("24", D76_24, None, None)
    assert clause["status"] == "parsed"
    assert _gradients(clause) == [
        {
            "ft_per_nm": 240,
            "to": 2300,
            "for": "a heading between 315\u00b0 CW to 063\u00b0",
            "applies": {"kind": "headings", "headings": [{"from": 315, "to": 63}]},
        },
        {
            "ft_per_nm": 240,
            "to": 2300,
            "for": "a heading between 064\u00b0 CW to 109\u00b0",
            "applies": {"kind": "headings", "headings": [{"from": 64, "to": 109}]},
        },
    ]


def test_climb_gradient_for_text_no_form_reads_leaves_the_clause_partial() -> None:
    text = (
        "Rwy 14, climb on a heading between 318\u00b0 CW to 151\u00b0 from DER, or min climb of 320\u2019 per NM to 5100 for southbound departures."
    )
    clause = odps.parse_clause("14", text, None, None)
    assert clause["status"] == "partial"
    assert "southbound departures" in clause["unparsed"]
    assert "applies" not in _gradients(clause)[0]
