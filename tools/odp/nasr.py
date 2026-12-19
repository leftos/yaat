"""Readers for the FAA 28-day NASR subscription CSVs the ODP export needs.

The export takes four facts from NASR: the ARTCC responsible for an airport (`APT_BASE.csv`), the airway
segments that leave a fix with their minimum altitudes (`AWY_SEG_ALT.csv`), the computer code of an
obstacle departure named by a "Use NAME DEPARTURE" referral (`DP_BASE.csv`), and the positions of airports,
navaids (`NAV_BASE.csv`) and fixes (`FIX_BASE.csv`). The CSV zip for an AIRAC cycle is
downloaded once into the cache directory and reused.
"""

from __future__ import annotations

import csv
import io
import math
import shutil
import urllib.request
import zipfile
from collections.abc import Iterable, Iterator, Sequence
from dataclasses import dataclass
from datetime import date, timedelta
from pathlib import Path

NASR_URL = "https://nfdc.faa.gov/webContent/28DaySub/extra/{name}"
USER_AGENT = "Mozilla/5.0 (Windows NT 10.0; Win64; x64)"  # nfdc answers 503 to the default urllib agent
HTTP_TIMEOUT = 300
AIRAC_EPOCH = date(2025, 1, 23)  # AIRAC 2501
CYCLE_DAYS = 28
CYCLE_ID_LENGTH = 4
TABLES = ("APT_BASE.csv", "APT_RWY_END.csv", "AWY_SEG_ALT.csv", "DP_BASE.csv", "NAV_BASE.csv", "FIX_BASE.csv")
COMPASS = {"N": 0, "NE": 45, "E": 90, "SE": 135, "S": 180, "SW": 225, "W": 270, "NW": 315}
FULL_CIRCLE = 360
QUARTER_CIRCLE = 90
APOSTROPHES = str.maketrans({"\u2019": "'", "\u2018": "'"})
Position = tuple[float, float]  # latitude, longitude in decimal degrees
Located = tuple[Position, str, float | None]  # a position, its NAV_TYPE ("" for airports and fixes), magnetic variation
VOR_FAMILY = frozenset({"VOR", "VORTAC", "VOR/DME", "TACAN"})  # the navaids that have radials


def cycle_date(cycle: str) -> date:
    """The effective date of an AIRAC cycle given as YYNN.

    Args:
        cycle: The cycle id, e.g. "2612".

    Returns:
        The date the cycle takes effect (2612 is 26 Nov 2026).
    """
    if len(cycle) != CYCLE_ID_LENGTH or not cycle.isdigit():
        raise ValueError(f"{cycle}: not an AIRAC cycle (YYNN)")
    year, number = 2000 + int(cycle[:2]), int(cycle[2:])
    day = AIRAC_EPOCH
    while day.year < year:
        day += timedelta(days=CYCLE_DAYS)
    effective = day + timedelta(days=CYCLE_DAYS * (number - 1))
    if day.year != year or effective.year != year or number < 1:
        raise ValueError(f"{cycle}: no such AIRAC cycle")
    return effective


def zip_name(cycle: str) -> str:
    """The NASR CSV zip name for a cycle, e.g. "26_Nov_2026_CSV.zip" for 2612."""
    return cycle_date(cycle).strftime("%d_%b_%Y_CSV.zip")


def fetch_zip(cycle: str, cache_dir: Path) -> Path:
    """Download the cycle's NASR CSV zip into `{cache_dir}/{cycle}/` unless it is already there.

    Args:
        cycle: The AIRAC cycle, YYNN.
        cache_dir: The cache root shared with the extract command.

    Returns:
        The path of the cached zip.
    """
    name = zip_name(cycle)
    dest = cache_dir / cycle / name
    if dest.exists():
        return dest
    dest.parent.mkdir(parents=True, exist_ok=True)
    request = urllib.request.Request(NASR_URL.format(name=name), headers={"User-Agent": USER_AGENT})
    partial = dest.with_suffix(".part")
    with urllib.request.urlopen(request, timeout=HTTP_TIMEOUT) as response, partial.open("wb") as out:
        shutil.copyfileobj(response, out)
    partial.replace(dest)
    return dest


def _rows(source: Path, table: str) -> Iterator[dict[str, str]]:
    if source.is_dir():
        with (source / table).open(encoding="utf-8", errors="replace", newline="") as handle:
            yield from csv.DictReader(handle)
        return
    with zipfile.ZipFile(source) as archive, archive.open(table) as raw:
        yield from csv.DictReader(io.TextIOWrapper(raw, encoding="utf-8", errors="replace", newline=""))


def _variation(row: dict[str, str], hemis_key: str) -> float | None:
    """The row's magnetic variation in degrees, east positive; None when blank or with no E/W hemisphere."""
    text, hemis = (row.get("MAG_VARN") or "").strip(), (row.get(hemis_key) or "").strip().upper()
    if not text or hemis not in {"E", "W"}:
        return None
    return -float(text) if hemis == "W" else float(text)


def _positions(rows: Iterable[dict[str, str]], key: str, hemis_key: str) -> dict[str, list[Located]]:
    positions: dict[str, list[Located]] = {}
    for row in rows:
        latitude, longitude = row["LAT_DECIMAL"].strip(), row["LONG_DECIMAL"].strip()
        if latitude and longitude:
            variation = _variation(row, hemis_key)
            positions.setdefault(row[key].strip(), []).append(((float(latitude), float(longitude)), (row.get("NAV_TYPE") or "").strip(), variation))
    return positions


def _runway_key(runway: str) -> str:
    return runway.strip().upper().lstrip("0")  # NASR's "08L" is the clause's "8L"


def _alignments(rows: Iterable[dict[str, str]]) -> dict[tuple[str, str], float]:
    """Each runway end's true alignment by (ARPT_ID, runway end without leading zeros); a blank alignment is left out."""
    return {
        (row["ARPT_ID"].strip(), _runway_key(row["RWY_END_ID"])): float(row["TRUE_ALIGNMENT"])
        for row in rows
        if (row.get("TRUE_ALIGNMENT") or "").strip()
    }


def _nearest_row(rows: Sequence[Located], near: Position) -> Located | None:
    scale = math.cos(math.radians(near[0]))  # a degree of longitude is shorter than one of latitude
    return min(rows, key=lambda row: (row[0][0] - near[0]) ** 2 + ((row[0][1] - near[1]) * scale) ** 2, default=None)


def _nearest(rows: Sequence[Located], near: Position) -> Position | None:
    nearest = _nearest_row(rows, near)
    return None if nearest is None else nearest[0]


def _radial_sources(rows: Sequence[Located]) -> list[Located]:
    return [row for row in rows if row[1] in VOR_FAMILY]


def _feet(text: str) -> int | None:
    text = text.strip()
    return int(float(text)) if text else None


def _bearing(direction: str) -> int | None:
    """The bearing of a NASR direction such as "W BND" or "NE BND"; None when blank or unreadable."""
    word = direction.split(maxsplit=1)[0] if direction.strip() else ""
    return COMPASS.get(word.upper())


def _within_quarter(course: float | None, direction: str) -> bool:
    """True when the course is unknown, the direction is blank or unreadable, or it is within 90 degrees of the course."""
    bearing = _bearing(direction)
    if (bearing is None) or (course is None):
        return True
    diff = abs(course - bearing) % FULL_CIRCLE
    return min(diff, FULL_CIRCLE - diff) <= QUARTER_CIRCLE


@dataclass(frozen=True)
class Segment:
    """An airway segment flown away from a fix, with the minimums for that direction."""

    airway: str
    toward: str
    mea: int | None
    mca: int | None
    moca: int | None
    course: float | None

    def record(self) -> dict[str, object]:
        """The segment as the Odps JSON writes it (the course is only for direction matching and ordering)."""
        return {"airway": self.airway, "toward": self.toward, "mea": self.mea, "mca": self.mca, "moca": self.moca}


def _directional(pairs: list[tuple[int | None, str]], course: float | None) -> int | None:
    """The value of (value, direction) pairs for the course flown.

    The first pair is taken when no direction is set; with directions, the higher of those within 90 degrees of the
    course (or of all, when the course is unknown or none is within 90 degrees).
    """
    present = [(value, direction) for value, direction in pairs if value is not None]
    if not present:
        return None
    if all(_bearing(direction) is None for _, direction in present):
        return present[0][0]
    matching = [value for value, direction in present if _within_quarter(course, direction)]
    return max(matching or [value for value, _ in present])


def _mea(row: dict[str, str], course: float | None) -> int | None:
    """The MEA in the direction flown, by each value's `_DIR`; the GPS MEA stands in where only that is published (T routes)."""
    mea = _directional(
        [(_feet(row["MIN_ENROUTE_ALT"]), row["MIN_ENROUTE_ALT_DIR"]), (_feet(row["MIN_ENROUTE_ALT_OPPOSITE"]), row["MIN_ENROUTE_ALT_OPPOSITE_DIR"])],
        course,
    )
    if mea is not None:
        return mea
    return _directional(
        [
            (_feet(row["GPS_MIN_ENROUTE_ALT"]), row["GPS_MIN_ENROUTE_ALT_DIR"]),
            (_feet(row["GPS_MIN_ENROUTE_ALT_OPPOSITE"]), row["GPS_MEA_OPPOSITE_DIR"]),
        ],
        course,
    )


def _crossings(row: dict[str, str]) -> list[tuple[int, str]]:
    return [
        (value, direction)
        for value, direction in (
            (_feet(row["MIN_CROSS_ALT"]), row["MIN_CROSS_ALT_DIR"]),
            (_feet(row["MIN_CROSS_ALT_OPPOSITE"]), row["MIN_CROSS_ALT_OPPOSITE_DIR"]),
        )
        if value is not None
    ]


def _course(text: str) -> float | None:
    text = text.strip()
    return float(text) if text else None


def _leaving(row: dict[str, str], fix: str) -> tuple[str, float | None] | None:
    """(toward, course) for flying this row's segment away from the fix; None when it does not touch it or is an airway gap."""
    if row["AWY_SEG_GAP_FLAG"].strip() == "Y":
        return None
    start, end = row["FROM_POINT"].strip(), row["TO_POINT"].strip()
    if start == fix and end:
        return end, _course(row["MAG_COURSE"])
    if end == fix and start:
        return start, _course(row["OPP_MAG_COURSE"])
    return None


def _order(segment: Segment) -> tuple[object, ...]:
    """The full sort key, None before any value."""
    numbers = (segment.mea, segment.mca, segment.moca, segment.course)
    return (segment.airway, segment.toward, *((value is not None, value or 0) for value in numbers))


class Nasr:
    """The NASR facts the export reads, loaded from a CSV zip or a directory of CSVs."""

    def __init__(self, source: Path) -> None:
        """Read the tables from a NASR CSV zip or a directory holding them.

        Args:
            source: The zip, or a directory with the files TABLES names.
        """
        airports = list(_rows(source, "APT_BASE.csv"))
        self._artcc = {row["ARPT_ID"].strip(): row["RESP_ARTCC_ID"].strip() for row in airports}
        self._icao = {row["ICAO_ID"].strip(): row["ARPT_ID"].strip() for row in airports if row["ICAO_ID"].strip()}
        self._airports = _positions(airports, "ARPT_ID", "MAG_HEMIS")
        self._alignments = _alignments(_rows(source, "APT_RWY_END.csv"))
        self._navaids = _positions(_rows(source, "NAV_BASE.csv"), "NAV_ID", "MAG_VARN_HEMIS")
        self._fixes = _positions(_rows(source, "FIX_BASE.csv"), "FIX_ID", "MAG_VARN_HEMIS")
        self.artccs = frozenset(artcc for artcc in self._artcc.values() if artcc)
        self._segments = list(_rows(source, "AWY_SEG_ALT.csv"))
        self._departures = list(_rows(source, "DP_BASE.csv"))

    def artcc_of(self, ident: str) -> str | None:
        """The ARTCC responsible for an airport, by FAA ident (or ICAO id); None when NASR does not list it."""
        return self._artcc.get(ident) or self._artcc.get(self._icao.get(ident, ""))

    def airport_position(self, ident: str) -> Position | None:
        """An airport's reference point, by FAA ident (or ICAO id); None when NASR does not list it."""
        positions = self._airports.get(ident) or self._airports.get(self._icao.get(ident, ""))
        return positions[0][0] if positions else None

    def runway_heading(self, ident: str, runway: str) -> float | None:
        """A runway end's magnetic heading: its APT_RWY_END TRUE_ALIGNMENT less the airport's APT_BASE magnetic variation.

        Args:
            ident: The airport's FAA ident (or ICAO id), e.g. "RYA".
            runway: The runway end, e.g. "17" or "8L"; a leading zero is ignored.

        Returns:
            The heading in degrees, 0 to 360; None when NASR lacks the runway end's alignment or the airport's variation.
        """
        airport = ident if ident in self._airports else self._icao.get(ident, ident)
        true = self._alignments.get((airport, _runway_key(runway)))
        positions = self._airports.get(airport)
        variation = positions[0][2] if positions else None
        if (true is None) or (variation is None):
            return None
        return (true - variation) % 360

    def navaid_position(self, ident: str, near: Position) -> Position | None:
        """The position of the VOR, VORTAC, VOR/DME or TACAN a radial is read from; of several, the one nearest `near`.

        A VOT, NDB or marker sharing the ident never answers: none of them has radials.

        Args:
            ident: The navaid ident, e.g. "PXN".
            near: The position that picks among several rows, the departure airport's.

        Returns:
            The position, or None.
        """
        return _nearest(_radial_sources(self._navaids.get(ident, [])), near)

    def navaid_variation(self, ident: str, near: Position) -> float | None:
        """The magnetic variation (degrees, east positive) of the VOR-family navaid `near` picks among several; None when blank.

        Args:
            ident: The navaid ident, e.g. "PXN".
            near: The position that picks among several rows, the departure airport's.

        Returns:
            The signed variation, or None when NASR gives none.
        """
        row = _nearest_row(_radial_sources(self._navaids.get(ident, [])), near)
        return None if row is None else row[2]

    def fix_position(self, ident: str, near: Position) -> Position | None:
        """A fix's position, or a navaid's when no fix has the ident; of several rows, the one nearest `near`.

        Of navaid rows, a VOR-family one wins over a VOT, NDB or marker sharing the ident.

        Args:
            ident: The fix or navaid ident, e.g. "MENDO" or "SNS".
            near: The position that picks among several rows, the departure airport's.

        Returns:
            The position, or None when NASR has neither.
        """
        navaids = self._navaids.get(ident, [])
        return _nearest(self._fixes.get(ident) or _radial_sources(navaids) or navaids, near)

    def segments_at(self, fix: str) -> list[Segment]:
        """Every airway segment that leaves the fix, with its MEA, MCA at the fix and MOCA for that direction.

        An MCA applies when the row of the same airway names the fix as its crossing point and its direction
        is within 90 degrees of the segment's course. An absent MCA means none is published.

        Args:
            fix: The fix or navaid ident.

        Returns:
            The segments sorted by airway, the point they lead toward, then their values.
        """
        crossings: dict[str, list[tuple[int, str]]] = {}
        for row in self._segments:
            if row["MIN_CROSS_ALT_NAV_PT"].strip() == fix:
                crossings.setdefault(row["AWY_ID"].strip(), []).extend(_crossings(row))
        segments = set()
        for row in self._segments:
            leaving = _leaving(row, fix)
            if leaving is None:
                continue
            toward, course = leaving
            airway = row["AWY_ID"].strip()
            mcas = [value for value, direction in crossings.get(airway, []) if _within_quarter(course, direction)]
            segments.add(Segment(airway, toward, _mea(row, course), max(mcas, default=None), _feet(row["MIN_OBSTN_CLNC_ALT"]), course))
        return sorted(segments, key=_order)

    def sid_id(self, name: str, airport: str) -> str | None:
        """The SID id of the departure a referral names at an airport.

        The name matches DP_NAME, or DP_NAME and AMENDMENT_NO ("BINAL TWO"), spaces removed, case ignored and
        typographic apostrophes read as plain ones.

        Args:
            name: The referral name, e.g. "BACHS" or "SPARKS".
            airport: The airport's FAA ident.

        Returns:
            The computer code's procedure part ("BACHS2"), or None when no row or several codes match.
        """
        wanted = _name_key(name)
        codes = {
            row["DP_COMPUTER_CODE"].strip().split(".")[0]
            for row in self._departures
            if wanted in {_name_key(row["DP_NAME"]), _name_key(f"{row['DP_NAME']} {row['AMENDMENT_NO']}")} and airport in row["SERVED_ARPT"].split()
        }
        return next(iter(codes)) if len(codes) == 1 else None


def _name_key(name: str) -> str:
    return "".join(name.translate(APOSTROPHES).split()).upper()
