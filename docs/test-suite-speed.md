# Test suite speed

> Reference: the baselines, method and the TUnit verdict (do not migrate) stay; the three open follow-ups at the end are not scheduled. Profiling itself is the `dotnet-test-suite-profiling` skill.

**Gate ceilings come from routed runs.** Gated `dotnet test` runs route to a builder, so the full-suite ceilings are measured there: three routed `--slot heavy` runs of `dotnet test <solution> -c Release` per repo after one warm-up, ceiling about 3x the median load-adjusted seconds. yaat measured a median of 218 s on builder@mac-mini (ceiling 660 s); yaat-server 133 s on builder@leftos-buildbox (ceiling 400 s).

`tools/test-all.ps1` runs `Yaat.Client.UI.Tests` and `Yaat.Client.Tests` as several processes each (`tools/test-shards.json`; [test-harness.md](test-harness.md)), since their tests run one after another within a process.

The table below is a builder-independent figure from this PC (2026-09-04, Release, 16 cores, quiet machine, median of 3, `tools/measure-test-loop.ps1`); it no longer sets any ceiling.

| | |
|---|---|
| `tools/test-all.ps1`, both repos | **69.9s** |
| Sim.Tests, dev filter (9,363 tests) | **57.2s** wall, 489s CPU |
| Sim.Tests, unfiltered (10,586 tests) | 71.9s wall, 585s CPU |
| One filtered class (30 tests) | 2.3s |
| Incremental rebuild after a test edit | 3.3s |

Historical (2026-08-26): ~2m50s for the gate; Sim.Tests 92s, 1,358s CPU, 8,686 tests. The tasks
below did that work — CPU is down 64%, wall down 38%.

**On the 16-worker local machine the suite is near its scheduling limit, and more parallelism cannot help.** 811s of test-work over 16 workers has a hard floor of 50.7s; actual is 57.2s, i.e. **~89% scheduling efficiency**. `tools/analyze-test-schedule.py` LPT-packs a TRX under both a per-class and a per-test scheduler and finds **no difference between them** — the heaviest class (36.3s) sits below the divisibility bound, so class grouping never becomes the constraint. That compares the scheduler's grain, not the order collections start in.

**On the 64-lane builder, start order matters.** The profile shows 837s actual against 691s for a longest-first packing: the tail is a heavy collection started late. `CollectionWeightOrderer` (an assembly-level xunit collection orderer in `tests/Yaat.Sim.Tests/`) starts the heaviest collections first, from the committed `collection-weights.json` (collection key → whole seconds; a default collection's key is its class full name, a `[Collection]` one's is its name). Measured on the builder: 579s before, 521s and 531s after.

The table is refreshed by hand: `uv run --no-project python tools/refresh-sim-collection-weights.py <trx> [--machine <name>] [--lanes <n>]`, whose docstring carries the command that produces the TRX. A new heavy class weighs 0 and runs last until the next refresh.

> **Do not read CPU/wall as core utilisation.** It is now 8.6× of 16, down from 14.8×, which looks
> like idle capacity and is not: the optimisations below removed CPU work (−64%) faster than wall
> time (−38%), so the ratio fell while the schedule stayed just as full. CPU/wall measures how
> CPU-bound the tests are. To ask whether the *scheduler* is leaving capacity on the table, simulate
> the packing — that is what `analyze-test-schedule.py` exists for. This misreading was made and
> caught here; it nearly reversed a recommendation.

305 tests (>1s each) account for 89% of CPU; 72 tests (>5s) for 44%. These are
`SimulationEngine.Replay(recording, N)` E2E tests re-simulating from t=0 (287 sites, median N=200s, max 2,835s).

Decisions:
- Snapshot-seek already exists as **hybrid replay** (`Replay(recording, 0)` → `RestoreFromSnapshot` → `ReplayOneSecond`; `docs/e2e-tdd-issue-debugging.md` §5b, 51 test files use it). Converting from-zero `Replay(recording, N)` tests to it is a per-test judgment (hybrid tests only the post-T slice and can false-pass a fix that alters the path before T), so no blanket conversion was done.
- Stay on xunit.v3 **3.2.2** (not 4.0.0): Avalonia.Headless.XUnit 12.1.0 pins `xunit.v3.extensibility.core 3.2.2`.
- **Stay on xunit.v3, not TUnit** (evaluated in a worktree; git history has the evaluation plan `tunit-migration.md` with the probe-by-probe findings): the scheduling prize measures 0.0s (both scheduling models hit the same 50.7s divisibility bound), and TUnit's source generator adds ~5s to every incremental build at 9,306 cases — a penalty that grows linearly with test count.

  The edit-run loop would go from ~5.6s to ~10.4s. If it is ever revisited: TUnit and xunit.v3 cannot coexist in one test process (Microsoft.Testing.Platform hosts one framework), so a project converts big-bang, and the swap must be verified by *test count* (`--list-tests` reconciled against the baseline), not by a green summary.

## Tasks

### A. Run test assemblies concurrently — xunit v3 + Microsoft.Testing.Platform
- [x] `Yaat.Sim.Tests`: xunit 2.9.3 → xunit.v3 3.2.2, `MartinCostello.Logging.XUnit` → `.v3`, drop `using Xunit.Abstractions`
- [x] `Yaat.Server.Tests`: same migration (+ drop unused `coverlet.collector`)
- [x] `UseMicrosoftTestingPlatformRunner=true` on all four test projects; `global.json` `test.runner` in both repos
- [x] `tools/test-all.ps1`: MTP filter syntax (`--filter-not-trait`); modules run in parallel (yaat solution 131s → 106s)
- [x] CI: `ci.yml` (both repos), `nightly-taxi-grid.yml` — filter + TRX flags; `nightly-review.yml` prose example
- [x] Docs/skills: `CLAUDE.md`, `docs/test-harness.md#running-tests`, `docs/logging.md`, `test-fix`, `stt-pipeline-debugging`, …
- [x] Fixed: `GlobalKeyHookService` ran SharpHook's hook thread as a foreground thread — MTP refused to exit
      (`Foreground threads were left running`) after any UI test that built a `MainWindow`; now `runAsyncOnBackgroundThread: true`
- [x] Server GC on Sim/Server test projects: Sim suite 92s → 80s (workstation GC left 16 test threads in `PollGCWorker`)

### B. Profile the tick loop under replay, fix hot spots
- [x] `dotnet-trace` CPU + gc-verbose on `Issue172Ual2164TerminusTests` (20.8s in-suite). Method + aggregation scripts:
      `scratchpad/speedscope_agg.py` (a throwaway script, not committed: CPU per thread from speedscope JSON), `.tmp/alloc-aggregator.Program.cs` (TraceEvent
      AllocationTick → type + nearest Yaat frame). Findings for that test (9.3s CPU on the test thread, 4.4 GB sampled allocations):
      - 29% `RecordingArchive.LoadSnapshotAircraftForSpawnSynthesis` — every snapshot fully decoded (Brotli → `string` → JSON) to
        find first-seen callsigns; snapshot 0 decoded three times. 43% of all allocations.
      - 8% `MagneticDeclination.GetDeclination` — each `Geo` WMM evaluation allocates ~100 KB `double[,]`; 371 MB per test.
      - 23% `TaxiPathfinder.ResolveExplicitPathDetailed` for one TAXI command (`RunBoundedDetour` 1.3s); `ImmutableHashSet<int>`
        visited-set churn ~350 MB (the set was replaced in D; the detour search itself remains a follow-up).
      - 35% of thread CPU in `Thread.PollGCWorker` + finalizer thread 3.3s in `SharedArrayPool.Trim` (gen2 pressure) → Server GC above.
      - One-time per process: CIFP parsing ~860 MB of `ReadLine` strings (SIDs parsed twice: `LoadSids` + `GetSupplementarySids`),
        `AirspaceDatabase.LoadDefault` 0.75s (lazily, on the physics path).
- [x] `RecordingArchive`: deserialize straight from the Brotli stream; decode snapshot 0 once; spawn synthesis scans later snapshots
      with `JsonDocument` and deserializes only first-seen aircraft
- [x] `MagneticDeclination`: process-wide 0.02° grid cache, evaluated at cell centres (order-independent → reproducible replays)
- [x] `RecordingLoader.Load` memoized per path (engine never mutates `Actions`; `FromSnapshot` copies DTOs)
- [x] Guard: targeted replay/archive classes (102 tests) + `tools/test-all.ps1`

### C. Budget-bounded loop audit
- [x] 161 fixed-budget tick loops with no early exit, in 94 files (a throwaway `scratchpad/loop_audit2.py`, not committed), ranked by class duration
- [x] Verdict: every costly one is a **window invariant** (min-distance over 300s, spawn counts over an hour, max-altitude over a
      climb window, stall counting) — breaking early would change what's proven; `PatternDirectionResetTests` already breaks.
      The cost in the slow classes is the `Replay(recording, N)` seek, not the loop. **No conversions made.**

### D. Follow-ups from the profile
- [x] Pathfinder: `PartialRoute.VisitedNodeIds` is a `VisitedNodeSet` (sorted `int[]`, copy-on-add) instead of `ImmutableHashSet<int>`
- [x] CIFP: `CifpAirportIndex` — one byte-range scan per file per process; airport-scoped parsers no longer stream the whole 50 MB file
      per call (the supplementary-cycle file is a different file, so both cycles were paying a full scan per airport per procedure type)
- [x] Test `ModuleInit` warms `AirspaceDatabase.Default` / `MilitaryRouteDatabase.Default` on a background task (the server already does)
- [x] `docs/plans/MAIN.md` index created

### E. The fixed floor of a filtered run (2026-09-04)

A filtered run costs the same whether it runs 0 tests or 30 — the floor, not the tests, is what a
tight TDD loop pays. Decomposed with `--filter-class "*.NoSuchClass"` plus temporary stopwatches in
`ModuleInit`, against a shape-matched synthetic xunit project (`tools/gen-synthetic-suite.py`) as
the control:

| Phase | Cost | Ours? |
|---|---:|---|
| process start → `ModuleInit` (11 assemblies) | ~32 ms | no |
| **live HTTPS GET to `configuration.vnas.vatsim.net`** | **~240 ms** | **yes — fixed** |
| rest of `ModuleInit` (CIFP resolve 9 ms, flags) | ~10 ms | yes |
| xunit init + discovery + JIT over the assembly graph | ~2.17 s | mostly no |

- [x] The vNAS config fetch ran unconditionally in `NavDataPathResolver.ResolveCore`, before any
      cache check and regardless of `AllowDownload` — so every test process paid a TLS handshake and
      the suite depended on VATSIM being reachable. Now fetched only when a download could follow;
      `ModuleInit` passes `AllowDownload: false`. **Floor 2.42 s → 2.11 s; one class 2.58 s → 2.23 s.**
      Guarded by `NavDataPathResolverTests.TestProcess_ResolvesNavData_WithoutContactingVnas`
      asserting `ConfigFetchCount == 0` (an assertion on the call, not on a duration).
- [x] Measured, rejected: **ReadyToRun**. `dotnet publish -p:PublishReadyToRun=true` cuts the floor
      2.53 s → 2.21 s, but only for a *published* exe, so the whole dev loop would have to stop
      using `dotnet test`. Not worth the workflow change for ~0.3 s.

The remaining ~2.17 s is CLR startup plus xunit reflection discovery over YAAT's assembly graph —
the same synthetic project at the same test count does that phase in ~0.87 s, so ~1.3 s is the cost
of our assembly graph specifically. Not reducible without changing framework or splitting the
assembly. (Source-generated discovery *is* the one thing that would attack it — see the TUnit
decision above for why the build-time cost outweighs it anyway.)

Note for anyone re-measuring: `--list-tests` is a poor proxy for discovery. On the synthetic project
it costs ~1.06 s more than a zero-match run at the same test count, almost all of it printing ~9,300
lines to the console.

## Tick-performance regression tests

`TickPerformanceRegressionTests` (`Yaat.Sim.Tests/Simulation`) fails early when a change makes the simulation too slow. Both tests time the bare `SimulationEngine.TickOneSecond` on one room: `issue153-s2-oak-5-2-scenario.json` at seed 42 with AI Ground and AI Local observing (`ObserverBrain` issues no commands, so the scenario's preset push and taxi commands and its arrival generators move the traffic). The room ticks until at least 20 aircraft are active plus a JIT warm-up, then a 300 s window is measured; the window must keep at least 20 aircraft.

The measured pass is the second in the process: a room is first built and ticked through the whole window unmeasured, then thrown away. That pass fills the process-wide caches the window touches (`MagneticDeclination`'s grid of declination values is one, and a miss allocates about 921 KB), so the figure is the same whether or not another test ticked the same airport earlier in the process.

- **`TickAllocations_MeanBytesPerSimSecond_StayWithinTenPercentOfBaseline`, on every commit.** A deterministic measure, so it can run on shared CI runners.

  It compares the mean allocated bytes per sim-second with the running platform's entry in `tests/Yaat.Sim.Tests/TestData/tick-allocation-baseline.json` (`scenario`, `seed`, `windowSeconds`, then one `meanBytesPerSecond` and `recordedOn` per runtime identifier under `platforms`; read from the source tree, and the first three are checked against the test).

  The recorded figures for macOS arm64 and Windows x64 agree; each platform still has its own entry, and a platform with none skips the test and prints its measurement.

  It is one-sided: it fails above +10% and only prints an "improved" note below −20%. Re-record when a change is accepted: set `YAAT_TICK_ALLOC_REBASELINE=1` (on a routed gate run pass `--env YAAT_TICK_ALLOC_REBASELINE=1`) and run only `TickPerformanceRegressionTests`, in Debug, which gives a higher figure than Release; the test then rewrites the running platform's entry instead of asserting, keeping the others, and the diff is reviewed before commit.
- **`TickCpu_P95PerSimSecond_StaysWithinTenthOfTickPeriod`, under the `Nightly` trait**, measured in thread CPU time plus GC pause rather than wall time (`Yaat.Sim.Diagnostics.ThreadCpuTime`), asserted on the 95th percentile over the window, never on one tick. The budget is the fixed tick period / 10 (100 ms), which leaves headroom for ten rooms on the hosted loop's one tick thread. It runs in the existing `nightly-taxi-grid.yml` workflow.

Wall time was rejected for the per-commit guard because it is noisy on shared runners. The soak runner (about 420× realtime, byte-identical seeds) and the `dotnet-test-suite-profiling` skill's trace method serve the first baseline and the diagnosis of a failure.

## Follow-ups (not done)

- [ ] The bounded-detour search itself (`SegmentExpander.RunBoundedDetour`, >1s for one TAXI resolution) — algorithmic; needs its own profile.
- [ ] Per-test review of from-zero `Replay(recording, N)` sites that could legitimately be hybrid replay (see Decisions).
- [ ] Two strings still carry the dead VSTest filter syntax (`--filter "Name~X"`), stale since the MTP migration: `tools/hooks/claude-guard-cases.jsonl:13` (a guard test case — keep the case, swap the syntax to `-- --filter-method "*X*"`) and the comment at `.claude/workflows/pathfinder-v2-verdict-pass.js:8`.
