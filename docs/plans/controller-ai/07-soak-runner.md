# 07 — Soak Runner

Part of [Controller AI + Soak Harness](README.md). The standalone tool that runs AI-controlled
scenarios headless for many sim-hours and emits findings + artifacts. Detectors and report formats
in [08](08-detectors-and-findings.md); live attach in [09](09-live-attach.md).

## Placement (locked decision)

**The runner lives at `yaat-server/tools/Yaat.SoakRunner` and drives the RoomEngine path** via a new
`HeadlessRoom`. Verified rationale:

1. Only the server records commands — `RoomEngine.SendCommandAsync` → `Record(new
   RecordedCommand(...))`; standalone `SimulationEngine.SendCommand` does **not** append to
   `ActionLog`, so a SimulationEngine-only runner would produce non-replayable artifacts.
2. The full lifecycle machinery is server-side: `TickProcessor.ProcessPostPhysics` runs auto-accept
   (without it every AI handoff strands), the solo point-out approval, autotrack, conflict/ERAM/ASDEX
   processing, auto-delete, warnings fan-out. `RoomEngine.AdvanceOneSecond` is the exact live tick
   path and is already driven headless by `RoomEngineTestHarness.Tick()`.
3. Tool-project precedent exists in that dependency direction (`yaat-server/tools/Yaat.SwimSlice`
   references `$(YaatSimProject)` + `Yaat.Server.csproj`); a yaat-repo tool referencing yaat-server
   would invert the public→private direction.

Rejected: runner in yaat `tools/` on bare `SimulationEngine` (fails on handoffs/recording); lifting
auto-accept etc. into Yaat.Sim (large refactor of deliberately server-owned behavior for zero
product benefit).

Consequence: cross-repo feature — detector framework + bug_bundle tooling in yaat, host + runner +
attach mode in yaat-server — planned and landed together per house rules.

## Calibration run

The Ground-only baseline of [08](08-detectors-and-findings.md) "False-positive management". From the yaat-server root, derive the scenario, then run one gate call per seed (42, 43, 44), replacing `N`:

```
python -I -c "import json,sys; d=json.load(open(sys.argv[1],encoding='utf-8')); del d['aircraftGenerators']; json.dump(d,open(sys.argv[2],'w',encoding='utf-8',newline='\n'),indent=2)" ../yaat/docs/atctrainer-scenario-examples/01H08FSWF5NCDXTQMQ3BWB0BND.json .tmp/scenarios/oak-s1-departures.json

pwsh -NoProfile -File tools/gate.ps1 run --cd <yaat-server root> --log .tmp/soak-calib-N.log --timeout 900 --slot heavy -- dotnet run --project tools/Yaat.SoakRunner -c Release -- run --scenario .tmp/scenarios/oak-s1-departures.json --seed N --sim-hours 2 --positions GC --runway 30 --fail-on stuck --out .tmp/soak/calib-seedN
```

The gate carries `.tmp/scenarios` to the builder, and the outputs under `.tmp/soak/` come back on passing and failing runs. Exit 2 is not by itself a failed calibration: read the findings.

## Ground throughput report

`--ground-throughput` measures what AI Ground moves. `GroundThroughputSampler` reads the world each sim-second, and the runner writes `episodes/ep00/ground-throughput.json` and `.txt`, neither with a wall-clock field.

With no AI Local staffed (no `LC` in `--positions`), the runner counts each departure when it first holds short of its departure runway and then removes it with a recorded `DEL` (connection `SOAK-RUNNER`), so a replay removes it too. With a Local staffed nothing is removed.

The report holds:

- **Movements**, as counts and per sim-hour: departures reaching the departure bar, touchdowns and gate-ins. An arrival that the Parked auto-delete mode removes as it parks still counts as a gate-in.
- **Stops**: stopped seconds by cause (`GroundStopCause`, judged by `GroundStopClassifier`), the median and longest of each aircraft's longest stop, and the longest stops listed one per aircraft.
- **Stuck at the end** (`stuckAtEnd`): each aircraft whose stop still open at the last sample is 900 s or longer (`GroundStandstill.StuckAtEndSeconds`), with its callsign, the stop's length, taxiway and cause, whom it waits for, the circle it is in and its phase.
- **Circles of waits** (`circles`): aircraft waiting for each other in a circle at the last sample, each stopped, or waiting with its push on its stand for another aircraft, 120 s or longer (`GridlockDetector.GridlockAfterSeconds`). A circle's `kind` is `Alley` when a member stands where its push ended (`HoldingAfterPushbackPhase`), else `Stand` when a member is such a waiting push, else `Other`.

  A wait is the aircraft's yield target or follow lead, its give-way hold's target, the ground conflict detector's blockers, what its tow or its taxi past a tow waits for, or what AI Ground has it wait for (`GroundBrain.WaitsOf`, handed to the sampler as `AiWaits`).

  For each aircraft the shortest circle through it is taken, and each set of members is listed once. A chain of waits that ends is no circle.
- **Holds at an explicit bar** (`barHolds`): every unbroken wait at an explicit hold short the aircraft is not cleared past, with its callsign, what it holds short of, its start and its length, whoever set the bar.
- **Gate delay**, from the first second on the stand to leaving it, apart for departures whose scenario presets push or taxi them (`GroundThroughputPresets`) and for all others, which the AI drives; and the number still at the gate.
- **The clean-run verdict** and its reasons (`GroundThroughputCleanRun`). It does not change the runner's exit code, and the stuck aircraft, circles and bar holds do not change the verdict.

A stop is an aircraft on the ground, off its stand, below the held-aircraft speed. It does not include landing, takeoff or line-up pauses, a push or tug release that nothing holds up, or anything after the aircraft leaves the world.

`--command-delay <min>-<max>` sets the room's command run delay in whole seconds (at most `SimControlService.MaxCommandRunDelaySeconds`), recorded as a setting change so a replay draws the same delays. It works with or without the report. `WAIT` and `BEHIND` lines, pure communication lines, instructor verbs and scenario presets are not delayed.

`pwsh tools/soak-ground-throughput.ps1`, from the yaat-server root, runs S1-OAK-2/3/4 and S1-SFO-P (2) (runway 1R) with Ground alone staffed, over fixed seeds, with the delay off and at 0-15 s. Cases run side by side, and the roll-up is `.tmp/soak-ground/<stamp>/rollup.txt`. It gates itself.

Each roll-up row has `Stuck900` (how many aircraft are stuck at the end), `Circle` (`alley` if any circle is one, else `stand`, else `other`, else `none`) and `LongestBarHold` (its seconds and callsign). Under the table come the runs with an alley gridlock, the runs with an aircraft stopped 900 s or more, the runs with a push on its stand in a circle (also those whose `Circle` says `alley`), and every circle by run.

The Oakland matrix that counts alley gridlocks, from the yaat-server root:

```
pwsh tools/soak-ground-throughput.ps1 -Scenario OAK -Hours 0.7 -Seeds "1001,1002,1003,1004,1005,1006,1007,1008,1009,1010,1011,1012,1013,1014,1015,1016,1017,1018,1019,1020,1021,1023,1024,1025,1026,1027,1028,1029,1030,1031,1032,1033,1034,1035,1036,1037,1038,1039,1040"
```

It is 78 cases. The baseline figure, `runs with an alley gridlock: 37 of 76`, counts the runs ending with at least one `Alley` circle, out of the runs that wrote a report; a case the runner fails has no report and is left out of both numbers.

`pwsh tools/soak-compare.ps1 -Base <pair root> -Branch <pair root>` shows whether a change kept the AI's behaviour: it runs the same cases in two checkout pairs and names the first recorded action or anomaly that differs. yaat-server `docs/server-tools.md` has its options.

Compare results only between runs on the same machine, since each reads its own navdata cache, and only between runs of equal length: OAK's scenario runs out of traffic after about half an hour, so its per-hour rates fall as a run gets longer.

## HeadlessRoom

`src/Yaat.Server/Simulation/Headless/HeadlessRoom.cs` — a production-grade sibling of
`RoomEngineTestHarness` (which stays test-only):

- Real `TickProcessor` + command handlers + `RoomEngineFactory` wiring, one `TrainingRoom`, no
  ASP.NET host, no hubs.
- `CollectingTrainingBroadcast` (production twin of the tests' `SpyTrainingBroadcast`): buffers
  warnings/notifications/terminal/conflict broadcasts per tick for detector consumption. Null CRC
  broadcast/hub contexts.
- **Seeded load:** `LoadScenarioSeededAsync(json, rngSeed)` is the live load with an explicit RNG seed and session start.
- Initializes `VnasDataService`/`ArtccConfigService`/`AirportGroundDataService` with the normal
  `%LOCALAPPDATA%` caches (warm the cache once sequentially before parallel fan-out).

## CLI surface

```
Yaat.SoakRunner run
  --scenario <path>          ATCTrainer scenario JSON
  --seed 42                  random when omitted
  --sim-hours 4              episode budget
  --positions GC,LC,APP,CTR  AI positions to enable
  --runway <id>              the AI's runway in use (needs --positions)
  --runway-config AIRPORT=CONFIGURATION[,...]   named SOP configuration (needs --positions)
  --script <file>            scripted commands (not with --positions)
  --solo / --solo-rpo-commands
  --spacing-report <nm>      arrival-spacing report
  --ground-throughput        ground throughput report
  --command-delay <min>-<max>  command run delay in whole seconds
  --out <dir>                default .tmp/soak/<runId>
  --snapshot-interval 60     sim-seconds between streamed snapshots
  --sim-rate-limit R         optional wall-clock throttle for debugging (default unthrottled)
  --timings                  per-bucket tick timings
  --fail-on hard|stuck|none  default stuck (lowest finding tier that fails the run)
  --disable-detector <id>    repeatable
Yaat.SoakRunner run --list-detectors    id, tier and description of each detector; no --scenario needed
```

Exit codes: `0` clean or below `--fail-on`; `2` a finding at or above `--fail-on`, a tick exception or a script line that threw; `64` usage error (an unknown detector id included); `70` data init or scenario load failure. `stuck` fails on HardFailure or Progress findings, `hard` on HardFailure only, `none` on no finding. Advisory findings never fail a run; a tick exception or script failure fails it whatever `--fail-on` says.

Still intent, not built: a repeatable `--scenario`, `--generators <spec.json>` (base scenario plus IFR/VFR/overflight generator configs), `--seeds 100-149`, `--parallel N`, `--keep-clean-recordings`, `--max-disk-gb`, `--enable-detector`, `report --run <dir>` (seed-matrix summary) and `verify --finding <id> --run <dir>` (determinism check, H5).

## Episode model

A run is one **bounded episode** (`episodes/ep00`, default 4 sim-hours): a fresh room and a fresh recording. Bounding the episode keeps memory small and makes the artifact a self-contained v4 archive replayable from t=0. Still intent: endless soak as a loop of episodes with incrementing seeds, and ending an episode early on scenario completion.

### Run loop (per episode)

`SoakEpisodeRunner.Run` drives one loaded `IEpisodeRoom`:

```
monitor = new RoomSoakMonitor(disabledDetectors)     // one FindingAggregator + every registry detector not disabled
sink = SoakRecordingSink.Open(episode directory)     // recording.partial.zip
snapshot t=0; monitor.Observe(context at t=0)
loop t = 1..budget:
    try { room.AdvanceLiveSecond(); }                // the production per-second body, controller AI included
    catch { observe the tick-exception second; break; }   // state poisoned, episode ends
    AfterSecond hook; send the script lines due at t (a send that throws ends the episode as script-failure)
    drain the AI anomaly ledger (anomalies.jsonl) and SimLog tap; monitor.Observe(context)
    snapshot on the interval, or when a HardFailure or Progress condition starts
final snapshot; monitor.Finish; write findings.jsonl
sink finishes: actions, bookmarks, manifest; rename to recording.zip
```

Notes:

- The runner's catch around `AdvanceLiveSecond` is the tick-exception detector. The artifacts still finalize, and the recording replays deterministically up to the crash, which is the repro.
- **Snapshots stream live** via `RecordingArchiveWriter.WriteSnapshot`, never the export path (which regenerates snapshots by replaying). The extra snapshot when a condition starts lets `bug_bundle.py snapshot --at <t>` land on it.
- Wall-clock decoupling: live traffic disabled; unthrottled tight loop by default.

## Multi-seed orchestration

Still intent: a sequential in-process loop by default; `--parallel N` spawns child processes (one episode each) via self-invocation. Process isolation keeps a tick-loop crash or memory leak in one episode from contaminating the matrix, and sidesteps static-singleton races (`NavigationDatabase` etc. are per-process). Children share the warmed `%LOCALAPPDATA%` cache.

`ProgressReporter` prints a periodic status line; `--timings` adds a `TickTimings` per-bucket table.

## Artifacts and disk

- The archive is written to `recording.partial.zip`, finalized (actions, final snapshot, finding bookmarks) and renamed to `recording.zip` (a `--script` run: `<scenario stem>.yaat-recording.zip`). A hard process crash loses only the archive; seed, scenario and AI version reproduce it by rerun.
- Beside it: `findings.jsonl`, `report.json` (`tierCounts`: `hardFailure`, `progress`, `advisory`, counted from the findings) and, with AI positions, `anomalies.jsonl`. The run directory holds `run.json` and `summary.md`.
- Still intent: clean episodes delete their archive unless `--keep-clean-recordings`, and `--max-disk-gb` aborts the matrix with exit 70.
- No start-trim needed: `bug_bundle.py trim` keeps a prefix (`--max-seconds`/`--max-snapshots`) or chosen moments (`--keep-at`) and
  preserves all actions, and v4 archives always replay from t=0 with snapshots making seeks cheap.
  The runner emits a canned tail-trim command in `report.json` rather than auto-trimming in v1.
- Estimate ~10–50 MB per 4-sim-hour episode with findings.

## Throughput plan

Estimate 50–200× real-time at 20–40 aircraft (5–20 ms/tick with zero clients — broadcasts no-op) →
a 50-seed × 4-sim-hour matrix in roughly 1–4 wall-hours at `--parallel 8`. **H0 validates this
first**; if it measures < 20×, profile via `TickTimings` and consider a headless flag that skips
strip/TDLS sub-processes.

## File map (runner half)

```
yaat-server/src/Yaat.Server/Simulation/Headless/
  HeadlessRoom.cs  HeadlessRoomOptions.cs  IEpisodeRoom.cs  CollectingTrainingBroadcast.cs
  NullCrcBroadcast.cs  NullHubContext.cs  NullLaddListSource.cs
yaat-server/src/Yaat.Server/Soak/
  SoakOptions.cs  SoakEpisodeOptions.cs  SoakScript.cs  SoakEpisodeRunner.cs  SoakEpisodeResult.cs
  RoomSoakMonitor.cs         owns the detectors and aggregator; builds contexts; writes findings.jsonl (to be shared with live attach)
  SoakRecordingSink.cs  SoakReportWriter.cs  SoakSummaryWriter.cs  SoakVerdict.cs
  SoakDetectorListing.cs  SpacingReportWriter.cs
  CommandDelayRange.cs  GroundThroughputCleanRun.cs  GroundThroughputPresets.cs  GroundThroughputReportWriter.cs
yaat-server/tools/Yaat.SoakRunner/
  Yaat.SoakRunner.csproj  Program.cs  SpacingReportRun.cs  GroundThroughputRun.cs  ProgressReporter.cs
yaat-server/tools/soak-ground-throughput.ps1
yaat-server/tools/soak-compare.ps1
yaat-server/tests/Yaat.Server.Tests/Soak/   episode, options, report and recording tests
```
