"""Tests for tools/aeroapi_stand_types.py, the KSFO stand-to-types table built from FlightAware AeroAPI pages.

The module lives beside scripts rather than in an installed package, so it is loaded by path. No test reaches the network.
"""

from __future__ import annotations

import importlib.util
import json
import sys
from pathlib import Path
from typing import Any

import pytest

TOOLS_DIR = Path(__file__).resolve().parents[1]
FIXTURE = Path(__file__).resolve().parent / "fixtures" / "aeroapi-ksfo-departures-page.json"
EXIT_USAGE = 2
EXIT_FAILURE = 2
PAGE_URL = "https://aeroapi.flightaware.com/aeroapi/airports/KSFO/flights/departures?start=2026-12-15T00:00:00Z"
EXPECTED_ATTEMPTS = 2


def _load_module() -> Any:
    spec = importlib.util.spec_from_file_location("aeroapi_stand_types", TOOLS_DIR / "aeroapi_stand_types.py")
    assert spec is not None and spec.loader is not None
    module = importlib.util.module_from_spec(spec)
    sys.modules["aeroapi_stand_types"] = module
    spec.loader.exec_module(module)
    return module


stand_types = _load_module()


def _departure(flight_id: str, gate: str | None, aircraft_type: str | None, off: str = "2026-12-15T12:00:00Z") -> dict[str, Any]:
    return {
        "fa_flight_id": flight_id,
        "ident": "UAL1",
        "aircraft_type": aircraft_type,
        "gate_origin": gate,
        "gate_destination": "C3",
        "origin": {"code_icao": "KSFO"},
        "destination": {"code_icao": "KLAX"},
        "actual_off": off,
        "actual_on": None,
    }


def _arrival(flight_id: str, gate: str | None, aircraft_type: str | None, on: str = "2026-12-15T13:00:00Z") -> dict[str, Any]:
    return {
        "fa_flight_id": flight_id,
        "ident": "UAL2",
        "aircraft_type": aircraft_type,
        "gate_origin": "C3",
        "gate_destination": gate,
        "origin": {"code_icao": "KLAX"},
        "destination": {"code_icao": "KSFO"},
        "actual_off": None,
        "actual_on": on,
    }


def _page(kind: str, flights: list[dict[str, Any]]) -> tuple[str, dict[str, Any]]:
    return kind, {kind: flights, "links": None, "num_pages": 1}


def test_counts_types_per_gate_from_the_departure_origin_and_the_arrival_destination() -> None:
    pages = [
        _page("departures", [_departure("d1", "A1", "B738"), _departure("d2", "A1", "A320"), _departure("d3", "A1", "A320")]),
        _page("arrivals", [_arrival("a1", "B10", "B77W")]),
    ]

    table = stand_types.build_table(pages, "KSFO")

    assert table["gates"] == {"A1": {"A320": 2, "B738": 1}, "B10": {"B77W": 1}}
    assert table["airport"] == "KSFO"
    assert table["source"] == "FlightAware AeroAPI"


def test_upper_cases_and_trims_the_gate() -> None:
    pages = [_page("departures", [_departure("d1", " a1 ", "B738"), _departure("d2", "A1", "B738")])]

    assert stand_types.build_table(pages, "KSFO")["gates"] == {"A1": {"B738": 2}}


def test_dedupes_a_flight_that_appears_twice() -> None:
    flight = _departure("d1", "A1", "B738")
    pages = [_page("departures", [flight]), _page("departures", [dict(flight), _departure("d2", "A1", "B738")])]

    table = stand_types.build_table(pages, "KSFO")

    assert table["gates"] == {"A1": {"B738": 2}}
    assert table["flights"] == len({"d1", "d2"})


def test_skips_a_flight_with_a_null_gate_or_type() -> None:
    pages = [
        _page("departures", [_departure("d1", None, "B738"), _departure("d2", "A1", None), _departure("d3", "A1", "A320")]),
        _page("arrivals", [_arrival("a1", None, "B77W"), _arrival("a2", "B10", None)]),
    ]

    table = stand_types.build_table(pages, "KSFO")

    assert table["gates"] == {"A1": {"A320": 1}}
    assert table["flights"] == 1


def test_sorts_gates_ordinally_and_types_by_count_then_name() -> None:
    pages = [
        _page(
            "departures",
            [
                _departure("d1", "B2", "B738"),
                _departure("d2", "A10", "A320"),
                _departure("d3", "A1", "B738"),
                _departure("d4", "A1", "A320"),
                _departure("d5", "a1", "E175"),
                _departure("d6", "A1", "E175"),
            ],
        )
    ]

    gates = stand_types.build_table(pages, "KSFO")["gates"]

    assert list(gates) == ["A1", "A10", "B2"]
    assert list(gates["A1"]) == ["E175", "A320", "B738"]


def test_from_and_to_span_the_used_flights() -> None:
    pages = [
        _page("departures", [_departure("d1", "A1", "B738", off="2026-12-14T08:00:00Z"), _departure("d2", None, "B738", off="2026-12-01T00:00:00Z")]),
        _page("arrivals", [_arrival("a1", "A2", "A320", on="2026-12-15T22:30:00Z")]),
    ]

    table = stand_types.build_table(pages, "KSFO")

    assert table["from"] == "2026-12-14T08:00:00Z"
    assert table["to"] == "2026-12-15T22:30:00Z"


def test_builds_from_a_real_departures_page() -> None:
    page = json.loads(FIXTURE.read_text(encoding="utf-8"))
    usable = {f["fa_flight_id"] for f in page["departures"] if f["gate_origin"] and f["aircraft_type"]}

    table = stand_types.build_table([("departures", page)], "KSFO")

    assert table["flights"] == len(usable)
    assert all(gate == gate.strip().upper() for gate in table["gates"])


def test_table_command_reads_the_cache_and_writes_lf_json(tmp_path: Path) -> None:
    cache = tmp_path / "cache"
    cache.mkdir()
    (cache / "KSFO-departures-0001.json").write_text(json.dumps(_page("departures", [_departure("d1", "A1", "B738")])[1]), encoding="utf-8")
    (cache / "KSFO-arrivals-0001.json").write_text(json.dumps(_page("arrivals", [_arrival("a1", "A1", "A320")])[1]), encoding="utf-8")
    out = tmp_path / "table.json"

    assert stand_types.main(["table", "--airport", "KSFO", "--cache-dir", str(cache), "--out", str(out)]) == 0

    raw = out.read_bytes()
    assert b"\r" not in raw
    assert raw.endswith(b"}\n")
    assert b'\n  "gates": {' in raw
    assert json.loads(raw)["gates"] == {"A1": {"A320": 1, "B738": 1}}


def test_pull_refuses_more_than_ten_days(tmp_path: Path, monkeypatch: pytest.MonkeyPatch) -> None:
    def no_network(*_args: object, **_kwargs: object) -> None:
        raise AssertionError("pull reached the network")

    monkeypatch.setattr(stand_types.urllib.request, "urlopen", no_network)
    monkeypatch.setenv("FLIGHTAWARE_API_KEY", "test-key")

    with pytest.raises(SystemExit) as refused:
        stand_types.main(["pull", "--airport", "KSFO", "--days", "11", "--cache-dir", str(tmp_path)])

    assert refused.value.code == EXIT_USAGE
    assert not any(tmp_path.iterdir())


class _Response:
    def __init__(self, body: bytes) -> None:
        self._body = body

    def __enter__(self) -> _Response:
        return self

    def __exit__(self, *_args: object) -> None:
        return None

    def read(self) -> bytes:
        return self._body


def _http_error(url: str, code: int) -> Any:
    return stand_types.urllib.error.HTTPError(url, code, "server error", {}, None)


def test_retries_a_503_and_returns_the_following_response(monkeypatch: pytest.MonkeyPatch) -> None:
    responses: list[Any] = [_http_error(PAGE_URL, 503), _Response(b'{"departures": []}')]
    calls: list[str] = []
    sleeps: list[float] = []

    def fake_urlopen(request: Any, timeout: int = 0) -> Any:
        calls.append(request.full_url)
        response = responses.pop(0)
        if isinstance(response, Exception):
            raise response
        return response

    monkeypatch.setattr(stand_types.urllib.request, "urlopen", fake_urlopen)
    monkeypatch.setattr(stand_types.time, "sleep", sleeps.append)
    monkeypatch.setattr(stand_types.time, "monotonic", lambda: 0.0)

    body = stand_types.Fetcher("test-key").get(PAGE_URL, "KSFO-departures-0001.json")

    assert body == b'{"departures": []}'
    assert len(calls) == EXPECTED_ATTEMPTS
    assert sleeps == [stand_types.RATE_LIMIT_WAIT_S, stand_types.REQUEST_SPACING_S]


def test_pull_exits_after_four_503s_naming_the_page(tmp_path: Path, monkeypatch: pytest.MonkeyPatch, capsys: pytest.CaptureFixture[str]) -> None:
    calls: list[str] = []
    sleeps: list[float] = []

    def always_503(request: Any, timeout: int = 0) -> Any:
        calls.append(request.full_url)
        raise _http_error(request.full_url, 503)

    monkeypatch.setattr(stand_types.urllib.request, "urlopen", always_503)
    monkeypatch.setattr(stand_types.time, "sleep", sleeps.append)
    monkeypatch.setattr(stand_types.time, "monotonic", lambda: 0.0)
    monkeypatch.setenv("FLIGHTAWARE_API_KEY", "test-key")

    code = stand_types.main(["pull", "--airport", "KSFO", "--days", "1", "--cache-dir", str(tmp_path)])

    assert code == EXIT_FAILURE
    assert len(calls) == stand_types.RATE_LIMIT_RETRIES + 1
    assert sleeps.count(stand_types.RATE_LIMIT_WAIT_S) == stand_types.RATE_LIMIT_RETRIES
    error = capsys.readouterr().err
    assert "HTTP 503" in error
    assert "KSFO-departures-0001.json" in error
    assert not any(tmp_path.iterdir())


def test_aircraft_types_in_a_built_table_are_stripped() -> None:
    page = json.loads(FIXTURE.read_text(encoding="utf-8"))

    table = stand_types.build_table([("departures", page)], "KSFO")

    aircraft_types = [aircraft_type for counts in table["gates"].values() for aircraft_type in counts]
    assert aircraft_types
    assert all(aircraft_type == aircraft_type.strip() for aircraft_type in aircraft_types)


def test_pull_strips_the_key_and_never_prints_it(tmp_path: Path, monkeypatch: pytest.MonkeyPatch, capsys: pytest.CaptureFixture[str]) -> None:
    requests: list[Any] = []

    def fake_urlopen(request: Any, timeout: int = 0) -> Any:
        requests.append(request)
        return _Response(b'{"departures": [], "arrivals": [], "links": null}')

    monkeypatch.setattr(stand_types.urllib.request, "urlopen", fake_urlopen)
    monkeypatch.setenv("FLIGHTAWARE_API_KEY", "test-key\n")

    code = stand_types.main(["pull", "--airport", "KSFO", "--days", "1", "--cache-dir", str(tmp_path)])

    captured = capsys.readouterr()
    assert code == 0
    assert len(requests) == len(stand_types.KINDS)
    assert all(request.get_header("X-apikey") == "test-key" for request in requests)
    assert "test-key" not in captured.out
    assert "test-key" not in captured.err


def test_pull_refuses_a_key_with_control_characters_without_echoing_it(
    tmp_path: Path, monkeypatch: pytest.MonkeyPatch, capsys: pytest.CaptureFixture[str]
) -> None:
    def no_network(*_args: object, **_kwargs: object) -> None:
        raise AssertionError("pull reached the network")

    monkeypatch.setattr(stand_types.urllib.request, "urlopen", no_network)
    monkeypatch.setenv("FLIGHTAWARE_API_KEY", "bad\x07secret")

    code = stand_types.main(["pull", "--airport", "KSFO", "--days", "1", "--cache-dir", str(tmp_path)])

    captured = capsys.readouterr()
    assert code == EXIT_FAILURE
    assert "FLIGHTAWARE_API_KEY is not a valid key" in captured.err
    assert "bad" not in captured.out + captured.err
    assert "secret" not in captured.out + captured.err
    assert not any(tmp_path.iterdir())


def test_retries_a_connection_reset_and_returns_the_following_response(monkeypatch: pytest.MonkeyPatch) -> None:
    outcomes: list[Any] = [ConnectionResetError("reset"), _Response(b'{"departures": []}')]
    calls: list[str] = []
    sleeps: list[float] = []

    def fake_urlopen(request: Any, timeout: int = 0) -> Any:
        calls.append(request.full_url)
        outcome = outcomes.pop(0)
        if isinstance(outcome, Exception):
            raise outcome
        return outcome

    monkeypatch.setattr(stand_types.urllib.request, "urlopen", fake_urlopen)
    monkeypatch.setattr(stand_types.time, "sleep", sleeps.append)
    monkeypatch.setattr(stand_types.time, "monotonic", lambda: 0.0)

    body = stand_types.Fetcher("test-key").get(PAGE_URL, "KSFO-departures-0001.json")

    assert body == b'{"departures": []}'
    assert len(calls) == EXPECTED_ATTEMPTS
    assert sleeps == [stand_types.RATE_LIMIT_WAIT_S, stand_types.REQUEST_SPACING_S]


def test_pull_exits_after_four_connection_resets_naming_the_type(
    tmp_path: Path, monkeypatch: pytest.MonkeyPatch, capsys: pytest.CaptureFixture[str]
) -> None:
    calls: list[str] = []
    sleeps: list[float] = []

    def always_reset(request: Any, timeout: int = 0) -> Any:
        calls.append(request.full_url)
        raise ConnectionResetError("reset")

    monkeypatch.setattr(stand_types.urllib.request, "urlopen", always_reset)
    monkeypatch.setattr(stand_types.time, "sleep", sleeps.append)
    monkeypatch.setattr(stand_types.time, "monotonic", lambda: 0.0)
    monkeypatch.setenv("FLIGHTAWARE_API_KEY", "test-key")

    code = stand_types.main(["pull", "--airport", "KSFO", "--days", "1", "--cache-dir", str(tmp_path)])

    assert code == EXIT_FAILURE
    assert len(calls) == stand_types.RATE_LIMIT_RETRIES + 1
    assert sleeps.count(stand_types.RATE_LIMIT_WAIT_S) == stand_types.RATE_LIMIT_RETRIES
    error = capsys.readouterr().err
    assert "ConnectionResetError for KSFO-departures-0001.json" in error
    assert "test-key" not in error
    assert not any(tmp_path.iterdir())


def test_pull_rejects_a_non_json_page_without_caching_it(tmp_path: Path, monkeypatch: pytest.MonkeyPatch, capsys: pytest.CaptureFixture[str]) -> None:
    def html_page(request: Any, timeout: int = 0) -> Any:
        return _Response(b"<html>not json</html>")

    monkeypatch.setattr(stand_types.urllib.request, "urlopen", html_page)
    monkeypatch.setenv("FLIGHTAWARE_API_KEY", "test-key")

    code = stand_types.main(["pull", "--airport", "KSFO", "--days", "1", "--cache-dir", str(tmp_path)])

    assert code == EXIT_FAILURE
    assert "KSFO-departures-0001.json" in capsys.readouterr().err
    assert not any(tmp_path.iterdir())
