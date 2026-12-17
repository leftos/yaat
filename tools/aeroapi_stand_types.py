"""Build a stand-to-aircraft-types table for an airport from FlightAware AeroAPI.

  pull  --airport KSFO --days 10 --cache-dir <dir> [--max-pages N]
        Fetch the airport's departures and arrivals (one result set per request) into <dir>, at most
        10 requests a minute. Resumable: a page already on disk is not fetched again.
  table --airport KSFO --cache-dir <dir> --out <path>
        Count aircraft types per gate (departures' gate_origin, arrivals' gate_destination) from the cache.

The API key is read from the FLIGHTAWARE_API_KEY environment variable only and is never printed or saved.
"""

from __future__ import annotations

import argparse
import http.client
import json
import os
import sys
import time
import urllib.error
import urllib.parse
import urllib.request
from collections import Counter
from collections.abc import Iterable
from datetime import UTC, datetime, timedelta
from pathlib import Path
from typing import Any

API_BASE = "https://aeroapi.flightaware.com/aeroapi"
KEY_VARIABLE = "FLIGHTAWARE_API_KEY"
KINDS = ("departures", "arrivals")
GATE_FIELD = {"departures": "gate_origin", "arrivals": "gate_destination"}
MAX_DAYS = 10
# The cursor repeats the first request's start, and one kind's full pull takes about 50 minutes,
# so the start sits an hour inside the 10-day limit to stay valid on the last page.
START_SLACK = timedelta(hours=1)
REQUEST_SPACING_S = 6.5
RATE_LIMIT_WAIT_S = 60.0
RATE_LIMIT_RETRIES = 3
RETRYABLE_STATUSES = frozenset({429, 500, 502, 503, 504})
PRINTABLE_ASCII = range(0x20, 0x7F)
EXIT_FAILURE = 2


class PullError(Exception):
    """A request that failed for good; the message names the status and the page, never the headers."""


class Fetcher:
    """Issues GET requests to AeroAPI, keeping at most 10 request starts in any 60 s window."""

    def __init__(self, api_key: str) -> None:
        self._api_key = api_key
        self._last_start: float | None = None

    def _wait_for_slot(self) -> None:
        if self._last_start is not None:
            remaining = REQUEST_SPACING_S - (time.monotonic() - self._last_start)
            if remaining > 0:
                time.sleep(remaining)
        self._last_start = time.monotonic()

    def get(self, url: str, page_name: str) -> bytes:
        for attempt in range(RATE_LIMIT_RETRIES + 1):
            self._wait_for_slot()
            request = urllib.request.Request(url, headers={"x-apikey": self._api_key, "Accept": "application/json"})
            try:
                with urllib.request.urlopen(request, timeout=60) as response:
                    return response.read()
            except urllib.error.HTTPError as error:
                progress, failure = _http_failure(error, url, page_name)
            except (urllib.error.URLError, http.client.HTTPException, OSError, ValueError) as error:
                message = f"{type(error).__name__} for {page_name}"
                progress, failure = message, message
            if attempt == RATE_LIMIT_RETRIES:
                raise PullError(failure) from None
            print(f"{progress}; waiting {RATE_LIMIT_WAIT_S:.0f} s", flush=True)
            time.sleep(RATE_LIMIT_WAIT_S)
        raise AssertionError("retry loop exited without a result")


def _http_failure(error: urllib.error.HTTPError, url: str, page_name: str) -> tuple[str, str]:
    if error.code not in RETRYABLE_STATUSES:
        raise PullError(f"HTTP {error.code} for {_request_path(url)} ({page_name})") from None
    progress = f"HTTP {error.code} for {page_name}"
    failure = f"HTTP {error.code} for {_request_path(url)} ({page_name}) after {RATE_LIMIT_RETRIES} retries"
    return progress, failure


def _request_path(url: str) -> str:
    parts = urllib.parse.urlsplit(url)
    return parts.path + (f"?{parts.query}" if parts.query else "")


def _iso_utc(moment: datetime) -> str:
    return moment.astimezone(UTC).strftime("%Y-%m-%dT%H:%M:%SZ")


def first_page_url(airport: str, kind: str, days: int, now: datetime) -> str:
    start = now - timedelta(days=days) + START_SLACK
    query = urllib.parse.urlencode({"start": _iso_utc(start), "end": _iso_utc(now), "max_pages": 1})
    return f"{API_BASE}/airports/{urllib.parse.quote(airport)}/flights/{kind}?{query}"


def page_path(cache_dir: Path, airport: str, kind: str, number: int) -> Path:
    return cache_dir / f"{airport}-{kind}-{number:04d}.json"


def _next_url(page: dict[str, Any]) -> str | None:
    links = page.get("links") or {}
    cursor = links.get("next")
    if not cursor:
        return None
    return cursor if cursor.startswith("http") else API_BASE + cursor


def _parse_page(body: bytes, page_name: str) -> dict[str, Any]:
    try:
        return json.loads(body)
    except (json.JSONDecodeError, UnicodeDecodeError):
        raise PullError(f"invalid JSON for {page_name}") from None


def pull_kind(fetcher: Fetcher, args: argparse.Namespace, kind: str, now: datetime) -> None:
    url: str | None = first_page_url(args.airport, kind, args.days, now)
    number = 0
    while url is not None and (args.max_pages is None or number < args.max_pages):
        number += 1
        path = page_path(Path(args.cache_dir), args.airport, kind, number)
        cached = path.exists()
        if cached:
            page = json.loads(path.read_text(encoding="utf-8"))
        else:
            body = fetcher.get(url, path.name)
            page = _parse_page(body, path.name)
            path.write_bytes(body)
        flights = len(page.get(kind) or [])
        print(f"{kind} page {number}: {flights} flights{' (cached)' if cached else ''}", flush=True)
        url = _next_url(page)


def _printable_ascii(value: str) -> bool:
    return all(ord(character) in PRINTABLE_ASCII for character in value)


def run_pull(args: argparse.Namespace) -> int:
    api_key = (os.environ.get(KEY_VARIABLE) or "").strip()
    if not api_key:
        print(f"{KEY_VARIABLE} is not set", file=sys.stderr)
        return EXIT_FAILURE
    if not _printable_ascii(api_key):
        print(f"{KEY_VARIABLE} is not a valid key", file=sys.stderr)
        return EXIT_FAILURE
    cache_dir = Path(args.cache_dir)
    cache_dir.mkdir(parents=True, exist_ok=True)
    fetcher = Fetcher(api_key)
    try:
        for kind in KINDS:
            pull_kind(fetcher, args, kind, datetime.now(UTC).replace(microsecond=0))
    except PullError as error:
        print(str(error), file=sys.stderr)
        return EXIT_FAILURE
    return 0


def load_cached_pages(cache_dir: Path, airport: str) -> list[tuple[str, dict[str, Any]]]:
    pages: list[tuple[str, dict[str, Any]]] = []
    for kind in KINDS:
        for path in sorted(cache_dir.glob(f"{airport}-{kind}-*.json")):
            pages.append((kind, json.loads(path.read_text(encoding="utf-8"))))
    return pages


def _usable(flight: dict[str, Any], kind: str) -> tuple[str, str] | None:
    gate = (flight.get(GATE_FIELD[kind]) or "").strip().upper()
    aircraft_type = (flight.get("aircraft_type") or "").strip()
    if not gate or not aircraft_type:
        return None
    return gate, aircraft_type


def _sorted_gates(counts: dict[str, Counter[str]]) -> dict[str, dict[str, int]]:
    return {gate: dict(sorted(counts[gate].items(), key=lambda item: (-item[1], item[0]))) for gate in sorted(counts)}


def build_table(pages: Iterable[tuple[str, dict[str, Any]]], airport: str) -> dict[str, Any]:
    counts: dict[str, Counter[str]] = {}
    seen: set[str] = set()
    times: list[str] = []
    for kind, page in pages:
        for flight in page.get(kind) or []:
            used = _usable(flight, kind)
            if used is None or flight.get("fa_flight_id") in seen:
                continue
            seen.add(flight.get("fa_flight_id"))
            gate, aircraft_type = used
            counts.setdefault(gate, Counter())[aircraft_type] += 1
            times.extend(t for t in (flight.get("actual_off"), flight.get("actual_on")) if t)
    return {
        "airport": airport,
        "source": "FlightAware AeroAPI",
        "from": min(times, default=None),
        "to": max(times, default=None),
        "flights": len(seen),
        "gates": _sorted_gates(counts),
    }


def run_table(args: argparse.Namespace) -> int:
    table = build_table(load_cached_pages(Path(args.cache_dir), args.airport), args.airport)
    out = Path(args.out)
    out.parent.mkdir(parents=True, exist_ok=True)
    with out.open("w", encoding="utf-8", newline="\n") as handle:
        handle.write(json.dumps(table, indent=2) + "\n")
    print(f"{out}: {table['flights']} flights, {len(table['gates'])} gates")
    return 0


def _days(value: str) -> int:
    days = int(value)
    if not 1 <= days <= MAX_DAYS:
        raise argparse.ArgumentTypeError(f"must be 1 to {MAX_DAYS} (AeroAPI serves at most {MAX_DAYS} days back)")
    return days


def _positive(value: str) -> int:
    number = int(value)
    if number < 1:
        raise argparse.ArgumentTypeError("must be at least 1")
    return number


def parse_args(argv: list[str] | None) -> argparse.Namespace:
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    commands = parser.add_subparsers(dest="command", required=True)
    pull = commands.add_parser("pull", help="fetch departures and arrivals pages into the cache")
    pull.add_argument("--airport", required=True)
    pull.add_argument("--days", type=_days, default=MAX_DAYS)
    pull.add_argument("--cache-dir", required=True)
    pull.add_argument("--max-pages", type=_positive, default=None, help="stop after this many pages of each kind")
    table = commands.add_parser("table", help="count aircraft types per gate from the cache")
    table.add_argument("--airport", required=True)
    table.add_argument("--cache-dir", required=True)
    table.add_argument("--out", required=True)
    return parser.parse_args(argv)


def main(argv: list[str] | None = None) -> int:
    args = parse_args(argv)
    if args.command == "pull":
        return run_pull(args)
    return run_table(args)


if __name__ == "__main__":
    sys.exit(main())
