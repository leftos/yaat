"""Tests for tools/bug_bundle.py's `bookmarks` subcommand and the bookmark count in `info`."""

from __future__ import annotations

import importlib.util
import json
import sys
import zipfile
from pathlib import Path
from typing import Any

import pytest

TOOL_PATH = Path(__file__).resolve().parents[1] / "bug_bundle.py"

FLAG = {"Id": "bm-1", "TimeSeconds": 754.0, "Name": "took the long way", "CreatorInitials": "LA", "Callsign": "SWA12"}
UNNAMED = {"Id": "bm-0", "TimeSeconds": 61.5, "Name": None, "CreatorInitials": None}


def _load_module() -> Any:
    spec = importlib.util.spec_from_file_location("bug_bundle", TOOL_PATH)
    assert spec is not None and spec.loader is not None
    module = importlib.util.module_from_spec(spec)
    sys.modules["bug_bundle"] = module
    spec.loader.exec_module(module)
    return module


@pytest.fixture()
def tool() -> Any:
    return _load_module()


def _bundle(tmp_path: Path, bookmarks: list[dict[str, Any]] | None) -> Path:
    manifest = {"Version": 4, "RngSeed": 1234, "TotalElapsedSeconds": 0.0, "ActionCount": 0, "HasWeather": False, "Snapshots": []}
    path = tmp_path / "bundle.yaat-bug-report-bundle.zip"
    with zipfile.ZipFile(path, "w") as archive:
        archive.writestr("manifest.json", json.dumps(manifest))
        if bookmarks is not None:
            archive.writestr("bookmarks.json", json.dumps({"Version": 1, "Bookmarks": bookmarks}))
    return path


def _info_line(tool: Any, path: Path, capsys: Any) -> str:
    assert tool.main(["info", str(path)]) == 0
    lines = [line.strip() for line in capsys.readouterr().out.splitlines() if line.strip().startswith("Bookmarks:")]
    assert len(lines) == 1
    return lines[0]


def test_bookmarks_are_listed_by_time_with_callsign_name_and_creator(tool: Any, tmp_path: Path, capsys: Any) -> None:
    path = _bundle(tmp_path, [FLAG, UNNAMED])

    assert tool.main(["bookmarks", str(path)]) == 0

    assert capsys.readouterr().out.splitlines() == [
        "t=61.5  -  (unnamed)  -",
        "t=754.0  SWA12  took the long way  LA",
    ]


def test_a_flag_with_the_ais_reason_shows_it(tool: Any, tmp_path: Path, capsys: Any) -> None:
    path = _bundle(tmp_path, [{**FLAG, "Reason": "route clear"}])

    assert tool.main(["bookmarks", str(path)]) == 0

    assert capsys.readouterr().out.splitlines() == ["t=754.0  SWA12  took the long way  LA  why: route clear"]


def test_bookmarks_json_is_the_sorted_records(tool: Any, tmp_path: Path, capsys: Any) -> None:
    path = _bundle(tmp_path, [FLAG, UNNAMED])

    assert tool.main(["bookmarks", str(path), "--json"]) == 0

    assert json.loads(capsys.readouterr().out) == [UNNAMED, FLAG]


def test_a_bundle_without_bookmarks_json_says_so(tool: Any, tmp_path: Path, capsys: Any) -> None:
    path = _bundle(tmp_path, None)

    assert tool.main(["bookmarks", str(path)]) == 1

    captured = capsys.readouterr()
    assert captured.out == ""
    assert "no bookmarks in" in captured.err


@pytest.mark.parametrize(("bookmarks", "count"), [([FLAG, UNNAMED], 2), ([], 0), (None, 0)])
def test_info_counts_the_bookmarks(tool: Any, tmp_path: Path, capsys: Any, bookmarks: list[dict[str, Any]] | None, count: int) -> None:
    path = _bundle(tmp_path, bookmarks)

    assert _info_line(tool, path, capsys) == f"Bookmarks:           {count}"
