"""Tests for tools/odp/refresh_odps.py, the one-command textual ODP refresh.

The metafile and PDF downloads are stubbed at the extractor's `fetch` and `extract_volume` seams, the
FAA APRA host goes through `urllib.request.urlopen`, and the NASR zip is built from the export tests'
row-cut fixtures. Nothing here touches the network.
"""

from __future__ import annotations

import importlib.util
import json
import sys
import urllib.request
import zipfile
from pathlib import Path
from typing import Any

import pytest

TOOLS_DIR = Path(__file__).resolve().parents[1]
FIXTURES = Path(__file__).resolve().parent / "fixtures" / "odp"
NASR_FIXTURES = FIXTURES / "nasr"
if str(TOOLS_DIR) not in sys.path:
    sys.path.insert(0, str(TOOLS_DIR))
if str(TOOLS_DIR / "odp") not in sys.path:
    sys.path.insert(0, str(TOOLS_DIR / "odp"))

import nasr  # noqa: E402  (imported after the sys.path entries above)


def _load_module() -> Any:
    spec = importlib.util.spec_from_file_location("refresh_odps", TOOLS_DIR / "odp" / "refresh_odps.py")
    assert spec is not None and spec.loader is not None
    module = importlib.util.module_from_spec(spec)
    sys.modules["refresh_odps"] = module
    spec.loader.exec_module(module)
    return module


refresh = _load_module()
METAFILE_XML = (
    '<digital_tpp cycle="2612">'
    '<state_code><city_name volume="SW-2"><airport_name apt_ident="MER" icao_ident="KMER">'
    "<record><chart_code>MIN</chart_code><chart_name>TAKEOFF MINIMUMS</chart_name><pdf_name>SW2TO.PDF</pdf_name></record>"
    "</airport_name></city_name></state_code>"
    '<state_code><city_name volume="SW-4"><airport_name apt_ident="LAS" icao_ident="KLAS">'
    "<record><chart_code>MIN</chart_code><chart_name>TAKEOFF MINIMUMS</chart_name><pdf_name>SW4TO.PDF</pdf_name></record>"
    "</airport_name></city_name></state_code>"
    '<state_code><city_name volume="AK-1"><airport_name apt_ident="ANC" icao_ident="PANC">'
    "<record><chart_code>MIN</chart_code><chart_name>TAKEOFF MINIMUMS</chart_name><pdf_name>AKTO.PDF</pdf_name></record>"
    "</airport_name></city_name></state_code>"
    "</digital_tpp>"
)
EMPTY_METAFILE_XML = (
    '<digital_tpp cycle="2612"><state_code><city_name volume="SW-2">'
    '<airport_name apt_ident="MER"></airport_name></city_name></state_code></digital_tpp>'
)
ZSE_SUMMARY = "ZSE: 0 airports, 0 procedures, 0 parsed, 0 referrals (0 unresolved), 0 minimum altitudes (0 unknown), 0 VCOAs (0 without minimums)"


class _Response:
    """The slice of an HTTP response the extractor's `_get` reads."""

    def __init__(self, body: bytes = b"") -> None:
        self._body = body

    def read(self) -> bytes:
        return self._body

    def __enter__(self) -> _Response:
        return self

    def __exit__(self, *_exc_info: object) -> bool:
        return False


class FakeApra:
    """Stands in for `urllib.request.urlopen` over the FAA APRA dtpp info host."""

    def __init__(self, edition: dict[str, Any]) -> None:
        self.edition = edition
        self.requests: list[str] = []

    def __call__(self, request: urllib.request.Request, timeout: float | None = None) -> _Response:
        self.requests.append(request.full_url)
        return _Response(body=json.dumps({"edition": [self.edition]}).encode("utf-8"))


class FakeFetcher:
    """Stands in for the extractor's `fetch`: writes the metafile, refuses any PDF download."""

    def __init__(self, xml: str) -> None:
        self.xml = xml
        self.urls: list[str] = []

    def __call__(self, url: str, dest: Path) -> Path:
        self.urls.append(url)
        if not url.endswith("d-TPP_Metafile.xml"):
            raise AssertionError(f"unexpected download {url}")
        dest.parent.mkdir(parents=True, exist_ok=True)
        dest.write_text(self.xml, encoding="utf-8")
        return dest


class FakeExtractor:
    """Stands in for the extractor's `extract_volume`: records each call and writes an empty volume."""

    def __init__(self) -> None:
        self.calls: list[tuple[str, str]] = []

    def __call__(self, volume: str, cycle: str, metafile: Any, cache_dir: Path, out_dir: Path) -> list[str]:
        self.calls.append((volume, cycle))
        out = out_dir / cycle / f"{volume}.json"
        out.parent.mkdir(parents=True, exist_ok=True)
        out.write_text(json.dumps({"cycle": cycle, "volume": volume, "airports": []}), encoding="utf-8")
        return [f"{volume}: 0 airports"]


def _write_nasr_zip(cache_dir: Path, cycle: str) -> None:
    folder = cache_dir / cycle
    folder.mkdir(parents=True, exist_ok=True)
    with zipfile.ZipFile(folder / nasr.zip_name(cycle), "w") as archive:
        for table in nasr.TABLES:
            archive.write(NASR_FIXTURES / table, table)


def test_refresh_extracts_every_metafile_volume_and_exports_every_artcc_folder(
    tmp_path: Path, monkeypatch: pytest.MonkeyPatch, capsys: pytest.CaptureFixture[str]
) -> None:
    cache, out = tmp_path / "cache", tmp_path / "out"
    (out / "ZOA" / "Odps").mkdir(parents=True)
    stale = out / "ZOA" / "Odps" / "STALE.json"
    stale.write_text("{}", encoding="utf-8")
    (out / "ZSE").mkdir(parents=True)
    (out / "README.md").write_text("not an ARTCC\n", encoding="utf-8")
    (cache / "extract" / "2612").mkdir(parents=True)
    (cache / "extract" / "2612" / "OLD.json").write_text("{}", encoding="utf-8")
    (cache / "legs" / "2612").mkdir(parents=True)
    (cache / "legs" / "2612" / "OLD.legs.json").write_text("{}", encoding="utf-8")
    _write_nasr_zip(cache, "2612")
    fetcher = FakeFetcher(METAFILE_XML)
    extractor = FakeExtractor()
    monkeypatch.setattr(refresh.odps, "fetch", fetcher)
    monkeypatch.setattr(refresh.odps, "extract_volume", extractor)

    refresh.main(["--cycle", "2612", "--cache-dir", str(cache), "--out", str(out)])

    assert sorted(extractor.calls) == [("AK-1", "2612"), ("SW-2", "2612"), ("SW-4", "2612")]
    assert fetcher.urls == ["https://aeronav.faa.gov/d-tpp/2612/xml_data/d-TPP_Metafile.xml"]
    lines = capsys.readouterr().out.splitlines()
    assert [line.split(":")[0] for line in lines if not line.startswith("  ")] == ["ZOA", "ZSE"]
    assert lines[0].startswith("ZOA: 0 airports, 0 procedures")
    assert lines[1] == f"  removed {stale.as_posix()}"
    assert lines[2] == ZSE_SUMMARY
    assert not stale.exists()
    assert sorted(path.name for path in (cache / "extract" / "2612").glob("*.json")) == ["AK-1.json", "SW-2.json", "SW-4.json"]
    assert sorted(path.name for path in (cache / "legs" / "2612").glob("*.legs.json")) == ["AK-1.legs.json", "SW-2.legs.json", "SW-4.legs.json"]
    assert sorted(path.name for path in tmp_path.iterdir()) == ["cache", "out"]


def test_refresh_resolves_the_current_cycle_when_omitted(tmp_path: Path, monkeypatch: pytest.MonkeyPatch, capsys: pytest.CaptureFixture[str]) -> None:
    cache, out = tmp_path / "cache", tmp_path / "out"
    (out / "ZOA").mkdir(parents=True)
    _write_nasr_zip(cache, "2613")
    fetcher = FakeFetcher(METAFILE_XML)
    extractor = FakeExtractor()
    net = FakeApra({"editionDate": "12/24/2026", "editionNumber": 13})
    monkeypatch.setattr(refresh.odps, "fetch", fetcher)
    monkeypatch.setattr(refresh.odps, "extract_volume", extractor)
    monkeypatch.setattr(urllib.request, "urlopen", net)

    refresh.main(["--cache-dir", str(cache), "--out", str(out)])

    assert net.requests == [refresh.odps.API_URL]
    assert fetch_url(fetcher) == "https://aeronav.faa.gov/d-tpp/2613/xml_data/d-TPP_Metafile.xml"
    assert extractor.calls == [("AK-1", "2613"), ("SW-2", "2613"), ("SW-4", "2613")]
    assert capsys.readouterr().out.splitlines()[0].startswith("ZOA: 0 airports, 0 procedures")


def fetch_url(fetcher: FakeFetcher) -> str:
    """Return the single URL the fake fetcher was asked for."""
    assert len(fetcher.urls) == 1
    return fetcher.urls[0]


def test_refresh_without_artcc_folders_exits_naming_the_root(tmp_path: Path, monkeypatch: pytest.MonkeyPatch) -> None:
    cache, out = tmp_path / "cache", tmp_path / "out"
    out.mkdir()
    monkeypatch.setattr(refresh.odps, "fetch", lambda url, dest: (_ for _ in ()).throw(AssertionError("no download expected")))

    with pytest.raises(SystemExit, match="no ARTCC folders"):
        refresh.main(["--cycle", "2612", "--cache-dir", str(cache), "--out", str(out)])


def test_refresh_errors_when_the_metafile_lists_no_volumes(tmp_path: Path, monkeypatch: pytest.MonkeyPatch) -> None:
    cache, out = tmp_path / "cache", tmp_path / "out"
    (out / "ZOA").mkdir(parents=True)
    (cache / "2612").mkdir(parents=True)
    (cache / "2612" / "d-TPP_Metafile.xml").write_text(EMPTY_METAFILE_XML, encoding="utf-8")

    with pytest.raises(SystemExit, match="no TAKEOFF MINIMUMS volumes"):
        refresh.main(["--cycle", "2612", "--cache-dir", str(cache), "--out", str(out)])
