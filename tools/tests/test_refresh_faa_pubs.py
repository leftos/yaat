"""Tests for the HTML-to-Markdown converter of tools/refresh-faa-pubs.py, on fragments saved from the FAA's JO 7110.65CC and AIM pages.

The script is loaded by path and needs its own dependency:

    uv run --with beautifulsoup4 pytest tools/tests/test_refresh_faa_pubs.py
"""

from __future__ import annotations

import http.client
import importlib.util
import sys
from pathlib import Path
from typing import Any

import pytest

TOOLS_DIR = Path(__file__).resolve().parents[1]
FIXTURES = Path(__file__).resolve().parent / "fixtures" / "faa-pubs"


def _load_module() -> Any:
    spec = importlib.util.spec_from_file_location("refresh_faa_pubs", TOOLS_DIR / "refresh-faa-pubs.py")
    assert spec is not None and spec.loader is not None
    module = importlib.util.module_from_spec(spec)
    sys.modules["refresh_faa_pubs"] = module
    spec.loader.exec_module(module)
    return module


faa = _load_module()
ORDER = faa.PUBLICATIONS["7110"]
AIM = faa.PUBLICATIONS["aim"]


def _read(fixture: str) -> str:
    return (FIXTURES / fixture).read_text(encoding="utf-8")


def _convert(fixture: str) -> str:
    source = faa.parse(_read(fixture))
    faa.prepare(source, ORDER)
    return faa.join(faa.blocks(source))


def _aim_page(fixture: str) -> Any:
    source = faa.parse(_read(fixture))
    faa.prepare(source, AIM)
    return faa.Page("page.md", "", faa.join(faa.blocks(source)), source)


def _all_problems(page: Any) -> list[str]:
    return [*faa.word_problems(page), *faa.table_problems(page), *faa.figure_problems(page), *faa.structure_problems(page)]


def _page() -> Any:
    """Convert three paragraphs as one page, so that a short loss is under one percent of its words."""
    names = ("nested-list-with-note.html", "intersection-separation-3-9-7.html", "four-levels-13-2-3.html")
    source = faa.parse("".join((FIXTURES / name).read_text(encoding="utf-8") for name in names))
    return faa.Page("page.md", "", faa.join(faa.blocks(source)), source)


def _edition(name: str, change: str, effective: str) -> Any:
    return faa.Edition(name=name, change=change, effective=effective, source=ORDER.address())


def _cache_page(cache: Path, name: str) -> None:
    (cache / name).parent.mkdir(parents=True, exist_ok=True)
    (cache / name).write_text("<html></html>", encoding="utf-8")


BASIC = _edition("JO 7110.65CC", "Basic", "December 24, 2026")
TOUCH_AND_GO_NOTE = (
    "> NOTE-\n    >\n    > Aircraft conducting touch\u2010and\u2010go and stop\u2010and\u2010go operations "
    "are considered to be departing from an intersection."
)
ADVISORY = "Issue a wake turbulence advisory before clearing the aircraft for takeoff."
NO_IMMEDIATE_TAKEOFF = "Do not clear the intersection departure for an immediate takeoff."
CHANGE_1 = _edition("JO 7110.65CC", "Change 1", "June 10, 2027")
CHAPTER_11_TITLES = {"chap_11.html": "Unmanned Aircraft Systems (UAS)", "chap11_section_4.html": "Airspace Access for UAS"}


def test_nested_list_keeps_its_note_inside_the_item() -> None:
    markdown = _convert("nested-list-with-note.html")

    assert markdown.startswith("#### 3-7-1.\u2002GROUND TRAFFIC MOVEMENT\n\nIssue by radio or directional light signals")
    assert "\n> REFERENCE-\n>\n> FAA Order JO 7210.3, Para 4-3-1, Letters of Agreement.\n> FAA Order JO 7210.3, Para 4-3-2, " in markdown
    assert "\n- a. Do not issue *conditional* instructions" in markdown
    assert "\n  > FAA Order JO 7110.65, Para [3-1-3](chap03_sec01.md), Use of Active Runways.\n" in markdown
    assert "\n- c. Do not use the word “cleared” in conjunction with" in markdown
    assert markdown.count("REFERENCE-") == len(["paragraph", "item 2", "item 4", "item 5"])


def test_table_keeps_every_row_and_the_column_of_a_cell_under_a_row_span() -> None:
    lines = _convert("table.html").split("\n")

    assert lines[:5] == ["***TBL 2-3-10*", "Aircraft Equipment Suffixes**", "", "|  |  |  |  |", "| --- | --- | --- | --- |"]
    assert lines[5] == "| **Separation Standard** | **Navigation Capability** | **Transponder Capability** | **Suffix** |"
    assert lines[6:8] == ["| RVSM | Any | Failed transponder | /H |", "| | Any | Failed Mode C | /O |"]
    assert "| | | Transponder with Mode C | /U |" in lines
    rows = (FIXTURES / "table.html").read_text(encoding="utf-8").count("<tr")
    assert len(lines) == len(lines[:5]) + rows


def test_phraseology_keeps_one_line_for_each_line_of_the_site() -> None:
    markdown = _convert("phraseology.html")

    assert markdown.startswith(
        "> PHRASEOLOGY-\n>\n> HOLD POSITION.\n> HOLD FOR (reason)\n> CROSS (runway), at (runway/taxiway)\n> \u2002or\n> TAXI/CONTINUE TAXIING"
    )
    assert markdown.endswith("\n> FOLLOW (traffic) (restrictions as necessary)\n> \u2002or\n> BEHIND (traffic).")


def test_numbered_list_inside_a_note_keeps_the_faas_numbers() -> None:
    markdown = _convert("nested-list-with-note.html")

    assert "\n\n  > NOTE-\n  >\n  > - 1. The following are examples of unconditional instructions" in markdown
    assert '\n  > - 2. “PROCEED AS REQUESTED" is not approved phraseology' in markdown


def test_four_levels_of_a_list_carry_the_faas_own_markers() -> None:
    markdown = _convert("four-levels-13-2-3.html")

    assert "\n- c. Electronic Flight Strip Management.\n  - 1. Electronic flight strips must be maintained" in markdown
    assert "\n    - (a) Annotations.\u2002Ensure that annotations are kept up to date.\n    - (b) Reduced Separation Flags." in markdown
    assert "\n      - (1) M- Mach Number Technique (MNT).\n      - (2) R- Reduced MNT.\n" in markdown
    assert "\n    - (c) Degraded RNP.\u2002Select when" in markdown


def test_intersection_departure_intervals_are_a_b_and_c() -> None:
    markdown = _convert("intersection-separation-3-9-7.html")

    assert "\n  - 3. Separate aircraft departing from an intersection on the same runway" in markdown
    assert "\n    - (a) Category B, C, D, E, F, G, H, or I aircraft behind Category A aircraft" in markdown
    assert "\n    - (b) Category B, C, D, E, F, G, H, or I aircraft behind Category B or D aircraft" in markdown
    assert "\n    - (c) Category E, F, G, H, or I aircraft behind Category C aircraft" in markdown


def test_completeness_check_passes_the_converters_own_page() -> None:
    assert list(faa.word_problems(_page())) == []


@pytest.mark.parametrize(
    ("text", "replacement"),
    [
        (" does not start takeoff roll until at least", " does start takeoff roll until at least"),
        (TOUCH_AND_GO_NOTE, ""),
        (f"{ADVISORY}\n  - 2. {NO_IMMEDIATE_TAKEOFF}", f"{NO_IMMEDIATE_TAKEOFF}\n  - 2. {ADVISORY}"),
    ],
    ids=["dropped not", "dropped NOTE", "swapped sentences"],
)
def test_completeness_check_fails(text: str, replacement: str) -> None:
    page = _page()
    changed = page.body.replace(text, replacement, 1)
    assert changed != page.body, "the fragment no longer holds the text this test takes out"
    page.body = changed

    assert list(faa.word_problems(page)) != []


def test_cache_of_the_same_edition_is_used_again(tmp_path: Path) -> None:
    faa.open_cache(tmp_path, BASIC)
    _cache_page(tmp_path, "atc_html/chap1_section_1.html")

    faa.open_cache(tmp_path, BASIC)


def test_cache_of_another_change_is_refused(tmp_path: Path) -> None:
    faa.open_cache(tmp_path, BASIC)

    with pytest.raises(faa.RefreshError, match=r"Basic.*Change 1.*empty") as refusal:
        faa.open_cache(tmp_path, CHANGE_1)
    assert str(tmp_path) in str(refusal.value)


def test_glossary_from_an_older_record_is_refused(tmp_path: Path) -> None:
    faa.open_cache(tmp_path, _edition("JO 7110.65BB", "Change 3", "July 9, 2026"))
    _cache_page(tmp_path, "pcg_html/glossary-a.html")

    with pytest.raises(faa.RefreshError, match=r"7110\.65BB.*7110\.65CC"):
        faa.open_cache(tmp_path, BASIC)


def test_aim_index_names_its_edition() -> None:
    edition = faa.read_edition(_read("aim-index.html"), AIM)

    assert edition.line() == (
        "Edition: Aeronautical Information Manual (Basic), effective December 24, 2026. "
        "Source: https://www.faa.gov/air_traffic/publications/atpubs/aim_html/"
    )


def test_aim_section_has_its_title_the_faas_markers_and_links_to_local_files() -> None:
    page = faa.section_page("chap11_section_4.html", _read("aim-section-11-4.html"), CHAPTER_11_TITLES, AIM)

    assert page.file_name == "chap11_sec04.md"
    assert page.title.startswith("# AIM - Chapter 11: Unmanned Aircraft Systems (UAS)\n\n## Section 4. Airspace Access for UAS\n")
    assert page.paragraphs == ["11-4-1.\u2002Recreational Flyers"]
    assert "\n- a. Advisory Circular 91-57, Exception for Limited Recreational Operations" in page.body
    assert "\n- c. Operations in controlled airspace or uncontrolled airspace above 400 feet AGL." in page.body
    assert "\n  - 1. " in page.body
    assert _all_problems(page) == []
    assert list(faa.heading_problems(page)) == []


def test_aim_link_to_another_section_names_its_local_file() -> None:
    assert faa.local_target("chap11_section_4.html#c_recreational_flyers_11_4_1", AIM.address()) == "chap11_sec04.md"
    assert faa.local_target("../atc_html/chap3_section_1.html", AIM.address()) == f"{ORDER.address()}chap3_section_1.html"


def test_aim_appendix_takes_its_number_from_its_page_and_its_title_once() -> None:
    page = faa.other_page("appendix_1.html", _read("aim-appendix-1.html"), AIM)

    assert page.text().startswith("# AIM - Appendix 1\n\n**Appendix 1. Bird/Other Wildlife Strike Report**\n\n[Image: ")
    assert page.text().count("Wildlife Strike Report") == 1


def test_list_with_authored_markers_keeps_them() -> None:
    page = _aim_page("aim-authored-markers-4-4-10.html")

    assert page.body.startswith("> EXAMPLE-\n>\n> - 2. \u201cUnited Four Seventeen, descend at pilot\u2019s discretion")
    assert _all_problems(page) == []


def test_figure_that_holds_a_table_keeps_the_table() -> None:
    page = _aim_page("aim-figure-with-table-5-4-5.html")

    assert page.body.startswith("FIG 5-4-12\nExample of LNAV and Circling Minima Lower Than LNAV/VNAV DA.")
    assert "\n| **CATEGORY** | **A** | **B** | **C** | **D** |\n" in page.body
    assert _all_problems(page) == []


def test_seal_inside_a_figures_table_is_named() -> None:
    page = _aim_page("aim-figure-with-seal-7-1-28.html")

    assert page.body.startswith("FIG 7-1-22\nKey to Aerodrome Forecast (TAF)")
    assert "| [Image: Federal Aviation Administration seal] | **Key to Aerodrome Forecast" in page.body
    assert _all_problems(page) == []


def test_figure_without_a_number_is_named_by_its_picture() -> None:
    page = _aim_page("aim-figure-without-number-appendix-4.html")

    assert page.body.startswith("FIG 4-1\nFAA Form 7233-4, Pre-Flight Pilot Checklist and International Flight Plan\n\n")
    assert page.body.endswith("\n[Image: FAA Form 7233-4, Pre-Flight Pilot Checklist and International Flight Plan (continued)]")
    assert _all_problems(page) == []


def test_raised_fraction_does_not_run_into_the_whole_number() -> None:
    page = _aim_page("aim-raised-fraction-5-3-8.html")

    assert "\n- (2) Above 14,000 feet MSL: 1 1/2 minutes." in page.body
    assert _all_problems(page) == []


def test_raised_ending_of_an_ordinal_stays_on_its_number() -> None:
    source = faa.parse("<p>the 53<sup>rd</sup> Weather Reconnaissance Squadron</p>")
    faa.prepare(source, AIM)

    assert faa.join(faa.blocks(source)) == "the 53rd Weather Reconnaissance Squadron"


def test_completeness_check_fails_when_a_figures_table_is_lost() -> None:
    page = _aim_page("aim-figure-with-table-5-4-5.html")
    page.body = "\n".join(line for line in page.body.split("\n") if not line.startswith("|"))

    assert list(faa.word_problems(page)) != []
    assert list(faa.table_problems(page)) != []


def test_box_is_a_block_quote_so_its_items_stand_apart_from_the_paragraphs_around_it() -> None:
    page = _aim_page("aim-example-box-7-1-22.html")

    assert "\n  > EXAMPLE-\n  >\n  > - 1. Denver Tower, Cessna 1234 encountered wind shear, loss of 20 knots at 400.\n  > - 2. Tulsa" in page.body
    assert "\n  - 1. Pilots who are not able to report wind shear" in page.body
    assert "\n  > - 1. Pilots who are not" not in page.body
    assert _all_problems(page) == []


@pytest.mark.parametrize(
    ("fixture", "text", "replacement"),
    [
        ("intersection-separation-3-9-7.html", "\n    - (b) Category", "\n  - (b) Category"),
        ("intersection-separation-3-9-7.html", "- (b) Category", "- b. Category"),
        ("aim-example-box-7-1-22.html", "\n  > EXAMPLE-\n  >\n  >", "\n> EXAMPLE-\n>\n>"),
    ],
    ids=["item moved up a level", "other marker", "box moved out of its item"],
)
def test_structure_check_fails(fixture: str, text: str, replacement: str) -> None:
    page = _aim_page(fixture)
    assert list(faa.structure_problems(page)) == []
    changed = page.body.replace(text, replacement, 1)
    assert changed != page.body, "the fragment no longer holds the text this test takes out"
    page.body = changed

    assert list(faa.structure_problems(page)) != []


def _html_page(html: str) -> Any:
    source = faa.parse(html)
    faa.prepare(source, AIM)
    return faa.Page("page.md", "", faa.join(faa.blocks(source)), source)


def test_decimal_point_is_part_of_a_number() -> None:
    page = _html_page("<p>Allow 1.5 miles.</p>")
    assert _all_problems(page) == []
    page.body = page.body.replace("1.5", "1 5")

    assert list(faa.word_problems(page)) != []


def test_quote_mark_is_no_word_but_a_greater_than_in_the_text_is_one() -> None:
    box = '<aside><p class="block-title">NOTE-</p><div class="block-content"><p>Above &gt; 40 dBZ.</p>'
    page = _html_page(f"{box}<table><tr><td>a</td></tr></table></div></aside>")

    assert page.body.startswith("> NOTE-\n>\n> Above > 40 dBZ.\n>\n> |  |")
    assert _all_problems(page) == []
    assert faa.markdown_words("> Above > 40") == ["Above", ">", "40"]


@pytest.mark.parametrize(
    "html",
    ['<ol class="level-one" start="2"><li>x</li></ol>', '<ol class="level-one"><li value="3">x</li></ol>'],
    ids=["start", "value"],
)
def test_list_that_does_not_count_from_one_is_refused(html: str) -> None:
    with pytest.raises(faa.RefreshError, match=r"start|value"):
        faa.join(faa.blocks(faa.parse(html)))


@pytest.mark.parametrize("on_disk", [True, False], ids=["cached", "fetched"])
def test_page_that_was_cut_short_is_refused(tmp_path: Path, monkeypatch: pytest.MonkeyPatch, on_disk: bool) -> None:
    half = "<html><body><p>half"
    if on_disk:
        (tmp_path / "a.html").write_text(half, encoding="utf-8")
    monkeypatch.setattr(faa, "fetch", lambda _: half)
    monkeypatch.setattr(faa, "PAUSE_SECONDS", 0)

    with pytest.raises(faa.RefreshError, match=r"a\.html.*delete it"):
        faa.cached(tmp_path, "a.html")
    assert (tmp_path / "a.html").exists() == on_disk
    assert list(tmp_path.glob("*.part")) == []


def test_index_page_that_was_cut_short_is_refused(monkeypatch: pytest.MonkeyPatch) -> None:
    monkeypatch.setattr(faa, "fetch", lambda _: "<html><body>")

    with pytest.raises(faa.RefreshError, match="does not end in"):
        faa.check(AIM, Path("unused"))


def test_dropped_connection_is_a_refresh_error(monkeypatch: pytest.MonkeyPatch) -> None:
    def dropped(*_: object, **__: object) -> None:
        raise http.client.IncompleteRead(b"half")

    monkeypatch.setattr(faa.urllib.request, "urlopen", dropped)

    with pytest.raises(faa.RefreshError, match="IncompleteRead"):
        faa.fetch("aim_html/index.html")


def test_aim_index_file_names_what_it_leaves_out_and_the_order_does_not() -> None:
    aim = faa.index_text(AIM, BASIC, [], None)

    assert f"{BASIC.line()}\n\nNot included: [Code of Federal Regulations and Advisory Circulars](" in aim
    assert "Not included" not in faa.index_text(ORDER, BASIC, [], None)


@pytest.mark.parametrize("level", ["level-three", "level-four"])
def test_list_inside_a_box_is_numbered_one_two_as_the_faas_page_shows_it(level: str) -> None:
    box = '<aside><p class="block-title">NOTE-</p><div class="block-content">'
    page = _html_page(f'{box}<ol class="ol {level}" type="i"><li>First.</li><li>Second.</li></ol></div></aside>')

    assert page.body == "> NOTE-\n>\n> - 1. First.\n> - 2. Second."
    assert _all_problems(page) == []
