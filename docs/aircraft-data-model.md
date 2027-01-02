# Aircraft Data Model: AircraftState, Satellites, ControlTargets, and SimulationWorld

> Read this before touching `AircraftState`, `ControlTargets`, any `Aircraft*.cs` satellite, or `SimulationWorld` — and before adding any new
> per-aircraft field. This is the field-level + mutator-map + three-projections reference. For the *serialization* mechanics (DTO tree shape,
> schema-migrator versions, the `[JsonIgnore]` list, the add-a-field-needs-migration rule), see [snapshots-and-replay.md](snapshots-and-replay.md);
> this doc does not redraw the DTO tree. For who *runs* the fields each tick, see [tick-loop.md](tick-loop.md) and
> [command-pipeline.md](command-pipeline.md), which treat `AircraftState`/`ControlTargets` as opaque members.

## Overview

`AircraftState` (`src/Yaat.Sim/AircraftState.cs`) is the single mutable record that every subsystem reads and writes: physics, phases, command handlers, the track engine, ground ops, and three separate DTO projections.

It carries a handful of top-level identity + kinematics fields directly, then delegates everything else to cohesive **satellite objects** plus `ControlTargets`.

There is no inheritance and no interface — it is a plain class whose members are mutated in place.

`SimulationWorld` (`src/Yaat.Sim/SimulationWorld.cs`) owns the live set of aircraft behind a single reentrant `lock`. It is the only safe surface for adding, removing, finding, ticking, and draining aircraft. Mutating an `AircraftState` outside the lock (or outside a tick / handler that already holds it) races the tick loop.

## The aircraft schema at a glance

### Top-level fields on `AircraftState`

These live directly on the record, not in a satellite:

| Field | Type | Meaning |
|---|---|---|
| `Callsign` | `string` (required) | Identity. Case-insensitive across the world set. |
| `AircraftType` | `string` (required) | **Physical** type — drives physics, performance, Tower Cab datablock. Fixed at spawn. |
| `IsShadow` | `bool` (computed) | `LiveTraffic != null`: a real aircraft mirrored from a feed. Bypasses phases/physics/pilot AI, rejects commands. See live-traffic.md. |
| `BaseAircraftType` | `string` (computed) | `AircraftType` with the `H/`, `J/`, `S/` wake prefix stripped (`StripTypePrefix`). |
| `ScenarioId`, `Cid`, `AirportId` | `string?` / `string` | Scenario linkage; controller-tag CID; operational airport context for airport-relative commands; becomes the landing runway's airport at touchdown when that is a different field. |
| `Note` | `string` | Instructor freetext datablock note, capped at `MaxNoteLength` (64; `TruncateNote`). Seeded at spawn from the scenario sidecar's `yaatRpoNote` as one line (`FlattenNote`), for immediate, delayed and deferred aircraft; `NOTE` overwrites it. Never sent to CRC. |
| `Position` | `LatLon` | Geographic position, degrees. |
| `TrueHeading`, `TrueTrack` | `TrueHeading` | Nose direction vs ground-track direction (equal in calm wind). |
| `Declination`, `DeclinationCachePosition` | `double` / `LatLon?` | Cached magnetic declination + the position it was computed at. `MagneticHeading`/`MagneticTrack` derive from these. |
| `Altitude`, `IndicatedAirspeed`, `VerticalSpeed`, `BankAngle` | `double` | Vertical position, IAS, climb/descent rate, current bank. |
| `AppliedTurnRateDegPerSec` | `double?` | The signed turn rate (positive right) under the ramp turn model, which `BankAngle` follows; null under the instant model and wherever the ramp does not apply. Carried by `AircraftSnapshotDto`, left out of the JSON while null ([flight-physics.md](flight-physics.md#heading-integration-updateheading)). |
| `GroundSpeed` | `double` (computed) | On-ground = IAS; airborne = IAS→TAS + cached wind vector. |
| `WindComponents` | `(double N, double E)` | Last observed wind in knots; `internal set` — written by `FlightPhysics` and `LiveTrafficKinematics`. `WindComponentsAreTrue` beside it says the vector came from weather with true directions. |
| `IsOnGround` | `bool` | Ground vs airborne — gates physics branches and conflict detection. |
| `ClearedDestination` | `string` | The airport the pilot was cleared to and flies direct to when its route runs out: the filed destination at spawn (`ClearToFiledDestination`), then `APT`, or at a live-traffic assume. Pilot-side: a scope or Flight Plan Editor amendment of `FlightPlan.Destination` never changes it. `""` when none. Serialized (`AircraftSnapshotDto.ClearedDestination`). |
| `FiledCruiseAltitudeFt` | `int?` | The altitude the pilot filed when the aircraft was created: the climb ceiling of a departure with no assigned altitude and no SID altitude (`InitialClimbPhase.CruiseAltitude`). Set by `ClearToFiledAltitude` at every spawn path, live-traffic shadows included (an assume keeps the one the shadow was seeded with and never takes one: a shadow whose feed filed none stays null, so a controller `CRUISE`/`QZ`/`++` before the assume never becomes its climb), and, while it is unset, by the first filing that carries an altitude: an amendment with a route, departure, destination or type, which every Flight Plan Editor or CRC editor save is (`AmendFlightPlan`; a filing with no route, such as an ERAM `AM` type and altitude, also moves the cruise altitude of a pending initial climb to it and gives it the plan's flight rules (VFR or IFR), changing nothing else of that phase). Pilot-side: once it is set, a later STARS `++ddd`, `CRUISE`/`QZ`, ERAM `QZ`/`AM`/`DM` or Flight Plan Editor altitude change updates `FlightPlan.Altitude` and never this. Null when none was filed. `ClimbViaCruiseCapFt` (`int?`) is the altitude a climb via is capped at, set beside it at the same filing moments (`ClearToFiledAltitude`) from the filed altitude's form (`PlannedAltitude.ClimbViaCapFeet`): a single altitude caps at itself, a block at its ceiling; an above form, a fix-qualified form, VFR, VFR-on-top and no altitude give null (no cap). No amendment changes it; it feeds the climb-via ceiling judge and `FlightPhysics.FlownClimbViaTopFt`, while `FiledCruiseAltitudeFt` still feeds the initial climb and live traffic. Serialized as `AircraftSnapshotDto.ClimbViaCruiseCapFt`. Serialized (`AircraftSnapshotDto.FiledCruiseAltitudeFt`; a pre-55 snapshot seeds it from the plan altitude, and `RecordingSchemaUpgrader` does the same for each recorded shadow spawn state and `ADD` spawn). |
| `Targets` | `ControlTargets` (**get-only**) | The autopilot panel. See below. |
| `Queue` | `CommandQueue` | Triggered/queued command blocks (free-flight only — phases bypass it). |
| `Phases` | `PhaseList?` | Active phase state machine; `null` = free-flying. See [phases.md](phases.md). |

A handful of cross-phase one-shot booleans and debrief timestamps also live at top level and **are** snapshot-serialized:
`HasMadeInitialContact`, `HasControllerAcknowledgedInitialContact`, `HasQueuedRecall`, `TunedPosition`, `TunedToStudent`, `MonitoringUntilAddressed`, `MonitorWithheldCallAtSeconds`, `ClearedBravoIdent`, `HasEnteredClearedBravo`, `BravoExitSinceSeconds`, `RemainOutsideBravo`, `BravoCap`, `ControllerAltitudeCommandCount`, `AirspaceUnableAdvisedCommand`, `InPhaseWarnedArea`, `HasAnnouncedLinedUpReady`,
`NoLandingClearanceWarningActive`, `SpawnedAtSeconds`, `CompletedAtSeconds`, `CompletionReason`, `CompletionDetail`, `PendingPilotRequest`, `LastPilotTransmission`, `PendingRepeat`, `PendingRepeatCallsignOnly`.

`TunedPosition` (a `TrackOwner?`; null reads as the student's side) is written by the student's or an AI controller's CT/MON/FCA, the airborne or ground spawn stamp, the student's handoff accept and `**` convert, the ERAM `QT` convert, the pilot's initial call (to the student or an AI-staffed position) and any contact naming the student.

`TunedToStudent` tells the two meanings of a null `TunedPosition` apart: true when the pilot is on the student's frequency (`TuneToStudent()`, which every write that means the student goes through), false when nothing was ever recorded. Any other write of `TunedPosition` clears it. `IsOnFrequencyOf` reads both; the tuning members are in `AircraftState.Tuning.cs`.

The full rules are CONTEXT.md "Tuned position", and a student instruction to a pilot tuned elsewhere is not heard ([solo-training-pilot-speech.md](solo-training-pilot-speech.md)).

`LastPilotTransmission` (an `AircraftLastPilotTransmission`: text, spoken text, kind, source kind, canonical airtime, the second it went on air) is the latest line the aircraft spoke, null until it transmits; it is separate from `PilotPendingRequest.LastPilotLine`, which belongs to an open request. `PendingRepeat` marks a repeat of that line as owed, `PendingRepeatCallsignOnly` the callsign alone (at most one of the two is set). See [solo-training-pilot-speech.md](solo-training-pilot-speech.md) for where each is written.

`RunwayOperationCount` (an `int`, never cleared) counts the aircraft's runway operations (CONTEXT.md "Runway operation"), and `TowerPlan` (a `TowerPlan?`, `Situation/TowerTrafficRole.cs`) holds the controller's stated intent for after the runway, null when none is stated. Both are snapshot-serialized, and `TowerTrafficRoles.RoleOf` computes the tower traffic role from them.

`LastRunwayUse` (a `LastRunwayUse?`, `LastRunwayUse.cs`) is what the aircraft last did as a departure on a runway: airport, runway end, roll start time and place, liftoff or landing-threshold time, liftoff place (`AirborneAlongFt`) and a touch-and-go's or stop-and-go's touchdown place (`TouchedDownAlongFt`). The wake intervals of the AI Tower's takeoff gate and of the silent simulated tower run from it.

A go-around or low approach ended short of its landing threshold, still flying along the runway, holds a use still to come (`LastRunwayUse.ToCome`), which is marked broken off (`LastRunwayUse.IsBrokenOff`) once the aircraft turns away. It is snapshot-serialized (`AircraftSnapshotDto.LastRunwayUse`).

`TowerPlanWriter` (`Situation/TowerPlanWriter.cs`) writes `TowerPlan` from every command that applied (`Apply`, an exhaustive switch over `CanonicalCommandType`), approach clearances, go-arounds, full-stop touchdowns (which clear it), pattern-exit completions, on-final spawns and live-traffic `ASSUME`. With no runway known, a write that would state a plan leaves the standing one.

### The satellites + `ControlTargets`

Each satellite is a separate class with its own `ToSnapshot`/`FromSnapshot`. Read the listed file for field-level detail.

| Member | Type | One-line purpose | File |
|---|---|---|---|
| `FlightPlan` | `AircraftFlightPlan` | Filed plan: dep/dest/route, **filed** `AircraftType`, equipment, rules, cruise, `RevisionNumber`, `CreatedByOwner`. ERAM data only, never flown (the climb ceiling is the pilot's own `FiledCruiseAltitudeFt`, above): a fix-qualified altitude's latch (`AltitudeFixApproached` / `AltitudeFixPassed` → `EramAltitudeFeet`, reset when `Altitude` changes to a different value), a filed Mach / `IsSpeedClassified` beside `CruiseSpeed` (init-only; `SetTrueAirspeed` / `SetMach` / `SetClassifiedSpeed`; a TAS of 0 keeps a Mach/SC), and remarks in two parts (`InterfacilityRemarks`, `IntrafacilityRemarks`; `Remarks` is intra then inter, and the voice marker lives in the interfacility part). | `AircraftFlightPlan.cs` |
| `Ground` | `AircraftGroundOps` | Layout ref, taxi route, parking/taxiway, `Hold` directive, conflict overrides, pushback heading, the towbar heading (`TowbarTrueHeading`: the tug's pose while under tow, written by `PushbackPhase` for the ground view and read by nothing in the sim), spawn-readback gate, `TaxiEdgeTrail` (the taxi edges it drove, about 3,000 ft, written by the post-physics `TickTaxiEdgeTrails` step; read by `FollowRoutePlanner` and, with each edge's entry node, by `GroundConflictDetector`'s lead-chain closing rules), and optional stamps in scenario-elapsed seconds that time the pilot's calls and the silent simulated tower: `LeftStudentFrequencyAtSeconds` (the student's first `CT` to a tower position or `FCA` while it is on the ground), `ClearanceObtainedAtSeconds` (its clearance request answered) and `RefusedTakeoff` (the pilot's last refused takeoff clearance: `AtSeconds`, `Departure`, `AssignedAltitude`, with `RefusedTakeoffAtSeconds` its getter; null once cleared again, given a new taxi or airborne, and in an RPO room on a hold or a crossing). `RejectedTakeoff` (`RejectedTakeoffRecord`, the takeoff last given up during its roll, set at the stop) is null once cleared to line up or take off again, or airborne. `AwaitsWordAfterTakeBack` (set when a line-up or takeoff clearance is taken back; ended by a `RES`, line-up, takeoff or taxi clearance, or being airborne; a solo room clears nobody automatically while it is set). `RunwayEntryBarNodeId` (the hold line it last left to line up; null if it came by none) is ended by a `TAXI`, `RTAXI`, `TAXIAUTO`, `WARP` or `WARPG` and by being airborne. `TakeoffClearedAtSeconds` (the latest takeoff clearance in force, from which the landing gate times a departure) is null until one is given and once it is withdrawn; a rejected takeoff keeps it. A `FOLLOWG` adds `IsOnFollowWay` (the aircraft's way on the ground is a follow's) and `RunwayHoldShorts` (the runways it was told to hold short of, which auto-cross never crosses). | `AircraftGroundOps.cs` |
| `Transponder` | `AircraftTransponder` | Mode (A/C/S), assigned vs reported beacon code, IDENT timer. Both codes are projected to the training wire: `AssignedCode`→`AssignedBeaconCode` (strip / FPE BCN), `Code`→`BeaconCode` (radar / squawk). | `AircraftTransponder.cs` |
| `Track` | `AircraftTrack` | Ownership + handoff: `Owner`, `HandoffPeer`, `HandoffRedirectedBy`, the H-state booleans, `Pointout`. | `AircraftTrack.cs` |
| `Stars` | `AircraftStarsState` | Per-track STARS display: scratchpads (CRC + ASDE-X), temp/pilot altitudes, display inhibitions, TPA, per-TCP shared dict. | `AircraftStarsState.cs` |
| `Eram` | `AircraftEramState` | ERAM-side display mirrored to CRC: leader/dwell overrides, interim/procedure altitudes, pending pointouts. | `AircraftEramState.cs` |
| `Approach` | `AircraftApproachState` | Controller-issued expectation, deferred clearance pending fix arrival, visual-approach pilot reports, per-aircraft FAS-reduction distance (`FinalApproachFasReachGateNm`, lazily assigned on first final when variety is enabled). | `AircraftApproachState.cs` |
| `Procedure` | `AircraftProcedure` | SID/STAR state: active proc + runway, via-mode flags, `ClimbViaTargetFt` (the top altitude a CVIA is cleared to, uncapped; the top flown is capped at a lower `ClimbViaCruiseCapFt` in `FlightPhysics.FlownClimbViaTopFt`, null when none is in force; it outlives the route ending at the SID's last constrained fix and ends on reaching the top, a new altitude or a vector; `SidViaCeiling` is only its ATC-assigned "except maintain" altitude), DSR speed/expedite flags, `LastProcedureSpeedKts`, `LastCrossedPublishedSpeedKts` (the last "at"/"at or below" published speed crossed on the procedure, held as the ceiling by RNS/RPS/DVIA/CVIA; ends with the procedure). | `AircraftProcedure.cs` |
| `Pattern` | `AircraftPattern` | Per-aircraft pattern overrides (downwind offset, pattern altitude); null fields fall back to category defaults. Also the two single-shot pre-arms for a pattern entry that is queued but has not built its circuit yet: `PendingEntryModifier` (EXT/SA/MNA) and `PendingLandingClearance` (CLAND/TG/SG/LA/COPT), both consumed by `TryEnterPattern`. They live here rather than on `PhaseList` precisely because that list does not exist yet. | `AircraftPattern.cs` |
| `Clearance` | `AircraftClearance` | Departure-clearance fields originating from CRC; null per-field until issued. | `AircraftClearance.cs` |
| `HoldAnnotation` | `AircraftHoldAnnotation` | CRC-side hold annotation drawn over the radar target. | `AircraftHoldAnnotation.cs` |
| `Ghost` | `AircraftGhostTrack` | Phantom/overlay tracking: distinguishes overlaid scenario aircraft from pure DA/VP phantom data blocks; `IsVehicle`. | `AircraftGhostTrack.cs` |
| `Voice` | `AircraftVoice` | CRC voice config (Unknown/Full/ReceiveOnly/TextOnly) + `TdlsDumped`. | `AircraftVoice.cs` |
| `MilitaryRoute` | `AircraftMilitaryRoute` | AP/1B route clearance kept as a durable *record*: designator, published direction, entry/exit points, current segment, altitude source + assigned block, MARSA, the beacon code stashed on a VR entry. Deliberately outside `Procedure`, whose SID/STAR state `FlightPhysics.ClearProcedureState` tears down on any heading command — a route clearance has to survive a vector. See military-training-routes.md. | `AircraftMilitaryRoute.cs` |
| `LiveTraffic` | `AircraftLiveTraffic?` | **Nullable, unlike the others.** Present only while the aircraft is a live-traffic shadow: the last external sample plus the dead-reckoning clock `LiveTrafficKinematics.Advance` reads instead of running `FlightPhysics`. Assuming sets it to null. See live-traffic.md. | `LiveTraffic/AircraftLiveTraffic.cs` |
| `Situation` | `AircraftSituationState` | The context-menu situation the `Situation` spine step stores once a second (`Current`; the hysteresis input is `Current` when a flight-rules situation, else `LastFlightRules`, the last one stored, reset to Unknown on the ground and written to the snapshot only when not Unknown), the situation flags (`Flags`, `SituationFlagCalculator`; its latches read the previous value), where its driven taxi route meets other aircraft's (`MeetPoints`, `GroundConflictDetector.MeetPointsOf`; null when none, written to the snapshot only when not null), the most recent liftoff time (`AirborneAtSeconds`, null when spawned airborne, warped up or restored from an older snapshot) and `WasOnGround`, the edge it is stamped on. | `Situation/AircraftSituationState.cs` |
| `DataBlock` | `AircraftDataBlock` | The STARS track reposition: `Binding`, the detached block's `Latitude`/`Longitude`, its `DetachedId` and the owner that created it (`CreatedBy`). | `AircraftDataBlock.cs` |
| `Targets` | `ControlTargets` | The autopilot panel physics reads each tick. See next section. | `ControlTargets.cs` |

### `ControlTargets` — the autopilot panel

`ControlTargets` (`src/Yaat.Sim/ControlTargets.cs`) is what handlers and phases write and what `FlightPhysics` reads. Two conceptual groups:

- **`Target*` (active setpoints)** — `TargetTrueHeading`, `TargetAltitude`, `TargetSpeed`, `TargetMach`, `DesiredVerticalRate`, `DesiredDecelRate`,
  `PreferredTurnDirection`, `TurnRateOverride`, plus the `*Floor`/`*Ceiling` envelope clamps (`AltitudeFloor`/`AltitudeCeiling`,
  `SpeedFloor`/`SpeedCeiling`). Physics steers/climbs/accelerates toward these.
- **`Assigned*` (controller-intent record)** — `AssignedMagneticHeading`, `AssignedAltitude`, `AssignedSpeed`, plus the `HasExplicitSpeedCommand` /
  `HasExplicitTurnRate` latches. These record what the controller explicitly commanded (`AssignedAltitude`: `CM`/`DM`, `FA`, `CFIX`, the `CAPP`/`PTAC` altitude, `CTO`, military-route clearances, `WARP`, live-traffic assume) so auto-scheduling (altitude-based speed, pattern turn rate)
  does not silently override an instruction. `AssignedMagneticHeading` is the vector: it is cleared when the aircraft leaves it (direct, route and procedure joins, approach clearances, and the start of an IFR or VFR hold; a queued hold keeps it until it starts).

`NavigationRoute` is a **get-only** `List<NavigationTarget>` — the DCT waypoint queue.

Each `NavigationTarget` (`ControlTargets.cs`) carries the fix name, position, CIFP altitude/speed restrictions (an altitude restriction also records its writer, `CifpAltitudeRestriction.Source`: Procedure, Approach, Atc or System; see Restriction source in `CONTEXT.md`), fly-over flag, and `Revert*` fields (speed, assigned speed, floor, ceiling, SMAX, Mach, resume) used to restore target/assigned values after sequencing past a CFIX or drawn-route fix.

The altitude pair is left null when going back would reverse the aircraft's climb or descent, and the crossing altitude then stays as `AssignedAltitude`; a CFIX or constrained DCTF whose at-or-above, at-or-below or window bound the existing `AssignedAltitude` already lies strictly beyond (or inside) leaves `AssignedAltitude` unchanged.

`CrossingTransmissionId` (int?) names the transmission whose CFIX or constrained DCTF stamped the fix's crossing altitude: a DVIA in the same transmission keeps it, a later DVIA drops the reverts and restores the STAR's published altitude restriction there.

`SpeedTransmissionId` (int?, the speed stamp) names the transmission that set the fix's speed (a CFIX carrying a speed, a constrained DCTF speed constraint, `DVIA SPD n FIX`; an altitude-only CFIX leaves it alone): a DVIA, CVIA or approach clearance in the same transmission keeps the speed, a later one gives the fix its published speed back, and `IsControllerSetSpeed` / `RecordCrossedPublishedSpeed` read it so a controller's speed is never taken for a published one.

## Three field categories

Every field on the aircraft falls into one of three buckets. Pick the right one when adding a field:

1. **Serialized** — has a counterpart in the snapshot DTO and round-trips through `ToSnapshot`/`FromSnapshot`. This is the default for any state
   that must survive a recording / replay / rewind. Example: almost every field above.
2. **Runtime-only (`[JsonIgnore]`)** — deliberately not serialized on the state; reconstructed on the first tick, carried by a separate field, or allowed to restart from its default:
   - `AircraftState.DeclinationCachePosition` — carried by `AircraftSnapshotDto.DeclinationCachePosition`, so it survives a snapshot round-trip; `null` only for a cold cache.
   - `AircraftState.RepositionCount` — no carrier: a restored aircraft starts at 0. The soak `physics-sanity` detector compares it between seconds to tell a `WARP`/`WARPG` from a teleport.
   - `AircraftState.HoldShortsNotApplied` — no carrier: a restored aircraft starts with none told. It keeps which hold shorts given for later have been told as "not applied", so that the terminal says each once.
   - `AircraftGroundOps.Layout` (`AircraftGroundOps.cs`) — the heavy `AirportGroundLayout` object, stored separately in recording archives. Its `LayoutAirportId` (`AircraftGroundOps.cs`) **does** round-trip so `SimulationEngine` can re-resolve the layout on restore.
3. **Transient per-tick drain lists** — get-only `List<…>` outboxes producers fill during the tick and `SimulationWorld` empties after. They are
   **not** in the snapshot tree and must not be relied on across a replay round-trip:
   `PendingWarnings`, `PendingNotifications`, `PendingPilotSpeech` (`List<PilotSpeechText>`), `PendingPilotReadbacks`, `PendingPilotTransmissions`, `PendingApproachScores`,
   `PendingObservations`, `DeferredDispatches`, `PositionHistory` (all on `AircraftState`, lines 120–278). `DeferredDispatches` and `PositionHistory`
   are the exceptions that *do* serialize (they are durable state, not outboxes) — see `AircraftState.ToSnapshot` and `AircraftState.FromSnapshot`.

## Mutator map — who writes the load-bearing fields

The recurring question is "who writes field X". The convention: **command handlers set `Assigned*`/satellite intent; physics and phases read it and
write the kinematics.** Phases own `ControlTargets` while active; free-flight commands write it through the dispatch pipeline.

| Field group | Written by | Notes |
|---|---|---|
| `Position`, `TrueHeading`, `TrueTrack`, `Altitude`, `IndicatedAirspeed`, `VerticalSpeed`, `BankAngle` | `FlightPhysics.Update` | Integrated each sub-tick from `ControlTargets`. |
| `WindComponents` | `FlightPhysics.Update` (`FlightPhysics.cs`) | `internal set` — no other writer. Feeds `GroundSpeed`. |
| `Declination`, `DeclinationCachePosition` | `FlightPhysics.Update` (`FlightPhysics.cs`) | Recomputed only when the aircraft has moved ~1 nm; out-of-range positions log and skip. |
| `ControlTargets.Target*` (in-phase) | The active phase, each tick | Phases write `ctx.Targets` directly — see [phases.md](phases.md). |
| `ControlTargets.Target*` / `Assigned*` (free-flight) | Command handlers via `CommandDispatcher.ApplyCommand` | `FlightCommandHandler`, `NavigationCommandHandler`, etc. — see [command-pipeline.md](command-pipeline.md). |
| `ControlTargets.AltitudeCeiling` | A controller's at-or-below (`FlightCommandHandler`), the active phase's own cap (`AirspaceBoundaryHoldPhase` level-off), or the solo pilot's Class B cap, which only `AircraftState.StartBravoCap` / `ReleaseBravoCap` / `ReassertBravoCap` write (`PilotProactive.TickBravoCap`) | Read the controller's bound through `AircraftState.ControllerAltitudeCeiling`, which looks past the cap. Every controller altitude command calls `NoteControllerAltitudeCommand`, which ends the cap. See [airspace-database.md](airspace-database.md). |
| `Procedure.*`, `Pattern.*` | Approach / departure / pattern command handlers and the phases they spawn | DSR via-mode, expedite, `LastProcedureSpeedKts`. |
| `Approach.*`, `Clearance.*` | `ApproachCommandHandler`, `DepartureClearanceHandler` | Expectation + deferred clearance state. |
| `Stars.*`, `Eram.*`, `HoldAnnotation.*`, `Voice.*` | STARS/ERAM display command handlers | Display-only mutations; mirrored to CRC. |
| `Track.*` | `TrackEngine` (via the `ActionRouter` track arm on every run kind — the live room included) | Ownership/handoff — bypasses `CommandDispatcher` entirely. |
| `Ground.Hold`, `Ground.AssignedTaxiRoute`, `Ground.CurrentTaxiway`, `Ground.SpeedLimit` | Ground command handlers + `GroundConflictDetector` | `SpeedLimit` is reset each tick before conflict detection. |
| `FlightPlan.RevisionNumber`, `FlightPlan.*` | `SimulationEngine.AmendFlightPlan` (entered via `RoomEngine.AmendFlightPlan` on the server) | `SimulationEngine.AmendFlightPlan` bumps `RevisionNumber++` on every amend, even an empty one (matches CRC). |
| `RepositionCount` | `FlightCommandHandler.ApplyWarp` / `ApplyWarpGround` | Bumped per commanded reposition; `[JsonIgnore]`, not snapshotted. |
| `SpawnedAtSeconds` | `SimulationEngine` at every production spawn path | Tests that call `AddAircraft` directly leave it 0. |
| `CompletedAtSeconds` / `CompletionReason` / `CompletionDetail` | `LandingPhase` (touchdown → `Landed`), `ContactCommandHandler` (CT/MON/FCA → `HandedOff`), `SimulationEngine.DeleteAircraft` (`DEL` → `Dropped`), `SimulationEngine.TickAutoDelete` (an overflight past its exit radius → `Transited`; a departure past the session's `DepartureAutoDeleteDistanceNm` → `Departed`) | Set together; `RemoveAircraft` keys completion off `CompletionReason != Active`, so an aircraft removed unstamped (e.g. a removed live-traffic shadow) is **not** added to the completed-aircraft list. |
| `RunwayOperationCount` | `GroundFrame.LiftOff`; `HelicopterTakeoffPhase` and `HelicopterLandingPhase` (on a runway only); `TouchAndGoPhase`, `LandingPhase` (touchdown); `StopAndGoPhase` (complete stop); `LowApproachPhase` (threshold crossing) | One per runway operation. `LowApproachPhase` counts once per phase, at the threshold of the runway it started over, which a runway change to a diverging runway does not move. |
| `LastRunwayUse` | `GroundFrame.RecordRunwayUse` / `RecordExpectedRunwayUse` / `RecordTouchdownUse` / `LiftOff`, from `TakeoffPhase`, `HelicopterTakeoffPhase`, `TouchAndGoPhase`, `StopAndGoPhase`, `LowApproachPhase`, `GoAroundPhase` and `LiveTrafficAssumer` (assumed while rolling) | A new use replaces the last. A full-stop landing (`LandingPhase`, `HelicopterLandingPhase`) or a rejected takeoff at rest (`RejectedTakeoffPhase`, `RejectedTakeoff`) clears it, as does a touch-and-go or stop-and-go that ends without a liftoff. `WARP` and `WARPG` (`FlightCommandHandler.DropOpenRunwayUse`) drop one with no liftoff yet, still to come or broken off. `GroundFrame.SettleExpectedUse` (each sub-tick) makes a use still to come at the threshold crossing and marks it broken off on a turn away. It removes either when the aircraft is cleared to land or on a final approach or landing phase, or `LastRunwayUse.LongestWakeSeconds` past the predicted crossing. |
| `TowerPlan` | `TowerPlanWriter` (its call sites are the command dispatch, `GoAroundHelper`, `LandingPhase`, `HelicopterLandingPhase`, `PatternExitPhase`, `ScenarioLoader`, `AircraftGenerator` and `LiveTrafficAssumer`) | The controller's stated intent; `LiveTrafficAssumer.Rollback` restores the prior value. |
| `Cid` | `SimulationWorld.AddAircraft` if empty (`SimulationWorld.cs`) | Auto-generates a unique 3-digit CID. |

## Three projections of `AircraftState`

A single field is meaningless until it reaches a consumer, and there are **three independent projections** — adding a field to one does not propagate
it to the others. Decide all three at add-time.

| Projection | Type(s) | Built / restored by | Carries |
|---|---|---|---|
| **Full snapshot / replay** | `AircraftSnapshotDto` (`src/Yaat.Sim/Simulation/Snapshots/AircraftSnapshotDto.cs`) | `AircraftState.ToSnapshot()` / `FromSnapshot()` | The complete durable state — every serialized field above. Round-trips through recordings, rewind, and bug bundles. See [snapshots-and-replay.md](snapshots-and-replay.md). |
| **Live SignalR wire** | server builds `AircraftStateDto` (`yaat-server: src/Yaat.Server/Dtos/TrainingDtos.cs`); client deserializes the same shape into the `AircraftDto` record (`src/Yaat.Client.Core/Services/ServerConnection.cs`) | `DtoConverter.ToTrainingDto(ac, …)` (`yaat-server: src/Yaat.Server/Simulation/DtoConverter.cs`) | A **flattened** per-tick view for the operator client: lat/lon, heading, the resolved phase/route/runway strings, ground state, track ownership, scratchpads, smart-status. Only what the radar/Aircraft-List UI needs — far less than the snapshot. |
| **CRC display** | the `CrcDtos.cs` MessagePack types (`yaat-server: src/Yaat.Server/Dtos/CrcDtos.cs`) | `DtoConverter.ToStarsTrack` / `ToFlightPlan` / `ToTowerCab` / … (`DtoConverter.cs`) | The CRC-facing STARS track, flight plan, ERAM, and Tower Cab views. Each method hand-reads individual satellite fields. |

The live-wire projection is name-distinct on each side: the server *authors* `AircraftStateDto` and the client *deserializes* it into `AircraftDto`.
The two records must stay field-compatible by JSON property name — there is no `new AircraftDto(...)` call anywhere; the client receives it purely via
the SignalR `AircraftUpdated` / `AircraftSpawned` deserialization.

## Structural quirks

- **`Targets` is get-only and restored in place.** `AircraftState.Targets` is `{ get; }` (`AircraftState.cs`). It cannot be reassigned from a snapshot — restore mutates the existing instance via the static `ControlTargets.RestoreFrom(dto, ac.Targets)` (`AircraftState.cs`, `ControlTargets.cs`).

  The same in-place pattern applies to the get-only lists: `NavigationRoute` restores with `Clear()` + `Add` per element (`ControlTargets.cs`), and `PositionHistory` / `DeferredDispatches` are appended into the existing list in `FromSnapshot`. By contrast the satellites are reassigned wholesale (`FlightPlan = AircraftFlightPlan.FromSnapshot(dto.FlightPlan)`, etc.).
- **Two `AircraftType` fields, different drivers.** `AircraftState.AircraftType` (`AircraftState.cs`) is the **physical** type — fixed at spawn, drives physics/performance, the Tower Cab datablock, and the operator aircraft list. `AircraftFlightPlan.AircraftType` (`AircraftFlightPlan.cs`) is the **filed** type — mutable by instructor amendment, displayed by STARS/ASDE-X/strips/ERAM/the FP editor.

  They intentionally do **not** cross-fill. Both expose a `BaseAircraftType` that strips the `H/`/`J/`/`S/` wake prefix via `AircraftState.StripTypePrefix` (`AircraftState.cs`).

## SimulationWorld as the owner

`SimulationWorld` is the live container. Everything funnels through one reentrant `_lock`.

- **`AddAircraft` (`SimulationWorld.cs`)** is **replacement-safe, not append-safe**. It `RemoveAll`s any existing entry with the same callsign (case-insensitive) before appending and logs a warning, then purges any matching `CompletedAircraftRecord`.

  A user-typed VP/DA "ghost" is discarded when a real scenario/runtime spawn arrives with the same callsign — spawn wins. Re-adding a callsign is therefore **not** idempotent state-preserving. (See also the command-pipeline.md pitfall.)
- **`RemoveAircraft` (`SimulationWorld.cs`)** appends a `CompletedAircraftRecord` for any aircraft whose `CompletionReason != Active`, then trims the FIFO to `CompletedAircraftCapacity` (500). The debrief tab reads `GetCompletedAircraft()` after the aircraft leaves the live set. Beside the list, `CompletedExitCount` counts every aircraft that leaves with a reason other than Active or Dropped, through `RemoveAircraft` or as a same-callsign entry `AddAircraft` replaces: uncapped, never purged on re-add, reset by `Clear`, not snapshotted. The soak runner reads it.
- **`Tick` (`SimulationWorld.cs`)** runs `GroundConflictDetector.ApplySpeedLimits` once for the whole set, then loops aircraft calling `FlightPhysics.Update` exactly **once** per aircraft with the supplied `deltaSeconds`.

  It does **not** sub-tick — the 4× physics sub-stepping is driven by `SimulationEngine` (`PhysicsSubTickRate = 4`), which calls `World.Tick` repeatedly with a 0.25 s delta. The local `Lookup` closure is passed in so phases can resolve follow targets; the reentrant lock makes `FindAircraft` callable from inside the tick. See [tick-loop.md](tick-loop.md) for the per-aircraft step order.
- **`PushPlans`** is the `PushPlanStore` the world's constructor takes (required), a derived cache of push-back stand plans that is never snapshotted. A server room passes its own to every world it builds, so it outlives each engine; a world built without a room gets `PushPlanStore.CreateShipped()`.
- **`GetSnapshot` (`SimulationWorld.cs`)** returns a shallow `List` copy — a new list whose elements are the **live mutable** `AircraftState` instances. It is the read-only view every broadcast/projection iterates.
- **Drain surface** — `DrainAllWarnings`, `DrainAllNotifications`, `DrainAllPilotSpeech` (returns `(Callsign, PilotSpeechText)`), `DrainAllPilotReadbacks`, `DrainReadyPilotTransmissions`, `DrainAllApproachScores` (`SimulationWorld.cs`) each empty the corresponding per-aircraft transient list under the lock.

  The frequency airtime serialization (one `FrequencyState` per position in `Frequencies`, drained by `DrainReadyPilotTransmissions`, plus `ExpectPilotReadback` / `AcknowledgeControllerResponse`) lives here too — see [solo-training-pilot-speech.md](solo-training-pilot-speech.md).

## Adding a field to an aircraft — checklist

1. **Pick the right home.** A new field belongs in the satellite whose concern it shares (ground → `AircraftGroundOps`, STARS display →
   `AircraftStarsState`, …), or at top level only if it is genuinely aircraft-wide identity/kinematics. Don't repurpose an existing field — add a new
   one with a clear name and a doc comment.
2. **Pick the category.** Serialized (default), `[JsonIgnore]` runtime-only (then provide a carrier or first-tick rebuild), or a transient drain list
   (then add the matching `Drain*` call in `SimulationWorld`). See the three-categories section.
3. **Wire `ToSnapshot` / `FromSnapshot`** on the owning class and add the property to its DTO. Decide whether a schema-migrator bump is needed — that
   rule is owned by [snapshots-and-replay.md](snapshots-and-replay.md). Non-required init properties on the DTO let old recordings deserialize cleanly.
4. **Decide the live-wire projection.** If the operator client must see it, add it to **both** the server `AircraftStateDto` and the client
   `AircraftDto` record (matching property name) and populate it in `DtoConverter.ToTrainingDto`. Skipping this means the field round-trips in a bug
   bundle but never reaches a running client.
5. **Decide the CRC projection.** If a CRC display must show it, wire the relevant `DtoConverter.To*` method and the `CrcDtos.cs` MessagePack type.
6. **Mind get-only restore-in-place.** If the field lives under `ControlTargets` or another get-only member, restore it by mutating the existing
   instance (extend `ControlTargets.RestoreFrom`), not by reassigning the property.

## Footguns and pitfalls

- **Three projections, not one.** A field added to `AircraftSnapshotDto` (so it survives replay) is **not** automatically on the live SignalR
  `AircraftStateDto`/`AircraftDto` nor in any CRC `DtoConverter` output. It can round-trip in a bug bundle yet never appear on a running client or CRC
  display. Decide all three at add-time.
- **`GetSnapshot()` is a shallow copy.** The `AircraftState` objects inside the returned list are the **live mutable** instances. Callers must treat
  them as read-only — mutating one outside the `_lock` races the tick loop.
- **`Targets` cannot be reassigned.** It is `{ get; }` and is restored via `ControlTargets.RestoreFrom(dto, ac.Targets)` mutating in place. The same
  applies to the get-only lists (`NavigationRoute`, `PositionHistory`, `DeferredDispatches`), which restore via `Clear()` + `Add`.
- **Two `AircraftType` fields with different drivers.** `AircraftState.AircraftType` is physical (fixed at spawn → physics/Tower Cab/aircraft list);
  `AircraftFlightPlan.AircraftType` is filed (mutable by amendment → STARS/ASDE-X/strips/ERAM/FP editor). They do not cross-fill. `BaseAircraftType`
  strips the wake prefix.
- **Per-tick drain lists are an outbox, not durable state.** `PendingWarnings`, `PendingNotifications`, `PendingPilotSpeech`,
  `PendingPilotReadbacks`, `PendingPilotTransmissions`, `PendingApproachScores`, and `PendingObservations` are not in the snapshot tree. Producers
  fill them during the tick; `SimulationWorld.Drain*` empties them after. Don't expect them to survive a replay round-trip.
- **`[JsonIgnore]` fields need a carrier.** `Ground.Layout` is ignored but `Ground.LayoutAirportId` round-trips so the engine can re-resolve the
  layout; `DeclinationCachePosition` rides on `AircraftSnapshotDto.DeclinationCachePosition`. Adding a `[JsonIgnore]` field with no carrier and no
  first-tick rebuild silently loses it.
- **`AddAircraft` replaces, it does not append.** A user-typed FP ghost (and any scratchpads / track ownership on it) is discarded when a real spawn
  arrives with the same callsign, and the matching completed record is purged. Re-adding a callsign is not idempotent. A logged replacement is
  expected when a scenario spawn collides with a ghost; two scenario spawn paths firing for one callsign is a bug.
- **`SimulationWorld` is the only safe mutation surface.** The `_lock` is reentrant so `FindAircraft` is callable from inside `Tick()`, but all field
  mutation outside a tick / handler that already holds the lock is unsafe.
