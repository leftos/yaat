# Textual obstacle departure procedures

`build_textual_odps.py` downloads the FAA d-TPP takeoff-minimums PDFs for a cycle, extracts their text and segments it into one record per airport, with the DEPARTURE PROCEDURE text split by runway. It is the first half of coding the textual ODPs into the ARTCC sidecars; turning the runway clauses into legs is a separate step.

## Command

```
uv run tools/odp/build_textual_odps.py extract --volumes SW-2 SW-4 [--cycle 2612] [--cache-dir .tmp/odp] --out <dir>
```

`uv run` reads the script's PEP 723 header, which pins `pdfplumber`; nothing is added to the repo's `pyproject.toml`. ZOA needs SW-2 (California north of the SW-3 split) and SW-4 (Nevada). The volume an airport is in comes from the metafile's per-city `volume` attribute, not from its state, because California is split across SW-2 and SW-3.

The run is deterministic for a cycle and is repeated each cycle, so a refresh is one command.

## Cycle

Without `--cycle`, the tool asks the FAA APRA API (`https://external-api.faa.gov/apra/dtpp/info?edition=current`) for the current edition: the cycle is the last two digits of `editionDate`'s year followed by `editionNumber` zero-padded, so `11/26/2026` with edition 12 is `2612`. When the API cannot be reached, it takes the AIRAC cycle in effect today and uses the `cycle` attribute of that cycle's metafile root.

## Downloads

Everything is cached under `<cache-dir>/<cycle>/` and reused when present:

- `d-TPP_Metafile.xml` from `https://aeronav.faa.gov/d-tpp/<cycle>/xml_data/`. It maps each airport's FAA ident to its ICAO ident and names each volume's takeoff-minimums PDF: the `MIN` records whose `chart_name` is `TAKEOFF MINIMUMS`.
- One `<VOL>TO.PDF` per volume from `https://aeronav.faa.gov/d-tpp/<cycle>/`.

## Extraction

The PDFs carry a text layer. Per page, pdfplumber's words are grouped into columns: a gutter is the widest vertical gap in word coverage in the middle fifth of the page, and a page without one is read as a single column. The FAA pages are set as one justified column. Each column is read top to bottom. The rotated effective-date strips at the page edges and the running header and footer are dropped.

Words that abut with no gap are joined, because pdfplumber ends a word where its font changes (the volumes set the `fl` ligature in another font). Lines whose words are all bold are kept marked, since the airport headings are bold.

## Segmentation

- An airport starts at a bold `CITY, ST` line paired with `AIRPORT NAME (ID)`, in either order (military fields put the name first). A second airport of the same city is headed by its name line alone. A heading whose name line ends `(CON'T)` continues the airport from the previous page.
- A block title opens each part: `TAKEOFF MINIMUMS AND (OBSTACLE) DEPARTURE PROCEDURES` or `DIVERSE VECTOR AREA (RADAR VECTORS)`. The amendment line under it (`AMDT …`, `ORIG …` or a bare date) is the record's `amdt`, the takeoff block's when there are both.
- The section headings are `TAKEOFF MINIMUMS:`, `DEPARTURE PROCEDURE:`, `VCOA:` and `TAKEOFF OBSTACLE NOTES:`, with the misspellings the volumes carry. An older entry's `VCOA Rwy N:` line inside the procedure opens the VCOA section. The diverse vector area text sits directly under its block title.
- Line breaks are joined (a trailing hyphen closes up), whitespace is collapsed, and `Rwy N (CON'T),` continuation prefixes are dropped.

## Runway clauses

`departure_by_runway` maps a runway designator (`"30"`, `"28R"`, `"ALL"`) to its clause, as written, runway prefix included:

- A clause starts at `Rwy N,`, `Rwys N, M,` or `All Rwys` / `All runways` at the start of the text or after a sentence end. `Rwys 26, 30,` gives the same clause to both runways, and `1L/R` gives `1L` and `1R`. A runway named by two clauses gets both, joined.
- A shared tail after the last clause is appended to every clause that ends in an ellipsis (to every clause when none does). It starts at an ellipsis that opens a word (`…all aircraft`), at the second half of a doubled ellipsis (`thence......climb`), at a sentence after the last `thence…`, or at `All aircraft`.
- `Use XXXX DEPARTURE.` gives `referral` `"XXXX"`, with `(RNAV)` and `(OBSTACLE)` qualifiers dropped and several referrals joined with `"; "`. Any runway clauses that follow a referral are still split.
- Text no runway clause claims is filed under `"ALL"`, because the volumes' preamble says takeoff minimums and departure procedures apply to all runways unless otherwise specified. This covers a procedure that names no runway and a leading note such as `Diverse departures NA.`.

## Output

`<out>/<cycle>/<VOL>.json`, UTF-8 with LF line ends and 2-space indent:

```json
{
  "cycle": "2612",
  "volume": "SW-2",
  "source_pdf": "SW2TO.PDF",
  "airports": [
    {
      "ident": "MER",
      "icao": "KMER",
      "city": "ATWATER",
      "state": "CA",
      "name": "CASTLE",
      "amdt": "AMDT 1A 15DEC11 (11349) (FAA)",
      "referral": null,
      "departure_by_runway": {"13": "Rwy 13, climb heading 126° to 2500 …", "31": "Rwy 31, climb heading 306° to 1100 before turning right."},
      "sections": {"takeoff_minimums": "…", "departure_procedure": "…", "vcoa": null, "obstacle_notes": "…", "diverse_vector_area": null}
    }
  ]
}
```

Airports are sorted by FAA ident; an absent section is `null`. When a heading gives only the ICAO ident, the FAA ident comes from the metafile. When the metafile has no ICAO ident, `icao` is the one the heading gives, else `null`.

## Summary

One line per volume:

```
SW-2: <airports> airports, <n> with a departure procedure, <n> referrals, <n> runway clauses, <n> unsplit
```

An airport is unsplit when the text filed under `"ALL"` still names a runway or a `Use … DEPARTURE` referral, which means a clause start was missed. Each one is listed on a following line as `  unsplit <ident>`.

## Tests

```
uv run --with pdfplumber==0.11.11 pytest tools/tests/test_build_textual_odps.py
```

The fixtures in `tools/tests/fixtures/odp/` are single pages cut from the cycle 2612 SW2TO.PDF (public domain), with their records written by hand from the page text.
