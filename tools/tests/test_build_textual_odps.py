"""Tests for tools/odp/build_textual_odps.py, the d-TPP takeoff-minimums text extractor.

The fixtures are single pages cut from the FAA's SW2TO.PDF of cycle 2612 (public domain) with the
records written by hand from the page text. Nothing here touches the network.
"""

from __future__ import annotations

import importlib.util
import json
import sys
from datetime import date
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


def _texts(by_runway: dict[str, list[dict[str, Any]]]) -> dict[str, list[str]]:
    """A runway's clause texts, in the order the procedure gives them."""
    return {key: [clause["text"] for clause in clauses] for key, clauses in by_runway.items()}


def _word(text: str, x0: float, top: float) -> dict[str, Any]:
    return {"text": text, "x0": x0, "x1": x0 + 6.0 * len(text), "top": top, "fontname": "ArialMT"}


@pytest.mark.parametrize(("fixture", "ident"), [("castle-mer", "MER"), ("bishop-bih", "BIH"), ("alturas-aat", "AAT")])
def test_fixture_page_segments_into_the_hand_written_record(fixture: str, ident: str) -> None:
    assert _records(fixture)[ident] == _expected(fixture)


def test_castle_splits_into_two_runway_clauses() -> None:
    by_runway = _records("castle-mer")["MER"]["departure_by_runway"]
    assert sorted(by_runway) == ["13", "31"]
    assert by_runway["31"] == [{"text": "Rwy 31, climb heading 306\u00b0 to 1100 before turning right.", "takeoff_minimums": None}]


def test_bishop_runways_sharing_a_clause_each_get_it_with_the_shared_tail() -> None:
    by_runway = _texts(_records("bishop-bih")["BIH"]["departure_by_runway"])
    assert sorted(by_runway) == ["26", "30", "35"]
    assert by_runway["26"] == by_runway["30"]
    assert by_runway["26"][0].startswith("Rwys 26, 30, climbing right turn on heading 360, thence")
    for (clause,) in by_runway.values():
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
        ("Climb direct FOT VORTAC.", {"ALL": ["Climb direct FOT VORTAC."]}),
        ("All runways, climb direct ILA VORTAC.", {"ALL": ["All runways, climb direct ILA VORTAC."]}),
        ("Rwys 1L/R, climb heading 014.", {"1L": ["Rwys 1L/R, climb heading 014."], "1R": ["Rwys 1L/R, climb heading 014."]}),
    ],
)
def test_runway_clause_shapes(text: str, by_runway: dict[str, list[str]]) -> None:
    split = odps.split_departure(text)
    assert _texts(split.by_runway) == by_runway
    assert not odps.unsplit_text(split)


@pytest.mark.parametrize(
    ("text", "first", "second"),
    [
        ("Rwy 12, climbing right turn, thence... Rwy 30, climbing left turn, thence......climb direct CEC VORTAC.", "12", "30"),
        ("Rwy 8, turn right, thence\u2026 Rwy 26, turn left, thence\u2026...continue climb in hold.", "8", "26"),
    ],
)
def test_doubled_ellipsis_starts_the_shared_tail(text: str, first: str, second: str) -> None:
    by_runway = _texts(odps.split_departure(text).by_runway)
    tail = text[text.rindex("...") :] if "\u2026..." in text else text[text.index("......") + 3 :]
    for key in (first, second):
        assert by_runway[key][0].endswith(tail)


def test_tail_after_a_doubled_ellipsis_may_start_with_a_space() -> None:
    text = "Rwy 9, turn right thence... Rwy 27, turn left, thence...... intercept BLD VORTAC R-150."
    by_runway = _texts(odps.split_departure(text).by_runway)
    assert by_runway["9"] == ["Rwy 9, turn right thence... ... intercept BLD VORTAC R-150."]


def test_ellipsis_chain_inside_an_earlier_clause_is_not_a_shared_tail() -> None:
    text = "Rwy 16, direct MLF, thence......aircraft southbound proceed on course. Rwy 34, left turn, thence......all other aircraft hold."
    by_runway = _texts(odps.split_departure(text).by_runway)
    assert by_runway["16"] == ["Rwy 16, direct MLF, thence......aircraft southbound proceed on course."]
    assert by_runway["34"] == ["Rwy 34, left turn, thence... ...all other aircraft hold."]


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
    assert _texts(split.by_runway) == {"ALL": ["Diverse departures NA."], "6": ["Rwy 6, climb heading 060."]}
    assert not odps.unsplit_text(split)


def test_runway_mention_left_in_general_text_is_unsplit() -> None:
    split = odps.split_departure("10JUL25 (25191) Rwy 16, track hdg 160.")
    assert odps.unsplit_text(split)


def test_unparenthesised_rnav_referral() -> None:
    assert odps.split_departure("Use OKACO RNAV DEPARTURE.").referral == "OKACO"


def test_capitalised_tail_after_the_last_thence_is_shared() -> None:
    text = "Rwy 4, turn right to ELP, thence... Rwy 22, turn left to ELP, thence... Continue climb in ELP holding pattern."
    by_runway = _texts(odps.split_departure(text).by_runway)
    assert by_runway["4"] == ["Rwy 4, turn right to ELP, thence... Continue climb in ELP holding pattern."]
    assert by_runway["22"] == ["Rwy 22, turn left to ELP, thence... Continue climb in ELP holding pattern."]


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
    assert (split.referral, _texts(split.by_runway)) == ("OKACO", {"26": ["Rwy 26, NA."]})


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


# --- second runway heads, runway pairs, headings and takeoff-minimum text in the procedure ------------------------
# Every text below is copied from the cycle 2612 extractor output or the volume's page text, never written by hand.

SEVEN_KA = (
    "Rwy 13, climbing right turn heading 146\u00b0 and JOH R-338 to JOH VOR/DME before proceeding on course or... Rwy 31, "
    "climbing left turn heading 252\u00b0 to intercept JOH R-316 to JOH VOR/DME before proceeding on course. Do not exceed 180 "
    "KIAS until established on JOH R-316 or... Rwys 13, 31,...for climb in visual conditions: cross Tatitlek airport at or "
    "above 3300 then via JOH R-336 to JOH VOR/DME before proceeding on course. Do not exceed 180 KIAS until established on "
    "JOH R-336 to JOH VOR/DME. NOTE: Rapidly rising terrain northwest of procedure."
)
SIV = "Rwy 18, climb runway heading to 1500 before turning west on course. Rwys 18, 36, climb runway heading to 1800 before turning east on course."
MPV = (
    "Rwy 5, climb heading 048\u00b0 to 2100 then climbing left turn to 3900 direct MPV VOR/DME before proceeding on course. "
    "Rwy 17, climb heading 168\u00b0 to 2600 then climbing left turn to 3500 direct MPVVOR/DME before proceeding on course. "
    "Rwy 35, climbing right turn to 3900 direct MPV VOR/DME before proceeding on course. Rwys 17, 23, obtain ATC approval "
    "for climb in visual conditions when requesting IFR clearance. Climb in visual conditions to cross Edward F Knapp State "
    "airport at or above 2900\u2019 MSL."
)
HDN = (
    "Rwy 10, climb on heading 147\u00b0 to 12200 before proceeding on course. Rwy 28, climb on heading 238\u00b0 to 9500 before "
    "proceeding on course. Rwys 10, 28, for climb in visual conditions: cross Yampa Valley airport at or above 9700 before "
    "proceeding on course."
)
DDH = (
    "Rwy 13, climbing left turn direct CAM VOR/DME, continue climb-in-hold (North, right turns, 160\u00b0 inbound) to 4400 "
    "before proceeding on course or... Rwy 31, climbing right turn direct CAM VOR/DME, continue climb-in-hold (North, right "
    "turns, 160\u00b0 inbound) to 4400 before proceeding on course or......for climb in visual conditions: cross William H "
    "Morse State airport at or above 3300 before proceeding on course. When executing VCOA, notify ATC prior to departure."
)
CXY = "Rwy 12, climb on heading 128\u00b0 to 1400 before proceeding on course Rwy 26, climb on heading 262\u00b0 to 1500 before proceeding on course."
HWD_DVA = (
    "Rwy 10L, heading as assigned by ATC; requires min climb of 211\u2019 per NM to 300. Rwy 10R, heading as assigned by ATC "
    "Rwys 28L/R, heading as assigned by ATC; requires min climb of 310\u2019 per NM to 4600."
)


@pytest.mark.parametrize(
    ("text", "runway", "heads"),
    [
        pytest.param(SEVEN_KA, "13", ["Rwy 13,", "Rwys 13, 31,"], id="7KA-13"),
        pytest.param(SEVEN_KA, "31", ["Rwy 31,", "Rwys 13, 31,"], id="7KA-31"),
        pytest.param(SIV, "18", ["Rwy 18,", "Rwys 18, 36,"], id="SIV-18"),
        pytest.param(SIV, "36", ["Rwys 18, 36,"], id="SIV-36"),
        pytest.param(MPV, "17", ["Rwy 17,", "Rwys 17, 23,"], id="MPV-17"),
        pytest.param(HDN, "28", ["Rwy 28,", "Rwys 10, 28,"], id="HDN-28"),
        pytest.param(DDH, "13", ["Rwy 13,"], id="non-example-DDH-13-shared-vcoa-tail"),
    ],
)
def test_a_runway_named_by_a_second_head_gets_a_clause_of_its_own(text: str, runway: str, heads: list[str]) -> None:
    clauses = _texts(odps.split_departure(text).by_runway)[runway]
    assert [clause[: len(head)] for clause, head in zip(clauses, heads, strict=False)] == heads
    assert len(clauses) == len(heads)
    for clause in clauses:
        assert odps.CLAUSE_RE.search(clause, 1) is None, clause


@pytest.mark.parametrize(
    ("text", "by_runway"),
    [
        pytest.param(
            CXY,
            {
                "12": ["Rwy 12, climb on heading 128\u00b0 to 1400 before proceeding on course"],
                "26": ["Rwy 26, climb on heading 262\u00b0 to 1500 before proceeding on course."],
            },
            id="CXY",
        ),
        pytest.param(
            HWD_DVA,
            {
                "10L": ["Rwy 10L, heading as assigned by ATC; requires min climb of 211\u2019 per NM to 300."],
                "10R": ["Rwy 10R, heading as assigned by ATC"],
                "28L": ["Rwys 28L/R, heading as assigned by ATC; requires min climb of 310\u2019 per NM to 4600."],
                "28R": ["Rwys 28L/R, heading as assigned by ATC; requires min climb of 310\u2019 per NM to 4600."],
            },
            id="HWD-diverse-vector-area",
        ),
        pytest.param(
            "NOTE: Do not overfly ammunition dump 1.1 NM south southwest of Rwy 4.",
            {"ALL": ["NOTE: Do not overfly ammunition dump 1.1 NM south southwest of Rwy 4."]},
            id="non-example-BKT-runway-named-mid-sentence",
        ),
    ],
)
def test_a_runway_head_after_a_missing_full_stop_starts_a_clause(text: str, by_runway: dict[str, list[str]]) -> None:
    """The FAA dropped the full stop before the head at CXY; a head is "Rwy N," so a runway named mid-sentence is not one."""
    assert _texts(odps.split_departure(text).by_runway) == by_runway


def test_a_runway_pair_names_both_runway_ends() -> None:
    """XNO is the one pair in cycle 2612; "5/23" is the FAA's way of naming both ends of one runway."""
    by_runway = _texts(odps.split_departure("CAUTION: Rwy 5/23, diverse departure procedures NA at night.").by_runway)
    assert by_runway == {
        "ALL": ["CAUTION:"],
        "5": ["Rwy 5/23, diverse departure procedures NA at night."],
        "23": ["Rwy 5/23, diverse departure procedures NA at night."],
    }


def test_a_section_heading_without_its_colon_still_opens_the_section() -> None:
    """XNO's page sets TAKEOFF OBSTACLE NOTES with no colon; a line holding only a heading's words is that heading."""
    lines = _airport_lines(
        "ORIG 02MAR17 (17061)",
        "CAUTION:",
        "Rwy 5/23, diverse departure procedures NA at night.",
        "TAKEOFF OBSTACLE NOTES",
        "Rwy 6, possible C-5 on taxiway B, 687\u2019 from DER, 535\u2019 right of centerline, 65\u2019 AGL/ 386\u2019 MSL.",
    )
    sections = odps.segment_lines(lines, {})[0]["sections"]
    assert sections["departure_procedure"] == "CAUTION: Rwy 5/23, diverse departure procedures NA at night."
    assert sections["obstacle_notes"].startswith("Rwy 6, possible C-5")


def test_a_body_line_starting_with_heading_words_is_not_a_heading() -> None:
    """Non-example: the heading needs the colon when text follows it on the line."""
    lines = _airport_lines("AMDT 1", "DEPARTURE PROCEDURE:", "Rwy 8, climb.", "TAKEOFF OBSTACLE NOTES Rwy 6, tree.")
    assert odps.segment_lines(lines, {})[0]["sections"]["obstacle_notes"] is None


def test_an_amendment_line_without_its_date_is_the_amendment() -> None:
    """UAM's page gives only "(23110) (USAF)"; the Julian date in parentheses is on every amendment line."""
    lines = _airport_lines("(23110) (USAF)", "TAKEOFF OBSTACLE NOTES:", "Rwy 6L, terrain at DER, 222\u2019 right of centerline, 618\u2019 MSL.")
    record = odps.segment_lines(lines, {})[0]
    assert (record["amdt"], record["sections"]["departure_procedure"]) == ("(23110) (USAF)", None)


NHK_24 = (
    "Rwy 24, std w/min climb of 214\u2019/NM to 500 or 300-1\u00bd. Alternatively, with std takeoff mins and a std 200\u2019/NM "
    "climb gradient takeoff must occur no later than 1400\u2019 prior to DER."
)
LRF_25 = (
    "Rwy 25, 300-1\u00bd or std w/min climb of 208\u2019/NM to 600. Alternatively, with std takeoff mins and std 200\u2019/NM climb "
    "gradient, takeoff must occur no later than 1300\u2019 prior to DER."
)


@pytest.mark.parametrize(
    ("text", "rest", "minimums"),
    [
        pytest.param(
            NHK_24,
            "Rwy 24,",
            "std w/min climb of 214\u2019/NM to 500 or 300-1\u00bd; Alternatively, with std takeoff mins and a std 200\u2019/NM "
            "climb gradient takeoff must occur no later than 1400\u2019 prior to DER",
            id="NHK-24",
        ),
        pytest.param(
            LRF_25,
            "Rwy 25,",
            "300-1\u00bd or std w/min climb of 208\u2019/NM to 600; Alternatively, with std takeoff mins and std 200\u2019/NM climb "
            "gradient, takeoff must occur no later than 1300\u2019 prior to DER",
            id="LRF-25",
        ),
        pytest.param(
            "Rwy 12, 30, 6700-3* *Or std w/min climb of 270/NM to 9100.",
            "Rwy 12, 30,",
            "6700-3* *Or std w/min climb of 270/NM to 9100",
            id="MUO-12",
        ),
        pytest.param(
            "Rwy 32, climb left turn hdg between 150\u00b0 to 135\u00b0 CCW from der. Maximum 250K or 2300-3. For climb in visual "
            "conditions obtain ATC approval for VCOA when requesting IFR clearance.",
            "Rwy 32, climb left turn hdg between 150\u00b0 to 135\u00b0 CCW from der. Maximum 250K. For climb in visual "
            "conditions obtain ATC approval for VCOA when requesting IFR clearance.",
            "or 2300-3",
            id="RIV-32",
        ),
        pytest.param(
            "Rwy 14, std w/min climb gradient of 280\u2019/NM to 3800.", "Rwy 14,", "std w/min climb gradient of 280\u2019/NM to 3800", id="EIL-14"
        ),
        pytest.param("Rwy 11, std w/min climb of 262\u2019/NM to 1600.", "Rwy 11,", "std w/min climb of 262\u2019/NM to 1600", id="MGE-11"),
        pytest.param(
            "Rwy 27, northwest departures (270-050) climb heading 274\u00b0 to 2000 before proceeding on course.",
            "Rwy 27, northwest departures (270-050) climb heading 274\u00b0 to 2000 before proceeding on course.",
            None,
            id="non-example-EVM-27-course-sector",
        ),
        pytest.param(
            "Rwy 2, diverse departures authorized only from 026\u00b0 CW to 206\u00b0, w/min climb of 302\u2019/NM to 600.",
            "Rwy 2, diverse departures authorized only from 026\u00b0 CW to 206\u00b0, w/min climb of 302\u2019/NM to 600.",
            None,
            id="non-example-NYG-2-procedure-gradient",
        ),
        pytest.param(
            "Rwy 14, climb on a heading between 318\u00b0 CW to 151\u00b0 from DER, or min climb of 320\u2019 per NM to 5100 for all other courses.",
            "Rwy 14, climb on a heading between 318\u00b0 CW to 151\u00b0 from DER, or min climb of 320\u2019 per NM to 5100 for all other courses.",
            None,
            id="non-example-LSN-14-gradient-alternative",
        ),
        pytest.param(
            "Rwy 20, climb on CIM VORTAC R-040 southwest bound to airway MEA, if not at MEA by CIM VORTAC, turn south on V263-611 "
            "until reaching MEA, then on course to assigned altitude.",
            "Rwy 20, climb on CIM VORTAC R-040 southwest bound to airway MEA, if not at MEA by CIM VORTAC, turn south on V263-611 "
            "until reaching MEA, then on course to assigned altitude.",
            None,
            id="non-example-RTN-20-airway",
        ),
    ],
)
def test_takeoff_minimum_text_leaves_the_clause(text: str, rest: str, minimums: str | None) -> None:
    assert odps.split_takeoff_minimums(text) == (rest, minimums)


def test_takeoff_minimum_text_is_kept_with_its_clause() -> None:
    nfw = (
        "Rwy 18, std w/min climb of 210\u2019/NM to 1000\u2019 or 300-1\u00be. Alternatively, with std takeoff mins and std 200\u2019/NM "
        "climb gradient, takeoff must occur no later than 1300\u2019 prior to DER. Rwy 36, std w/min climb of 211\u2019/NM to 900\u2019 "
        "or 300-1\u00bd. Alternatively, with std takeoff mins and std 200\u2019/NM climb gradient, takeoff must occur no later than "
        "1400\u2019 prior to DER."
    )
    by_runway = odps.split_departure(nfw).by_runway
    assert [clause["text"] for clause in by_runway["36"]] == ["Rwy 36,"]
    assert by_runway["36"][0]["takeoff_minimums"].startswith("std w/min climb of 211\u2019/NM to 900\u2019 or 300-1\u00bd; Alternatively")


# --- fix round 1: a shared tail reaches a "thence..." that an in-clause VCOA alternative follows ----------------------


@pytest.mark.parametrize(
    ("text", "runway", "expected"),
    [
        pytest.param(
            (
                "Rwy 17, climbing right turn heading 042\u00b0 thence \u2026 or for climb in visual conditions cross "
                "Dillon airport at or above 9000 before proceeding on course. When executing VCOA, notify ATC prior to "
                "departure. Rwy 22, for climb in visual conditions cross Dillon airport at or above 9000 before proceeding "
                "on course. When executing VCOA, notify ATC prior to departure. Rwy 35, climbing right turn "
                "thence\u2026...climb to 8900 on DLN R-005 to YARUP/DLN 19 DME fix. Aircraft departing north on V21 "
                "continue climb to MEA and proceed on course. Aircraft departing south on V121 and V21-257, climbing left "
                "turn heading 140\u00b0 to intercept DLN R-005 southbound, cross DLN VOR/DME at or above 10000 before "
                "proceeding on course."
            ),
            "17",
            (
                "Rwy 17, climbing right turn heading 042\u00b0 thence \u2026 ...climb to 8900 on DLN R-005 to YARUP/DLN 19 "
                "DME fix. Aircraft departing north on V21 continue climb to MEA and proceed on course. Aircraft departing "
                "south on V121 and V21-257, climbing left turn heading 140\u00b0 to intercept DLN R-005 southbound, cross "
                "DLN VOR/DME at or above 10000 before proceeding on course. or for climb in visual conditions cross Dillon "
                "airport at or above 9000 before proceeding on course. When executing VCOA, notify ATC prior to departure."
            ),
            id="DLN-17",
        ),
        pytest.param(
            (
                "Rwy 3, climbing left turn heading 220\u00b0, thence... or for climb in visual conditions cross Southern "
                "California Logistics airport at or above 8000 MSL before proceeding on course. Rwys 17, 21, climbing "
                "right turn heading 325\u00b0, thence... Rwy 35, climbing left turn heading 220\u00b0, thence......all "
                "aircraft climb via VCV VOR/DME R-269 to ETHER INT. Continue climb in ETHER holding pattern (NE PMD "
                "VORTAC, left turn, 247\u00b0 inbound) to MEA for direction of flight."
            ),
            "3",
            (
                "Rwy 3, climbing left turn heading 220\u00b0, thence... ...all aircraft climb via VCV VOR/DME R-269 to "
                "ETHER INT. Continue climb in ETHER holding pattern (NE PMD VORTAC, left turn, 247\u00b0 inbound) to MEA "
                "for direction of flight. or for climb in visual conditions cross Southern California Logistics airport at "
                "or above 8000 MSL before proceeding on course."
            ),
            id="VCV-3",
        ),
    ],
)
def test_shared_tail_goes_in_at_a_thence_an_alternative_follows(text: str, runway: str, expected: str) -> None:
    assert _texts(odps.split_departure(text).by_runway)[runway] == [expected]


def test_a_clause_ending_in_thence_gets_the_tail_once() -> None:
    """Non-example: OAR 11's IFR "thence..., or" is followed by a VCOA that ends "thence..."; the tail goes at the end only."""
    text = (
        "Rwy 11, climb heading 108\u00b0 and SNS VORTAC R-252 to SNS VORTAC, thence..., or for climb in visual "
        "conditions: cross Marina Muni airport at or above 2100, then proceed on SNS VORTAC R-261 to SNS VORTAC, "
        "thence... Rwy 29, climb via heading 288\u00b0 to 1200\u2019, then climbing right turn direct SNS VORTAC, "
        "thence\u2026...all aircraft continue climb in SNS holding pattern (west, left turns, 084\u00b0 inbound) "
        "to cross SNS VORTAC at or above MEA/ MCA for direction of flight before proceeding on course."
    )
    (clause,) = _texts(odps.split_departure(text).by_runway)["11"]
    assert clause.count("all aircraft continue climb") == 1
    assert clause.endswith("for direction of flight before proceeding on course.")


# --- fix round 1: error paths ------------------------------------------------------------------------------------


def test_extract_volume_without_its_pdf_in_the_metafile_exits(tmp_path: Path) -> None:
    with pytest.raises(SystemExit, match="XX-1: expected one TAKEOFF MINIMUMS pdf"):
        odps.extract_volume("XX-1", "2612", odps.Metafile({}, {}), tmp_path, tmp_path)


METAFILE_XML = (
    '<digital_tpp cycle="2612"><state_code><city_name volume="SW-2"><airport_name apt_ident="MER" icao_ident="KMER">'
    "<record><chart_code>MIN</chart_code><chart_name>TAKEOFF MINIMUMS</chart_name><pdf_name>SW2TO.PDF</pdf_name></record>"
    '</airport_name><airport_name apt_ident="O41" icao_ident=""><record><chart_code>IAP</chart_code>'
    "<chart_name>RNAV (GPS) RWY 18</chart_name><pdf_name>05208R18.PDF</pdf_name></record></airport_name></city_name>"
    "</state_code></digital_tpp>"
)


def test_parse_metafile_maps_idents_and_takeoff_minimums_pdfs(tmp_path: Path) -> None:
    path = tmp_path / "meta.xml"
    path.write_text(METAFILE_XML, encoding="utf-8")
    metafile = odps.parse_metafile(path)
    assert (metafile.icao_by_ident, metafile.pdfs_by_volume) == ({"MER": "KMER", "O41": ""}, {"SW-2": ["SW2TO.PDF"]})


WITHDRAWN_METAFILE_XML = (
    '<digital_tpp cycle="2613"><state_code><city_name volume="AK-1"><airport_name apt_ident="AKN" icao_ident="PAKN">'
    "<record><chart_code>MIN</chart_code><chart_name>TAKEOFF MINIMUMS</chart_name><useraction></useraction>"
    "<pdf_name>AKTO.PDF</pdf_name></record></airport_name>"
    '<airport_name apt_ident="Z09" icao_ident="PFKA"><record><chart_code>MIN</chart_code>'
    "<chart_name>TAKEOFF MINIMUMS</chart_name><useraction>D</useraction><pdf_name>DELETED_JOB.PDF</pdf_name></record>"
    "</airport_name></city_name></state_code></digital_tpp>"
)


class _FetchReached(Exception):
    pass


def test_extract_volume_ignores_a_withdrawn_takeoff_minimums_chart(tmp_path: Path, monkeypatch: pytest.MonkeyPatch) -> None:
    path = tmp_path / "meta.xml"
    path.write_text(WITHDRAWN_METAFILE_XML, encoding="utf-8")
    fetched: list[str] = []

    def fake_fetch(url: str, dest: Path) -> Path:
        fetched.append(url)
        raise _FetchReached

    monkeypatch.setattr(odps, "fetch", fake_fetch)
    with pytest.raises(_FetchReached):
        odps.extract_volume("AK-1", "2613", odps.parse_metafile(path), tmp_path, tmp_path)
    assert fetched == [f"{odps.DTPP_URL}/2613/AKTO.PDF"]


def test_resolve_cycle_falls_back_to_the_metafile_and_says_why(
    tmp_path: Path, monkeypatch: pytest.MonkeyPatch, capsys: pytest.CaptureFixture[str]
) -> None:
    path = tmp_path / "meta.xml"
    path.write_text(METAFILE_XML, encoding="utf-8")

    def offline(url: str, accept: str = "*/*") -> bytes:
        raise OSError("network unreachable")

    monkeypatch.setattr(odps, "_get", offline)
    monkeypatch.setattr(odps, "fetch", lambda url, dest: path)
    assert odps.resolve_cycle(tmp_path) == "2612"
    assert "network unreachable" in capsys.readouterr().err


@pytest.mark.parametrize(("day", "cycle"), [(date(2026, 11, 25), "2611"), (date(2026, 11, 26), "2612"), (date(2025, 1, 23), "2501")])
def test_airac_cycle_of_a_day(day: date, cycle: str) -> None:
    assert odps.airac_cycle(day) == cycle


def test_parse_on_a_folder_with_no_volumes_exits_naming_it(tmp_path: Path) -> None:
    with pytest.raises(SystemExit, match="no volume JSON"):
        odps.parse_command(tmp_path, tmp_path / "out")


def test_continued_heading_of_an_unseen_airport_warns(capsys: pytest.CaptureFixture[str]) -> None:
    lines = [
        odps.Line("ATWATER, CA", 19.0, True),
        odps.Line("CASTLE (MER) (CON\u2019T)", 22.0, True),
        odps.Line("Rwy 31, climb heading 306\u00b0 to 1100 before turning right.", 33.0, False),
        odps.Line("TAKEOFF OBSTACLE NOTES:", 30.0, False),
    ]
    assert odps.segment_lines(lines, {}) == []
    assert "MER" in capsys.readouterr().err
