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
yaat-server/tools/Yaat.SoakRunner/
  Yaat.SoakRunner.csproj  Program.cs  SpacingReportRun.cs  ProgressReporter.cs
yaat-server/tests/Yaat.Server.Tests/Soak/   episode, options, report and recording tests
```
