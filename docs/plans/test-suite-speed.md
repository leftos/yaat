# test-all speed: where the wall time goes and the cheap fixes (YAAT-3283)

Phase 1 of YAAT-3283: measure and rank. Nothing in source or tests changed. This replaces the YAAT-1965 all-layout-sweep findings that lived here; those numbers described a tree that has since moved.

Tree: yaat `fea9e8fa7`, yaat-server `4a4eee5f`, worktree pair `X:/dev/yaat.wt/yaat-3283`. Default scope throughout (`Category=Nightly|PathfinderGrid|Desktop` excluded, as `tools/test-all.ps1` runs it).

## Where test-all's wall time goes

`tools/test-all.ps1` runs these phases strictly in order:

1. `dotnet build yaat.slnx` (every yaat project, including the two WASM front-ends and the tools).
2. `dotnet build yaat-server.slnx` with `-p:YaatSimProject=…` (re-checks yaat's Yaat.Sim and Yaat.Client, which are up to date by then, and builds the server, its tools and tests).
3. `dotnet tool restore` (under 0.2 s).
4. Both suites in parallel as two jobs: `dotnet test yaat.slnx --no-build` (MTP runs the six yaat test assemblies concurrently) and `dotnet test yaat-server.slnx --no-build` (only Yaat.Server.Tests runs on the Mac; the three `net10.0-windows` test projects do not run there).

The two builds are serial by design (the script's comment: both solutions build yaat's Yaat.Sim and Yaat.Client obj/ trees). The two test jobs overlap. Nothing overlaps a build with a test run.

Recent routed runs, all on builder@mac-mini (seconds):

| Run | Build yaat | Build server | Sim.Tests | Client.UI.Tests | Client.Tests | Server.Tests | Gate total |
|---|---|---|---|---|---|---|---|
| main, quiet box (6 slots free) | 49.4 | 17.7 | 305.9 | 106.7 | 24.3 | 62.6 | 379 |
| yaat-3266 (3 test-alls overlapping on the box) | 100.9 | 23.8 | 414.9 | 289.0 | 104.7 | 183.8 | 549 |
| yaat-3267 (same overlap) | 116.0 | 46.0 | 550.2 | 381.3 | 125.1 | 217.0 | 721 |
| yaat-3272 (same overlap; server host crashed at 24 s) | 102.5 | 49.3 | 586.6 | 412.7 | 105.6 | (crash) | about 750 |

The small assemblies (PrecomputeCache, LayoutInspector, Client.UI.Render) finish in under 8 s. In every run the critical path is build yaat → build server → **Yaat.Sim.Tests**; Client.UI.Tests is second and Server.Tests third. On a quiet box the builds are 67 s (18%) of the 379 s and Sim.Tests is 306 s (81%). When three test-alls share the Mac every phase stretches 1.5–2x, which is gate balancing, not this script.

The yaat suite job could start as soon as the yaat build finishes: the server build only re-checks yaat's projects (its `Yaat.Sim ->` line came 2 s into the server build) and the Sim test host runs from `tests/Yaat.Sim.Tests/bin`, which the server build never writes. That would take the server build (18–49 s) off the critical path. Overlapping the two builds is unsafe (shared obj/), as the script says.

## Per-project durations (TRX)

Measured with `dotnet test yaat.slnx -c Release -- <default filters> --report-xunit-trx` routed through the gate. It went to builder@leftos-buildbox (x64 Windows), where xunit ran at most **32 tests at once** (the concurrency profile is flat at 32.0). Server.Tests ran separately on builder@mac-mini.

| Project | Tests | Test-work s | Span s | Parallel |
|---|---|---|---|---|
| Yaat.Sim.Tests | 22,808 | 5,154.1 | 320.0 | collections in parallel (32 lanes here) |
| Yaat.Client.UI.Tests | 5,637 | 143.5 | 157.9 | serial (`parallelizeTestCollections: false`) |
| Yaat.Client.Tests | 6,371 | 35.2 | 36.0 | serial (same) |
| Yaat.LayoutInspector.Tests | 28 | 2.1 | 1.1 | |
| Yaat.PrecomputeCache.Tests | 12 | 0.4 | 0.5 | |
| Yaat.Client.UI.Render.Tests | 8 | 0.3 | 0.4 | serial |
| Yaat.Server.Tests (Mac, quiet) | 5,608 | n/a | 59.3 | collections in parallel; `LoadSensitive` alone at the end |

Server.Tests has no per-test ranking: the routed run brought no TRX back (the gate pulled no outputs for that yaat-server run). It is never on the critical path (59–217 s against Sim's 306–587 s in the same runs).

### Yaat.Sim.Tests schedule

`tools/analyze-test-schedule.py <trx> -w 32`: perfect divisibility 161.1 s, longest single test 104.8 s, longest single class 199.3 s, per-class LPT 199.3 s, per-test LPT 161.1 s. The run took **320.0 s**: 50% scheduling efficiency against the 161 s floor, and 121 s over what a per-class scheduler can reach.

The concurrency profile (mean running tests per 15 s bucket) shows where it goes: 32 from 0 to 150 s, 11.9 at 150 s, 2–3 at 165–210 s, then **exactly 1 from 210 s to 315 s**. The tail is two serial chains that started late or are too long:

| Collection | Test-work s | Tests | Classes | Start s | End s | Weight in `collection-weights.json` |
|---|---|---|---|---|---|---|
| `SfoGiveWayCrossingTests` | 168.0 | 27 | 1 | 144.9 | 312.9 | **absent** (sorted last) |
| `NavDbMutator` | 215.4 | 2,505 | 118 | 0.0 | 215.6 | 321 |
| `GroundBrainE2ETests` | 155.6 | 4 | 1 | 0.0 | 155.6 | 266 |
| `PushTargetPlannerParallelTests` | 154.9 | 2 | 1 | 0.0 | 154.9 | 384 |
| `Acceptance` + `FaaDatabaseMutator` + `GroundConflictDebugSink` (`DisableParallelization`, run after everything) | 7.1 | 391 | | 312.9 | 320.0 | 5 / 4 / 4 |

`OakCtoAtTaxiwayHoldShortTests` (199.3 s, 72 tests) is 92% of the `NavDbMutator` chain. The weight table was generated 2026-10-19 from `d4e360ca1`: **317 of 1,420 collections (699.7 s of test-work) are missing from it** and weigh 0, so they start last. `SfoGiveWayCrossingTests` is the worst of them, and alone it stretches the Sim suite by about 100 s on the 32-lane box.

### Slowest Sim classes (sum of test durations, 32-lane contended)

| s | Tests | Class |
|---|---|---|
| 199.3 | 72 | `Simulation.OakCtoAtTaxiwayHoldShortTests` (in `NavDbMutator`) |
| 168.0 | 27 | `Simulation.SfoGiveWayCrossingTests` |
| 155.6 | 4 | `ControllerAi.GroundBrainE2ETests` |
| 154.9 | 2 | `Data.Airport.Precompute.PushTargetPlannerParallelTests` |
| 82.6 | 1 | `Data.Airport.Precompute.PrecomputeBuilderParallelTests` |
| 73.2 | 24 | `Simulation.GroundTaxi.TaxiwayTurnAboutAimTests` |
| 70.4 | 2 | `Data.Airport.Precompute.PushTargetPlannerTowOutTests` |
| 63.0 | 3 | `Simulation.Bug157leCtoMltStuckTests` |
| 56.9 | 3 | `Simulation.SfoGroundControlArrivalGoAroundTests` |
| 56.1 | 52 | `LineUpPhaseRestoreTests` |

Slowest tests: `PushTargetPlannerParallelTests.Parallel_MatchesSequential_ByteForByte(KSFO)` 104.8 s, `PrecomputeBuilderParallelTests.BuildAcrossAirports_InParallel_MatchesSequential_ByteForByte` 82.6 s, `GroundBrainE2ETests.SameSeed_SameActionsAnomaliesAndSnapshot_WithTheGroundBrain` 81.9 s, `GroundBrainE2ETests.ThirtyDepartures_…` 73.2 s, `PushTargetPlannerTowOutTests.LongTowOuts_AreDropped` 68.0 s.

By namespace, `Yaat.Sim.Tests.Simulation` holds 3,652 s of the 5,154 s (71%): replay-driven tests dominate the work.

Within the top two classes: `OakCtoAtTaxiwayHoldShortTests` has 44 tests under 1 s (30.7 s), 14 of 1–5 s (29.5 s) and 14 over 5 s (139.2 s, each a `Replay(recording, JustBeforeTaxi)` then a taxi/CTO window). Every one of `SfoGiveWayCrossingTests`' 27 tests is at least 3.6 s, because each replays the bundle to t=2098 (or to `BeforeTaxiClearance`) before its own window: about 27 × 3.6 ≈ 97 s of its 168 s is that repeated prefix.

### Client suites

Client.UI.Tests (157.9 s on 32 lanes, 107–413 s on the Mac) and Client.Tests are serial by configuration (`xunit.runner.json`, for the process-wide `UserPreferences.FilePath` and the headless dispatcher). No class stands out: the biggest is `MenuGoldenTests` at 12.3 s. Client.UI.Tests becomes co-critical with Sim once the Sim fixes below land on the 32-lane box.

## CPU and allocation profile of the top classes

Collected on this PC (16 logical cores) with `dotnet-trace` against the Release `Yaat.Sim.Tests.exe`, one class per process, each gate `--slot critical --alone --local`. Alone, a class runs on one test thread: `OakCtoAtTaxiwayHoldShortTests` 82.4 s wall / 91.3 s process CPU, `SfoGiveWayCrossingTests` about 232 s, `GroundBrainE2ETests` about 24 s (155.6 s in the contended suite).

Two readings matter before using the tables:

- The skill's `speedscope_cpu.py` charges each sample to the frame under the `CPU_TIME` marker. On the test thread that frame is `Thread.<PollGC>g__PollGCWorker` in 56–68% of samples, which is where the sample profiler's own suspension stops the thread, not GC work: the real caller sits one frame below. The tables below skip that frame (a patched copy of the script). GC settings barely move the single-thread run (wall 82.4 s workstation, 87.3 s server GC, 81.5 s with a 256 MB gen0 budget).
- `CPU_TIME` is time in managed code, not time on a core. The trace showed the finalizer thread "100% busy" (38.7 s in Oak, 210.9 s in Sfo), yet the whole Oak process used 91.3 s of CPU in 82.4 s. The finalizer thread's frames are `GC.RunFinalizers` and `DynamicResolver+DestroyScout.Finalize` (dynamic methods being torn down); what creates the dynamic methods was not found.

### Hot frames (self time on the test thread, PollGC skipped)

| Oak ms | Sfo ms | GroundBrain ms | Frame |
|---|---|---|---|
| 13,510 (15.4%) | 24,472 (10.7%) | 2,913 (12.4%) | `SimulationWorld.Tick` (self) |
| 1,960 (2.2%) | 27,864 (12.2%) | | `Pathfinding.AutoRouter.RunAstar`, plus its `Dictionary<(int,int,string,BridgeProgress?),double>` inserts (14,589), `PriorityQueue.Grow` (14,021) and `PartialRoute.MaterialiseEdges` (5,095) in Sfo |
| 8,074 (9.2%) | | | `Pilot.BravoPathPredictor.FirstEntry` |
| 7,860 (9.0%) | | | a `Simulation.Spine.SpineOrder` static-constructor lambda (a tick-spine stage body) |
| 6,231 (7.1%) | 3,942 (1.7%) | 659 (2.8%) | `NavigationDatabase.FindNearestAirportElevation` |
| 1,901 (2.2%) | 12,151 (5.3%) | 282 (1.2%) | `AirportGroundLayout.FindNearestTaxiEdge` |
| | | 1,845 (7.9%) | `AirportGroundLayout.FindNearestNode` |
| 6,901 + 4,620 + 3,001 | 17,492 + 7,331 + 5,723 | 2,232 + 971 + 917 | collection growth and copying (`HashSet.Resize`, `List.AddWithResize`, `List.CopyTo`, `BulkMoveWithWriteBarrier`) |
| 1,732 | | 1,690 | `Stopwatch.StartNew` + `Stopwatch.Stop` (per-stage timing on the tick spine) |

### Allocations (gc-verbose, nearest `Yaat.*` frame; sampled, about one tick per 100 KB, rank only)

Totals: Oak 46,505 MB in about 90 s; Sfo 138,205 MB; GroundBrain 6,382 MB.

| Frame | Oak MB | Sfo MB | Note |
|---|---|---|---|
| `AutoRouter.RunAstar` | 5,465 | 73,710 | 53% of Sfo's allocation; taxi routing re-run per tick |
| `BravoPathPredictor.FirstEntry` | 8,837 | | top type in Oak is its closure `<>c__DisplayClass48_0` (8,223 MB), from `IsNearOrInside`'s `Rings.Any` lambda |
| `SimulationEngine.BuildPhaseContext` | 5,209 | 4,344 | a new `PhaseContext` per aircraft per tick |
| `TowerListTracker.Update` | 3,907 | 3,050 | |
| `RunwayInfo.ForApproach` | 3,443 | 1,797 | a new `RunwayInfo` per call, from `ConflictAlertDetector.MakeCorridor`/`BuildCorridors` every tick |
| `CommandScheme.Default()` | 2,160 | 1,793 | `CommandSchemeParser.ToCanonical` builds the whole default scheme on every call |
| `SimulationEngine.BuildAsdexTaxiwaySegments` | | 7,238 | |
| `GroundArc.Corner` | | 5,590 | |
| `AirportGroundLayout.FindNearestTaxiEdge` | 660 | 5,407 | |
| `ConflictAlertDetector.MakeCorridor` / `BuildCorridors` | 1,193 / 792 | 630 / 452 | |
| `MagneticDeclination.Evaluate` | | | 830 MB of GroundBrain's 6,382 |

## GC mode

Both `tests/Yaat.Sim.Tests/Yaat.Sim.Tests.csproj` and yaat-server's `tests/Yaat.Server.Tests/Yaat.Server.Tests.csproj` set `<ServerGarbageCollector>true</ServerGarbageCollector>`. The MSBuild property is `ServerGarbageCollection`, so both suites run workstation GC and the "92 s → 80 s" comment beside it does not describe the build. A/B on this PC, `--filter-namespace Yaat.Sim.Tests.Simulation.GroundTaxi` (1,311 tests, 16 lanes, alone, `DOTNET_gcServer` set per run, order ws/srv/srv/ws):

| GC | Wall s | Process CPU s | Peak WS MB |
|---|---|---|---|
| workstation | 49.4, 47.1 | 297.8, 283.7 | 1,033, 993 |
| server | 45.0, 45.3 | 307.0, 302.2 | 899, 910 |

Server GC is about 6% faster in wall on a parallel subset and no faster single-threaded. Its effect on the 32-lane box and the Mac was not measured.

## Proposed fixes, ranked

Savings are on test-all's wall time. Builder lane counts differ: the 32-lane figures come from the buildbox TRX; the Mac's lane count was not measured, and there the suite is closer to work-bound, so scheduling fixes save less and per-test work cuts save more.

| # | Fix | What to change | Saving on test-all | Risk | Guardrails |
|---|---|---|---|---|---|
| 1 | **cheap**: refresh the collection weights | Regenerate `tests/Yaat.Sim.Tests/collection-weights.json` with `tools/refresh-sim-collection-weights.py` from a fresh full Sim TRX (pass `--machine` and `--lanes`; the buildbox ran 32 lanes, not the docstring's 64). | Estimated −95 to −105 s of Sim wall on the 32-lane box (320 s → about 216 s, the `NavDbMutator` chain); unmeasured on the Mac, smaller there. | Low: ordering only. Rots again as tests are added (317 collections missing after six weeks). | Safe: no test changes. |
| 2 | **cheap**: take `OakCtoAtTaxiwayHoldShortTests` out of `NavDbMutator` and split it | Drop `[Collection("NavDbMutator")]` from `tests/Yaat.Sim.Tests/Simulation/OakCtoAtTaxiwayHoldShortTests.cs`: its only NavDb change is four `NavigationDatabase.ScopedOverride` calls, which are `AsyncLocal`-scoped (`NavigationDatabase._scopedInstance`). Split the class into two or three classes along its scenario groups so no chain exceeds the longest single test. | With #1: the floor moves from about 216 s to about 165–170 s (per-test LPT 161 s; next chains `GroundBrainE2ETests` 156 s, `PushTargetPlannerParallelTests` 155 s). Estimated −45 to −50 s more on the 32-lane box. | Low–medium: confirm the four overrides are the class's only process-wide mutation before dropping the attribute. | Safe: no window shortened, tests unchanged. |
| 3 | **cheap**: make server GC real | Rename `ServerGarbageCollector` to `ServerGarbageCollection` in both test csproj files and fix the comment. | Measured −6% wall on a 16-lane parallel subset; estimated −10 to −20 s of Sim wall; unmeasured on 32 lanes/Mac. Measure the whole suite before and after. | Low–medium: more heaps on the 32-lane box (peak WS was lower here). | Safe. |
| 4 | **cheap**: start the yaat suite before the server build | In `tools/test-all.ps1`, start the yaat `Start-TestJob` right after "Build yaat", then build yaat-server, then start the server job; keep the two builds serial. | −18 to −49 s (the server build's time in the recent logs), less on a work-bound box since the build then competes with the suite for cores. | Medium: the watchdog and the failure path need care (a failed server build must still stop and report the running yaat job). | Not a test change. |
| 5 | Unknown collections first | `CollectionWeightOrderer`: give a collection missing from the table a high default weight instead of 0, so a new heavy class starts early instead of last; or a test that fails when the table is older than N collections. | Keeps #1's saving as tests are added; nothing today once #1 lands. | Low. | Safe. |
| 6 | Cache the replay prefix of `SfoGiveWayCrossingTests` | Replay the bundle to t=2098 once per class (fixture) and restore an engine snapshot per test; every test keeps its own tick window. Same idea for `OakCtoAtTaxiwayHoldShortTests`' `Replay(recording, JustBeforeTaxi)`. | About 90 s of Sfo's test-work and roughly 50 s of Oak's; after #1/#2 these chains are off the critical path, so the wall saving is the work divided by the lanes (about 3–9 s), more on the Mac. | Medium: the restored engine must equal the replayed one byte for byte (determinism); otherwise the tests silently test another state. | Safe only if the prefix holds no assertion (it holds none today) and each test's own window stays whole. |
| 7 | Cut per-tick allocation in Yaat.Sim | `CommandSchemeParser.ToCanonical` (cache the default scheme), `RunwayInfo.ForApproach` callers in `ConflictAlertDetector.MakeCorridor`/`BuildCorridors` (cache corridors per runway end), `BravoPathPredictor.FirstEntry` (the `IsNearOrInside` lambda and the candidate list), `SimulationEngine.BuildPhaseContext`, `AutoRouter.RunAstar` (pooled open set and cost map), per-stage `Stopwatch.StartNew` on the tick spine. | Unmeasured. These sites recur in all three traced classes, and the replay-driven `Simulation` namespace is 71% of Sim's test-work, so each cut lowers every replay test; the gain also reaches the live server. | Medium: product code; needs tests first and a determinism check (recordings must replay exactly). | Safe: no test changes. |
| 8 | Trim what test-all builds | A solution filter for test-all without the WASM front-ends and tools no test references. | Unmeasured; the WASM projects finished before `Yaat.Client` in the build log, so likely little. | Owner decision: test-all would stop catching build breaks in those projects. | n/a |

### Landed

Everything below is on the `yaat-3283` pair. The before/after is the whole `Yaat.Sim.Tests` suite, each run critical and alone on this PC (16 lanes, nothing else inside a gate) and each building first: **6m29.3s → 5m03.8s** (389.3 s → 303.8 s, −22%), test-work 2,890.9 s → 2,170.7 s, gate total 452 s → 361 s. The gate keeps a `--slot critical --alone` run on this PC (`--builder` takes heavy and light runs only), so both measurements are this machine's, never the buildbox's.

- **#1 collection weights, landed.** Regenerated from the buildbox TRX this issue names: 1,103 → 1,420 collections, every collection the TRX holds. Refreshed again after #2 from the post-change run (1,421 collections once the two wind-grid classes merge into one `WindGridRegistry` collection, since removed by the wind-grid isolation below; `NavDbMutator` 215 s → 65 s, the three split Oak classes at 88/78/73 s), so the committed table matches the tree.
- **#2 split and de-collected, landed.** Site inventory: the class's only navdata mutation is four `NavigationDatabase.ScopedOverride` calls, which are `AsyncLocal`-scoped; no `SetInstance` and no other shared-navdata write. `OakCtoAtTaxiwayHoldShortTests` (194.2 s of test-work in one chain) is now three classes over a shared `OakCtoAtTaxiwayHoldShortTestsBase` harness: `OakCtoAtTaxiwayHoldShortTests` (20 tests), `OakHoldShortRunwayClearanceTests` (27) and `OakCrossingHoldClearanceTests` (25), 72 tests in all, passing filtered twice and out of `NavDbMutator`. No other `NavDbMutator` member changed.
- **#3 server GC, landed.** `ServerGarbageCollector` → `ServerGarbageCollection` in `tests/Yaat.Sim.Tests/Yaat.Sim.Tests.csproj` and yaat-server's `tests/Yaat.Server.Tests/Yaat.Server.Tests.csproj`; both built test hosts' `runtimeconfig.json` carries `System.GC.Server: true`, and each comment now names the measured A/B instead of the old figure.
- **#4 start the yaat suite before the server build, landed.** `tools/test-all.ps1` starts the yaat suite right after the yaat build, then builds yaat-server (a failed server build stops the running suite's hosts and job through `Stop-RunningSuites`), then starts the server suite. The final run on builder@mac-mini took 280 s of gate (277 s command): the yaat suite started at 10:45:22 and the server build ended at 10:45:50, so 28 s of the build left the critical path; Sim 3m42.6s, Client.UI 2m48.9s, Client 34.0s, Server 1m00.0s.
- **#5 unknown collections first, landed.** `CollectionWeightOrderer` weighs a collection the table lacks one above the table's heaviest, so a collection new since the last refresh starts first instead of last; `UnknownCollectionWeight` and a unit test pin it, and the two tests that pinned the old "unknown runs last" order were updated.
- **#6 shared replay prefix, landed.** The Sfo give-way and the three Oak hold-short classes replay their recording's prefix once per class (`SfoGiveWayPrefixFixture`, `OakPrefixFixture`, class fixtures holding the prefix snapshot as JSON) and each test restores a fresh engine from it, keeping its own tick window whole; `SfoPrefixRestoreFidelityTests` and `OakPrefixRestoreFidelityTests` pin that a restored engine ticks as a fresh replay. Test-work, measured under load: Sfo 183.46 → 51.18 s, `OakCtoAtTaxiwayHoldShortTests` 19.31 → 9.16 s, `OakCrossingHoldClearanceTests` 25.72 → 16.27 s, `OakHoldShortRunwayClearanceTests` 21.67 → 8.75 s.
- **Wind-grid isolation, landed.** `Issue1356CrossDestinationRunwayEndsClearTests` and `Issue1357CrossRunwayTouchAndGoOccupancyTests` replay the only two recordings that pin a GFS grid (the archives carrying a `wind-grids/` entry), and both had joined a `WindGridRegistryCollection`. `WindGridRegistry.ResetForTests()` cleared pinned entries of the process-wide store, so a class resetting the registry mid-replay dropped the grid and the replay diverged; the refreshed table and the split put them in the same window, and the full suite on the Mac failed 4 then 1 of Issue1357's tests. The fix removes the shared state instead of serialising on it: a class that touches the registry opens `WindGridRegistry.IsolateForTests()` (its own store for the test), `ResetForTests()` clears only that store and throws outside a scope, and `RecordingLoader.Load` refuses to load a wind-grid recording inside one, since it caches recordings for the whole process. The collection and its `collection-weights.json` entry are gone, and `Weather/WindGridIsolationTests` pins the scope.
- **#7 per-tick allocation, part 1 landed (YAAT-3427).** `CommandSchemeParser.ToCanonical` reads `CommandRegistry` instead of building the default scheme, `BravoPathPredictor.FirstEntry` reuses a per-thread candidate list over `AirspaceDatabase.ClassBAreaList` and tests rings by index, and `AirportGroundLayout.FindNearestTaxiEdge` scans a lazy candidate list that `RebuildAdjacencyLists` resets. Bytes per call, pinned by `tests/Yaat.Sim.Tests/Performance/PerTickAllocationTests.cs`: `ToCanonical` 33,160 → 0, `FindNearestTaxiEdge` 154,120 → 0, `BravoPathPredictor.FirstEntry` → 0. `NavigationDatabase.FindNearestAirportElevation` allocates nothing per call (a CPU cost only), so it is no allocation site. Part 2 landed (YAAT-3428 `AutoRouter.RunAstar` scratch, YAAT-3429 corridors from `RunwayInfo.EndFor` cached per navdata and `BuildPhaseContext` delegates, YAAT-3440 `ContainsLateral` indexed rings), pinned by `PerTickAllocationTests` and `AutoRouterScratchTests`.

Not proposed: shortening any replay loop. `GroundBrainE2ETests.SameSeed_…` (1,200 ticks twice, a determinism comparison) and `ThirtyDepartures_…` (runs until every departure is airborne), `PushTargetPlannerParallelTests` and `PrecomputeBuilderParallelTests` (parallel against sequential, byte for byte) and the Sfo/Oak windows all assert over their whole window.

## Anomalies met in this pass

- `.claude/skills/dotnet-test-suite-profiling/scripts/alloc_ticks.cs` does not build inside the repo: `Directory.Build.props` applies, and CA1707, IDE0008 and IDE0005 fail it. It ran from a copy outside the repo.
- `speedscope_cpu.py` attributes samples to `PollGCWorker`, hiding the real frame (see above); the skill's tables built with it overstate GC.
- The skill still quotes 811 s of test-work, a 57.2 s suite and a 16-worker machine; the buildbox TRX shows 5,154 s of test-work on 32 lanes.
- The routed yaat-server test run returned no TRX, although `**/bin/**` is in its outputs list.
- `tools/refresh-sim-collection-weights.py`'s docstring says the builder runs 64 lanes; xunit ran 32 tests at once there.
