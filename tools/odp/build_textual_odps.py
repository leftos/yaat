# /// script
# requires-python = ">=3.13"
# dependencies = ["pdfplumber==0.11.11"]
# ///
"""Download the FAA d-TPP takeoff-minimums PDFs for a cycle and segment their text per airport.

    uv run tools/odp/build_textual_odps.py extract --volumes SW-2 SW-4 [--cycle 2612] [--cache-dir .tmp/odp] --out <dir>

Each volume's {VOL}TO.PDF holds the IFR takeoff minimums, textual obstacle departure procedures and
diverse vector areas of every airport in the volume. The output is one JSON per volume with one
record per airport, its sections, and its DEPARTURE PROCEDURE text split by runway.
"""

from __future__ import annotations

import argparse
import json
import re
import urllib.error
import urllib.request
import xml.etree.ElementTree as ET
from collections.abc import Iterable, Sequence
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
AMDT_RE = re.compile(r"^(?:AMDT|ORIG|\d{2}[A-Z]{3}\d{2}\b)")
TAKEOFF = r"TAK(?:E-?)?OFF"  # the volumes also spell it TAKE-OFF and TAKOFF
SECTION_RE = re.compile(
    rf"^(?P<head>{TAKEOFF} OBSTACLE NOTES?|{TAKEOFF} MIN[A-Z]*|DEPA[A-Z]* PROCEDURES?|VCOA|DIVERSE VECTOR AREA \(RADAR VECTORS\))\s*:\s*(?P<rest>.*)$"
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
RUNWAY = r"\d{1,2}[LRC]?(?:/[LRC])*\b"
CLAUSE_RE = re.compile(rf"(?:^|(?<=[.\u2026;:])\s+)(?P<head>All (?:Rwys|[Rr]unways)|Rwys?\s+(?P<list>{RUNWAY}(?:\s*(?:,|and|&)\s*{RUNWAY})*))\s*,?")
RUNWAY_RE = re.compile(r"(?P<num>\d{1,2})(?P<sides>[LRC]?(?:/[LRC])*)")
TAIL_RE = re.compile(
    r"(?:(?<=\s)|^)(?:\u2026|\.\.\.)(?=\S)"  # an ellipsis opening a word: "…all aircraft"
    r"|(?:(?<=\u2026)|(?<=\.\.\.))(?:\u2026|\.\.\.)"  # the second of a doubled ellipsis: "thence……climb"
    r"|(?:(?<=[Tt]hence\u2026)|(?<=[Tt]hence\.\.\.))\s+(?=[A-Z])"  # a sentence after the last "thence…"
    r"|(?<=[.\u2026])\s+(?=All aircraft\b)"
)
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
    by_runway: dict[str, str]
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
    except (OSError, ValueError, KeyError, IndexError):
        cycle = airac_cycle(date.today())  # noqa: DTZ011 - the FAA cycle is a calendar date, not an instant
        metafile = fetch(f"{DTPP_URL}/{cycle}/xml_data/{METAFILE}", cache_dir / cycle / METAFILE)
        return ET.parse(metafile).getroot().get("cycle") or cycle


@dataclass(frozen=True)
class Metafile:
    """What the extractor needs from the d-TPP metafile."""

    icao_by_ident: dict[str, str]
    pdfs_by_volume: dict[str, list[str]]


def parse_metafile(path: Path) -> Metafile:
    """Map apt_ident to icao_ident ("" where the metafile has none), and each volume to its TAKEOFF MINIMUMS pdf names."""
    icao: dict[str, str] = {}
    pdfs: dict[str, set[str]] = {}
    for city in ET.parse(path).getroot().iter("city_name"):
        volume = city.get("volume", "")
        for airport in city.iter("airport_name"):
            icao[airport.get("apt_ident", "")] = airport.get("icao_ident", "")
            for record in airport.iter("record"):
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
        if continued:
            self.current = self.airports.get(airport.ident)
            return
        self.current = self.airports.setdefault(airport.ident, airport)
        self.section = self.block = None
        self.expect_amdt = False

    def _line(self, line: Line) -> None:
        if self.current is None or CONT_LINE_RE.match(line.text):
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
            text = section["rest"]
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
    if not tail:
        return clauses
    targets = [text.endswith(ELLIPSIS_END) for _, text in clauses]
    if not any(targets):
        targets = [True] * len(clauses)
    return [(keys, f"{text} {tail}" if target else text) for (keys, text), target in zip(clauses, targets, strict=True)]


def split_departure(text: str) -> DepartureSplit:
    """Split DEPARTURE PROCEDURE text into runway clauses (keys "30", "28R", "ALL"), a referral, and leftover text."""
    if not text:
        return DepartureSplit(None, {}, "")
    referrals = REFERRALS_RE.match(text)
    if referrals is None:
        return _split_clauses(text)
    names = "; ".join(QUALIFIER_RE.sub("", match["name"]) for match in REFERRAL_RE.finditer(referrals.group()))
    rest = text[referrals.end() :].strip()
    split = _split_clauses(rest) if rest else DepartureSplit(None, {}, "")
    return DepartureSplit(names, split.by_runway, split.general)


def _split_clauses(text: str) -> DepartureSplit:
    if not CLAUSE_RE.search(text):
        return DepartureSplit(None, {"ALL": text}, text)
    last_start = list(CLAUSE_RE.finditer(text))[-1].end()
    tail_match = TAIL_RE.search(text, last_start)  # a shared tail follows the last runway clause
    body, tail = (text[: tail_match.start()], text[tail_match.start() :].strip()) if tail_match else (text, "")
    starts = list(CLAUSE_RE.finditer(body))
    clauses = []
    for start, following in zip(starts, [*starts[1:], None], strict=True):
        end = following.start() if following else len(body)
        clauses.append((_runway_keys(start["head"], start["list"]), body[start.start() : end].strip()))
    general = body[: starts[0].start()].strip()
    by_runway: dict[str, str] = {"ALL": general} if general else {}
    for keys, clause in _attach_tail(clauses, tail):
        for key in keys:
            by_runway[key] = f"{by_runway[key]} {clause}" if key in by_runway else clause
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
        f"{sum(len(r['departure_by_runway']) for r in records)} runway clauses, "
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
    args = parser.parse_args(argv)
    cycle = args.cycle or resolve_cycle(args.cache_dir)
    metafile = parse_metafile(fetch(f"{DTPP_URL}/{cycle}/xml_data/{METAFILE}", args.cache_dir / cycle / METAFILE))
    for volume in args.volumes:
        print("\n".join(extract_volume(volume, cycle, metafile, args.cache_dir, args.out)))


if __name__ == "__main__":
    main()
