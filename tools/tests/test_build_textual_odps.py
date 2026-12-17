"""Tests for tools/odp/build_textual_odps.py, the d-TPP takeoff-minimums text extractor.

The fixtures are single pages cut from the FAA's SW2TO.PDF of cycle 2612 (public domain) with the
records written by hand from the page text. Nothing here touches the network.
"""

from __future__ import annotations

import importlib.util
import json
import sys
from pathlib import Path
from typing import Any

import pytest

TOOLS_DIR = Path(__file__).resolve().parents[1]
FIXTURES = Path(__file__).resolve().parent / "fixtures" / "odp"
ICAO = {"AAT": "KAAT", "AUN": "KAUN", "BIH": "KBIH", "MER": "KMER"}
PAGE_WIDTH = 400.0


def _load_module() -> Any:
    spec = importlib.util.spec_from_file_location("build_textual_odps", TOOLS_DIR / "odp" / "build_textual_odps.py")
    assert spec is not None and spec.loader is not None
    module = importlib.util.module_from_spec(spec)
    sys.modules["build_textual_odps"] = module
    spec.loader.exec_module(module)
    return module


odps = _load_module()


def _records(fixture: str) -> dict[str, dict[str, Any]]:
    lines = odps.extract_pdf_lines(FIXTURES / f"{fixture}.pdf")
    return {record["ident"]: record for record in odps.segment_lines(lines, ICAO)}


def _expected(fixture: str) -> dict[str, Any]:
    return json.loads((FIXTURES / f"{fixture}.json").read_text(encoding="utf-8"))


def _word(text: str, x0: float, top: float) -> dict[str, Any]:
    return {"text": text, "x0": x0, "x1": x0 + 6.0 * len(text), "top": top, "fontname": "ArialMT"}


@pytest.mark.parametrize(("fixture", "ident"), [("castle-mer", "MER"), ("bishop-bih", "BIH"), ("alturas-aat", "AAT")])
def test_fixture_page_segments_into_the_hand_written_record(fixture: str, ident: str) -> None:
    assert _records(fixture)[ident] == _expected(fixture)


def test_castle_splits_into_two_runway_clauses() -> None:
    by_runway = _records("castle-mer")["MER"]["departure_by_runway"]
    assert sorted(by_runway) == ["13", "31"]
    assert by_runway["31"] == "Rwy 31, climb heading 306\u00b0 to 1100 before turning right."


def test_bishop_runways_sharing_a_clause_each_get_it_with_the_shared_tail() -> None:
    by_runway = _records("bishop-bih")["BIH"]["departure_by_runway"]
    assert sorted(by_runway) == ["26", "30", "35"]
    assert by_runway["26"] == by_runway["30"]
    assert by_runway["26"].startswith("Rwys 26, 30, climbing right turn on heading 360, thence")
    for clause in by_runway.values():
        assert "all aircraft intercept BIH R-322 to NIKOL" in clause


def test_use_departure_is_a_referral_with_no_clauses() -> None:
    records = _records("castle-mer")
    assert records["AUN"]["referral"] == "YUBBA"
    assert records["AUN"]["departure_by_runway"] == {}
    assert _records("alturas-aat")["AAT"]["referral"] == "BACHS"


@pytest.mark.parametrize(
    ("text", "referral"),
    [
        ("Use BACHS DEPARTURE.", "BACHS"),
        ("Use LITTLE RIVER DEPARTURE.", "LITTLE RIVER"),
        ("Use FOBRO (RNAV) DEPARTURE.", "FOBRO"),
        ("Use WEGEM DEPARTURE (RNAV).", "WEGEM"),
        ("Use YERINGTON (OBSTACLE) (RNAV) DEPARTURE.", "YERINGTON"),
        ("Use STEAD DEPARTURE. Use SPARKS DEPARTURE.", "STEAD; SPARKS"),
    ],
)
def test_referral_shapes(text: str, referral: str) -> None:
    split = odps.split_departure(text)
    assert (split.referral, split.by_runway, split.general) == (referral, {}, "")


@pytest.mark.parametrize(
    ("text", "by_runway"),
    [
        ("Climb direct FOT VORTAC.", {"ALL": "Climb direct FOT VORTAC."}),
        ("All runways, climb direct ILA VORTAC.", {"ALL": "All runways, climb direct ILA VORTAC."}),
        ("Rwys 1L/R, climb heading 014.", {"1L": "Rwys 1L/R, climb heading 014.", "1R": "Rwys 1L/R, climb heading 014."}),
    ],
)
def test_runway_clause_shapes(text: str, by_runway: dict[str, str]) -> None:
    split = odps.split_departure(text)
    assert split.by_runway == by_runway
    assert not odps.unsplit_text(split)


@pytest.mark.parametrize(
    ("text", "first", "second"),
    [
        ("Rwy 12, climbing right turn, thence... Rwy 30, climbing left turn, thence......climb direct CEC VORTAC.", "12", "30"),
        ("Rwy 8, turn right, thence\u2026 Rwy 26, turn left, thence\u2026...continue climb in hold.", "8", "26"),
    ],
)
def test_doubled_ellipsis_starts_the_shared_tail(text: str, first: str, second: str) -> None:
    by_runway = odps.split_departure(text).by_runway
    tail = text[text.rindex("...") :] if "\u2026..." in text else text[text.index("......") + 3 :]
    for key in (first, second):
        assert by_runway[key].endswith(tail)


def test_tail_after_a_doubled_ellipsis_may_start_with_a_space() -> None:
    text = "Rwy 9, turn right thence... Rwy 27, turn left, thence...... intercept BLD VORTAC R-150."
    by_runway = odps.split_departure(text).by_runway
    assert by_runway["9"] == "Rwy 9, turn right thence... ... intercept BLD VORTAC R-150."


def test_ellipsis_chain_inside_an_earlier_clause_is_not_a_shared_tail() -> None:
    text = "Rwy 16, direct MLF, thence......aircraft southbound proceed on course. Rwy 34, left turn, thence......all other aircraft hold."
    by_runway = odps.split_departure(text).by_runway
    assert by_runway["16"] == "Rwy 16, direct MLF, thence......aircraft southbound proceed on course."
    assert by_runway["34"] == "Rwy 34, left turn, thence... ...all other aircraft hold."


def test_word_split_at_a_font_change_rejoins() -> None:
    # The ligature glyph is set in another font, so pdfplumber ends the word there; the halves abut with no gap.
    words = [_word("route", 20.0, 10.0), _word("of", 60.0, 10.0), _word("fl", 80.0, 10.0), _word("ight.", 92.0, 10.0)]
    assert [line.text for line in odps.reading_lines(words, PAGE_WIDTH)] == ["route of flight."]


def test_second_airport_of_a_city_is_headed_by_its_name_alone() -> None:
    lines = [
        odps.Line("FRESNO, CA", 19.0, True),
        odps.Line("FRESNO CHANDLER EXEC (FCH)", 22.0, False),
        odps.Line("TAKEOFF MINIMUMS AND (OBSTACLE) DEPARTURE PROCEDURES", 26.0, False),
        odps.Line("DEPARTURE PROCEDURE:", 30.0, False),
        odps.Line("Use FCH DEPARTURE.", 33.0, False),
        odps.Line("FRESNO YOSEMITE INTL (FAT)", 22.0, False),
        odps.Line("TAKEOFF MINIMUMS AND (OBSTACLE) DEPARTURE PROCEDURES", 26.0, False),
        odps.Line("DEPARTURE PROCEDURE:", 30.0, False),
        odps.Line("Use FAT DEPARTURE.", 33.0, False),
    ]
    records = {record["ident"]: record for record in odps.segment_lines(lines, {})}
    assert (records["FAT"]["city"], records["FAT"]["referral"], records["FCH"]["referral"]) == ("FRESNO", "FAT", "FCH")


def test_city_continued_from_the_previous_page_can_head_a_new_airport() -> None:
    lines = [
        odps.Line("PHOENIX, AZ", 19.0, True),
        odps.Line("PHOENIX DEER VALLEY (DVT)", 22.0, False),
        odps.Line("TAKEOFF MINIMUMS AND (OBSTACLE) DEPARTURE PROCEDURES", 26.0, False),
        odps.Line("DEPARTURE PROCEDURE:", 30.0, False),
        odps.Line("Use DVT DEPARTURE.", 33.0, False),
        odps.Line("PHOENIX, AZ (CON\u2019T)", 19.0, True),
        odps.Line("PHOENIX SKY HARBOR INTL (PHX)", 22.0, False),
        odps.Line("DIVERSE VECTOR AREA (RADAR VECTORS)", 26.0, False),
        odps.Line("Rwy 8, heading as assigned by ATC.", 33.0, True),
    ]
    records = {record["ident"]: record for record in odps.segment_lines(lines, {})}
    assert records["PHX"]["sections"]["diverse_vector_area"] == "Rwy 8, heading as assigned by ATC."
    assert records["DVT"]["sections"]["diverse_vector_area"] is None


def _airport_lines(*body: str, title: str = "TAKEOFF MINIMUMS AND (OBSTACLE) DEPARTURE PROCEDURES") -> list[Any]:
    head = [odps.Line("ST LOUIS, MO", 19.0, True), odps.Line("ST LOUIS LAMBERT INTL (STL)", 22.0, False), odps.Line(title, 26.0, False)]
    return head + [odps.Line(text, 30.0, False) for text in body]


@pytest.mark.parametrize(
    "title",
    [
        "TAKEOFF MINIMUMS AND (OBSTACLE)DEPARTURE PROCEDURES",
        "TAKEOFF MINIMUM AND (OBSTACLE) DEPARTURE PROCEDURES",
    ],
)
def test_block_title_variants(title: str) -> None:
    records = odps.segment_lines(_airport_lines("AMDT 4 05SEP24 (24249)", "DEPARTURE PROCEDURE:", "Use X DEPARTURE.", title=title), {})
    assert (records[0]["amdt"], records[0]["referral"]) == ("AMDT 4 05SEP24 (24249)", "X")


@pytest.mark.parametrize("amdt", ["AMDT1 10NOV16 (16315) (FAA)", "10JUL25 (25191) (USAF)", "ORIG 12MAR20 (20072)"])
def test_amendment_line_variants(amdt: str) -> None:
    records = odps.segment_lines(_airport_lines(amdt, "DEPARTURE PROCEDURE:", "Rwy 16, climb."), {})
    assert (records[0]["amdt"], records[0]["sections"]["departure_procedure"]) == (amdt, "Rwy 16, climb.")


@pytest.mark.parametrize(
    "heading",
    ["TAKEOFF MINUMUMS:", "TAKOFF MINIMUMS:", "TAKEOFF MININUMS:", "TAKEOFF MINIMUMS :", "TAKE-OFF MINIMUMS:"],
)
def test_misspelled_takeoff_minimums_heading(heading: str) -> None:
    records = odps.segment_lines(_airport_lines("AMDT 1", heading, "Rwy 8, std.", "DEPARTURE PROCEDURE:", "Rwy 8, climb."), {})
    assert records[0]["sections"]["takeoff_minimums"] == "Rwy 8, std."
    assert records[0]["sections"]["departure_procedure"] == "Rwy 8, climb."


def test_heading_with_faa_and_icao_idents() -> None:
    lines = [odps.Line("KOTLIK, AK", 19.0, True), odps.Line("KOTLIK (2A9) (PFKO)", 22.0, False)]
    lines += _airport_lines("AMDT1", "DEPARTURE PROCEDURE:", "Rwy 2, climb.")[2:]
    record = odps.segment_lines(lines, {})[0]
    assert (record["ident"], record["icao"], record["name"]) == ("2A9", "PFKO", "KOTLIK")


def test_heading_icao_kept_when_the_metafile_has_none() -> None:
    lines = [odps.Line("CAMP PEARY LNDG STRIP (KW94)", 19.0, True), odps.Line("WILLIAMSBURG, VA", 22.0, False)]
    lines += _airport_lines("AMDT 2", "DEPARTURE PROCEDURE:", "Rwy 2, climb.")[2:]
    record = odps.segment_lines(lines, {"W94": ""})[0]
    assert (record["ident"], record["icao"]) == ("W94", "KW94")


def test_leading_general_note_applies_to_all_runways() -> None:
    split = odps.split_departure("Diverse departures NA. Rwy 6, climb heading 060.")
    assert split.by_runway == {"ALL": "Diverse departures NA.", "6": "Rwy 6, climb heading 060."}
    assert not odps.unsplit_text(split)


def test_runway_mention_left_in_general_text_is_unsplit() -> None:
    split = odps.split_departure("10JUL25 (25191) Rwy 16, track hdg 160.")
    assert odps.unsplit_text(split)


def test_unparenthesised_rnav_referral() -> None:
    assert odps.split_departure("Use OKACO RNAV DEPARTURE.").referral == "OKACO"


def test_capitalised_tail_after_the_last_thence_is_shared() -> None:
    text = "Rwy 4, turn right to ELP, thence... Rwy 22, turn left to ELP, thence... Continue climb in ELP holding pattern."
    by_runway = odps.split_departure(text).by_runway
    assert by_runway["4"] == "Rwy 4, turn right to ELP, thence... Continue climb in ELP holding pattern."
    assert by_runway["22"] == "Rwy 22, turn left to ELP, thence... Continue climb in ELP holding pattern."


def test_inline_vcoa_line_opens_the_vcoa_section() -> None:
    lines = _airport_lines("AMDT 1", "DEPARTURE PROCEDURE:", "Rwy 31: climb on heading 311.", "VCOA Rwy 31: obtain ATC approval for VCOA.")
    sections = odps.segment_lines(lines, {})[0]["sections"]
    assert (sections["departure_procedure"], sections["vcoa"]) == ("Rwy 31: climb on heading 311.", "Rwy 31: obtain ATC approval for VCOA.")


@pytest.mark.parametrize("heading", ["DEPARTING PROCEDURE:", "DEPATURE PROCEDURE:", "DEPARTURE PROCEDURES:"])
def test_misspelled_departure_procedure_heading(heading: str) -> None:
    records = odps.segment_lines(_airport_lines("AMDT 1", "TAKEOFF MINIMUMS:", "Rwy 8, std.", heading, "Rwy 8, climb."), {})
    assert records[0]["sections"]["departure_procedure"] == "Rwy 8, climb."


def test_referral_name_with_an_apostrophe() -> None:
    assert odps.split_departure("Use COEUR D\u2019ALENE DEPARTURE.").referral == "COEUR D\u2019ALENE"


def test_referral_followed_by_a_runway_clause() -> None:
    split = odps.split_departure("Use OKACO RNAV DEPARTURE. Rwy 26, NA.")
    assert (split.referral, split.by_runway) == ("OKACO", {"26": "Rwy 26, NA."})


def test_airport_without_a_departure_procedure_has_no_runway_clauses() -> None:
    record = odps.segment_lines(_airport_lines("AMDT 1", "TAKEOFF OBSTACLE NOTES:", "Rwy 8, tree."), {})[0]
    assert (record["sections"]["departure_procedure"], record["departure_by_runway"]) == (None, {})


def test_cycle_is_edition_year_and_zero_padded_number() -> None:
    assert odps.cycle_from_edition("11/26/2026", 12) == "2612"
    assert odps.cycle_from_edition("01/22/2027", 1) == "2701"


def test_two_column_page_reads_left_column_before_right() -> None:
    words = [
        _word("right-one", 220.0, 10.0),
        _word("left-one", 20.0, 10.0),
        _word("right-two", 220.0, 20.0),
        _word("left-two", 20.0, 20.0),
    ]
    lines = odps.reading_lines(words, PAGE_WIDTH)
    assert [line.text for line in lines] == ["left-one", "left-two", "right-one", "right-two"]


def test_justified_single_column_page_reads_line_by_line() -> None:
    words = [_word("start", 20.0, 10.0), _word("end", 300.0, 10.0), _word("across-the-middle", 150.0, 20.0), _word("next", 20.0, 30.0)]
    lines = odps.reading_lines(words, PAGE_WIDTH)
    assert [line.text for line in lines] == ["start end", "across-the-middle", "next"]
