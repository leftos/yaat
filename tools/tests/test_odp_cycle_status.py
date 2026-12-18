"""Tests for tools/odp-cycle-status.py.

The tool is a script loaded by path. Its committed Odps tree is redirected into `tmp_path`, and the
FAA APRA dtpp info host goes through `urllib.request.urlopen`, which every test replaces with
`FakeApra`. Nothing here touches the network.
"""

from __future__ import annotations

import importlib.util
import json
import sys
import urllib.error
import urllib.request
from pathlib import Path
from typing import Any

import pytest

TOOLS_DIR = Path(__file__).resolve().parents[1]
TOOL_PATH = TOOLS_DIR / "odp-cycle-status.py"
if str(TOOLS_DIR) not in sys.path:
    sys.path.insert(0, str(TOOLS_DIR))
if str(TOOLS_DIR / "odp") not in sys.path:
    sys.path.insert(0, str(TOOLS_DIR / "odp"))


def _load_module() -> Any:
    spec = importlib.util.spec_from_file_location("odp_cycle_status", TOOL_PATH)
    assert spec is not None and spec.loader is not None
    module = importlib.util.module_from_spec(spec)
    sys.modules["odp_cycle_status"] = module
    spec.loader.exec_module(module)
    return module


tool = _load_module()
API_URL = "https://external-api.faa.gov/apra/dtpp/info?edition=current"
OLDER_CYCLE = "2611"
CURRENT_CYCLE = "2612"
NEWER_CYCLE = "2613"
DECLINED_KEY = "odpCycleDeclined"
EXIT_ERROR = 2
EXIT_BEHIND = 10


class _Response:
    """The slice of an HTTP response the extractor's `_get` reads."""

    def __init__(self, status: int = 200, body: bytes = b"") -> None:
        self.status = status
        self._body = body

    def read(self) -> bytes:
        return self._body

    def __enter__(self) -> _Response:
        return self

    def __exit__(self, *_exc_info: object) -> bool:
        return False


class FakeApra:
    """Stands in for `urllib.request.urlopen` over the FAA APRA dtpp info host."""

    def __init__(self, edition: dict[str, Any] | None = None, network_error: str | None = None, body: bytes | None = None) -> None:
        self.edition = edition
        self.network_error = network_error
        self.body = body
        self.requests: list[str] = []

    def __call__(self, request: urllib.request.Request, timeout: float | None = None) -> _Response:
        self.requests.append(request.full_url)
        if self.network_error is not None:
            raise urllib.error.URLError(self.network_error)
        if request.full_url != API_URL:
            raise AssertionError(f"unexpected request {request.full_url}")
        if self.body is not None:
            return _Response(body=self.body)
        if self.edition is None:
            raise AssertionError("FakeApra needs an edition, a raw body or a network error")
        return _Response(body=json.dumps({"edition": [self.edition]}).encode("utf-8"))


def _edition(edition_date: str, edition_number: int) -> dict[str, Any]:
    return {"editionDate": edition_date, "editionNumber": edition_number}


CURRENT_EDITION = _edition("11/26/2026", 12)
NEXT_EDITION = _edition("12/24/2026", 13)


def _no_network(*_args: object, **_kwargs: object) -> None:
    raise AssertionError("this path must not touch the network")


def _install(monkeypatch: pytest.MonkeyPatch, net: FakeApra) -> FakeApra:
    monkeypatch.setattr(urllib.request, "urlopen", net)
    return net


@pytest.fixture(autouse=True)
def _cache_dir(tmp_path: Path, monkeypatch: pytest.MonkeyPatch) -> None:
    """Keep the extractor's offline fallback cache out of the repository's `.tmp/`."""
    monkeypatch.setattr(tool, "CACHE_DIR", tmp_path / "cache")


def _write_odps(root: Path, artcc: str, ident: str, cycle: str) -> Path:
    folder = root / artcc / "Odps"
    folder.mkdir(parents=True, exist_ok=True)
    path = folder / f"{ident}.json"
    path.write_text(json.dumps({"schema": 1, "airport": ident, "artcc": artcc, "cycle": cycle}), encoding="utf-8")
    return path


def _write_state(path: Path, declined: str, extra: dict[str, object] | None = None) -> Path:
    payload = dict(extra or {})
    payload[DECLINED_KEY] = declined
    path.write_text(json.dumps(payload), encoding="utf-8")
    return path


def test_in_sync_reports_zero(tmp_path: Path, monkeypatch: pytest.MonkeyPatch, capsys: pytest.CaptureFixture[str]) -> None:
    root = tmp_path / "artccs"
    _write_odps(root, "ZOA", "MER", CURRENT_CYCLE)
    _write_odps(root, "ZLA", "AAT", CURRENT_CYCLE)
    net = _install(monkeypatch, FakeApra(CURRENT_EDITION))

    assert tool.main(["--artccs", str(root)]) == 0
    assert capsys.readouterr().out == f"odp-cycle: in sync (committed {CURRENT_CYCLE}, FAA current {CURRENT_CYCLE})\n"
    assert net.requests == [API_URL]


def test_committed_cycle_behind_the_faa_reports_ten(tmp_path: Path, monkeypatch: pytest.MonkeyPatch, capsys: pytest.CaptureFixture[str]) -> None:
    root = tmp_path / "artccs"
    _write_odps(root, "ZOA", "MER", OLDER_CYCLE)
    _install(monkeypatch, FakeApra(CURRENT_EDITION))

    assert tool.main(["--artccs", str(root)]) == EXIT_BEHIND
    assert capsys.readouterr().out == f"odp-cycle: committed {OLDER_CYCLE}, FAA current {CURRENT_CYCLE}: run uv run tools/odp/refresh_odps.py\n"


def test_a_declined_cycle_reports_in_sync(tmp_path: Path, monkeypatch: pytest.MonkeyPatch, capsys: pytest.CaptureFixture[str]) -> None:
    root = tmp_path / "artccs"
    _write_odps(root, "ZOA", "MER", OLDER_CYCLE)
    state = _write_state(tmp_path / "nextup-state.json", CURRENT_CYCLE)
    _install(monkeypatch, FakeApra(CURRENT_EDITION))

    assert tool.main(["--artccs", str(root), "--state", str(state)]) == 0
    assert capsys.readouterr().out == (
        f"odp-cycle: FAA current {CURRENT_CYCLE} is newer than committed {OLDER_CYCLE} but was declined; ODPs stay at {OLDER_CYCLE}\n"
    )


def test_a_cycle_newer_than_the_declined_one_still_reports_ten(
    tmp_path: Path, monkeypatch: pytest.MonkeyPatch, capsys: pytest.CaptureFixture[str]
) -> None:
    root = tmp_path / "artccs"
    _write_odps(root, "ZOA", "MER", OLDER_CYCLE)
    state = _write_state(tmp_path / "nextup-state.json", CURRENT_CYCLE)
    _install(monkeypatch, FakeApra(NEXT_EDITION))

    assert tool.main(["--artccs", str(root), "--state", str(state)]) == EXIT_BEHIND
    assert capsys.readouterr().out == f"odp-cycle: committed {OLDER_CYCLE}, FAA current {NEWER_CYCLE}: run uv run tools/odp/refresh_odps.py\n"


def test_disagreeing_committed_cycles_are_an_error(tmp_path: Path, monkeypatch: pytest.MonkeyPatch, capsys: pytest.CaptureFixture[str]) -> None:
    root = tmp_path / "artccs"
    _write_odps(root, "ZOA", "MER", CURRENT_CYCLE)
    _write_odps(root, "ZLA", "AAT", OLDER_CYCLE)
    monkeypatch.setattr(urllib.request, "urlopen", _no_network)

    assert tool.main(["--artccs", str(root)]) == EXIT_ERROR
    captured = capsys.readouterr()
    assert captured.out == ""
    assert captured.err.startswith("odp-cycle: error:")
    assert "disagree" in captured.err
    assert CURRENT_CYCLE in captured.err
    assert OLDER_CYCLE in captured.err


def test_no_committed_odps_is_an_error(tmp_path: Path, monkeypatch: pytest.MonkeyPatch, capsys: pytest.CaptureFixture[str]) -> None:
    root = tmp_path / "artccs"
    (root / "ZOA").mkdir(parents=True)
    monkeypatch.setattr(urllib.request, "urlopen", _no_network)

    assert tool.main(["--artccs", str(root)]) == EXIT_ERROR
    captured = capsys.readouterr()
    assert captured.out == ""
    assert captured.err.startswith("odp-cycle: error:")
    assert "no committed ODP files" in captured.err


def test_a_file_without_a_cycle_is_an_error(tmp_path: Path, monkeypatch: pytest.MonkeyPatch, capsys: pytest.CaptureFixture[str]) -> None:
    root = tmp_path / "artccs"
    folder = root / "ZOA" / "Odps"
    folder.mkdir(parents=True)
    (folder / "MER.json").write_text(json.dumps({"airport": "MER"}), encoding="utf-8")
    monkeypatch.setattr(urllib.request, "urlopen", _no_network)

    assert tool.main(["--artccs", str(root)]) == EXIT_ERROR
    captured = capsys.readouterr()
    assert captured.out == ""
    assert captured.err.startswith("odp-cycle: error:")
    assert "MER.json" in captured.err


def test_a_network_error_is_an_error(tmp_path: Path, monkeypatch: pytest.MonkeyPatch, capsys: pytest.CaptureFixture[str]) -> None:
    root = tmp_path / "artccs"
    _write_odps(root, "ZOA", "MER", CURRENT_CYCLE)
    _install(monkeypatch, FakeApra(network_error="timed out"))

    assert tool.main(["--artccs", str(root)]) == EXIT_ERROR
    captured = capsys.readouterr()
    assert captured.out == ""
    assert "odp-cycle: error:" in captured.err
    assert "timed out" in captured.err


def test_decline_records_the_cycle_and_keeps_other_keys(tmp_path: Path, monkeypatch: pytest.MonkeyPatch, capsys: pytest.CaptureFixture[str]) -> None:
    state = tmp_path / "state.json"
    state.write_text(json.dumps({"airacPinDeclined": "2611", "orchestrator": "kept"}), encoding="utf-8")
    monkeypatch.setattr(urllib.request, "urlopen", _no_network)

    assert tool.main(["--decline", CURRENT_CYCLE, "--state", str(state)]) == 0
    assert json.loads(state.read_text(encoding="utf-8")) == {DECLINED_KEY: CURRENT_CYCLE, "airacPinDeclined": "2611", "orchestrator": "kept"}
    assert capsys.readouterr().out == f"odp-cycle: declined AIRAC {CURRENT_CYCLE}; asking again only for a newer cycle\n"


def test_decline_creates_a_missing_state_file(tmp_path: Path, monkeypatch: pytest.MonkeyPatch) -> None:
    state = tmp_path / "sub" / "state.json"
    monkeypatch.setattr(urllib.request, "urlopen", _no_network)

    assert tool.main(["--decline", CURRENT_CYCLE, "--state", str(state)]) == 0
    assert state.read_bytes() == b'{\n  "odpCycleDeclined": "2612"\n}\n'


def test_decline_without_state_is_an_argparse_error() -> None:
    with pytest.raises(SystemExit) as failure:
        tool.main(["--decline", CURRENT_CYCLE])
    assert failure.value.code == EXIT_ERROR


def test_decline_rejects_a_malformed_cycle(tmp_path: Path, monkeypatch: pytest.MonkeyPatch, capsys: pytest.CaptureFixture[str]) -> None:
    state = tmp_path / "state.json"
    monkeypatch.setattr(urllib.request, "urlopen", _no_network)

    assert tool.main(["--decline", "26X2", "--state", str(state)]) == EXIT_ERROR
    assert "26X2" in capsys.readouterr().err
    assert not state.exists()


@pytest.mark.parametrize(
    "body",
    [
        b'{"edition": null}',
        b"[]",
        json.dumps({"edition": [{"editionDate": None, "editionNumber": 12}]}).encode("utf-8"),
    ],
)
def test_a_malformed_apra_reply_is_an_error(body: bytes, tmp_path: Path, monkeypatch: pytest.MonkeyPatch, capsys: pytest.CaptureFixture[str]) -> None:
    root = tmp_path / "artccs"
    _write_odps(root, "ZOA", "MER", CURRENT_CYCLE)
    _install(monkeypatch, FakeApra(body=body))

    assert tool.main(["--artccs", str(root)]) == EXIT_ERROR
    captured = capsys.readouterr()
    assert captured.out == ""
    assert captured.err.startswith("odp-cycle: error:")
    assert "malformed" in captured.err
    assert "APRA" in captured.err


def test_a_decline_write_failure_is_an_error(tmp_path: Path, monkeypatch: pytest.MonkeyPatch, capsys: pytest.CaptureFixture[str]) -> None:
    state = tmp_path / "state.json"
    monkeypatch.setattr(urllib.request, "urlopen", _no_network)

    def refuse_write(_path: Path, _payload: dict) -> None:
        raise PermissionError("Permission denied")

    monkeypatch.setattr(tool, "write_json_atomic", refuse_write)

    assert tool.main(["--decline", CURRENT_CYCLE, "--state", str(state)]) == EXIT_ERROR
    captured = capsys.readouterr()
    assert captured.out == ""
    assert captured.err == f"odp-cycle: error: cannot write {state}: Permission denied\n"
