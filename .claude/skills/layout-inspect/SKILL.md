---
name: layout-inspect
description: "Query airport ground graph topology via LayoutInspector CLI tool"
---

# Layout Inspector

Query the airport ground graph for debugging ground/taxi/exit bugs. Wraps `tools/Yaat.LayoutInspector`.

GeoJSON airport files come from:
- The vNAS training-airports API, fetched on demand via `--airport <FAA>` (cached at `%LOCALAPPDATA%/yaat/cache/airports/`). Preferred — works in any worktree without sibling-repo dependencies.
- `tests/Yaat.Sim.Tests/TestData/<icao>.geojson` (committed for tests: every airport in `TestData/layout-airports.txt`, plus a few runway-only maps and the snapshots `issue172-sfo` and `sfo-b1short`). Pass these paths positionally when offline. `python tools/refresh-test-layouts.py` re-fetches the airport files from vNAS (snapshots are left alone; `--check` for a dry run; `--all` adds the listed airports that have no fixture, `--force` refreshes the committed ones too).

## Usage

When the user asks about airport topology, runway exits, taxiway routing, node connectivity, or ground graph issues, use LayoutInspector to answer.

In every command below `<geojson>` is either a positional path (e.g. `tests/Yaat.Sim.Tests/TestData/oak.geojson`) or `--airport <FAA>` (e.g. `--airport OAK`) which downloads and caches the layout under `%LOCALAPPDATA%/yaat/cache/airports/`. The two forms are mutually exclusive.

Gate each inspector call as its own command, as below. Never bundle several calls (with `echo` labels) into one `pwsh -Command` under a single gate: the gate cannot see the commands inside, so the run cannot route to a builder and holds this PC.

In another worktree, run from the main checkout with `--cd <worktree root>` before the `--` and every path relative to that worktree (`pwsh tools/gate.ps1 run --cd X:/dev/yaat.wt/<name>/yaat --log .tmp/li-<name>.log --timeout 120 --slot heavy -- dotnet run --project tools/Yaat.LayoutInspector -- tests/Yaat.Sim.Tests/TestData/<file>.geojson ...`): with absolute paths into the worktree the gate keeps the run on this PC. A file the tool writes comes back only from a folder the repo's gate outputs name; its printed text always comes back in the log.

### Common Queries

**Find all exits from a runway:**
```bash
pwsh tools/gate.ps1 -Log .tmp/li-exits.log -TimeoutSeconds 120 -Slot heavy -- dotnet run --project tools/Yaat.LayoutInspector -- <geojson> --exits <RWY> --json
```

**Trace a multi-hop exit path from a node through a taxiway:**
```bash
pwsh tools/gate.ps1 -Log .tmp/li-bfs.log -TimeoutSeconds 120 -Slot heavy -- dotnet run --project tools/Yaat.LayoutInspector -- <geojson> --bfs <NodeID> <Taxiway> --json
```

**Resolve a full pathfinder route (preferred for taxi-bug investigation — matches what `GroundCommandHandler.TryTaxi` does at runtime):**
```bash
pwsh tools/gate.ps1 -Log .tmp/li-pf.log -TimeoutSeconds 120 -Slot heavy -- dotnet run --project tools/Yaat.LayoutInspector -- <geojson> --pathfinder <NodeID> T1 T2 T3 --pf-dest-rwy 28R
```

**Inspect a specific node's connectivity:**
```bash
pwsh tools/gate.ps1 -Log .tmp/li-node.log -TimeoutSeconds 120 -Slot heavy -- dotnet run --project tools/Yaat.LayoutInspector -- <geojson> --node <NodeID> --json
```

**Inspect multiple nodes in one invocation (`--node` is repeatable):**
```bash
pwsh tools/gate.ps1 -Log .tmp/li-cluster.log -TimeoutSeconds 120 -Slot heavy -- dotnet run --project tools/Yaat.LayoutInspector -- <geojson> --node 619 --node 621 --node 1220 --node 1222 --node 1224
```

**Inspect a node and everything within N graph hops (`--node-depth`):**
```bash
pwsh tools/gate.ps1 -Log .tmp/li-621-d1.log -TimeoutSeconds 120 -Slot heavy -- dotnet run --project tools/Yaat.LayoutInspector -- <geojson> --node 621 --node-depth 1
# Useful for dumping a fillet cluster without listing every member id by hand.
```

**Parse with the tower-cab videomap (the graph the server and the map-built harness use, with snapped hold-short bars):**
```bash
pwsh tools/gate.ps1 -Log .tmp/li-videomap.log -TimeoutSeconds 120 -Slot heavy -- dotnet run --project tools/Yaat.LayoutInspector -- <OAK geojson> --videomap tests/Yaat.Sim.Tests/TestData/TowerCabMaps/oak.geojson --validate
```

**Diagnose junction corners — fan/turn angle of every edge pair + the bridging taxiway (`--node-angles`):**
```bash
pwsh tools/gate.ps1 -Log .tmp/li-angles.log -TimeoutSeconds 120 -Slot heavy -- dotnet run --project tools/Yaat.LayoutInspector -- <geojson> --fillet-mode none --node 349 --node-angles
# Per pair: fan=included angle (0=parallel, 180=straight-through), turn=deflection (180-fan; high=sharp/un-filletable),
# and the shortest alternate path avoiding the node — "bridge via [G]" means another taxiway already joins the pair,
# so a direct corner-chord between them is redundant. Pairs sorted tightest-turn-first. Run on --fillet-mode none for
# the clean raw fan; on --fillet-mode standard to see the split tangent-cut nodes.
```

**Show all nodes on a taxiway:**
```bash
pwsh tools/gate.ps1 -Log .tmp/li-twy.log -TimeoutSeconds 120 -Slot heavy -- dotnet run --project tools/Yaat.LayoutInspector -- <geojson> --taxiway <T> --json
```

**Inspect runway centerline and hold-short nodes:**
```bash
pwsh tools/gate.ps1 -Log .tmp/li-rwy.log -TimeoutSeconds 120 -Slot heavy -- dotnet run --project tools/Yaat.LayoutInspector -- <geojson> --runway <RWY> --json
```

**Dump entire airport to JSON for grepping:**
```bash
pwsh tools/gate.ps1 -Log .tmp/li-dump.json -TimeoutSeconds 120 -Slot heavy -- dotnet run --project tools/Yaat.LayoutInspector -- <geojson> --dump
```

**Generate interactive HTML visualization:**
```bash
pwsh tools/gate.ps1 -Log .tmp/li-html.log -TimeoutSeconds 120 -Slot heavy -- dotnet run --project tools/Yaat.LayoutInspector -- <geojson> --html .tmp/airport.html
```

### Flags Reference

Most list-valued flags are **repeatable AND accept comma-separated values** — `--node 619 --node 621` and `--node 619,621` are equivalent. Mix freely.

| Flag | Repeatable / CSV | Purpose |
|------|------------------|---------|
| `--node N` | yes / yes | Node detail with edges |
| `--node-depth N` | no | Expand each `--node` to include neighbors within N graph hops |
| `--taxiway T` | yes / yes | All nodes/edges on a taxiway |
| `--runway 28R` | yes / yes | Centerline + hold-short nodes |
| `--exits 28R` | yes / yes | BFS-discovered exits with angle/side/high-speed classification |
| `--bfs N T` | no | BFS trace from node N through taxiway T to hold-short |
| `--walk-trace N T` | no | Detailed walker trace (developer diagnostic) |
| `--pathfinder N T1 T2 ...` | no (greedy) | Resolve explicit taxi route through taxiway sequence; prints the resolved segments **and** the route's hold-short points (node, target, reason, cleared) |
| `--pf-dest-rwy R` | no | Destination runway hint for `--pathfinder` |
| `--pf-hold-shorts HS` | yes / yes | Explicit hold-short targets for `--pathfinder` |
| `--pf-start-heading D` | no | Aircraft true heading at the start node (runtime `StartHeadingTrue`); pass it for any probe of a stopped/pushed-back aircraft — it drives the first-hop bias and the connector-detour pick, and `--pathfinder` prints the route's `WARNINGS:` block so a `taxi via AY2` insertion is visible |
| `--pf-dest-parking P`, `--pf-dest-spot S`, `--pf-dest-node N` | no | Pathfinder destinations |
| `--exit-query RWY TWY [SIDE]` | yes | Repeated targeted exit-query diagnostic |
| `--intersection T1 T2` | no | Find taxiway intersection node |
| `--distance N1 N2` | no | Straight-line (great-circle) distance + bearing between two nodes (ft + nm + °true) |
| `--path-distance N1 N2 ...` | no (greedy) / yes | Cumulative distance + per-leg bearing along a node sequence; per-leg uses the graph edge (arc-aware) where one exists, else great-circle. Also reports heading range + total absolute turn (large = tracks a curve, near-zero = beeline) |
| `--parking` / `--spots` | flag | Show parking / spot positions |
| `--dump` | flag | Full airport JSON |
| `--json` | flag | JSON output mode |
| `--no-fillets` | flag | Parse without fillet arcs |
| `--arcs` | flag | List every fillet arc, tightest effective radius first (effective and tightest Bezier radius, turn, length, nodes, the taxiways at each end); use it to find a map's sharpest fillets |
| `--arcs-max-radius <ft>` | no | Only arcs at or below this effective radius; implies `--arcs` |
| `--videomap <path>` | no | Parse with this tower-cab videomap GeoJSON (the snapped hold-short bars the server builds) |
| `--debug-fillets` / `--debug-exits` | flag | Enable subsystem debug logging |
| `--validate` | flag | Run graph validation checks |
| `--html <path>` | no | Interactive HTML render (pan/zoom, URL-persisted view) |
| `--html-taxiway T` / `--html-runway R` / `--html-node N` / `--html-route N` | yes / yes | Highlight overlays for `--html` |
| `--html-annotate NODE TEXT` | yes | Add a labeled annotation at a node |
| `--ticks [LABEL=]<json>` | yes | Overlay a TickRecorder JSON recording as animated path. Repeat to compare runs in one playback (one aircraft per run): `--ticks TODAY=a.json --ticks NEW=b.json` renames each run's aircraft to its LABEL and gives each a distinct colour; unlabelled runs sharing a callsign, or runs from different airports, are an error. Use this for design-option renders instead of one HTML per option |
| `--tick-table` / `--tick-summary` | flag | Text-table analysis of a TickRecorder JSON recording; `--tick-table` speed columns are `tgtSpd`, `brake` (braking-curve ceiling) and `arc` (fillet cornering-speed cap), `-` when the tick computed none |
| `--tick-range LO-HI` | no | Filter tick analysis to inclusive range |
| `--tick-ref ICAO/RWY` | no | Reference runway for xte/hdgErr columns |
| `--tick-hold-shorts HS` | yes / yes | Distance columns to named hold-shorts |
| `--tick-callsign CS` | no | Filter the tick recording to one callsign |
| `--airport-code ICAO` | no | Override airport code (rare) |
| `--navdata <dir>` | no | Override NavData directory |

### Pathfinder probe pitfalls

Ways a `--pathfinder` probe lies about a runtime `[TryTaxi] … route resolution failed`:

- **Beside parked traffic, probe the fallback node, not the nearest node.** When the usual start is blocked, `TryTaxi` starts at the first clear fallback that routes, and the `[TaxiStart] … starting at node N instead` debug line names it (`… cannot reach the route …; trying node N` names each one skipped on the way); probe `--pathfinder N …` from that N.

- **Pass the destination runway via `--pf-dest-rwy`, never as a path token.** `TAXI M4 M1 A H GL L LF F 28L HS 1L` at runtime is path `[M4 M1 A H GL L LF F]` + `DestinationRunway=28L` + hold-short `1L`. Putting `28L` in the taxiway list makes it a *runway waypoint*, and combined with `--pf-hold-shorts 1L` the materialiser truncates the route at the 1L bar, so the "every named taxiway reached" check reports a bogus `Cannot taxi via …` failure that the runtime-faithful form resolves fine.
- **Node ids in a bundle's `layouts/<apt>` belong to the server's build, not the current parser.** A layout parsed by a different revision can mint a different node count from the same GeoJSON, so a server node id may point at a different node here.

  Map by coordinates (`python tools/bug_bundle.py layouts <bundle> --airport <apt>`, then compare `Position`), and re-derive the start node the way `TryTaxi` does: for a gate-parked aircraft `FindNearestNodeForTaxi` returns the **parking node itself**, so probe `--pathfinder <parkingNodeId> …`, not the nearby junction. Bridge-hop-cap failures from a parking node only reproduce from that node.

For a gate TAXI, always run the parking-node form with `--pf-dest-rwy` + `--pf-hold-shorts` first; only then read the `[bridge]`/`[segment]` lines.
- **Always pass `--airport-code <ICAO>` with a positional GeoJSON path.** Without it the parser has no runway widths (defaults to 150 ft) and builds a *different* graph — node ids and edges then differ from `TestAirportGroundData`'s and a probe can leave a node through an edge the harness graph does not have.

- **`--intersection D F` can report a node the expander does not treat as a D/F junction.** The inspector lists nodes both names touch, but `SegmentExpander` counts a junction only where `FindJunctionCandidates` finds an edge of the second taxiway at a node of the first. Read the `[segment] … junctions=N` line in the `--pathfinder` trace: `junctions=0` means the pair has no junction of its own (OAK D/F meet only across 15/33, which routes as an offset runway crossing, docs/ground/pathfinder.md), whatever `--intersection` printed.

- **A probe from a stand beyond the start bridge's reach resolves its first transition through the detour, not the parking→taxiway bridge.** The `[bridge]` lines are then absent and the `[detour]` ranking decides the first corner.
- **`--pathfinder N --pf-dest-node M` with no taxiway token prints nothing.** Give at least one taxiway token.
- **`--distance N1 N2` is not repeatable.** One pair per run.
- **yaat-server's harness OAK graph is not the graph LayoutInspector builds.** `RoomEngineTestHarness.CreateWithOakData` parses yaat-server's own `tests/Yaat.Server.Tests/Resources/ArtccResources/ZOA/airports/oak.geojson` with its fixture navdb's runway widths, and that file differs from yaat's `TestData/oak.geojson`. So an inspector node id is not the same harness node id, even with `--airport-code OAK`. For a server e2e test, read node ids from the harness's own layout.

  A throwaway probe project under yaat-server `.tmp/` can reference `Yaat.Server.Tests` and drive the real harness. It calls `NavigationDatabase.OpenTestHolder()` in each test body, because the assembly-wide holder attribute does not apply to the probe assembly. It runs through the gate with `--local`, because a routed run does not ship `.tmp/`.

### Tips

- Always use `--json` for machine-readable output when analyzing programmatically.
- Use `--debug-fillets` when investigating fillet arc issues.
- Combine flags: `--exits 28R --json` gives structured exit data.
- For repeatable flags, prefer the inline CSV form for short lists (`--node 619,621,1222`) and repeated `--node` for long ones (cleaner shell history).
- For KOAK: `--airport OAK` (fetches and caches) or `tests/Yaat.Sim.Tests/TestData/oak.geojson` (committed test data).
- Flag-level docs: `tools/Yaat.LayoutInspector/CLAUDE.md`; worked examples: `docs/e2e-tdd-issue-debugging.md`.

### Extend the tool when you find yourself doing repeat custom work

If you write more than two ad-hoc Python/C# snippets that pull the same kind of data from a bundle, layout, or snapshot — coordinate vs runway centerline, all exits with current occupancy, two-aircraft positional comparison over a range — turn that snippet into a subcommand of `tools/bug_bundle.py` or `tools/Yaat.LayoutInspector/` first, then use it.

The next agent will have the same investigation; bake the lookup into the tool. Keep custom snippets only for genuinely one-off questions.
