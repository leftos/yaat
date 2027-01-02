# Test suite speed

> Reference: the present figures, what limits them, what was tried and did not help, and the TUnit verdict (do not migrate). Nothing under "Open leads" is scheduled. Profiling itself is the `dotnet-test-suite-profiling` skill. The rules these figures taught, and those of other projects, are in [TESTING_CONVENTIONS.md](TESTING_CONVENTIONS.md), "Speed", and [DOTNET_CONVENTIONS.md](DOTNET_CONVENTIONS.md), "Tests".

**Gate ceilings come from routed runs.** Gated `dotnet test` runs route to a builder, so the full-suite ceilings are measured there: three routed `--slot heavy` runs of `dotnet test <solution> -c Release` per repo after one warm-up, ceiling about 3x the median load-adjusted seconds. The ceilings are 660 s for yaat and 400 s for yaat-server.

| Suite | Machine | Lanes | Wall | Cases |
|---|---|---:|---:|---:|
| `Yaat.Sim.Tests` | builder@leftos-buildbox | 32 | 4m28s | 34,029 |

## What sets the wall time

**`tools/test-all.ps1`.** Its critical path is the yaat build, then the longer of the client assemblies, run as processes, and the longest Sim classes. The yaat-server build and suite run beside that and are off the path.

`Yaat.Client.UI.Tests` and `Yaat.Client.Tests` run their tests one after another within a process, so `tools/test-all.ps1` runs each as several processes (`tools/test-shards.json`; [test-harness.md](test-harness.md)).

**`Yaat.Sim.Tests`.** At 16 lanes the schedule is near its limit: the total test work divided by the lanes sets the wall. At 32 lanes or more the longest class sets it, so what shortens the run there is splitting that class or making its tests cheaper.

**Start order.** `CollectionWeightOrderer` (an assembly-level xunit collection orderer in `tests/Yaat.Sim.Tests/`) starts the heaviest collections first, from the committed `collection-weights.json` (collection key → whole seconds; a default collection's key is its class full name, a `[Collection]` one's is its name). A collection missing from the table weighs more than every listed one, so a new class starts first.

The weights are refreshed at every suite pass: `uv run --no-project python tools/refresh-sim-collection-weights.py <trx> [--machine <name>] [--lanes <n>]`, whose docstring carries the command that produces the TRX. A table left alone goes stale, and classes it lacks then all start ahead of the known heavy ones.

**Server GC** on the Sim and Server test projects stays by decision. On the whole Sim suite it gives no wall gain and costs CPU: workstation GC used 12 to 15 % less at the same wall on a 16-thread PC. The 64-lane builder showed no clear gain from workstation GC. `Yaat.Server.Tests` is unmeasured.

> **Do not read CPU/wall as core utilisation.** It measures how CPU-bound the tests are. Removing CPU work faster than wall time lowers the ratio while the schedule stays just as full. To ask whether the *scheduler* is leaving capacity on the table, simulate the packing with `tools/analyze-test-schedule.py`, which LPT-packs a TRX under both a per-class and a per-test scheduler.

## Decisions

- Snapshot-seek exists as **hybrid replay** (`Replay(recording, 0)` → `RestoreFromSnapshot` → `ReplayOneSecond`; `docs/e2e-tdd-issue-debugging.md` §5b). Converting a from-zero `Replay(recording, N)` test to it is a per-test judgment (hybrid tests only the post-T slice and can false-pass a fix that alters the path before T), so there is no blanket conversion. Tests that start from one second of one recording share the prefix instead ([test-harness.md](test-harness.md)).
- Stay on xunit.v3 **3.2.2** (not 4.0.0): Avalonia.Headless.XUnit 12.1.0 pins `xunit.v3.extensibility.core 3.2.2`.
- **Stay on xunit.v3, not TUnit** (evaluated in a worktree; git history has the evaluation plan `tunit-migration.md` with the probe-by-probe findings): the scheduling prize measured 0.0s on the 16-lane suite it was judged on (both scheduling models hit the same divisibility bound), and TUnit's source generator adds ~5s to every incremental build at 9,306 cases, a penalty that grows linearly with test count.

  The edit-run loop would go from ~5.6s to ~10.4s. If it is ever revisited: TUnit and xunit.v3 cannot coexist in one test process (Microsoft.Testing.Platform hosts one framework), so a project converts big-bang, and the swap must be verified by *test count* (`--list-tests` reconciled against the baseline), not by a green summary.

## Ruled out

- **xunit.v3 4.x for its parallelism inside a class.** Simulated at 16 lanes it gains almost nothing beyond the serial tail. At 32 lanes the per-test grain packs tighter, but splitting the longest classes gets most of that without an upgrade, and the three Avalonia projects must stay on 3.2.2.
- **Workstation GC for `Yaat.Sim.Tests`.** See Server GC above. Adding `gcConcurrent=0` or a 64 MB gen0 on top of workstation GC gained nothing either.
- **`TieredCompilation=0`.** Slower.
- **An assembly fixture for navdata or layouts.** They are already static, loaded once per process.
- **Parallel collections in `Yaat.Client.Tests` or `Yaat.Client.UI.Tests`.** They share preferences, one dispatcher and a navigation singleton; separate processes give the isolation for free.
- **More client test processes without limit.** Each pays start-up and JIT again: a fourth UI process bought little and cost CPU.
- **Shortening a replay or sweep.** A fixed-budget loop asserts over its window (minimum distance, spawn counts, maximum altitude, stall counting), and the same-seed and parallel-equals-sequential comparisons run over their whole length. Breaking early changes what is proven; the cost in those classes is the `Replay(recording, N)` seek.
- **`Yaat.Server.Tests` as a target for `test-all`.** It is off the critical path.
- **ReadyToRun** for the floor of a filtered run. It helps only a *published* executable, so the dev loop would have to stop using `dotnet test`.

## The floor of a filtered run

A filtered run costs the same whether it runs no test or a class of them, and that floor is what a tight TDD loop pays. It is CLR startup plus xunit init, reflection discovery and JIT over YAAT's assembly graph, about 2 s on a 16-thread PC. A synthetic xunit project of the same shape (`tools/gen-synthetic-suite.py`) spends much less there, so the rest is the cost of our assembly graph, not reducible without changing framework or splitting the assembly.

The test process makes no network call at start: `ModuleInit` passes `AllowDownload: false`, guarded by `NavDataPathResolverTests.TestProcess_ResolvesNavData_WithoutContactingVnas`.

When measuring the floor, use `--filter-class "*.NoSuchClass"`. `--list-tests` is a poor proxy for discovery, since most of its extra cost is printing every test to the console.

## Tick-performance regression tests

`TickPerformanceRegressionTests` (`Yaat.Sim.Tests/Simulation`) fails early when a change makes the simulation too slow. Both tests time the bare `SimulationEngine.TickOneSecond` on one room: `issue153-s2-oak-5-2-scenario.json` at seed 42 with AI Ground and AI Local observing (`ObserverBrain` issues no commands, so the scenario's preset push and taxi commands and its arrival generators move the traffic). The room ticks until at least 20 aircraft are active plus a JIT warm-up, then a 300 s window is measured; the window must keep at least 20 aircraft.

The measured pass is the second in the process: a room is first built and ticked through the whole window unmeasured, then thrown away. That pass fills the process-wide caches the window touches (`MagneticDeclination`'s grid of declination values is one, and a miss allocates about 921 KB), so the figure is the same whether or not another test ticked the same airport earlier in the process.

- **`TickAllocations_MeanBytesPerSimSecond_StayWithinTenPercentOfBaseline`, on every commit.** A deterministic measure, so it can run on shared CI runners.

  It compares the mean allocated bytes per sim-second with the running platform's entry in `tests/Yaat.Sim.Tests/TestData/tick-allocation-baseline.json` (`scenario`, `seed`, `windowSeconds`, then one `meanBytesPerSecond` and `recordedOn` per runtime identifier under `platforms`; read from the source tree, and the first three are checked against the test).

  The recorded figures for macOS arm64 and Windows x64 agree; each platform still has its own entry, and a platform with none skips the test and prints its measurement.

  It is one-sided: it fails above +10% and only prints an "improved" note below −20%. Re-record when a change is accepted: set `YAAT_TICK_ALLOC_REBASELINE=1` (on a routed gate run pass `--env YAAT_TICK_ALLOC_REBASELINE=1`) and run only `TickPerformanceRegressionTests`, in Debug, which gives a higher figure than Release; the test then rewrites the running platform's entry instead of asserting, keeping the others, and the diff is reviewed before commit.
- **`TickCpu_P95PerSimSecond_StaysWithinTenthOfTickPeriod`, under the `Nightly` trait**, measured in thread CPU time plus GC pause rather than wall time (`Yaat.Sim.Diagnostics.ThreadCpuTime`), asserted on the 95th percentile over the window, never on one tick. The budget is the fixed tick period / 10 (100 ms), which leaves headroom for ten rooms on the hosted loop's one tick thread. It runs in the existing `nightly-taxi-grid.yml` workflow.

Wall time was rejected for the per-commit guard because it is noisy on shared runners. The soak runner (about 420× realtime, byte-identical seeds) and the `dotnet-test-suite-profiling` skill's trace method serve the first baseline and the diagnosis of a failure.

## Open leads

None is scheduled, and none has a measured gain unless one is given.

- `GroundOutlineSweep.SweepPose` is the largest Yaat source of bytes allocated in a replay, ahead of `AutoRouter.RunAstar`.
- `PartialRoute.MaterialiseEdges` fills an array and then copies it into a list.
- `CommandSchemeParser.ExpandSpeedUntil(string)` builds the whole default scheme on every call.
- `TugKinematics.SimulateMove` is the hottest frame of the push planner tests.
- `ScopeMapSource.BuildChartFixes` rebuilds the same list from the same navdata for each `MainViewModel`, which the UI tests pay over and over.
- The bounded-detour search (`SegmentExpander.RunBoundedDetour`, over a second for one TAXI resolution) is algorithmic and needs its own profile.
- From-zero `Replay(recording, N)` sites that could legitimately be hybrid replay need a per-test review (see Decisions).
