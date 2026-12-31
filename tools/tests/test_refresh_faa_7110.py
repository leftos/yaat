"""Tests for the HTML-to-Markdown converter of tools/refresh-faa-7110.py, on fragments saved from the FAA's JO 7110.65CC pages.

The script is loaded by path and needs its own dependency:

    uv run --with beautifulsoup4 pytest tools/tests/test_refresh_faa_7110.py
"""

from __future__ import annotations

import importlib.util
import sys
from pathlib import Path
from typing import Any

import pytest

TOOLS_DIR = Path(__file__).resolve().parents[1]
FIXTURES = Path(__file__).resolve().parent / "fixtures" / "faa-7110"


def _load_module() -> Any:
    spec = importlib.util.spec_from_file_location("refresh_faa_7110", TOOLS_DIR / "refresh-faa-7110.py")
    assert spec is not None and spec.loader is not None
    module = importlib.util.module_from_spec(spec)
    sys.modules["refresh_faa_7110"] = module
    spec.loader.exec_module(module)
    return module


faa = _load_module()


def _convert(fixture: str) -> str:
    return faa.join(faa.blocks(faa.parse((FIXTURES / fixture).read_text(encoding="utf-8"))))


def _page() -> Any:
    """Convert three paragraphs as one page, so that a short loss is under one percent of its words."""
    names = ("nested-list-with-note.html", "intersection-separation-3-9-7.html", "four-levels-13-2-3.html")
    source = faa.parse("".join((FIXTURES / name).read_text(encoding="utf-8") for name in names))
    return faa.Page("page.md", "", faa.join(faa.blocks(source)), source)


def _edition(order: str, change: str, effective: str) -> Any:
    return faa.Edition(order=order, change=change, effective=effective)


def _cache_page(cache: Path, name: str) -> None:
    (cache / name).parent.mkdir(parents=True, exist_ok=True)
    (cache / name).write_text("<html></html>", encoding="utf-8")


BASIC = _edition("7110.65CC", "Basic", "December 24, 2026")
TOUCH_AND_GO_NOTE = (
    "NOTE-\n\n    Aircraft conducting touch\u2010and\u2010go and stop\u2010and\u2010go operations "
    "are considered to be departing from an intersection."
)
ADVISORY = "Issue a wake turbulence advisory before clearing the aircraft for takeoff."
NO_IMMEDIATE_TAKEOFF = "Do not clear the intersection departure for an immediate takeoff."
CHANGE_1 = _edition("7110.65CC", "Change 1", "June 10, 2027")


def test_nested_list_keeps_its_note_inside_the_item() -> None:
    markdown = _convert("nested-list-with-note.html")

    assert markdown.startswith("#### 3-7-1.\u2002GROUND TRAFFIC MOVEMENT\n\nIssue by radio or directional light signals")
    assert "\nREFERENCE-\n\nFAA Order JO 7210.3, Para 4-3-1, Letters of Agreement.\nFAA Order JO 7210.3, Para 4-3-2, " in markdown
    assert "\n- a. Do not issue *conditional* instructions" in markdown
    assert "\n  FAA Order JO 7110.65, Para [3-1-3](chap03_sec01.md), Use of Active Runways.\n" in markdown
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
        "PHRASEOLOGY-\n\nHOLD POSITION.\nHOLD FOR (reason)\nCROSS (runway), at (runway/taxiway)\n\u2002or\nTAXI/CONTINUE TAXIING"
    )
    assert markdown.endswith("\nFOLLOW (traffic) (restrictions as necessary)\n\u2002or\nBEHIND (traffic).")


def test_numbered_list_inside_a_note_keeps_the_faas_numbers() -> None:
    markdown = _convert("nested-list-with-note.html")

    assert "\n\n  NOTE-\n\n  - 1. The following are examples of unconditional instructions" in markdown
    assert '\n  - 2. “PROCEED AS REQUESTED" is not approved phraseology' in markdown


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
    faa.open_cache(tmp_path, _edition("7110.65BB", "Change 3", "July 9, 2026"))
    _cache_page(tmp_path, "pcg_html/glossary-a.html")

    with pytest.raises(faa.RefreshError, match=r"7110\.65BB.*7110\.65CC"):
        faa.open_cache(tmp_path, BASIC)
