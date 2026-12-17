"""Tests for the ODP export of tools/odp (part B1: parsed clauses into the ARTCC Odps sidecars).

The airport records are the extractor fixtures in fixtures/odp/ (cycle 2612). The NASR tables are row cuts of
the cycle 2612 28-day CSV subscription in fixtures/odp/nasr/: the header and the rows these tests use. Nothing
here touches the network.
"""

from __future__ import annotations

import importlib.util
import json
import sys
import zipfile
from pathlib import Path
from typing import Any

import pytest

TOOLS_DIR = Path(__file__).resolve().parents[1]
FIXTURES = Path(__file__).resolve().parent / "fixtures" / "odp"
NASR_FIXTURES = FIXTURES / "nasr"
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
    assert nasr.Segment("V25", "SFO", 4700, None, None) in lookup.segments_at("OSI")


def test_nasr_bachs_at_alturas_is_bachs2(lookup: nasr.Nasr) -> None:
    assert lookup.sid_id("BACHS", "AAT") == "BACHS2"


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


# --- step 4: the export subcommand -----------------------------------------------------------------


def test_main_export_writes_the_fixture_airports_of_zoa(tmp_path: Path, capsys: pytest.CaptureFixture[str]) -> None:
    legs = tmp_path / "legs" / "2612"
    legs.mkdir(parents=True)
    (legs / "SW-2.legs.json").write_text(json.dumps(_legs_document("castle-mer", "bishop-bih", "alturas-aat")), encoding="utf-8")
    cache = tmp_path / "cache"
    (cache / "2612").mkdir(parents=True)
    with zipfile.ZipFile(cache / "2612" / "26_Nov_2026_CSV.zip", "w") as archive:
        for table in nasr.TABLES:
            archive.write(NASR_FIXTURES / table, table)
    out = tmp_path / "out"
    odps.main(["export", "--legs", str(legs), "--artcc", "ZOA", "--cache-dir", str(cache), "--out", str(out)])
    assert capsys.readouterr().out.splitlines() == [
        "ZOA: 2 airports, 5 procedures, 5 parsed, 0 referrals (0 unresolved), 0 minimum altitudes (0 unknown)"
    ]
    mer = json.loads((out / "ZOA" / "Odps" / "MER.json").read_text(encoding="utf-8"))
    assert (mer["schema"], mer["airport"], mer["icao"], mer["artcc"], mer["cycle"], mer["volume"]) == (1, "MER", "KMER", "ZOA", "2612", "SW-2")
    assert [procedure["runway"] for procedure in mer["procedures"]] == ["13", "31"]
