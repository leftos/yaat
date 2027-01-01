# Suite profile, YAAT-4759

Trees: suite-speed/yaat 33051edee, suite-speed/yaat-server 19deeefc. Started 20:03, report written 21:35 on 31 December 2026. Status: **resolved for yaat, partly measured for yaat-server** (see Gaps).

Every figure carries one of four labels: **measured** (a run), **simulated** (packing of measured test durations), **estimated** (a trace share or a count multiplied out), **record** (gate journal and transcripts).

## Answer

1. On a quiet 16-thread machine the yaat suites run together take **461 s**, and the last one to finish is not Yaat.Sim.Tests (346 s) but **Yaat.Client.UI.Tests (461 s)**, which runs its 7,920 tests one after another in one process (measured).
2. Cutting that assembly into 3 processes, Yaat.Client.Tests into 2, and running Sim on workstation GC gave **461 to 388 s wall (-16 %) and 3,500 to 3,241 CPU s (-7 %)**, same test counts, no failures (measured, one run each way). Yaat.Sim.Tests is then the critical path. The process split was taken; workstation GC was not (see **#2**).
3. Server GC, switched on by the last pass, buys Sim no wall time: workstation GC ran the same suite in the same wall with **12 to 15 % less CPU** (measured). On two classes run by themselves it used 10 % and 32 to 39 % less.
4. On the builders, load from other runs matters more than any of this: the median passing test-all on the Mac went from 386 s (17 Dec) to 899 s (31 Dec) while gate's load-adjusted time stayed at 250 to 290 s (record). So CPU and the number of runs are what free the builders. One full run per item on its final state, plus one after each red, would have dropped about 434 of 884 item runs, some 80 h in two weeks (record, modelled).

## Gaps and deviations

- **No alone baseline for yaat-server.** An alone run may go to a builder only when its command matches the `critical` table of gate's remote.json. yaat has no entry there, and I did not add one. It therefore had to run here, which needs Windows binaries; the buildbox was held by other repos' measuring runs for most of the hour. One build attempt also failed through my own mistake (an absolute `YaatSimProject` path that does not exist on the builder). Yaat.Server.Tests was run on the Mac as an ordinary heavy run instead: its durations are real, its CPU is unknown. ClientDriver.Mcp, CrcDriverHook and CrcProbeHook tests were not run.
- **Probes changed no tracked file.** My role forbids tracked edits, even ones undone afterwards. Process shards and GC mode were probed for real through runner filters and environment variables. The other fixes are simulated or estimated, and labelled so. Product-code fixes have no before and after.
- The "quiet" machine was not fully quiet: gate logged 5.4, 3.9 and 1.5 cores busy outside the gate at the start of the three alone runs. Sim's CPU for the same binaries was 3,255 s in one run and 2,934 s in another, so a difference under about 10 % between two single runs is noise.
- Three alone runs were used, all on LEFTOS-PC: 823 s, 486 s, 849 s.
- This tree has no Yaat.ControllerAi.Tests. The two routed logs do, and they also ran 55,597 and 56,280 yaat tests against 50,247 here. I did not trace that difference.

## 1. Baseline

LEFTOS-PC, Ryzen 7 7800X3D, 16 threads, Release, test-all's filter, each project alone in turn (measured).

| Project | Tests | Wall s | CPU s | Runs in parallel | Peak MB |
|---|---|---|---|---|---|
| Yaat.Sim.Tests | 33,057 (22 skipped) | 361.5 | 3,255 | yes, 16 lanes | 7,773 (from a later run) |
| Yaat.Client.UI.Tests | 7,920 | 293.4 | 333 | no | 7,219 |
| Yaat.Client.Tests | 9,037 (6 skipped) | 149.7 | 96 | no | 1,666 (from a later run) |
| Yaat.Client.UI.Render.Tests | 45 | 11.9 | 10.8 | no | 550 |
| Yaat.LayoutInspector.Tests | 28 | 2.1 | 2.5 | | |
| Yaat.PrecomputeCache.Tests | 12 | 0.9 | 0.9 | | |
| Yaat.Phraseology.Tests | 148 | 0.5 | 0.7 | | |
| Yaat.Server.Tests (Mac, heavy, shared) | 6,405 (5 skipped) | 111.8 | not measured | yes, about 15 at once | |

Yaat.Client.Tests uses 96 CPU s in 150 s: it waits. In the trace of ScenarioEditorViewModelTests 40 % of the blocked time under a Yaat frame is `StoreFiles.ReplaceWithRetry`, i.e. Windows' file replace.

## 2. test-all's critical path

From the logs of two routed runs on busy builders: read the shape, not the length. The y4721-hslater log has since been overwritten by a newer run; these figures are from the run that ended at 14:32.

| Phase | y4744-westhost (buildbox) | y4721-hslater (Mac) |
|---|---|---|
| Waiting for a slot | 202 s | not read |
| Push, checkout | 12 s (new work tree) | 3 s |
| Build yaat | 141 s | 187 s |
| Build yaat-server, beside the yaat suite | 74 s | 115 s |
| yaat suite | 872 s | 789 s |
| of it Sim / Client.UI / Client | 785 / **866** / 593 s | **788** / 659 / 242 s |
| Server.Tests | 321 s | 236 s |
| Packing outputs on the builder | 18 s | 2 s |
| Pull and install of outputs | 55 s (30,590 files, 9.5 GB unpacked) | 1 s (16 files) |
| Gate total | 1,110 s | 988 s |

- The critical path is build yaat, then the longer of Sim and Client.UI, then the outputs. The server build and suite are off it.
- **Outputs**: only the buildbox brings `**/bin/**` back. Five folders of 1.6 to 1.7 GB each hold the native runtimes of every OS. test-all's caller needs none of it, except with `-BuildOnly` or `-NoBuild` (8 of 931 runs).
- **Build**: Yaat.Sim 30 s, Client.Core 25 s, Client 26 s, Client.UI.Tests 37 s, in a chain. Yaat.Sim.Tests was ready 57 s before the build ended and then waited for it.

## 3. The schedule (Yaat.Sim.Tests)

Seconds; simulated from the baseline TRX except the first row.

| | 16 lanes | 32 lanes |
|---|---|---|
| Actual span | 354 | not run |
| Packing in the order the collections really started | 330 | 276 |
| Committed weights, unknown collections first | 302 | 276 |
| Fresh weights | 288 | 260 |
| Fresh weights, NavDbMutator dissolved | 288 | 260 |
| The same, and the 5 longest classes split | 288 | 175 |
| Per-test grain (what xunit 4 could reach) | 277 | 139 |
| Work divided by lanes | 277 | 138 |

- **Critical chain**: SfoGiveWayCrossingTests, started at 170 s, ended at 341 s. 385 unlisted collections went first, so the heaviest listed one came late. Then a serial tail of 12 s.
- At 32 lanes the floor is PushReplannedPastNeighboursTests, 247 s in one class.
- **collection-weights.json lacks 385 of 1,803 collections**, 2,242 s of 4,431 s of test-work. It was generated on 1 December.

Serial collections:

| Collection | Work | Members | Which need it |
|---|---|---|---|
| NavDbMutator (one chain, beside the others) | 96 s | 123 | **None found.** Three members call `NavigationDatabase.SetInstance`, each with the real `TestVnasData.NavigationDb`; four classes outside the collection call it too. The rest use `ScopedOverride` (AsyncLocal) or only read. |
| Acceptance (DisableParallelization) | 5.4 s | 17 | None found: `InitializeSimLog`, `ScopedOverride`, real data. Its comment gives contention as the reason. |
| GroundConflictDebugSink (DisableParallelization) | 3.9 s | 6 | Five set the static `DebugSink`. GroundConflictClosingDirectionTests does not. |
| FaaDatabaseMutator (DisableParallelization) | 3.0 s | 1 | Yes, `FaaAircraftDatabase.Initialize`. |
| MvaDatabaseMutator (DisableParallelization) | 0.0 s | 1 | Yes, `MvaDatabase.SetInstance`. |
| LoadSensitive (Server.Tests) | 11.5 s (Mac) | 6 | Not judged; its comment names real waits. |

Membership was decided by a source scan of the 148 Sim members for writes to shared state, plus reading every `SetInstance` site. I did not read each class line by line: whoever dissolves a collection does that first.

## 4. The work

The 30 heaviest Sim classes are 2,354 s, 53 % of the test-work. The last column is a source scan; the traced groups follow.

| Class | Work s | Tests | Longest s | What it does |
|---|---|---|---|---|
| PushReplannedPastNeighboursTests | 247.2 | 114 | 13.8 | push planner, ticks a live engine |
| SfoGiveWayCrossingTests | 171.1 | 27 | 68.9 | replays a recording (1 call sites), prefix fixture, ticks a live engine |
| PushTargetPlannerParallelTests | 162.2 | 2 | 129.4 | push planner |
| Issue1429SfoChordChainTrackingTests | 157.9 | 6 | 46.6 | replays a recording (2 call sites), ticks a live engine |
| Issue1467ExitOntoRunwayTests | 137.4 | 20 | 32.6 | replays a recording (2 call sites), ticks a live engine |
| GroundBrainE2ETests | 128.1 | 4 | 103.9 | ticks a live engine |
| SfoPrefixRestoreFidelityTests | 100.0 | 3 | 59.9 | prefix fixture, ticks a live engine |
| DeferredDispatchRestoreTests | 97.4 | 12 | 57.4 | replays a recording (2 call sites), ticks a live engine |
| PushPastParkedAircraftTightTests | 96.1 | 24 | 15.6 | push planner, ticks a live engine |
| PrecomputeBuilderParallelTests | 92.7 | 1 | 92.7 | push planner, layout build |
| Yaat3786OakStand24PushTeFaceSouthTests | 87.2 | 2 | 46.6 | replays a recording (1 call sites), push planner, ticks a live engine |
| LahsoHoldTaxiTests | 73.3 | 31 | 4.1 | ticks a live engine |
| PushHeadOnStandoffTests | 68.7 | 70 | 7.6 | push planner, ticks a live engine |
| PushWaitsOnStandTests | 64.1 | 58 | 7.9 | push planner, ticks a live engine |
| PushReplanMemoTests | 58.7 | 5 | 57.9 | push planner |
| ExitOntoRunwayUnableTests | 57.7 | 15 | 25.0 | replays a recording (1 call sites), ticks a live engine |
| PrecomputeBuilderTests | 53.3 | 16 | 47.7 | push planner |
| OakPrefixRestoreFidelityTests | 46.7 | 2 | 23.5 | replays a recording (1 call sites), prefix fixture, ticks a live engine |
| FilletStandReachTests | 45.0 | 3 | 27.9 | layout build |
| OakCrossingHoldClearanceTests | 44.9 | 29 | 5.6 | prefix fixture, ticks a live engine |
| Issue1429SfoLfConnectorSpeedTests | 43.4 | 1 | 43.4 | replays a recording (1 call sites), ticks a live engine |
| LahsoHoldReleaseTests | 42.8 | 23 | 3.5 | ticks a live engine |
| ChordChainPursuitTests | 40.9 | 24 | 40.6 | replays a recording (1 call sites), ticks a live engine |
| FollowGroundCrossOnRouteTests | 40.7 | 47 | 1.7 | replays a recording (1 call sites), ticks a live engine |
| Issue1357CrossRunwayTouchAndGoOccupancyTests | 37.8 | 5 | 12.4 | replays a recording (5 call sites) |
| OakHoldShortRunwayClearanceTests | 35.5 | 28 | 5.2 | prefix fixture, ticks a live engine |
| PushTargetPlannerSfoTests | 32.1 | 2 | 28.7 | push planner |
| Yaat3214DctOnMissedApproachTests | 30.9 | 90 | 1.2 | ticks a live engine |
| TaxiwayTurnAboutAimTests | 30.5 | 24 | 2.0 | replays a recording (1 call sites), ticks a live engine |
| ArrivalSpacingSamplerSfoHighIntensityTests | 30.4 | 6 | 17.5 | ticks a live engine |

Push planner and precompute tests together are 1,149 s of 4,431 s (26 %), matched by name.

Share of each trace's CPU (inclusive, idle and finalizer threads left out):

| Frame group | Push | SFO give-way | Issue1467 | Chord chain | UI ScenarioEditor | UI Scope |
|---|---|---|---|---|---|---|
| CPU s in the trace | 31 | 84 | 46 | 18 | 72 | 75 |
| Replay driver | 0 | 32 % | **83 %** | **76 %** | 0 | 0 |
| Route search (AutoRouter, SegmentExpander) | 0 | **60 %** | 31 % | 28 % | 0 | 0 |
| Push planner (Tug*) | **82 %** | 3 % | 2 % | 0 | 0 | 0 |
| TickPhysics | 0 | 15 % | 50 % | 27 % | 0 | 0 |
| Ground conflict, outline sweep | 1 % | 11 % | 12 % | 8 % | 0 | 0 |
| Layout build | 2 % | 2 % | 1 % | 3 % | 0 | 0 |
| Navdata and CIFP load | 2 % | 2 % | 1 % | 3 % | 1 % | 1 % |
| Airspace load | 2 % | 2 % | 2 % | 4 % | 0 | 0 |
| Stopwatch | 0 | 1 % | 4 % | 8 % | 0 | 0 |
| `MainViewModel.InitializeNavDataAsync` | | | | | 0 | **48 %** |
| of it `ScopeMapSource.BuildChartFixes` | | | | | 0 | **27 %** |
| `CommandScheme.Default` | 0 | 0 | 0 | 1 % | **19 %** | 0 |

Hottest Yaat frames by self time: `TugKinematics.SimulateMove` 29 % of Push; `AutoRouter.RunAstar` 13 % of SFO and 10 % of Issue1467; `PartialRoute.MaterialiseEdges` 7 % of SFO; `SimulationWorld.Tick` 10 % of Issue1467.

Allocations (sampled):

| Trace | Total | Largest Yaat frames |
|---|---|---|
| Issue1467 | 17.8 GB | `GroundOutlineSweep.SweepPose` 5.0 GB, `AutoRouter.RunAstar` 3.8 GB, `GroundOutlineSweep.ChordDip` 0.7 GB |
| Push | 3.7 GB | `SweepPose` 0.8 GB, `SimulateMove` 0.4 GB, airspace GeoJSON 0.5 GB (once per process) |
| UI ScopeEntryTests | 2.2 GB | `BuildChartFixes` 0.9 GB |

**Paid many times, could be paid once:**

- **Chart fixes**: each MainViewModel rebuilds the same list from the same navdata. The UI suite does it 3,613 times at about 12 ms.
- **Replay prefixes**: Issue1467ExitOntoRunwayTests replays one recording to one second in 10 places; four classes replay the Issue1429 recording; three classes each build their own SfoGiveWayPrefixFixture, and four their own OakPrefixFixture.
- Navdata, CIFP, airspace and layouts are already loaded once per process, 2 to 8 % of a short run: no gain there.

## 5. Probes (measured)

| Probe | Before | After |
|---|---|---|
| Whole yaat suites together: 3 UI and 2 Client processes, Sim on workstation GC | 461.2 s, 3,500 CPU s | **387.8 s, 3,241 CPU s** |
| of it Client.UI.Tests, last shard to end | 460.8 s, 428 CPU s | 200.8 s, 505 CPU s |
| of it Client.Tests, last shard to end | 249.0 s, 121 CPU s | 120.3 s, 128 CPU s |
| of it Yaat.Sim.Tests | 346.0 s, 2,934 CPU s | 387.4 s, 2,588 CPU s |
| Yaat.Sim.Tests by itself, server to workstation GC | 361.5 s, 3,255 CPU s | 364.7 s, 2,760 CPU s |
| UI in 4 and Client in 2 processes, no Sim beside them | 293.4 and 149.7 s (each by itself) | 120.0 and 94.2 s |
| Issue1467ExitOntoRunwayTests by itself, workstation GC (one run before: gate refused a second) | 78.5 CPU s | 48.2 and 53.0 CPU s |
| LahsoHoldTaxiTests by itself, workstation GC | 32.1 CPU s | 29.0 CPU s |

- Sim's own wall rose 41 s in the joint run. The shards run beside it and GC mode changed at the same time, so this run does not say which caused it; by itself, workstation GC was wall-neutral.
- A shard costs start-up and JIT: 4 UI shards used 503 CPU s against 333 for one process. Three is the better number.
- All counts match: UI 3,377 + 2,187 + 2,356 = 7,920; Client 7,824 + 1,213 = 9,037.

## Ranked fixes

| # | Fix | Files | Wall of test-all | CPU | Risk | Product code |
|---|---|---|---|---|---|---|
| 1 | Run Client.UI.Tests as 3 processes and Client.Tests as 2 | tools/test-all.ps1, TestAllWatchdog.ps1, tests/Yaat.Client.Tests/ModuleInit.cs | -16 % with #2 (measured, 16 threads). In the routed buildbox run UI ended 81 s after Sim (7 %); in the Mac run Sim ended last, so 0 there until Sim shrinks | +84 s (+2 %) | Medium | no |
| 2 | Workstation GC for Yaat.Sim.Tests (not taken) | Yaat.Sim.Tests.csproj | none by itself (measured) | **-12 to -15 % of Sim** (measured) | Low | no |
| 3 | Share replay prefixes | the Issue1429, Issue1467 and sfo-gc-28rt test classes, one fixture per recording | shortens the longest chains | about -190 s, -6 % (estimated) | Medium | no |
| 4 | Do not bring bin/ back from a test-all | gate's remote.json, `noOutputs` | about -70 s of 1,110 on the buildbox (measured in one run), 0 on the Mac | none | Low | no |
| 5 | Refresh the weights, and do it on a schedule | collection-weights.json | -14 to -41 s of Sim at 16 lanes, -16 s at 32 (simulated) | none | Low | no |
| 6 | Cache the chart fixes per NavigationDatabase | src/Yaat.Client/Services/ScopeMapSource.cs | about -43 s of the UI chain before sharding, a third of that after (estimated) | about -43 s, -1 % | Low | **yes** |
| 7 | Split the 5 longest classes | PushReplannedPastNeighbours, SfoGiveWayCrossing, Issue1429SfoChordChainTracking, Issue1467ExitOntoRunway, GroundBrainE2E | 0 at 16 lanes, about -85 s at 32 (simulated) | none | Low | no |
| 8 | Start the Sim suite once Yaat.Sim.Tests is built | tools/test-all.ps1 | up to -57 s where Sim is last (estimated from one log) | none | Medium | no |
| 9 | Dissolve Acceptance, take GroundConflictClosingDirectionTests out of its collection | the 18 classes, AcceptanceFixture.cs | up to -6 s, under 2 %, trivial | none | Low | no |
| 10 | Dissolve NavDbMutator | 123 test classes, NavDbMutatorCollection.cs | 0 today; after #7 its 80 to 96 s chain is the next one to matter | none | Low | no |
| 11 | Preview the route once in two SfoGiveWay setup loops | SfoGiveWayCrossingTests.cs | shortens the chain that ends last | about -50 s, -1.5 % (estimated), trivial | Low | no |

**#1.** Each shard but the last passes `--filter-class "<prefix>*"` for its groups; the last passes `--filter-not-class` for all of those, so a new class always lands in the last shard and none is dropped. The `--list-tests` count became a static check: test-all refuses to start when two shards' prefixes overlap, a shard is empty, or a test project is in neither or both of the unsharded filter and the shard file. First fix a race: Yaat.Client.Tests' `SweepStaleDirs` deletes a sibling folder that has no pid marker yet, so two shards starting together can delete each other's app-data folder. Yaat.Client.UI.Tests already has the one-hour grace for this (`MarkerlessGraceAge`); Client.Tests needs the same. The watchdog must know several hosts of one name.

**#2.** Not taken: Yaat.Sim.Tests stays on server GC, because the 64-lane builder showed no clear gain from workstation GC. The figures above are from the 16-thread PC. Yaat.Server.Tests carries the same setting; I did not measure it.

**#3.** The pattern exists (SfoGiveWayPrefixFixture, and the fidelity tests that pin it). The last pass measured 183 to 51 s of test-work with it. Per recording: one lazy fixture holding the snapshot at each second the classes need, one restore per test, and one fidelity test that a restored engine ticks as a fresh replay does. An assembly fixture serves several classes without putting them in one lane. Every test keeps its whole window. The fidelity tests keep their own fresh replays: those are what they test.

**#4.** `gate remote add noOutputs yaat "pwsh tools/test-all.ps1"`, then check that a failed run still brings .tmp/dumps back. This is shared machine configuration, so it is the owner's or gate's change.

**#11.** The loop previews the same taxi route every second only to learn when the traffic has cleared. Keep the route while the held aircraft stands still; the asserts after the loop still preview afresh.

**Same files:** #1 and #8 (test-all.ps1). #3, #7 and #11 (SfoGiveWay, Issue1429, Issue1467 classes): do #3 and #11 first, then measure which classes still need a split. #5 goes last, after #3, #7, #9 and #10, since each changes the collections.

**What proves that no coverage was lost**, for every fix: the test count per assembly is the same before and after, no test is removed, skipped or given fewer rows, no timeout or assertion changes, and for #3 the fidelity test fails when one field is left out of the snapshot.

**Leads, without a figure for the gain:** `GroundOutlineSweep.SweepPose` is 28 % of the bytes allocated in a replay; `PartialRoute.MaterialiseEdges` fills an array and then copies it into a list; `CommandSchemeParser.ExpandSpeedUntil(string)` builds the whole default scheme per call (19 % of the ScenarioEditor trace); `TugKinematics.SimulateMove` is 29 % of the push traces; `DOTNET_TieredPGO=0` cut one UI class from 56.6 to 47.9 CPU s in a single run.

## Ruled out

- **xunit.v3 4.x for its parallelism inside a class**: 288 against 277 s at 16 lanes, and nearly all of that gap is the serial tail. At 32 lanes the per-test grain would give 139 s, but splitting five classes already gives 175 s. The three Avalonia projects must stay on 3.2.2 anyway.
- **An assembly fixture for navdata or layouts**: already static, once per process.
- **Turning on parallel collections in Client.Tests or Client.UI.Tests**: they share preferences, one dispatcher and a navigation singleton. Processes give the isolation for free.
- **`TieredCompilation=0`**: slower, 82.9 against 78.5 CPU s. **`gcConcurrent=0`** and a **64 MB gen0** on top of workstation GC: no gain, 54.1 and 54.0 against 53.0.
- **Yaat.Server.Tests**: off the critical path in both logs. Its longest collection is 48.5 s of a 110 s span.
- **Shortening a replay or sweep**: not proposed anywhere. GroundBrain's same-seed run and the parallel-equals-sequential planners are comparisons over their whole length.

## How often test-all runs (record)

Source: gate's journal archive since 17 December, and 2,039 session transcripts for edits and failures. An edit made outside a Claude session is not seen.

| Machine | Runs | Hours | Median |
|---|---|---|---|
| Mac | 781 | 134.2 | 543 s |
| buildbox | 149 | 36.3 | 882 s |
| this PC | 1 | 0 | |

That is 931 runs; 923 are plain test-all, and 922 of those have a verdict (169.8 h). They come from 332 trees: a median of 2 per tree, 5 at the 90th percentile, most in X:/dev/yaat itself and yaat-3884 (31). All yaat test runs together: 8,653 runs, 357 h.

| What had changed since the tree's previous full run | Runs | Hours | Red |
|---|---|---|---|
| First run of the tree | 332 | 63.8 | 73 |
| After a green: code | 400 | 73.4 | 30 |
| After a green: nothing seen | 52 | 6.5 | 3 |
| After a green: docs and a git operation | 12 | 2.7 | 1 |
| After a green: only tests or docs, or only git | 5 | 0.9 | 0 |
| After a red | 121 | 22.4 | 31 |

No run after a green had docs alone as its change.

**Reds: 138 runs, 23.7 h.** The failing tests could be recovered for 92; 6 were build errors, 40 left no trace.

| Of the 92 | Reds |
|---|---|
| Shown by a handful of convention tests alone | 30 |
| Shown by those, or by a test class the item had itself edited | 58 |
| Shown by those, or by all of Yaat.Sim.Tests | 84 |
| Only seen in the client or server projects | 8, of them 4 in client projects with no client file edited |

The convention tests are RecordingCorpusRoutingCensusTests, ScenarioLoadPrepareCommitTests' determinism test, GroundPhaseConvention, PrecomputeSourceHashesTests, SplitBlockPreservationTests, ClassifyCommandCompletenessTests and TickPerformanceRegressionTests. In the baseline they took about 4 s of test time in all.

Rules, for the owner to decide:

| Rule | Would have saved | Cost in reds found later |
|---|---|---|
| **A. One full run per item, on its final state, and one after each red.** Between rounds: the item's own classes and the convention tests | about 434 of 884 item runs, 80 h (47 %) | 117 reds came in a run that was not the tree's last. None is lost, since the last run still covers everything, but those the short set misses (about 4 in 10 of the recovered ones) show only at the end |
| B. A tree with only client files edited skips Yaat.Sim.Tests and Yaat.Server.Tests | part of 66 runs, 9.4 h | One of its 7 reds also named a Server.Tests failure, so a last full run stays |
| C. Refuse a full run on a tree whose last one was green and unchanged | up to 52 runs, 6.5 h | 3 of them were red: an edit the record misses, or a flaky test |

Rule A saves most. The model assumes the final run comes after the last edit, and that the short set itself costs little.

## What the docs say that is no longer so

- docs/test-suite-speed.md: test-all 69.9 s, Sim 57.2 s, 489 CPU s and 9,363 tests. Now 461 s for the yaat suites alone, 361 s, 3,255 CPU s and 33,057 tests. "811 s over 16 workers, 89 % efficiency" is now 4,431 s and 78 %.
- The same file and SKILL.md: "no difference between the per-class and the per-test scheduler". Still nearly so at 16 lanes, not at 32 (260 against 139 s).
- SKILL.md: "wins come from per-test CPU, not parallelism". For test-all the largest wall gain is now parallelism, in the client assemblies.
- docs/plans/test-suite-speed.md: server GC "about 6 % faster in wall". On the whole suite there is no wall gain, and workstation GC uses 12 to 15 % less CPU. The csproj comment repeats the old figure.
- The same plan: three Oak classes and one Sfo class on prefix fixtures. Four and three classes use them now, each with its own instance.
- NavDbMutatorCollection.cs: "mutate Instance with synthetic data". No member does.
- speedscope_cpu.py: besides PollGCWorker, it counts the idle finalizer thread as CPU (26 % of one trace). My aggregator drops that thread and the pool's waits.
- Still true: alloc_ticks.cs was again run from a copy outside the repo. The server TRX does come back when `--results-directory` names a folder git does not ignore.

## Findings that hold elsewhere

- **Look at the serial assembly first.** In .NET a UI test project that cannot run in parallel sets the suite's length once the others are parallel. Three processes: 461 to 201 s for that assembly, 18 % more CPU.
- **Server GC in a test project is a CPU tax.** Workstation GC used 12 to 15 % less on a full parallel suite and 10 to 39 % less on single classes, at the same wall for the suite. A benchmark on a subset had said the opposite.
- **Process shards are not free.** Each pays start-up and JIT again: 4 shards cost 51 % more CPU than one process, and the fourth bought little.
- **A longest-first table rots within a month.** 21 % of the collections, holding half of the work, were missing, and "unknown first" then delays the known heavy ones.
- **Do not haul build output back from a test run.** 9.5 GB, 70 s, for files nobody read.
- **A few convention tests find a third of the reds in seconds.** Run them before the full suite.
- **Made things slower**: `TieredCompilation=0`, by 6 % CPU on one class (one run).

## Left behind

- Tracked files: `git status --short` is empty in both trees.
- Kept in X:/dev/yaat.wt/suite-speed/yaat/.tmp/prof/: the TRX files (base-* baseline, wsgc-Sim, ui-s* and cl-s* shards, b-* and a-* before and after, mac-Yaat.Server.Tests), the gate logs, and the scripts that made the tables (sched.py, sim.py, agg.py, incl.py, shards.py, run-plan.ps1, ana3.py with its JSON). Traces and temp folders are in the Recycle Bin.
- The yaat tree holds ignored bin/ folders from the routed Release build.
- Processes: every test host and trace I started has ended; a search for them by name and by tree path found none.
