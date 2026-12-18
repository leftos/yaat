#!/usr/bin/env python3
# /// script
# requires-python = ">=3.13"
# dependencies = ["pdfplumber==0.11.11"]
# ///
"""Report whether the committed textual ODPs are behind the current FAA d-TPP edition.

The committed cycle is the `cycle` field of every file under `src/Yaat.Sim/Data/ARTCCs/*/Odps/*.json`,
which must all agree. It is compared with the edition the FAA APRA dtpp info API reports as current
(the extractor's own `resolve_cycle`), and the answer is one line on stdout and the exit code:

    0   in sync, or the newer FAA cycle was already declined
    10  the FAA's current edition is newer than the committed cycle (run the refresh)
    2   something could not be read or fetched

`--decline <YYNN> --state <json>` records a declined cycle under `odpCycleDeclined` in the caller's
state file, keeping every other key there, so the next run stays quiet until a still newer cycle appears.

Usage:
    uv run tools/odp-cycle-status.py
    uv run tools/odp-cycle-status.py --state <json>
    uv run tools/odp-cycle-status.py --decline <YYNN> --state <json>
"""

from __future__ import annotations

import argparse
import json
import os
import sys
import tempfile
import xml.etree.ElementTree as ET
from collections.abc import Sequence
from pathlib import Path

import airac

sys.path.insert(0, str(Path(__file__).resolve().parent / "odp"))

import build_textual_odps as odps

DEFAULT_ARTCCS = Path("src/Yaat.Sim/Data/ARTCCs")
CACHE_DIR = Path(".tmp/odp")
ODPS_GLOB = "*/Odps/*.json"
DECLINED_KEY = "odpCycleDeclined"
JSON_INDENT = 2
EXIT_IN_SYNC = 0
EXIT_BEHIND = 10
EXIT_ERROR = 2


class CycleStatusError(Exception):
    """A failure reported as `odp-cycle: error: ...` with exit 2."""


def read_json(path: Path) -> dict:
    """Read a JSON object from `path`.

    Args:
        path: The file to read.

    Returns:
        The parsed JSON object.

    Raises:
        CycleStatusError: If the file cannot be read, is not JSON, or is not a JSON object.
    """
    try:
        payload = json.loads(path.read_text(encoding="utf-8"))
    except OSError as exc:
        raise CycleStatusError(f"{path}: {exc.strerror or exc}") from exc
    except json.JSONDecodeError as exc:
        raise CycleStatusError(f"{path}: not valid JSON ({exc})") from exc
    if not isinstance(payload, dict):
        raise CycleStatusError(f"{path}: expected a JSON object")
    return payload


def write_json_atomic(path: Path, payload: dict) -> None:
    """Write `payload` to `path` as indented JSON with an LF ending, replacing it atomically.

    Args:
        path: The file to write.
        payload: The JSON object to store.

    Raises:
        OSError: If the directory or the file cannot be written.
    """
    path.parent.mkdir(parents=True, exist_ok=True)
    handle, temp_name = tempfile.mkstemp(dir=path.parent, prefix=f".{path.name}.", suffix=".tmp")
    try:
        with os.fdopen(handle, "w", encoding="utf-8", newline="\n") as stream:
            json.dump(payload, stream, indent=JSON_INDENT)
            stream.write("\n")
        Path(temp_name).replace(path)
    except OSError:
        Path(temp_name).unlink(missing_ok=True)
        raise


def _cycle_of(path: Path) -> str:
    """Return the cycle one committed Odps file records.

    Args:
        path: An Odps sidecar file.

    Returns:
        The file's cycle field.

    Raises:
        CycleStatusError: If the file cannot be read or has no cycle string.
    """
    value = read_json(path).get("cycle")
    if not isinstance(value, str):
        raise CycleStatusError(f"{path}: no cycle")
    return value


def read_committed_cycle(artccs_dir: Path) -> str:
    """Return the cycle every committed Odps file agrees on.

    Args:
        artccs_dir: The ARTCCs data root holding the ARTCC folders.

    Returns:
        The committed cycle id, e.g. `"2612"`.

    Raises:
        CycleStatusError: If no Odps file exists, one cannot be read or lacks a cycle, or the files disagree.
    """
    paths = sorted(artccs_dir.glob(ODPS_GLOB))
    if not paths:
        raise CycleStatusError(f"no committed ODP files under {artccs_dir}")
    first_path = paths[0]
    first_cycle = _cycle_of(first_path)
    for path in paths[1:]:
        cycle = _cycle_of(path)
        if cycle != first_cycle:
            raise CycleStatusError(f"the committed ODPs disagree: {first_path} says cycle {first_cycle}, {path} says cycle {cycle}")
    return first_cycle


def current_faa_cycle() -> str:
    """Return the d-TPP cycle the FAA APRA dtpp info API reports as current.

    Returns:
        The current edition's cycle, e.g. `"2612"`.

    Raises:
        CycleStatusError: If the API cannot be reached and no cycle could be resolved, or its reply is malformed.
    """
    try:
        return odps.resolve_cycle(CACHE_DIR)
    except (OSError, ValueError, KeyError, IndexError, ET.ParseError) as exc:
        raise CycleStatusError(f"could not resolve the FAA current edition: {exc}") from exc
    except (AttributeError, TypeError) as exc:
        raise CycleStatusError(f"the FAA APRA dtpp info API answered with a malformed current edition: {exc}") from exc


def read_declined(state_path: Path | None) -> str | None:
    """Return the cycle a previous run declined, or None when there is no state or no declined cycle.

    Args:
        state_path: The caller's state file, or None when none was given.

    Returns:
        The declined cycle id, if there is one.

    Raises:
        CycleStatusError: If the file exists but cannot be read as a JSON object.
    """
    if state_path is None or not state_path.exists():
        return None
    declined = read_json(state_path).get(DECLINED_KEY)
    return declined if isinstance(declined, str) else None


def decline_cycle(cycle_id: str, state_path: Path) -> int:
    """Record `cycle_id` as declined in the state file, keeping every other key.

    Args:
        cycle_id: The cycle the owner declined.
        state_path: The caller's state file; created when missing.

    Returns:
        The exit code for a quiet run.

    Raises:
        ValueError: If `cycle_id` is not exactly four ASCII digits.
        CycleStatusError: If the state file exists but cannot be read.
    """
    airac.cycle_index(cycle_id)
    payload = read_json(state_path) if state_path.exists() else {}
    payload[DECLINED_KEY] = cycle_id
    write_json_atomic(state_path, payload)
    print(f"odp-cycle: declined AIRAC {cycle_id}; asking again only for a newer cycle")
    return EXIT_IN_SYNC


def _report(committed: str, current: str, declined: str | None) -> int:
    if airac.cycle_index(committed) >= airac.cycle_index(current):
        print(f"odp-cycle: in sync (committed {committed}, FAA current {current})")
        return EXIT_IN_SYNC
    if declined is not None and airac.cycle_index(current) <= airac.cycle_index(declined):
        print(f"odp-cycle: FAA current {current} is newer than committed {committed} but was declined; ODPs stay at {committed}")
        return EXIT_IN_SYNC
    print(f"odp-cycle: committed {committed}, FAA current {current}: run uv run tools/odp/refresh_odps.py")
    return EXIT_BEHIND


def _parse_args(argv: Sequence[str] | None) -> argparse.Namespace:
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("--state", type=Path, default=None, help="JSON state file that remembers a declined cycle")
    parser.add_argument("--decline", metavar="YYNN", default=None, help="record that this d-TPP cycle was declined")
    parser.add_argument("--artccs", type=Path, default=DEFAULT_ARTCCS, help="directory holding the ARTCC folders")
    args = parser.parse_args(argv)
    if args.decline is not None and args.state is None:
        parser.error("--decline requires --state")
    return args


def _run(args: argparse.Namespace) -> int:
    if args.decline is not None:
        return decline_cycle(args.decline, args.state)
    committed = read_committed_cycle(args.artccs)
    current = current_faa_cycle()
    return _report(committed, current, read_declined(args.state))


def main(argv: Sequence[str] | None = None) -> int:
    """Run the check, or the decline, and return the exit code."""
    args = _parse_args(argv)
    try:
        return _run(args)
    except CycleStatusError as exc:
        print(f"odp-cycle: error: {exc}", file=sys.stderr)
        return EXIT_ERROR
    except OSError as exc:
        print(f"odp-cycle: error: cannot write {args.state}: {exc}", file=sys.stderr)
        return EXIT_ERROR
    except ValueError as exc:
        print(f"odp-cycle: error: {exc}", file=sys.stderr)
        return EXIT_ERROR


if __name__ == "__main__":
    sys.exit(main())
