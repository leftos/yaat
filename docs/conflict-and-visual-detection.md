# Conflict, Alert & Visual-Acquisition Detection

> Read this before touching `ConflictAlertDetector`, `GroundConflictDetector`, `AtpaProcessor`/`AtpaVolumeGeometry`,
> `VisualDetection`/`VisualAcquisition`, `WakeTurbulenceData`, or their server consumers in `TickProcessor` and
> `CrcBroadcastService`. **These are four unrelated mechanisms that only share a theme — threshold geometry.** They
> share no code, run at different points in the tick, and a change to one does not apply to another. This doc is the
> consolidated tuning-constant reference and the run-location / suppression-rule map.

## Scope — four detectors, one theme

| Detector | File | Answers | Output | Behavior change? |
|---|---|---|---|---|
| Airborne Conflict Alert (CA) | `ConflictAlertDetector.cs` | "Are two associated tracks losing separation?" | STARS `ActiveConflict` set, broadcast to CRC | No — display alert only |
| Ground conflict / proximity | `GroundConflictDetector.cs` | "Will two ground movers collide?" | `Ground.SpeedLimit` cap | **Yes** — slows/stops taxiing aircraft |
| ATPA in-trail sequencing | `Data/Vnas/AtpaProcessor.cs` | "Is this arrival too close behind its leader?" | STARS ATPA cone advisory in CRC broadcast | No — advisory display |
| Visual acquisition | `VisualDetection.cs` / `VisualAcquisition.cs` | "Can the pilot see the field / traffic?" | Drives pilot "in sight" reports (RTIS/RFIS, FOLLOW) | Pilot reports / approach state |

They are easy to conflate because all four read "two things near each other" and all four live in `Yaat.Sim`. They
do not. Ground conflict is the only one that alters aircraft motion; CA and ATPA are pure CRC display; visual
acquisition drives pilot speech and `Approach.HasReported*InSight` flags.

## Where each runs in the tick

See [tick-loop.md](tick-loop.md) for the full PrePhysics → Physics×4 → PostPhysics structure and the broadcast cadence.
These four hook in at four different points:

- **Ground conflict** — inside the **physics sub-tick, before `FlightPhysics.Update`**:
  `GroundConflictDetector.ApplySpeedLimits(_aircraft, GroundLayout, deltaSeconds)` from `SimulationWorld.Tick`. It runs
  4× per sim-second (once per 0.25 s sub-tick) so the freshly-written `Ground.SpeedLimit` is consumed by physics in the
  same sub-tick. This is the only detector that runs more than once per sim-second.
- **Airborne CA** — **PostPhysics**, server-side. Two sibling passes registered in the PostPhysics fan-out:
  `Run("Post.ConflictAlerts", ProcessConflictAlerts)` (terminal STARS) and
  `Run("Post.EramConflictAlerts", ProcessEramConflictAlerts)` (en-route ERAM STCA). Each runs once per
  sim-second after all physics has integrated and maintains its own conflict set
  (`SimulationEngine.ConflictAlerts` vs `EramConflicts`).
- **Visual acquisition (field & FOLLOW traffic)** — **PostPhysics**, server-side: the field-acquisition block in
  `TickProcessor` (`~:1232–1360`). Plus a per-aircraft re-check inside the physics step via
  `PilotObservationUpdater.Update` (the last step of `FlightPhysics.Update`, runs after `UpdateCommandQueue`) for pending
  `TrafficAcquisitionObservation` / `FieldAcquisitionObservation` queued by RTIS/RFIS. A traffic lookout ends unsighted
  after 2 minutes of sim time (`TrafficLookoutLifetimeSeconds`), or at touchdown when it was armed airborne, and the
  pilot then keys up once with "still negative contact on that traffic." (callsign in the RPO terminal only); a target
  that leaves the world ends it silently, and a new RTIS re-arms it. The 2 minutes and the unsolicited call are an owner
  ruling for training value: no FAA text gives a pilot-side limit. The field lookout has no lifetime. A bare forced verb
  (`FOLLOWF`/`RTISF`) with no typed callsign consumes that still-pending `TrafficAcquisitionObservation` as its target
  and clears it — the force declares the traffic acquired, so the "still looking" state is superseded rather than
  waiting for a later acquisition.
- **ATPA** — **not in the tick spine at all**. It is computed once per room per wall-clock tick in the server's
  post-loop phase: `AtpaEvaluator.EvaluateRoom` (yaat-server `Simulation/AtpaEvaluator.cs`), called from
  `RoomTickLoopService.DetectChanges` for every room that is not broadcast-suppressed, runs `AtpaProcessor.Process`
  against the current snapshot and caches the result on `TrainingRoom.AtpaResults`. Both consumers read that cache —
  the CRC `StarsTracks` pass and the training-hub `AtpaResultsChanged` broadcast (signature-guarded on pair, allowed
  separation and cone state). It is display-cadence work, not physics, and it is stateless across ticks, so replay and
  reconstruction need nothing from it.

---

## Airborne Conflict Alert — `ConflictAlertDetector`

`ConflictAlertDetector.Detect(aircraft, context)` is a static `O(n²)` pairwise scan. The model: predict each aircraft
5 s ahead by straight-line extrapolation, then alert on a pair when current **or** predicted separation violates the
threshold and the pair is not diverging and neither track is in an approach-corridor suppression volume.

### Eligibility — `FilterEligible`

A track must pass all four gates to be considered (`IsEligible`):

1. **Airborne** — `!ac.IsOnGround`.
2. **Mode C** — `ac.Transponder.Mode == "C"` (case-insensitive). Mode-A / standby tracks are not associated.
3. **Not CA-inhibited** — `!ac.Stars.IsCaInhibited`.
4. **Supported** — `!ac.Ghost.IsUnsupported` (user-typed FP ghosts and unsupported tracks excluded).

### Prediction & the in-conflict test — `Predict` / `IsInConflict`

- **`Predict`** projects position along `TrueTrack` by `GroundSpeed × 5 s` and altitude by
  `VerticalSpeed × 5 s`. Linear; no turn or level-off modeling.
- **Divergence suppression first** — if `IsDiverging`, return no-alert immediately. See the footgun below:
  **parallel is not diverging**.
- **Separation second** — `ViolatesSeparation`; if it answers false, return no-alert.
  - **Hysteresis latch** — if the pair `Id` is already in `context.ExistingConflictIds`, it stays alerted only while
    current separation is inside both **clear** thresholds (3.3 nm **and** 1100 ft). This prevents an alert from
    flickering at the threshold boundary.
  - **New alert** — for a fresh pair, alert if **current OR predicted** separation is below 3.0 nm **and**
    1000 ft.
- **Approach-corridor suppression last** — if **either** track is inside **any** corridor volume, suppress.
  Purely geometric; ignores phase and active approach (footgun below).

### Pair identity & consumption

- `MakeConflictId(a, b)` builds `"CA_{first}_{second}"` with the two callsigns ordinally sorted, so the same
  pair yields the same `Id` regardless of iteration order — this is what makes the hysteresis latch stable.
- The server consumer (`TickProcessor.ProcessConflictAlerts`) diffs `detected` against
  `room.ActiveSim.ConflictAlerts.Conflicts`: new pairs become `ActiveConflict` rows and are broadcast via
  `BroadcastConflictAlertsAsync`; pairs that drop out are removed and broadcast as cleared. It seeds
  `ExistingConflictIds` from the live conflict-set keys, which is how the hysteresis state survives across ticks.
- **Two consumers, two shapes.** CRC gets new/cleared *diffs* on the `StarsShortTermConflicts` topic (above). The YAAT
  client's own radar view gets the **full set** on the `/hubs/training` `ConflictAlertsChanged` broadcast, built by
  `TrainingBroadcastService.BuildConflictAlerts` and pushed by `TickProcessor.BroadcastConflictAlertsIfChanged` — which
  guards on a signature of the sorted pair ids, because the detector re-runs every sim-second and would otherwise push an
  identical payload per tick. `TrainingHub`'s `RoomStateDto` seeds the same list so a client joining mid-conflict sees it
  immediately. `TrainingRoom.LastBroadcastConflictSignature` starts at `""` (not null) so a conflict-free room doesn't
  push a pointless empty payload on its first tick. Client-side rendering: see
  [radar-datablock-layout.md](radar-datablock-layout.md) § Conflict alerts. The Radar's LA/CA/MCI list reads the same pair
  list from `MainViewModel.ConflictAlerts` (a row reads CA, MCI, ERAM or ERAM MCI; no LA exists on the client).
- **ERAM STCA reaches only the Radar, as a flash.** `EramConflictDetector`'s separate set (`ESTCA_` ids, 4-minute
  lookahead, 5 nm minima) rides `ConflictAlertsChanged` with `Kind` `Eram` (`TrainingBroadcastService.BuildConflictAlerts`
  applies the room's ERAM CA settings and drops a `CO`-suppressed pair or one with no ERAM owner). The client keeps
  ERAM pairs out of `AircraftModel.ConflictPeerCallsign`, so the Radar's CA line and fixed 3 nm ring never draw for an
  en-route pair; `MainViewModel.EramConflictAlerts` feeds the Scope, which flashes the whole ERAM-template datablock
  of both members but the Mode C intruder, per its viewer's §377 facility and sector gate (`ScopeEramConflictGate`: the pair's `ShownFacilities` and `HiddenSectors`, so a viewer acting as a sector whose CA display, or MCI display for an MCI pair, is off is not shown it, as in CRC). A STARS
  `CASUP` or `CAACK` re-sends the list, since the pair's `Suppressed` and `Acknowledged` changed.

### Approach-corridor suppression volumes — `BuildCorridors`

CA is suppressed for traffic established on final at an internal airport (where 3 nm/1000 ft is expected and would fire
constantly). `BuildCorridors(internalAirports, navDb)` builds **two corridors per physical runway** (one per
runway end), each anchored at that end's threshold and extending out along the **reciprocal** of runway heading. Airport
lookup tries the id as given, then the airport's navdata canonical id (`HNL` → `PHNL`), then a `"K"`-prefixed fallback (mirrors `ApproachGateDatabase`). Each corridor's threshold, heading and elevation come from `RunwayInfo.EndFor` (an `OrientedRunwayEnd`, no per-end `RunwayInfo` copy), and the finished read-only list is cached per `NavigationDatabase` instance and airport set (a `ConditionalWeakTable`), so a tick reuses it. The internal-
airport list comes from `starsConfig.InternalAirports`, resolved by `SimulationEngine.ResolveInternalAirports` from
`SimScenarioState.ArtccConfig` + the student position's facility — **not** passed in by the host. It used to be a
`TickConflictAlerts` argument, which meant only the live server supplied one and every other run kind suppressed
nothing and over-alerted; resolving it inside the sim is what makes the classification identical on every path.

`IsInsideCorridor` is a centerline box test:

- **Cross-track** ≤ 2.0 nm half-width (so a 4 nm-wide corridor).
- **Along-track** between 0 (threshold) and 30 nm.
- **Altitude** between field elevation and a sloped ceiling: `fieldElev + alongTrack × 318 ft/nm + 1500 ft`, i.e. the
  3° glideslope (tan 3° × 6076.12 ≈ 318 ft/nm) plus 1500 ft of headroom.

---

## ERAM STCA — `EramConflictDetector`

The en-route (Center) Short-Term Conflict Alert. A **separate detector and conflict set** from the terminal CA
above — same "two associated tracks losing separation" theme, but tuned to ERAM's model (docs/crc/eram.md §377-383)
rather than STARS's. Shares the eligibility gate (`ConflictAlertDetector.IsEligible` — airborne, Mode C, not
CA-inhibited, supported). Output is `SimulationEngine.EramConflicts` (`EramConflictState`, keyed by `ESTCA_{a}_{b}`),
maintained by `SimulationEngine.TickEramConflictAlerts` and published on the `EramShortTermConflicts` topic.

**Cadence.** Detection, classification and clearing run once every `SimulationEngine.EramConflictPassSeconds` (5) of scenario time, on `(int)ElapsedSeconds % 5 == 0` (CRC manual: "a conflict detection pass every 5 seconds"); the clock is snapshotted, so a restore keeps the phase.

A `CO` suppress or restore is still reported the same second. Removing an aircraft (delete, auto-delete, live-traffic removal, replay) goes through `SimulationEngine.RemoveFromWorld`, which drops its alerts at once on every run kind and holds their ids for the host's delete broadcast (`EramConflictState.TakeRemovedWith`).

**Pair policy** (`ConflictAlertDetector.IsPairEligible`, used by both detectors after the per-aircraft gate): live-traffic shadows never pair with each other and pair with a simulated aircraft only when IFR (an uncorrelated shadow only on the ERAM pass, while unowned: `ConflictAlertDetector.IsShadowPairEligible` asks `LiveShadowCorrelation.IsUncorrelated`, so Unknown rules, or no flight-plan record on a code that is not a VFR conspicuity code, whatever rules the feed carried), not coasting, and outside the approach corridors; `IsPairEligible` takes a `ConflictAlertPath` (`Stars` or `Eram`) for that — see [live-traffic.md](live-traffic.md).

**STARS CASUP (per-alert suppression).** `CASUP <other>` toggles `ActiveConflict.Suppressed` on the pair's active STARS alert (`ConflictAlertState.FindPair`, from either aircraft); with no active STARS alert for the pair it is refused with `No active STARS conflict alert between <A> and <B>`. Suppressing also acknowledges the alert (7110.65 §5-14-6c.3).

The suppression lasts for the encounter: when the detector clears a suppressed alert (a single diverging pass, say) the pair is latched in `ConflictAlertState.LatchedSuppressions`, and a re-alert while the latch holds opens suppressed, acknowledged and unreported.

The latch ends when the pair leaves the 3.3 nm / 1,100 ft hysteresis box or a track stops being eligible (`ConflictAlertDetector.IsSuppressionLatchHeld`), after which a later conflict alerts fresh; it is snapshotted (`ServerSnapshotDto.LatchedConflictSuppressions`).

CASUP is meant for an alert whose separation the sim cannot see (visual separation, dependent approaches); aircraft routinely operating without standard separation (MARSA, formation) take `CAINH` (§5-14-6c.2). It is STARS-only: ERAM STCA is not affected (ERAM's own `CO` does that, below).

The detector still produces the pair; `TickConflictAlerts` reports each suppress/restore once in `ConflictAlertChanges.Suppressed`/`Restored` (`PublishedSuppressed` remembers what was last reported, snapshotted with `Suppressed`), and `CrcBroadcastService.BroadcastConflictAlertsAsync` deletes a suppressed alert from `StarsShortTermConflicts` and republishes a restored one, on live and playback alike; the topic's initial data leaves suppressed alerts out.

`CAINH` leaves the alert set alone: the detector skips an inhibited track, so the next pass clears its pairs through the same diff on every run kind.

**ERAM CO (per-alert suppression).** A CRC `CO <FLID>/<FLID>` toggles `EramActiveConflict.Suppressed` on the pair's active alert through a recorded ERAM entry (`CO <other>` in `EramEntryEngine`); CO on a pair with no active alert answers `NO CONFLICT ALERT`. The flag lives on the alert, so it dies when the alert clears and a new conflict between the same pair alerts again (7110.65 §5-13-1c.1(a)). It is ERAM-only: STARS `CASUP` is the terminal counterpart, and neither touches the other's alerts.

The detector still produces the pair; `TickEramConflictAlerts` reports each suppress/restore once in `EramConflictAlertChanges` (the `PublishedSuppressed` flag remembers what was last reported, snapshotted with `Suppressed`), and the broadcast deletes a suppressed alert from `EramShortTermConflicts` and drops its data blocks' `ConflictStatus` to `NoConflict` on live and playback alike. A rewind re-syncs the list (`RecordingManager.ResyncEramConflictsAsync`).

The model differs from terminal CA on every axis:

- **4-minute look-ahead** (vs 5 s). This is the defining feature: real ERAM flashes minutes before a loss, so a
  converging pair 25 nm apart *now* is caught. `LookAheadSeconds = 240`.
- **Swept closest-point-of-approach** for the lateral test (vs single-endpoint prediction). `LateralClosestApproachNm`
  solves the CPA analytically in a local tangent plane centred on aircraft A — exact for constant-velocity motion, and
  a diverging pair naturally clamps to its current (t=0) separation.
- **Lateral 5 nm, or 3 nm when both targets ≤ FL230** (reduced-separation airspace) — vs the flat terminal 3 nm.
  Uses present altitude (§379 is present-tense).
- **Data-block-altitude vertical envelope** (vs a point). Each target's altitude over the window is the interval
  `[min(current, dataBlockAlt), max(current, dataBlockAlt)]`; a pair conflicts vertically iff the two intervals come
  within 1000 ft (`gap < 1000` — 1000 ft exactly is still separation). This implements §381 (a descending target is
  assumed to level off at its assignment) and §383 (a level target may move toward a differing assignment "at any
  time"). Data-block altitude = `Eram.LocalInterimAltitude ?? ProcedureAltitude ?? InterimAltitude` (CRC field-B
  precedence, **hundreds of feet** → ×100) else the filed `FlightPlan.CruiseAltitude` (feet); if neither, a
  vertical-speed projection (deliberately conservative — see the source comment).
- **No approach-corridor suppression** (terminal-specific).
- **Hysteresis:** an active alert holds until the CPA ≥ latMin + 0.3 nm OR the vertical gap ≥ 1100 ft.

### §377 facility gate (per subscriber, not in the detector)

The detector produces the **facility-agnostic** room-wide set. The §377 rule — "alerts are only generated if one of
the two targets is owned by a controller in *your* ERAM facility" — is applied per subscriber in `CrcBroadcastService`:
`ProcessEramConflictAlerts` stamps each `EramActiveConflict` with the owning ERAM facility of both targets
(`ac.Track.Owner.FacilityId`, refreshed each tick so a handoff is reflected), and the broadcast/data-block paths gate
on `OwnerFacility{A,B} == subscriber.FacilityId`. New-alert broadcasts are facility-filtered; **deletes go out
unfiltered** (an unknown id is a harmless no-op, and this prevents an orphaned flash if a target was handed off before
the conflict cleared). The send-once FDB `ConflictStatus` is refreshed via the coarse per-aircraft "in any ERAM
conflict" trigger, then each subscriber recomputes its own gated status. **Known gap:** because the topic broadcast is
event-driven (new/cleared), a handoff of an aircraft *mid-conflict* does not re-attribute the RDB flash to the newly
owning facility until the conflict re-forms; the FDB path (per-tick) is unaffected.

### Controlled-vs-uncontrolled (Mode-C intruder → CDB)

The detector pairs any two eligible targets regardless of tracking, so `TickEramConflictAlerts` (`ClassifyEramPair`) classifies each pair by ownership/correlation to fill `EramActiveConflict.IntruderCallsign`. A side is correlated per `TrackCorrelation.IsEramCorrelated`: a filed flight plan and either a controller's track (any code, 1200 or standby included) or, with the transponder on, its assigned code when that is not 1200. An untracked 1200 or standby target is therefore a Mode-C intruder like any uncorrelated beacon.

An intruder alerts only inside the MCI band: the tracked side's ERAM facility `ConflictAlertFloor` (12,500 ft when 0) to 99,500 ft, inclusive; one that leaves the band clears at the next pass. An intruder already inside minima when first detected alerts like any current conflict (SRS H.1 exempts IFR/MCI pairs only from *immediate* alerts, which skip the altitude filter).

- **Both untracked** (`Track.Owner == null` on both) → dropped: a conflict alert protects a *controlled* aircraft
  (7110.65 §2-1-6, §5-13-1) and the §377 gate has no owned target to attach to.
- **One side untracked *and* uncorrelated** (no owner, and no filed flight plan, a standby transponder, a 1200 code, or a code other than the assigned one) → that side is the
  **Mode-C intruder**. The tracked side's FDB status becomes `ControlledUncontrolled` (flashes) and the intruder's
  data-block `Format` becomes `Cdb` — a callsign-less `TFC`+beacon block (docs/crc/eram.md §844-852), *replacing* its
  limited data block rather than adding a second one.
- **Otherwise** (both tracked, or the unowned side still has a filed flight plan) → a normal `ControlledControlled`
  STCA; a correlated-but-unowned target flashes an ordinary data block, not a CDB.

The classification is bundled per subscriber into `EramConflictRoles` (ControlledControlled / ControlledUncontrolled /
Intruders sets, §377-gated) and consumed by `DtoConverter.ToEramDataBlock`. The intruder's CDB renders entirely from
its existing `EramTarget` fields (beacon, Mode-C altitude, vertical rate) — no new target data. YAAT models no
controller altitude filter, so the 1000 ft vertical envelope bounds intruder relevance instead (§5-13-5 simplification).

---

## Ground conflict detection — `GroundConflictDetector`

This is the only motion-affecting detector. **The resolution algorithms (the `PairKind` handlers, the
`SameEdgeHeadOn` deadlock-break, the converging-merge arbitration) are owned by [ground/navigator.md](ground/navigator.md)** — read
that for the per-kind behavior, the `[Classify]` / `[Pair]` diagnostic logging, and how the navigator honors the cap.
Every close-range conflict resolves **one-holds-one-goes** (deterministic holder, never both stopped). The priority order that picks the holder is described here; the rest is a summary:

`GroundConflictDetector.ApplySpeedLimits` clears every aircraft's `Ground.SpeedLimit` to `null` at the start of the sub-tick (`ResetGroundState`), classifies each ground aircraft (`BuildEntries`), then for each pair (`ResolvePair`) skips a pair more than `SearchRangeNm` (0.3 nm) apart, classifies any other into exactly **one** `PairKind` and runs that handler (`ApplyPairResolution`), writing the minimum surviving cap onto `Ground.SpeedLimit`:

| `PairKind` | Meaning |
|---|---|
| `Stationary` | Both parked or held — no resolution runs (a genuinely stopped pair needs none). "Stationary" requires being actually at rest: a stationary-*named* phase that is rolling (a `LineUpPhase` aircraft driving onto the runway, a held aircraft still decelerating) classifies as a mover instead — the phase-name check is gated on `IsAtRest`: `GroundSpeed < HeldStationarySpeedKts` **and** not commanding forward speed (`TargetSpeed > 0` makes it a mover however slowly it rolls — the 2 kt lineup speed sits below the held threshold, so the speed gate alone let a lining-up aircraft creep through the LUAW occupant ahead one sub-tick in four) (#407, #409) |
| `Pushback` | A pushing aircraft is involved. A running push against a mover with a swept path (a routed taxier, or another mover listed under A push against a routed taxier, below) is judged by the two swept paths instead; the rest of this row is every other pushback pair, and a swept pair handed back from there. A pusher hard-stops for a moving/taxiing/pushing aircraft in its rear arc (within `PushbackBufferFt`, less than 90° off the push direction) **unless it has wingspan lateral clearance along the push direction** — `HasWingspanLateralClearance(pusher, pushDirection, other)`: half-spans plus `WingtipBufferFt` measured perpendicular to the tail-first travel, so two tugs pushing side by side into the outer lanes of an SFO alley (5A/5B, 6A/6B — the alleys are three lanes ~70 ft apart, and only the outer pair at ~140 ft fits two B738-class aircraft; SOP 3-5.c.i uses that pair simultaneously below B757) pass wingtip to wingtip while a pusher aimed at the other's fuselage still stops. A pinned pusher carries `AutoYieldTarget` so the datablock shows who it waits for. A **genuinely parked/held** neighbor (`Rests`) is judged by the **outline rule**, before the closing-bearing test every other pair takes, so one abeam or behind the travel is swept too (`TugMoveLimit` / `TugMoveFoulsParkedAt`, for any `PushbackPhase` mover: a push reaches it through this `Pushback` kind, a pull through the `Crossing` kind's closing check, which sends a tug move against a parked or held neighbour to `TugMoveLimit` first): the mover's `GroundOutline` (fuselage with a 30 ft tug lead on a pull, wing, tailplane) is swept along `PushbackPhase.RemainingPath` — the rest of the move plus the queued moves up to the first reversal (`TugRunContinuation`) — against the neighbour's; it passes while the clearance never drops below the outline floor, `GroundOutlineSweep.FloorFt`: `min(PairWingtipBufferFt, clearance at the move's start, row clearance) − 0.5 ft` (never below the 0.5 ft slack; the floor is anchored to the move's start so it cannot ratchet the mover into contact), where a neighbour the tow was accepted past at the smaller margin (`AircraftGroundOps.TowTightPasses`) adds `TugMovePlanner.TightPassBufferFt` (10 ft) to the least while it is still at its stand. The rule is for a neighbour that is parked or held: once it is given a `TAXI` it is a mover, the outline rule ends for it and the moving-pair rules judge the tow against it, and otherwise, once the interpolated floor crossing lies within the stopping margin (the braking distance from `PushbackSpeed` at `CategoryPerformance.TugDecelRate` plus one detector interval, 23 ft for a jet), takes a braking limit (`outline stop`, `TugMoveBrakingLimitKts`: `√(2·a·d)` down to zero inside the last interval, yield target shown from the first foot of braking, i.e. any limit under the speed the move is commanding — `PushbackPhase.CommandedSpeedKts`, the creep speed on a creep move's last stretch) that the physics clamp follows down, so a gate pushback clears an aircraft parked at the adjacent gate and a tow brakes at the towbar rate to a stop short of where the two outlines would meet. An aircraft under an active `PushbackPhase` is never `Stationary`, so a stopped pull stays in resolution (physics nulls `TargetSpeed` at a zero limit). A tow whose outline already touches a parked neighbour's at its start is refused by the command handler instead (see [ground/pushback.md](ground/pushback.md)). A push held at rest at a stop only by an aircraft resting off a stand alongside may finish short there or keep holding with a note to the RPO (`GroundConflictDetector.TugFinishShort.cs`; [ground/pushback.md](ground/pushback.md), A push held beside an aircraft resting off a stand). That note is added one detector pass after the push is at rest (`TugPushHold.Announced`) and warnings drain at the end of the sim-second, so a test waits for `Announced`, not for the push at rest. The two sides are evaluated independently (`ResolvePushbackSide` for (a,b) and (b,a)) — except when they would stop each other: a mover ahead of the push with no lateral room, which the pusher would yield to, that also has the pusher within 90° of its own nose, which it would trail. `TryResolveGiveWayToPushback` breaks that deadlock in favour of the push (the taxiing aircraft holds with reason `give way to pushback` and `AutoYieldTarget` = the pusher; the pusher continues when its remaining push leg — from its position to the leg's end, `PushbackPhase.TryGetPushLegEnd` — clears the holder by half-spans plus the wingtip buffer (the tail is leaving the holder's lane), and otherwise runs the graduated closing limit against it as a stationary obstacle; a push aimed at the holder inside collision distance is a genuine wedge left to the controller). Priority is granted only to leg 1 of a push off a stand (`PushbackPhase.HasRampPriority`: the push-off once its tail has left the stand, plus the moves flown through from it before the first reversal): a push just cleared while traffic rolls by holds instead, and a tow that has reversed at least once — the second leg of a `PUSHM`, the push half of a three-point turn — takes the ordinary pusher hard stop and shows the taxiing aircraft as its own yield target. It is never granted against an aircraft on or crossing a runway (AIM 4-3-21.b: the exiting aircraft clears even into a ramp area) or against a live-traffic shadow (which cannot be held — the pusher keeps its hard stop). a pushback in progress has ramp priority — the tug crew cannot see behind the tail and a push cannot pause mid-alley without blocking both lanes — and 7110.65 §3-7-2 NOTE 2 leaves nonmovement-area separation to the pilots and ramp, so this is the ramp convention, not an ATC instruction. **Two pushers that would each hard-stop for the other** (`AreMutuallyYieldingPushers`: both `Pushing`, neither parked or held, neither with wingspan lateral clearance of the other) are resolved as a pair by `ChoosePushbackPairWinner`, so one goes and the other holds (`[Pushback] … holds for pushback … (mutual yield, <reason>)`) instead of both stopping for good. The order is total: a live-traffic shadow is never the one held, then the side whose remaining push leg clears the other laterally goes, then the ground priority order (below) decides without its pair-local keys. The winner takes no yield for the holder but does not push through it (`LetTieBreakWinnerGo`: it continues if its push leg clears the holder, else brakes to the stop ring against it as against a stationary aircraft), and still yields to third aircraft in their own pairs. The choice is stateless, recomputed each pass from the phases' recorded starts, so a snapshot restore reproduces it |
| `SameEdgeTrailing` | Same edge, same direction (`ToNodeId` matches) — trailing aircraft caps to follow. The trailer is the one with less signed progress from the edge's from-node along the chord to its to-node (`AlongEdgeNm`; on a fillet arc under 180° that progress still grows steadily, where the departure tangent would stop at 90°), not the one farther from the end node: during a runway crossing the route stays on the crossing's entry segment, so a leader already past its end node would read as the trailer by distance (#958, the SFO F across 01L/19R pile-up) |
| `SameEdgeHeadOn` | Same edge, opposite direction — the holder is picked by the ground priority order (below), without the pair-local keys or the follower key |
| `Converging` | Routes share an upcoming node from different edges — the yielder is picked by the ground priority order (below) and the other proceeds through first |
| `Crossing` | Paths cross. A pull leg against a mover with a swept path is first judged by the two swept paths (A push against a routed taxier, below); the rest of this row is every other crossing pair, and that one when the swept call hands it back. `ComputeClosingLimit` clears a mover laterally in two ways: the room along its current direction, and — against a **parked/held** obstacle only — the room along its remaining taxi route (`RouteLateralClearanceFt`: min point-to-segment distance over the next `distFt` + obstacle length of route, arcs read as chords). The route test exists because a mover braked mid-turn points between two alley lanes; without it an aircraft stopped inside a parked neighbour's stop ring (SFO alley lanes ~140 ft apart, B738 beside E75L needs ~131 ft) could never leave. Against a **moving** obstacle the current-direction lateral test runs only when the two are on near-parallel tracks with room to pass — `HasParallelTrackLateralRoom`: tracks within `ParallelTrackToleranceDeg` (20°) of parallel or anti-parallel and each aircraft's offset from the other's track above `RequiredLateralClearanceFt`; the same helper makes `ResolveHeadOn` (the 300 ft, ≥150° head-on hold, which has no lateral test of its own) stand down. 7110.65 has no taxiway-separation paragraph (its §3-1-1 NOTE, AIM 4-3-18.b and AIM 2-3-4.b.1 put wingtip avoidance on the pilot), so `WingtipBufferFt` and the 20° tolerance are detector-frame judgement calls; the helper also looks ahead: each aircraft is projected along the bearing of its current taxi-route segment (its travel direction when it has no route, or when the segment runs more than the tolerance off it — a tow, a finished route), so nose wander inside a lane does not spend the margin (a lane that curves within the horizon is still read as its current segment's chord, and just past a node that chord can be a short fillet piece up to the tolerance off the lane — both err towards losing the bypass, never granting it wrongly), for the longer of the pair's stopping times (ground speed ÷ `CategoryPerformance.TaxiDecelRate`, capped at `ParallelTrackLookAheadCapSeconds` = 12 s), and the bypass holds only while both signed offsets clear the requirement at both ends and neither changes sign — so two tracks converging inside the tolerance, or crossing each other's line within the horizon, lose it while there is still room to brake (an instantaneous test would let two pistons on twin lanes close through a 61 ft requirement with ~95 ft needed to stop). Without it SFO's parallel taxiways A and B (~160 ft apart, passes bottoming out at 238 ft inside the ~255 ft trail ring and the 300 ft head-on ring) crawled and stopped opposite-direction traffic (GC 28/01 bundle). A crossing more than 20° off parallel keeps the straight-line stop/trail rule. A crossing pair's closing direction is the path the aircraft will drive, not its nose (`ClosingDirectionDeg`): the bearing to the point max(half its length, `ClosingLookAheadFloorFt` = 50 ft) ahead along its route (a FOLLOWG follower's follow route, `FollowingPhase.DrivenRouteOf`), clamped to the route's last node, so a nose turned across the taxiway it is leaving does not count as closing. A push leg reads the reverse heading, a pull the heading; a parked or held aircraft has none; a routeless mover keeps its heading; and a degenerate current leg, or one whose far node lies behind the aircraft, falls back to the heading. Against a parked or held obstacle the mover's closing check reads its heading (`ClosingLimitFor`; the route's lateral clearance is checked separately), and the head-on fallback compares current headings. A taxier this check holds while it turns about past an aircraft parked or held at rest, not a tow (the aircraft under 90° off its nose but 90° or more off its route's closing direction), is released when its outline swept along the turn the navigator will fly keeps the pair's floor from that aircraft (`TaxierTurnAboutClearsParked`, `GroundConflictDetector.TaxierPastTow.cs`; the path is the brake leg, the current slow turn, the pending reversal arc, then the route); a turn that fouls anywhere does not release it this way. The same check also releases a taxier on a route that starts inside the pair's floor of an aircraft at rest that is no tow, when that same path keeps the floor anchored to where the taxier stands now and is back at the pair's floor, staying there, from one mover length or wingspan along it, whichever is greater (from its last sample when the path is shorter; `TaxierInsideFloorPathOpens`, logged `[InsideFloor]`). Contact, a path that fouls or does not leave the floor by then, tug moves, moving obstacles and pairs starting outside the floor get no such release. A hold neither release lifts is logged `[Parked]`, and every pair the closing check does not hold is unchanged |

**A push against a routed taxier** (`ResolveSweptTugPair`, for a pull leg too): one side a running tug move (an active `PushbackPhase` not at rest, moving or in its reversal dwell), the other a mover on no tow with a swept path (`MoverSweepOf`, below), the two within `PushbackBufferFt`, and a taxier's hold for a tow taking precedence.

A push reaches it from the `Pushback` kind (`TryResolveSweptTugPair`, after `TryHoldTaxierForPush` has had the pair). A pull classifies as a mover, not `Pushing`, so it reaches it from the `Crossing` kind (`TryResolveSweptPullPair`), and only when the taxier has no hold for the tow (`TaxierHoldFor`).

The tug move's remaining run (`TugMoveRemainingSweep`) is crossed with the mover's swept path by `GroundOutlineSweep.PathCrossPath`. Which path the mover has:

| Mover | Swept path |
|---|---|
| Taxiing a route, not at rest | Its path ahead, turn-about included (`TaxierTurnAboutSweep`) |
| `FOLLOWG` follower, not at rest | Its driven route (`FollowerRouteSweep`) |
| Runway crosser (`CrossingRunwayPhase`), not at rest | The rest of its crossing and the route beyond (`CrossingPathSweep`, over `CrossingRunwayPhase.PathAhead`) |
| Routeless mover (no phase, or `TaxiingPhase` with no route to drive) rolling untracked, or held by the detector last pass | A straight line along its heading (`ExtrapolatedSweep`) |
| Moving live-traffic shadow | The same straight line |

The straight line reaches as far as a routed taxier's sweep (`TaxierSweepLookAheadFt`). A mover has one while its ground speed or commanded speed is above 0, or while the detector holds it, so a hold to 0 kt does not drop the pair from the swept paths. A held routeless mover keeps it only under no controller hold and off its stand (`IsHeldRoutelessMover`).

Two tows, a stopped shadow, a follower with no driven route, a crosser whose path is not built, an aircraft at rest and any other phase are left to the rules of the pair's `PairKind` row above.

- **No shared zone:** neither is limited.
- **Both live poses in the zone:** the pair goes back to the pushback rules for a push, or to the crossing rules (`ResolveCrossing`) for a pull.
- **The tow's live pose in the zone of a shadow or runway crosser** (`NeverYieldsToATow`): the pair goes back the same way, since that mover is never held for a tow.
- **Otherwise** one is held at its last clear sample before the zone, and the choice is made again every pass. A side whose live pose is already in the zone goes; else `TugMoverHolder` (in the order below) picks, and it always holds the tow against a shadow or a runway crosser.
  The tug stops on the towbar braking curve once inside `TugMoveStopMarginFt` (`pushback zone hold`); the taxier takes its stop curve (`give way to pushback`). A hold that binds names the other as `AutoYieldTarget`.

`[PushSweep]` lines in the diagnostic log give the zone, the holder and the reason.

**Ground priority order** (`GroundConflictDetector.Priority.cs`, `PriorityHolder`): one order decides who holds and who goes between two ground aircraft in every handler that picks a holder: the mutual stop and crossing head-on hold (`ChooseMutualStopHolder`), the pusher tie-break (`ChoosePushbackPairWinner`), the convergence (`ConvergenceHolder`), the same-edge head-on (`SameEdgeHeadOnHolder`) and a push or pull against a mover with a swept path (`TugMoverHolder`). Each handler keeps its own limits; the order only names the holder.

1. **Relations**, above every key. A live-traffic shadow is never held. The lead-chain relation applies in every decider, to the direct `FOLLOWG` target only: the follower holds (`LeadChainHolder`).
   The mutual stop then holds the aircraft with the other clearly dead ahead; the pusher tie-break lets the side whose remaining push leg clears the other go; a convergence lets the aircraft that cannot stop short of the shared node go (`CannotStopHolder`: moving above `HeldStationarySpeedKts` with a firm-braking stop distance longer than its distance to the node itself).
   For a push or pull against a mover with a swept path, a shadow or a runway crosser is never held for the tow, whatever the physics (`NeverYieldsToATow`).
   Next, when only one side cannot stop by its last clear sample it goes (the tug judged at towbar braking, `TugCannotStopBeforeZone`).
   Next, a mover ranked on or leaving a runway is never held for the tow (`NeverHeldForATow`).
2. **Global keys** (`GlobalKeys`), in order: shadow; runway rank; a committed push goes; between two tows a push off a stand goes ahead of a repositioning tow; a `FOLLOWG` follower keeps its place (mutual stop and pusher tie-break only); between two tows the one moved further goes.
   A push or pull against a mover with a swept path reads `tow under way` (a tow that has moved the aircraft on any leg, `PushbackPhase.TowHasMoved`) in place of the committed push, and no follower key.
   Runway rank holds the lower rank, with a runway crosser counted as at least vacating. A vacating aircraft keeps its priority only on `RuleOneBinds`' conditions (`VacaterKeepsPriority`). In a convergence a crosser's rank decides only while the shared node lies within its way off the runway, before its far bar (`NodePastTheFarBar`).
3. **Pair-local keys**, read by the mutual stop and the convergence only: the aircraft later to the shared zone by ETA at the nominal taxi speed holds (`PriorityEtaTieSec` counts as a tie), then the one with the other on its right (ICAO Annex 2 3.2.2.7.1). In a mutual stop the zone is where the two closing tracks meet, and only a pair the right-hand rule reads as converging has one.
4. **Callsign**: the higher holds.

The navigator reads `Ground.SpeedLimit` via `ClampBySpeedLimit` (`GroundNavigator.Speed.cs`) and never overruns it.

Every taxi route the detector reads, for classification, the pair kinds, the give-way point and the look-ahead projection, is `FollowingPhase.DrivenRouteOf(aircraft)`: a `FOLLOWG` follower's follow route or clearing route while a follow is its current phase (null while it has neither), else `Ground.AssignedTaxiRoute`. A follower never drives the assigned route `FOLLOWG` leaves in place.

A follower classifies like any aircraft: `Taxiing` while it has a driven route segment, else through the rest gates (`Stationary` at rest, an `Untracked` mover on its heading when rolling). It is never limited against an aircraft in its lead chain (`IsInLeadChainOf`: its lead by `FollowingPhase.TargetCallsign`, that lead's lead, and so on, read from the current phase only, so a follower stopped at a bar with its follow queued behind is not in a chain); the follows keep their own gaps along the chain. A sibling follower of the same lead is an ordinary pair.

A lead in that chain is exempt from its follower only while it is not closing on it (`LeadChainExemptionOf`, `ClosingOnFollower`). A lead closes on its follower when it is pushing with its push track within 90° of the follower, or when it re-enters its own `TaxiEdgeTrail` (`ReEnteringTrailToward`) with the follower standing on a trail edge. It re-enters the trail in any of three ways. Retracing: the edge under it is a trail edge older than the newest, the edge just before the newest counting only when the two share no node (`IsRetracing`). Returning over a fillet arc: it is on an arc ending at the node it entered its newest edge from (`TaxiTrailEdge.EntryNodeId`), whose far end is a node of an older trail edge, with its track within 90° of the arc's direction toward that end (`IsReturningOverArc`, `ArcFromEntryUnder`, `TaxiEdgeLocator.FilletArcEndingAt`). Turned about: on its newest edge and not on a fillet arc, its track points within 90° of the node it entered that edge from (`IsTurnedAboutOnNewestEdge`; never true on an arc, where the turn swings the heading back past the entry node, so a short-chord fillet does not read as a reversal).

Which edge the lead stands on is its driven route's current segment when that is a straight edge, else the edge found under it; while its route is still turning it about from the far end of a mid-edge stop (`TaxiTurnAboutShape.FromFarEnd`) the position test is kept (`IsOnNewestEdge`, `IsTurningAboutOn`). A closing lead is limited as in any other pair. When the pair's resolution limits only the follower, which cannot yield, the lead takes that limit instead, fitted to its own brakes (`OneSidedPair.Finish`, `TransferredLimitKts`), and shows the follower as its yield target.

For `Converging` and `SameEdgeTrailing` the chosen yielder also gets a **display-only** annotation —
`Ground.AutoYieldTarget` (the other callsign) plus `Ground.AutoYieldIsFollowing` (true for in-trail). Both reset to
their defaults at the top of `ApplySpeedLimits` and re-derive each tick, exactly like `SpeedLimit`. The annotation
itself does **not** set `Hold`/`IsImmobile` and does not move the aircraft — the `SpeedLimit` cap does that (for a
converging-merge yielder within stop distance the cap is a full stop until the winner pulls away, then it follows in trail).

A **parked or held** holder (`Rests`) is named the same way (not following) only when its limit is the one binding the mover (`ShowParkedHolderYield`): the limit must hold the mover more than `ParkedHolderYieldMarginKts` (2 kt) under the speed its navigator asks for now (`GroundNavigator.RequestedSpeedKts`), or be a stop (0) for a mover that asks to move at all, which needs no margin (`HoldsUnderRequest`), so an aircraft held in a tight turn it takes at 2 kt or less still shows whom it waits for;

A stricter limit already binding, or an earlier pair's yield at an equal limit, keeps its label.

The right-click menu reads "Yielding to: {callsign} (auto-detected)".

The annotation drives the client's "→{target} (auto)" ground datablock badge and the "Yielding to" / "Following" right-click wording, distinct from a controller GIVEWAY. The wire carries them on `AircraftStateDto.AutoYieldTarget`/`AutoYieldIsFollowing` (in the `TrainingDtoFingerprint` so the badge updates live).

The closing check judges a mover at a given position as well as where it stands (`ClosingPair.MoverPosition`): `GroundConflictDetector.WouldStopForParked` asks whether it would stop the mover (a closing limit of 0, `TrailBandLimit`) for an aircraft at rest at its stand, with the mover at a point of the path ahead of it. The TAXI note off a stand and the wait on it (docs/ground/pushback.md, Waiting on the stand) sample the first turn with it, so the note and the hold are one judgement.

**Waiting on the stand** (`GroundConflictDetector.StandWait.cs`): `JudgeThenApplyStandWaits` (`GroundConflictDetector.PushStandWait.cs`, judging taxi waits through `JudgeStandWaits`) runs first in `ApplySpeedLimits`, right after the per-pass reset and before any pair is built. For each aircraft in `TaxiingPhase` with `WaitsOnStand` it judges the turn its navigator starts with (`FirstInStandTurn`, over `KeepsStandWait` aircraft: on a stand, parked or held, holding after a push, under a tug, or the aircraft waited for in any phase).

One would stop it: the aircraft is held at 0 through `ApplyMinLimit` with the reason "waits on the stand" and `AutoYieldTarget` that aircraft. None would, or `BREAK` is on it with no hold: `TaxiingPhase.EndStandWait` ends the wait and the aircraft taxis under the ordinary rules. A `HOLD` or `GIVEWAY` keeps it on its stand until released: held at 0 naming the aircraft in the turn while one would stop it, else at 0 with no label. A held waiting aircraft never carries a conflict break: a `BREAK` under the hold is refused, and a `HOLD` or `GIVEWAY` given to a waiting aircraft spends one given before it (`GroundCommandHandler.SpendBreakOnStandHold`), so a later `RES` releases only the hold. Every waiting aircraft is judged before any verdict is applied, so the list order changes nothing. While it waits `StandPresence.IsStillOnStand` makes it a parked aircraft to every other pair (`Classify` reads it Stationary with no direction; `Rests`, `IsParkedAtStandOrAfterPush` and `NeighbourCandidate.From` agree).

**An aircraft that holds a tow** (`GroundConflictDetector.TowHeld.cs`): `BlocksTow` decides whether an aircraft holds a tow where the two stand, for the tow under way and for the answer to a `PUSHP` alike.

**A push waiting on its stand** (`GroundConflictDetector.PushStandWait.cs`): `JudgeThenApplyStandWaits` judges the taxi waits above and the push waits together against the state the pass began with, then applies both.

A push off a stand that has not moved (`StandPresence.PushWaitsOnStand`, not a forced tow) is held at 0 with the aircraft in the way of its whole simulated path as its yield target (`AircraftGroundOps.TowWaitsFor`, kept while a listed aircraft's remaining route or tow moves come into the path, and including an aircraft that parked at a stand in the path after acceptance).

To every other pair it is a parked aircraft (`PhaseNameSeenByOthers`, `TargetSpeedSeenByOthers`), and a pushing aircraft its wait names is held against it by the outline rule as against any resting aircraft (`PushbackYieldForTraffic`), while the waiting push stays held by its wait.

A mover stopped by its outline rule for a late-parked waiting push at its gate gets one amber warning ([ground/pushback.md](ground/pushback.md), A push waiting on its stand).

A taxier against a tug move is judged first by `JudgeTaxierPastTow` (`GroundConflictDetector.TaxierPastTow.cs`): it holds before a turn whose swept outline would come within the wingtip floor of the tow's remaining path or end pose, and the tow's own stop against it lifts. A tow held by a taxier at rest inside its floor and that taxier are both held: `NeedsSingleHolder` returns false for that pair, so `ResolveCrossing` does not pick one holder. The full rule and its "unable to pass traffic" warnings are in [ground/pushback.md](ground/pushback.md), A taxier yields to a tow.

**Wait cycle line** (`GroundConflictDetector.WaitGraph.cs`): every stop `ApplyMinLimit` sets (a limit at or under 0) is a wait-for edge from the stopped aircraft to the one it stops for; `OneSidedPair.Finish` drops the edges of the follower limits it throws away.

Each edge (`WaitEdge`: waiter, blocker, `EdgeKind` of `Hard`, `Trail` or `Priority`; `GroundConflictDetector.Edges.cs`) records its kind. Nothing reads the kind yet, so the cycle search treats every edge alike.

After the pairs, `CloseWaitGraphPass` judges this pass's edges together with the last pass's (`AircraftGroundOps.WaitBlockersLastPass`), since a held aircraft's stop can flicker pass to pass, between aircraft at or under `WaitGraphAtRestKts` (0.5 kt) with no conflict break. A carried edge counts only while its waiter has no positive speed limit this pass, and a cycle is said only once it has stood two passes in a row (`WaitCycleSeenLastPass`), so a waiter released in the same pass its blocker stops for it never makes a cycle.

Each cycle gets one amber RPO line on its lowest callsign (ordinal): "{A} and {B} are blocking each other ({A} pushing, {B} taxiing): give {A} a TAXI" (each member named with what it is doing: pushing, pulling or taxiing), or for three or more "{A}, {B} and {C} are blocking each other (...): move one of them". For two aircraft, one a push and the other not under tow, the advice is "give {pusher} a new PUSH" while the push still waits on its stand, else "give {pusher} a TAXI"; every other cycle gets "move one of them".

The line is said once while the cycle stands (`AircraftGroundOps.AnnouncedWaitCycle`), and can fire again after `WaitCycleClearPasses` passes without the cycle. None of the three fields is snapshotted, so a restore into a standing cycle says it once more.

It reports only: no limit, hold or release changes. A one-way wait is no cycle, so a late-parked aircraft that is never cleared keeps its late-park line alone, and the "held short of … waits at its gate" stand-off keeps its own line (`IsHeldShortStandoff`). A standoff through a controller `HOLD` or `GIVEWAY` sets no stop, so it has no edge. The Debug log reads `[WaitGraph] {Callsign}: warned "{Warning}" for cycle {Cycle}`.

**Remaining paths**: the paths of taxiers, other movers and tows, the pose of an aircraft at rest and the turn a taxi waiting on its stand starts with are built by the adapters in `GroundConflictDetector.Sweeps.cs` into a `RemainingSweep` (`RemainingSweep.cs`), each sampled as its source samples it and only where it is read.

`TaxierAheadSweep` and `TaxierTurnAboutSweep` give a taxier's path ahead, `FollowerRouteSweep` a follower's driven route, `CrossingPathSweep` a runway crosser's path ahead, `ExtrapolatedSweep` the straight line of a mover with no route to read, `TugMoveRemainingSweep` a tug move's continuing run (`PushbackPhase.RemainingPath`), `TowSweep` the poses a taxier judges a tow at, and `PushStandWaitSweep` the simulated traces of a push waiting on its stand or of a tow it waits for. `RestingSweep` gives the one pose of an aircraft at rest, and `StandTurnSweep` the poses of the turn a taxi waiting on its stand starts with, which `FirstInStandTurn` judges with `WouldStopForParked`. The crossing pairs' route-clearance walk (`RouteLateralClearanceFt`) reads `CrossingRunwayPhase.PathAhead` directly, not through a sweep.

Each sweep also carries its `SweepKind` (which adapter built it; a follower's and a crosser's route sweeps are `Taxi`, like a taxier's path), `Started` (whether a tug move has progressed; false for every other mover, a resting pose or a turn off a stand) and `Frozen` (a controller hold is in force, `AircraftGroundOps.IsImmobile`).

Every outline-against-path judgement goes through one query, `GroundOutlineSweep.PathCrossPoses`: a mover's outline swept along its path against one or more obstacle poses, chord-split between samples that could straddle a dip under the floor. Each caller picks its floor rule. The tug move under way (`TugMoveSweep`), the tug planner (`TugMovePlanner.NeighbourRefusal`) and every run of `TugNeighbourSweep.FirstFoulAlongFt` (the push-stand wait, its route and tow checks, and the push-target live check) use `PathCrossFloor.Anchored`: the clearance where the move or run began and the tow's row. The taxier rule (`FirstTaxierFoul`, in a frame on each of the obstacle's poses) uses `PathCrossFloor.PairBuffer`, the pair's floor alone, for a taxier past a tow and a taxier turning about past a parked aircraft. The inside-floor release (`TaxierInsideFloorPathOpens`) uses `PathCrossFloor.Anchored` at the taxier's live pose, with no row, then `PairBuffer` from the exit distance on.

Beside it, `GroundOutlineSweep.PathCrossPath` crosses one sweep's path with another's and returns the first shared zone under the pair's floor (`PathCrossFloor.PairBuffer`), as entry and exit along each path and the last clear sample before the zone on each; the push or pull against a mover with a swept path calls it. It throws for a sweep with no path (a resting pose, a push waiting on its stand).

A controller **GIVEWAY** is not stopped where it stands when its route meets the traffic's. The junction is `GroundConflictDetector.GiveWayJunctionOf`, the one judgement both the stop and the release use: a node both driven routes pass where the traffic enters from another edge than the held aircraft does (the traffic's route does not run ahead of it on the held taxiway, which in-trail spacing handles, nor head-on along it, which the head-on half of `GiveWayRouteVerdictOf` decides below). It is judged over the whole of both routes, whatever the heading difference and distance (no look-ahead cap).

The held side of that judgement is `HeldPath`: the nodes left of the held route in the order the aircraft reaches them, each with the node it enters from. It includes the route's start node while the aircraft still occupies it (its centre less than half its length past the node), and the corner node a fillet arc cuts, until the aircraft is abeam it on the arc it is driving. Traffic crossing the start node of a long first edge is therefore judged, not thrown out as unreachable.

A node where the traffic's route rejoins the held route the same way after a short split (a square corner against the held route's fillet) is in trail, not a crossing (`RejoinsHeldRouteInTrail`).

`GroundConflictDetector.GiveWayStop` finds the give-way point: for each such node the traffic has still to clear (`UnclearedCrossings`), along the held aircraft's route the first place where its centre or its nose comes too close to the traffic's route edges into and out of that node; the nearest of those is the stop.

AI Ground judges a conditional taxi by the same geometry on a route not yet assigned (`GroundConflictDetector.GiveWayCandidate.cs`). It also asks that the traffic clears each judged node before its next stop by itself (`ClearsGiveWayWhereItStops`), and that the waiting aircraft leaves room along the rest of the traffic's route (`LeavesRoomStoppedAt`).

**Release** (`FlightPhysics.UpdateGiveWayResume`, `JudgeGiveWay`, `UpdateSharedNodeGiveWay`): while the two remaining routes share such a node, the hold lasts until the traffic's tail is past the node by the held aircraft's half-span plus `WingtipBufferFt` (25 ft), the traffic's route no longer passes it, or the traffic is airborne or gone. A merge, where both routes leave the node the same way, is no exception: in-trail spacing takes over only once the tail has cleared the node. While the routes share a node the 300 s safety timeout and the stationary-target bypass (`GiveWayConstants`) do not release the hold. A mutual give-way releases the lower callsign at once, unless the higher callsign is itself already in the junction.

Traffic whose route runs head-on along the held route, ahead of the held aircraft or behind, is decided by the head-on half of `GroundConflictDetector.GiveWayRouteVerdictOf` (`GiveWayRoutes.HeadOnJunction`), final either way: a crossing the traffic has still to clear holds first, then the head-on is decided at the from-node of the held aircraft's current edge when the traffic comes down that edge toward it, else at the first node of the held route its route shares (the start node included while the held aircraft occupies it).

Head-on with no crossing needs no side entry for this to hold the aircraft until the traffic's tail has cleared that node. A shared node the traffic has cleared farther along the held route releases nothing while it is short of that first one.

When either aircraft drives no route, nothing shows the traffic has passed: neither the geometry, the safety timeout nor the stationary bypass releases the hold, and the traffic's speed never does. It lasts until the traffic is gone or airborne, the controller releases it, a TAXI replaces it, or both routes exist and decide it. A mutual give-way still breaks its stalemate by the stationary bypass's lower-callsign tie-break.

Only when both routes exist and neither cross nor run head-on is the release the bearing/heading geometry of `IsGiveWayMet` with the safety timeout and stationary bypass. A normal release is silent; the Debug log names each kept and released reason.

**Stopped traffic** (`FlightPhysics.IsHeldForStoppedTraffic`, said from `TaxiingPhase`): on a hold that routes meeting ahead or a missing route keeps, once the traffic has stood still for `GiveWayConstants.TargetStationaryThresholdSeconds` (its own `StationarySeconds`), the pilot keeps holding and says, once while the traffic stands, "holding for {callsign}, it appears stopped, request instructions", routed like other sim-initiated reports (`PilotResponder.RouteByTunedPosition`).

The latch, `AircraftGroundOps.GiveWayStoppedTrafficReported`, belongs to the GIVEWAY directive: a new GIVEWAY, a TAXI or any other clearing of the hold drops it, and a snapshot carries it.

The call opens a `GiveWayStopped` pilot request (`Pilot/StoppedGiveWayRequest`). `CloseWhenMoot`, run after the give-way release, closes it once that hold is gone or its traffic no longer stands still. In the second case the latch is cleared too, so the pilot may call again under the same GIVEWAY. AI Ground answers the request ([controller-ai/core.md](controller-ai/core.md#core-and-host)).

**Deferred form** (`GIVEWAY X TAXI …`, `SimulationEngine.IsGiveWayDeferredMet`): the aircraft waits in place with no route installed. Each judgement previews the route the TAXI would build (`PreviewDeferredTaxiRoute`, resolved under the fire path's switches, nothing installed, logged at Debug) and asks `GiveWayRouteVerdictOf` with it as the held route; the verdict is final over the geometry, whatever the heading difference.

A TAXI anywhere in the first block counts (`RWY 28L, TAXI …`). The payload is read as it will fire (`CommandDispatcher.DeferredPayloadAsFired`), so a chained `; CROSS 28R` is judged folded into the TAXI. For a TAXI the geometry decides only when the route decides nothing or does not build.

A `GiveWay` block queued behind a TAXI is judged on the route being driven. These forms have no safety timeout, so stopped traffic keeps the deferral until a fresh TAXI clears it. Once released the TAXI fires and the aircraft moves up; the direct appended form `TAXI … GIVEWAY X` installs the route at once and taxis up to the give-way point under the hold.

A deferred `PUSH`, `PUSHF`, `PUSHP` or `FOLLOWG` in the first block, with no TAXI route deciding, is judged on the path it would drive (`IsDeferredPathClearOf`), by the same `GiveWayRouteVerdictOf` rule: it releases once the traffic has passed that path along its own route, and the heading test does not release it while the path builds.

The path (`PreviewDeferredHeldPath`, nothing installed) is the ground-graph route from the tow's start node to where the push would end (`GroundCommandHandler.PreviewPushPath`), or for `FOLLOWG` the route to join its lead's path (`FollowRoutePlanner.PlanForCommand`, `Joinable.PathToMerge`). These are judged once a second, on the first physics sub-tick.

Traffic whose route never meets the path releases at once. Traffic driving no route (parked, holding, pushing) that the path gives no verdict on keeps the deferral waiting. `FOLLOWG` also waits while its lead has no path to join yet (`WaitForLead`) or the follower stands ahead of the lead (`FollowerAhead`).

The heading test (the bearing/heading geometry) decides, and only while the traffic drives a route, when there is no ground layout, the push would be refused, or `FOLLOWG` has no taxi path to its lead's path (`NoPath`) or no lead on the ground. Any other payload (`PUSHM` included) is left to the geometry.

A path that does not build is logged at Debug: left to the geometry, or waiting on the lead.

The centre is too close within `RequiredLateralClearanceFt` (both half-spans plus `GroundOutlineSweep.WingtipBufferFt`, category spans from `AircraftFootprint.ResolveWingspanFt` when the FAA database has no wingspan). The nose (half a fuselage ahead, `AircraftLength.ResolveFt`) is too close within the traffic's half-span plus `WingtipBufferFt`. The nose rule is what holds a long type back: on the centre rule alone a B753's nose ends inside the crossing wingtip path.

`TaxiingPhase.HeldSpeedKts` keeps the held aircraft taxiing toward the nearer of that point and the next node where a held arrival stops (an uncleared holding-position bar, or a cleared one whose painted stop is still ahead, measured to that painted stop; or the route's end). A cleared bar already behind the nose is skipped and its node is a pass-through, so a GIVEWAY issued between a cleared runway bar's hold line and the runway carries the aircraft across.

`CrossingRunwayPhase` ignores a GIVEWAY for the rest of a crossing (AIM 4-3-21.a/b: no stopping on the runway, clear only past the far marking), and the give-way applies once `TaxiingPhase` takes over beyond it.

So does the landing runway: a GIVEWAY given on the rollout or exit (once a TAXI stored a route, [landing-and-runway-exit.md](landing-and-runway-exit.md) § TAXI on the rollout) is pending while `LandingPhase` or `RunwayExitPhase` is current (`AircraftState.HasGiveWayPendingOnLandingRunway`). It sets no give-way stop, is not aged by `FlightPhysics.UpdateGiveWayResume`, and the hold is kept for `TaxiingPhase`. `StuckAircraftRule` does not treat it as an ordered stop, so an arrival that stops on its exit under one is still flagged stuck.

A HOLD mid-crossing brakes onto the near marking when it fits, else stops on the runway (piston and helicopter at 4.5 kt/s, jet and turboprop at the taxi rate); the braking is the crossing phase's own ([ground/navigator.md](ground/navigator.md) § Inputs and outputs, The hold contract), not this detector's.

Unlike the follower at a bar, a GIVEWAY never stops dead for its give-way point: where not even the firm rate makes the point, or the aircraft is already inside the clearance, it brakes at the firm rate and stops where that takes it.

Near an uncleared runway bar the bar's cap overrides that: a GIVEWAY inside its stopping distance of the bar's painted stop takes the firm rate and, when not even that makes the line, the last-resort dead stop short of the marking ([ground/navigator.md](ground/navigator.md) § Stopping at an uncleared bar).

A runway crosser (an aircraft in `CrossingRunwayPhase`) takes no slowdown behind traffic: the trail match, the proximity trail and the convergence slowdown give it the **crossing stop curve** instead. It keeps its speed until the stop ring ahead of it is inside its own taxi-rate stopping distance, even beyond the trail band (always the ring plus 100 ft), so a committed crosser looks ahead as far as that stopping distance.

It then brakes onto the ring along a curve (`CrossingStopCurveKts`) that counts the **closure**, the travel of the obstacle toward the crosser while the crosser stops (`ClosureOf`: an obstacle at rest or opening adds none, a closing one adds its travel, and one braking to a stop no further than its own stop, projected onto the line to the crosser). The reasons logged are "crossing stop curve" and "convergence crossing stop curve", and the closing diagnostic reads "{dist}ft, {room}ft to the stop ring, crossing a runway, stop curve=…". The stops themselves (the ring, a hold) still apply.

An obstacle brakes to a stop when it publishes a decel rate with a target speed at or below zero, at that rate, or when the detector braked it last pass, at its published decel rate or else its category's taxi brake rate, the rate physics slows it at. One slowing to a positive target speed keeps moving, so its travel is not capped. The cap is its stopping distance along its own heading times the cosine of the angle between that heading and the line to the crosser.

The **needed rate** is the one the stop needs over the whole room (`NeededStopRate`), no softer than the taxi rate and no harder than the firm rate, so it is firm only when the closure needs it. A switch between the two rates would lift the curve above the ground speed on the pass the taxi-rate stop stopped fitting, and release a crosser the curve was holding.

While the crosser is still in its crossing with its tail short of the far holding-position marking (AIM 4-3-21.b: clear only once all of it is past the marking) and the obstacle is closing, a binding curve is held no lower than the **tail-clear floor** (`TailClearFloorKts`): the stop curve onto that point, at the taxi rate when a taxi-rate stop fits there and the firm rate otherwise.

The floor yields to the firm-rate closing curve, so a crosser that cannot make the marking even at the firm rate stops on the runway along that one, and it never raises a stop or the ground speed.

A crosser the curve bound keeps the curve once its crossing completes behind the traffic: `AircraftGroundOps.CrossingStopCurveCarry` is set by every pass the curve limits it and read and cleared at the start of the next, which gives the aircraft the curve again (`HasCrossingStopCurve`) instead of a trail match or a one-pass stop. The carry lapses the first pass the curve does not limit it. `BrakedByDetectorLastPass` (the pass's limit was below the aircraft's ground speed) makes the next pass count an aircraft closing on a stopping one as braking, its travel capped at its own stop, since physics has by then clamped its speed to the limit.

When the curve is at or above the ground speed, a crosser it bound last pass is **held at its ground speed**, which carries the curve on, until released. The release is either of: the obstacle is opening and the taxi-rate curve with the current closure no longer binds; or the room passes the taxi-rate stop from the ground speed, plus the travel the curve counted when it bound (the largest, capped by braking traffic's own stop, kept in `CrossingStopCurveBoundClosureTravelFt` and zeroed at the end of the pass the carry lapses), plus one pass at the ground speed and the current closure (`CrossingStopCurveReleases`). A crosser the curve did not bind keeps the speed the crossing is flying.

Every non-zero limit whose producer knows its room is floored at the speed the aircraft can still brake down from over one 0.25 s detector pass, since physics applies the limit at once ([ground/navigator.md](ground/navigator.md) § Ground conflict detection / mutual proximity-stop deadlock).

A crosser yields to a runway aircraft across the whole trail band (`ResolveCrossing` rule 1: the lower-ranked aircraft of the pair yields to the higher, see below).

**Runway rank.** `BuildEntries` ranks every aircraft once per pass (`ComputeRank`, held in a thread-static map beside the tug continuations; outside a pass the phase alone ranks, `FloorRank`), against the pass layout's runways: a runway user (taking off, landing, rolling out, lined up or lining up with its main gear over its own runway's strict pavement: `OccupiesSurface`) outranks a vacating aircraft, which outranks the rest (7110.65 3-1-3; AIM 4-3-21.a). Rule 1 and `WouldDeadlock` read the rank, so the lower-ranked aircraft yields. A runway user always binds the yielder ("yield to runway aircraft"). A moving vacating aircraft keeps right of way, except over traffic in its path or traffic its crossing stop curve is braking it for (see "In the vacater's path" below): a taxiing aircraft yields with limit reason "yield to aircraft vacating the runway" (`DebugSink`: `[Crossing] <cs> vacating runway → <cs> yields`). A held (stopped) vacating aircraft has it only against traffic coming head-on into its way out (ahead along its heading, inside the in-path corridor, closing: `RuleOneBinds`, `TryYieldByRank`); every other taxiing aircraft gets the normal closing check, passing when clear, braking to the stop ring, or stopping at its own bar.

- **Vacating** is `RunwayOccupancy.IsVacating`: on the ground, leaving a runway of the layout (an exit or the hold after it, a `ClearRunwayPhase` pull-forward, only of the runway it is clearing (`RunwayNodeId`), a hold-short with its tail over the runway, a crossing of the runway once its main gear is over the strict pavement or on the far side (the crossing is recognised by its runway id, even when its target node is not a hold bar: `CrossingTargetOf`), else facing away from the centreline) with its tail still over the strict paved half-width or more than `HoldLineFoulToleranceFt` inside the holding position marking. Moving or stopped, it keeps vacating until the tail is out. A LAHSO hold (`RunwayHoldingPhase`) and a stop inside the holding distance after an exit (`HoldingAfterExitPhase.StoppedInsideHoldingDistance`) are vacating by phase, never runway users; a generic hold in position with its main gear over any runway's strict pavement is vacating too.
- **In the vacater's path:** for a moving vacating aircraft, a yielder ahead of it (less than 90° off its nose, lateral offset within half the two spans plus 25 ft: `LiesInPath`) does not take the yield (for a held one the same corridor is what binds the yield). Nor does a vacater whose crossing stop curve braked it in the last pass (`_crossingStopCurveCarried`, the curve's own carry): it is already slowing, so Rule 1 leaves it the normal closing check against every other aircraft (the carry is per aircraft, not per pair) rather than handing it right of way and dropping the curve. Either way the pair gets the normal closing treatment, so the vacating aircraft keeps its own closing check (AIM 4-3-21.b lets it protrude, not collide). The direction is the phase's, else the heading.
- **Closing skip:** `ComputeClosingLimit` skips an off-runway, stopped obstacle only for a runway user, never for a vacating mover, whose path leads off the runway.
- **Cost:** `IsVacating` first rules out a runway the tail cannot reach (`TailCanBeInside`, a flat-plane prefilter on a per-layout cached `RunwayReach`). `World.GroundConflict` took about 0.08 ms per sub-tick on the AMX669 SFO replay.

An aircraft cleared across a runway is not held at the **near line** for a blocked far side: it crosses regardless ([ground/navigator.md](ground/navigator.md) § Relationship to sibling ground phases). The detector's stop curve takes over only inside `CrossingRunwayPhase`, which stops it behind the traffic and, when that is on the runway, warns the controller.


With no route on either side, or no node shared with the traffic's route that the traffic has still to clear, a GIVEWAY stops where it is, as HOLD does; the Debug log names which.

The same shared-node search feeds the client's meeting points. Once a second `GroundConflictDetector.MeetCandidates` lists the on-ground aircraft driving a route and `MeetPointsOf` returns, per aircraft, one `GroundMeetPointDto` (callsign, node id, position) for each other aircraft at the same airport whose route shares a junction with its own, the `FindSharedUpcomingNode` junction. There is no ETA test and no ruling on who gives way; pairs whose current-segment from-nodes are over 3,000 ft apart are skipped. The result is stored as `AircraftSituationState.MeetPoints` and sent as `meetPoints` ([training-hub-contract.md](training-hub-contract.md)). The Give way preview draws this server point and never intersects routes on the client.

A `FOLLOWG` follower gives way to its lead short of the merge by the same clearance walk, through the overload `GiveWayStop(held, heldRoute, leadTrack, lead, out reason)`. It takes the follower's route to the merge and the lead's path edges into and out of the merge node instead of searching for a shared node: the merge is where that route ends (`heldRoute.Segments[^1].ToNodeId`). It returns no stop point when the route has no segment left, or when the merge lies beyond the look-ahead, the reason saying which.

`FollowingPhase.GiveWayCap` calls it each tick the follow is giving way, with the follow route's part up to the merge (its cursor kept at the follow route's) and the lead's edge into the merge plus its first edge out.

The follower brakes onto that stop on the `GroundStopBraking` curve, and stops dead where it is when not even the firm rate makes it. The give-way ends once the follower is past the merge, or the lead's tail is past the merge with the follow gap at least the stop gap ([ground/navigator.md](ground/navigator.md) § FOLLOWG: driving the follow route).

### Occupying vs fouling a runway — `RunwayOccupancy`

`Simulation/RunwayOccupancy.cs` answers "is this runway in use, and by whom" for the controller-side consumers. `RunwayOccupancy.Classify(ac, runway, layout)` gives a `RunwayUseKind` or null; `OccupiesSurface` is true for `Departing`, `Landing` and `OnSurface` only.

`RunwayUseKind.Fouling` is an aircraft on the ground off the pavement with a body part past the runway's holding position marking (AIM 2-3-5.a.1). It is not an occupant: `OccupiesSurface` is false for it, and consumers opt in through `RunwayOccupancy.FoulsRunway`.

Only a phase-driven aircraft with a ground layout can foul, and only at the bars of the runway's own airport. Each body part (`AircraftBody`: nose, tail, wingtips from the type's length and span) is judged against the line of the nearest bar of the runway on the aircraft's side of the centreline (`RunwayHoldBars.NearestSameSideBar`), within `HoldLineFootprint.MarkedBarReachFt` of that bar along the runway. How far past the line a part lies is `RunwayHoldBars.DepthPastMarkingFt`: the painted line extended while the main gear is on the bar's stub (with a floor at the runway half-width plus `LateralSlackFt`), the standoff line when it is off the stub (docs/runway-fouling.md, "The marking is a painted segment").

- **Which part:** the facing rule. The nose when approaching the runway, the tail when leaving it, every part when it faces neither way (along the runway, turning about, passing a runway end). The phase overrides: a `HoldingShortPhase` at this runway's bar judges the nose, a `RunwayExitPhase` or `HoldingAfterExitPhase` on this runway judges the tail. A wingtip of a correct hold on an angled stub is not judged.
- **Tolerance:** a part counts as past only when more than `HoldLineFoulToleranceFt` (5 ft) beyond the line, so a nose stopped at the marking (within `SetBackStopMarginFt`) does not foul.
- **Approaching:** it fouls with a part past the line unless it is cleared past the marking: a cleared hold-short at a same-side bar of this runway within 200 ft along the runway on its route (a crossing, line-up or takeoff clearance), or a phase that crosses or leaves this runway.
- **Leaving or cleared, and moving:** not a fouler. It fouls only when stopped (`StoppedGroundSpeedKts`) or restricted short of the marking (`IsRestrictedShortOfTheMarking`): a HOLD or GIVEWAY in effect, a hold-short, a ground-conflict yield, or a taxi route that stops it with a judged part still past the line.

Consumers:

| Consumer | Reads a fouler as |
|---|---|
| `RunwaySafetyAdvisor` | A warning at every airport, SFO included: the landing/option side (7110.65 3-10-3.a; AIM 2-3-5.a.1) and the takeoff side (3-9-6). It is the only warning a fouler draws, a held one included. |
| `OccupiedRunwayGoAround` | A blocker only with a part on the runway pavement: an occupant with every part past the runway edge is clear, whatever stops or holds it short of its hold line. A fixed-wing crosser (`Crossing` or `Fouling`) is judged by its tail passing the far runway edge before the threshold: one that will stop with a part on the pavement (stopped, held or yielding, commanded to a stop, or routed to stop there) blocks outright, a moving one only its projection keeps on the pavement is watched (`BlockingOccupant.IsProjected`) and commits at `ProjectedOccupantCommitAglFt` (100 ft AGL) or on the last tick before the threshold. A moving landing leader (in its flare or rolling out) and a rolling or airborne departure (not a rejected takeoff or a rotorcraft) are watched the same way. A leader turning off on an unrestricted exit and a departure rolling or airborne on an intersecting runway (3-10-4.a.1) are judged by their tail passing the far edge before the threshold, as a crosser is. A stopped occupant never projects clear. |
| `RejectedTakeoff` | A blocker only when a body part lies over the strict paved half-width (no lateral slack): `RunwayOccupancy.AnyPartOverStrictPavement`, the same any-body-part test the runway rank uses. |
| `SoloTrainingEvaluator` | A runway user like one on the surface or crossing: a Safety "Runway not clear" finding when it is ahead of a departure's roll start or a landing's threshold crossing. A line-up not yet over the strict pavement is a fouler once any part is past the marking, moving or stopped (`AnyPartPastTheHoldLine`). A crossing or fouler beyond a LAHSO arrival's hold-short point, and under a restricted low approach (500 ft AGL or more) all but a lined-up, holding or rejecting aircraft, do not score. See [solo-training-evaluation.md](solo-training-evaluation.md). |
| `PositionJurisdiction`, `RunwayCrossingGate` | Nothing: a fouler is not on the runway, so it is left out of controller-AI jurisdiction and does not close a crossing. |

A fouler gets no runway priority from its phase (`GroundConflictDetector.IsOnRunwayByPhase` reads `ClassifyByPhase`); a leaving one ranks above taxiing traffic only while `RunwayOccupancy.IsVacating` holds (Runway rank, above).

---

## ATPA in-trail sequencing — `AtpaProcessor` + `AtpaVolumeGeometry`

ATPA (Automated Terminal Proximity Alert) advises the controller when an arrival is closer than the required wake/radar
separation behind the aircraft ahead in the same approach volume. `AtpaProcessor.Process` (`AtpaProcessor.cs:25`)
returns a `Dictionary<callsign, AtpaResult>` cached per wall-tick on `TrainingRoom.AtpaResults` by the server's
`AtpaEvaluator`, consumed by `CrcBroadcastService` (STARS datablock cone, `StarsTrackDto` keys 30–34) and by the
training hub's `AtpaResultsChanged` broadcast (YAAT's own Radar view cone + in-trail line, see
[radar-tools.md](radar-tools.md#atpa-cones)). `AtpaResult.LeadCallsign` strips the CRC `CALLSIGN` prefix
(`AtpaProcessor.TrackIdPrefix`) from `TargetTrackId` for the training-hub side.

### Exclusive single-volume association

ATPA in-trail monitoring is strictly **per final approach course** (7110.65 §5-9-5/§5-9-6: in-trail separation
applies to "the same final approach course"; *different*-final pairs get a separate diagonal standard). So `Process`
runs in **two phases**: an aircraft is associated to **exactly one** volume, then paired only within it. This
matters where adapted volumes physically overlap — closely-spaced or convergent finals (KOAK 30 vs 28R are only
~18° apart, and the OAK 30 volume's 90° `MaximumHeadingDeviation` + 3 nm half-width reach across the 28R final).
Without exclusive association an aircraft falls inside both boxes and gets coned in-trail against traffic on the
*other* runway — the wrong separation standard for that pair.

**Active-volume filter (first).** `Process` first drops **disabled** volumes via `AtpaVolumeGeometry.IsActiveVolume`.
vNAS disables a volume by repointing its `airportId` at an unrelated airport (e.g. the SFO side-by volumes set to
`OVE`) while leaving the threshold at the real runway, so a volume with a **non-empty** `airportId` that resolves no
runway end within 0.5 nm of its threshold is treated as inactive and never captures traffic or competes in best-fit.
A volume with no `airportId` (legacy/synthetic) or any volume when the nav DB is unavailable stays active.

**Phase 1 — membership.** For each aircraft, every active volume it passes the **four candidate filters** below is a
candidate; it is assigned to the single **best-fit** one. The fit score (`AtpaProcessor.FitScore`, lower = better)
sums **heading deviation** (normalized to the 30° established tolerance) and absolute **cross-track distance** to the
centerline (normalized to a **fixed** `CrossTrackFitReferenceNm` ≈ 1 nm — *not* the volume's own half-width, which
would discount a geometrically wide volume and could pull a track nearest its own centerline into a wider neighbor on
closely-spaced parallels). Both terms are required: heading-deviation alone degenerates for true parallels (28L/28R
share a course), cross-track alone can misjudge convergent finals. On a geometric tie (within `FitTieEpsilon`), the
**scratchpad runway** breaks it — `ScratchpadMatchesVolumeRunway` parses a runway from `Stars.Scratchpad1` (tolerant
suffix match: the lossy scenario `I8R` matches canonical `28R`, `7L` matches `17L`) against
`AtpaVolumeGeometry.VolumeRunwayDesignator`; an empty/unparseable scratchpad just doesn't fire, leaving association to
geometry. Final tie-break is input order, for determinism. Re-association is recomputed statelessly each broadcast
(no hysteresis): an established track sits at `cross ≈ 0` on its own centerline, anchoring its own-volume score near
zero, so the assignment is stable without persisted state.

The four candidate filters:

1. **`AtpaVolumeGeometry.IsInside`** — a threshold-anchored rectangle that extends **OUTBOUND** from the threshold
   (the reciprocal of the approach course — aircraft established on the final sit behind the threshold relative to the
   landing direction; projecting along the course instead excludes every real arrival): altitude between `Floor` and
   `Ceiling` (**feet MSL**, compared against the aircraft's altitude directly — see footgun), ground track within `MaximumHeadingDeviation` of the volume's true
   approach course, along-track 0..`Length` nm out the final, cross-track within `WidthLeft`/`WidthRight` (**in feet**).
   The true approach course comes from **`VolumeTrueHeadingDeg`**, which resolves the actual runway true heading from the
   configured threshold (the config's `magneticHeading` is rounded to the runway designator, so declination-converting it
   would rotate the volume off closely-spaced parallels and pull the neighboring runway's traffic in); it falls back to
   the configured heading as true when no runway matches.
2. **`IsExcludedByTcp`** (`AtpaProcessor.cs:174`) — drops aircraft whose track owner's `{Subset}{SectorId}` TCP code
   matches one of the volume's `ExcludedTcpIds`. The excluded ULIDs are resolved to codes via the same ULID→`{Subset}{SectorId}`
   map (`BuildTcpCodeMap`) used for the monitor/alert cones, then compared against the owner's code.
3. **`ClassifyScratchpad`** — matches `Stars.Scratchpad1`/`Scratchpad2` (selected by the config's `ScratchPadNumber`
   of `"One"`/`"Two"`) against a configured `Entry`, returning the rule's `Type`. **`Exclude`** drops the track from the
   volume entirely (candidate filter — `continue`); **`Ineligible`** keeps it in the chain as a valid lead/reference for
   the track behind it but flags it `SubjectEligible = false` so `PairVolume` emits no cone *for* it. Any non-`Ineligible`
   type is treated as the stricter `Exclude`. An ineligible track interleaved between two arrivals therefore anchors the
   trailing aircraft's cone at the *nearer* (ineligible) lead, not the next eligible one beyond it.
4. **`IsEstablishedOnApproach`** (`AtpaVolumeGeometry.cs:77`) — airborne, `VerticalSpeed ≤ 100 fpm` (`MaxVerticalSpeedFpm`),
   and track within ±30° (`ApproachHeadingTolerance`) of the volume heading. Filters out departures, overflights, and
   vectored traffic that merely pass through the box.

### Sort, pair, and required separation

**Phase 2 — pairing.** `PairVolume` takes only the aircraft *assigned* to that volume in Phase 1, sorted ascending by
along-track distance from threshold (lead at index 0). Each follower (`i ≥ 1`) is paired with the aircraft immediately
ahead (`i-1`). Actual separation is the slant `DistanceNm`; required separation comes from `ComputeRequiredSeparation`:

- The radar floor is **2.5 nm** when `TwoPointFiveApproachEnabled` **and** the follower's along-final distance from
  the threshold is within `TwoPointFiveApproachDistance` nm (vNAS "Reduced Separation Final Approach Distance", ~10);
  outside that distance — or when reduced separation is off — the floor is **3.0 nm**. `TwoPointFiveApproachDistance`
  defaults to 0 in older configs that omit it, so reduced separation simply doesn't apply there.
- The wake (CWT) minimum still binds on top via `max(floor, wake)` — a matrix keyed on the **lead** and **follower**
  weight classes (derived from CWT, falling back to `AircraftCategory`):

| Lead \ Follower | Super | Heavy | Large | Small |
|---|---|---|---|---|
| **Super** | 6.0 | 6.0 | 7.0 | 8.0 |
| **Heavy** | — | 4.0 | 5.0 | 6.0 |
| **Large / smaller** | 3.0 | 3.0 | 3.0 | 3.0 |

**Cone state** (`AtpaConeState`, set by `DetermineConeState`) is the live advisory level, mapped by `DtoConverter` to the
STARS track's `TpaType` (Key 30 / `RemoteTpaType`), which is what CRC actually switches on to draw the cone: **Monitor**
when spacing is healthy, **Warning** (caution/yellow) when a loss is predicted within 45 s, **Alert** (orange) when
already lost or predicted within 24 s. The two **static** adaptation lists tell CRC which positions may see each cone:
`AtpaMonitorTcps` = the volume's `AlertAndMonitor` TCPs; `AtpaAlertTcps` = its `Alert` **and** `AlertAndMonitor` TCPs
(the vNAS `AtpaConeType` enum is `{ Alert, AlertAndMonitor }` — not `Monitor`). Each follower's result is keyed by
callsign; because Phase 1 association is exclusive, an aircraft is paired in at most one volume — real STARS shows only
one ATPA pairing per aircraft.

---

## Visual acquisition — `VisualDetection` + `VisualAcquisition`

`VisualDetection` decides whether a pilot can see the field or another aircraft, per FAA 7110.65 §7-4-3 / §7-4-4 and AIM
§5-4-23 / §4-4-15 (citations are in the source). `VisualAcquisition` is the thin wrapper that bundles the METAR /
elevation / bank-angle inputs so every caller feeds identical inputs. Weather sourcing differs by target: **airport**
(RFIS) acquisition uses the destination's METAR (the destination field is the thing being looked at); **traffic** (RTIS)
acquisition uses the air mass at the ownship's position — `WeatherProfile.GetWeatherNearPosition` resolves the nearest
reporting station within `MetarInterpolator.MaxInterpolationRangeNm` (50 nm), and that station's field elevation is the
AGL→MSL datum for its cloud bases. **All four traffic paths share the ownship-nearest sourcing** via the
`VisualAcquisition` wrappers: the RTIS command first-check, `PilotObservationUpdater` (per-tick re-check),
`AirborneFollowHelper.CheckLeadLifecycle` (follow lifecycle, physics sub-tick), and
`SimulationEngine.TickVisualDetection`'s traffic branch (per-second acquire/maintain). Destination METAR is
field-only — a destination-sourced traffic check would judge the same follower against two different cloud decks /
visibilities in the same tick as the lifecycle check (#344's lost→regained transmission flap). An overflight with no
destination (or a departure bound far away) therefore still gets local-weather gating; with no station within range the
air mass is unknown and acquisition falls back to clear-sky behavior.

Every attempt returns a `VisualAcquisitionResult` carrying `Acquired`, a `VisualAcquisitionFailure` reason, the computed
`DistanceNm`, the `MaxRangeNm` used, and (for ceiling failures) the binding BKN/OVC `CloudLayer` so messages can name it.

### Initial acquisition vs maintained contact

This split is the central design point and the source of a footgun:

- **Initial acquisition** (`TryAcquireAirport` / `TryAcquireAirportForRunway` / `TryAcquireTraffic`) runs the **full
  ordered ladder** of checks and is called with the live `BankAngle`.
- **Maintained contact** (`TryMaintainAirportContact` / `TryMaintainTrafficContact`) runs **weather-only** — the Class A
  floor (airport only), the obscuring BKN/OVC layer, and a **flight-visibility collapse**: when METAR visibility is
  reported below the censored 10 SM maximum and the distance to the target exceeds `visibility × 0.869 × 1.25` nm
  (`MaintainVisibilityToleranceFactor` — a stateless tracking credit that suppresses threshold chatter, since one tick
  of boundary noise irreversibly cancels a follow), contact is genuinely lost per AIM §5-5-11.a.3's "at all times"
  obligation (fog/haze is weather, not finding-geometry). It **deliberately skips the target-finding geometry**
  (`BehindOwnship` / `AirportBehind`, `OppositeSideOfRunway`, `OccludedByBank`, the type-based traffic detection range, and the airport
  horizon/conspicuity caps). The server calls the airport variant once `Approach.HasReportedFieldInSight` is true, and
  the traffic variant once `Approach.HasReportedTrafficInSight` is true. Rationale: the airport reference point is a
  single lat/lon proxy for a multi-acre polygon; at threshold crossing the ARP falls behind the nose, and a geometric
  check would falsely report "lost sight of the field" while the runway is directly under the cockpit. Likewise a lead
  that merely opens the gap is *increasing* separation — never the follower's cue to break off (AIM §5-5-12.a.2).
  The airport visibility distance is measured to the **assigned runway threshold** when known (else the ARP): at a
  sprawling field the ARP can sit beyond a collapsed visibility range while the landing runway is right off the nose.
  The airport maintain threshold is the same `AirportVisibilityRangeNm` envelope the acquisition path uses, times the
  ×1.25 credit — see "The visibility envelope" below.

### Lost-visual-reference consequence — `VisualApproachHelper` (issue #343)

AIM §5-5-11.a.3 is a disjunction: a pilot on a visual approach must at all times have EITHER the airport OR the
preceding aircraft in sight. The detectors above only flip the two in-sight flags; the *consequence* is owned by a
single engine, `Phases/Tower/VisualApproachHelper`, fed from three sites: `CheckLeadLifecycle` (follow lifecycle,
physics sub-tick), `TickVisualDetection`'s field- and traffic-maintain loss branches, and a per-second backstop at the
end of each `TickVisualDetection` iteration (catches "nothing in sight with no loss event this tick", e.g. the lead
landed while the field was never reported — after the field re-acquisition attempt got its chance). The matrix:

- **Lost the lead, field held** — a separation-responsibility handback, not a termination (7110.65 §7-4-3.c.3): the
  follow clears with **no leg freeze** (the clearance authorizes proceeding to the airport), the pilot transmits
  "lost sight of the traffic, field in sight", and a `PendingWarnings` line tells the instructor radar separation must
  be reassumed. Solo separation scoring re-arms automatically (`SoloTrainingEvaluator.IsCoveredByVisualFollow`).
  Non-visual follows (VFR pattern FOLLOW) keep the historical `CancelFollowHoldingLeg` freeze.
- **Lost the field, lead held** — legal steady state (§7-4-3.c.2 NOTE: a follower never needed the field report).
  Silent on frequency; log only.
- **Lost everything** — the visual is no longer legal and **ends**. Committed (Final/Landing/HelicopterLanding/
  LowApproach/Base at/below 1000 ft AGL — `CommittedAglFt`; Base counts because its level-off heading points across
  the final approach course) → go-around via `GoAroundHelper.Trigger` with the reason SPOKEN (AIM §5-5-5.a.2).
  Otherwise → level off at the nearest 100 ft, hold present heading AND present speed (releasing the speed target
  would auto-accelerate a jet back toward 250 in the terminal area), transmit "unable the visual … request vectors"
  (AIM §5-5-11.a.5 — the pilot advises and asks; pilots don't know the MVA, so no self-initiated climb), register the
  transmission as a pending Approach request (suppresses the proactive "request approach assignment" nag and arms the
  standard unanswered-request follow-up) and become a plain vectored IFR target. Both paths run `VoidVisualApproach`:
  `ActiveApproach`, the issued `LandingClearance` AND the pre-armed `Pattern.PendingLandingClearance` nulled, both
  flags and the follow cleared, pending acquisition observations dropped — so a weather flicker cannot silently
  resurrect an approach the controller believes is dead. The runway identity (`AssignedRunway` and
  `Procedure.DestinationRunway`) is kept — the controller usually re-clears the same runway. A fresh CVA re-arms
  everything.

Supporting invariants:

- **CVA preserves its gating basis.** `TryClearedVisualApproach` restores the in-sight flag(s) the acquisition gate
  consumed after `ClearExistingPhases` wipes the traffic flag (the field flag survives it). Without this a FOLLOW CVA
  would open with nothing in sight and the backstop would end it immediately; it also removes the post-CVA re-report
  chatter.
- **Any go-around off a visual voids the clearance** (`InstallGoAroundPhases`), covering the manual `GA` command and
  the spacing break-off, not just the lost-reference path.
- **A lost reference goes around only with its reason on.** Close in (about 1,000 ft above the field or lower), losing the traffic with the field not in sight goes around under **Traffic spacing**, losing the field with the traffic not in sight under **Approach quality**, and both lost at once under either. With the reason off the pilot still makes the loss report (the lost-sight call and, for an IFR follower, the "visual separation terminated" warning, or the field-loss report) and keeps the approach; `AircraftApproachState.SuppressedVisualLoss` remembers the reason so it goes around once the reason is turned back on.
- **Losing sight consumes the traffic report; a command-driven follow cancel does not.** `HandleTrafficContactLost`
  and `VoidVisualApproach` clear `HasReportedTrafficInSight`; `ClearFollowState` deliberately leaves it alone — the
  dispatcher's generic phase-clear runs before every phase-clearing command including `FOLLOW` itself, whose bare form
  gates on the report, and a vectored-off follower still sees the traffic it called.
- **Every phase that can host a follow watches the lead.** `ApproachNavigationPhase` and `InterceptCoursePhase` now
  call `CheckLeadLifecycle` like the pattern phases and `FinalApproachPhase` do; all call sites bail out of the
  current tick when it fires, because a cancel can now replace or clear the phase list mid-tick.
- **CVA weather gates** (7110.65 §7-4-3.b / AIM §5-5-11.b.1): with a reported METAR, CVA rejects below 1000 ft
  ceiling / 3 SM, and the wide-angle pattern-entry geometry additionally requires ceiling ≥ 2500 ft AGL so the 2000 ft
  IFR downwind isn't authored inside the deck (which would trip the lost-reference consequence immediately). No METAR →
  allowed (§7-4-3.c weather-not-available). `CVAF` bypasses both.

### The airport-acquisition ladder — `TryAcquireAirportCore`

Computed range first: `maxRange = min(horizon, airportSizeCap, AirportVisibilityRangeNm)` where
`horizon = 0.5 × 1.23 × √(altitudeAGL)` nm (geometric horizon scaled by `HorizonScaleFactor = 0.5` for haze/scan/FOV),
`airportSizeCap` from `VisualAcquisition.AirportSizeCapNm`, and `AirportVisibilityRangeNm` is the slant-range
visibility envelope, binding **only when reported below 10 SM** — `10SM` is the US METAR reporting maximum and means
"10 or more" (`UnrestrictedVisibilitySm`), so a clear-day METAR does not cap the range.

**The visibility envelope** (`AirportVisibilityRangeNm`, airport-only — issue #345):
`vis × 0.869 × 1.5 × max(1, AGL / 3000 ft)`. Surface METAR visibility is a surface-horizontal point statistic and a
systematically pessimistic estimate of the flight visibility toward a lit runway complex (AIM §7-1-15.b: prevailing
visibility is the value exceeded over only *half* the horizon circle — the paragraph's own example has one quadrant at
2 while the rest is 3; §7-1-15.c: the *lower* of two observations is used when tower and surface disagree) — the 1.5
credit absorbs that pessimism, bounded so the fully-immersed pilot never sees the field materially beyond required
flight visibility. The height ratio is a Koschmieder slab: sub-10SM visibility is definitionally a surface-based obscuration
(fog/haze/smoke) capped by the boundary layer (`ObscurationTopFt = 3000`), so above it the line of sight crosses
proportionally less of the murk. Result: a legally-clearable 1000/3 visual (7110.65 §7-4-3.b) is reachable —
~3.9 nm at/below 3000 AGL, ~6.5 nm at 5000, ~11.7 nm at 9000. The envelope is shared verbatim with the airport
maintain check (which multiplies the ×1.25 tracking credit on top), which **proves** acquire-then-immediately-lose
can never happen at any altitude; descent stability holds for normal 300–500 ft/nm gradients
(`Airport_AcquireRangeAlwaysInsideMaintainEnvelope` pins the invariant). **Traffic keeps the strict literal cap** —
point-target detection is contrast/resolution-limited and the extended-object slant relief does not transfer.

Then the ordered failure checks:

1. `InClassA` — altitude ≥ 18000 ft (no visual approaches in Class A, 7110.65 §7-2-1.a).
2. `AboveCeiling` — at/above any BKN/OVC layer (`FindBindingCeilingAbove`).
3. `AirportBehind` — bearing to the field more than 150° off the nose (`AirportViewLimitDeg`) while the aircraft is at least 1.5 NM from it horizontally (`AirportCloseInNm`). The FAA text puts no bearing limit on seeing the airport (AIM 5-4-23.a; 7110.65 7-4-3.a and .f), and a runway complex need not be foveated, so the airport's limit is far wider than the ±110° traffic gate and covers a downwind, abeam the numbers and a look back over the shoulder. Inside 1.5 NM the angle test is skipped: the pilot looks down at the field. Bank occlusion and range still apply there.
4. `OccludedByBank` — high-wing occlusion during a turn (see below).
5. `OutOfRange` — `distance > maxRange`.
6. `OppositeSideOfRunway` (runway variant only) — bearing from airport to aircraft more than ±120° off the runway's reciprocal, i.e. the aircraft would have to overfly the field to reach the approach end. Skipped inside `AirportCloseInNm`, where the aircraft is over or beside the field and that bearing says nothing about its side.

### The traffic-acquisition ladder — `TryAcquireTraffic`

No Class A gate (pilots can see traffic in Class A; only visual *separation* is prohibited). `maxRange` =
`WakeTurbulenceData.TrafficDetectionRangeNm(target)` clamped by visibility (again only when reported below the 10 SM
maximum). Checks in order: `MixedCeiling`
(`FindObstructingLayerBetween` — a BKN/OVC base strictly between the two altitudes, so one aircraft is above the deck
and the other below), `BehindOwnship` (±110° — the AIM §8-1-6.c.2 ±100° eyes-only arc plus a ~10° head-turn credit;
RTIS is an alerted search and the AIM's recommended scan starts "over the left shoulder" (§8-1-6.c.3), but a point
target must still be foveated, so its limit is far tighter than the airport's 150°), `OccludedByBank`, `OutOfRange`.
Level-flight wing occlusion in the 90–110° aft-of-abeam wedge is deliberately un-modeled (no high/low-wing attribute
exists; AIM §8-1-8.j.1's "lift a wing" maneuver is the real-world mitigation).

### Bank-angle occlusion — `IsOccludedByBank`

(`VisualDetection.cs:250`) Models the high wing blocking a target during a turn. No occlusion below 15° bank
(`MinBankForOcclusion`) or for targets within the ±10° nose cone (`NoseConeDeg`). A right bank raises the **left** wing
(and vice versa); a target on the high-wing side is occluded if it is at or below ownship altitude plus a buffer:
1000 ft for banks ≥ 25° (`SteepBankThreshold` / `SteepBankAltBuffer`), else 500 ft (`ModerateBankAltBuffer`).

### Cloud-layer obstruction — two different helpers

- `FindObstructingLayerBetween` (`:374`) — used for **traffic**: returns the lowest BKN/OVC layer whose **base MSL lies
  strictly between** the two aircraft altitudes. FEW/SCT are ignored (too gappy to reliably block).
- `FindBindingCeilingAbove` (`:414`) — used for **airport**: returns the lowest BKN/OVC layer the **aircraft is at or
  above** (the deck obstructs the downward view of the field).

Both convert layer bases to MSL as `BaseFeetAgl + airportElevation`.

### Airport conspicuity cap — `VisualAcquisition.AirportSizeCapNm`

(`VisualAcquisition.cs:78`) Larger / multi-runway hubs are visible farther than a single GA strip. The cap is linear in
the max pairwise distance between runway endpoints: `10 + maxExtentNm × 5`, clamped to [15, 25] nm. A field with no
runways in the nav DB returns the 15 nm floor.

---

## Wake turbulence & traffic detection range — `WakeTurbulenceData`

`WakeTurbulenceData` (`WakeTurbulenceData.cs`) maps ICAO type designators to FAA CWT codes (A–I) and is the data source
for both the ATPA wake matrix and the visual traffic-detection range. It **must be `Initialize()`'d from
`AircraftCwt.json` before `GetCwt` works** (footgun below).

`TrafficDetectionRangeNm(type, fallbackCategory)` (`:36`) resolves range in three tiers:

1. **Physical dimensions** — `FaaAircraftDatabase.Get(type)` → `ComputeRangeFromDimensions`. A small-angle silhouette
   model: `silhouette = √(wingspan² + 0.7·length² + 0.3·tailHeight²)`, `range = silhouette / 0.002618 rad` (9 arcmin
   alerted-search threshold), converted to nm and clamped to [1.5, 12] nm. The threshold is calibrated for the model's
   only consumer — the RTIS path, an *alerted* directed search (controller supplies clock/distance/type, 7110.65
   §2-1-21.a; the pilot foveates the called sector, AIM §8-1-6.c.2) — with a notch of margin over the ~8 arcmin foveal
   best case as an implicit ground-clutter allowance. Environmental degradation is *not* baked in: visibility, cloud
   layers, bank occlusion, and the scan hemisphere each have their own checks. The 1.5 nm floor is a data-quality guard
   against partial ACD records (nothing real computes that low); the 12 nm ceiling marks where a pure angular model
   stops being valid (beyond it, acquisition is contrast-limited by atmospheric extinction, which the model cannot
   represent — deliberately not scaled by reported visibility). Empirical alerted-acquisition band (unalerted GA
   ~1–1.5 nm, alerted median ~2.5–3.5 nm) per the Lincoln Laboratory / AC 90-48-era studies (external source).
   Example outputs: C172 → 2.7 nm, CRJ7 → 6.4 nm, B738 → 10.1 nm, heavies → clamped 12 nm.
2. **CWT bucket** — fixed values per CWT code A–I (12.0 down to 2.7 nm), derived by running the same formula on a
   representative type per bucket. CWT D is the 41-type heavy bucket (A124/IL76/B741-class) and E is exactly B752/B753 —
   the same D/E identity as the wake GOTCHA below (a stale mapping once swapped their detection ranges too).
3. **Aircraft category** — broad Jet/Turboprop/Piston/Helicopter fallback when the type is in neither table.

`WakeTurbulenceData.OnApproachWakeSeparationNm` is the single shared on-approach wake-separation source: both `AtpaProcessor.ComputeRequiredSeparation` (precise per-type CWT) and the arrival-generator spawn gap (`SimulationEngine.SpacingGapNm`, coarse `WakeClass(WakeClass)` fallback — follower type isn't chosen yet at gap time) call it.

It encodes FAA 7110.65 TBL 5-5-2 mile-based CWT minima, keyed by `(leaderCWT, followerCWT)` A-I; a pair absent from the table is 0 (no wake add-on) and the caller floors at the radar minimum. These mile-based minima **replace**, not add to, the legacy time-based wake minima; wake still binds under 2.5 nm final (5-5-4.k.1) — don't drop it.

**GOTCHA — CWT category → weight class** (verified against `tests/Yaat.Sim.Tests/TestData/AircraftCwt.json` `weightCode`): `A→Super; B,C,D→Heavy; E,F,G→Large; H,I→Small`. **CWT D is HEAVY** (B744/A339/IL76/A400/AN22), NOT Large — a stale mapping had D→Large, silently zeroing heavy-widebody wake spacing in the generator (fixed). **B757 is CWT E**, not D. Regional jets (CRJ7/CRJ9/E170) are CWT G → Large.

---

## Tuning & thresholds reference

The payload for aviation review. Every magic number, where it lives, its units, and its meaning. When tuning, change it
here and have `aviation-sim-expert` review against the local FAA references.

### Airborne CA — `ConflictAlertDetector.cs`

| Constant | Value | Units | Meaning |
|---|---|---|---|
| `PredictionSeconds` | 5.0 | s | Straight-line extrapolation horizon |
| `HorizontalNm` | 3.0 | nm | Lateral alert threshold |
| `VerticalFt` | 1000 | ft | Vertical alert threshold |
| `HysteresisHorizontalNm` | 3.3 | nm | Must exceed to clear an existing alert |
| `HysteresisVerticalFt` | 1100 | ft | Must exceed to clear an existing alert |
| `ApproachZoneHalfWidthNm` | 2.0 | nm | Corridor half-width (4 nm full width) |
| `ApproachZoneLengthNm` | 30.0 | nm | Corridor length along extended centerline |
| `ApproachZoneCeilingAboveGsFt` | 1500 | ft | Headroom above glideslope for the corridor ceiling |
| `GlideSlopeFtPerNm` | 318.0 | ft/nm | 3° glideslope slope (tan 3° × 6076.12) |

### ERAM STCA — `EramConflictDetector.cs`

| Constant | Value | Units | Meaning |
|---|---|---|---|
| `LookAheadSeconds` | 240.0 | s | Four-minute trajectory probe |
| `LateralNm` | 5.0 | nm | En-route lateral threshold |
| `ReducedLateralNm` | 3.0 | nm | Lateral threshold when both targets ≤ FL230 |
| `ReducedSeparationCeilingFt` | 23000 | ft | FL230 reduced-separation ceiling |
| `VerticalFt` | 1000 | ft | Vertical envelope-gap threshold |
| `ClearLateralMarginNm` | 0.3 | nm | Hysteresis: added to latMin to clear an active alert |
| `ClearVerticalFt` | 1100 | ft | Hysteresis: vertical gap to clear an active alert |

### ATPA — `AtpaVolumeGeometry.cs` + per-volume `AtpaVolumeConfig`

| Constant / field | Value | Units | Meaning |
|---|---|---|---|
| `ApproachHeadingTolerance` | 30.0 | deg | Established-on-approach track tolerance |
| `MaxVerticalSpeedFpm` | 100.0 | fpm | Above this VS, aircraft is excluded (still climbing) |
| `Floor` / `Ceiling` | per-config | **feet MSL** | Volume altitude band, compared directly with aircraft altitude |
| `WidthLeft` / `WidthRight` | per-config | **feet** | Cross-track half-widths |
| `Length` | per-config | nm | Along-track length |
| `MaximumHeadingDeviation` | per-config | deg | Membership track tolerance |
| `CrossTrackFitReferenceNm` | 1.0 | nm | Fixed cross-track normalizer in the best-fit `FitScore` |
| `TwoPointFiveApproachDistance` | per-config (~10) | nm | Within this distance of the threshold the floor is 2.5 nm (with `TwoPointFiveApproachEnabled`); else 3.0 |
| Wake matrix | 3.0–8.0 | nm | Required separation by lead/follower weight class (binds on top via `max(floor, wake)`) |

### Visual acquisition — `VisualDetection.cs` + `VisualAcquisition.cs`

| Constant | Value | Units | Meaning |
|---|---|---|---|
| `ClassAFloorFt` | 18000 | ft | No visual approaches at/above (airport only) |
| `HorizonNmPerSqrtFt` | 1.23 | nm/√ft | Geometric horizon coefficient |
| `HorizonScaleFactor` | 0.5 | — | Horizon derate for haze/scan/FOV |
| `MinBankForOcclusion` | 15.0 | deg | Below this, no bank occlusion |
| `SteepBankThreshold` | 25.0 | deg | Bank at/above uses the larger altitude buffer |
| `SteepBankAltBuffer` | 1000 | ft | Occlusion altitude buffer for steep banks |
| `ModerateBankAltBuffer` | 500 | ft | Occlusion altitude buffer for moderate banks |
| `NoseConeDeg` | 10.0 | deg | Target within nose cone is always visible |
| `TrafficForwardHemisphereDeg` | 110.0 | deg | Traffic scan gate (point target must be in the forward scan) |
| `AirportViewLimitDeg` | 150.0 | deg | Airport view limit off the nose (no FAA bearing limit on seeing the field) |
| `AirportCloseInNm` | 1.5 | nm | Inside this horizontal distance the airport angle test and the runway-side test are skipped |
| `SmToNm` | 0.869 | — | Statute-mile → nm for METAR visibility |
| `MetarParser.UnrestrictedVisibilitySm` | 10.0 | SM | Reported vis at/above is right-censored ("10 or more") → no range cap |
| `AirportSizeCap` floor/ceiling | 15 / 25 | nm | Conspicuity cap clamp |
| `SizeCap` intercept/slope | 10 / 5 | nm, nm/nm | Conspicuity cap line in runway extent |

### Wake / detection-range — `WakeTurbulenceData.cs`

| Constant | Value | Units | Meaning |
|---|---|---|---|
| `DetectionThresholdRad` | 0.002618 | rad | 9 arcmin alerted-search first-detection angle |
| `MinRangeNm` / `MaxRangeNm` | 1.5 / 12.0 | nm | Data-quality floor / contrast-limit ceiling |
| Silhouette weights | wingspan 1.0, length² 0.7, tail² 0.3 | — | Variance-weight blend of dimensions |
| CWT bucket ranges | 12.0 (A–D) … 2.7 (I) | nm | Per-CWT fallback detection range |

---

## Footguns & pitfalls

- **Four mechanisms, not one subsystem.** Airborne CA = STARS display only; ground conflict = writes `Ground.SpeedLimit`
  and changes taxi motion; ATPA = advisory cone in the CRC broadcast; visual acquisition = pilot "in sight" reports.
  They share no code and run at four different tick stages. Treating a change to one as applying to another is a trap.

- **Parallel is *not* diverging.** `ConflictAlertDetector.IsDiverging` returns false when separation is constant
  in both dimensions (`atLeastOneGrows` is false). So a same-track pair holding a steady 2 nm in trail **fires** an
  alert. Tightening this to also suppress constant-separation pairs is the classic false-positive over-correction — it
  would also suppress genuine same-altitude converging-to-parallel geometry.

- **Approach-corridor suppression is purely geometric.** `IsInAnyApproachCorridor` consults neither phase, nor
  active approach, nor destination. Any track merely flying through *any* internal airport's 4 nm × 30 nm × glideslope
  box suppresses CA — even an overflight not landing there.

- **ATPA membership is exclusive — one aircraft, one volume.** `Process` Phase 1 assigns each established track to its
  single best-fit volume *before* pairing, so a track is never sequenced in-trail against traffic on another final. Do
  **not** revert to per-volume independent scanning: where adapted volumes overlap (KOAK 30/28R ~18° apart; the OAK 30
  volume's 90° `MaximumHeadingDeviation` + 3 nm half-width reach onto the 28R final) that produced a bogus cross-runway
  cone displaying the *wrong* separation standard (7110.65 §5-9-6 diagonal, not §5-9-5 in-trail). The fit metric must
  keep **both** heading-deviation and cross-track terms — dropping cross-track breaks true parallels (28L/28R share a
  course); the scratchpad runway is only a tie-break, never a hard gate (it's frequently empty for vectored-to-visual).

- **`ExcludedTcpIds` matches on `{Subset}{SectorId}`, not the ULID.** The volume's `ExcludedTcpIds` hold ULIDs, but
  `Track.Owner` carries only `Subset`/`SectorId`. Rather than propagate the ULID onto `TrackOwner`, `IsExcludedByTcp`
  resolves each excluded ULID to its `{Subset}{SectorId}` code (via `BuildTcpCodeMap`) and matches that against the
  owner's code — the same identity model `TrackOwner.IsTcp` uses. Two STARS TCPs sharing a code (a malformed config)
  would be indistinguishable here, the same exposure the monitor/alert cone resolution already has.

- **Altitude units differ per detector.** `AtpaVolumeConfig.Floor`/`Ceiling` are **feet MSL**
  (`AtpaVolumeGeometry.IsInside` compares aircraft altitude against them directly, with no scaling; a hundreds-of-feet reading admitted aircraft far above the real band); CA thresholds are **raw feet**; cloud
  layers are stored **AGL** as `BaseFeetAgl` and must be added to airport elevation to compare against MSL aircraft
  altitude (`FindBindingCeilingAbove` / `FindObstructingLayerBetween`). ATPA `WidthLeft`/`WidthRight` are **feet** while
  `Length` is **nm**. Mixing these up is the easiest mistake in this code.

- **`TryMaintainAirportContact` / `TryMaintainTrafficContact` skip the finding-geometry on purpose.** They run weather
  only: Class A + ceiling (+ the visibility-collapse distance check). Re-adding `BehindOwnship` / `AirportBehind` / `OppositeSideOfRunway` /
  `OccludedByBank` / the type-detection or horizon/conspicuity range caps here regresses the "lost sight of the field at
  threshold crossing" and "lost sight of the traffic when the lead pulls ahead" fixes — the single-point ARP proxy falls
  behind the nose during the flare, and a faster lead legitimately opens the gap beyond its type detection range. The
  only distance that may break maintained contact is the flight-visibility range (`visibility × 0.869 × 1.25` nm when
  reported below 10 SM; the airport datum is min(ARP, assigned threshold) so maintain can never out-reach acquisition) —
  that one is weather. The initial-acquisition path keeps all checks.

- **Ground classification keys on phase *name* strings.** `Classify`/`IsRestingPhaseName` (`GroundConflictDetector.cs`)
  match literals like `"LinedUpAndWaiting"`, `"At Parking"`, and the prefix `"Holding Short"`. Renaming a phase
  silently breaks classification with **no compile error**. See [phases.md](phases.md) for the phase-name contract.
  The name match alone is not sufficient for `Stationary`: it is gated on `IsAtRest` (`GroundSpeed < HeldStationarySpeedKts` and no positive `TargetSpeed`; the same intent test applies to the route-less `GroundSpeed <= 0` fallback),
  because `LineUpPhase` ("LiningUp") actively drives the aircraft onto the runway — without the gate a lining-up/LUAW
  pair fell into the no-op `Stationary` bucket and the lining-up aircraft drove through the one in position (#409).
  `Rests` carries the same gate.
  `IsOnRunwayByPhase` (the phase floor of the runway rank read by `ResolveCrossing`/`ComputeClosingLimit`) no longer string-matches: it is
  `RunwayOccupancy.OccupiesSurface(RunwayOccupancy.ClassifyByPhase(ac, runway: null))`
  (`src/Yaat.Sim/Simulation/RunwayOccupancy.cs`) — phase *types* (takeoff, landing, line-up family, runway exit on the
  centerline, stopped with its tail inside the runway line, or back-taxiing and not yet vacated). That floor consults no geometry; `ComputeRank` adds the layout geometry on top (a line-up not yet over its
  pavement drops below runway user, and a holding-in-position aircraft over the pavement, or any aircraft still vacating, ranks
  as vacating: see Runway rank). Live-traffic shadows are the exception: they classify as `MovementState.External`
  (an obstacle, never a subject), rank by the floor alone, and `IsOnRunwayByPhase` reads `Ground.ExternalOnRunway`, a per-tick flag the detector fills from
  `RunwayOccupancy.ClassifyBest` over the layout airport's runways — see [live-traffic.md](live-traffic.md).

- **`GroundConflictDetector` changes have emergent timing effects.** Any change to the speed-limit logic (convergence yield, crossing,
  head-on, proximity) shifts *when* every other pair in a dense scenario meets, so a fix that passes its targeted unit tests and one E2E can
  still deadlock two unrelated aircraft elsewhere — a convergence ETA gate once put SKW3404 nose-to-nose with SWA2208 mid-turn at a junction
  and `ResolveHeadOn` froze both. After any detector change run the dense recording-replay regressions (`Issue165SkwTaxiSpinTests`,
  `GroundConflictConvergenceTests`, the OAK/SFO spin tests) and `pwsh tools/test-all.ps1`, not just the new unit tests. To trace who limits
  whom, set `GroundConflictDetector.DebugSink` in the test: `ApplyMinLimit` and the crossing resolution emit their full decisions through it.
  A mutual stop is the canonical failure — the resolver's rule is one holds, one goes; the only symmetric stop is the off-graph head-on where
  no ground graph can confirm the routes diverge.
- **`WakeTurbulenceData` must be `Initialize()`'d first.** Before `AircraftCwt.json` is loaded, `GetCwt` returns null and
  both the ATPA matrix and the visual traffic range fall back to `AircraftCategory`. This is a static-singleton
  init-order race — a test that reads it before initialization gets the fallback value (see the documented
  static-singleton-race class of bugs in CLAUDE.md).

- **Weather inputs are runtime-only, not in the aircraft snapshot.** The METAR (cloud layers + visibility) that drives
  visual acquisition comes from `room.Weather` at runtime (`TickProcessor.cs:1197`), not from any per-aircraft snapshot
  field. (ATPA reads no weather at all — its established filter is purely kinematic: airborne, `VerticalSpeed`, and
  heading.) `BankAngle` itself **does** round-trip (`AircraftState.cs:254`), but a
  replayed snapshot without the same room weather reproduces acquisition outcomes differently. See
  [snapshots-and-replay.md](snapshots-and-replay.md) for what does and does not survive a round-trip, and
  [flight-physics.md](flight-physics.md) for how `BankAngle` is produced each tick.

## See also

- [tick-loop.md](tick-loop.md) — per-tick ordering: where ground (pre-physics sub-tick), CA (PostPhysics), and visual
  (PostPhysics + observation step) run, and the broadcast cadence ATPA rides.
- [ground/navigator.md](ground/navigator.md) — the authoritative reference for `GroundConflictDetector`'s resolution
  algorithms (per-`PairKind` handlers, `SameEdgeHeadOn` deadlock-break, converging-merge arbitration) and how the
  navigator honors `Ground.SpeedLimit`.
- [flight-physics.md](flight-physics.md) — `BankAngle`, `GroundSpeed`, `VerticalSpeed`, and `TrueTrack` production (the
  inputs these detectors extrapolate from).
- [phases.md](phases.md) — phase names and the contract that `GroundConflictDetector` string-matches against.
- [crc-display-state.md](crc-display-state.md) — how CA `ActiveConflict`s and ATPA results reach the CRC STARS display.
- [snapshots-and-replay.md](snapshots-and-replay.md) — serialized vs runtime-only state for replay fidelity.
