# /// script
# requires-python = ">=3.13"
# dependencies = ["pdfplumber==0.11.11"]
# ///
"""Download the FAA d-TPP takeoff-minimums PDFs for a cycle and segment their text per airport.

    uv run tools/odp/build_textual_odps.py extract --volumes SW-2 SW-4 [--cycle 2612] [--cache-dir .tmp/odp] --out <dir>
    uv run tools/odp/build_textual_odps.py parse --in <extract out>/<cycle> --out <dir>
    uv run tools/odp/build_textual_odps.py export --legs <parse out>/<cycle> --artcc ZOA [--artcc ...] [--cache-dir .tmp/odp] --out <dir>

Each volume's {VOL}TO.PDF holds the IFR takeoff minimums, textual obstacle departure procedures and
diverse vector areas of every airport in the volume. The output is one JSON per volume with one
record per airport, its sections, and its DEPARTURE PROCEDURE text split by runway.
"""

from __future__ import annotations

import argparse
import itertools
import json
import re
import sys
import urllib.request
import xml.etree.ElementTree as ET
from collections import Counter
from collections.abc import Callable, Iterable, Sequence
from dataclasses import dataclass, field
from datetime import date
from pathlib import Path
from typing import Any

import pdfplumber

API_URL = "https://external-api.faa.gov/apra/dtpp/info?edition=current"
DTPP_URL = "https://aeronav.faa.gov/d-tpp"
METAFILE = "d-TPP_Metafile.xml"
USER_AGENT = "yaat-odp-extractor/1.0"
HTTP_TIMEOUT = 120

# Page geometry of the FAA takeoff-minimums pages, in points.
MARGIN = 15.0  # the rotated effective-date strips run down both edges
HEADER_BOTTOM = 40.0
FOOTER_TOP = 555.0
HEADING_MAX_X = 26.0  # airport headings start at the column's left edge; body text is indented
LINE_TOLERANCE = 2.0
WORD_GAP = 0.5  # words closer than this are one word split at a font change
GUTTER_BAND = (0.4, 0.6)  # a column gutter lies in the middle fifth of the page
MIN_GUTTER = 6.0

AIRAC_EPOCH = date(2025, 1, 23)  # AIRAC 2501, the d-TPP edition schedule
CYCLE_DAYS = 28
YEAR_DIGITS = 2
ICAO_LENGTH = 4

LIGATURES = str.maketrans({"\ufb00": "ff", "\ufb01": "fi", "\ufb02": "fl", "\ufb03": "ffi", "\ufb04": "ffl"})
CONT = r"\(?CON['\u2019]T\)?"
CONT_LINE_RE = re.compile(rf"^{CONT}$")
CONT_SUFFIX_RE = re.compile(rf"\s*{CONT}\s*$")
CONT_CLAUSE_RE = re.compile(rf"^(?:R ?wys?|All Rwys)[^,]*?{CONT}\s*,?\s*")
SPLIT_RWY_RE = re.compile(r"\bR wy(s?)\b")
CITY_RE = re.compile(r"^(?P<city>.+), (?P<state>[A-Z]{2})$")
NAME_RE = re.compile(r"^(?P<name>.*?)\s*\((?P<ident>[A-Z0-9]{3,4})\)(?:\s*\((?P<icao>[A-Z0-9]{4})\))?$")
AMDT_RE = re.compile(r"^(?:AMDT|ORIG|\d{2}[A-Z]{3}\d{2}\b|\(\d{5}\))")  # UAM's line is the Julian date alone
TAKEOFF = r"TAK(?:E-?)?OFF"  # the volumes also spell it TAKE-OFF and TAKOFF
SECTION_RE = re.compile(
    rf"^(?P<head>{TAKEOFF} OBSTACLE NOTES?|{TAKEOFF} MIN[A-Z]*|DEPA[A-Z]* PROCEDURES?|VCOA|DIVERSE VECTOR AREA \(RADAR VECTORS\))"
    r"\s*(?::\s*(?P<rest>.*)|$)"  # a line holding only the heading may lack its colon (XNO)
)
INLINE_VCOA_RE = re.compile(r"^(?P<head>VCOA)\s+(?P<rest>(?:Rwys?|All)\b.*)$")  # older entries set VCOA inside the procedure
TITLES = (
    (re.compile(rf"^{TAKEOFF} MINIMUMS? AND \(OBSTACLE\)\s*DEPARTURE PROCEDURES?$"), "departure_procedure"),
    (re.compile(r"^DIVERSE VECTOR AREA \(RADAR VECTORS\)$"), "diverse_vector_area"),
)
SECTION_KEYS = (
    ("OBSTACLE", "obstacle_notes"),
    ("MIN", "takeoff_minimums"),
    ("PROCEDURE", "departure_procedure"),
    ("VCOA", "vcoa"),
    ("DIVERSE", "diverse_vector_area"),
)
SECTIONS = ("takeoff_minimums", "departure_procedure", "vcoa", "obstacle_notes", "diverse_vector_area")

REFERRAL = r"Use (?P<name>[A-Z][A-Z0-9 ()/'\u2019-]*?)(?:\s+\(?(?:RNAV|OBSTACLE)\)?)* DEPARTURE(?:\s*\((?:RNAV|OBSTACLE)\))*\.?"
REFERRAL_RE = re.compile(REFERRAL)
REFERRALS_RE = re.compile(rf"^(?:{REFERRAL}\s*)+")
QUALIFIER_RE = re.compile(r"\s*\((?:RNAV|OBSTACLE)\)")
RUNWAY = r"\d{1,2}[LRC]?(?:/(?:\d{1,2}[LRC]?|[LRC]))*\b"  # "1L/R" both sides, "5/23" both ends
RUNWAY_LIST = rf"{RUNWAY}(?:\s*(?:,|and|&)\s*{RUNWAY})*"
CLAUSE_RE = re.compile(
    rf"(?:^|(?<=[.\u2026;:])\s+|(?<=[A-Za-z])\s+(?=Rwys?\s+{RUNWAY_LIST}\s*,))"  # after a sentence end, or "Rwy N," after a word (dropped full stop)
    rf"(?P<head>All (?:Rwys|[Rr]unways)|Rwys?\s+(?P<list>{RUNWAY_LIST}))\s*,?"
)
RUNWAY_RE = re.compile(r"(?P<num>\d{1,2})(?P<sides>[LRC]?(?:/[LRC])*)")
TAIL_RE = re.compile(
    r"(?:(?<=\s)|^)(?:\u2026|\.\.\.)(?=\S)"  # an ellipsis opening a word: "…all aircraft"
    r"|(?:(?<=\u2026)|(?<=\.\.\.))(?:\u2026|\.\.\.)"  # the second of a doubled ellipsis: "thence……climb"
    r"|(?:(?<=[Tt]hence\u2026)|(?<=[Tt]hence\.\.\.))\s+(?=[A-Z])"  # a sentence after the last "thence…"
    r"|(?<=[.\u2026])\s+(?=All aircraft\b)"
)
CEILING_VISIBILITY = r"(?<![\w-])\d{3,4}-(?:[1-9][\u00bc\u00bd\u00be]?|[\u00bc\u00bd\u00be])\*?(?![\w-])"  # "300-1\u00bd", "6700-3*", not "(270-050)"
STD_GRADIENT = r"std\.?\s*w/\s?min\.?\s+climb\s+(?:gradient\s+)?of\s+\d+\s*['\u2019]?\s*(?:/\s*|per\s+)NM\s+to\s+\d{3,5}\s*['\u2019]?"
TAKEOFF_PART = rf"(?:{CEILING_VISIBILITY}|{STD_GRADIENT})"
TAKEOFF_MINIMUMS_RE = re.compile(
    rf"(?:\bor\s+)?{TAKEOFF_PART}(?:\s*\*?\s*\*?or\s+{TAKEOFF_PART})*"  # "std w/min climb of 214'/NM to 500 or 300-1\u00bd"
    r"|Alternatively,\s+with\s+std\.?\s+takeoff\s+mins?\b[^.]*",  # "Alternatively, with std takeoff mins and ... prior to DER"
    re.I,
)
THENCE_OR_RE = re.compile(r"thence\s*(?:\u2026|\.\.\.)(?=\s*,?\s*or\b)", re.I)
UNSPLIT_RE = re.compile(r"\bR(?:wy|WY|unway|UNWAY)s?\s*\d|\bUse\b.*\bDEPARTURE\b")
ELLIPSIS_END = ("\u2026", "...")


@dataclass(frozen=True)
class Line:
    """One line of reading-order text; bold is true when every word on it is set in a bold font."""

    text: str
    x0: float
    bold: bool


@dataclass
class Airport:
    """An airport section being collected from the page lines."""

    ident: str
    city: str
    state: str
    name: str
    heading_icao: str | None = None
    amdt: dict[str, str] = field(default_factory=dict)
    sections: dict[str, list[str]] = field(default_factory=dict)


@dataclass(frozen=True)
class DepartureSplit:
    """The DEPARTURE PROCEDURE text split into runway clauses and a referral.

    general is the text no runway clause claimed (a leading note, or a text naming no runway); it is filed under "ALL"
    because the volume's preamble says procedures apply to all runways unless otherwise specified.
    """

    referral: str | None
    by_runway: dict[str, list[dict[str, str | None]]]  # one {"text", "takeoff_minimums"} per runway head naming the runway
    general: str


# --- cycle and downloads ----------------------------------------------------------------------


def cycle_from_edition(edition_date: str, edition_number: int) -> str:
    """Return the d-TPP cycle (YYNN) for an APRA edition date "MM/DD/YYYY" and edition number."""
    year = edition_date.strip().split("/")[-1]
    return f"{year[-YEAR_DIGITS:]}{edition_number:02d}"


def airac_cycle(day: date) -> str:
    """Return the AIRAC cycle (YYNN) in effect on a day; the d-TPP is published on the AIRAC schedule."""
    start = AIRAC_EPOCH.toordinal() + (day.toordinal() - AIRAC_EPOCH.toordinal()) // CYCLE_DAYS * CYCLE_DAYS
    first = date.fromordinal(start)
    return f"{first.year % 100:02d}{(first.timetuple().tm_yday - 1) // CYCLE_DAYS + 1:02d}"


def _get(url: str, accept: str = "*/*") -> bytes:
    request = urllib.request.Request(url, headers={"User-Agent": USER_AGENT, "Accept": accept})
    with urllib.request.urlopen(request, timeout=HTTP_TIMEOUT) as response:
        return response.read()


def fetch(url: str, dest: Path) -> Path:
    """Download url to dest unless dest is already there."""
    if dest.exists():
        return dest
    dest.parent.mkdir(parents=True, exist_ok=True)
    partial = dest.with_suffix(dest.suffix + ".part")
    partial.write_bytes(_get(url))
    partial.replace(dest)
    return dest


def resolve_cycle(cache_dir: Path) -> str:
    """Ask the APRA API for the current edition; failing that, the AIRAC cycle of today as the metafile names it."""
    try:
        edition = json.loads(_get(API_URL, "application/json"))["edition"][0]
        return cycle_from_edition(edition["editionDate"], int(edition["editionNumber"]))
    except (OSError, ValueError, KeyError, IndexError) as error:
        print(f"warning: no current edition from the APRA API ({error!r}); using the AIRAC cycle of today", file=sys.stderr)
        cycle = airac_cycle(date.today())  # noqa: DTZ011 - the FAA cycle is a calendar date, not an instant
        metafile = fetch(f"{DTPP_URL}/{cycle}/xml_data/{METAFILE}", cache_dir / cycle / METAFILE)
        return ET.parse(metafile).getroot().get("cycle") or cycle


WITHDRAWN_USERACTION = "D"


@dataclass(frozen=True)
class Metafile:
    """What the extractor needs from the d-TPP metafile."""

    icao_by_ident: dict[str, str]
    pdfs_by_volume: dict[str, list[str]]


def parse_metafile(path: Path) -> Metafile:
    """Map apt_ident to icao_ident ("" where the metafile has none), and each volume to its TAKEOFF MINIMUMS pdf names.

    A record whose useraction is D is a chart withdrawn this cycle (its pdf_name is DELETED_JOB.PDF) and is skipped.
    """
    icao: dict[str, str] = {}
    pdfs: dict[str, set[str]] = {}
    for city in ET.parse(path).getroot().iter("city_name"):
        volume = city.get("volume", "")
        for airport in city.iter("airport_name"):
            icao[airport.get("apt_ident", "")] = airport.get("icao_ident", "")
            for record in airport.iter("record"):
                if record.findtext("useraction") == WITHDRAWN_USERACTION:
                    continue
                if record.findtext("chart_code") == "MIN" and record.findtext("chart_name") == "TAKEOFF MINIMUMS":
                    pdfs.setdefault(volume, set()).add(record.findtext("pdf_name") or "")
    return Metafile(icao, {volume: sorted(names) for volume, names in pdfs.items()})


# --- text extraction --------------------------------------------------------------------------


def find_gutter(words: Sequence[dict[str, Any]], width: float) -> float | None:
    """Return the x of the widest vertical gap in word coverage near the page centre, or None for one column."""
    low, high = int(width * GUTTER_BAND[0]), int(width * GUTTER_BAND[1])
    covered = [False] * (high - low)
    for word in words:
        for x in range(max(low, int(word["x0"])), min(high, int(word["x1"]) + 1)):
            covered[x - low] = True
    best, best_end, run = 0, 0, 0
    for offset, is_covered in enumerate(covered):
        run = 0 if is_covered else run + 1
        if run > best:
            best, best_end = run, low + offset
    if best < MIN_GUTTER:
        return None
    gutter = best_end - best / 2
    has_both = any(w["x1"] < gutter for w in words) and any(w["x0"] > gutter for w in words)
    return gutter if has_both else None


def group_columns(words: Sequence[dict[str, Any]], width: float) -> list[list[dict[str, Any]]]:
    """Split a page's words into its columns, left to right."""
    gutter = find_gutter(words, width)
    if gutter is None:
        return [list(words)]
    return [[w for w in words if w["x0"] < gutter], [w for w in words if w["x0"] >= gutter]]


def _clean(text: str) -> str:
    return SPLIT_RWY_RE.sub(r"Rwy\1", text.translate(LIGATURES))


def _join_words(words: Sequence[dict[str, Any]]) -> str:
    """Join a line's words with spaces, except where two abut: pdfplumber splits a word where its font changes."""
    text, previous_x1 = "", None
    for word in words:
        glued = previous_x1 is not None and word["x0"] - previous_x1 < WORD_GAP
        text = f"{text}{word['text']}" if glued or not text else f"{text} {word['text']}"
        previous_x1 = word["x1"]
    return text


def _column_lines(words: Sequence[dict[str, Any]]) -> list[Line]:
    rows: list[list[dict[str, Any]]] = []
    for word in sorted(words, key=lambda w: (w["top"], w["x0"])):
        if rows and abs(word["top"] - rows[-1][0]["top"]) <= LINE_TOLERANCE:
            rows[-1].append(word)
        else:
            rows.append([word])
    lines = []
    for row in rows:
        row.sort(key=lambda w: w["x0"])
        bold = all("Bold" in w.get("fontname", "") for w in row)
        lines.append(Line(_clean(_join_words(row)), row[0]["x0"], bold))
    return lines


def reading_lines(words: Sequence[dict[str, Any]], width: float) -> list[Line]:
    """Return a page's lines in reading order: each column top to bottom, left column first."""
    return [line for column in group_columns(words, width) for line in _column_lines(column)]


def _body_words(page: Any) -> list[dict[str, Any]]:
    words = page.extract_words(extra_attrs=["fontname"])
    return [w for w in words if w["x0"] > MARGIN and w["x1"] < page.width - MARGIN and HEADER_BOTTOM < w["top"] < FOOTER_TOP]


def extract_pdf_lines(path: Path) -> list[Line]:
    """Return every page's body lines in reading order, headers, footers and edge strips dropped."""
    with pdfplumber.open(path) as pdf:
        return [line for page in pdf.pages for line in reading_lines(_body_words(page), page.width)]


# --- segmentation -----------------------------------------------------------------------------


def join_text(parts: Iterable[str]) -> str:
    """Join lines into one string: hyphenated breaks closed, whitespace collapsed, no space before punctuation."""
    text = ""
    for part in (raw.strip() for raw in parts):
        if not part:
            continue
        text = f"{text}{part}" if text.endswith("-") or not text else f"{text} {part}"
    return re.sub(r"\s+([,.;])", r"\1", re.sub(r"\s+", " ", text)).strip()


def parse_heading(first: Line, second: Line) -> tuple[Airport, bool] | None:
    """Parse an airport heading pair ("CITY, ST" and "NAME (ID)", in either order); the flag marks a continued airport.

    Only the name line decides: a city continued from the previous page can head the next airport of that city.
    """
    pairs = ((first.text, second.text), (second.text, first.text))
    for city_text, name_text in pairs:
        city, name = CITY_RE.match(CONT_SUFFIX_RE.sub("", city_text)), NAME_RE.match(CONT_SUFFIX_RE.sub("", name_text))
        if city and name:
            airport = Airport(name["ident"], city["city"], city["state"], name["name"], name["icao"])
            return airport, bool(CONT_SUFFIX_RE.search(name_text))
    return None


def block_title(text: str) -> str | None:
    """Return the section a block title opens ("departure_procedure" or "diverse_vector_area"), or None."""
    return next((key for pattern, key in TITLES if pattern.match(text)), None)


class Segmenter:
    """Walks the reading-order lines and collects each airport's blocks and sections."""

    def __init__(self) -> None:
        self.airports: dict[str, Airport] = {}
        self.current: Airport | None = None
        self.section: str | None = None
        self.block: str | None = None
        self.expect_amdt = False
        self.orphan: str | None = None  # a (CON'T) heading whose airport has no earlier heading
        self.dropped = 0

    def _flush_orphan(self) -> None:
        if self.orphan is not None:
            print(f"warning: (CON'T) heading for {self.orphan} with no earlier heading; dropped {self.dropped} lines", file=sys.stderr)
        self.orphan, self.dropped = None, 0

    def run(self, lines: Sequence[Line]) -> list[Airport]:
        index = 0
        while index < len(lines):
            line = lines[index]
            following = lines[index + 1] if index + 1 < len(lines) else None
            heading = self._heading(line, following)
            if heading is not None:
                self._start(*heading)
                index += 2
                continue
            sibling = self._sibling(line, following)
            if sibling is not None:
                self._start(sibling, False)
                index += 1
                continue
            self._line(line)
            index += 1
        self._flush_orphan()
        return list(self.airports.values())

    @staticmethod
    def _heading(line: Line, following: Line | None) -> tuple[Airport, bool] | None:
        if following is None or not line.bold or line.x0 > HEADING_MAX_X or CONT_LINE_RE.match(line.text):
            return None
        return parse_heading(line, following)

    def _sibling(self, line: Line, following: Line | None) -> Airport | None:
        """A second airport of the same city is headed by its name line alone, straight above a block title."""
        name = NAME_RE.match(line.text)
        if self.current is None or name is None or following is None or line.x0 > HEADING_MAX_X or block_title(following.text) is None:
            return None
        return Airport(name["ident"], self.current.city, self.current.state, name["name"], name["icao"])

    def _start(self, airport: Airport, continued: bool) -> None:
        self._flush_orphan()
        if continued:
            self.current = self.airports.get(airport.ident)
            if self.current is None:
                self.orphan = airport.ident
            return
        self.current = self.airports.setdefault(airport.ident, airport)
        self.section = self.block = None
        self.expect_amdt = False

    def _line(self, line: Line) -> None:
        if self.current is None:
            self.dropped += self.orphan is not None
            return
        if CONT_LINE_RE.match(line.text):
            return
        text = line.text
        title = block_title(text)
        if title is not None:
            self.block = self.section = title
            self.expect_amdt = True
            return
        if self.expect_amdt and AMDT_RE.match(text):
            self.current.amdt.setdefault(self.block or "", text)
            self.expect_amdt = False
            return
        self.expect_amdt = False
        section = SECTION_RE.match(text) or INLINE_VCOA_RE.match(text)
        if section:
            self.section = next(key for word, key in SECTION_KEYS if word in section["head"])
            text = section["rest"] or ""
        if self.section is not None and text:
            self.current.sections.setdefault(self.section, []).append(CONT_CLAUSE_RE.sub("", text))


def _runway_keys(head: str, runway_list: str | None) -> list[str]:
    if runway_list is None:
        return ["ALL"] if head.startswith("All") else []
    keys = []
    for match in RUNWAY_RE.finditer(runway_list):
        sides = [side for side in match["sides"].split("/") if side] or [""]
        keys.extend(f"{match['num']}{side}" for side in sides)
    return keys


def _attach_tail(clauses: list[tuple[list[str], str]], tail: str) -> list[tuple[list[str], str]]:
    """Append the shared tail to each clause ending in an ellipsis; a clause whose "thence..." is followed by an "or ..."
    alternative (the VCOA) gets it at that "thence...". With neither anywhere, every clause gets it at its end."""
    if not tail:
        return clauses
    ends = [text.endswith(ELLIPSIS_END) for _, text in clauses]
    inner = [None if end else THENCE_OR_RE.search(text) for (_, text), end in zip(clauses, ends, strict=True)]
    if not any(ends) and not any(inner):
        ends = [True] * len(clauses)
    attached = []
    for (keys, text), end, match in zip(clauses, ends, inner, strict=True):
        if end:
            attached.append((keys, f"{text} {tail}"))
        elif match is not None:
            attached.append((keys, f"{text[: match.end()]} {tail} {text[match.end() :].lstrip()}"))
        else:
            attached.append((keys, text))
    return attached


def split_departure(text: str, *, keep_minimums: bool = False) -> DepartureSplit:
    """Split DEPARTURE PROCEDURE text into runway clauses (keys "30", "28R", "ALL"), a referral, and leftover text.

    keep_minimums leaves the takeoff-minimum text in each clause (for splitting the TAKEOFF MINIMUMS section itself).
    """
    if not text:
        return DepartureSplit(None, {}, "")
    referrals = REFERRALS_RE.match(text)
    if referrals is None:
        return _split_clauses(text, keep_minimums)
    names = "; ".join(QUALIFIER_RE.sub("", match["name"]) for match in REFERRAL_RE.finditer(referrals.group()))
    rest = text[referrals.end() :].strip()
    split = _split_clauses(rest, keep_minimums) if rest else DepartureSplit(None, {}, "")
    return DepartureSplit(names, split.by_runway, split.general)


def split_takeoff_minimums(text: str) -> tuple[str, str | None]:
    """Take the takeoff-minimum text (ceiling-visibility, "std w/min climb of ...", "Alternatively, with std takeoff mins ...")
    out of a clause: the clause without it, and the pieces joined with "; " (None when there is none)."""
    pieces = [match.group().strip().rstrip(".") for match in TAKEOFF_MINIMUMS_RE.finditer(text)]
    if not pieces:
        return text, None
    rest = re.sub(r"\s+", " ", TAKEOFF_MINIMUMS_RE.sub(" ", text))
    rest = re.sub(r"\s+([.,;])", r"\1", rest)
    rest = re.sub(r"([.,;])(?:\s*[.;])+", r"\1", rest)
    return rest.strip(), "; ".join(pieces)


def _clause(text: str, keep_minimums: bool) -> dict[str, str | None]:
    if keep_minimums:
        return {"text": text, "takeoff_minimums": None}
    rest, minimums = split_takeoff_minimums(text)
    return {"text": rest, "takeoff_minimums": minimums}


def _split_clauses(text: str, keep_minimums: bool) -> DepartureSplit:
    if not CLAUSE_RE.search(text):
        return DepartureSplit(None, {"ALL": [_clause(text, keep_minimums)]}, text)
    last_start = list(CLAUSE_RE.finditer(text))[-1].end()
    tail_match = TAIL_RE.search(text, last_start)  # a shared tail follows the last runway clause
    body, tail = (text[: tail_match.start()], text[tail_match.start() :].strip()) if tail_match else (text, "")
    starts = list(CLAUSE_RE.finditer(body))
    clauses = []
    for start, following in zip(starts, [*starts[1:], None], strict=True):
        end = following.start() if following else len(body)
        clauses.append((_runway_keys(start["head"], start["list"]), body[start.start() : end].strip()))
    general = body[: starts[0].start()].strip()
    by_runway: dict[str, list[dict[str, str | None]]] = {"ALL": [_clause(general, keep_minimums)]} if general else {}
    for keys, clause in _attach_tail(clauses, tail):
        for key in keys:
            by_runway.setdefault(key, []).append(_clause(clause, keep_minimums))
    return DepartureSplit(None, by_runway, general)


def unsplit_text(split: DepartureSplit) -> bool:
    """True when the general text still names a runway or a referral, so the split missed a clause."""
    return bool(UNSPLIT_RE.search(split.general))


def identify(heading_ident: str, heading_icao: str | None, icao_by_ident: dict[str, str]) -> tuple[str, str | None]:
    """Return (FAA ident, ICAO) for a heading ident, which is the FAA ident or, for some military fields, the ICAO one."""
    if heading_ident in icao_by_ident:
        return heading_ident, icao_by_ident[heading_ident] or heading_icao
    apt = next((apt for apt, code in icao_by_ident.items() if code == heading_ident), None)
    if apt is not None:
        return apt, heading_ident
    if len(heading_ident) == ICAO_LENGTH and heading_ident[1:] in icao_by_ident:
        return heading_ident[1:], icao_by_ident[heading_ident[1:]] or heading_ident
    return heading_ident, heading_icao


def airport_record(airport: Airport, icao_by_ident: dict[str, str]) -> dict[str, Any]:
    """Build an airport's output record."""
    sections: dict[str, str | None] = {key: join_text(airport.sections[key]) if key in airport.sections else None for key in SECTIONS}
    split = split_departure(sections["departure_procedure"] or "")
    ident, icao = identify(airport.ident, airport.heading_icao, icao_by_ident)
    return {
        "ident": ident,
        "icao": icao,
        "city": airport.city,
        "state": airport.state,
        "name": airport.name,
        "amdt": airport.amdt.get("departure_procedure") or airport.amdt.get("diverse_vector_area") or airport.amdt.get(""),
        "referral": split.referral,
        "departure_by_runway": split.by_runway,
        "sections": sections,
    }


def segment_lines(lines: Sequence[Line], icao_by_ident: dict[str, str]) -> list[dict[str, Any]]:
    """Segment reading-order lines into airport records, sorted by ident."""
    records = [airport_record(airport, icao_by_ident) for airport in Segmenter().run(lines)]
    return sorted(records, key=lambda record: record["ident"])


def is_unsplit(record: dict[str, Any]) -> bool:
    """True when the airport has DEPARTURE PROCEDURE text that neither names a referral nor splits cleanly by runway."""
    text = record["sections"]["departure_procedure"]
    if not text or record["referral"]:
        return False
    return unsplit_text(split_departure(text))


# --- runway clauses into legs ------------------------------------------------------------------

NOT_IDENT = r"(?!(?:MEA|MCA|MOCA|DER|MSL|NA|ATC|VCOA|DME|INT|KIAS|CW|CCW|RT|LT|NM|AGL|IFR|VFR)\b)(?![VTJQG]-?\d)"
IDENT = rf"(?-i:{NOT_IDENT}[A-Z][A-Z0-9]{{1,4}}\b)"
NAVTYPE = r"(?:VORTAC|VOR/DME|VOR-DME|NDB/DME|VOR|NDB|TACAN|LOM|LOC|DME)"
FIX_WORD = rf"(?:INT\b|intersection\b|fix\b|waypoint\b|{NAVTYPE})"
AIRWAY = r"(?-i:[VTJQG]-?\d+(?:-\d+)*(?:/[VTJQG]-?\d+(?:-\d+)*)*)\b"
SIDE = r"(?:northeast|northwest|southeast|southwest|north|south|east|west|NE|NW|SE|SW|N|S|E|W)\b"
SECTOR_BODY = (
    r"(?:R-?|radials?\s+)?(?P<f>\d{3})\u00b0?\s+CW\s+(?:to\s+)?(?:R-?)?(?P<t>\d{3})\u00b0?\s*,?\s*(?:at\s+or\s+above\s+)?(?P<a>\d{1,2},\d{3}|\d{3,5})"
)
SECTOR = r"(?:[A-Z]{2,5}\s+)?" + re.sub(r"\(\?P<\w+>", "(?:", SECTOR_BODY)
SECTOR_RE = re.compile(SECTOR_BODY, re.I)
RADIAL_SECTOR = r"(?:[A-Z]{2,5}\s+)?R-?\d{3}\s+CW\s+R-?\d{3}"  # "BTG R-355 CW R-055", a sector with no altitude of its own
RADIAL_SECTOR_RE = re.compile(r"R-?(?P<f>\d{3})\s+CW\s+R-?(?P<t>\d{3})", re.I)
COMPASS = r"(?:north|south)?-?(?:east|west)?(?:\s?bound)?"
DIRECTION_WORD = r"(?:(?:north|south)(?:east|west)?|east|west)"
DIRECTION = rf"{DIRECTION_WORD}(?:\s+through\s+{DIRECTION_WORD})?\s?bound(?:\s*\(\d{{3}}\u00b0?\s+CW\s+\d{{3}}\u00b0?\))?"
SECTOR_WORDS = r"\(\d{3}\u00b0?\s+CW\s+\d{3}\u00b0?\)"
ROUTE_WORD = (  # the words a route condition is made of: "WATON LOM on bearings 340\u00b0 CW 150\u00b0 from WATON LOM", "V121 and V21-257"
    rf"(?:{AIRWAY}|R-?\d{{3}}|\d{{3}}\u00b0?|{IDENT}(?:\s+{FIX_WORD})?|{NAVTYPE}|{SECTOR_WORDS}|CW|CCW|(?:counter)?clockwise"
    rf"|and|or|on|via|from|to(?=\s+(?:R-?)?\d)|bearings?|radials?|headings?|courses?|{DIRECTION_WORD}(?:\s?bound)?|bound)"
)
ROUTE = rf"{ROUTE_WORD}(?:\s*,?\s+{ROUTE_WORD})*"
ROUTE_CONDITION = rf"(?:all\s+)?(?:aircraft|departures?)\s+(?:departing\s+)?(?:(?:on|via)\s+)?{ROUTE}"
BRANCH_VERB = r"(?=\s*,?\s+(?:climb(?:ing)?|continue|cross|proceed|intercept|turn)\b)"
BRANCH = (  # a branch of the procedure for some aircraft: "Westbound aircraft", "for aircraft departing V-382 southeast bound,"
    rf"(?:for\s+)?(?:aircraft|departures?)\s+(?:departing\s+)?(?:on\s+)?(?:{AIRWAY}\s+)?{DIRECTION}(?:\s+on\s+{AIRWAY})?"
    rf"|(?:for\s+)?(?:{AIRWAY}\s+)?{DIRECTION}\s+(?:aircraft|departures?)"
    rf"|takeoff\s+{DIRECTION}"
    rf"|{DIRECTION}(?:\s+on\s+{AIRWAY})?(?=\s*-|,?\s+(?:climb(?:ing)?|continue|cross|proceed|intercept|turn)\b)"
    rf"|(?:aircraft|departures?)\s+(?:departing\s+)?via\s+(?:{IDENT}\s+(?:{NAVTYPE}\s+)?)?R-?\d{{3}}\s+CW\s+R-?\d{{3}}"
    rf"|{ROUTE_CONDITION}{BRANCH_VERB}"  # "aircraft departing on V23 intercept ...", "Aircraft departing WATON LOM on bearings ..., climb"
)
DIRECTION_NAMED_RE = (
    re.compile(  # a branch named by one direction: "Westbound (270\u00b0 CW 360\u00b0) aircraft", "aircraft departing V-382 southeast bound"
        rf"(?:for\s+)?(?:(?:aircraft|departures?)\s+departing\s+(?:on\s+)?(?:{AIRWAY}\s+)?)?(?P<dir>{DIRECTION_WORD}\s?bound)(?:\s*{SECTOR_WORDS})?"
        rf"(?:\s+(?:aircraft|departures?))?",
        re.I,
    )
)
ESTABLISHED_RE = re.compile(
    rf"established\s+on\s+(?:the\s+)?(?:{IDENT}\s+)?(?:{NAVTYPE}\s+)?R-?(?P<r>\d{{3}})(?:\s+(?P<dir>{DIRECTION_WORD}\s?bound))?", re.I
)
ESTABLISHED_DIRECT_RE = re.compile(r"\bestablished\s+direct\s+(?P<nav>(?-i:[A-Z]{2,4}))\b", re.I)
INTO_NAVAID_GAP_RE = re.compile(  # what turns or leaves a radial before "direct NAV" / "NAV holding": the radial is then flown outbound
    r"\b(?:turn(?:s|ing)?|heading|direct|proceed(?:ing)?|courses?|before|thence|via|on|intercept|join|all|others?|or|aircraft|departures?)\b|\bR-?\s?\d|\bradial",
    re.I,
)
COMPASS_BEARINGS = {"n": 0, "ne": 45, "e": 90, "se": 135, "s": 180, "sw": 225, "w": 270, "nw": 315}
SHARED_TAIL_RE = re.compile(r"\u2026[\s.,]*(?P<second>\u2026)|(?P<all>\ball\s+aircraft\b)", re.I)  # in a normalised body ("thence.... ...")
DANGLING_THENCE_RE = re.compile(r"\bthence\s*(?:\u2026\s*)*[,.;]?\s*$", re.I)
SYMBOLIC_ALTITUDE = r"(?:MEA|MCA|MOCA)(?:\s*(?:/|or)\s*(?:MEA|MCA|MOCA))*"
ALTITUDE_PREFIX = r"(?:(?:the|airway|appropriate)\s+)*"
FILLER_RE = re.compile(r"\s*(?:[,.;:()\u2026]|then\b|thence\b|and\b|climb(?:ing)?\b|continue\b|all\s+(?:other\s+)?aircraft\b|all\s+others\b)", re.I)
SEGMENT_END = frozenset({".", ";", "\u2026", "then", "thence"})
WORD_RE = re.compile(r"\s*(?:[^\s,.;:()\u2026]+|\S)")
HEAD_RE = re.compile(rf"^\s*(?:All (?:Rwys|[Rr]unways)|R(?:wy|WY|unway)s?\s+{RUNWAY}(?:\s*(?:,|and|&)\s*{RUNWAY})*)\s*[,:]?\s*")
NAMED_NAVAID_RE = re.compile(r"\b[A-Z][A-Za-z]*(?:\s+[A-Z][A-Za-z]*)*\s+\(([A-Z]{2,5})\)(?=\s+(?:VOR|NDB|TACAN|LOM))")
PATTERN_NUMBER_RE = re.compile(r"\d+(?:\.\d+)?")
PATTERN_IDENT_RE = re.compile(r"\b[A-Z][A-Z0-9]{1,4}\b")
UNICODE_PUNCTUATION = str.maketrans({"\u00ba": "\u00b0", "\u2019": "'", "\u2018": "'", "\u2013": "-", "\u2014": "-"})
FULL_CIRCLE = 360
HALF_CIRCLE = 180
TOP_PATTERNS = 20
REMAINDER_JOIN = " | "
LEG_KEYS = ("type", "turn", "heading", "course", "fix", "navaid", "radial", "dme", "altitude", "hold", "speed_max_kias", "source")


def _deg(name: str) -> str:
    return rf"(?P<{name}>\d{{1,3}})(?:\.\d+)?\s*\u00b0?"


def _radial(name: str) -> str:
    return rf"(?:R-?\s?|radials?\s+)(?P<{name}>\d{{3}})(?:\.\d+)?\s*\u00b0?"


def _alt(name: str) -> str:
    number = r"(?:\d{1,2},\d{3}|\d{3,5})(?:\s*(?:'|ft\b|feet\b))?(?:\s*MSL\b)?(?:\s+or\s+(?:above|higher)\b)?"
    return rf"{ALTITUDE_PREFIX}(?P<{name}>{number}(?:\s+or\s+(?:{SYMBOLIC_ALTITUDE}))?|{SYMBOLIC_ALTITUDE})"


def _fix(name: str) -> str:
    return rf"(?P<{name}>{IDENT})(?:\s+{FIX_WORD})?(?:\s*/\s*(?:(?P<{name}_nav>{IDENT})\s+)?(?P<{name}_dme>\d+(?:\.\d+)?)\s*DME\b(?:\s+fix\b)?)?"


VCOA_HEAD_RE = re.compile(
    r"(?<!\w)(?:or\s*(?:\u2026\s*)*)?(?:for\s+)?climb\s+in\s+visual\s+conditions?\s*[,:.;]?\s*(?:to\s+)?cross\s+(?P<apt>.+?)\s+"
    rf"(?:airport\s+)?(?:direct\s+(?P<vfix>{IDENT}(?:\s+{NAVTYPE})?)\s+)?(?:heading\s+{_deg('vh')}\s+)?(?:(?P<vd>{COMPASS})\s+)?"
    rf"at\s+or\s+above\s+{_alt('va')}",
    re.I,
)
VCOA_ATC_APPROVAL = (
    r"(?:VCOA\s+(?:all\s+runways|rwys?\s+[\dLRC/, ]+)\s*:?\s*)?obtain\s+ATC\s+approval\s+"
    r"(?:for\s+(?:VCOA|VOCA|climb\s+in\s+visual\s+conditions)\s+)?when\s+requesting\s+IFR\s+clearance"
)
VCOA_ATC_APPROVAL_RE = re.compile(VCOA_ATC_APPROVAL, re.I)
VISIBILITY_FRACTIONS = {"\u00bc": 0.25, "\u00bd": 0.5, "\u00be": 0.75, "\u215b": 0.125, "\u215c": 0.375, "\u215d": 0.625, "\u215e": 0.875}
_FRACTION = f"[{''.join(VISIBILITY_FRACTIONS)}]"
VCOA_MINIMUMS_RE = re.compile(  # "2200-3 for climb in visual conditions", "2600- 2\u00bd for VCOA", "1100-2\u00bd, for climb", "7300 and 3 for VCOA"
    # VBG puts the minimums after the words: "for climb in visual conditions 1700-2\u00bd"; then they end at a full stop, comma,
    # semicolon, bracket or the end, or before "for", "or", "remain" or "and" ("1700-2500 MSL" and "3000 12 NM" are not minimums).
    r"(?<![\w-])(?P<lead>for\s+climb\s+in\s+visual\s+conditions\s+)?"
    rf"(?P<ceiling>\d{{3,5}})(?:\s+and\s+|\s*-\s*|\s+)"
    rf"(?:(?P<whole>\d{{1,2}})(?:(?:\s+|-)(?P<num>\d)/(?P<den>\d{{1,2}})|(?:\s*(?P<glyph>{_FRACTION})))?|(?P<lone>{_FRACTION}))"
    r"(?(lead)(?=\s*(?:[.,;)]|$)|\s+(?:for|or|remain|and)\b)"
    r"|\*?\s*,?\s*(?:(?:for\s+(?:a\s+)?)?climb\s+in\s+visual\s+conditions?|(?:for\s+|or\s+)?VCOA))",
    re.I,
)


@dataclass
class ClauseState:
    """What the parser has built so far from one runway clause."""

    legs: list[dict[str, Any]] = field(default_factory=list)
    notes: list[dict[str, Any]] = field(default_factory=list)
    turn: str | None = None
    target: dict[str, Any] | None = None  # the leg or heading range a following altitude belongs to
    segment_start: int = 0
    segment_target: bool = False
    segment_altitude: int | str | None = None
    on_course_at: int | None = None
    heading_range: dict[str, Any] | None = None
    vcoa: dict[str, Any] | None = None
    referral: str | None = None
    navaid: str | None = None  # the last navaid named, for "then via R-063 to TFD VORTAC"
    branch_start: int = 0  # the first leg of the current branch; no leg before it takes this branch's words
    branch_direction: str | None = None  # a branch named by one direction word: its fix-less radial legs fly that way
    shared_turn: str | None = None  # a turn pending at the first group, not its on-course turn: every group's first leg takes it
    tail_notes: int = 0  # the notes before the last shared-tail marker; a group opened before it is closed
    sentences: int = 0  # the sentence ends ("." or ";") read so far
    on_course_sentence: int = 0  # the sentence the last on-course words were in
    after_crossing: bool = False  # a VCOA's legs: a climb (the visual climb) comes before the first leg
    airport: str | None = None  # the departure airport's FAA ident: rule C never judges the airport's own navaid
    turn_span: tuple[int, int] | None = None  # where the last turn's words are, for a turn a branch drops unread
    dropped: list[tuple[int, int]] = field(default_factory=list)  # words read but not coded: they are reported as unparsed
    guards: list[str] = field(default_factory=list)  # why the words read still cannot be flown as coded (see clause_guards)
    engine_branches: bool = False  # a turbojet / non-turbojet branch opened

    def note(self, key: str, value: Any) -> None:
        if {key: value} not in self.notes:
            self.notes.append({key: value})


Handler = Callable[[ClauseState, re.Match[str]], bool]  # a rule handler: False leaves the words unconsumed


def altitude_value(text: str) -> int | str:
    """Feet MSL as an int, or the symbolic MEA, MCA, MOCA; "MEA/MCA" or "4000/MEA" (the highest of them) are kept as strings."""
    words = set(re.findall(r"MEA|MCA|MOCA", text.upper()))
    symbols = "/".join(word for word in ("MEA", "MCA", "MOCA") if word in words)
    if text[0].isdigit():
        feet = int(re.sub(r"\D", "", text.split(maxsplit=1)[0].rstrip("'")))
        return f"{feet}/{symbols}" if symbols else feet  # "4000 or MEA": the higher of the two
    return symbols


def _number(text: str | None) -> int | float | None:
    if text is None:
        return None
    value = float(text)
    return int(value) if value.is_integer() else value


def _turn(word: str | None) -> str | None:
    return None if word is None else word[0].upper()


def _side(word: str) -> str:
    compass = {"north": "N", "south": "S", "east": "E", "west": "W"}
    lower = word.lower()
    return "".join(compass[part] for part in re.findall("north|south|east|west", lower)) or word.upper()


def new_leg(kind: str, source: str, **fields: Any) -> dict[str, Any]:
    """A leg with every schema key, None where the text gives nothing."""
    leg: dict[str, Any] = dict.fromkeys(LEG_KEYS)
    leg.update(type=kind, source=source.strip(), **fields)
    return leg


def _add_leg(state: ClauseState, leg: dict[str, Any]) -> dict[str, Any]:
    leg["turn"] = state.turn
    state.turn = None
    state.legs.append(leg)
    state.target = leg
    state.segment_target = True
    return leg


def _touch(leg: dict[str, Any], match: re.Match[str]) -> None:
    leg["source"] = f"{leg['source']} {match.group().strip()}".strip()


def _set_altitude(target: dict[str, Any], value: int | str, key: str = "at_or_above") -> bool:
    altitude = target.get("altitude") or {"at_or_above": None, "at_or_below": None}
    if altitude[key] is not None:
        return altitude[key] == value  # a constraint repeated by a later sentence is the same constraint
    altitude[key] = value
    target["altitude"] = altitude
    return True


def _fix_record(match: re.Match[str], name: str, leg: dict[str, Any] | None = None) -> dict[str, Any]:
    """A fix, with its DME navaid and distance for "NIKOL INT/BIH 38.46 DME"; the radial is the leg's only on the leg's own navaid."""
    dme = _number(match[f"{name}_dme"])
    if dme is None:
        return {"ident": match[name], "navaid": None, "radial": None, "dme": None}
    course = leg or {}
    navaid = match[f"{name}_nav"] or course.get("navaid")
    radial = course.get("radial") if navaid == course.get("navaid") else None
    return {"ident": match[name], "navaid": navaid, "radial": radial, "dme": dme}


def _open_course(state: ClauseState, closed: bool = False) -> dict[str, Any] | None:
    """The last leg when it is a course leg still waiting for its fix: in this branch, and not ended by its altitude in a
    segment already closed ("R-297 to 7200, then right turn to intercept R-297 to BKE" is two legs)."""
    leg = state.legs[-1] if len(state.legs) > state.branch_start else None
    if leg is None or not leg.get("_course") or leg["fix"] is not None or leg.get("_to_radial"):
        return None
    return None if leg["altitude"] and len(state.legs) - 1 < state.segment_start and not (closed or leg.get("_reopened")) else leg


def _end_course(leg: dict[str, Any], match: re.Match[str], name: str) -> None:
    """Terminate a course leg at a fix: at its own navaid the radial is flown inbound."""
    if match[name] == leg["navaid"] and leg["radial"] is not None:
        leg["course"] = (leg["radial"] + HALF_CIRCLE) % FULL_CIRCLE
        leg["fix"] = {"ident": match[name], "navaid": None, "radial": None, "dme": None}
    else:
        leg["fix"] = _fix_record(match, name, leg)
        if leg["fix"]["navaid"] == leg["navaid"]:  # "GVO R-307 to ORCUT INT/MQO 30 DME": MQO's distance is not the leg's
            leg["dme"] = leg["fix"]["dme"]
    _touch(leg, match)


def _leg_at(state: ClauseState, ident: str, within_branch: bool = True) -> dict[str, Any] | None:
    """The last leg ending at ident, in the current branch unless asked for any."""
    for leg in reversed(state.legs[state.branch_start :] if within_branch else state.legs):
        if (leg["fix"] or {}).get("ident") == ident:
            return leg
    return None


def _apply_altitude(state: ClauseState, value: int | str, key: str = "at_or_above") -> bool:
    """An altitude after a leg (or range) in this segment belongs to it; before any, to the whole segment."""
    if state.segment_target and state.target is not None:
        return _set_altitude(state.target, value, key)
    if state.segment_altitude is not None:
        return False
    state.segment_altitude = value
    return True


def _segment_altitude_leg(open_legs: list[dict[str, Any]]) -> dict[str, Any]:
    """ "to 5000 on heading 200 direct ILA": the heading leg climbs to the altitude before the direct leg; else the last leg."""
    first = open_legs[0]
    if first.get("_heading") and any(leg["type"] == "DF" for leg in open_legs[1:]):
        return first
    return open_legs[-1]


def _place_segment_altitude(state: ClauseState, value: int | str) -> None:
    open_legs = [leg for leg in state.legs[state.segment_start :] if not leg["altitude"]]
    if open_legs:
        _set_altitude(_segment_altitude_leg(open_legs), value)
    elif len(state.legs) > state.branch_start:
        if not _set_altitude(state.legs[-1], value):
            state.note("climb_to", value)
    elif state.legs or state.branch_start:  # a branch with no leg yet: the climb is the branch's, never the previous branch's leg
        branch = next((note["branch"] for note in reversed(state.notes) if "branch" in note), None)
        if branch is not None and branch["leg"] == len(state.legs) and "climb_to" not in branch:
            branch["climb_to"] = value
        else:
            state.note("climb_to", value)
    else:
        _add_leg(state, new_leg("VA", f"climb to {value}", heading=None, _heading=True))
        state.note("runway_heading", True)
        _set_altitude(state.legs[-1], value)


def _mark_on_course(state: ClauseState) -> None:
    """On course after the legs read so far, in the sentence being read."""
    state.on_course_at = len(state.legs)
    state.on_course_sentence = state.sentences


def close_segment(state: ClauseState) -> None:
    """End a "then"/sentence segment: a "climb to ALT" with no leg of its own is a runway-heading VA."""
    if state.segment_altitude is not None:
        _place_segment_altitude(state, state.segment_altitude)
    state.segment_altitude = None
    state.segment_start = len(state.legs)
    state.segment_target = False


# --- rule handlers: each takes the state and its match, and returns False to leave the words unconsumed ---


def _h_referral(state: ClauseState, match: re.Match[str]) -> bool:
    state.referral = QUALIFIER_RE.sub("", match["name"]).strip()
    return True


def _h_not_authorised(state: ClauseState, match: re.Match[str]) -> bool:
    state.note("not_authorised", True)
    if match["why"] or match["why2"]:
        state.note("reason", (match["why"] or match["why2"]).strip())
    return True


def _h_diverse(state: ClauseState, match: re.Match[str]) -> bool:
    state.note("diverse_departure", "NA" if match["na"] else "authorized")
    return True


def _h_diverse_range(state: ClauseState, match: re.Match[str]) -> bool:
    state.note("diverse_departure", "authorized")
    return _h_range(state, match)


def _h_mca(state: ClauseState, match: re.Match[str]) -> bool:
    return state.target is not None and _set_altitude(state.target, int(match["mca"]))


def _h_course_sector(state: ClauseState, match: re.Match[str]) -> bool:
    _open_group(state)
    sector = {"text": match["dirs"], "from": int(match["f"]), "to": int(match["t"]), "clockwise": True, "leg": state.segment_start}
    state.note("applies_to_courses", sector)
    return True


GROUP_NOTES = ("branch", "applies_to_courses", "legs_for_other_courses", "on_course_when")


def _groups(state: ClauseState, start: int = 0) -> list[dict[str, Any]]:
    """The notes from start that open a group of legs (a branch, a course condition, all other courses), in text order."""
    return [note[key] for note in state.notes[start:] for key in GROUP_NOTES if key in note and isinstance(note[key], dict)]


def _share_turn(state: ClauseState) -> None:
    """At the first group, a turn still pending (before the groups, or after the shared legs) is every group's first turn, unless
    it is the on-course turn of words in the group's own sentence ("climb heading 270\u00b0 to 2000 before turning right for courses
    between ..."); after a "." or ";" it is shared ("... before turning right. All other courses climb direct ABC")."""
    if not _groups(state):
        trailing = state.on_course_at == len(state.legs) and state.on_course_sentence == state.sentences
        state.shared_turn = None if trailing else state.turn


def _open_group(state: ClauseState) -> None:
    """A sector or on-course group: after another group it closes that group as a branch does; as the first group the pending
    turn stays its own first leg's, and is shared with the groups after it."""
    if _groups(state):
        _open_branch(state)
    else:
        _share_turn(state)


def _open_branch(state: ClauseState) -> None:
    """Close the group before (its on-course and turn go on its note) and start a new branch at the next leg."""
    close_segment(state)
    groups = _groups(state)
    previous = groups[-1] if groups else None
    on_course_group = any(previous is note.get("on_course_when") for note in state.notes)  # on course by its own words
    if previous is not None and (on_course_group or state.on_course_at == len(state.legs)) and previous["leg"] <= len(state.legs):
        if not on_course_group:
            previous["on_course"] = True
        if state.turn:
            previous["turn_on_course"] = state.turn
    _share_turn(state)
    state.turn = state.shared_turn
    state.branch_start = len(state.legs)
    state.branch_direction = None


def _h_other_courses(state: ClauseState, _match: re.Match[str]) -> bool:
    _open_branch(state)
    state.note("legs_for_other_courses", {"leg": len(state.legs)})
    return True


def _h_all_others(state: ClauseState, match: re.Match[str]) -> bool:
    """ "All others" after a branch or an on-course condition opens the remaining aircraft's branch; else it is filler."""
    if any("branch" in note or "on_course_when" in note for note in state.notes):
        _open_branch(state)
        state.notes.append({"branch": {"when": match.group().strip(" ,"), "leg": len(state.legs)}})
    return True


def _h_vcoa_notify(state: ClauseState, _match: re.Match[str]) -> bool:
    state.note("vcoa_notify_atc", True)
    return True


def _h_route_altitude(state: ClauseState, match: re.Match[str]) -> bool:
    entry = {"fix": match["rx"], "route": match["route"].strip(), "at_or_above": altitude_value(match["ra"])}
    state.notes.append({"route_altitude": entry})
    return True


def _h_note(key: str, group: str | None = None) -> Handler:
    """A handler that records the match (or one of its groups) as a note."""

    def handler(state: ClauseState, match: re.Match[str]) -> bool:
        state.note(key, (match[group] or "").strip(" ,") or True if group else match.group().strip(" ,"))
        return True

    return handler


def _h_route_on_course(state: ClauseState, match: re.Match[str]) -> bool:
    _open_group(state)
    state.notes.append({"on_course_when": {"when": (match["what"] or match["bound"]).strip(" ,"), "leg": len(state.legs)}})
    return True


def _h_branch(state: ClauseState, match: re.Match[str]) -> bool:
    """The legs from here on fly only for the aircraft the branch names, until the next branch."""
    _open_branch(state)
    when = re.sub(r"\s+", " ", match["when"]).strip(" ,-")
    named = DIRECTION_NAMED_RE.fullmatch(when)
    if named:  # "eastbound climb ... to intercept MUE R-246": its fix-less radial legs fly eastbound, 066
        state.branch_direction = named["dir"]
    state.notes.append({"branch": {"when": when, "leg": len(state.legs)}})
    return True


def _h_assigned_heading(state: ClauseState, match: re.Match[str]) -> bool:
    turn = _turn(match["at"] or match["bt"] or None) or state.turn
    within = _number(match["nm"] or None)
    state.note("assigned_heading", {"turn": turn, "within_dme": within, "navaid": match["nav"] if within is not None else None})
    return True


GRADIENT_OTHER_RE = re.compile(r"all\s+other\s+(?:courses|headings)", re.I)
GRADIENT_NOISE_RE = re.compile(r"noise\s+abatement", re.I)
GRADIENT_HEADINGS_RE = re.compile(
    r"(?:an?\s+)?headings?\s+(?:between\s+|from\s+)?(?P<f>\d{1,3})[\u00b0\u00ba]?\s*(?:CW\s+(?:to\s+)?|through\s+)(?P<t>\d{1,3})[\u00b0\u00ba]?",
    re.I,
)
GRADIENT_GLUED_RE = re.compile(  # D76 24: "a heading between 315° CW to 063°, and min climb of 240' per NM to 2300 for a heading ..."
    r"(?P<first>.+?),?\s+and\s+(?:min(?:imum)?\.?\s+)?climb(?:\s+gradient)?\s+of\s+(?P<g>\d+)\s*'?\s*(?:per\s+NM|/\s*NM)\s+to\s+(?P<ga>\d{3,5})"
    r"\s+for\s+(?P<second>.+)",
    re.I,
)


def gradient_applies(text: str | None) -> dict[str, Any] | None:
    """The departures a climb gradient's "for" text applies to, every heading range read clockwise; None for a text no form reads.

    No text is every departure ("all"), "all other courses/headings" the headings outside the clause's own ranges ("other"),
    "noise abatement" a gradient that is never a limit, and "headings A through B", "headings from A CW B" or "a heading between
    A CW to B" the range given ("headings")."""
    if text is None:
        return {"kind": "all"}
    if GRADIENT_OTHER_RE.fullmatch(text):
        return {"kind": "other"}
    if GRADIENT_NOISE_RE.fullmatch(text):
        return {"kind": "noise_abatement"}
    headings = GRADIENT_HEADINGS_RE.fullmatch(text)
    if headings:
        return {"kind": "headings", "headings": [{"from": int(headings["f"]), "to": int(headings["t"])}]}
    return None


def _h_gradient(state: ClauseState, match: re.Match[str]) -> bool:
    """One climb_gradient note per gradient, its "for" text kept and read into "applies"; a glued second gradient is its own
    note. A "for" text no form reads is reported unparsed, so the clause stays partial."""
    text = (match["for"] or "").strip() or None
    glued = GRADIENT_GLUED_RE.fullmatch(text or "")
    parts = [(int(match["g"]), altitude_value(match["ga"]), glued["first"].strip() if glued else text)]
    if glued:
        parts.append((int(glued["g"]), altitude_value(glued["ga"]), glued["second"].strip()))
    for ft_per_nm, to, for_text in parts:
        entry: dict[str, Any] = {"ft_per_nm": ft_per_nm, "to": to, "for": for_text}
        applies = gradient_applies(for_text)
        if applies is None:
            if match.span("for") not in state.dropped:
                state.dropped.append(match.span("for"))
        else:
            entry["applies"] = applies
        state.notes.append({"climb_gradient": entry})
    return True


def _established_leg(state: ClauseState, established: re.Match[str]) -> tuple[bool, dict[str, Any] | None]:
    """ "until established on R-158": (found, the leg the limit holds on). The leg before the R-158 leg, or the R-158 leg
    itself when a VA before it makes it the intercept; none when the R-158 leg is the first (the limit holds on the climb
    before it: the visual climb of a VCOA). A direction word after the radial sets a fix-less leg's course."""
    for index, leg in enumerate(state.legs):
        if leg["radial"] != int(established["r"]):
            continue
        if leg["fix"] is None and established["dir"]:
            leg["course"] = direction_course(leg["radial"], established["dir"])
        if index == 0:
            return True, None if state.after_crossing else leg
        previous = state.legs[index - 1]
        return True, leg if previous.get("_heading") and previous["altitude"] else previous
    return False, None


def _established_direct_leg(state: ClauseState, nav: str) -> dict[str, Any] | None:
    """ "until established direct RIW VOR": the fix-less leg on that navaid's radial, turned inbound.

    The leg's course becomes the radial reversed and the speed limit holds on it. A leg to the navaid itself, or
    no match in the current branch, leaves the leg alone."""
    for leg in reversed(state.legs[state.branch_start :]):
        fix = leg["fix"]
        if fix is not None and fix["ident"] == nav:
            return None
        if fix is None and leg["navaid"] == nav and leg["radial"] is not None:
            leg["course"] = (leg["radial"] + HALF_CIRCLE) % FULL_CIRCLE
            leg.pop("_branch_direction", None)
            return leg
    return None


def _speed_leg(state: ClauseState, until: str | None) -> dict[str, Any] | None:
    """The leg (or heading range) a speed limit holds on."""
    if re.search(r"\bturn\b", until or "", re.I) and state.heading_range is not None and state.heading_range["leg"] == len(state.legs):
        return state.heading_range  # "maintain 210 KIAS until completion of turn": the turn is the heading range
    direct = ESTABLISHED_DIRECT_RE.search(until or "")
    if direct is not None:
        leg = _established_direct_leg(state, direct["nav"])
        if leg is not None:
            return leg
    established = ESTABLISHED_RE.search(until or "")
    if established is not None:
        found, leg = _established_leg(state, established)
        if found:
            return leg
    return state.legs[-1] if state.legs else None


def _h_speed(state: ClauseState, match: re.Match[str]) -> bool:
    knots = int(match["kt"])
    leg = _speed_leg(state, match["until"])
    if leg is not None and leg.get("speed_max_kias") is None:
        leg["speed_max_kias"] = knots
    state.notes.append({"speed_max_kias": knots, "until": (match["until"] or "").strip() or None})
    return True


def _hold_fix(state: ClauseState, match: re.Match[str], ident: str, name: str | None) -> dict[str, Any]:
    """The hold's fix: the earlier leg's fix when one ends there, with the hold text's own DME ("SATUE/12.00 DME")."""
    known = _leg_at(state, ident, within_branch=False)
    fix = dict(known["fix"]) if known else {"ident": ident, "navaid": None, "radial": None, "dme": None}
    dme = _number(match[f"{name}_dme"]) if name and match[name] else None
    if dme is not None:
        navaid = match[f"{name}_nav"] or fix["navaid"] or (known or {}).get("navaid")
        same = known is not None and navaid == known["navaid"]
        fix.update(navaid=navaid, dme=dme, radial=fix["radial"] if fix["radial"] is not None else (known["radial"] if same else None))
    return fix


def _hold_leg(state: ClauseState, match: re.Match[str], ident: str | None, name: str | None = None) -> bool:
    """Open (or reuse) the HA leg at the named fix, or at the last leg's fix when the text names none."""
    last = state.legs[-1] if state.legs else None
    if ident is None and last is not None:
        ident = (last["fix"] or {}).get("ident") or last["navaid"]
    ident = ident or state.navaid  # "cross BKE VOR/DME at or above 6900, then climb-in-hold": the navaid crossed
    if ident is None:
        return False
    in_branch = len(state.legs) - 1 >= state.branch_start
    if last is not None and in_branch and last["type"] == "HA" and (last["fix"] or {}).get("ident") == ident:
        state.target = last
        state.segment_target = True
        _touch(last, match)
        return True
    _add_leg(state, new_leg("HA", match.group(), fix=_hold_fix(state, match, ident, name)))
    return True


def _h_hold(state: ClauseState, match: re.Match[str]) -> bool:
    return _hold_leg(state, match, match["h"], "h")


def _h_climb_in_hold_to(state: ClauseState, match: re.Match[str]) -> bool:
    if not _hold_leg(state, match, match["hf"], "hf"):
        return False
    return _set_altitude(state.legs[-1], altitude_value(match["ha"]))


def _h_if_unable_to_cross(state: ClauseState, match: re.Match[str]) -> bool:
    """ "If unable to cross IGM at 9000 continue climb in IGM holding pattern": the crossing and the hold after it code the
    climb in hold to the crossing altitude (complete_holds), so the words add nothing."""
    del state, match
    return True


def _h_hold_detail(state: ClauseState, match: re.Match[str]) -> bool:
    last = state.legs[-1] if len(state.legs) > state.branch_start else None
    if (last is None or last["type"] != "HA") and not _hold_leg(state, match, None):
        return False
    leg = state.legs[-1]
    leg["hold"] = {"inbound_course": int(match["inb"]), "turn": _turn(match["ht"]), "side": _side(match["side"]) if match["side"] else None}
    _touch(leg, match)
    return True


def _h_range(state: ClauseState, match: re.Match[str]) -> bool:
    ccw = any(word and re.sub(r"[\s-]", "", word.lower()) in {"ccw", "counterclockwise"} for word in (match["d1"], match["d2"]))
    heading_range = {"from": int(match["f"]), "to": int(match["t"]), "clockwise": not ccw, "turn": state.turn, "altitude": None}
    heading_range["leg"] = len(state.legs)
    state.turn = None
    if state.segment_altitude is not None and len(state.legs) == state.segment_start:  # "climb to 2500 on a heading between ..."
        heading_range["altitude"] = {"at_or_above": state.segment_altitude, "at_or_below": None}
        state.segment_altitude = None
    if state.heading_range is None:
        state.heading_range = heading_range
    else:
        state.notes.append({"heading_range": heading_range})
    state.target = heading_range
    state.segment_target = True
    return True


def _h_airway_intercept(state: ClauseState, match: re.Match[str]) -> bool:
    if state.legs and state.legs[-1].get("_heading"):
        state.legs[-1]["_intercept"] = True
    state.note("intercept_airway", match["awy"])
    _add_leg(state, new_leg("CF", match.group(), _course=True))
    return True


def direction_course(radial: int, word: str | None) -> int:
    """The course along a radial a direction word gives: "R-088 westbound" is 268, "R-231 northeast bound" is 051; the
    radial itself when the word agrees with it (within 90 degrees) or there is none."""
    letters = "".join(part[0] for part in re.findall(r"north|south|east|west", (word or "").lower()))
    bearing = COMPASS_BEARINGS.get(letters)
    if bearing is None:
        return radial
    difference = abs((radial - bearing + HALF_CIRCLE) % FULL_CIRCLE - HALF_CIRCLE)
    return (radial + HALF_CIRCLE) % FULL_CIRCLE if difference > FULL_CIRCLE // 4 else radial


def runs_into_navaid(match: re.Match[str], navaid: str) -> bool:
    """True when the text after a radial runs straight into "direct NAV" or "NAV ... holding" of the radial's own navaid.

    "and FAI VORTAC R-090 to 5000 direct FAI", "to intercept HZN R-220 to 8000. Continue climb in HZN VORTAC holding pattern":
    a fix-less leg on that radial is flown inbound. A turn, heading, other radial or other direct between ("then climbing left
    turn direct BLH VORTAC") leaves it outbound.

    Args:
        match: The radial's match; the text after it is read from the clause body it was matched in.
        navaid: The radial's navaid ident.

    Returns:
        Whether the radial leads straight into the direct or the hold at its navaid.
    """
    after = match.string[match.end() :]
    nav = re.escape(navaid)
    into = re.search(rf"\b(?i:direct)\s+{nav}\b|\b{nav}\b[^.;]*?\b(?i:holding)\b", after)
    return into is not None and INTO_NAVAID_GAP_RE.search(after[: into.start()]) is None


def _fixless_course(leg: dict[str, Any]) -> int:
    """The course of a radial leg ending at no fix: inbound when it runs into its navaid, else the branch's direction."""
    if leg.get("_into_navaid"):
        return (leg["radial"] + HALF_CIRCLE) % FULL_CIRCLE
    if leg.get("_branch_direction"):
        return direction_course(leg["radial"], leg["_branch_direction"])
    return leg["course"]


def _h_course(state: ClauseState, match: re.Match[str]) -> bool:
    navaid = match["nav"] or state.navaid
    if navaid is None:
        return False
    state.navaid = navaid
    if match["icpt"] and state.legs and state.legs[-1].get("_heading"):
        state.legs[-1]["_intercept"] = True
    radial = int(match["r"])
    open_course = _open_course(state, closed=not match["icpt"])  # "... to 7000. All aircraft proceed on R-221 to GLL": the same leg
    if open_course is not None and (open_course["navaid"], open_course["radial"]) == (navaid, radial):
        _touch(open_course, match)  # "intercept TFD R-063, then via R-063 to TFD": one leg named twice
        open_course["_reopened"] = True
        state.target, state.segment_target = open_course, True
        return True
    word = match["cdir"] if re.search("north|south|east|west", match["cdir"] or "", re.I) else None
    inbound = (match["io"] or "").lower() == "inbound"
    course = (radial + HALF_CIRCLE) % FULL_CIRCLE if inbound else direction_course(radial, word)
    leg = _add_leg(state, new_leg("CF", match.group(), course=course, navaid=navaid, radial=radial, _course=True, _span=match.span()))
    if not (inbound or word):  # the branch's direction, resolved in finish_legs when the leg ends at no fix
        leg["_branch_direction"] = state.branch_direction
        leg["_into_navaid"] = (navaid != state.airport) and runs_into_navaid(match, navaid)
    if match["awy"]:
        state.note("airway", match["awy"])
    return True


def _h_two_radials(state: ClauseState, match: re.Match[str]) -> bool:
    """ "JLI VORTAC R-263/OCN VORTAC R-083 to ROBNN": the fix is the crossing of two radials; fly the first radial."""
    navaid = match["nav"]
    state.navaid = navaid
    if match["icpt"] and state.legs and state.legs[-1].get("_heading"):
        state.legs[-1]["_intercept"] = True
    radial = int(match["r"])
    word = match["cdir"] if re.search("north|south|east|west", match["cdir"] or "", re.I) else None
    inbound = (match["io"] or "").lower() == "inbound"
    course = (radial + HALF_CIRCLE) % FULL_CIRCLE if inbound else direction_course(radial, word)
    leg = _add_leg(
        state,
        new_leg("CF", match.group(), course=course, navaid=navaid, radial=radial, _course=True, fix=_fix_record(match, "rf")),
    )
    if not (inbound or word):  # the branch's direction, resolved in finish_legs when the leg ends at no fix
        leg["_branch_direction"] = state.branch_direction
    return True


def _h_radial_crossing(state: ClauseState, match: re.Match[str]) -> bool:
    """ "via HDF R-153 to HDF R-153/PDZ R-130": the crossing of the second radial is the fix that ends the open leg on the first,
    which becomes a course to that radial (CR, its navaid and radial the second's); False when no open leg is on the first."""
    course = _open_course(state)
    if course is None or (course["navaid"], course["radial"]) != (match["nav"], int(match["r"])):
        return False
    course.update(navaid=match["nav2"], radial=int(match["r2"]), _to_radial=True)
    course.pop("_branch_direction", None)
    course.pop("_into_navaid", None)
    _touch(course, match)
    return True


def _h_bearing(state: ClauseState, match: re.Match[str]) -> bool:
    course = int(match["b1"] or match["b2"])
    state.navaid = match["bn"]
    leg = _add_leg(state, new_leg("CF", match.group(), course=course, navaid=match["bn"], _course=True))
    if match["bto"].lower() == "to":  # a bearing to the station ends there
        leg["fix"] = {"ident": match["bn"], "navaid": None, "radial": None, "dme": None}
    return True


def _h_course_degrees(state: ClauseState, match: re.Match[str]) -> bool:
    _add_leg(state, new_leg("CF", match.group(), course=int(match["c"] or match["c2"]), _course=True))
    return True


def _h_direct(state: ClauseState, match: re.Match[str]) -> bool:
    course = _open_course(state)
    same_segment = len(state.legs) - 1 >= state.segment_start
    if course is not None and course["navaid"] == match["d"] and not course["altitude"] and same_segment:
        _end_course(course, match, "d")
        return True
    _add_leg(state, new_leg("DF", match.group(), fix=_fix_record(match, "d")))
    state.navaid = match["d"]
    return True


def _fixed_leg(state: ClauseState) -> dict[str, Any] | None:
    """The last leg of the current segment when it ends at a fix, which an "or ..." alternative branches from."""
    leg = state.legs[-1] if len(state.legs) > state.segment_start else None
    return leg if leg is not None and leg["fix"] is not None else None


def _h_alternative_fix(state: ClauseState, match: re.Match[str]) -> bool:
    leg = _fixed_leg(state)
    if leg is None:
        return False
    _touch(leg, match)
    for note in state.notes:
        if "alternative_fixes" in note:
            note["alternative_fixes"].append(match["o"])
            return True
    state.notes.append({"alternative_fixes": [match["o"]]})
    return True


def _h_alternative_route(state: ClauseState, match: re.Match[str]) -> bool:
    if _fixed_leg(state) is None:
        return False
    state.note("alternative", match["alt"].strip())
    return True


def _h_heading(state: ClauseState, match: re.Match[str]) -> bool:
    heading = (int(match["h"]) or 360) if match["h"] else None  # "heading 000°" is north, 360
    if heading is None:
        state.note("runway_heading", True)
    _add_leg(state, new_leg("VM", match.group(), heading=heading, _heading=True))
    return True


def _h_turn_point(state: ClauseState, match: re.Match[str]) -> bool:
    """ "climb to 2000 heading 251, at the SMO R-154 turn left heading 200": the heading leg before ends where it crosses the
    radial (VR, the radial's navaid and radial its own), and the climb before the turn point is its; the turn is the next leg's."""
    leg = state.legs[-1] if len(state.legs) > state.branch_start else None
    if leg is None or not leg.get("_heading") or leg.get("_to_radial"):
        return False
    close_segment(state)
    leg.update(navaid=match["nav"], radial=int(match["r"]), _to_radial=True)
    _touch(leg, match)
    state.navaid = match["nav"]
    return True


def _branch_copy(state: ClauseState, match: re.Match[str]) -> dict[str, Any] | None:
    """ "Northeast bound ... cross TNP at or above 7900" in a branch with no leg at TNP: the branch flies its own copy of the
    last leg ending there (the TNP hold), with this crossing's altitude."""
    earlier = _leg_at(state, match["x"], within_branch=False) if state.branch_start else None
    if earlier is None or earlier["type"] != "HA":  # a fix already passed by a DF or CF keeps the crossing as a note
        return None
    copy = {**earlier, "altitude": None, "speed_max_kias": None, "hold": dict(earlier["hold"]) if earlier["hold"] else None}
    return _add_leg(state, {**copy, "source": match.group().strip()})


def _cross_note(state: ClauseState, match: re.Match[str]) -> bool:
    """A crossing no leg of the group takes goes on the note of the group open since the last shared-tail marker, each group its
    own; with none open, on the clause. A group's second crossing at another fix is left unread."""
    cross = {"fix": match["x"], "at_or_above": altitude_value(match["xa"])}
    groups = _groups(state, state.tail_notes)
    if not groups:
        state.note("cross", cross)
        return True
    return groups[-1].setdefault("cross", cross) == cross  # a second crossing at another fix: unread


def _h_cross(state: ClauseState, match: re.Match[str]) -> bool:
    found = _leg_at(state, match["x"])
    course = None if found else _open_course(state)
    if course is not None:
        _end_course(course, match, "x")  # the leg it ends takes the crossing's words
    leg = found or course or _branch_copy(state, match)  # a branch's copy has the crossing's words as its source
    if leg is None:
        return _leg_at(state, match["x"], within_branch=False) is not None and _cross_note(state, match)
    if not _set_altitude(leg, altitude_value(match["xa"])):  # a second crossing at a fix whose leg already has an altitude
        return _cross_note(state, match)
    if found:
        _touch(leg, match)
    state.target = leg
    state.segment_target = True
    return True


def _h_at_or(state: ClauseState, match: re.Match[str]) -> bool:
    key = "at_or_below" if "below" in match["rel"].lower() else "at_or_above"
    if state.target is None or not _set_altitude(state.target, altitude_value(match["oa"]), key):
        return False
    if "source" in state.target:
        _touch(state.target, match)
    return True


def _h_climb_on_airway(state: ClauseState, match: re.Match[str]) -> bool:
    state.notes.append({"airway": match["awy"], "climb_to": altitude_value(match["ca"]) if match["ca"] else "assigned"})
    return True


def _h_to_altitude(state: ClauseState, match: re.Match[str]) -> bool:
    if not _apply_altitude(state, altitude_value(match["ta"])):
        return False
    if state.segment_target and state.target is not None and "source" in state.target:
        _touch(state.target, match)
    return True


def _h_climb_to_assigned(state: ClauseState, match: re.Match[str]) -> bool:
    target = state.target if state.segment_target else None
    if match["aa"] and target is not None and target.get("type") == "HA" and _set_altitude(target, altitude_value(match["aa"])):
        _touch(target, match)
    else:
        state.note("climb_to", altitude_value(match["aa"]) if match["aa"] else "assigned")
    if re.search(r"on\s+course|route", match.group(), re.I):
        _mark_on_course(state)
    return True


def _h_cross_to_mea(state: ClauseState, match: re.Match[str]) -> bool:
    """ "to FIX INT to MEA for route of flight before proceeding on course": a crossing at the last leg's fix at or above
    the MEA, the climb to the MEA kept as the clause's floor."""
    leg = state.legs[-1] if len(state.legs) > state.branch_start else None
    fix = (leg["fix"] or {}).get("ident") if leg is not None else None
    prefix = match.string[: match.start()].rstrip()
    if (fix is None) or not re.search(rf"\bto\s+{re.escape(fix)}(?:\s+INT)?$", prefix, re.I):
        return False
    state.note("climb_to", "MEA")
    state.note("cross", {"fix": fix, "at_or_above": "MEA"})
    _mark_on_course(state)
    return True


def _h_expect_vectors(state: ClauseState, match: re.Match[str]) -> bool:
    state.note("expect_radar_vectors", match["ev"].strip() or True)
    return True


def _h_dme_distance(state: ClauseState, match: re.Match[str]) -> bool:
    leg = state.legs[-1] if state.legs else None
    if leg is None or not (leg.get("_heading") or _open_course(state) is leg):
        return False
    leg.update(navaid=match["dn"], dme=_number(match["dd"]), _dme=True)
    _touch(leg, match)
    return True


def _h_sectors(state: ClauseState, match: re.Match[str]) -> bool:
    sectors = [{"from": int(s["f"]), "to": int(s["t"]), "at_or_above": altitude_value(s["a"])} for s in SECTOR_RE.finditer(match["sectors"])]
    state.notes.append({"sector_altitudes": {"fix": match["sx"], "sectors": sectors}})
    _hold_to_highest_sector(state, match["sx"], sectors)
    return True


def _hold_to_highest_sector(state: ClauseState, fix: str, sectors: list[dict[str, Any]]) -> None:
    """A hold at the fix with no altitude of its own climbs to the highest sector crossing: conservative until the sim picks
    the sector by the bearing it departs on."""
    feet = [sector["at_or_above"] for sector in sectors if isinstance(sector["at_or_above"], int)]
    hold = _leg_at(state, fix, within_branch=False)
    if feet and hold is not None and hold["type"] == "HA" and (hold["altitude"] or {}).get("at_or_above") is None:
        _set_altitude(hold, max(feet))


def radial_gaps(sectors: Sequence[dict[str, Any]]) -> list[dict[str, Any]]:
    """The radial sectors none of the given sectors covers, clockwise from the end of the first.

    Args:
        sectors: Sectors with integer "from" and "to" radials, each clockwise from "from" to "to", both included.

    Returns:
        The uncovered sectors as {"from", "to"} (both included, R-360 as 0); none when the sectors cover the circle.
    """
    covered = set()
    for sector in sectors:
        span = (sector["to"] - sector["from"]) % FULL_CIRCLE
        covered.update((sector["from"] + step) % FULL_CIRCLE for step in range(span + 1))
    gaps: list[dict[str, Any]] = []
    for step in range(1, FULL_CIRCLE + 1):
        radial = (sectors[0]["to"] + step) % FULL_CIRCLE
        if radial in covered:
            continue
        if gaps and gaps[-1]["to"] == (radial - 1) % FULL_CIRCLE:
            gaps[-1]["to"] = radial
        else:
            gaps.append({"from": radial, "to": radial})
    return gaps


def _h_shared_sector_altitude(state: ClauseState, match: re.Match[str]) -> bool:
    """ "to cross BTG VORTAC at or above: BTG R-355 CW R-055 or R-085 CW R-115 5000. All others 2500": radial sectors that share
    the altitude after them, and "all others" the radials they leave out, as the crossing's sector altitudes; the open leg on
    the navaid's radial ends at the navaid, or is the climb hold there when the leg before already ends at it."""
    feet = altitude_value(match["sa"])
    sectors = [{"from": int(s["f"]), "to": int(s["t"]), "at_or_above": feet} for s in RADIAL_SECTOR_RE.finditer(match["sectors"])]
    if match["others"]:
        sectors += [{**gap, "at_or_above": altitude_value(match["others"])} for gap in radial_gaps(sectors)]
    state.notes.append({"sector_altitudes": {"fix": match["sx"], "sectors": sectors}})
    course = _open_course(state)
    if course is not None and course["navaid"] == match["sx"]:
        _end_at_sector_fix(state, course, match, [sector["at_or_above"] for sector in sectors if isinstance(sector["at_or_above"], int)])
    return True


def _guard(state: ClauseState, guard: str) -> None:
    if guard not in state.guards:
        state.guards.append(guard)


def _end_at_sector_fix(state: ClauseState, course: dict[str, Any], match: re.Match[str], feet: list[int]) -> None:
    """End the open leg on the crossed navaid's radial there; when the leg before already ends at that navaid ("intercept BTG
    R-125 to BTG VORTAC. Continue climb on BTG R-329 within 10 NM to cross BTG VORTAC"), the leg is the climb hold there
    (`_climb_hold_on_radial`)."""
    before = state.legs[-2] if len(state.legs) - 1 > state.branch_start else None
    if before is None or (before["fix"] or {}).get("ident") != match["sx"]:
        _end_course(course, match, "sx")
        return
    _climb_hold_on_radial(state, course, before, feet)


def _climb_hold_on_radial(state: ClauseState, course: dict[str, Any], before: dict[str, Any], feet: list[int]) -> None:
    """ "Continue climb on BTG R-329 within 10 NM to cross BTG VORTAC" after a leg ending at BTG: a climb in hold at the navaid,
    outbound on the radial (inbound on its reciprocal) with standard right turns, to the highest sector altitude."""
    state.legs.pop()
    hold = _add_leg(
        state,
        new_leg(
            "HA",
            course["source"],
            fix=dict(before["fix"]),
            hold={"inbound_course": (int(course["radial"]) + HALF_CIRCLE) % FULL_CIRCLE, "turn": "R", "side": None},
        ),
    )
    if feet:
        _set_altitude(hold, max(feet))


def _h_to_fix(state: ClauseState, match: re.Match[str]) -> bool:
    course = _open_course(state)
    if course is None and state.turn is not None:  # "climbing left turn to BGQ VORTAC"
        _add_leg(state, new_leg("DF", match.group(), fix=_fix_record(match, "f")))
        state.navaid = match["f"]
        return True
    if course is None:
        return False
    _end_course(course, match, "f")
    return True


def _h_before_turning(state: ClauseState, match: re.Match[str]) -> bool:
    close_segment(state)  # "climb to 1500 before turning left": the runway-heading leg comes first
    state.turn = _turn(match["bt"])
    _mark_on_course(state)
    return True


def _h_before_turn(state: ClauseState, match: re.Match[str]) -> bool:
    """ "before right turn", "prior to left turn", "prior to turn": on course after the last leg, turning that way."""
    close_segment(state)
    state.turn = _turn(match["tw"])
    _mark_on_course(state)
    return True


def _h_courses_between(state: ClauseState, match: re.Match[str]) -> bool:
    _open_group(state)
    sector = {"text": match.group().strip(" ,"), "from": int(match["f"]), "to": int(match["t"]), "clockwise": True, "leg": state.segment_start}
    state.note("applies_to_courses", sector)
    return True


def _h_on_course_toward(state: ClauseState, match: re.Match[str]) -> bool:
    close_segment(state)
    _mark_on_course(state)
    state.note("on_course_direction", match["dir"].lower().replace(" ", ""))
    return True


def _h_altitude_qualifier(_state: ClauseState, _match: re.Match[str]) -> bool:
    """ "climb to airway MEA for direction of flight direct YAK": the words qualify the altitude; on course comes later."""
    return True


def _h_on_course(state: ClauseState, _match: re.Match[str]) -> bool:
    close_segment(state)  # "climb to 3700 before proceeding on course": the runway-heading leg comes first
    _mark_on_course(state)
    return True


def _h_turn(state: ClauseState, match: re.Match[str]) -> bool:
    word = match["a"] or match["b"]
    if "/" in word:  # "turn left/right": either way
        state.note("turn_either", True)
        return True
    state.turn = _turn(word)
    state.turn_span = match.span()
    return True


def _h_reverse_course(state: ClauseState, match: re.Match[str]) -> bool:
    """ "reverse course to the left": the turn of the leg that follows (the direct back to the fix)."""
    state.turn = _turn(match["rc"])
    state.turn_span = match.span()
    return True


def _h_airway(state: ClauseState, match: re.Match[str]) -> bool:
    state.note("airway", match["awy"])
    return True


def _h_engine_branch(state: ClauseState, match: re.Match[str]) -> bool:
    """ "turbojet climb ..., then climbing left turn, thence... non-turbojet climb ...": a branch by engine type. A turn still
    pending when the next branch opens is dropped by it, so its words are reported unparsed."""
    if state.turn is not None and state.turn_span is not None and _groups(state):
        state.dropped.append(state.turn_span)
    state.engine_branches = True
    return _h_branch(state, match)


def _h_shared_tail(state: ClauseState, match: re.Match[str]) -> bool:
    """ "thence... ...all aircraft": the words every aircraft flies. The open group ends there: its direction no longer sets a
    course, and a crossing after it is the clause's."""
    if "\u2026" in match.group():
        close_segment(state)
    state.branch_direction = None
    state.tail_notes = len(state.notes)
    if state.engine_branches:  # the tail is coded into the last branch only: the branches before it lose it
        _guard(state, "shared_tail_after_branches")
    return True


RULES: tuple[tuple[re.Pattern[str], Handler], ...] = tuple(
    (re.compile(pattern + r"(?![\w])", re.I), handler)
    for pattern, handler in (
        (
            r"(?:use|see)\s+(?P<name>(?-i:[A-Z][A-Z0-9 ()/'-]*?))(?:\s+\(?(?:RNAV\d?|OBSTACLE)\)?)*\s+DEPARTURE(?:\s*\((?:RNAV\d?|OBSTACLE)\))*",
            _h_referral,
        ),
        (
            r"diverse\s+departures?\s+authori[sz]ed\s+(?:only\s+)?(?:from\s+)?(?P<f>\d{3})\u00b0?\s*(?P<d1>CW|CCW)?\s*(?:to|thru)?\s*(?P<t>\d{3})\u00b0?\s*(?P<d2>CW|CCW)?",
            _h_diverse_range,
        ),
        (r"diverse\s+departures?(?:\s+procedures?)?\s+(?:(?P<na>(?-i:NA)|not\s+authori[sz]ed)|authori[sz]ed)(?:\s+all\s+runways)?", _h_diverse),
        (r"(?P<t>left|right)\s+turns?\s+on\s+departure\s+(?-i:NA)", _h_note("turn_not_authorised", "t")),
        (
            r"use\s+(?:RADAR\s+vectors\s+or\s+)?published\s+departure(?:\s+procedures?)?(?:\s*\(DP\))?(?:\s+for\s+obstacle\s+avoidance)?",
            _h_note("use_published_departure"),
        ),
        (r"use\s+caution(?P<text>(?:[^.]|\.(?=\d))*)", _h_note("caution", "text")),
        (r"\(?\s*or\s+(?:as\s+assigned|assigned\s+altitude|higher\s+as\s+assigned)\s*\)?", _h_note("or_as_assigned")),
        (r"MCA\s+(?P<mca>\d{3,5})", _h_mca),
        (r"or\s+(?P<alt>(?:to\s+)?intercept\s+[^,.;\u2026]+)", _h_alternative_route),
        (rf"or\s+{_fix('o')}", _h_alternative_fix),
        (r"or(?=(?:\s*\u2026)+\s*$)", _h_note("or_next_clause")),
        (
            r"(?:departures?\s+)?(?:(?-i:NA)|not\s+authori[sz]ed)(?:\s*-\s*(?P<why>[A-Za-z ]+)|\s+(?P<why2>at\s+night|when\s+[^.;]+))?",
            _h_not_authorised,
        ),
        (r"when\s+executing\s+(?:the\s+)?VCOA,?\s+notify\s+ATC\s+prior\s+to\s+departure", _h_vcoa_notify),
        (r"pilots?\s+shall\s+notify\s+(?P<who>.+?)\s+prior\s+to\s+(?:flying\s+this\s+departure\s+procedure|departure)", _h_note("notify", "who")),
        (
            rf"aircraft\s+departing\s+{_fix('rx')}\s+(?:on|via)\s+(?P<route>{ROUTE})\s+cross\s+{IDENT}(?:\s+{FIX_WORD})?\s+at\s+or\s+above\s+{_alt('ra')}",
            _h_route_altitude,
        ),
        (
            (
                rf"(?:(?:all\s+)?(?:aircraft|departures?)\s+(?P<what>(?:departing\s+)?(?:(?:on|via)\s+)?{ROUTE})"
                rf"|(?P<bound>{DIRECTION}\s+(?:on|via)\s+{ROUTE}))[,;]?\s+(?:climb|proceed|continue(?:\s+climb)?|climbing\s+(?:left|right)\s+turn)\s+on\s+course"
            ),
            _h_route_on_course,
        ),
        (rf"(?P<when>{BRANCH})\s*[,-]?", _h_branch),
        (rf"(?P<when>(?:non-?)?turbojet(?:\s+aircraft)?){BRANCH_VERB}", _h_engine_branch),  # "turbojet climb ...", "non-turbojet climb ..."
        (r"all\s+other(?:s|\s+aircraft)\b\s*,?", _h_all_others),
        (
            r"(?:then\s+)?(?:proceed\s+)?(?:(?:for\s+)?vectors\s+)?(?:on|via|to|for|of)\s+(?:the\s+)?(?:assigned|intended)\s+(?:route|airway)(?:\s+of\s+flight)?",
            _h_on_course,
        ),
        (
            (
                r"(?:(?:or|and|std\.?|w/|with|requires?)\s*)*(?:a\s+)?(?:min(?:imum)?\.?\s+)?climb(?:\s+gradient)?(?:\s+of)?\s+(?P<g>\d+)\s*'?\s*"
                rf"(?:per\s+NM|/\s*NM)?\s+to\s+{_alt('ga')}(?:\s+for\s+(?P<for>[^.;]+))?"
            ),
            _h_gradient,
        ),
        (
            VCOA_ATC_APPROVAL,
            _h_note("vcoa_atc_approval"),
        ),
        (r"remain\s+within\s+[\d.]+\s*NM\s+of\s+[^.;]+?\s+during\s+climb\s+in\s+visual\s+conditions", _h_note("vcoa_remain_within")),
        (
            r"(?:NOTE\s*:\s*)?climb\s+in\s+hold\s+not\s+authori[sz]ed\s+for\s+(?P<engine>turbojet)\s+aircraft\s*\)?",
            _h_note("climb_in_hold_not_authorised", "engine"),
        ),
        (r"(?:CAUTION|NOTE)\s*:\s*(?P<text>(?:[^.]|\.(?=\d))*)", _h_note("caution", "text")),
        (r"expect\s+further\s+clearance", _h_note("expect_further_clearance")),
        (r"within\s+(?P<nm>\d+)\s*NM(?=\s+to\s+cross)", _h_note("within_nm", "nm")),
        (r"(?:then\s+)?(?:on|to)\s+(?:assigned|departure)\s+heading(?:\s+only)?(?P<at>)(?P<bt>)(?P<nm>)(?P<nav>)", _h_assigned_heading),
        (
            rf"(?:when\s+departing\s+)?(?:on\s+|for\s+)?courses\s+between\s+{_deg('f')}\s*(?:CW|clockwise)\s+(?:to\s+)?{_deg('t')}(?:\s+from\s+DER)?",
            _h_courses_between,
        ),
        (r"to\s+avoid\s+(?P<text>[^.;,]+)", _h_note("avoid", "text")),
        (
            (
                rf"(?:make\s+immediate\s+)?(?:(?P<at>left|right)\s+turn|turn\s+(?P<bt>left|right))\s+to\s+assigned\s+heading"
                rf"(?:\s+within\s+(?P<nm>\d+(?:\.\d+)?)\s+DME\s+of\s+(?P<nav>{IDENT})(?:\s+{NAVTYPE})?)?"
            ),
            _h_assigned_heading,
        ),
        (r"\(?\s*(?P<eq>DME|ADF|GPS|RNAV|RADAR)\s+required\s*\)?", _h_note("requires", "eq")),
        (r"all\s+other\s+(?:courses|headings)\s*[:,]?", _h_other_courses),
        (r"if\s+unable(?=\s+to\s+cross\b)", _h_if_unable_to_cross),
        (rf"if\s+(?:required|not\s+at\s+{_alt('ia')}(?:\s+(?:by|at)\s+{IDENT}(?:\s+{NAVTYPE})?)?)\s*,?", _h_note("conditional")),
        (r"(?:or\s+)?comply\s+with\s+radar\s+vectors", _h_note("or_radar_vectors")),
        (r"(?:then\s+)?as\s+assigned\s+by\s+ATC", _h_note("then_as_assigned_by_atc")),
        (
            r"(?:do\s+not\s+exceed|maintain|max(?:imum)?(?:\s+airspeed)?)\s+(?P<kt>\d{3})\s*(?:K|KIAS|kts|knots)(?:\s+(?P<until>(?:until|when)\s+(?:(?!\s+or\s*\u2026)[^.,;])+))?",
            _h_speed,
        ),
        (
            rf"(?:continue\s+)?climb(?:ing)?\s*-?\s*in\s*-?\s*(?:the\s+)?(?:hold\s+in\s+)?(?:the\s+)?(?:(?:{_fix('h')})\s+)?hold(?:ing)?(?:\s+pattern)?|and\s+hold",
            _h_hold,
        ),
        (rf"(?:continue\s+)?to\s+(?:the\s+)?{_fix('h')}\s+hold(?:ing)?\s+pattern", _h_hold),
        (
            (
                rf"\(?\s*(?:{IDENT}(?:\s+{NAVTYPE})?\s+)?(?:hold\s*,?\s+)?(?:(?P<side>{SIDE})(?:\s+{IDENT}(?:\s+{NAVTYPE})?)?\s*,?\s+)?"
                rf"(?:(?P<ht>LT|RT|left|right)(?:\s+turns?)?\s*,?\s*)?{_deg('inb')}\s*(?:bearing\s+)?,?\s*inbound\s*\)?"
            ),
            _h_hold_detail,
        ),
        (
            (
                rf"(?:proceed\s+)?(?:(?:on|via|to)\s+)?(?:an?\s+)?(?:heading|headings)\s+(?:between|from)\s+{_deg('f')}\s*(?P<d1>CW|CCW|clockwise|counter[\s-]?clockwise)?\s*"
                rf"(?:to|thru|through|-|and)?\s*(?:heading\s+)?{_deg('t')}\s*(?P<d2>CW|CCW|clockwise|counter[\s-]?clockwise)?(?:\s+(?:from|at)\s+(?:the\s+)?DER)?"
            ),
            _h_range,
        ),
        (
            rf"or\s+(?:between\s+)?{_deg('f')}\s*(?P<d1>CW|CCW|clockwise|counter[\s-]?clockwise)\s*(?:to\s+)?(?:heading\s+)?{_deg('t')}(?P<d2>)(?:\s+from\s+DER)?",
            _h_range,
        ),
        (r"or(?=\s+(?:climb(?:ing)?\s+)?(?:(?:left|right)\s+turn\s+)?(?:on\s+)?(?:an?\s+)?heading\s+between)", _h_note("heading_range_alternatives")),
        (
            rf"(?:on\s+)?(?:an?\s+)?heading\s+{_deg('f')}\s*(?P<d1>CW|CCW|clockwise|counter[\s-]?clockwise)\s*(?:to\s+)?(?:heading\s+)?{_deg('t')}(?P<d2>)(?:\s+from\s+DER)?",
            _h_range,
        ),
        (
            (
                r"(?P<dirs>(?:north|south|east|west)\w*(?:\s+and\s+(?:north|south|east|west)\w*)*)\s+departures\s*"
                r"\((?P<f>\d{3})\u00b0?\s*(?:CW|-)\s*(?P<t>\d{3})\u00b0?\)\s*,?"
            ),
            _h_course_sector,
        ),
        (rf"(?:to\s+)?(?:intercept|join)\s+(?:the\s+)?(?:airway\s+)?(?P<awy>{AIRWAY})", _h_airway_intercept),
        (rf"at\s+the\s+(?P<nav>{IDENT})\s+(?:{NAVTYPE}\s+)?{_radial('r')}(?=\s*,?\s+turn\b)", _h_turn_point),
        (
            (
                rf"to\s+(?:the\s+)?(?P<nav>{IDENT})\s+(?:{NAVTYPE}\s+)?{_radial('r')}\s*/\s*"
                rf"(?P<nav2>{IDENT})\s+(?:{NAVTYPE}\s+)?{_radial('r2')}(?!\s+to\b)"
            ),
            _h_radial_crossing,
        ),
        (
            (
                rf"(?:(?P<icpt>(?:to\s+)?(?:intercept|join))\s+(?:and\s+(?:climb|proceed|track(?:\s+outbound)?)\s+(?:on|via)\s+)?(?:the\s+)?"
                rf"|(?:{DIRECTION}\s+)?(?:(?:proceed\s+)?(?:on|via)|and|to)\s+(?:the\s+)?)?"
                rf"(?P<nav>{IDENT})\s+(?:{NAVTYPE}\s+)?{_radial('r')}\s*/\s*"
                rf"(?P<nav2>{IDENT})\s+(?:{NAVTYPE}\s+)?{_radial('r2')}"
                rf"(?:\s+(?P<io>outbound|inbound))?(?:\s+(?P<cdir>{COMPASS}))?\s+to\s+{_fix('rf')}"
            ),
            _h_two_radials,
        ),
        (
            (
                rf"(?:(?P<icpt>(?:to\s+)?(?:intercept|join))\s+(?:and\s+(?:climb|proceed|track(?:\s+outbound)?)\s+(?:on|via)\s+)?(?:the\s+)?"
                rf"|(?:{DIRECTION}\s+)?(?:(?:proceed\s+)?(?:on|via)|and|to)\s+(?:the\s+)?)?"
                rf"(?:(?P<nav>{IDENT})\s+(?:{NAVTYPE}\s+)?)?{_radial('r')}(?:\s*\((?P<awy>{AIRWAY})\))?(?:\s+(?P<io>outbound|inbound))?(?:\s+(?P<cdir>{COMPASS}))?"
            ),
            _h_course,
        ),
        (
            rf"(?:(?:on|via)\s+)?(?:the\s+)?(?:bearing\s+{_deg('b1')}|{_deg('b2')}\s+bearing)\s+(?P<bto>from|to)\s+(?P<bn>{IDENT})(?:\s+{NAVTYPE})?",
            _h_bearing,
        ),
        (rf"(?:proceed\s+)?(?:on|via)\s+(?:course\s+{_deg('c')}|{_deg('c2')}\s+course)", _h_course_degrees),
        (rf"(?:proceed\s+|turn\s+)?direct\s+(?:to\s+)?{_fix('d')}", _h_direct),
        (rf"(?:(?:on|via|to|fly)\s+)?(?:a\s+)?(?:runway\s+heading|straight\s+ahead|heading\s+{_deg('h')})(?:\s+from\s+DER)?", _h_heading),
        (
            (
                rf"(?:to\s+)?cross\s+(?P<sx>{IDENT})(?:\s+{FIX_WORD})?\s+at\s+or\s+above\s*:\s*"
                rf"(?P<sectors>{RADIAL_SECTOR}(?:\s+or\s+{RADIAL_SECTOR})+)\s+(?P<sa>\d{{3,5}})(?:\s*\.\s*all\s+others\s+(?P<others>\d{{3,5}}))?"
            ),
            _h_shared_sector_altitude,
        ),
        (
            (
                rf"(?:to\s+)?(?:cross|depart)\s+(?P<sx>{IDENT})(?:\s+{FIX_WORD})?(?:\s+at\s+or\s+above)?\s*[:;,]?\s*"
                rf"(?P<sectors>{SECTOR}(?:(?:\s+and\s+continue\s+climb\s+on\s+course)?\s*[;,]\s*{SECTOR})*)"
            ),
            _h_sectors,
        ),
        (
            rf"(?:to\s+)?(?:cross|depart)\s+(?:the\s+)?{_fix('x')}\s+(?:{COMPASS}\s+)?(?:at\s+or\s+above|at\s*/\s*above|at)\s*:?\s+{_alt('xa')}",
            _h_cross,
        ),
        (
            rf"(?:(?:climb\s+and\s+)?maintain\s+|until\s+|when\s+|to\s+)?(?P<rel>at\s+or\s+above|at\s*/\s*above|at\s+or\s+below)\s+{_alt('oa')}",
            _h_at_or,
        ),
        (rf"continue\s+climb(?:ing)?\s+to\s+(?:{_alt('ca')}|assigned\s+altitude)\s+(?:on|via)\s+(?P<awy>{AIRWAY})", _h_climb_on_airway),
        (r"(?:climb\s+and\s+)?maintain\s+(?:ATC\s+)?assigned\s+altitude(?P<aa>)", _h_climb_to_assigned),
        (r"to\s+MEA\s+for\s+route\s+of\s+flight\s+before\s+proceeding\s+on\s+course", _h_cross_to_mea),
        (
            (
                rf"(?:continue\s+)?(?:climb(?:ing)?\s+)?(?:on\s+course\s+)?to\s+(?:(?:the\s+)?(?P<aa>{SYMBOLIC_ALTITUDE}|\d{{3,5}})\s+(?:or|of|for)\s+)?"
                r"(?:assigned\s+altitude|(?:the\s+)?intended\s+route|route\s+of\s+flight)"
            ),
            _h_climb_to_assigned,
        ),
        (r"expect\s+radar\s+vectors(?P<ev>[^.;]*)", _h_expect_vectors),
        (rf"to\s+(?P<dn>{IDENT})\s+(?P<dd>\d+(?:\.\d+)?)\s*DME", _h_dme_distance),
        (rf"continue\s+climb\s+to\s+{_alt('ha')}\s+in\s+(?:the\s+)?(?:{_fix('hf')}\s+)?hold(?:ing)?(?:\s+pattern)?", _h_climb_in_hold_to),
        (
            rf"(?:(?:climb\s+and\s+)?maintain|(?:until|upon)\s+reaching(?:\s+the)?|until|(?:climb(?:ing)?\s+)?to(?:\s+and\s+maintain)?)\s+{_alt('ta')}(?!\s*(?:DME|NM)\b)",
            _h_to_altitude,
        ),
        (rf"(?:to|until|over)\s+(?:the\s+)?{_fix('f')}", _h_to_fix),
        (r"before\s+turning\s+(?P<bt>left|right)", _h_before_turning),
        (r"(?:before|prior\s+to)\s+(?:(?P<tw>left|right)\s+turn|turn)(?!\s+(?:left|right|on|north|south|east|west))", _h_before_turn),
        (
            r"(?:before|prior\s+to)\s+(?:proceeding|turning)\s+(?:on\s+course\s+)?(?P<dir>(?:north|south|east|west)(?:east|west)?(?:\s?bound)?(?:\s+or\s+(?:north|south|east|west)(?:east|west)?(?:\s?bound)?)*)",
            _h_on_course_toward,
        ),
        (r"for\s+(?:the\s+)?(?:assigned\s+)?(?:direction|route)(?:\s+of\s+flight)?(?=\s+(?:direct|via|on|to)\b)", _h_altitude_qualifier),
        (
            (
                r"(?:(?:before|prior\s+to)\s+(?:proceeding|turning|climbing)(?:\s+(?:on\s+course|enroute|course))?|(?:proceed|climb|continue(?:\s+climb(?:ing)?)?|turn)\s+on\s+course(?!\s+\d)"
                r"|for\s+(?:the\s+)?(?:assigned\s+)?(?:direction|route)(?:\s+of\s+flight)?|(?:then\s+)?as\s+filed|on\s+course(?!\s+\d))"
            ),
            _h_on_course,
        ),
        (r"(?:climbing\s+|climb\s+)?(?:(?P<a>left/right|left|right)\s+(?:climbing\s+)?turn|turn\s+(?P<b>left/right|left|right))", _h_turn),
        (r"reverse\s+course\s+to\s+the\s+(?P<rc>left|right)", _h_reverse_course),
        (rf"(?:(?:on|via)\s+(?:airway\s+)?|\(\s*)(?P<awy>{AIRWAY})\)?(?:\s+{COMPASS})?", _h_airway),
        (r"\u2026[\s.,]*\u2026|all\s+aircraft", _h_shared_tail),  # last: only the words no rule above reads
    )
)


def _step(state: ClauseState, text: str, pos: int, leftover: list[tuple[int, int]]) -> int:
    """Consume one rule, one filler word or one leftover word at pos; return the new position."""
    start = pos + len(text[pos:]) - len(text[pos:].lstrip())
    for pattern, handler in RULES:
        match = pattern.match(text, start)
        if match and match.end() > start and handler(state, match):
            return match.end()
    filler = FILLER_RE.match(text, pos)
    if filler:
        word = filler.group().strip().lower()
        if word in SEGMENT_END:
            close_segment(state)
        if word in {".", ";"}:
            state.sentences += 1
        return filler.end()
    word = WORD_RE.match(text, pos)
    end = word.end() if word else len(text)
    leftover.append((start, end))
    return end


def _heading_leg_type(leg: dict[str, Any], following: dict[str, Any] | None) -> str:
    if leg.get("_to_radial"):
        return "VR"
    if leg.get("_dme"):
        return "VD"
    if leg["altitude"]:
        return "VA"
    return "VI" if leg.get("_intercept") or (following is not None and following.get("_course")) else "VM"


def _course_leg_type(leg: dict[str, Any], following: dict[str, Any] | None) -> str:
    if leg.get("_to_radial"):
        return "CR"
    if leg.get("_dme"):
        return "CD"
    if leg["fix"]:
        return "CF"
    if leg["altitude"]:
        return "CA"
    return "CI" if following is not None else "FM"


def _leg_type(leg: dict[str, Any], following: dict[str, Any] | None) -> str:
    if leg.get("_heading"):
        return _heading_leg_type(leg, following)
    if leg.get("_course"):
        return _course_leg_type(leg, following)
    return leg["type"]


def finish_legs(state: ClauseState) -> list[dict[str, Any]]:
    """Close the last segment, type the heading and course legs by what follows them, and drop the parser's marks."""
    close_segment(state)
    legs = state.legs
    group_starts = {group["leg"] for group in _groups(state)}
    first_group = min(group_starts, default=len(legs))
    for index, leg in enumerate(legs):  # a group's last leg has none after it; the shared legs before the groups lead into them
        last_of_group = index >= first_group and index + 1 in group_starts
        following = legs[index + 1] if index + 1 < len(legs) and not last_of_group else None
        leg["type"] = _leg_type(leg, following)
        if "_branch_direction" in leg and leg["fix"] is None:  # a leg ending at a fix keeps its radial's course
            leg["course"] = _fixless_course(leg)
    starts = {value["leg"] for note in state.notes for value in note.values() if isinstance(value, dict) and "leg" in value}
    for index, leg in enumerate(legs[1:], start=1):
        previous = legs[index - 1]
        if previous["type"] == "VA" and leg["type"] in {"CF", "CA", "CD"} and leg["radial"] is not None and index not in starts:
            state.note("intercept_after", {"leg": index})  # "heading H to ALT and R-NNN": hold H to ALT, then intercept the radial
    return [{key: leg[key] for key in LEG_KEYS} for leg in legs]


def normalise_clause(text: str) -> str:
    """The clause body: runway prefix dropped, quotes, ellipses and "hdg" made uniform, "Linden (LIN) VOR/DME" made "LIN VOR/DME"."""
    body = HEAD_RE.sub("", text, count=1).translate(UNICODE_PUNCTUATION)
    body = re.sub(r"\.\.\.|\u2026", " \u2026 ", body)
    body = re.sub(r"\bhdg\b", "heading", body, flags=re.I)
    body = re.sub(r"\brwy\s+heading\b", "runway heading", body, flags=re.I)
    body = NAMED_NAVAID_RE.sub(r"\1", body)
    body = re.sub(r"\b(VOR|NDB)/\s+DME\b", r"\1/DME", body)
    body = re.sub(r"\b([A-Z]{3})(VOR/DME|VORTAC)\b", r"\1 \2", body)
    body = body.replace("R\u00b7", "R-")
    body = re.sub(r"\b(VOR/DME|VORTAC|VOR|TACAN)-(\d{3})\b", r"\1 R-\2", body)  # "GAL VOR/DME-072"
    body = re.sub(r"\u00b0(?=[A-Za-z])", "\u00b0 ", body)  # "013\u00b0course"
    body = re.sub(r"\blnbound\b", "inbound", body)
    body = re.sub(r"\bheading\s+of\s+(?=\d)", "heading ", body)  # "climb heading of 249\u00b0"
    return re.sub(r"\s+", " ", body).strip()


def _merge_spans(text: str, spans: list[tuple[int, int]]) -> list[str]:
    runs: list[list[int]] = []
    for start, end in spans:
        if runs and not text[runs[-1][1] : start].strip():
            runs[-1][1] = end
        else:
            runs.append([start, end])
    return [text[start:end].strip() for start, end in runs]


def split_vcoa(body: str) -> tuple[str, str, str]:
    """(IFR text, VCOA text, shared tail) of a normalised clause body. Once "for climb in visual conditions ... cross X
    at or above ALT" opens, the words belong to the VCOA until a shared-tail marker (a doubled ellipsis or "all aircraft"),
    which both paths fly."""
    head = VCOA_HEAD_RE.search(body)
    if head is None:
        return body, "", ""
    marker = SHARED_TAIL_RE.search(body, head.end())
    if marker is None:
        return body[: head.start()], body[head.start() :], ""
    start = marker.start("second") if marker["second"] else marker.start("all")
    return f"{body[: head.start()]} {body[start:]}", body[head.start() : start], body[start:]


def _parse_text(state: ClauseState, text: str) -> tuple[list[dict[str, Any]], list[str]]:
    text = text.strip()
    leftover: list[tuple[int, int]] = []
    pos = 0
    while pos < len(text):
        pos = _step(state, text, pos, leftover)
    return finish_legs(state), _merge_spans(text, sorted(leftover + state.dropped))


def _on_course(state: ClauseState, legs: list[dict[str, Any]]) -> bool:
    """On course after the last leg, or after a turn the text gives with nothing after it ("Rwy 5, left turn.")."""
    on_course = state.on_course_at is not None and state.on_course_at == len(legs)
    if state.turn and state.on_course_at is None and state.heading_range is None:
        on_course = True
    if on_course and state.turn:
        state.note("turn_on_course", state.turn)
    return on_course


def _vcoa_rest(head: re.Match[str], text: str) -> str:
    """The VCOA text read as legs: what follows the head, led by the head's own direct-to fix ("cross Lewistown Muni airport
    direct LWT VOR/DME") and heading ("cross Dean Meml airport heading 353"), in the order the head gives them."""
    lead = f"direct {head['vfix']} " if head["vfix"] else ""
    if head["vh"]:
        lead += f"heading {head['vh']} "
    return f"{lead}{text[head.end() :]}"


def vcoa_record(text: str, tail: str = "", before: str = "", *, airport: str | None = None) -> tuple[dict[str, Any] | None, list[str]]:
    """The VCOA's airport, crossing altitude and direction and the legs it flies after the crossing (the shared tail
    included); and the words it did not read. An ATC-approval sentence before the head (or in `before`, the VCOA
    section's text no runway claimed) is the note `vcoa_atc_approval`; `minimums` is filled by parse_airport.
    `airport` is the departure airport's FAA ident, for rule C's own-navaid guard (see ClauseContext)."""
    head = VCOA_HEAD_RE.search(text)
    if head is None:
        return None, []
    state = ClauseState(after_crossing=True, airport=airport)
    if VCOA_ATC_APPROVAL_RE.search(f"{before} {text[: head.start()]}"):
        state.note("vcoa_atc_approval", True)
    crossed = re.fullmatch(rf"{IDENT}(?:\s+{NAVTYPE})?", head["apt"].strip())
    state.navaid = crossed.group().split()[0] if crossed else None  # a VCOA that crosses a navaid, not an airport
    legs, runs = _parse_text(state, f"{_vcoa_rest(head, text)} {tail}")
    record = {
        "airport": head["apt"].strip(),
        "at_or_above": altitude_value(head["va"]),
        "cross_direction": head["vd"] or None,
        "minimums": None,
        "text": f"{text} {tail}".strip(" ,"),
        "legs": legs,
        "on_course": _on_course(state, legs),
        "notes": state.notes,
        "unparsed": REMAINDER_JOIN.join(runs),
    }
    return record, runs


def parse_vcoa(text: str | None, before: str = "", *, airport: str | None = None) -> dict[str, Any] | None:
    """The VCOA section's airport, crossing altitude and legs, with its text; `before` is the section's text no runway
    claimed, read for the ATC-approval note; `airport` is the departure airport's FAA ident (see ClauseContext)."""
    if not text:
        return None
    record, _runs = vcoa_record(normalise_clause(text), before=before, airport=airport)
    if record is None:
        return {
            "airport": None,
            "at_or_above": None,
            "cross_direction": None,
            "minimums": None,
            "text": text,
            "legs": [],
            "on_course": False,
            "notes": [],
            "unparsed": "",
        }
    return {**record, "text": text}


def share_holds(legs: list[dict[str, Any]], vcoa: dict[str, Any] | None) -> None:
    """A VCOA hold the text gives no pattern for ("then climb-in-hold") flies the pattern the IFR text gives at that fix."""
    patterns = {(leg["fix"] or {}).get("ident"): leg["hold"] for leg in legs if leg["type"] == "HA" and leg["hold"]}
    for leg in (vcoa or {}).get("legs") or []:
        if leg["type"] == "HA" and leg["hold"] is None and (leg["fix"] or {}).get("ident") in patterns:
            leg["hold"] = dict(patterns[leg["fix"]["ident"]])


def complete_holds(legs: list[dict[str, Any]]) -> None:
    """A hold the text gives no altitude or pattern for takes them from the leg that reaches its fix: "If unable to cross IGM at
    9000 continue climb in IGM holding pattern" climbs to 9000; "the ETL R-096 to ETL VOR/DME ... continue climb-in-hold to
    14200" holds with right turns (the standard pattern) and no side, its inbound course left None for the export to set from
    that leg's checked course (odp_export.fill_hold_courses)."""
    for previous, leg in itertools.pairwise(legs):
        if leg["type"] != "HA" or (previous["fix"] or {}).get("ident") != (leg["fix"] or {}).get("ident"):
            continue
        crossing = (previous["altitude"] or {}).get("at_or_above")
        if leg["altitude"] is None and crossing is not None:
            _set_altitude(leg, crossing)
        if leg["hold"] is None and previous["course"] is not None:
            leg["hold"] = {"inbound_course": None, "turn": "R", "side": None}


def clause_guards(ifr_text: str, legs: list[dict[str, Any]], vcoa_text: str, vcoa: dict[str, Any] | None, tail: str) -> list[str]:
    """Why a clause whose words were all read still cannot be flown as coded: a "thence..." nothing follows (in the IFR
    path, or in a VCOA with no shared tail), a heading leg (VM) that another leg follows, which has no termination, or a
    climb in a hold whose pattern the text never gives."""
    guards = []
    if DANGLING_THENCE_RE.search(ifr_text) or (vcoa is not None and not tail and DANGLING_THENCE_RE.search(vcoa_text)):
        guards.append("dangling_thence")
    paths = [legs, (vcoa or {}).get("legs") or []]
    if any(leg["type"] == "VM" for path in paths for leg in path[:-1]):
        guards.append("vm_before_leg")
    if any(leg["type"] == "HA" and leg["hold"] is None for path in paths for leg in path):
        guards.append("hold_without_pattern")
    return guards


@dataclass(frozen=True)
class ClauseContext:
    """What a runway clause's parse takes from its airport record.

    Attributes:
        airport: The departure airport's FAA ident: a fix-less radial of a navaid with that ident is never turned
            inbound by running into its navaid (see runs_into_navaid), since the station stands on the field.
        vcoa_before: The general VCOA text before the runway's own VCOA entry.
    """

    airport: str | None = None
    vcoa_before: str = ""


def parse_clause(
    runway: str, text: str, vcoa_text: str | None, takeoff_minimums: str | None, *, context: ClauseContext | None = None
) -> dict[str, Any]:
    """Parse one runway clause into coded legs; see tools/odp/README.md for the schema and the shape table."""
    context = context or ClauseContext()
    ifr_text, vcoa_part, tail = split_vcoa(normalise_clause(text))
    state = ClauseState(airport=context.airport)
    if takeoff_minimums:
        state.note("takeoff_minimums", takeoff_minimums)
    legs, runs = _parse_text(state, ifr_text)
    vcoa, vcoa_runs = vcoa_record(vcoa_part, tail, airport=context.airport) if vcoa_part else (None, [])
    on_course = _on_course(state, legs)
    if vcoa is not None and legs and not on_course and vcoa["on_course"] and not vcoa["legs"]:
        on_course = True  # "... to GAL VOR/DME, or for climb in visual conditions cross Ruby at or above 2400 before proceeding on course"
    share_holds(legs, vcoa)
    complete_holds(legs)
    complete_holds((vcoa or {}).get("legs") or [])
    guards = clause_guards(ifr_text, legs, vcoa_part, vcoa, tail) + state.guards
    runs = runs + vcoa_runs
    produced = bool(legs or on_course or state.heading_range or vcoa or state.referral or state.notes)
    status = ("partial" if produced else "unparsed") if runs else ("partial" if guards else "parsed") if produced else "unparsed"
    return {
        "runway": runway,
        "text": text,
        "status": status,
        "legs": legs,
        "on_course": on_course,
        "heading_range": state.heading_range,
        "vcoa": vcoa or parse_vcoa(vcoa_text, context.vcoa_before, airport=context.airport),
        "referral": state.referral,
        "unparsed": REMAINDER_JOIN.join(runs),
        "guards": guards,
        "notes": state.notes,
    }


def _vcoa_for(vcoa_by_runway: dict[str, str], runway: str) -> str | None:
    return vcoa_by_runway.get(runway) or vcoa_by_runway.get("ALL")


def vcoa_minimums(text: str | None) -> dict[str, int | float] | None:
    """The ceiling (feet) and visibility (statute miles) of the first "NNNN-V for VCOA", "NNNN-V for climb in visual
    conditions" or "for climb in visual conditions NNNN-V" in the text; None when there is none."""
    match = VCOA_MINIMUMS_RE.search(text or "")
    if match is None:
        return None
    fraction = match["glyph"] or match["lone"]
    visibility = float(match["whole"] or 0) + (VISIBILITY_FRACTIONS[fraction] if fraction else 0.0)
    if match["num"]:
        visibility += int(match["num"]) / int(match["den"])
    return {"ceiling_ft": int(match["ceiling"]), "visibility_sm": int(visibility) if visibility.is_integer() else visibility}


def vcoa_minimums_by_runway(text: str | None) -> dict[str, dict[str, int | float] | None]:
    """The VCOA minimums of each runway (and "ALL") the TAKEOFF MINIMUMS section names."""
    if not text:
        return {}
    split = split_departure(text, keep_minimums=True)
    return {runway: vcoa_minimums(" ".join(clause["text"] or "" for clause in clauses)) for runway, clauses in split.by_runway.items()}


def _split_vcoa(vcoa_text: str | None, *, keep_minimums: bool) -> tuple[DepartureSplit, dict[str, str]]:
    """The VCOA section split by runway, and each runway's text; keep_minimums keeps the minimums ("1700-2\u00bd") in the text."""
    split = split_departure(vcoa_text, keep_minimums=keep_minimums) if vcoa_text else DepartureSplit(None, {}, "")
    return split, {runway: " ".join(clause["text"] or "" for clause in clauses) for runway, clauses in split.by_runway.items()}


def clause_vcoa_minimums(runway: str, minimums: dict[str, dict[str, int | float] | None], vcoa_text: str | None) -> dict[str, int | float] | None:
    """The VCOA minimums of a runway's clause (ruling R-D): the runway's own TAKEOFF MINIMUMS VCOA minimums; else the ones
    given for all runways; else, when the runway has a TAKEOFF MINIMUMS entry of its own, the ones its VCOA paragraph gives,
    or none; else those of its VCOA paragraph, or the one value every runway with VCOA minimums shares (none when they differ)."""
    if minimums.get(runway) is not None:
        return minimums[runway]
    if minimums.get("ALL") is not None:  # an "All runways" entry covers a runway with its own non-VCOA entry too
        return minimums["ALL"]
    in_paragraph = vcoa_minimums(vcoa_text)
    if (runway != "ALL") and (runway in minimums):
        return in_paragraph
    if in_paragraph is not None:
        return in_paragraph
    distinct = [value for i, value in enumerate(minimums.values()) if (value is not None) and (value not in list(minimums.values())[:i])]
    return distinct[0] if len(distinct) == 1 else None


def parse_airport(record: dict[str, Any]) -> list[dict[str, Any]]:
    """Parse an airport's runway clauses; an airport referral with no "ALL" clause becomes one. A clause's VCOA takes
    its minimums from clause_vcoa_minimums."""
    vcoa_text = record["sections"].get("vcoa")
    vcoa_split, vcoa_by_runway = _split_vcoa(vcoa_text, keep_minimums=False)
    vcoa_kept, vcoa_kept_by_runway = _split_vcoa(vcoa_text, keep_minimums=True)
    minimums = vcoa_minimums_by_runway(record["sections"].get("takeoff_minimums"))
    clauses = []
    for runway, runway_clauses in record["departure_by_runway"].items():
        before = vcoa_split.general if (runway != "ALL") and (runway in vcoa_by_runway) else ""
        for text_clause in runway_clauses:
            runway_vcoa = _vcoa_for(vcoa_by_runway, runway)
            clause = parse_clause(
                runway, text_clause["text"], runway_vcoa, text_clause["takeoff_minimums"], context=ClauseContext(record["ident"], before)
            )
            if clause["vcoa"] is not None:
                paragraph = _vcoa_for(vcoa_kept_by_runway, runway) or vcoa_kept.general
                clause["vcoa"]["minimums"] = clause_vcoa_minimums(runway, minimums, paragraph)
            clauses.append(clause)
    if record.get("referral") and "ALL" not in record["departure_by_runway"]:
        names = record["referral"]
        clause = parse_clause("ALL", f"Use {names} DEPARTURE.", None, None)
        clause["referral"] = names
        clauses.insert(0, clause)
    return clauses


def remainder_pattern(text: str) -> str:
    """A remainder with numbers made N and idents made ID, so the same shape counts once across airports."""
    return PATTERN_IDENT_RE.sub("ID", PATTERN_NUMBER_RE.sub("N", text))


def parse_volume(document: dict[str, Any]) -> dict[str, Any]:
    """Parse every airport of one extractor volume into its legs document."""
    airports = []
    for record in document["airports"]:
        clauses = parse_airport(record)
        if clauses:
            airports.append({"ident": record["ident"], "icao": record["icao"], "referral": record["referral"], "clauses": clauses})
    return {"cycle": document["cycle"], "volume": document["volume"], "airports": airports}


def status_line(label: str, clauses: Sequence[dict[str, Any]]) -> str:
    counts = Counter(clause["status"] for clause in clauses)
    total = len(clauses) or 1
    parts = ", ".join(f"{counts[key]} {key} ({100 * counts[key] / total:.1f}%)" for key in ("parsed", "partial", "unparsed"))
    return f"{label}: {len(clauses)} clauses, {parts}"


def remainder_lines(entries: Sequence[tuple[str, dict[str, Any]]]) -> list[str]:
    """The top remainder patterns NAS-wide: count of remainders, count of airports, pattern."""
    counts: Counter[str] = Counter()
    airports: dict[str, set[str]] = {}
    for ident, clause in entries:
        for run in filter(None, clause["unparsed"].split(REMAINDER_JOIN)):
            pattern = remainder_pattern(run)
            counts[pattern] += 1
            airports.setdefault(pattern, set()).add(ident)
    return [f"  {count:5d} {len(airports[pattern]):4d}  {pattern}" for pattern, count in counts.most_common(TOP_PATTERNS)]


def parse_command(in_dir: Path, out_dir: Path) -> list[str]:
    """Parse every {VOL}.json of an extractor cycle directory into {cycle}/{VOL}.legs.json; return the summary lines."""
    lines, entries = [], []
    volumes = [path for path in sorted(in_dir.glob("*.json")) if not path.name.endswith(".legs.json")]
    if not volumes:
        raise SystemExit(f"{in_dir}: no volume JSON files (<VOL>.json from the extract command) to parse")
    for path in volumes:
        result = parse_volume(json.loads(path.read_text(encoding="utf-8")))
        volume_entries = [(airport["ident"], clause) for airport in result["airports"] for clause in airport["clauses"]]
        entries.extend(volume_entries)
        lines.append(status_line(result["volume"], [clause for _, clause in volume_entries]))
        out = out_dir / result["cycle"] / f"{result['volume']}.legs.json"
        out.parent.mkdir(parents=True, exist_ok=True)
        out.write_text(json.dumps(result, indent=2, ensure_ascii=False) + "\n", encoding="utf-8", newline="\n")
    lines.append(status_line("TOTAL", [clause for _, clause in entries]))
    return [*lines, "top remainder patterns (remainders, airports, pattern):", *remainder_lines(entries)]


# --- command ----------------------------------------------------------------------------------


def extract_volume(volume: str, cycle: str, metafile: Metafile, cache_dir: Path, out_dir: Path) -> list[str]:
    """Download, extract and segment one volume; write its JSON and return its summary lines."""
    pdf_names = metafile.pdfs_by_volume.get(volume, [])
    if len(pdf_names) != 1:
        raise SystemExit(f"{volume}: expected one TAKEOFF MINIMUMS pdf in the metafile, found {pdf_names}")
    pdf = fetch(f"{DTPP_URL}/{cycle}/{pdf_names[0]}", cache_dir / cycle / pdf_names[0])
    records = segment_lines(extract_pdf_lines(pdf), metafile.icao_by_ident)
    document = {"cycle": cycle, "volume": volume, "source_pdf": pdf_names[0], "airports": records}
    out = out_dir / cycle / f"{volume}.json"
    out.parent.mkdir(parents=True, exist_ok=True)
    out.write_text(json.dumps(document, indent=2, ensure_ascii=False) + "\n", encoding="utf-8", newline="\n")
    unsplit = [record["ident"] for record in records if is_unsplit(record)]
    summary = (
        f"{volume}: {len(records)} airports, "
        f"{sum(1 for r in records if r['sections']['departure_procedure'])} with a departure procedure, "
        f"{sum(1 for r in records if r['referral'])} referrals, "
        f"{sum(len(clauses) for r in records for clauses in r['departure_by_runway'].values())} runway clauses, "
        f"{len(unsplit)} unsplit"
    )
    return [summary, *(f"  unsplit {ident}" for ident in unsplit)]


def main(argv: Sequence[str] | None = None) -> None:
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    commands = parser.add_subparsers(dest="command", required=True)
    extract = commands.add_parser("extract", help="download, extract and segment the takeoff-minimums text")
    extract.add_argument("--volumes", nargs="+", required=True, help='d-TPP volumes, e.g. "SW-2 SW-4"')
    extract.add_argument("--cycle", help="d-TPP cycle YYNN; default: the current edition")
    extract.add_argument("--cache-dir", type=Path, default=Path(".tmp/odp"))
    extract.add_argument("--out", type=Path, required=True)
    parse = commands.add_parser("parse", help="parse the extracted runway clauses into coded legs")
    parse.add_argument("--in", dest="in_dir", type=Path, required=True, help="the extractor's cycle directory, e.g. <out>/2612")
    parse.add_argument("--out", type=Path, required=True)
    export = commands.add_parser("export", help="export the parsed clauses into the ARTCC Odps sidecars")
    export.add_argument("--legs", type=Path, required=True, help="the parse command's cycle directory, e.g. <out>/2612")
    export.add_argument("--artcc", action="append", required=True, help="an ARTCC to export, e.g. ZOA; repeat for more")
    export.add_argument("--cache-dir", type=Path, default=Path(".tmp/odp"))
    export.add_argument("--out", type=Path, required=True, help="the ARTCCs data root, e.g. src/Yaat.Sim/Data/ARTCCs")
    args = parser.parse_args(argv)
    if args.command == "export":
        import odp_export  # noqa: PLC0415  (only here: the module tests load this file without tools/odp on sys.path)

        print("\n".join(odp_export.export_command(args.legs, args.artcc, args.cache_dir, args.out)))
        return
    if args.command == "parse":
        print("\n".join(parse_command(args.in_dir, args.out)))
        return
    cycle = args.cycle or resolve_cycle(args.cache_dir)
    metafile = parse_metafile(fetch(f"{DTPP_URL}/{cycle}/xml_data/{METAFILE}", args.cache_dir / cycle / METAFILE))
    for volume in args.volumes:
        print("\n".join(extract_volume(volume, cycle, metafile, args.cache_dir, args.out)))


if __name__ == "__main__":
    main()
