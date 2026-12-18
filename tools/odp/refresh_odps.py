# /// script
# requires-python = ">=3.13"
# dependencies = ["pdfplumber==0.11.11"]
# ///
"""Refresh every textual ODP for a d-TPP cycle in one command: extract, parse and export.

    uv run tools/odp/refresh_odps.py [--cycle YYNN] [--cache-dir .tmp/odp] [--out src/Yaat.Sim/Data/ARTCCs]

Every volume the cycle's d-TPP metafile lists is extracted, every extracted volume is parsed, and every
ARTCC folder under --out is exported. The export removes the Odps files it did not write in each named
ARTCC folder, so a refresh runs every volume and every region together. Intermediate files stay under
--cache-dir; only the export writes under --out.
"""

from __future__ import annotations

import argparse
import shutil
import sys
from collections.abc import Sequence
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parent))

import build_textual_odps as odps
import odp_export

DEFAULT_CACHE_DIR = Path(".tmp/odp")
DEFAULT_OUT = Path("src/Yaat.Sim/Data/ARTCCs")
EXTRACT_DIR = "extract"
LEGS_DIR = "legs"


def artcc_folders(out_dir: Path) -> list[str]:
    """Return the ARTCC ids that have a folder under the ARTCCs data root.

    Args:
        out_dir: The ARTCCs data root, e.g. `src/Yaat.Sim/Data/ARTCCs`.

    Returns:
        The sorted folder names, e.g. `["ZAB", "ZAN"]`.

    Raises:
        SystemExit: If the root is missing or holds no folders.
    """
    if not out_dir.is_dir():
        raise SystemExit(f"{out_dir}: no ARTCC folders to export")
    artccs = sorted(path.name for path in out_dir.iterdir() if path.is_dir())
    if not artccs:
        raise SystemExit(f"{out_dir}: no ARTCC folders to export")
    return artccs


def metafile_volumes(cycle: str, cache_dir: Path) -> tuple[odps.Metafile, list[str]]:
    """Fetch the cycle's d-TPP metafile and return it with every volume that has a takeoff-minimums pdf.

    Args:
        cycle: The d-TPP cycle, YYNN.
        cache_dir: The download cache; the metafile goes to `{cache_dir}/{cycle}/`.

    Returns:
        The parsed metafile and the sorted volume names.

    Raises:
        SystemExit: If the metafile lists no volume with a TAKEOFF MINIMUMS pdf.
    """
    url = f"{odps.DTPP_URL}/{cycle}/xml_data/{odps.METAFILE}"
    metafile = odps.parse_metafile(odps.fetch(url, cache_dir / cycle / odps.METAFILE))
    volumes = sorted(metafile.pdfs_by_volume)
    if not volumes:
        raise SystemExit(f"{cycle}: the metafile lists no TAKEOFF MINIMUMS volumes")
    return metafile, volumes


def clear_cycle_dir(directory: Path) -> None:
    """Remove a previous run's intermediate folder for the cycle, so no stale volume is parsed or exported.

    Args:
        directory: The cycle folder to remove; a missing folder is fine.
    """
    if directory.exists():
        shutil.rmtree(directory)


def refresh(cycle: str, cache_dir: Path, out_dir: Path) -> list[str]:
    """Extract and parse every metafile volume for the cycle, then export every ARTCC folder under `out_dir`.

    Args:
        cycle: The d-TPP cycle, YYNN.
        cache_dir: The download cache and the home of the intermediate extract and parse output.
        out_dir: The ARTCCs data root the export writes into.

    Returns:
        The export's summary lines.
    """
    artccs = artcc_folders(out_dir)
    metafile, volumes = metafile_volumes(cycle, cache_dir)
    extract_root = cache_dir / EXTRACT_DIR
    legs_root = cache_dir / LEGS_DIR
    clear_cycle_dir(extract_root / cycle)
    clear_cycle_dir(legs_root / cycle)
    for volume in volumes:
        odps.extract_volume(volume, cycle, metafile, cache_dir, extract_root)
    odps.parse_command(extract_root / cycle, legs_root)
    return odp_export.export_command(legs_root / cycle, artccs, cache_dir, out_dir)


def _parse_args(argv: Sequence[str] | None) -> argparse.Namespace:
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("--cycle", help="d-TPP cycle YYNN; default: the current edition the FAA publishes")
    parser.add_argument("--cache-dir", type=Path, default=DEFAULT_CACHE_DIR, help="download cache and intermediate files")
    parser.add_argument("--out", type=Path, default=DEFAULT_OUT, help="the ARTCCs data root to export into")
    return parser.parse_args(argv)


def main(argv: Sequence[str] | None = None) -> None:
    """Run the refresh for the cycle and print the export's summary."""
    args = _parse_args(argv)
    cycle = args.cycle or odps.resolve_cycle(args.cache_dir)
    print("\n".join(refresh(cycle, args.cache_dir, args.out)))


if __name__ == "__main__":
    main()
