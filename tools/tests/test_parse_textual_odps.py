"""Tests for the runway-clause parser of tools/odp/build_textual_odps.py (part A2: clauses into coded legs).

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
    clause = odps.parse_clause(runway, text)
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


def test_climb_heading_to_altitude_before_turning_is_a_va_then_on_course() -> None:
    clause = odps.parse_clause("31", MER_31)
    assert _compact(clause["legs"]) == [{"type": "VA", "heading": 306, "altitude": _alt(1100)}]
    assert (clause["status"], clause["on_course"], clause["vcoa"], clause["heading_range"], clause["referral"]) == ("parsed", True, None, None, None)
    assert {"turn_on_course": "R"} in clause["notes"]


def test_inline_visual_climb_over_airport_is_the_vcoa() -> None:
    clause = odps.parse_clause("13", MER_13)
    assert _compact(clause["legs"]) == [{"type": "VA", "heading": 126, "altitude": _alt(2500)}]
    assert (clause["status"], clause["on_course"]) == ("parsed", True)
    assert (clause["vcoa"]["airport"], clause["vcoa"]["at_or_above"]) == ("Castle", 2200)
    assert {"turn_on_course": "L"} in clause["notes"]


@pytest.mark.parametrize(("runway", "text", "turn", "heading"), [("26", BIH_26, "R", 360), ("35", BIH_35, "L", 290)])
def test_heading_thence_shared_tail_intercepts_the_radial_to_the_dme_fix(runway: str, text: str, turn: str, heading: int) -> None:
    clause = odps.parse_clause(runway, text)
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
    assert odps.parse_clause("32L", NUQ_32L)["on_course"] is True


def test_climbing_turn_direct_navaid_at_or_above_mea() -> None:
    assert _legs("14L", NUQ_14L) == [{"type": "DF", "turn": "R", "fix": {"ident": "OSI"}, "altitude": _alt("MEA")}]
    assert odps.parse_clause("14L", NUQ_14L)["on_course"] is True


def test_heading_and_inbound_radial_then_climb_in_holding_pattern() -> None:
    assert _legs("10L", MRY_10L) == [
        {"type": "VI", "turn": "L", "heading": 45},
        {"type": "CF", "course": 45, "fix": {"ident": "SNS"}, "navaid": "SNS", "radial": 225},
        {"type": "HA", "fix": {"ident": "SNS"}, "hold": {"inbound_course": 84, "turn": "L", "side": "W"}, "altitude": _alt("MEA/MCA")},
    ]


def test_heading_range_leaves_the_heading_to_the_controller() -> None:
    clause = odps.parse_clause("15", BAB_15)
    assert (clause["status"], clause["legs"]) == ("parsed", [])
    assert _compact(clause["heading_range"]) == {"from": 100, "to": 325, "clockwise": True}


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
    clause = odps.parse_clause("1", ACV_1)
    assert clause["status"] == "parsed", clause["unparsed"]
    assert _compact(clause["legs"]) == [{"type": "CF", "turn": "L", "course": 250, "fix": {"ident": "HOCUT"}, "navaid": "ACV", "radial": 250}]
    assert {"airway": "V27", "climb_to": "MEA"} in clause["notes"]


def test_referral_inside_a_runway_clause() -> None:
    clause = odps.parse_clause("12", C80_12)
    assert (clause["status"], clause["referral"], clause["legs"]) == ("parsed", "AVENAL", [])


def test_airport_referral_is_an_all_runways_clause() -> None:
    record = {"ident": "AAT", "icao": "KAAT", "referral": "BACHS", "departure_by_runway": {}, "sections": {"vcoa": None}}
    clauses = odps.parse_airport(record)
    assert [(c["runway"], c["status"], c["referral"], c["legs"]) for c in clauses] == [("ALL", "parsed", "BACHS", [])]


# --- shapes met in the corpus: each rule cites real texts, from two airports or one with the note why ---------------


def _leg_sig(leg: dict[str, Any]) -> str:
    parts = [leg["type"] + (f"({leg['turn']})" if leg["turn"] else "")]
    if leg["heading"] is not None:
        parts.append(f"h{leg['heading']}")
    if leg["course"] is not None:
        parts.append(f"c{leg['course']}")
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
    return " ".join(parts)


def _sig(clause: dict[str, Any]) -> str:
    """A one-line reading of a clause: its legs, on course, heading range, VCOA, referral and note keys."""
    text = " | ".join(_leg_sig(leg) for leg in clause["legs"])
    if clause["on_course"]:
        text += " +OC"
    if clause["heading_range"]:
        heading_range = clause["heading_range"]
        text += f" RANGE {heading_range['from']}-{heading_range['to']}{'CW' if heading_range['clockwise'] else 'CCW'}"
    if clause["vcoa"]:
        text += " VCOA"
    if clause["referral"]:
        text += f" REF {clause['referral']}"
    keys = sorted({key for note in clause["notes"] for key in note})
    if keys:
        text += " [" + ",".join(keys) + "]"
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
            "DF(R) >CEC | HA >CEC hold346L [on_course_when,sector_altitudes]",
            id="sectors-CEC-12",
        ),
        pytest.param(
            (
                "Rwy 7, turn right. All aircraft, climb direct MTU VOR/DME. Aircraft departing MTU VOR/DME R-040 CW "
                "R-150, climb on course. All others continue climb in MTU holding pattern (NE, right turns, 213\u00b0 "
                "inbound) to cross MTU VOR/DME; R-151 CW R-290 at or above 8000; R-291 CW R-039 at or above 10000. "
                "Then climb on course."
            ),
            "DF(R) >MTU | HA >MTU hold213R +OC [on_course_when,sector_altitudes]",
            id="sectors-74V-7",
        ),
        pytest.param(
            (
                "Rwy 25, climbing right turn. All aircraft continue climb direct to PDZ VORTAC. Aircraft departing "
                "PDZ R-091 CW R-140 and R-231 CW R-280 climb on course. All others continue climb in PDZ VORTAC "
                "holding pattern (hold northeast, right turns, 210\u00b0 inbound) to cross PDZ VORTAC at or above: R-141 "
                "CW R-230 4000, R-281 CW R-090 6700."
            ),
            "DF(R) >PDZ | HA >PDZ hold210R [on_course_when,sector_altitudes]",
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
            "VI(L) h53 | CF c95 VNYR95 >DARTS | HA >DARTS hold95R @7100 [on_course_when]",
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
            "VD h33 LUF d4 RANGE 323-3CW [expect_radar_vectors]",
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
            "RANGE 256-54CW [heading_range,heading_range_alternatives]",
            id="range_alternatives-SXQ-7",
        ),
        pytest.param(
            (
                "Rwy 26, climb on a heading between 313\u00b0 CW to 083\u00b0 or 219\u00b0 CCW to 083\u00b0 from DER. All other courses: "
                "climbing left turn, thence... ...direct DEN VOR/DME, climb in DEN VOR/DME holding pattern (hold "
                "South, right turns, 343\u00b0 inbound) to 16500 before proceeding on course."
            ),
            "DF(L) >DEN | HA >DEN hold343R @16500 +OC RANGE 313-83CW [heading_range,legs_for_other_courses]",
            id="range_alternatives-DEN-26",
        ),
        pytest.param(
            (
                "Rwy 13, climb on heading between 133\u00b0 CW to 185\u00b0 from DER or climb on heading between 313\u00b0 CW to "
                "133\u00b0 from DER to 2700 before proceeding on course or min. climb of 250\u2019 per NM to 2000 for all "
                "other courses."
            ),
            "+OC RANGE 133-185CW [climb_gradient,heading_range,heading_range_alternatives]",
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
            "CF(L) c19 DENR199 >DEN | HA >DEN hold343R @16500 +OC RANGE 350-162CW [legs_for_other_courses]",
            id="other_courses-APA-17L",
        ),
        pytest.param(
            (
                "Rwy 3, climb on a heading between 350\u00b0 CW to 160\u00b0 from DER. All other courses, climbing right turn "
                "heading 147\u00b0 to intercept DEN VOR/DME R-284 to DEN VOR/DME, thence... ...climb in DEN VOR/DME "
                "holding pattern (hold south, right turn, 343\u00b0 inbound) to 16500 before proceeding on course."
            ),
            "VI(R) h147 | CF c104 DENR284 >DEN | HA >DEN hold343R @16500 +OC RANGE 350-160CW [legs_for_other_courses]",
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
            "DF(L) >CCR | HA >CCR hold191L @3400 +OC [on_course_when]",
            id="route_on_course-CCR-1L",
        ),
        pytest.param(
            (
                "Rwy 12, climbing right turn heading 134\u00b0 to intercept the PXN VORTAC R-061 to MENDO INT. Aircraft "
                "departing MENDO INT heading 230\u00b0 CW 150\u00b0, climb on course. All others, climb in MENDO INT holding "
                "pattern (hold NE, right turns, 241\u00b0 inbound) to cross MENDO INT at or above 3000 before proceeding "
                "on course."
            ),
            "VI(R) h134 | CF c61 PXNR61 >MENDO | HA >MENDO hold241R @3000 +OC [on_course_when]",
            id="route_on_course-F34-12",
        ),
        pytest.param(
            ("Rwy 15, climb to 1000 then climbing left turn heading 100\u00b0 to intercept RBL VORTAC R-140 to 5000 before proceeding on course."),
            "VA @1000 | VI(L) h100 | CA c140 RBLR140 @5000 +OC [runway_heading]",
            id="climb_to_then-O37-15",
        ),
        pytest.param(
            "Rwy 13, climb runway heading to 3100, then climbing right turn via LIN R-085 to LIN VOR/DME.",
            "VA @3100 | CF(R) c265 LINR85 >LIN [runway_heading]",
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
            "VI(L) h140 | CF c150 BLDR150 d21 >LYNSY @7600 [speed_max_kias,until]",
            id="speed-BVU-27",
        ),
        pytest.param(
            (
                "Rwy 21, climbing right turn on a heading between 270\u00b0 CW to 030\u00b0 from DER to 1700 before proceeding "
                "on course. Do not exceed 150K until reaching 1700\u2019 MSL."
            ),
            "+OC RANGE 270-30CW [speed_max_kias,until]",
            id="speed-12N-21",
        ),
        pytest.param(
            (
                "Rwy 25: climb on a heading between 260\u00b0 CW to 067\u00b0 from DER. VCOA all runways: obtain ATC approval "
                "for VCOA when requesting IFR clearance. Climb in visual conditions to cross Kokhanok airport at or "
                "above 2700 before proceeding on course."
            ),
            "RANGE 260-67CW VCOA [vcoa_atc_approval]",
            id="vcoa_approval-9K2-25",
        ),
        pytest.param(
            "Rwy 18, south and west departures (180\u00b0 CW 270\u00b0) climb to 2000 via runway heading before proceeding on course.",
            "VA @2000 +OC [applies_to_courses,runway_heading]",
            id="course_sector-AAO-18",
        ),
        pytest.param(
            ("Rwy 15, south and west departures (140\u00b0 CW 360\u00b0), climb via heading 130\u00b0 to 2400 before turning right on course."),
            "VA h130 @2400 +OC [applies_to_courses,turn_on_course]",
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
            "VA h177 @7900 | CF(R) c313 SWRR133 >SWR +OC",
            id="intercept_and_climb_on-TVL-18",
        ),
        pytest.param(
            "Rwy 31, climb via heading 311\u00b0 to 3000, then climbing left turn via Linden (LIN) VOR/DME R-029 to LIN VOR/DME.",
            "VA h311 @3000 | CF(L) c209 LINR29 >LIN",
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
            "VCOA [vcoa_atc_approval]",
            id="vcoa_approval-PLK-30",
        ),
        pytest.param(
            "Rwy 27, northwest departures (270-050) climb heading 274\u00b0 to 2000 before proceeding on course.",
            "VA h274 @2000 +OC [applies_to_courses]",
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
    clause = odps.parse_clause(_runway(text), text)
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
    clause = odps.parse_clause(_runway(text), text)
    found = {key for note in clause["notes"] for key in note} | {leg["type"] for leg in clause["legs"]}
    found |= {field for field in ("referral", "heading_range") if clause[field]}
    assert absent not in found


def test_text_the_parser_cannot_read_is_kept_as_the_remainder() -> None:
    clause = odps.parse_clause(
        "17",
        (
            "Rwy 17, climb direct MOG NDB. Continue climb to 10000 in MOG holding pattern (hold N, right turns, "
            "176\u00b0 inbound). All aircraft depart MOG NDB at or above MEA for route of flight."
        ),
    )
    assert (clause["status"], clause["unparsed"]) == ("partial", "depart MOG NDB at or above MEA")


def test_remainder_pattern_hides_numbers_and_idents() -> None:
    assert odps.remainder_pattern("cross ALDER at or above 4000") == "cross ID at or above N"


def test_vcoa_section_crossing_with_a_hyphenated_direction() -> None:
    vcoa = odps.parse_vcoa(
        "Obtain ATC approval for VCOA when requesting IFR clearance. Climb in visual conditions to cross "
        "Oroville Muni airport south-westbound at or above 1000, then direct ILA VORTAC before proceeding on "
        "course."
    )
    assert (vcoa["airport"], vcoa["at_or_above"]) == ("Oroville Muni", 1000)
