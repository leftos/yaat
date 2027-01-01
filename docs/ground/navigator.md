# Ground Navigator — Route-Following Design & Implementation

> Read this before touching `src/Yaat.Sim/Phases/Ground/GroundNavigator.cs` or its `GroundNavigator.*.cs` parts (see [Key files](#key-files)), `PathPrimitive.cs`, `PathPrimitiveBuilder.cs`, or the route-following parts of `TaxiingPhase.cs` / `RunwayExitPhase.cs` / `CrossingRunwayPhase.cs`. The navigator is the per-tick controller that physically steers an aircraft along an already-resolved taxi route. It does not build routes (that is the [pathfinder](./pathfinder.md)) and it does not build arc geometry (that is the [fillet generator](./fillet-generator.md)).
>
> Read [FOLLOWG: joining the lead's taxi path](#followg-joining-the-leads-taxi-path) before touching `Phases/Ground/FollowRoutePlanner.cs`, the `FOLLOWG` planner, and [FOLLOWG: driving the follow route](#followg-driving-the-follow-route) before touching `Phases/Ground/FollowingPhase.cs`.

## Where it sits

### In the phase / tick system

The navigator is **not** a phase. It is a plain `sealed partial class GroundNavigator` owned by a ground phase as a field. The phases that own one:

| Phase | File | What the navigator follows |
|---|---|---|
| `TaxiingPhase` | `Phases/Ground/TaxiingPhase.cs:64` (`_nav`) | the full `AssignedTaxiRoute` from the pathfinder |
| `RunwayExitPhase` | `Phases/Ground/RunwayExitPhase.cs:108` (`_navigator`) | a short `_exitRoute` (virtual segment → branch → hold-short) |
| `CrossingRunwayPhase` | `Phases/Ground/CrossingRunwayPhase.cs:44` (`_navigator`) | a `_crossingRoute` across the runway to the exit node |
| `FollowingPhase` | `Phases/Ground/FollowingPhase.cs:46` (`_nav`) | the `FOLLOWG` follow route (the follower's route to the merge node, then the lead's path), or a clearing route off a runway; never the aircraft's `AssignedTaxiRoute` |

Phases run **before** physics each sub-tick (see [`../tick-loop.md`](../tick-loop.md) and [`../phases.md`](../phases.md)). The owning phase's `OnTick` calls `_nav.Tick(...)`; the navigator writes `ctx.Targets.TargetSpeed` / `TargetTrueHeading` (and, on arcs, writes `ctx.Aircraft.Position` / `TrueHeading` **directly** — see invariant I2 below) before `FlightPhysics.Update` reads them. Sub-tick delta is `ctx.DeltaSeconds` (≈ 0.25 s, four sub-ticks per sim-second).

`GroundConflictDetector.ApplySpeedLimits` runs **between** the phase tick and physics, writing `ctx.Aircraft.Ground.SpeedLimit`. The navigator honors that cap via `ClampBySpeedLimit` so it never publishes a target above a conflict-imposed limit, and `FlightPhysics.UpdateSpeed`/`UpdatePosition` clamp to the same limit again.

`GroundNavigator.RequestedSpeedKts` is the speed the navigator last asked for, before that clamp (null until it first publishes one; not snapshotted). It is display-only: the detector compares a parked or held holder's limit with it to decide whether the yield label shows ([conflict-and-visual-detection.md](../conflict-and-visual-detection.md)).

**The navigator never integrates speed.**

It publishes `Targets.TargetSpeed` (and `Targets.DesiredDecelRate`: `SlowdownDecelRateKts` when the owning phase set one and no stop's braking curve sets the target, else `DecelRateKts` — the expedite rate, set by `RunwayExitPhase` for an `EXP` exit and by `TaxiingPhase` for an unable bar the taxi rate cannot stop at, null otherwise) every tick and `FlightPhysics.UpdateSpeed` closes the gap at the ground rates — `CategoryPerformance.TaxiAccelRate` (1.0 kt/s for every category: the breakaway rate, then idle) and `DesiredDecelRate ?? TaxiDecelRate` — with a snap window of one sub-tick's change.

The braking curve planned at `TaxiDecelRate` executes at exactly that rate, with no hidden margin.

### Inputs and outputs

**Consumes:**
- A `TaxiRoute` (`Data/Airport/TaxiRoute.cs`) — an ordered `List<TaxiRouteSegment>` plus `HoldShortPoints`, with a mutable `CurrentSegmentIndex`. Each segment wraps a `DirectionalEdge` over either a straight `GroundEdge` or a `GroundArc` fillet.
- Per-segment geometry, compiled into a `PathPrimitive` by `PathPrimitiveBuilder.FromSegment` (`PathPrimitiveBuilder.cs:43`): `PathPrimitiveStraight` for straight edges, `PathPrimitiveBezier` for `GroundArc` fillets (played as their true cubic Bézier).
- `PhaseContext` — aircraft state, `DeltaSeconds`, `Category`, ground-layout-derived data.
- An `isHoldShortCleared(nodeId)` delegate supplied by the owning phase, so the speed profile knows which hold-shorts are stops vs cleared transits.

**Writes:**
- `ctx.Targets.TargetSpeed` (always) and `ctx.Targets.TargetTrueHeading` (on curves — and **released** (`null`) by `ReleaseHeadingHold` whenever a straight primitive takes over, in `SetupSegment` and at the entry-alignment swap).

  The target is persistent on the aircraft.

  Left in place after a fillet, physics turns the nose back toward the stale exit tangent every substep while pure pursuit nudges it out, the aircraft drifts off a straight that leaves the fillet a fraction of a degree off the tangent, and the orbit guard — which sees only the navigator's half of that tug-of-war — declares a full circle on an aircraft that never turned (OAK 30-departure scenario: a queued 5-kt crawl toward the W/W1 junction, `GroundNavigatorStraightHandoffTests`).

  Same family as the `RunwayExitPhase` handoff leak.
- On straights: turns `ctx.Aircraft.TrueHeading` toward the steer bearing, bounded by the **speed-coupled** ground yaw rate (`CategoryPerformance.GroundYawRateAtSpeed(cat, aircraftType, v)` — `ω = v/R` at the type's comfortable main-gear turn radius (`MainGearTurnRadiusFt(cat, aircraftType)`), capped at the `GroundTurnRate` ceiling; full authority above ~3 kt, falling to ~0 at a standstill), and lets physics advance position.

  This is why a near-stationary aircraft no longer pivots at the full ceiling. Arcs are already `v/R`-coupled by construction (the closed-form advance is `dAngle = v·dt/r`), and `GroundArc.MaxSafeSpeedKts` folds the same `ω·r` cap into the arc speed so a jet can't carry taxi speed through a tight fillet.
- On Bézier arcs and slow-turns: writes `ctx.Aircraft.Position` and `ctx.Aircraft.TrueHeading` **directly** from closed-form curve state.
- `ctx.Aircraft.Ground.LastNavDiag` — a `NavTickDiag` per-tick record (declared beside `GroundNavigator`), written by `UpdateDiag` and consumed by `TickRecorder` JSON traces and `Yaat.LayoutInspector --tick-table`. Five call sites publish it, one per tick path (`TickStraight`, `TickBezier`, `TickSlowTurn`, `TickTurnAboutBrake`, `TickTurnAboutHold`). `BrakingLimitKts` and `ArcSpeedLimitKts` carry the braking-curve ceiling and the fillet arc's cornering-speed cap that `ComputeTargetSpeed` computed this tick; each tick path clears them first (`ResetDiagCaps`), so a tick that computed none reports `double.MaxValue` (unset), never the previous tick's value. Diagnostic only: no speed derives from them.

**The hold contract: a hold pins the published speed, it never skips the steering tick.** While `Ground.IsImmobile` (HOLDPOSITION / GIVEWAY) — and equally while `LineUpPhase.HoldPosition` is set by CTOC or a mid-line-up HOLD — the owning phase still calls `_nav.Tick`, and pins `ctx.Targets.TargetSpeed = 0` *after* it. Two independent reasons, and the order matters:

- **Pin the target, don't merely decrement `IndicatedAirspeed`**, or `FlightPhysics.UpdateSpeed` re-accelerates toward the speed the navigator just published, every sub-tick, and the "held" aircraft keeps rolling (issue #407: two held aircraft taxied through each other head-on). Behavioral pin: `GroundPhaseTests.GroundMotionPhase_WhenHeld_LeavesNoSpeedTarget`.
- **Keep ticking the navigator**, or closed-form curve playback goes stale. During a curve, position is a pure function of one progress scalar (invariant I2), so a tick skipped while physics is still braking the aircraft forward leaves that scalar behind the aircraft — and the first un-held tick writes the aircraft *backwards* onto the stale pose.

A held phase must also report **nothing terminal**: no segment advance, no hold-short insertion, no spot stop, no route completion, no phase completion. `TaxiingPhase` and `LineUpPhase` both snap `IndicatedAirspeed` to 0 on an `ArrivedAtNode` that lands during a hold and defer the arrival itself to the first un-held tick, where the primitive reports it again.

The one exception is a `TaxiingPhase` arriving still faster than 3 kt at an uncleared bar, which only an aircraft whose runway line was already lost does: it keeps braking at the firm rate instead of being stopped dead from that speed ([Stopping at an uncleared bar](#stopping-at-an-uncleared-bar)).

Advancing the segment index while held would set up the next primitive and let the next held tick re-tick the finished one at `t = 1` and advance again; completing while held would start a stored takeoff clearance's line-up, or hand a held line-up to `TakeoffPhase`, with the controller having said hold. `CrossingRunwayPhase` follows the contract too: a HOLD mid-crossing ticks the navigator and pins the target after it (`PinHeldSpeed`), so the aircraft brakes along the crossing slice instead of snapping to 0. A piston or helicopter brakes at 4.5 kt/s and a jet or turboprop at the taxi rate, along the braking curve onto the near holding-position marking when that rate fits, else from where it is.

A held arrival at a node inside the slice rolls on to the next slice segment; a held arrival at the slice's last node hands the route back (`HandRouteBack`) and ends the phase, still braking, and the onward `TaxiingPhase`'s held branch brakes it the rest of the way, so it is never stopped dead from speed. `TaxiingPhase` pins the same way in the stretch just before the crossing phase starts.

The readback "holding position on runway {X}" (`CrossingRunwayPhase.HeldOnRunwayEnd`, `TaxiingPhase.HeldOnRunwayEnd`) is made when any part of the aircraft is past the near marking or the HOLD cannot stop it short of it. The readback and the braking judge the same room: the marking less 2 ft (`SetBackStopMarginFt`) and one phase tick of travel.

A held `TaxiingPhase` near an uncleared bar does not stop where it is at the taxi rate alone: its pinned speed is capped by the braking the bar needs, after any node arrival, so a `HOLD` or `GIVEWAY` given inside the taxi-rate stopping distance still stops the nose at or behind the holding position marking ([Stopping at an uncleared bar](#stopping-at-an-uncleared-bar)).

**Returns** a `NavigatorResult` (declared in `GroundNavigator.cs`): `Navigating` (still moving toward the target) or `ArrivedAtNode` (the owning phase should advance `CurrentSegmentIndex`).

### Relationship to sibling ground phases

The navigator is one stage in a chain owned by `TaxiingPhase`. It is **not** responsible for hold-short insertion, runway crossing, departure clearance, parking, or phase handoff — `TaxiingPhase` does all of that around the navigator (see `ArriveAtNode` / `BuildResumePhases` in `TaxiingPhase.cs:221`). On arrival at a node:

- An uncleared hold-short → `TaxiingPhase` inserts `HoldingShortPhase` + resume phases; resuming a runway-crossing hold-short builds a `CrossingRunwayPhase` (`BuildResumePhases`).
- A **pre-cleared** runway crossing (the hold-short was cleared by an early `CROSS` / auto-cross before arrival) → `CrossingRunwayPhase` straight from the moving `TaxiingPhase`, no stop (`BuildPreClearedCrossingPhases`).

  Gated to a genuine forward crossing (near-side hold-short with a matching far-side hold-short of the same runway ahead, via `FindRunwayCrossingExitNode(requireSameRunwayExit: true)`); the far-side hold-short of a runway already vacated (landing-rollout exit) stays in `TaxiingPhase`. `TaxiingPhase.OnEnd` skips its stop-braking when handing off to a moving crossing.
- `CrossingRunwayPhase` owns its own navigator over a crossing-route slice. It crosses at **taxi speed** with `RunwayCrossingSpeed` as a no-stop floor (`MinSpeedKts`) — a crossing is just taxiing across (7110.65 §3-7-2 "cross without delay"); any curve in the painted line is still slowed by the navigator's arc-speed cap. A commanded `SPD` below `RunwayCrossingSpeed` lowers the floor to the `SPD` (`CrossingRunwayPhase.CrossingFloorKts`), so `SPD` caps a crossing and `CROSS … EXP` does not lift it; the far-side gate sizes its look-ahead by the same floor. The floor yields to the next binding stop past the slice: [a crossing brakes onto it](#a-crossing-brakes-onto-the-next-stop).

  A crossing that carries an expedite (`CrossingRunwayPhase.IsExpedited`, from `CROSS … EXP`) or runs under the route expedite takes the taxi cap of `CategoryPerformance.TaxiSpeedCap` and the expedite acceleration, and a commanded `SPD` caps it like any taxi.

  The ½-fuselage tail-clearance past the far-side node follows the **route's own next segments** (a straight is cut at the exact distance with a virtual node; an arc is taken whole). When the crossing ends on the crossed runway's far bar, or the route's onward segments run out inside the ½ length, `TailWalk.Append` (`TailWalk.cs`) keeps walking the layout straight ahead until the tail is ½ length plus `RunwayTailClearance.MarginFt` (10 ft) past the far bar. The crossing rests within `SetBackStopMarginFt` (2 ft) of that point, so the tail can rest 8-10 ft past the far hold line.

  Each step takes the edge with the least whole-turn score (the larger of the turns to its departure and its arrival bearing, at most 45°; ties go to the lower node id), because a fillet starts tangent to its taxiway and its initial bearing alone would tie it with the straight it leaves. A plain straight is cut at the distance, a straight with shape points along them, an arc taken whole.

  The walk looks ahead along its own path (`TailWalk.WalkAhead`) and never ends with the nose, ½ the length on, past another runway's hold-short bar: it is cut that far short of the bar (to nothing when that falls before its start; it logs `tail-clearance walk past the far bar stopped {Short} ft short of another runway's bar #{BarId}`), and an arc that would carry the nose past the bar is dropped. It also stops at a runway centreline node, or where no edge qualifies (it logs a Warning with the reason).

  This holds for every crossing. The extra segments live only in the crossing's slice, never in the route. On completion the crossing phase writes `route.CurrentSegmentIndex` to the segment the aircraft is actually on.

  Until then the route's current segment stays on the crossing's entry segment for the whole crossing, even once the aircraft is past that segment's end node. Anything that reads `AssignedTaxiRoute.CurrentSegment` during a crossing must allow for that; `GroundConflictDetector` orders an in-trail pair by along-edge progress for this reason.

  `CrossingRunwayPhase.PathAhead` returns the path actually ahead as segment indices (the rest of the slice, then the aircraft's own route past the tail clearance) for a reader that needs it.

  An aircraft cleared across enters the runway even when the far side lacks room for it to clear: nothing holds it at the near line for traffic beyond the crossing (there is no far-side gate). It crosses and brakes onto the stop the detector gives it behind that traffic, which may be on the runway; `CrossingRunwayPhase.TickNotClearCall` then says the not-clear call and adds the controller warning "{callsign} stopped on RWY {runway} behind traffic, blocking the runway".

  A cleared aircraft with a `FOLLOWG` armed behind the crossing also holds at the bar while the lead of that follow, whose route merges with its own beyond the bar, has yet to pass (`HoldingShortPhase.HoldsForFollowLead`; [give way at the merge](#followg-driving-the-follow-route)). The clearance stays armed, and it goes once the lead is ahead.


  It used to extend straight along the entry taxiway's graph continuation and hand the route back one segment past the exit, so a route that turned right after the crossing resumed on a fillet 60 ft behind the aircraft (the SFO G → B case the no-teleport guard caught).
- Route end with a parking destination → `AtParkingPhase`; otherwise `HoldingInPositionPhase` (a stored departure clearance lines up). A taxi whose route is already complete when it starts ends the same way (`CompleteRoute`), rather than ending with no phase inserted.
- **A lost route** (`TaxiingPhase.EndWithLostRoute`): a restored taxi whose route the current layout cannot rebuild brakes to 3 kt or less at the ground decel rate, then ends in `HoldingInPositionPhase` when it is the last phase, or hands over to the phase that follows. It sends no pilot transmission, since a restore never transmits; the log line names the runway when the aircraft stopped inside that runway's hold line (`FollowingPhase.RunwayInsideHoldLine`), and the next phase when one follows.
- **Nose-at-spot terminal stop** (`TryStopNoseAtSpot`, run before the navigator each tick): a route to a parking **spot** (`DestinationSpot`) stops with the aircraft's nose at the spot marking — the centroid rests a half-fuselage-length **short** of the spot node — not centered on it. The setback is measured along the route the aircraft flies, a fillet arc by its arc length, not as the straight line to the spot node, so a final leg that curves into the spot does not stop the nose short of the marking. The slow-approach crawl starts one fuselage length out, measured the same way.

  Otherwise a fuselage centered on a ramp spot juts a half-length toward the adjacent taxiway, and the ground conflict detector then slows traffic taxiing past (issue #234; SFO's spot 7 ramp sits ~175 ft off taxiway A).

  While the navigator still flies the route's opening entry-alignment turn (`GroundNavigator.IsEntryAligning` on segment 0), the slow-approach cap applies but the stop waits for the turn to end. An aircraft pushed to within half a length of the spot, across the lane, has its nose past the marking before the taxi starts (a bare `PUSH TE` off OAK gate 31 leaves the reference point 42.4 ft behind spot E, less than a B737's half-length), and must turn onto the lane before the stop can leave it on the spot.

  The final approach within one fuselage of the spot is capped to a slow parking speed so the stop lands cleanly; on a tight ramp whose lead-in lane is shorter than a fuselage the aircraft comes to rest mid-turn, at an angle — realistic for a taxi-in (aircraft are normally pushed onto spots).
- A pending departure clearance at route end → `LineUpPhase` / `LinedUpAndWaitingPhase` / `TakeoffPhase` chain. The route end is **not** a stop in that case: `TaxiingPhase` sets `GroundNavigator.RouteEndSpeedKts` to the category taxi-corner speed when a takeoff or LUAW clearance is already stored for the destination-runway bar the route terminates at, so the speed plan aims to arrive rolling and `TaxiingPhase.OnEnd` skips its stop-braking, the same exemption a moving crossing gets.

  A runway holding position marking means stop only "when a clearance has not been issued to proceed onto the runway" (AIM §2-3-5.a.1); braking there and re-accelerating also defeats the controller technique in 7110.65 §3-9-5, which clears a still-taxiing aircraft precisely to spend the taxi time against a closing separation interval.

  `RouteEndSpeedKts` defaults to 0 — every other taxi (gate, spot, an uncleared bar, the far side of a crossing) still ends at rest — and it is recomputed each tick, so a clearance arriving mid-segment re-plans the profile through `RefreshSpeedConstraints` rather than waiting for the next node. It replaces only the route-end stop; the zero at every **uncleared** hold-short on the way is untouched, which is what keeps it from being a runway-incursion path.

The landing/exit side is documented separately — see [`../landing-and-runway-exit.md`](../landing-and-runway-exit.md). `LandingPhase` and `RunwayExitPhase` deliberately do **not** node-walk the runway; `RunwayExitPhase` builds a virtual inbound segment and hands a short route to a fresh `GroundNavigator` for the turn off the runway.

`LineUpPhase` (line up onto the runway) mirrors that pattern. Its **preferred** path is graph-aware: `LineUpGraphRoute.TryPlan` (`Phases/Tower/LineUpGraphRoute.cs`) resolves a route that follows the real taxiway edges from the hold-short to the runway edge and curves onto the centerline via the baked junction fillet arc, ending tangent to the departure heading; `LineUpPhase` plays it back through a fresh `GroundNavigator` (`State.GraphTaxi`). The route starts at the nearest node within `EntryAlignmentThresholdDeg` of the nose (inclusive), or one within `StartNodeCoincidentFt` whatever its bearing (`NearestForwardNode`): a first segment starting farther off the nose draws the entry-alignment turn at the tight-turn speed floor, which spun AAL436 in place at KSFO 28L.

This makes departures follow the painted lead-on lines onto the runway instead of cutting a diagonal across the taxiway/runway junction (issue #239).

The walk toward the runway skips neighbours that are **on** the runway centerline, not merely edges flagged `IsRunwayCenterline` — a junction fillet is a taxiway-to-runway curve and carries no such flag, so stepping along one lands the walk on a centerline node whose every other edge is a centerline edge, and it dead-ends there.

That is not hypothetical at a runway-**crossing** taxiway: the approach side carries a tangent-cut node per prong, and the walk always meets the reciprocal-end one (whose arc `TangentAlignToleranceDeg` correctly rejects) before the departure-end one that holds the arc the route needs. SFO 28R off taxiway E is the case — the walk reached the 10L-facing prong first and refused the whole route, dropping every such departure onto the synthetic fallback at walking pace.

The plan carries **two** speeds. `MaxSpeedKts` is the straight-segment cap, the category taxi speed: the physics binds before the cap does on a connector this short (a piston entering at 10 kt reaches only ~15 kt over 230 ft), so the cap only ever binds on a genuinely long one.

The fillet is left to the navigator's own `GroundArc.SpeedProfile`, which is already `min(lateral accel, CornerSpeedForAngle, ω·r)` — the previous flat `TaxiCornerSpeed` override was documented as the speed for "a turn of 90° or more" and was being applied to a 70° fillet, holding it 20% below what the geometry allows. `FlowSpeedKts` is the rolling floor (`MinSpeedKts`), which keeps the corner speed so a takeoff clearance flows onto the centerline without braking.

A route always ends with a virtual straight rollout segment past the arc exit. Under **LUAW** the navigator brakes to a stop on it — braking to a stop on the fillet itself would deadlock the closed-form playback, which cannot advance below the arc speed floor.

Under a **rolling** clearance the phase completes at the fillet exit instead and never flies it: in a real rolling takeoff the throttle comes up as the aircraft straightens out of the turn, so that 80 ft of centerline alignment is the first 80 ft of the takeoff roll, not taxi preceding it.

The segment stays in the route regardless, so a `CTOC` reverting the aircraft out of rolling mode still has somewhere to brake. That `CTOC` (with a LUAW ahead) also drops the navigator's rolling speed floor (`LineUpPhase.ClearRollingSpeedFloor`), so the aircraft brakes onto the centerline rather than flowing the route at the floor.

A rolling line-up passing a LUAW whose takeoff clearance is already given does not brake at the hand-off: `LinedUpAndWaitingPhase` publishes its 0 kt target in `OnStart`/`OnTick` only while it is still waiting on the clearance.

When no departure-aligned onto-runway arc route resolves — a parallel-taxiway or shallow-angle hold-short with no clean junction arc (issues #142, #193) — it falls back to the synthetic geometric pivot: `LineUpGeometry` produces a `LineUpPathPlan` consuming `PathPrimitiveSlowTurn` **geometry**, played back with its own `LineUpArcPlayback` integrator, not via `GroundNavigator`.

### FOLLOWG: joining the lead's taxi path

`FollowRoutePlanner.Plan(layout, follower, lead, otherGroundAircraft)` (`Phases/Ground/FollowRoutePlanner.cs`; `otherGroundAircraft` is a `Func<IReadOnlyList<NeighbourCandidate>>` read only when the route starts at the taxi start pick, which never takes an occupied stand's parking node) says whether and where the follower can get onto the lead's taxi path. It is read twice. Before `FOLLOWG` installs a `FollowingPhase`, `GroundCommandHandler.RejectUnjoinableFollow` runs it as the joinability probe, through `FollowRoutePlanner.PlanForCommand`, which is `Plan` except that a follower standing at a node of the lead's route ahead of the lead, away from a runway bar, with no route to drive to it, is `FollowerAhead` (rule 2): `TryFollow` runs it, and so does `ArmFollowBehindRunwayHold` when the follow is armed at a runway bar; it is skipped when there is no layout or no lead lookup.

`FollowingPhase` then plans again on its first tick (and after a restore with no follow route, or when its route runs out) and drives the `Joinable` plan as its follow route ([FOLLOWG: driving the follow route](#followg-driving-the-follow-route)). While it drives one, it plans again through `FollowRoutePlanner.Replan` at each node and when the lead is re-routed ([re-planning](#followg-driving-the-follow-route)).

**The lead's path** has three parts, oldest first:

- **Its trail**, walked back from the newest `TaxiEdgeTrail` edge. Each trail edge is pointed toward the edge after it. Where two do not meet (1 Hz samples skip short edges), the shortest graph path fills the gap, searched forward the way the lead taxied it — from each end of the older edge to the newer one, keeping the cheaper — so a one-way lane the lead drove the right way is not excluded. Each trail edge also records the end node the aircraft entered it from (`TaxiTrailEdge.EntryNodeId`), which the ground conflict detector reads to tell a lead coming back along its trail; the planner does not.

  The walk stops at the first edge no graph path joins, and at the first step that would revisit an edge the walk already holds. That is where the lead reversed, as after a push out along a taxiway it then taxied back down, so the path never runs out and back over an edge.

  A trail edge whose gap fill, its corner cut, still turns past the lead's own junction limit (between two path edges, or onto the edge after it) is one the lead sampled while rounding a fillet beside it, its centre over the straight edge it was turning off: it is left out (`TryTakeStep`), and the next older edge's gap must then close within two edges.

  The path is built from the edges the lead drove, except that a gap's straight stubs either side of a fillet arc the lead rounded are replaced by the arc, so the follower does not take the square corner. `FollowRoutePlanner.CutCorner` swaps the newest run of the gap step's edges (at most the step's edges plus the one edge held before it) for the junction's arc when the arc is shorter than the run and the follower can drive it (`UsableArc`, next).

  A trail that leaves a corner and returns to it keeps its loop, and a lead that drove the junction itself keeps the junction's edges. The held set swaps the run for the arc. A path arc is never matched by `LocateOnPath` (see [measuring along the lead's path](#followg-joining-the-leads-taxi-path)).

  The lead path holds a fillet arc only if the follower can drive it. An arc is drivable (`ArcDrivable`) when its effective radius (`EffectiveArcRadiusFt`: the arc's length over its total heading change, from the heading it leaves its first node on to the one it reaches its last on) is at least the follower's own main-gear turn radius (`CategoryPerformance.MainGearTurnRadiusFt`: jet 25, turboprop 18, piston 15, helicopter 10 ft).

  Its tightest radius (`MinRadiusOfCurvatureFt`) must also be at least the 10 ft `GeometricAdmissibility.MinSteerableArcRadiusFt`, and no one-way or blocked-turn rule forbids the move.

  The tightest radius alone is the wrong measure for a wide Bezier fillet, whose curvature spike is far shorter than a wheelbase.

  A refused arc, whether on the lead's route, in a gap fill, in a bridge or the arc the lead is on (`TryAppendUsable`), takes the first of these that holds. The square way round: the follower's own route between the arc's two nodes that does not start over the arc, holds no refused arc, does not turn back along the edge the path arrived on and is at most 1.5 times the arc's stub length (`ArcStubLengthFt`: from each tangent node to where the tangent lines meet).

  Else the arc itself, when its effective radius is at least the category's tight-turn floor (`CategoryPerformance.TightTurnFloorRadiusFt`, jet 15 ft) and its tightest radius at least 10 ft, with the one-way and blocked-turn gates still applied (`TightArcDrivable`); the navigator rounds it at tight-turn speed. Else the rest of the lead route is dropped and the follower stops at the end of what it can drive.

  A bridge is appended whole or not at all. Gap fills, the route ahead and bridges are searched with the follower's taxi class, so its own junction-turn limit applies.

  On KOAK, the C-to-G corner (#1117 to #350 to #1120, 16.8 ft effective) is too tight for a jet: a jet follower arriving along taxiway C takes the square way round, and one whose square way would turn back along the stub keeps the arc at the tight floor. K/L #441 (5.9 ft tightest) is refused for every category even at the floor; a piston has a square way round it, while a jet's square way turns 147.5° at the junction, past its 135° limit, so its path is cut there.

  `[FollowPlan]` logs each outcome: the arc "too tight for a {Category} follower" with "lead path takes the square way round", with "lead path keeps the arc, rounded at the {Floor} ft tight-turn floor", or "even at its tight-turn floor and has no acceptable square way round" followed by what is dropped. A lead rounding an arc the follower cannot drive, with no square way, no tight-floor keep and no trail behind it, gives `WaitForLead` ("{Lead} is rounding an arc the follower cannot drive and has no path behind it yet; wait for it"): it is passing through, and a path exists once it is on the edge beyond.

  `LeadRouteMatchesPath(layout, follower, lead, mergeNode, leadPathFromMerge)` derives such a replacement or cut from the route, so the follower does not re-plan each tick: a route arc matches the square way round that stands on the path in its place, and a first segment that is an arc out of the path's end the follower cannot drive even at the tight floor and has no acceptable square way round from the edge the path arrived by, or a segment no drivable bridge reaches, matches a cut path. A lead re-cleared through such an arc that does have a square way round is a re-route, so the follower re-plans onto it.

  The follower's own route to the merge (`PlanToMerge`) still uses the pathfinder's 10 ft floor (backlog YAAT-556).
- **The edge it is on** (`TaxiEdgeLocator.EdgeUnder`, looking near the newest trail edge first), pointed the way it is going. On its route, the first remaining segment over that edge points it; off its route, the end nearer its heading does (`OrientByHeading`), which a turn in progress can swing past the edge's own direction.

  A lead rounding a fillet arc of its route is placed on that arc, not on the nearest straight stub the arc cuts past: when no remaining segment runs over the edge under it, the first remaining arc whose curve it lies beside (`BesideArc`) is the edge it is on, and only the segments after the arc lie ahead. The follower therefore does not re-plan while the lead rounds the arc.
- **Its remaining assigned route** after that edge. Segments the lead has passed are dropped even when its segment index lags and still names one — held on its first segment through an entry-alignment turn, or sampled onto the next edge before it reaches the node. Only the segments after the one over its current edge lie ahead.

  A segment that does not start where the path ends is reached by the shortest graph path.

  A lead that is itself a follower (a `FollowingPhase` current or still queued in its phases) contributes the route it drives instead (`FollowingPhase.DrivenRouteOf`: its follow route, or its clearing route) while its follow is its current phase, and no route while a hold or a crossing stands in front of the follow. Its assigned route is never read: `FOLLOWG` leaves it in place, so it predates the follow and is stale.

**The rules, in order:**

1. The lead is in `PushbackPhase` or `AtParkingPhase`, or on no taxi edge and beside no fillet arc of its route, or rounding an arc the follower cannot drive with no path behind it (above) → `WaitForLead`. There is no path to join yet, and the follow is accepted.
2. The follower stands on the lead's edge nearer its far end than the lead is, or on an edge of the lead's route ahead of that edge → `FollowerAhead`. `FOLLOWG` answers "unable, ahead of {lead} on its route — issue HOLD, GIVEWAY or TAXI first".

   So is a follower that, as the command judges it (`PlanForCommand`), stands at a node of that route ahead of the lead with no route to drive to it, away from a runway bar; and one whose only way onto the lead's path (rule 4) is by driving the lead's edge or its route ahead of it (`RunsOnTheLeadsEdgeOrRouteAhead`). At a runway bar the follower is joinable, merging where it stands and waiting there for the lead to pass.
3. The follower stands behind the lead on the edge the lead is on → `Joinable` at once, with no search. The merge node is that edge's start in the lead's direction (behind the follower), the route to it has no segments, and the merge is on the lead's trail side, not ahead of it.
4. A goal-set search from the follower's route start (`StartOf`, under **Where the follow route starts** below) to every node of the lead's path (`TaxiPathfinder.FindRouteToNearestGoal`; see [the pathfinder](./pathfinder.md#goal-set-search-autorouterruntogoals)) finds nothing, or there is no start node → `NoPath`. `FOLLOWG` answers "unable, no taxi route to {lead}'s route".

   The search reaches a goal only on an arrival that can turn onto the lead's path edge out of it within the follower's category junction limit (`OnwardEdges`, `GeometricAdmissibility.AdmitsTurn`; from the lead-in's bearing, or the follower's heading, at the start), and never takes a move that runs head-on down the lead's path or either way along the lead's edge or its route ahead (`HeadOnMoves`).

   When that finds nothing, the plan is `FollowerAhead` if the route with no move forbidden drives the lead's edge or route ahead of it, else `NoPath`: a route that only needed the lead's old trail edges reversed is no route.
5. Otherwise → `Joinable`. The merge node is the goal the search reached, and the plan carries the follower's route to it (`PathToMerge`), the lead's path edge into it (`LeadEdgeIntoMerge`, null where the lead's path starts at the merge), the lead's path from it on, and whether the merge lies ahead of the lead (the far node of its current edge, or further along its route) rather than on its trail.

   A follower standing mid-way along an edge into the search's start node, facing that node, gets that edge as the first segment of `PathToMerge` (`LeadInSegment`, the lead-in segment; any straight edge within `TaxiEdgeLocator.OnTaxiwayMaxOffsetFt` that it projects between the ends of, a runway centreline too).

   It then drives on from where it stands, rather than reading the stretch back to the route's first node as a centreline it is off and crawling there at the navigator's re-acquire speed. There is no lead-in at the node itself, facing away from it, or on no edge into it.

**Where the follow route starts.** `FollowRoutePlanner.StartOf` picks the search's start node, and the lead-in segment into it, from the follower's own `TaxiEdgeTrail`, which records ramp connectors too (`TaxiEdgeLocator.DrivenEdgeUnder`). A follower on a fillet arc, or beside another taxiway's edge, so plans on along the edges it drove rather than from whichever straight edge it stands nearest. The first rule that applies wins:

1. **Partway round a fillet arc.** The follower stands on a fillet arc that meets its newest trail edge at the end it drives toward (`TaxiEdgeLocator.FilletArcRounding`), within `TaxiEdgeLocator.OnFilletArcMaxOffsetFt` (8 ft) of the curve and strictly between its ends. The route starts on the arc: the arc, pointed away from the trail edge, is the first segment and its far node the search's start.

   A follower already driving a route counts as on the arc only while that route's current segment is the arc into its far node: where a fillet leaves a straight edge tangent to it the two lie within a foot of each other, and only the route says which one it drives. The navigator enters the Bézier at the follower's closest point on it ([Invariant I8](#analog-playback-over-compiled-primitives-design-b)).
2. **The trail's end.** Within `TaxiEdgeLocator.OnTaxiwayMaxOffsetFt` (50 ft) of its newest trail edge, the start is the end of that edge the follower drives toward: the end it does not share with the edge recorded before it, or, with none that meets it, the end the edge runs toward within 90° of the heading. `LeadInSegment` leads it in as above.
3. **Otherwise** (farther off the newest edge, an empty trail, or a newest edge the layout does not hold), `AirportGroundLayout.FindTaxiStartNode`. Beside a parked aircraft that start is the first clear fallback; the planner takes the first of `AirportGroundLayout.TaxiStartCandidates` its search routes from (`TaxiStartChooser.FirstRoutable`, [the pathfinder](./pathfinder.md#where-it-sits--entry-points)), so a fallback no route leaves is skipped, and the plan is `NoPath` only when no candidate routes.

On a plan made with no route to drive (`Plan`: the first plan, or one after the route ran out) the arc's far node and the trail's end count only when they lie ahead of the follower, within 90° of its heading; one behind falls through to the next rule. A re-plan (`Replan`) takes them as they are, since a follower re-planning just past a node has that node a little behind it and still drives on from it. The clearing route starts the same way, without the ahead check.

**Measuring along the lead's path.** A `Joinable` plan gives the follower's gap to its lead along the taxi path rather than in a straight line:

- `LocateOnPath` finds the first path edge that is the straight taxi edge under an aircraft (never a fillet arc) and how far along it the aircraft's centre projects (`PathPosition`). Where an edge repeats on the path, the earlier entry wins: it is the one a follower behind the lead reaches.
- `PathOffsetFt` turns a `PathPosition` into a distance from the path's start.
- `FollowerToMergeFt` is the follower's distance to the merge: minus its path offset once it stands on the lead's path from the merge (it is past the merge, as a follower that joined behind the lead on its edge is from the start); before that, the rest of its route to the merge. It is null with no route segment left and the follower on no path edge, where a straight distance back to the merge could read with the wrong sign.
- `AlongPathGapFt` is the nose-to-tail gap: the follower's distance to the merge plus the lead's path offset, less half of each aircraft's length. It is null when either input is unknown; the caller then falls back to the straight-line nose-to-tail distance.
- `LocateLeadOnPath` is `LocateOnPath` plus the lead rounding a fillet arc of the path, which `LocateOnPath` never locates; `FollowingPhase` uses it for the give-way tail judgement.
- `LeadTailPastMerge` says whether the lead's tail, half its length behind its centre, has passed the merge node.

### FOLLOWG: driving the follow route

`FollowingPhase` (`Phases/Ground/FollowingPhase.cs`) follows its lead over the taxi graph through its own `GroundNavigator`, never by steering at the lead's position. It writes nothing to `Ground.AssignedTaxiRoute`: the route `FOLLOWG` leaves in place stays as it was, and `FollowingPhase.DrivenRouteOf(aircraft)` is the one accessor that answers which route an aircraft actually drives (the follow route or clearing route while following, else the assigned route).

**The follow route.** On its first tick (`TryFollow` starts the phase through `BuildMinimalContext`, which has no aircraft lookup) the phase calls `FollowRoutePlanner.Plan` and installs a `Joinable` plan as one `TaxiRoute`: the `PathToMerge` segments, then the lead's path from the merge node. `MergeSegmentIndex` is the index of the first segment on the lead's path.

A route driven from its first segment gets a fresh navigator, set up with `MaxSpeedKts` at the category taxi speed; a route spliced in at a later segment keeps the navigator, which carries on ([re-planning](#followg-driving-the-follow-route)).

The follow route's end is no navigator stop (`RouteEndSpeedKts` is the taxi speed): whether it is a stop turns on the lead each tick (`RouteEndIsStop`).

Behind a lead at rest, or a lead with route of its own left (it stops at that route's end, which is the follow route's end too), it is: the phase caps the speed on the braking curve at the taxi rate onto the end, measured along the route (`RouteEndCap`, `TaxiRoute.RemainingDistanceFt`). A lead rolling at 1 kt or more with no route left is driving on past the planned end, so the follower drives on to the end and plans again there.

When the route runs out the phase drops it and plans again in the same tick, so a follower whose new plan joins the lead's path never stands a tick with no route.

**Re-planning.** A follower driving a follow route plans again (`FollowRoutePlanner.Replan`) at two moments. On each node arrival, before the next segment is set up (`ReplanAtNode`), it picks up a lead whose path grew past the planned end or changed; a plan there other than `Joinable`, or one with nothing to drive yet (below), keeps the route it is driving.

And on the tick the lead is re-routed (`FollowLeadReroute`): the lead's remaining route no longer matches the lead path the plan was built from (`FollowRoutePlanner.LeadRouteMatchesPath`), as after a new `TAXI` to the lead, or a lead that is itself a follower planning a new follow route.

A re-plan's route starts where the follower stands, without the ahead check ([where the follow route starts](#followg-joining-the-leads-taxi-path)), and never turns it about. Its first move may not run back along the segment that leads the follower into the start or, with none, back along its newest trail edge: the pathfinder's [forbidden first move](./pathfinder.md#goal-set-search-autorouterruntogoals).

A lead driving the follower's edge back the way the follower came, or a lead path that leaves a merge at the start that way, joins nothing (`NoPath`).

A new plan is adopted only when it drives differently from the follower's current segment on: another edge sequence, or the merge at another distance ahead (`DrivesAlike`). One whose route runs through the current segment is spliced in from it, and its give-way replaces any the old plan latched.

One whose route does not pass through the current segment is installed from its start only when that start lies ahead of the follower, within 90° of its heading, and its first edge leaves within 90° of the heading too (`FollowRoutePlanner.DepartsAhead`), so a re-plan at a junction never swerves the follower back across its heading onto another taxiway. Otherwise, at a node arrival the follower keeps the route it is driving; after a lead re-route the route is lost and the follow is unjoinable.

**The route lost.** A lead re-route whose re-plan joins nothing (`NoPath`, `FollowerAhead`), or whose new route starts behind the follower, loses the follow route (`LoseFollowRoute`) and makes the follow unjoinable. A re-plan with nothing to drive yet (`HoldsWhereItStands`: the merge is where the follower stands and either the lead's path ends there or the merge lies ahead of the lead, so driving on would put the follower ahead of it) loses the route too, but the follow stays joinable and plans again each tick once the route is dropped; the follower holds where it stands and never drives off ahead of the lead.

A `FollowerAhead` re-plan, and the first such hold standing on the lead's route ahead of it, also have the pilot say once that it cannot follow ([below](#followg-driving-the-follow-route)).

A lost route is also braked against the lead's driven route: the follower stops firm short of the first edge of the lost route that runs head-on against it, when the taxi rate would not stop it short (`LostRouteHeadOnCap`).

A follower with some part on a runway or inside its hold line drops the lost route at once and drives its clearing route. Any other keeps it and brakes to rest along it (`IsBrakingLostRoute`): the navigator keeps steering over the lost route, planning nothing, with the speed pinned to zero at the taxi rate, or the firm rate a runway bar ahead needs, so the stop stays on the centreline through any bend or fillet. When the route's end lies inside its stopping distance at the taxi rate, it brakes onto the end at the firm rate (`FollowingPhase.LostRouteEndDecelRate`). The brake also keeps the straight-line nose-to-tail gap to the lead: when the lead is on the ground with its tail ahead of the follower (within 90° of its heading) and the taxi rate would end inside the stop gap behind it, the follower brakes at the firm rate (`FollowingPhase.LostRouteLeadGapDecelRate`); a lead abeam or behind is nothing to brake for. A route that runs out while it still rolls is kept: the navigator stops ticking and the follower holds the last segment's heading at the firm rate to rest. At rest it drops the route and holds.

It never comes to rest inside a runway's hold line. A bar ahead on the rest of the lost route whose runway the follow's crossing clearance covers (one the bar scan passes) is stopped short of: at the taxi rate when that makes the hold line, at the firm rate (`CategoryPerformance.ExpediteExitDecelRate`: jet 7.5, turboprop 6.0, piston 4.5, helicopter 4.0 kt/s) when only that does.

When not even the firm rate makes it, or the nose is already inside that runway's hold line, the follower carries on across under its crossing clearance. Once on the runway's pavement it drops the lost route, and its clearing route takes it on past the far hold line, after which it holds.

**Hold-shorts.** The navigator is given an always-cleared hold-short delegate: `FollowingPhase` owns every runway-bar stop through its own bar scan (`CheckRunwayHoldShort`, `GroundStopBraking`, `TryTakeHoldAtBar`), so the follow route carries no hold-short points. While the follower drives a follow route, the scan reaches only bars on the rest of that route (`ReachedBarAhead`): a bar on a neighbouring taxiway beside the trail does not stop it, however it is approached (OAK C/J: the 28R/10L bar on J, 110 ft from the 15/33 bar on C, is no stop for a follower trailing along C). With no follow route, a bar counts when the follower approaches it along a straight edge of the bar's own taxiway.

`MustStopAt` stops the follower at every runway bar it may not cross (`MayCross`: a crossing clearance of its own, or auto-cross, below), and always at its own departure bar; the lead's crossing never carries over. A bar it may cross stops it too when it is to wait there for the lead (`WaitsForLeadAt`, judged once per bar per whole second of the phase): the follow's merge lies ahead of the lead beyond the bar, or the lead has yet to pass it, and the follower has no room to wait beyond the runway's far hold line.

The hold taken there (a `HoldingShortPhase` with the clearance kept armed and a fresh follow behind it that keeps crossing the cleared runways) goes once the lead is ahead. The follower's own departure-runway bar stays a plain hold under a crossing clearance. A taxiway hold-short the lead was given is no stop for the follower: the gap stops it behind a held lead. At rest at a bar it takes the hold: a `HoldingShortPhase` with a fresh `FollowingPhase` queued behind it.

**Behind a departing lead.** Each tick the lead is on the ground, the follow reads the lead's departure bar (`RefreshLeadDepartureBar`: its `DestinationRunway` hold, its route's departure hold, or lined up and waiting / rolling at the end of the follow route) and latches it as `FollowingPhase.LeadDeparture` (hold-short node and runway end). A follower with no departure runway of its own holds at that bar as a departure hold (`HoldShortReason.DestinationRunway`, named for the lead's runway end) instead of a crossing, when it departs this airport (`TakesLeadDepartureBar`; an empty `FlightPlan.Departure` counts as departing unless the destination is this airport).

A follower with a departure runway of its own (its route's departure hold, else `RWY` gated on the same flight-plan test) uses that runway's bar instead, and the lead's bar of another runway stays a crossing. A lead in `CrossingRunwayPhase` at the latched bar, or held there for a crossing, drops the latch. `CROSS` from a crossing hold carries the latch to the follow it builds, except a crossing at the latched bar itself, which drops it.

Two bars are passed. A bar of a runway the follower is exiting (one whose pavement it occupied in this follow, or whose hold line it is inside) is passed when the follower meets it moving away from the runway: the route's segment out of the bar node does not lead nearer the runway's centreline, or, off the route, the heading does not. A bar met heading toward the runway still stops it.

A runway is forgotten as exiting once the follower's tail and both wingtips are farther from its centreline than the farthest of its bars on their side (`TrackExitingRunways`), so a later crossing of it stops at the bar again. The other bar passed is the one a clearing route leaves the runway by.

**`CROSS` and `RES CROSS` to a follower.** The route a follower is cleared along is the one it drives: its follow route, then the lead's path past the route's end (`GroundCommandHandler.FollowerRouteOf`, `FollowerPath`), never the assigned route `FOLLOWG` leaves stale. Held at a runway bar with the follow armed behind the hold, the route is the taker's follow route from the bar on, then the lead's path.

A `CROSS {rwy}` or `RES CROSS {rwy}` naming the held runway releases the hold and crosses along that route past the bar (`ReleaseAlongFollowerRoute`, `FollowBehindCrossing`), not by the shortest crossing.

The follow is handed on to a fresh `FollowingPhase` that keeps the unused pre-clearances (`FollowingPhase.PreClearedRunways`) and adds the runways the command named, and the crossed runway starts as been-on, so its clearance is spent once the follower is clear of its pavement. With no route to read (no layout, the lead gone, pushing back, parked or off every taxiway) it takes today's shortest crossing.

Waiting at a cleared bar for its lead, its crossing queued and not begun (`FollowBehindCrossingNotBegun`), the other runways a `CROSS` or `RES CROSS` names join the follow behind that crossing (`TryCrossWaitingForTheLead`, `TryResumeWaitingForTheLead`, `PreClearOnFollow`), judged on the way planned to the lead's path and along it (`WayBehind`). No second crossing is built.

**`HOLD` at a runway bar.** A cleared `HoldingShortPhase` does not complete while a `HOLD` stands (`HoldingShortPhase.WaitsUnderHold`), unless a line-up follows it, so the crossing has not begun: an `HS` takes it back (`GroundCommandHandler.TakeBackCrossing` after a follow, `HoldingShortPhase.HoldShortHere` on the aircraft's own taxi) and `RES` starts it.

A `CROSS` for the runway held at, or for the `CrossingRunwayPhase` a `HOLD` stopped, ends the `HOLD` (`GroundCommandHandler.TryCrossRunway`). A `GIVEWAY` is never ended so.

A `CROSS` given before the `HOLD` and applied after it goes through `TryCrossKeepingHold` and leaves the `HOLD`. `GroundCommandHandler.HoldPosition` marks what waits at that moment (`DeferredDispatch.GivenBeforeHold`, `CommandBlock.GivenBeforeHold`), except the blocks of its own or a later transmission and the deferrals typed after a `HOLD` that itself waited.

With the follow ended by the `HOLD`, a `CROSS` at a bar not cleared builds the crossing as for an aircraft with no route, whatever route the follow left (`PrepareOnwardAfterCrossingRelease`, `HasEndedFollow`), and the break-off hold stays behind it.

The one second runway it can reach is the next parallel along the same taxiway with no intersection between (`GroundCommandHandler.TryCrossOnward`, [the pull-up's walk](../landing-and-runway-exit.md)). Any other is refused as `RES` is there (`SecondRunwayRefusal`), nothing applied.

A `FOLLOWG` under a `HOLD` at a cleared bar ends the `HOLD` (`GroundCommandHandler.ReleaseHoldAheadOfFollow`) and keeps the crossing in front of the new follow (`TryKeepCrossingUnderHold`), and its answer carries no hold short.

**Auto-cross and a follower.** The follow reads the room's mode and active runways from `PhaseContext` at each bar, each time it judges it (`FollowingPhase.IsCoveredByAutoCross`), by the one rule a taxi route's bars are judged by (`TaxiRouteAutoCross.Covers`). A covered bar does not stop it, and the room beyond a bar is measured past the cleared and the covered runways together (`CrossableRunways`).

Once its nose is past the hold line on the way in, the runway joins `CrossingClearedRunways` (`CommitCoveredCrossing`), so the crossing is spent, held in and snapshotted like a `CROSS`, and a mode turned off from there on no longer stops it. Before the line, a mode turned off or a runway made active stops it at the bar.

A follower held at a bar is released by `HoldingShortPhase.CrossesByAutoCross`, whether its taxi route holds the bar or not: once the lead is ahead, the way across is prepared as a `CROSS` does (`PrepareOnwardAfterCrossingRelease`). With no way across it stays held and a warning is logged. Only a crossing bar is released (`CrossingBarRunway`), never an explicit hold short, a departure bar or a route-incomplete hold.

`SimulationWorld.ApplyAutoCrossToActiveTaxiRoutes` leaves such a hold alone; its `ReleaseIfAutoCrossed` is for aircraft with no follow armed.

**A runway `HS` to a follower** is kept on the aircraft, in `AircraftGroundOps.RunwayHoldShorts`, never by the follow: every reader asks the aircraft, and auto-cross never crosses a runway in it. It therefore stands through a HOLD, a GIVEWAY, a lead that is gone, a `FOLLOWG` of the same lead and a snapshot.

Whether the aircraft's way on the ground is a follow's has one home too, `AircraftGroundOps.IsOnFollowWay`: set as a `FOLLOWG` is accepted, under way or armed behind a hold (`StartFollowWay`), and kept through a HOLD, a GIVEWAY, a `CROSS`, a `RES`, a lead that is gone and a snapshot, each of which may replace the follow's phase and leave a taxi route behind. It ends with the list (`EndFollowWay`).

An `HS` to a follower or to a queued follow adds to it (`FollowingPhase.HoldShortOfRunway`). Each entry (`RunwayHoldShort`) remembers the lead it was given under, none while the aircraft followed nobody or a `HOLD` had broken its follow off.

Given to an aircraft held at that runway's bar with a crossing of it not used yet, typed by hand or auto-cross's, the `HS` takes the crossing back (`GroundCommandHandler.HoldFollowShortOf`, `HoldingShortPhase.WithdrawCrossing`): a queued `CrossingRunwayPhase` goes, the follow is right behind the hold again and the hold waits for a new clearance. Until the crossing begins, whether the aircraft has entered the runway is judged by where it stands (`WaitsToCross`).

A `FOLLOWG` (`GroundCommandHandler.HandRunwayHoldShortsTo`) ends the entries of another lead, adds the uncleared runway hold shorts of the taxi route and the one of the exit instruction (`TakeInRunwayHoldShorts`), since the follow drives neither, and puts its own lead on all that are left. Its answer names those it ended (`FollowGround`).

The copy of an ended one on the taxi route, or at the bar held at, becomes an ordinary crossing bar, still uncleared, so no later `FOLLOWG` reads it back (`EndRunwayHoldShort`).

An accepted `CROSS` or `RES` naming the runway lifts it, with the copies on the stale taxi route and the exit instruction, so a later `FOLLOWG` does not read one back (`GroundCommandHandler.LiftCrossedRunwayHoldShorts`; on the rollout and in the exit the exit's own copy goes as the crossing is used, `PhaseList.SpendPreClearedCrossing`). Auto-cross committing a crossing (`ClearToCross`) lifts nothing.

A new taxi clearance, a push, parking, a line-up or takeoff clearance as it is applied, the takeoff, leaving the ground and a warp drop the whole list (`AircraftGroundOps.EndFollowWay`). A `CROSS` from a taxiway hold short taxis on along that taxiway but is no new taxi clearance, so it drops nothing. Under a taxi route it does nothing: the route has its own holds. AI Ground gives no crossing at such a bar (`TaxiRouteProgress.NextUnclearedCrossing`).

One rule (`GroundCommandHandler.RunwayHoldShortRefusal`) judges an `HS` of a runway to a follower, typed, chained behind a `FOLLOWG`, or carried in `RES` or `CROSS`, the follow under way or queued behind a hold or a crossing.

It is taken for any runway of the airport, whether or not the way known at that moment meets it, and refused only for one the airport does not have and one the aircraft has entered. A taxiway or spot is still judged on the routes.

The same rule takes an `HS` of a runway, typed or carried, to an aircraft that follows nobody now but whose way is still a follow's (`IsOnFollowWay`), for the next `FOLLOWG` (`TryHoldShortForTheNextFollow`, `KeepCarriedForTheNextFollow`), whatever its phase and whatever taxi route it has. One carried in a `CROSS` or `RES` that is itself refused is not taken.

Where its taxi route reaches the runway the bar is armed there as well: with its lead gone the aircraft goes back to driving an unfinished taxi route. A typed `HS` of a runway to an aircraft that never followed is taken by the rule too while it rests with no taxi route, at a bar or in a stationary hold; on a taxi route of its own it is answered on that route.

A `CROSS` chained behind `FOLLOWG` whose runways are all covered is folded away as the follow starts, except one of the follower's or its lead's departure runway. A bare one is for the bar held at or the next runway on the way (`GroundCommandHandler.NextRunwayOnFollow`), and clears that one when it is not covered. A runway `HS` goes into the aircraft's list, also past a `CROSS` of another runway that stays queued.

One predicate (`CommandDispatcher.TakeChained`, `FollowChain.Judge`) takes the blocks behind the `FOLLOWG`, still in the compound (`TakeBehindFollow`) or queued already when the `FOLLOWG` fires (`TakeQueuedBehindFollow`), where the answers to what it took join the terminal's line for the `FOLLOWG`. One that fires as its turn comes, with no condition, gets such a line only when it took something or ended a hold short (`WithWhatTheFollowTook`). Steps chained behind a `CROSS` taken wait for the crossing.

Only a condition the user typed ends that chain. The `AfterRunwayCrossing` wait the dispatcher puts behind a `CROSS` does not: once a `FOLLOWG` that had it fires, the blocks left behind it wait for what the same chain typed then would (`RenewCrossingWaits`).

`CROSS {rwy}` to a follower that is moving, or held at a bar of another runway, pre-clears a runway on its route (`FollowingPhase.ClearToCross`), so the follow does not stop at that runway's bars. The clearance is spent per runway: `BeenOnClearedRunways` notes each cleared runway the follower has been on, and the first tick it is clear of that runway only that runway drops from `CrossingClearedRunways`; the others stay cleared.

A runway pre-cleared beyond a bar the clearance does not cover survives the hold taken at that bar (the follow queued behind the hold carries `PreClearedRunways`); a runway already crossed is not carried on.

A `CROSS` or `RES CROSS` naming any runway off the follower's route, other than the one it holds short of, is refused as a whole: nothing is applied, and the follower stays held and keeps its follow. The pilot says it once (`PilotResponder.BuildUnableRunwayNotOnRoute`, [phraseology](../pilot-phraseology.md)).

**`HOLD` breaks off the follow.** `HOLD` to a following aircraft ends the follow (`FollowingPhase.BreakOff`, snapshotted as `BrokenOff`): a moving follower brakes to rest at its taxi brake rate and then holds in position, as a lost lead does; a piston or helicopter on a runway keeps the 4.5 kt/s hold brake rate (`CrossingRunwayPhase.PinHeldSpeed`, an owner ruling).

Inside the holding-position markings of a runway its follow is cleared across (`FollowingPhase.CrossingToFinish`), the hold becomes a held crossing: a later `RES` finishes it, the aircraft braking at the taxi rate to rest, then holding in position.

The crossing makes its best effort to clear the crossed runway, but its nose never passes another runway's hold bar, cleared or not: it stops at the nearest of the route's binding stop, the nose at the next other runway's bar (`CrossingRunwayPhase.EndingAtRestStopFt`) and half its length plus `RunwayTailClearance.MarginFt` (10 ft) past the far bar.

A crossing already built when the `HOLD` flags it (`CrossingRunwayPhase.EndAtRest(PhaseContext)`) re-plans at once as a restore would (a crossing restored but not yet ticked is built first; a failed re-plan keeps the old slice and logs a Warning; an aircraft already past the new slice end only brakes), and it stops the nose `GroundNavigator.SetBackStopMarginFt` (2 ft) short of another runway's bar.

The hold it hands over to records where the aircraft rests (`HoldingInPositionPhase.AfterFollowBreakOff(heldShortOfRunway, tailInsideRunway, notClearReportPositions)`): `TailInsideRunway` is the crossed runway's spoken end (`RunwayCrossingEnd.Spoken`: its active end, else the nearest), set when the tail is not clear; `HeldShortOfRunway` is the other runway, set only when the nose rests short of its bar line, judged by `ClearRunwayPhase.IsNosePastBar` with `NosePastBarSlackFt` (3.82 ft), as `CLRWY` does, so a nose past the line is held short of nothing.

The tail is judged against the far bar's painted marking by its depth past it (`CrossingRunwayPhase.IsNotClearOfFarMarking`, `TailInsideFarMarking`, `RunwayHoldBars.DepthPastMarkingFt`), the same measure the occupancy side uses, so an offset crossing (KCOS A2 to C2) reads right; a tail not yet across the centreline to the far bar's side is inside. Only when the target is not a bar of the crossed runway, or the runway cannot be resolved, does it fall back to the line through the far bar square to the near-bar to far-bar bearing. This also sets the break-off hold's `TailInsideRunway`.

A tail still inside makes the pilot say "holding short of runway {other} at {taxiway}, not clear of runway {crossed}" or, with no held-short runway, "Holding position, not clear of runway {crossed}" (runway ends named by their active end, else the nearest), routed to whoever the pilot is tuned to (`PilotResponder.RouteByTunedPosition`: spoken for the student's frequency or an AI-staffed position, else an instructor-only terminal warning), and the aircraft is an occupant of the crossed runway ([runway-fouling](../runway-fouling.md)).

A follower broken off that rests with its tail inside a runway holds the same way, with no held-short runway. `CrossingRunwayPhaseDto.HeldShortBarNodeId` is snapshotted so a restore plans with the stored bar, and logs a Warning and plans with none when the bar is not in the layout. At SFO on F (1L then 1R) a B763 ends clear of both runways; a B744 stops with its nose 1.18 ft short of 1R's bar and its tail about 46 ft onto 1L.

An uncleared or explicit hold short of the next runway always binds. `RES` is refused "unable, request taxi instructions" (`GroundCommandHandler.HasNothingToResume`) only where the hold in position is a break-off's (`HoldingInPositionPhase.EndsBrokenOffFollow`, snapshotted without a schema bump) and nothing follows it, or at a non-departure hold short, not cleared across, whose only successor is that hold; the hub carries it as `ResumeTaxiRefused` (`RefusesResumeTaxi`).

At a departure-runway bar the hold short's own refusal stands ("issue CTO or LUAW"). A lead-gone stop is not a break-off: `RES` there gives "Resume taxi" when held and "Aircraft is not held" otherwise, as it does at the end of a finished `TAXI`. The refusal never resumes the follow; only a new `FOLLOWG` or `TAXI` moves the aircraft on.

At a bar with the follow armed behind the hold, or mid-crossing with a follow queued behind it, `HOLD` drops the armed follow and everything after it and keeps the hold or crossing it is in; the kept chain ends with `HoldingInPosition`, and a crossing in it ends at rest, tail clear. The reply stays "Hold position (while following)".

**Give way at the merge.** A plan with a route to the merge whose merge lies ahead of the lead, or whose lead's tail is not yet past it, installs the follow giving way (`IsGivingWay`).

While it gives way, the follower brakes onto the stop `GroundConflictDetector.GiveWayStop` places short of the lead's track through the merge (the lead's edge into the merge and its first edge out), as a `GIVEWAY` places its stop. The braking is routine when the taxi rate makes the stop, firm when only the max-effort rate does, else a firm stop where it is.

The give-way ends once the follower is past the merge (its route index at `MergeSegmentIndex` or beyond), or the lead's tail is past the merge with the gap at least the stop gap; the follower then falls in behind. A follower that joins behind the lead on the lead's own edge has no route to the merge and never gives way.

A route that merges head-on with the lead's therefore stops the follower short of the merge to wait for the lead to pass, because the planner never routes it down the lead's path (rule 4).

At a cleared runway bar the same wait is taken by the hold (`WaitsAtBarForLead`: the merge ahead of the lead, or the follower would give way there, and after that until the gap is at least the stop gap), except where the follower fits between the runway's far hold line and its give-way stop (`RoomBeyondFarBarFt`): it crosses and waits beyond the far line, else at the near bar.

The pilot reports that wait with "holding short of runway {rwy}, waiting for the traffic to pass" and an RPO warning ([phraseology](../pilot-phraseology.md)) only for a real wait for traffic to pass (`FollowingPhase.IsWaitForTrafficToPass`): the merge ahead of the lead, or the lead moving below 1 kt (`LeadMovingKts`). `HoldingShortPhase` re-judges that once per second while it waits and says it at most once per wait.

The short wait for a lead moving away to clear its tail past the merge is silent.

**The gap.** The gap is nose to tail along the path (`FollowRoutePlanner.AlongPathGapFt`), or the straight-line nose-to-tail distance (`FollowingPhase.NoseToTailFt`) when the lead or the follower is not on the path. `FollowGap.StopGapFt` and `FollowGap.CloseFollowBandFt` key the stop gap and the close-follow band by both aircraft.

The gap's speed is zero at the stop gap (with 1 ft of settle), else the brake curve `v = sqrt(2·a·d)` to the stop gap at the taxi decel rate, read where this tick's travel leaves the follower, and no faster than taxi speed.

Inside the close-follow band behind a lead moving away from the follower, it is no slower than the lead, with a 5 kt walking-pace floor to close up; a lead backing or coming toward the follower opens no gap, so its speed is not matched.

**Speed.** The published speed is the lowest of the navigator's (taxi speed, corner and route-end limits), the gap's, the give-way stop's, the route end's (behind a lead at rest) and the runway bar's braking curve, with the highest brake rate any cap below the ground speed needs (`ApplyCap`). The speed `ApplyCap` lowers is first held to the ground conflict detector's `Ground.SpeedLimit`, so a cap never publishes a speed above the detector's limit.

A target left empty reads as the speed the follower holds, never as a stop: physics clears a target once the aircraft reaches it, and the navigator publishes none on the physics sub-tick it arrives at a node, so a follower keeps its speed across every node arrival.

A `GIVEWAY` on the follower keeps the navigator ticking and pins the speed to zero after it, as the [hold contract](#in-the-phase--tick-system) says; `HOLD` breaks the follow off instead ([hold-shorts](#followg-driving-the-follow-route)).

**No plan.** With no plan the follower holds in position (it brakes to a stop where it is), never steering straight at the lead. With no layout, a `WaitForLead` plan, or an empty `Joinable` plan (no route to the merge and no lead path from it), it plans again each tick. A `NoPath` or `FollowerAhead` plan at runtime makes the follow unjoinable (`IsUnjoinable`), logged as the route lost: it holds for good, planning no more, until a new command replaces it.

The first `NoPath` that makes it unjoinable also has the pilot say so once (`PilotResponder.BuildUnableNoRouteToFollow`, to a solo student on ground or tower, else the RPO's terminal naming the lead), and so does the first `FollowerAhead` of a re-plan after the lead's re-route, and the first hold standing on the lead's route ahead of it (`SayUnableToFollowOnce`).

A first plan's `FollowerAhead`, or a re-plan whose route starts behind the follower, says nothing. The latch is snapshotted, so a restored follow does not say it again.

**The clearing route.** The follower never holds on a runway or inside its hold line (AIM 4-3-21). With no follow route to drive while its nose, centre or tail is on a runway's pavement or nearer the runway's centreline than the nearest of its bars on that side, it drives a clearing route instead (`StartClearingRoute`, once per runway until a follow route is installed again). A follower off the pavement facing the runway gets no clearing route: it logs a warning and holds.

The clearing route runs from where the follower stands (from a follow route's start, `FollowRoutePlanner.StartOf` without the ahead check, a fillet arc it stands partway round included) by the auto route to the nearest of the runway's bars ahead, skipping an exit another aircraft stands in at rest unless every one is, then on past the bar by the aircraft's length plus the longer of 50 ft and its stopping distance from taxi speed at the taxi brake rate (`ClearingNeedFt`).

Past the bar it takes the straightest continuation that leads no nearer the runway and onto no other runway, on through any junction short of that length, stopping only where the pavement ends. A route that enters another runway, or that brings a follower that started off the pavement nearer this runway, is passed over for the next nearest bar.

A clearing route never reaches past another runway's bar. Between close parallels a long aircraft can therefore run out of route before its tail clears: at SFO a B744 clearing 01R/19L on V stops 70 ft past the bar node, short of 01L/19R's bar, with its tail 45 ft inside 01R/19L's hold line, and the "clearing route ran out" warning tells the instructor it needs a crossing of the next runway. A B738 at the same crossing clears with 8 ft to spare.

On the clearing route the follower keeps the gap to the nearest aircraft ahead on it, the lead or any other.

Once its tail and both wingtips are past the bar's hold line (`IsClearPastBar`; the tail alone for a type with no wingspan in the FAA aircraft data), it brakes to rest at the taxi rate while the navigator keeps steering along the clearing route, so the braking roll stays on the centreline through any bend or fillet (7110.65 3-10-9.b NOTE 1; AIM 4-3-21.b).

At rest the clearing ends and the follower is checked again, so one inside a second, intersecting runway's hold line clears that one too. A clearing route that runs out first logs a warning and holds, saying once that it is not clear of the runway it was clearing: "holding short of runway {next}" when the route's last node has a refused edge entering another runway (`RunwayAheadAtTheHold`, `SayHoldingShortNotClear`; `BuildHoldingShortNotClear`), else "holding position" (`BuildHoldingPositionNotClear`). That hold is latched as held short, which silences the lost-traffic call until a new clearing route or a re-installed follow route clears the latch.

While it brakes along the clearing route past the bar, still rolling and inside no runway's hold line, a follow that is not unjoinable plans again each tick (`ResumeFollowFromBrakingRoll`; whether it is past the bar is read from where it stands, so a restore does the same, and a bar or runway the layout cannot resolve counts as not past). One still inside a second runway's hold line brakes on to rest and clears that runway first. A `Joinable` plan with a route to drive ends the clearing and is installed in that tick, so the follower takes up following without stopping first; its runway-bar stops still apply. Any other plan leaves it braking, to plan again at rest.

**The lead gone.** When the lead is deleted or no longer on the ground, the follow drops its follow route and drives the clearing route if it is inside a runway's hold line.

A follower that takes the lead's latched departure bar (`TakesLeadDepartureBar`) does not lose the lead when it rolls (`TakeoffPhase`, only for that follower) or is airborne: it taxis on to the bar (`TaxiOnToLeadDepartureBar`), by its own follow route if that still runs through the bar, else along the lead's driven route up to the bar, else an auto route to it with the runway-entry guards (`RefuseRunwayEntry`), and holds there as a departure hold. A lead seen departing (`LeadSeenDeparting`) counts as departed even when it is deleted later; one deleted on the ground without that keeps the lost-traffic behaviour below. The taxi-on is skipped while the follower brakes along a lost route, drives a clearing route, or has an assigned route left.

On a taxiway (inside no runway's hold line, no runway cleared since its last follow route) with an assigned route not yet driven to its end, a `TaxiingPhase` takes over at once on the rest of that route (`ResumeAssignedRoute`).

`FOLLOWG` leaves the assigned route's current segment where the taxi was given, so the route is re-anchored first: the auto route from where the follower stands (`FollowRoutePlanner.RouteOnto`, from `StartOf`, starting back along the edge under the aircraft only where that move does not leave back across its heading: `BackAlongEdgeUnder`) onto the nearest node of the route's remaining segments, then the route on from there.

The resumed route keeps its hold-short points, and their exit passes are judged again (`TaxiRoute.StampExitPasses`).

The hand-over is refused when the way back crosses a runway hold line, which the assigned route holds no stop for: any bar `HoldShortAnnotator.AddImplicitRunwayHoldShorts` marks on it (arriving at a bar of the assigned route is not crossing), the bar it starts at when it goes on to another bar of that runway, or any node it reaches along a runway centreline edge or on a runway's pavement, so a layout with no bar is covered too (`RunwayEntries`; 7110.65 3-7-2.c/d). The follow becomes unjoinable. When the refusal is the way back entering a runway (`RefuseLeadInAcrossRunway`) the pilot says once that it lost the traffic and holds (`SayLostTrafficHolding`, `BuildLostTrafficHolding`), and says nothing when no assigned route is left to lose, or when it has already said it cannot follow; when a live lead has no route to its path it says once that it cannot follow and asks for taxi instructions (`BuildUnableNoRouteToFollow`). A follower made unjoinable for another reason — a route lost to a backward start, or a first plan ahead of its lead — has said nothing, so it still says the lost-traffic line once its lead is gone. A way back that crosses no bar, such as KOAK's B A C B around 28R's end, is taken. An unjoinable follow never resumes its assigned route on its own.

Otherwise it brakes to a stop where it is, and at rest completes into a `HoldingInPositionPhase`.

**Snapshot.** The follow route, merge index, `LeadEdgeIntoMerge`, give-way, unjoinable and braking-along-a-lost-route flags, the cached lead-wait verdicts (`LeadWaitVerdicts`, `LeadWaitSecond`), the lead's departure bar (`LeadDepartureBarNodeId`, `LeadDepartureRunwayEnd`) and `LeadSeenDeparting`, the clearing route and its bar, the navigator's state, and a hold's `WaitingForLead` / `SaidWaitForLead` / `SaidNoWayAcross` round-trip ([`../snapshots-and-replay.md`](../snapshots-and-replay.md)); a restore without a follow route plans afresh on the next tick.

---

## Key design decisions

### Analog playback over compiled primitives ("Design B")

The class summary on `GroundNavigator` (`GroundNavigator.cs`) calls this "Design B closed-form playback over `PathPrimitive`s". The aircraft does not snap to nodes. Each route segment compiles into exactly one immutable `PathPrimitive` (`PathPrimitive.cs`):

- **`PathPrimitiveStraight`** — a line from `From` to `To` at `BearingDeg`. Followed by pure-pursuit steering (below); physics advances position.
- **`PathPrimitiveBezier`** — the `GroundArc` fillet played back as its **actual cubic Bézier** (the curve the renderer paints as the centerline), built by `PathPrimitiveBuilder.FromSegment`/`BuildBezier` (`PathPrimitiveBuilder.cs:43`/`:80`).

  `GroundNavigator.TickBezier` (`GroundNavigator.Tick.cs`) advances the curve parameter by arc-length each tick (`Δt = v·dt / |B'(t)|`, via `CubicBezier.DerivativeMagnitudeFt`) and writes position from `Evaluate(t)` and heading from `TangentBearing(t)` — satisfying I2 (both are pure functions of the one scalar `_bezierT`). Why the Bézier: `MinRadiusOfCurvatureFt` is the Bézier's *tightest* (apex) curvature, not the radius that connects its endpoints.

  For a wide sweeping fillet the apex is far tighter than the endpoint-connecting radius, so reinterpreting it as a single circle undershoots the corner's exit node (the OAK 28R→G corner: a 72 ft circle for endpoints 153 ft apart finished 56 ft short; a systemic scan found ~30–40 % of all OAK/SFO/FLL fillet traversals would undershoot >5 ft).

  Playing the real Bézier ends *exactly* on the to-node (its `P3`), so the next segment starts on-centerline instead of tripping the re-acquire speed gate into a crawl. The traversal-orientation (forward vs reversed) is baked into the stored curve at build time. Guarded by `GroundArcBezierPlaybackGuardTests` (every arc on OAK/SFO/FLL ends within 2 ft of its node).
- **`PathPrimitiveSlowTurn`** — geometrically identical to an arc circle, but the radius is the adaptive corner radius (the comfortable main-gear radius for a free-space aim, down to the tight-turn floor) and the arc is entered no faster than `CategoryPerformance.ArcSpeedForRadiusKts` for its radius (the lower of the yaw-rate limit `ω·r` and the lateral-acceleration limit `√(0.13 g·r)`, with no `SlowTurnSpeedKts` floor), or flown at `TurnAboutSpeedKts` for the arcs of a turn about on a taxiway ([below](#entry-alignment-threshold)). Used for entry-alignment tight turns and tight programmatic pivots. Kept as a true-circle primitive — it is synthesised programmatically, not derived from a painted `GroundArc`.

**Invariant I2 (the reason arcs are closed-form):** during an arc primitive, *both* position and heading are pure functions of a single scalar — the aircraft's compass bearing from the arc centre (for Bézier: curve parameter `_bezierT`; for slow-turn: bearing `_arcBearingFromCenterDeg`). They advance together each tick and therefore **cannot drift apart**.

The class summary states this directly: the feedback-saturation "knife-edge" that dogged the older Bezier-waypoint approach cannot occur here by construction. This is why `TickBezier` / `TickSlowTurn` write `ctx.Aircraft.Position` and `TrueHeading` *directly* rather than steering toward a moving waypoint.

**Invariant I7 (no pivot-in-place):** arc and slow-turn ticks refuse to advance the integrator below `ArcSpeedFloorKts = 0.1` kt (`GroundNavigator.cs`). A stationary aircraft can't rotate on the spot; it must first roll forward. The navigator sets the speed target and bails, letting physics re-accelerate, then resumes the sweep.

**Invariant I8 (no teleport):** an arc primitive may never write the aircraft farther than it drove.

Closed-form playback has an implicit precondition — the aircraft is *on* the curve when the primitive starts — and nothing upstream guaranteed it: a fillet entered a few feet off-centerline, a route whose first segment was an arc the aircraft was not standing on (the OAK gate-15 report: ~100 ft), or a snapshot without saved playback restored mid-arc (`_bezierT` reset to 0 and the first tick rewound the aircraft to the arc's entry node) all applied the whole offset in one sub-tick.

Three rules now hold it:
- **Entry state is captured on the primitive's first tick, from the live position** (`_arcEntryPending`). A Bézier entered off its start point resumes from `CubicBezier.ClosestT(position)` with the arc length up to that `t` as its progress baseline (`CubicBezier.ArcLengthToNm`), so a mid-arc restore continues from where the aircraft stands.

  A segment that is such a Bézier, with the aircraft more than `AirportGroundLayout.AtNodeToleranceFt` from its start (the start-point test `ResumeBezierFromPosition` shares, `FromCurveStartFt`) and within `TaxiEdgeLocator.OnTaxiwayMaxOffsetFt` of the curve at a point strictly between its ends, on any segment of the route (a follow route started or spliced partway round a fillet, a restore from a snapshot without saved curve progress, a resume after a set-back hold), also has `SetupSegment` read the entry-alignment check against the curve's tangent at that closest point (`MidCurveEntryBearing`) rather than the curve's departure bearing, so it lays no entry-alignment turn for a heading it already holds.

  The capture waits for the first tick rather than happening at install because phases run *before* physics: the position at install time is one physics step (along the old heading) behind the position the first arc write is compared against.
- **An along-track shortfall is driven, a cross-track residual is bled off — neither is jumped.**

  If the aircraft is still short of the curve's start point along the entry tangent (the projection clamps to `t = 0`), that distance is a *lead-in* (`_bezierLeadInRemainingFt`).

  The primitive advances along the tangent until it is consumed and only then starts the curve, so the arc's arc length is honoured and the aircraft never gains ground it did not drive (an SFO background aircraft handed off 17 ft short of a fillet was "catching up" at 1.3× its ground speed while a pure blend absorbed the gap).

  The remaining cross-track offset is scaled by `max(0, 1 − travelledSinceEntry / blendFt)` and added to the curve point, where `blendFt = min(max(ArcEntryBlendFt, offset / tan MaxBlendTrackDeg), remaining arc length)` (50 ft ≈ 2× a jet's main-gear turn radius; 5°).

  The rate cap keeps the implied track within 5° of the written heading, since a ground vehicle cannot sideslip (aviation review note: a 10 ft offset bled off over 50 ft is an 11° track/heading divergence). The arc-length bound keeps the fillet's end-on-its-node guarantee (the next segment must start on-centerline), so on a short arc the track cap yields — 12 ft over the 87 ft OAK 763→762 fillet is 7.8°.

  Heading stays the curve tangent. An offset beyond `MaxArcEntryOffsetFt` is refused at capture with its own message rather than blended — that is a route that started an arc the aircraft was nowhere near. I2 still holds: position is a pure function of progress plus a constant captured once.
- **`GroundNavigator.ThrowOnTeleport`** (set by the test module initializer like `ThrowOnOrbit`): after every direct position write, `CheckNoTeleport` compares the distance moved against the arc length advanced plus `TeleportToleranceFt` (2 ft) and throws in tests / logs an error in the shipping app.

  The blend rate is offset/50 per foot travelled, so an entry offset above ~2 ft × 50 / (v·dt) still trips the guard — deliberately: a route that starts an arc that far from the aircraft is a routing defect (`TaxiApproachLeg` owns bridging it), and the guard surfaces it rather than smoothing it away. Its first run found three pre-existing sites in 10,000 tests (SFO fillet entries one physics step off; an OAK `TAXI G` issued on 28R, 314 ft short of the exit fillet).
- **Corollary: on a short arc the blend outruns the aircraft.** Because `blendFt` is capped at the remaining arc length, an entry offset is bled off over whatever arc is left, so the surplus written per sub-tick is `offset × ds / remaining` on top of the `ds` driven: 27 ft over 20 ft of arc at 3 kt is ≈ 2 ft a sub-tick, the whole of `TeleportToleranceFt`.

  The signature in the log is a `[Nav] Bezier entry: … (aircraft N ft from the curve start)` line with N larger than the arc's own length — the aircraft was handed a curve it is nowhere near the start of, which is a hand-over defect upstream (the node-aimed fillet case above), not something the blend should absorb.

### Pure-pursuit steering on straights

`GroundNavigator.TickStraight` does **not** steer at the target node directly. It steers toward a look-ahead point projected forward along the *segment line* from the aircraft's foot-of-perpendicular. This makes convergence onto the line first-class: an aircraft that spawned slightly off a taxiway, or got nudged by a prior corner, re-acquires the line rather than cutting diagonally across terrain.

Look-ahead distance is `max(2 × speed × dt, 1.5 × cross-track offset)` clamped to `[floor, LookAheadCapFt = 50]` (`GroundNavigator.LookAheadFt(category, aircraftType, reachFt)`), where the floor is the type's main-gear turn radius (`CategoryPerformance.MainGearTurnRadiusFt(cat, aircraftType)`: the category's 25 ft jet / 18 turboprop / 15 piston / 10 helicopter, raised for a long-wheelbase type). The floor wins over the cap: an A346 looks ahead ~50.3 ft.

Pure pursuit commands curvature `2·sin α / L`; a look-ahead shorter than the gear's own minimum radius asks for more curvature than the nose wheel can deliver, so a few feet of offset left by a corner became a ~20° steer and the nose hunted across the line (the post-corner wiggle in the S2-OAK-2 bundle). The floor also stops the look-ahead point collapsing onto the aircraft when nearly stationary; the cap stops it anticipating the next turn too aggressively on long straights.

**Under `TurnModel.Ramp` physics steers the straight.** For every category but a helicopter (`RampSteers`), the straight steer, the end-of-segment nudges toward the next bearing and a reversal's end-of-arc heading are published as `Targets.TargetTrueHeading` (`SteerToward`, `Nudge`), and `FlightPhysics.UpdateGroundSteering` ramps the yaw rate toward it ([flight-physics.md](../flight-physics.md), "Ground steering under `Ramp`"); under `Instant`, and for a helicopter, the navigator writes the heading itself at the v/R rate as before. Three things follow. The look-ahead rises to at least the ramp lag, the distance flown while the nose wheel ramps to full rate (`RampLagFt`: speed × `GroundSteerRampSeconds`), and the cap rises with it (`StraightLookAheadFt`); aimed nearer, pure pursuit commands each correction after the nose can follow and limit-cycles across the line. In the last look-ahead window (`FinalWindowSteerDeg`), a stop target holds the segment bearing, and a pass-through node is steered past: the aim is a point walked along the route for the look-ahead's leftover reach beyond the node (`PastNodeSteerDeg`, `PointAlongRoute`), so the look-ahead keeps its length across the node instead of swinging toward 90 deg off the line as the node comes abeam. The walk follows later straights and fillet arcs (`GroundArc.PointAtFt`), stops at an uncleared bar's painted stop and at the route end, and is cut before the first corner over `EntryAlignmentThresholdDeg` (45 deg), that corner measured from the line actually flown, since entry alignment turns it. The legs are built in `BuildSpeedConstraints` (up to 300 ft ahead) and rebuilt by every `SetupSegment`, never snapshotted (`BuildRouteWalkLegs`). With no legs the final-window steer is the bearing to the node. `ReleaseHeadingHold` no longer clears the target at a straight's set-up: it holds the aircraft's own heading (so physics bleeds the yaw rate it carries) unless a nudge published the next bearing that tick. A closed-form arc or slow turn that writes the pose records the yaw rate it turned at into `AppliedTurnRateDegPerSec` (`RecordClosedFormYawRate`, not on the primitive's entry tick, capped at the steer ceiling), so the straight after it starts from that rate. The rate is also capped at what the nose wheel can still unwind before the arc ends, `alpha` (`GroundTurnRate` over `GroundSteerRampSeconds`) times the arc's remaining seconds (the Bezier's remaining length or the circular arc's remaining sweep over the speed; zero at the end), so a finished arc hands the straight a centred nose wheel instead of a rate that swings it past the line; an arc left part-way still hands its rate.

A **pre-turn blend** blends the steer bearing toward the next segment's departure bearing over the last ≈ 50 ft of a straight, scaled by turn angle — full blend at ≤ 30°, ramping linearly to zero by 90° (`1 - (turnAngle-30)/60`), so sharp turns get little or no blend (those are handled by entry alignment instead). `PreTurnBlendSteerDeg` owns it. On a chord chain (`OnChordChain`) it aims at the first real corner past collinear splits (`PreTurnCorner`, the walk stopping before an uncleared hold-short bar, where there is no blend), over a window of `min(0.008 nm, ground speed × 2.0 s)` (`PreTurnBlendSeconds`, tuned on KSFO B1's S-bend), and stands down at a stop target. The `[Nav] TickStraight` log field `preTurnBlendDeg` is the signed change the blend made to the steer.

**Re-acquire speed.** While the establish-straight gate is armed and the aircraft is more than `ReacquireOffsetFt` (4 ft) from the segment's line, `TickStraight` holds it to `ReacquireSpeedKts` (5 kt) so it converges before speeding up; this is what the from-rest stand-exit pivot, which finishes off the outgoing centreline, relies on. `SetupSegment` decides the arming once per straight (`ReacquireGateArms`): armed when the aircraft reached the straight through a pivot or sharp corner (the turn at its from-node at or above `EntryAlignmentThresholdDeg`, or an entry-alignment turn built onto it) or starts it at or below `ReacquireSpeedKts` (a start from rest). A gentle node taken at speed and a rollout exit at speed never arm it. A mid-segment re-plan, a restore and the aimed-line rebuild keep the decision made, and the gate disarms for good once the aircraft is within `ReacquireOffsetFt` of the line. The offset is measured against the segment's **unclamped** line (`OffsetFromSegmentLineFt`), not the clamped foot of perpendicular: an early arrival at a node (the loose `NodeArrivalThresholdNm` window, ~91 ft) where the next segment continues on the same line leaves the aircraft on that line, only short of its start, and the clamped measure read that as up to ~90 ft off and dropped a 20 kt taxi to a crawl. The look-ahead above still scales with the clamped offset, which short of a segment's start only stretches it along the same line (bounded by `LookAheadCapFt`). An early arrival at a gentle bend that is not a lone bend's arc (below) still reads `d·sin δ` off the next line, but the gate is not armed there, so the offset is steered out at taxi speed rather than crawled out at 5 kt. A flown lone bend is arrived at near its apex, so it leaves no such offset.

### Entry-alignment threshold

When a new segment begins with the aircraft heading far off the segment's first tangent, `GroundNavigator.SetupSegment` builds a `PathPrimitiveSlowTurn` from the aircraft's current pose to the segment's start direction, stashes the real primitive in `_pendingSegmentPrimitive`, and plays the alignment arc first. The aircraft rolls forward at the arc's `ArcSpeedForRadiusKts` while rotating through real arc geometry — no in-place pivot, no heading snap.

A turn about on a taxiway rolls slower, at its own pivot speed (below).

Decided, not built yet: a back-taxi leg, the roll along a runway against its landing direction, is capped at about 15 kt, and the turn about at its end runs at walking pace: the aircraft is on an active runway with no room to hurry, and a back-taxi is a slow, deliberate movement, not a normal taxi leg.

One gate: **heading delta > `GroundNavigator.EntryAlignmentThresholdDeg` = 45°**, lowered to 20° at an unfilleted straight→straight kink (issue #213). It fires regardless of segment length — a bend tighter than the main-gear turn radius cannot be tracked by pure pursuit at any allowed speed (the orbit radius `v/ω` exceeds the short-segment scale even at the slow-turn floor), so it must be rounded.

Normal fillet-smoothed corners stay below the threshold by construction; only wrong-way starts, post-pushback U-turns, and mid-route corners where pure-pursuit diverges produce deltas this large.

Entry alignment is the **safety net** for the pure-pursuit divergence at low speed: when the look-ahead point shifts faster than the aircraft can turn, it orbits. Any segment whose start delta exceeds the threshold gets a slow-turn regardless of route position.

**A reversal picks the side that unwinds into the route's next turn.** An entry sharper than `ReversalEntryThresholdDeg` = 135° is not a corner at all: `GeometricAdmissibility` hard-rejects any *junction* over the per-category limit (135° for a jet), so only the pathfinder's first-edge exemption — which lets a route leave from wherever the aircraft happens to stand — can produce one.

The aircraft is turning around, both sides reach the same tangent, and at exactly 180° the short way is a floating-point coin flip.

Two TAXI starts for an aircraft mid-way along a straight taxi edge produce one by design: a **turn about on segment 0** ([pathfinder.md](./pathfinder.md#where-it-sits--entry-points), route-aware start), in one of two shapes (`TaxiRoute.TurnAboutShape`). A route planned from the edge's far end (`TaxiTurnAboutShape.FromFarEnd`) opens with the free-space leg back along the edge to that node when the approach-leg guards allow one. Without the leg, `TaxiingPhase` ends the turn about once the aircraft reaches that node, since segment 0 then runs on past it.

A route kept from the node ahead although it runs back over the edge (`TaxiTurnAboutShape.InPlace`) opens with the edge itself, driven backwards; any aircraft keeps it when the far end is no better. On a runway centreline the fit is judged against the runway's half-width (`TurnAboutFit.EvaluateAt`), not the taxiway one. A type whose gear does not fit a turn about (`TurnAboutFit`) takes it only as the last resort: a controller's TAXI to it is refused, and a scripted TAXI or `TAXIAUTO` takes the route ahead instead, turning about (in place included) only when the route ahead resolves nothing.

`TaxiApproachLeg` adds no leg to that in-place route, and its debug line `[ApproachLeg] no leg to node … the aircraft is past it, 0 ft abeam the line …` means this turn about in place, not a missing approach leg: the aircraft turns about where it stands, not at the junction ahead.

`ShouldReverseAgainstShortWay` therefore sweeps the arc **against** its short way when the route's next turn (`SignedTurnAfterEntry`: a fillet segment's own sweep, else the bend onto the next segment's departure bearing) runs the same sense *and* `2·|Δ| + |next| > 360` — the point where turning the other way and unwinding costs less than letting the two compound.

`PathPrimitiveBuilder.SlowTurnDirected` then sweeps the named direction however far round it is, where `SlowTurn` picks the short way for its caller. SFO spot 9, `TAXI A F 28L`: taxiway A is 180° behind the aircraft and the corner onto it is a further 90° right, so the short-way reversal made one continuous 270° clockwise sweep — net rotation +315° over the window, the "UAL58 did a loop before taxiing" report. Against the short way it is a left turnaround that the corner unwinds: net −45°.

**A reversal is aimed at a node too, and re-anchors the straight.** A half turn ends exactly one diameter *abeam* the outgoing centerline — a semicircle finishes on a line parallel to the one it aimed at, never on it — so the bearing aim leaves pure pursuit tens of degrees off the tangent, re-acquiring a line the aircraft has turned its back on.

A reversal onto a painted leg is therefore solved through `PathPrimitiveBuilder.SlowTurnToPointDirected` (the one-sided `SlowTurnToPoint`, since the tie-break has already ruled out the smaller-sweep side), and the straight that follows is re-anchored on the live position exactly as a free-space leg is (`_entryArcAimedAtNodeOffRealLeg` → `ReanchorFreeSpaceLine`).

Note the floor: an arc aimed at a node *behind* the aircraft must sweep **more** than a half turn to put its exit tangent through that node, approaching 180° only as the node recedes, and `AdaptiveCornerRadiusFt` clamps a 180° deflection to `TightTurnFloorRadiusFt`. SFO node 33 at ~81 ft off a 15 ft radius costs ~201°; that is geometry, not slack. Sub-threshold entries keep the bearing aim, whose exit the adaptive radius already fits to the outgoing leg.

**A reversal on a taxiway is a turn about within the taxiway's width.** `BuildEntryAlignmentArc` tries `BuildTaxiwayTurnAbout` first for any entry at or past `ReversalEntryThresholdDeg`, ahead of the painted-leg aim above and the free-space aim below.

`TurnAboutTaxiwayEdge` admits it only when the aircraft stands strictly inside a straight edge (`AirportGroundLayout.FindOccupiedTaxiEdge`: within `OnTaxiEdgeMaxOffsetFt` of its centreline with its foot inside the edge, so not at a node) and more than the turn radius from both of the edge's end nodes. The route must reverse back over that same edge: a leg from a virtual node, the route's first or a turn-about point, running to one of its end nodes, or the painted segment being the edge itself.

The edge must also be a turn-about taxiway (`IsTurnAboutTaxiway`: a named movement-area taxiway, not a ramp connector or a runway centreline, touching no parking or helipad node). Otherwise the comfortable-radius aims run: a mid-route reversal at a junction, where the aircraft arrives at the node or at a tangent point short of it, keeps rounding the corner at its corner speed, as do reversals on aprons, stand lead-ins and runways, and on a ramp lane where the room rule below fails (`TaxiwayTurnAboutJunctionTests`).

**A turn-about point is where a route runs out to open taxiway and comes straight back.** `TaxiRoute.IsTurnAboutPoint` is true for a virtual node whose way in starts at the node its way out ends at; nothing is stored, so a restored route has it too.

`PullClearLeg` builds the piece of route that has one: from a runway's exit bar out along the taxiway (`TailWalk.Append`) until every part of the aircraft is past the line, and back over the same nodes to the bar. `PullClearLeg.Compose` puts it between the approach to the bar and the route on over the runway. The bar is then an exit on the way out and an entry on the way back, so its hold binds only on the way back. No command builds such a route yet.

`TaxiingPhase.IsHoldShortCleared` answers false for the point, so the navigator plans a stop there and arrives at it exactly, as at a bar. Without that, the 180° corner would make the whole leg into it the arrival threshold. `ArriveAtNode` finds no hold there and sets up the way back, whose first leg starts at the virtual node, so `ReversalTaxiwayEdge` admits the turn about.

The aircraft reaches the point still rolling, so the turn's brake leg runs on past it. `PullClearLeg.RollPastFt` is the room kept for that: the point lies more than the turn radius plus that from the edge's node ahead, and at least that before the place where the nose would reach another runway's bar. It may also get there a little short, so `ShortArrivalFt` is kept behind the point besides the turn radius.

From the ordinary clear point (half the length plus `RunwayTailClearance.MarginFt`) the search steps on until there is that room and a dry run of the whole leg says the aircraft does it. `GroundNavigator.FlyPullClear` flies a throwaway aircraft, from the live one's pose and speed, with the taxi phase and the ground physics the engine runs, on a route of its own: out, about and back to the hold at the bar.

The place is taken only when the aircraft turns about there, its first arc starting within `RollPastFt` of the point, no part of it comes back inside the line once all of it was out, and it holds at the bar in time, its turn flown to the end and its nose toward the runway. With the bar cleared it must turn the same way round. Nothing live changes, and nothing is logged while a dry run is on (`InDryRun`, `SilentInDryRuns`).

The search passes the nodes where a junction's corner fillets leave the taxiway and ends at the junction itself (`IsJunction`: a node with a third straight edge, or one of another taxiway), or after `MaxPlacesFlown` places flown. The type then does not fit there. A helicopter never does: it turns about without the jog. Pins: `PullClearLegTests`, `PullClearExitTests`, `TaxiRouteTurnAboutPointTests`; every exit of six airports nightly in `PullClearSweepTests`.

**A reversal on a ramp lane turns about at the node when the room allows.** A same-edge reversal on a ramp taxilane (`RampLaneTurnAboutSite`: the route's previous segment arrived along the same straight edge, and it is a ramp taxilane per `RampLaneReposition.IsRampTaxilane`) is turned about with the turn-about solver (`SolveTurnAboutAt`) at the reversal node, facing on along the edge it arrived on, rather than the comfortable-radius arc. This is the turn a spot line-up from past the spot ends its run-out with ([pathfinder.md](./pathfinder.md), "From past the spot, the line-up turns about beyond it").

The room rule: the aircraft stands on the edge and its wingtip circle, the type's turn-about radius (`TurnAboutFit`) plus half-span, centred on the node, clears the nearest centreline of any other taxiway or taxilane (`RampLaneReposition.NearestOtherCentrelineFt`; a ramp is apron, so the type's design-group half-width does not apply). When it fails the comfortable-radius arc runs. The Debug line `[Nav] … reversal at ramp-lane node …` gives the room, the circle and the verdict.

The turn side is chosen by room (`ReversalTurnsRight`): the anti-loop guard (`ShouldReverseAgainstShortWay`) wins when it fires; else on a ramp-lane reversal the side whose point one turning radius out lies further from the nearest other centreline, when the two sides differ by more than the half-span (a turn about beyond SFO spot 7A swings away from T7, not into it); else the short way.

The aircraft brakes along the edge to its pivot speed by the node (`TryRampLaneBrakeLeg`, the gentlest of `RollingTurnAboutBrakeRates` that reaches it) and turns about there. The at-node/overrun guard: an aircraft at the node (within `BrakeEndToleranceFt`, not past it) at its pivot speed turns about at once with no brake leg; one that has rolled past the node, or is at it above its pivot speed, or that no brake rate gets to pivot speed by the node, takes the rolling turn-about path instead.

`BuildTaxiwayTurnAbout` returns null outright when the previous route segment is a runway centreline (`GroundEdge.IsRunwayCenterline`: the exit's virtual approach leg or a real runway edge), so a ≥135° corner off a runway leg — an exit onto an acute crossing taxiway — is rounded at corner speed, never turned about. The aircraft is still on the runway centreline a few feet off the crossing taxiway there, and the 25 ft `OnTaxiEdgeMaxOffsetFt` band would otherwise read it as inside that taxiway (`OakAllExitsTests.OAK28R_C172_ExitJ_TurnsOffAtTheJunctionNotATurnAboutOnJ`).

`SolveTaxiwayTurnAbout` builds two arcs (one when the reversal is re-aimed past the bend, below), both at the type's turn-about radius from `TurnAboutFit.Evaluate`, the function the taxi gate refuses a controller's turn about with ([pathfinder.md](./pathfinder.md#where-it-sits--entry-points)), so the turn drawn and the fit decided share one geometry.

That radius is R = max(MGW/2, 0.466 × wheelbase) from the type's FAA record (a C172 4.2 ft, a C208 5.85 ft; MGW/2 for a taildragger, which pivots on a braked main wheel), or `CategoryPerformance.TightTurnFloorRadiusFt` (8/12/15/8 ft piston/turboprop/jet/helicopter) when the record lacks either figure or the type has none. Both arcs are capped at `CategoryPerformance.TurnAboutSpeedKts`, ω·R: the gear-limited `GroundTurnRate` held on that radius.

A taildragger's turn is drawn centred on R = MGW/2 like any other, a known simplification: its fit assumes the pilot first moves the pivot wheel (rₜ − MGW)/2 off the centreline so the tail swing (rₜ = √(wheelbase² + (MGW/2)²), about 17 ft for a PA18) uses the full width, so in the centred drawing the unmodelled tail would cross the taxiway edge by rₜ − half-width.

For a type that fits, that is well below the 3 kt `SlowTurnSpeedKts` floor that `TurnRateLimitedSpeedKts` keeps, on purpose: at 3 kt the tight radius would need more yaw than the gear gives. A type that does not fit turns about only on a scripted clearance whose route ahead resolved nothing, on its own larger radius.

**A rolling aircraft brakes to its pivot speed first.** When the aircraft rolls faster than its pivot speed plus `TurnSpeedOvershootKts` (0.2 kt), `PlanRollingTurnAbout` puts a brake leg ahead of the jog: the heading held straight along the occupied edge while it brakes to the pivot speed. It brakes at `CategoryPerformance.TaxiDecelRate` (2 kt/s piston and helicopter, 5 kt/s jet and turboprop), or at the firm `ExpediteExitDecelRate` (4.5 kt/s piston) when the taxi rate leaves no room to turn about before the node ahead. A jet never brakes at the firm rate for a routine turn about: `RollingTurnAboutBrakeRates` gives it the taxi rate alone.

The turn about is solved from the pose where the braking ends, not the aircraft's own: the edge-end clearance, the jog, `FindAimNode`'s 2r and the roll-out hold are all judged there.

A turn about issued while rolling (the route's first segment) is admitted by `ReversalTaxiwayEdge` alone, with no clearance from the edge's ends where the aircraft stands, so one issued within a turning radius of the edge's end still brakes to its pivot speed first. A reversal the route reaches mid-way keeps `TurnAboutTaxiwayEdge`'s clearance from the aircraft's own position, and with it the junction rounding at its corner speed. `TickTurnAboutBrake` flies the leg; it ends, and the jog begins without a stop, once the aircraft is down to pivot speed plus 0.2 kt within `BrakeEndToleranceFt` (1 ft) of the leg's end point. The brake never blends into the turn.

**With no room before the node ahead, the turn about moves to it.** When no rate leaves room, `PlanTurnAboutAtNodeAhead` rolls on along the edge, braking to reach that node at pivot speed (at the gentlest rate that does), and turns about at the node on the type's own radius, back through it onto the reversed route. When no rate reaches the pivot speed by the node, it does not overrun a turn about solved there: it goes straight to the continuation below, and with no room there it stops and holds ([below](#a-rolling-turn-about-with-no-room)). Its jog and reversal must stay on the junction's pavement (`ArcsStayOnPavement`), and no re-aim past the bend is tried there. That pavement (`JunctionPavement`) is the centrelines of the straight edges meeting at the node and the junction's own corner fillets (`JunctionFillets`): every `GroundArc` at the node or at the far end of one of those straight edges whose tangent nodes all lie within `JunctionFilletReachFt` (151 ft: the fillet generator's `FilletConstants.MaxTangentDistFt` of 150 ft plus a foot of slack) of the node, each laid as 16 chords along its curve. A neighbouring junction's fillets, met at the far end of a straight edge, never count. Every sample must lie within the type's bound of one of them (`JunctionPavementBoundFt`: the taxiway half-width less half the FAA main-gear width).

When they leave that pavement, `PlanTurnAboutOnContinuation` rolls on past the node onto the straight edge continuing the occupied one (`TurnAboutContinuation`: a turn-about taxiway within `ContinuationMaxBendDeg` = 30° of its bearing), braking at the taxi rate when that braking still ends inside that edge, else the firm rate (never for a jet, unless a runway hold line refused the gentler rate), and turns about two radii past the node, or where its braking ends when that is further, rolling out facing back through the node.

The brake leg's chord, from the aircraft to where that braking ends, is held to the same junction pavement, sampled every 2 ft (`ChordStaysOnJunctionPavement`). Each rate whose braking ends inside the edge is checked in turn, and the gentlest whose chord stays on the pavement wins; when none does, the continuation is ruled out. Only the stretch inside the junction is judged, since the aircraft's own position is on pavement: the samples no farther from the node than its own fillets' farthest tangent point (so the judged stretch never reaches the next junction), or, at a node with no fillet, those one turn-about radius or more past the aircraft. When neither the junction's pavement nor such an edge has room, there is no room: a rolling turn about never turns about off the pavement and never falls back to the wide arc. It stops, holds and says unable ([below](#a-rolling-turn-about-with-no-room)).

**A turn about never carries any part of the aircraft past a runway hold line.** Whatever the aircraft's speed, every candidate turn about is judged by its body footprint, not by a reach formula or by the node ahead being a bar.

`AircraftBody` (`Data/Airport`) puts the nose and tail half the type's length (`AircraftLength.ResolveFt`) ahead of and behind the main-gear reference position, and the wingtips half the span (`AircraftFootprint.ResolveWingspanFt`) abeam it; the tailplane is not modelled.

`HoldLineFootprint` tests those points against every runway of the layout: a part is past a runway's hold line on its pavement, or nearer its centreline than the runway's bars on that side (`RunwayHoldBars.IsInsideBarLine`, shared with `FollowingPhase.IsInsideHoldLine`) within `MarkedBarReachFt` (200 ft) along the runway of one of those bars, since the line is only marked where a taxiway meets the runway.

Two kinds of runway are not checked: one the route holds a cleared crossing or entry onto (`RouteClearsRunway`), and the one a `LineUpPhase` holds a line-up or takeoff clearance onto (`PhaseClearedRunway`). A part already past a line where the manoeuvre starts (a nose a little over the marking, a tail not yet clear after an exit) is only held off the pavement, never into it, and an aircraft whose main gear or tail starts past a line counts as on that runway for every part.

`PlanCrossing` samples the plan in flying order: the brake leg's end (nose and wingtips; the tail trails), the jog and the reversal every `FootprintSampleDeg` (5°) of sweep (`PathPrimitiveBuilder.PoseAtSweep`), then the straight held on the roll-out bearing to abeam the node every `FootprintSampleFt` (5 ft). The arcs and the straight judge every part. The first crossing found refuses the candidate and names the runway.

A rolling aircraft tries the taxi rate, then the firm rate (`ShortOfBarBrakeRates`) once a candidate has failed the footprint, whatever the category, so a jet brakes firmly for a turn about only to keep every part short of a line (`MayBrakeAt`). After a candidate has failed the footprint neither the node ahead nor anything past it is tried: the aircraft stops and holds. `TickTurnAboutBrake` skips `isHoldShortCleared`, so the plan itself places the stop.

**From rest the same check applies, and a refusal may turn the other way first.** An aircraft at or under its pivot speed plus `TurnSpeedOvershootKts` (`IsAtPivotSpeed`) turns about from where it stands (`SolveTurnAboutFromRest`).

When that turn about would carry a part past a hold line, the same turn about mirrored (`TurnAboutSite.Mirror`, the other sense) is taken instead if it keeps every part short of every line. When neither does, the aircraft holds where it stands (`HoldUnableFromRest`). The fallback entry arcs for a reversal (`BuildEntryAlignmentArc`'s aims, `HeldAtAHoldLine`) are checked the same way from rest; an ordinary corner under `ReversalEntryThresholdDeg` is not, since the route's own hold short governs it.

#### A rolling turn about with no room

When `PlanRollingTurnAbout` finds no turn about, `HoldUnableToTurnAbout` stops the aircraft and holds it (an aircraft at rest whose turn about would pass a hold line takes the same stop from `HoldUnableFromRest`): no room short of a runway hold line even at the firm rate, an overrun of the node ahead with no continuation that has room, a turn about at the node that would leave its pavement with no continuation that has room, or no route node a turning diameter from any turn about it could fly (a route back that ends within 2R, as for a B744 on KOAK W1 edge 0-38).

It brakes to a stop straight ahead (`_turnAboutHold`, played by `TickTurnAboutHold`): at the taxi rate when that stops it short of the node ahead with its nose and wingtips short of every runway's hold line, otherwise at the firm rate.

`ProjectTurnAboutStop` projects that stop for both the rolling and the from-rest hold, judging the leading parts where the stop ends (`LeadingPartsCrossing`; the tail trails). A firm stop that still ends with a leading part past a line is an overrun, logged as a warning. From rest it brakes straight ahead on its own heading, so one that is already stopped short of the line stays put. It never slides back to a node it overran, and it holds there until a new clearance replaces the route.

A jet away from a runway bar keeps its taxi rate even when that stop runs past the node ahead, as long as the stop ends on the straight edge beyond (`TaxiRateStopStaysOnTheContinuation`): the turn-about taxiway continuing the occupied edge within `ContinuationMaxBendDeg` (`TurnAboutContinuation`) is longer than the overrun past the node, and the stop point, with its chord from the aircraft, stays on the junction's pavement (`StopStaysOnJunctionPavement`). It then stops past the node on that edge.

Otherwise, with no such edge, one shorter than the overrun, a bar inside the stop or a stop off the pavement, the jet brakes at the firm rate and stops short of the node. A jet brakes firmly only to stop short of a runway bar or where its stop straight ahead would not end on the edge beyond. Other categories take the firm rate whenever the taxi rate does not stop them short of the node.

The stop and the turn about share one body model: the nose is half the aircraft's length ahead of the main-gear reference position, the painted-stop convention for an aircraft holding short, not the FAA cockpit-to-main-gear figure.

The pilot says the turn-about refusal once, on the stop's first tick (`SayUnableToTurnAbout`: `PilotResponder.BuildUnableNoRoomToTurnAroundAtRunway`, "unable, no room to turn around on B, holding short of runway 28R", when a runway's hold line governs the stop, else `BuildUnableNoRoomToTurnAround`; through `RouteByTunedPosition`, spoken when the pilot is on the student's frequency; [pilot-phraseology.md](../pilot-phraseology.md)). It is not said as the stop is planned: that happens while the TAXI is dispatched, whose phase context carries neither the solo mode nor the student position, so the call would always reach the terminal as an instructor warning.

The runway is named only when its line governs the stop (the taxi-rate stop would pass it, or a turn about from where the stop ends would), never after an overrun; `RunwayNamed` gives the end it is nearest. An aircraft standing on no taxiway (`TaxiwayStoodOn` null) whose stop overruns names neither, and says the plain "unable, no room to turn around, request a route ahead".

The navigator logs the stop as a warning: `[Nav] {Callsign}: no room to turn about on {Taxiway} rolling at {Speed} kt; stops in {Stop} ft at {Rate} kt/s with {Room} ft of room to node {Node} (runway hold line: {Runway}), holds and says unable`, and from rest `[Nav] {Callsign}: from rest, {Part} would pass runway {Runway} hold line turning about on {Taxiway}; stops in {Stop} ft at {Rate} kt/s (runway hold line: {Named}), holds and says unable`.

The stop round-trips through the snapshot (`GroundNavigatorPlaybackDto.TurnAboutHold`, with the taxiway (null on none) and the runway (absent unless a hold line governs) named in the unable and whether it has been said, `TurnAboutHoldDto.Taxiway`, `Runway` and `UnableSaid`), so a restore never re-plans it and says unable only if the snapshot was taken before the first tick (`TaxiStartsOnOccupiedTaxiwayTests`).

First a **jog** against the reversal's sense (`PathPrimitiveBuilder.TurnAboutJogDeg`: 60° for an aircraft on the centreline and along it, clamped to 0–90°, not flown under 1°) puts the reversal's turning circle on the centreline.

Then the **reversal**, in the sense `ShouldReverseAgainstShortWay` chose, is played from the jog's exit pose (`PathPrimitiveBuilder.ExitPose`) through `PathPrimitiveBuilder.SlowTurnDirected` to the edge's own bearing toward the node the route reverses to (`BuildRolledOutTurnAbout`, `ReversedEdgeBearingDeg`). It is not aimed at that node: an arc aimed at the node from a radius off the centreline crossed the centreline and had to be turned back.

The turn about is built only when `FindAimNode` finds a node a turning diameter from the jog's exit, not from the aircraft, and the reversal from that exit has a tangent through it (`ReversalReachesAimNode`). Otherwise the comfortable-radius aims run. That node is also where `ReAimPastTheBend` looks for a bend the reversal may cut instead, with no jog ([After a turn about on a taxiway](#after-a-turn-about-on-a-taxiway)).

The turn so spans about one radius either side of the centreline and ends a radius off it, parallel, where a half turn begun on the line ends a whole diameter off it (at the comfortable radius a C172 swung 30 ft off a 25 ft-wide taxiway). A helicopter takes no jog: the reversal alone, which ends a diameter off.

The reversal waits in `_pendingTurnAboutArc` while the jog plays, and `TryEngagePendingTurnAbout` swaps it in on the jog's completion within the same tick, with no heading nudge between the two: the reversal starts on the jog's exit tangent. A reversal re-aimed past the bend carries the painted reversal's aim bookkeeping and re-anchored straight.

A reversal rolled out on the edge's bearing carries no aim bookkeeping; it is marked `_turnAboutReversalOnEdgeBearing` instead.

On its completion `TryLayTurnAboutRollOutLine` lays the straight after it: held on the roll-out bearing to abeam the node (the offset line), or laid on the centreline square to a stop (the square stop line), both [below](#after-a-turn-about-on-a-taxiway). Otherwise the straight re-centres as after any reversal: a free-space leg is re-anchored on the live position (`ReanchorFreeSpaceLine`), and the painted edge driven backwards keeps its own line.

All of it survives a snapshot (`GroundNavigatorPlaybackDto.TurnAboutBrake`, written only while a brake leg is set, `PendingTurnAboutArc`, `TurnAboutReversalPlaying`, `TurnAboutRollsOutAlongEdge`, `TurnAboutReversalOnEdgeBearing`, `TurnAboutRollOutOffsetFt`, `TurnAboutSquareStopLine`).

Pins: `TaxiStartsOnOccupiedTaxiwayTests` (a C172 and a C208 mid-way along KOAK C keep their centre within the 12.5 ft TDG 1A half-width at no more than ω·R on their own turn-about radius, on the free-space leg and on the painted edge driven backwards; a C172 rolling at taxi speed brakes to its pivot speed before the arc, even re-routed within its turn-about radius of the node ahead; with too little room even at the firm rate it rolls past the node ahead and turns about on C beyond, never short of it, and with less than its firm stop to that node it never slides back to it; a B738 turned about by a preset never brakes above its taxi rate; a B738 with no room on KOAK W keeps its taxi rate and stops past the node, and one whose turn about at the node would leave its pavement stops and says unable; a C172 rolling onto the 29 ft W2 edge to a runway bar brakes firm and turns about short of the line; the junction pavement counts a KOAK corner fillet and refuses a brake chord off it; the unable reaches a solo GND or TWR student as a radio call), `TurnAboutAtRunwayBarFootprintTests` (an aircraft at rest short of a KOAK or KSFO runway bar and cleared back over its taxiway never puts a part past the line, holds, says unable once, and survives a snapshot), `TurnAboutFitTests` (the fit, radius and half-width over real FAA records and the fallbacks) and `GroundNavigatorArcRestoreTests` (a restore mid-jog and mid-reversal).

`TaxiwayTurnAboutAimTests` pins the rest: N152SP's turn about on KOAK D, from its recorded ~20 kt, keeps its gear on the pavement. Restored from a snapshot taken mid-brake, N152SP turns about along the same curve as the run never interrupted. The other N152SP pins replay its recorded TAXI and only then slow it, so the route stays the recorded one and the brake leg leaves the turn about where each scenario needs it.

Started 13 ft nearer node 366 at 6 kt, braking at the taxi rate, the straight after the reversal is within the roll-out hold's cap: it rolls out on D's bearing, holds that bearing to abeam the node and turns onto H tangent to H's centreline. Further along D at 15 kt, and as a type with no FAA record at 17 kt, both braking at the firm rate, it re-centres.

It also pins a C172 at a real acute branch re-aimed past the junction, and not when it holds short there; the stops at a bar; and restores mid-reversal, on the held straight, mid node turn and on the square stop line.

Each slowed N152SP pin first asserts the brake rate its navigator planned and where the straight after the reversal falls against the hold's cap.

**The aim node is the first one the arc cannot overshoot, and never past a bar.** Every node aim shares `FindAimNode`, which walks forward from the to-node of the segment it is given (the current segment, or the leg out of the bend a turn about is re-aimed past) to the first node at least a turning *diameter* (`2r`) from the point it is given: the aircraft, or a turn about's jog exit.

A node inside the turning circle has no tangent at all; a node just outside one is reached by an arc longer than the leg running to it, so the arc rolls out past the node and pure pursuit re-acquires a line already behind the aircraft. At SFO gate G10 the first leg is 21 ft and the arc 169°, and chasing that node cost another 84° of turn — aiming at the first node the arc cannot overshoot removes it.

The legs in between are then retired by `TryRetireLegsTheArcAimedPast` when the arc completes: it advances `TaxiRoute.CurrentSegmentIndex` and re-runs `SetupSegment`, which cannot cascade because `SetupSegment` clears the aim bookkeeping before it builds anything.

**That advance does not run `TaxiingPhase.ArriveAtNode`** — AT-ground/AT-taxiway triggers, hold-short insertion and the pre-cleared-crossing handoff all live there — so the walk stops at a bar whatever the distance: any node the route carries a `HoldShortPoint` at (cleared or not; a cleared crossing still hands off to `CrossingRunwayPhase` on arrival) or any `GroundNodeType.RunwayHoldShort` node.

It aims *at* the bar, where the arrival happens normally. **The walk can end on a fillet's far node, so the hand-over is a straight to it, never the fillet's Bézier.**

When the aimed segment is a fillet (`GroundArc`), the arc rolls out on the straight line through the fillet's to-node from somewhere off the curve, so the navigator flies that line instead of the curve (`InstallAimedLineOverFillet`, logged `fillet A->B flown as the aimed line`): from the arc's pending-primitive swap when the aimed segment is the current one (`_nodeAimSegmentIndex`), and from `TryRetireLegsTheArcAimedPast` when the retirement lands on it.

The straight arrives on the fillet's to-node through the ordinary straight arrival, so the owning phase's node arrival still fires. SFO gate E2 (SKW5707 in `5d33df162626.zip`, a `TAXI T7B $7B` fired mid-push): the arc aimed past the free-space leg to the T7B–RAMP fillet's far end, and the fillet became current with the aircraft ~50 ft from its start and ~27 ft abeam it; played as its Bézier, that tripped I8 (pin: `NodeAimedEntryOntoFilletTests`).

**An arc aimed past a leg is only safe when its roll-out line runs along the segment it hands over to.** A free-space arc whose exit tangent is more than `EntryAlignmentThresholdDeg` off an aimed painted straight hands over to a straight that turns again, arrives abeam its end node and starts the next fillet off its curve (OAK stand 4: a 62 ft RAMP straight before a 15 ft fillet, aim node 906 moved to 900, pin: `OakPushedNearReversalOpeningTests`).

`GroundNavigator.AimPastAStraightTheArcCannotFly`, called from the free-space branch of `BuildEntryAlignmentArc`, walks the aim on to the next node `FindAimNode` would pick, until the aimed segment is a fillet (flown as the aimed line) or a straight the arc rolls out along. It keeps `FindAimNode`'s stops and walks at most `MaxAimWalkCandidates` nodes past today's aim, because every leg it cuts across is retired without a node arrival. It never walks past a bar, and when a stop, the cap or the route's end ends it first, today's aim and arc stand.

**A free-space first leg is aimed at its node, not at its bearing.**

When the route's **first** segment's from-node is virtual — the approach leg `TaxiApproachLeg` prepends to a route whose first graph node the aircraft is not standing on (a plain `PUSH` leaves it ~100 ft out on the apron), or a ramp-lane cut — the arc's exit tangent is solved to pass *through a route node ahead* (`FindAimNode`, above — the leg's own to-node when the arc cannot overshoot it, otherwise the first node beyond that it cannot) via `PathPrimitiveBuilder.SlowTurnToPoint`.

That is the Dubins arc-then-tangent-line, at the comfortable main-gear turn radius since there is no painted outgoing centerline to exit onto; the direction with the smaller sweep wins, and sweeps over `PathPrimitiveBuilder.MaxAimSweepDeg` = 270° fall back to the bearing aim. The cap is geometric headroom under the 360° orbit guard, not an airmanship limit; the real limits on a powered ground turn are swept envelope and taxi power, which a sweep angle does not express.

The straight's line is then re-anchored at the arc exit (`_segmentFromLat/Lon` = the live position, also on a snapshot restore, where the virtual node is rebuilt at its *original* position), so the straight runs exactly onto the node and the fillet that follows starts on-centerline. Aiming at the bearing alone left the arc exit ~30 ft abeam the line and the fillet's closed-form playback then wrote the aircraft onto its start point — the OAK gate-15 "rotated in place, then snapped to T" report.

Only the route's first segment counts as free space (`_segmentFromIsVirtual` needs `CurrentSegmentIndex == 0`, also on restore). A virtual node further along, such as a straight-over leg's corner points ([pathfinder.md](./pathfinder.md), offset runway crossings), is an ordinary route point: its corner is rounded onto the segment's line and the line stays anchored at that node. A node-aimed reversal into the leg still re-anchors it.

The one exception is the turn about on a taxiway, which `ReversalTaxiwayEdge` also admits from a turn-about point (above). Any other virtual corner is rounded, however sharp (`VirtualCornerReversalTests`).

**Adaptive rounding radius.** The entry-alignment slow-turn and the incoming tangent-rounding both use an *adaptive* radius (`GroundNavigator.AdaptiveCornerRadiusFt`), not a fixed main-gear turn radius.

When the approach or departure leg is shorter than the comfortable tangent length `T = r·tan(δ/2)` — two junctions closer than `T` apart, e.g. SFO M2 between the B and A crossings (~22 ft for a 118° turn that wants 41.6 ft) — the radius tightens toward a category **tight-turn floor** (`CategoryPerformance.TightTurnFloorRadiusFt`) so the arc still **exits on the outgoing centerline**.

The floor is the path radius of the main-gear axle midpoint, not of the inner main gear: a jet's 15 ft is ~74° of nose-wheel steering on a B737-800, with the inner main gear ~5.6 ft from the turn centre.

The incoming arrival threshold (`StraightArrivalThresholdNm`) relaxes its `0.45·leg` cap to the whole leg only on such a tight leg, so the rounding can begin at the leg start. A target node carrying a hold-short (cleared or not) is never rounded: it is arrived at exactly, so the corner's tangent does not begin short of a bar. Without this, a fixed 25 ft arc off a 22 ft leg finishes ~26 ft wide, and pure-pursuit limit-cycles the corner on the short outgoing segment for ~45 s. This is judgmental oversteer (Boeing FCTM / AC 150/5300-13B): the nose may bulge wide of centerline mid-arc but rolls out aligned. Aviation-reviewed.

A node turn laid from a turn about's offset line replaces both: its arrival point and its radius are fitted to the offset ([After a turn about on a taxiway](#after-a-turn-about-on-a-taxiway)).

**The stand roll-in fits its entry arc to the aircraft's pose.** On the route's last segment, a virtual edge into a parking or helipad node (the roll-in leg of [pathfinder.md](./pathfinder.md)), `RollInLineTurnRadiusFt` replaces the planned radius with the one that makes the entry arc end tangent to the roll-in line from where the aircraft stands: tangent length T′ = |cross-track| / |sin(heading − line)|, r = T′ / tan(δ/2), clamped between the category's tight-turn floor and the planned radius. It stands down (planned radius) for a reversal and for an aircraft not closing on the line. Every other corner is unchanged.

The generic arc exits on the outgoing centreline only when the arrival lands exactly at the tangent point; an arrival a sub-tick early or late leaves it off the line, which is why the roll-in re-fits from the live pose and the stand is flown lined up.

### After a turn about on a taxiway

**Re-aim past the bend.** Before rolling a reversal out on the edge's bearing, `SolveTaxiwayTurnAbout` tries `ReAimPastTheBend` at the node `FindAimNode` found a turning diameter from the jog's exit. `ReAimBoundFt` admits it only when a leg follows that node and the node is no bar (`IsBarNode`): a cut past a bar would drive through the hold short without arriving at it.

The bend there must also run against the reversal's sense and be sharper than `ReAimMinBendDeg` = 90°, or the route would turn about to the node only to turn most of the way back.

The type must have an FAA main-gear width (`FaaAircraftDatabase`). The bound is the type's taxiway half-width (`TurnAboutFitResult.HalfWidthFt`: the layout carries no design group, so the check assumes a taxiway of the type's own, and 12.5 ft, half a TDG 1A taxiway, for a type with no FAA record) less half that width, and must be positive.

The re-aimed reversal is solved through `SlowTurnToPointDirected` from the aircraft's own pose, with no jog, to the first node on the leg out of the bend at least 2r from the aircraft (`FindAimNode` from that leg, still stopped at a bar). It is kept only when every sample, 1 ft apart (`CutSampleSpacingFt`), of the arc and of the straight from its exit to that node lies within the bound of the turn-about edge's centreline or an outgoing leg's (`PavedCentrelines`, `CutStaysOnPavement`).

A cut that leaves those strips crosses the unpaved wedge between the two taxiways, and a curved outgoing leg is not checked, so it refuses the re-aim. A kept re-aim commits the painted reversal's aim bookkeeping (aim `turn-about-reaimed`), and `TryRetireLegsTheArcAimedPast` retires the legs it was aimed past on completion. At KOAK D the cut onto H leaves the C172's 8.3 ft bound, so N152SP turns about on D.

**The offset line** (also the roll-out hold). A reversal rolled out on the edge's bearing ends off the centreline on the side opposite its own sense. `HoldsRollOutBearing` decides when the plan is built whether the straight after it holds that bearing to abeam the node (`_turnAboutRollsOutAlongEdge`) instead of steering out to the centreline only to turn back in at the node.

It holds only when the route then turns more than `EntryAlignmentThresholdDeg` (45°) to that side onto a straight edge, the node is no bar, and the type has an FAA main-gear width.

`RollOutHoldFits` adds two more: the offset (a radius, a diameter for a helicopter) plus half the main-gear width stays within the type's taxiway half-width of the centreline (the same `TurnAboutFitResult.HalfWidthFt`), and the straight from the reversal's exit to abeam the node is no longer than `RollOutHoldMaxFt`: max(6R, S + ρ·tan(|δ|/2) + R), R the turn-about radius, ρ the comfortable main-gear radius (`CategoryPerformance.MainGearTurnRadiusFt`), δ the route's next turn at the node, and S = 2ρ·sin φ with cos φ = 1 − d/(2ρ), d the held offset.

S is the run an S-turn at ρ needs to bring the offset back to the centreline, so a straight no longer than that S-turn, the node turn's tangent length and a radius has no room to re-centre in. For the C172 into the turn onto H at KOAK node 366 the cap is 39 ft, where 6R alone is 25 ft.

Over a longer straight the pilot re-centres first. The bar and missing-gear-width refusals are logged, and so is the fit check's result.

On the reversal's completion `TryLayTurnAboutRollOutLine` lays the straight from the aircraft along its exit bearing, with the target moved to the point abeam the node, and records the offset there in `_turnAboutRollOutOffsetFt`. An aircraft already past abeam the node re-centres instead. The reversal takes no end-of-arc nudge: the bearing it rolled out on is the one it keeps.

**The arrival threshold on the offset line.** With a sharp corner ahead, `OffsetLineArrivalThresholdNm` replaces the plain tangent length R·tan(δ/2) with R·tan(δ/2) − d·cot δ (d the offset, δ the turn), clamped to the final-node floor and the held line's length. That lays the node turn tangent to both the offset line and the outgoing centreline.

The plain tangent length leaves the arc d·cos δ off the outgoing centreline, inside it for a bend under 90° and across it for one over 90°: N152SP, 8 ft inside a 104° bend onto H at KOAK, ended 2 ft across H's line and was steered 15° past H's bearing to get back.

**The node-turn radius from the offset line.** A sub-tick of travel overruns the tangent point by up to several feet, and an arc of the planned radius begun late crosses the outgoing centreline (N152SP: 5 ft off H). `SetupSegment` therefore keeps the offset into the node turn, and `OffsetLineNodeTurnRadiusFt` fits its radius from where the aircraft stands.

The fit is r = T' / tan(δ/2), with T' = d·cot δ + a and a how far the node still lies ahead along the held line, clamped between `TightTurnFloorRadiusFt` and the planned adaptive radius. That turn takes no end-of-arc nudge either, which would turn it off the centreline it exits on. The offset ends when the node turn completes (`CompleteEntryAlignment`, before any leg retirement sets up a later segment), or at the next segment set-up when no alignment turn is needed.

**The square stop line.** When the straight after a rolled-out reversal ends in a stop (`_currentNodeRequiredSpeed` ≤ 0: an uncleared hold short, or the route's end), `TryLayTurnAboutRollOutLine` lays it on the segment's own centreline through the stop, from abeam the aircraft (`LayStraightSquareToStop`).

The aircraft re-acquires the centreline and stops on it square to the bar, not on the chord from the off-centre roll-out. A stop not ahead on that line leaves the straight re-centred as after any other reversal.

On that line (`_turnAboutSquareStopLine`), `TickStraight` steers in the last look-ahead window at a point along the line past the stop, not at the stop, so a residual offset re-acquiring the centreline does not become the heading the aircraft stops on.

**A hold short reached on the held straight.** `OverrideTargetPosition` takes the `PhaseContext` because it re-lays a held straight: when a stop is aimed at while the offset line is held (an offset set, no primitive pending, a straight playing), it drops the offset and lays the straight on the edge's centreline through the stop, from abeam the offset line's start, with the square-stop steering.

A stop not ahead on that line still drops the offset and leaves the line as it is; both outcomes are logged.

Its callers are `TaxiingPhase.AimAtPaintedBar` (at segment set-up, on a target change, and on `NotifyHoldShortsChanged`'s re-aim) and `CrossingRunwayPhase`. A node turn laid from the offset line keeps the offset when its own segment's bar is aimed at: that bar lies on a straight that does not follow a turn about.

### Speed: corner-speed limits and backward-propagated braking

The navigator never overspeeds into a future turn. `BuildSpeedConstraints` runs at every `SetupSegment`:

1. Sets `_currentNodeRequiredSpeed` from `CornerSpeed(category, SingleCornerTurnAngle(...), legIn, legOut)` (0 for stops — uncleared hold-shorts and the last segment).
2. Unless the target node's own hold-short bar is uncleared (the walk is skipped and logs `target node {Node} is a stop; no constraint past it is planned`), forward-walks remaining segments collecting `(pathDist, requiredSpeed, nodeId)` constraints: one per sample of each future arc's **local cornering-speed profile**, one per future node's corner speed, and 0 at the first uncleared hold-short's **painted stop** (then stops).

   The arc profile is `GroundArc.SpeedProfile(category)`: evenly spaced parameter samples plus one at the curve's tightest point, each `SafeSpeedForRadiusKts` at the local radius of curvature — a lateral-acceleration cap `v = √(a_lat·r)`, `a_lat ≈ 0.13 g`, additionally capped by `CornerSpeedForAngle` and the yaw-rate coupling `ω·r`, floored at `SlowTurnSpeedKts`; the speed an arc is entered at is `ArcSpeedForRadiusKts`, unfloored. `MaxSafeSpeedKts` is the same formula at the tightest point.

   Sampling the profile rather than pinning the arc's tightest speed at its entry matters for the distorted cubics the fillet generator emits at asymmetric junctions. A long gentle sweep with one tight stretch (SFO junction J133's B bend: 107 ft, 56°, 22 ft minimum radius) is braked for only where it is tight instead of being crawled at 3 kt end to end.

   The skip exists because the owning phase aims a stopping target at the bar's painted stop, which sits back from the node: a later bar's stop, measured from the node, would land behind it and brake the aircraft short of the first bar. The target's own set-back stop and the backward propagation stay.

   The stop's zero sits at the bar node's along-route distance minus `TaxiRoute.HoldShortSetbackNm` (the setback measured back along the route's own geometry: a straight segment's chord, a fillet arc's arc length) minus `SetBackStopMarginFt` = 2 ft, because a taxiway or runway stop can sit several segments before its bar node ([hold-short-placement.md](./hold-short-placement.md)).

   For a set-back stop, `TaxiingPhase.TryHoldAtSetBackStop` caps the navigator's `MaxSpeedKts` to that curve every tick before the navigator runs, and `TaxiingPhase.CapAtUnclearedBar` caps the published target after it ([Stopping at an uncleared bar](#stopping-at-an-uncleared-bar)). The navigator publishes no speed on a node-arrival sub-tick, which over a run of short segments left the aircraft several knots above its curve.

   The hold is taken within 3 ft of the stop at ≤ 3 kt by setting the speed to 0, never moving the aircraft, so at rest the nose is at or behind the bar; another aircraft already holding at that bar makes this one wait where it stops. After release, a taxiway bar's phase drives the remaining segments to the junction, while a runway bar at the route's end finishes the route at the stop and line-up plans from there.
3. Backward-propagates a kinematic decel curve (`v = sqrt(v_next² + 2·a·d)`) between adjacent constraints and into the current node's required speed — skipped when `SlowdownDecelRateKts` is set (below).

**Arc entry speed.** A ground arc (a slow-turn corner, a stand roll-in, an offset-line node turn, a free-space or ramp reversal's rounding) is entered no faster than `CategoryPerformance.ArcSpeedForRadiusKts` for its radius. The straight before it brakes to aim that corner speed at the arc's tangent point (`StraightArrival.TangentNm`, `BrakingDistances`), not the node, looking one tick ahead so the aircraft is not already past the braking point. After a turn about that leaves the aircraft off the centreline, the offset-line straight aims at its arrival threshold. A reversal keeps the corner speed at its node: a taxiway reversal is a turn about at its pivot speed, a ramp, apron or stand reversal is rounded. A jet's 25 ft corner arc therefore runs at about 3.1 kt.

`ComputeTargetSpeed` per-tick takes the min of: the brake curve from the current node's required speed, every future constraint (skipping a bar's stop once that bar is cleared; the route-end stop is never skipped), and a quadratic heading-error scaling (`speedFraction`, full speed at 0° error down to 3 % at ≥ 90°). A safety backstop in `TickStraight` caps target speed so the aircraft can't cover more than 80 % of remaining distance in one tick (overshoot prevention).

**Two braking rates: slowdowns and stops.** `DecelRateKts` (null = `TaxiDecelRate`) is the rate for the whole route. `SlowdownDecelRateKts`, when set, applies only to the in-route slowdowns — corner and arc speeds, and the arc cap — while every stop (the route end, and each bar not yet cleared) stays on its own braking curve at `DecelRateKts`'s rate.

`PlansStopsOnSubTicks` (set by `TaxiingPhase` while the first uncleared bar ahead is unable or has had its stop moved) plans each stop of the single-rate plan on the curve the sub-ticked physics flies, `CurveKts`: the speed whose stop v²/2a + v·dt/2 is the distance, instead of the continuous √(2ad). A stop target then arrives at the threshold a·dt²/2 (`SubTickStopArrivalThresholdNm`) rather than `FinalNodeArrivalThresholdNm`. The split-rate plan keeps the continuous curve.

With it set, `BuildSpeedConstraints` skips the back-propagation (one rate would blend the two) and `SplitRateBrakingLimit` plans each constraint on its own curve at its own rate; the published `DesiredDecelRate` is the stop rate on a tick where a stop's curve sets the target (`_stopCurveBinds`), the slowdown rate otherwise.

A softer or firmer slowdown rate therefore never moves a stop. `RunwayExitPhase` sets it on the turn-off to the rate the rollout chose the exit with ([landing-and-runway-exit.md](../landing-and-runway-exit.md) § The turn-off keeps the rollout's rate) and re-applies it before every tick and segment set-up; it is not serialized.

**Current-arc profile cap (`_currentArcProfile`, issue #236).** The braking curve treats a corner arc's speed only as a *future* approach limit, so once the aircraft is *on* a long arc — entered slow, next corner far ahead — the curve permits it to accelerate mid-arc toward taxi max and brake hard on the far side (observed ~19–30 kt through a 72 ft-radius fillet).

`ComputeTargetSpeed` therefore also caps the *current* segment when it is a `GroundArc` by `ArcProfileLimitKts`: the tightest braking curve onto the remaining samples of the arc's `SpeedProfile` (oriented from the segment's from-node by `OrientedProfile`, keyed by `_bezierTraveledFt`), so the aircraft is never faster than the painted radius allows where it is, slows in time for a tighter stretch further along the curve, and is not held at the tightest point's speed over a gentle sweep.

Recomputed each `BuildSpeedConstraints`, so it round-trips through a snapshot for free; null on straights. This is a sim-wide invariant (all corner arcs), not scoped to lane changes.

Corner speeds, turn rate, accel/decel, main-gear turn radius, and slow-turn speed are all category-specific in `AircraftCategory.cs` (`CornerSpeedForAngle`, `GroundTurnRate`, `TaxiAccelRate` (1.0 for every category), `TaxiDecelRate` (5/5/2/2), `MainGearTurnRadiusFt`, `SlowTurnSpeedKts = 3.0`). `MainGearTurnRadiusFt(cat, aircraftType)` raises the category radius to the type's wheelbase limit; the navigator's corner rounding, arrival tangent, look-ahead floor, yaw limit, free-space turns and turn-about roll-out hold use it, while `ArcDrivable`, the pathfinder costs, `GeometricAdmissibility` and painted-arc speed profiles stay on the category value.

Taxi max speed is `TaxiSpeed(category)`, multiplied by `TaxiExpediteMultiplier = 1.3` when the aircraft is expediting (`CategoryPerformance.TaxiSpeedCap`), or replaced outright by a controller-commanded cap when `Ground.CommandedTaxiSpeedKts` is set (`SPD <n>` while taxiing — `TaxiingPhase.OnTick`; clamped to `[MinCommandedTaxiSpeedKts, MaxCommandedTaxiSpeed(cat)]`, mutually exclusive with expedite).

A Super/Heavy gets no multiplier (`CategoryPerformance.IsSuperOrHeavy`). While expediting with no `SPD`, the phase also publishes `Targets.DesiredAccelRate` = `ExpediteTaxiAccelRate` (cleared in `OnEnd`), and a next bar ahead carrying `HoldShortPoint.IsExpedited` counts as expediting; under `SPD` the acceleration stays normal.

This only sets the straight-segment ceiling — the corner/arc/braking/conflict caps above still win. These are the realism constraints: turn rate bounds heading change per tick, and entry-alignment radius floors at the main-gear turn radius so the navigator never asks for a physically impossible turn.

**The turn about on a taxiway already turns on the type's own radius; the other ground turns do not yet.** The turn about uses R = max(MGW/2, 0.466 × wheelbase) (`TurnAboutFit`, [above](#entry-alignment-threshold)), which can fall below the category value (a C172's 4.2 ft against 8).

Decided, not built yet: every other ground turn's main-gear radius is to be `max(categoryValue, 0.466 × FaaAircraftRecord.WheelbaseFt)` (WheelbaseFt / tan 65°), the category value when the type has no wheelbase, upward only: A388 ≈50 ft, B77W ≈47, B744 ≈39, B763 ≈35, B738 stays 25.

An A388 (wheelbase about 100 ft) cannot turn on 25 ft. Because it only raises the radius, `GeometricAdmissibility.MinSteerableArcRadiusFt` (the smallest category radius) is unchanged. It changes about a dozen call sites' signatures (the FOLLOWG `UsableArc`/`ArcDrivable` checks among them) and every heavy's ground turns, so its replay desyncs are triaged apart from other ground retunes.

### Stopping at an uncleared bar

A hold short exempt on the pass the route is making ([pathfinder.md](./pathfinder.md#hold-short-handling--truncation)) is no bar to the taxi's stops and speed plan: the aircraft rolls over it, though it stays uncleared.

An uncleared bar's painted stop puts the centre at the stop and the nose at the holding position marking (AIM 2-3-5.a.1). `TaxiingPhase` caps the published speed for it beyond the navigator's own plan, because the navigator's plan alone can carry the nose over the marking, and because a re-route, `HOLD` or `GIVEWAY` can leave the aircraft inside its taxi-rate stopping distance of the stop.

**The stop curve is led by a tick.** The navigator reads its braking curve where the aircraft stands at the start of the sub-tick, and physics then moves the aircraft a further `v·dt` before the next read. A target taken from that curve trails the aircraft by a tick, and flown at the full brake rate the speed that lag leaves over is never lost again: about `v·dt` past the stop, 8 ft from a piston's 20 kt.

`GroundStopBraking.StopCurveKts` therefore reads the curve where this tick's travel leaves the aircraft, aiming `v·dt` short of the curve's zero point. Its zero is `SetBackStopMarginFt` (2 ft) short of the stop point it is given; the taxi-rate cap passes a stop on the bar's own segment 2 ft farther on, so the curve reaches zero at the navigator's own aim: the stop itself on the bar's own segment, 2 ft short of a set-back stop.

**The cap** (`TaxiingPhase.BrakeForUnclearedBar`) runs after the navigator ticks, since the navigator republishes the brake rate every tick.

It judges the first uncleared bar ahead by `GroundStopBraking.ChooseStopBraking` against the painted stop (at a runway bar the nearer of the along-route stop and the nose's distance short of the paint, [hold-short-placement.md](./hold-short-placement.md)): the led taxi-rate curve when the taxi rate makes the stop; when only the firm rate (`CategoryPerformance.ExpediteExitDecelRate`) does, that rate published as `DesiredDecelRate` and the led curve at it; when not even the firm rate does, the firm rate and a zero target.

`ChooseStopBraking` judges the stop with a continuous model from the speed before the sub-tick. Against a stop flown on the sub-ticked curve at a lower rate (the pull-up cap's, `TaxiingPhase.PullUpStopCapKts`), it fires the firm rate on the last braking sub-tick, so expect one firm sub-tick at the end of such a stop. `BrakeForUnclearedBar` logs its firm override at debug when it changes.

An un-held tick applies it as `CapAtUnclearedBar`. A target physics already cleared on arrival at its goal (`FlightPhysics.ArriveAtGoal`) is capped from the current speed, never raised to the cap. A route-incomplete end keeps the navigator's routine braking; the cap skips it. A bar already called unmakeable (`HoldShortPoint.Unable`) is not braked for by `BrakeForUnclearedBar`; once its stop has moved (`StopMoved`), `UnableStopCapKts` caps the target at the moved stop's sub-ticked curve (`CurveKts`) at the rate the plan chose, since the navigator publishes no speed on a node-arrival sub-tick.

A makeable taxiway bar whose stop the wingtip-envelope window moved to the firm-rate stop (`TaxiingPhase.MoveWindowBarToBrakingDistance`, [hold-short-placement.md](./hold-short-placement.md) § Feasibility) is flown the same way, at the firm rate and on the sub-ticked curve, though it is not `Unable`.

**The hold contract near an uncleared bar.** A held aircraft's pinned speed (`HeldSpeedKts`: zero for `HOLD` and a `GIVEWAY` with no give-way point, the give-way curve otherwise) is capped by the same braking after any node arrival (`CapHeldSpeedAtUnclearedBar`). The braking therefore steps up in three stages: the taxi rate; the firm rate when only that makes the stop; and, for a runway bar whose line is not yet lost only, a last-resort dead stop.

The dead stop is taken on the last tick before the nose would reach the marking even at the firm rate (the stop within one tick's max-effort travel plus `SetBackStopMarginFt` + 1 ft), held or not. It is logged as a warning: `[Taxi] {Callsign}: stopped dead short of {Target} at node {NodeId}, nose {ToStop:F1} ft from the holding position marking at {Speed:F1} kt: no brake rate made the line`.

A taxiway bar never takes a dead stop: the firm rate brakes the aircraft toward its stop, and the hold is taken where it gets there (by `TryHoldAtSetBackStop` at a crawl for a set-back stop, by `ArriveAtNode` for a stop on the bar's own segment). The cap overrides a `GIVEWAY`'s rule that it never stops dead: a give-way point past an uncleared runway bar still stops the aircraft at the bar, dead on the last tick if nothing else makes the line.

**A runway line already lost takes a firm stop, then the hold.** A re-route given with the nose already past an uncleared runway bar's marking cannot stop it short; when that bar is a crossing the aircraft is partway across, the re-route keeps it cleared and the aircraft finishes crossing instead ([A re-route mid-crossing keeps the crossing](#a-re-route-mid-crossing-keeps-the-crossing)), so this ladder is for a bar that crossing does not clear. The aircraft brakes at the firm rate as soon as it can, to keep off the runway's pavement, and is never stopped dead from taxi speed. An arrival at the bar's node still faster than 3 kt (`IsRollingOntoUnclearedBar`), held or not, waits while it brakes, so the hold is taken at a crawl.

**On a fillet arc.** When the stop lies on the arc in progress, `TaxiingPhase.AlongRouteDistanceToHoldShortFt` measures along the arc (`GroundArc.Locate`) rather than by chord, and `TryHoldAtStopAlongArc` takes the hold at ≤ 3 kt within `SetBackStopTakeFt` along the route. `RouteEndSpeedKts`, `RoutineAimFt` and `SetBackStopTakeFt` are internal so the crossing phase shares them.

The overrun is warned once per phase: `[Taxi] {Callsign}: nose {PastFt:F0} ft past the hold line for {Target}, braking from {Speed:F1} kt` while it brakes toward a bar ahead, and `[Taxi] {Callsign}: nose {PastFt:F0} ft past the hold line for {Target}, stationary` for a hold taken standing still past the line (a set-back stop, or the start bar below).

**The bar the route starts on.** A bar on the route's start node is no segment's to-node, so `ArriveAtNode` never sees it. `TaxiingPhase.PassedStartBar` finds the nose past an uncleared runway bar there when the aircraft heads within 45° of the first segment's departure bearing, its nose (the centre projected half the type's length ahead) is at or past the line through the node square to that bearing, and it is within 150 ft of the node plus its firm-rate stopping distance. An aircraft on the straight taxi edge leading to the bar and behind its painted stop (measured along that edge) never has the bar as its start node: `TaxiApproachLeg` drives it there and `ArriveAtNode` sees the bar as the leg's to-node ([hold-short-placement.md](./hold-short-placement.md)).

The finding is latched on the bar's node (`PassedStartBarNodeId`, snapshotted on `TaxiingPhaseDto`), so the firm-rate stop it starts is never let go part-way as the aircraft slows and the stop carries it away from the node. Clearing the bar drops the latch, and taking the hold clears it.

`TaxiingPhase.TryHoldPastStartBar` runs every tick ahead of the other start checks: while the latch holds, the aircraft brakes at the firm rate and takes the bar's hold once it is down to one sub-tick of that braking, on whichever segment it has reached.

Running every tick lets an `HS` that re-arms the start bar later, and a phase restored from a snapshot, take the hold alike. A route that starts moving past the line warns `route starts on the uncleared hold-short of {Target} … stopping at the firm rate` on its first tick.

With the nose short of the start bar, the start-node hold is `TryHoldAtRouteStartNode`'s: it caps the navigator to a braking curve that reaches zero 15 ft short of the node, and takes the hold within 150 ft of it at 3 kt or less ([hold-short-placement.md](./hold-short-placement.md)). `HoldInsideStoppingDistanceOfBarTests` pins the whole ladder at KOAK: the runway 33 bar on C, and the taxiway E and A bars.

### A re-route mid-crossing keeps the crossing

A `TAXI` given while the aircraft is partway across a runway keeps that runway cleared, so the aircraft finishes clearing it rather than stopping on it or holding short of the bar it is leaving.

`GroundCommandHandler` takes the runway as already cleared (`CarryPriorRunwayCrossing`, reading `PriorRunwayOf`) from the phase the aircraft is in: a `CrossingRunwayPhase` with its nose past the near marking (`NosePastNearMarkingFt`), or a `TaxiingPhase` for which `TaxiingPhase.CrossingUnderwayRunway` names a runway.

Only the first bar of that runway on the new route is carried (`CarriedCrossing`): the bar the route leaves the runway by, or the entry bar of the crossing the aircraft is at (`IsAtEntry`). A bar the route leaves by and later comes back over is not cleared (`ComesBackOverFirstBar`). A runway the aircraft is only getting clear of is at no entry, so a `TAXI` back over it, given once the nose is past the hold line with the tail still inside, holds short.

A route with no hold short to carry still names the crossing under way, in the response and the read-back (`CrossingLabelWithNoHoldShort`), unless it enters that runway at the first bar of it that it meets. The read-back's walk takes that runway as an input (`TaxiRouteReadbackInputs.UnderwayCrossing`) and reads it first among the further crossings, before the hold short. Only a crossing counts (`IsCrossingNow`), not getting clear of a runway.

`TaxiingPhase.CrossingUnderwayRunway` asks `RouteCrossings.Underway`, which reads the assigned route against its `RouteRunwayBars` rows.

First, the cleared crossing ahead (`RouteCrossings.Ahead`, the first cleared bar the route enters a crossing by, `RouteRunwayBars.FarBarOf`, passing over a bar exempt on that pass) that the aircraft has reached (`HasReached`): its nose past the near holding-position marking, and either the crossing starts on the route's start node or its centre is within half a length of the painted stop along the route, so the taxi has not yet handed over to `CrossingRunwayPhase`.

While the route is on its first segment, a cleared near bar on its start node counts as ahead until the tail is past the far bar's marking. A nose past the marking's line drawn on across the airport, with the crossing itself still round a corner, is not reached; that re-route holds short as written.

Second, `PastNearBar`: the crossing whose cleared near bar is behind the route's cursor and whose far bar is still ahead.

Third, `JustLeft` judges the exit bar the aircraft has just passed, whatever lies further along the route: `PassedBar` walks back from the segment before the cursor to the nearest runway bar, which must be one the route leaves the runway by, cleared, exempt on that pass, or the far bar of a cleared crossing.

That bar counts while every end node back to it lies within one aircraft length of the aircraft (so a short fillet segment after it does not hide it). The cursor passes a bar's segment before the aircraft reaches the bar, so one farther off counts too while the aircraft is between the runway's bars at it (`IsStillShortOf`).

The runway stays reported while the tail is on the runway's pavement or inside that bar's holding position marking (`RunwayHoldBars.DepthPastMarkingFt` above zero, no tolerance), and no longer (AIM 2-3-5.a.1: not clear until all parts have crossed the marking).

Last, `BeingLeft`: the first runway bar ahead (a `RouteRunwayBars` row) is one the route leaves the runway by and does not hold at (no hold short, a cleared one, or one exempt on that pass), and the aircraft is not yet clear of the runway. The route's start is read through the first segment's from-node (`route.Segments[0].Edge.FromNode`), which can be the approach leg's virtual start node.

The aircraft counts as on the runway while the route's start node, its nose or its tail is on the pavement, or it is between the bars (`IsBetweenBars`, over the runway's length with half a width of slack past each threshold): on the exit bar's side with its tail short of that bar's marking, or on the other side with its centre nearer the centreline than the bar on that side. A bar coming first that is not such an exit ends the question. Pinned by `OakTaxiMidRunwayCrossingTests`.

Short of the entry marking the re-route is a new route like any other, and `HOLD` or `HS` still stop the aircraft. A `HOLD` on a crossing that starts on the route's start node is met while the nose is past the marking (`HoldAtCrossingAhead`), since no painted stop lies ahead to measure to. An explicit `CROSS` clearance stands until used.

Pins: `OakTaxiMidRunwayCrossingTests` (KOAK 28R, re-routed on the runway between its bars and off its pavement short of the north marking), `CarriedCrossingAfterExitTests` and `TaxiRepeatedOnTheRunwayTests` (a `TAXI` given leaving or crossing a runway), `SeaCrossingNotYetReachedTests` (KSEA D and 34R: past the marking's line but short of the crossing), and the cleared-crossing cases of `HoldInsideStoppingDistanceOfBarTests`.

`CrossingUnderwayTests` pins a `TAXI` repeated during a KOAK 28R crossing until the tail clears the far marking.

### A crossing brakes onto the next stop

A crossing slice has no hold-shorts of its own, so its navigator plans no stop past the slice end, and the `RunwayCrossingSpeed` floor would carry the aircraft through the end at 10-15 kt into a stop the onward taxi then cannot make. `CrossingRunwayPhase.ApplyStopCap` / `ClampToStopCap` therefore brake it onto the next binding stop P at the taxi rate, every sub-tick, once P lies within the taxi-rate stopping distance of the slice end: the floor is lowered to the stop curve and the target clamped to it, even while the crossing runs above the floor.

P is an uncleared hold short past the far bar, a bare `CROSS` end, a destination-runway bar with no clearance, or another runway's bar. A destination bar with a stored LUAW or takeoff clearance is a flow-through, aimed at `TaxiingPhase.RouteEndSpeedKts` like the taxi does. A cleared bar, traffic, `GIVEWAY` and `FOLLOWG` are never P. With no P, or P far beyond the slice end, speeds are unchanged.

P is re-read from the live route every tick, so a hold cleared mid-crossing (auto-cross, the takeoff pre-clear) stops the braking on the next tick. The distance to P is read signed (`StopCapRemainingFt`), so overshooting a node never lengthens it. The aim is `TaxiingPhase.RoutineAimFt`, which `TaxiingPhase` shares, so the onward taxi's first braking judgement for P is the routine one.

The slice never drives past P: a straight onward segment is cut at P, and an arc or shaped segment that carries P is not taken. Were the slice to end beyond it, the crossing logs `[Crossing] {Callsign}: the crossing slice ends {Over:F1} ft past the stop for {Target} (#{Node}); it should end at or before it`.

The crossing hands the route back (`HandRouteBack`) when it is at a crawl (≤ 3 kt) within `SetBackStopTakeFt` of P's aim point or of the slice end (`SetBackStopMarginFt` when the slice end is the route's end), so a crossing never rests inside `CrossingRunwayPhase` without a HOLD. Debug lines: `[Crossing] {Callsign}: braking onto the stop past the crossing: gap=…ft toStop=…ft floor=…kt curve=…kt target=…kt` and `[Crossing] {Callsign}: at a crawl at the slice end, handing the route back`.

A snapshot keeps the tail decision: `CrossingRunwayPhaseDto.TailClearanceSuppressed`, `TailFullSegmentCount` and `TailCutFt` ([snapshots-and-replay.md](../snapshots-and-replay.md)). A restore applies the stored decision; one that no longer fits the route is decided again with the warning `[Crossing] {Callsign}: the restored tail clearance (...) no longer fits the route; deciding it again`.

**A braking curve read from `TaxiRoute.RemainingDistanceFt` rises when a node is overshot.** The distance is unsigned for the segment in progress and measures a fillet arc as its chord, so on the sub-tick the aircraft passes a node before the navigator logs the arrival, a curve read from it jumps up (YAAT-1470 and YAAT-1469 track the shared fixes). The crossing's stop cap reads its own signed distance for this reason.


## Per-tick walkthrough

### `SetupSegment` (called on each segment transition)

`GroundNavigator.Setup.cs`. Runs once when the route advances to a new segment:

1. Compile the current segment to a primitive (`PathPrimitiveBuilder.FromSegment` — returns `PathPrimitiveStraight` or `PathPrimitiveBezier`).
2. Set target node / lat / lon from the segment's to-node; reset `PrevDistToTarget`. `OverrideTargetPosition` also resets it when the target moves (an unable bar's stop slid further on), so the moved distance is not read as an overshoot.
3. **Entry-alignment check** (above). If the start heading delta exceeds the threshold and the segment is long enough, swap in an alignment slow-turn and stash the real primitive.
4. Otherwise install the real primitive.
5. `BuildSpeedConstraints` (called from `SetupSegment`, defined in `GroundNavigator.Speed.cs`) — speed profile for this and all downstream segments.

`TaxiingPhase.SetupCurrentSegment` then overrides the target lat/lon with a hold-short offset position when the to-node carries an uncleared hold-short (`AimAtPaintedBar` → `GroundNavigator.OverrideTargetPosition`), so the aircraft stops at the painted bar, not the intersection node.

### `Tick` — dispatch on primitive kind

`Tick` (`GroundNavigator.Tick.cs`) switches on the active primitive:

| Primitive | Handler | Behavior |
|---|---|---|
| `PathPrimitiveStraight` | `TickStraight` | arrival check → pure-pursuit steering → speed |
| `PathPrimitiveBezier` | `TickBezier` | closed-form Bézier advance by arc-length; writes pos+hdg directly (I2) |
| `PathPrimitiveSlowTurn` | `TickSlowTurn` | closed-form circle advance, capped at the primitive's `MaxSpeedKts`; writes pos+hdg directly (I2) |
| (null) | — | returns `ArrivedAtNode` |

After the switch, if an alignment slow-turn just completed (`result == ArrivedAtNode && _pendingSegmentPrimitive != null`), the navigator swaps in the deferred real primitive and returns `Navigating` in the same tick — the route counter has not advanced.

### `TickStraight` step order

1. **Arrival check**: arrives when `distNm ≤ arrivalThreshold`, or overshoot, or by the **advance-on-pass rule**.

   Threshold is tight (`FinalNodeArrivalThresholdNm ≈ 1.8 ft`) on the last segment, stop targets, a node carrying a hold-short point, whichever pass it binds on (cleared or not; `_targetHasHoldShort`, set by `BuildSpeedConstraints`, which leaves the node's required speed alone so a cleared bar is still crossed rolling), short edges, or when the next segment is a Bézier arc.

   The same list takes in a straight that ends on a flown lone bend's arc (`StraightArrival.OnLoneBend`, [Lone-bend arc](#lone-bend-arc)), which is arrived at near the apex, never ~91 ft early. Otherwise the threshold is loose (`NodeArrivalThresholdNm ≈ 91 ft`).

   The advance-on-pass rule: the aircraft also arrives when its *along-track projection* (foot-of-perpendicular distance from the segment start) reaches or passes the to-node (`alongNm ≥ edgeLengthNm`), independent of cross-track.

   On the centerline this coincides with normal arrival; off it (a pure-pursuit overshoot of a short chord) it advances to the next segment instead of circling the node. Excluded for stop targets and the last segment (must arrive precisely, not pass); a cleared hold-short target is not excluded, since only the arrival threshold is tight there. On arrival, nudge heading toward the next segment bearing (bounded by turn rate) and return `ArrivedAtNode`.
2. **Pure-pursuit steering** (`FinalWindowSteerDeg`, `PastNodeSteerDeg`) toward the look-ahead point, with the pre-turn blend.
3. **Speed**: `ComputeTargetSpeed` → 80 %-distance backstop → `ClampBySpeedLimit` → published as `TargetSpeed` (+ `DesiredDecelRate`); physics integrates.

### `TickBezier` / `TickSlowTurn` step order

1. I7 speed floor: if below `ArcSpeedFloorKts`, set target heading to the current tangent, set speed, bail.
1. (first tick only) I8 entry capture: project the live position onto the curve (Bézier) and record the entry offset — see Invariant I8.
2. Advance the curve/arc: for Bézier, by arc-length `dt = v·dt / |B'(t)|` updating the parameter; for slow-turn, by `dAngle = (v·dt)/r` (clamped to remaining sweep), signed by turn direction.
3. Write `Position` and `TrueHeading` directly from the evaluated curve/bearing-from-centre (I2).
4. Mirror heading into `Targets` (so physics doesn't fight the closed-form state) and set speed — `ComputeTargetSpeed` for Béziers (participates in the constraint system), the primitive's `MaxSpeedKts` cap for slow-turns (they do not).
5. When complete (Bézier `_bezierT ≥ 1.0`, slow-turn remaining sweep ≤ 0.01°), nudge heading toward the next bearing and return `ArrivedAtNode`.

   The slow-turn nudge is bounded by `CategoryPerformance.GroundYawRateOnRadius` on the arc's own radius only when the arc is a turn-about reversal (`_turnAboutReversalPlaying`), and by the comfortable main-gear rate (`GroundYawRateAtSpeed`) otherwise.

   `TakesEndOfArcNudge` gives no nudge at all to three slow turns. A turn-about jog hands straight on to its reversal (a turn-about arc pending). A reversal whose straight holds its roll-out bearing (`_turnAboutRollsOutAlongEdge`) keeps that bearing. The node turn laid from a turn about's offset line (`_turnAboutRollOutOffsetFt` set) exits on the outgoing centreline, which the nudge would turn it off.

### Route advance in the owning phase

On `ArrivedAtNode`, `TaxiingPhase.ArriveAtNode` (`TaxiingPhase.cs:221`) fires AT-ground/AT-taxiway triggers, checks for a hold-short (insert `HoldingShortPhase`) or runway crossing, then advances `CurrentSegmentIndex += 1`. If the route is now complete it inserts the terminal phase; otherwise it calls `SetupCurrentSegment` for the next segment.

---

## Caveats & gotchas

### Fillet Bézier orientation and reverse traversal

A `GroundArc` stores its Bézier with `Nodes[0]` = P0 and `Nodes[1]` = P3, with **no implied direction** (`AirportGroundLayout.cs:173`). When the route traverses the arc backward (from-node = `Nodes[1]`), `DirectionalEdge.DepartureBearing` / `ArrivalBearing` flip the tangent bearing by 180° (`AirportGroundLayout.cs:477`).

`PathPrimitiveBuilder.BuildBezier` orients the curve for traversal at build time: the forward direction uses the stored Bézier as-is (`t=0` at the from-node), and reverse traversal reverses the control points so `t` still runs from-node → to-node (`PathPrimitiveBuilder.cs:103–106`). The historical "270° spiral" bug came from a reverse-traversed arc landing the aircraft 180° from the next walk step; the orientation fix ensures the tangent bearings are consistent with the actual curve direction.

### Chord-chain speed limiting via turn-rate feasibility

`SingleCornerTurnAngle` reads a single corner's bearing change and prices it through `CornerSpeed`, which takes the lower of the angle comfort cap (`CategoryPerformance.CornerSpeedForAngle`) and a turn-rate-feasibility cap `v ≤ ω·½L/θ` (where `L` is the shorter adjacent leg, `ω` is the ground turn rate, and `θ` is the turn angle in radians).

On a chord chain the short legs drive that cap down even though each per-bend angle is gentle; because `L ≈ R·θ`, the cap reduces to `v = ω·r` — independent of how finely the curve is chorded — so it converges on the curve's true geometric speed.

Curved ramp taxiways (SFO CG/SIG, curved apron sections) **do** arrive as chord chains from the fillet generator, so this feasibility cap is load-bearing for realistic speeds through such sections (a 50 ft-radius / 90° apron curve should taxi at ~9 kt per 0.13 g lateral-accel, not 30 kt full speed). The gate applies across the whole angle range (lowered to a 1° near-collinear epsilon) so even shallow chord-chain bends get capped. Guarded by `GroundNavigatorCornerSpeedTests`.

A gentle bend beside a split node is not a chord chain: the fillet generator keeps a straight-through pair under its 15° collinear threshold as a bare vertex but may still cut a tangent node a few feet beside it, and that stub would set `L`. So for a turn under 15° whose adjacent segments are straight, `CornerLegsNm` extends each leg across the further straight segments whose own node turns 1° or less, stopping at an arc, a node turning more, or the route end; a real chord chain's neighbours turn more than 1°, so it keeps its short legs and its cap. `AdaptiveCornerRadiusFt` still sizes the rounding arc from the raw legs. Guarded by `StandstillAccelerationProfileTests.Taxi_B738_Ksfo_through_C_gentle_bend_never_brakes`.

**Gentle-curve speed and lead (`ChordChainPursuit`).** A node turning under `EntryAlignmentThresholdDeg` is gentle, and its speed is also capped at the 0.13 g lateral limit on the circumradius of its three consecutive nodes (`NodeCapKts`, `√(a·R)` with `CategoryPerformance.TaxiLateralAccelMps2`); `GentleNodeCapKts` takes the lower of that and the corner-speed cap, in both the current-node and the forward-walk constraints, so a curve is flown at its own geometric speed however it is chorded; at a lone bend the cap is the arc's own (`LoneBendArc.CapKts`).

Pure pursuit aimed along a curve chases its look-ahead point and settles inside the curve by about `L²/2R`. Where a leading node applies, `BuildChordChain` (at every `BuildSpeedConstraints`, so a restore rebuilds it) gathers the chain of straight chords around the current straight: the previous chord, the current one, then the route walk's legs through leading nodes and collinear splits, stopping at an arc, an uncleared bar or a node that does not lead. A node leads (`ChordChainPursuit.LeadNodes`) when it turns more than the 1° near-collinear split and less than the fillet collinearity threshold (15°) and its nearest chain node on either side, past collinear splits and short of an arc, turns the same way within a 3:1 ratio of it, over a merged chord of at most 150 ft; a reversal and a tightening tail do not lead and are flown by plain pure pursuit, and an isolated bend either does so (under 15°) or is a lone bend's arc ([Lone-bend arc](#lone-bend-arc)). `ChordChainSteerDeg` takes the chain's lead (`ChordChainPursuit.LeadDeg`: the bearing along the chain, by arc length, from its point at the foot to its point at the look-ahead aim, less the chain's tangent at the foot, so it holds across a reversal too) off the steer bearing so the nose follows the tangent. It applies only where physics steers, on the route's own chord (within 1° of it), off a turn-about line and never in a `LineUpPhase`, and not in a stop target's final window.

A runway exit held (HOLD) while still rolling on its exit path keeps steering: `RunwayExitPhase.SteerWhileHeld` ticks the navigator so the nose follows the exit's curve, then the hold pins the target speed to zero at the taxi decel rate again. On the route's last segment the exit is never completed while held; once the navigator reports arrival the nose keeps the last segment's bearing while the hold brakes the residual speed away.

#### Lone-bend arc

A node turning 15°–45° between two straight segments, with no hold-short on it, is a lone bend (`LoneBendArc.At`, `IsLoneBendTurn`; a lead node turns less than 15°, so none is both). It is flown as a tangent arc instead of cut: the arc starts at the tangent point before the node, its apex passes within 8 ft inside the vertex (radius R = 8 / (sec(δ/2) − 1)), and the legs stay within 5 ft outside the tangent points. The tangent length is capped at half the shorter adjacent leg, so two bends one leg apart each get an arc and the arcs meet at mid-leg; a same-way neighbour does not make a chord chain of them.

Speed through the arc is the lower of the 0.13 g curve speed on R and, for a jet, the yaw-headroom cap (the speed whose yaw rate v/R leaves the ground steer ceiling the headroom the lateral cap leaves; about 9.8 kt at 45°): `LoneBendArc.CapKts`, applied at the node through `GentleNodeCapKts`, with the braking aimed at the entry tangent point. The cap applies under every turn model. The arc itself is flown only where `RampSteers` holds (not a helicopter, not `Instant`), on the route's own line, off a turn-about line and never in a `LineUpPhase` (`FlownLoneBend`): `LoneBendSteerDeg` steers along it, led by a share of the nose wheel's lag, and the straight is arrived at the node's apex rather than early (`EntryAlignmentGateDeg` is not lowered by it either). On two adjacent lone bends the bend behind steers until its exit tangent point (`_loneBendBehind`), then the one ahead (`_loneBendAhead`), and the bend behind's speed cap holds until its arc is done. The geometry is rebuilt by every `SetupSegment` (`BuildSteeringGeometry`) and never snapshotted. Guarded by `GentleBendEarlyArrivalTests` and `Issue1429SfoChordChainTrackingTests`.

### Short-connector transit (steady speed across a lane change)

`DetectShortConnector` (`GroundNavigator.Speed.cs`, called from `BuildSpeedConstraints`) recognizes a *short connector*: the current **straight** segment sits in a straight run bracketed on both ends by a turn (a `GroundArc` neighbor, or a `> ConnectorCornerThresholdDeg = 30°` heading change between straights) whose total length is `≤ ShortConnectorMaxLenFt = 250 ft`.

This is a lane change across parallel taxiways via a short cross taxiway — the SFO **A→F1→B** case (issue #236): A and B run parallel ~236 ft apart, F1 is the ~perpendicular connector, and the ~228 ft straight F1 run between the two ~90° corners qualifies.

While on such a run, `ComputeTargetSpeed` caps the target to `_connectorFlowSpeedKts` so the aircraft flows through at a steady low speed instead of accelerating on the connector straight (the braking curve alone permits ~20 kt) and braking back down for the second turn. A real crew flies a short connector as one continuous low-speed maneuver, not settle-wings-level-and-accelerate (AC 120-74B; aviation-reviewed).

The cap is **self-limiting** and only bites on genuinely sharp corners: `_connectorFlowSpeedKts` = the higher of the two bracketing corners' comfortable speeds, where a sharp (`> EntryAlignmentThresholdDeg`) bracketing corner — rounded by a main-gear-turn-radius slow-turn — contributes `TurnRateLimitedSpeedKts(cat, MainGearTurnRadiusFt(cat, aircraftType))` (a few knots for a jet, lower for a long-wheelbase type) and a gentle (30–45°) one contributes the higher `CornerSpeedForAngle`.

So a gentle bracketing turn yields a high (no-op) cap and the length window alone never slows a run; only sharp ~90° lane-change corners pull the speed down.

It caps the speed on the connector **straight**; the entry/exit **turns** of the lane change are rounded by the `#236` pathfinder follow-up (the transition-arc exemption in `SegmentExpander` routes the turn over the taxiway `[A,F1]`/`[B,F1]` fillet arc instead of a square junction pivot; see [`./pathfinder.md`](./pathfinder.md)), and the **current-arc flat cap** (above) holds those arcs to their safe cornering speed. So the whole A→F1→B maneuver now flows smooth *and* slow.

Both ends of the connector must be a turn, so a single corner or a from-rest spot-exit pivot (one turn then a long straight) is unaffected. Recomputed each `SetupSegment`, so it round-trips through a snapshot for free. Guarded by `GroundNavigatorTests.ShortConnector_HoldsSteadyLowSpeed_NoSurge` (unit), `Issue236SfoAF1BConnectorTests` (SFO single-aircraft integration — no surge across the transit), and `Issue236LaneChangeArcTests` (the pathfinder routes A→F1 over the `[A,F1]` arc).

### Entry alignment fires at any segment start (threshold 45°)

`GroundNavigator.EntryAlignmentThresholdDeg = 45.0`. The entry-alignment slow-turn is the catch-all for any misaligned segment start (post-pushback U-turns, mid-route corners where convergence might diverge). It fires at any segment start with a heading delta over the threshold, independent of route position — there is no route-entry gate.

A second threshold sits above it: past `ReversalEntryThresholdDeg = 135.0` the entry is a reversal rather than a corner, and it is turned the way that unwinds into the route's next turn and aimed at a node rather than a bearing; a turn about on a taxiway is instead re-aimed past the bend or rolled out on the edge's own bearing (see **Entry-alignment threshold** above).

### Orbit guard (two-layer defense)

When pure-pursuit can't close the last few feet (bearing-to-target rotates faster than the aircraft can turn), the aircraft can enter a limit cycle around the node. Two mechanisms prevent indefinite circling:

1. **Advance-on-pass** (`TickStraight`): geometric, not a timeout — the aircraft advances to the next segment as soon as its along-track projection passes the to-node. This breaks the limit cycle the moment the aircraft passes the node, even off the centerline.
2. **Hard orbit invariant** (`Tick`, `OrbitLimitReached`): net signed turn within a single segment (reset on every segment/primitive start) may never reach `OrbitTurnLimitDeg = 360°` (no legitimate single-segment maneuver does: arcs sweep <180°, slow-turns <180°, straights ≈0°). On breach it **throws in tests** (`ThrowOnOrbit`, set by the test module initializer) and **logs + force-advances in the shipping app** (never crashes a live session). Where physics steers (`RampSteers`) the total also counts the turn physics made between the end of the previous navigator tick and the start of this one (`AccumulatePhysicsTurn`, from `_headingAfterLastTickDeg`), since the navigator no longer writes that heading itself.


### Short-approach base + landing geometry

The runway-exit/landing side has its own tuning that interacts with the navigator at the turn off the runway. Do not bump piston `PatternTurnRate` or shorten the virtual inbound segment without re-reading [`../landing-and-runway-exit.md`](../landing-and-runway-exit.md) — a longer virtual segment gives the navigator better turn anticipation, and shortening it produces heading reversals.

### Ground conflict detection / mutual proximity-stop deadlock

`GroundConflictDetector` (`src/Yaat.Sim/GroundConflictDetector.cs`) runs once per physics sub-tick, before every aircraft's phase tick (`SimulationWorld`), and caps `Ground.SpeedLimit`, which the navigator honors.

Physics applies that limit instantly (`FlightPhysics.UpdatePosition`), so a rule that slows rather than stops must make its limit brake-feasible itself: the tug limits (`TowbarBrakingFloorKts`) and the convergence slowdown floor the limit at what the aircraft can shed in one pass (the convergence at the category taxi brake rate, or at the max-effort `ExpediteExitDecelRate` when the routine stop no longer fits before the stop ring).

Every non-zero limit whose producer knows its room is floored this way in `ApplyMinLimit` (`FlooredLimitKts`), at what one 0.25 s pass can shed; only the 0-kt stops are meant to be instant.

It classifies each aircraft pair into exactly one `PairKind` and resolves it with a uniform **one-holds-one-goes** rule: exactly one aircraft of a close-range conflicting pair is held while the other proceeds — it never stops both. The deterministic holder per kind:

- **SameEdgeHeadOn** (opposite directions on one edge): the holder comes from the ground priority order (`SameEdgeHeadOnCall`): the lead chain, the global keys, then the callsign (`ResolveSameEdgeHeadOn`) — a "both stop" rule deadlocks once two routes resolve onto one single-lane segment.
- **Converging merge** (routes share an upcoming node from different edges, then often continue on one shared lane): the holder comes from the ground priority order (`ConvergenceHolder`): the lead chain, then physics (an aircraft that cannot stop short of the node goes), the global keys, the later ETA to the node, the right-hand rule and the callsign. The other proceeds through the intersection first and the holder follows in trail.

  The closing-proximity safety net is merge-aware (`ApplyConvergenceClosing`) — without it the symmetric closing check pinned **both** aircraft at the merge (the OAK U/W node-17 JSX177-vs-SWA897 deadlock), because at a true merge there is no lateral room for the wingspan-bypass to open. The order's ETA to the node stands in for controller merge precedence (7110.65 §3-7-2/§3-7-3, FOLLOW/BEHIND).
- **Crossing** (paths cross, no shared node): mutual stop → one aircraft holds while the other proceeds. The holder is chosen by `ChooseMutualStopHolder`, in order: a live-traffic shadow is never held; otherwise, when the geometry shows a clear follower — the other aircraft nearly dead-ahead of it (off-nose angles differ by ≥ `FollowerLeadOffNoseMarginDeg`) — the follower holds and the lead (which moves away as it proceeds) goes first, the auto equivalent of FOLLOW/BEHIND (7110.65 §3-7-2.a). This stops a follower being released *through* the stopped aircraft it is trailing when both merge onto one lane (the OAK TE `949→1` drive-through, issue #224).

  Near-symmetric geometry (a true perpendicular crossing / head-on) goes to the ground priority order: the lead chain, the global keys (runway rank and a `FOLLOWG` follower keeping its place among them), the later ETA to where the tracks meet, the right-hand rule, the callsign ([conflict-and-visual-detection.md](../conflict-and-visual-detection.md), Ground priority order).

  A pair within `HeadOnTieBreakDeg` (15°) of reciprocal, or one where both or neither have the other on their right, has no ETA or right-hand holder. The geometric rule comes first because a mutual stop limits only the holder: a FOLLOWG follower with a crossing aircraft dead ahead must stop for it, never hold it mid-crossing and drive into it.

- **Parallel-lane pass** (two movers whose tracks are within `ParallelTrackToleranceDeg` = 20° of parallel or anti-parallel, each with more lateral room from the other's track than `RequiredLateralClearanceFt` — half-spans plus `WingtipBufferFt` — both now and projected along each aircraft's current route-segment bearing over the longer of the pair's stopping times, capped at 12 s, without crossing that track in between): no holder at all.

  `HasParallelTrackLateralRoom` gates both the closing distance rule in `ComputeClosingLimit` (which otherwise trails a moving obstacle at 5 kt inside ~255 ft and stops inside ~155 ft by straight-line distance) and the head-on rule in `ResolveHeadOn` (300 ft ring, ≥ 150° heading difference, no lateral test of its own).

  Measured at SFO (GC 28/01 bundle): taxiways A and B are ~160 ft apart and opposite-direction passes bottom out at 238 ft, inside both rings, so a B738 on B crawled for 65 s and stopped for 20 s while three aircraft passed on A. A same-corridor head-on has ~0 lateral offset and still holds; a crossing more than 20° off parallel keeps the distance rule.
- **Pushback vs mover** (a pusher and a taxiing aircraft that would each stop for the other): holder = the taxiing aircraft (`TryResolveGiveWayToPushback`, reason `give way to pushback`); the push completes under the graduated closing limit. A running push against a routed taxier is judged by their swept paths first ([conflict-and-visual-detection.md](../conflict-and-visual-detection.md), A push against a routed taxier).

  Inside the pair's collision distance the pusher's closing limit is also 0 — a head-on pusher and mover with no lateral room inside ~140 ft is a genuine wedge that only the controller (a new clearance, `BREAK`) resolves, the same residual class as the single-lane head-on below.

A residual mutual proximity-stop is still possible in pathological geometry, but is usually a **routing-layer** issue, not a detector one: two independently-resolved routes assigned opposing directions on a single-lane segment (AMX669 / SKW3404-vs-SWA2208 class) deadlock *correctly* — one holds until the routing or controller resolves it. That is a separate pathfinder concern.

When the navigator appears "stuck", check `Ground.SpeedLimit` and the `[Classify]` / `[Pair]` diagnostic log lines before assuming a navigator bug. The controller's way out is `BREAK`, or `RES` to the stalled aircraft: `GroundCommandHandler.TryResumeTaxi` treats a detector cap at or below `SlowTaxiSpeedKts` (5 kt) on an aircraft that is not held as a stall and breaks the conflict for the same 15 s; a higher cap is trail-speed behind moving traffic, and a bare `RES` to it (not stalled, not held, an active route) is not a release but a pre-clear of the route's next taxiway or spot hold short (`TryPreClearNextTaxiwayHoldShort`), refused "Aircraft is not held" only when it has no route.

### Snapshot round-trip of the active primitive

`GroundNavigator.ToSnapshot` / `FromSnapshot` persist the active `PathPrimitive` and its progress in `GroundNavigatorDto.Playback` (`GroundNavigatorPlaybackDto`: the primitive as a `PathPrimitiveDto` tagged `Straight` / `Bezier` / `SlowTurn`, the playback and entry-blend values, whether an entry-alignment turn is holding back the segment's own primitive, the orbit-guard turn total, `HeadingAfterLastTickDeg` and the entry-alignment aim). `HeadingAfterLastTickDeg` is the heading the previous navigator tick ended on, set only where physics steers on the ground (the ramp turn model, not a helicopter) and null otherwise, before the first tick and in an older snapshot; it is not written while null, so a snapshot without it serializes byte for byte as before (yaat-server pins snapshot 0's hash), and a restore resumes the orbit guard's turn count where the live run would. The held-back primitive itself is not saved; it is rebuilt from the segment.

`FromSnapshot` holds the saved playback instead of installing it: the owning phase's next segment set-up resumes it when that segment's end node matches the saved target node, and drops it otherwise (as does the first navigator tick). `ToSnapshot` writes the held playback while nothing is set up yet, so a snapshot taken between a restore and the first tick stays lossless.

Every navigator user resumes this way: `TaxiingPhase.FromSnapshot` forces `_initialized = false` so the next `OnTick`'s set-up resumes it, and `CrossingRunwayPhase`, `RunwayExitPhase` and `ClearRunwayPhase` restore their saved navigator (not a fresh one) before their first set-up, and a graph-taxi `LineUpPhase` plans its route again from the saved start pose and sets the saved navigator up on the saved segment.

A restore mid-turn therefore continues the same arc at the same progress, matching the uninterrupted run. A snapshot without `Playback` (written before the field) restores as before: the rebuilt Bézier's first tick projects the live position onto the curve (`ClosestT`) and continues from there (Invariant I8). A free-space first leg re-anchors its line on the live position too, since `TaxiRoute.FromSnapshot` rebuilds the virtual node at its *original* coordinates.

**Two exceptions round-trip.** The first is the establish-straight gate: `GroundNavigatorDto.ReacquireGateArmed` carries the decision `SetupSegment` made (see Re-acquire speed), because re-deciding it from the restored speed would arm or disarm it differently. A snapshot written before schema 59 reads it false, so its straight restores unarmed. The chord chain and its lead are rebuilt from the route, not serialized.

The second is the aimed line over a fillet. `GroundNavigatorDto.OnAimedLineOverFillet` records that the current fillet segment is being flown as the straight a node-aimed arc handed over on, and `SetupSegment` rebuilds that straight from the saved segment anchor (`SegmentFromLat/Lon`) to the fillet's to-node instead of the Bézier the aircraft is not standing on.

Adding new navigator runtime state means deciding whether it must round-trip; most curve state is deliberately reconstructed, not serialized.

---

## Key files

| File | Role |
|---|---|
| `src/Yaat.Sim/Phases/Ground/GroundNavigator.cs` | The navigator's spine: `NavigatorResult`, `NavTickDiag`, every field, constant and property, `Log`, `ThrowOnOrbit`, `ThrowOnTeleport`; the other files are partials of the same class, found with `rg -n "<member>(" src/Yaat.Sim/Phases/Ground/GroundNavigator*.cs` |
| `src/Yaat.Sim/Phases/Ground/GroundNavigator.Setup.cs` | `SetupSegment`: compiles each segment's primitive, gates entry alignment, logs the setup |
| `src/Yaat.Sim/Phases/Ground/GroundNavigator.Snapshot.cs` | `ToSnapshot` / `FromSnapshot`, resuming a restored playback, building a navigator for a replan |
| `src/Yaat.Sim/Phases/Ground/GroundNavigator.EntryAlignment.cs` | The entry-alignment arc and roll-in line, and the handover onto the aimed line |
| `src/Yaat.Sim/Phases/Ground/GroundNavigator.TurnAbout.cs` | Taxiway turn-abouts: solving them from rest or rolling, runway-crossing checks, braking, holding and the unable |
| `src/Yaat.Sim/Phases/Ground/GroundNavigator.TurnAboutGeometry.cs` | Turn-about geometry: square stop lines, junction pavement bounds, roll-out holds, re-aims past a bend, jogs, ramp-lane reversals |
| `src/Yaat.Sim/Phases/Ground/GroundNavigator.FirstTurn.cs` | `FirstTurnFrom`: a dry run of `SetupSegment` over a stand-in route from a pose at rest (throwaway aircraft and navigator, `InDryRun` silences logging), returning the first turn laid (`FlownFirstTurn`: brake leg, slow turn, pending reversal, held-unable); the tug planner's taxi-out check reads it ([pushback.md](./pushback.md)) |
| `src/Yaat.Sim/Phases/Ground/GroundNavigator.Steering.cs` | Nose steering: pure pursuit, pre-turn blend, chord chains, lone bends, the route walk, nudges, the orbit guard |
| `src/Yaat.Sim/Phases/Ground/GroundNavigator.Tick.cs` | `Tick` and the primitive ticks (`TickStraight`, `TickBezier`, `TickSlowTurn`): arrival at the node |
| `src/Yaat.Sim/Phases/Ground/GroundNavigator.Speed.cs` | Target speed from corner, arc and braking limits, `BuildSpeedConstraints`, `ClampBySpeedLimit`, `UpdateDiag` |
| `src/Yaat.Sim/Phases/Ground/ChordChainPursuit.cs` | Gentle-curve speed cap (circumradius, 0.13 g) and the chord-chain steering lead: which nodes lead, the chain tangent, the lead angle |
| `src/Yaat.Sim/Phases/Ground/LoneBendArc.cs` | A 15°–45° bend between straights as a tangent arc: its radius from the apex budget, tangent points, steer and tangent bearing along it, and its curve speed cap |
| `src/Yaat.Sim/Phases/Ground/PullClearLeg.cs` | The way out past a runway's exit bar to a turn-about point and back: where the point lies, whether the type fits, and the whole route put together (`Compose`) |
| `src/Yaat.Sim/Phases/Ground/GroundNavigator.PullClearRun.cs` | `FlyPullClear`, the dry run of that way out and back that judges each place to turn about |
| `src/Yaat.Sim/Data/Airport/TaxiRoute.TurnAboutPoints.cs` | `IsTurnAboutPoint`: a virtual node the route comes straight back from |
| `src/Yaat.Sim/Phases/Ground/TurnAboutFit.cs` | A type's gear fit for a turn about on a taxiway, its turn-about radius and its taxiway half-width, shared with the taxi gate |
| `src/Yaat.Sim/Phases/Ground/PathPrimitive.cs` | Immutable straight / Bézier / slow-turn primitives |
| `src/Yaat.Sim/Phases/Ground/PathPrimitiveBuilder.cs` | Segment → primitive compilation (GroundArc Bézier → PathPrimitiveBezier) |
| `src/Yaat.Sim/Phases/Ground/TaxiingPhase.cs` | Owns the navigator; route management, hold-short / crossing / clearance / parking |
| `src/Yaat.Sim/Phases/Ground/TaxiingPhase.Log.cs` | `TaxiingPhase`'s `[LoggerMessage]` methods (`TaxiingPhaseLog`), in a sibling file because the class is large ([logging.md](../logging.md)) |
| `src/Yaat.Sim/Phases/Ground/RouteCrossings.cs` | Where a taxiing aircraft is against its route's runway bars: the cleared crossing ahead, and the runway it is crossing or getting clear of |
| `src/Yaat.Sim/Phases/Ground/GroundStopBraking.cs` | Stop-braking choice (taxi rate, firm rate, backstop) and the led stop curve, shared by `FOLLOWG`, `GIVEWAY` and the uncleared-bar cap |
| `src/Yaat.Sim/Phases/Ground/RunwayExitPhase.cs` | Owns a navigator over the virtual exit route |
| `src/Yaat.Sim/Phases/Ground/CrossingRunwayPhase.cs` | Owns a navigator over the crossing route |
| `src/Yaat.Sim/Phases/Ground/FollowRoutePlanner.cs` | `FOLLOWG`'s planner and joinability probe: the lead's path (trail, current edge, remaining route), where the follower's route starts (`StartOf`), where it merges onto the lead's path, the re-plan (`Replan`, forbidden first move), whether the lead was re-routed (`LeadRouteMatchesPath`), and the along-path gap |
| `src/Yaat.Sim/Phases/Ground/FollowingPhase.cs` | The ground follow itself: owns a navigator over the follow route or a clearing route, re-plans at nodes and on a lead re-route, brakes along a lost route, gives way at the merge, keeps the gap along the path, stops at runway bars |
| `src/Yaat.Sim/Phases/Ground/FollowingPhase.AutoCross.cs` | Which runways a follow may cross: its crossing clearance's and auto-cross's, less those an `HS` holds |
| `src/Yaat.Sim/Data/Airport/TaxiRoute.cs` | The route the navigator follows (segments, hold-shorts, index) |
| `src/Yaat.Sim/Data/Airport/AirportGroundLayout.cs` | `GroundArc` bezier fields, `DirectionalEdge` bearings, `MaxSafeSpeedKts` / `SafeSpeedForRadiusKts` / `SpeedProfile` / `TraversalSeconds` |
| `src/Yaat.Sim/AircraftCategory.cs` | All category performance constants (taxi/turn/decel/nose-wheel/corner speeds) |
| `src/Yaat.Sim/GroundConflictDetector.cs` | Per-tick speed-limit capping the navigator honors |

## Related docs

- [`./fillet-generator.md`](./fillet-generator.md) — the Bézier arc geometry the navigator follows.
- [`./pathfinder.md`](./pathfinder.md) — how the `TaxiRoute` is resolved.
- [`../landing-and-runway-exit.md`](../landing-and-runway-exit.md) — landing rollout, runway exit, virtual segments, anti-patterns.
- [`../phases.md`](../phases.md) — phase base contract, lifecycle, auto-append, command acceptance.
- [`../tick-loop.md`](../tick-loop.md) — per-tick order (phases before physics; conflict detection between).
