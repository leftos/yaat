"""Tests for the ODP export of tools/odp (parsed clauses into the ARTCC Odps sidecars).

The airport records are the extractor fixtures in fixtures/odp/ (cycle 2612). The NASR tables are row cuts of
the cycle 2612 28-day CSV subscription in fixtures/odp/nasr/: the header and the rows these tests use. Nothing
here touches the network.
"""

from __future__ import annotations

import importlib.util
import json
import sys
import zipfile
from datetime import date
from pathlib import Path
from typing import Any

import pytest

TOOLS_DIR = Path(__file__).resolve().parents[1]
FIXTURES = Path(__file__).resolve().parent / "fixtures" / "odp"
NASR_FIXTURES = FIXTURES / "nasr"
USAGE_EXIT = 2
sys.path.insert(0, str(TOOLS_DIR / "odp"))

import nasr  # noqa: E402  (tools/odp is a script folder, not a package)
import odp_export  # noqa: E402  (imported after the sys.path entry above)


def _load_module() -> Any:
    spec = importlib.util.spec_from_file_location("build_textual_odps", TOOLS_DIR / "odp" / "build_textual_odps.py")
    assert spec is not None and spec.loader is not None
    module = importlib.util.module_from_spec(spec)
    sys.modules["build_textual_odps"] = module
    spec.loader.exec_module(module)
    return module


odps = _load_module()
_airac_spec = importlib.util.spec_from_file_location("airac", TOOLS_DIR / "airac.py")
assert _airac_spec is not None and _airac_spec.loader is not None
airac = importlib.util.module_from_spec(_airac_spec)
_airac_spec.loader.exec_module(airac)


def _cycles(first: str, last: str) -> list[str]:
    cycles = [first]
    while cycles[-1] != last:
        cycles.append(airac.next_cycle(cycles[-1], 1))
    return cycles


def _record(fixture: str) -> dict[str, Any]:
    return json.loads((FIXTURES / f"{fixture}.json").read_text(encoding="utf-8"))


def _procedures(fixture: str) -> dict[str, dict[str, Any]]:
    return {clause["runway"]: odp_export.procedure_record(clause) for clause in odps.parse_airport(_record(fixture))}


def _legs_document(*fixtures: str) -> dict[str, Any]:
    return odps.parse_volume({"cycle": "2612", "volume": "SW-2", "airports": [_record(fixture) for fixture in fixtures]})


@pytest.fixture(scope="module")
def lookup() -> nasr.Nasr:
    return nasr.Nasr(NASR_FIXTURES)


# --- step 1: a clause in the Odps schema ---------------------------------------------------------


def test_castle_31_is_a_heading_to_altitude_then_on_course_right() -> None:
    procedure = _procedures("castle-mer")["31"]
    assert [(leg["type"], leg["heading"], leg["altitude"]) for leg in procedure["legs"]] == [("VA", 306, {"atOrAbove": 1100, "atOrBelow": None})]
    assert procedure["onCourse"] is True
    assert procedure["onCourseTurn"] == "R"
    assert procedure["notes"] == []


def test_castle_13_carries_the_vcoa_over_castle_at_or_above_2200() -> None:
    vcoa = _procedures("castle-mer")["13"]["vcoa"]
    assert (vcoa["airport"], vcoa["atOrAbove"], vcoa["onCourse"]) == ("Castle", 2200, True)


def test_castle_13_vcoa_minimums_are_2200_and_3_miles() -> None:
    vcoa = _procedures("castle-mer")["13"]["vcoa"]
    assert vcoa["minimums"] == {"ceilingFt": 2200, "visibilitySm": 3}
    assert vcoa["crossDirection"] is None


def test_buchanan_1l_vcoa_carries_the_atc_approval_note_and_its_minimums() -> None:
    vcoa = _procedures("buchanan-ccr")["1L"]["vcoa"]
    assert vcoa["notes"] == [{"vcoa_atc_approval": True}]
    assert vcoa["minimums"] == {"ceilingFt": 3700, "visibilitySm": 3}


def test_vcoa_crossing_direction_nut_tree_20_eastbound_oroville_2_south_westbound() -> None:
    assert _procedures("nut-tree-vcb")["20"]["vcoa"]["crossDirection"] == "eastbound"
    assert _procedures("oroville-ove")["2"]["vcoa"]["crossDirection"] == "south-westbound"


def test_oroville_31_has_no_vcoa_minimums_and_the_summary_lists_each_runway_without() -> None:
    procedures = _procedures("oroville-ove")
    documents = [
        odp_export.airport_document(airport, _legs_document("oroville-ove"), "ZOA", None, [])
        for airport in _legs_document("oroville-ove")["airports"]
    ]
    assert procedures["31"]["vcoa"]["minimums"] is None
    assert procedures["2"]["vcoa"]["minimums"] == {"ceilingFt": 1000, "visibilitySm": 2.5}
    lines = odp_export.summary_lines("ZOA", documents)
    assert lines[0].endswith(", 4 VCOAs (1 without minimums)")
    assert lines[1:] == ["  no VCOA minimums OVE 31"]


def test_bishop_26_has_three_route_altitudes_and_nikol_at_or_above_11000() -> None:
    procedure = _procedures("bishop-bih")["26"]
    assert procedure["routeAltitudes"] == [
        {"fix": "NIKOL", "route": "V244 westbound", "atOrAbove": 13100},
        {"fix": "NIKOL", "route": "V381 southeast bound", "atOrAbove": 13000},
        {"fix": "NIKOL", "route": "T298 westbound or T259 westbound", "atOrAbove": 12200},
    ]
    nikol = procedure["legs"][-1]
    assert (nikol["type"], nikol["fix"]["ident"], nikol["altitude"]["atOrAbove"]) == ("CF", "NIKOL", 11000)


def test_alturas_all_is_the_bachs_referral() -> None:
    procedure = _procedures("alturas-aat")["ALL"]
    assert procedure["referral"] == {"name": "BACHS", "sidId": None}
    assert procedure["legs"] == []


# --- step 2: NASR readers --------------------------------------------------------------------------


def test_nasr_artcc_of_castle_is_zoa(lookup: nasr.Nasr) -> None:
    assert lookup.artcc_of("MER") == "ZOA"


def test_nasr_osi_segments_include_v25_toward_sfo_at_4700(lookup: nasr.Nasr) -> None:
    assert {"airway": "V25", "toward": "SFO", "mea": 4700, "mca": None, "moca": None} in [segment.record() for segment in lookup.segments_at("OSI")]


def test_nasr_eastbound_from_lin_on_v244_takes_the_e_bnd_mea_15300(lookup: nasr.Nasr) -> None:
    # V244 LIN-MERPH, course 077: MIN_ENROUTE_ALT 6400 W BND, MIN_ENROUTE_ALT_OPPOSITE 15300 E BND
    merph = [segment for segment in lookup.segments_at("LIN") if (segment.airway, segment.toward) == ("V244", "MERPH")]
    assert [segment.mea for segment in merph] == [15300]


def test_nasr_airway_gap_row_is_not_a_segment(lookup: nasr.Nasr) -> None:
    # V108 LIN-EKR is a gap row (AWY_SEG_GAP_FLAG Y, no course)
    assert [segment.toward for segment in lookup.segments_at("LIN") if segment.airway == "V108"] == []


def test_nasr_nikol_mcas_are_the_published_crossings(lookup: nasr.Nasr) -> None:
    crossings = {(segment.airway, segment.toward, segment.mca) for segment in lookup.segments_at("NIKOL") if segment.mca is not None}
    assert crossings == {("V244", "CFVGJ", 13100), ("V381", "EVERR", 13000), ("T259", "WEXIM", 12200), ("T298", "SMURA", 12200)}


def test_nasr_cycle_2612_takes_effect_26_nov_2026() -> None:
    assert nasr.cycle_date("2612") == date(2026, 11, 26)
    assert nasr.zip_name("2612") == "26_Nov_2026_CSV.zip"


@pytest.mark.parametrize("cycle", _cycles("2501", "2713"))
def test_nasr_cycle_date_agrees_with_airac(cycle: str) -> None:
    assert nasr.cycle_date(cycle) == airac.cycle_date(cycle)


def test_nasr_bachs_at_alturas_is_bachs2(lookup: nasr.Nasr) -> None:
    assert lookup.sid_id("BACHS", "AAT") == "BACHS2"


def test_nasr_referral_naming_the_amendment_matches(lookup: nasr.Nasr) -> None:
    assert lookup.sid_id("BINAL TWO", "OUL") == "BINAL2"


def test_nasr_referral_with_a_typographic_apostrophe_matches(lookup: nasr.Nasr) -> None:
    assert lookup.sid_id("COEUR D\u2019ALENE", "COE") == "COE2"


# --- step 3: writer --------------------------------------------------------------------------------


def _export(lookup: nasr.Nasr, out: Path, *fixtures: str) -> list[str]:
    return odp_export.export([_legs_document(*fixtures)], ["ZOA", "ZSE"], lookup, out)


def _files(out: Path) -> dict[str, bytes]:
    return {path.relative_to(out).as_posix(): path.read_bytes() for path in sorted(out.rglob("*.json"))}


def test_writer_two_runs_are_byte_identical(lookup: nasr.Nasr, tmp_path: Path) -> None:
    _export(lookup, tmp_path / "a", "castle-mer", "bishop-bih", "alturas-aat")
    _export(lookup, tmp_path / "b", "castle-mer", "bishop-bih", "alturas-aat")
    first, second = _files(tmp_path / "a"), _files(tmp_path / "b")
    assert sorted(first) == ["ZOA/Odps/BIH.json", "ZOA/Odps/MER.json", "ZSE/Odps/AAT.json"]
    assert first == second
    assert b"\r" not in first["ZOA/Odps/MER.json"]


def test_writer_rerun_without_an_airport_removes_its_file(lookup: nasr.Nasr, tmp_path: Path) -> None:
    _export(lookup, tmp_path, "castle-mer", "bishop-bih", "alturas-aat")
    lines = _export(lookup, tmp_path, "castle-mer", "alturas-aat")
    assert sorted(_files(tmp_path)) == ["ZOA/Odps/MER.json", "ZSE/Odps/AAT.json"]
    assert f"  removed {(tmp_path / 'ZOA' / 'Odps' / 'BIH.json').as_posix()}" in lines


@pytest.mark.parametrize(
    ("ident", "name"),
    [("NUL", "NUL_.json"), ("con", "con_.json"), ("COM1", "COM1_.json"), ("OAK", "OAK.json"), ("COMX", "COMX.json")],
)
def test_sidecar_file_name_suffixes_a_reserved_windows_device_name(ident: str, name: str) -> None:
    assert odp_export.sidecar_file_name(ident) == name


# --- step 4: the export subcommand -----------------------------------------------------------------


def _main_export(tmp_path: Path, artcc: str) -> Path:
    legs = tmp_path / "legs" / "2612"
    if not legs.exists():
        legs.mkdir(parents=True)
        (legs / "SW-2.legs.json").write_text(json.dumps(_legs_document("castle-mer", "bishop-bih", "alturas-aat")), encoding="utf-8")
        (tmp_path / "cache" / "2612").mkdir(parents=True)
        with zipfile.ZipFile(tmp_path / "cache" / "2612" / "26_Nov_2026_CSV.zip", "w") as archive:
            for table in nasr.TABLES:
                archive.write(NASR_FIXTURES / table, table)
    out = tmp_path / "out"
    odps.main(["export", "--legs", str(legs), "--artcc", artcc, "--cache-dir", str(tmp_path / "cache"), "--out", str(out)])
    return out


def test_main_export_writes_the_fixture_airports_of_zoa(tmp_path: Path, capsys: pytest.CaptureFixture[str]) -> None:
    out = _main_export(tmp_path, "ZOA")
    assert capsys.readouterr().out.splitlines() == [
        "ZOA: 2 airports, 5 procedures, 5 parsed, 0 referrals (0 unresolved), 0 minimum altitudes (0 unknown), 4 VCOAs (0 without minimums)"
    ]
    mer = json.loads((out / "ZOA" / "Odps" / "MER.json").read_text(encoding="utf-8"))
    assert (mer["schema"], mer["airport"], mer["icao"], mer["artcc"], mer["cycle"], mer["volume"]) == (1, "MER", "KMER", "ZOA", "2612", "SW-2")
    assert [procedure["runway"] for procedure in mer["procedures"]] == ["13", "31"]


def test_main_export_lower_case_artcc_writes_the_zoa_files(tmp_path: Path, capsys: pytest.CaptureFixture[str]) -> None:
    out = _main_export(tmp_path, "ZOA")
    capsys.readouterr()
    _main_export(tmp_path, "zoa")
    lines = capsys.readouterr().out.splitlines()
    assert lines[0].startswith("ZOA: 2 airports")
    assert not any(line.startswith("  removed") for line in lines)
    assert sorted(_files(out)) == ["ZOA/Odps/BIH.json", "ZOA/Odps/MER.json"]


def test_main_export_unknown_artcc_exits_2_with_nothing_written(tmp_path: Path, capsys: pytest.CaptureFixture[str]) -> None:
    with pytest.raises(SystemExit) as exit_info:
        _main_export(tmp_path, "ZAO")
    assert exit_info.value.code == USAGE_EXIT
    assert "unknown ARTCC ZAO: not a RESP_ARTCC_ID in NASR" in capsys.readouterr().err
    assert not (tmp_path / "out").exists()


# --- a group's course sector from its `when` -----------------------------------------------------


@pytest.mark.parametrize(
    ("kind", "when", "sector"),
    [
        ("on_course_when", "departing on CCR VOR/DME R-150 clockwise R-110", {"from": 150, "to": 110, "clockwise": True}),
        ("on_course_when", "departing HNW VOR/DME R-180 CW R-303", {"from": 180, "to": 303, "clockwise": True}),
        ("on_course_when", "departing MENDO INT heading 230° CW 150°", {"from": 230, "to": 150, "clockwise": True}),
        ("on_course_when", "departing HNW VOR/DME R-303 CCW R-180", {"from": 303, "to": 180, "clockwise": False}),
        ("on_course_when", "departing on CCR VOR/DME R-110 counterclockwise R-150", {"from": 110, "to": 150, "clockwise": False}),
        ("branch", "departing OAK VORTAC radials 161° CW 336°", {"from": 161, "to": 336, "clockwise": True}),
        ("legs_for_other_courses", "All others", None),
        ("on_course_when", "departing northbound", None),
    ],
)
def test_group_sector_comes_from_its_when(kind: str, when: str, sector: dict[str, Any] | None) -> None:
    assert odp_export.group_record(kind, {"when": when, "leg": 1})["sector"] == sector


def test_group_sector_a_one_sector_when_writes_no_sectors_list() -> None:
    record = odp_export.group_record("on_course_when", {"when": "departing HNW VOR/DME R-180 CW R-303", "leg": 1})
    assert (record["sector"], "sectors" in record) == ({"from": 180, "to": 303, "clockwise": True}, False)


def test_group_sectors_a_two_sector_when_keeps_both_in_text_order() -> None:
    record = odp_export.group_record("on_course_when", {"when": "departing PDZ R-091 CW R-140 and R-231 CW R-280", "leg": 1})
    sectors = [{"from": 91, "to": 140, "clockwise": True}, {"from": 231, "to": 280, "clockwise": True}]
    assert (record.get("sectors"), "sector" in record) == (sectors, False)


def test_group_sector_a_note_carrying_from_and_to_keeps_it() -> None:
    value = {"when": "departing on CCR VOR/DME R-150 clockwise R-110", "leg": 0, "from": 10, "to": 90, "clockwise": False}
    assert odp_export.group_record("applies_to_courses", value)["sector"] == {"from": 10, "to": 90, "clockwise": False}


def test_summary_counts_an_unknown_minimum_altitude_and_lists_it() -> None:
    procedure = {"runway": "12", "status": "parsed", "referral": None, "minimumAltitudes": [{"fix": "FOO", "symbol": "MEA", "segments": []}]}
    assert odp_export.summary_lines("ZOA", [{"airport": "XYZ", "procedures": [procedure]}]) == [
        "ZOA: 1 airports, 1 procedures, 1 parsed, 0 referrals (0 unresolved), 1 minimum altitudes (1 unknown), 0 VCOAs (0 without minimums)",
        "  unknown minimum altitude XYZ 12 FOO MEA",
    ]


# --- an intercept leg's course: which way along the radial the fix lies ------------------------------


@pytest.mark.parametrize(
    ("airport", "intercept", "course"),
    [
        ("F34", ("PXN", 61, "MENDO"), 241),  # MENDO lies between PXN and Firebaugh on R-061: inbound
        ("O27", ("LIN", 124, "WRAPS"), 304),  # WRAPS lies between LIN and Oakdale on R-124: inbound
        ("MRY", ("SNS", 225, "SNS"), 45),
        ("FAT", ("FRA", 230, "FRA"), 50),
        ("PVF", ("HNW", 276, "HNW"), 96),
    ],
)
def test_intercept_course_flies_toward_the_fix_from_the_airport(
    lookup: nasr.Nasr, airport: str, intercept: tuple[str, int, str], course: int
) -> None:
    navaid, radial, fix = intercept
    leg = {"type": "CF", "course": radial, "navaid": navaid, "radial": radial, "fix": {"ident": fix}}
    assert odp_export.intercept_course(leg, None, airport, lookup) == course


def test_intercept_with_a_direction_word_keeps_the_parser_course_and_is_not_checked(lookup: nasr.Nasr) -> None:
    # CHD 4L: "to intercept TFD VORTAC R-350 southbound to TFD VORTAC", parsed as 170
    source = "to intercept TFD VORTAC R-350 southbound to TFD VORTAC"
    parsed = 170
    leg = {"type": "CF", "course": parsed, "navaid": "TFD", "radial": 350, "fix": {"ident": "TFD"}, "source": source}
    assert odp_export.check_courses([leg], "CHD", "4L", lookup) == []
    assert leg["course"] == parsed


def test_intercept_to_the_navaid_itself_without_a_cue_flies_inbound(lookup: nasr.Nasr) -> None:
    # BKE 8: "to BKE VOR/DME R-066 to BKE VOR/DME"; the airport lies 0.2 NM south of the VOR
    leg = {"type": "CF", "course": 66, "navaid": "BKE", "radial": 66, "fix": {"ident": "BKE"}, "source": "to BKE VOR/DME R-066 to BKE VOR/DME"}
    inbound = (leg["radial"] + 180) % 360
    assert odp_export.intercept_course(leg, None, "BKE", lookup) == inbound


@pytest.mark.parametrize(
    "source",
    [
        "to intercept PXN R- 061 inbound to MENDO INT",
        "to intercept PXN radial 061 inbound to MENDO INT",
        "to intercept PXN R-061.5 southbound to MENDO INT",
        "to intercept PXN R-061 \u00b0 outbound to MENDO INT",
        "and LIN VOR/DME R-124 (V-23) northbound to WRAPS INT",
    ],
)
def test_direction_cue_reads_every_radial_form_the_parser_reads(source: str) -> None:
    assert odp_export.has_direction_cue({"source": source})


def test_direction_cue_is_absent_from_a_bare_radial_to_a_fix() -> None:
    assert not odp_export.has_direction_cue({"source": "to intercept the PXN VORTAC R-061 to MENDO INT"})


@pytest.mark.parametrize(
    "source",
    [
        "intercept PXN R-061 EASTO INT",  # a fix named EAST-something, not a direction
        "intercept PXN R-061 westerly to MENDO",
        "PXN VOR 061 inbound",  # the R of VOR is no radial
    ],
)
def test_direction_cue_needs_whole_words(source: str) -> None:
    assert not odp_export.has_direction_cue({"source": source})


def _cf(navaid: str, radial: int, fix: str, source: str) -> dict[str, Any]:
    return {"type": "CF", "course": radial, "navaid": navaid, "radial": radial, "fix": {"ident": fix}, "source": source}


def test_bishop_26_bih_r322_to_nikol_is_flown_outbound(lookup: nasr.Nasr) -> None:
    checks: list[odp_export.CourseCheck] = []
    clause = next(clause for clause in odps.parse_airport(_record("bishop-bih")) if clause["runway"] == "26")
    procedure = odp_export.procedure_record(clause, airport="BIH", lookup=lookup, checks=checks)
    nikol = next(leg for leg in procedure["legs"] if (leg["fix"] or {}).get("ident") == "NIKOL")
    assert (nikol["navaid"], nikol["radial"], nikol["course"]) == ("BIH", 322, 322)
    assert [(check.fix, check.old, check.new) for check in checks] == [("NIKOL", 322, 322)]


def test_long_beach_8l_takes_p_from_the_previous_fix_sli_and_flies_r210_outbound(lookup: nasr.Nasr) -> None:
    legs = [
        {"type": "VA", "course": None, "navaid": None, "radial": None, "fix": None, "source": "on heading 076\u00b0 to 800"},
        {"type": "DF", "course": None, "navaid": None, "radial": None, "fix": {"ident": "SLI"}, "source": "direct SLI VORTAC"},
        _cf("SLI", 210, "PADDR", "on SLI VORTAC R-210 to PADDR INT"),
    ]
    checks = odp_export.check_courses(legs, "LGB", "8L", lookup)
    assert legs[-1]["course"] == legs[-1]["radial"]
    assert [(check.fix, check.new) for check in checks] == [("PADDR", 210)]


def test_a_vot_sharing_the_ident_never_wins_the_radial(lookup: nasr.Nasr) -> None:
    # the LAX VOT stands 9 NM from LGB, nearer than the LAX VORTAC; LGB 26L flies LAX VORTAC R-145 to PADDR
    long_beach = lookup.airport_position("LGB")
    assert long_beach is not None
    assert lookup.navaid_position("LAX", long_beach) == (33.93314911, -118.43201277)
    leg = _cf("LAX", 145, "PADDR", "and LAX VORTAC R-145 to PADDR INT")
    assert odp_export.intercept_course(leg, None, "LGB", lookup) == leg["radial"]


def test_a_leg_without_a_position_keeps_its_course_and_reports_it(lookup: nasr.Nasr) -> None:
    leg = _cf("OGD", 197, "STACO", "and OGD VORTAC R-197 to STACO INT")  # TVY 17; no TVY, OGD or STACO rows in the fixture
    checks = odp_export.check_courses([leg], "TVY", "17", lookup)
    assert leg["course"] == leg["radial"]
    assert odp_export.course_lines(checks) == [
        "odp-export: no position for TVY (TVY Rwy 17); course left at 197",
        "odp-export: 0 intercept legs checked, 0 course reversed, 0 off-radial",
    ]


SANDERSON_5 = (
    "Rwy 5, climbing right turn to intercept SEA R-230 to CARRO intersection. Or for climb in visual conditions: cross Sanderson Fld "
    "northeast bound at or above 1600, thence via SEA R-230 to cross CARRO intersection at or above 4000."
)


def test_sanderson_5_vcoa_leg_sea_r230_to_carro_is_checked_and_flown_inbound(lookup: nasr.Nasr) -> None:
    checks: list[odp_export.CourseCheck] = []
    procedure = odp_export.procedure_record(odps.parse_clause("5", SANDERSON_5, None, None), airport="SHN", lookup=lookup, checks=checks)
    inbound = (230 + 180) % 360
    assert [leg["course"] for leg in procedure["legs"] if leg["type"] == "CF"] == [inbound]
    assert [leg["course"] for leg in procedure["vcoa"]["legs"] if leg["type"] == "CF"] == [inbound]
    assert odp_export.course_lines(checks) == [
        "odp-export: 2 intercept legs checked, 2 course reversed, 0 off-radial",
        "  SHN Rwy 5 CF CARRO SEA R-230: 230 -> 050",
        "  SHN Rwy 5 VCOA CF CARRO SEA R-230: 230 -> 050",
    ]


def test_course_lines_list_the_unpositioned_legs_then_the_count_then_the_reversals() -> None:
    checks = [
        odp_export.CourseCheck("F34", "12", "MENDO", "PXN", 61, 61, 241),
        odp_export.CourseCheck("MRY", "10L", "SNS", "SNS", 225, 45, 45),
        odp_export.CourseCheck("TVY", "17", "STACO", "OGD", 197, 197, 197, missing="OGD"),
        odp_export.CourseCheck("SHN", "23", "CARRO", "SEA", 230, 230, 50, vcoa=True),
    ]
    assert odp_export.course_lines(checks) == [
        "odp-export: no position for OGD (TVY Rwy 17); course left at 197",
        "odp-export: 3 intercept legs checked, 2 course reversed, 0 off-radial",
        "  F34 Rwy 12 CF MENDO PXN R-061: 061 -> 241",
        "  SHN Rwy 23 VCOA CF CARRO SEA R-230: 230 -> 050",
    ]


def test_procedure_record_with_a_lookup_requires_the_checks_list(lookup: nasr.Nasr) -> None:
    with pytest.raises(ValueError, match="checks"):
        odp_export.procedure_record(odps.parse_clause("5", SANDERSON_5, None, None), airport="SHN", lookup=lookup)


def test_firebaugh_from_the_previous_fix_pxn_flies_r061_outbound_to_mendo(lookup: nasr.Nasr) -> None:
    # from the airport the same leg flies inbound (241, the Firebaugh 12 case): only the previous fix PXN makes it outbound
    legs = [
        {"type": "DF", "course": None, "navaid": None, "radial": None, "fix": {"ident": "PXN"}, "source": "direct PXN VORTAC"},
        _cf("PXN", 61, "MENDO", "to intercept the PXN VORTAC R-061 to MENDO INT"),
    ]
    checks = odp_export.check_courses(legs, "F34", "12", lookup)
    assert [(check.fix, check.new, check.missing) for check in checks] == [("MENDO", 61, None)]


def test_a_fix_at_the_navaid_flies_inbound_without_looking_up_the_previous_fix(lookup: nasr.Nasr) -> None:
    # synthetic: the fixture's PXNSY stands at the PXN VORTAC; no fix NOSUCH exists
    leg = _cf("PXN", 61, "PXNSY", "to intercept PXN R-061 to PXNSY")
    assert odp_export.intercept_course(leg, "NOSUCH", "F34", lookup) == (61 + 180) % 360


# --- a fix off the radial it is flown to, and airports outside the exported ARTCCs ---------------


def test_ramona_9_two_radial_fix_flies_jli_r263_to_robnn(lookup: nasr.Nasr) -> None:
    checks: list[odp_export.CourseCheck] = []
    clause = next(clause for clause in odps.parse_airport(_record("ramona-rnm")) if clause["runway"] == "9")
    procedure = odp_export.procedure_record(clause, airport="RNM", lookup=lookup, checks=checks)
    robnn = next(leg for leg in procedure["legs"] if (leg["fix"] or {}).get("ident") == "ROBNN")
    assert (robnn["type"], robnn["navaid"], robnn["radial"], robnn["course"]) == ("CF", "JLI", 263, 263)
    assert [(check.fix, check.old, check.new, check.off_radial) for check in checks] == [("ROBNN", 263, 263, None)]
    assert odp_export.course_lines(checks) == ["odp-export: 1 intercept legs checked, 0 course reversed, 0 off-radial"]


def test_a_radial_whose_fix_lies_off_it_is_reported_off_radial_and_kept(lookup: nasr.Nasr) -> None:
    # ROBNN lies on JLI R-263: 180 deg away from the JLI R-083 the old parse flew to it
    legs = [_cf("JLI", 83, "ROBNN", "R-083 to ROBNN INT")]
    checks = odp_export.check_courses(legs, "RNM", "9", lookup)
    assert legs[0]["course"] == legs[0]["radial"]
    assert [(check.fix, check.old, check.new, check.off_radial) for check in checks] == [("ROBNN", 83, 83, 180)]
    assert odp_export.course_lines(checks) == [
        "odp-export: 0 intercept legs checked, 0 course reversed, 1 off-radial",
        "odp-export: RNM Rwy 9 CF ROBNN lies 180 deg off JLI R-083",
    ]


def test_a_direction_cued_leg_whose_fix_lies_off_its_radial_is_reported_off_radial(lookup: nasr.Nasr) -> None:
    # Ramona 9's "JLI VORTAC R-083 westbound to ROBNN": the direction word says how to fly R-083, not that ROBNN is on it
    checks: list[odp_export.CourseCheck] = []
    clause = next(clause for clause in odps.parse_airport(_record("ramona-rnm-r083-westbound")) if clause["runway"] == "9")
    procedure = odp_export.procedure_record(clause, airport="RNM", lookup=lookup, checks=checks)
    robnn = next(leg for leg in procedure["legs"] if (leg["fix"] or {}).get("ident") == "ROBNN")
    assert (robnn["navaid"], robnn["radial"], robnn["course"]) == ("JLI", 83, 263)
    assert [(check.fix, check.old, check.new, check.off_radial) for check in checks] == [("ROBNN", 263, 263, 180)]
    assert odp_export.course_lines(checks) == [
        "odp-export: 0 intercept legs checked, 0 course reversed, 1 off-radial",
        "odp-export: RNM Rwy 9 CF ROBNN lies 180 deg off JLI R-083",
    ]


def test_export_reports_airports_of_an_artcc_it_was_not_asked_to_write(lookup: nasr.Nasr, tmp_path: Path, capsys: pytest.CaptureFixture[str]) -> None:
    odp_export.export([_legs_document("castle-mer", "alturas-aat")], ["ZOA"], lookup, tmp_path)
    err = capsys.readouterr().err.splitlines()
    assert "odp-export: 1 airports of ZSE not exported (AAT)" in err
    assert not any("of ZOA not exported" in line for line in err)
    assert (tmp_path / "ZOA" / "Odps" / "MER.json").exists()


FIREBAUGH_HOLD = (
    "Rwy 27, climb on heading 241\u00b0 and PXN R-061 to MENDO INT. For aircraft departing V-382 southeast bound, continue climb-in-hold to 14200."
)


def test_a_hold_without_a_pattern_takes_the_checked_course_of_the_leg_reaching_its_fix(lookup: nasr.Nasr) -> None:
    # MENDO lies between PXN and Firebaugh on R-061: the export flies the leg inbound, 241, and the hold on it
    checks: list[odp_export.CourseCheck] = []
    clause = odps.parse_clause("27", FIREBAUGH_HOLD, None, None)
    procedure = odp_export.procedure_record(clause, airport="F34", lookup=lookup, checks=checks)
    inbound = (61 + 180) % 360
    assert [leg["course"] for leg in procedure["legs"] if leg["type"] == "CF"] == [inbound]
    assert [leg["hold"] for leg in procedure["legs"] if leg["type"] == "HA"] == [{"inboundCourse": inbound, "turn": "R", "side": None}]


# --- a fix-less radial leg: the reciprocal when its published turn or its intercept angle reaches only that ---------------


def _radial(kind: str, navaid: str, radial: int, source: str, turn: str | None = None) -> dict[str, Any]:
    return {"type": kind, "turn": turn, "heading": None, "course": radial, "fix": None, "navaid": navaid, "radial": radial, "source": source}


def _heading(kind: str, heading: int | None, source: str, turn: str | None = None) -> dict[str, Any]:
    return {"type": kind, "turn": turn, "heading": heading, "course": None, "fix": None, "navaid": None, "radial": None, "source": source}


def _direct(fix: str, turn: str | None = None) -> dict[str, Any]:
    return {
        "type": "DF",
        "turn": turn,
        "heading": None,
        "course": None,
        "fix": {"ident": fix},
        "navaid": None,
        "radial": None,
        "source": f"direct {fix}",
    }


def test_nasr_runway_heading_is_the_true_alignment_less_the_airport_variation(lookup: nasr.Nasr) -> None:
    wray_17, miami_12 = 180 - 8, 119 + 5  # true alignment less the airport's variation: 8E, 5W
    assert lookup.runway_heading("RYA", "17") == wray_17
    assert lookup.runway_heading("MIA", "12") == miami_12
    assert lookup.runway_heading("KRYA", "17") == wray_17
    assert lookup.runway_heading("ALW", "2") == 36 - 14  # NASR's runway end is "02"
    assert lookup.runway_heading("RYA", "8") is None  # no such runway end


def test_wray_17_right_turn_via_ako_r084_reaches_only_the_reciprocal_and_flips_by_rule_a(lookup: nasr.Nasr) -> None:
    # RYA 17 "climbing right turn via AKO VOR/DME R-084 to 7000": from runway 172 a right turn reaches 264, not 084
    legs = [_radial("CA", "AKO", 84, "via AKO VOR/DME R-084 to 7000", "R")]
    checks = odp_export.radial_flips(legs, odp_export.CourseCheck.clause("RYA", "17"), lookup)
    assert legs[0]["course"] == (84 + 180) % 360
    assert odp_export.course_lines(checks) == [
        "odp-export: 0 intercept legs checked, 0 course reversed, 0 off-radial, 1 fix-less radial legs flipped",
        "odp-export: RYA Rwy 17 CA AKO R-084: 084 -> 264 (rule A)",
    ]


def test_rochester_33_heading_250_to_intercept_con_r095_flips_by_rule_b(lookup: nasr.Nasr) -> None:
    # DAW 33 "climb heading 327 to 800, then climbing left turn heading 250 to intercept CON VOR/DME R-095 to 3000": d is -155
    legs = [
        _heading("VA", 327, "climb heading 327\u00b0 to 800"),
        _heading("VI", 250, "climbing left turn heading 250\u00b0", "L"),
        _radial("CA", "CON", 95, "to intercept CON VOR/DME R-095 to 3000"),
    ]
    checks = odp_export.radial_flips(legs, odp_export.CourseCheck.clause("DAW", "33"), lookup)  # no DAW rows: the heading leg needs none
    assert legs[-1]["course"] == (95 + 180) % 360
    assert odp_export.course_lines(checks)[1:] == ["odp-export: DAW Rwy 33 CA CON R-095: 095 -> 275 (rule B)"]


@pytest.mark.parametrize(
    ("airport", "runway", "legs"),
    [
        # BLH 26 "climb to 1500 via heading 180 and BLH R-120, then climbing left turn direct BLH VORTAC": d is -60, kept
        ("BLH", "26", [_heading("VI", 180, "via heading 180\u00b0", "L"), _radial("CA", "BLH", 120, "and BLH R-120"), _direct("BLH", "L")]),
        # ALW 2 "climbing left turn ... on ALW VOR/DME R-201": a deliberate reversal, d is +179 from runway 022
        ("ALW", "2", [_radial("CA", "ALW", 201, "on ALW VOR/DME R-201", "L"), _direct("ALW", "R")]),
        # MIA 12 "climbing right turn to intercept DHP VORTAC R-125 to 1300": d is +1 from runway 124
        ("MIA", "12", [_radial("CA", "DHP", 125, "to intercept DHP VORTAC R-125 to 1300", "R")]),
    ],
    ids=["BLH-26-angle-60", "ALW-2-reversal-179", "MIA-12-turn-1"],
)
def test_a_fixless_radial_inside_the_bounds_keeps_its_course(lookup: nasr.Nasr, airport: str, runway: str, legs: list[dict[str, Any]]) -> None:
    courses = [leg["course"] for leg in legs]
    assert odp_export.radial_flips(legs, odp_export.CourseCheck.clause(airport, runway), lookup) == []
    assert [leg["course"] for leg in legs] == courses


def test_a_vcoa_fixless_radial_is_not_judged_by_the_runway(lookup: nasr.Nasr) -> None:
    # VEL 35 VCOA "cross Vernal Rgnl airport at or above 7300, then continue climb on VEL VOR/DME R-142": over the airport, not off runway 349
    def leg() -> dict[str, Any]:
        return _radial("CA", "VEL", 142, "on VEL VOR/DME R-142 until reaching the MEA/MCA")

    vcoa = [leg()]
    assert odp_export.radial_flips(vcoa, odp_export.CourseCheck.clause("VEL", "35", vcoa=True), lookup) == []
    assert vcoa[0]["course"] == vcoa[0]["radial"]
    main = [leg()]
    odp_export.radial_flips(main, odp_export.CourseCheck.clause("VEL", "35"), lookup)
    assert main[0]["course"] == (142 + 180) % 360  # the same leg off the runway would flip


FBK_7 = (
    "Rwy 7, climbing right turn via hdg 186\u00b0 and FAI VORTAC R-090 to 5000 direct FAI (hold south, right turn, 348\u00b0 inbound) "
    "continue climb in hold to 5000, before proceeding on course."
)


def test_a_radial_the_parser_turned_inbound_is_left_alone(lookup: nasr.Nasr) -> None:
    checks: list[odp_export.CourseCheck] = []
    procedure = odp_export.procedure_record(odps.parse_clause("7", FBK_7, None, None), airport="FBK", lookup=lookup, checks=checks)
    assert [(leg["type"], leg["course"]) for leg in procedure["legs"] if leg["radial"] is not None] == [("CA", 270)]
    assert checks == []


def test_wray_35_left_turn_via_ako_r077_reaches_only_the_reciprocal_and_flips_by_rule_a(lookup: nasr.Nasr) -> None:
    # RYA 35 "climbing left turn via AKO VOR/DME R-077 to 7000": from runway 352 a left turn reaches 257, not 077
    legs = [_radial("CA", "AKO", 77, "via AKO VOR/DME R-077 to 7000", "L")]
    checks = odp_export.radial_flips(legs, odp_export.CourseCheck.clause("RYA", "35"), lookup)
    assert legs[0]["course"] == (77 + 180) % 360
    assert [check.rule for check in checks] == ["A"]


def test_pittsfield_8_runway_heading_leg_then_right_turn_via_ctr_r331_flips_by_rule_a(lookup: nasr.Nasr) -> None:
    # PSF 8 "climb runway heading to 2000, then climbing right turn via CTR R-331": the heading leg has no heading, so the
    # runway's (064 true, 15W: 079) is flown into the radial; 331 is a 108 deg left turn from it
    legs = [_heading("VA", None, "climb runway heading to 2000"), _radial("CA", "CTR", 331, "via CTR R-331 to 3000", "R")]
    odp_export.radial_flips(legs, odp_export.CourseCheck.clause("PSF", "8"), lookup)
    assert legs[-1]["course"] == (331 + 180) % 360


def _course(navaid: str, radial: int, course: int, fix: str) -> dict[str, Any]:
    return {"type": "CF", "turn": None, "heading": None, "course": course, "fix": {"ident": fix}, "navaid": navaid, "radial": radial, "source": ""}


def test_a_fixless_radial_after_a_course_leg_is_measured_from_that_course(lookup: nasr.Nasr) -> None:
    # synthetic: a CF on course 100 to FOO, then ABC R-280 with no turn word: a 180 deg reversal from 100
    legs = [_course("XYZ", 100, 100, "FOO"), _radial("CA", "ABC", 280, "via ABC R-280 to 6000")]
    checks = odp_export.radial_flips(legs, odp_export.CourseCheck.clause("RYA", "17"), lookup)
    assert legs[-1]["course"] == legs[0]["course"]
    assert [check.rule for check in checks] == ["B"]


def test_a_fixless_radial_after_a_leg_to_its_own_navaid_is_not_judged(lookup: nasr.Nasr) -> None:
    # synthetic: inbound to TWF on R-240 (course 060), then out on TWF R-240: the station is passed, so 240 stays
    legs = [_course("TWF", 240, 60, "TWF"), _radial("CA", "TWF", 240, "via TWF R-240 to 6000")]
    assert odp_export.radial_flips(legs, odp_export.CourseCheck.clause("RYA", "17"), lookup) == []
    assert legs[-1]["course"] == legs[-1]["radial"]


def test_a_fixless_radial_whose_text_names_a_direction_is_not_judged(lookup: nasr.Nasr) -> None:
    # HOM 4's words "track outbound on HOM VOR/DME R-210" come before the radial; from heading 030 R-210 is a reversal
    legs = [_heading("VI", 30, "heading 030\u00b0"), _radial("CI", "HOM", 210, "to intercept and track outbound on HOM VOR/DME R-210")]
    assert odp_export.radial_flips(legs, odp_export.CourseCheck.clause("RYA", "17"), lookup) == []
    assert legs[-1]["course"] == legs[-1]["radial"]


def test_a_vcoa_fixless_radial_after_a_heading_leg_is_not_judged_by_rule_b(lookup: nasr.Nasr) -> None:
    # synthetic: the DAW 33 legs inside a VCOA; outside one rule B flips R-095 (test_rochester_33_...)
    legs = [_heading("VI", 250, "heading 250\u00b0"), _radial("CA", "CON", 95, "to intercept CON VOR/DME R-095 to 3000")]
    assert odp_export.radial_flips(legs, odp_export.CourseCheck.clause("DAW", "33", vcoa=True), lookup) == []
    assert legs[-1]["course"] == legs[-1]["radial"]


def test_a_radial_leg_already_coded_inbound_is_not_judged(lookup: nasr.Nasr) -> None:
    # synthetic: CON R-095 coded inbound (275) after heading 100; judged, it would flip back to 095
    leg = _radial("CA", "CON", 95, "to intercept CON VOR/DME R-095 to 3000")
    inbound = (95 + 180) % 360
    leg["course"] = inbound
    legs = [_heading("VI", 100, "heading 100\u00b0"), leg]
    assert odp_export.radial_flips(legs, odp_export.CourseCheck.clause("DAW", "33"), lookup) == []
    assert leg["course"] == inbound


RYA_17 = "Rwy 17, climbing right turn via AKO VOR/DME R-084 to 7000 before proceeding on course."


def test_procedure_record_flips_the_fixless_radials_of_the_clause_and_of_its_vcoa(lookup: nasr.Nasr) -> None:
    clause = odps.parse_clause("17", RYA_17, None, None)
    # synthetic VCOA: a heading leg, then the clause's own AKO R-084 leg with its right turn
    vcoa_legs = [
        {**clause["legs"][0], "type": "VI", "turn": None, "heading": 172, "course": None, "navaid": None, "radial": None},
        dict(clause["legs"][0]),
    ]
    clause["vcoa"] = {
        "airport": "Wray",
        "at_or_above": 5000,
        "cross_direction": None,
        "minimums": None,
        "text": "",
        "legs": vcoa_legs,
        "on_course": True,
        "notes": [],
        "unparsed": "",
    }
    checks: list[odp_export.CourseCheck] = []
    procedure = odp_export.procedure_record(clause, airport="RYA", lookup=lookup, checks=checks)
    assert [leg["course"] for leg in procedure["legs"]] == [(84 + 180) % 360]
    assert [leg["course"] for leg in procedure["vcoa"]["legs"]] == [None, (84 + 180) % 360]
    assert odp_export.course_lines(checks)[1:] == [
        "odp-export: RYA Rwy 17 CA AKO R-084: 084 -> 264 (rule A)",
        "odp-export: RYA Rwy 17 VCOA CA AKO R-084: 084 -> 264 (rule A)",
    ]


def _branch_courses(text: str, lookup: nasr.Nasr) -> list[tuple[int, int]]:
    checks: list[odp_export.CourseCheck] = []
    procedure = odp_export.procedure_record(odps.parse_clause("26", text, None, None), airport="TWF", lookup=lookup, checks=checks)
    assert checks == []
    return [(leg["radial"], leg["course"]) for leg in procedure["legs"] if leg["radial"] is not None]


def _branch_flips(text: str, lookup: nasr.Nasr) -> tuple[list[tuple[int, int]], list[str]]:
    checks: list[odp_export.CourseCheck] = []
    procedure = odp_export.procedure_record(odps.parse_clause("26", text, None, None), airport="TWF", lookup=lookup, checks=checks)
    return [(leg["radial"], leg["course"]) for leg in procedure["legs"] if leg["radial"] is not None], odp_export.course_lines(checks)[1:]


def test_a_later_branch_first_radial_is_measured_from_the_leg_before_the_branches(lookup: nasr.Nasr) -> None:
    # synthetic: "All others" fly R-345 after the heading 240 leg (d +105: rule B), not after the northbound branch's R-010
    # (d -25) nor from runway 26's 258 (d +87)
    text = (
        "Rwy 26, climb heading 240\u00b0 to 3000. Aircraft departing northbound climbing right turn heading 360\u00b0 to intercept TWF "
        "R-010 to 6000. All others climb via TWF R-345 to 6000 before proceeding on course."
    )
    flipped = (345 + 180) % 360
    assert _branch_flips(text, lookup) == ([(10, 10), (345, flipped)], [f"odp-export: TWF Rwy 26 CA TWF R-345: 345 -> {flipped:03d} (rule B)"])


@pytest.mark.parametrize("opening", ["Northbound departures proceed on course.", "Aircraft departing on V4 proceed on course."])
def test_a_branch_after_an_empty_one_is_judged_whatever_the_empty_one_names(lookup: nasr.Nasr, opening: str) -> None:
    # synthetic: the empty first group claims no legs, so "All others ... left turn via TWF R-020" is judged: d +122 from 258
    text = f"Rwy 26, climb heading 258\u00b0 to 3000. {opening} All others climbing left turn via TWF R-020 to 6000 before proceeding on course."
    flipped = (20 + 180) % 360
    assert _branch_flips(text, lookup) == ([(20, flipped)], [f"odp-export: TWF Rwy 26 CA TWF R-020: 020 -> {flipped:03d} (rule A)"])


def test_every_radial_of_a_branch_named_by_a_direction_is_not_judged(lookup: nasr.Nasr) -> None:
    # synthetic: R-275 after R-010 is a 95 deg turn, but the branch says northbound
    text = (
        "Rwy 26, climb heading 258\u00b0 to 3000. Northbound departures via TWF R-010 to 6000, then via TWF R-275 to 8000 before "
        "proceeding on course. All others climb heading 258\u00b0 to 6000 before proceeding on course."
    )
    assert _branch_flips(text, lookup) == ([(10, 10), (275, 275)], [])


def test_a_radial_in_a_branch_named_by_a_direction_is_not_judged(lookup: nasr.Nasr) -> None:
    # synthetic: "Northbound departures via TWF R-010" flies R-010 northbound whatever the angle from heading 258
    text = (
        "Rwy 26, climb heading 258\u00b0 to 3000. Northbound departures via TWF R-010 to 6000 before proceeding on course. All others "
        "climb heading 258\u00b0 to 6000 before proceeding on course."
    )
    assert _branch_courses(text, lookup) == [(10, 10)]


# --- the point a VCOA climbs to cross, and its published remain-within ---------------------------


class _Positions:
    """A lookup stub: the airport at the origin and the named navaids and fixes at the given positions."""

    def __init__(self, navaids: dict[str, nasr.Position], fixes: dict[str, nasr.Position]) -> None:
        self._navaids = navaids
        self._fixes = fixes

    def airport_position(self, ident: str) -> nasr.Position | None:
        return (0.0, 0.0) if ident == "APT" else None

    def navaid_position(self, ident: str, near: nasr.Position) -> nasr.Position | None:
        return self._navaids.get(ident)

    def fix_position(self, ident: str, near: nasr.Position) -> nasr.Position | None:
        return self._fixes.get(ident) or self._navaids.get(ident)


_OVER_LOOKUP = _Positions({"BLD": (0.05, 0.0), "CVO": (0.0, 0.004)}, {"WAVOR": (0.0, -0.05), "MARRG": (0.0, -0.03)})


def _vcoa(airport: str, *courses: int) -> dict[str, Any]:
    return {"airport": airport, "legs": [{"course": course} for course in courses], "notes": []}


@pytest.mark.parametrize(
    ("airport", "courses", "over"),
    [
        ("WAVOR (LHS 023/29 DME)", [203], {"ident": "WAVOR", "navaid": "LHS", "radial": 23, "dme": 29, "course": 203}),
        ("BLD VORTAC", [150], {"ident": "BLD", "navaid": None, "radial": None, "dme": None, "course": 150}),
        ("CVO VOR/ DME", [], {"ident": "CVO", "navaid": None, "radial": None, "dme": None, "course": None}),
        ("MARRG", [277, 277], {"ident": "MARRG", "navaid": None, "radial": None, "dme": None, "course": 277}),
        ("Castle", [], None),
    ],
    ids=["WAVOR-frd", "BLD-VORTAC", "CVO-VOR-DME", "MARRG-fix", "Castle-airport"],
)
def test_vcoa_over_reads_the_navaid_or_fix_the_vcoa_crosses(airport: str, courses: list[int], over: dict[str, Any] | None) -> None:
    assert odp_export.vcoa_over(_vcoa(airport, *courses), "APT", _OVER_LOOKUP) == over


def test_remain_within_nm_reads_the_vandenberg_note() -> None:
    notes = [{"vcoa_atc_approval": True}, {"vcoa_remain_within": "Remain within 4 NM of Vandenberg airport during climb in visual conditions"}]
    vandenberg_nm = 4.0
    assert odp_export.remain_within_nm(notes) == vandenberg_nm
