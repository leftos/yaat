"""Tests for tools/bug_bundle.py and the optional `scenario-sidecar.json.br` entry.

A recording of a Test in Room session stores the scenario sidecar the room ran on in that entry; a recording without it ran
on the bundled sidecar. `info` says which, `validate` checks the entry decompresses to JSON when present, and `trim` keeps it.
"""

from __future__ import annotations

import importlib.util
import json
import sys
import zipfile
from pathlib import Path
from typing import Any

import pytest

TOOL_PATH = Path(__file__).resolve().parents[1] / "bug_bundle.py"
SIDECAR_ENTRY = "scenario-sidecar.json.br"
SIDECAR = '{ "activeRunways": { "OAK": ["D28R", "A28L"] } }'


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


@pytest.fixture()
def brotli() -> Any:
    return pytest.importorskip("brotli")


def _bundle(tmp_path: Path, sidecar_entry: bytes | None, compress: Any, times: list[float]) -> Path:
    """A v4 bundle with snapshots at `times`, its entries `compress`ed (`bytes`: never decompressed), and the sidecar entry as given."""
    manifest: dict[str, Any] = {
        "Version": 4,
        "RngSeed": 1234,
        "TotalElapsedSeconds": times[-1] if times else 0.0,
        "ActionCount": 0,
        "HasWeather": False,
        "Snapshots": [{"ElapsedSeconds": t, "ActionIndex": 0} for t in times],
    }
    path = tmp_path / "bundle-recording.zip"
    with zipfile.ZipFile(path, "w") as archive:
        archive.writestr("manifest.json", json.dumps(manifest))
        archive.writestr("scenario.json.br", compress(b"{}"))
        archive.writestr("actions.json.br", compress(b"[]"))
        for i, t in enumerate(times):
            archive.writestr(f"snapshots/{i:03d}.json.br", compress(json.dumps({"ElapsedSeconds": t}).encode()))
        if sidecar_entry is not None:
            archive.writestr(SIDECAR_ENTRY, sidecar_entry)
    return path


def _info_line(tool: Any, path: Path, capsys: Any) -> str:
    assert tool.main(["info", str(path)]) == 0
    lines = [line.strip() for line in capsys.readouterr().out.splitlines() if line.strip().startswith("ScenarioSidecar:")]
    assert len(lines) == 1
    return lines[0]


def test_info_names_a_stored_sidecar(tool: Any, tmp_path: Path, capsys: Any) -> None:
    path = _bundle(tmp_path, b"sidecar", bytes, [])

    assert _info_line(tool, path, capsys) == "ScenarioSidecar:     stored (Test in Room)"


def test_info_says_a_recording_without_one_ran_on_the_bundled_sidecar(tool: Any, tmp_path: Path, capsys: Any) -> None:
    path = _bundle(tmp_path, None, bytes, [])

    assert _info_line(tool, path, capsys) == "ScenarioSidecar:     (none: the bundled sidecar)"


def test_reader_reads_the_stored_sidecar_or_none(tool: Any, brotli: Any, tmp_path: Path) -> None:
    with tool.BundleReader(_bundle(tmp_path, brotli.compress(SIDECAR.encode()), brotli.compress, [])) as reader:
        assert reader.read_scenario_sidecar() == SIDECAR
    other = tmp_path / "other"
    other.mkdir()
    with tool.BundleReader(_bundle(other, None, brotli.compress, [])) as reader:
        assert reader.read_scenario_sidecar() is None


def test_validate_accepts_a_stored_sidecar(tool: Any, brotli: Any, tmp_path: Path) -> None:
    assert tool.main(["validate", str(_bundle(tmp_path, brotli.compress(SIDECAR.encode()), brotli.compress, []))]) == 0


def _validate_errors(tool: Any, path: Path, capsys: Any) -> list[str]:
    assert tool.main(["validate", str(path)]) == 1
    return [line.strip() for line in capsys.readouterr().err.splitlines() if line.strip().startswith("- ")]


def test_validate_flags_a_stored_sidecar_that_does_not_decompress(tool: Any, brotli: Any, tmp_path: Path, capsys: Any) -> None:
    errors = _validate_errors(tool, _bundle(tmp_path, b"not brotli", brotli.compress, []), capsys)

    assert any(e.startswith("- failed to decompress scenario-sidecar.json.br: ") for e in errors)


def test_validate_flags_a_stored_sidecar_that_is_not_json(tool: Any, brotli: Any, tmp_path: Path, capsys: Any) -> None:
    errors = _validate_errors(tool, _bundle(tmp_path, brotli.compress(b"{ not json"), brotli.compress, []), capsys)

    assert any(e.startswith("- scenario-sidecar.json.br is not JSON: ") for e in errors)


def test_trim_keeps_the_stored_sidecar(tool: Any, tmp_path: Path) -> None:
    src = _bundle(tmp_path, b"sidecar", bytes, [0.0, 10.0, 20.0])
    out = tmp_path / "trimmed.zip"

    assert tool.main(["trim", "--max-snapshots", "1", "--out", str(out), str(src)]) == 0

    with zipfile.ZipFile(out) as archive:
        assert archive.read(SIDECAR_ENTRY) == b"sidecar"
