# Airborne Approach & Pattern Geometry

> Read this before touching anything under `src/Yaat.Sim/Phases/Approach/` or `src/Yaat.Sim/Phases/Pattern/`, the
> traffic-pattern builders (`PatternGeometry`, `PatternBuilder`), `AirborneFollowHelper`, `GlideSlopeGeometry`,
> `HoldingEntryCalculator`, or `ApproachEvaluator`/`ApproachScore`. It documents the *geometry* of the airborne
> approach and traffic-pattern phases — the coordinate sign conventions, the leg state machines, the intercept
> math, holding/PT geometry, and visual following.

## Scope — and what this is NOT

This doc owns the **geometry and the per-tick decision logic** of the airborne phases that fly an aircraft from
vectors / pattern entry down to the seam where the ground rollout takes over. It deliberately does not restate:

- **The phase contract** (`OnStart`/`OnTick`/`CanAcceptCommand`, `CommandAcceptance`, `PhaseRunner` lifecycle,
  auto-append, the four-step snapshot contract) — see [phases.md](phases.md). Its phase catalog lists these phases
  and carries a short "Procedure turns and transition selection" subsection.
- **How a command reaches a handler** (parsing, partial-callsign resolution, dispatch, the queue/trigger machinery)
  — see [command-pipeline.md](command-pipeline.md) and [command-handlers.md](command-handlers.md). This doc only
  names the construction call-sites (which handler builds which phase) and defers the wiring to those docs.
- **Per-tick ordering** — `OnTick` runs inside the physics sub-tick *before* `FlightPhysics.Update`; phases write
  `ControlTargets` and physics consumes them next. See [tick-loop.md](tick-loop.md).
- **The integration math** (turn rate, bank angle, IAS/TAS/GS) and validated performance constants — see
  [flight-physics.md](flight-physics.md).
- **The ground half of an arrival** — `LandingPhase` rollout, `RunwayExitPhase`, the node-based ground stack, and
  the `FinalApproachPhase` final-approach-course alignment ramp — see
  [landing-and-runway-exit.md](landing-and-runway-exit.md). `FinalApproachPhase` is the **seam**: every approach and
  pattern sequence in this doc converges onto it, and it is where the airborne geometry hands off to the rollout.
- **Lateral-alignment go-around** (`FinalApproachPhase.CheckLateralAlignmentGate`, issue #412 follow-up; gated by the **Approach quality** automatic go-around, off it the arrival lands anyway): inside
  1 nm (along-track) of the **live assigned runway's** landing threshold, an aircraft more than 0.08 nm off its
  guidance line (the assigned centerline outright when the approach chain targets a *different* runway — the
  stale-datum case; the ramp-lerped FAC/anchor line when it targets the assigned one, so published offset
  approaches judge against the line they intend), tracking within 45° of the course (established, not mid-join),
  and whose extended ground track will not cross the line by the threshold (`sin(track-off) < |xte|/dist`), goes
  around after 3 s — spoken "going around, we're not lined up", terminal names the runway and offset (7110.65
  §3-10-5.d "aligned with the wrong surface", the ARV automation of §5-14-9; AIM 5-5-5.a.1(b)/(a.2)). The 45°
  establishment window means only a nearby **parallel or small-angle offset** wrong surface is caught — a
  crossing/diverging wrong runway keeps the track outside the window. Commanded tight joins are exempt by
  construction: the establishment window skips base-to-final rollouts and retarget sweeps,
  `RetargetRunway`/`StartWithLateralGateGrace` hold the gate off 30 s (released early once established on
  course) after a sidestep or the #292 low-approach runway change, and CLANDF suppresses it entirely. Marginal
  by-the-threshold realignments are left to `LandingPhase.CheckStabilizationGate` to judge.

## Coordinate primitives you must trust

All airborne geometry is built on three `GeoMath` primitives (`src/Yaat.Sim/GeoMath.cs`). Their sign conventions
are load-bearing; a flipped sign silently sends the aircraft to the wrong side.

| Primitive | Signature | Convention |
|---|---|---|
| `SignedCrossTrackDistanceNm` | `(point, ref, heading)` | **Positive = RIGHT of the reference heading**, negative = left (`GeoMath.cs:143`). Computed as `dist · sin(bearingToPoint − heading)`. |
| `AlongTrackDistanceNm` | `(point, ref, heading)` | **Positive = AHEAD** along the heading, negative = behind (`GeoMath.cs:159`). Computed as `dist · cos(bearingToPoint − heading)`. |
| `BearingTo` | `(from, to)` | Initial great-circle bearing, 0–360° true (`GeoMath.cs:30`). |
| `ProjectPoint` | `(from, heading, distNm)` | Projects a new lat/lon along a heading (`GeoMath.cs:69`). Flat-earth approximation (`NmPerDegLat`). |

Both signed primitives are derived from a single bearing/distance pair: `SignedCrossTrackDistanceNm` takes the
`sin` component, `AlongTrackDistanceNm` takes the `cos`. There are `LatLon`-overloaded forms and `…Raw` forms that
take a raw bearing instead of a typed `TrueHeading`.

**Why this matters:** the entire pattern leg state machine is built on along-track and cross-track measurements
(not waypoint-arrival distance), and the pattern-side / deconfliction / lateral-offset / intercept logic all
depend on getting the right-of-heading sign right per `Left`/`Right` pattern.

## Traffic pattern construction — `PatternGeometry.Compute`

`PatternGeometry.Compute` (`src/Yaat.Sim/Phases/PatternGeometry.cs:168`) builds a `PatternWaypoints` from the
runway, aircraft category, pattern direction, and optional size/altitude overrides. The six waypoints are:

`DepartureEnd` → `CrosswindTurn` → `DownwindStart` / `DownwindAbeam` → `BaseTurn` → `Threshold`,

plus five per-leg headings (`Upwind`, `Crosswind`, `Downwind`, `Base`, `Final`).

The **turn-offset sign** is the inverse of what you might guess from the pattern name (`PatternGeometry.cs:180`):

```
turnOffset = (direction == Left) ? -90.0 : +90.0
crosswindHeading = runwayHeading + turnOffset
baseHeading      = downwindHeading + turnOffset   // downwind = runway reciprocal
```

A **left** pattern (all turns left) uses a **−90°** offset; a **right** pattern uses **+90°**. The waypoints are
then projected:

- `CrosswindTurn` = the **departure end of the runway (DER)**. The upwind length is governed by runway
  geometry, not pattern size: per AIM 4-3-2 the crosswind turn is commenced **beyond the departure end of the
  runway within 300 ft of pattern altitude**, so a smaller pattern keeps the same at-the-DER upwind (and never
  turns crosswind while still over the runway). `UpwindPhase` enforces that gate (see below). An aircraft cleared (CM/DM) below pattern altitude less 300 ft turns crosswind past the departure end once within the capture tolerance of that cleared altitude, rather than holding the upwind for an altitude it was told not to climb to (`UpwindPhase.AtLegalTurnAltitude`). After a pattern-exit departure (CTO MRC/MLC/MRD/MLD) a CM/DM does not move the pattern altitude or the turn point: `FlightCommandHandler.ApplyDepartureClimbTarget` sets only `DepartureClimbTargetFt` on the pending/active `UpwindPhase`/`CrosswindPhase` and `ClimbTargetFt` on the `PatternExitPhase`, so the turn is kept (closed traffic and arrivals still take the CM as the pattern altitude).
- `DownwindStart` = crosswind turn + `patternSize` perpendicular (along `crosswindHeading`).
- `DownwindAbeam` = threshold + `patternSize` perpendicular — the canonical on-downwind reference point.
- `BaseTurn` = downwind abeam + `BaseExtensionNm` along the downwind heading.

**Which "threshold".** `Compute` takes the authored `GroundRunway` (a required parameter — pass `null` only
when no airport map is loaded), and the arrival waypoints — `Threshold`, `DownwindAbeam`, and therefore
`BaseTurn` — are built on `LandingThreshold.Resolve`, i.e. the **landing** threshold. `DepartureEnd` and
`CrosswindTurn` deliberately stay on the **pavement** end: AIM 4-3-2 anchors the crosswind turn beyond the
*departure* end, and pre-threshold pavement is usable for takeoff in either direction (AIM 2-3-3.h.2). At
KSJC 30L (2,537 ft displaced) that is a 0.42 nm shift in the arrival half of the pattern and none in the
departure half. Full datum table: [`landing-and-runway-exit.md`](landing-and-runway-exit.md#displaced-thresholds-which-datum).

**Size/altitude resolution.** `ResolveAuthoredOverrides` (`PatternGeometry.cs:152`) composes a command override
(e.g. TPA/PSIZE) over the airport-authored `GroundRunway` data: command wins, then authored data fills in.
Authored `PatternAltitudeAglFt` is interpreted as **feet AGL above field elevation** and translated to MSL via
`runway.AirportElevationFt` — but it is the airport's *established* pattern altitude, and the AIM 4-3-3.a
category rule is applied to it rather than taking it verbatim: turbine aircraft (Jet/Turboprop) fly
**authored + 500** (AIM 4-3-3.a.2), helicopters stay at or below their absolute **500 AGL** (AIM 4-3-3.a.3),
props fly it as published. With no authored value the category defaults apply (prop 1,000; turbine 1,500;
helicopter 500). A command TPA override wins verbatim for every category — every altitude is flyable, so unlike
the pattern-size flyability floor there is no clamp.

**Past-abeam descent target.** The downwind's past-abeam descent and `BasePhase`'s circuit-entry target both anchor on the **glideslope-intercept altitude at the base-to-final rollout point** — the base extension actually flown plus one turn radius from the threshold (`GlideSlopeGeometry.AltitudeAtDistance`), capped at the current altitude (the aircraft flies base + final, not the base-turn-to-threshold diagonal).

A fixed fraction of TPA would stop tracking the glide path once the flyability floor decouples pattern width from TPA. AIM FIG 4-3-2 key 2 and AC 90-66C §11.4 hold pattern altitude to abeam, and AC 90-66C Appendix A key 2 begins the descent there and turns base at about 45°; AIM FIG 4-3-2 key 3 and AC 90-66C Appendix A key 3 only require the turn to final to be complete at least 1/4 mile out.

Two parts of the profile are this simulation's modelling choices, not FAA text: the downwind and base descend at one gradient along a single straight line to the rollout altitude, and the turn to final is flown level at that altitude. A held or extended downwind stays level instead. The downwind's share and the hold are under "Downwind leg" below.

When a size override is applied, only `BaseExtensionNm` scales **proportionally** by `patternSize / defaultSize` (a smaller pattern has a tighter base leg); the crosswind turn stays anchored at the DER. The resolved size is carried on `PatternWaypoints.PatternSizeNm` so the downwind/base descent geometry uses the actual offset, not the bare category default. Pattern altitude defaults to `runway.AirportElevationFt + CategoryPerformance.PatternAltitudeAgl(category)`.

**Two elevation datums.** `RunwayInfo.ElevationFt` is the active end's **landing threshold** elevation, from the
CIFP (see [navigation-database.md](navigation-database.md#runway-end-elevations-come-from-the-cifp)); a glidepath
is referenced to it, because that is what the TCH is measured above (AIM 5-4-5.m.5(c)).
`RunwayInfo.AirportElevationFt` is the **field**, one value for the airport, and pattern altitude uses it —
AIM 4-3-3 recommends one TPA above the field and the Chart Supplement publishes one value, so the pattern must
not tilt with the runway. Level runways make the two identical, which is why the split only shows on a sloped
field: KASE's thresholds are 140 ft apart. `GoAroundHelper.ResolvePatternAltitude` and the IFR visual downwind in
`ApproachCommandHandler` are pattern altitudes too and use the airport datum; the glidepath sites
(`FinalApproachPhase`, `ApproachNavigationPhase`, `VfrFollowPhase`, pattern *final* entry altitudes) use the
threshold.

**Authored data needs a resolved ground layout.** `ResolveAuthoredOverrides` reads the airport's authored
`patternSize`/`patternAltitude` from a `GroundRunway` — resolved from the **context's** ground layout
(`ctx.GroundLayout` / `DispatchContext.GroundLayout`, which falls back to the assigned-runway airport when the
per-aircraft `Ground.Layout` is unset), not the raw `aircraft.Ground.Layout`. The auto-cycle (`PhaseRunner`) uses
the resolved layout so an airborne pattern aircraft with no cached layout still gets the authored low TPA instead
of reverting to the category default and flying a long, climb-bound upwind (issue #210).

**Runway deconfliction.** `ApplyRunwayDeconfliction` (`PatternGeometry.cs:248`) shrinks the pattern size if the
downwind leg would encroach on a neighboring runway. For each other runway it:

1. Skips the same physical runway and any runway that **physically crosses** this one (`RunwaysCross` —
   segment-intersection of the two centerlines, `PatternGeometry.cs:326`). Converging runways that meet beyond
   their endpoints do not count as crossing.
2. Computes the signed cross-track of the other runway's midpoint relative to this runway's centerline, then flips
   the sign so positive always means "on the pattern side" (Left ⇒ negate). Negative ⇒ opposite side ⇒ no conflict.
3. If the pattern-side distance is inside `patternSize + RunwayBufferNm` (0.15 nm), shrinks the size to
   `crossTrackDist − RunwayBufferNm`, but only if the result stays ≥ `MinPatternSizeNm` (0.4 nm) — otherwise it
   leaves the size alone (a viable pattern can't be fit, so don't bother).

**Flyability floor (issue #412).** After the override/deconfliction resolution — and before the
`sizeRatio`/`BaseExtensionNm` scaling, so the final-approach length grows with the pattern —
`PatternGeometry.Compute` clamps the size to `MinFlyablePatternSizeNm(aircraftType, category, windSpeedKt)`:
`BasePhase.TurnRadiusNm(downwindSpeed + wind) + TurnRadiusNm(baseSpeed + wind)`, using the **per-type** leg speeds
(`AircraftPerformance.DownwindSpeed`/`BaseSpeed`). The downwind→base and base→final turns each consume one turn
radius of lateral room, so any narrower pattern is geometrically forced through the final approach course — at OAK
a PAY3 given the authored 0.5 nm 28L pattern rolled out on the parallel 28R final (AIM FIG 4-3-3 key 7 prohibits
that track; AIM 4-3-3.b sizes the pattern by aircraft performance). The floor **wins over authored data, PSIZE,
and deconfliction alike** — a wide downwind overlying a neighboring runway beats overshooting onto a parallel's
final. Authored/deconflicted sizes are widened silently; an explicitly commanded PS/PATTSIZE below the floor gets a
spoken pilot "unable, can't turn it that tight" transmission from `TrySetPatternSize` (AIM 4-4-1.b — the pilot
informs ATC when unable; AIM 4-3-5 — no unexpected pattern maneuvers; there is no codified numeric-width
instruction in 7110.65 §3-8-1, which is why PS needs a non-standard response).

**ELD/ERD downwind width.** `ELD`/`ERD` take an optional width after the runway (`ELD 28R 3`; a lone argument is always a runway; 0.25–10 NM, `DepartureCommandParser.ParsePatternDownwindEntry`): the downwind's offset from the centreline for that circuit only, held on `PhaseList.CircuitDownwindWidthNm` (snapshotted on `PhaseListDto`, omitted when null) and read ahead of `AircraftPattern.SizeOverrideNm` when `PatternCommandHandler` builds the circuit. A width below the turn-radius floor is refused with `PilotResponder.BuildUnableDownwindWidth`, not widened. It survives a same-runway, same-side rebuild (`MLT`/`MRT`, also after `CLAND`; `EXT`) and is cleared by a side or runway change (the current leg still flies to midfield at the width), a `PS`, `PhaseRunner.AppendNextCircuit` and `GoAroundHelper`.

**Altitude floor (`A025`).** `ELD`/`ERD`/`ELC`/`ERC`/`ELB`/`ERB`/`EF` and `CVA`/`CVAF` take an optional "at or above" altitude token, `A` plus 2-4 digits resolved as `CM A025` is (`PatternFloorToken.TryStrip`; never the first argument, one per command, a known airport id on a `CVA` stays the airport). `CVA`/`CVAF` alone also take the bare digits when the first argument is a runway (`CVA 29R 025`, `PatternFloorToken.TryStripWithBareFloor`; after an airport, `CVA OAK 30` stays a runway out of order), except the token right after `FOLLOW`; the pattern entries need the `A` because their bare numbers are widths and distances. It is held on `PhaseList.PatternAltitudeFloorFt` with a `PatternAltitudeFloorAskedLower` latch, both snapshotted on `PhaseListDto`. The legs keep their lateral path and only raise their vertical target through `PatternAltitudeFloor.Clamp` (`DownwindPhase`, `BasePhase`, `PatternEntryPhase`, `CvaPatternEntry`, `FinalApproachPhase`, and `FlightPhysics.ResolveAltitudeGoal` via `FoldIntoGoal`), climbing to it from below. A new entry or `CVA` without a token inherits it (`PatternAltitudeFloor.Carry`), as do the rebuilds, follow, break-off and hold lists (`CarryOnto`); a new token replaces it. It is cancelled by `CNCLALT`, any `CM`/`DM`/`CMN`/`DMN`, a landing clearance (`CancelForLandingClearance`: `CLAND`, `COPT`, `TG`, `SG`, live or pre-armed; a low approach keeps it and overflies at the floor), any go-around, an instrument approach or military route clearance, and `PhaseRunner.AppendNextCircuit`. Once, when the floor first stops a wanted descent and sits above `FinalApproachPhase.TooHighCheckAltitudeFt` (minimums, else threshold + 200 ft), the pilot asks "still at or above 2,500, request lower" (`CheckRequestLower`). At the missed-approach-point check `DecideAtMap` drops a floor at or below that altitude and lets the aircraft land; a higher one makes the pilot go around "going around, unable to descend" (`PilotResponder.BuildGoingAroundUnableToDescend`). Tests: `Yaat3801PatternAltitudeFloorTests`.
`Compute` therefore takes the aircraft type and current wind speed (`AircraftState.WindSpeedKts`) — wind inflates
the planning speeds because the turn triggers anticipate on ground speed.

A CVA that enters the pattern flies its circuit at 2,000 ft AGL, held in `PhaseList.CircuitPatternAltitudeFt` (snapshot field, ft MSL) beside the downwind width: every rebuild of that circuit on the same runway (MLT/MRT on either side, named or bare, EXT, PS, queued-leg refresh) reads it after the controller's own pattern altitude, and a runway change, the next circuit after a touch-and-go and a go-around clear it.

`Compute` takes one `PatternGeometryRequest` (runway, category, type, wind, direction, plus the required size and altitude overrides, airport runways, authored runway, the room's `ActiveRunways` and a `PatternCommanded`), and `ComputeTransition` takes the already-resolved circuit of the pattern runway, so compression is decided once per circuit. An explicit PSIZE skips deconfliction and the floor above: `PatternCompression.ResolveExplicit` flies it as told down to the compressed floor.

### Pattern compression

`PatternCompression` (`Phases/PatternCompression.cs`) shrinks a pattern that would cross another active runway, after the floor above has run. `PatternCompression.Resolve` first tests the normal circuit (the crosswind turn 0.5 nm past the departure end, the leg widths and base extension the normal circuit settles at, one turn radius outside its plan); a circuit that clears is left alone. Otherwise it searches downward in 0.005 nm steps from the normal size for the widest compressed size that clears every protected runway, pulls in by `RunwayBufferNm`, and never goes under the compressed floor. It is all or nothing: a size that does not clear, or a standing controller speed above the compressed one (7110.65 5-7-4), keeps the normal pattern. AIM 4-3-3.b lets a pilot vary pattern size by performance.

- **Speeds and turn rate.** `PatternCompression.Legs`: downwind `min(normal, Vref + 20)`, base `min(normal, Vref + 10)`, turn rate at 25° of bank at the downwind speed (never under the category's pattern rate), floor = the larger of the arrival radii sum and twice the downwind radius. They ride the circuit on `PatternWaypoints.CompressedDownwindSpeedKts`, `CompressedBaseSpeedKts` and `CompressedTurnRateDegPerSec` (null on a normal circuit); phases read them through `PatternCompression.DownwindSpeed`/`BaseSpeed`/`TurnRate`. The climb off the runway into a compressed circuit holds the capped speed (`HoldClimbCap`, every airborne tick, never over a controller speed).
- **Protected corridor.** A runway counts through its pavement (width) and its extended centerline 1 NM past each end (7110.65 3-9-9.b). A runway that physically crosses the pattern runway is skipped. With the room's active runways set for the airport, only the ends listed count (parallels included); with none set every runway counts. A runway is also left out of `PatternCompression.ProtectedRunways` when it is **by design**: no circuit on that side from 0.30 to 2.5 nm wide (`SomeCircuitClears`, 0.005 nm steps) clears it, so the field's layout makes overflying it unavoidable (KOAK: 28R right traffic vs 33, 28L right traffic vs 28R and 33, 15 left traffic vs 28R and 28L). A by-design runway neither compresses the pattern nor draws the crossing warning below. The silence is a design choice, not a rule from the AIM or 7110.65.
- **Only closed traffic compresses.** `PatternCommanded.NeverCompresses` marks a departure leaving the pattern (CTO MRD/MLD) and the flown runway's upwind of a crossing transition, which takes the compression of the circuit it joins.
- **The warning.** A circuit still crossing after the search carries a `PatternRunwayCrossing` on `PatternWaypoints.RunwayCrossing` (pattern runway, crossed end, tightest flyable = the compressed floor). `AircraftPattern.NoteRunwayCrossing` records it as `PendingRunwayCrossing` when a circuit is first built (never on a lap or waypoint rebuild) unless that runway and side is already in the warned set; `PhaseRunner.VoicePendingRunwayCrossing` voices it on the next tick only while that circuit is still ahead, and only then marks the runway and side warned (`WarnedRunwayCrossings`), so a dropped warning is owed by the next circuit on that runway and side. Wording: [pilot-phraseology.md](pilot-phraseology.md) (`BuildPatternCrossesRunway`).

## Pattern leg state machine — `PatternBuilder.BuildCircuit`

`PatternBuilder.BuildCircuit` (`src/Yaat.Sim/Phases/PatternBuilder.cs:28`) builds the phase sequence from a
`PatternEntryLeg` (`Upwind`/`Crosswind`/`Downwind`/`Base`/`Final`). Each entry leg drops the legs the aircraft
has already passed:

| Entry leg | Phase sequence (before Final/Landing) |
|---|---|
| `Upwind` | Upwind → Crosswind → Downwind → Base |
| `Crosswind` | Crosswind → Downwind → Base |
| `Downwind` | Downwind → Base |
| `Base` | Base (carries `FinalDistanceNm`) |
| `Final` | *(none)* |

Every sequence ends with `FinalApproachPhase` then a landing phase (`HelicopterLandingPhase` for helicopters,
`TouchAndGoPhase` when `touchAndGo`, else `LandingPhase`). `BuildNextCircuit` (`PatternBuilder.cs:84`) builds the
next full circuit from upwind for auto-cycling traffic; `UpdateWaypoints` (`PatternBuilder.cs:101`) re-points the
waypoints of all pending/active pattern phases (used when the pattern is resized live); `SetPendingPatternAltitude` changes only the pattern altitude of the pending phases' own waypoints (used when the pattern altitude changes).

### Runway transitions — `BuildRunwayTransitionCircuit`

Two commands move an aircraft from one runway's pattern into another's: a cross-runway takeoff clearance
(`CTO MRT 28R` from runway 33, "cleared for takeoff rwy 33, make right traffic rwy 28R" —
`DepartureClearanceHandler.ApplyClosedTraffic` detects pattern runway ≠ takeoff runway) and an `MLT`/`MRT` with a
runway argument issued while the aircraft is on an active pattern leg (`TryChangePatternDirection`, below). Both
build the first circuit through `PatternBuilder.BuildRunwayTransitionCircuit(flownRunway, patternRunway, …)`, which
picks one of two shapes by `RunwayGeometry.AreParallelRunways` (same airport, ids normalised so KOAK and OAK match,
headings within 5°, whatever the spacing; `AreCloseParallels` adds the 0.25 nm centerline limit — AIM §5-4-19's
side-step envelope — and classifies only the `EF` sidestep):

- **Parallels** (OAK 28R → 28L, KMSP 30L → 30R at 3,379 ft): `UpwindPhase` → `CrosswindPhase` on *transition* waypoints
  (`PatternGeometry.ComputeTransition`) → `DownwindPhase` (`RejoinTrack = true`) → `BasePhase` →
  `FinalApproachPhase` → terminator on the pattern runway. The transition waypoints are the pattern runway's
  geometry with the crosswind turn anchored at whichever of the two departure ends projects farther along the pattern
  runway's heading, so the aircraft continues the upwind it is on and turns crosswind only once it has cleared
  **both** departure ends (AIM 4-3-2); the downwind start follows from that turn point. When the farther departure end is the flown runway's, the crosswind turn and downwind start are measured from that end's abeam point on the pattern runway's centerline, so the downwind starts one pattern width from the pattern runway; otherwise the pattern runway's own departure end anchors them. No midfield crossing.
- **Crossing runways** (33 → 28R): `UpwindPhase` (waypoints from the **departure** runway) → the shared field-crossing
  prefix (`PatternBuilder`: `MidfieldCrossingPhase` with `InitialTurn` toward the pattern side, waypoints from the **pattern**
  runway, `CrossAtPatternAltitude` — a departure never left the pattern, so AIM 4-3-3.a's entry height does not apply →
  `DownwindPhase` with `RejoinTrack`) / `BasePhase` / `FinalApproachPhase` / terminator (pattern runway). The same prefix
  serves `TryEnterPattern`'s wrong-side entry and the MLT/MRT wrong-side switch, where it inserts `TeardropReentryPhase`
  only when the crossing altitude is actually above the pattern altitude (a jet entering at field + 1,500 ft; never with a controller-assigned pattern altitude, including one a pre-issued clearance carries for this circuit: `TryEnterPattern` builds the wrong-side join after `ConsumePendingLandingClearance` has installed it). Per
  AIM 4-3-2 the departure/upwind leg belongs to the departure runway; downwind/base/final belong to the landing runway.

For a takeoff clearance the departure runway is carried on `PhaseList.DepartureRunway` (read by
`LineUpPhase`/`LinedUpAndWaitingPhase`/`TakeoffPhase`; it outlives the takeoff, so a reader asking which runway the aircraft is on now uses `PhaseList.CurrentPhaseRunway`, the departure runway only during lineup, lined-up-and-waiting, takeoff and rejected takeoff and the assigned runway in every later phase), while `AssignedRunway`/`PatternRunway` hold the pattern
runway (read by the circuit/final/landing phases). Subsequent circuits auto-cycle entirely on the pattern runway
(`BuildNextCircuit`, which reads `PatternRunway ?? AssignedRunway`) — which is why every writer of `AssignedRunway`
that changes the runway (`TryChangePatternDirection`, `ApplyRebuiltPatternChain`) writes `PatternRunway` too; a stale
one built the next circuit on the runway the aircraft had been told to leave. A helicopter's `MLT`/`MRT` naming a runway after takeoff takes that path too (`TryRestateTakeoffClearanceCircuit` leaves a helicopter's takeoff on the plain pattern-direction path), so it moves both `AssignedRunway` and `PatternRunway`.

**Armed pattern runway — `COPT/TG/SG/LA MLT <rwy> [alt]`.** The option clearances take the `CTO` pattern modifier with a
runway (`DepartureCommandParser.ParsePatternModifierArgs` is the shared token parse). `TrySetupTouchAndGo`/`…StopAndGo`/
`…LowApproach`/`…ClearedForOption` stamp `Phases.PatternRunway` (and the direction / altitude override) while
`AssignedRunway` stays the runway the clearance is flown on; `PhaseRunner`'s auto-cycle sees the two differ after the
terminator (or a pattern go-around) and builds `BuildRunwayTransitionCircuit(AssignedRunway → PatternRunway)` instead of
`BuildNextCircuit`, then moves `AssignedRunway` across. A pre-issued clearance (`DCT VPCOL; ERD 28R` then `COPT MLT 28L`)
carries the runway/altitude on `PendingLandingClearance` and consumes them when the entry builds its circuit. An
unplanned go-around voids the clearance the modifier rode on: `PhaseRunner.VoidArmedPatternRunwayOnGoAround` resets
`PatternRunway` to the runway being flown, builds the plain next circuit there and warns the RPO to re-issue
(AIM 5-5-5.a.6 — the pilot requests clearance for specific action after a missed approach); `OTG` is an explicit
standalone instruction and still fires after a go-around. The option readback appends " (crossing midfield)" when the
armed runway is not a parallel, since that transition joins through a `MidfieldCrossingPhase`.
`PhaseClearSummary` labels from `AssignedRunway` only, so an armed modifier never relabels the approach in flight. The
handlers share one carrier for the modifier (`OptionPatternModifier`: direction, runway, altitude) and one body
(`TrySetupOptionClearance`); the parser's `PatternModifierArgs` is a separate, parse-only result type. A pre-issued
modifier naming a runway that is not a parallel warns "… will cross midfield" when the entry builds its circuit.
A `FOLLOW` rebuilds the phase list but carries the armed state across: the pursuit's new list keeps `AssignedRunway`, `PatternRunway` and `TransitionPatternAltitude` (`CommandDispatcher.InstallVfrFollowPhase`), and the join keeps an armed `PatternRunway` (`VfrFollowPhase`, same airport only) and
warns that the follower will leave the sequence after its next terminator; when the follow's runway is the armed one
the arming is satisfied and the join flies the armed deferred altitude. The modifier's runway/altitude tokens resolve through
`Commands/Arguments/` (`RunwayArgument`, `AltitudeArgument`, `CommandArgumentResolver` walking the overload shapes
`[]`, `[Runway]`, `[Altitude]`, `[Runway, Altitude]`): where `Runway` and `Altitude` are both candidates a 1–2 digit token
binds as the runway and an altitude needs 3+ digits; once the runway slot is bound only `Altitude` remains and the
usual shorthand applies (`MLT 15 15`).
Guard: `OptionClearancePatternModifierTests`. `OTG MLT 28L` reaches the same transition through the queue instead
(`BlockTriggerType.AfterCycleTerminator`, see docs/flight-physics.md), firing `MLT 28L` on the fresh upwind.
`MidfieldCrossingPhase.InitialTurn` biases the initial join turn (released once roughly pointed at the join target);
it is null for arrival / wrong-side joins so their established shortest-turn behavior is unchanged.

**`MLT`/`MRT` on an active pattern leg** (`PatternCommandHandler.BuildActiveLegChain`). The runway the aircraft is
flying is read from the active leg's own waypoints (`ResolveFlownRunway` matches the leg's threshold waypoint against BOTH ends of every runway — cross-track ≤ 0.05 nm
from the centreline, along-track within a window clamped to half the pavement so a short strip cannot answer with its
reciprocal, nearest end wins — and returns `ForApproach(end)`; `NavigationDatabase.GetRunways` yields one `RunwayInfo` per
pavement anchored at one end), not from the PhaseList metadata. With a runway switch the aircraft transitions leg to leg
instead of re-entering the pattern from outside it:

| Active leg | Same side | Opposite side |
|---|---|---|
| Upwind | transition circuit above (either direction) | transition circuit above |
| Crosswind | same-side rebuild | wrong-side midfield crossing via `BuildFieldCrossingPrefix` (shared with `TryEnterPattern`: crossing → `TeardropReentryPhase` when the crossing is above TPA, else straight → downwind with `RejoinTrack`) |
| Downwind, parallels (any spacing) | same-side rebuild with `RejoinTrack` (the parallel's downwind is laterally offset) | **crossover at midfield**: the old runway's `DownwindPhase` with `ExitAtMidfield` → `MidfieldCrossingPhase` (`CrossAtPatternAltitude`, `InitialTurn` toward the field = the old pattern's turn sense) → new `DownwindPhase` (`RejoinTrack`) → … Past midfield already: the chain starts at the crossing |
| Downwind, other pairs | same-side rebuild with `RejoinTrack` | wrong-side midfield crossing (unchanged) |
| Base | same-side rebuild | wrong-side midfield crossing (unchanged) |

`CrossAtPatternAltitude` keeps an in-pattern crossover at TPA for every category. The entry crossing (wrong-side
`TryEnterPattern`, crossing-runway departures) puts large/turbine aircraft at the higher of their own TPA and field
elevation + 1,500 ft (AIM 4-3-3.a.2: "not less than 1,500 feet AGL or 500 feet above the established pattern
altitude" — the turbine TPA already is the established altitude + 500, so adding 500 again had jets crossing at
2,000 ft AGL). A controller-assigned pattern altitude (`Pattern.AltitudeOverrideFt`) is flown as assigned by every category (AIM 4-4-10.a), so the turbine floor applies only to an unassigned TPA. The circuit's altitude is resolved before the circuit is built (`CircuitPatternAltitudeOverride`), in this order:
- a pre-issued clearance's pattern altitude, when it names no pattern runway or names the runway being entered;
- then an option clearance's altitude deferred to this runway (`PhaseList.TransitionPatternAltitude`, satisfied by entering that runway's pattern);
- then the standing override.

An option modifier naming another runway (`COPT MLT 28L 20` on the 28R final) leaves this circuit's altitude alone and defers its altitude, or the runway change's clear, to the runway-transition circuit. Any later altitude assignment replaces that deferral: a runway-less modifier, `MLT`/`MRT` with an altitude, or a climb/descend command in the pattern. A go-around or a closed-traffic takeoff voids it. A FOLLOW join onto the very runway an option clearance armed claims the deferral and flies it (YAAT-616): the lead-in, downwind, base, final-sequence and turn-base joins, the spacing turn-out with its no-room extended downwind, and a follow climb-out into that runway all build their circuit at the deferred altitude (`VfrFollowPhase.ClaimSatisfiedDeferral`), which becomes the standing override and is disarmed; a deferred clear (a runway change with no altitude) clears the standing override on that join. CM/DM clears a pending deferral even while the aircraft is in pursuit. A deferral no join claims is dropped with a debug log in `InstallJoinedCircuit`.

Midfield triggers lead by `DownwindPhase.MidfieldLeadNm` (0.05 nm), not the 0.3 nm leg tolerance — on
OAK's 0.9 nm runways the larger lead started the crossover at the departure end. Midfield is
`PatternGeometry.MidfieldAlongTrackNm`: the along-track (threshold origin, downwind heading — the axis
`DownwindPhase` measures every trigger on) of the midpoint between the downwind start and the abeam point, i.e. the
point `MidfieldCrossingPhase` steers to. The abeam point itself sits at along-track ≈ 0, so half *its* along-track
is the threshold, not midfield; the "midfield downwind" reminder and `ExitAtMidfield` both use `MidfieldAlongTrackNm`.
Guards: `ParallelRunwayMltFromUpwindTests`, `ParallelRunwayMltFromDownwindTests`, `Issue7MltCrossRunwayWrongSideTests`
(all on the OAK 28R/28L recording), `IssueCrossRunwayCtoMrtTests` (33 → 28R keeps the crossing).

**The critical model: legs complete on along-track / cross-track, NOT waypoint arrival.** A pattern leg phase does
not "arrive at" the next waypoint — it measures the aircraft's projection onto the leg axis and fires when the
along-track or cross-track crosses a threshold. Editing the waypoints without understanding this trigger model
produces aircraft that overshoot or turn early.

### Downwind leg — `DownwindPhase`

`DownwindPhase` (`src/Yaat.Sim/Phases/Pattern/DownwindPhase.cs`) flies the downwind reciprocal heading at pattern altitude. Its triggers are all measured as along-track distance from the threshold along the downwind heading; the base-turn trigger carries `AlongTrackToleranceNm = 0.3` of slop, the abeam test none:

- **Abeam detection** (`DownwindPhase.OnTick`): when `aircraftAlongTrack ≥ _abeamAlongTrack` (abeam exactly), it sets `_pastAbeam` and begins decelerating from `DownwindSpeed` toward `BaseSpeed`. The descent starts on the same tick only if no hold is in force (below).
- **CVA hold** (`HoldAltitudeUntilAbeamFt`, set by `CvaPatternEntry` on a case C or wrong-side downwind, snapshotted on `DownwindPhaseDto`, omitted when null): the leg targets that altitude (the aircraft's own when cleared) in place of pattern altitude until abeam, so it neither climbs back to pattern altitude nor descends early.
- **Past-abeam descent** (`ApplyPastAbeamDescentTargets`, `StartLineDescent`, `ReplanLineDescent`): AIM FIG 4-3-2 key 2 and AC 90-66C §11.4 hold pattern altitude to abeam the approach end ("maintained until the aircraft is at least abeam the approach end of the landing runway on the downwind leg"), and AC 90-66C Appendix A key 2 begins the descent there and turns base "at approximately 45 degrees from the intended landing point".

  AIM FIG 4-3-2 key 3 and AC 90-66C Appendix A key 3 only require the turn to final to be complete at least 1/4 mile out.

  How the altitude is lost between abeam and the rollout is not FAA text; two **simulation modelling choices** fill it.

  First, the downwind and the base descend at **one ground gradient**, along one straight line from the aircraft's present altitude and position to the 3° glidepath altitude at the rollout point `BasePhase.PlanDescent` plans its own descent to: one turn radius beyond the base trigger's distance out (floored at one turn radius), from the threshold (`GlideSlopeGeometry.AltitudeAtDistance`).

  Second, the **turn to final is flown level** at that rollout altitude: `BasePhase` reaches it where its leg ends, at the start of the turn to final.

  The downwind flies its share of the line: its fixed target at the base trigger is `rollout + (current − rollout) × baseLen / (remainingDw + baseLen)`, where `remainingDw` is the along-track distance to the base trigger and `baseLen` the distance `BasePhase` descends over (`BaseDescentLengthNm`): the 90° downwind-to-base arc of one turn radius, plus the straight base from there to one turn radius from the final centerline, where `BasePhase` ends and the turn to final starts.

  The line is planned at abeam when no hold is in force, or when a hold releases past abeam and short of the base trigger; every later unheld tick re-plans the rate that reaches the target over the downwind left at the present ground speed, capped at `BasePhase.MaxDescentRateFpm`.

  A C172 at KOAK 28R turns base near 663 ft MSL, between its 1,009 ft TPA and the rollout's 320 ft. An aircraft already at or below the rollout altitude holds rather than climbs. A release at or past the base trigger leaves the descent to `PlanDescent`, which plans it from wherever the base starts.
- **Held downwind** (`HoldLevelPastAbeam`): an extended downwind (`IsExtended`), the follow proximity hold and the follow sequencing hold never start the descent. A hold in force at abeam keeps pattern altitude until the base turn or `TB`; a hold that begins mid-descent levels off where it is.

  The level, `min(altitude, TPA)`, is latched once on the first held tick past abeam (`HoldLevelFt` on `DownwindPhaseDto`), so the pattern never ratchets it and the aircraft never climbs back up the pattern; the latch clears when the hold releases and the line descent starts. SA and MNA leave a latched level alone.
- **Controller altitude** (`TrackControllerAltitude`): a CM/DM issued on this leg wins over the profile (AIM 4-4-10.a). A change of `AssignedAltitude` since the leg started is such an assignment: it becomes the leg's altitude (`ControllerAltitudeFt`), a latched hold re-latches at it (climb included), the line descent stops re-planning, and neither abeam nor a hold's release starts a descent away from it.

  An assignment already in force when the leg started is not one; the leg targets pattern altitude from its start. MNA (`RemoveShortApproach`) does not plan the line descent while a controller altitude or a held level stands. A leg restored from a recording without the baseline (`AssignedAltitudeBaselineRecorded` not true) takes the assignment in force on its next tick as the baseline and adopts nothing.
- **Base-turn trigger / completion** (`DownwindPhase.OnTick`): completes when `aircraftAlongTrack ≥ _baseTurnAlongTrack − tol`.
- **Midfield broadcast** (`DownwindPhase.OnTick`): at the midfield point, if no landing clearance, the pilot reminds the controller (solo voices it as delayed pilot speech; RPO mode raises a `PendingWarnings` entry).
- **Armed midfield report** (`REPORT MIDFIELD`, `DownwindPhase.IsMidfieldReportDue` / `ReportMidfield`): fires at the same midfield trigger whatever the landing clearance, once per lap behind `MidfieldReportIssued`, and stands in for that leg's reminder. Wording by position (`MidfieldReportPosition`): within `MidfieldReportBandNm` of midfield, past midfield, or from abeam the threshold on "abeam the numbers".
  A downwind started at or past the trigger reports in `OnStart`; a join (the previous phase is not a `CrosswindPhase`) that hands over within `MidfieldCrossingPhase.ArrivalNm` of it, with `REPORT DOWNWIND` also armed, gives this one call instead of "turning downwind". A same-runway rebuild or 360 copies the latch (`PatternCommandHandler.CarryLapLatches`, which also carries the follow give-up's restart mark); a runway switch starts it clear. A crossover's exit leg (`ExitAtMidfield`) never reports, the parallel's downwind does.

**Short approach (SA).** `ApplyShortApproach` compresses `_baseTurnAlongTrack` to `_abeamAlongTrack + ShortApproachBaseExtensionNm`, clamped via `Math.Max(compressed, currentAlongTrack)` so the aircraft never reverses backward to an already-passed base-turn point.

When SA is **armed before** the leg activates, `OnStart` sets `_pastAbeam = true` to suppress the normal abeam descent trigger and begins descending immediately. `RemoveShortApproach` (MNA) restores the original base-turn from the waypoints; if the aircraft has already flown past it, completion next tick is correct (you can't un-shorten an already-flown pattern).

**Lateral offset (OFL/OFR).** While `LateralOffset` is non-null, `OnTick` overrides `TargetTrueHeading` via `PatternLateralOffsetHelper.ComputeTargetHeading` referenced from the downwind abeam point (which is on the downwind track, not the runway centerline), then holds a parallel track once acquired (`DownwindPhase.OnTick`). Downstream completion logic still uses along-track and is unaffected by the perpendicular dogleg.

### Base leg — `BasePhase`

`BasePhase` (`src/Yaat.Sim/Phases/Pattern/BasePhase.cs`) turns onto the base heading and descends. **Final-turn
initiation** is cross-track based, not along-track: it completes when the cross-track from the extended centerline
drops to within the turn radius (`crossTrack ≤ turnRadiusNm`, `BasePhase.cs:165`), where
`turnRadiusNm = groundSpeed / (turnRate · 62.832)` floored at `MinTurnRadiusNm = 0.15`. This produces a
geometrically correct 90° arc that rolls out on the centerline.

The descent target depends on `FinalDistanceNm` (set by ELB/ERB or by short-approach base entry):

- **With `FinalDistanceNm`** (`BasePhase.cs:78`): the 90° base→final turn translates the aircraft one turn radius
  further along the final, so the **rollout distance is `finalDist + turnRadiusNm`**. The phase aims for the 3°
  glideslope altitude at that rollout distance — `min(currentAltitude, gsAlt)` so it never climbs to capture — and
  computes a descent rate to make it (clamped between the category default and 1500 fpm).
- **Without** (wrong-side / midfield-crossing entry, `BasePhase.cs:107`): the aircraft is already at TPA and the
  final distance is unknown up front, so it falls back to the halfway-between-pattern-and-threshold heuristic.

A follower on base also judges its spacing behind the traffic it follows every tick and may widen the base, turn out to the downwind heading, or go around: see **Spacing on base — `BaseFollowSpacing`** under *Visual following*. A widen holds the present altitude while it lasts and then re-plans the descent from where the aircraft is (`PlanDescent`, the same planning `OnStart` does), to the 3° glidepath at the longer rollout.

### Spacing turns — `MakeTurnPhase` (`L270`/`R270`/`L360`/`R360`/`P270`)

`MakeTurnPhase` (`src/Yaat.Sim/Phases/Tower/MakeTurnPhase.cs`) is a generic, pattern-*un*aware executor: it turns
`TargetDegrees` in a fixed `Direction`, then hands off to whatever phase was queued next. It has no idea it's in a
pattern — it just counts cumulative `|Δheading|` until it's turned enough, holding a `PreferredTurnDirection` bias so
`FlightPhysics` never snaps to the short way (`ResolveDirection` obeys the bias unconditionally). `ComputeExitHeading`
is the only geometry it knows: a 360 rolls out on the start heading; a **270 rolls out 90° *opposite* the turn sense**
(`start ± 90`).

That exit rule is the footgun behind `P270`. `P270` ("plan a 270 for spacing at the next pattern turn") wants the
aircraft to reach the *same* course a normal 90° pattern turn would — but the long way, to burn time behind traffic.
Because a normal pattern turn is 90° *in* the pattern direction, and a 270 rolls out 90° *opposite* its own sense, the
planned 270 must be flown **opposite** the traffic-pattern direction (right traffic → left 270; left traffic → right
270). Turning the pattern's own way instead rolls out 180° off, on the next leg's reciprocal — the aircraft turns
straight toward final (the short way) and points back down the downwind. `TryPlan270`
(`PatternCommandHandler.cs`) derives the direction; assert on the *exit heading* (`== FinalHeading`), not just the
`Direction` label — the label-only test is exactly what let the wrong-way bug ship. The manual `L270`/`R270` verbs take
the direction the controller typed and are not subject to this derivation.

## Pattern entry & re-entry

### Entry classification — `PatternEntryPhase.ClassifyDownwindEntry`

`PatternEntryPhase` (`src/Yaat.Sim/Phases/Pattern/PatternEntryPhase.cs`) navigates to the entry point (descending
to pattern altitude, decelerating to downwind speed) and completes when its `NavigationRoute` drains. The
`PatternEntryKind` (rendered as status text) is classified by `ClassifyDownwindEntry` (`PatternEntryPhase.cs:240`)
from the angular delta between aircraft track and the downwind course, combined with which side of the centerline
the aircraft is on:

| Angular delta | Pattern-side test | Kind |
|---|---|---|
| ≤ 20° | — | `Direct` |
| 20°–60° | on pattern side (within `CenterlineEpsilonNm`) | `FortyFive` |
| 20°–60° | clearly wrong side | `Midfield` |
| > 60° | clearly pattern side | `Midfield` |
| > 60° | otherwise | `Crosswind` |

`CenterlineEpsilonNm = 0.25` is a hysteresis band: aircraft straddling the extended centerline are treated as
on-pattern-side so the classification doesn't whipsaw tick-to-tick. The signed pattern-side distance flips the
runway-heading cross-track by the pattern sign (`Right ⇒ +1`, `Left ⇒ −1`).

### Present-position downwind join — `PatternCommandHandler.IsAtOrPastDownwindEntry`

A downwind entry (`ERD`/`ELD`) normally routes through a `PatternEntryPhase` targeting the abeam entry point with a
lead-in chosen by `ChooseDownwindLeadIn` — a 45° midfield intercept (AIM 4-3-3) vs a straight-in join to the extended
downwind, scored by total heading change with a penalty on any single turn > 120°. The lead-in's `PTN-LEADIN` fix carries `NavigationTarget.ForceFlyBy`, so it is always sequenced fly-by whatever its course change (the 120° fly-over rule applies to every other fix). **Both lead-in candidates project
behind the abeam point**, so an aircraft already alongside the downwind — at/past the entry point along-track (with
`PresentPositionJoinAlongTrackToleranceNm = 0.25` slack), no further than ~1 nm past the base turn
(`PresentPositionJoinBeyondBaseTurnNm`), and laterally within `PresentPositionJoinLateralWidthFactor = 1.5` × pattern
width of the downwind track — would be commanded a U-turn back up the downwind: the "about-face onto a parallel offset
track" of issue #352. Such an aircraft skips the entry entirely: the circuit's `DownwindPhase` gets `RejoinTrack =
true` (the same bounded-intercept re-capture used by wrong-side crossings) and it joins from present position.
Aircraft further out along the extended downwind are **arrivals**, not pattern members, and still fly the normal
45°/extended entry — that far-out geometry is exactly where turning around to enter properly is correct.

### Teardrop re-entry — `TeardropReentryPhase`

An aircraft entering from the wrong side flies a `MidfieldCrossingPhase`, built with its join by `PatternBuilder.BuildFieldCrossingPrefix`. A jet or turboprop crosses at the AIM 4-3-3.a.2 entry height, the higher of TPA and field + 1,500 ft (`MidfieldCrossingPhase.ResolveCrossingAltitude`). The builder inserts a `TeardropReentryPhase` only when that crossing altitude is more than 10 ft above TPA, so there is height to shed: a field authoring a low pattern (OAK 28L, 600 ft AGL).

At a field with no authored pattern the turbine TPA already is field + 1,500 ft, the crossing is flown at TPA, and the aircraft turns straight onto downwind with `RejoinTrack`, as a piston, a helicopter, an in-pattern crossover and a controller-assigned pattern altitude always do. That includes an altitude carried by a pre-issued TG/SG/LA/COPT with no pattern runway or naming the flown runway, which the entry installs before it builds the join. `TeardropReentryPhase` (`src/Yaat.Sim/Phases/Pattern/TeardropReentryPhase.cs`) builds a three-waypoint outbound-then-inbound descent that rejoins downwind at the abeam point via a 45° intercept:

1. **Outbound anchor** = abeam + `CrosswindHeading` × outbound distance (Jet 3.0 / TP 2.5 / else 2.0 nm).
2. **45° lead-in** = abeam + reverse-45°-entry heading × lead-in distance (Jet 2.0 / TP 1.5 / else 1.0 nm).
3. **Abeam** = the downwind abeam point itself (abeam the threshold, not midfield).

The aircraft enters from `MidfieldCrossingPhase` at its crossing altitude.

The teardrop is decided on the pattern altitude standing when the crossing is built, and a queued crossing is decided again when that altitude changes. Every write of `Pattern.AltitudeOverrideFt` goes through `AircraftPattern.SetAltitudeOverride`, which calls `PatternBuilder.ReconcileFieldCrossingPrefix`: the first `MidfieldCrossingPhase` still pending gains or loses its `TeardropReentryPhase` (and the joined downwind's `RejoinTrack`) as the new altitude dictates (CM/DM in the pattern, a runway-less COPT/TG/SG/LA with an altitude, MLT/MRT with an altitude or a runway, a CTO closed-traffic altitude, a runway-transition deferred altitude). A crossing already flying has read the altitude and is left alone.

A write that does not rebuild the circuit (CM/DM in the pattern, a runway-less COPT/TG/SG/LA with an altitude) also brings the queued legs onto the new altitude: `PatternCommandHandler.RefreshPatternWaypointsForAltitude` computes the new pattern altitude once (`ComputePatternWaypoints` for the runway and side of the last pending pattern leg, with the dispatch's ground layout), copies it onto each pending phase's own waypoints (`PatternBuilder.SetPendingPatternAltitude`, which keeps every leg's geometry, so a runway-transition circuit's upwind stays on the departure runway and its crossing, downwind and base on the pattern runway; an active leg already flies the CM through its targets), then runs `ReconcileFieldCrossingPrefix`. The queued crossing, teardrop, upwind, crosswind, downwind and base therefore fly the assigned altitude, not the authored one. A queued teardrop also takes new waypoints on an MLT/MRT.

The route waypoints carry `At` altitude restrictions that step it down across the three points: **TPA + 250**, **TPA + 50**, then **TPA**, each capped at the crossing altitude so the teardrop never climbs above the height it entered at (a turbine pattern altitude between 1,251 and 1,489 ft AGL, from an authored pattern of about 751–989 ft AGL plus the turbine 500 ft, crosses less than 250 ft above TPA and steps down from there). The planner rule applies to these system-generated `At` points: the aircraft reaches each altitude by the point that waypoint sequences (`FlightPhysics.SequencingDistanceNm`), not at the waypoint itself.

After the route drains, `DownwindPhase` takes over with the aircraft already tracking the 45° intercept course.

### Final entry distance (EF) — `PatternCommandHandler`

`EF` ("enter final", `PatternEntryLeg.Final`, no explicit distance) places the join point on the extended
centerline through one of three paths in `TryEnterPattern`:

1. **Close-in aligned** (`isCloseInFinal`, `PatternCommandHandler.cs:158`): aircraft inside the standard
   glideslope-TPA intercept distance, within the close-in angle envelope (`MaxCloseInFinalAngleOffDeg`: 30° at
   ≥2 nm / 20° inside 2 nm / 45° helicopters), and able to descend over the path. It anchors the entry at the
   aircraft's **current position** (a straight-in; `useAircraftPositionAsEntry`).
2. **Altitude-aware "make straight-in"** (`ComputeAltitudeAwareFinalEntryDistanceNm`): aircraft *outside* that
   angle envelope (a diagonal/base join) and on the approach side. The aircraft **descends immediately on the
   diagonal cut-in** toward the runway and joins final as **close to the threshold as it can** while still reaching
   the glideslope altitude by the join — a shortcut, not a fixed base. The helper walks candidate join distances
   outward from the category minimum final (`MinimumPerpendicularBaseFinalDistanceNm`: jet/TP 2.0, piston 1.0,
   heli 0.5 nm) and takes the **first (closest)** at which the aircraft, descending at the category
   `PatternDescentRate` over the diagonal `sqrt(alongGap² + crossTrack²)`, can lose enough altitude to be on the
   3° (6° heli) glideslope at the join. So a low aircraft (or any aircraft with a long diagonal to descend on)
   shortcuts to the minimum final; a higher one — needing more descent room — joins a longer final. It is
   **capped at the aircraft's along-track-outbound distance** so `EF` never routes the aircraft outbound / behind
   its present position (which also makes the loop check inapplicable — the reverse-to-a-far-entry geometry can't
   form — so it is skipped when this distance is set, `PatternCommandHandler.cs:232`). When even the minimum final
   exceeds the along-track cap the helper returns `null`, and the pattern retarget (path 3) or the fixed fallback
   (path 4) handles the geometry. The `PatternEntryPhase` descends to the glideslope altitude at the join
   (`PatternCommandHandler.cs:454`), then `FinalApproachPhase` tracks the 3° slope inbound.
3. **Pattern retarget** (`isPatternRetarget`): a *crossing* aircraft — one outside the close-in angle envelope
   and **not** already tracking outbound — that is *inside* the category minimum final. The diagonal join above
   has already bailed (its along-track cap is inside the minimum final), and the fixed entry (path 4) lies behind
   it, so a straight-in is impossible. `EF` degrades to a **base entry**: `effectiveEntryLeg = Base`,
   `effectiveFinalDistanceNm = ` the aircraft's along-track, `useAircraftPositionAsEntry = true` — the
   ERB-no-distance shape, so `PatternBuilder.BuildCircuit` yields `BasePhase → FinalApproachPhase → terminator`
   from the present position with no `PatternEntryPhase` (#284). Gates: the target centerline is still *ahead*
   (cross-track is closing, not overshot), the along-track exceeds `MinPatternRetargetFinalNm` (¼ nm for
   pistons/helicopters per AIM FIG 4-3-2 note 3; jets/turboprops keep the straight-in floor, which makes their
   retarget window empty so they reject), and the base-descent budget (below) is not `Infeasible`. The base leg's **side is derived from the aircraft's signed cross-track**, not
   from `InferDefaultPatternDirection` — an aircraft north of the 28L centerline flies a *right* base to 28L
   regardless of 28L's default left pattern. Aircraft already in `FinalApproachPhase` for the requested runway are
   excluded (mid roll-out their heading reads as "crossing"; the same-runway continue below owns them).
4. **Fixed fallback**: aligned aircraft *outside* the close-in distance (and explicit-distance `EF`) keep the
   fixed glideslope-TPA entry (`PatternAltitudeAgl / FeetPerNm`) plus the loop-feasibility check.

**Short-final guards (all return before the phase teardown, so the aircraft keeps its current approach — #228).**
An aircraft on very short final is *inside* the fixed entry point, so the paths above would otherwise place the
fixed entry behind it and fly it outbound to re-enter (the "tour of the airspace" bug):
- **Same-runway continue (no-op):** if the aircraft is already in `FinalApproachPhase` for the requested runway,
  near the centerline (`EstablishedFinalCrossTrackNm`) and inside the standard entry distance, `TryEnterPattern`
  returns success ("continuing final") without rebuilding — preserving the live final / glideslope / clearance
  state (`PatternCommandHandler.cs`, right after the parallel-sidestep branch). The angle tolerance spans the
  whole base-to-final roll-out (`EstablishedFinalAngleOffDeg` = 90°), so a mid-turn `EF` is not mistaken for a
  crossing aircraft.
- **Never-outbound reject** (loop-feasibility block, "Unable, short final"). Two sibling conditions, both
  requiring the aircraft to be on the approach side with the fixed entry point behind it:
  - `onShortFinalInsideEntry` — *aligned* (within the close-in angle envelope), near the centerline, inside
    `MinimumPerpendicularBaseFinalDistanceNm`. An aligned aircraft merely *offset* from the centerline is **not**
    short final; it re-intercepts via the far entry, which is the normal way back onto a final it is parallelling.
  - `crossingFinalInsideFloor` — *crossing* the final approach course, not tracking outbound, inside the category
    floor, and not retargetable (path 3 declined it: too steep for its category, too high, or already past the
    centerline). This is the #284 backstop.

  "Tracking outbound" means the ground track lies within `OutboundTrackToleranceDeg` (60°) of the runway
  reciprocal — the downwind leg (AIM §4-3-2.c.4), plus the 45° downwind entry of §4-3-3. That is the only
  aircraft for which an entry point farther from the threshold is the rest of the pattern rather than a reversal;
  a textbook 90° base leg sits a comfortable 30° outside the cone. Upwind and crosswind traffic never reaches
  either condition — it is on the departure side of the threshold, so its along-track-outbound is negative and the
  `acAlongOutbound > 0` term excludes it. A runway argument that already retargeted `AssignedRunway`/
  `DestinationRunway` is restored on this reject.

**Rejects never destroy the phase chain.** `aircraft.Phases.Clear(ctx)` runs only after every reject path,
immediately before the new chain is built. Clearing earlier meant a rejected entry (e.g. `ERB` "too close for
base") left the aircraft with a skipped, dead chain and no current phase at all, flying straight ahead.

**Runway changes void the landing clearance.** A clearance names a runway (7110.65 §3-10-5), so a pattern entry
whose runway argument differs from `ClearedRunwayId` nulls `LandingClearance` + `ClearedRunwayId` (and therefore
also the `touchAndGo` terminator choice). Same-runway re-entry keeps it. Mirrors `TryChangePatternDirection`
(MRT/MLT). `ApplySidestep` returns before this and deliberately *transfers* the clearance — the instrument
approach clearance authorizes the parallel (§4-8-7).

**Wrong-side has a deadband for a same-runway MLT/MRT, not for entries.** `TryChangePatternDirection` decides
through `IsOnWrongSideForPattern`: the signed offset toward the pattern side must fall below
`-WrongSidePatternDeadbandNm` (0.1 nm) before a `MidfieldCrossingPhase` is inserted, so an aircraft essentially on
the extended centerline (climbing out on upwind after a go-around, offset ≈ 0) is *not* wrong-side and rebuilds
standard closed traffic (upwind → crosswind → downwind) instead of banking across the field at 600 ft. The inline
check in `TryEnterPattern` (downwind/base entries) is still `patternSideOffset < 0` with no deadband — deliberately
left alone; the two are meant to differ. A command that also *switches runways* does not turn on the deadband at all:
the aircraft is on a leg of the runway it is leaving, and the transition table above picks the manoeuvre from that leg
(the side only chooses between the crossover and the same-side rebuild on the downwind). Guards:
`BugN500mMltUpwindTurnsLeftImmediateTests` (−0.021 nm on the upwind centerline, bare `MLT`, must not cross) and
`ParallelRunwayMltFromUpwindTests` (the 28R upwind is −0.165 nm off 28L, `MLT 28L` must not cross either).

**Pre-issued clearances fold into the same `standingClearance`.** A `CLAND`/`TG`/`SG`/`LA`/`COPT` issued while the
entry that would build the approach is still *queued* is stored on `AircraftPattern.PendingLandingClearance`
(the entry's runway resolved at issue time, so a contradicting runway is rejected there rather than dropped here).
`TryEnterPattern` **peeks** at it where `standingClearance` is computed — it has to be resolved before `touchAndGo`,
which picks the circuit's terminal phase from the clearance and is passed into `PatternBuilder.BuildCircuit`. The slot
is only **consumed** (`ConsumePendingLandingClearance`) at the build site, past every reject path, so an entry
rejected with "unable, too close for base" doesn't eat the controller's clearance. A live `Phases.LandingClearance`
still wins; the pre-arm only fills the gap. Consumption also voids a clearance whose runway disagrees with the circuit
that built (RPO warning, §3-10-5), which is what makes an orphaned pre-arm safe after a vector drops the queued entry,
and installs the exact `StopAndGoPhase`/`LowApproachPhase` terminal that `PatternBuilder` cannot build on its own.

When the altitude-aware join is capped at along-track but the aircraft still cannot lose its altitude over the
cut-in + final at the category `PatternDescentRate`, `EF` succeeds but raises an `AircraftState.PendingWarnings`
entry ("unable to descend for straight-in … — too high") — a controller-facing advisory, not radio phraseology.
The angle envelope is an airmanship analogy to TBL 5-9-1, not a regulatory VFR-pattern mandate (AIM 4-3-3 does not
quantify an intercept angle).

**Base-descent budget** (`PatternCommandHandler.EvaluateBaseDescent`, used by the `ERB`/`ELB`-no-distance gate and
the pattern retarget gate; the present-position downwind join's simpler excess-above-TPA check shares its speed source and
rate ceiling but has no marginal tier — its fallback is just the longer entry maneuver, not a refusal). It is the predicate of the descent `BasePhase`
actually flies, so gate and phase cannot disagree: speed = the standing `SPD` assignment if any, else
`AircraftPerformance.BaseSpeed(type, category)` (never the category constant — a C208 Caravan is not a Dash-8),
floored at 60 kt (`BasePhase.PlannedSpeedKt`); rollout = along-track + `BasePhase.TurnRadiusNm`; target = the
glideslope altitude at rollout (`GlideSlopeGeometry.AltitudeAtDistance`, TCH included); only the altitude *above* that
target has to be shed, over the base leg (the aircraft's cross-track — final rides the glideslope and is not descent
room; the `EF` diagonal walk above keeps the normal `PatternDescentRate` because `PatternEntryPhase` descends at the
default physics rate, not at a base-leg maximum). The ceiling is `BasePhase.MaxDescentRateFpm` = min(`CategoryPerformance.MaxPatternDescentRate`
(Jet 2000 / TP 1500 / piston 1500 / heli 1000 — the terminal-configuration ceiling, distinct from the normal-profile
`PatternDescentRate`), the rate at `MaxPatternDescentAngleDeg` (jet 6.5° / TP + piston 7.5° / heli 8°) for the planned
speed) — drag limits the path *angle*, so slowing an aircraft never buys descent room. Required fpm ≤ ceiling →
`Feasible`; ≤ 1.5× → `Marginal` (accepted, plus a `PendingWarnings` entry "… high for base to … — may need S-turns or a
go-around"; per AIM 4-4-1.b the pilot requests an amendment rather than refusing the leg, and the too-high-at-MAP auto
go-around is the fallback); beyond → `Infeasible` (`ERB`: "Unable, too high for base"). `BasePhase` plans its own
descent from the same helpers — planned speed, `AltitudeAtDistance` target, `MaxDescentRateFpm` clamp — and sizes it
over its actual cross-track at start rather than the nominal pattern width (#401).

## Approach intercept — `InterceptCoursePhase`

`InterceptCoursePhase` (`src/Yaat.Sim/Phases/Approach/InterceptCoursePhase.cs`) flies the assigned intercept
heading until the aircraft captures the final approach course (FAC), then hands off to `FinalApproachPhase`. It is
built by JFAC (vectored), the **implied-PTAC** branch of CAPP (on present heading, no nav route), and PTAC — see
construction call-sites below.

**Turn anticipation.** Rather than waiting to cross the centerline, the phase computes a lead distance equal to
the turn radius (`turnRadiusNm = groundSpeed / (turnRate · 62.832)`) and begins the capture turn when
`crossTrack ≤ leadDistNm`, provided the intercept is legal (`InterceptCoursePhase.OnTick`). This prevents lateral
overshoot and hands the (possibly still-turning) aircraft to `FinalApproachPhase` early so the turn-on completes
under lateral tracking. There is also an already-on-course fast path
(`crossTrack < AlreadyOnCourseThresholdNm = 0.15`; it runs before the lead check, and is skipped for a capped vectored-CAPP join) and a sign-flip centerline-crossing detector
(`InterceptCoursePhase.OnTick`) as the fallback when anticipation didn't fire.

**Capped join (vectored CAPP).** An `InterceptCoursePhase` with `ReportsOvershoot` (a CAPP's relaxed join on a usable vector, never JLOC/JFAC, PTAC/PTACF or CVA) whose turn onto the course exceeds `CappedLeadCutDeg` (30°, the TBL 5-9-1 row; a YAAT judgement) starts its turn at `TurnShape.CappedInterceptLeadNm`, the lead a 30° cut needs, instead of `InterceptLeadNm` (`InterceptCoursePhase.CaptureLeadNm`, `IsCappedJoin`). It therefore goes through the course by about R·(cos 30° − cos θ) and corrects back under `FinalApproachPhase` lateral tracking. The 0.15 nm already-on-course band never captures a capped join: a slow aircraft's capped lead lies inside it. At capture the phase arms `FinalApproachPhase.ArmOvershootReport` with the side the join came from; `CheckOvershootReport` reports once (`PilotResponder.BuildWentThroughFinalCourse`, via `RouteByTunedPosition`, never an unable) when the far-side offset passes full-scale deflection, `atan(350 ft / runway length)` from the antenna at the runway's far end (AIM 1-1-9.b.2; `DefaultFullScaleHalfAngleDeg` 2.5° without a runway length, without a localizer, or on a back course). The report ends once the track rolls out within 5° of the course, on a runway retarget or sidestep, or back on the original side. `ApproachCommandHandler.AdviseSteepVectoredCut` gives the instructor the 5-9-2 advisory at issue.

> **Glideslope descent waits for lateral establishment, not capture.** The early/anticipated capture hands off
> while the aircraft may still be a full category gate off the FAC (30°, 45° for a helicopter);
> `FinalApproachPhase` does **not** start the glideslope
> descent (`_gsCaptured`) until the aircraft is laterally established — its ground track within `GsEstablishedHeadingDeg = 5°` of the
> FAC **and** within `GsEstablishedCrossTrackNm = 0.15 nm` of centerline (`IsLaterallyEstablishedForGs`). This
> reproduces "maintain until established on the localizer, cleared ILS" (AIM 5-4-7 / 7110.65 5-9-4): the aircraft
> holds the assigned altitude through the turn-on, then descends. The gate is bypassed when there is no approach
> clearance (pattern/visual turning final), for pattern traffic, for visual approaches (`VIS` prefix), and for
> forced intercepts (`InterceptCaptureAngleDeg` beyond the category's own bust-through gate — those intentionally
> S-turn back and would otherwise be stranded high; a helicopter force-captured at 35° is inside its 45° envelope,
> joins cleanly, and so stays behind the gate). The 91.117 250-kt cap and the level-off-then-intercept-from-below
> logic are unchanged.

**The three heading-diff checks (mag-var tolerance).** The capture/bust-through decision must tolerate the gap
between the published FAC, the runway-number heading, and the controller's assigned magnetic heading. A two-way
comparison reintroduces a false bust-through bug, so the effective diff
(`InterceptCoursePhase.ComputeEffectiveHeadingDiff`) takes the **minimum** of:

1. **Aircraft true heading vs FAC** — `aircraftHeading.AbsAngleTo(FinalApproachCourse)`.
2. **Aircraft *magnetic* heading vs runway-number heading** — both magnetic. The runway is parsed from `ApproachId` by
   `RunwayIdentifier.FromApproachId` (`I12 → 120°`, `ILS28R → 280°`, `L04L → 40°`, `I29RY → 290°` — the vNAS
   multiple-approach letter after the designator is ignored; `RunwayNumberHeading()` re-derives it per call, nothing
   is cached or snapshotted). A runway number is a magnetic figure: comparing it with the *true* heading (the
   pre-#429 code) was 13° too lenient at KFAT and too strict under west variation. Absent when the id carries no
   runway (`VDM-A`).
3. **Assigned magnetic heading vs runway-number heading** — both magnetic, so mag variation cancels (e.g. rwy 12
   at 150° mag: true heading ~163° vs FAC 130° = 33° fails, but assigned 150° vs rwy 120° = 30° passes). The
   heading is the phase's own `AssignedInterceptHeading`, captured by the install site (CAPP implied-PTAC, PTAC,
   JFAC/JLOC) *before* the clearance nulls `Targets.AssignedMagneticHeading` — reading the live target here is a
   dead check, because the approach clears it before the first tick (issue #429: `FH 260` onto `I29RY` busted at
   32.9° with both leniencies silently inert).

Checks #2 and #3 are proxies for the FAC and apply **only on an aligned straight-in**: when the magnetic FAC is more than
`AlignedFinalToleranceDeg` (10°) from the runway-number heading — an LDA/SDF/LOC-BC offset final — the effective diff is
check #1 alone, otherwise `Math.Min` would authorise a cut far outside TBL 5-9-1 against the course actually flown.

In the anticipation branch, check #3 is gated on the aircraft having actually *reached* the assigned heading
(within 5° via `onAssignedHeading`) so a mid-turn aircraft isn't waved through prematurely
(`InterceptCoursePhase.OnTick`).

**The bust-through gate is per-category.** `InterceptAngleLimits.BeyondGateAngleForCategory` returns 30°, or
45° for `AircraftCategory.Helicopter` — TBL 5-9-1's "2 miles or more" row reads "30 degrees (45 degrees for
helicopters)". If the aircraft crosses the centerline with the effective diff beyond its category gate,
`HandleBustThrough` clears the approach phases and `ActiveApproach` and the pilot reports it like any other
refusal (`PilotResponder.BuildUnable` → `RouteByTunedPosition`: TTS "unable, passing through the localizer"
in solo mode, an amber warning "unable, passing through the localizer — I29RY." for an RPO, green when pilot
speech is shown) — never the grey Response channel. The safety timeout (`InterceptCoursePhase.DefaultTimeoutSeconds`, 180 s; flying parallel and
never crossing) drops the clearance the same way but says **"unable to intercept the localizer, request vectors"** — an
aircraft that never reached the course must not report passing through it. A visual join on an assigned heading times out at its
predicted time to the centerline plus 60 s (never under 180 s) and says **"unable to join the final for runway {runway}, request vectors"**.
Helicopters do reach this phase — PTAC/CAPP/JAPP (`ApproachCommandHandler`) and JFAC (`NavigationCommandHandler`)
all build `InterceptCoursePhase → HelicopterLandingPhase` for rotorcraft — so a hard-coded 30° here refuses a
legal 30–45° helicopter cut.

> `InterceptAngleLimits` (`src/Yaat.Sim/Phases/InterceptAngleLimits.cs`) is the single home for TBL 5-9-1, used
> by the bust-through gate, the `ApproachScore` legality verdict, and the forced-intercept glideslope bypass.
> `PatternCommandHandler.MaxCloseInFinalAngleOffDeg` deliberately does **not** route through it: it gives
> helicopters 45° at any distance, because it is an airmanship analogy for VFR pattern entry rather than the
> regulatory vectoring limit (see the pattern-entry section above).

**`ForcedIntercept` (PTACF / implied-PTAC in CAPPF).** When `ForcedIntercept` is set, `maxAlignmentDeg` is raised
to **180°**, which makes the bust-through branch unreachable: the aircraft captures the FAC at *any* angle,
overshoots laterally, and S-turns back under `FinalApproachPhase`. Don't assume the category gate is always active.

**Parallel-offset anchor.** For parallel-offset approaches (e.g. KDCA LDA-X 19, KCCR X19R) the FAC line does not
pass through the threshold. The phase measures cross-track against `ActiveApproach.FinalApproachAnchorLat/Lon` when
set, falling back to the threshold otherwise (the `InterceptCoursePhase` anchor fields). `FinalApproachPhase` uses the same
anchor. Code that hard-codes the threshold breaks offset approaches.

**Speed anticipation.** Inside `SpeedAnticipationThresholdNm = 2.0` the phase only ever slows: the target is
`min(current target ?? IAS, 1.3 × FAS)` (`InterceptSpeedFasMultiplier`), not FAS itself — at 250 kt the turn radius is
too large and would overshoot. An approach clearance has released any assigned speed (7110.65 5-7-1.d; AIM 4-4-12.g), so
an aircraft already slower than 1.3 × FAS keeps its speed (`FinalApproachPhase`'s FAS stage raises it to Vapp later,
rather than the intercept speeding it up), while one faster still slows to 1.3 × FAS. The intercept's spacing restore
(`AirborneFollowHelper.CheckLeadLifecycleRestoringSpacing`) is capped at the speed the follower already flies, so it never
raises it either.
`FinalApproachPhase` bleeds the rest to Vref closer in — at a **per-aircraft distance**, not a fixed one (see the
FAS-reduction-variety note below).

**Uncontrolled long-final schedule.** With no ATC speed, `FinalApproachPhase` runs three stages ahead of the Vref
bleed, each fired once at the kinematic trigger that lands the bleed on its reach gate
(`TickPreConfigurationStages` / `TickApproachFlapStage`): **clean → approach-flap** (`FinalApproachSpeedSchedule`:
clean ≈ Vref+70 capped 240 heavy / 220 large / 210 regional jet, approach-flap = `max(1.3·Vref, min(clean−25,
Vref+45))`, settled by a per-callsign 9 ± 1.5 nm gate for jets, 8 ± 1 nm turboprops, no stage for pistons), then
**→ 1.3·Vref** by `ConfigReachGateNm` (5 nm), then **→ Vref** by the per-aircraft reach gate. Stages are additive on
Vref like airline flap schedules, so a B744 (Vref 157) flies ~227 → 204 → 204 → 157 while an E75L (126) flies
~196 → 171 → 164 → 126 — nobody at 250 on final, nobody at 180 at 10 nm, spread by type. The `FlapSet` latch
persists in `FinalApproachPhaseDto` (seeded from `ConfigSet`/`FasSet` on older snapshots). `OnFinal` spawns and the
generator in-trail spacing ceiling (`ArrivalSpacingManager.ScheduledFinalSpeedKts`) evaluate the same schedule at
the spawn / current distance. Authority: 7110.65 §5-7-1.a.3(d) (keep aircraft clean as long as circumstances
permit), §5-7-1.c/d (approach clearance cancels assigned speed; pilots fly their own approach speeds), §5-7-3.c and
AIM 4-4-12 (210 / 170 kt jet floors), 14 CFR §91.117 (250 below 10,000).

A final that starts inside the FAS trigger (a close-in start) sets no speed in `OnStart`: `OnTick`'s first FAS stage sets Vapp, wind included, as a crossing into the trigger does. A plain assigned speed is released at the 5 nm final gate first; a forced one (`SPEEDF`/`SPDN`) keeps flying.

> **FAS reduction is per-aircraft.** `FinalApproachPhase`'s two-stage decel (config `1.3·Vref`, then Vref) no
> longer settles every aircraft at the same fixed distance. When the scenario has variety enabled, each aircraft's
> reach gate is lazily assigned on first final approach (`FinalApproachPhase.EffectiveFasReachGateNm` →
> `FinalApproachSpeedVariety.ComputeReachGateNm`, a deterministic right-skewed distribution over callsign: floor
> 2.0 NM competent, median ~3.0, cap 5.0) and stored on `AircraftApproachState.FinalApproachFasReachGateNm`; both
> gates then slide outward together preserving the current offsets. This reproduces the live-network spread where
> pilots slow to Vref anywhere from tight-and-competent out to a draggy early slow-down that compresses the arrival
> stream.
>
> The enable flag is `SimScenarioState.FinalApproachSpeedVarietyEnabled` (threaded via `PhaseContext`): **off by
> default**, turned on by the server for every live session, and captured in the recording's snapshots so replays
> reproduce the same variety while pre-feature recordings (flag off) replay with the original uniform ~2.0 NM
> floor. Gating on the scenario flag — not a bare per-callsign hash — is what keeps existing recordings replaying
> byte-for-byte (replay re-simulates from the scenario JSON, so an ungated hash would retroactively alter them).
> See [flight-physics.md](flight-physics.md) and the `FinalApproachPhase` constant comments.

**Capture & intercept legality.** `Capture` records the capture distance/angle on the clearance
(`InterceptCaptureDistanceNm`/`InterceptCaptureAngleDeg`) and runs `CheckInterceptLegality` against the approach
gate (see scoring below). VFR, visual (`VIS…`), and pattern traffic skip the §5-9-1 check. `Capture` also records `InterceptCaptureJudgedAngleDeg`, the angle by the capture rule (the same minimum as the three heading-diff checks above, measured on the capturing heading), which the grade judges. A JFAC/JLOC join captured while `LateralInterceptOnly` is still set (no approach clearance in force) sets `InterceptCapturedOnJoin`, runs no `CheckInterceptLegality` and so draws no "Illegal intercept" warning; a CAPP after the join clears `LateralInterceptOnly`, and the next capture is checked and graded.

## Approach-fix navigation — `ApproachNavigationPhase`

`ApproachNavigationPhase` (`src/Yaat.Sim/Phases/Approach/ApproachNavigationPhase.cs`) flies a CIFP fix sequence
(IAF → IF → FAF) and completes at the last fix, handing off to `FinalApproachPhase`. Key behaviors:

- **Fly-by anticipation vs fly-over** (`ApproachNavigationPhase`): a fly-by fix with a following fix uses
  `FlightPhysics.ComputeAnticipationDistanceNm` to start the turn early; inside the anticipation zone it sequences
  once the aircraft is along-track *past* the waypoint toward the next fix. A fly-over fix
  (`IsFlyOver`) sequences only on physical arrival within `FixArrivalThresholdNm = 0.5`, except that a published fly-over fix with a leg after it, other than the FAF and MAP, is flown over (`FlownOverAtPassage`, `PublishedFlyOverWithALegAfter`): its target carries an inbound course and it sequences at passage, so the turn never starts before the fix (AIM 1-2-1); the FAF and MAP keep the 0.5 NM line.
  A leg's fly-over flag does not count when the next leg is a course reversal (HF, HM, HA, PI; `ApproachCommandHandler.CountsFlyOver`, `IsCourseReversal`), where it codes only the hold or procedure-turn entry, so the fix is flown by when the reversal is skipped.
  This phase keeps its own CIFP fly-by logic and does not apply the 120° `FlightPhysics.MaxFlyByCourseChangeDeg` limit that route navigation does.
- **Continuous descent** (`ApplyContinuousDescentTarget`): each tick it sets
  `TargetAltitude` to the published 3°/6° glideslope altitude at the current distance from threshold, **bounded
  below** by the floor in force, the next fix's `AtOrAbove`/`At`/`GlideSlopeIntercept` constraint (and the lower bound of a
  `Between`), not the highest remaining one (`SegmentFloorFt`). An earlier fix's floor applies only while the aircraft is short of abeam it, within 1 NM of the direct track and more than 0.5 NM away (`EarlierFloorInForce`). The target is also **bounded above**: up to and including the FAF the aircraft descends to meet each at-or-below, window-top and mandatory altitude (published or the controller's) by its fix, never more than 300 ft/NM above it (`CeilingFt`; the 7110.65 4-8-1.h.2(a) NOTE planning rate). Inside the FAF it flies the 3° profile, and a runway or step-down `At` never pulls it lower. The target never climbs to capture the profile from
  below, except to climb back to the highest published floor (`HighestPublishedFloorFt`) once a held altitude is released. The controller's `AssignedAltitude` caps it, unless it is held until established (below), when it is flown as given.
- **Entry and crossings** (`ApproachCommandHandler`): `SelectBestTransition` picks the transition, then `TrimToNavRouteConnection` (the immediate path as well as the deferred one) starts its fixes at the first fix on the aircraft's `NavigationRoute`, and a JAPP with none on the route falls to `TrimToNearestEntry`. `BuildApproachFixesWithTransition` merges adjacent legs at one fix into one `ApproachFix` (the arriving leg's altitude, fly-over if any leg flies over). `CarryControllerCrossings` puts a controller's `CFIX` on the approach fix of that name, replacing its published restriction there only, with its speed only when given in the clearance's own transmission; no revert is stored. `AddNavigationAndHold` assembles the phases.
- **A direct to a fix of the cleared approach re-points the phase** (`ApproachDirectTo`, `RejoinAt`): the fixes before it are skipped and the approach clearance stays (AIM 5-4-6.h). A hold-in-lieu or procedure turn before the fix leaves the chain with them, one at or past it is flown; an off-path direct holds the assigned altitude until the fix while it still governs (the target equals it, or the aircraft is within 100 ft below it or above it), climbing or descending to it, else the present altitude rounded down to 100 ft (`ApproachAltitudeHold.HoldAssignedOrPresentAltitude`), unless the skipped fixes lie on the published path (`ApproachOnPath.OnPublishedPath`), when the descent by the published altitudes continues. A fix on another transition switches `ApproachClearance.TransitionName` and rebuilds the chain from the procedure with that transition's hold-in-lieu or procedure turn (NoPT honoured), and a fix a JAPP trimmed off is prepended back; a direct to the procedure turn's own fix while in the turn is a no-op. A direct to several fixes keeps the approach under the same rule (last typed fix a procedure fix a single-fix direct would keep, typed procedure fixes in procedure order, no lead-in fix flown): the lead-in fixes are flown first, then the approach from the last fix, with no hold at a lead-in IAF, and a held altitude stands through a lead-in with no published segment or to a procedure turn flown first (`ApproachNavigationPhase` `KeepsAltitudeHold`). From a vectored intercept of the cleared approach (`InterceptCoursePhase`), a fix of the procedure outside the final approach fix rebuilds the chain in place of the intercept, with the hold-in-lieu (one circuit unless straight-in) or procedure turn when it is that fix. A constrained DCTF's crossings and each CFIX of the block are written on the chain after the direct (`ApproachDirectCrossings`), a published floor kept, a refused one read back as unable; an enroute lead-in with a crossing holds the crossed altitude (or the same-transmission maintain) to the first approach fix. On the final, a crossing of a kept direct is judged by `ApproachFinalCrossings`: outside the FAF it is held as the assigned altitude until the FAF, inside it the 3-degree path must meet it within 100 ft or it is unable. Details and the cases that still cancel: [phases.md](phases.md) (Commands on an aircraft cleared for an approach).
- Remaining fixes are appended to `NavigationRoute` with their speed restrictions so
  `FlightPhysics.UpdateSpeedPlanning` can look ahead; altitude is owned by the continuous-descent path, not the
  route.
- **Fix speeds keep their CIFP type** (`ApproachFix.SpeedType`, "at or below" when the source carries none). The speed flown toward a fix is `FixSpeedFlown`: the lower of the aircraft's own speed and an "at or below" maximum (a C172 on KOAK I28R flies about 110 kt at GROVE, not 200; a faster aircraft slows at its usual point), its own speed but not below an "at or above" minimum, an "at" speed itself, or for a follower or a type that cannot fly it the lower of its own speed and the "at" speed, each capped at the type's maximum operating speed. It is also the follower's spacing ceiling. Under an ATC speed (`HasExplicitSpeedCommand`) `NavigateToCurrentFix` writes neither the fix speed nor the spacing ceiling: the aircraft keeps the ATC speed (7110.65 5-7-2.e) unless the fix carries a controller's crossing speed (`ApproachFix.SpeedTransmissionId`, stamped by `StampCrossing` and the clearance's `CarryControllerCrossings`, the same stamp as `IsControllerSetSpeed`), which is still flown. A later speed instruction or an approach clearance gives an earlier transmission's chain crossing speed its published speed back (`NavigationCommandHandler.RestoreChainCrossingSpeeds` → `ApproachNavigationPhase.RestorePublishedSpeedsOfEarlierCrossings`), one stamped by a later transmission staying. The look-ahead half is in [flight-physics.md](flight-physics.md) (speed planning).

### A controller's altitude held until established — `ApproachAltitudeHold`

`ApproachAltitudeHold` (`src/Yaat.Sim/Phases/Approach/ApproachAltitudeHold.cs`) is the altitude half of "maintain X until established" (AIM 5-4-7.f) for the five instrument-approach legs (`IsApproachPhase`).

`CommandDispatcher.ApproachAltitudeVerdict` sends a CM, DM, forced altitude or `EXP <alt>` on such a leg to `HoldIfOutsideFaf` (outside the published final approach fix: the approach is kept) or cancels the approach (inside it). The hold is the `ApproachClearance.AltitudeHeldUntilEstablished` flag, so it survives phase advances.

While it is set, `ApproachNavigationPhase.ApplyContinuousDescentTarget`, `ProcedureTurnPhase` (`EnsureMinimumAltitudeTarget` and the outbound altitude gate) and `FinalApproachPhase` fly `AssignedAltitude` instead of the published altitudes, even below a published floor or the procedure turn's minimum, and even as a climb.

`Release` clears the flag and `AssignedAltitude` and the published altitudes resume. It runs when approach navigation sequences its next fix (before the fix's AT triggers fire), at glideslope capture, and when `FinalApproachPhase` finds the aircraft inside the published FAF.

`FinalApproachPhase.UpdateGlideslopeCapture` captures the glideslope while held only when the aircraft is level at the held altitude (`HeldAltitudeLevelToleranceFt` = 20 ft) and the glideslope is within `GsCaptureWindowFt` = 50 ft of it, above or below: an aircraft held above the glideslope keeps the altitude until the published FAF, then descends to the glideslope from above. A hold set after capture clears `_gsCaptured`.

### Inside the FAF: two tests — `FinalApproachFix`

`FinalApproachFix` (`src/Yaat.Sim/Phases/Approach/FinalApproachFix.cs`) shares one established-on-the-final check (along-final at or beyond the threshold, within `OnFinalMaxCrossTrackNm` of the centerline, distance to the landing threshold) and differs in the distance limit.

`IsInside` limits to `ApproachGateDatabase.InsideFafLimitNm`, the published FAF capped at 5 nm: the speed rule's test (7110.65 §5-7-1.b.4) and the cross-runway `FOLLOW` refusal's. `IsInsidePublishedFaf` limits to the published FAF distance uncapped (`ApproachGateDatabase.InsideFafCeilingNm` when the runway has none): the altitude hold's test, so an aircraft between 5 nm and a farther FAF is still outside. The go-around's rule is `IsWithinFafDistanceOnCourse`: distance only, along the cleared procedure's final approach course from the landing threshold (past the threshold counts as inside), within the procedure's own FAF distance, else the runway's published FAF distance, else 5 nm.

`ApproachGateDatabase.ScopedOverride` swaps in a per-async-context gate table for a test, leaving the process-wide one alone.

## Holding patterns — `HoldingPatternPhase` + `HoldingEntryCalculator`

### Entry-sector classification — `HoldingEntryCalculator`

`HoldingEntryCalculator.ComputeEntry` (`src/Yaat.Sim/Phases/HoldingEntryCalculator.cs:17`) picks the AIM 5-3-8
entry (Direct / Teardrop / Parallel) from `theta = (aircraftHeading − inboundCourse) mod 360`:

| Hold direction | θ < 110° | 110° ≤ θ < 250° | θ ≥ 250° |
|---|---|---|---|
| **Right** (standard) | Direct | Teardrop | Parallel |
| **Left** (non-standard) | Parallel | Teardrop | Direct |

> **Note on the "70°" comment.** The class doc-comment calls this "the 70-degree sector rule," referring to the
> AIM teardrop sector being centered 70° off the holding side. The *code* uses **110°/250°** boundaries (the
> standard ±70°-from-the-non-holding-direction sector layout expressed as θ relative to the inbound course). Trust
> the 110/250 boundaries in the code, not the literal "70" in the comment.

### The hold state machine

`HoldingPatternPhase` (`src/Yaat.Sim/Phases/Approach/HoldingPatternPhase.cs`) runs a **seven-state** machine
(`HoldState`): `NavigatingToFix → EntryOutbound → EntryReturn → TurnToOutbound → Outbound → TurnToInbound →
Inbound`, then loops. It **never self-completes** unless `MaxCircuits` is set (1 for hold-in-lieu of procedure
turn); most RPO commands exit via `ClearsPhase`, while CM/DM/Speed/Mach are allowed without leaving the hold.

A hold-in-lieu built by CAPP/JAPP anchors at the IAF the aircraft enters at and starts when it reaches that fix (`ApproachNavigationPhase` does not run first; the nav route lists the fixes past the hold meanwhile). Past the fix `HoldAltitudeFt` is the altitude it flies: the hold leg's published minimum whatever crossing the controller gave at the fix, climbing to it when below, set each tick by `FlyHoldInLieuAltitude` unless `ApproachAltitudeHold` holds a controller's altitude. It is null for every other hold. CAPPSI/JAPPSI, a heading intercepting final and a NoPT segment build no hold-in-lieu.

A CIFP hold leg's (HA/HF/HM) course field is the **inbound** holding course.

The hold-in-lieu (`BuildHoldInLieuPhase`) and the missed-approach hold (`ExtractMissedApproachHold`) convert it to true with the published-course declination above, taking the navaid of the preceding leg that ends at the same fix when the hold leg names none: KCCR X19R's `HM REJOY 195.0` → 212.0°T (SGD E017), KACV R01's `HF SEGVE 012.7` → 030°T (no navaid, KACV E017), KMOD I28R's `HF ZELAT 288.1` → 304°T (IMOD, KMOD E016). `InboundCourse` is an int, rounded.

- **A published hold leg wins; the AIM times fill only a leg nobody gave.** The hold-in-lieu and the missed-approach hold fly the CIFP leg's `LegDistanceNm` as a distance leg. A `HOLDP` leg the controller gave wins over everything; an omitted one takes AIM 5-3-8.j.4.a, 1 minute at or below 14,000 ft and 1.5 minutes above, read at the altitude the hold will be flown at and fixed when the hold is issued (`NavigationCommandHandler.ResolveHoldLeg`, `StandardHoldLegMinutes`).
- **A `HOLDP` at a fix-radial-distance holds at the resolved point.** `HoldPoint.Resolve` takes a fix's own name first, then a full `{FIX}{radial}{distance}`; the phase keeps the typed name with the position, so a snapshot needs nothing more. An FRD names no navaid, so its magnetic course is made true by the modelled declination at the point (`HoldInboundTrueCourse`).
- **Leg timing** is minute-based (`IsMinuteBased`, `LegLength × 60 s`) or distance-based
  (`dist ≥ LegLength`) (`HoldingPatternPhase.cs:155`).
- **Inbound leg is a course-to-fix leg.** `StartInbound` puts the hold fix back on the route with `NavigationTarget.InboundCourseTrueDeg`, so the physics flies the inbound course wind-corrected (`FlightPhysics.CourseToFixHeading`) and the fix stays on the route through the hold (lap sequencing, AT-fix triggers, overlay, datablock). The turn inbound targets that course-to-fix heading (`InboundHeading`), retargeted as the aircraft closes, and the fix-end turn starts at passage along the inbound course (`FlightPhysics.PassedFixAlongCourse`; AIM 5-3-8.g, j.4(b), j.7(a)(2)), not within 0.5 nm of the fix.
- **Holding speed is judged at the lower of the present altitude and the hold altitude** (`AircraftPerformance.HoldingLimitAltitudeFt`; AIM 5-3-8.j.8(a)(3)): the hold altitude is the hold-in-lieu `HoldAltitudeFt` unless a controller's altitude is held (`ApproachAltitudeHold.IsHeld`), else the assigned, else the target altitude (`HoldingPatternPhase.SpeedLimitHoldAltitudeFt`). `HoldingTargetSpeed`, the 3-minute clearance-limit slowdown and the nav-route overlay racetrack (`NavRouteOverlayProjector.BuildHoldRacetrack`, active and queued alike: IAS from the limit altitude, TAS at the hold altitude) read it; the boundary hold and `ManeuverSpeedController` stay on the present altitude.
- **Triple-drift outbound wind correction** (`ComputeOutboundHeading`, `HoldingPatternPhase.cs:339`): per AIM
  5-3-8(j)(8)(c), the outbound heading subtracts **3× the inbound wind-correction angle** so the inbound track
  stays on course. Naive "fly the reciprocal" is wrong and the tests catch it.
- **Predictive outbound timer** (`ComputeOutboundSeconds`, `HoldingPatternPhase.cs:290`): for minute-based holds,
  the outbound time is sized so the resulting inbound *ground distance* matches the target inbound duration at the
  current inbound groundspeed (a headwind inbound is a tailwind outbound). Clamped to
  `[MinOutboundSeconds 20, MaxOutboundSeconds 300]`. Distance-based holds are unchanged.
- **Entry geometry**: teardrop offset is `TeardropOffsetDeg = 30°` from the outbound heading
  (sign flips with hold direction, `HoldingPatternPhase.cs:204`); parallel flies the outbound heading and turns
  back toward the fix on `EntryReturn`. Decelerates to `AircraftPerformance.HoldingSpeed` from 3 minutes out (`FlightPhysics.ClearanceLimitSlowdownMinutes`, at the present ground speed; AIM 5-3-8.d) while navigating to the fix, never above an explicit slower assigned speed or the speed being flown; the one-time start is `_holdingSpeedReductionStarted`.

## Procedure turns — `ProcedureTurnPhase`

`ProcedureTurnPhase` (`src/Yaat.Sim/Phases/Approach/ProcedureTurnPhase.cs`) flies an AIM 5-4-9 course reversal
anchored at a published fix, built from a CIFP PI leg in `ApproachCommandHandler`. **Six-state** machine
(`PtState`): `NavigateToFix → Outbound → TurnToPtOutbound → PtOutbound → TurnToInbound → InterceptInbound`.

- **Inbound course** (`ApproachCommandHandler.ResolveProcedureTurnInboundCourse`): the course of the leg into the PT fix — first a course leg after the PI leg in its own transition (KACK S24: `CF ACK 239.6`), then the common legs, FAF-role first (KCCR X19R: `CF KTLIN 185.0`) — never the final approach course. The final course is the fallback only when no such leg carries a course (debug-logged).
- **Magnetic to true**: every published course (PT inbound, the PI leg's PT heading, hold legs, the final approach course in `FinalApproachCourseExtractor`) converts with `NavigationDatabase.GetPublishedCourseDeclination(navaid, navaidRef, airport, fix)`: the recommended navaid's station declination (CIFP navaid records, sections D and PN, cols 75–79; the one of the leg's ICAO region and NDB/VHF kind when navaids share the ident), then the localizer's own declination when the course is referenced to the airport's localizer, then the airport's variation of record, then the modelled declination — never the aircraft's live `Declination` (AIM 1-1-17b.5(j)).

  The CR/VR termination radial of a charted SID leg (`DepartureProcedurePhase`) follows the same rule: `ProcedureLegResolver` resolves the navaid's declination once into `ProcedureLeg.RadialDeclinationDeg` (via `RadialConversion.Declination`), and the phase converts with it. A leg restored from a pre-V43 snapshot has none and falls back to the aircraft's live declination (debug-logged). The other departure course legs (CA/VA/VI/CI/CF/VM) still use the live declination (YAAT-1798).

  KCCR X19R via KTLIN: ICCR localizer E013 → inbound 198.0°T, PT heading 062.8°T, final 198.0°T.
- **45°-offset leg**: after crossing the fix the aircraft flies the radial outbound (`InboundCourse + 180°`), then
  turns to the published `PtOutboundCourseDeg` (the 45° leg) once established and clear of the fix
  (`MinOutboundSeparationNm = 1.0`). A PI leg with no course falls back to 45° off the outbound course, away from the turn back (warning logged).
- **Turn back**: a true 180° in `OneEightyTurnDirection` to `PtOutboundCourseDeg + 180°`, complete within 5°, which is a 45° intercept of the inbound course from the maneuvering side. Reaching the distance cap while still on the outbound radial (before the 45° leg) instead turns toward the barb side, the way the 45° turn goes, in one continuous ~225° turn to the same heading (judgement figure; AIM 5-4-9.a leaves the turn to the pilot on the barbed side). The 45°-leg cap and the timer keep the 180°.
- **Distance cap with reserve** (`ProcedureTurnPhase`): the turn back to inbound begins when
  `distFromFix ≥ MaxOutboundDistanceNm − TurnRadiusReserveNm`, where `TurnRadiusReserveNm = 2.0`. Turning back
  early by the reserve keeps the **turn radius itself** inside protected airspace (AIM 5-4-9.c). The cap is
  checked on both the radial-outbound and PT-outbound legs.
- **200 KIAS clamp** (`ClampPtSpeed`): `MaxPtIasKts = 200` is applied via
  `ControlTargets.SpeedCeiling` for the whole phase (AIM 5-4-9.c), except while `SPDN` or `SPEEDF` stands; a plain `SPD` above it is refused "unable, procedure turn" (`FlightCommandHandler.RefuseAboveProcedureTurnCap`).
- **Inbound intercept** (`TickInterceptInbound`): the aircraft steers onto the inbound course line through the fix with `CourseLineSteering.HeadingToward` (`src/Yaat.Sim/Phases/CourseLineSteering.cs`) — the course corrected 25° per nm of cross-track error, capped at a 45° cut — so it converges on the line from either side instead of homing on the fix.
- **Established gate** (`TickInterceptInbound`): the phase hands off once the aircraft is heading-aligned *and* either within 5° of the inbound course as seen from the fix (a VOR's half-scale deflection) or within 0.3 nm cross-track of it — the 0.3 nm keeps the gate from shrinking to nothing near the fix.
- **After the turn** the approach fixes are the procedure's common legs (`BuildApproachFixes`), each with its own restriction and role, not the transition's copy of the anchor: KCCR X19R flies JOANS (≥2,000), ZUKOP (≥1,500) and the FAF KTLIN (≥1,400) instead of the KTLIN transition's KTLIN at ≥2,800.

  `ApproachNavigationPhase` receives the turn's `InboundJoin` (`PostTurnJoin`, snapshotted) and skips the leading fixes that lie farther before the anchor, along the inbound course, than the aircraft (JOANS on KCCR X19R when the turn hands off inside it). When the common legs lack the PT fix (KCHS D21) the anchor is not added back.
- **Altitude**: the turn-fix altitude (`EntryAltitudeFt`: the floor of the flown transition's restriction on the leg into the fix, else the minimum) is the target on `NavigateToFix` only after a published lead leg of that transition. A turn first in its phase list (any JAPP or CAPP, a DCT to the fix, an empty lead) holds an assigned or `CFIX` altitude while it still governs, else the present altitude, to the fix (`ApproachAltitudeHold.HoldAssignedOrPresentAltitude`), and the fix releases it. From outbound until established inbound the target is the turn's minimum (`MinAltitudeFt`, from the PI leg's `AtOrAbove`) in both directions (`ApplyMinimumAltitudeTarget`); a held altitude below it still turns inbound on the timer (`DefaultPtOutboundSeconds = 60`).

## Glideslope geometry — `GlideSlopeGeometry`

`GlideSlopeGeometry` (`src/Yaat.Sim/Phases/GlideSlopeGeometry.cs`) is the shared descent-profile helper used by
approach navigation, downwind/base descent, and final approach. Constants and helpers:

- `StandardAngleDeg = 3.0`, `HelicopterAngleDeg = 6.0`; `AngleForCategory(category)` returns 6° for helicopters,
  else 3°.
- `FeetPerNm(angle)` = `tan(angle) · 6076.12` (≈ 318 ft/nm for 3°).
- `AltitudeAtDistance(distNm, thresholdElevation, crossingHeightFt, angle)` =
  `thresholdElevation + crossingHeightFt + tan(angle) · distNm · 6076.12`. The `(distNm, thresholdElevation, category)`
  overload is what production calls — it pairs `AngleForCategory` with `CategoryPerformance.WheelCrossingHeightFt` so
  the two can't be mismatched. Pass a **wheel** crossing height, not a published TCH (AIM 1-1-9.d.6/.7); see
  [landing-and-runway-exit.md](landing-and-runway-exit.md#touchdown-aiming-point).
- `RequiredDescentRate(groundSpeedKts, angle)` = `groundSpeedKts · tan(angle) · 101.269` (≈ GS × 5.3 fpm for 3°).

**A captured final does not target the path at its present distance.** Once `FinalApproachPhase` has captured the glideslope, its `TargetAltitude` is the path altitude a fixed lead (`LookaheadSec`) ahead along the closure toward the threshold, capped at least `MinLeadFt` below the aircraft (`CappedPathAheadFt`), and the rate it flies is `RequiredDescentRate` of the *closure* (groundspeed × cos of the track off the bearing to the threshold; from the threshold once past it; runway heading within `ThresholdBearingMinNm`), so the descent shows as a vertical speed instead of a per-tick snap. The path height falls at the closure, not the groundspeed: a final joined from a turn closes slower than it flies. The rate ceiling stays groundspeed-based, so an aircraft high in a turn onto final can still descend. Below the path it shallows its descent (0.5–1.0× the path rate) and never climbs back. An uncaptured aircraft holds its altitude as before.

## Visual approach flown by a CVA — what is binding and what is judgement

A CVA lets the pilot establish and get down to the runway at their discretion, by whatever lateral and vertical path it takes to get there safely. That is the owner framing: no fixed path, so `CvaVarietySuiteTests` judges the flown trace against measured limits, never a prescribed route.

The limits are named constants in `CvaVarietySuiteTests` (the per-category `JetLimits`, `TurbopropLimits` and `SingleLimits` plus the shared `const` values, read by the judge in `CvaVarietyHarness`); this section says where each comes from. Most are sim judgement calls, because the FAA publications say very little about how a visual approach is flown.

### What the publications say, and whom it binds

- **Pilot, IFR in VMC** (AIM 5-4-23): the clearance authorizes proceeding visually and clear of clouds with the airport or the preceding identified aircraft in sight; pilots are encouraged to use other aids for lateral and vertical alignment. A visual approach is not an IAP and has no missed approach segment, so a go-around gets a tower instruction.

  The pilot must advise ATC as soon as possible if a visual approach is not desired (the basis for an "unable" at issue). Accepting a visual approach behind a preceding aircraft accepts responsibility for the approach interval and wake separation.
- **Controller** (7110.65 7-4-1, 7-4-4.c.2(d) NOTE 1): an aircraft unable to complete a landing from a visual approach is handled as any go-around. The 30 degree intercept intent binds the controller's assigned heading, never the pilot's own join, so no 30 degree limit applies to a pilot on own navigation; a join on an assigned heading is judged from that heading.
- **Pilot, any rules** (AIM 2-1-2 VASI and PAPI): descent by the visual glidepath indicator is not begun until visually aligned with the runway; the PAPI gives obstruction clearance within 10 degrees of the extended centerline to 3.4 NM (VASI 4 NM); normal glide path angles are 3 degrees and as high as 4.5 at some sites. Applies only with a VGSI.
- **Pilot, pattern** (AIM 4-3-3 and its figures): complete the turn to final at least a quarter mile from the runway; pattern altitude held until abeam the approach end; the pattern may be varied with aircraft performance; on parallel runways, do not overshoot final or penetrate the parallel's final.
- **Pilot, wake** (AIM 7-4-8): heavier and large jets stay on or below the glidepath and close to the centerline; a lighter aircraft behind a strong-wake aircraft, on a visual approach only, stays on or above the glidepath.
- **Pilot, regulatory** (AIM 3-2-4, 14 CFR 91.117(c)): no more than 200 knots at or below 2,500 ft above the surface within 4 NM of a Class C primary airport (`ClassCRadiusNm`, `ClassCCeilingAglFt`, `ClassCSpeedKts`).
- **Definition** (P/CG): the touchdown zone is the first 3,000 ft of the runway from the threshold (`TouchdownZoneFt`).
- **Design criterion, not a pilot rule** (AIM 5-4-16, SOIA): aircraft can be stabilized by 500 ft AGL on the extended centerline. It is the only stabilized-by-500-ft sentence in the local AIM.

**Silent:** no local publication defines a stabilized-approach gate for a visual approach, a bank limit, a descent-rate limit on final, an overshoot allowance for a pilot's own join, a total-turn limit, or a "too high, go around" rule. The stabilized-approach criteria industry uses (FSF ALAR Briefing Note 7.1, FAA AC 120-71B, endorsed by FAA InFO 11009; `LandingPhase` already cites them) are not in the local references.

They bind Part 121 and 135 operators through their SOPs, not Part 91 pilots or ATC: stabilized by 1,000 ft above airport elevation in IMC and 500 ft in VMC, small heading and pitch changes, Vref to Vref+20, sink rate no greater than 1,000 fpm, landing configuration. Treat them as anchors labelled industry SOP, not local. 14 CFR 91.129(e) (maintain at or above the glide slope on a VGSI runway) is likewise recalled, not in the local references.

### Which limits the suite asserts

- **Stable gate**, judged the first time the aircraft passes the gate height inbound: `GateHeightAglFt*`, `GateMinDistanceNm*`, `GateTrackErrorDeg*`, `GateCrossTrackNm`, `GateBankDeg`, `GateDescentFpmMax*`, `GatePathAngle*Deg*` and the `GateSpeed*VappKts` band, per category (jet, turboprop, light single). The jet and turboprop height is the industry VMC gate; the single's is lower.

  The single's distance floor is AIM 4-3-3's quarter mile; the jet and turboprop floors are judgement. The path-angle band is anchored on AIM 2-1-2's 3 degrees normal and 4.5 ceiling, with the lower edge the PAPI all-red region (judgement); the single may fly steeper power-off approaches.

  The bank, cross-track and speed margin follow the sim's own `LandingPhase` stabilized limits; the sim allows a steeper sink than the industry 1,000 fpm (`SimStabilizedVsiFpm`), judged at the threshold crossing.
- **Whole-trace limits** from CVA issue to touchdown or go-around, all judgement unless noted: `MaxBankDeg` (plus `BankRampAllowanceDeg` for the turn model's ramp overshoot), `MaxBankBelowGateDeg*`, `MaxDescentFpmAboveGate*`, `MaxDescentFpmBelow1000Agl*` (AIM 4-4-10's rates govern an assigned altitude, not a visual).

  Also `NoClimbAfterGateFt` (below path the pilot reduces descent and does not climb back), `ExcessTurnDeg` (cumulative turn beyond the geometric minimum; past it without a pilot advisory is a loop), `ReversalDeg`, `CenterlineOvershootNm*` (far and near of `OvershootJoinSplitNm`; also never more than half the parallel runway spacing, AIM 4-3-3), `TimeToTouchdownFactor` and `TimeToTouchdownExtraNm` (catches an aircraft that wanders).
- **Anchored on a publication**: `NotBelowPathInsideNm` with `NotBelowPathToleranceFt` (AIM 7-4-8 lighter behind strong wake, 91.129(e) recalled, PAPI coverage; the tolerance is judgement); the Class C speed limit above (binding, so the suite spawns a jet at 200 knots or less in those cases); the touchdown inside the cleared runway's polygon and its touchdown zone.

  Also no 360 without a spoken advisory; the join inside the PAPI cone (`PapiConeDeg`, only meaningful with a VGSI); no descent below pattern altitude before the track is roughly aligned (`PatternCeilingAglFt*`, `PatternDescentMarginFt`, AIM 2-1-2 descent after alignment and AIM 4-3-3 pattern altitude).
- **Join basis**: a join on an assigned heading is judged from that heading (`HeldHeadingToleranceDeg`); capture angle is recorded from the intercept leg, never the mid-turn heading.

### What a real pilot refuses or goes around from

The test expects these outcomes, not a landing.

- **High and close** (a required path angle far beyond the 4.5 degree ceiling, e.g. a jet 3 NM out at 3,000 ft AGL): an "unable" at issue (AIM 5-4-23), or an advisory and a self-maneuver (360 or pattern) before the gate. Pass is a refusal, a maneuver that meets the gate, or a go-around before 500 ft AGL; a touchdown that breaks a gate limit fails.

  No local publication states a too-high or too-close refusal criterion: the 4.5 degree and gate values are judgement anchored on AIM 2-1-2 and industry SOP.
- **High and fast straight-in** (a jet about 8 NM out at 6,000 ft and 250 knots, borderline because the 200 knot Class C limit uses some of the room): on path by the gate, or an advisory plus a 360 or S-turn, or a go-around at the gate. All pass; a landing past a busted gate fails.
- **FOLLOW**: go around if the lead has not cleared the runway when the follower is about half a mile out or at 200 ft AGL (`FinalApproachPhase.AutoGoAroundAgl`). The controller rule is 7110.65 3-10-3; for the pilot it is the AIM 5-4-23 responsibility. A follower lighter than a heavy lead stays at or above the lead's path.
- **Any case that reaches the gate height outside the gate limits**: under industry SOP an unstable approach below the gate requires a go-around, so the test treats a go-around there as correct and a landing as a defect.
- **Low and slow** is never a refusal: the pilot holds altitude until intercepting the path, and a go-around there is a defect.

A held-heading visual join refuses at Marginal on the base-descent check, while ERB flies a Marginal entry with a warning and refuses only at Infeasible: a pilot may decline a visual approach (AIM 5-4-23.g) but is expected to fly the pattern entry it was given.

Unmodelled: a geometric "unable" at CVA issue for a high-and-close case other than a join held on an assigned heading (`RefuseVisualJoinTooHigh`; the bare-CAPP refusal covers the field or traffic not in sight only), and terrain (the Oakland hills east of KOAK, the Sierra foothills east of KFAT). Without terrain, minimum AGL over the route is recorded as data, never checked. `FinalApproachPhase`'s too-high check is MAP-based and is not a visual-approach criterion.

## Visual following — `AirborneFollowHelper` + `VfrFollowPhase`

`AirborneFollowHelper` (`src/Yaat.Sim/Phases/AirborneFollowHelper.cs`) provides speed/timing adjustments for any
aircraft with `Approach.FollowingCallsign` set. Pattern phases (`DownwindPhase`, `BasePhase`, `PatternEntryPhase`)
and `VfrFollowPhase` call into it each tick.

**Desired spacing** scales with the leader's category. Pattern-tight (`AirborneFollowHelper.DesiredDistanceForLeader`): Jet 3.0 / Turboprop 1.5 / Piston/Heli 1.0 nm. Free-flight (wider, used before the follower is established on a leg, `AirborneFollowHelper.FreeFlightDistanceForLeader`): Jet 3.5 / TP 2.0 / Piston/Heli 1.5 nm.

These are YAAT conventions, not FAA figures. No radar wake minimum is added on a FOLLOW: accepting instructions to follow an aircraft puts wake turbulence separation on the pilot (AIM 7-4-8.b).

**Speed adjustment** (`ComputeAdjustedSpeedWithDesired`): the correction is
`(distance − desired) × SpeedGainPerNm (25 kt/nm)`, clamped to `±maxSpeedAdjustKts`. Pattern/entry/free-flight use
`MaxSpeedAdjustKts = 20`; final approach uses the tighter `MaxSpeedAdjustFinalKts = 10` so the follower can't blow
through the unstabilized-go-around gate (IAS above `max(1.3·Vref, Vapp+10)`, see `LandingPhase.StabilizedSpeedLimit`). The pattern-leg
phases gate this block on `Approach.FollowingCallsign` (not on `TargetSpeed` — physics snaps `TargetSpeed` to null
once the leg speed is reached, which would otherwise silently stop spacing for a settled follower) and **cap the
result at the leg baseline** (`Math.Min(adjusted, baseline)`): spacing only ever *slows* a follower below its leg
speed, never accelerates it above to chase a far lead — a too-far lead is handled laterally (extend / hold base turn).

**Pre-final spacing on a kept approach** (`AirborneFollowHelper.ApplyPreFinalSpacing`): an approach follower spaces by speed before `FinalApproachPhase` sets its FAS, in `InterceptCoursePhase` (once its approach speed is set, never at ≥ 2 NM cross-track), `ApproachNavigationPhase` (not on a published missed) and `FinalApproachPhase` before `_fasSet` (every active follow, pattern and visual followers included).

The baseline is the lead's IAS clamped to [floor, ceiling], so the follower settles at the desired distance instead of closing on a slower lead; the result is `max(min(adjusted, ceiling), floor)` and nothing is written when floor ≥ ceiling.

Floor: the approach speed plus the wind additive (bare FAS with no assigned runway). Ceiling: 1.3 × the bare approach speed on the intercept; on the approach's fixes a latch of `TargetSpeed ?? IAS` at the first spacing tick, replaced by each fix speed and cleared under an explicit speed (re-latched after it); on final before FAS the latest speed the phase's schedule wrote, else the entry latch, kept across an S-turn resume.

Both latches are snapshotted (`SpacingCeilingKts`, optional, no schema bump). Gates: an active follow, no explicit ATC speed, not `LateralInterceptOnly`. A lead on the ground restores the ceiling (`CheckLeadLifecycleRestoringSpacing`); on the intercept the follower instead keeps its speed, the ceiling there being capped at the speed it already flies, while on the approach's fixes and on final before FAS the restore is unchanged. Inside the 60 s stabilization window nothing is written; a follow that ends any other way keeps the spaced speed.

While following, `FlightPhysics.UpdateSpeedPlanning` never accelerates toward an at-or-below fix limit. The minimum-speed "unable" cancel on a kept approach clears only the follow; an IFR follower on a kept approach (before final, or in `FinalApproachPhase` with an `ActiveApproach`) also gets `{Callsign} visual separation terminated — radar separation required`. Tests: `FollowPreFinalSpacingTests`.

**At-min-speed: extend, don't cut in.** When the follower is at min speed and inside half the desired distance, it
cannot open the gap by slowing any further. If the lead is **pattern-flow-ahead** (`IsLeadPatternFlowAhead` — same
runway, strictly later leg or a same leg the lead is *holding out*) the follower still has a *lateral* option, so the helper returns
`minSpeed` and **does not cancel**: `DownwindPhase` then holds the base turn (`ShouldHoldForLeadSequencing`) and
extends until the projected threshold ETAs release it (see *Downwind sequencing by projection* below). Only
when there is no lateral option (free-flight follow, or a same/earlier-leg lead) is the follow cancelled with an
"unable to maintain separation" warning. Cancelling on a flow-ahead lead used to clear `FollowingCallsign`, drop the
hold, and turn the follower base *in front of* a still-airborne straight-in — a §3-10-3.a.1 same-runway separation
bust (a light twin, SRS Cat II, has **no** reduced-distance provision behind a Cat III jet: the jet must be on the
ground and clear before the follower crosses the threshold) and an AIM §4-3-4.d cut-in.
Regression: `N342TFollowStraightInDownwindTests`.

A VFR follower too close behind a lead on the **same downwind** at its speed floor keeps the follow too: `DownwindPhase` delays its base turn (`AirborneFollowHelper.ShouldHoldForSameDownwindSpacing`) until the projected base gap reaches pattern spacing, with no call for a plain extension. A faster follower that cannot slow to its lead (`IsStructuralOvertake`, closing) still breaks off with "unable to maintain separation from {lead}, breaking off the follow."

**Give-up on a downwind hold** (`DownwindPhase.TryGiveUpFollowAtExtensionLimit`). A downwind follower held `VfrFollowPhase.BaseExtensionLimitNm = 2` past its own base point behind a lead on base, final or landing to the same runway, or behind a lead holding its own downwind past its base point without an `EXT` (`AirborneFollowHelper.IsExtensionLimitLead`), ends the follow (`EndFollowAtExtensionLimit`) and calls "unable to follow the traffic, extending downwind, request base turn" (RPO: "unable to follow {lead}, …"), then flies an extended downwind until `TB`. Behind an `EXT` lead the follow stays and the 4 nm `MaxFollowExtensionNm` "unable to turn" advisory applies unchanged; when that `EXT` lead is turned base, the 2 nm count restarts from where the follower was then (`_lastExtendedLeadAlongTrack`, marked each tick the lead flies an extended downwind, tied to that lead's callsign so a re-FOLLOW counts from the base point). A runwayless lead keeps the 4 nm regime. The mark survives a 360 (`DownwindPhase.CloneForResume`) and a same-runway same-side `MLT`/`MRT`/`ELD`/`ERD` rebuild (`PatternCommandHandler.CarryLapLatches`), unless the rebuilt downwind is itself extended. Tests: `FollowSameDownwindExtensionTests`, `FollowAuditTests`, `VfrPatternFollowSequencingTests`.

**Structural-overtake break-off + go-around** (`ShouldBreakOffFollowForSpacing`): a follower whose approach speed (Vapp on final or landing with a runway, else plus gust part) exceeds the lead's indicated airspeed by more than `StructuralOvertakeMarginKts = 10` (`IsStructuralOvertake`; IAS against IAS, since both fly the same final into the same wind) cannot open the gap by slowing (e.g. a C210 told to follow a 56-kt C152).

When that follower, on `BasePhase` or `FinalApproachPhase`, closes inside `FollowBreakOffGapNm = 0.8` nm of the still-airborne lead while the pair is still converging (`IsClosing`, range-rate < 0), it breaks off the follow and goes around, clearing the follow state and triggering a go-around with an "unable to maintain separation" transmission. With the **Traffic spacing** automatic go-around off it reports "unable to maintain separation" and drops the follow without going around.

It does this rather than overflying the lead it was told to follow (AIM 4-3-3 NOTE 1; 0.8 nm sits above the same-runway 3,000 ft ≈ 0.5 nm Cat I minimum of 7110.65 §3-10-3).

The check runs *before* the speed block so it pre-empts the at-min-speed cancel above, which would only clear the follow without going around.

**Spacing on base — `BaseFollowSpacing`** (`src/Yaat.Sim/Phases/Pattern/BaseFollowSpacing.cs`). A follower already on `BasePhase` is judged every tick, after the structural-overtake go-around and before the follow-speed step, when its lead is airborne, landing the same runway (`IsSameRunway`: same end at the same airport), and either on final, in its landing (the runway-occupancy term only), or on base ahead of it (less `RemainingPatternPathNm` left to fly).

"On final" is by phase (`FinalApproachPhase`) or by geometry, whatever phase flies it (`IsOnFinalByGeometry`: on the approach side of the threshold, within `OnFinalMaxCrossTrackNm = 0.5` of the extended centerline, tracking within `OnFinalMaxTrackOffDeg = 30` of the runway heading, not going around), so a lead on an ILS in `ApproachNavigationPhase` or `InterceptCoursePhase` counts.

The projection: the follower flies its remaining base to the final-turn point and the quarter-circle turn (`BasePhase.TurnRadiusNm`) at its ground speed; the lead flies its remaining path to the threshold (`LeadRemainingPathNm`: the pattern path on base, else the lead's own remaining path from `SequenceRemainingPathNm` — the circuit's pattern path or the approach's fixes — falling back to the distance out on final when it has no leg in the sequence) at `ProjectedLeadSpeedKts` (the slower of its ground speed and approach speed, floored at 40 kt — the same projection the downwind hold uses).

The spacing gap is how far the lead is then ahead along the final; the requirement is `PatternSpacingNm` (the category pattern spacing, with no wake term); the runway-occupancy check asks that the follower cross the threshold no sooner than `RunwayClearanceSeconds` after the lead. The decision:

- **Keep** while the spacing gap is within `KeepMarginNm = 0.3` of the requirement and the occupancy check holds (the margin applies to the spacing gap only, never to runway occupancy). The speed spacing does the rest.
- **Widen** when the follower is still behind but short: it flies `WidenOffBaseDeg = 30°` off the base heading away from the field (`PatternOutsideWidenSide`, never toward a parallel) until the gap is met or it reaches the widen floor, `WidenFloorTurnRadii = 1.5` turn radii from the extended centerline, and then flies the base heading again. The floor has no 1 nm minimum, so a default piston circuit (about 0.75 nm wide) still has room to widen a small shortfall instead of turning out.

  The widen is chosen only when it can build the gap: `WidenGapGainNm` gives, from cross-track xt down to the floor, a final longer by (xt − floor)·tan 30° plus a leg longer by (xt − floor)·(1/cos 30° − 1), the leg term scaled by lead speed / follower speed (it delays the follower, and the lead gains that time at its own speed); and its path must not meet a parallel runway's final (`WidenMeetsParallelFinal`).

  Each tick of a widen re-runs the break-off test, so a widen that can no longer build the gap breaks off at once. While widening the follower holds its present altitude, since the glidepath it was descending to belongs to the shorter final; when the widen ends the base re-plans its descent to the 3° glidepath at the new rollout.

  No transmission: widening a base is a minor pattern adjustment (AIM §4-3-5). `BasePhase.FollowWidenActive` is snapshotted on `BasePhaseDto` (nullable, false when absent).
- **Break off** when the follower would roll out level with or ahead of the lead, is already inside the floor, a widen would meet a parallel's final, or no widen can build the gap.

  The follower installs `VfrFollowPhase` with the pattern return to its own circuit (`CommandDispatcher.InstallVfrFollowPhase`, which returns the installed phase and keeps the landing clearance) and asks it to open with the turn-out to the downwind heading (`RequestTurnOut`; see *Turn-out* under `VfrFollowPhase` below), which makes the one call. The break-off itself says nothing.
- **Go around** instead of breaking off when the break-off comes late: less than `LateBreakOffMarginNm = 0.4` nm of base left before the final-turn point (cross-track minus turn radius) with the lead not yet abeam leaves no room to turn out.
- A **structural overtake** (`IsStructuralOvertake`: the follower's approach speed on its leg above the lead's IAS by more than `StructuralOvertakeMarginKts`) never breaks off here; the structural go-around above keeps it, as it runs first. It may still widen.

**The pattern-leg-index ordering** (`AirborneFollowHelper.PatternLegIndex`) is hard-coded: `PatternEntryPhase = 0`, `Upwind = 1`, `Crosswind = 2`, `Downwind = 3`, `Base = 4`, `FinalApproach = 5`, `Landing/TouchAndGo = 6`. A lead on an instrument approach (`InterceptCoursePhase`, `ApproachNavigationPhase`) or on final by geometry counts as 5; a go-around that re-enters the pattern and a same-runway closed-traffic takeoff climb count as 1; other non-pattern phases return null.

**Sequence order.** For a same-runway pair, "is the lead ahead" has one answer, used per tick and by the FOLLOW refusal (`IsLeadAheadAcrossLegs` for pairs on different legs):
- Same leg: plain position, no tolerance — on upwind, crosswind or downwind progress along the leg, on the other legs remaining path to the threshold (`SharedLegOrderNm`), since an aircraft extended past its turn point has more path left the farther out it flies.
- Different legs, follower on base, final, final by geometry or an instrument approach (leg 4 or 5): remaining path to the threshold (`SequenceRemainingPathNm`; an aircraft on an approach's fixes by the legs it still has to fly, one intercepting by straight-line distance, one on final by along-final distance), the lead ahead when its path is no longer than the follower's.

  Base, final and the approach converge on one final, so an extension cannot flip this order; a 6 NM straight-in follows a Cessna on close base, and a close base is not ahead of a 10 NM final. A lead on a pattern entry stays behind a base follower, except a straight-in entrant (`IsStraightInEntry`), which a base follower orders by path; for a leg-5 follower (final, final by geometry, an instrument approach) it is ordered by its entry path below.
- Different legs otherwise: leg order, the later leg ahead however far it is extended. Remaining path across the outbound legs was tried and rejected: an extension adds path, so the order flipped the moment the lead turned onto its next leg.
Distance, not time: a closer, slower lead is ahead (7110.65 §3-8-1, AIM §4-3-4.d).

`IsLeadPatternFlowAhead` (lead strictly later leg — **plus the same-leg case where the lead is holding the leg out**) and `IsLeadPatternFlowBehind` (the lead behind in the sequence order above) use this index, gated on both aircraft being on the **same runway**:

- **`IsLeadPatternFlowBehind`** ⇒ the spacing helper returns the baseline (don't slow down for a lead that hasn't
  reached the follower's leg yet — pulling the follower to Vref produces multi-minute downwind extensions).
- **`IsLeadPatternFlowAhead`** ⇒ the follower may extend its leg to sequence, and the at-min-speed cancel in the
  speed loop is suppressed (it holds `minSpeed` and extends instead of cutting in — see **At-min-speed** above).
  - **Held-leg exception (`IsLeadHoldingSharedLeg`):** a lead on the **same leg** that is *holding it out* also counts
    as flow-ahead — it has deferred its progression, so it stays ahead in the landing sequence despite sharing the
    follower's leg index. "Holding out" is any deferral, recognized two ways:
    - `IsExtended` set by `EXT` on Downwind, Crosswind, or Upwind (`IsExtendedPatternLeg`), and
    - for the **downwind**, the lead still on the leg past its OWN base-turn point (`DownwindPhase.HasReachedBaseTurnPoint`,
      evaluated against the lead's own geometry). This catches a lead holding the downwind for a reason other than a live
      `EXT`: its own follow-hold behind other traffic (a follow chain), a proximity hold, or an `EXT` that was cleared
      when the lead was itself told to follow (`CommandDispatcher.TryAirborneFollow` clears `IsExtended` on a follow).

    Without this, a follower on the same downwind turned base at its fixed point and rolled out on final ahead of the
    aircraft it was told to follow (AIM §4-3-5, broken sequence). Generic same-leg pairs — a lead merely progressing
    ahead, *before* its base turn — are still *not* flow-ahead: it turns base at its own point first, so the follower
    keeps normal spacing rather than extending behind it.

**The lead lifecycle** (`CheckLeadLifecycle`) cancels a follow when:

1. the lead is no longer in the world (lookup returns null),
2. the lead has gone `IsOnGround`, or
3. the follower **loses visual contact** with the lead, or
4. the lead **is reassigned to another runway** while the follower has a runway of its own (`LeadRunwayEndingFollow`, run each tick by `TryEndFollowOnLeadChange` and on a pursuit's turn-out by `TryEndFollowLeadChangedRunway`). The follower's own runway is `FollowerOwnRunway`: a pursuit's circuit (the turn-out's while one runs, else its pattern return), else the assigned runway, compared with the lead's assigned runway by `IsSameRunway`. The follower keeps its runway, approach or circuit and its landing clearance; the pilot says nothing; the RPO sees `{Callsign} follow of {Lead} ended — {Lead} now landing runway {Rwy}`, plus the visual-separation-terminated line for an IFR follower. A follower with no runway of its own keeps following onto the new runway, and a follow accepted across runways is never ended here.

**On an involuntary cancel the follower holds its present vector — it does not turn on its own**
(`CancelFollowHoldingLeg`). The pilot's only outstanding instruction was to follow, so once following
ends it is not authorized to turn; if it is on an Upwind/Crosswind/Downwind leg it sets that leg's
`IsExtended`, continuing straight and levelling at the glideslope-intercept floor until the controller
turns it (`TB`) or re-sequences it (AIM §5-5-12.a.2 — advise ATC and maintain, don't maneuver on your
own). This covers the lost-visual (case 3), lead-despawned (case 1), and the at-min-speed
"unable to maintain separation" cancels. **The landing exception (case 2) is the one that does *not*
hold:** when the lead reaches the ground the follower is number one, so it keeps bare `ClearFollowState`
and continues its own approach (turns base, lands). Base/Final are committed to the approach and
free-flight legs have nothing to hold, so those continue regardless. A controller command that
supersedes the follow (vector / new approach) also uses bare `ClearFollowState`, as does **every
go-around** (the automatic one, an instructed `GA`, a missed approach; `GoAroundHelper.InstallGoAroundPhases`, before the
climb is installed so the outgoing climb's pending pursuit is disarmed): accepting a follow means maneuvering to keep
in-trail separation (AIM §4-4-14.b), and a go-around abandons it, the pilot asking ATC for the next action
(AIM §5-5-5.a.6). It is silent, with no "lost sight" call, and the re-entered upwind/crosswind/downwind no longer
chases the lead.

**A growing gap never cancels a follow.** A lead that merely outpaces the follower is *increasing* separation and
removing the overtake risk; the sequence is still valid. That is a controller efficiency concern to re-sequence, not
a follower safety trigger, and "unable to catch up" is not a transmission a real pilot makes. The only
self-generated cancel the AIM authorizes is loss of visual contact (AIM §5-5-12.a.2 / §4-4-14 NOTE — the pilot
reports when it *cannot maintain visual contact* or cannot accept the responsibility). An earlier
monotonic-gap-growth watchdog (30 s grace / 0.1 nm tolerance) cancelled good follows — e.g. a VFR transition holding
a clean 1.1 nm trail behind a faster arrival — and is gone, along with its `FollowBestGapNm` /
`FollowRunawaySeconds` state and the `BuildUnableToCatchUp` transmission.

**Loss of visual is maintained-contact, not re-acquisition** (`VisualDetection.TryMaintainTrafficContact`, wrapped by
`VisualAcquisition`). It checks **only** the weather obstruction — a BKN/OVC layer lying between the two aircraft —
and skips *every* geometric check: acquisition range, forward hemisphere, and bank occlusion. This mirrors
`TryMaintainAirportContact` and its rationale: those geometric checks model the problem of *finding* unknown traffic
in a wide sky, and FOLLOW already gates on the pilot having called the traffic in sight (the RTIS gate). Re-applying
them every tick produces false "lost sight" reports as the follower banks through its own pattern turns, as the lead
slides aft of the 3/9 line, or while the follower lag-pursues a lead that is still opening. On loss of visual the
pilot transmits `BuildLostSightOfTraffic` ("lost sight of the traffic").

**Downwind sequencing by projection.** `FOLLOW` is a sequencing instruction — 7110.65 §3-8-1 lists it beside
`EXTEND DOWNWIND` as a separate instruction; the pilot who accepts it owns the in-trail spacing (AIM §4-4-14.b,
§5-5-12.a), adjusts by extending rather than orbiting (AIM §4-3-5), and the traffic stops being a factor once it is in
the landing phase (AIM §4-4-14.a.2 NOTE 2), not once it has cleared the runway. The follower turns base when the traffic
has passed and the spacing will work out — the pilot-side mirror of §3-10-6 *anticipating separation*.
`ShouldHoldForLeadSequencing(ctx, wp)` therefore holds the base turn behind a pattern-flow-ahead lead until **all** of:

1. the lead is aft of the follower's 3-9 line (`IsFlowAheadLeadForwardOfWingline`: body-frame relative bearing beyond
   ±90° with a few degrees of margin, so the base leg is flown behind it — 14 CFR §91.113(g), restated for non-towered
   fields in AIM §4-3-4.d) — judged in the follower's own frame, not on the downwind axis, so a drifted or extended
   downwind does not distort it. `DownwindPhase` applies this gate unconditionally; a short approach (`SA`) waives only
   the two projection gates below;
2. projecting both aircraft along `RemainingPatternPathNm` at their present speeds, the follower crosses the threshold
   at least `RunwayClearanceSeconds(leadCategory)` (runway occupancy, threshold to clear: 60 s jet / 45 turboprop /
   40 piston-heli — simulation allowances anchored to §5-5-4.k.2's 50 s average, not a published per-category figure)
   after the lead crosses it, so the runway is clear when the follower arrives (§3-10-3; when either aircraft is
   Category III only "clear of the runway" qualifies, §3-10-3.a.1);
3. if the lead would still be airborne on final when the follower rolls out, the follower rolls out at least the
   category desired distance behind it (the in-trail spacing, applied to the *projected* geometry).

Every projection term errs toward holding: the follower is projected at the faster of its present and approach speeds
along a path shortened by the two corners it will cut turning base and final (`PatternCornerCutNm`), the lead at the
slower of its present and approach speeds (floored at 40 kt). The old rule compared *instantaneous* along-track
positions against the desired distance and ignored the base leg the follower still had to fly — a C172 told to follow
an LJ60 on a 1.3 nm final therefore flew a 3 nm final and turned base at the jet's touchdown
(`FollowStraightInJetBaseTurnTests`). `ShouldExtendDownwind` (proximity, `desired × 0.6` straight-line) now applies only
to a lead that is *not* flow-ahead — a lead on final is on a reciprocal track, so its straight-line gap is diverging
geometry, not trail spacing. `DownwindPhase` bounds the hold **spatially** with `MaxFollowExtensionNm = 4.0`; the
**temporal** bound is the lead lifecycle (the lead lands, despawns, or is lost from sight). The two caps are
complementary, not redundant.

**Upwind/crosswind sequencing — remaining pattern path.**

The downwind along-track hold does not transfer to the `UpwindPhase`/`CrosswindPhase` legs: the upwind leg's along-track runs *opposite* the downwind sequence axis (its heading is the runway heading, the reciprocal of downwind), so "further along upwind" means a *longer* path to landing, not a shorter one — a follower that is behind the lead on upwind is geometrically committed to a *shorter* downwind and would roll out on final *ahead* of the traffic it was told to follow.

To sequence correctly on every leg, `RemainingPatternPathNm` (`AirborneFollowHelper`) computes the remaining circuit distance to the threshold (upwind → crosswind → downwind → base → final); it is monotone toward landing and *increases* when a leg is extended (a longer upwind lengthens the downwind, and so does a crosswind flown past the runway's departure end; a crosswind turned short of it reads as if turned at it; a wider crosswind lengthens the base; a longer downwind lengthens the final — the downwind term uses the aircraft's **actual** perpendicular offset so a widened pattern counts its longer base).

"Follow" is in-trail spacing in remaining path, not turning at the leader's turn point: a follower on an extended upwind holds the upwind until it is spaced behind a lead already on crosswind, rather than cutting inside it.

A lead still joining the pattern (leg 0) is measured along its entry route, straight lines with no corner-cut credit, then the leg formula at the join.

A `PatternEntryPhase` is measured through its lead-in while `PTN-LEADIN` is still in its route, then its entry point, the joined leg read from the phase after the entry (`EntryJoinedLeg`; the entry's `Kind` only when none follows); a `MidfieldCrossingPhase` through the midfield point, then the teardrop fixes and `DownwindAbeam` when a `TeardropReentryPhase` is queued next; a `TeardropReentryPhase` through the fixes left in its route.

A straight-in entrant has no pattern waypoints and is measured from the runway (`FinalRemainingNm`, the larger of the along-final and straight-line distances to the threshold).

`ShouldHoldLegForRemainingPathSequencing` holds the current leg while `remaining(follower) < remaining(lead) + desired`, so the follower extends its upwind/crosswind leg (chasing) until it is a full `desired` of remaining path behind — converging without ever having to overtake the lead on the shared leg, because the lead is simultaneously shrinking its own remaining.

Gated (like every other follow path) by `IsLeadPatternFlowBehind` so a follower never extends a leg to fall in behind traffic that is actually behind it.

**A follower never self-turns to break the hold.** Once told to follow, an aircraft does not turn off its leg on
its own — it keeps flying the current leg until it is genuinely sequenced behind (the hold clears and it turns
normally) or the controller issues a turn. The shared `MaxFollowExtensionNm = 4.0` is therefore an *advisory*
threshold, not a forced turn: past it the pilot transmits a **one-shot** "extending {upwind/crosswind/downwind}
behind the traffic, unable to turn — request instructions" (`PilotResponder.BuildFollowExtendingUnableToTurn`,
latched per phase and snapshot-serialized as `FollowExtensionWarningIssued`) and continues on the leg. This applies
on `DownwindPhase` too (behind an `EXT` or runwayless lead; other leads hit the 2 nm give-up first) — the old cap-forced base turn is replaced by the same continue-and-advise behavior. AIM
4-3-2.c.2 (the upwind leg is an explicit separation/sequencing leg) and 5-5-12.a.1 / 4-3-5 (the follower
maneuvers as necessary and advises ATC — it does not fly an *unrequested* turn on its own).

**Pattern-aware FOLLOW install** (`CommandDispatcher.TryAirborneFollow` — issue #352).

When the follower is *not* already on a pattern leg for the lead's runway (no phase at all, a non-pattern phase, or a cross-runway pattern) and the lead is **established toward a known runway** (`IsEstablishedTowardRunway`: entry / crossing / teardrop / pattern leg / final / landing / touch-and-go with `AssignedRunway` set), FOLLOW is treated as a runway-sequencing instruction.

The dispatcher builds the follower a downwind entry to the **lead's** runway (the `TryEnterPattern` machinery, present-position join included) and lets the `DownwindPhase`/`AirborneFollowHelper` holds do the spacing. `CommandDispatcher.EnterPatternForFollow` names the runway and its airport on the request, so the follower's filed destination never picks the field.

Free pursuit cannot express "continue the downwind, extend, turn base behind" — `ComputeFreePursuitHeading` immediately parallels the lead's track, which from a downwind-shaped geometry is a ~180° about-face onto a parallel offset track (the #352 report).

The join side (`ChooseFollowJoinDirection`) is the **runway's established circuit**: the lead's `TrafficDirection` first, then the runway's natural direction (parallel-runway inference — 28R with 28L present flies right traffic), then the follower's own side, then FAA-default left (AIM §4-3-3).

The circuit must win over the follower's momentary side — joining on whatever side the follower occupies can build opposing circuits for one runway and, on close parallels, descends a base leg across the neighboring runway's final approach course (AIM §4-3-3 FIG 4-3-3 note 7).

A follower on the wrong side for the chosen circuit takes the alternate midfield entry at TPA (AC 90-66C Appendix A; Airplane Flying Handbook ch. 8, Figure 8-3B: a pilot does not use it when the pattern is busy) via `TryEnterPattern`'s wrong-side path. For a lead landing a *different* runway this models an implied runway change — 7110.65 §3-8-1's codified phraseology for traffic on another runway is a traffic advisory, not FOLLOW; the re-sequence is a deliberate trainer affordance.

Two paths still install `VfrFollowPhase` free pursuit: a genuinely **free-flight lead** (no runway to sequence onto),
and a lead on final with the follower already positioned in the **final-approach corridor**
(`CanJoinLeadFinalDirectly`: ≥ `FollowDirectFinalJoinMinAlongFinalNm = 1.5` out along the final course, cross-track
≤ `FollowDirectFinalJoinMaxCrossTrackNm = 2.5` and ≤ the along-final distance [a 45° cone], and no parallel runway's
final in between). There the direct in-trail join is the right shape — a full circuit would loop an aircraft that is
effectively number two on the approach. The corridor test is **position-only**: the instantaneous track is unreliable
(the follower may be mid-turn when the FOLLOW arrives). Same-runway pattern-leg FOLLOW keeps the cheap in-place
retarget once the sequence refusal below has passed.

**Sequence refusals** (`RouteFollow`: `DepartingLeadRefusal`, `MissedApproachFollowerRefusal`, `LeadGoingAroundRefusal`, then the runwayless and cross-runway refusals, then `FollowSequenceRefusal`). A refusal changes nothing: phase list, landing clearance, `FollowingCallsign` and an extended downwind are all kept.
- A follower on an instrument approach told to follow a lead whose assigned runway is another runway at the same airport (`ApproachCrossRunwayRefusal`, after the off-pattern guards and before the base/final cross-runway refusal) is refused "Unable, on approach for runway {rwy}, {T} is landing runway {rwy2}, request vectors" (7110.65 §7-4-3.c.2).

  An IFR follower (`HasFlightPlan` and not VFR) is refused anywhere on the approach; a VFR follower, or one with no flight plan, only when established on final (along-final ≥ 0, within `AirborneFollowHelper.OnFinalMaxCrossTrackNm` of the centreline) inside `ApproachGateDatabase.InsideFafLimitNm` — the published FAF distance to the landing threshold or 5 NM, whichever is closer (§5-7-1.b.4); otherwise it falls through to the re-sequence onto the lead's runway.

  A follower or lead with no assigned runway is not refused.
- A departing lead (airborne in takeoff, initial climb or a departure procedure, not a closed-traffic climb) is refused from any follower: "Unable, {T} is departing, request vectors". FOLLOW is arrival sequencing (7110.65 §3-8-1, §7-6-9.a).
- A follower on upwind, crosswind, downwind, base, final or an instrument approach refuses a same-runway lead that is behind in the sequence order above, or that has no sequence leg (a missed approach, a hold): "Unable, on {upwind|crosswind|downwind|base|final|approach} for runway {rwy}, {T} is not ahead of us, request vectors" (AIM §5-5-12.a.2). An approach follower that passes every refusal keeps its approach (below).
- A lead still on a pattern entry is accepted from upwind or crosswind (it may join downwind ahead, and controllers issue exactly this).

  From a downwind it is accepted while the point where it joins that downwind is still ahead of the follower, and refused once the follower is past it by more than 0.2 NM along the downwind (`AirborneFollowHelper.IsFollowerPastEntrantJoin`, a judgement figure), since the entrant would join behind it. An accepted follower that passes the join point before the entrant joins ends the follow with "unable to follow the traffic, extending downwind, request base turn" and holds the downwind.

  From base or final a straight-in entrant (`AirborneFollowHelper.IsStraightInEntry`) is ordered by remaining path to the threshold, accepted when its path is the shorter (AIM §4-3-3 NOTE 1); any other entrant is refused there, where getting behind a 45° entrant would take a 360 (AIM §4-3-5).

  From an instrument approach it is measured, not refused: accepted when its entry path is no longer than the follower's remaining path, otherwise refused with the approach text above; per tick a leg-5 follower keeps ordering it by that path. A follower on a pattern entry is never refused.

**FOLLOW from a go-around or a closed-traffic climb keeps the climb** (`GoAroundPhase` and the airborne closed-traffic `TakeoffPhase` answer FOLLOW `Allowed`; `CommandDispatcher.FollowRefusalOrRoute`).

A re-entering go-around and a same-runway closed-traffic climb are leg 1 (`PatternLegIndex`, AIM §4-3-2.c.2) as follower and lead; an accepted lead sets only `Approach.FollowingCallsign`, keeping the phase instance, `TargetAltitude`, the 400 ft `NoTurnAgl` heading gate, `Targets` and `NextLandingFullStop`, so a refusal leaves the chain untouched in the dry run and the real dispatch alike.

A lead behind is refused "Unable, on the go-around for runway {rwy}, {T} is not ahead of us, request vectors" or "Unable, on upwind for runway {rwy}, …" from the climb; an entry lead is accepted, flow-behind per tick until it joins.

Two aircraft with no circuit waypoints (two go-arounds, a go-around and a closed climb) order by along-track distance from the threshold on the follower's runway heading (`SharedLegOrderNm`), at command time and per tick alike.

Refusal order: departing lead, then `MissedApproachFollowerRefusal` (an IFR follower on its own missed — a non-reentering go-around or the published missed, `IsOnOwnMissedApproach` — "Unable, on the missed approach, request vectors", 7110.65 §4-8-9.a, §4-8-11.e.1), then `LeadGoingAroundRefusal` (a lead in a non-reentering go-around or on its missed, from any follower: "Unable, {T} is going around, request vectors", AIM §4-4-14.a.2 NOTE 2), then the runwayless and cross-runway refusals.

A VFR follower in a non-reentering go-around whose lead flies a circuit on its runway is converted in place to a pattern climb-out on the lead's side (`GoAroundPhase.RetargetForPatternClimbOut` via `PatternCommandHandler.TryChangePatternDirection`), dropping its landing clearance (§4-8-11.e.2, §3-10-5), and is then leg 1; with no such circuit it falls back to the chain-clearing install.

A runwayless lead from a climb gets the ±60° cone, plus the downwind box when the follower's side is known (persistent MLT/MRT, else its traffic direction), answering the same before and after the climb hands to `UpwindPhase`; a runwayless lead queued for another runway re-sequences through `FollowOntoQueuedRunway`, as from the upwind.

An accepted runwayless lead keeps the climb and arms a **pending pursuit** on it (`IPendingPursuitClimb.PursuesRunwaylessLeadAfterClimb`, snapshotted, disarmed by `ClearFollowState` and by a same-runway re-FOLLOW).

When the climb hands over, `PhaseRunner` starts the free pursuit with the circuit's pattern return (`VfrFollowPhase.BuildFollowPatternReturn`, then `InstallVfrFollowPhase`). A turn crosswind armed during the takeoff roll (`TurnCrosswindArmed`) is dropped there, since FOLLOW, the later instruction, supersedes it (7110.65 §2-1-5).

A pursuit that starts on the departure leg carries a **climb-out gate** (`VfrFollowPhase.ClimbOutGate`, `FollowClimbOutGate`): from the climb hand-over, from FOLLOW of a runwayless lead on the upwind, and from `InstallFollow` when the follower is on its upwind, an airborne closed-traffic climb or a go-around (with no circuit, the gate is the runway's own departure end, true heading and `ResolvePatternAltitudeFt − 300`).

While it holds, the pursuit flies the upwind heading and the upwind's speed schedule (the downwind baseline unless a speed was assigned, slowed for a lead close ahead) and leaves the altitude to the controller; it clears past the departure end (`UpwindPhase.PastDepartureEnd`) at or above TPA − 300, or at a lower assigned altitude once reached (`UpwindPhase.AtLegalTurnAltitude`; both are the upwind's own crosswind-turn rule, AIM §4-3-2.c.1, FIG 4-3-2 keys 4–5). A pursuit that starts on an upwind flying OFL/OFR keeps flying that offset track through the hold (`FollowClimbOutGate.LateralOffset`, referenced to the departure end as the upwind does).

The turn point is past the departure end, as the figures' key 5 puts it, not AIM 4-3-2.c.1's "at least 1/2 mile beyond the departure end" for the departure leg: the figure is the operational turn rule, and the altitude half usually binds later. Both climbs run `CheckLeadLifecycle` while following, clearing only the follow; an IFR follower that loses its lead also gets "{cs} visual separation terminated — radar separation required".

A closed-traffic climb onto a parallel of its pattern runway (`DepartureRunway` set, same airport, `RunwayGeometry.AreParallelRunways`; depart 28R for 28L traffic) is leg 1 as well, ordered by along-track distance from the pattern runway's threshold (its transition upwind already flies on the pattern runway's frame), and is refused "Unable, on upwind for runway {pattern rwy}, …".

Its climb-out gate is the farther of the two runways' departure ends along the pattern runway's heading (the end the transition upwind turns crosswind past, `PatternGeometry.ComputeTransition`, so the turn never crosses either runway's departure path; AIM §4-3-2.c.3, FIG 4-3-3 key 5), on the flown runway's heading, at the pattern runway's TPA − 300.

A closed-traffic climb onto a runway crossing its pattern runway (same airport, not a parallel; depart 28R for 33 traffic) is a **pattern entrant** (leg 0) as follower and lead through the airborne `TakeoffPhase` and its transition `UpwindPhase` (`AirborneFollowHelper.IsCrossingTransitionClimb`), until `MidfieldCrossingPhase` hands it to the pattern runway's downwind.

It is detected from the phase list — a closed-traffic climb whose next upwind is followed by a `MidfieldCrossingPhase`, or an upwind whose threshold lies more than 0.05 NM off the pattern runway's extended centreline — never from `DepartureRunway` alone, which is never cleared, so a later upwind reads leg 1.

Its frame is the queued crossing's pattern-runway waypoints (`CrossingTransitionWaypoints`, used by `SequenceWaypoints` and `FirstPatternWaypoints`, so a pursuit's pattern return carries the pattern runway's side and altitude); its remaining path (`EntryRemainingPathNm`) is a straight line to the crossing's midfield target then the pattern runway's downwind, no corner credit.

As a follower it is never refused by the same-runway sequence check (`SequenceRefusalPosition` null), the cone says "Unable, on pattern entry for runway {pattern rwy}, {T} is not ahead of us, request vectors", and its transition upwind is not extended by the remaining-path leg hold (it spaces by speed until the crossing hands to the downwind). As a lead it is not departing: accepted from upwind, crosswind and downwind followers (flow-behind until it joins), refused from base and final.

Its climb-out gate is the **flown** runway's own departure end and heading (not `PatternGeometry.TransitionDepartureEnd`, which may pick the pattern runway's end) at the pattern runway's TPA − 300 (`VfrFollowPhase.CrossingTransitionGate`, AIM §4-3-2.c.1, FIG 4-3-2/4-3-3 keys 4–5); once in `MidfieldCrossingPhase` there is no gate. A closed-traffic climb whose pattern runway is at another airport is a departing lead.

**...but not from base or final.** The re-sequence is refused when the follower is already on `BasePhase` or `FinalApproachPhase` ("Unable, on {base|final} for runway {rwy}, request vectors to follow {T}").

From there the follower is low and close in, and swinging it onto a closely-spaced parallel would fly a low crossing of its original runway's final approach course (AIM §4-3-3 FIG 4-3-3 note 7 — do not penetrate the parallel's final; §4-3-5 — no unexpected pattern maneuvers). The controller re-sequences explicitly (`ELB`/`ERB`), vectors, or sends it around. Re-sequencing from upwind / crosswind / downwind / pattern-entry is allowed.

**A lead with no runway, from a pattern leg** (`TryRouteRunwaylessLead`, `TryFollowFromPatternLeg`). A follower on a pattern leg with an assigned runway refuses a lead on the ground unless the lead is rolling out on the follower's own runway ("Unable, {T} has landed" for a lead in its landing rollout or runway exit, "Unable, {T} is on the ground" for any other).

It also refuses a lead whose runway or filed destination is another airport ("Unable, {T} is inbound to {APT}, request vectors"; `LeadBoundElsewhereRefusal`, airports compared with `AirportIdsMatch`, so HWD 28R is not OAK 28R).

From final it refuses ("Unable, on final for runway {rwy}, request vectors to follow {T}"); from every other pattern leg (a pattern entry, crossing or teardrop, upwind, crosswind, downwind, base) it refuses a lead that is not ahead within ±60° of track ("Unable, on {leg} for runway {rwy}, {T} is not ahead of us, request vectors", `{leg}` being "pattern entry" for the three entry phases; `ConeRefusalPosition`).

An upwind or crosswind follower also accepts a lead inside the **downwind box** (`IsLeadInDownwindBox`): along the downwind line from the downwind turn point to 3 NM past the base turn point, between half the downwind offset and the offset plus 1.5 NM from the extended centerline on the circuit side, tracking within ±90° of the downwind heading — traffic it falls in behind by flying its normal circuit, with no 360 (AIM §4-3-5); a lead astern on the runway line stays refused.

The three limits are judgement figures from the aviation review. Approach and pursuit followers do not take this path; they have their own guards, below.

**Guards for a follower off the pattern legs** (`GroundOrElsewhereLeadRefusal`, `RunwaylessLeadConeRefusal`, after the pattern-leg path in `RouteFollow`).

A follower on an instrument approach, in a `VfrFollowPhase` pursuit (a turn-out included) or outside the pattern refuses a lead on the ground ("Unable, {T} has landed" for a lead in its landing rollout or runway exit, "Unable, {T} is on the ground" for any other), except that a pursuit accepts a lead rolling out on its own runway (its `FollowPatternReturn.Runway`, else the assigned runway; the lead lifecycle ends that follow next tick and the pursuit returns to its circuit).

An approach follower refuses every ground lead and keeps its approach, a lead rolling out on its own runway included ("Unable, {T} has landed", or "is on the ground" for a lead off the runway): a lead already on the ground is no longer traffic to follow, and the lead lifecycle would end the follow on the next tick. It refuses a lead bound for another airport with the pattern legs' text when the airport it is actually working (a pursuit's return-circuit runway's airport, else the assigned runway's airport, else the filed destination) is known and differs; an unknown airport on either side refuses nothing.

A `FOLLOW` of the lead a pursuit is already flying is acknowledged and changes nothing (same phase, path, pattern return and turn-out), even when that lead has since drifted outside the cone.

Otherwise an approach or pursuit follower refuses a runwayless lead outside the ±60° cone — "Unable, on approach for runway {rwy}, {T} is not ahead of us, request vectors" from an approach, "Unable, {T} is not ahead of us, request vectors" from a pursuit or an approach with no assigned runway.

As an exception, an approach follower also accepts a lead whose straight-line distance to its threshold is shorter than its own remaining path (`AirborneFollowHelper.FollowerRemainingPathNm`), which covers traffic ahead in sequence but behind the track during a course reversal (aviation review).

A refused `FOLLOWF` leaves traffic-in-sight as it was; only an accepted one marks it.

A lead with a pattern entry queued for another runway (`PatternCommandHandler.QueuedPatternEntry`) is refused from base or final, the same low, close-in re-sequence the cross-runway refusal covers; from any other leg FOLLOW builds a pattern entry to the queued runway, as the cross-runway re-sequence does, on the side the queued entry names (ERx right, ELx left), then for an entry that names no side (EF) the lead's `TrafficDirection`, then the runway default.

The queued entry's side comes first because a runwayless lead's phase direction can only be left over from an earlier circuit. Otherwise (nothing queued, or an entry for the follower's own runway) it pursues the lead with a `FollowPatternReturn` (its own runway, circuit side and pattern altitude).

An unknown lead runway is never read as "same runway": the in-place retarget would leave a follower on base only a speed cap, which can only slow it and so moves nothing when it is already slower and far enough back.

**A new lead during a pursuit** (`CommandDispatcher.PursuitNewLeadRoute`, after the same-lead acknowledgement and before the cone). A pursuit that left its circuit from base (`FollowPatternReturn.FromBase`), or one turning out, compares a new runway-bearing airborne lead on that circuit (`VfrFollowPhase.NewLeadCircuit`: the turn-out's circuit while turning out, else the from-base return).

A lead landing another runway is refused first, "Unable, {T} is landing runway {rwy2}, request vectors" (7110.65 §7-4-3.c.2). A lead on a pattern entry other than a straight-in (`AirborneFollowHelper.IsStraightInEntry`: an entry that joins the final) is refused "Unable, {T} is not ahead of us, request vectors".

Otherwise the lead is ahead when its `SequenceRemainingPathNm` is no longer than the follower's own path (`VfrFollowPhase.FollowerPathToThresholdNm`: the shortest path to the threshold from its final-frame position at its base turn radius), no tolerance, and is refused with the same not-ahead text when it is longer or infinite (no sequence leg).

An accepted lead is retargeted in place (`UpdateTarget`): the pattern return is kept, no downwind entry is built, and a running turn-out ends. A straight-in entrant is compared by path because it is already flying toward the final the follower joins, so falling in behind it takes only an extension or S-turns (AIM §4-3-3 NOTE 1, 7110.65 §3-8-1; aviation review).

A pursuit that did not leave from base keeps table H: a runway-bearing lead gets the downwind entry, a runwayless one the cone; ground leads keep the rule above.

**FOLLOW from an approach keeps the approach** (`InterceptCoursePhase`, `ApproachNavigationPhase`, `ProcedureTurnPhase`, and a `HoldingPatternPhase` with `IsHoldInLieu` accept it; `CommandDispatcher.KeepApproachFollow`).

A same-runway lead that passes the refusals, or a runwayless lead inside the cone, sets only `Approach.FollowingCallsign`: phase list, landing clearance, turn overrides, altitude and speed targets and traffic-in-sight are kept (7110.65 §7-2-1.a.2 — a follow is pilot-applied visual separation, not a visual approach; §4-8-11.a).

A procedure-turn or hold-in-lieu follower is measured by the straight line to its reversal fix plus the approach path from there (`FollowerRemainingPathNm`); a lead on one has no sequence leg.

The published missed approach is not the approach: an `ApproachNavigationPhase` with `IsMissedApproach`, or the `HoldingPatternPhase` with `IsMissedApproachHold` its fixes end in (`AirborneFollowHelper.IsOnMissedApproach`), has no sequence leg, an IFR follower on its own missed, hold included, refuses "Unable, on the missed approach, request vectors" and a VFR one is re-sequenced with no landing clearance (§4-8-11.e, §4-8-9).

A lead going around or on its missed is refused from an approach ("Unable, {T} is going around, request vectors"; a lead already in the missed-approach hold is named "Unable, {T} is holding, request vectors" and is not a go-around for `AirborneFollowHelper.IsGoingAround`), and if it goes around during a kept-approach follow the follow ends, the approach continues and the RPO sees "{cs} follow of {T} ended — {T} went around".

An IFR follower (`AirborneFollowHelper.IsIfrFollower`: a flight plan and not VFR) that loses sight of its lead outside a visual approach also gives the RPO "{cs} visual separation terminated — radar separation required". A repeat FOLLOW of the same lead is acknowledged unchanged while that lead still lands the follower's runway or has none.

Only the VFR cross-runway re-sequence from outside the FAF still tears the approach down: `ClearPhaseChainKeepingClearance` releases the turn overrides and re-arms the assigned altitude, drops the landing clearance (§3-10-5.a/c; a clearance with no `ClearedRunwayId` counts as one for the previous `AssignedRunway`) and tells the RPO "{cs} {summary} cancelled by FOLLOW, landing clearance RWY {oldRwy} cancelled".

FOLLOW during a **wrong-side entry** (`MidfieldCrossingPhase` / `TeardropReentryPhase`) is additive for the same
runway: both phases accept `Follow`, run `CheckLeadLifecycle` + the free-flight spacing speed loop each tick
(mirroring `PatternEntryPhase`), and the `DownwindPhase` the entry feeds runs all the sequencing holds. Clearing the
crossing to free-pursue instead would discard the wrong-side entry (#352).

### FOLLOW rulings a change must respect

The reasons behind the behaviour above, with the alternatives that were tried or weighed and rejected. "Judgement figure" marks a value or rule the aviation review set where 7110.65 and the AIM give no figure.

- **Every refusal is a spoken pilot "unable".** Accepting a follow commits the pilot to maneuver as necessary to stay in trail (AIM §5-5-12.a.1, §4-4-14.b), and the pilot tells the controller promptly when it cannot accept that responsibility "for any reason" (AIM §5-5-12.a.2, §4-4-14.b NOTE). A lead the follower could reach only by a 360 or another major maneuver is refused (AIM §4-3-5), and the wording puts the reason first, then the request.
- **`FOLLOWF` is `FOLLOW` with the traffic-in-sight report folded in, nothing else.** The phase gate reads `FollowForce` as `Follow` (`CommandDispatcher.PhaseGateType`), so `FOLLOWF` keeps the pattern leg, the final and the landing clearance, and meets every refusal `FOLLOW` does. Rejected: a separate canonical type that no phase listed, which cleared the chain and its landing clearance and bypassed every refusal.
- **The ±60° cone is for runwayless leads only.** A same-runway lead is judged by sequence order, never by bearing: from a 3 NM final a lead on downwind abeam the threshold bears about 14° off the follower's track, so the cone would call it ahead.
- **The downwind box, not a cone on the downwind heading**, for upwind and crosswind followers. The track cone alone refused traffic on the downwind line the follower joins behind by flying its own circuit; a cone on the downwind heading accepted a lead directly astern, since upwind and downwind are antiparallel. The box's three limits are judgement figures.
- **No command-time ahead gate for a follower outside the pattern with a runway-bearing lead.** It is expected to maneuver into the sequence (7110.65 §7-6-9.a; AIM §5-5-12.a.1), and falling in behind is the pattern entry's job.
- **A pattern-entry lead is measured, not refused, from an instrument approach**: an approach follower 8–10 NM out can fall in trail behind a 45° entrant (AIM §5-5-12.a.1; 7110.65 §3-8-1). The entry path's straight lines with no corner-cut credit are a judgement figure, as is the crossing-runway climb's straight line to its midfield target.
- **"Inside the FAF"** is along-final distance at or below the published FAF distance or 5 NM, whichever is closer to the runway, 5 NM with no FAF: a judgement figure reading 7110.65 §5-7-1.b.4. An `InterceptCoursePhase` follower not yet on the final is outside.
- **An IFR follower is one with a flight plan that is not VFR**; no flight plan counts as VFR (14 CFR §91.173; 7110.65 §4-8-11.d).
- **A re-sequence that voids a landing clearance always says so** (7110.65 §3-10-5.c).

  Every path that drops the landing clearance tells the RPO with the same text, `{Callsign} {summary} cancelled by FOLLOW, landing clearance RWY {oldRwy} cancelled`: the approach path above does, and so does a cross-runway re-sequence from a pattern leg (`TryFollowIntoLeadPattern` from entry, upwind, crosswind or downwind) or `FollowOntoQueuedRunway`, whose `TryEnterPattern` drops it (`CommandDispatcher.EnterPatternForFollow`). An entry that keeps the clearance (the same runway) warns nothing.
- **A runwayless lead also keeps the approach** (judgement figure): a lead with no runway gives no landing sequence, and an IFR follow is pilot-applied visual separation that never leaves the cleared approach (7110.65 §7-2-1.a.2, §7-4-3).

  Only segments of the cleared approach are kept (§4-8-11.a): a plain en-route or published hold is not one and keeps the install (judgement figure). The hold-in-lieu is an explicit flag (`HoldingPatternPhase.IsHoldInLieu`), never inferred from a circuit limit. A procedure-turn or hold-in-lieu follower's path takes no credit for the outbound leg or the turn (judgement figure).
- **No command-time gap refusal for a lead already on final** when the approach is kept: the running checks (pre-final spacing, `FinalApproachPhase`'s S-turn, the structural break-off, the "unable to maintain separation" cancel) handle it.
- **Loss of sight.** An IFR follower's loss tells the RPO "visual separation terminated — radar separation required" (7110.65 §7-2-1, §4-8-11.c); a VFR follower gives only its own "lost sight" call (AIM §5-5-12.a.2; no RPO line, a judgement figure on §4-8-11.d.2/d.4). A lead that lands ends the follow with no visual-separation line, since traffic in its landing phase is no longer a factor (AIM §4-4-14.a.2 NOTE 2).
- **A lead that goes around during a kept-approach follow** ends the follow with no pilot transmission, since the lead is still in sight (judgement figure). It does not fall back to `FinalApproachPhase`'s baseline spacing, because a re-sequencing lead can end up behind the follower (judgement figure). A lead already going around is refused from an approach (judgement figure; AIM §5-5-12.a.1).
- **A lead reassigned to another runway ends the follow of a follower with its own runway**, silent for the pilot and told to the RPO (judgement figure, mirroring the lead-goes-around end). FOLLOW is same-runway sequencing (7110.65 §3-8-1), a refused cross-runway lead is the §7-4-3.c.2 ruling, a runway change is explicit and keeps its own landing clearance (§3-10-5.c), and a follower that ends visual separation on an IFR flight is told so (AIM §5-5-12.a.1). A pursuit that keeps a circuit refuses a new cross-runway lead, as the turn-out does, since the per-tick check would end the follow on the next tick.
- **Pre-final spacing only slows the follower**, floored at the category approach speed plus the wind additive (judgement figures; 7110.65 §5-7-1.d; AIM §5-5-11.a.4, §5-5-9.a.2–3; the additive is manufacturer technique, and AIM §5-4-23.e makes spacing the pilot's). The intercept's 1.3 × approach-speed ceiling is a judgement figure.

  The floor uses the assigned runway's heading, not the final course, so it does not jump at the hand-off onto an LDA or SDF final. Nothing is written inside the 60 s stabilization window (judgement figure), and the fix-speed ceiling is re-latched after an explicit speed clears (7110.65 §5-7-4.a NOTE). Rejected: a speed baseline at the ceiling instead of the lead's IAS, which settled about 1.6 NM inside the desired gap and could not match a slower lead.
- **Climb followers keep the climb.** Two aircraft with no circuit waypoints (two go-arounds, a go-around and a closed climb) order by along-track distance from the threshold, a judgement figure. A runwayless lead accepted from a climb arms the pending pursuit instead of starting one from a few hundred feet.

### `VfrFollowPhase` — free pursuit + auto-join

`VfrFollowPhase` (a partial class in `src/Yaat.Sim/Phases/Pattern/`: `VfrFollowPhase.cs` holds the fields, constants, `OnTick`, the climb-out gate, `ReturnToPattern` and the snapshot code, `VfrFollowPhase.Excursion.cs` the free-pursuit excursion and lead-base / extension family, `VfrFollowPhase.Joins.cs` the pattern, base and final joins, and `VfrFollowPhase.TurnOut.cs` the turn-out; built by `CommandDispatcher` for FOLLOW) follows in trail behind the lead along its recorded ground path (below) and matches the lead's speed. Altitude is untouched unless the pursuit carries a `FollowPatternReturn` (it started from a pattern leg): then `OnStart` targets pattern altitude, or the lower of the present and pattern altitude when it started from base, and drops the base leg's glideslope descent (AIM §4-3-3).

When such a pursuit ends (lead lost or despawned, landed with no sane final join, spacing lost), `ReturnToPattern` re-enters the pattern for the follower's own runway on its own side, or for the landed lead's runway when the lead is down and its runway was captured (`LifecycleReturn`) ("{cs} follow ended, re-entering {right|left} traffic runway {rwy}").

The re-entry continues the circuit forward from where the follower is, by the leg `ReturnEntryLeg` picks, never turning back. Past the threshold it is the upwind when flying the runway's way (so it continues upwind, crosswind and downwind, AIM §4-3-3, instead of turning back onto the final), else the downwind. On the approach side the final comes first, at any distance out, when the final join's gates pass (`CanSequenceOntoFinal`; `JoinReturnFinal`, clearance carried): a pursuer aligned on the final whose lead despawns or is lost joins it however far out, before the forward window is checked. Otherwise, no farther out than the circuit's base turn point plus `BaseExtensionLimitNm` (the room a follower extending a leg for spacing may take; the window bounds only the base and downwind steps), `ForwardReturnLeg` takes in order: on the non-pattern side the downwind (a follower on the far side of a close parallel takes the midfield crossing, as any wrong-side entry does); a base turned from here when heading toward the final with room for the final turn (`CanTurnBaseFromHere`: the turn radius plus `ReturnBaseMinFinalNm` out, and the radius off the centerline; `JoinReturnBase`, built by `BuildBaseFromHere`, clearance carried); the downwind when heading within 90° of the downwind heading; else the upwind. Farther out it is the downwind. A spacing loss behind the lead (the excursion's `forwardJoins: false`) never takes the base or final, which would put the follower back in front of or onto the lead; with no turn-out it takes the downwind. Within `TurnOutRangeNm` behind a lead on base or final, with the follower on the pattern side, a spacing loss instead breaks off through the turn-out (below).

`TryEnterPattern` builds a fresh phase list, so an armed `PatternRunway` (a `COPT MLT 28L` flown on the 28R circuit) is carried into the re-entry by `KeepArmedPatternRunway`.

`PatternReturn` (with `FromBase`) is snapshotted in `VfrFollowPhaseDto`, null for older snapshots. A return's pattern altitude is read from the circuit the follower was flying, and otherwise, as for a turn-out to a runway other than the return's, from `ResolvePatternAltitudeFt` (an authored or commanded override, else field elevation plus the category's pattern height).

**Lateral trail-keeping — `AirborneFollowHelper.ComputeFreePursuitHeading`.** The phase records the lead's ground path (`LeadPathTrail`: a sample every 0.05 NM, the last 4 NM, seeded from the lead's `PositionHistory` on the first tick and snapshotted as `VfrFollowPhaseDto.LeadPath`) and measures the gap **along that path**.

The desired gap is the pattern spacing `DesiredDistanceForLeader` for a lead in or bound for the pattern, `RequiredFinalInTrailNm` for a lead on a straight-in final, and the free-flight spacing otherwise.

Once spaced, the follower points its nose at the lead while the lead is on a straight leg (the path to it within 15° of the lead's track) and through the lead's turns steers at a point on the path ahead, so it turns where the lead turned rather than cutting the corner (AIM §5-5-12.a.1 and §4-4-14.b: in trail).

**Too close** (along-path gap short of desired by more than ~0.1 NM), it slows to its speed floor and flies a shallow S-turn excursion (AIM §4-3-5): 30° off the lead's track, 45° when short by more than 0.3 NM (turboprops and jets 30° only).

The excursion goes to the pattern's outside, never toward the final or a parallel final (a side with a parallel centerline within the cap + 0.5 NM is closed; both closed means speed alone), and is capped at max(1.0 NM, 3 turn radii) off the lead's track (1.5 NM for turboprops and jets).

It ends at desired + 0.1 NM, the side latched in `FollowWidenState` (serialized), and the pilot says "S-turning for spacing behind the traffic" at most once a minute, or "extending downwind for spacing behind the traffic" (`IsExtendingDownwind`) when it is extending the lead's pre-base leg and that leg tracks within `ExtendingDownwindMaxOffDeg` of the circuit's downwind heading (the two calls share the one cooldown). While more than 0.3 NM off the path the target speed is capped at the lead's, so an ended excursion does not speed back in. At the cap without the gap it holds parallel at the floor and **extends** past the lead's base turn point, turning base once the gap (the lead's path from its base start plus the extension) is met.

At 2 NM past that point (`BaseExtensionLimitNm`), or nearing the final, the follow ends: the follower installs a held extended downwind for the lead's runway and direction and calls "unable to follow the traffic, extending downwind, request base turn" (AIM §5-5-12.a.2); `TB`, `ERB`/`ELB` or `EXT` then work as on any downwind. Below `TrailMinLeadGroundSpeedKt = 35` the lead's track is unreliable and it degrades to pure pursuit.

Why the pursuit builds spacing this way. A follower close behind a lead often sits at its speed floor already (the S2-OAK-3 case held 0.86–0.91 nm behind a piston), so no gap gate can be met by speed alone; the spacing has to be built laterally, starting as soon as the gap is short rather than waiting for the speed floor, until the follower can point its nose at the lead and follow in a chain.

The S-turn is shallow and never a 360 or a 90° turn-out, because an unannounced maneuver in the pattern must stay minor (AIM §4-3-5).

**Fall-in behind the lead** (`AirborneFollowHelper.FallInSteer`, `VfrFollowPhase.AnnounceFallIn`). A follower level with or ahead of its lead along the lead's path (gap at or below zero) with no extended leg makes no S-turn, which only lengthens a gap that exists: any running excursion ends and it turns out to the side of the lead's track it is on, aiming at the point abeam the lead offset by the excursion's offset cap (`ChooseFallInSide`).

The side never crosses the lead's track. Only within the cap of that track inside a circuit it is the pattern's outside; exactly on the track, the right; a side toward a parallel final is closed as for the S-turn (the other side only within the cap of the track outside a circuit), and with both closed it holds the lead's track. The turn is forced that way (`PreferredTurnDirection`) only while the follower tracks within 90° of the lead's, and ending the follow clears it (`EndFallIn`).

Within `FallInEstablishedNm = 0.1` of its offset line it is established: it holds parallel at its speed floor until the lead passes, correcting back toward the line, and turns out again only when it drifts below half the cap. Once the gap is positive again the normal pursuit resumes. A stalled established fall-in counts toward the stall turn-out's `StallWindowSeconds` (`IsParallelHold`).

It makes one call per encounter when the turn exceeds 92° (`FallInCallMinTurnDeg` plus a 2° tolerance): "{callsign}, we're ahead of the traffic, turning out to fall in behind." (`PilotResponder.BuildFallingInBehind`). The state (`FallInSide`, `FallInCalled`, `FallInEstablished` on `FollowWidenState`) is snapshotted on `VfrFollowPhaseDto`.

There is one gap target (the join's pattern spacing plus ~0.1 nm hysteresis, measured along the lead's recorded path), so the excursion, the base join and the chain agree on when the follower is spaced.

Once spaced it flies the lead's ground track through the lead's turns, because pure pursuit cuts the corner and loses up to ~0.3 nm; in trail is what AIM §5-5-12.a.1 asks. At the extension limit it keeps flying the extended leg and asks for a base turn rather than re-entering by a downwind entry, which would reverse it against the downwind flow (AIM §4-3-5).

**Turn-out to the downwind heading** (`TryStartTurnOut`, `TickTurnOut`). A follower level with or ahead of its lead cannot drop behind a lead flying the same speed, and continuing to the final ahead of it is cutting in (AIM §4-3-4). The S-turn only lengthens a gap that already exists; a negative gap needs a major maneuver, which a pilot may fly after advising the controller (AIM §4-3-5).

The turn-out is that maneuver: an "extend downwind" (7110.65 §3-8-1) flown after the fact, in the pattern flow (AIM §4-3-3), whose gain grows with the time it is held. It is not a go-around (flown from final, and a controller instruction) and not a self-initiated 360 (the controller's tool under 7110.65 §3-8-1, with a fixed gain that fails for a lead farther out).

The S-turn's "no 360, no 90° turn-out" binds only the unannounced S-turn, not this announced turn-out. A later controller command (a 360 or 270, a re-sequence, a base turn) overrides it.

- **Trigger**, checked each pursuit tick: the lead is airborne on base or final to a runway (final by phase or by geometry, `IsOnFinalByGeometry`, straight-in finals included) and the follower is on that runway's pattern side within `TurnOutRangeNm = 5` of its threshold.

  In addition, either the follower is level or ahead by path (its shortest path to the threshold, a turn to final in the pattern direction at `BasePhase.TurnRadiusNm`, `ShortestPathToThresholdNm`, is no longer than the lead's remaining path), or the S-turn excursion has stalled alongside the lead, or a base break-off requested it (`RequestTurnOut`), or the pursuit lost spacing ("unable to maintain separation") with the same range, side and lead-on-base-or-final conditions, which needs neither level-or-ahead nor a stall. Beyond the range, or with no turn-out circuit, a spacing loss keeps the re-entry via the downwind. A follower level with or ahead of a lead that is not yet on base or final falls in behind it instead (*Fall-in behind the lead* above).

  The excursion has stalled when it is at the offset cap, more than `StallShortfallNm = 0.1` short of the gap, and the gap grew by less than `StallMinGrowthNm = 0.05` over `StallWindowSeconds = 20` (`ParallelHoldStalled`).

  A requested turn-out skips the 5 nm range (the range still gates the per-tick trigger) and is consumed before the base, pattern and final joins, so a break-off never flips straight into a join. The circuit it rejoins is the pursuit's own pattern return when that names the lead's runway, else the lead's runway in the lead's traffic direction (`TurnOutDirection`).

  A lead with no traffic direction (an IFR-style straight-in) leaves the side to the field. At an airport with a tower (`PhaseContext.ToweredAirports`, the room's towered set; a configured tower counts as operating), the follower turns out on its own side of the extended centerline, away from the final, so the turn-out never crosses the lead's final.

  Two cases keep the runway's default instead of the follower's own side: a follower on the side that faces the runway's L/R parallel (its own turn-out would cross the parallel's final, AIM §4-3-3 FIG 4-3-3 key 7), and a follower within one turn radius of the centerline (`BasePhase.TurnRadiusNm` at its true airspeed), whose turn would carry it across the final. Treating every configured tower as open is a simplification: at a part-time tower after hours the published side would apply.

  At an airport without one it takes the runway's default (`PatternGeometry.InferDefaultPatternDirection`, else left). A follower on the other side of that default gets no turn-out and keeps the S-turn, extension and "unable to follow" fallbacks.
- **One call** on the tick it starts: "turning downwind for spacing behind the traffic, request base turn." (`PilotResponder.BuildTurningDownwindForSpacing`, see [`pilot-phraseology.md`](pilot-phraseology.md)). It says "behind the traffic", not "the traffic is behind us", because the lead may still be behind or level when the follower turns. A spacing-loss break-off makes the same call naming the lead ("turning downwind for spacing behind {lead}, request base turn").
- **The turn**: to the runway's reciprocal (the downwind heading), the way that first moves the follower away from the final centerline (`ReversalTurn`): from base, 90° against the pattern direction; from a heading parallel to the final, 180° turning outward, at the category's pattern bank. It levels at the circuit's pattern altitude, climbing back from a base descent if need be (an assigned altitude stands), at approach speed. The S-turn excursion and the stall window are dropped.
- **Break-off bank** (`ApplyBreakOffBank`): when a spacing-loss break-off starts within the radius of the turn the follower would otherwise fly (its turn rate at its ground speed) of the centerline on the pattern side, the turn-out flies at `BreakOffBankDegrees = 30°` of bank, never slower than the rate it replaces, so the reversal stays off the parallel runway's final (AIM §4-3-3 FIG 4-3-3 key 7, guidance that binds the pilot). The 30° is a judgement call, no FAA figure. A controller `TRATE` wins. The replaced turn-rate override is restored at every end of the turn-out and of the phase (`RestoreBreakOffTurnRate`).
- **Offset band**: from a floor at the excursion's offset cap (`ExcursionLimitsFor`: max(1.0 nm, 3 turn radii), 1.5 nm for turboprops and jets) to a ceiling `TurnOutBandWidthNm = 1.0` beyond it. Below the floor it flies `TurnOutCorrectionDeg = 30°` outward of the downwind heading, above the ceiling 30° inward (`TurnOutOffsetCorrection`), unless the correction would carry it toward a parallel runway's final (`CorrectionMeetsParallelFinal`).
- **Exit to base**, once the reversal is done and both hold (`ShouldExitTurnOut`): the lead has passed abeam (nearer the threshold along the final), and the gap a base turned now would roll out with, by `BaseFollowSpacing`'s own projection with runway occupancy (`ProjectedBaseGapNm`), is at least the pattern spacing plus `TurnOutExitMarginNm = 0.1`; and the base turn crosses no parallel runway's final.

  Judging by the base's own projection means the base it installs never breaks off again. It then turns base in the pattern direction from where it is: `PatternBuilder.BuildCircuit(Base, present along-final distance, pattern altitude)`, still following, carried clearances reapplied.
- **Distance limit**: `TurnOutMaxExtensionNm = 2.0` along the final past the turn-out point, or `TurnOutMaxAlongFinalNm = 6.0` from the threshold, without the exit → the follow ends into a held extended downwind for the controller's base turn, with an RPO note and no second call (the no-room rule above).
- **Lead lands, goes around or leaves the final** (or is lost) → the follow ends and the follower, already on a pattern-side downwind, re-enters the circuit by the leg `ReturnEntryLeg` picks (the downwind from the turned-out heading, `ReturnToPattern`) with its landing clearance, turns base at the circuit's normal base point, and says nothing.
- **Lead now landing another runway** → the same re-entry, with the RPO line of the lead lifecycle's runway-change end in place of `ReturnToPattern`'s own "follow ended, re-entering" line (`MarkFollowEndedByLeadRunwayChange`).

The turn-out state (`FollowTurnOut`: circuit and start point), a pending request, the stall window and the break-off bank with the turn-rate override it replaced are snapshotted on `VfrFollowPhaseDto` as nullable fields; older snapshots restore without them.

When the lead is in a pattern, `VfrFollowPhase.TryJoinLeadPattern` rebuilds the follower's phase list with a full circuit copied from the lead's runway/direction/altitude, gated on **three** conditions:

1. follower within `JoinRangeNm = 3.0` of the lead's downwind abeam point,
2. follower within `MaxJoinGapNm = 5.0` of the lead itself (guards against a stale pattern), and
3. follower on the **pattern side** of the runway centerline (`VfrFollowPhase.IsOnPatternSide`, which uses the positive-is-right cross-track convention).

A join is also refused (`VfrFollowPhase.PatternJoinRefusal`, debug-logged, retried each tick) while the follower is ahead of the lead along the lead's path, or inside half the spacing the joined leg keeps (`AirborneFollowHelper.TooCloseToKeepFollowing`, the test the follow cancel shares), or while the lead is on base, final or landing, or on a base or final pattern entry, and the follower is past the downwind abeam point without being established on the downwind (the entry would turn it back against the downwind flow; the turn-out puts it behind the lead instead).

On join it preserves `FollowingCallsign` so the pattern phases keep adjusting spacing, and skips `PatternEntryPhase`
if the follower is already established on the downwind leg.

**Lead on base — `TryJoinLeadBase`.** Runs before `TryJoinLeadPattern` while the lead flies `BasePhase`, which records where its base began (`BasePhase.StartPoint`, `BasePhaseDto.StartLat/StartLon`; an old snapshot falls back to the lead's position).

The follower joins that base when it is on the pattern side, its path does not cross a parallel's final, it is not past the lead's base line, the turn at the entry is ≤ 120°, it is within 5 NM of the entry, and the straight-line gap is at least the desired spacing.

It flies a base entry to the start point and then `PatternBuilder.BuildCircuit(Base, …)` on the lead's runway, direction and final-turn distance, entering at the lowest of the lead's pattern altitude, its own category's and (from a base-leg pursuit) its present target; a controller-assigned altitude is kept.

Every landing-family clearance the follower holds (land, touch-and-go, option, stop-and-go, low approach) is carried onto this and every other join (`InstallJoinedCircuit`). Retargeting FOLLOW to another lead drops the old lead's path and base.

Joining the lead's own base at its start point puts the follower on the same runway, direction and final-turn distance as the lead, so the normal pattern spacing keeps the distance by speed alone; this holds for every pursuit, a FOLLOW from a clean start included. The follower's position is judged against the lead's base line, not the start point itself, because a pattern-entry waypoint completes 0.5 nm out (`FlightPhysics.NavArrivalNm`).

**Straight-in lead — `TryJoinLeadFinal`.** When the lead is on a straight-in final/landing to a known runway but
has *no* pattern-leg waypoints to copy (e.g. an IFR aircraft that spawned directly onto `FinalApproachPhase`),
`TryJoinLeadPattern` returns null and `TryJoinLeadFinal` takes over. It sequences the follower onto that runway's
final once the in-trail spacing, measured along the final (`AlongFinalNm(follower) − AlongFinalNm(lead)`, as the landed-lead gate measures), is at least `RequiredFinalInTrailNm`: `SameRunwayInTrailFloorNm
= 1.5` when the pair has no on-approach wake minimum, `WakeLeadInTrailFloorNm = 2.5` when it has one; and the follower is aligned for a sane
intercept (`|cross-track| ≤ MaxFinalJoinCrossTrackNm = 1.0`, `intercept ≤ MaxFinalJoinInterceptDeg = 30°`, not inside
`MinFinalJoinDistNm = 0.5` out along the final, which keeps the follower on the approach side: a follower past the threshold, upwind of it or abeam it, never joins the final). The join is also refused when a
near-parallel runway's extended centerline lies laterally **between** the follower and the target centerline
(`JoinCapturePathCrossesParallelFinal`, heading delta ≤ 10° against **either stored end** — navdata stores each
physical runway oriented to an arbitrary end, e.g. KOAK stores 10L/10R, so a stored-orientation-only test silently
never fires): the 1.0 nm cross-track allowance dwarfs closely-spaced parallel separation (OAK 28L/28R ≈ 0.165 nm), and
capturing through the adjacent final approach course at low altitude
violates AIM §4-3-3 FIG 4-3-3 note 7. The in-trail floor keeps the follower genuinely behind the traffic (the pilot "should not take
advantage of another aircraft, which is on final approach to land, by cutting in front of, or overtaking that aircraft",
AIM 4-3-4.d; 1.5 > 0). The 1.5 NM is a YAAT convention, not an FAA figure. No radar wake minimum applies, since a pilot
who accepts a FOLLOW takes on separation and wake turbulence avoidance (AIM 7-4-6.a, 7-4-8.b). The 2.5 NM floor behind a
lead with a wake minimum is a judgement call: about the two-minute interval the AIM recommends to pilots landing after a
larger aircraft's low approach, missed approach or touch-and-go ("an interval of at least 2 minutes", AIM 7-4-6.b.8), at
a light single's ~75 kt final groundspeed. (FOLLOW itself is rejected at command time when
the lead is a super — visual separation prohibited, 7110.65 §7-2-1.) `SequenceOntoFinal` builds `PatternEntryPhase →
FinalApproachPhase → LandingPhase` for the lead's runway with the follower's own category and `FollowingCallsign`
preserved, but sets **no** `LandingClearance` — the follower descends on the glideslope behind the lead and holds for a
separate `CLAND`, going around at minimums if never cleared.

The leading `PatternEntryPhase` is load-bearing: `FinalApproachPhase.OnStart` needs `ctx.Runway`, which `PreTick`
only populates from the new `AssignedRunway` on the tick *after* the phase-list swap. Routing through
`PatternEntryPhase` (which tolerates a null runway at start and aligns the follower onto the extended centerline)
defers `FinalApproachPhase` to a valid-runway tick — the same reason the pattern auto-join path begins with a
`PatternEntryPhase`.

**Lead landed — `TrySequenceBehindLandedLead`.** The lead's runway is captured each tick into `_leadLandingRunway` (serialized in `VfrFollowPhaseDto`) while the lead is airborne on final/landing, so a lead that touches down before the follower has rolled onto final still names the runway to sequence onto, instead of the follow ending with the follower levelling off over the field.

The follower joins that final (`SequenceOntoFinal`) only through `TryJoinLeadFinal`'s geometry gates without its in-trail gate, since the lead is down and spacing is moot (`CanSequenceOntoFinal`): on the approach side of the threshold at least `MinFinalJoinDistNm = 0.5` out, cross-track ≤ `MaxFinalJoinCrossTrackNm = 1.0`, intercept ≤ `MaxFinalJoinInterceptDeg = 30°`, and no parallel runway's final crossed (AIM §4-3-3 FIG 4-3-3 note 7).

Joining a final from beyond the threshold is never acceptable: without these gates measured runs reversed over the runway and reached final 0.05 and 0.21 nm out.

When a gate fails the follow ends (the lead is on the ground) and the follower re-enters the pattern for the landed runway (`LifecycleReturn` → `ReturnToPattern`): from past the threshold on the pattern side, an upwind entry into the crosswind and downwind (AIM §4-3-3); from the far side of a parallel, the midfield crossing; never a direct join of the final. An armed pattern runway survives the re-entry.

**On-final spacing S-turn — `FinalApproachPhase.ShouldAutoSTurnForSpacing`.** Once a follower is established on final
behind its traffic, the existing speed loop is the spacing tool inside the FAS gate, but a follower that catches up to
less than the pattern-tight desired while still **outside `STurnSpacingFloorNm = 5.0`** self-initiates a single shallow
`STurnPhase` (`Count = 1`) for spacing, then resumes a fresh `FinalApproachPhase` (the resume is a new instance — its
`OnStart` re-derives geometry; the pilot-decision go-around roll is guarded by `_goAroundRolled` so it doesn't re-fire,
and `SkipInterceptCheck` avoids re-scoring). A `STurnSpacingCooldownSeconds = 45` cooldown (carried onto the resume,
serialized on `FinalApproachPhaseDto`) prevents stacking. Inside 5 nm nothing changes — the aircraft is committed to the
stabilized approach / go-around logic. AIM §4-3-5; 7110.65 §5-7-1.b.4 (no maneuvering-for-spacing inside the FAF).

## Traffic side pass — `TrafficSidePass` + `TrafficSidePassPhase`

A VFR aircraft in free flight keeps named traffic off one wing, then goes back on its way, or holds its heading once it loses sight of the traffic. `TrafficSidePass` (`Phases/TrafficSidePass.cs`) is the pure judge, `TrafficSidePassPhase` flies its answer, `InterruptedCourse` holds what the aircraft goes back to, and `Commands/TrafficSidePassHandler.TryKeepOffWing` accepts or refuses.

The command is `KEEP` (`CommandDispatcher.TryKeepTrafficOffWing`), which checks that the pilot has reported that traffic in sight, and that no cloud or visibility hides it now (`VisualAcquisition.TryMaintainTrafficContact`), before it calls the handler.

Otherwise the instructor reads why ("Traffic not in sight — issue RTIS first" for an unseen or hidden target), and in solo training the pilot answers "negative contact" and stays on course. The manoeuvre is lateral only: altitude, speed and their limits stand.

**Judging the side and the miss.** The judge takes both aircraft to hold their ground track and speed. It tries offsets from the way back in 5° steps up to the category's largest turn, smallest first and, of a pair, the turn away from the traffic first. The side is the one the traffic is on at the closest approach, so crossing behind the traffic is a way to get it there.

The turn is counted in: the aircraft flies on along its present track for half the time the turn to the offset track takes (`FlightPhysics.TurnRateFor`), and both stretches are judged. The first offset with the traffic on the named side at the aim miss wins; with none, the widest miss that is still accepted. A pass that crosses the traffic's track ahead of it is accepted only at the aim.

**Category figures** (`SidePassFigures`). These are operating judgements: no FAA publication gives a figure.

| Category | Aim miss (NM) | Accepted miss (NM) | Largest turn off course |
|---|---|---|---|
| Jet | 1.0 | 0.5 | 45° |
| Turboprop | 0.75 | 0.5 | 45° |
| Piston, helicopter | 0.5 | 0.25 | 60° |

**Judging again.** Every 5 s `TrafficSidePass.Rejudge` keeps the present offset while it reaches the aim, or while it is still accepted and no other reaches the aim, so the aircraft does not hunt. When no offset holds, it flies on as it is.

**When it ends.** `TrafficSidePassPhase.Tick` checks, in this order:

- the traffic has left the world: the aircraft goes back on its way, silently;
- the traffic is airborne and out of sight (`TryMaintainTrafficContact`): the pilot loses sight, below;
- the traffic has landed, or `TrafficSidePass.IsPast` holds: the aircraft goes back and the pilot says "clear of traffic".

A command that ends the pass ends it silently. `IsPast` needs the distance to be growing, and one of two things:

- the traffic is more than 100° off the aircraft's track on the named side (behind the wing), and the way back keeps it there;
- the traffic is more than twice the aim away on either side, the distance grows on the offset track too, and the way back passes it at the accepted miss.

**Losing sight** (`HoldHeadingWithoutSight`). The pilot says "lost sight of the traffic" and holds the heading it is flying (`TrafficSidePassPhase.HeldHeadingDeg`, snapshotted). The route, the assigned heading and every traffic report are dropped.

Headings, directs and routes still queued are dropped with one warning, `queue cleared by lost sight of {callsign} (lost: ...)`, while altitudes and speeds stay (`CommandDispatcher.DropQueuedLateralBlocks`).

**Commands fired from a condition** (`LV 036 FH 270`) end a pass as typed ones do (`CommandDispatcher.FiredMoveEndsAPass`): a heading, direct or route clears the pass, is flown, and drops the lateral commands other transmissions had queued. One that would be refused leaves the pass going (`RefusedEndOfAPass`).

**What it goes back to** (`InterruptedCourse.Resume`), from where the aircraft then is, in this order:

1. the next fix ahead on the route it had;
2. the heading it was told to fly: an assigned one, or with no route the one of the takeoff clearance or the one held since an earlier pass lost its traffic, while it is still flown;
3. its destination, cleared or else filed;
4. the ground track it was on.

A fix counts as passed when it is abeam along its leg or within `FlightPhysics.NavArrivalNm`, and a passed fix stays passed. A skipped fix is recorded as sequenced and its speed reverts apply. An unfinished turn to a heading keeps its direction unless the manoeuvre took the aircraft past the heading. When another instruction replaces the phase, the course is given up and the speeds its crossings replaced come back (`Abandon`).

**Who may be told, and the order of the reasons.** `TryKeepOffWing` accepts an aircraft with no phase under way, in `InitialClimbPhase` with no departure route still to load and past its turn gate (`IsPastTheTurnGate`), or in another pass, which the new one replaces while keeping its `InterruptedCourse`. A refusal changes nothing and answers "Unable, {reason}", the first that applies. The instructor's text names the traffic by callsign; the pilot's spoken one says "the traffic".

1. the aircraft's own: on the ground, IFR, an approach clearance pending ("on an approach"), a lifted boundary hold ("holding outside the airspace");
2. its current phase: on departure, on final, on an approach, going around, air taxiing, following, holding, holding outside the airspace, in a turn, on a military route, else "in the pattern" or "on the ground";
3. the traffic: no such traffic (its own callsign included), on the ground, or a super, behind which visual separation is not authorized (7110.65 §7-2-1);
4. the judge (`SidePassRefusal`): the course as it is passes the traffic clear on the other side; head-on with no room; the side is to be had only by passing close ahead; too close.

An accepted one clears the phase list, carries the pattern altitude floor onto the new one and installs the phase.

## Approach scoring — `ApproachEvaluator` + `ApproachScore`

`ApproachScore` (`src/Yaat.Sim/Phases/ApproachScore.cs`) captures intercept metrics at establishment (angle,
distance, glideslope deviation, speed, forced flag, §5-9-1 legality flags), the glideslope deviation at the final approach fix, the glideslope offset and altitude where the localizer was captured, and the landing timestamp.
`FinalApproachPhase` creates it when the aircraft is **established on the localizer** (cross-track <
`InterceptCrossTrackThresholdNm = 0.1` and heading diff < `InterceptHeadingThresholdDeg = 15°`), preferring the
capture distance/angle that `InterceptCoursePhase` recorded over the stricter establishment values.

**The minimum intercept distance is scored only on a vector.** §5-9-1's minimum binds an aircraft vectored onto the final approach course, so `IsInterceptDistanceLegal` is judged only when the clearance carries `InterceptCaptureDistanceNm`, which only `InterceptCoursePhase.Capture` records (PTAC, the implied PTAC of a CAPP on a heading, JFAC/JLOC with a CAPP in force). A final reached through the published legs, a held clearance flown as the route, or a direct-to has no capture: the establishment distance is recorded on the score and in the report, and is not judged. A CAPP that rebuilds the clearance after a JFAC capture drops that capture with the old clearance. A JFAC/JLOC join captured with no approach clearance in force (`ApproachClearance.InterceptCapturedOnJoin`, which survives a CAPP that upgrades the clearance in place) has no legal limits: `FinalApproachPhase.IsInterceptExempt` exempts it, like a visual, pattern traffic or a final with no clearance, from the distance and the angle verdicts, and `CheckInterceptLegality` does not run for it; a JFAC/JLOC capture made after a CAPP is graded.

**The angle is judged by the capture rule; the score reports the course angle.** `ApproachScore.InterceptAngleDeg` is the heading against the final approach course (`InterceptCaptureAngleDeg`), and the establishment broadcast prints it. `IsInterceptAngleLegal` is graded on `ApproachScore.InterceptJudgedAngleDeg` (the clearance's `InterceptCaptureJudgedAngleDeg`): the smallest of the heading against the course and, on an aligned straight-in, the magnetic heading and the assigned heading against the runway number, so a PTAC the pilot accepts as 30° off the runway number is not graded 32.9° off the course. A clearance with no judged angle falls back to the course angle. When the judged angle is at least 1° below the course angle the broadcast adds it: `Established: angle=37° (30° by the runway number), dist=13.6nm, …`.

**The graded glideslope term is measured at the FAF.** `GlideSlopeDeviationFt` keeps the establishment value (the establishment broadcast prints it); `GlideSlopeDeviationAtFafFt` is sampled by `FinalApproachPhase.SampleGlideslopeAtFaf` on the first tick the established aircraft is inside `FinalApproachFix.IsInsidePublishedFafOnCourse`: within the runway's table FAF distance (the same distance on a visual, and on another procedure to the runway; five miles on a runway with no published FAF) of the landing threshold plus its displacement, measured as the straight line, on the approach side of the threshold and within `AirborneFollowHelper.OnFinalMaxCrossTrackNm` (0.5 NM) of the cleared final approach course rather than the runway centerline. An offset course (KDCA 19's) is so graded where it crosses the table FAF's distance (SUNEY for KDCA 19); the per-procedure FAF is booked as YAAT-3784. An aircraft established inside the FAF is sampled on its establishment tick. Only an established phase samples (its establishment check done, or a resume copy of one), so a score left by an approach broken off outside the FAF is not sampled by a later final that has not established. The latch is the score's own field, so it survives a resume, a phase rebuild and a snapshot. An approach that never reaches the FAF has no sample (null) and no letter grade unless its intercept altitude was breached (below).

**An EF sidestep moves the score to the new runway.** `PatternCommandHandler.ApplySidestep` passes the active score to `FinalApproachPhase.RetargetRunway`, which sets `ApproachScore.RunwayId` to the new runway only when the final had established (its establishment check done, or a resume copy of one), the score is for the runway the phase flew before the sidestep, and no FAF sample has been taken; the FAF is then sampled at the new runway. Otherwise the score is left as it is. `ApproachEvaluator.RecordLanding` finds the stored approach by callsign and establishment time first (`FindSameEstablishment`, an unlanded score), then by callsign and runway, so a restored copy of a retargeted score lands its own approach and not an earlier unlanded one (a go-around) on the new runway, and copies the landing score's runway onto the stored one.

**The intercept's altitude is graded against the glideslope (7110.65 5-9-1: not above the glideslope, not below the minimum glideslope intercept altitude).** `InterceptCoursePhase.RecordInterceptAltitude` runs on every capture and records on the clearance the altitude, its offset from the category's glidepath at the capture distance (`InterceptCaptureGsDeviationFt`, + above) and the chart's minimum glideslope intercept altitude (`InterceptCaptureMinGsInterceptFt`: the second altitude of the first common CIFP leg coded as a glideslope intercept, null with none, read at the capture so a snapshot keeps it).

`FinalApproachPhase.RecordInterceptAltitude` copies the three onto the score (`GlideSlopeDeviationAtInterceptFt`, `InterceptAltitudeFt`, `MinGlideSlopeInterceptAltitudeFt`) only on an approach id starting I or J that is not `IsInterceptExempt`: a visual, pattern traffic and a JFAC/JLOC join with no approach clearance are not graded. A side with no value is not graded.

**§5-9-1 legality** is anchored by `ApproachGateDatabase` (`src/Yaat.Sim/Data/ApproachGateDatabase.cs`), which
**precomputes per-(airport, runway) FAF→threshold distances** from CIFP FAF positions at init and finishes the
gate at read time:

```
approachGate  = max(FAF→threshold + thresholdDisplacement + 1nm, 5nm)
minIntercept  = approachGate + 2nm        (default 7.0nm when no data)
```

The displacement term is a read-time argument because the table is built at startup, before any airport map
exists — its stored FAF distance therefore runs to the **pavement** end. The P/CG defines the gate against the
**landing** threshold ("no closer than 5 miles from the landing threshold"), and both callers measure the
aircraft's distance to the landing threshold too, so they pass
`LandingThreshold.DisplacementFt(runway, ctx.GroundLayout) / GeoMath.FeetPerNm`. Pass 0 and the runway reads
as undisplaced, which is the no-layout fallback.

The **max intercept angle** is *not* precomputed here — `FinalApproachPhase.JudgeIntercept` derives it at establishment from the
capture distance, reconstructing the gate as `minIntercept − 2nm` (`FinalApproachPhase.JudgeIntercept`):

```
distToGate = captureDistNm − approachGate
farGate    = (category == Helicopter) ? 45° : 30°   // TBL 5-9-1 "2 miles or more" row
maxAngle   = (distToGate < 2nm) ? 20° : farGate     // the 20° row applies to every category
```

`ApproachEvaluator` (`src/Yaat.Sim/Phases/ApproachEvaluator.cs`) is the per-room tracker. `RecordEstablishment` gives each arrival its in-trail separation: the straight-line distance, at its establishment tick, to the closest earlier-established same-runway aircraft still airborne on final (in a final approach or landing phase); a leader that has landed, gone around or left the world gives none, and with no such leader the separation is null. `RecordLanding` stamps the landing time and grades.

The **demerit rubric** (`ComputeGrade`,
`ApproachEvaluator.ComputeGrade`): forced +3, illegal angle +2, illegal distance +2, GS at the FAF > 500 ft +2 / > 300 ft +1; then
`ApproachEvaluator.InterceptAltitudeDemerits` adds +2 when the intercept offset is more than one dot above the glideslope (0.35° at the capture distance, never less than 100 ft) and +2 when the intercept altitude is more than 100 ft under the chart's minimum glideslope intercept altitude; these stack with the FAF term. Then `0 demerits & |GS| ≤ 100 ⇒ A`, `0 ⇒ B`, `1 ⇒ C`, `2 ⇒ D`, else `F`. An approach with no FAF sample is graded on the intercept terms alone when `InterceptAltitudeDemerits` is positive (one breach is a D); with no breach it gets no letter grade: `ComputeGrade` returns `ApproachEvaluator.NoGrade` ("n/a"), the report's Grade column shows it with the approach's other columns, and the overall grade averages only the graded approaches ("N/A" when none is). The landing broadcast reads "Landed Rwy 29R — Grade: A (GS -20ft below at the FAF)", or "Grade: n/a (GS n/a)" without a sample; whenever the intercept was graded it adds ", GS +500ft above at the intercept" (or "below"); `RecordLanding` copies the landing score's FAF sample and intercept fields onto the stored score, since after a snapshot restore the landing score is a fresh instance, so the report grades what the landing line printed. `BuildReport` aggregates per-runway stats
(arrival rate, avg time between landings, min separation) and an overall grade.

## Construction call-sites

Which command handler builds which phase (parsing/dispatch live in
[command-pipeline.md](command-pipeline.md) / [command-handlers.md](command-handlers.md)):

| Command | Handler | Phases built |
|---|---|---|
| **JFAC** / **JLOC** (join localizer / final approach course — **lateral only**) | `NavigationCommandHandler.DispatchJfac` (`:906`) | `InterceptCoursePhase` (no `ForcedIntercept`) → `FinalApproachPhase` → landing, with `ApproachClearance.LateralInterceptOnly = true` |
| **CAPP** (cleared approach) — implied PTAC (on vectors, no nav route) | `ApproachCommandHandler.TryClearedApproach` (`:143`) | `InterceptCoursePhase` (`ForcedIntercept = cmd.Force`) → `FinalApproachPhase` → landing |
| **CAPP** — published procedure | `ApproachCommandHandler.TryClearedApproach` (`:189`+) | optional `ProcedureTurnPhase` / hold-in-lieu `HoldingPatternPhase` → `ApproachNavigationPhase` → `FinalApproachPhase` → landing |
| **JAPP** (join approach) | `ApproachCommandHandler.TryJoinApproach` (`:330`) | `ApproachNavigationPhase` (+ HILPT hold) → `FinalApproachPhase` → landing |
| **PTAC** (present-heading intercept) | `ApproachCommandHandler.TryPtac` (an optional `L`/`R` on the heading sets `PreferredTurnDirection`) | `InterceptCoursePhase` (`ForcedIntercept = cmd.Forced`) → `FinalApproachPhase` → landing |
| Missed-approach hold | `ApproachCommandHandler` (`:1053`) | `ApproachNavigationPhase` → `HoldingPatternPhase` |
| **Pattern** (TPAT / pattern legs, SA/MNA/TB/EXT/OFL/OFR) | `PatternCommandHandler` (`TryEnterPattern`) | `PatternEntryPhase` / `MidfieldCrossingPhase` / `TeardropReentryPhase` + circuit legs |
| **EF** (enter final) — parallel sidestep | `PatternCommandHandler.TryEnterPattern` → `ApplySidestep` | none — retargets the **active** `FinalApproachPhase` in place (`RetargetRunway`); only when the target is a parallel of the runway the aircraft is on final for, ≥ `MinSidestepAglFt` |
| **EF** — same-runway short-final continue | `PatternCommandHandler.TryEnterPattern` | none — redundant re-clearance while established on final inside the entry point returns "continuing final" and leaves the live phases untouched (#228) |
| **CVA** / **CVAF** (cleared visual approach; IFR-only; `Force` bypasses the RFIS field-in-sight gate) | `ApproachCommandHandler.TryClearedVisualApproach` | past the join (`ResolveVisualJoin`), where the final lies behind the aircraft, a pattern entry whatever its heading, straight-in band included (the ceiling margin refuses it the same way): beyond the landing threshold along the runway heading (`LandingThreshold.Resolve`), or, with no usable assigned heading, an angled join (more than 30° off) inside its intercept point (`AngledJoinInterceptDistNm`: 5 NM jet, 3 NM other) with that point behind the aircraft and no own-heading intercept (below). An aircraft established over the runway (between the threshold and the departure end, within `EstablishedCrossTrackNm` and `EstablishedHeadingDeg`, at most `EstablishedOverRunwayMaxAglFt` 100 ft above the threshold) is never past the join and keeps the straight-in. Otherwise, by angle off final, judged from the assigned heading when the aircraft holding it meets the extended centerline (30 nm) ahead before the threshold, else from the current heading (the ceiling margin judges the same angle): within 120° (`MaxVisualJoinAngleDeg`) on a usable assigned heading, 90° (`MaxOwnHeadingVisualJoinAngleDeg`) from the current heading, `InterceptCoursePhase` (`RelaxedJoin`, `VisualJoin`) → `FinalApproachPhase`, holding the vector until it intercepts the final at any cut (AIM 5-4-6.h.2; the 30° intercept limit binds the controller, not the pilot), unless already established (cross-track within `EstablishedCrossTrackNm` 0.1 nm and the heading within `EstablishedHeadingDeg` 5° of the course, judgement values), which flies the straight-in; without one, straight-in `FinalApproachPhase` (≤30°, the threshold cut, whatever its place short of the threshold) or angled-join `ApproachNavigationPhase` (one `INTCP` fix) → `FinalApproachPhase` (30–90°); an angled join inside its intercept point with the point behind (`ResolveAngledVisualJoin`) holds its own heading, as a vectored join does and outside the ceiling gate, when that heading meets the extended centerline at least `MinOwnHeadingJoinDistJetNm` 1.5 NM (jet) / `MinOwnHeadingJoinDistOtherNm` 1.0 NM (other) from the threshold, else it is a pattern entry (YAAT judgement values, not FAA figures); the intercept's `TimeoutSeconds` the predicted turn plus leg plus 60 s (never under 180 s; timeout → "unable to join the final for runway {rwy}, request vectors" and the approach cancels); a join held on a usable assigned heading that `VisualJoinDescent` (`PatternCommandHandler.EvaluateBaseDescent`, the check behind ERB's "too high for base") rates Marginal or worse is refused at issue by `RefuseVisualJoinTooHigh` ("Unable, too high for runway 29L, request vectors", `PilotResponder.BuildUnable`), the aircraft keeping its heading and altitude, never for CVAF, `FOLLOW`, a join from the current heading or one already established (AIM 5-4-23; YAAT judgement); a pattern entry (past the join, or beyond the join limit above) is built by `CvaPatternEntry` (YAAT judgement throughout: AIM 5-5-11.a.3 gives no join geometry), never aimed behind the aircraft: **A** continues the downwind at the aircraft's own offset (no closer than 2R + 0.25 NM), **B** turns base now, **C** joins the downwind ahead with no lead-in and holds present altitude until abeam (`DownwindPhase.HoldAltitudeUntilAbeamFt`), **D** keeps the lead-in only when its points are ahead; base at `max(3° path budget, 300 ft / 318 ft/NM + R + 0.25 NM, the circuit's base distance)` from the threshold; an aircraft on the wrong side (between parallels, or against a typed direction) rejoins the standard downwind with base no closer than its distance out plus the lateral gap plus R; a centerline past the departure end keeps the lead-in on the runway's standard side (`InferDefaultPatternDirection`, else left), a center runway its own side → `DownwindPhase` → `BasePhase` → `FinalApproachPhase` → landing. `ApproachId = "VIS<rwy>"` (`ApproachIds.Visual`), which the clearance also writes to `Approach.Expected`. With no runway (`CVA <airport>`) a towered field clears the visual to the runway the controller named (expected visual, else the assigned arrival runway) or the expected instrument approach's runway (`ExpectedApproachRunway`, no landability check) and is refused when there is none, and at an untowered one the pilot picks the runway (the controller-named one, else among the active arrival ends, else among every end of the airport: ends past the tailwind limit, 10 kt dry / 5 kt wet, dropped, then most headwind, track breaking ties; in calm, variable or no wind the end aligned with the track; landability judged per end, `RankLandingEnds`). Acquisition gate (§7-4-3.a): following → requires `HasReportedTrafficInSight` (and lead not a super); otherwise → requires `HasReportedFieldInSight`. `Force` (CVAF) sets the required flag |
| **FOLLOW** / **FOLLOWF** (VFR-only; `Force` bypasses the RTIS traffic-in-sight gate) | `CommandDispatcher.TryAirborneFollow` | `VfrFollowPhase` |
| Holding (HOLDP, or HOLD with arguments; at a fix or a full fix-radial-distance, `HoldPoint.Resolve`) | `NavigationCommandHandler.DispatchHoldingPattern` | `HoldingPatternPhase` |

**An approach clearance cancels the assigned speed and restates a standing in-trail reduction.** `TryClearedApproachCore`
(`CAPP`), `TryPtac` (`PTAC`), `TryJoinApproachCore` (`JAPP`) and `TryClearedVisualApproach` (`CVA`) all null `Targets.TargetSpeed` (7110.65 §5-7-1.d) and then call `RestateStandingInTrailReduction`. When the
same-runway protection pass is holding the arrival to a reduction (`Approach.SameRunwayProtectionCeilingKts` set), the
reduction outlives the clearance — the pass re-stamps its `SpeedCeiling` every tick — so the controller says it:
`NCT → UAL123: maintain 180 knots (in-trail spacing, restated with the approach clearance)`
(`SameRunwayArrivalProtection.RestatementLine`; the speaker is the track owner, else the simulated approach controller).
§5-7-1.c requires a previously assigned speed to be restated with the approach clearance if it is to stay in force, and
AIM 4-4-12.g otherwise has the pilot making their own speed adjustments. The line is plain, with no "until (fix)", and it
writes nothing to the aircraft. It is silent when nothing stands, and when the latched instruction is the simulated tower's
"reduce to final approach speed" (`SameRunwayProtectionFasInstructed`) — that instruction carries no figure to restate.

## Footguns & pitfalls

- **Low approach → land a diverging runway (`CLAND <B>` during `LA`, #292) does NOT reuse `TryEnterPattern`.**
  `TryEnterPattern` rebuilds the whole `PhaseList`, which would wipe the in-progress low pass. Instead
  `PatternCommandHandler.TryRetargetLowApproachToRunway` keeps the running `LowApproachPhase` (put into
  *retarget mode* via `EnableRetargetToDifferentRunway`), reassigns `AssignedRunway` to B only after the low
  approach has cached A's threshold/heading (so the low pass still flies runway A), and *appends*
  `PatternEntryPhase(B) → FinalApproachPhase(B) → LandingPhase(B)`. In retarget mode the `LowApproachPhase`
  completes at the last feasible turn point — a **gate** a short distance (`RetargetFinalGateNm`) out on B's
  final — or 10 s (`LowApproachPhase.LevelHoldSeconds`) into the low approach, whichever comes first. The gate is deliberately *short* (0.5 nm): for a
  diverging pair that shares a corner (KOAK 28R/33) the aircraft on A's final is always well left of B's final
  (cross-track ≥ 0.5 nm even at A's threshold), so B is only ever reachable as a tight, curved, short-final
  intercept — never a 1 nm straight-in. A short gate lets the aircraft fly the low approach down A and turn late
  and low. `EvaluateLowApproachRetargetFeasibility` gates it (piston/helicopter only, divergence 15–90°, no
  intersection, not past B's final, turn completable at the 3°/s execution rate) and runs **before any state
  mutation** so a reject leaves the low approach intact.
- **A low approach levels off; it does not descend like a landing (AIM 4-3-12.a).** While a `LowApproachPhase` is next, `FinalApproachPhase` clamps its lookahead glidepath target (see *Glideslope geometry*) at `LowApproachPhase.FloorMslFt` (runway elevation + `CategoryPerformance.LowApproachLevelOffAgl`; an aircraft already below the floor holds its altitude), and the final-course alignment ramp reads the glidepath height (`rampAgl`) so it still completes by the threshold. `LowApproachPhase` crosses the threshold level, holds `LevelHoldSeconds` (10 s), then climbs straight ahead on runway heading to 1500 ft AGL. The clamp is re-read every tick, so a mid-final `CLAND` lifts it.
- **A restricted low approach (`LA {alt}`, 7110.65 3-10-10) never goes below its altitude.** `LowApproachPhase.AtOrAboveFt` raises the floor (`FloorMsl`), and `HoldAltitudeMsl` is the one rule `FinalApproachPhase`'s glidepath clamp and the level hold share: an aircraft above the floor descends the glidepath to it, and one below a restriction climbs to it at the normal rate (unlike the category floor, which an aircraft already below never climbs to). `FinalApproachPhase` skips the too-high-at-MAP go-around for it. The altitude is refused under airport elevation + 500 ft in `TrySetupOptionClearance`, and rides `ArmedClearance` → `PendingLandingClearance` (queued entry) and `VfrFollowPhase.LowApproachAtOrAboveFt` (FOLLOW join) onto the phase it builds; the trailing `MLT`/`MRT` tail keeps its own pattern altitude.
- **Landing from a low approach is refused when too high.** `PatternCommandHandler.IsTooHighToLandFromLowApproach` backs a same-runway `CLAND`, `TG`, `SG`, `COPT` and `LAHSO`: while the floor holds the aircraft (low approach current, or on final at or below the floor) it is refused ("Unable, too high to land, continuing low approach, Runway 28R") when the aircraft is at or past the aim point 1000 ft down the runway or above `MaxLandingFromLowApproachPathDeg` (4°, a judgement call) to it. Pattern legs and heights above the floor are unaffected; `CLANDF` is not checked.
- **`JFAC`/`JLOC` is lateral-only — `FinalApproachPhase` must not descend until `CAPP`.** `DispatchJfac` sets
  `ApproachClearance.LateralInterceptOnly = true` and keeps the assigned altitude/speed. `FinalApproachPhase` checks
  that flag (`OnStart` skips the approach decel; `OnTick` holds the assigned altitude and skips the glideslope /
  go-around / landing logic) so the aircraft tracks the localizer level until `CAPP` clears the flag (a fresh
  clearance from `BuildClearance` defaults it false → descent authorized). The whole `InterceptCourse → FinalApproach`
  chain is identical to `CAPP`'s; only the flag distinguishes "joined the localizer" from "cleared for the approach."
- **Pattern legs do NOT complete on waypoint arrival.** `DownwindPhase` completes on along-track past the base-turn
  point; `BasePhase` completes when cross-track from the extended centerline ≤ turn radius. Editing the waypoints
  without understanding the along-track / cross-track trigger model produces aircraft that overshoot or turn early.
- **`SignedCrossTrackDistanceNm` is positive = RIGHT of the reference heading.** Pattern-side, deconfliction,
  lateral-offset, and intercept all depend on the sign per `Left`/`Right` pattern. A flipped sign silently sends
  the aircraft to the wrong side.
- **Crosswind turn offset is inverted from the pattern name.** A *left* pattern uses turnOffset **−90°**, a *right*
  pattern uses **+90°** (`PatternGeometry.cs:180`). Don't "fix" the sign to match the name.
- **`AirborneFollowHelper.GetAdjustedSpeed` MUST be fed the phase's fixed baseline speed** (`DownwindSpeed` /
  `BaseSpeed`), never the previous tick's `TargetSpeed`. Feeding the output back compounds the ±`MaxSpeedAdjustKts`
  clamp every tick and lets IAS escape the stabilized-approach gate. Every pattern `OnTick` re-derives the baseline
  for this reason. Pre-final spacing uses the lead's clamped IAS as its baseline for the same reason, and its ceilings are latched once, never re-derived from the previous tick (the final's entry latch can take the intercept's last spaced speed: a one-time, conservative step down).
- **`InterceptCoursePhase` computes the heading diff three ways and takes the min** (current-vs-FAC,
  current-vs-runway-number-heading-from-regex, assigned-magnetic-vs-runway-number), specifically to tolerate
  magnetic variation. A two-way comparison reintroduces the false bust-through bug.
- **`ForcedIntercept` (PTACF / implied-PTAC in CAPPF) silently raises the capture gate from 30° to 180°**, making
  the bust-through branch unreachable — the aircraft captures at any angle and S-turns back under
  `FinalApproachPhase`. Don't assume the 30° gate is always active.
- **Parallel-offset approaches don't terminate at the threshold.** `InterceptCoursePhase` and `FinalApproachPhase`
  measure cross-track against `ApproachClearance.FinalApproachAnchorLat/Lon` when set, falling back to the threshold
  otherwise. Code that hard-codes the threshold breaks offset approaches (KDCA LDA-X 19, KCCR X19R).
- **Holding entry sectors are 110°/250°, not 70°.** The `HoldingEntryCalculator` comment says "70-degree sector
  rule," but the code branches on `< 110` and `< 250`. Trust the code.
- **Holding outbound carries a TRIPLE-drift wind correction** (AIM 5-3-8(j)(8)(c)) and the outbound timer is
  predictive (sized so the inbound ground distance matches the target at inbound groundspeed). Naive "fly the
  reciprocal for one minute" is wrong; the tests catch it.
- **`ProcedureTurnPhase` turns back early by `TurnRadiusReserveNm` (2 nm)** before `MaxOutboundDistanceNm` so the
  turn radius itself stays inside protected airspace (AIM 5-4-9.c), clamps IAS to 200 KIAS via
  `SpeedCeiling`, and gates hand-off on a 1 nm lateral-intercept tolerance (not heading alone).
- **A growing gap never cancels a follow.** The only self-generated cancels are loss of visual contact (a cloud deck
  between the pair) and, for a downwind follower held behind a lead on base, final or landing (or holding its own downwind
  without an `EXT`), the 2 nm give-up past its base point (see *At-min-speed*); the lead landing or despawning also ends
  it. The bound on a slow ahead-lead on an `EXT` or runwayless leg is the spatial `MaxFollowExtensionNm = 4.0` advisory
  cap — past it the pilot advises once and keeps flying the leg.
- **`PatternWaypoints.FromSnapshot` infers `Direction` from the downwind-abeam cross-track sign** for snapshots
  predating the explicit `Direction` field (`PatternGeometry.cs:97`). Don't "simplify" it away or old recordings
  replay with the wrong pattern hand.
- **Short approach sets `_pastAbeam = true` in `DownwindPhase.OnStart`** to suppress the normal abeam descent
  trigger, and clamps the new base-turn to `max(compressed, currentAlongTrack)` so the aircraft never reverses to
  an already-passed turn point. MNA restoring the original base-turn can leave it behind the aircraft — completing
  next tick is correct.
- **TeardropReentry's per-waypoint altitudes are TPA+250 / TPA+50 / TPA, each capped at the crossing altitude**, and the teardrop exists only when the crossing is above TPA. A fixed TPA+250 at a field whose crossing is at TPA commands a climb above the circuit.
- **Pattern phases — and `FinalApproachPhase` — set `ManagesSpeed = true`; the other approach phases do NOT.** `DownwindPhase`, `BasePhase`,
  `PatternEntryPhase`, `TeardropReentryPhase`, `VfrFollowPhase` and `FinalApproachPhase` (`Phases/Tower/`) all override `ManagesSpeed` to `true`, so
  `FlightPhysics`' auto speed schedule is suppressed and the phase owns `TargetSpeed`. The **approach** phases
  (`InterceptCoursePhase`, `ApproachNavigationPhase`, `HoldingPatternPhase`, `ProcedureTurnPhase`) leave
  `ManagesSpeed` at its default `false` — auto speed is instead suppressed because `ActiveApproach` is set (see
  [tick-loop.md](tick-loop.md) step 7). A pattern phase that forgets to set `TargetSpeed` leaves the aircraft at
  whatever speed it had (see phases.md "ManagesSpeed is contagious").
- **A speed command inside the §5-7-1.b.4 window is *Rejected*, never `ClearsPhase`.** The window is `FinalApproachFix.SpeedAdjustLimitNm`: the runway's published FAF distance or 5 nm from the landing threshold, whichever is closer (5 nm with no published FAF). `FinalApproachPhase.CanAcceptCommand` returns `Rejected("unable, inside 5nm final [7110.65 §5-7-1.b.4]")` ("unable, inside the final approach fix ..." when the FAF is the closer limit) for the whole speed family (`SPD`/`RFAS`/`RNS`/`DSR`/Mach) within `SpeedGateNm`, cached each tick beside `DistanceToThresholdNm` and snapshotted only when it differs from 5 nm.

  The pilot says "unable" and the established ILS final stays intact. Clearing the phase tore down an established `FinalApproach → Landing` chain (SWA4587 leveled off on OAK ILS 30 and couldn't re-land).

  Footgun: there are **two independent gates** on the same window. The handler-level one in `FlightCommandHandler` (`FinalGateRunway`, which also drives the physics auto-cancel, the speed-revert ban and the crossing-speed cancel) rejects `SpeedCommand` *only* (it reads `cmd.Force`), so `RFAS`/`RNS`/`DSR`/Mach rely entirely on the phase-level gate; the phase-level branch must reject the whole family, not just `SPD`. `SPEEDF` stays always-Allowed; outside the window the family is additive. Tests: `Swa4587RfasRejectsInsideGateTests`, `PhaseAcceptanceAuditTests.FinalApproachPhase_SpeedFamily_RejectedInsideFiveNm`, `SpeedAdjustWindowTests`.
- **The no-landing-clearance warning has two *separate* latches — don't collapse them.** `_noClearanceFlashIssued`
  drives the red `NoLndgClnc` datablock flash (`AircraftState.NoLandingClearanceWarningActive`) and arms **earlier** for
  controller reaction time: 2 nm on a visual (`NoClearanceFlashDistNm`) or `minimums + 1000 ft` on an instrument approach (`FinalApproachPhase.MinimumsAltitudeFt`: the clearance's `MapAltitudeFt`, else threshold elevation + 200 ft, the Cat I DH, AIM 1-1-9.i.1; CIFP carries no DA/MDA, and `ApproachCommandHandler.ExtractMapAltitude` keeps only a named-fix MAP's altitude, never a runway-fix MAP's threshold crossing height; a visual has none). Tests: `ApproachMapAltitudeTests`, `TowerPhaseTests`.
  `_noClearanceWarningIssued` drives the AI pilot's verbal "short final" callout at realistic timing: 1 nm visual
  (`NoClearanceWarningDistNm`) or `minimums + 1000 ft`. `FinalApproachPhase` is the **only** writer of the flash flag
  (re-asserts it every tick), so it is cleared in the single phase-exit hook `FinalApproachPhase.OnEnd` — never in the
  individual go-around paths (a manual `GA` rebuild once left the flash stuck on forever). Both latches are
  snapshot-serialized. Test: `GoAroundClearsNoLandingClearanceFlashTests`.
- **Pattern re-entry picks its terminal phase from `LandingClearance` first, then from two `TrafficDirection` fields.** `AircraftPattern.TrafficDirection` is the persistent closed-traffic side the controller assigned (MRT/MLT, CTO MLT/MRT; it survives an FH vector). `PhaseList.TrafficDirection` is the circuit's own turn side, and `PatternCommandHandler.TryEnterPattern` stamps it on every EF/ERB/ELB/… rebuild, so it alone says nothing about intent — reading it alone once turned a landing into a touch-and-go on the *second* entry (YAAT-3109). `PatternCommandHandler.PatternTerminalIsTouchAndGo` (shared by the entry rebuild and `RebuildPatternFromLeg`, so an EXT/extend-pattern rollback agrees) branches on the standing `LandingClearance`: `ClearedToLand` → full-stop `LandingPhase`; `ClearedForOption`/`TouchAndGo`/`StopAndGo`/`LowApproach` → touch-and-go family; no clearance → touch-and-go only when **both** fields are set (closed traffic re-entering). An arrival given EF again on final keeps its landing; closed traffic vectored off (FH) keeps only the persistent field, so a following EF full-stops. A touch-and-go is authorized only by `TG`/`COPT`/`SG`/`LA` or closed-traffic work, never as a side effect of re-entering the pattern. Tests: `PatternEntryPreservesLandingClearanceTests`, `N713UpErbLandingClearanceTests`.
- **Re-inserting a phase re-runs its `OnStart`.** `PhaseList.AdvanceToNext`/`Start`/`SkipTo` always call `OnStart` when a
  phase becomes current (only snapshot restore sets `CurrentIndex` without it), so an in-final maneuver that does
  `InsertAfterCurrent([maneuver, resumeFinal])` re-fires the resume phase's `OnStart` side effects. All three in-final
  maneuver paths (`ClonePatternPhase` for `L360`/`R360`, `TryMakeSTurns` for `MLS`/`MRS`, and the automatic spacing
  S-turn) resume via `FinalApproachPhase.CloneForResume()` = `new() { SkipInterceptCheck = true, _goAroundRolled = true }` —
  it realigns geometry from `ctx.Runway`/`ActiveApproach` and consumes the one-shot solo go-around RNG roll so a maneuver
  can't add a second roll. Without it a 360/S-turn on final advanced straight into `LandingPhase` far out, which descends
  at the category rate with no glideslope tracking → touchdown ~2,600 ft short. Defense-in-depth:
  `LandingPhase.ApplyGlidepathFloor` clamps the pre-flare descent target to the per-category glidepath altitude at the
  current distance (keep the `AltitudeAtDistance(dist, elev, category)` overload — don't hardcode 3° or a zero crossing
  height; the 6° helicopter path must survive and the floor has to be the same path FinalApproachPhase flew),
  releasing at `FlareEntryAgl`. Tests: `OakLandingShortAfter360Tests`, `MlsOnFinalResumesApproachTests`,
  `LandingPhaseGlidepathFloorTests`.
- **`JFAC`/`JLOC` is a *relaxed armed join*, distinct from `ForcedIntercept`.** `JFAC`/`JLOC` is usually appended to a
  vector (`FH 220, JLOC`) and must not deviate from it — the aircraft flies the assigned heading and joins the localizer
  at *any* cut when it intercepts, never busting through. `DispatchJfac` sets `InterceptCoursePhase.RelaxedJoin`, which
  bypasses the 30° `BustThroughAlignmentDeg` gate like `ForcedIntercept` but stays **passive** (no pre-LOC steering; turns
  only at capture) — keep the two flags distinct. Only `PTAC` expects a controller-limited intercept. **A bare same-approach
  `CAPP` on an established JFAC/JLOC join upgrades in place** via `CommandDispatcher.TryClearApproachInPlace` (early
  short-circuit before phase-clearing): it flips `LateralInterceptOnly` false with no teardown/rebuild, so there is no spurious "…cancelled by CAPP" warning,
  and it applies the same speed cancellation as a full `CAPP` (7110.65 §5-7-1.d): the assigned speed and its flags go, the STAR ends with its last-crossed published speed, and route fixes drop their speed reverts and take their published speeds back.
  A same-runway in-trail ceiling in force is kept and restated in the terminal log (§5-7-1.c; the §5-7-1.e NOTE), via the `ApproachCommandHandler` helpers the upgrade shares with the full path. `JFAC` itself keeps the assigned speed. `CAPPF`/`AT`/`DCT`/altitude/different-approach
  still rebuild. The glideslope-established bypass is scoped to `PTACF` via `ApproachClearance.ForcedInterceptCapture` (not
  the old steep-capture-angle proxy); `InterceptCaptureAngleDeg` now only feeds approach scoring.
- **A plain `CAPP` for the approach the aircraft is already cleared for continues in place; it never rebuilds the chain.**
  `CommandDispatcher.TryClearApproachInPlace` (AIM 5-4-3.b.1(d), 5-4-6.f, 5-4-9) takes a one-block, unconditional,
  non-forced `CAPP` with no AT/DCT/altitude form that names the active approach (a bare one resolves to it unless
  `Approach.Expected` names a different approach or a visual) while the active phase is still flying it: final,
  intercept, the approach's fixes, a non-missed hold-in-lieu or procedure turn. Rebuilding through the filed transition would
  restart the procedure and add a circuit. The phases stay; the pilot reads back "Cleared {id} approach, runway {rwy}",
  the §5-7-1.d speed cancellation applies again, and `SupersedeForTransmission` drops pending WAITs and conflicting queued
  blocks as any new transmission does. `JFAC, CAPP` for the same approach is that `CAPP` alone on final or intercepting;
  while flying the approach's fixes it joins the final course, then upgrades in place (`TryJoinThenClearInPlace`), keeping the
  full clearance's missed approach and releasing the dropped chain's turn-rate, turn-direction and follow overrides; a bare `JFAC`
  respects a newer expected approach, and is refused with a visual expected, as `JFAC` alone is. `CAPPF`, AT/DCT/altitude forms,
  a different approach, an ATC or clearance-limit hold, a missed approach, a pattern circuit's final and an active or expected
  visual are not in-place cases and take the ordinary rebuild.

## File map

One entry per file; paths are relative to `src/Yaat.Sim/`.

```
# Phases/
TrafficSidePass.cs             # Pure judge of which offset off course keeps named traffic on one wing (Judge, Rejudge, IsPast), with WingSide, SidePassFigures and SidePassRefusal
TrafficSidePassPhase.cs        # Flies that offset in free flight, judging again every 5 s, then resumes the interrupted course; snapshotted with it
InterruptedCourse.cs           # What a manoeuvre off the route goes back to: next fix ahead, else the given heading, else destination, else the track

# Phases/Approach/
ApproachNavigationPhase.cs     # Navigate through CIFP fix sequence (IAF→IF→FAF) with alt/speed restrictions + next-fix speed look-ahead
InterceptCoursePhase.cs        # Fly current heading until intercepting final approach course; detects bust-through (sign flip → "unable, passing through the localizer"; 180s timeout, `TimeoutSeconds` for a `VisualJoin` → "unable to intercept the localizer, request vectors", or "unable to join the final for runway {rwy}, request vectors" for a visual join) and routes the pilot transmission (solo TTS or RPO amber line) via PilotResponder. ForcedIntercept (PTACF, CAPPF implied-PTAC) bypasses the 30° capture gate — forces capture on steep cuts, overshoots expected. ReportsOvershoot (a vectored CAPP's join) turns at the capped lead for a cut over 30° and arms FinalApproachPhase's one-shot overshoot report
                               # AssignedInterceptHeading: the controller's vector captured by the installer (ApproachCommandHandler/NavigationCommandHandler) before the clearance/join nulls ctx.Targets.AssignedMagneticHeading — legality is judged against this, not the live (already-cleared) target
HoldingPatternPhase.cs         # AIM 5-3-8 holding with entry determination; MaxCircuits and HoldAltitudeFt for hold-in-lieu; ClimbToAltitudeFt makes it an obstacle departure's climb in the hold (ends on a fix crossing at or above that altitude, no holding-speed reduction, 310 KIAS ceiling)
ProcedureTurnPhase.cs          # AIM 5-4-9 procedure turn (PI leg): outbound on FAC reciprocal → 45° offset → 180° turn back (~225° toward the barb side from the outbound radial's distance cap) → intercept inbound. Engaged by CAPP when DCT matches PT anchor or intercept angle > 90°; altitude: entry altitude after a published lead leg, else a held altitude to the fix, then the minimum
ApproachClearance.cs           # Record on PhaseList storing active approach state + pre-built MAP fixes; AltitudeHeldUntilEstablished flags a controller's altitude held outside the FAF
ApproachAltitudeHold.cs        # A controller's CM/DM/forced altitude on an approach leg outside the published FAF: keeps the approach, held until established (glideslope capture or next fix); IsApproachPhase, IsOutsideFaf, HoldIfOutsideFaf, HoldAssignedOrPresentAltitude, HoldPresentAltitude, Release
FinalApproachFix.cs            # Inside-the-FAF tests: IsInside (FAF capped at 5 nm; speed gate, FOLLOW refusal) and IsInsidePublishedFaf (uncapped; altitude hold) and IsWithinFafDistanceOnCourse (distance along the cleared course; go-around rule)

# Phases/Pattern/
UpwindPhase / CrosswindPhase / DownwindPhase / BasePhase / PatternEntryPhase
BaseFollowSpacing.cs           # Static: a base follower's spacing behind a lead on final (by phase or geometry) or on base ahead, each BasePhase tick after the structural go-around — projects the rollout against the lead (runway occupancy included) and returns Keep / Widen (30° away from the field to 1.5 turn radii, altitude held, glidepath re-planned after) / BreakOff (VfrFollowPhase turn-out) / GoAround (under 0.4 nm left before the final turn, lead not abeam); never breaks off a structural overtake. ProjectedBaseGapNm judges the turn-out's exit to base
PatternAltitudeFloor.cs        # The `A025` altitude floor of a circuit or CVA: Clamp, Carry/CarryOnto, CancelForLandingClearance, CheckRequestLower (the one "request lower" ask), DecideAtMap (drop or go around at the MAP check), FoldIntoGoal
DownwindPhase.cs               # Pattern downwind leg; ExitAtMidfield / MidfieldLeadNm for midfield crossing decisions; MidfieldReportIssued latches the armed REPORT MIDFIELD call once per lap
MidfieldCrossingPhase.cs       # Cross the field to the correct pattern side (wrong-side entry, crossing-runway departure join, in-pattern crossover); InitialTurn biases the first turn, CrossAtPatternAltitude keeps an in-pattern crossover at TPA (entry crossings put turbines at max(TPA, field + 1,500 ft))
PatternReportHelper.cs         # Voices a controller-armed "turning {leg}" pilot report (REPORT command, #211) from each pattern phase's OnStart, and the mid-leg "midfield downwind" report (REPORT MIDFIELD, EmitMidfieldDownwind) from DownwindPhase; reads the ReportArmed* flags on AircraftApproachState so reports re-arm every circuit
PatternExitPhase.cs            # Terminal leg of a CTO MRC/MRD/MLC/MLD pattern-exit departure: rolls out on the exit-leg heading (crosswind or downwind) and departs the area, climbing continuously toward the assigned/cruise altitude (no level-off at TPA), then completes to free flight. UpwindPhase/CrosswindPhase carry an optional DepartureClimbTargetFt so the legs climb out continuously rather than capping at pattern altitude. A later CM/DM amends only these climb targets (`FlightCommandHandler.ApplyDepartureClimbTarget`), not the pattern altitude or the turn.
PatternLateralOffset.cs        # OFL / OFR (OFFSETL / OFFSETR) state holder. One-shot lateral dogleg + parallel hold on the current pattern leg (upwind/crosswind/downwind/base). Default 0.5 NM, range 0.1–1.5 NM. State lives on the active phase only; discards on the next leg transition.
VfrFollowPhase.Excursion.cs    # VfrFollowPhase partial: the free-pursuit tick (TickFreePursuit), the parallel-hold stall window, the excursion limits and the lead-base / base-extension family (RememberLeadBase, TryBreakOffBaseExtension, EndFollowExtendingDownwind, InstallExtendedDownwind)
VfrFollowPhase.Joins.cs        # VfrFollowPhase partial: TryJoinLeadPattern / TryJoinLeadBase / TryJoinLeadFinal, SequenceOntoFinal, CanSequenceOntoFinal, TrySequenceBehindLandedLead, InstallJoinedCircuit, the join-arming helpers (ClaimSatisfiedDeferral, CarryArmedPatternRunway, ApplyArmedLandingClearance) and the parallel-final geometry helpers (CapturePathCrossesParallelFinal, ExcursionMeetsParallelFinal)
VfrFollowPhase.TurnOut.cs      # VfrFollowPhase partial: TryStartTurnOut / StartTurnOut / TickTurnOut and the turn-out family (TurnOutCircuitFor, TurnBaseBehindLead, HoldForBaseTurn, SteerTurnOut, FollowerPathToThresholdNm, FinalFrameOf, ShortestPathToThresholdNm)
VfrFollowPhase.cs              # VFR FOLLOW free-pursuit phase, a partial class: this file keeps the fields, constants, OnTick, the climb-out gate, ReturnToPattern and the snapshot code, and the join, turn-out and excursion members described below live in the three partials listed just above (installed only for free-flight leads or corridor-positioned followers since #352 — see CommandDispatcher.TryAirborneFollow). Trails the lead — steers relative to the lead's ground track (parallel / lag-pursuit / shallow widen, never just aiming at the lead) + speed with spacing correction, altitude untouched; auto-joins lead's pattern when within 3 nm of the downwind abeam point AND within 5 nm of the lead AND on the correct side of the runway. For a lead on a straight-in final with no pattern (TryJoinLeadFinal) sequences onto that runway's final (PatternEntry→Final→Landing, no clearance — awaits CLAND) once trailing + aligned + not capturing across a parallel runway's final (JoinCapturePathCrossesParallelFinal — tests BOTH stored runway ends; navdata orientation is arbitrary); the lead-landed fallback (TrySequenceBehindLandedLead) sequences onto the captured runway only through the final join's geometry gates minus in-trail (≥ 0.5 nm out on the approach side, ≤ 1.0 nm cross-track, ≤ 30° intercept, no parallel-final crossing), else ends the follow into a pattern re-entry for that runway (upwind entry from past the threshold, midfield crossing from beyond a parallel; an armed PatternRunway kept). Turn-out (TryStartTurnOut/TickTurnOut): a follower level with or ahead of a lead on base/final, stalled alongside it at the offset cap for 20 s, or sent by a BaseFollowSpacing break-off turns to the downwind heading with one call (BuildTurningDownwindForSpacing), holds an offset band at pattern altitude, and turns base once the lead is abeam and the base projection gives pattern spacing + 0.1 nm; past 2 nm / 6 nm it holds an extended downwind for the controller; a lead that lands, goes around or leaves final ends it into a downwind entry. A spacing loss within 5 nm behind a lead on base/final breaks off through the same turn-out (call names the lead), at 30° of bank (BreakOffBankDegrees) when inside the turn radius of the centerline; an aligned pursuer whose lead despawns joins the final at any distance (CanSequenceOntoFinal, before the forward window). Spacing uses wider free-flight distances (1.5/2.0/3.5 nm) vs pattern-tight (1.0/1.5/2.0 nm). CarryArmedPatternRunway: the pattern-join and final-sequence phase-list rebuilds carry over an armed PhaseList.PatternRunway (e.g. an option clearance's pending MLT/MRT transition) instead of stamping the join runway into both fields and silently cancelling it; warns via PatternCommandHandler.WarnIfArmedTransitionCrossesField when the carried transition crosses the field
AirborneFollowHelper.cs        # Shared spacing math; `HasEndedTheApproach` (a go-around, low approach, touch-and-go, stop-and-go or the missed approach and its hold has begun since the last clearance) gates the nav-route overlay's final approach course. GetAdjustedSpeed for pattern phases (ctx-based, slow-only: capped at leg baseline) + AdjustedFreeFlightSpeed for VfrFollowPhase (wider margins) + ComputeFreePursuitHeading (free-pursuit lateral trail-keeping law: parallel/lag-pursuit/widen regimes, FollowWidenState hysteresis). Auto-cancels with warning if follower can't maintain separation at min speed. ShouldBreakOffFollowForSpacing: a base/final follower in a structural overtake (IsStructuralOvertake: own approach speed > lead IAS + 10 kt) closing inside 0.8 nm breaks off + goes around rather than overfly/cut in front. ShouldHoldForLeadSequencing holds a downwind follower's base turn behind a flow-ahead lead by projection (lead aft of the 3-9 line; threshold ETA ≥ lead touchdown + RunwayClearanceSeconds; projected rollout spacing ≥ desired), with PatternCornerCutNm shortening the follower's rectangular path; ShouldExtendDownwind (straight-line proximity) applies only to leads that are not flow-ahead.
```
