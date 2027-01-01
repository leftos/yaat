# 08 — Detectors, Findings, and Triage

Part of [Controller AI + Soak Harness](README.md). The anomaly-detection framework (Yaat.Sim), the
findings report, and the triage tooling. Runner mechanics in [07](07-soak-runner.md).

## Detector framework (`src/Yaat.Sim/Soak/`)

Detectors observe only Yaat.Sim types, so they live in Yaat.Sim where they are TDD-able in
`tests/Yaat.Sim.Tests` and shared by the soak runner and the live-attach monitor.

```csharp
enum SoakTier { HardFailure, Progress, Advisory }

interface ISoakDetector
{
    string Id { get; }                       // stable, e.g. "physics-sanity"
    SoakTier Tier { get; }
    void Observe(SoakTickContext ctx);       // once per sim-second, after post-physics; read only
    void Finish(SoakTickContext ctx);        // episode end: audits, close open conditions
}
```

A detector takes its `FindingAggregator` in its constructor and reports into it. A finding's severity follows from its tier: HardFailure is Critical, Progress is Warning, Advisory is Advisory.

`SoakTickContext` carries `ElapsedSeconds`, the world `Snapshot`, this second's drained AI `Anomalies`, the active `Conflicts` (`ActiveConflict`) and `EramConflicts` (`EramActiveConflict`), this second's captured `LogRecords` (from `CapturingSimLogProvider`, registered on the factory `SimLog.Initialize` receives), and `TickException` when one was caught. The host builds it; the context never drains anything.

### Condition model (mandatory dedup)

Detectors never emit raw findings per tick. They open a **condition** keyed by
`(detectorId, subjectKey)` (subject = callsign, conflict-pair id, message template…), update it
while it persists, and close it when it resolves. One condition = **one finding** carrying
`simTimeFirst`, `simTimeLast`, `durationSeconds`, and a peak value. `FindingAggregator` enforces:

- per-detector cap (`MaxFindingsPerDetector`, then a single "suppressed N further findings" finding);
- per-aircraft-per-detector cap (`MaxFindingsPerAircraftSubject`);
- a load-time grace period (`GraceSeconds`) for every tier but HardFailure, suppressing spawn-transient noise.

## Detector list

### Tier A — HardFailure (Critical)

| Detector | Signal |
|---|---|
| `tick-exception` | catch around `AdvanceOneSecond`; exception type + stack in finding data; ends the episode |
| `simlog-error` | captured records at `LogLevel.Error` or above, keyed by (level, category, message template); no aircraft owns them; the message is the first record's text and exception first line, the peak a record count; lower levels are ignored |
| `physics-sanity` | per aircraft, keyed `<kind>\|<callsign>`: `nonfinite` (lat, lon, altitude, IAS, ground speed, true heading), `altitude` (below −1,000 ft or above 70,000 ft), `speed` (GS above 700 kt), `teleport` (moved more than max(3 × GS / 3600, 0.5) NM in one second; skipped on first sight, for a shadow including the second it is assumed, a respawn, or a `WARP`/`WARPG`) |
| `completion-accounting` | an aircraft that left the world with `CompletionReason` still Active, found by diffing the previous second's aircraft references against the snapshot (the DEL-without-completion-stamp gap); live-traffic shadows and unsupported ghost tracks that are not overlays (`AircraftGhostTrack`) excluded |

### Tier B — Progress (Warning)

| Detector | Signal |
|---|---|
| `stuck-aircraft` | a movement-phase stall or an orphaned flight, per the detector's own anchors (`PositionHistory` caps at 10 entries, insufficient); one condition per aircraft and kind (see below) |
| `gridlock` | a cycle of the ground yield graph, every member at `Ground.SpeedLimit` 0, held with the same member set for more than 120 s (see below) |
| `handoff-limbo` | **Not built.** Handoff pending to an AI-covered or virtual position for > (AutoAcceptDelay + 60 s) |
| `ai-rejection` | a `CommandRejected` anomaly from the AI ledger, deduplicated by (position, verb, reason template) with the callsigns as occurrences — the AI is phase-aware by design, so a rejection is an AI bug or a dispatcher bug, both wanted; `PushbackHeld`, `CoordinationTimeout`, `UnansweredPilotRequest`, `CommandAbandoned` and `ForgottenHold` anomalies map one-to-one to open/close findings |
| `queue-stall` | **Not built.** Departure/hold-short queue not advancing while runway ops continue; generator corridor divergence (rearmost spawn distance in `GeneratorSpawnLog` growing without bound) |
| `scenario-completion` | **Not built.** The new completion signal: zero non-shadow aircraft AND delayed/deferred spawn queues empty AND every generator inactive or past MaxTime, sustained 60 sim-s → episode "completed". A *finite* scenario not completing within k× its nominal duration (default k = 3) is a finding; generator soaks (maxTime null) simply run out the budget |

**`stuck-aircraft`, the stall.** An aircraft in a movement phase (`StuckAircraftRule.IsMovementPhase`) with no ordered stop (`StuckAircraftRule.IsOrderedStop`) moves less than 50 ft net for 180 s, or 600 s when it had an `AutoYieldTarget` at any point of the stall. The message is `<phase>: no net movement for <n>s`, with ` while yielding to <callsign>` when it is yielding as the finding opens.

**Departure-queue exemption.** A stalled aircraft in `TaxiingPhase` or `FollowingPhase` is exempt when its wait chain (`AutoYieldTarget`, else the `FollowingPhase` lead, else every wait-for blocker, each a departure for the same runway or the holder) ends at an aircraft holding short at the `DestinationRunway` bar of its own departure runway (`GroundWaitChain.IsQueuedForDeparture`). That runway is `RunwaySpawnCall.RunwayOf`, else a follower's lead departure runway; a follower whose flight plan does not depart its airport (`FollowingPhase.DepartsFromThisAirport`) has none, so is not exempt.

An aircraft with no yield target or lead steps to the aircraft the ground conflict detector stopped it for on the last pass (`AircraftGroundOps.WaitBlockersLastPass`), and every such blocker must itself be the bar holder or a departure for the same runway that leads on to it. The walk ends exempt at the first bar holder; a chain that loops, or runs past 64 steps, is never exempt.

**`stuck-aircraft`, the orphaned flight.** Subject key `orphan|<callsign>`. An airborne aircraft stays within 100 ft, 5 degrees of heading and 10 kt of IAS of where the window began, while its distance to a reference point strictly rises for 20 minutes. The point is the last route fix, or, with an empty route and an assigned heading, the flight-plan destination airport; with neither there is no orphan finding.

**`gridlock`.** The yield graph runs each aircraft to its `AutoYieldTarget`. The subject key is the member callsigns, sorted and joined by `+`; aircraft whose yield path reaches the cycle are attached as occurrences. The condition closes when the set breaks. Livelock is not detected.

### Tier C — Advisory (never fails a run — may be the AI's own fault)

| Detector | Signal |
|---|---|
| `conflict-alert` / `eram-conflict` | the active pairs in the tick context; one condition per conflict id for as long as the pair stays in the set, VFR-VFR pairs tagged |
| `runway-occupancy` | **Not built.** `RunwaySafetyAdvisor` command-time advisories (from collected warnings) + landing/takeoff roll over an occupied runway |
| `solo-evaluator` | **Not built.** Run `SoloTrainingEvaluator.Evaluate` per tick regardless of solo mode; map `SoloTrainingEvent` severity → Advisory findings — free 7110.65 grading of the AI's control |
| `warning-stream` | **Not built.** Drained free-text warnings pass through as telemetry; a configurable regex escalation list promotes known-bad patterns |

Attribution of Tier-C findings (AI misjudgment vs sim bug) is not automatable; mitigation is the
tiering itself plus the per-command **decision log** ([03](03-decision-framework.md)) the triage
flow correlates against.

## Findings report

Per run directory (`--out`, default `.tmp/soak/<runId>`):

```
<out>/
  run.json            run id, start/end, machine, sim and server versions, runner options, episodes
  summary.md          human roll-up: verdict, findings by tier and detector, findings table, suppressed counts, tick exception, recording and repro lines
  episodes/<ep>/
    findings.jsonl    one JSON object per finding
    report.json       episode summary (seed, sim-seconds, ×realtime, tierCounts hardFailure/progress/advisory, completion)
    recording.zip     v4 archive
  matrix.json         intent, not built: written by `report`, per (scenario × seed) grid with tier counts + repro lines
```

Finding schema (versioned, `"v": 1`):

```json
{
  "id": "ep03-000017", "detector": "stuck-aircraft", "tier": "Progress", "severity": "Warning",
  "scenario": "01H08FSWF5NCDXTQMQ3BWB0BND.json", "generatorSpec": null, "seed": 12345,
  "simTimeFirst": 4812.0, "simTimeLast": 5190.0, "durationSeconds": 378,
  "aircraft": ["N152SP"], "message": "No taxi progress for 378s in TaxiingPhase at node B4",
  "subject": "N152SP", "occurrences": [],
  "data": { "peak": null, "unit": null },
  "recording": { "path": "episodes/ep03/recording.zip", "snapshotAt": 4812 },
  "repro": "python tools/bug_bundle.py history episodes/ep03/recording.zip --callsign N152SP"
}
```

Every finding also becomes a **timeline bookmark** injected into its archive at finish
(`RecordingArchive.WriteBookmarks`), so opening the recording in the client shows jump-to ticks.

## Triage tooling

Still intent, not built (as is `verify` below): `tools/bug_bundle.py soak-triage <runDir>` (house rule: bundle tooling = bug_bundle subcommands) lists findings and per finding prints or executes the canned `info` / `history --callsign` / `snapshot --at` sequence, the same flow the bug-bundle skill uses.

`Yaat.SoakRunner verify --finding <id>` (H5): restore the nearest snapshot →
replay to the finding time with detectors attached in replay mode, comparing each recorded snapshot
on the way with `SnapshotTreeDiff` → assert the finding recurs with zero divergence. This is the determinism tripwire for the whole feature.

## False-positive management

The stuck-phase allowlist is the main source — learn from `TaxiBudgetEvaluator`'s "generous budgets, tighten don't hand-tune" doctrine. Thresholds are constants of each detector (`GridlockDetector`, `StuckAircraftDetector` with `StuckAircraftRule`, `PhysicsSanityDetector`) and of `FindingAggregator`; there is no shared config type and no per-scenario override (both are intent, not built).

H3 includes an explicit false-positive burn-down pass over real scenarios. The `simlog-error` detector is Error-and-above only, with no Warning allowlist (Warning-level is chatty at some call sites).

### Calibration baseline (Ground only)

**Scenario.** S1-OAK-2/3/4 (`docs/atctrainer-scenario-examples/01H08FSWF5NCDXTQMQ3BWB0BND.json`) with `aircraftGenerators` removed: parked departures only. Seeds 42, 43 and 44, 2 sim-hours each, `--positions GC --runway 30 --fail-on stuck`; the commands are in [07](07-soak-runner.md) "Calibration run".

**Classification.** Each surviving HardFailure or Progress finding is checked in its recording and classed as a sim or AI defect (true, with an issue booked) or a detector false positive (false, fixed and the run repeated). The **false-positive rate** is false findings divided by all HardFailure and Progress findings, per detector and per seed, reported with the raw count per 2 sim-hours. **The bar is zero unexplained findings.**

**Result**, the same for every seed:

| Detector | Findings per seed | True | False | False-positive rate |
|---|---|---|---|---|
| `completion-accounting`, `physics-sanity`, `simlog-error`, `tick-exception` | 0 | 0 | 0 | none (no findings) |
| `ai-rejection` | 2 | 2 | 0 | 0% |
| `gridlock`, `stuck-aircraft` | 0 | 0 | 0 | none (no findings) |

That is 2 findings per 2 sim-hours, none false and none unexplained (rate 0%), and no Advisory findings. Across the seeds: 6 findings, 6 true. The seeds differ only by a few seconds of jitter (parked spawns, no generators), so they are close to one sample of this load. Every run exits 2 on the two Progress findings.

**The two findings.** Both are `PushbackHeld` (SWA2436 and SWA969) and are true findings of an AI defect: AI Ground served pushback requests in no order in the calibrated build, so an early asker was starved (YAAT-4204). It now serves them from its request queue ([04](04-ground-brain.md)), where a held pushback reserves its ramp area and stand alley against other requests. `ai-rejection` keeps `PushbackHeld` as Progress.

The AI anomaly ledger also opened 29 `StuckAircraft` anomalies per seed for the departure queue that never drains with no Local staffed. `stuck-aircraft` raised no finding on them: the departure-queue exemption held on a 30-departure queue.

**Determinism.** Seed 42 run twice gave identical findings, compared on detector, subject, aircraft and `simTimeFirst`.

**Positive control.** Seed 42 with the generators left in raised 14 `stuck-aircraft` findings and no `gridlock` finding. Arrivals are trapped behind the departure queue on W, which never drains with no Local staffed: a chain, not a cycle, so `gridlock` correctly stays silent. The stalls are real, so they count as the positive control for `stuck-aircraft`. The head-on lock of opposing flows the control was meant to reproduce did not appear.

`gridlock` has no positive control on real KOAK data: it is proven by `GridlockDetectorTests` only. A two-aircraft KOAK head-on forms no standoff, because the right-of-way aircraft drives through the other (YAAT-4198).

**Pending:** recalibration with AI Local (CA2). This baseline covers Ground only.

## File map (yaat half)

```
src/Yaat.Sim/Soak/
  SoakTier.cs  SoakFinding.cs  SoakCondition.cs  ISoakDetector.cs
  SoakTickContext.cs  SoakSnapshot.cs  FindingAggregator.cs
  CapturedLogRecord.cs  CapturingSimLogProvider.cs
  Detectors/  (the built detectors)
tests/Yaat.Sim.Tests/Soak/   one test class per detector (TDD; real data via TestVnasData)
tools/bug_bundle.py          soak-triage subcommand (intent, not built)
```
