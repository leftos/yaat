#!/usr/bin/env python3
"""Inspect, extract, install, and validate YAAT v4 bug bundles.

Usage:
    python tools/bug_bundle.py <subcommand> [args] [flags]

Subcommands:
    info      Manifest summary + aircraft callsigns at t=0.
    snapshot  Dump snapshot nearest to --at <seconds> (optionally filtered by --callsign).
    track     Time-series of aircraft state across all snapshots. Columns chosen
              with --fields (keys or presets: default/nav/vert/pos/proc/full);
              --json always emits every field.
    actions   List recorded user actions chronologically.
    terminal-log  Room broadcast terminal log (commands, responses, SAY, warnings, chat);
                  filter by --callsign / --kind / --from / --to, dump as --json, or burn
                  --srt SubRip captions (--hold, --offset) for a replay video.
    bookmarks  Timeline bookmarks and FLAG notes by time: time, callsign, name, creator, the AI's reason.
    history   Per-callsign chronological events: commands + phase / route / target / approach changes.
    phases    Per-callsign phase-transition timeline (subset of history).
    phase-state  Per-callsign current-phase DTO over time: its type and fields, one block per change.
    commands  Actions filtered to one recipient callsign.
    scenario  Decompress scenario.json.br.
    weather   Print weather.json (if present).
    layouts   List ground layout airport IDs, or dump one with --airport / all with --all.
              Pass --geojson to list/dump original airport GeoJSON entries instead.
    logs      Extract every bundled *.log (client, rotated client, server) to .tmp/ (or --out-dir).
    install   Copy bundle into tests/Yaat.Sim.Tests/TestData/ with issue{N}-{desc}-... naming.
              Either a local path, or --issue N to fetch the attachment from a GitHub issue.
              Then runs yaat-server's Yaat.RecordingUpgrader on it (snapshot schema +
              retired-canonical rewrite, in place) when the sibling checkout exists.
    trim      Drop snapshots past --max-seconds (or keep first --max-snapshots, or keep only
              the first snapshot and the one a restore at each --keep-at T1,T2,... time reads) to shrink
              the bundle. Actions/scenario/logs preserved. Edits in place unless --out.
    validate  Check manifest schema and verify every declared entry decompresses.

V4 bundle layout (ZIP at root):
    manifest.json               plain JSON (metadata + snapshot index)
    scenario.json.br            Brotli-compressed scenario JSON
    actions.json.br             Brotli-compressed user actions list
    terminal-log.json.br        Brotli-compressed broadcast terminal log (optional; HasTerminalLog in manifest)
    bookmarks.json              plain JSON (optional; the room's timeline bookmarks and flags, not in the manifest)
    snapshots/NNN.json.br       one Brotli-compressed snapshot per index
    layouts/<airport>.json.br   deduplicated ground layouts (optional)
    airport-geojson/<airport>.geojson.br
                                original airport GeoJSON sources (optional)
    weather.json                plain JSON (optional; HasWeather in manifest)
    artcc-config.json.br        Brotli-compressed ARTCC config (optional; HasArtccConfig in manifest)
    scenario-sidecar.json.br    Brotli-compressed scenario sidecar a Test in Room room ran on (optional; no manifest
                                flag, the entry's presence says it; without it the room ran on the bundled sidecar)
    yaat-client.log             plain text (bug bundles only)
    yaat-client.N.log           plain text, the client's previous sessions (N=1 newest; bug bundles only)
    yaat-server.log             plain text (bug bundles only, whenever the client was in a room, local or remote server)
    server.json                 {"url": ...}, the server URL the client dialled; a host other than the official
                                server's or loopback is written as {server} (bug bundles only, when connected)

Legacy bug bundles contain a nested `recording.yaat-recording.zip` with the same
inner layout and logs at the outer root; this script handles both.

Requires: brotli (pip install brotli). Manifest/log/weather work without it,
but scenario/actions/terminal-log/snapshots/layouts/airport-geojson need brotli to decompress.
"""

from __future__ import annotations

import argparse
import base64
import binascii
import io
import json
import re
import shutil
import subprocess
import sys
import urllib.parse
import urllib.request
import zipfile
from collections.abc import Iterator
from datetime import datetime, timedelta
from pathlib import Path
from typing import Any, Self

try:
    import brotli  # type: ignore  # optional dependency; every reader path goes through _require_brotli
except ImportError:
    brotli = None

# Everything a bundle read can raise: zip/IO failures, malformed JSON or UTF-8,
# a missing archive entry, and a corrupt Brotli stream.
_BUNDLE_READ_ERRORS: tuple[type[Exception], ...] = (OSError, ValueError, KeyError, zipfile.BadZipFile)
if brotli is not None:
    _BUNDLE_READ_ERRORS += (brotli.error,)

REPO_ROOT = Path(__file__).resolve().parent.parent
TESTDATA_DIR = REPO_ROOT / "tests" / "Yaat.Sim.Tests" / "TestData"
DEFAULT_TMP = REPO_ROOT / ".tmp"


def _require_brotli() -> Any:
    """Return the brotli module, exiting with a hint when it isn't installed."""
    if brotli is None:
        print(
            "error: this action needs the 'brotli' package.\n       install with: pip install brotli",
            file=sys.stderr,
        )
        sys.exit(2)
    return brotli


# ---------------------------------------------------------------------------
# BundleReader
# ---------------------------------------------------------------------------


class BundleReader:
    """Reads a v4 bug bundle, a v4 recording archive, or a legacy bug bundle
    with a nested recording.yaat-recording.zip. Exposes manifest + entry I/O.

    Logs (yaat-client.log, yaat-server.log) always come from the outer bundle
    when the recording is nested; all other entries come from the archive
    holding manifest.json.
    """

    def __init__(self, path: Path) -> None:
        self.path = path
        self._outer = zipfile.ZipFile(path)
        self._inner: zipfile.ZipFile | None = None
        self._inner_buf: io.BytesIO | None = None

        outer_names = set(self._outer.namelist())
        if "manifest.json" in outer_names:
            self._archive: zipfile.ZipFile = self._outer
            self._log_source: zipfile.ZipFile = self._outer
        else:
            nested = next(
                (n for n in outer_names if n.endswith("recording.yaat-recording.zip")),
                None,
            )
            if nested is None:
                raise ValueError(f"Not a recognized v4 bundle: {path}\nTop-level entries: {sorted(outer_names)[:10]}")
            self._inner_buf = io.BytesIO(self._outer.read(nested))
            self._inner = zipfile.ZipFile(self._inner_buf)
            self._archive = self._inner
            self._log_source = self._outer

        self._manifest: dict[str, Any] | None = None

    def close(self) -> None:
        if self._inner is not None:
            self._inner.close()
        if self._inner_buf is not None:
            self._inner_buf.close()
        self._outer.close()

    def __enter__(self) -> Self:
        return self

    def __exit__(self, *_: object) -> None:
        self.close()

    @property
    def manifest(self) -> dict[str, Any]:
        if self._manifest is None:
            raw = self._archive.read("manifest.json")
            self._manifest = json.loads(raw.decode("utf-8"))
        return self._manifest

    @property
    def archive_entries(self) -> list[str]:
        return self._archive.namelist()

    @property
    def log_entries(self) -> list[str]:
        return [n for n in self._log_source.namelist() if n.endswith(".log")]

    def server_url(self) -> str | None:
        """The URL in the client-written `server.json` at the bundle's outer root, or None when the bundle has none.

        Raises:
            ValueError: `server.json` is not valid UTF-8 JSON, or not a JSON object.
        """
        if "server.json" not in self._log_source.namelist():
            return None
        parsed = json.loads(self._log_source.read("server.json").decode("utf-8"))
        if not isinstance(parsed, dict):
            raise ValueError("server.json is not a JSON object")
        url = parsed.get("url")
        return url if isinstance(url, str) and url else None

    def read_plain(self, name: str, *, from_logs: bool = False) -> bytes:
        src = self._log_source if from_logs else self._archive
        return src.read(name)

    def read_brotli_text(self, name: str) -> str:
        decompress = _require_brotli().decompress
        compressed = self._archive.read(name)
        return decompress(compressed).decode("utf-8")

    def find_nearest_snapshot_index(self, target_seconds: float) -> int | None:
        """Largest index where Snapshots[i].ElapsedSeconds <= target_seconds, or None.
        Mirrors RecordingArchive.FindNearestSnapshotIndex (binary search)."""
        snaps = self.manifest.get("Snapshots") or []
        if not snaps:
            return None
        lo, hi, result = 0, len(snaps) - 1, -1
        while lo <= hi:
            mid = lo + (hi - lo) // 2
            if snaps[mid]["ElapsedSeconds"] <= target_seconds:
                result = mid
                lo = mid + 1
            else:
                hi = mid - 1
        return result if result >= 0 else None

    def read_snapshot(self, index: int) -> dict[str, Any]:
        return json.loads(self.read_brotli_text(f"snapshots/{index:03d}.json.br"))

    def read_scenario(self) -> str:
        return self.read_brotli_text("scenario.json.br")

    def read_actions(self) -> list[dict[str, Any]]:
        return json.loads(self.read_brotli_text("actions.json.br"))

    def read_terminal_log(self) -> list[dict[str, Any]] | None:
        """The room's broadcast terminal log (commands, responses, SAY, warnings, chat), or None
        when the archive carries none — manifest ``HasTerminalLog`` false, or the entry absent."""
        if not self.manifest.get("HasTerminalLog"):
            return None
        if "terminal-log.json.br" not in self.archive_entries:
            return None
        return json.loads(self.read_brotli_text("terminal-log.json.br"))

    def read_bookmarks(self) -> list[dict[str, Any]] | None:
        """The room's timeline bookmarks and flags by time, or None when the archive carries no ``bookmarks.json``."""
        if "bookmarks.json" not in self.archive_entries:
            return None
        bookmarks = json.loads(self.read_plain("bookmarks.json").decode("utf-8")).get("Bookmarks") or []
        return sorted(bookmarks, key=lambda b: b["TimeSeconds"])

    def read_weather(self) -> str | None:
        if not self.manifest.get("HasWeather"):
            return None
        if "weather.json" not in self.archive_entries:
            return None
        return self.read_plain("weather.json").decode("utf-8")

    def read_artcc_config(self) -> str | None:
        if not self.manifest.get("HasArtccConfig"):
            return None
        if "artcc-config.json.br" not in self.archive_entries:
            return None
        return self.read_brotli_text("artcc-config.json.br")

    def read_scenario_sidecar(self) -> str | None:
        """The scenario sidecar text a Test in Room recording ran on, or None (the room ran on the bundled sidecar)."""
        if "scenario-sidecar.json.br" not in self.archive_entries:
            return None
        return self.read_brotli_text("scenario-sidecar.json.br")

    def read_layout(self, airport_id: str) -> str:
        return self.read_brotli_text(f"layouts/{airport_id}.json.br")

    def read_airport_geojson(self, airport_id: str) -> str:
        return self.read_brotli_text(f"airport-geojson/{airport_id}.geojson.br")


# ---------------------------------------------------------------------------
# Output helper
# ---------------------------------------------------------------------------


def force_utf8_stdio() -> None:
    """Make stdout/stderr UTF-8 so bundle content with non-ASCII characters
    (e.g. the U+2713 check mark in preset commands, or unicode in routes and
    remarks) doesn't crash on Windows' legacy cp1252 console. The
    ``backslashreplace`` error handler is a fallback for the rare stream that
    cannot switch to UTF-8."""
    for stream in (sys.stdout, sys.stderr):
        reconfigure = getattr(stream, "reconfigure", None)
        if reconfigure is not None:
            reconfigure(encoding="utf-8", errors="backslashreplace")


def write_output(text: str, out_path: Path | None) -> None:
    if out_path is None:
        sys.stdout.write(text)
        if not text.endswith("\n"):
            sys.stdout.write("\n")
    else:
        out_path.parent.mkdir(parents=True, exist_ok=True)
        with out_path.open("w", encoding="utf-8", newline="\n") as fp:
            fp.write(text)
        print(f"wrote {out_path}", file=sys.stderr)


def pretty_json(text: str) -> str:
    """Re-serialize a JSON string with indent=2 for greppability.

    Bundle entries (scenario, weather, artcc-config, layouts) come out of
    Brotli decompression as whatever the server wrote — usually one giant line.
    Falls back to the original text if the payload isn't valid JSON.
    """
    try:
        return json.dumps(json.loads(text), indent=2, ensure_ascii=False)
    except (json.JSONDecodeError, ValueError):
        return text


def write_bytes_output(data: bytes, out_path: Path) -> None:
    out_path.parent.mkdir(parents=True, exist_ok=True)
    with out_path.open("wb") as fp:
        fp.write(data)
    print(f"wrote {out_path} ({len(data):,} bytes)", file=sys.stderr)


# ---------------------------------------------------------------------------
# Subcommand: info
# ---------------------------------------------------------------------------


def _aircraft_callsigns_at_t0(reader: BundleReader) -> list[str]:
    snaps = reader.manifest.get("Snapshots") or []
    if not snaps:
        return []
    snap = reader.read_snapshot(0)
    aircraft = snap.get("Aircraft") or []
    return [ac.get("Callsign") for ac in aircraft if ac.get("Callsign")]


def _server_label(reader: BundleReader) -> str:
    """The exporting server: the manifest's ServerName, else the host of server.json's URL (the URL itself when it has
    no scheme), else (unknown)."""
    name = reader.manifest.get("ServerName")
    if name:
        return str(name)
    try:
        url = reader.server_url()
    except ValueError:
        return "(unreadable server.json)"
    if not url:
        return "(unknown)"
    return urllib.parse.urlsplit(url).hostname or url


def cmd_info(args: argparse.Namespace) -> int:
    with BundleReader(args.bundle) as reader:
        m = reader.manifest
        logs = reader.log_entries
        layouts = m.get("LayoutAirportIds") or []
        airport_geojsons = m.get("AirportGeoJsonIds") or []
        bookmark_count = len(reader.read_bookmarks() or [])
        try:
            callsigns = _aircraft_callsigns_at_t0(reader)
        except _BUNDLE_READ_ERRORS as e:
            callsigns = []
            callsign_err = str(e)
        else:
            callsign_err = ""

        if args.json:
            payload = {
                "path": str(args.bundle),
                "manifest": m,
                "logs": logs,
                "layouts": layouts,
                "airport_geojsons": airport_geojsons,
                "bookmarks": bookmark_count,
                "aircraft_callsigns_t0": callsigns,
            }
            if callsign_err:
                payload["aircraft_error"] = callsign_err
            write_output(json.dumps(payload, indent=2), args.out)
            return 0

        lines: list[str] = []
        lines.append(f"Bundle: {args.bundle}")
        lines.append(f"  Version:             {m.get('Version')}")
        lines.append(f"  ClientVersion:       {m.get('ClientVersion')}")
        lines.append(f"  ClientBuildKind:     {m.get('ClientBuildKind')}")
        lines.append(f"  ServerVersion:       {m.get('ServerVersion')}  (Yaat.Sim — code that ran the sim)")
        lines.append(f"  Server:              {_server_label(reader)}")
        lines.append(f"  RngSeed:             {m.get('RngSeed')}")
        lines.append(f"  Duration:            {m.get('TotalElapsedSeconds')} s")
        lines.append(f"  Snapshots:           {len(m.get('Snapshots') or [])}")
        lines.append(f"  Actions:             {m.get('ActionCount')}")
        lines.append(f"  ARTCC:               {m.get('ArtccId')}")
        lines.append(f"  ScenarioName:        {m.get('ScenarioName')}")
        lines.append(f"  ScenarioId:          {m.get('ScenarioId')}")
        lines.append(f"  RecordedAtUtc:       {m.get('RecordedAtUtc')}")
        lines.append(f"  RecordedBy:          {m.get('RecordedBy')}")
        lines.append(f"  SessionStartUtc:     {m.get('SessionStartUtc') or '(pre-feature: replay anchors to the RecordedAtUtc day)'}")
        lines.append(f"  HasWeather:          {m.get('HasWeather')}")
        lines.append(f"  HasArtccConfig:      {m.get('HasArtccConfig', False)}")
        stored_sidecar = "scenario-sidecar.json.br" in reader.archive_entries
        lines.append(f"  ScenarioSidecar:     {'stored (Test in Room)' if stored_sidecar else '(none: the bundled sidecar)'}")
        lines.append(f"  HasTerminalLog:      {m.get('HasTerminalLog', False)}")
        lines.append(f"  Bookmarks:           {bookmark_count}")
        lines.append(f"  Layouts ({len(layouts)}):         {', '.join(layouts) if layouts else '(none)'}")
        lines.append(f"  Airport GeoJSON ({len(airport_geojsons)}): {', '.join(airport_geojsons) if airport_geojsons else '(none)'}")
        if "LayoutFormatVersion" in m:
            lines.append(f"  LayoutFormatVersion: {m.get('LayoutFormatVersion')}")
        missing_layouts = m.get("MissingLayoutAirportIds")
        if missing_layouts is not None:
            lines.append(f"  Missing-map airports ({len(missing_layouts)}): {', '.join(missing_layouts) if missing_layouts else '(none)'}")
        lines.append(f"  Logs ({len(logs)}):            {', '.join(logs) if logs else '(none)'}")
        if callsign_err:
            lines.append(f"  Aircraft at t=0:     <error: {callsign_err}>")
        else:
            lines.append(f"  Aircraft at t=0 ({len(callsigns)}): {', '.join(callsigns) if callsigns else '(none)'}")
        write_output("\n".join(lines), args.out)
    return 0


# ---------------------------------------------------------------------------
# Subcommand: snapshot
# ---------------------------------------------------------------------------


def cmd_snapshot(args: argparse.Namespace) -> int:
    with BundleReader(args.bundle) as reader:
        idx = reader.find_nearest_snapshot_index(args.at)
        if idx is None:
            print(
                f"error: no snapshot at or before t={args.at}s (bundle has {len(reader.manifest.get('Snapshots') or [])} snapshots)",
                file=sys.stderr,
            )
            return 1
        snap = reader.read_snapshot(idx)
        entry = reader.manifest["Snapshots"][idx]
        actual_t = entry["ElapsedSeconds"]

        if args.callsign:
            want = args.callsign.upper()
            matches = [ac for ac in (snap.get("Aircraft") or []) if (ac.get("Callsign") or "").upper() == want]
            if not matches:
                available = sorted({ac.get("Callsign") for ac in (snap.get("Aircraft") or []) if ac.get("Callsign")})
                print(
                    f"error: callsign '{args.callsign}' not in snapshot at t={actual_t}s.\n"
                    f"       available: {', '.join(available) if available else '(none)'}",
                    file=sys.stderr,
                )
                return 1
            payload = {
                "index": idx,
                "elapsed_seconds": actual_t,
                "action_index": entry["ActionIndex"],
                "callsign": args.callsign,
                "aircraft": matches[0],
            }
        else:
            payload = {
                "index": idx,
                "elapsed_seconds": actual_t,
                "action_index": entry["ActionIndex"],
                "snapshot": snap,
            }

        print(
            f"snapshot[{idx}] at t={actual_t}s (requested --at {args.at}s), action_index={entry['ActionIndex']}",
            file=sys.stderr,
        )
        write_output(json.dumps(payload, indent=2), args.out)
    return 0


# ---------------------------------------------------------------------------
# Subcommand: track
# ---------------------------------------------------------------------------


def _haversine_nm(lat1: float, lon1: float, lat2: float, lon2: float) -> float:
    import math

    lat1r, lon1r, lat2r, lon2r = map(math.radians, (lat1, lon1, lat2, lon2))
    dlat = lat2r - lat1r
    dlon = lon2r - lon1r
    a = math.sin(dlat / 2) ** 2 + math.cos(lat1r) * math.cos(lat2r) * math.sin(dlon / 2) ** 2
    return 2 * math.atan2(math.sqrt(a), math.sqrt(1 - a)) * 3440.065


def _phase_name(ac: dict[str, Any]) -> str:
    phases = (ac.get("Phases") or {}).get("Phases") or []
    idx = (ac.get("Phases") or {}).get("CurrentIndex")
    if not phases or idx is None or idx < 0 or idx >= len(phases):
        return "-"
    name = phases[idx].get("$type") or "-"
    return name.removesuffix("Phase") if name.endswith("Phase") else name


def _norm360(deg: float) -> float:
    return deg % 360.0


def _norm180(deg: float) -> float:
    """Wrap to (-180, 180]; used for off-nose / heading-delta fields."""
    return (deg + 180.0) % 360.0 - 180.0


def _bearing_deg(lat1: float, lon1: float, lat2: float, lon2: float) -> float:
    """Initial great-circle bearing (deg true) from point 1 to point 2."""
    import math

    p1, p2 = math.radians(lat1), math.radians(lat2)
    dlon = math.radians(lon2 - lon1)
    y = math.sin(dlon) * math.cos(p2)
    x = math.cos(p1) * math.sin(p2) - math.sin(p1) * math.cos(p2) * math.cos(dlon)
    return math.degrees(math.atan2(y, x)) % 360.0


def _targets(ac: dict[str, Any]) -> dict[str, Any]:
    return ac.get("Targets") or {}


def _position(ac: dict[str, Any]) -> dict[str, Any]:
    return ac.get("Position") or {}


def _procedure(ac: dict[str, Any]) -> dict[str, Any]:
    return ac.get("Procedure") or {}


def _mag_heading(ac: dict[str, Any]) -> float | None:
    """Magnetic heading = true heading - declination (matches TrueHeading.ToMagnetic)."""
    th = ac.get("TrueHeadingDeg")
    dec = ac.get("Declination")
    if not isinstance(th, (int, float)) or not isinstance(dec, (int, float)):
        return None
    return _norm360(th - dec)


def _turn_direction(ac: dict[str, Any]) -> str | None:
    """PreferredTurnDirection: 0=Left, 1=Right, null=shortest (per TurnDirection enum)."""
    v = _targets(ac).get("PreferredTurnDirection")
    if v is None:
        return None
    return {0: "L", 1: "R"}.get(v, str(v))


def _next_fix(ac: dict[str, Any]) -> dict[str, Any] | None:
    route = _targets(ac).get("NavigationRoute") or []
    return route[0] if route else None


def _next_fix_name(ac: dict[str, Any]) -> str | None:
    fix = _next_fix(ac)
    return fix.get("Name") if fix else None


def _off_nose(ac: dict[str, Any]) -> float | None:
    """Bearing to the next nav fix minus true heading, wrapped to (-180, 180].

    Negative => the fix is to the left of the nose, positive => to the right.
    Directly answers "is the aircraft turning toward or away from its next fix".
    """
    fix = _next_fix(ac)
    if not fix:
        return None
    fp = fix.get("Position") or {}
    pos = _position(ac)
    lat, lon = pos.get("Lat"), pos.get("Lon")
    flat, flon = fp.get("Lat"), fp.get("Lon")
    th = ac.get("TrueHeadingDeg")
    if lat is None or lon is None or flat is None or flon is None or th is None:
        return None
    return _norm180(_bearing_deg(lat, lon, flat, flon) - th)


# Field registry for `track`: key -> (header label, column width, float precision
# or None for strings, getter(ac) -> raw value). JSON output always emits every
# field; --fields only shapes which columns the text table shows.
_TRACK_FIELDS: dict[str, tuple[str, int, int | None, Any]] = {
    "phase": ("phase", 14, None, _phase_name),
    "alt": ("alt", 6, 0, lambda ac: ac.get("Altitude")),
    "vs": ("vs", 5, 0, lambda ac: ac.get("VerticalSpeed")),
    "ias": ("ias", 5, 1, lambda ac: ac.get("IndicatedAirspeed")),
    "hdg": ("hdg", 5, 1, lambda ac: ac.get("TrueHeadingDeg")),
    "mhdg": ("mhdg", 5, 1, _mag_heading),
    "trk": ("trk", 5, 1, lambda ac: ac.get("TrueTrackDeg")),
    "bank": ("bank", 5, 1, lambda ac: ac.get("BankAngle")),
    "thdg": ("thdg", 5, 1, lambda ac: _targets(ac).get("TargetTrueHeadingDeg")),
    "ahdg": ("ahdg", 5, 1, lambda ac: _targets(ac).get("AssignedMagneticHeadingDeg")),
    "turn": ("turn", 4, None, _turn_direction),
    "tgt_spd": ("tgt", 5, 1, lambda ac: _targets(ac).get("TargetSpeed")),
    "aspd": ("aspd", 5, 0, lambda ac: _targets(ac).get("AssignedSpeed")),
    "aalt": ("aAlt", 6, 0, lambda ac: _targets(ac).get("AssignedAltitude")),
    "talt": ("tAlt", 6, 0, lambda ac: _targets(ac).get("TargetAltitude")),
    "following": ("foll", 7, None, lambda ac: (ac.get("Approach") or {}).get("FollowingCallsign")),
    "lat": ("lat", 9, 4, lambda ac: _position(ac).get("Lat")),
    "lon": ("lon", 10, 4, lambda ac: _position(ac).get("Lon")),
    "nextfix": ("nextfix", 8, None, _next_fix_name),
    "offnose": ("offnose", 7, 1, _off_nose),
    "sid": ("sid", 7, None, lambda ac: _procedure(ac).get("ActiveSidId")),
    "star": ("star", 7, None, lambda ac: _procedure(ac).get("ActiveStarId")),
    "deprwy": ("depRwy", 6, None, lambda ac: _procedure(ac).get("DepartureRunway")),
}

_TRACK_PRESETS: dict[str, list[str]] = {
    "default": ["phase", "alt", "vs", "ias", "tgt_spd", "aalt", "following"],
    "nav": ["phase", "hdg", "mhdg", "trk", "bank", "thdg", "ahdg", "turn", "nextfix", "offnose"],
    "vert": ["phase", "alt", "vs", "ias", "aalt", "talt"],
    "pos": ["phase", "lat", "lon", "hdg", "trk"],
    "proc": ["phase", "sid", "star", "deprwy", "nextfix"],
    "full": [
        "phase",
        "alt",
        "vs",
        "ias",
        "hdg",
        "mhdg",
        "trk",
        "bank",
        "thdg",
        "ahdg",
        "turn",
        "tgt_spd",
        "aspd",
        "aalt",
        "talt",
        "nextfix",
        "offnose",
        "sid",
        "star",
        "deprwy",
        "following",
    ],
}
_TRACK_PRESETS["all"] = _TRACK_PRESETS["full"]


def _resolve_track_fields(spec: str) -> list[str]:
    """Expand a --fields spec (comma-separated presets and/or field keys) to an ordered list."""
    keys: list[str] = []
    for raw in spec.split(","):
        tok = raw.strip()
        if not tok:
            continue
        if tok in _TRACK_PRESETS:
            for k in _TRACK_PRESETS[tok]:
                if k not in keys:
                    keys.append(k)
        elif tok in _TRACK_FIELDS:
            if tok not in keys:
                keys.append(tok)
        else:
            raise ValueError(f"unknown track field or preset '{tok}'. presets: {', '.join(_TRACK_PRESETS)}; fields: {', '.join(_TRACK_FIELDS)}")
    return keys or list(_TRACK_PRESETS["default"])


def _fmt_track_cell(value: Any, width: int, prec: int | None) -> str:
    """Format one cell to the column width (numbers right-justified, strings left).

    Strings are padded to the width but never truncated, so long phase names and
    fix identifiers stay legible even if they overflow the column.
    """
    if value is None:
        return "-".rjust(width)
    if prec is not None and isinstance(value, (int, float)):
        return f"{value:{width}.{prec}f}"
    return str(value).ljust(width)


def cmd_track(args: argparse.Namespace) -> int:
    """Iterate all snapshots and emit a per-snapshot row per callsign.

    The text table columns are chosen with --fields (comma-separated field keys
    and/or presets: default, nav, vert, pos, proc, full). JSON output (--json)
    always includes every field regardless of --fields. When --pair is given,
    also prints the gap (nm) between the two callsigns and a running
    VfrFollowPhase-style runaway timer (seconds the gap has been strictly above
    the best-seen gap since follow started).
    """
    callsigns = [c.upper() for c in (args.callsigns or [])]
    if args.pair:
        callsigns = list({*callsigns, *[c.upper() for c in args.pair]})
    if not callsigns:
        print("error: supply at least one callsign (or --pair A B)", file=sys.stderr)
        return 2

    try:
        field_keys = _resolve_track_fields(args.fields)
    except ValueError as exc:
        print(f"error: {exc}", file=sys.stderr)
        return 2

    with BundleReader(args.bundle) as reader:
        snaps_meta = reader.manifest.get("Snapshots") or []
        if not snaps_meta:
            print("error: bundle has no snapshots", file=sys.stderr)
            return 1

        rows: list[dict[str, Any]] = []
        best_gap = float("inf")
        runaway_elapsed = 0.0
        prev_t: float | None = None
        prev_follow_cs: str | None = None

        for i in range(len(snaps_meta)):
            entry = snaps_meta[i]
            t = entry["ElapsedSeconds"]
            if args.start is not None and t < args.start:
                continue
            if args.end is not None and t > args.end:
                break
            snap = reader.read_snapshot(i)
            by_cs = {(ac.get("Callsign") or "").upper(): ac for ac in (snap.get("Aircraft") or [])}
            present = {cs: by_cs.get(cs) for cs in callsigns}

            row: dict[str, Any] = {"t": t, "index": i}
            for cs in callsigns:
                ac = present[cs]
                if ac is None:
                    row[cs] = None
                    continue
                # Store every field so --json is complete; the text table selects a subset.
                row[cs] = {key: getter(ac) for key, (_, _, _, getter) in _TRACK_FIELDS.items()}

            if args.pair:
                a_cs, b_cs = args.pair[0].upper(), args.pair[1].upper()
                a, b = present.get(a_cs), present.get(b_cs)
                if a is not None and b is not None:
                    a_pos = a.get("Position") or {}
                    b_pos = b.get("Position") or {}
                    gap = _haversine_nm(a_pos["Lat"], a_pos["Lon"], b_pos["Lat"], b_pos["Lon"])
                    row["gap_nm"] = gap
                    follow_cs = (a.get("Approach") or {}).get("FollowingCallsign")
                    if follow_cs != prev_follow_cs:
                        best_gap = float("inf")
                        runaway_elapsed = 0.0
                    if follow_cs == b_cs:
                        delta = (t - prev_t) if prev_t is not None else 1.0
                        if gap <= best_gap:
                            best_gap = gap
                            runaway_elapsed = 0.0
                        else:
                            runaway_elapsed += delta
                        row["best_gap"] = best_gap
                        row["runaway_s"] = runaway_elapsed
                    prev_follow_cs = follow_cs
                prev_t = t
            rows.append(row)

        if args.json:
            write_output(json.dumps(rows, indent=2), args.out)
            return 0

        # Text table: one column group per callsign, only the --fields subset.
        col_widths = {key: max(_TRACK_FIELDS[key][1], len(_TRACK_FIELDS[key][0])) for key in field_keys}
        prefix = len(callsigns) > 1
        lines: list[str] = []
        header_cols = ["t"]
        for cs in callsigns:
            for key in field_keys:
                label = _TRACK_FIELDS[key][0]
                name = f"{cs}.{label}" if prefix else label
                header_cols.append(name.ljust(col_widths[key]) if not prefix else name)
        if args.pair:
            header_cols.extend(["gap_nm", "best", "runaway_s"])
        lines.append(" | ".join(header_cols))
        lines.append("-+-".join("-" * max(6, len(c)) for c in header_cols))
        for row in rows:
            parts: list[str] = [f"{row['t']:4}"]
            for cs in callsigns:
                d = row.get(cs)
                for key in field_keys:
                    prec = _TRACK_FIELDS[key][2]
                    value = None if d is None else d.get(key)
                    parts.append(_fmt_track_cell(value, col_widths[key], prec))
            if args.pair:
                gap = row.get("gap_nm")
                bg = row.get("best_gap")
                ra = row.get("runaway_s")
                parts.append(f"{gap:6.3f}" if isinstance(gap, (int, float)) else "   -  ")
                parts.append(f"{bg:5.2f}" if isinstance(bg, (int, float)) and bg != float("inf") else "  -  ")
                parts.append(f"{ra:5.1f}" if isinstance(ra, (int, float)) else "  -  ")
            lines.append(" | ".join(parts))
        write_output("\n".join(lines), args.out)
    return 0


# ---------------------------------------------------------------------------
# Subcommand: proximity
# ---------------------------------------------------------------------------

_PROXIMITY_INTERPOLATION_STEPS = 10


def _proximity_eligible(ac: dict[str, Any], include_airborne: bool) -> tuple[float, float] | None:
    """The aircraft's (lat, lon) when it participates in the scan, else None."""
    if not include_airborne and not ac.get("IsOnGround"):
        return None
    pos = ac.get("Position") or {}
    lat, lon = pos.get("Lat"), pos.get("Lon")
    if lat is None or lon is None:
        return None
    return (lat, lon)


def cmd_proximity(args: argparse.Namespace) -> int:
    """All-pairs minimum-separation scan across the recording.

    Answers "did any two aircraft physically overlap or nearly collide?" in one
    pass, instead of guessing pairs for `track --pair`. For every pair of
    on-ground aircraft (--airborne includes everyone) it reports the closest
    approach in feet, when it happened, and each aircraft's phase and speed at
    that moment. Positions are linearly interpolated between adjacent snapshots
    so a fast transient pass-through can't hide between the ~5 s samples; a
    pair present in only a single snapshot is still measured exactly there.
    Rows sort by ascending gap — a genuine pass-through surfaces at the top
    with a near-zero minimum (aircraft physically touch below roughly the sum
    of their half-wingspans, ~35-100 ft depending on types).
    """
    callsign_filter = args.callsign.upper() if args.callsign else None

    with BundleReader(args.bundle) as reader:
        snaps_meta = reader.manifest.get("Snapshots") or []
        if not snaps_meta:
            print("error: bundle has no snapshots", file=sys.stderr)
            return 1

        # best[pair] = (gap_ft, t, phase_a, ias_a, phase_b, ias_b)
        best: dict[tuple[str, str], tuple[float, float, str, float, str, float]] = {}
        prev_t: float | None = None
        prev_positions: dict[str, tuple[float, float]] = {}
        prev_aircraft: dict[str, dict[str, Any]] = {}

        def record(pair: tuple[str, str], gap_ft: float, t: float, a: dict[str, Any], b: dict[str, Any]) -> None:
            if pair not in best or gap_ft < best[pair][0]:
                best[pair] = (gap_ft, t, _phase_name(a), a.get("IndicatedAirspeed") or 0.0, _phase_name(b), b.get("IndicatedAirspeed") or 0.0)

        for i in range(len(snaps_meta)):
            t = snaps_meta[i]["ElapsedSeconds"]
            if args.start is not None and t < args.start:
                continue
            if args.end is not None and t > args.end:
                break
            snap = reader.read_snapshot(i)
            aircraft = {(ac.get("Callsign") or "").upper(): ac for ac in (snap.get("Aircraft") or [])}
            positions = {cs: pos for cs, ac in aircraft.items() if (pos := _proximity_eligible(ac, args.airborne)) is not None}

            # Exact pass at this snapshot — covers pairs a despawn removes from the next one.
            callsigns = sorted(positions)
            for x in range(len(callsigns)):
                for y in range(x + 1, len(callsigns)):
                    a_cs, b_cs = callsigns[x], callsigns[y]
                    if callsign_filter is not None and callsign_filter not in (a_cs, b_cs):
                        continue
                    (a_lat, a_lon), (b_lat, b_lon) = positions[a_cs], positions[b_cs]
                    gap_ft = _haversine_nm(a_lat, a_lon, b_lat, b_lon) * 6076.12
                    record((a_cs, b_cs), gap_ft, t, aircraft[a_cs], aircraft[b_cs])

            # Interpolated pass over the interval from the previous snapshot.
            if prev_t is not None:
                common = sorted(positions.keys() & prev_positions.keys())
                for x in range(len(common)):
                    for y in range(x + 1, len(common)):
                        a_cs, b_cs = common[x], common[y]
                        if callsign_filter is not None and callsign_filter not in (a_cs, b_cs):
                            continue
                        pa0, pa1 = prev_positions[a_cs], positions[a_cs]
                        pb0, pb1 = prev_positions[b_cs], positions[b_cs]
                        for k in range(1, _PROXIMITY_INTERPOLATION_STEPS):
                            f = k / _PROXIMITY_INTERPOLATION_STEPS
                            a_lat, a_lon = pa0[0] + (pa1[0] - pa0[0]) * f, pa0[1] + (pa1[1] - pa0[1]) * f
                            b_lat, b_lon = pb0[0] + (pb1[0] - pb0[0]) * f, pb0[1] + (pb1[1] - pb0[1]) * f
                            gap_ft = _haversine_nm(a_lat, a_lon, b_lat, b_lon) * 6076.12
                            src_a = prev_aircraft[a_cs] if f < 0.5 else aircraft[a_cs]
                            src_b = prev_aircraft[b_cs] if f < 0.5 else aircraft[b_cs]
                            record((a_cs, b_cs), gap_ft, prev_t + (t - prev_t) * f, src_a, src_b)

            prev_t = t
            prev_positions = positions
            prev_aircraft = aircraft

        ranked = sorted(best.items(), key=lambda kv: kv[1][0])
        if args.max_gap_ft is not None:
            ranked = [r for r in ranked if r[1][0] <= args.max_gap_ft]
        if args.top is not None:
            ranked = ranked[: args.top]

        if args.json:
            payload = [
                {
                    "a": pair[0],
                    "b": pair[1],
                    "min_gap_ft": round(gap, 1),
                    "t": round(t, 1),
                    "a_phase": phase_a,
                    "a_ias": round(ias_a, 1),
                    "b_phase": phase_b,
                    "b_ias": round(ias_b, 1),
                }
                for pair, (gap, t, phase_a, ias_a, phase_b, ias_b) in ranked
            ]
            write_output(json.dumps(payload, indent=2), args.out)
            return 0

        if not ranked:
            write_output("no aircraft pairs matched the scan", args.out)
            return 0

        lines = [f"{'pair':<22} {'min_ft':>7} {'t':>7}  closest-approach state"]
        lines.append("-" * 78)
        for pair, (gap, t, phase_a, ias_a, phase_b, ias_b) in ranked:
            state = f"{pair[0]} {phase_a} @{ias_a:.0f}kt / {pair[1]} {phase_b} @{ias_b:.0f}kt"
            lines.append(f"{pair[0] + ' <-> ' + pair[1]:<22} {gap:7.0f} {t:7.1f}  {state}")
        write_output("\n".join(lines), args.out)
    return 0


# ---------------------------------------------------------------------------
# Subcommand: actions
# ---------------------------------------------------------------------------


def cmd_actions(args: argparse.Namespace) -> int:
    with BundleReader(args.bundle) as reader:
        actions = reader.read_actions()
        if args.json:
            write_output(json.dumps(actions, indent=2), args.out)
            return 0
        lines = []
        for a in actions:
            t = a.get("ElapsedSeconds", "?")
            kind = a.get("$type", "?")
            live = _format_live_traffic_action(a)
            if live is not None:
                lines.append(f"t={t:>7} {kind:<24} {a.get('Callsign', '?')} {live.split(' ', 1)[1]}")
                continue
            rest = {k: v for k, v in a.items() if k not in {"ElapsedSeconds", "$type"}}
            lines.append(f"t={t:>7} {kind:<24} {json.dumps(rest)}")
        write_output("\n".join(lines), args.out)
    return 0


# ---------------------------------------------------------------------------
# Subcommand: terminal-log
# ---------------------------------------------------------------------------

# The `--captions` preset drops the instructor-facing entries that would read as noise in a video:
# the controller's command echo, which is the Command kind (e.g. "CAINH") or the Strip kind for a
# flight-strip command (RoomEngine.BroadcastCommandResult), and the sim's response to it (Response), and
# an AI controller's reason for its command (Why). Matched case-insensitively against the entry's Kind.
CAPTION_EXCLUDED_KINDS = frozenset({"COMMAND", "RESPONSE", "STRIP", "WHY"})

# The solo-training notices ride the shared Warning kind, so the preset drops them by their text
# markers: TickProcessor.BroadcastSoloTrainingEvents writes "Solo {Severity}: {Description}" for
# every SoloTrainingEventSeverity.
CAPTION_EXCLUDED_TEXT_PREFIXES = ("Solo Coach: ", "Solo Warning: ", "Solo Safety: ")

# Caption timing reads at a fixed pace: a cue lasts clamp(words / CAPTION_WORDS_PER_SECOND,
# CAPTION_MIN_SECONDS, CAPTION_MAX_SECONDS), and an entry whose text repeats one kept within
# CAPTION_DEDUPE_SECONDS of sim time earlier is dropped (repeated ground calls).
CAPTION_WORDS_PER_SECOND = 2.5
CAPTION_MIN_SECONDS = 1.5
CAPTION_MAX_SECONDS = 6.0
CAPTION_DEDUPE_SECONDS = 30.0


def _filter_terminal_entries(
    entries: list[dict[str, Any]],
    callsigns: list[str] | None,
    kinds: list[str] | None,
    start: float | None,
    end: float | None,
) -> list[dict[str, Any]]:
    """Keep entries matching the callsign/kind sets (case-insensitive) within [start, end]."""
    wanted_callsigns = {c.upper() for c in callsigns} if callsigns else None
    wanted_kinds = {k.upper() for k in kinds} if kinds else None
    kept: list[dict[str, Any]] = []
    for entry in entries:
        if wanted_callsigns is not None and str(entry.get("Callsign") or "").upper() not in wanted_callsigns:
            continue
        if wanted_kinds is not None and str(entry.get("Kind") or "").upper() not in wanted_kinds:
            continue
        t = entry.get("ElapsedSeconds", 0)
        if (start is not None and t < start) or (end is not None and t > end):
            continue
        kept.append(entry)
    return kept


def _exclude_kinds(entries: list[dict[str, Any]], exclude_kinds: list[str] | None) -> list[dict[str, Any]]:
    """Drop entries whose Kind (case-insensitive) is in exclude_kinds."""
    if not exclude_kinds:
        return entries
    unwanted = {k.upper() for k in exclude_kinds}
    return [entry for entry in entries if str(entry.get("Kind") or "").upper() not in unwanted]


def _terminal_entry_text(entry: dict[str, Any]) -> str:
    message = entry.get("Message") or ""
    callsign = entry.get("Callsign") or ""
    return f"{callsign}: {message}" if callsign else message


def _caption_entries(entries: list[dict[str, Any]]) -> list[dict[str, Any]]:
    """The caption preset's entry set: the excluded kinds and the solo-training markers are dropped, and an
    entry whose text repeats one kept within CAPTION_DEDUPE_SECONDS of sim time earlier is dropped."""
    kept: list[dict[str, Any]] = []
    last_kept: dict[str, float] = {}
    for entry in entries:
        if str(entry.get("Kind") or "").upper() in CAPTION_EXCLUDED_KINDS:
            continue
        if str(entry.get("Message") or "").startswith(CAPTION_EXCLUDED_TEXT_PREFIXES):
            continue
        text = _terminal_entry_text(entry)
        elapsed = entry.get("ElapsedSeconds", 0.0)
        previous = last_kept.get(text)
        if previous is not None and elapsed - previous <= CAPTION_DEDUPE_SECONDS:
            continue
        last_kept[text] = elapsed
        kept.append(entry)
    return kept


def _caption_duration(text: str) -> float:
    """Reading-speed cue length: the text's word count over CAPTION_WORDS_PER_SECOND, clamped to the min and max."""
    return min(max(len(text.split()) / CAPTION_WORDS_PER_SECOND, CAPTION_MIN_SECONDS), CAPTION_MAX_SECONDS)


def _srt_timestamp(seconds: float) -> str:
    total_ms = max(0, round(seconds * 1000))
    hours, remainder = divmod(total_ms, 3_600_000)
    minutes, remainder = divmod(remainder, 60_000)
    secs, millis = divmod(remainder, 1000)
    return f"{hours:02d}:{minutes:02d}:{secs:02d},{millis:03d}"


def _format_srt(entries: list[dict[str, Any]], shift: float, hold: float, offset: float, captions: bool) -> str:
    """SubRip captions: cue i runs from its shifted start to the next cue's start (or its own length),
    whichever is earlier, and never shorter than one second. A cue's length is the caption hold, or
    with captions its reading-speed duration."""

    def cue_start(entry: dict[str, Any]) -> float:
        return entry.get("ElapsedSeconds", 0.0) - shift + offset

    cues: list[str] = []
    for i, entry in enumerate(entries):
        start = cue_start(entry)
        text = _terminal_entry_text(entry)
        length = _caption_duration(text) if captions else hold
        following = cue_start(entries[i + 1]) if i + 1 < len(entries) else start + length
        end = max(min(following, start + length), start + 1.0)
        cues.append(f"{i + 1}\n{_srt_timestamp(start)} --> {_srt_timestamp(end)}\n{text}")
    return "\n\n".join(cues)


def cmd_terminal_log(args: argparse.Namespace) -> int:
    with BundleReader(args.bundle) as reader:
        entries = reader.read_terminal_log()
        if entries is None:
            print(f"no terminal log in {args.bundle} (recorded before the feature)", file=sys.stderr)
            return 1

        matched = _filter_terminal_entries(entries, args.callsigns, args.kinds, args.from_seconds, args.to_seconds)
        matched = _exclude_kinds(matched, args.exclude_kinds)
        if args.captions:
            matched = _caption_entries(matched)

        if args.json:
            write_output(json.dumps(matched, indent=2), args.out)
        elif args.srt:
            write_output(_format_srt(matched, args.from_seconds or 0.0, args.hold, args.offset, args.captions), args.out)
        else:
            lines = [f"t={e.get('ElapsedSeconds', 0):.1f}  {e.get('Kind', '?')}  {e.get('Callsign', '')}  {e.get('Message', '')}" for e in matched]
            write_output("\n".join(lines), args.out)
    return 0


# ---------------------------------------------------------------------------
# Subcommand: bookmarks
# ---------------------------------------------------------------------------


def cmd_bookmarks(args: argparse.Namespace) -> int:
    with BundleReader(args.bundle) as reader:
        bookmarks = reader.read_bookmarks()
        if bookmarks is None:
            print(f"no bookmarks in {args.bundle}", file=sys.stderr)
            return 1

        if args.json:
            write_output(json.dumps(bookmarks, indent=2), args.out)
        else:
            lines = [
                f"t={b['TimeSeconds']:.1f}  {b.get('Callsign') or '-'}  {b.get('Name') or '(unnamed)'}  {b.get('CreatorInitials') or '-'}"
                + (f"  why: {b['Reason']}" if b.get("Reason") else "")
                for b in bookmarks
            ]
            write_output("\n".join(lines), args.out)
    return 0


# ---------------------------------------------------------------------------
# Subcommand: live-status
# ---------------------------------------------------------------------------


def cmd_live_status(args: argparse.Namespace) -> int:
    """Feed-health series (LiveTrafficStatus actions) and the real-world window behind a sim-time range.

    Each status carries the wall clock it was taken at, so ElapsedSeconds maps to UTC; with --callsign the
    window is narrowed to that shadow's observations (ObservedAtUtc on its samples) and the facility instance
    that produced them is listed, which is exactly what swim-slice.ps1 needs.
    """
    with BundleReader(args.bundle) as reader:
        actions = reader.read_actions()
        statuses = [a for a in actions if a.get("$type") == "LiveTrafficStatus"]
        if not statuses:
            print("no LiveTrafficStatus actions: live traffic was off, or the bundle predates status recording", file=sys.stderr)
            return 1
        if args.start is not None:
            statuses = [a for a in statuses if a.get("ElapsedSeconds", 0) >= args.start]
        if args.end is not None:
            statuses = [a for a in statuses if a.get("ElapsedSeconds", 0) <= args.end]

        anchors = [(a.get("ElapsedSeconds", 0), _parse_utc(a.get("WallUtc"))) for a in statuses]
        anchors = [(t, w) for t, w in anchors if w is not None]
        lines: list[str] = []
        if args.all:
            for a in statuses:
                lines.append(f"t={a.get('ElapsedSeconds', 0):>7} {_format_live_traffic_status(a)}")
        else:
            prev_key: tuple[Any, Any] | None = None
            for a in statuses:
                key = (a.get("Connected"), a.get("TracksInScope"))
                if key != prev_key:
                    lines.append(f"t={a.get('ElapsedSeconds', 0):>7} {_format_live_traffic_status(a)}")
                    prev_key = key
            lines.append(f"({len(statuses)} statuses; --all lists every one)")

        window_from: datetime | None = anchors[0][1] if anchors else None
        window_to: datetime | None = anchors[-1][1] if anchors else None
        instances: set[str] = set()
        if args.callsign:
            cs = args.callsign.upper()
            observed = []
            for a in actions:
                if a.get("$type") == "LiveTrafficSample" and (a.get("Callsign") or "").upper() == cs:
                    sample = a.get("Sample") or {}
                    if sample.get("Instance"):
                        instances.add(sample["Instance"])
                    at = _parse_utc(sample.get("ObservedAtUtc"))
                    if at is not None:
                        observed.append(at)
            if observed:
                window_from = min(observed).strftime("%H:%M:%S")
                window_to = max(observed).strftime("%H:%M:%S")
                via = ", ".join(sorted(instances))
                lines.append(f"{cs}: {len(observed)} samples observed {window_from}Z .. {window_to}Z via {via}")
            else:
                lines.append(f"{cs}: no samples with an observation time (older bundle?) — window from the status series")

        if window_from is not None and window_to is not None:
            pad_from = (window_from - timedelta(minutes=args.pad)).strftime("%Y-%m-%dT%H:%M:%SZ")
            pad_to = (window_to + timedelta(minutes=args.pad)).strftime("%Y-%m-%dT%H:%M:%SZ")
            facility = f" -Artcc <artcc> -Facility {sorted(instances)[0]}" if len(instances) == 1 else " -Artcc <artcc> [-Facility <id>]"
            lines.append(f"slice: .\\swim-slice.ps1 -From {pad_from} -To {pad_to}{facility}")
        write_output("\n".join(lines), args.out)
    return 0


# ---------------------------------------------------------------------------
# Subcommand: history / phases / commands
# ---------------------------------------------------------------------------


_PATTERN_ENTRY_KIND = {
    0: "Direct",
    1: "FortyFive",
    2: "Crosswind",
    3: "Upwind",
    4: "Base",
    5: "Final",
}


def _format_phase(phase: dict[str, Any]) -> str:
    """Render a single phase dict as 'Name { key=val, ... }'.

    Used by `history` / `phases` for verbose output. Compact single-name view
    in `cmd_track` continues to use `_phase_name`.
    """
    full = phase.get("$type") or "?"
    short = full.removesuffix("Phase") if full.endswith("Phase") else full
    extras: list[str] = []
    if full == "PatternEntryPhase":
        kind_idx = phase.get("Kind")
        kind_name = _PATTERN_ENTRY_KIND.get(kind_idx, str(kind_idx))
        extras.append(f"Kind={kind_name}")
        lat = phase.get("EntryLat")
        lon = phase.get("EntryLon")
        if isinstance(lat, (int, float)) and isinstance(lon, (int, float)):
            extras.append(f"Entry={lat:.4f}/{lon:.4f}")
        alt = phase.get("PatternAltitude")
        if isinstance(alt, (int, float)):
            extras.append(f"PatAlt={alt:.0f}")
    elif full == "FinalApproachPhase":
        fac = phase.get("FinalApproachCourseDeg")
        if isinstance(fac, (int, float)) and fac:
            extras.append(f"FAC={fac:.0f}")
        lat = phase.get("AnchorLat")
        lon = phase.get("AnchorLon")
        if isinstance(lat, (int, float)) and isinstance(lon, (int, float)):
            extras.append(f"Anchor={lat:.4f}/{lon:.4f}")
    elif full == "LandingPhase":
        rh = phase.get("RunwayHeadingDeg")
        if isinstance(rh, (int, float)) and rh:
            extras.append(f"RwyHdg={rh:.0f}")
    if extras:
        return f"{short} {{ {', '.join(extras)} }}"
    return short


def _phase_chain_signature(phases: dict[str, Any] | None) -> tuple[str, ...]:
    """Identity of a phase chain — the ordered list of phase $types."""
    if phases is None:
        return ()
    return tuple((p.get("$type") or "?") for p in (phases.get("Phases") or []))


def _phase_chain_str(phases: dict[str, Any] | None) -> str:
    """Render a PhaseList as 'A -> B -> [C] -> D' with [] marking the active phase."""
    if phases is None:
        return "(none)"
    plist = phases.get("Phases") or []
    if not plist:
        return "(none)"
    idx = phases.get("CurrentIndex")
    parts: list[str] = []
    for i, p in enumerate(plist):
        s = _format_phase(p)
        if i == idx:
            s = f"[{s}]"
        parts.append(s)
    return " -> ".join(parts)


def _route_names(targets: dict[str, Any] | None) -> list[str]:
    if not targets:
        return []
    return [(w.get("Name") or "?") for w in (targets.get("NavigationRoute") or [])]


def _route_str(names: list[str]) -> str:
    return "[" + ", ".join(names) + "]" if names else "[]"


_TGT_KEYS: tuple[tuple[str, str], ...] = (
    ("AssignedAltitude", "AssignedAlt"),
    ("AssignedSpeed", "AssignedSpd"),
    ("AssignedMagneticHeadingDeg", "AssignedMagHdg"),
)
_APPR_KEYS: tuple[tuple[str, str], ...] = (
    ("Expected", "Expected"),
    ("PendingClearance", "PendingClearance"),
    ("FollowingCallsign", "Following"),
    ("HasReportedFieldInSight", "FieldInSight"),
    ("HasReportedTrafficInSight", "TrafficInSight"),
)
_TRACK_KEYS: tuple[tuple[str, str], ...] = (
    ("Owner", "Owner"),
    ("OnHandoff", "OnHandoff"),
    ("HandoffPeer", "HandoffPeer"),
)


def _diff_dict_keys(prev: dict[str, Any], curr: dict[str, Any], keys: tuple[tuple[str, str], ...]) -> list[str]:
    """For each (json_key, label) pair, emit '<label>=<prev>-><curr>' if changed."""
    changes: list[str] = []
    for json_key, label in keys:
        pv = prev.get(json_key)
        cv = curr.get(json_key)
        if pv != cv:
            changes.append(f"{label}={pv!r}->{cv!r}")
    return changes


def _diff_aircraft(
    prev: dict[str, Any] | None,
    curr: dict[str, Any] | None,
) -> Iterator[tuple[str, str, dict[str, Any]]]:
    """Yield (tag, detail, raw) for each state change between consecutive snapshots."""
    if prev is None and curr is None:
        return
    if prev is None:
        # First time we see this aircraft. Emit SPAWN, then synthesize an
        # initial-state diff so non-default fields show up as their first event.
        pos = curr.get("Position") or {} if curr is not None else {}
        lat = pos.get("Lat")
        lon = pos.get("Lon")
        hdg = (curr or {}).get("TrueHeadingDeg")
        alt = (curr or {}).get("Altitude")
        bits: list[str] = []
        if isinstance(lat, (int, float)) and isinstance(lon, (int, float)):
            bits.append(f"pos={lat:.4f}/{lon:.4f}")
        if isinstance(hdg, (int, float)):
            bits.append(f"hdg={hdg:.0f}")
        if isinstance(alt, (int, float)):
            bits.append(f"alt={alt:.0f}")
        yield ("SPAWN", "appeared" + (": " + ", ".join(bits) if bits else ""), {"position": pos, "heading": hdg, "altitude": alt})
        yield from _diff_aircraft({}, curr)
        return
    if curr is None:
        yield ("DESPAWN", "removed from snapshot", {})
        return

    # Phase chain diff
    prev_phases = prev.get("Phases")
    curr_phases = curr.get("Phases")
    prev_sig = _phase_chain_signature(prev_phases)
    curr_sig = _phase_chain_signature(curr_phases)

    if prev_sig != curr_sig:
        if not curr_sig:
            yield ("PHASE-", "phases cleared", {"prev_chain": list(prev_sig)})
        elif not prev_sig:
            yield ("PHASES", _phase_chain_str(curr_phases), {"chain": curr_phases})
        else:
            yield ("PHASES", f"rebuilt: {_phase_chain_str(curr_phases)}", {"prev_chain": list(prev_sig), "chain": curr_phases})
    elif prev_phases is not None and curr_phases is not None:
        prev_idx = prev_phases.get("CurrentIndex", -1)
        curr_idx = curr_phases.get("CurrentIndex", -1)
        if prev_idx != curr_idx:
            plist = curr_phases.get("Phases") or []
            if isinstance(curr_idx, int) and 0 <= curr_idx < len(plist):
                yield ("PHASE+", _format_phase(plist[curr_idx]), {"index": curr_idx, "phase": plist[curr_idx]})
            else:
                yield ("PHASE", f"index {prev_idx}->{curr_idx}", {"prev_idx": prev_idx, "curr_idx": curr_idx})

    # Route diff
    prev_route = _route_names(prev.get("Targets"))
    curr_route = _route_names(curr.get("Targets"))
    if prev_route != curr_route:
        if prev_route:
            yield ("ROUTE", f"{_route_str(curr_route):<28} (was {_route_str(prev_route)})", {"prev": prev_route, "curr": curr_route})
        else:
            yield ("ROUTE", _route_str(curr_route), {"prev": prev_route, "curr": curr_route})

    # Targets diff (assigned values only — not the moment-by-moment TargetTrueHeadingDeg etc.)
    prev_tgt = prev.get("Targets") or {}
    curr_tgt = curr.get("Targets") or {}
    tgt_changes = _diff_dict_keys(prev_tgt, curr_tgt, _TGT_KEYS)
    if tgt_changes:
        yield (
            "TGT",
            ", ".join(tgt_changes),
            {
                "prev": {k: prev_tgt.get(k) for k, _ in _TGT_KEYS},
                "curr": {k: curr_tgt.get(k) for k, _ in _TGT_KEYS},
            },
        )

    # Approach diff
    prev_appr = prev.get("Approach") or {}
    curr_appr = curr.get("Approach") or {}
    appr_changes = _diff_dict_keys(prev_appr, curr_appr, _APPR_KEYS)
    if appr_changes:
        yield ("APPR", ", ".join(appr_changes), {"prev": prev_appr, "curr": curr_appr})

    # Track ownership diff
    prev_track = prev.get("Track") or {}
    curr_track = curr.get("Track") or {}
    trk_changes = _diff_dict_keys(prev_track, curr_track, _TRACK_KEYS)
    if trk_changes:
        yield ("TRACK", ", ".join(trk_changes), {"prev": prev_track, "curr": curr_track})

    # Runway diff
    prev_rwy = (prev.get("Procedure") or {}).get("DestinationRunway")
    curr_rwy = (curr.get("Procedure") or {}).get("DestinationRunway")
    if prev_rwy != curr_rwy:
        yield ("RWY", f"DestinationRunway={prev_rwy!r}->{curr_rwy!r}", {"prev": prev_rwy, "curr": curr_rwy})


def _iter_aircraft_states(
    reader: BundleReader,
    callsign_upper: str,
    start: float | None,
    end: float | None,
) -> Iterator[tuple[int, float, dict[str, Any] | None]]:
    """Yield (snap_idx, t, ac_dict_or_None) for snapshots in [start, end] (inclusive)."""
    snaps_meta = reader.manifest.get("Snapshots") or []
    for i, entry in enumerate(snaps_meta):
        t = entry["ElapsedSeconds"]
        if start is not None and t < start:
            continue
        if end is not None and t > end:
            break
        snap = reader.read_snapshot(i)
        ac = next(
            (cand for cand in (snap.get("Aircraft") or []) if (cand.get("Callsign") or "").upper() == callsign_upper),
            None,
        )
        yield i, t, ac


def _filter_actions_for_callsign(
    actions: list[dict[str, Any]],
    callsign_upper: str,
    include_global: bool,
) -> list[dict[str, Any]]:
    """Actions whose Callsign matches (case-insensitive). With include_global, also keep actions that have no Callsign."""
    out: list[dict[str, Any]] = []
    for a in actions:
        cs = a.get("Callsign")
        if cs is None and a.get("$type") == "StripInk":
            # A pen stroke names only its strip; a departure or arrival strip's id carries the call sign.
            cs = _strip_id_callsign(a.get("StripId"))
        if cs is None:
            if include_global:
                out.append(a)
            continue
        if cs.upper() == callsign_upper:
            out.append(a)
    return out


def _enumerate_callsigns(reader: BundleReader) -> list[str]:
    """All callsigns appearing in any snapshot. Sorted."""
    snaps_meta = reader.manifest.get("Snapshots") or []
    seen: set[str] = set()
    for i in range(len(snaps_meta)):
        snap = reader.read_snapshot(i)
        for ac in snap.get("Aircraft") or []:
            cs = ac.get("Callsign")
            if cs:
                seen.add(cs)
    return sorted(seen)


_LIVE_TRAFFIC_SOURCE = {0: "STARS", 1: "ERAM", 2: "ASDEX"}
_LIVE_TRAFFIC_REMOVAL = {0: "Stale", 1: "Dropped", 2: "OutOfScope", 3: "Deleted", 4: "Disabled", 5: "Reanchored"}


def _format_live_traffic_action(a: dict[str, Any]) -> str | None:
    """Compact rendering for the live-traffic actions; None for any other kind.

    A LiveTrafficSample carries the whole spawn snapshot on the sample that created the shadow, so the
    generic extras dump would print an entire aircraft per line. Show the sample fields and a '+spawn'
    marker instead.
    """
    kind = a.get("$type")
    if kind == "LiveTrafficSample":
        sample = a.get("Sample") or {}
        src = sample.get("Source")
        src_name = _LIVE_TRAFFIC_SOURCE.get(src, str(src)) if src is not None else "?"
        parts = [
            f"obs={sample.get('ObservedAtSimSeconds', '?')}",
            f"{src_name}",
            f"{sample.get('Lat', 0):.4f}/{sample.get('Lon', 0):.4f}",
            f"alt={sample.get('AltitudeFt', 0):.0f}",
            f"gs={sample.get('GroundSpeedKts', 0):.0f}",
            f"trk={sample.get('TrueTrackDeg', 0):.0f}",
        ]
        if sample.get("VerticalSpeedFpm") is not None:
            parts.append(f"vs={sample['VerticalSpeedFpm']:.0f}")
        if sample.get("SourceCoasting"):
            parts.append("cst")
        if sample.get("BeaconCode") is not None:
            parts.append(f"sq={sample['BeaconCode']}")
        if sample.get("Instance"):
            parts.append(f"via={sample['Instance']}")
        if sample.get("ObservedAtUtc"):
            parts.append(f"utc={_short_utc(sample['ObservedAtUtc'])}")
        if a.get("SpawnState") is not None:
            parts.append("+spawn")
        return "LiveTrafficSample " + " ".join(parts)
    if kind == "LiveTrafficRemoval":
        reason = a.get("Reason")
        return f"LiveTrafficRemoval {_LIVE_TRAFFIC_REMOVAL.get(reason, str(reason))}"
    if kind == "LiveTrafficStatus":
        return "LiveTrafficStatus " + _format_live_traffic_status(a)
    return None


def _format_live_traffic_status(a: dict[str, Any]) -> str:
    """One-line feed-health rendering: wall clock, connection, message age, in-scope count."""
    feed = "feed=off" if not a.get("FeedConfigured", True) else ("connected" if a.get("Connected") else "DISCONNECTED")
    age = a.get("LastMessageAgeSeconds")
    age_str = f"age={age:.0f}s" if age is not None else "age=-"
    return f"wall={_short_utc(a.get('WallUtc'))} {feed} {age_str} in-scope={a.get('TracksInScope', '?')}"


def _short_utc(value: Any) -> str:
    """'2026-08-28T17:35:26.123+00:00' -> '17:35:26Z' (date dropped; the full stamp is in --json)."""
    if not isinstance(value, str) or "T" not in value:
        return str(value)
    clock = value.split("T", 1)[1]
    for sep in ("+", "Z"):
        clock = clock.split(sep, 1)[0]
    return clock.split(".", 1)[0] + "Z"


def _parse_utc(value: Any) -> datetime | None:
    if not isinstance(value, str):
        return None
    try:
        return datetime.fromisoformat(value.replace("Z", "+00:00"))
    except ValueError:
        return None


def _format_action_detail(a: dict[str, Any]) -> str:
    """Compact one-liner for an action: '<Command>' or '<$type> <extras>'."""
    cmd = a.get("Command")
    if cmd:
        return cmd
    live = _format_live_traffic_action(a)
    if live is not None:
        return live
    kind = a.get("$type") or "?"
    if kind == "StripInk":
        return _format_strip_ink(a)
    extras = {k: v for k, v in a.items() if k not in {"ElapsedSeconds", "$type", "Callsign", "Command", "Initials", "ConnectionId"}}
    if extras:
        return f"{kind} {json.dumps(extras, separators=(',', ':'))}"
    return kind


def _format_strip_ink(a: dict[str, Any]) -> str:
    """A pen stroke on a strip: the strip id and the size of the stroke payload (vNAS Annotations bytes), not the bytes."""
    stroke = a.get("Stroke") or ""
    try:
        size = len(base64.b64decode(stroke, validate=True))
    except (binascii.Error, ValueError):
        return f"StripInk {a.get('StripId')} (unreadable stroke payload)"
    return f"StripInk {a.get('StripId')} ({size} stroke bytes)"


def _strip_id_callsign(strip_id: str | None) -> str | None:
    """The call sign a departure or arrival strip id embeds (STRIP_{cs}[_{hex}], ARRIVAL_{cs}), else None."""
    if not strip_id:
        return None
    for prefix in ("STRIP_", "ARRIVAL_"):
        if strip_id.startswith(prefix):
            return strip_id[len(prefix) :].split("_", 1)[0] or None
    return None


_ACTION_TAGS = {
    "Command": "CMD",
    "LiveTrafficSample": "LIVE",
    "LiveTrafficRemoval": "LIVERM",
    "LiveTrafficStatus": "LIVEST",
    "StarsSharedStateChange": "SHARED",
    "ClearanceChange": "CLR",
    "HoldAnnotationChange": "HOLD",
    "EramEntry": "ERAM",
    "EramCrrGroup": "CRR",
    "EramRoomEntry": "ERAMRM",
    "StripRequest": "STRIP",
    "StripInk": "INK",
    "AsdexSafetyLogicChange": "ASDXSL",
    "AttendanceChange": "ATTEND",
    "AutoTrackChange": "AUTOTRK",
}


def _action_tag(kind: str, action: dict[str, Any]) -> str:
    # A command the server recorded on behalf of a CRC/STARS gesture (an "AS {tcp} ..." echo with the CRC
    # initials and no connection) is not an instructor command; tag it apart so a triage does not read it as one.
    if kind == "Command" and action.get("Initials") == "CRC":
        return "CRC"
    return _ACTION_TAGS.get(kind, kind[:6].upper())


def _action_snap_idx(snaps_meta: list[dict[str, Any]], action_t: float) -> int | None:
    """First snapshot index whose ElapsedSeconds >= action_t, or None if past the end."""
    for i, entry in enumerate(snaps_meta):
        if entry["ElapsedSeconds"] >= action_t:
            return i
    return None


def cmd_history(args: argparse.Namespace) -> int:
    cs_upper = args.callsign.upper()
    with BundleReader(args.bundle) as reader:
        snaps_meta = reader.manifest.get("Snapshots") or []
        all_actions = reader.read_actions()
        my_actions = _filter_actions_for_callsign(all_actions, cs_upper, args.include_global)
        if args.start is not None:
            my_actions = [a for a in my_actions if a.get("ElapsedSeconds", 0) >= args.start]
        if args.end is not None:
            my_actions = [a for a in my_actions if a.get("ElapsedSeconds", 0) <= args.end]

        snapshot_events: list[tuple[float, int | None, str, str, dict[str, Any]]] = []
        prev_ac: dict[str, Any] | None = None
        seen_callsign = False
        for snap_idx, t, ac in _iter_aircraft_states(reader, cs_upper, args.start, args.end):
            if ac is not None:
                seen_callsign = True
            for tag, detail, raw in _diff_aircraft(prev_ac, ac):
                snapshot_events.append((t, snap_idx, tag, detail, raw))
            prev_ac = ac

        if not seen_callsign and not my_actions:
            available = _enumerate_callsigns(reader)
            print(
                f"error: callsign '{args.callsign}' not in any snapshot or action.\n"
                f"       available: {', '.join(available) if available else '(none)'}",
                file=sys.stderr,
            )
            return 1

        action_events: list[tuple[float, int | None, str, str, dict[str, Any]]] = []
        for a in my_actions:
            t = a.get("ElapsedSeconds", 0)
            kind = a.get("$type") or "?"
            tag = _action_tag(kind, a)
            detail = _format_action_detail(a)
            action_events.append((t, _action_snap_idx(snaps_meta, t), tag, detail, {"action": a}))

        # Merge: at the same t, actions sort before the snapshot diffs that they caused.
        all_events = sorted(
            action_events + snapshot_events,
            key=lambda e: (e[0], 0 if e[2] in ("CMD", "CRC") else 1),
        )

        if args.json:
            payload = [
                {"t": t, "snap": snap, "tag": tag, "detail": detail, "callsign": args.callsign, "raw": raw}
                for (t, snap, tag, detail, raw) in all_events
            ]
            write_output(json.dumps(payload, indent=2), args.out)
            return 0

        lines: list[str] = []
        for t, snap, tag, detail, _ in all_events:
            snap_str = f"snap={snap:>3}" if snap is not None else "snap=  -"
            lines.append(f"t={t:>5} [{snap_str}] {tag:<6} {detail}")
        write_output("\n".join(lines), args.out)
    return 0


def cmd_phases(args: argparse.Namespace) -> int:
    cs_upper = args.callsign.upper()
    with BundleReader(args.bundle) as reader:
        events: list[tuple[float, int, str, str, dict[str, Any]]] = []
        prev_ac: dict[str, Any] | None = None
        seen_callsign = False
        for snap_idx, t, ac in _iter_aircraft_states(reader, cs_upper, args.start, args.end):
            if ac is not None:
                seen_callsign = True
            for tag, detail, raw in _diff_aircraft(prev_ac, ac):
                if tag in {"PHASES", "PHASE+", "PHASE-", "PHASE"}:
                    events.append((t, snap_idx, tag, detail, raw))
            prev_ac = ac

        if not seen_callsign:
            available = _enumerate_callsigns(reader)
            print(
                f"error: callsign '{args.callsign}' not in any snapshot.\n       available: {', '.join(available) if available else '(none)'}",
                file=sys.stderr,
            )
            return 1

        if args.json:
            payload = [
                {"t": t, "snap": snap, "tag": tag, "detail": detail, "callsign": args.callsign, "raw": raw} for (t, snap, tag, detail, raw) in events
            ]
            write_output(json.dumps(payload, indent=2), args.out)
            return 0

        if not events:
            print("(no phase transitions in range)", file=sys.stderr)
            return 0

        lines = [f"t={t:>5} [snap={snap:>3}] {tag:<6} {detail}" for (t, snap, tag, detail, _) in events]
        write_output("\n".join(lines), args.out)
    return 0


def _current_phase(ac: dict[str, Any]) -> tuple[int, dict[str, Any]] | None:
    """The current index and the phase DTO at it, or None when the phase list is empty or the index is out of range."""
    phases = ac.get("Phases") or {}
    plist = phases.get("Phases") or []
    idx = phases.get("CurrentIndex")
    if not plist or not isinstance(idx, int) or idx < 0 or idx >= len(plist):
        return None
    return idx, plist[idx]


def _phase_state_identity(index: int, phase: dict[str, Any]) -> tuple[int, dict[str, Any]]:
    """What makes a block new: the phase's index and its fields, ElapsedSeconds aside (it advances every tick)."""
    return index, {key: value for key, value in phase.items() if key != "ElapsedSeconds"}


def _phase_state_value(value: Any) -> str:
    """A field value as text: a string verbatim, anything else as compact JSON (null, true, 37.7, {...})."""
    if isinstance(value, str):
        return value
    return json.dumps(value, separators=(",", ":"))


def _phase_state_lines(
    t: float,
    snap: int,
    phase_type: str | None,
    state: dict[str, Any] | None,
) -> list[str]:
    header = f"t={t:>5} [snap={snap:>3}]"
    if phase_type is None:
        return [f"{header} (no current phase)"]
    fields = sorted((state or {}).items())
    return [f"{header} {phase_type}", *(f"  {key}={_phase_state_value(value)}" for key, value in fields)]


def _collect_phase_states(
    reader: BundleReader,
    callsign_upper: str,
    start: float | None,
    end: float | None,
) -> tuple[bool, list[tuple[float, int, str | None, dict[str, Any] | None]]]:
    """The distinct current-phase states in range, and whether the callsign appeared at all.

    A snapshot repeating the previous current phase's index and fields (ElapsedSeconds aside) adds
    nothing; a run of snapshots with no current phase adds one `(no current phase)` entry.
    """
    blocks: list[tuple[float, int, str | None, dict[str, Any] | None]] = []
    seen_callsign = False
    last_identity: tuple[int, dict[str, Any]] | None = None
    in_no_phase_run = False
    for snap_idx, t, ac in _iter_aircraft_states(reader, callsign_upper, start, end):
        if ac is None:
            continue
        seen_callsign = True
        current = _current_phase(ac)
        if current is None:
            if not in_no_phase_run:
                blocks.append((t, snap_idx, None, None))
                in_no_phase_run = True
                last_identity = None
            continue
        in_no_phase_run = False
        index, phase = current
        identity = _phase_state_identity(index, phase)
        if identity != last_identity:
            state = {key: value for key, value in phase.items() if key != "$type"}
            blocks.append((t, snap_idx, phase.get("$type") or "?", state))
            last_identity = identity
    return seen_callsign, blocks


def cmd_phase_state(args: argparse.Namespace) -> int:
    cs_upper = args.callsign.upper()
    with BundleReader(args.bundle) as reader:
        seen_callsign, blocks = _collect_phase_states(reader, cs_upper, args.start, args.end)
        if not seen_callsign:
            available = _enumerate_callsigns(reader)
            print(
                f"error: callsign '{args.callsign}' not in any snapshot.\n       available: {', '.join(available) if available else '(none)'}",
                file=sys.stderr,
            )
            return 1

        if args.json:
            payload = [
                {"t": t, "snap": snap, "callsign": args.callsign, "phase": phase_type, "state": state} for (t, snap, phase_type, state) in blocks
            ]
            write_output(json.dumps(payload, indent=2), args.out)
            return 0

        lines = [line for block in blocks for line in _phase_state_lines(*block)]
        write_output("\n".join(lines), args.out)
    return 0


def cmd_commands(args: argparse.Namespace) -> int:
    cs_upper = args.callsign.upper()
    with BundleReader(args.bundle) as reader:
        actions = reader.read_actions()
        matched: list[dict[str, Any]] = []
        for a in actions:
            cs = a.get("Callsign")
            if not cs or cs.upper() != cs_upper:
                continue
            t = a.get("ElapsedSeconds", 0)
            if args.start is not None and t < args.start:
                continue
            if args.end is not None and t > args.end:
                continue
            matched.append(a)

        if not matched:
            available = sorted({str(a["Callsign"]) for a in actions if a.get("Callsign")})
            print(
                f"error: no actions for callsign '{args.callsign}'.\n       available: {', '.join(available) if available else '(none)'}",
                file=sys.stderr,
            )
            return 1

        if args.json:
            write_output(json.dumps(matched, indent=2), args.out)
            return 0

        lines: list[str] = []
        for a in matched:
            t = a.get("ElapsedSeconds", 0)
            kind = a.get("$type") or "?"
            detail = _format_action_detail(a)
            lines.append(f"t={t:>5} {kind:<10} {detail}")
        write_output("\n".join(lines), args.out)
    return 0


# ---------------------------------------------------------------------------
# Subcommand: scenario / weather
# ---------------------------------------------------------------------------


def cmd_scenario(args: argparse.Namespace) -> int:
    aircraft_filter: list[str] | None = [c.upper() for c in args.aircraft] if args.aircraft else None
    show: str = getattr(args, "show", "full")

    with BundleReader(args.bundle) as reader:
        scenario_text = reader.read_scenario()

        if aircraft_filter is None and show == "full":
            write_output(pretty_json(scenario_text), args.out)
            return 0

        try:
            scenario = json.loads(scenario_text)
        except (json.JSONDecodeError, ValueError) as exc:
            print(f"error: scenario is not valid JSON: {exc}", file=sys.stderr)
            return 1

        all_aircraft = scenario.get("aircraft") or []

        def _callsign(a: dict) -> str:
            return str(a.get("aircraftId") or (a.get("flightplan") or {}).get("callsign") or "")

        if aircraft_filter is not None:
            wanted = set(aircraft_filter)
            matched = [a for a in all_aircraft if _callsign(a).upper() in wanted]
            if not matched:
                avail = ", ".join(sorted({_callsign(a) for a in all_aircraft if _callsign(a)}))
                print(f"error: no scenario aircraft matched {sorted(wanted)}.\n       available: {avail}", file=sys.stderr)
                return 1
        else:
            matched = list(all_aircraft)

        if show == "full":
            payload = matched if aircraft_filter is not None else scenario
            write_output(json.dumps(payload, indent=2, ensure_ascii=False), args.out)
            return 0

        if show == "presets":
            payload = [
                {
                    "callsign": _callsign(a),
                    "spawnDelay": a.get("spawnDelay"),
                    "presetCommands": a.get("presetCommands") or [],
                }
                for a in matched
            ]
            write_output(json.dumps(payload, indent=2, ensure_ascii=False), args.out)
            return 0

        if show == "spawns":
            payload = [
                {
                    "callsign": _callsign(a),
                    "aircraftType": a.get("aircraftType"),
                    "airportId": a.get("airportId"),
                    "startingConditions": a.get("startingConditions"),
                    "onAltitudeProfile": a.get("onAltitudeProfile"),
                    "spawnDelay": a.get("spawnDelay"),
                }
                for a in matched
            ]
            write_output(json.dumps(payload, indent=2, ensure_ascii=False), args.out)
            return 0

        if show == "summary":
            lines = []
            header = f"{'callsign':<10} {'type':<6} {'apt':<5} {'rules':<5} {'dep->dest':<14} {'start':<28} {'spawn':>7}  presets"
            lines.append(header)
            lines.append("-" * len(header))
            for a in matched:
                cs = _callsign(a) or "?"
                fp = a.get("flightplan") or {}
                sc = a.get("startingConditions") or {}
                start_desc = _describe_starting_conditions(sc)
                presets = a.get("presetCommands") or []
                preset_text = " ; ".join((c.get("command") or "?") for c in presets) or "(none)"
                lines.append(
                    f"{cs:<10} "
                    f"{(a.get('aircraftType') or '?'):<6} "
                    f"{(a.get('airportId') or '?'):<5} "
                    f"{(fp.get('rules') or '?'):<5} "
                    f"{(fp.get('departure') or '?') + '->' + (fp.get('destination') or '?'):<14} "
                    f"{start_desc:<28} "
                    f"{(a.get('spawnDelay') if a.get('spawnDelay') is not None else '-')!s:>7}  "
                    f"{preset_text}"
                )
            write_output("\n".join(lines), args.out)
            return 0

        print(f"error: unknown --show value '{show}'", file=sys.stderr)
        return 1


def _describe_starting_conditions(sc: dict) -> str:
    if not sc:
        return "(none)"
    t = sc.get("type") or "?"
    if t == "Parking":
        return f"Parking {sc.get('parking') or '?'}"
    if t == "FixOrFrd":
        alt = sc.get("altitude")
        nav = sc.get("navigationPath")
        return f"Fix {sc.get('fix') or '?'} alt={alt} via={nav}"
    if t == "Position":
        return f"Pos {sc.get('latitude')},{sc.get('longitude')} alt={sc.get('altitude')} hdg={sc.get('heading')}"
    return t


def cmd_weather(args: argparse.Namespace) -> int:
    with BundleReader(args.bundle) as reader:
        w = reader.read_weather()
        if w is None:
            print("bundle has no weather.json (HasWeather=false)", file=sys.stderr)
            return 1
        write_output(pretty_json(w), args.out)
    return 0


def cmd_artcc_config(args: argparse.Namespace) -> int:
    with BundleReader(args.bundle) as reader:
        cfg = reader.read_artcc_config()
        if cfg is None:
            print("bundle has no artcc-config.json.br (HasArtccConfig=false)", file=sys.stderr)
            return 1
        write_output(pretty_json(cfg), args.out)
    return 0


# ---------------------------------------------------------------------------
# Subcommand: layouts
# ---------------------------------------------------------------------------


def cmd_layouts(args: argparse.Namespace) -> int:
    with BundleReader(args.bundle) as reader:
        ids_field = "AirportGeoJsonIds" if args.geojson else "LayoutAirportIds"
        entry_ids = reader.manifest.get(ids_field) or []

        if args.all:
            suffix = "airport-geojson" if args.geojson else "layouts"
            out_dir = args.out_dir or (DEFAULT_TMP / f"{args.bundle.stem}.{suffix}")
            out_dir.mkdir(parents=True, exist_ok=True)
            for aid in entry_ids:
                text = reader.read_airport_geojson(aid) if args.geojson else pretty_json(reader.read_layout(aid))
                path = out_dir / f"{aid}.geojson" if args.geojson else out_dir / f"{aid}.json"
                path.write_text(text, encoding="utf-8", newline="\n")
                print(f"wrote {path}")
            return 0

        if args.airport:
            if args.airport not in entry_ids:
                label = "airport GeoJSON" if args.geojson else "bundle layouts"
                print(
                    f"error: airport '{args.airport}' not in {label}.\n       available: {', '.join(entry_ids) if entry_ids else '(none)'}",
                    file=sys.stderr,
                )
                return 1
            text = reader.read_airport_geojson(args.airport) if args.geojson else pretty_json(reader.read_layout(args.airport))
            write_output(text, args.out)
            return 0

        # Default: list airport IDs
        if not entry_ids:
            print("(no airport GeoJSON in manifest)" if args.geojson else "(no ground layouts in manifest)")
        else:
            for aid in entry_ids:
                print(aid)
    return 0


# ---------------------------------------------------------------------------
# Subcommand: logs
# ---------------------------------------------------------------------------


def _bundle_slug(bundle_path: Path) -> str:
    """Strip all archive-format suffixes so '.tmp/' filenames stay tidy."""
    name = bundle_path.name
    for suffix in (
        ".yaat-bug-report-bundle.zip",
        ".yaat-recording.zip",
        ".zip",
    ):
        if name.lower().endswith(suffix):
            return name[: -len(suffix)]
    return bundle_path.stem


def cmd_logs(args: argparse.Namespace) -> int:
    out_dir = args.out_dir or DEFAULT_TMP
    out_dir.mkdir(parents=True, exist_ok=True)
    slug = _bundle_slug(args.bundle)
    with BundleReader(args.bundle) as reader:
        logs = reader.log_entries
        if not logs:
            print("bundle has no logs (yaat-client.log / yaat-server.log)", file=sys.stderr)
            return 1
        for name in logs:
            data = reader.read_plain(name, from_logs=True)
            path = out_dir / f"{slug}.{name}"
            write_bytes_output(data, path)
            print(path)
    return 0


# ---------------------------------------------------------------------------
# Subcommand: install
# ---------------------------------------------------------------------------


# Matches GitHub's user-attachments URLs AND any public .zip URL agents might paste.
_ZIP_URL_RE = re.compile(
    r"https?://[^\s<>)\"']+?\.zip",
    re.IGNORECASE,
)


def _gh_fetch_issue_bodies(owner: str, repo: str, issue: int) -> list[str]:
    """Return list of strings (issue body + each comment body) via `gh issue view --json`."""
    cmd = [
        "gh",
        "issue",
        "view",
        str(issue),
        "--repo",
        f"{owner}/{repo}",
        "--json",
        "body,comments",
    ]
    r = subprocess.run(cmd, capture_output=True, text=True, encoding="utf-8", errors="replace", check=False)
    if r.returncode != 0:
        raise RuntimeError(f"gh issue view failed: {r.stderr.strip()}")
    data = json.loads(r.stdout)
    bodies = [data.get("body") or ""]
    for c in data.get("comments") or []:
        bodies.append(c.get("body") or "")
    return bodies


def _download(url: str, dest: Path) -> None:
    dest.parent.mkdir(parents=True, exist_ok=True)
    print(f"downloading {url} -> {dest}", file=sys.stderr)
    req = urllib.request.Request(url, headers={"User-Agent": "yaat-bug-bundle/1.0"})
    with urllib.request.urlopen(req, timeout=120) as resp:
        data = resp.read()
    dest.write_bytes(data)
    print(f"  {len(data):,} bytes", file=sys.stderr)


RECORDING_UPGRADER_PROJECT = REPO_ROOT.parent / "yaat-server" / "tools" / "Yaat.RecordingUpgrader"


def _upgrade_installed_recording(dest: Path) -> None:
    """Run yaat-server's Yaat.RecordingUpgrader over a freshly installed bundle.

    Migrates the bundle's snapshots to the current schema and rewrites retired
    canonicals (e.g. ``HSE`` -> ``HSA``) in place, so a user's recording made on
    an older client replays with today's grammar. Surgical, never a
    re-simulation. Skips with a warning when the sibling yaat-server checkout
    (or dotnet) is unavailable — the install itself still succeeds.
    """
    if not (RECORDING_UPGRADER_PROJECT / "Yaat.RecordingUpgrader.csproj").exists():
        print(
            f"  warning: {RECORDING_UPGRADER_PROJECT} not found — bundle left at its recorded schema; "
            "run yaat-server's Yaat.RecordingUpgrader on it manually",
            file=sys.stderr,
        )
        return
    cmd = ["dotnet", "run", "--project", str(RECORDING_UPGRADER_PROJECT), "--", str(dest)]
    r = subprocess.run(cmd, capture_output=True, text=True, encoding="utf-8", errors="replace", check=False)
    summary = next((line.strip() for line in reversed(r.stdout.splitlines()) if line.strip()), "")
    if r.returncode != 0:
        print(
            f"  warning: Yaat.RecordingUpgrader failed (exit {r.returncode}): {summary or r.stderr.strip()[-400:]}",
            file=sys.stderr,
        )
        return
    print(f"  upgraded: {summary}")


def cmd_install(args: argparse.Namespace) -> int:
    # Validate naming args
    if not args.desc or not re.fullmatch(r"[a-z0-9][a-z0-9-]*", args.desc):
        print(
            "error: --desc must be a kebab-case slug (lowercase letters, digits, hyphens).\n       example: --desc oak-runway-exit",
            file=sys.stderr,
        )
        return 2
    if args.issue is not None and args.issue <= 0:
        print("error: --issue must be a positive integer when provided", file=sys.stderr)
        return 2

    prefix = f"issue{args.issue}-" if args.issue is not None else ""

    # Source bundle
    if args.bundle is not None:
        src = args.bundle
        if not src.exists():
            print(f"error: source file not found: {src}", file=sys.stderr)
            return 1
        ext = "-recording.yaat-bug-report-bundle.zip" if src.name.endswith(".yaat-bug-report-bundle.zip") else "-recording.zip"
        dest = TESTDATA_DIR / f"{prefix}{args.desc}{ext}"
        if dest.exists() and not args.force:
            print(f"error: {dest} already exists (use --force to overwrite)", file=sys.stderr)
            return 1
        shutil.copy2(src, dest)
        print(f"installed {src} -> {dest}")
    else:
        # Fetch from GitHub issue via gh — requires --issue
        if args.issue is None:
            print(
                "error: --issue N is required when no local bundle path is provided (needed to locate the GitHub issue's attachment)",
                file=sys.stderr,
            )
            return 2
        bodies = _gh_fetch_issue_bodies(args.owner, args.repo, args.issue)
        urls: list[str] = []
        for body in bodies:
            urls.extend(_ZIP_URL_RE.findall(body))
        if not urls:
            print(
                f"error: no .zip URLs found in issue #{args.issue} body or comments",
                file=sys.stderr,
            )
            return 1
        url = urls[0]
        print(f"found {len(urls)} .zip url(s); using first: {url}", file=sys.stderr)
        ext = "-recording.yaat-bug-report-bundle.zip" if ".yaat-bug-report-bundle.zip" in url.lower() else "-recording.zip"
        dest = TESTDATA_DIR / f"{prefix}{args.desc}{ext}"
        if dest.exists() and not args.force:
            print(f"error: {dest} already exists (use --force to overwrite)", file=sys.stderr)
            return 1
        _download(url, dest)
        print(f"installed {dest}")

    _upgrade_installed_recording(dest)

    # Quick validate so we know we got a real v4 bundle
    try:
        with BundleReader(dest) as r:
            m = r.manifest
        print(f"  verified: v{m.get('Version')}, {len(m.get('Snapshots') or [])} snapshots, {m.get('TotalElapsedSeconds')}s, {m.get('ArtccId')}")
    except _BUNDLE_READ_ERRORS as e:
        print(f"  warning: post-install validation failed: {e}", file=sys.stderr)
        return 1
    return 0


# ---------------------------------------------------------------------------
# Subcommand: validate
# ---------------------------------------------------------------------------


def _required_manifest_fields() -> list[str]:
    return ["Version", "RngSeed", "TotalElapsedSeconds", "ActionCount", "HasWeather", "Snapshots"]


def _validate_one(reader: BundleReader) -> Iterator[str]:
    """Yield error strings; empty iterator = all good."""
    m = reader.manifest
    for f in _required_manifest_fields():
        if f not in m:
            yield f"manifest missing field: {f}"

    snaps = m.get("Snapshots") or []
    for i, entry in enumerate(snaps):
        if "ElapsedSeconds" not in entry or "ActionIndex" not in entry:
            yield f"snapshot index {i} missing ElapsedSeconds/ActionIndex"
        name = f"snapshots/{i:03d}.json.br"
        if name not in reader.archive_entries:
            yield f"missing entry: {name}"
            continue
        try:
            reader.read_snapshot(i)
        except _BUNDLE_READ_ERRORS as e:
            yield f"failed to decompress {name}: {e}"

    for required in ("scenario.json.br", "actions.json.br"):
        if required not in reader.archive_entries:
            yield f"missing entry: {required}"
            continue
        try:
            reader.read_brotli_text(required)
        except _BUNDLE_READ_ERRORS as e:
            yield f"failed to decompress {required}: {e}"

    for aid in m.get("LayoutAirportIds") or []:
        name = f"layouts/{aid}.json.br"
        if name not in reader.archive_entries:
            yield f"missing layout entry: {name}"
            continue
        try:
            reader.read_layout(aid)
        except _BUNDLE_READ_ERRORS as e:
            yield f"failed to decompress {name}: {e}"

    for aid in m.get("AirportGeoJsonIds") or []:
        name = f"airport-geojson/{aid}.geojson.br"
        if name not in reader.archive_entries:
            yield f"missing airport GeoJSON entry: {name}"
            continue
        try:
            reader.read_airport_geojson(aid)
        except _BUNDLE_READ_ERRORS as e:
            yield f"failed to decompress {name}: {e}"

    if m.get("HasWeather") and "weather.json" not in reader.archive_entries:
        yield "manifest HasWeather=true but weather.json missing"

    if m.get("HasArtccConfig"):
        if "artcc-config.json.br" not in reader.archive_entries:
            yield "manifest HasArtccConfig=true but artcc-config.json.br missing"
        else:
            try:
                reader.read_brotli_text("artcc-config.json.br")
            except _BUNDLE_READ_ERRORS as e:
                yield f"failed to decompress artcc-config.json.br: {e}"

    if "scenario-sidecar.json.br" in reader.archive_entries:
        yield from _validate_scenario_sidecar(reader)


def _validate_scenario_sidecar(reader: BundleReader) -> Iterator[str]:
    """Yield an error when the optional scenario sidecar entry does not decompress, or decompresses to text that is not JSON."""
    try:
        text = reader.read_scenario_sidecar()
    except _BUNDLE_READ_ERRORS as e:
        yield f"failed to decompress scenario-sidecar.json.br: {e}"
        return
    if text is None:
        return
    try:
        json.loads(text)
    except json.JSONDecodeError as e:
        yield f"scenario-sidecar.json.br is not JSON: {e}"


def _parse_keep_at(text: str) -> list[float]:
    """Parse --keep-at's comma-separated list of times (seconds)."""
    try:
        times = [float(part) for part in text.split(",") if part.strip()]
    except ValueError as e:
        raise argparse.ArgumentTypeError(f"--keep-at takes comma-separated seconds, e.g. 634,2098: {e}") from e
    if not times:
        raise argparse.ArgumentTypeError("--keep-at needs at least one time")
    return times


def _kept_snapshot_indices(args: argparse.Namespace, snapshots: list[dict[str, Any]]) -> list[int]:
    """The indices of the snapshots trim keeps, ascending.

    --max-seconds keeps every snapshot up to that time, --max-snapshots the first N, and --keep-at, for each listed time,
    the latest snapshot at or before it (the one a restore at that time reads), plus always the first snapshot, which the
    recording reads as the session's starting state. Raises ValueError for a --keep-at time before the first snapshot.
    """
    times = [float(s.get("ElapsedSeconds", 0)) for s in snapshots]
    if args.max_seconds is not None:
        return list(range(sum(1 for t in times if t <= args.max_seconds)))
    if args.max_snapshots is not None:
        return list(range(min(args.max_snapshots, len(snapshots))))

    kept: set[int] = {0}
    for target in args.keep_at:
        at_or_before = [i for i, t in enumerate(times) if t <= target]
        if not at_or_before:
            raise ValueError(f"--keep-at {target:g}: no snapshot at or before it (the first is at t={times[0]:g}s)")
        kept.add(at_or_before[-1])
    return sorted(kept)


def cmd_trim(args: argparse.Namespace) -> int:
    """Drop snapshots to shrink the bundle: past --max-seconds, beyond the first --max-snapshots, or all but --keep-at's.

    Actions, scenario, scenario sidecar, weather, ARTCC config, layouts, airport GeoJSON, and logs are preserved unchanged.
    The manifest's Snapshots index is rewritten to match the surviving snapshot files, which are renumbered from 000
    in order, since a snapshot's file is named by its index.
    TotalElapsedSeconds is left alone — it reflects the original recording duration and
    is informational, not load-bearing for replay or snapshot lookup.
    """
    src: Path = args.bundle
    out: Path = args.out if args.out is not None else src

    modes = [m for m in (args.max_seconds, args.max_snapshots, args.keep_at) if m is not None]
    if not modes:
        print("error: trim requires --max-seconds, --max-snapshots or --keep-at", file=sys.stderr)
        return 2
    if len(modes) > 1:
        print("error: pass only one of --max-seconds / --max-snapshots / --keep-at", file=sys.stderr)
        return 2

    with zipfile.ZipFile(src, "r") as zin:
        if "manifest.json" not in zin.namelist():
            print(f"error: {src} has no manifest.json — not a v4 bundle", file=sys.stderr)
            return 1
        with zin.open("manifest.json") as f:
            manifest = json.load(f)

        snapshots = manifest.get("Snapshots") or []
        if not snapshots:
            print("error: bundle has no Snapshots — nothing to trim", file=sys.stderr)
            return 1

        try:
            kept = _kept_snapshot_indices(args, snapshots)
        except ValueError as e:
            print(f"error: {e}", file=sys.stderr)
            return 1
        keep_count = len(kept)

        if keep_count <= 0:
            print("error: trim would drop every snapshot; refusing", file=sys.stderr)
            return 1
        if keep_count >= len(snapshots):
            print(f"nothing to trim: keep_count={keep_count} >= total={len(snapshots)}")
            return 0

        dropped = len(snapshots) - keep_count
        kept_times = ", ".join(f"{float(snapshots[i].get('ElapsedSeconds', 0)):.0f}" for i in kept)
        print(f"keeping {keep_count}/{len(snapshots)} snapshots (t={kept_times}s), dropping {dropped}")
        renumbered = {old: new for new, old in enumerate(kept)}

        tmp_out = out.with_name(out.name + ".trim.tmp")
        with zipfile.ZipFile(tmp_out, "w", zipfile.ZIP_STORED) as zout:
            for info in zin.infolist():
                if info.filename == "manifest.json":
                    new_manifest = dict(manifest)
                    new_manifest["Snapshots"] = [snapshots[i] for i in kept]
                    new_data = json.dumps(new_manifest, separators=(",", ":")).encode("utf-8")
                    ni = zipfile.ZipInfo(info.filename)
                    ni.compress_type = zipfile.ZIP_STORED
                    zout.writestr(ni, new_data)
                elif info.filename.startswith("snapshots/"):
                    base = info.filename[len("snapshots/") :]
                    idx_str = base.split(".", 1)[0]
                    try:
                        idx = int(idx_str)
                    except ValueError:
                        print(f"warn: cannot parse snapshot filename {info.filename}; copying as-is", file=sys.stderr)
                        with zin.open(info) as fin:
                            zout.writestr(info, fin.read())
                        continue
                    if idx in renumbered:
                        suffix = base.split(".", 1)[1] if "." in base else ""
                        renamed = zipfile.ZipInfo(f"snapshots/{renumbered[idx]:03d}.{suffix}", date_time=info.date_time)
                        renamed.compress_type = info.compress_type
                        with zin.open(info) as fin:
                            zout.writestr(renamed, fin.read())
                else:
                    with zin.open(info) as fin:
                        zout.writestr(info, fin.read())

    # Replace destination atomically. Reading the source ZIP is done by the time we
    # close the with block above, so writing back over the same file is safe.
    shutil.move(str(tmp_out), str(out))
    size_kb = out.stat().st_size / 1024
    print(f"wrote {out} ({size_kb:.0f} KB)")
    return 0


def cmd_validate(args: argparse.Namespace) -> int:
    with BundleReader(args.bundle) as reader:
        errors = list(_validate_one(reader))
    if not errors:
        m = reader.manifest
        print(f"OK: {args.bundle} - v{m.get('Version')}, {len(m.get('Snapshots') or [])} snapshots, {m.get('TotalElapsedSeconds')}s")
        return 0
    print(f"FAIL: {args.bundle}", file=sys.stderr)
    for e in errors:
        print(f"  - {e}", file=sys.stderr)
    return 1


# ---------------------------------------------------------------------------
# CLI
# ---------------------------------------------------------------------------


def _add_bundle_arg(p: argparse.ArgumentParser) -> None:
    p.add_argument("bundle", type=Path, help="path to .zip bundle")


def _add_out_arg(p: argparse.ArgumentParser) -> None:
    p.add_argument("--out", type=Path, default=None, help="write output to file instead of stdout")


def build_parser() -> argparse.ArgumentParser:
    p = argparse.ArgumentParser(
        prog="bug_bundle.py",
        description="Inspect, extract, install, and validate YAAT v4 bug bundles.",
    )
    sub = p.add_subparsers(dest="command", required=True, metavar="<command>")

    p_info = sub.add_parser("info", help="manifest summary + aircraft at t=0")
    _add_bundle_arg(p_info)
    _add_out_arg(p_info)
    p_info.add_argument("--json", action="store_true", help="structured JSON output")
    p_info.set_defaults(func=cmd_info)

    p_snap = sub.add_parser("snapshot", help="dump snapshot nearest to --at <seconds>")
    _add_bundle_arg(p_snap)
    _add_out_arg(p_snap)
    p_snap.add_argument("--at", type=float, required=True, help="target elapsed seconds")
    p_snap.add_argument("--callsign", type=str, default=None, help="filter to one aircraft")
    p_snap.set_defaults(func=cmd_snapshot)

    p_trk = sub.add_parser("track", help="time-series of aircraft state across all snapshots")
    _add_bundle_arg(p_trk)
    _add_out_arg(p_trk)
    p_trk.add_argument("--callsigns", nargs="+", default=None, help="one or more callsigns to track")
    p_trk.add_argument("--pair", nargs=2, default=None, metavar=("FOLLOWER", "LEADER"), help="compute gap + runaway timer between two callsigns")
    p_trk.add_argument("--start", type=float, default=None, help="only include snapshots at t >= START")
    p_trk.add_argument("--end", type=float, default=None, help="only include snapshots at t <= END")
    p_trk.add_argument(
        "--fields",
        type=str,
        default="default",
        metavar="SPEC",
        help=(
            "comma-separated columns for the text table (JSON always includes all). "
            "presets: " + ", ".join(_TRACK_PRESETS) + "; "
            "fields: " + ", ".join(_TRACK_FIELDS)
        ),
    )
    p_trk.add_argument("--json", action="store_true", help="structured JSON output")
    p_trk.set_defaults(func=cmd_track)

    p_prox = sub.add_parser(
        "proximity",
        help="all-pairs minimum-separation scan (interpolated between snapshots) — find pass-throughs and near-collisions",
    )
    _add_bundle_arg(p_prox)
    _add_out_arg(p_prox)
    p_prox.add_argument("--callsign", type=str, default=None, help="only pairs involving this callsign")
    p_prox.add_argument("--start", type=float, default=None, help="only scan snapshots at t >= START")
    p_prox.add_argument("--end", type=float, default=None, help="only scan snapshots at t <= END")
    p_prox.add_argument("--top", type=int, default=20, help="show the N closest pairs (default 20)")
    p_prox.add_argument("--max-gap-ft", type=float, default=None, help="only show pairs whose minimum gap is <= this many feet")
    p_prox.add_argument(
        "--airborne", action="store_true", help="include airborne aircraft (default: on-ground only); gaps are lateral-only, altitude is ignored"
    )
    p_prox.add_argument("--json", action="store_true", help="structured JSON output")
    p_prox.set_defaults(func=cmd_proximity)

    p_act = sub.add_parser("actions", help="list recorded user actions")
    _add_bundle_arg(p_act)
    _add_out_arg(p_act)
    p_act.add_argument("--json", action="store_true", help="structured JSON output")
    p_act.set_defaults(func=cmd_actions)

    p_term = sub.add_parser("terminal-log", help="room broadcast terminal log (commands, responses, SAY, warnings, chat) with SubRip caption export")
    _add_bundle_arg(p_term)
    _add_out_arg(p_term)
    p_term.add_argument(
        "--callsign", dest="callsigns", action="append", default=None, help="keep only entries for this callsign (case-insensitive; repeatable)"
    )
    p_term.add_argument("--kind", dest="kinds", action="append", default=None, help="keep only these kinds (case-insensitive; repeatable)")
    p_term.add_argument("--exclude-kind", dest="exclude_kinds", action="append", default=None, help="drop these kinds (case-insensitive; repeatable)")
    p_term.add_argument(
        "--captions",
        action="store_true",
        help="drop command echoes, pilot responses and solo-training notices, skip a text repeated within 30 s, and time by reading speed (--srt)",
    )
    p_term.add_argument("--from", dest="from_seconds", type=float, default=None, help="only entries at or after FROM; captions start at FROM")
    p_term.add_argument("--to", dest="to_seconds", type=float, default=None, help="only entries at or before TO")
    term_format = p_term.add_mutually_exclusive_group()
    term_format.add_argument("--json", action="store_true", help="structured JSON output")
    term_format.add_argument("--srt", action="store_true", help="print SubRip captions instead of a listing")
    p_term.add_argument("--hold", type=float, default=4.0, help="caption hold seconds when no cue follows (default 4.0; --srt only)")
    p_term.add_argument("--offset", type=float, default=0.0, help="seconds added to every caption start (default 0; --srt only)")
    p_term.set_defaults(func=cmd_terminal_log)

    p_bm = sub.add_parser("bookmarks", help="timeline bookmarks and FLAG notes by time: time, callsign, name, creator, the AI's reason")
    _add_bundle_arg(p_bm)
    _add_out_arg(p_bm)
    p_bm.add_argument("--json", action="store_true", help="structured JSON output")
    p_bm.set_defaults(func=cmd_bookmarks)

    p_hist = sub.add_parser("history", help="per-callsign chronological events (commands + phase / route / target / approach changes)")
    _add_bundle_arg(p_hist)
    _add_out_arg(p_hist)
    p_hist.add_argument("--callsign", type=str, required=True, help="aircraft callsign (case-insensitive)")
    p_hist.add_argument("--start", type=float, default=None, help="only include events at t >= START")
    p_hist.add_argument("--end", type=float, default=None, help="only include events at t <= END")
    p_hist.add_argument("--include-global", action="store_true", help="also show actions without a Callsign field")
    p_hist.add_argument("--json", action="store_true", help="structured JSON output")
    p_hist.set_defaults(func=cmd_history)

    p_live = sub.add_parser("live-status", help="live-traffic feed health over the session + the real-world window to slice the raw feed by")
    _add_bundle_arg(p_live)
    _add_out_arg(p_live)
    p_live.add_argument("--callsign", type=str, default=None, help="narrow the window to this shadow's observations")
    p_live.add_argument("--start", type=float, default=None, help="only statuses at t >= START")
    p_live.add_argument("--end", type=float, default=None, help="only statuses at t <= END")
    p_live.add_argument("--pad", type=float, default=5.0, help="minutes added on both sides of the suggested slice window (default 5)")
    p_live.add_argument("--all", action="store_true", help="list every status, not just changes in connection / in-scope count")
    p_live.set_defaults(func=cmd_live_status)

    p_ph = sub.add_parser("phases", help="per-callsign phase-transition timeline")
    _add_bundle_arg(p_ph)
    _add_out_arg(p_ph)
    p_ph.add_argument("--callsign", type=str, required=True, help="aircraft callsign (case-insensitive)")
    p_ph.add_argument("--start", type=float, default=None, help="only include events at t >= START")
    p_ph.add_argument("--end", type=float, default=None, help="only include events at t <= END")
    p_ph.add_argument("--json", action="store_true", help="structured JSON output")
    p_ph.set_defaults(func=cmd_phases)

    p_pst = sub.add_parser("phase-state", help="per-callsign current-phase DTO: type + fields, one block per change")
    _add_bundle_arg(p_pst)
    _add_out_arg(p_pst)
    p_pst.add_argument("--callsign", type=str, required=True, help="aircraft callsign (case-insensitive)")
    p_pst.add_argument("--start", type=float, default=None, help="only include snapshots at t >= START")
    p_pst.add_argument("--end", type=float, default=None, help="only include snapshots at t <= END")
    p_pst.add_argument("--json", action="store_true", help="structured JSON output")
    p_pst.set_defaults(func=cmd_phase_state)

    p_cmds = sub.add_parser("commands", help="actions filtered to one recipient callsign")
    _add_bundle_arg(p_cmds)
    _add_out_arg(p_cmds)
    p_cmds.add_argument("--callsign", type=str, required=True, help="aircraft callsign (case-insensitive)")
    p_cmds.add_argument("--start", type=float, default=None, help="only include actions at t >= START")
    p_cmds.add_argument("--end", type=float, default=None, help="only include actions at t <= END")
    p_cmds.add_argument("--json", action="store_true", help="structured JSON output")
    p_cmds.set_defaults(func=cmd_commands)

    p_scen = sub.add_parser(
        "scenario",
        help="decompress scenario.json.br (full JSON, or filter to specific aircraft / fields)",
    )
    _add_bundle_arg(p_scen)
    _add_out_arg(p_scen)
    p_scen.add_argument(
        "--aircraft",
        nargs="+",
        default=None,
        metavar="CALLSIGN",
        help="filter to one or more aircraft by callsign (case-insensitive)",
    )
    p_scen.add_argument(
        "--show",
        choices=("full", "presets", "spawns", "summary"),
        default="full",
        help=(
            "what to print per matched aircraft: full block (default), preset commands only, "
            "starting conditions only, or a one-line summary table across all matched aircraft"
        ),
    )
    p_scen.set_defaults(func=cmd_scenario)

    p_wx = sub.add_parser("weather", help="print weather.json (if present)")
    _add_bundle_arg(p_wx)
    _add_out_arg(p_wx)
    p_wx.set_defaults(func=cmd_weather)

    p_artcc = sub.add_parser("artcc-config", help="print artcc-config.json.br (if present)")
    _add_bundle_arg(p_artcc)
    _add_out_arg(p_artcc)
    p_artcc.set_defaults(func=cmd_artcc_config)

    p_lay = sub.add_parser("layouts", help="list/dump ground layouts")
    _add_bundle_arg(p_lay)
    _add_out_arg(p_lay)
    p_lay.add_argument("--airport", type=str, default=None, help="dump one layout by airport id")
    p_lay.add_argument("--all", action="store_true", help="dump every layout into --out-dir")
    p_lay.add_argument("--geojson", action="store_true", help="list/dump original airport GeoJSON entries instead of parsed layouts")
    p_lay.add_argument("--out-dir", type=Path, default=None, help="directory for --all output")
    p_lay.set_defaults(func=cmd_layouts)

    p_log = sub.add_parser("logs", help="extract yaat-client.log / yaat-server.log to .tmp/")
    _add_bundle_arg(p_log)
    p_log.add_argument("--out-dir", type=Path, default=None, help=f"output directory (default: {DEFAULT_TMP})")
    p_log.set_defaults(func=cmd_logs)

    p_ins = sub.add_parser(
        "install",
        help="copy bundle into TestData with [issue{N}-]{desc}-... naming (local path or --issue)",
    )
    p_ins.add_argument("bundle", type=Path, nargs="?", default=None, help="local bundle path (omit to fetch from --issue)")
    p_ins.add_argument(
        "--issue",
        type=int,
        default=None,
        help=("GitHub issue number; required when fetching from GitHub, optional when installing a local bundle"),
    )
    p_ins.add_argument("--desc", type=str, required=True, help="kebab-case slug for filename")
    p_ins.add_argument("--owner", type=str, default="leftos", help="GitHub owner (default: leftos)")
    p_ins.add_argument("--repo", type=str, default="yaat", help="GitHub repo (default: yaat)")
    p_ins.add_argument("--force", action="store_true", help="overwrite existing TestData file")
    p_ins.set_defaults(func=cmd_install)

    p_trim = sub.add_parser(
        "trim",
        help="drop snapshots past --max-seconds (or keep first --max-snapshots, or only --keep-at's) to shrink the bundle",
    )
    _add_bundle_arg(p_trim)
    p_trim.add_argument("--max-seconds", type=float, default=None, help="keep only snapshots with ElapsedSeconds <= N")
    p_trim.add_argument("--max-snapshots", type=int, default=None, help="keep only the first N snapshots in index order")
    p_trim.add_argument(
        "--keep-at",
        type=_parse_keep_at,
        default=None,
        help=(
            "T1,T2,... seconds: keep only, for each, the latest snapshot at or before it (the one a restore at T reads), "
            "plus always the first snapshot (the session's starting state)"
        ),
    )
    p_trim.add_argument("--out", type=Path, default=None, help="write to PATH instead of overwriting the input bundle")
    p_trim.set_defaults(func=cmd_trim)

    p_val = sub.add_parser("validate", help="check manifest + entry integrity")
    _add_bundle_arg(p_val)
    p_val.set_defaults(func=cmd_validate)

    return p


def main(argv: list[str] | None = None) -> int:
    force_utf8_stdio()
    parser = build_parser()
    args = parser.parse_args(argv)
    return args.func(args)


if __name__ == "__main__":
    sys.exit(main())
