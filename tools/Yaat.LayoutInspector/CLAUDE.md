# CLAUDE.md

This file provides guidance to Claude Code (claude.ai/code) when working with code in this repository.

## What This Is

Yaat.LayoutInspector is a CLI tool for querying and visualizing airport ground graphs parsed from GeoJSON, **and** for post-hoc analysis of per-tick aircraft state JSON recordings written by `Yaat.Sim.Tests.Helpers.TickRecorder`. It loads an airport layout via `GeoJsonParser` from `Yaat.Sim`, exposes queries over nodes/edges/taxiways/runways/exits/paths, renders interactive HTML maps, and prints tick-by-tick text tables. Primary use: debugging ground/taxi/exit bugs in the YAAT simulator.

## Build & Run

```bash
dotnet build
dotnet run -- <geojson-path> [flags]
```

GeoJSON files are sourced two ways: pass a positional `<geojson-path>` (e.g. `tests/Yaat.Sim.Tests/TestData/oak.geojson`) or `--airport <FAA>` (e.g. `--airport OAK`) which fetches from the vNAS training-airports API and caches under `%LOCALAPPDATA%/yaat/cache/airports/` via `AirportLayoutDownloader`. The two forms are mutually exclusive. NavData is auto-discovered from `tests/Yaat.Sim.Tests/TestData/` (walks up to `yaat.slnx`); override with `--navdata <dir>`.

## Architecture

```
Program.cs                  Thin entry point: parse args → bootstrap → dispatch ICommand
CliOptions.cs               Options record + TryParse (all arg parsing lives here)
UsageText.cs                --help output
Bootstrap.cs                NavData + debug logger wiring
Commands/
  ICommand.cs               int Execute(LayoutAnalyzer, CliOptions)
  HtmlRenderCommand.cs      --html <path>: render interactive HTML
  DumpCommand.cs            --dump: full layout JSON
  QueryCommand.cs           Default text/json query dispatch (--taxiway, --runway, etc.)
  TickTableCommand.cs       --tick-table / --tick-summary: JSON → stdout text table
  ArcsCommand.cs            --arcs: every fillet arc, tightest effective radius first
Tick/
  TickDataRow.cs            Shared record for one TickRecorder JSON tick event
  TickJsonReader.cs         TickRecorder JSON (TickRecording) → List<TickDataRow>
  RunwayReference.cs        Runway centerline for xteFt / hdgErr columns
  HoldShortResolver.cs      Resolve --tick-hold-shorts names → GroundNode + distance math
LayoutAnalyzer.cs           Core query engine over AirportGroundLayout (from Yaat.Sim)
QueryResults.cs             Record DTOs for all query results
IFormatter.cs               Output interface: text vs JSON
TextFormatter.cs            Human-readable stdout for query results
JsonFormatter.cs            JSON stdout for query results
TickTableFormatter.cs       Fixed-width stdout for tick-table / tick-summary
HtmlRenderer.cs             Interactive HTML+Canvas rendering; uses inspector-template.html
inspector-template.html     Client-side pan/zoom/tick-overlay; URL-hash persisted view
```

**Data flow:** GeoJSON file -> `GeoJsonParser.Parse()` -> `AirportGroundLayout` -> `LayoutAnalyzer` wraps it -> `ICommand.Execute` reads options and produces output through a formatter or renderer.

**Output modes are mutually exclusive:** `--html` → `HtmlRenderCommand`; `--dump` → `DumpCommand`; `--tick-table`/`--tick-summary` → `TickTableCommand`; `--arcs` → `ArcsCommand`; otherwise → `QueryCommand` (text or `--json`).

## Key Flags

### Graph queries
| Flag | Purpose |
|------|---------|
| `--node N` | Single node detail with edges |
| `--taxiway T` | All nodes/edges on a taxiway |
| `--runway 28R` | Centerline + hold-short nodes |
| `--exits 28R` | BFS-discovered exits with angle/side/high-speed classification |
| `--bfs N T` | BFS trace from node N through taxiway T to hold-short |
| `--pathfinder N T1 T2 ...` | Resolve explicit taxi route with diagnostic trace, resolved segments, the route's `HoldShortPoint`s (node, runway/taxiway target, reason, cleared flag) and its `Warnings` (connector insertions, unhonoured hints) |
| `--pf-start-heading <deg>` | Aircraft true heading at the start node for `--pathfinder` — the runtime's `ExplicitPathOptions.StartHeadingTrue`; without it the first-hop heading bias is off and a probe can pick a connector behind the aircraft that the runtime would not |
| `--distance N1 N2` | Straight-line (great-circle) distance + bearing between two nodes (ft + nm + °true) |
| `--path-distance N1 N2 ...` | Cumulative distance + per-leg bearing along a node sequence; per-leg uses the graph edge (arc-aware) where one exists, else great-circle. Also reports heading range (max−min leg bearing) and total absolute turn — large turn = tracks a curve, near-zero = beeline |
| `--dump` | Full airport JSON (pipe to file for grepping) |
| `--no-fillets` | Parse without fillet arcs for comparison |
| `--fillet-mode <m>` | Fillet generator: `standard` (default) or `none` (alias for `--no-fillets`) |
| `--arcs` | List every fillet arc, tightest effective radius first: effective radius, tightest Bezier radius, turn, length, nodes, the taxiways at each end (`--json` too) |
| `--arcs-max-radius <ft>` | Only arcs whose effective radius is at or below `<ft>`; implies `--arcs` |
| `--videomap <path>` | Parse with this tower-cab videomap GeoJSON (the snapped hold-short bars the server builds), so the graph matches the server's; e.g. `tests/Yaat.Sim.Tests/TestData/TowerCabMaps/oak.geojson` |

### HTML render
| Flag | Purpose |
|------|---------|
| `--html <path>` | Interactive HTML render |
| `--html-taxiway`, `--html-runway`, `--html-node`, `--html-annotate`, `--html-route` | Highlight/overlay options (repeatable) |
| `--ticks [LABEL=]<json>` | Overlay a TickRecorder JSON recording as an animated aircraft path. Repeatable: several recordings merge into one playback; a LABEL renames that recording's aircraft (one aircraft → `LABEL`, several → `LABEL:CALLSIGN`) and, with two or more recordings, each aircraft gets its own palette colour. The tick-table flags read the merged set, one block per callsign |

Pan/zoom state is persisted in `location.hash` — refreshing the page preserves the current view.

Until YAAT-3789 is fixed the page draws the map at unequal scale, so angles and shapes are skewed by the window's aspect ratio: judge angles from the tick data. `--html-route` repeated joins its node lists into one route; highlight a second lead-in with `--html-node`.

The page draws the unhighlighted layout in neutral greys on a graphite background and keeps colour for meaning: the cyan route, red hold shorts, the green highlighted set. Every paint value is a key of `PAINT` in `inspector.js`, and the CSS `--legend-*` variables match `PAINT.legend*`. From zoom 1.5× the map labels taxiways along their edges, thinned so no two labels overlap and a name repeats only 250 px apart.

### Tick-table (text analysis of a TickRecorder JSON recording)
| Flag | Purpose |
|------|---------|
| `--tick-table` | Compact per-tick text table to stdout (requires `--ticks`); speed columns `tgtSpd`, `brake` (braking-curve ceiling), `arc` (fillet cornering-speed cap), `-` when the tick computed none |
| `--tick-summary` | Per-segment summary (one row per nav-target run) |
| `--tick-range START-END` | Filter ticks to an inclusive range |
| `--tick-ref ICAO/RWY` | Reference runway for signed cross-track (`xteFt`) and heading-error (`hdgErr`) columns |
| `--tick-hold-shorts K,D,Q` | Along-track + straight-line distance columns to named hold-shorts (requires `--tick-ref`) |

Example:
```bash
dotnet run --project tools/Yaat.LayoutInspector -- tests/Yaat.Sim.Tests/TestData/sfo.geojson \
    --ticks .tmp/dal2581-rollout.json --tick-table --tick-ref SFO/28L --tick-hold-shorts K,D,Q
```

## Dependencies

Single project reference to `Yaat.Sim`. Uses `Yaat.Sim.Testing.TestVnasData` to optionally load NavData for accurate runway widths and `--tick-ref` lookups. `Microsoft.Extensions.Logging` for `--debug-fillets`/`--debug-exits`. No other dependencies.
