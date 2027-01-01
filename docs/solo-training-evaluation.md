# Solo Training Evaluation & Scoring

> Read this before touching `src/Yaat.Sim/Training/SoloTrainingEvaluator.cs`, `IfrSeparationMinima.cs`, `AircraftCompletion.cs`, `AircraftDebriefCoachingTemplates.cs`, the callers `SimulationEngine.TickSoloTrainingEvaluation` / `TrainingHub.GetSessionReport`, or anything that emits a scoring finding.
> This is the rule-to-code map for the solo-training scorer: it turns "7110.65 §X-Y-Z" or "the report shows a finding I don't recognize" into the exact helper that produced it.

Solo-training scoring grades a student controller's session against FAA separation, advisory, runway, wake, and approach rules. The subsystem is the Yaat.Sim class `SoloTrainingEvaluator`, with the IFR radar minima in `IfrSeparationMinima`, its data records in `AircraftCompletion.cs`, coaching-note templates in `AircraftDebriefCoachingTemplates.cs`, and `SessionGradability`.
This doc owns the evaluator's rule catalog, event lifecycle, scoring math, and the same-runway / wake tracker. For
the **upstream `ApproachScore`** that feeds the Approaches bucket, see
[approach-and-pattern-geometry.md](approach-and-pattern-geometry.md). For the **pilot TTS side** (pilot
transmissions, readbacks) — orthogonal to scoring — see [solo-training-pilot-speech.md](solo-training-pilot-speech.md).
For the aircraft fields the evaluator reads, see [aircraft-data-model.md](aircraft-data-model.md). For room/tick
plumbing on the server, see [server-rooms-and-hub.md](server-rooms-and-hub.md) and [tick-loop.md](tick-loop.md).

## The two entry points

`SoloTrainingEvaluator` is a per-room object held by the room's `ActiveSim`. It has two public surfaces plus the
state-mutators:

| Method | Caller | Cadence | What it does |
|---|---|---|---|
| `Evaluate(aircraft, elapsed, airspace, serviceContext)` | `SimulationEngine.TickSoloTrainingEvaluation` (spine step `StepId.SoloTrainingEvaluation`, `Spine/SpineOrder.cs`) | every sim-second, on every run kind | Samples every airborne pair + runway op, upserts findings, deactivates stale ones, returns newly-raised notices. |
| `BuildReport(soloMode, elapsed, approachReport, debriefContext)` | `TrainingHub.GetSessionReport` | on demand (poll) | Tallies the five score buckets, grades, builds coaching notes and per-aircraft debriefs. |
| `RecordControllerCommand(aircraft, command, elapsed, knownAircraft)` | `SimulationEngine.RecordStudentCommand` (after a successful dispatch) | per accepted command not judged someone else's than the student's | Captures **proofs** (RTIS / SAFAL / CWT / field-in-sight) that clear findings. |
| `RecordTakeoffClearanceBeforeCrossing(callsign, runways, elapsed)` | `SimulationEngine.JudgeTakeoffBeforeCrossing` (after a successful human dispatch in solo mode) | per takeoff clearance with a runway still to cross | Records the [finding](#runway--wake--takeoff-clearance-with-a-runway-still-to-cross). |
| `Reset()` | see [Reset semantics](#reset-semantics) | scenario load / rewind / restore | Clears the evaluator's state. |

### Per-tick `Evaluate`

For each sim-second the server passes the world snapshot, elapsed seconds, the airspace database, and a
`SoloTrainingServiceContext`. Every finding goes through `Record` / `RecordAll`, which upserts it and notes its Id as observed this tick; which findings are filtered to the student's traffic is in [Whose traffic is scored](#whose-traffic-is-scored).

1. Filter to `IsEligibleAirborneTarget`: not on ground, Mode-C transponder, not an unsupported track.
2. **Pairwise loop** over eligible aircraft. For each pair, skip if covered by an accepted visual follow
   (`IsCoveredByVisualFollow`), else:
   - `SamplePair` classifies a severity against the pair's requirement (`PairRequirements`); `EvaluatePair` records it only when either aircraft is the student's traffic. A center-worked pair is scored against 5 NM instead (`SampleCenterWorkedPair`).
   - `SampleAdvisoryPair` emits a traffic-advisory / safety-alert finding when no matching proof exists.
   - If the pair has no separation requirement, `SampleNoMinimaAdvisoryPair` still flags a missing
     traffic-advisory-service finding when the two are proximate (≤3 NM and ≤1000 ft).
3. **Visual-approach loop**: each aircraft on a `VIS*` approach without a field-in-sight proof gets a
   "Visual approach field proof missing" finding (`SampleVisualApproach`).
4. **Safety-alert overuse**: a SAFAL proof that never matched a real safety-severity pair becomes a
   "Safety alert overused" finding (`SampleSafetyAlertOveruse`).
5. **Rejected takeoffs and runway / wake**: `SampleRejectedTakeoffEvents`, then `_sameRunwayTracker.Evaluate`, which returns runway-separation and wake findings plus the
   live wake contexts. Both feed `Upsert`; rejected-takeoff and runway findings only when one of their callsigns is the student's traffic.
6. **Approach judging** (`JudgeApproaches`): each `AircraftState.ActiveApproachScore` not seen before is marked as the student's or not.
7. **Deactivation pass** (`DeactivateUnobserved`): any tracked event whose `Id` was *not* re-observed this tick is marked
   `IsActive = false`. This is the lifecycle linchpin — see [Footguns](#footguns--pitfalls).

`Evaluate` returns only the **newly-raised** notices (a finding seen for the first time, or one whose severity just
escalated). The host broadcasts each as a terminal entry (yaat-server `TickProcessor.BroadcastSoloTrainingEvents`, through `RoomHost.OnSoloTrainingEvents`). The full timeline is
reconstructed later by `BuildReport`.

### On-demand `BuildReport`

`TrainingHub.GetSessionReport` calls `ApproachEvaluator.BuildReport` first (to get the
`ApproachReportData`), assembles an `AircraftDebriefContext` from the live snapshot + completed-aircraft registry +
primary airport, then calls `SoloTrainingEvaluator.BuildReport`. That method:

- materializes the timeline (every `TrackedEvent.ToEvent()`), and the active subset sorted by severity then exposure;
- computes the five bucket losses (`ComputeEventLoss` / `ComputeApproachLoss` / `ComputeRecoveryLoss`);
- clamps `score = 100 − Σ bucketLost` to `[0, 100]` and grades it (`GradeFor`); a solo session that is [not graded](#not-graded) gets `NotGraded` and grade "N/A";
- builds the top-4 coaching notes (`BuildCoachingNotes`) and the per-aircraft debriefs.

### Not graded

`SessionGradability` latches whether the student had traffic and whether they issued an accepted pilot command (not say-again alone) or track action, in any mode. Traffic with no command is not graded. An action with no issuer verdict (CRC, ERAM) counts when it acts as the student's position.

### Whose traffic is scored

`SessionGradability.IsStudentTraffic`: the aircraft's track is owned by a position the student works, or it has made initial contact and is tuned to one (a null `TunedPosition` is the student's own frequency).

`IsWorkedByStudent`: the student's own position, or a position whose level is in the "Positions you work" range at its airport (`PilotContactRoster.StudentRange`, the airport read from the callsign prefix) and that no AI position staffs. With no range set, only the student's own.

- A pair's separation finding needs either aircraft to be the student's traffic; runway, runway-wake and rejected-takeoff findings need one of the sample's callsigns to be.
- A finding that stops meeting this is no longer observed, so it deactivates.
- Advisory, safety-alert, visual and wake-advisory findings are judged per recipient by `IsStudentServiceRecipient` instead.
- An approach is judged once, at the first evaluation that sees it established; only one judged the student's then costs Approaches points.

## Data flow & cross-repo wiring

```
SimulationEngine.RecordStudentCommand (accepted human command, solo mode, issuer verdict not false)
        └─ SoloTrainingEvaluator.RecordControllerCommand  → proofs

SimulationEngine.JudgeTakeoffBeforeCrossing (same dispatch, issuer verdict not false)
        └─ SoloTrainingEvaluator.RecordTakeoffClearanceBeforeCrossing  → finding

SimulationEngine.TickSoloTrainingEvaluation (spine step, every tick, solo mode)
        └─ SoloTrainingEvaluator.Evaluate(snapshot, elapsed, AirspaceDatabase.Default, ServiceContext)
                                                                     │ ApproachEvaluator (separate object)
TrainingHub.GetSessionReport (poll)                                  │   ← RecordEstablishment/RecordLanding
        ├─ ApproachEvaluator.BuildReport(elapsed) ──────────────────►│      from TickProcessor approach-score drain
        └─ SoloTrainingEvaluator.BuildReport(soloMode, elapsed, approachReport, debriefContext)
                                                          └─ World.GetSnapshot() + World.GetCompletedAircraft()
```

`AirspaceDatabase.Default` supplies the Class B/C volumes that gate the airspace-specific separation rules.

`SoloTrainingServiceContext`'s inputs include:

- `InitialContactEligibilityContext` — student TCP, position type, ARTCC, primary airport, and the initial-contact transfer catalog. A `CTR` position type selects the center minimum ([Separation](#separation-airborne-radar)). The context also drives `IsStudentServiceRecipient`:
  advisory/visual/wake findings only fire for aircraft that have made initial contact, are not tuned away from the student's position (`AircraftState.IsTunedAwayFrom` against `StudentPosition`), and are eligible to be the student's traffic.

  Track ownership and comms stay distinct when judging the student: who owns the track says whose traffic an aircraft is, `TunedPosition` says whose frequency it is on, and neither stands in for the other. An aircraft spawns tuned to its track owner when airborne and to the student's position on the ground, so a spawn the student owns starts on the student's frequency, and a handoff away from the student moves the owner without retuning the pilot until the frequency change is made. The student accepting a handoff from another position, the pilot's initial call to the student and any contact naming the student retune it to the student (CONTEXT.md "Tuned position").
- `PilotContacts` (required) — the room's `PilotContactRoster`, whose worked range and AI-staffed positions `IsWorkedByStudent` reads.
- `WakeDirectiveCatalog` (`Data/WakeDirectiveCatalog.cs`) — per-ARTCC overrides that can *require* or *suppress* a
  wake advisory / interval (`SampleWakeAdvisoryProofs`).

`AircraftDebriefContext` bundles the live `ActiveAircraft`, the `CompletedAircraft` registry, and the `PrimaryAirportId`.

The registry is `SimulationWorld.GetCompletedAircraft`, a FIFO list of `CompletedAircraftRecord` capped at `CompletedAircraftCapacity = 500`: when an aircraft is removed, its callsign, type, filed endpoints, spawn/completion times, and completion reason/detail are preserved so a landed/handed-off/dropped aircraft still appears on the debrief.

Only a stamped aircraft is recorded (`CompletionReason != Active`): landings stamp `Landed` (`LandingPhase`), `CT`/`FCA` stamp `HandedOff` (`ContactCommandHandler`), corridor exits stamp `Transited` (`TickAutoDelete`), a departure removed past the session's departure auto-delete distance stamps `Departed` (`TickAutoDelete`; debrief note "Departed the area.", status "Departed"), and `DEL` stamps `Dropped` through `SimulationEngine.DeleteAircraft`.

Scenario unload (`World.Clear()`) still records nothing.

## The event model

Three record/class types carry a finding through its lifecycle:

| Type | Where | Role |
|---|---|---|
| `TrainingEventSample` (private record) | produced by each `Sample*`/`Create*` helper | one tick's *observation* of a potential finding |
| `TrackedEvent` (private class) | stored in `_events`, keyed by stable `Id` | the *accumulated* finding (severity-monotonic, growing exposure) |
| `SoloTrainingEvent` (public record) | `TrackedEvent.ToEvent()` | the immutable DTO shipped in the report |

`_events` is `Dictionary<string, TrackedEvent>` keyed case-insensitively by a **stable Id**. Stable Ids are what let
the same physical situation upsert into one finding tick after tick instead of spawning a new one each second:

- `MakePairEventId(ruleName, a, b)` — orders the two callsigns so `A_B` and `B_A` collapse to one key.
- `MakeAdvisoryEventId` / `MakeSafetyAlertEventId` — directional (recipient → target).
- `MakeRunwayEventId(preceding, succeeding, rule, relation, elapsed)` (`SameRunwaySeparationTracker`) — keyed
  on relation kind, both runway keys, both callsigns, rule reference, and the operation's trigger time.

`Upsert` is the single write path:

- New Id → `TrackedEvent.FromSample` is added, and the new event is returned (it's a notice).
- Existing Id → `TrackedEvent.Update` raises (never lowers) severity, refreshes the title/description/measurements,
  bumps `LastObservedAtSeconds`, and re-activates it. A notice is returned **only if severity escalated**.

Severity is **monotonic** (`TrackedEvent.Update`): `Severity = max(old, new)`. `ExposureSeconds`
(`ToEvent`) is `LastObserved − Started`, which keeps growing for as long as the finding stays active. Because
the score is exposure-weighted, a situation that ever reached `Safety` keeps bleeding points until it deactivates.

The severity ladder is `Coach < Warning < Safety` (`SoloTrainingEventSeverity`).

## The scoring criteria catalog

Each check emits a finding tagged with a `SoloTrainingEventCategory` and a rule reference string. The
category decides which score bucket absorbs the loss. Every `RuleReference` below is a verbatim string literal in the
code.

### Separation (airborne radar)

`ResolveRequirement` picks the applicable rule from the two aircraft's flight rules and the airspace they're in (or project into over a 30 s / 60 s look-ahead). `SamplePair` then classifies severity: a current violation is `Safety`; a 30 s-projected violation or being within the warning margin is `Warning`; a 60 s-projected violation is `Coach`.
The margin (`PairRequirements.IsWithinWarningMargin`) is the `WarningMargin` (1.10×) on both minima, except for a [center-worked pair](#center-worked-pairs). `Violates` requires *both* horizontal **and** vertical to be under minima.

| Criterion (`SeparationRequirement.Name`) | Rule reference | When it applies | Minima |
|---|---|---|---|
| IFR radar separation | `7110.65 §5-5-4, §5-5-5, §4-5-1` | both aircraft IFR (VFR-on-top excluded — see below), pair not center-worked | 3.0 NM / 1000 ft |
| IFR radar separation, center-worked pair | `7110.65 §5-5-4, §5-5-5, §4-5-1` | see [Center-worked pairs](#center-worked-pairs) | 5.0 NM / 1000 ft |
| Class B target-resolution separation | `7110.65 §7-9-4` | pair in Class B, neither large/turbojet | 0.25 NM / 500 ft |
| Class B large/turbojet separation | `7110.65 §7-9-4` | pair in Class B, one is large (>19,000 lb) or turbojet | 1.5 NM / 500 ft |
| Class C (outer-area) IFR/VFR target-resolution | `7110.65 §7-8-2; 7110.65 §7-8-3; AIM §3-2-4` | Class C (or within 20 NM outer area) and one IFR + one VFR | 0.25 NM / 500 ft |

`IsLargeOrTurbojet` reads MTOW / engine class from `FaaAircraftDatabase`, falling back to
`AircraftCategorization`. The Class C outer-area test (`IsInClassCOuterArea`) treats any Class C airport
within 20 NM and below the volume ceiling as outer area.

#### Center-worked pairs

`IfrSeparationMinima.IsCenterWorked` selects the 5 NM minimum when the student's position type is `CTR`, both aircraft are IFR, and at least one is not owned by a STARS position (an ERAM owner, no owner, or any other owner type). Two STARS-owned aircraft keep 3 NM, and so does every pair for a student of another position type.
The 5 NM applies to the current sample and both projections. Nothing is raised at exactly 1,000 ft, and from 5.0 to 5.5 NM the current spacing is a `Warning` only while the pair closes (`IsClosing`). The 3 NM area up to FL230 near radar sites is not modelled.

**Handovers from approach control** (§5-5-4, 3 NM increasing to 5 NM or greater). A center-worked pair raises no separation finding while both aircraft are remembered as coming from an approach control, they are at least 3 NM apart, the distance is opening now and it will be at least 0.05 NM larger in 30 s (`IsSparedHandover`).
`ObserveOwners` remembers an aircraft that a STARS position owned before any ERAM position did. `ForgetCleared` keeps that memory while a STARS position still owns an aircraft no ERAM position has owned.
Otherwise it ends the memory once no other aircraft remembered as coming from an approach control is within 5 NM laterally, and no IFR aircraft it is center-worked with would raise a finding against it under 5 NM now or in 30 or 60 s (`RaisesUnderCenter`). `Reset` clears the memory, so after a restore it is rebuilt from the current and later track owners.

The advisory and safety-alert samples of a center-worked pair still judge proximity on the 3 NM / 1000 ft sample, and the broad-phase reject (`PairTooFarToInteract`) widens to 5 NM for it. `ConflictAlertDetector` and `EramConflictDetector` do not use these minima.

**VFR-on-top is the VFR party for separation.** `ResolveRequirement` takes `aVfrForSeparation` from `IfrSeparationMinima.IsSeparatedAsIfr`, which excludes `FlightPlan.Altitude.IsVfrOnTop` as well as `FlightPlan.IsVfr`. A VFR-on-top
aircraft is an *IFR* flight everywhere else in the sim (clearances, SIDs, phraseology — AIM §4-4-8), but it is
**never provided IFR separation** (7110.65 §7-3-1 NOTE 2), so for the minima above it is treated as the VFR side:
outside Class B/C an OTP + IFR pair gets no separation minimum (advisory only); in Class B it takes the reduced
Class B VFR standard (0.25/500 or 1.5/500), *not* 3/1000; in Class C an OTP + IFR pair gets target resolution
while OTP + OTP / OTP + VFR fall through to advisory-only (Class C doesn't separate VFR-from-VFR, unlike Class B).
The airborne CA / ERAM STCA detectors are deliberately *not* gated on this — safety alerts are a first-priority
duty to all aircraft (§2-1-6), including VFR-on-top.

Two invariants around that rule:

- **The Class B 1.5 NM floor keys on the aircraft the VFR is separated *from*** (§7-9-4.b/c), not on the VFR's own
  weight. The Class B branch computes `separatedFromHeavyOrTurbojet` as `IsLargeOrTurbojet(a) || IsLargeOrTurbojet(b)`
  only when *both* parties are VFR-for-separation (each is separated from the other); a mixed pair keys on the non-VFR
  party. A bare OR let a VFR/OTP turbojet against a light IFR draw 1.5 NM instead of 0.25 NM target resolution — a false
  Safety finding. The branch is reachable only with at least one VFR-for-separation party (both-IFR returns early), so
  the "exactly one VFR" arm cannot misfire.
- **`IfrSeparationMinima.IsSeparatedAsIfr` is the only `IsVfr` reader where OTP ≠ IFR.** Do not relax the other `IsVfr` readers to match,
  and keep `ConflictAlertDetector` / `EramConflictDetector` rules-agnostic. Pinned by
  `SoloTrainingEvaluatorTests.ResolveRequirement_Otp*`.

### Advisory / Visual

These are **proof-based**: the finding fires when the geometry warrants the service and clears when the controller
issued the matching command. The constructors set the category to `AdvisoryVisual`. The separation pair in the table below is the 3 NM / 1000 ft sample for two IFR aircraft, center-worked or not.

| Criterion | Rule reference | Trigger | Clearing proof |
|---|---|---|---|
| Traffic advisory needed/missing (`CreateAdvisorySample`) | `7110.65 §2-1-21` (Class B → `§7-9-5, §2-1-21`; Class C → `§7-8-2, §2-1-21`, via `AdvisoryRuleReference`) | a separation pair below `Safety` severity, recipient is a student-service aircraft | accepted RTIS (`_advisoryProofs`) for that recipient→target |
| Safety alert missing (`CreateSafetyAlertSample`) | `7110.65 §2-1-6` | separation pair at `Safety` severity | accepted SAFAL (`_safetyAlertProofs`) for that recipient→target |
| Traffic advisory service needed (`SampleNoMinimaAdvisoryPair`) | `7110.65 §2-1-21` (Class C → `7110.65 §7-8-2, §2-1-21`) | proximate (≤3 NM and ≤1000 ft) but no separation *minimum* applies | accepted RTIS |
| Visual approach field proof missing (`SampleVisualApproach`) | `7110.65 §7-4-3; AIM §5-4-23` | aircraft on a `VIS*` approach with no following traffic and no field-in-sight | RFIS / pilot field-in-sight (`_fieldAdvisoryProofs`, `HasReportedFieldInSight`) |
| Wake turbulence advisory missing (`CreateWakeAdvisorySample`) | `7110.65 §2-1-20; {source rule}` | a runway op generates a CWT wake context for a student-service recipient | accepted CWT — caution-wake on CTO/CLAND or a `WakeAdvisoryCommand` (`_wakeAdvisoryProofs`) |
| Safety alert overused (`SampleSafetyAlertOveruse`) | `7110.65 §2-1-6` | a SAFAL proof never matched a live safety-severity pair | n/a (it *is* the misuse finding) |
| Traffic advisory imprecise (`SampleImpreciseAdvisories`) | `7110.65 §2-1-21` | an accepted structured RTIS resolved its target but graded `Imprecise` (within tolerance, beyond the "spot-on" bands) | n/a — `Coach` severity, it *is* the accuracy note (the recipient→target advisory itself is still proven) |

`RecordControllerCommand` is the proof capture, and only the student's commands reach it. The host decides the issuer once, when the command is issued (`ActionInput.IssuedByStudent`, recorded on `RecordedCommand.IssuedByStudent` so a replay reads it back): false is left out; true, and null (the room cannot tell, a CRC wire command, the standalone engine, an older recording), count.

It walks the immediately-applied commands of an accepted
compound and:

- `ContactCommand` / `MonitorCommand` / `FrequencyChangeApprovedCommand` → no proof: `ContactCommandHandler` tunes the pilot (`AircraftState.TunedPosition`), which stops the aircraft being a student-service recipient.
- `ReportFieldAdvisoryCommand` → adds to `_fieldAdvisoryProofs`.
- The advisory commands resolve through the public `TrafficAdvisoryMatcher`, which reads `TrafficAdvisoryCandidate` records, not `AircraftState`: the recipient is `TrafficAdvisoryCandidate.From(aircraft)` and the candidates are built once, lazily, from `knownAircraft`. A match's `Target` is a candidate.

  The record carries the callsign, position, heading, track, altitude, type, `IsManeuvering`, `AssignedRunwayId` and the `PatternPosition` triple (leg, side, distance); the training-hub DTO carries the same inputs ([training-hub-contract.md](training-hub-contract.md)).
- `ReportTrafficAdvisoryCommand` → resolves the structured target via `TrafficAdvisoryMatcher` (best-candidate
  within tolerance, not exact match) and adds a recipient→target key to `_advisoryProofs`. If the match graded
  `Imprecise`, also appends an `ImpreciseAdvisoryProof` that `SampleImpreciseAdvisories` turns into a one-shot
  `Coach` "Traffic advisory imprecise" note. The matching tolerances live in `TrafficAdvisoryMatcher` (clock
  ±2 sectors / ±4 when the recipient is maneuvering, distance ±2 NM, direction ±1 octant, altitude ±500 ft;
  altitude optional). See FAA 7110.65 §2-1-21 and AIM §4-1-15 / FIG 4-1-2 for why an exact clock is wrong.
- `ReportTrafficRelativeCommand` / `ReportTrafficPatternCommand` / `ReportTrafficLandmarkCommand` (the VFR-style
  descriptive forms) → resolve through the corresponding `TrafficAdvisoryMatcher.Resolve{Relative,Pattern,Landmark}TrafficTarget`
  resolvers and feed the **same** `RecordResolvedAdvisory` path as the clock form — recipient→target proof plus the
  graded `Imprecise` Coach note. Relative position uses an octant gate (±1 octant / ±45°, ±2 NM); pattern matches the
  candidate's classified leg/side/distance (±2 NM); landmark uses 2 NM proximity to the resolved fix. The relative-octant
  form is an intentional informal VFR-tower convention (not codified in 7110.65, which defines only clock and cardinal
  azimuth — AIM §4-1-15) and must not be "corrected" to clock-only; the pattern (§3-10-4) and landmark (§2-1-21.b.1)
  forms are grounded in published phraseology.
  The refusal text a student reads when nothing matches is spoken, not tokenised: direction and relative position go through `CommandDescriber.DirectionWord` / `RelativePositionWord` ("westbound", "off your nose and to the right"), and the pattern leg reads "on final" or "the base leg", never "the Final leg".
- `SafetyAlertCommand` → appends a `SafetyAlertProof` (tracked for overuse).
- `WakeAdvisoryCommand` / `ClearedForTakeoffCommand{CautionWakeTurbulence}` / `ClearedToLandCommand{CautionWakeTurbulence}`
  → appends a `WakeAdvisoryProof`.

### Runway / Wake — same-runway separation tracker

`SameRunwaySeparationTracker` (private nested class) is the densest piece. It is a stateful per-tick machine
holding `_previousStates`, `_lastOperationByRunway`, `_recentOperations`, `_activeViolations` (the pair rules) and `_activeRunwayUsers` (the runway-user rule, below). Its `Evaluate` takes the unfiltered aircraft list, ground aircraft included, unlike the airborne pairwise loop.

**Operation detection** (`DetectOperation`). Per aircraft it builds an `AircraftRunwayState` from
the assigned runway and current phase, computing `AlongThresholdFt` (signed distance along the runway centerline). A
**Departure** op is detected when an aircraft starts its takeoff roll (`IsTakeoffRoll` = on the ground and
`RunwayOccupancy.ClassifyByPhase` says `Departing`, i.e. `TakeoffPhase`) on a runway; a **Landing** op when an arrival on
`FinalApproachPhase`/`LandingPhase` crosses the **pavement** threshold (`DetectOperation` compares `AlongThresholdFt`
across ticks; only the first-observation seed, `IsLandingAfterThreshold`, uses `AlongLandingThresholdFt`). A touch-and-go, stop-and-go, option or low approach (`TouchAndGoPhase`, `StopAndGoPhase`, `LowApproachPhase`) replaces the landing phase, and its threshold crossing is a Landing op too (`AircraftRunwayState.IsLandingOption`, folded into `IsArrivalApproach` / `IsArrivalOrLanding`), so the same-runway pair and approach-wake rules judge it as they do a full-stop landing.
(For a live-traffic shadow — no phases, no assigned runway — the runway is the one it geometrically uses at its
destination/departure airport and the geometry `RunwayUseKind` stands in for the phase in every predicate; see
[live-traffic.md](live-traffic.md).)
First observation seeds an op from the current phase (`TrySeedOperation`).

**Two datums, and picking the wrong one is a scoring bug.** `AlongThresholdFt` is measured from the **pavement**
threshold; `AlongLandingThresholdFt` subtracts the airport map's displacement for that end. Departure-side rules stay
on the pavement — §3-9-6 spacing, `HasPassedIntersection` (`PrecedingIntersectionFt` is itself pavement-referenced),
and `HasCrossedRunwayEnd`, which compares against `RunwayInfo.PavementLengthFt` — the physical
threshold-to-threshold length, derived from the two ends' coordinates, which on a displaced runway is
longer than either end's declared landing distance.
Arrival-side rules use the landing datum: `IsLandingAfterThreshold` and `ArrivalBehindLandingSatisfied`, because
§3-10-3's "(n) feet down the runway" counts from where the arrival was allowed to touch down. At KSJC 30L that is
2,537 ft of difference — enough to clear a succeeding arrival across the threshold early if the datums are crossed.
Full table: [`landing-and-runway-exit.md`](landing-and-runway-exit.md#displaced-thresholds-which-datum).

Note the **two `OperationKind` enums** — the tracker's private `OperationKind { Departure, Landing }` is the
runway state-machine kind and is unrelated to the public `Training.OperationKind { Unknown, Departure, Arrival,
Transit }` used for the debrief UX label.

**Runway relation** (`TryResolveRunwayRelation`) classifies a pair of runways into `RunwayRelationKind`:

| Relation | Detected by | Example |
|---|---|---|
| `SameActive` | identical runway key | both on 28R |
| `OppositeDirectionSamePavement` | same physical pavement (`Id.Overlaps`) | 28L vs 10R |
| `Intersecting` | `RunwayIntersectionCalculator.FindIntersection` | crossing runways |
| `ProjectedConverging` | `FindProjectedFlightPathIntersection` within `ProjectedConvergingRunwayLimitNm = 1.0` | converging departure paths |

**The 4×4 op-pair matrix.** For each new op, `CreateRunwaySeparationViolations` checks the preceding op on
the same runway plus the recent ops on related runways, and `TryCreateViolation` dispatches on
`(succeeding.Kind, preceding.Kind)` and the relation. Each cell carries its own 7110.65 reference:

| | Preceding Departure | Preceding Landing |
|---|---|---|
| **Succeeding Departure** (same runway) | Dep behind dep — `§3-9-6(a)`, spacing `RequiredDepartureBehindDepartureFt` | Dep behind landing — `§3-9-6(b)`, preceding clear of runway |
| **Succeeding Landing** (same runway) | Arr behind dep — `§3-10-3(a)(2)`, `RequiredArrivalBehindDepartureFt` | Arr behind landing — `§3-10-3(a)(1)`, `RequiredLandingBehindLandingExceptionFt` |

The same four cells are repeated for `OppositeDirectionSamePavement` (`§3-9-6` / `§3-10-3`, `TryCreateOppositeDirectionViolation`), `Intersecting` (`§3-9-8` / `§3-10-4`, `TryCreateIntersectingRunwayViolation`), and
`ProjectedConverging` (`§3-9-9` / `§3-10-4`, `TryCreateConvergingRunwayViolation`). Intersecting/converging
cases clear when the preceding aircraft passed the computed intersection (`HasPassedIntersection`).

**SRS required-spacing tables** (Single Runway Separation, distance-based, `SrsCategory I/II/III`):

| Rule | I behind I | any II involved | any III involved |
|---|---|---|---|
| `RequiredDepartureBehindDepartureFt` | 3000 ft | 4500 ft (succeeding II; a I behind a II stays 3000, §3-9-6.a.2) | 6000 ft |
| `RequiredArrivalBehindDepartureFt` | 3000 ft | 4500 ft (succeeding II) | 6000 ft |
| `RequiredLandingBehindLandingExceptionFt` | 3000 ft | 4500 ft (succeeding II) | `null` (no exception — must be clear) |

`ResolveSrsCategory` reads the FAA `Srs` field, else derives I/II from MTOW ≤ 12,500 lb + prop + engine
count (helicopters → I), defaulting to III.

**Wake violations** are time-or-distance based and use CWT categories `A`–`I` (`CwtCategory`, ordinal
`A=1…I=9`):

- Departure wake interval (`TryResolveDepartureWakeRequirement`) — `§3-9-6(f)/(g)` same/parallel, `§3-9-7(a)`
  intersection-departure, in seconds (120/180/240). Satisfied by elapsed time **or** the directly-behind CWT distance
  (`RequiredDirectlyBehindWakeNm`).
- Approach wake spacing (`CreateApproachWakeViolations`) — `§5-5-4(i)`, distance in NM from
  `RequiredApproachWakeNm`, for same-runway or close-parallel (<2,500 ft) arrivals.
- Projected-flight-path wake (`TryResolveProjectedFlightPathWakeRequirement`) — `§3-9-8(a)(4)` /
  `§3-9-9(a)(3)` / `§3-10-4(a)(3)`, seconds from `RunwayDepartureSeparation.DepartureWakeIntervalFor`, whose table is the controller core's (`WakeIntervals.BehindDeparture`).

`ResolveCwtCategory` reads `WakeTurbulenceData.GetCwt` then `FaaAircraftDatabase`'s `Cwt`, falling back to a
category from `AircraftCategorization`.

Per-ARTCC `WakeDirectiveCatalog` rules can `SuppressWakeAdvisory`, `RequireWakeAdvisory`, or `SuppressWakeInterval`
(`SampleWakeAdvisoryProofs`, `IsWakeIntervalSuppressed`). The wake-advisory finding is also overuse-
aware: when a recipient has exactly one candidate context and a matching CWT proof, the finding is suppressed.

**Runway users at the trigger** (`CreateRunwayUserViolations`). Besides the pair matrix, each operation scores every *other* aircraft using the operation's runway at the operation's trigger second (a departure's roll start, a landing's threshold crossing): a Safety finding titled "Runway not clear for takeoff" / "Runway not clear for landing" in the Runway / Wake bucket, naming the user and the operation aircraft.

The required text is "Runway clear of other aircraft." The rule reference is per kind: a takeoff cites `7110.65 3-9-5 / 3-9-6.a / 3-7-2.g.1; AIM 2-3-5.a.1` (`TakeoffRunwayUserRuleReference`), a landing `7110.65 3-10-3.a / 3-7-2.g.2(a) / 3-9-4.c.1(a); AIM 2-3-5.a.1` (`LandingRunwayUserRuleReference`).

- **Who scores** (`ScoredRunwayUse`): `RunwayOccupancy.Classify` against the operation aircraft's ground layout returns `OnSurface`, `Crossing` (a LAHSO hold on the pavement is one) or `Fouling` (past the hold line, see [conflict-and-visual-detection.md](conflict-and-visual-detection.md#occupying-vs-fouling-a-runway--runwayoccupancy)). Departing and Landing users are left to the pair rules.

  A line-up (`LineUpPhase`) counts as on the pavement only once its main gear is over the strict pavement; before that it scores as a fouler once any part of it is past the marking, moving or stopped (`RunwayOccupancy.AnyPartPastTheHoldLine`, 3-9-4.c.1(a)).
- **Ahead of the operation** (`IsAheadOfOperation`): past a departure's own along-track position, or at or past a landing's landing threshold (the displaced-threshold datum, `LandingThreshold.DisplacementFt`). A user behind a landing's threshold is not in its way, except at an airport without full safety logic live (`AsdexSafetyLogicSeed.OccupiedRunwayAlertingIsLive` over `SoloTrainingServiceContext.AsdexSafetyLogicConfigs`; no ARTCC config counts as none, and so does a facility on LIMITED or with no live entry): there a line-up in progress, or an aircraft lined up and waiting or holding in position on the runway, scores wherever it is (3-9-4.c.1(a) forbids the landing clearance with it anywhere on the runway). OAK and SJC score; SFO does not while it runs a named runway configuration.
- **Left out** (`IsJudgedByThePairRules`): the operation aircraft itself, and an aircraft whose latest recorded operation on this runway or a related one is still under way for the pair rules (`IsUnderWayForThePairRules`: a departure still on the ground, a rejected takeoff included, or a landing still in the landing family, a live-traffic lander turning off at an exit included), so the preceding operation is scored once. A departure behind a departure that rejected and stopped on the runway therefore gets only the departure-behind-departure pair finding. The same-runway pair also skips the same callsign's last operation, so a stop-and-go's second roll is never paired with its own landing.
- **Exempt**: a crosser the departure's roll will find clear (`IsCrossingClearBeforeTheRoll`: `OccupiedRunwayGoAround.SecondsToCrossingClear` against the roll's time to reach the crosser, `SecondsForRollToReach`, from `GroundRollProfile`).
- **LAHSO** (`IsBeyondLahsoHoldShort`, 3-7-2.g.3): behind an arrival cleared to land and hold short (`PhaseList.LahsoHoldShort`, measured from the landing threshold), a crossing or a fouler held past a bar beyond that point does not score. Every other on-surface user beyond it does, an earlier LAHSO arrival holding short included (`RunwayHoldingPhase`; it is a landed aircraft, 3-10-3.a.1, and the finding reads "holding short on the runway").
- **Restricted low approach** (`IsRestrictedLowApproach`: a `LowApproachPhase` aircraft at or above `RestrictedLowApproachFloorAglFt`, 500 ft AGL; 3-10-10): the pair rule behind a preceding landing on the same runway is skipped (`TryCreateViolation`; a departing predecessor, an option counted as departing (below) and intersecting runways still apply).

  In the runway-user rule only the aircraft 3-10-10 withholds the low approach from score (`ScoresUnderRestrictedLowApproach`): lined up and waiting, holding in position, rejecting a takeoff, and a line-up only without full safety logic. Landed and taxiing aircraft are exempt.
- **An option counted as departing** (`SameRunwaySeparation.IsOptionCountedAsDeparting`, 7110.65 3-8-2): a touch-and-go, or a stop-and-go from its complete stop (`StopAndGoPhase.HasStopped`), is a departing aircraft on the ground and after liftoff alike, until its phase hands off at 400 ft AGL.

  An arrival behind it falls to the arrival-behind-departure rule (3-10-3.a.2 distances) with no a.1 landed credit and no airborne free pass, and a restricted low approach over it is scored ("Arrival behind departure same-runway separation").

  A stop-and-go still braking toward its stop stays a landed aircraft: the landing rule and the 3-10-10 exemption apply. A touch-and-go or low approach records only its threshold crossing as an operation, never a departure, when a snapshot seeds it.
- **Judged once.** Never on an operation's first observation (a seed, not a trigger). The rule runway is the departure's `DepartureRunway`, else its `AssignedRunway`; a stop-and-go's, cross-runway closed traffic included, is its pattern runway, and a snapshot restored mid second roll seeds it as a departure; the landing's is the operation's. The finding id is `RWYUSER_<runway>_<user>_<operation aircraft>_<second>`, held in `_activeRunwayUsers`.
- **Lifecycle** (`TrySampleRunwayUser`): the finding stays active, and its exposure grows, while the operation is under way (`IsOperationUnderWay`: a departure until airborne, a landing until it has exited, slowed below taxi speed or passed the runway end) and the user still uses the runway; either ending deactivates it. A hold-line overrun with no operation is not scored.

Tests: `tests/Yaat.Sim.Tests/Training/SoloRunwayUserScoringTests.cs` (the runway-user rule on real KOAK and KSFO layouts) and `tests/Yaat.Sim.Tests/SoloTrainingEvaluatorTests.cs`.

### Runway / Wake — takeoff clearance with a runway still to cross

Judged once, as the clearance is given, not by `Evaluate`: `SimulationEngine.JudgeTakeoffBeforeCrossing` reads the route as the dispatch left it through `SituationFlagCalculator.RunwaysStillToCross` (7110.65 3-9-10.d). A runway being crossed, or whose crossing is cleared but not flown, still counts.

The finding is a Warning titled "Takeoff clearance with a runway still to cross", with the id `CTO_BEFORE_CROSSING_<callsign>_<first runway>`, so repeating the clearance adds nothing. The next tick deactivates it, so it has no exposure add-on. In an RPO room the same judgement adds an amber `PendingWarnings` line and no finding.

Not judged: a conditional takeoff clearance, `LUAW`, a runway a `CROSS` in the same transmission names (a bare one takes the first), a hold short of the departure runway (an intersection departure), and an aircraft lining up, lined up or taking off. AI controller and preset clearances do not reach it, and neither does an instructor's in a solo room.

Tests: `tests/Yaat.Sim.Tests/Simulation/OakCtoBeforeCrossingTests.cs`.

### Approaches — the `ApproachEvaluator` boundary

The Approaches bucket is the **only** bucket whose data is sourced outside `SoloTrainingEvaluator`.
`ApproachEvaluator` (`src/Yaat.Sim/Phases/ApproachEvaluator.cs`) is a separate per-room object. The server drains
`ApproachScore` objects (intercept angle legality, judged by the pilot's capture rule rather than the course angle alone; the minimum-distance legality of a vectored intercept; neither for a JFAC/JLOC join captured with no approach clearance in force; glide-slope deviation at the final approach fix, the intercept's altitude against the glideslope and the chart's minimum glideslope intercept altitude on a vectored ILS or GLS, forced flag) from the world's
per-tick outbox (`DrainAllApproachScores` in `ProcessApproachScores`) and calls `RecordLanding`
or `RecordEstablishment`. It grades each approach A–F by demerits (`ComputeGrade`)
and produces an `ApproachReportData`.

`SoloTrainingEvaluator.BuildReport` takes that `ApproachReportData` as a parameter and turns per-approach grades into a
loss via `ComputeApproachLoss`, for the approaches `JudgeApproaches` marked as the student's: `F → 8`, `D → 5`, `C → 2`, else `0` (an approach that never reached the final approach fix is graded "n/a" and costs nothing, unless its intercept was above the glideslope or below the minimum, which grades it D). The evaluator never grades approaches
itself. The report's approach outcomes and the weak-approach coaching note (`BuildCoachingNotes`) still read every approach. Where `ApproachScore` originates (intercept geometry, glide-slope) is owned by
[approach-and-pattern-geometry.md](approach-and-pattern-geometry.md).

## Scoring & grading — the five buckets

`BuildReport` sums losses into five buckets, each clamped at its cap:

| Bucket | Cap | Loss source |
|---|---|---|
| Separation | 45 | `ComputeEventLoss(Separation)` |
| Runway / Wake | 30 | `ComputeEventLoss(RunwayWake)` |
| Advisory / Visual | 15 | `ComputeEventLoss(AdvisoryVisual)` |
| Approaches | 10 | `ComputeApproachLoss(approachReport)` |
| Recovery | 10 | `ComputeRecoveryLoss(timeline)` |

`ComputeEventLoss` is a base + exposure formula per finding in the category:

| Severity | Base | Exposure add-on |
|---|---|---|
| Safety | 12 | `min(10, ⌊exposure / 5⌋)` |
| Warning | 6 | `min(5, ⌊exposure / 10⌋)` |
| Coach | 2 | 0 |

`ComputeRecoveryLoss` is `2 × (count of still-active Safety findings)`. `score = clamp(100 − Σ lost, 0, 100)`,
graded by `GradeFor`: `≥90 A`, `≥80 B`, `≥70 C`, `≥60 D`, else `F`.

## Per-aircraft debrief & the FNV cache

`BuildAircraftDebriefs` produces one `AircraftDebriefData` row per active and
completed aircraft. Findings are grouped by participating callsign from `SoloTrainingEvent.Callsigns`, so a shared
separation finding shows in **both** aircraft's debrief blocks (shared blame). Each row tallies findings by category
and severity, picks the top finding (highest severity, then longest exposure — `CompareForTop`), and renders a
one-line coaching note via `AircraftDebriefCoachingTemplates.Build`.

Completed-aircraft handling: a callsign that is also live is skipped (the live entry wins); within the
completed list, only the latest `CompletedAtSeconds` record per callsign is kept (handles delete-then-respawn).

`ClassifyOperation` maps filed departure/destination against the primary airport into the public
`OperationKind` (`Departure` if dep matches, `Arrival` if dest matches, `Transit`/`Unknown` otherwise), tolerating the
optional `K`/`P` ICAO prefix (`AirportIdMatches`).

**The FNV debrief cache.** `BuildReport` runs on a server poll cadence (≈2–5 s) while the inputs usually haven't
changed, so the debrief result is memoized behind a 64-bit FNV-1a structural hash. `ComputeDebriefInputsHash`
folds in, for every active aircraft, its callsign / cid / `AircraftType` / `FlightPlan.Departure` /
`FlightPlan.Destination` / `CompletionReason` / `CompletionDetail` / spawn & completion times; for every completed
record its callsign / completion time / reason; the primary airport; and for every timeline event its `Id` /
`Severity` / `IsActive`, and for every callsign the `Id` of its winning top finding (`TopFinding`, shared with
`BuildDebriefRow`; its tie-break reads `ExposureSeconds`, which is not hashed because it grows every tick). If the hash matches the previous call, `_lastDebriefs` is returned unchanged. The invariant:
**every field `BuildDebriefRow` reads must be in the hash**, or a changed-but-unhashed field returns a stale cached
debrief.

## Reset semantics

`Reset()` clears `_events`, the proof collections, the same-runway tracker (`Reset`), the handed-over memory (`IfrSeparationMinima.Reset`), the judged and student approaches, and the debrief cache.
It runs on scenario load, rewind, and snapshot restore: from `SimulationEngine.LoadScenario` and `RestoreFromSnapshot` in Yaat.Sim, and from `RecordingManager` and `ScenarioLifecycleService` in yaat-server. The tracker carries the most per-tick state, so any new tracker field that isn't cleared in `SameRunwaySeparationTracker.Reset` leaks across scenarios.

## Adding a new scoring criterion

1. Pick a `SoloTrainingEventCategory` (decides the bucket) and decide the severity logic.
2. Emit a `TrainingEventSample` from a new `Sample*` helper with a **stable `Id`** (reuse a `Make*EventId` builder so
   the same situation collapses to one finding).
3. Pass the sample to `Record` / `RecordAll` every tick the finding is valid, filtered to the student's traffic, or the end-of-`Evaluate`
   deactivation pass will flicker it active→inactive.
4. If the finding clears on a controller action rather than on geometry, add the proof side to
   `RecordControllerCommand` and a `Has*Proof` check.
5. Add the `RuleReference` string and confirm the bucket math (`ComputeEventLoss` already handles any category).
6. Add a TDD test in `tests/Yaat.Sim.Tests/SoloTrainingEvaluatorTests.cs`, and get `aviation-sim-expert` sign-off —
   every rule here is aviation-review-sensitive.

## Footguns & pitfalls

- **Departure wake intervals are measured to the start of the takeoff roll** (7110.65 §3-9-7.a, AIM §4-3-10.f/h; `SoloTrainingEvaluator` models it that way). A scenario tuned against a slower CTO-to-roll timing (the cleared departure reaching the runway about 25 s later) can fail the wake check. That is the trainer working as intended (§3-9-5 makes the interval a live controller judgement) — check the timing change before triaging such a report as a defect.

- **Findings clear on proof, not on geometry.** Separation/advisory/wake findings do not clear because spacing
  recovered — they clear because the controller issued the matching command (RTIS / SAFAL / CWT / field-in-sight),
  captured by `RecordControllerCommand` into `_advisoryProofs` / `_safetyAlertProofs` / `_wakeAdvisoryProofs` /
  `_fieldAdvisoryProofs`. Edit one side without the other and a finding either never fires or never clears.
- **Stable-Id + `observedThisTick` lifecycle.** An event must be re-sampled and recorded (`Record` adds its Id to the observed set)
  every tick it remains valid. A new criterion that skips this flickers active→inactive every tick.
- **`Upsert` is severity-monotonic.** `TrackedEvent.Update` only raises severity, and `ExposureSeconds` keeps growing
  while the finding is active. Because the loss is exposure-weighted, a once-`Safety` finding keeps bleeding points
  until it deactivates.
- **The FNV debrief cache trap.** `ComputeDebriefInputsHash` must hash *every* field `BuildDebriefRow` reads (type,
  filed endpoints, completion reason/detail, plus each timeline event's Id/severity/active flag and each callsign's top finding). Add a field to the
  debrief row without adding it to the hash and `BuildReport` returns a stale cached list.
- **Two `OperationKind` enums.** The public `Training.OperationKind` (`Unknown/Departure/Arrival/Transit`, a UX label
  from the filed plan) is unrelated to the tracker's private `OperationKind` (`Departure/Landing`, the runway state
  machine) despite the shared name.
- **`Reset()` must clear new tracker state.** `SameRunwaySeparationTracker` is a stateful per-tick machine; a new
  field not cleared in its `Reset` leaks across scenario loads / restores.
- **SRS/CWT category resolution falls through three sources** (`FaaAircraftDatabase` → `WakeTurbulenceData` →
  `AircraftCategorization`). The static-singleton race in CLAUDE.md applies: a category test that reads these before
  `TestVnasData.EnsureInitialized()` can get the default-fallback category. Pin the singleton in the test class
  constructor.
- **`BuildReport`'s caller lives in yaat-server.** `Evaluate` is called from `SimulationEngine.TickSoloTrainingEvaluation` (Yaat.Sim, the spine step) and
  `BuildReport` from `TrainingHub.GetSessionReport` (yaat-server). A signature change to either breaks the sibling repo and is only
  caught by `tools/test-all.ps1`, not bare `dotnet test` from yaat.
- **Same-pavement opposite-direction ≠ intersecting.** "28L vs 10R" is `OppositeDirectionSamePavement` (resolved via
  `Id.Overlaps`), a distinct relation kind from `Intersecting`/`ProjectedConverging` (resolved via
  `RunwayIntersectionCalculator`). Easy to conflate.
- **The Recovery bucket double-counts by design.** A still-active `Safety` finding already lost points in its own
  category *and* adds 2 to Recovery (`ComputeRecoveryLoss`). This is intentional emphasis on unresolved safety
  situations, not a bug to "fix."
