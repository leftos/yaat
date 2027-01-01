# Pushback and tug moves

A tug move — every `PUSH` form, `PUSHM` and `PUSHP` — is a **separate ground-movement mechanism** from the taxi pipeline (fillet → pathfinder → navigator). A tug attached to the nose gear pushes the aircraft tail-first or pulls it nose-first across the ramp; it never uses `GroundNavigator` or the taxiway graph route. The move is **planned** as a chain of moves, each move is **flown** by its own `PushbackPhase`, and one **motion body** does the steering for both.

Core code:

| Piece | Where | Role |
|---|---|---|
| `TugKinematics`, `TugMove`, `TugMoveProgress`, `TugGridStep` | `src/Yaat.Sim/Data/Airport/TugKinematics.cs` | The motion body: pure, deterministic, no aircraft state. Used by the planner to simulate and by the phase to steer. |
| `PushbackPose`, `PushbackLegKind` | `src/Yaat.Sim/Data/Airport/PushbackPose.cs` | A pose (position and nose heading) and the leg kind it travels in, shared by the tug planner, `PushbackPhase` and the layout's ground outline. |
| `TugMovePlanner`, `TugGoal`, `TugRequest`, `TugPlan`, `TugAmendment` | `src/Yaat.Sim/Data/Airport/TugMovePlanner.cs` | Turns goals into a chain of moves, simulates every candidate, drops the unflyable or unsafe ones, keeps the best. |
| `TugPathCheck` | `src/Yaat.Sim/Data/Airport/TugPathCheck.cs` | The flown-path check: runways, holding positions, the hold band, then the overshoot past the goal taxiway (taxiway goals) or movement-area pavement the move was not sent to (other goals). |
| `TugTaxiOutCheck`, `TaxiOutQuery` | `src/Yaat.Sim/Data/Airport/TugTaxiOutCheck.cs` | A bare push's taxi out: whether the first turn the taxi navigator flies toward the stand's usual taxi out from the push's end keeps every aircraft at its stand at the sweep floor (the either-way judgement of the first turn onto the taxilane when the stand has no usual taxi out, no route toward it, a brake leg first or a held turn). The planner prefers an end where it does. |
| `UsualTaxiOut` | `src/Yaat.Sim/Data/Airport/TugUsualTaxiOut.cs` | The way a stand usually taxis out: its lead-out lane to the one end that meets a movement-area taxiway, with the lane's bearing into that end. |
| `GroundNavigator.FirstTurnFrom` | `src/Yaat.Sim/Phases/Ground/GroundNavigator.FirstTurn.cs` | A dry run of `SetupSegment` over a stand-in route: the first turn the navigator lays from a pose at rest, with no shared state touched and nothing logged. The taxi-out check reads it. |
| `TugTaxiwayClearance`, `AirplaneDesignGroups` | `src/Yaat.Sim/Data/Airport/TugTaxiwayClearance.cs`, `AirplaneDesignGroup.cs` | The alley clearance: how far a candidate's outline reaches into the movement-area taxiways' object-free areas, and each taxiway's design group. |
| `TugLayoutIndex` | `src/Yaat.Sim/Data/Airport/TugLayoutIndex.cs` | The per-layout facts the planner's checks read on every plan (edges with names and hold-short contact, holding positions, headed parking stands, movement-area names per classification), built once per layout and shared by every plan; rebuilt when the layout's node, edge or arc count changes, so an in-place edit that keeps the counts is served stale. |
| `TugOutlineClearance` | `src/Yaat.Sim/Data/Airport/TugOutlineClearance.cs` | The planner's own copy of `GroundOutline.Clearance` without its per-call segment arrays: same segments, same arithmetic, same figure to the bit. |
| `PushbackPhase` | `src/Yaat.Sim/Phases/Ground/PushbackPhase.cs` | Flies one `TugMove`. `FlightPhysics.UpdatePosition` displaces the aircraft along `Ground.PushbackTrueHeading` (tail-first) when that field is set, along the nose otherwise. |
| `GroundCommandHandler.TryPushback` / `TryPushbackMulti` / `TryAmendPushback` / `InstallTugMove` | `src/Yaat.Sim/Commands/GroundCommandHandler.cs` | Resolves the command's targets to goals, plans, installs one phase per move plus the terminus phase. |
| `GroundCommandHandler.TryPushbackPast` | `src/Yaat.Sim/Commands/GroundCommandHandler.PushPast.cs` | `PUSHP`: resolves X and the stop past it, builds the leg chain along the push taxiway, installs the tow ([Push past a point](#push-past-a-point--pushp)). |
| `GroundCommandHandler.PushPastPhaseRefusal`, `EndTaxiForPush` | `src/Yaat.Sim/Commands/GroundCommandHandler.PushTaxiing.cs` | Which aircraft states a `PUSHP` starts from, and what it ends on an aircraft that taxied. |
| `GroundCommandHandler.CloseBehindRefusal`, `WarningsWithThoseBehind` | `src/Yaat.Sim/Commands/GroundCommandHandler.PushCloseBehind.cs` | The aircraft stopped in a `PUSHP` tow's way off a stand, whatever it is doing: refuses the tow or names whom it holds short of. |
| `GroundCommandHandler.FindPushPastOffers`, `FindPushPastOfferAt` | `src/Yaat.Sim/Commands/GroundCommandHandler.PushPastOffers.cs` | The points behind a stopped aircraft that `PUSHP` takes now, each with its finished command, for a menu to offer ([Push past a point](#push-past-a-point--pushp)). |
| `GroundOutline` | `src/Yaat.Sim/GroundOutline.cs` | The plan-view outline the conflict detector sweeps against parked neighbours. |

The client's ground view plans the same way for its "Push route…" preview ([ground-rendering.md](../ground-rendering.md)): `TugMovePlanner.Plan` on the client's copy of the layout, with the same parked neighbours, so the preview draws the path the aircraft will fly and refuses what the server would refuse, in the same words.

## Why a pushback is not a taxi route

A pushback happens in the **nonmovement area** (ramp/apron), under the tug and ramp control, along ramp lead lines — not along ATC-controlled taxiway centerlines (7110.65 §3-7-2 NOTE 2; PCG *movement area* excludes ramps).

Modeling it as a tail-first A\* taxi over the movement-area graph is wrong: it can route the aircraft onto a real taxiway and back to reach a ramp spot. A tug move goes **directly** to its goal, and the flown-path check refuses one that would put the aircraft on pavement it was not sent to.

A `PUSHP` given to an aircraft on a taxiway is on the movement area, so it needs ATC approval there, unlike a push on the ramp.

> This was GitHub issue #233: `PUSH $5A` at SFO gate D2 graph-routed ~999 ft down taxiway T5 onto taxiway Alpha and reversed back — instead of the 529 ft direct reverse.

7110.65 and the AIM carry no pushback or towing procedure at all. The governing FAA document is **AC 00-65A** (*Towbar and Towbarless Movement of Aircraft*); tow speed ceilings come from **ISO 20683**. Every constant below that is not a citation is labelled a judgement call in the code.

## The motion body — `TugKinematics`

The reference point travels along the aircraft's own axis: the main gear cannot slide sideways, so on a push the nose is the reciprocal of the direction of travel and on a pull the nose *is* the direction of travel. There is no in-place pivot and no crab.

- **Steering is by curvature, never by rate.** Over a step of `d` feet the direction of travel turns by at most `d / R` radians. A stopped aircraft never rotates (from rest it turns only by its length travelled over `R`, never on the spot), and the path does not depend on speed.
- **Each step is an arc on one fixed grid.** The travel turns linearly from `ψ0` to `ψ1` over the step (constant curvature, at any point within it), the reference point moves along the arc's chord (`ChordTravelDeg`) and the pose ends on the tangent `ψ1`. The grid step is `TugKinematics.GridStepFt` = 1 ft; a step that would carry a straight or a turn past its end is cut to what is left of it (`DistanceToEndFt`).
- **Turn radius per type** (`TurnRadiusFt`; judgement calls): routine `R = WheelbaseFt` (45° of nose-gear steering, from `FaaAircraftDatabase`); tight `R / tan 67.5°` (≈0.41 × wheelbase; B738 ≈ 21 ft). A type with no wheelbase falls back by category: Jet 50 ft, Turboprop 30 ft, Piston 7 ft, Helicopter 10 ft.
- **Move shapes** (`TugMove`, one continuous push or pull):
  - `Straight(distanceFt)` — along the travel it started with.
  - `ToPoint(point)` — pursues the point; ends within 1 ft, or within 3 ft once the point is abeam or behind.
  - `ViaLine(linePoint, lineTravelDeg, stopAt?)` — captures the line with the **roll-out law**: commanded course `χL − sign(e)·θ(e)`, θ = 90° when |e| ≥ R_c, else `acos(1 − |e|/R_c)`, `R_c = 1.15 R`; within 5 ft of the line θ blends linearly to zero so a captured line followed to a far stop does not chatter.

    The aircraft turns in at up to 90°, flies straight, rolls out on an arc — the shortest lateral S-curve. With `stopAt` it completes only once it has captured the line (|e| ≤ 1 ft, |Δχ| ≤ 1°) **and** reached the stop's along-line position; a move that reaches the stop first carries on until it captures and the planner then judges the overshoot. Without `stopAt` it ends at capture.
  - `TurnTo(facingDeg)` — a constant-radius arc until the nose is exactly on the facing (the last step lands on it, at every step size). An exact 180° change turns whichever way `GeoMath.TurnHeadingToward`'s normalisation lands the raw difference (+180 goes right, −180 goes left), so the side depends on the two headings' numbering, not on room.
- **Flags**: `Tight` (tight radius), `Creep` (3 kt over the last 30 ft, `PushbackPhase.AlignCreepFt`), `DwellBefore` (this move reverses the previous one).
- `Simulate(start, moves, type, stepFt)` flies the chain with fixed steps (the planner's `TugMovePlanner.StepFt` is `GridStepFt`), cutting the step that completes a straight or a turn, and returns per-move traces: samples about every 5 ft, completion, path length, maximum travel deviation, end pose, and for a line move the end cross-track, travel error and overshoot. The travel budget per move is a straight's distance + 1 ft, a turn's 2πR + 50 ft, else max(3 × direct distance, 600 ft); a move that exceeds it is unflyable.
- **The planner and the runtime fly the same grid.** `TugKinematics.Fly` moves the runtime a sub-tick at a time along the arcs `Simulate` steps: each grid step is steered from the grid point it begins at, a sub-tick can end part-way along it (`TugGridStep`, held in the move's progress), and a move completes only on a grid point. They agree by construction for every move shape, so judge a new completion rule at grid points only.

## The planner — `TugMovePlanner`

**Input** (`TugRequest`): the start pose, whether the aircraft is on a stand, the type, the goals in order, an optional final facing that overrides the last goal's, the kind of the move under way when re-planning a tow (`PreviousKind`, so a first move of the other kind dwells), the parked neighbours (`ParkedNeighbours`, required — see the plan-time sweep below) and the ones beyond their reach (`DistantNeighbours`, required; empty when the caller has no view of them).

**Goals** (`TugGoal`):

| Goal | From | Facing | Stop |
|---|---|---|---|
| `Spot(node)` | `PUSH $spot`, `PUSHM $spot`, `#spot-node` | nose-out along the sub-lane toward the parent taxiway (`TryGetSpotOutboundHeading`) | a half-fuselage behind the mark so the nosewheel sits on it; a staging point a further clamp(0.75 × length, 40, 100) ft behind (`SpotStopGeometry`) |
| `Stand(node)` | `PUSH @gate`, `PUSHM @gate`, `#parking/helipad node` | the stand's own heading; **takes no facing** | the node |
| `AtNode(node, facing?)` | `PUSHM #node` | as given, or whatever the move leaves | the node |
| `TaxiwayLine(exit, twy, facing)` | `PUSH <twy> <facing-twy>`, `PUSH <twy> FACE/TAIL` | `<facing-twy>`: along the taxiway, nose toward its junction with the facing taxiway (`FacingTaxiwayName`), either direction; `FACE/TAIL`: the taxiway's edge direction nearest the hint | `<facing-twy>` with the junction near: nose tip one routine turn radius short of the junction; otherwise floating — stops once lined up (rule 7) |
| `StraightBackTo(exit, twy)` | bare `PUSH <twy>` | the lead-in's bearing (lead-in junction), the stand heading (across, or filleted end) or along the taxiway (alongside) | see below |
| `Facing(deg)` | `PUSH FACE/TAIL` | as given | — |
| `Clear()` | bare `PUSH` | the stand heading | `SimplePushbackDistanceNm` back |

Every facing is **true**; the handler converts the controller's magnetic cardinal first.

**Output** (`TugPlan`): the moves with their simulated traces, the end pose and `Warnings` (what the plan could not avoid or the RPO may not have meant, as data: `TugFoulsTaxiwayWarning` — taxiway, the outline part reaching in deepest, peak penetration — and `TugLongPushWarning` — taxiway, tow distance rounded to 50 ft; empty when there is nothing to say).

It also carries `FacingJunctionFt` (for `PUSH <twy> <facing-twy>`, how far the facing taxiway's junction lies from where the push ends; null for every other push), with `FacingTaxiwayIsFar` true past `FarFacingJunctionFt` = 1,500 ft.

The handler turns these into the RPO-only readback notes (below). A refusal returns null with the message the controller sees.

**Pass-through hints (`PUSHM`).** A `PUSHM`'s last target is its only arrival. Every earlier target (`Goals[0..n-2]`) is a **hint**: the tow passes it and keeps moving, with no stop, creep or realign there. The last goal is planned from the start pose with the first goal's context (the stand push-off, `IsLaneGoal`, the T0 candidates). `TugPlanBuilder.Judge` checks the hints as a step separate from the refusals and records a miss as `TugVerdict.HintMiss`.

A candidate passes when the reference point comes within half the wingspan of each hint's stop point (`TugGoalResolver`'s stop: a spot's rest point, otherwise the node or marked point), in order, before the candidate's last reversal, or anywhere along the path when it never reverses. A hint with a forced kind (`$7A/PULL`) must be passed during a move of that kind.

A hint miss opens the keep pools the way a neighbour drop does (`TugChoiceTally.HintDropped`), so the stepped and extended candidates are tried as well, and the usual ranking picks among the survivors. When no candidate passes, the fallback plans the hint as its own goal with `PassThrough` set (no staging point and no creep, through the full template, lane and alley machinery), then plans the arrival from there. There is no backtracking.

The hint's pavement exemptions (a `#node` on a taxiway) cover only the tow onto it, never the arrival. SFO F8 B738 `PUSHM $7A $7B` flies the same plan as `PUSH $7B`: four moves, one reversal, crossing the ramp 37 ft from 7A's rest point (7B is abeam 7A on a parallel sub-lane, so no plan reaches it without a reversal).

SFO C9 `PUSHM $5A $5B` takes the fallback, since `PUSH $5B` comes no closer than 145 ft to 5A. A search of 252 SFO stand-to-spot-pair plans found 106 that take the fallback, all reversing at the hint, at about 0.3 s a plan.

**Rules**, per goal (a `PUSHM` plans its hints and last goal as above):

1. **Stand start.** Off a stand the first move is `Push Straight(½ fuselage)` (the same half-fuselage `HasLeftTheStand` uses), and the next move must be a push. `Clear` and `StraightBackTo` are straight pushes already and carry no separate push-off. A `Node` goal ahead of the nose off a stand is refused.
2. **A goal with a facing F** (spot, stand, node with a facing, or the last goal with an explicit facing) is reached along the approach line through its stop along F, from either side. The **side test** only orders the candidates: pull first when the stop is within 90° of F as seen from the aircraft, else push first; within 5° of 90° the push side goes first (SFO's 6A/6B sit exactly abeam, where a foot of end error flips the test).

   Three templates per side: **T1** the side move straight onto the line (a spot push stops at the staging point, then a creep pull onto the stop); **T2** the other kind onto the line first, then T1; **T3** a three-point turn — the other kind turns the nose to F ± 90°/60°/30°, then T1 — built when the nose has to rotate more than 30°. The final pull onto a spot is always a `Creep`. A dead-end stop off a stand (rule 7) also gets **T3N push-near** candidates: the push-off, a straight push back along the stand heading to the push-near point (where the reference point comes within one routine turn radius of the goal's line, or its closest approach to the stop when the heading moves away from it; none when the heading runs nearly parallel to the line or the point lies within the push-off), then each faced template from there. The planner logs `push-near point {AlongFt} ft back along the stand heading` at debug.
   - **Straight-then-line** (a *lane goal*: a spot reached off a stand, the plan's first goal). Besides T1–T3, each side gets a **T0** candidate: the push-off, a straight push back along the stand's lead-in line, then a push capturing the spot's lane (push side: on to the staging point, then the creep pull; pull side: capture floating, then the creep pull along the lane onto the stop).

     The straight ends where a pivot onto the lane lands tangent on it: `R_c·tan(Δ/2)` short of the lane along the push line, `R_c` the roll-out radius (1.15 × routine) and Δ the pivot from the push travel onto the lane — one `R_c` for a square pivot.

     The lane is where the push ray first crosses a straight, non-ramp edge carrying one of the spot's own lane names, else the ray's intersection with the approach line. No T0 is built when the lane is closer than the lead or the pivot exceeds the 150° wander bound.
   - A candidate is **dropped** when it breaks rule 1, or when a same-kind run without a turn wanders more than 150° from where it started (an extended straight or a multi-point path is exempt — its bound is the lane turn + 10° — so D2 → 5A's 152.9° lane can be reached in one capture; a loop; set so a stand push can pivot onto a lane in one capture — SFO F8 → 7A pivots 133°, E12 → 7B 123°).

     It is also dropped when a move exceeds its budget; the last move ends more than 2° off the facing or 3 ft off the line; a move onto a stop point runs more than 3 ft past it (a push onto a staging point, 100 ft); for a lane goal, the final pull onto the lane swings the nose more than 5° past the lane heading before turning back (`MaxPullPastLineDeg`, the S-bend on the pull); or it fails the flown-path check.
   - A candidate dropped only because its final line pull overshot the stop by at most `(1 + 1.15) × R` (2.15 routine radii: a 90° turn-in plus the roll-out, the most one line capture can need) is retried once with a straight of the kind before the reversal, 1.5 × overshoot + 10 ft, inserted before the reversal.
   - Among the survivors: fewest reversals; then, for a plain tow with parked neighbours, every candidate whose room is within `TugPlanBuilder.ClearanceTieBandFt` = 5 ft [J] of the roomiest counts as tied. The room is the least, over the neighbours, of the candidate's clearance to each one capped at that pair's wingtip buffer (`GroundOutlineSweep.PairWingtipBufferFt`: 10 ft when both aircraft are ADG I or II, else 25 ft; `TugNeighbourClearance.RoomFt`). Room beyond the pair's buffer is surplus, so candidates that all keep it tie. The stand push-off's length still adds the flat 25 ft `WingtipBufferFt`.

     Clearance never buys an extra reversal or move above the floor — a crew will not add a push-pull for wingtip margin at a stand built for a straight push — and this tie also applies in the plain-tow fallback pools.

     A T3N push-near candidate outranks any other with as many reversals, so it comes after the room filter above and the taxiway-clearance key, and ahead of the empty-stands key below.

     Then come shortest path, then template order. The exception is that a lane goal ranks by path length plus 4 ft per foot of the largest lateral departure of the reference point, nose or tail from the stand's lead-in line before the reference point comes within one routine radius of the lane (so the push goes straight back toward the lane before it pivots), and a `TaxiwayLine` goal ranks by least total nose rotation (differences over 1°), then shortest path.

     A refusal is reported only from candidates whose shape was sound — a candidate that was never a way to fly the move does not name the pavement it would have crossed.
   - Turns the planner invents (T3, line captures) always use the routine radius; `Tight` is only for an explicit `PUSH FACE` that rotates the nose more than 135°.
   - The chosen candidate then goes through the **alley clearance** (below), which may swap it for one that stays clear of the taxiways' object-free areas.
   - D15 `PUSH $6A` (B738): the pull-side T0 wins — push-off, straight push, push capturing the 6A lane, reversal, `Pull ViaLine` creeping onto 6A; four moves, one reversal, done in 126 s flown. `PUSHM $6A $6B` passes 6A as a hint: the pull onto the 6A lane is no longer a creep and carries on through 6A (6A and 6B sit abeam, so the reversal there stays), then `Push ViaLine` onto the 6B lane and `Pull ViaLine` creeping onto 6B.

     The path is within 2 ft of the old stop-at-6A plan. The outline's nearest point to taxiway A's centreline (the nose) is 172.9 ft planned, 173.6 ft flown — outside A's 121.5 ft ADG IV half-width plus the 5 ft margin.
3. **`Node` with no facing.** Push when the node is more than 90° off the nose, else pull; shape `ToPoint`.
4. **`Facing`.** Push-off, `Push TurnTo(F)` (`Tight` over 135°), then a straight push for whatever remains of the simple pushback distance.
5. **`Clear`.** `Push Straight(SimplePushbackDistanceNm)`.
6. **`StraightBackTo`** — a bare `PUSH <twy>` splits on one angle, `AcrossAngleDeg` = 45° (a judgement call; the two measured cases are OAK gate 25 `PUSH TE`, whose TE edge meets the push at 31.5° 645 ft back, and SFO B12 `PUSH A`, crossing A at 76° 417 ft back):
   - **Lead-in junction** (tried first): the aircraft is on its stand, X is a ramp taxilane (a movement-area taxiway skips this stage), the request is not `PUSHF`, and the stand's own `RAMP` lead-in (at most 400 ft, through no other stand or taxiway) reaches a node carrying a straight edge of X → push-off, then a push along the lead-in onto that junction node, held there with the nose on the bearing from the lead-in's previous node to the junction (the tail faces X, so it does not reach into X's lane). The candidates are the faced-node-goal candidates, ranked and judged as for a faced goal, kept only when clear of every protected taxiway's object-free area, passing the bare push's own checks, and made of pushes alone: a candidate that needs a pull falls through to the stages below. Read back as across (SFO SKW5564 `PUSH A` from spot 7A; OAK gates 29, 31 and 32 take it where it fits).
   - **Across**: the push ray crosses a straight centreline edge of the taxiway at ≥ 45° within 2,000 ft → push straight back to it; the nose keeps the stand heading.
   - **Alongside**: otherwise, a straight edge running within 45° of the push direction whose nearest point is behind the aircraft and within 2,000 ft → push-off, then a push onto that edge's line.

     The push ends at capture when that point already lies within 25 ft (`OnTaxiwayCorridorFt`, half an ADG-III taxiway's width; a judgement call) of any straight edge of the taxiway's extent. OAK gate 32 `PUSH TE` stops as soon as it is on TE, 8.7 ft off the piece beside the stand where TE bends.

     When the capture completes short of the taxiway it carries on along the line to the taxiway's nearest point (SFO B2 `PUSH M4`, issue #172: M4 runs 87 ft to the side of the push and starts 200 ft further back).

     Either way the aircraft ends **on** the taxiway with the nose along it.
   - **Filleted end**: neither of those holds, but the stand's own `RAMP` lead-in turns onto the taxiway's end through a fillet → push straight back and stop on the extension of the taxiway's end edge, nose on the stand heading, read back as across (`Push straight back to taxiway X`). It is tried only after Across and Alongside fail, so it never pre-empts a straight crossing. All of these must hold:
     - the aircraft is on its stand (the `ParkingSpot` stand, else the parking node within 5 ft), and the lead-in is followed over `RAMP` edges only, at most 400 ft, through no other stand;
     - the end node carries exactly one straight edge of X, and that edge runs ≥ 45° across the push;
     - the push ray meets that edge's line extended past the end node inside the fillet's corner: at most the measured taxiway-side tangent length plus `OnTaxiwayCorridorFt` past the end, capped at 100 ft;
     - the end point lies within `OnTaxiwayCorridorFt` of the lead-in's `RAMP` centreline.

     The aircraft ends past the end node, not on a taxiway edge, and `CurrentTaxiway` is X. There is no tail swing; `PUSH X FACE <dir>` does that. SFO F5 `PUSH T7A` (225 ft back, 45 ft past T7A's end), D3 `PUSH T5A` and UB5 `PUSH UB1` are accepted; C3 `PUSH T5B` stays refused.
   - Otherwise: `Unable, taxiway X is not behind the aircraft`.
7. **`TaxiwayLine`.**
   - **`PUSH <X> <facing-twy>`**: the junction is the node joining X and the facing taxiway nearest the exit. The stop distance is one routine turn radius plus half a fuselage.

     When the exit lies within it of the junction, both directions along X away from the junction are candidates (the far side only when its stop is within `MaxGoalDistanceFt`): push-off, then `Push ViaLine` with the nose toward the junction, stopping with the nose tip one routine radius short of it; the one that turns the nose least wins.

     When the exit is farther, the facing is a **direction hint** only: one candidate, the push onto X's line through the exit with the nose toward the junction, ending as soon as it is lined up — never a tow along X toward a far junction. SFO D7 `PUSH A F1` stops about 79 ft (one routine radius) short of the A/F1 junction; off D10 and F3 the junction is past the stop distance, so the push ends lined up at the exit.
   - **Notes**, never refusals: a tow of more than `LongPushToTaxiwayFt` (500 ft) before the aircraft is lined up on X (every move but the last, plus the last up to its first sample within the capture tolerance) adds a `TugLongPushWarning`; a junction more than `FarFacingJunctionFt` (1,500 ft) from where the push ends sets `FacingTaxiwayIsFar`.

     Off F3, A's line lies ~1,285 ft across the ramp and F1 far along A, so both notes appear; off D10 the junction is 748 ft away and neither does. Both are judgement calls.
   - **`PUSH <X> FACE/TAIL`**, or a facing taxiway with no junction on X: push-off, then `Push ViaLine(L, floating)` through the exit node along the facing (`Tight` over 135°).

     **The dead-end stop.** When that one push keeps no candidate because the flown-path check refused it for running past a charted end of X (`TugPathRefusal.PastEnd`, the end the farthest reach was measured past; see Taxiway overshoot below), the goal is planned again as a faced goal (`ResolvedTugGoal.DeadEndStop`) stopping on that end, facing the goal's facing snapped to the end edge's line there — a faced push-pull onto the end, with the usual templates, ranking and checks (SFO C8 `PUSH Y FACE S`, G10 and spot 10 `PUSH A FACE N`, OAK 24 `PUSH TE FACE S`). A refusal measured abeam X, with no end behind it, stays a refusal (SFO G11R). The planner logs `the push runs past {Taxiway}'s end at {End}; planning a stop there facing {FacingDeg}°` at debug.
8. **Dwell.** `DwellBefore` is set on every move whose kind differs from the previous move's.

**Outright refusals**, for hints as for goals: a goal more than `MaxGoalDistanceFt` (2,000 ft, a UI mis-click guard, not an aviation rule) from where the aircraft will be (for a `PUSHM` target, from the previous target's point); a goal on a runway holding-position node (AIM 4-3-18.a.5; AC 00-65A §11.13). A `PUSHM` needs at least two targets, except one given to an aircraft already under tow (a redirect, below).

**Plan-time sweep (faced goals only).**

`TugRequest.ParkedNeighbours` is every `Rests` aircraft within 400 ft of the start pose, excluding the subject and any neighbour already inside the 0.5 ft slack at the start (that one is `OverlapRefusal`'s own message).

It is built by `TugParkedNeighbours.Build` over `NeighbourCandidate`s — the server maps its `AircraftState`s, the client's preview its `AircraftModel`s, both through `GroundConflictDetector.Rests`'s plain-input overload; `TugParkedNeighbours.RangeFt` = 400 ft is a search radius covering the 2,000 ft goal reach's neighbouring stands, not an aviation figure.

`TugRequest.DistantNeighbours` is the rest of them, `TugParkedNeighbours.BuildDistant`: the parked or held aircraft beyond that radius. They have no say in the first choice between a goal's templates; the path kept is judged against those within reach of it (`TugParkedNeighbours.IsWithinReachOfPath`), and a goal planned again past an aircraft in its way is planned around them too.

`TugPlanBuilder.Judge` (`NeighbourRefusal`) sweeps it against each candidate: every move from its own start pose together with the moves flown through before the first reversal, the same run the detector brakes for, with the same floor (`GroundOutlineSweep.FloorFt`: `max(0.5, min(buffer, clearance at start) − 0.5)`, the buffer by the pair's design groups, see "Parked neighbours").

A fouling candidate takes `TugPathRefusal(ParkedNeighbour, "Unable, the move to spot 5A would swing into SKW3398 at D1")`, ordered after `MovementArea`; `Choose` picks the best clearing candidate, and with none the refusal is what the RPO sees. Only faced goals (`TugGoalShape.Faced`: spot, stand, node-with-facing, `PUSHM` chains of them) are swept — they are the ones with a choice of template.

`Clear`/`StraightBackTo`/`TaxiwayLine`/`Facing` (a bare `PUSH`, `PUSH <twy>`) have one shape, so they are judged once, on the candidate kept. Past an aircraft held or holding (after its own push, say), which may move off, the push is accepted and the detector's creep-and-stop below holds the tug short of it, shown as the yield target (OAK 25/26).

The RPO readback says so: `TugMovePlanner.NotePassedNeighbours` adds a `(holds short of <callsign>)` note for each such neighbour the kept candidate passes inside the floor or overlaps (see the notes table). Past an aircraft at its stand the push is planned another way, below.

**When a neighbour dropped a candidate** (a faced goal off a stand, not a mid-push re-plan), the planner searches further before refusing, in pools tried in order and ranked by the usual keys.

The first pool is the **angled push-offs** (the first move a push turn of 15°, 30° or 45° with the tail away from the neighbour, `AngledPushOffsDeg`; it turns from the stand stop at full routine steer, where a real tug rolls straight a few feet first — at 45° a B738's nose tip swings ~35 ft sideways toward the terminal, and jet bridges and the terminal face are not in the layout, so that sweep is unchecked) and a longer straight push-off clear of it.

The second is the **extended straights** (the T0 straight lengthened in 20 ft steps up to 200 ft, turning the lane's way; each side stops at its first straight that swings past the lane turn + 10° or fails the path check).

Only when none of those keeps the floor within that bound comes the third, the **multi-point paths** (`T5`: push straight until the reference point is past the lane's centreline, push turn toward the lane, pull forward, push adjust onto the lane, creep pull — three reversals).

None of the extra pools is built when the half-fuselage push-off alone breaks the floor, since every one starts with it. The refusal is unchanged.

**Past an aircraft at its stand** (`TugParkedNeighbour.AtStand`: it is At Parking, so it will not move out of the push's way; one held or holding may). A plain push keeps its usual path only while the path keeps the floor from every such aircraft within reach of it, the distant ones included.

When it does not, `TryPlanAround` plans another way. It takes the first of these that passes every rule a plain plan passes and keeps the usual floor from all of them: the same push with a longer straight back (`MaxLongerStraightFt`, 100 ft in 10 ft steps, ending on the usual line facing the usual way; tried for a bare `PUSH` and a push that turns, not for another push that never turns); a faced stop exactly where the usual push ends, which is the same stop reached with a pull forward; and, for a push onto a taxiway, a faced stop elsewhere on it with the shortest tow. A bare `PUSH` with all of these refused, the tight pass included, tries an angled push (below).

**A bare `PUSH` also prefers an end it can taxi out from** (`TaxiOutChoice`, `TugTaxiOutCheck`). The stand's usual taxi out (`UsualTaxiOut`) is its lead-out lane to the one end that meets a movement-area taxiway. The check dry-runs the navigator's own first turn from the push's end toward it (`GroundNavigator.FirstTurnFrom` over a stand-in route from the end to that lane end), so the side and shape are the ones a TAXI would fly, then the reversal it holds when it turns about, sampled every `TugTaxiOutCheck.SampleDeg` (5°); the end clears when the outline keeps every aircraft at its stand at the pair's floor over that turn, anchored to nothing, and a turn the navigator does not lay clears. With no usual taxi out, no route toward it, a brake leg first or a held turn (no room to turn about) it falls back to judging the first turn onto the taxilane the end lies on, either way along it, and a way that clears keeps the end. When the kept end does not clear, the first longer straight back (above, tried from the usual push whether or not a neighbour dropped it) whose end clears wins; when none does, the kept end stands and the plan carries `TugTaxiOutBlockedWarning` naming the first aircraft in the way (`NoteTaxiOutBlocked` does the same for a bare push kept on a faced stop). It is never a reason to refuse, and every other goal, a forced plan and a plan without a layout skip it. The check logs under the `TugTaxiOutCheck` debug category.

The other stops are at most `MaxOtherStops` nodes of the taxiway within `OtherStopRangeFt` of the usual stop.

A way round may tow at most `MaxReplannedTowExtraFt` (1,000 ft) further than the goal's usual push; a longer candidate is dropped (`TowsTooFar`). The usual push is the one the goal keeps with no aircraft about (`MeasureUsualTow`), measured over the whole tow from the request's start, so a `PUSHM` is held over all its legs and each point it names, twice included, has its own measure (`ResolvedTugGoal.Index`). Every choice a plain goal makes is held to it: the first choice, a way round, the bare push's lead-in onto the taxiway and the dead-end stop.

One planning call flies each path once (`TugFlownPaths`): the traces of a candidate and their pavement verdict are kept for every set of neighbours tried and for the 10 ft pass, while what depends on the neighbours is judged afresh.

When no way round keeps the usual floor, `TightPlan` plans the request once more with `TightPass`: an aircraft at its stand may be passed as close as `TugMovePlanner.TightPassBufferFt` (10 ft; one more term of the sweep floor's least, so the floor is 9.5 ft), and every other neighbour keeps the usual floor.

That plan is accepted with `(passes close to <callsign> at <stand>)`, and `TugPlan.TightPasses` names the aircraft, which the detector holds the tow to alone (see Parked neighbours). With no plan even at 10 ft the push is refused naming the aircraft that decides it (`StandNeighbourBlocking`): `Unable, <the goal> would swing into <callsign> at <stand>`.

**Angled push** (`TugMovePlanner.AngledPush.cs`, `TugPlan.AngledPushDeg`). Before that refusal a bare `PUSH` tries a push angled from the stand: 2 to 8° in 2° steps, the tail swung away from the neighbour the straight back passes closest. The smallest angle whose end lets the taxi out clear (the first turn the navigator flies toward the usual taxi out, `TugTaxiOutCheck`) wins; else the smallest that keeps the floor, with `(taxi out blocked by <callsign> at <stand>)`; else the refusal stands. The readback leads with `Push back angled 2° left (nose northwest)` (spoken `push back angled two degrees left`), left or right being the side the tail swings seen from the cockpit, then the usual notes. A bare `PUSH` read back before it is planned (a later part of a compound) says `push back`.

A faced goal that the request's own neighbours leave no candidate, or whose candidate swings into an aircraft beyond them, is planned again around more of them in turn (`KeptPastNeighbours`, `FacedStopNeighbours`): the parked ones and any it swung into, then the distant ones within `FacedStopNeighbourRangeFt` (1,200 ft), then those at their stands alone.

Only when no set clears every aircraft is a path that swings only into one held or holding flown, and the plan names it with `(holds short of <callsign>)`. So a push to a taxiway, spot or stand, or a `PUSHM`, past an aircraft holding after its own push is accepted and waits for it, where one an aircraft at its stand decides is refused naming that aircraft.

Measured (SFO GC 28/01, `PUSH $5A` off D2 with an E75L at D1): the alley template's push leg swung to 23.4 ft against a 24.5 ft floor and the tow sat at 0 kt for 86 s; the planner pushes 100 ft further straight back before turning right onto T5A — 42.6 ft closest (on the push-off), ~125 s, one reversal.

With a B738 parked on F6, a CRJ7 off F5 (start 35.5 ft, row gap 12.1 ft, floor 12.1 ft) is accepted on a straight-then-line plan, 4 moves and 1 reversal, passing the B738 at 12.6 ft — the row's own wingtip gap, never closer. A B738 off F5 is still refused (its slide overlaps F6, so the row anchor does not count and the floor stays 24.5 ft).

No SFO stand-to-spot push with a neighbour needs `T5` (a sweep of 398 plans per type); it is pinned by a builder test. Planner and detector share the outline sweep, `src/Yaat.Sim/GroundOutlineSweep.cs` (`PathCrossPoses`, `FloorFt`), and the path subdivision (`TugPathSamples.Subdivide`), and neither skips a neighbour by its bearing: the detector sweeps a tug's outline against a parked or held neighbour wherever it lies off the direction of travel, abeam or behind included.

Their samples still fall on different grids (the planner's from the move's start, the detector's from the live pose every 2 ft), so `PathCrossPoses` splits any chord whose two ends could straddle a dip under the floor (either end within the chord's swing of it: the chord's length plus the mover's reach times its nose turn over the chord, in radians) in halves down to `GroundOutlineSweep.ChordRefineMinFt` (0.1 ft) and takes the least clearance along it. A clearance that reads NaN counts as a foul, and a non-finite along-distance throws.

A narrow dip is found to within about that much travel wherever the samples fall, and where the two judges put it differs by no more than that.

### Alley clearance — `TugTaxiwayClearance`, `AirplaneDesignGroups`

A push the command does not send onto a taxiway — a spot, stand or node goal (`TugGoalShape.Faced` or `ToNode`, `PUSHM` chains of them), not `PUSH <taxiway>`, bare `PUSH` or `PUSH FACE` — is held clear of the movement-area taxiways it passes: the aircraft's outline (fuselage, wing, tailplane; `GroundOutline` without the tug's lead) stays at least the taxiway's **object-free half-width** plus `ClearanceMarginFt` = 5 ft from that taxiway's centreline, all along the flown path.

An alley push is ramp traffic; the object-free area is the zone either side of a taxiway's centreline that traffic taxiing on it is designed to find clear.

- **Design group per taxiway** (`AirplaneDesignGroups.ForTaxiway`).

  The layout carries no ADG, width or object-free area, so each is derived: the smaller of the airport's group, read from its widest runway with a recorded width (the `HoldShortAnnotator` width buckets: < 75 ft I, < 100 ft II, < 150 ft III, < 200 ft V, else VI — 150 ft reads V because KOAK 30 carries MD-11s and B744Fs; no recorded width → VI), and the largest group whose taxiway-to-taxiway separation (`AirplaneDesignGroups.TaxiwaySeparationFt`, AC 150/5300-13B Table 4-1) fits the spacing to the nearest parallel movement-area taxiway.

  A parallel runs within 15° of the taxiway's heading within 400 ft of it; its spacing is the 12th-smallest of the per-25-ft-sample distances, the least distance that holds over at least 300 ft. Cached per layout and movement-area classification.
- **Half-widths** (`TaxiwayObjectFreeHalfWidthFt`, AC 150/5300-13B Table 4-1, whose basis is Appendix J.4.1: half the wingspan plus a lateral deviation and a safety buffer): I 44.5, II 62, III 85.5, IV 121.5, V 142.5, VI 167.5 ft. SFO's taxiway A is ADG IV (Y runs parallel 218 ft away, ≥ IV's 207 ft), so an alley push keeps its outline 126.5 ft from A's centreline.
- **What is measured.** A taxiway's centreline is its straight movement-area edges plus the arcs joining two pieces of the same taxiway; a fillet turning onto it from another taxiway or lane is not.

  Each piece is **clipped** where it lies inside a narrower-zoned taxiway's object-free half-width (5 ft stretches, judged at their midpoints): the part of a wider taxiway inside A's zone is A's, so a taxiway beyond A — SFO's D, ADG VI for want of a parallel, running up to and across A — never constrains an alley on the near side of A. A taxiway meeting one as narrow or wider is not cut.
- **Not protected**: the names the goal itself names, the taxiway straight behind the stand (`StandBehindExemptionFt`), and any taxiway whose zone the outline already reaches into at the goal's start pose.
- **Swing band** (every lane push, clear or fouling). The target turn is the signed shortest rotation from the start heading to the goal's final facing — the explicit `FACE`/`TAIL` heading when there is one, else the lane's nose-out. A candidate whose running signed nose rotation leaves `[min(0, target) − 100°, max(0, target) + 100°]` is dropped while another candidate survives; it never refuses a push.

  An explicit facing more than 150° away may be reached either way round (the band recomputed for `target ∓ 360°`); the lane's own nose-out is always reached turning the lane's way. It catches the 252–257° three-point swings (F5 → 7A with E1 occupied now turns 103° right) and leaves a nose-out start's back-out-and-in (±91°) and F8 `PUSH $7A TAIL W`'s clear 208° right turn alone.
- **Empty stands.**

  A candidate whose outline comes within `ClearanceMarginFt` of an empty stand's footprint (`TugEmptyStands`: a parked aircraft of the pushing type on the stand's heading, `GroundOutline`) ranks below a candidate that stays out when both have the same number of reversals (a tie-break after reversal count, before path length — a crew would not add a push-pull to avoid brushing an empty stand's box; aviation review), and never above one that fouls a taxiway less or keeps to the swing band.

  Stands every candidate enters anyway (the start stand's own push-off, the goal stand) count against none. It never refuses a push.
- **Choice.** When the candidate `Choose` picked stays clear it is kept. Otherwise the pool is every survivor plus, for a lane goal, the **fouling fallback** — the T0 candidates with the straight cut short in 10 ft steps, so the push pivots onto the lane earlier and further from the taxiway behind — and the best clear one, ranked as `Choose` ranks, wins.

  Only when none of those is clear does a lane goal add the **stepped** candidates (template `T4`): the push-off, a push straight of 0–120 ft in 20 ft steps (never longer than the T0 straight), a push turn through ⅓, ½ or ⅔ of the pivot, then the T0 lane capture, on either side — the way a tug driver pushes a little, turns a little and straightens on the lane instead of swinging the aircraft round; a clear stepped candidate wins over the fouling ones.

  The swing band already bounds every clear alley push plan (`SfoAlleyPushSwingSweepTests`, Nightly, pins it over every SFO stand, spot and type; aviation ruling, YAAT-176), so the overswing filter is no guard for clear plans: it is a tie-breaker used only when no candidate is clear.

  With none clear, the **overswing filter** first drops, for a lane goal, every candidate whose nose swing exceeds the lane's own rotation + 10° or goes more than 5° against the lane's turn (a wrong-way first turn, a push S-bend) — unless that leaves nothing.

  Swing is the largest absolute running sum of the nose's signed turn, sample to sample, from the end of the push-off, so a rotation past 180° is not folded back. Then the ranking: candidates within `ClearanceMarginFt` of the least peak penetration are tied; among them the swings within 5° of the least are tied; then the least exposure (penetration × feet flown), then the shortest path. A `TugFoulsTaxiwayWarning` names the taxiway and the part of the outline reaching in deepest.

  The clearance never refuses a push. Worked example, B738 SFO F8 → 7A (no candidate clears A; the push-off alone puts the tail 8.5 ft in): push-off 65 ft, stepped push turn to 343° 79 ft, push onto T7A 145 ft, creep pull 27 ft onto 7A; 19.4 ft into A's zone plus the margin (14.4 ft into the object-free area itself), 88° of swing before 7A. The fallback it replaced swung the aircraft 179° in a three-point turn.
- The 5 ft margin is the bound the flown path keeps to the planner's simulated trace: the worst measured deviation is 1.19 ft on the reference point, and SFO F8 → 7A comes 0.40 ft closer to taxiway A than planned. The margin is that figure rounded up with headroom.

**No layout**: `Plan` accepts a null layout for `Clear` and `Facing` goals only and skips the flown-path check, so a bare `PUSH` and `PUSH FACE` work at an airport with no ground map.

### The flown-path check — `TugPathCheck`

Every candidate's samples are checked, about every 5 ft, in a flat frame about the plan's start. Edges are taken as chords. The first rule broken wins, in this order:

- **Runway.** The footprint rectangle (fuselage length × wingspan about the reference point, oriented by the nose) comes within the runway's half-width of its centreline.
- **Holding position.** A footprint side crosses any edge that touches a `RunwayHoldShort` node, unless the first sample's footprint already lies over that same edge (a side crosses it, or an end of it lies inside): an aircraft stopped at or past a hold bar may be towed back off it.
- **Hold band.** The footprint never moves deeper into a runway's safety area (AIM 2-3-5.a.1). A sample is refused when the footprint corner nearest a runway's centreline lies nearer it than both that runway's nearest hold-short node and the first sample's own nearest corner. An aircraft already inside the band, stopped at or past a hold bar, may therefore be towed back out of it (live `PUSH` / `PUSHF`), never further in.

  A hold-short node nearer its runway's centreline than half the runway's width lies on the runway and is ignored; a runway with no hold-short node has no band.
- **Taxiway overshoot** (a push onto a taxiway X: a `TaxiwayLine` or `StraightBackTo` goal). The aircraft's centre (the reference point), measured at every sample including the end pose, goes more than half the wingspan (`TugPathCheck.MaxTaxiwayOvershootFt`) past X's centreline on the side away from where the tow started. X's centreline is its charted polyline clamped at its ends: its straight edges, each end no other X edge touches carried on to the charted corner. Where the fillet pass rounded X's dead end or a bend, the end or bend is the arc's corner (the meeting of its tangent lines), so a sample near it reads its lateral offset. A sample beyond an end counts its run along the end edge's line from that end, on either side. Any other sample is measured against the X edge nearest it. A tow that starts on X's centreline counts an overshoot either way.

  The exception (#452): a tow that starts beyond an end of X and never gets farther past that end than its start was (a `TugPathCheck.OnCentrelineFt` margin, about 1 ft) is lining up on X's extended line, and is measured perpendicular to the infinite line of the X edge nearest each sample, on the far side only.

  Chosen from tick-playback renders: SFO C8 `PUSH Y TAIL S` / `FACE N`, SFO B2 `PUSH M4`, OAK 25 `PUSH TE` and the same with a neighbour on the push line stay accepted; a `PUSH A FACE N` from the G gate G11R that ends on A's extended line is refused. A refusal for running past a charted end of X is not final for a `FACE`/`TAIL` push: it is planned as the dead-end stop (rule 7), so SFO G10, spot 10 and C8 `PUSH Y FACE S` fly a push-pull onto the end. `TugPathCheckClampedOvershootTests` pins those cases, with OAK PCM1's `PUSH R1` past R1's fillet-rounded dead end.

  Refusal: `Unable, the move to taxiway A would take the aircraft N ft past taxiway A` (SFO G11R `PUSH A FACE N`). The refusal records the charted end (`TugPathRefusal.PastEnd`) when the farthest reach was measured past one; none when it was measured abeam the centreline or on the extended line. Sweeping over other movement-area taxiways on the way is **not** refused for these goals. A push onto a taxiway cannot be expected to stay clear of the connectors that meet it: at SFO D7, A and F1 meet at right angles.

  Which other taxiways the sweep touched is logged at debug only. The straight-back push across a taxiway, which ends with its centre on the centreline and its tail across, measures 0. Accepted under this rule: SFO D7/F3/D10 `PUSH A F1` and B12 `PUSH B`.
- **Node goal overshoot** (`#node` goals only, bare or faced: `TugGoalKind.Node`; a bare spot, stand or marked point is not a node goal and keeps its node's edge names exempt from the movement-area rule, none for a marked point). The same overshoot measure, run for every movement-area taxiway at the node (`ResolvedTugGoal.OvershootTaxiways`: the movement-area names of the node's edges under the request's `MovementAreaClassification`; apron lanes and ramp edges are not measured) except the taxiway the move starts on. A node at a junction is checked against each of its taxiways: the move must stay within the allowance of every one, and the first overshot in name order is refused, `Unable, the move to node N would take the aircraft X ft past taxiway T`.

  The taxiway the move starts on is every movement-area taxiway the first sample's fuselage lies across (`TugPathCheck.StartTaxiways`, without the tug's lead), and every one with an edge within `TugPlanBuilder.OnTaxiwayCorridorFt` (25 ft) of the start's reference point, so an aircraft lined up along a taxiway a few feet off its centreline starts on it. It is also exempt by name from the movement-area rule below. A forced tow's notes name a taxiway once: one overshot is not also noted as entered. Unlike a taxiway goal, a node goal is judged by the movement-area rule as well, after the overshoot. A node goal ends with its centre on the node, so it is refused for an overshoot only when its path swings past a taxiway at the node and comes back. `TugNodeGoalOvershootTests` pins the rule, with check-level traces for a single taxiway and a junction.
- **Movement area** (every goal but a push onto a taxiway: `$spot`, `@gate`, `#node`, bare `PUSH`, `PUSH FACE`). The fuselage segment (nose to tail) crosses movement-area pavement, as classified by `MovementAreaClassification` (see [pathfinder.md](pathfinder.md), ramp-lane cut), except:
  - pavement the goal names (a `TaxiwayLine`/`StraightBackTo` taxiway, which only keeps it out of the swept-pavement log); a node goal's own taxiways are not exempt by name, only the taxiway its move starts on;
  - the **taxiway behind the stand**: for a plan that starts on a stand, the first movement-area edge within `StandBehindExemptionFt` (300 ft) straight behind it is exempt for the whole plan — the push clearance covers pushing onto it and pulling back off it (SFO's Y, 186 ft behind the B gates);
  - **leaving and arriving**, per goal: the edges the fuselage lies across at the goal's start pose, extended through shared nodes along the same movement-area name for at most one fuselage length of chain, stay exempt for the unbroken run of samples from the start over which the fuselage still crosses one of them; symmetrically for the edges crossed at the goal's end pose, back from the end.

    The chain is needed because the graph splits a taxiway's centreline at every junction into stubs as short as 5 ft (SFO's taxiway A); the bound is the aircraft's own length because an aircraft leaving a taxiway clears the centreline within about that much travel along it, so a fuselage still across the taxiway further along is transiting, not leaving.
- When the facing taxiway meets the goal taxiway at the exit node itself, the facing follows the facing taxiway's own first edge off that node; if it leaves within 5° of square, the push takes the goal-taxiway direction nearest the current nose (logged as a guess).
- **Open apron is not checked.** The layout carries no pavement polygons, and real aprons have ungraphed stretches wider than any distance-from-the-graph test could allow (a 100 ft rule refused OAK `PUSH D` and SFO `PUSH @A9`).

- **The tug on a pull.** On pull samples the fuselage used for the movement-area test extends 30 ft past the nose (the tug and towbar), for every pull, forced or planner-chosen; the pavement a move may arrive on is still judged from the aircraft's own end pose, so a pull that leaves its tug on a taxiway is refused.

  Measured over every stand→spot pair within 600 ft at IAH, OAK and SFO (345 forced `/PULL` B738 moves): 177 refused with the lead and 177 without. Only SFO B25 → spot 1 is refused by the lead alone (taxiway Y), and SFO G10 → spot 11 is refused only without it, because the lead changes which move the plan settles on.
- **A marked point** (`~lat/lon`) has no arriving exemption: its whole end footprint — the fuselage-length by wingspan rectangle — must clear every movement-area edge, including one behind the stand, not only its reference point.

A refusal names the leg and the pavement: `Unable, the move to spot 6A would put the aircraft on taxiway A`, `Unable, the move to spot 6B reaches a runway holding position` (a hint on one: `Unable, spot 5A is on a runway holding position`), `Unable, … on runway 10L - 28R`. A hold-band refusal reads `Unable, the move to spot 6B moves deeper toward runway 01L/19R`; the `reaches a runway holding position` text is kept for hold-edge crossings.

## The push-target cache — `PushTargetPlanner`

The precompute cache ([CONTEXT.md](../CONTEXT.md) *Precompute cache*) stores, per airport, the bare `PUSH <twy>` and `PUSH $spot` targets each stand can reach, per airplane design group, from `src/Yaat.Sim/Data/Airport/Precompute/PushTargetPlanner.cs`.

- **Same planner, no aircraft.** Each target is planned by `TugMovePlanner` exactly as a live push off the stand would be, with no other aircraft about and the movement-area classification built from the airport's sidecars; the targets are the ones within `TugMovePlanner.MaxGoalDistanceFt` that it accepts. Targets sort by kind (taxilane, taxiway, spot), then path length, then name.
- **Design-group envelopes.** A group is planned with a synthetic footprint (`ADG-I` to `ADG-VI`) from `DesignGroupEnvelopes`: the greatest length, span, wheelbase and main gear width over the group's fixed-wing FAA records (`AirplaneDesignGroups.OfRecord`), each dimension taken separately, shipped as `Data/PrecomputeCache/design-group-envelopes.json` with the record that set each.

  The span is capped at the group's ceiling (`AirplaneDesignGroups.MaxWingspanFt`). The wheelbase maximum leaves out a taildragger (a non-jet whose wheelbase is at least `TurnAboutFit.TaildraggerWheelbaseRatio` of its length) and any broken row (at or over `TurnAboutFit.BrokenRowWheelbaseRatio`); group I's wheelbase comes from the LJ40. A group with no record giving a length and a span has no envelope and no targets.
- **Parallel by stand.** `Compute` and `ComputeStands` take a required `maxDegreeOfParallelism` and plan that many stands at once; the entries are sorted after, so the output is byte-identical for every value (`PushTargetPlannerParallelTests.Parallel_MatchesSequential_ByteForByte`). A whole-airport KOAK compute takes about 111 s on one core and 37 s on 16.
- **Cap.** A target whose path is longer than 3 times the envelope's length (floor 700 ft, `PushTargetPlanner.PathCapFt`) is a tow-out, not a push, and is dropped.
- **Stand departure.** A stand whose `StandDepartures.StandDepartureOf` is `TaxiOut` gets an empty target list for every group. The layout build classifies each parking node from the foot of the perpendicular from the stand onto the edge its parking connector joins (for a stand its sidecar `standLeadIns` entry connects, the taxiway vertex it joins): a foot less than 90° off the stand's heading is `TaxiOut`, a foot within 1 ft of the stand or exactly broadside is `PushBack`.

  The airport sidecar overrides it in two ways, read in this order by `StandDepartureOf`: `standDeparture` by stand name (KOAK MTN1-MTN8, MTN1A, MTN2A and MTN6A are `Either`; S8B, S5A, S5B, S7, RON9, RON10, PT1 and PT2 are `PushBack`; PCM1, PCM2 and PCM3 are `TaxiOut`; KSFO CG2-CG4), then the first matching `standDepartureAreas` rule, a runway end and a side of its extended centerline (KOAK: right of 28R is `TaxiOut`, the whole North Field).
  Each rule is applied at read time, never at layout build, so the layout and its snapshots do not change; `standLeadIns` and `spotEdges` are the exceptions, read at layout build.

  `Either` means a tug push and a normal taxi-out are both normal there: the stand gets push targets, a push off it carries no taxi-out note, the client keeps the push entries, and the pilot AI still answers ready-to-taxi with TAXIAUTO.

  An aircraft parked on a stand reads it through `ParkedStandDeparture.Of` (`src/Yaat.Sim/Commands/ParkedStandDeparture.cs`, outside the hashed `Data/Airport/` tree): while the aircraft is in `AtParkingPhase`, the parking stand its `Ground.ParkingSpot` names reads `StandDepartureOf`, a helipad is always `TaxiOut`, and a ramp spot, an unknown name or a missing layout is null; in any other phase it is null.

  Two readers use it besides this cache. The training hub sends it as `AircraftStateDto.StandDeparture`, and the client's `CanPushBack` hides every push entry (Push back, Push back, face, Push back to…, Push route…, the point menu's Push to, the quick list) at a `TaxiOut` stand and shows them at `PushBack` and `Either`. `PUSH` and `PUSHM` off a taxi-out stand are still made, live or as a scenario preset, and their readback carries the RPO note `(<stand> is a taxi-out stand)` (below). A live `TAXI` or `TAXIAUTO` of a jet or turboprop off a `PushBack` stand is still made, and its response carries `(<stand> normally needs a push first)` (below).
- **Live check.** When a ground aircraft's Push Back To menu opens, and again on each target of its live plan, `PushTargetLiveCheck.Check` (`src/Yaat.Sim/Data/Airport/Precompute/PushTargetLiveCheck.cs`) re-flies each target from the aircraft's pose with its own outline and turn radius (`TugKinematics.Simulate` over the target's `PushMoveEntry.ToMove()` moves; an aircraft at its stand blocking a target is the one case it plans again).

  It sweeps the path against the parked or held neighbours within reach of it, whatever the target's goal. The sweep is `TugNeighbourSweep`, the same body `TugMovePlanner` and `GroundConflictDetector` hold a candidate or a tow to.

  The verdict is Clear, Blocked (the callsign of the neighbour that blocks it, or one the aircraft's outline already touches at its stand, read through `TugParkedNeighbours.FindStartOverlap` with the aircraft footprint) or Unflyable (the re-flown moves do not complete, or end more than half the aircraft's length from the stored end). A target whose last move is a floating-stop line is judged on completion alone.

  The file is outside `PrecomputeSourceHashes.PushTargetFiles`, so it never stales an entry.

  The neighbour that blocks the stored path is the first along it whose sweep floor the path falls through. One held or holding blocks the target, since the simulation's push would wait for it.

  One at its stand does not by itself: `VerdictPast` plans the target as the command would (`TugMovePlanner.Plan` on the request's layout, with its parked and distant neighbours), and the target is Clear when that plan is made, round the aircraft or past it close, and Blocked when the plan is refused or waits for an aircraft held or holding.

  The plan is made once for the same inputs (`PushReplanMemo`, one per aircraft: its pose, stand, footprint and the neighbours within 3,000 ft).
- **The AI Ground push plan.** AI Ground pushes a jet or turboprop off a `PushBack` stand (`PushOffStandRule`) to the first target of the stand's plan that the live check grades Clear on a lane no other tug is pushing onto, else the first Clear one. The plan is read from `PushPlanStore` (`Data/Airport/Precompute/PushPlanStore.cs`), keyed on the layout (by identity), the stand and the design group, and made off the tick: the shipped seed's entry where current and the layout is not a local layout override (`LocalLayoutOverrides`), else `PushTargetPlanner.ComputeStand` with the shipped envelopes and the airport sidecars.

  When it is made: a scenario load's prepare and a reload plan every parked push-back stand of the scenario, delayed aircraft included (`PlanParked`, in parallel, through the server's `LoadSeeded`); a spawned aircraft plans its own stand (`PlanSpawned`, from `SimulationEngine.AfterAircraftSpawned`) only while the room's AI Ground is active. Placing a load's aircraft (`AfterLoadedAircraftPlaced`) and a replay plan nothing.

  The store is a derived cache: never snapshotted, and a server room owns one for every engine it builds, so a restart, rewind or restore on the same pinned layouts reuses it.

  A stand whose classification or planning throws is logged and skipped, left unstored; AI Ground then plans it on the tick (`Host/PushService`, `PlanStand`), the fallback, so a missing plan costs a tick's work, never the push. A stand with no plan, or one where no target is blocked by something that can move (an aircraft parked waiting on this one, parked with no open pilot request, or one AI Ground has given up on, cannot), opens `AiAnomalyKind.PushbackHeld` at the standby that finds it.

  Any other wait opens it at the first standby once the request is `PushOffStandRule.PushbackHeldAgeSeconds` (600 s) old, counted from its first ask; the age is checked at each standby.

  The rule's `PushbackWait` holds a `PushReplanMemo`, so the checks of one wait plan a target again only when an input changed.

- **The submenu.** The ground view's Push back to… submenu is built client-side (`GroundViewModel.GetPushbackTargets`, `GroundViewModel.PushTargets.cs`).

  For an aircraft at parking, `PushTargetSeed` (`Data/Airport/Precompute/PushTargetSeed.cs`) reads the shipped entry for its stand and design group (`AirplaneDesignGroups.GroupForType`) without materializing the layout, and the menu opens at once with every target the aircraft flies (`PushTargetLiveCheck.IsFlyable`), none yet checked against the aircraft about, so none is grey and nothing is planned on the UI thread.

  With no usable entry (a layout override, whose map the seed was not planned on; no file, a file stale offline by `PrecomputeKey.PushTargetsMatchOffline`, no entry for the stand or group), the submenu shows `Computing targets…`.

  A background client task then plans the origin live (`PushTargetPlanner.ComputeStand` for a stand, `ComputeHeld` for a held pose), live-checks every target (a check may plan a push again past a parked aircraft, so the checks run off the UI thread) and replaces the list in place (`PushTargetList`), so the live plan can add, remove or re-grade what the seed showed. The seed is only a first fill; there is no server compute, hub method or DTO for push targets.

  A target the live check calls Unflyable is left out; a Blocked one (a row turns so when its check lands in a refusal) is faded, inert, names its blocker and carries a `push anyway` chip (`PUSHF`). Rows sit in two sections, `Behind the aircraft` (badge TL for a taxilane, TW for a taxiway) and `Taxi spots` (badge S), each sorted by path length and labelled `~N ft` rounded to 5 ft.

  A taxilane or taxiway row with two or more stored facings shows a chip per magnetic 8-point cardinal (`PUSH <twy> FACE <dir>`); one facing is a dim note. A settled list with no target shows `No push targets from here`.
- **Held origin.** An aircraft in Holding After Pushback plans from where it stands: `ComputeHeld` takes its position and true heading as the start of a push that does not begin at a stand (`PushTargetPlanner.RequestFor(..., startsAtStand: false)`), finds each taxiway's exit from that position, and drops every target whose planned end is within `StayPutDistanceFt` (10 ft) and `StayPutHeadingDeg` (10°) of the held pose, such as a push to the spot it is sitting on.

  A held aircraft has no seed, so its submenu shows `Computing targets…` until the plan lands.

  The client keeps one in-flight plan per callsign, shared by the quick-command and All commands copies of the entry, and reuses it while the layout, design group and origin are the same: the same stand name, or a held pose within 1 ft and 1° of the earlier one.
- **Staleness.** The entry's key carries the push-target algorithm hash and `AirportSidecarHash`, so an edit to the planner, the tug files (`Tug*.cs`, outside the layout source set) or the airport's sidecar recomputes the push half only. An edit to `standLeadIns` or `spotEdges` is the exception.

  Their combined layout sidecar hash (the key's `LayoutSidecarHash`, `AirportSidecarHash.ForLayoutSidecar`; notes left out) is part of the layout match, so it stales the layout and the push half (reason "the layout sidecar hash differs").

  An entry stored without the field, or under its former name `standLeadInHash`, reads as layout-stale until the cache is regenerated.

  The tower-cab videomap's `VideoMapHash` ("" = no map) is likewise part of the layout match only, and an entry written with a non-empty one reads as layout-stale ("the videomap hash differs").
- **Producing entries.** `dotnet run -c Release --project tools/Yaat.PrecomputeCache` computes the entry of every airport in `Data/PrecomputeCache/airports.txt` (the airports a training scenario names as `primaryAirportId` or an aircraft's `airportId` that have a vNAS ground map: 190), or of each `--airport`.

  An entry is keyed on the live vNAS NavData serial (the run fails when only a cached serial loads), the MD5 of the GeoJSON vNAS serves now (`GeoJsonMd5`), the sidecar hash and the source hashes; a current entry is skipped unless `--force`.

  `--parallel <n>` caps the stands planned at once across all airports, `--airports-in-flight <n>` (default 4) how many airports hold a parsed layout at once. One failed airport is reported and the rest run (summary, exit 1); a navdata, sidecar or envelope load failure prints once and exits 1.
- **Checking.** `--check` is offline: for each listed airport it compares the committed entry's key with the build-time source hashes, the sidecar hash and the layout format version, and prints a `::warning::` line naming the airport and the stale half (layout stale, which takes the push targets with it, or push targets stale) or a missing entry; an unreadable entry is an `::error::` line and exit 1.

  `--online` also compares the map MD5 and NavData serial with vNAS now. A usage error exits 2. CI runs the offline check after the tests; a stale entry is a warning, never a failure.
- **When to regenerate.** The maintainer recomputes at an AIRAC cycle (the NavData serial changes) and before a release, and commits the changed `{FAA}.json.br` files. `--refresh-airports` rebuilds `airports.txt` from every ARTCC's scenarios (it refuses to write when none of the airports has a map and leaves the list as it was on any failed fetch); `--refresh-envelopes` rewrites `design-group-envelopes.json` and the pinned `TestData/FaaAcd.json` from the current FAA data.

## Flying one move — `PushbackPhase`

`InstallTugMove` clears whatever the aircraft was doing and installs one `PushbackPhase` per planned move, then the terminus phase. The phase keeps the name "Pushback" (client menu gates key on it).

- **Movement.** Each sub-tick `TugKinematics.Fly` finds where the move's grid reaches after the distance physics is about to move the aircraft, and `PushbackPhase.Drive` aims physics straight at that point from where the aircraft stands. That distance is the airspeed after this sub-tick's tow acceleration or braking toward the target, clamped to the speed limit — zero at rest, so a standing aircraft never rotates — because physics changes the speed before it moves the aircraft. A move steers on its first sub-tick (`OnStart`), not the second, unless it opens with a dwell, a hold or a pending restore. Capture and completion are judged at grid points, so where a move ends does not depend on the tow speed, turn-entry braking included. A move that runs on into the next hands it the grid (`HandOnTheGrid`): the next one begins on this one's end point and flies the rest of the sub-tick's travel on its own grid, with no position snap.

  On a push `Ground.PushbackTrueHeading` is the heading physics moves on (the bearing to the sub-tick's grid point) and `TrueHeading` is the reciprocal of the path's tangent there; on a pull `PushbackTrueHeading` is null and `TrueHeading` is the aim, so the tangent is kept in the progress (`TugMoveProgress.TravelTrueDeg`) and the nose is set to it when the move ends (`OnEnd`). Every reader keeps its "set ⇒ tail-first" assumption.

  `Ground.TowbarTrueHeading` is the tug's pose for the ground view: the true heading from the nose gear out along the towbar to the tug.

  It is seeded on the fuselage axis at `OnStart`, re-pointed by every driven step from the bicycle model (`SteerTowbar`: steer `δ = atan(L·κ)` with `L` the FAA wheelbase, or the routine turn radius when the record has none, and `κ` the step's travel turn per foot; the tug sits at nose `+δ` on a pull and nose `−δ` on a push — pushing while the nose yaws right, the tug has swung to the aircraft's left), and nulled at `OnEnd` unless the move completed into a continuing one.

  Nothing in the sim reads it; it crosses the hub as `TowbarTrueHeadingDeg` ([training-hub-contract.md](../training-hub-contract.md)) and `GroundRenderer` draws the tug from it ([ground-rendering.md](../ground-rendering.md)).
- **Speed.** The tug holds `CategoryPerformance.PushbackSpeed` = 5 kt for every push and pull, through straights and turns alike, or `PushbackAlignSpeed` = 3 kt over the last `AlignCreepFt` = 30 ft of a `Creep` move (all judgement calls under ISO 20683's ≈5.4 kt ceiling; AC 00-65A §11.14 asks for no more than the walking team's pace).

  The speed physics integrates is the **main gear's** — the reference point the move steers — which on the bicycle model runs slower than the nose gear, and the tug on its towbar, by `cos δ`, `δ = atan(L·κ)` the nose-gear steer angle (`SteerDeg`, the same angle `SteerTowbar` draws): the phase commands the gear at `5·cos δ`, so a B738 on its routine radius (δ = 45°) moves its main gear at 3.5 kt and on the tight radius (δ = 67.5°) at 1.9 kt while the tug keeps 5 kt.

  `Drive` probes the step at the straight-ahead speed to find δ, then steers and flies the step at the gear speed δ gives. There is no wingtip-pace cap. The gear speed follows the steer angle step by step, braked or accelerated at the towbar rates below, and the tug looks ahead for turns (**Turn-entry braking**).
  - **Turn-entry braking.** A turn takes its full steer angle on its first step while the towbar sheds speed only at `TugDecelRate`, so a tug that held 5 kt up to the turn would enter it at 6-12 kt on the main gear. `PushbackPhase.TurnEntryLimitKts` brakes ahead of every turning step of the planned path (steer angle at least 1°): the minimum, over those steps, of the braking curve to `5·cos δ` at that step, less one physics sub-tick of travel at the present speed as lead. The path is the rest of this move and, for a tow that runs on, the moves it runs on into (the span the conflict detector sweeps), so a turn at the start of the next move is braked for before the boundary. It combines by minimum with the creep curve, the outline braking limit and `HOLD`, and never raises the deceleration for a turn found late. The tug enters a turn at or below about 5.1 kt (a judgement figure; the published gear speed was already at most 5 kt), and a tow takes 0-3 s longer.
  - **Rates.** The tow picks speed up at `CategoryPerformance.TugAccelRate` (0.3 kt/s, about 17 s from rest to 5 kt) and sheds it at `TugDecelRate` (1.0 kt/s ≈ 0.05 g, well inside any towbar rig's load limits), published every tick as `ControlTargets.DesiredAccelRate`/`DesiredDecelRate` and nulled when the tug lets go (`PushbackPhase.LetGo`, or `TugReleasePhase` after a cleared move); `FlightPhysics` is still the only integrator.

    Both are judgement calls: AC 00-65A §11.17 says towing "should not start and stop suddenly" and gives no figure. The aircraft's own taxi rates (1.0 up, 5 kt/s brake) would be 0.26 g through a towbar.
  - **Braking curves.** Every slowdown is approached on `v = √(v_end² + 2·a·d)` at the towbar rate, and both curves bound the gear speed from above, unscaled by `cos δ`. On a `Creep` move the target eases onto the 3 kt creep ahead of its last 30 ft.

    On a move that ends at a standstill the target eases onto 1 kt over the ~20 ft before the last `FinalApproachFt` (10 ft), which it then crawls at 1 kt; the sub-tick that would pass the grid point the move completes on is flown at the speed that lands it there (`LandOnEnd`), with no position snap, and the move stops dead when it completes — only where the tug actually stops: the plan's last move, or one the plan reverses after (the dwell below).
  - A move the plan follows with another that does not dwell carries `ContinuesIntoNextMove`, takes no end-of-move curve or stop, and hands its speed and target to the next move's `OnStart` in the same tick, so a plan of short moves is one continuous tow instead of a queue of standing starts. `InstallTugMove` sets the flag per move from the plan's list.

    **The hand-over is for a move that completes, and only that**: a `TAXI`/`TAXIAUTO`/`RTAXI`/`AIRTAXI`/`LAND`/`DEL`/`PUSHM` that clears the phase, or any other end, never carries the speed into the next phase — it is still tail-first with a direction of travel about to flip, and carrying 5 kt into the next phase would run it on the wrong way. What it does instead is **Commands** below: a tow still moving is braked to rest by `TugReleasePhase`, one at rest or under `DEL` stops dead.
- **Dwell.** A move with `DwellBefore` waits `DwellSeconds` = 5 s at a standstill first, counted only while stopped (AC 00-65A §11.17 says towing "should not start and stop suddenly" and gives no duration).
- **`HasRampPriority`**: true for **leg 1 of a push off a stand** only — the stand push-off (`StartsAtStand`) once the aircraft has moved more than half its fuselage length from where the move began, and every move flown through from it before the plan's first reversal (`ContinuesStandPushOff`, set by `TugMovePhases`; the #167 amendment re-plan passes `fromStand` too).

  The reversal and everything behind it — the second leg of a `PUSHM`, the push half of a three-point turn, a `PUSH` from a spot — is a repositioning tow and answers false, as does every pull (a pull never classifies `Pushing`).

  `GroundConflictDetector.WouldDeadlock` uses it to decide whether a push outranks taxiing traffic: a push that has committed the alley, whose tug crew cannot see behind the tail, is not asked to yield, while a tow already repositioning is ordinary ramp traffic (7110.65 §3-7-2 NOTE 2 leaves movement on nonmovement areas to the pilot, the operator and airport management; this is the ramp convention).

  The cut at the first reversal is the right discriminator because, off a stand, a push never follows a reversal in a single-goal plan (rule 1 makes the first move a push and every template puts the pushes before the pull), so the only post-reversal pushes are `PUSHM` relocation legs — exactly the case this removes priority from (an aviation review proposed "any push of a plan that began at a stand" instead; declined on that ground).
- **`TryGetPushLegEnd`** returns the move's planned end; **`RemainingPath(aircraft, continuation)`** returns the rest of the move, followed by the given queued moves, simulated as one chain from the grid point the move passes next (`TugKinematics.ToGridPoint`), the live pose first, each sample with its distance along the path, re-simulated once the move has covered more than 2 ft or the continuation changes. On the sub-tick a run-on move crosses its end, before the phase has marked it complete, the path already holds the next move's points (the conflict detector's outline sweep passes the continuing run, which is empty when the next move reverses).

  **`StartPose`** is where the move began (the live pose for a phase whose start was never recorded).
- **Commands.**

  `HOLD`/`RES` are allowed. A held tow brakes to rest at the towbar rate (about 5 s from 5 kt) along the headings the last driven tick left set, its progress still recorded, and stays a mover to the conflict detector until it is at rest; the completion check runs before the hold, so a hold that lands over the end of a move still completes it and the plan advances (the next move then holds in turn).

  `TAXI`, `TAXIAUTO`, `AIRTAXI`, `LAND`, `DEL` and `PUSHM` clear the phase and every move queued behind it (a redirect of an attached tug is ordinary; the new plan is made from the live pose, and a first move that reverses the last motion dwells first). A one-target `PUSHM` (and `PUSHMF`) is accepted only here, under tow: it re-plans the tow to that one point and ends holding after pushback there (read back `push to spot E`); the ground view's push-route draw mode sends it for a single clicked target on an aircraft in `Pushback`, since `PUSH` is refused mid-tow.

  A cleared move that finds the aircraft moving does not stop it dead, and does not hand its speed on either. `PushbackPhase.OnEnd` leaves the tug on (`TowbarTrueHeading`, `PushbackTrueHeading` and the towbar rates as they are) and `PhaseList.Start` puts a **`TugReleasePhase`** ahead of the chain the command installs. It brakes at `TugDecelRate` along the headings the move last set (the push heading on a push, the nose on a pull), steers nothing, shows as "Pushback", and completes at rest; the next phase then starts from a standstill with no dwell. From 5 kt that is about 5 s and 21 ft; a turn brakes from the gear speed it was at. A cleared move already at rest lets the tug go in `OnEnd`; **`DEL`** installs no chain, so `CommandDispatcher.ClearPhaseChain` stops it dead (`TugReleasePhase.StopDead`); `WARP`/`WARPG` take the tug off at once.

  During the brake: `HOLD` reads back "during pushback" and `RES` is accepted; any `PUSH` or `PUSHP` is refused "Unable, tug stopping" (the facing amendment below is for a live push only); `TAXI`/`TAXIAUTO`/`RTAXI`/`AIRTAXI`/`LAND`/`PUSHM`/`PUSHMF` clear it, and a second clear while still moving leaves the tug state to the release its own chain installs. A `PUSHM` (one-target included) is planned and row-anchored from `TugReleasePhase.PredictedStopPose` (the live pose advanced by `v²/2a`), and a reversing first move still dwells after the brake; `TAXI`/`AIRTAXI`/`LAND` plan from the live pose. Any other command is judged by the phase behind the release (`TugReleasePhase.Next`), so a taxi's follow-ups (`HS`, `CROSS`, `SPD`, speed resume, `FOLLOWG`) get the pending taxi's answer. A held-release status reads "Pushing back (held)" while it brakes.

  A `PUSH` during a live tow is only ever the facing amendment below.
  - **Scenario-scripted deferrals wait for the push.** A scenario's own timed command (a preset `WAIT n TAXI …`) must not take the tug off mid-push. `SimulationEngine.ProcessDeferredDispatches` holds an expired scripted deferral whose payload the phase would clear (`EndsPushback`, judged by `CanAcceptCommand`'s `ClearsThePhase`, so the phase owns the list of clearing verbs) until the current phase is no longer a `PushbackPhase` — completed, aborted or cancelled.

    Once one is held, every other scripted deferral the pushback would reject (`PushbackRejects`: it reaches the phase gate, `CommandDispatcher.ReachesPhaseGate`, and the gate answers `Rejected`, or it is a `PUSHP`, which the gate lets through for its handler to refuse) is held with it, because a refused command dispatched mid-tow is lost. Held commands are released in the order their timers expired.

    Commands that never reach the gate (`SN`, squawk, strip ops) fire on time, and instructor-typed commands still interrupt the tow. The terminal shows "{command} held until pushback completes" when a hold starts, and the conditional list shows the held command as "after pushback". `SfoPushbackWaitHoldTests` pins it.
- **Snapshot.**

  `TugReleasePhaseDto` (discriminator `TugRelease`) carries only `Kind` (push or pull); the speed, tug headings and towbar rates are the aircraft's own. It is new and additive, so no schema bump.

  `PushbackPhaseDto` carries the move (shape, kind, flags, line point, line travel, stop point, straight distance, facing, planned end), the progress (start, distance, captured, dwell elapsed), the amendment, `StartsAtStand`, `ContinuesIntoNextMove` and `ContinuesStandPushOff`, and, written only when a path is kept, `MovePathAnchor` and `RunPathAnchor` (`RemainingPathAnchorDto`: pose, progress and continuation of the remaining-path cache, the `RemainingPath` subdivides note under Notes / footguns).

  `ProgressTravelTrueDeg`, `ProgressGridStep` (the grid step part-way flown) and `HandOff` (the grid hand-off still pending) are written from schema 64, each only when set; an older snapshot restores them null, and its move begins a grid step on its next tick ([snapshots-and-replay.md](../snapshots-and-replay.md)).

  `ContinuesIntoNextMove` and `ContinuesStandPushOff` are additive, so a snapshot written before boundaries were flown through restores the first false, which is the behaviour that snapshot was recorded with, and one written before the priority was narrowed restores the second false, so only the push-off itself keeps its priority through `StartsAtStand`; no schema bump is owed for either.

  A snapshot written before tug moves existed restores through the nullable `Legacy*` fields as the equivalent move: target + heading → a line capture onto the target; heading only → a turn; neither → a straight push for the clearance still owed, finished on the first tick from the live pose.

  A pull-forward still pending behind the target is dropped with a Warning log, and the aircraft stops at the staging point.

  A pre-#233 spot pushback (`PushbackToSpotPhaseDto` — the multi-segment reverse with in-place pivots, whose phase is gone) restores through that same mapping: `PhaseList.SpotPushbackAsMove` collapses its route to one push onto the node the last segment ended on, resolved through the ground layout (without one, or when the layout no longer has that node, it stops at the current segment's end and logs a Warning), and one that had already arrived restores completed.

  The DTO is retained as data only so those snapshots still deserialize; it is never written and never flown. A mid-push `PUSH FACE` on such a restore is judged by `PushbackPhase.CanAmend` like any other push — a restored spot push is past its push-off, so the answer is "Unable, pushback turn in progress".

### Mid-push face amendment (issue #167)

A heading-only `PUSH FACE C` / `PUSH TAIL C` during a tow is accepted only while the **stand push-off** of a single-goal `PUSH` is still running — before any turn has begun.

The push-off carries a `TugAmendment` (the goal kind, its node and taxiway, and the stand start pose) for a `Facing`, `Spot` or `TaxiwayLine` goal; the same goal is re-planned on the new facing **from the stand start pose**, so the new plan's first move is the same push-off, which keeps running, and every move behind it is replaced.

After that: `Unable, pushback turn in progress`. A push to a stand is never amended (`Unable, a pushback to a stand keeps the stand's heading`); `PUSHM` carries no amendment; a `PUSHP` tow keeps its plan (`Unable, a push past a point keeps its plan — PUSHM re-plans it, or TAXI out`); any other `PUSH` during a moving tow is `Unable, only face/tail amendment accepted during pushback` (a one-target `PUSHM` is the way to redirect to a single point).

A push still waiting on its stand, and a tow held at rest mid-push, re-plan instead ([A push waiting on its stand](#a-push-waiting-on-its-stand)).

## Push past a point — `PUSHP`

`PUSHP <taxiway> <X> <facing>` (`CanonicalCommandType.PushbackPast`, `PushbackPastCommand`, handled by `GroundCommandHandler.TryPushbackPast` in `GroundCommandHandler.PushPast.cs`) pushes the aircraft onto the taxiway and carries on along it until the whole airframe is clear past X, facing the given direction (SFO C11 `PUSHP A G N`). The parse is strictly positional: a taxiway, then a taxiway, `$spot`, `@gate` or `#node` (never a `~point`, never `/PUSH` or `/PULL`), then a cardinal facing in any `FACE`/`TAIL`/`<`/`>` form.

There is no forced form.

The handler resolves everything the planner then flies, so it can refuse in its own words:

- **The push line.** `PushPastLine`: the join is the push taxiway's exit node nearest the aircraft, and the facing is snapped onto the taxiway's along-line direction there (the tail travels the reciprocal). A facing more than `PushPastMaxFacingOffDeg` (67.5°) off both directions is refused `Unable, A runs north-south, say facing north or south`. Positions along the line are walked along its straight edges, so a bent taxiway is followed, not cut.
- **X.** A taxiway X is its straight-edge junction with the push taxiway nearest the join on the tail-travel side, else the nearest on the nose side; a spot or gate is where its lead-in meets the push taxiway (`TugPlanBuilder.LeadInJunction`), else projected perpendicular onto the push line; a node on the push taxiway is itself, else projected. A projection adds `(past point projected onto A)` to the readback. H(X) is half the object-free width of the widest pavement X carries.

  X's clearance line is that pavement's straight edge nearest the push line.
- **The stop.** The first reference-point position along the push taxiway, searched in 1 ft steps from the join, with the airframe judged along the stop line there (the line the last leg flies, see Legs), the nose past the fillet tangent on the push side and the nose and both wingtips at least max(H(X), fillet tangent) + 5 ft past X's clearance line, measured perpendicular to it.

  The stop is placed 1 ft further on, since a tug move completes up to 1 ft short of its stop. A join already past X (inside X's clearance zone) never passes X, so the note reads `clear of`.
- **Refusals.** `Unable, cannot find taxiway A near us`; `Unable, G is not behind us facing north`; `Unable, A ends before we clear G`; `Unable, G does not meet A`; `Unable, cannot find spot 24` (or gate, node); a whole tow longer than the `MaxGoalDistanceFt` sanity guard. A planner refusal is returned as it stands, among them `Unable, cannot line up on taxiway A from here` for a tow whose last leg would end past its stop (see Legs).

**Legs.** The planner flies a `TugGoalKind.TaxiwayLine` goal with a `StopAt` along those edges, one line move per leg (`PushPastLegs`, `TugGoal.ThenAlong`):

- A run of the taxiway's edges is one straight leg, on its chord, while every node from its first to the next edge's end stays within 5 ft (`PushPastChordFt`) of the chord; a curve drawn as many short edges therefore splits where it bows more than 5 ft, however finely it is drawn.
- Runs after the join's own that are shorter than 100 ft (`PushPastShortRunFt`) end to end merge into one leg on their chord while every node of them, inner nodes included, stays within 5 ft of it.
- The last run is re-split at the stop (`StopLineStart`): its nodes back from the stop within 5 ft of the stop line form the last leg, which flies that line to the stop so the aircraft ends on it; the nodes before them are one more chord leg.
  The last leg flies the line of the nearest drawn edge of at least 5 ft back from the stop, over the whole push from the join, so a short stub at the stop cannot skew the final heading.
  When that line misses the stop, or a node between that edge and the stop, by more than 5 ft, the last leg flies straight from that edge's start to the stop instead, and starts at that edge's start when every node from there to the stop lies within 5 ft of that straight line (otherwise where the nodes back from the stop first leave 5 ft of it, never before that edge's start, nor before the last straight run's first edge).
  When every edge is shorter than 5 ft, it flies straight from the join to the stop. Either way the aircraft ends on the stop line, the line the last leg flies, facing along it.
- Each leg but the last ends at its turn's lead point, R·tan(θ/2) short of the bend node (R the tow's routine turn radius, θ the turn onto the next leg), so the turn's arc is centred on the corner. When the join's own stretch to its lead point is shorter than the tow's line capture, the tow starts on the next leg's line. A leg shorter than the leads of the turns into and out of it is still flown, with a logged warning.
- The last leg is judged by the stop-overshoot rule a faced goal's move onto its stop is (`TugPlanBuilder.LineStopDropReason`, `PastStopReason`): a last leg that ends more than `StopOvershootToleranceFt` (3 ft) past the stop drops the candidate, so with none left the planner refuses (`Unable, cannot line up on taxiway A from here`). A stop just round a bend, too close for the last leg to line up before it, is refused this way (SFO E9 `PUSHP T6 #523 SW`).

**Readback and notes.** `Push onto A, past G, face north`, or `Push back on A, past G, face north` when the aircraft is off its stand and already on A (within `OnPushTaxiwayFt` of its line); a push queued behind a `WAIT` or a condition reads `push onto`. The pilot says the same, except that a node has no name a pilot says, so its past clause is RPO-only (`PushReadbackPhrases.FromCommand(PushbackPastCommand)`).

RPO notes: `(nose N ft past G)` (the nose's perpendicular distance from X's clearance line at the end) or `(nose N ft clear of G)`, `(past point projected onto A)`, `(tows N ft; long push)` (`TugLongTowWarning`: the whole planned tow, stop included, past `LongPushToTaxiwayFt`), and `(stops in taxiway B's clearance)` (`TugStopsInTaxiwayClearanceWarning`: another movement-area taxiway meeting the push taxiway has its junction within its half object-free width of the stopped airframe).

**Acceptance.** `PushPastPhaseRefusal` (`GroundCommandHandler.PushTaxiing.cs`) takes it from `AtParkingPhase`, `HoldingAfterPushbackPhase`, a `TaxiingPhase`, a `HoldingInPositionPhase` and a `HoldingShortPhase` at a bar that protects no runway. The phase gate lets it through in each, so the handler answers.

A taxiing aircraft must be at rest (`TugReleasePhase.AtRestKts`), held or not: a rolling one is refused `Unable, still taxiing; HOLD first`. One holding in position or short of a taxiway with any part of its body over a runway's pavement, and one holding short of a runway, crossing, after a runway exit, following or lined up, is refused `Unable, cannot push from here`. Any other state off the stand is refused `Pushback requires aircraft to be at parking`.

During a tow the handler refuses `Unable, a push past a point cannot change a tow under way — PUSHM re-plans it, or TAXI out`, and during the tug's release `Unable, tug stopping`.

From a taxi, a hold in position or a taxiway hold short, an accepted push ends what the aircraft was cleared to do (`EndClearancesForPush`). A stored takeoff, line-up or landing clearance is dropped with the old phase list and named as a `TAXI` names it (`(dropped: takeoff clearance for 28R)`). `EndTaxiForPush` ends the taxi route with its hold shorts, the commanded speed and expedite, and the `HOLD` or `GIVEWAY`, under which the tug would never steer.

The answer then ends `(taxi route cleared)` when there was a route. A refusal, the planner's included, leaves the hold, the route and the phase as they were. The tug is there at once. A `PUSHP` from a stand or from the hold after a push names a dropped clearance the same way (`DroppedClearancesForTug`), as `PUSH`, `PUSHM` and `WARPG` do.

**Stopped in the way.** The planner sees only aircraft that are held or resting, so off a stand `StoppedInTheWay` also judges every other aircraft on the ground at rest and not at its stand against the planned moves. One the tow reaches in under 5 ft (`PushPastLeastTowFt`) refuses the push: `Unable, SKW3398 is close behind`.

So does one the conflict detector would hold the tow for where it stands (`GroundConflictDetector.HoldsTowWhereItStands`, `WaitsOnUs`): not at rest (parked or held), with no wingtip room past it along the direction the tow sets off, and, when it drives a taxi or follow route, with that route running through the pushed aircraft.

A taxi on a route that the tow keeps the pair's floor from over the whole planned path, the start included, is left out (`GroundConflictDetector.IsTaxierTowKeepsFloorFrom`): the detector holds that taxi and the push goes on. The floor is the pair's alone (`PathCrossFloor.PairBuffer`), so a taxi already inside it refuses the push even when the tow comes no closer.

The rule reaches `PushbackBufferFt` plus `PushPastLeastTowFt`, and has no limit when the planned path brings the two outlines into contact while their centres are farther apart than the buffer (`TugNeighbourSweep.FirstContactAt`), since nothing would stop that tow. Only an aircraft at rest is given the row clearance.

Any other the tow closes on inside the floor adds `(holds short of SKW3398)`, held or not.

**Nose to nose.** Two aircraft at rest nose to nose stay stopped only with a `HOLD` on one of them: without one, two taxiers sent at each other do not stop. A partner that is not held follows the tow on a straight taxiway and stops behind it.

Such a tow starts off a stand, so it has no ramp priority (`HasRampPriority`) and no stand to return to (`TowedFromStand` is null). It ends holding after pushback, as every `PUSHP` does. Traffic behind it on the taxiway stops it short under the ordinary rules. `PUSH` and `PUSHM` keep refusing a taxiing aircraft.

A scenario's scripted `PUSHP` that falls due mid-tow is held until the tow ends when a scripted clearing command is already held behind the tow, like a command the pushback refuses; a lone scripted `PUSHP` still fires and is refused mid-tow. It is a fresh ground-movement clearance (`IsFreshGroundMovementClearance`) and ends holding after pushback on the taxiway.

The tow keeps its plan: `PushbackPhase.KeptPlan` is `PushPlanKind.PushPast`, and a `PUSH FACE`/`TAIL` amendment mid-tow is refused `Unable, a push past a point keeps its plan — PUSHM re-plans it, or TAXI out` (forced and marked-point tows have their own sentences). `KeptPlan` replaced the boolean `KeepsItsPlan` in snapshot schema 57.

`GIVEWAY X PUSHP …` is accepted as a ground command in a taxi condition (`CommandSchemeParser`'s give-way list), a preset `PUSHP` makes the after-push initial call-up (`InitialCallupClassifier`), and a `PUSHP` answers a pushback request (`PilotRequestTracker.ResolveResponse`).

**The points to offer.** `GroundCommandHandler.FindPushPastOffers(layout, stance)` lists the points behind a stopped aircraft that `PUSHP` takes now, for a menu. It reads the layout and the `PushPastStance` alone: position, true heading, aircraft type and whether the aircraft holds. It changes nothing.

The push taxiway is the one under the aircraft (an edge within `OnPushTaxiwayFt`), at a junction the one lying best along its heading, never a runway or `RAMP`. The facing is the compass point nearest its magnetic heading. The answer is null off any taxiway, and for a holding aircraft with any part over a runway's pavement.

Each `PushPastOffer` carries its label, its kind, its distance, its finished command (`PUSHP A BC S`) and the tow's `TugGoal`. The command's own text is parsed and resolved by `ResolvePushPast`, and the tow is planned by `TugMovePlanner.Plan` on the request the command builds (`PushPastRequest`), here off any stand and with no other aircraft about. An offer is thus a tow the command accepts when nothing is in its way.

Listed are the other taxiways that meet the push taxiway and that taxiway's own spots, at most `MaxPushPastOffers`, nearest first. The distance is the planned tow's own length, to where the aircraft's reference point stops, not to the crossing: a crossing that leaves the taxiway almost along it has its stop far beyond it, and is listed there.

Left out are gates, runways, a spot that is only projected onto the taxiway, a point at or ahead of the nose, one `PUSHP` refuses with that facing or for the taxiway's end, one whose tow is under `PushPastLeastTowFt` or over `MaxGoalDistanceFt`, and one the planner refuses on the layout alone: a tow that reaches a runway or its holding position, cannot line up on the taxiway, or swings too far over it.

Other aircraft are not looked at: a tow refused for one in its way is still offered, and the answer to the command says why.

`FindPushPastOfferAt(layout, stance, nodeId)` answers for one node on the push taxiway: the command and label of its row where a taxiway crosses or a spot sits there, else, or when `PUSHP` refuses that one, `PUSHP A #1926 S`.

## Forced push or pull, and marked points (#462)

A `$spot`, `@gate`, `#node` or marked-point target may carry `/PUSH` (tail-first) or `/PULL` (nose-first) to force the tug motion on the leg ending there. Every move on a forced leg is that kind, except the leading push run off a stand (the push-off is physically required): the planner builds only the forced side's candidates and drops any that reverse into the other kind after the push-off.

A `/PUSH` onto a spot ends on the stop itself, never on a staging point plus a creep pull. Forcing either kind onto a stand is allowed. A forced leg that has no flyable plan is refused (`Unable, spot 7A cannot be reached by a pull`; `Unable, leg 2: …` in a `PUSHM`), never quietly flown the other way.

A marked point, `~<lat>/<lon>[/<facing>][/PUSH|/PULL]` (decimal degrees, facing in magnetic degrees 001–360; canonical `~37.615230/-122.386040/090`), is a controller-placed ramp position. It resolves to a `VirtualNode` at those coordinates, which is deterministic, so replays resolve it the same way, as a faced goal (or an unfaced node goal without a facing) with no exempt pavement, so every refusal above applies.

It is also refused outright when it lies on a runway (within the half-width of the centreline), within 25 ft of a hold-short node, or within 25 ft of a movement-area taxiway. The slash separator is deliberate: `,` is the command chaining separator and is split before `PUSH` parses. A forced or marked-point push carries no mid-push `FACE` amendment; one is refused with `Unable, a forced push or a push to a marked point keeps its plan — issue a new PUSH to change it`.

The pilot reads a forced single `PUSH` as `push back to …` / `pull forward to …`, and a marked point as `the marked point` (`marked point 1`, `2`, … when there are several). Every `PUSHM` reads as `push to <last> via <hints>`, joined with commas and a final "and", with a final facing appended: `push to spot 7B via gate F8 and spot 7A, face east`.

It never mentions `/PUSH` or `/PULL`, because a hint is passed rather than reached. A facing on any target but the last is refused: `Unable, marked point 1 is passed through; only the last point takes a facing`. The wording is an aviation judgement call (no FAA phraseology exists for tows), aviation-reviewed.

The ground view's push-route draw mode writes both (`GroundViewModel`): Shift+click or Shift+drag places a marked point, and the right-click leg menu on a waypoint marker forces its leg.

The preview resolves a marked point through the same `GroundCommandHandler.ResolveMarkedPointGoal` the command path calls and names it with `MarkedPointLabel`, and a lone spot or stand target through `GroundCommandHandler.ResolveStandOrSpotGoal`, the body `PUSH $spot` / `PUSH @stand` run, so preview and execution plan and refuse alike. Only the last point keeps a facing: appending a target clears the facing a Shift+drag gave the previous last point.

A Shift+drag past the click threshold draws the pending point with an arrow to the cursor (`GroundCanvas.DrawnPendingPushPoint`) before release.

A left-drag on a target's marker (index 1 up; the topmost wins, and it wins over a datablock under it) raises `GroundCanvas.PushMarkerDragged`, and `GroundViewModel.MovePushTarget` moves a marked point to the release (facing and forced kind kept) or snaps a node target to the nearest layout node; a move onto a neighbour or onto itself is ignored, and republishing the markers mid-drag cancels the drag.

## Forced tug moves — `PUSHF` / `PUSHMF`

`PUSHF` and `PUSHMF` (`CanonicalCommandType.ForcedPushback` / `.ForcedPushbackMulti`) are `PUSH` / `PUSHM` with `Forced = true` on the parsed command, the `TugRequest` and the flown tow. They exist so an RPO is never left with an aircraft stuck at a gate by a gap in YAAT's push rules. One handler serves both kinds of command, and the pilot readback is identical. (The `/PUSH` / `/PULL` suffix in the next section forces the tug's motion on a leg, which is a different thing.)

**Skipped under forcing:**
- The taxiway parts of `TugPathCheck`: movement-area pavement, the taxiway overshoot, and a marked point's end footprint on a taxiway.
- The plan-time parked-neighbour sweep.
- The alley clearance and the overswing filter: every candidate counts as clear and there is no swing band.
- At fly time, the detector's braking for **parked** aircraft: those at a stand (`AtParkingPhase`, even under a `HOLD`) or resting after a push (`HoldingAfterPushbackPhase`). An aircraft held on the pavement (under a `HOLD`, or in `HoldingInPosition`) still stops the tow, like moving traffic.

  `AircraftGroundOps.ForcedTowIgnoresParked` is set by `InstallTugMove` and cleared in `PushbackPhase.OnEnd` when a move is cleared or the last move ends. It is snapshotted as an optional `AircraftGroundOpsDto` field (no schema bump). A mid-push `FACE` amendment carries the flag over from the tow it amends.

**Kept:** the runway and runway-holding-position parts of `TugPathCheck` (AIM 4-3-18.a.5: a push carries no crossing clearance), the outright refusals, the overlap refusal, the `PUSHM` hint check, and the detector's handling of moving traffic and give-way arbitration (aviation consult).

**Ranking past a parked neighbour.** Candidates that keep every parked neighbour at or above the sweep floor rank as usual. When the first choice breaks the floor, the keep pools a plain push would search are all built, and the candidates are shortlisted by their minimum outline clearance to any parked neighbour over the whole plan.

Every candidate within 5 ft of the best clearance ties, and the usual keys decide among them (from the SFO F5 → 7A renders with F6 occupied, where a 2.4 ft, 636 ft plan is preferred over a 7.2 ft three-point turn).

**Geometric fallback.** When no template survives even under forcing (a 672-plan B738 scan found 44 such stand-to-spot pairs, all "cannot line up", e.g. SFO D11 → 6A, pairs the real ramp never flies), `ForcedFallbackCandidates` tows, after the push-off, to a point on the spot's approach line 2, 3, 4 or 6 capture radii back from the stop, then onto the line from either side.

It skips the run-wander and pull-past-line shape rules but must end on the stop with the facing. Fallback candidates rank by tow length (within 1 ft counts as equal), then by fewer reversals. SFO D11 `PUSHF $6A` flies push-off, `Push ToPoint`, `Pull ViaLine`, about 830 ft.

**Notes** (RPO only, via `WithPushNotes`): each skipped rule the chosen plan actually broke, one of `(forced: tow enters taxiway X, coordinate with ground)`, `(forced: tow runs past taxiway X, coordinate with ground)`, `(forced: <part> fouls taxiway X, coordinate with ground)`, `(forced: passes N ft from <callsign>)` (the closest outline clearance, rounded down) or `(forced: overlaps <callsign>)` at ≤ 0, and `(forced: nose swings N°, lane needs M°)`.

It also adds `(forced: will not stop for parked aircraft)` whenever there is a parked neighbour in range.

**Suggestion on a plain refusal.** When the planner refuses a plain `PUSH`/`PUSHM`, the handler re-plans the same request forced. If that succeeds, the refusal ends with `. To force it: PUSHF <args>` (canonical text from `CommandDescriber`). Phase-state refusals and refusals forcing can't get past carry no suggestion.

## The command forms — `GroundCommandHandler`

| Command | Goal | Terminus phase | `Ground.ParkingSpot` |
|---|---|---|---|
| `PUSH` | `Clear` | `HoldingAfterPushbackPhase` | untouched |
| `PUSH FACE/TAIL C` | `Facing` | `HoldingAfterPushbackPhase` | untouched |
| `PUSH <twy>` | `StraightBackTo` | `HoldingAfterPushbackPhase` | untouched |
| `PUSH <twy> <twy2>` / `PUSH <twy> FACE C` | `TaxiwayLine` | `HoldingAfterPushbackPhase` | untouched |
| `PUSH @<gate>` / `@<helipad>` | `Stand` | `AtParkingPhase` | the stand pushed onto |
| `PUSH $<spot>` [facing] | `Spot` | `HoldingAfterPushbackPhase` | null — a spot is not a stand |
| `PUSHP <twy> <X> <facing>` | `TaxiwayLine` with a `StopAt` (the stop past X), flown as chord legs | `HoldingAfterPushbackPhase` | untouched |
| `PUSHM <t1> <t2> …` [facing] | one goal per target by sigil (`$` spot, `@` stand, `#` node — a parking/helipad node is a stand, a spot node a spot) | by the last target, as above | as above |

The stand-vs-surface rule is [phases.md](../phases.md)'s: only a stand parks. `HoldingAfterPushbackPhase` accepts a fresh `PUSH`/`PUSHM`/`PUSHP`, so an aircraft resting on a spot can be pushed again without a `TAXI`.

- **A stand takes no facing.** `PUSH @gate FACE …`, `PUSH @gate <twy>` and a `PUSHM` whose last target is a stand with a final facing are refused: the aircraft parks on the stand's own heading.
- `PUSH <twy> <facing-twy>` is refused when the facing taxiway cannot be found near the exit node; when it is found but has no edge to align along, the raw bearing toward it is used.
- **Overlap refusal.** After planning and before installing, if the aircraft's outline at its start (with the tug's 30 ft lead when the first move is a pull) comes within the detector's 0.5 ft slack of any parked or held aircraft's outline, the command is refused naming both: `Unable, SWA1 is up against SWA2 — their outlines overlap; reposition one of them before towing`.

  A modelled collision at the start is a scenario or placement error the tow must not paper over. The check needs the dispatch context's aircraft list (the engine supplies it; a minimal context skips it).
- Readbacks: one sentence per form (the table in COMMANDS.md, "What the readback says"), built by the handler from the resolved goal — `TugPlan.TaxiwayApproach` (`Across` / `Alongside`) picks the `PUSH <taxiway>` wording, `AirportGroundLayout.TryGetSpotOutboundTaxiway` names a spot's nose-out taxiway, `GroundCommandParser.CardinalWord` reduces a heading to the 8-point compass, and `PushbackCommand.IsTail` keeps a `TAIL` as typed.

  The handler returns the spoken form as `CommandResult.PilotReadback`, so the pilot says the RSP sentence without the RPO notes, which follow it on the terminal. A push read back before it is planned (queued behind a `WAIT`, a condition or an earlier block) uses the parse-only form of the same sentence.
- A completed tow sets `Ground.CurrentTaxiway`: to the goal's taxiway after a push onto one, to null after any other; an interrupted tow leaves it alone (`PushbackPhase.IsLastMove` / `EndTaxiway`, snapshotted). A `TAXI` issued mid-push brakes the tug to rest (`TugReleasePhase`), then routes from where the aircraft stopped, planned from the live pose (`SfoPushRouteE2ETests.TaxiMidMove_DropsEveryQueuedLeg`).

Every push releases a HOLD POSITION (`ReleaseHoldPosition`), as `TAXI`, `RES` and `FOLLOWG` do, and leaves a `GIVEWAY` alone: every new tow installed (`InstallTugMove`) and a mid-push facing amendment ([Mid-push face amendment](#mid-push-face-amendment-issue-167)) alike.

### RPO notes on the readback

`GroundCommandHandler.WithPushNotes` appends the plan's notes to the command's readback (`CommandResult.Message`, the RPO terminal's text) as parentheticals, on `PUSH`, a mid-push `FACE`/`TAIL` amendment and `PUSHM`. They are never spoken: the pilot's spoken readback is verbalized from the command, not from this text (pin: `PushReadbackNotesTests`).

| Note | From | Meaning |
|---|---|---|
| `(<part> will foul taxiway <X>, coordinate with ground)` | `TugFoulsTaxiwayWarning` | No candidate for the spot/stand/node push kept the outline outside X's object-free area; the plan flown reaches in least, and `<part>` (nose, tail, left wing, right wing) reaches in deepest. |
| `(taxiway <X> is <n> ft away; long push)` | `TugLongPushWarning` | `PUSH <X> …` tows more than 500 ft before the aircraft is lined up on X; `<n>` is that tow, rounded to 50 ft. Accepted — the RPO may mean it — but worth checking for a mis-typed taxiway. |
| `(<facing> is <n> ft away; facing only)` | `FacingTaxiwayIsFar` | The facing taxiway's junction lies more than 1,500 ft from where the push ends, so the facing only chose which way along X the nose points; `<n>` rounded to 50 ft. |
| `(holds short of <callsign>)` | `TugPassesNeighbourWarning` (`TugPlanWarningKind.PassesParkedNeighbour`) | A plain push (bare `PUSH`, `PUSH <twy>`, `PUSHM`, `PUSH FACE`/`TAIL` and the mid-push amendment; not `PUSHF`/`PUSHMF`; for a `PUSHP` see [Push past a point](#push-past-a-point--pushp)) whose planned path passes inside the floor of, or overlaps, an aircraft held or holding (after its own push, say), which may move off; and a push to a taxiway, spot or stand, or a `PUSHM`, planned past such an aircraft when no other way clears it. Accepted: the conflict detector holds the tug at the floor until the aircraft moves. One note per callsign (`AddPassedNeighbour` keeps the closest pass); the pilot's readback is unchanged. A path past an aircraft at its stand is planned round it, passed close or refused instead (the next rows). `PUSHF`/`PUSHMF` keep their `(forced: passes N ft from X)` / `(forced: overlaps X)` and gain no plain note. |
| `(waits at the gate for <callsign>)` | `TugPassesNeighbourWarning` on a plan accepted on the stand | The push waits on its stand for an aircraft in its alley and goes by itself once it has cleared the path; see [A push waiting on its stand](#a-push-waiting-on-its-stand). A push that starts in the alley keeps `(holds short of <callsign>)`; a forced plan never says it. |
| `(passes close to <callsign> at <stand>)` | `TugPassesCloseWarning` (`TugPlanWarningKind.PassesCloseToStand`) | A plain push (not `PUSHF`/`PUSHMF`) for which no path keeps the usual floor from an aircraft at its stand, and which passes it no closer than `TugMovePlanner.TightPassBufferFt` (10 ft). Accepted; the detector holds the tow to that smaller floor against that aircraft alone (`TugPlan.TightPasses`). It replaces a hold-short note for the same aircraft. |
| `(taxi out blocked by <callsign> at <stand>)` | `TugTaxiOutBlockedWarning` (`TugPlanWarningKind.TaxiOutBlocked`) | A bare `PUSH` whose kept end has no first turn toward the usual taxi out (either way onto the taxilane where there is none to judge) that keeps an aircraft at its stand at the floor, and no longer straight back clears it. The push is flown as planned. It takes the place of a hold-short note for the same aircraft; a passes-close note for it stays, ahead of this one. Never spoken. |
| `(ends facing <dir>, not <dir>, to clear <callsign> at <stand>)` | `TugTurnedStopWarning` (`TugPlanWarningKind.TurnedStop`, `GroundCommandHandler.TurnedStopNote`) | A push onto a taxiway moved to another stop on it, to clear an aircraft at its stand, whose nose then lies `TugMovePlanner.TurnedStopDeg` (45°) or more off the usual push's and whose 8-point compass word differs (`FacesAnotherWay`). Both words read the magnetic heading, the new facing first. A stop where the usual push ends, or a longer straight back, gives none. |
| `(<stand> is a taxi-out stand)` | `ParkedStandDeparture` (`TaxiOutStandNote`) | A `PUSH` or `PUSHM` off a stand whose departure is `TaxiOut`; it follows the readback's own note and comes before the plan's notes. The push is made; `PUSHF` and `PUSHMF` carry no such note. |
| `(<stand> normally needs a push first)`, or `(<stand> needs a push first: the turn is blocked by <callsign> at <stand>)`, the `at <stand>` left out once the blocker has left its stand | `ParkedStandDeparture` (`GroundCommandHandler.JudgeStandTurn` in `GroundCommandHandler.TaxiOffStand.cs`, added by `WithResponseNotes`) | A `TAXI` or `TAXIAUTO` of a jet or turboprop off a stand whose departure is `PushBack`; it follows the `[warnings]` and `(cross X)`. The taxi is made, never refused. The second form names the aircraft at its stand that blocks the first turn, judged by `GroundConflictDetector.FindStandTurnBlocker` (see [Waiting on the stand](#waiting-on-the-stand)); a response that reaches no controller (`WAIT`, a reaction delay, a queued block) puts the blocked note on `PendingWarnings` as an amber line instead, without the parentheses. A scenario-scripted taxi, a piston or helicopter, and a `TaxiOut`, `Either` or unnamed stand carry none, and a scripted taxi waits like any other without the note. The note is never spoken; the pilot's own clause is described below. |
| `(<callsign> pushed facing <hdg> [on <lane>] and turns about to taxi; <pushes> would have faced the route)` | `GroundCommandHandler.PushTurnAboutNote.cs` (`PushTurnAboutResultNote`, read in `TryTaxiCore` before the phases reset) | A `TAXI` or `TAXIAUTO` of an aircraft in `HoldingAfterPushbackPhase` whose route turns it about: the start logic's turn-about target (`TaxiRoute.TurnAboutTargetNodeId`) lies, or else the route's first leg departs, at least `GroundNavigator.ReversalEntryThresholdDeg` (135°) off the nose. A bare push's facing stays the RPO's to give (the alongside rule is unchanged), so the taxi is made as cleared and the warning replaces any preset look-ahead. The lane is named only while the aircraft stands on that taxiway (`StandsOnTaxiway`: within `AtNodeToleranceFt` of a node or `OnTaxiEdgeMaxOffsetFt` of an edge). `<pushes>` are `PUSH <lane> <next taxiway>` (when it meets the lane) and `PUSH <lane> FACE <compass>`, or `PUSH FACE <compass>` with no lane, joined by `or`; the `FACE` is the reverse of the nose when the nose is within 45° of the occupied edge's axis (`AlongLaneToleranceDeg`), else the route's first-leg bearing. A live TAXI applied at once (`TaxiDispatch.ResultReachesController`) carries it as a parenthetical before any `(blocked by …)`; a typed `WAIT`, a reaction-delayed TAXI, a scripted TAXI and a TAXI in a queued block firing later put it on `PendingWarnings` as one amber line instead, and their result lines carry none. Never spoken. |

### Waiting on the stand

A `TAXI`, `TAXIAUTO` or `RTAXI` off a `PushBack` stand whose first turn an aircraft at its stand would block does not start it. `JudgeStandTurn` runs once the taxi has started, takes the first primitive the navigator flies (a slow turn off the stand), samples it every 5° of sweep with `GroundConflictDetector.WouldStopForParked` (the detector's own closing check: the limit it would give is 0), and the first aircraft that would stop it, in ordinal callsign order within a sample, is the blocker.

The aircraft then waits (`TaxiingPhase.WaitsOnStand`, `StandWaitFor`, both snapshotted on `TaxiingPhaseDto` and omitted at their defaults): it stays nose-in at 0 kt, keeps `Ground.ParkingSpot`, and `TaxiingPhase.OnTick` only keeps its navigator set up.

`GroundConflictDetector.JudgeStandWaits` (`GroundConflictDetector.StandWait.cs`, called by `JudgeThenApplyStandWaits`) runs at the top of `ApplySpeedLimits`, after the per-pass reset. It judges the turn again each pass against every aircraft that can keep the wait (`KeepsStandWait`): one still on its stand, parked or held, holding after its push, under a tug, and the aircraft waited for, whatever it is doing; one taxiing past does not count.

While one would stop the turn, the aircraft is held at 0 with the reason "waits on the stand" and that aircraft as its yield target. The wait outlasts the blocker's own push and ends on the first pass when none would stop the turn, or on a `BREAK` given with no hold on it; `EndStandWait` clears the parking spot and the aircraft taxis under the ordinary rules. Under a `HOLD` or `GIVEWAY` it keeps the wait, on its gate and pushable, until released, also after the blocker has left; it then taxis on `RES`. A `BREAK` under the hold is spent on it: it is refused (`GroundCommandHandler.BreakRefusedWhileHeldOnStand`, with the `RES` refusal's text, or "Unable, holding; RES to taxi" once nothing blocks the turn) and arms no conflict break; a `HOLD` or `GIVEWAY` given to a waiting aircraft also spends a `BREAK` given before it (`SpendBreakOnStandHold`, at dispatch), so a later `RES` releases only the hold, whatever the order and timing. To make it go now: `RES`, then `BREAK`.

`StandPresence.IsStillOnStand` (`AtParkingPhase`, or a `TaxiingPhase` with `WaitsOnStand`) is the one predicate by which a waiting aircraft is parked to everyone else: `GroundConflictDetector.Classify` reads it Stationary with no direction, `Rests`, the forced-tow exemption and `NeighbourCandidate.From` (the phase name others see is At Parking) treat it as parked, `ArrivalParkingPicker` does not offer its gate, and `ParkedStandDeparture.Of` still reads its stand.

Two aircraft waiting for each other is possible only when each blocks the other's turn; a push of either ends it.

While it waits:

- Every push form works as from the gate and replaces the `TAXI` (`TaxiingPhase.CanAcceptCommand`; `TryPushback`, `TryPushbackMulti`, the `PUSHP` check and `InstallTugMove` read `StandPresence`; `DropWaitingTaxi` drops the route and a `GIVEWAY`; the push releases a `HOLD`). A crew that had asked for pushback still calls ready to taxi after that push, as from the gate.
- `RES` is refused, "Unable, waiting for SWA1905 at 27" (the stand named while that aircraft is still on it; `GroundCommandHandler.ResumeRefusedWhileWaitingOnStand`). Both refusals judge the turn when the command arrives (`FindStandTurnBlocker`, as a `TAXI` does), or, while a restored taxi has not rebuilt its turn, name the aircraft the wait last named. When nothing blocks the turn any more, `RES` is the ordinary `RES`. After a `HOLD` or `GIVEWAY`, `RES` releases that and the wait goes on, or ends if nothing blocks the turn any more.
- A new `TAXI`, `TAXIAUTO` or `RTAXI` is judged as the first was, except that the aircraft waited for counts in any phase, so a blocker already under a tug still holds it; the note then names it without its stand (`(29 needs a push first: the turn is blocked by SWA1905)`) and the pilot has no clause. A route whose first turn is clear taxis at once.
- The client treats it as at its stand (`AircraftCommandApplicability.IsOnItsStand`: At Parking, or Taxiing with a parking spot), so the Push back to… menu, Push route… and the push preview are offered as from the gate.

The pilot's clause for a blocked turn is `CommandResult.PilotRemark` (`GroundCommandHandler.BlockedTurnRemark`): it ends the whole transmission, after every other command of the line, `, we're blocked by the aircraft at gate 27, we'll wait` (spoken "at gate two seven", the stand named as the ready-to-taxi call names it, `PilotResponder.DescribeReadyToTaxiLocation`), and every block result carries it. A `TAXIAUTO` has no pilot readback and carries none.

### A push waiting on its stand

A push that must wait for an aircraft in its alley waits on the stand instead of starting and stopping part-way. The phase stays `PushbackPhase` (the client's menu gates key on the name); `StandPresence.PushWaitsOnStand` is true while the stand push-off has not moved the aircraft and it is at rest, and `StandPresence.PushWaitsOnStandForAircraft` while it also has a wait list.

To every other aircraft it is a parked one at its stand (`PhaseNameSeenByOthers`, `TargetSpeedSeenByOthers`, `Rests`, `Classify`, `IsParkedAtStandOrAfterPush`), and its stand stays its own until it moves. `StandPresence.IsStillOnStand` is unchanged: the command-side readers that count a waiting push as on its stand add `PushWaitsOnStand` explicitly.

`GroundConflictDetector.PushStandWait.cs` (`JudgePushStandWaits`, `PushStandWaitsFor`) runs right after the taxi wait in `JudgeThenApplyStandWaits`; both waits judge the state at the start of the pass.

The wait is a stored list set at acceptance (`AircraftGroundOps.TowWaitsFor`, seeded from the planner's `TugPassesNeighbourWarning` callsigns) plus a live test of the whole push path: the path is simulated at `TugMovePlanner.StepFt` and cached per phase by pose and move list (never snapshotted), a listed aircraft's remaining route is sampled as point poses every 5 ft at the floor alone, and its live pose is judged with the tow's row clearance.

A listed aircraft stays listed while what is left of its path (its remaining move, each judged with its own kind) comes into the push path. The push holds at 0 while the list is not empty and goes by itself once the aircraft have taxied clear of the whole path. A forced tow (`PUSHF`) is never judged.

A pushing aircraft the list names is held against the waiting push by the outline rule as against any resting aircraft (`PushbackYieldForTraffic`), while the waiting push stays held by its wait.

- **Readback.** A push accepted on its stand whose plan waits for an aircraft adds `(waits at the gate for <callsign>)`; one that starts in the alley keeps `(holds short of <callsign>)`. A forced plan never says "waits at the gate".
- **Status and label.** The status reads "waiting to push" (`AircraftStatusDescriber`), "pushing back" once it moves; the arrow label is the existing yield target ("→UAL300").
- **`RES`** is refused with the existing "Unable, waiting for <callsign>[ at <stand>]", naming the first waited-for callsign in ordinal order.
- **`BREAK`** starts it for 15 s (`PushbackPhase` accepts it); once the push has moved its wait is over for good.
- **`PUSHF`** replaces it with a forced push planned from the stand. Any other `PUSH` form (`PUSH`, `PUSH <twy>`, `PUSH $<spot>`, `PUSH <stand>`) is accepted and re-planned from the stand round every parked aircraft, a late-parked one included. `PUSHM` is planned from the stand, a `TAXI` leaves from it, `PUSHP` and `ParkedStandDeparture` are unchanged.
- **Late-parked.** An aircraft that parks at a stand inside the push path after the push was accepted (the plan recorded its judged neighbours in `AircraftGroundOps.TowJudgedNeighbours`, each with its stand, and one counts as judged only while still at it) is added to the wait list, so the hold, status, `RES` refusal and arrow apply and nothing re-plans; the push resumes when it leaves the path.

  The RPO is warned once per parked callsign per tow (`TowHeldWarnings`, never during a `BREAK`): "{pusher} is held at {pusherStand} for {parked}, which parked at {parkedStand} in its push path: give {pusher} a new PUSH". A late-parked aircraft that is itself a push waiting on its stand is not listed.

  One given a `TAXI` whose turn the push blocks waits on its stand naming the push ("the turn is blocked by {P} at {stand}": `FindStandTurnBlocker` counts a push that has not moved), and both stay until the RPO gives one of them a `PUSH`.
- **A tow already moving** that is stopped by its outline rule for a late-parked aircraft is held at 0 and gets one amber warning through its `PendingWarnings`: "{mover} is held short of {waiting} at {waitingStand}, which waits at its gate: give {mover} a new PUSH, BREAK or PUSHF" (without the stand when the waiting aircraft has none).

  A tow held there at rest (`PushbackPhase.IsHeldMidPush`: it has moved, `SpeedLimit` 0, at rest) takes any new `PUSH` form, re-planned from where it stands round every parked aircraft with `PreviousKind` as a `PUSHM` redirect has, and is refused with the reason when no plan exists from there; a re-plan that does not end on a stand records no stand.

  A moving tow, and an unmoved push off a stand that is not waiting, keep "Unable, only face/tail amendment accepted during pushback".
- **Blocking each other.** When the aircraft of a stand-off are all stopped waiting for one another, the RPO gets one "are blocking each other" line, except where the "held short of … waits at its gate" line above already told it ([conflict-and-visual-detection.md](../conflict-and-visual-detection.md), Wait cycle line).
- **Client.** `AircraftDto.PushWaitsOnStand` reaches `AircraftModel` and `IMenuAircraft`; the pushback menu offers "Ignore ground conflicts (15 s)" (`BREAK`) and a bare "Push back" for a waiting push only, see [client-context-menus.md](../client-context-menus.md).
- **Menu live check.** `PushTargetLiveCheck` gives a push the sim accepts and that waits the outcome `WaitsFor(callsign)`: the Push back to… row reads "waits for <callsign>", is not dimmed, has no "push anyway" chip and sends the plain push. AI Ground treats it as blocked and keeps standing by.

## Parked neighbours — the outline rule in `GroundConflictDetector`

A tug-moved aircraft (push or pull) against a **parked or held** neighbour is judged by sweeping its `GroundOutline` — a cross of the fuselage segment (extended 30 ft ahead of the nose tip for the tug on a pull, which overstates a towbar rig by ~15 ft since the 30–40 ft figure is measured from the nose gear; conservative), the wing at the reference point and a tailplane 40 % of the span wide at the tail — along `RemainingPath` against the neighbour's outline, whatever bearing the neighbour lies on from the direction of travel.

`ComputeClosingLimit` and `IsClosingConflict` send a tug move against a parked or held neighbour to `TugMoveLimit` before the closing-bearing test (`IsClosing`) that every other pair takes, so a push backing past a neighbour abeam or behind it is held short of the outlines meeting (KSFO E10V past E8).

The segments have no width, so a modelled 25 ft is about 19 ft of skin clearance for a B738. The outline floor's buffer is AC 150/5300-13B Table 5-1's recommended minimum parking position clearance (§5.6.2.2, the AC extracted under `.claude/reference/faa/ac-150-5300-13b/`), read by the pair's more demanding design group: `GroundOutlineSweep.SmallPairWingtipBufferFt` = 10 ft when both aircraft are ADG I or II, else `WingtipBufferFt` = 25 ft (`PairWingtipBufferFt`; `GroundOutlineSize` carries each aircraft's group). Table 5-1 is the AC's figure for entering or exiting a parking position; holding the whole tug move to it, turning tows included, is the owner's ruling, not the AC's:

- **Floor.** The clearance may never drop below `min(buffer, clearance at the move's start, row clearance) − 0.5 ft`, and never below the 0.5 ft slack: 9.5 ft for an ADG I/II pair, 24.5 ft when either aircraft is ADG III-VI. The **row clearance** (`GroundOutlineSweep.RowClearanceFt`, #475a) is the least clearance as the mover's outline at the pose the tow started from (`TugRowAnchor.TowStartPose`) slides along its own nose axis in the first move's direction (aft for a push, forward for a pull) past the neighbour: the row's own wingtip gap.

  It counts only for a neighbour whose nose is within 10° of the mover's, same direction (`RowAnchorNoseToleranceDeg` [J]), when it is at least `RowAnchorMinFt` = 10 ft [J]; a neighbour on the push line overlaps the slide and keeps the start floor.

  The anchor is set when the tug move is installed, carried through continuations and facing amendments, cleared when the tow ends, snapshotted (`AircraftGroundOpsDto.TowRowAnchor`), and a new `PUSH`/`PUSHM` starts a fresh one from the current pose. Without it a push off OAK gate 27 was held forever beside a B738 on staggered gate 29 (row gap 16.5 ft, start floor 24.5 ft).

  Off OAK 26 a B738 pushed straight back passes a B738 on staggered 27 at a 6.5 ft row gap, under `RowAnchorMinFt`, so the floor stays at 24.5 ft and `PUSH TE` / `PUSH TC` are held about 25.8 ft from the neighbour. The push menu fades both as blocked by it, and their "push anyway" chip sends `PUSHF`, the RPO's override. 7110.65 §3-7-2 NOTE 2 and AIM 2-3-4.b.1 set no ramp-tow wingtip minimum; the floor's 10 ft and 25 ft are Table 5-1's. The 25 ft of the detector's passing-abeam readers (`RequiredLateralClearanceFt`, the nose and tail clearance) stays a judgement call.

  Real OAK 26/27 spacing for two B738s is unverified: 123.9 ft centre to centre is less than span plus Annex 14's stand clearance, so the vNAS stand points may be the oddity (`PushTargetLiveCheckHoldTests.Oak_Gate26_PushTe_B738OnGate27_CompletesAsTheLiveCheckSays` and its `PushTc` twin pin the hold).

  The floor is anchored to the **move's start pose**, not the live one: a floor that followed the mover down ratcheted it into contact a foot at a time. Neighbouring stands usually start closer than 25 ft, and a move that never closes on them passes.
- **Tight pass.** A tow accepted past an aircraft at its stand at the smaller margin (`TugPlan.TightPasses`, see the planner) carries that aircraft's callsign on `AircraftGroundOps.TowTightPasses`, set when the tow is installed or re-planned mid-push, cleared with the row anchor when the tow ends and snapshotted (`AircraftGroundOpsDto.TowTightPasses`).

  Against it, while it is still at its stand, `TugNeighbourSweep.AnchorFt` lowers the row-clearance term of the floor to `TugMovePlanner.TightPassBufferFt` (10 ft) when that is the smaller, so the floor is 9.5 ft; against every other aircraft the floor is the usual one. The planner and the detector build the term in that one place, so a push accepted past an aircraft is not stopped by it.

  The outline rule is for a neighbour that is parked or held (`Rests`): once the neighbour is given a `TAXI` it is a mover, the outline rule and the tight floor end for it, and the moving-pair rules (`RequiredLateralClearanceFt`, 25 ft) judge the tow against it.
- **Stop.** The sweep covers the whole **continuing run** of the tow — the rest of this move plus every queued move up to the first reversal (`GroundConflictDetector.TugRunContinuation`; a reversal is a full stop and a change of kind, so nothing past it needs braking for yet) — so a neighbour that a *later* move of a continuous tow would foul is seen one braking distance out, not at the move boundary with 5 kt on.

  The point where the swept clearance crosses the floor is interpolated between the last clear and first fouled samples.

  Once that point lies within the stopping margin — the braking distance from `PushbackSpeed` at `TugDecelRate` plus one detector interval (0.25 s) of travel, 23.2 ft for a jet, constant for the move — the move takes a **braking limit** (`outline stop`, `TugMoveBrakingLimitKts`): the speed from which the tug can still brake to rest at the towbar rate before the outlines meet, `√(2·a·(d − one interval of travel))`, zero inside that last interval.

  Physics clamps `IndicatedAirspeed` to the limit each sub-tick, so the clamp follows the curve down instead of halting the tow.

  The limit is floored each pass at the live ground speed less one detector interval of braking at `TugDecelRate` (`TowbarBrakingFloorKts`): the fouled point is interpolated between path samples and jitters by a foot or two as they move, which from a curve the tug is riding could otherwise ask for more than the towbar rate in one pass; a fouled point already at zero along (the contact backstop) is held at zero, not floored.

  The neighbour shows as the yield target from the first foot of braking (`ShowTugMoveYield`: any limit under the main-gear speed the move is commanding right now, `PushbackPhase.CommandedSpeedKts` × `cos δ` with δ read off the towbar's angle to the nose — the creep speed on a creep move's last stretch, so a limit at or above the gear's creep speed there names nobody).

  Measured (B738 into a crossways B738): OAK 25 `PUSH TE` finds the stop 47.7 ft out, sheds 1.0 kt/s along the curve and rests 27.4 ft off the neighbour's outline; the SFO 6A pull rests 26.6 ft off, tug counted. The last second before rest sheds ~1.2 kt from 1.46 kt (a zero-ended √ curve clamped at 4 Hz), which the tests treat as the stop itself.

  Measured at the live speed the margin would be zero at rest and the stop released every tick, so the margin uses the commanded speed. A move still further out than the margin takes no limit and is re-measured next pass, which is what lets a push creep past a neighbour it will clear.
- **Never stationary.** An aircraft under an active `PushbackPhase` never classifies as `Stationary`, whatever its speed: physics nulls `TargetSpeed` when IAS reaches a zero limit, and a stopped pull would otherwise leave conflict resolution and inch forward ~0.2 ft/s. A controller hold (`IsImmobile`) makes it a passable obstacle once it has braked to rest.

This replaces the half-wingspan lateral test for these pairs, which compared the room along a straight line against two half-spans and so held a straight push whose neighbour sat beside the tail (issue #222 at OAK gates 25/26) while being blind to a turn that swings the tail into a neighbour further along. Movers, shadows and the give-way-to-pushback arbitration are unchanged — see [conflict-and-visual-detection.md](../conflict-and-visual-detection.md).

## A push against a routed taxier

A running push or pull and a taxiing aircraft on a route are judged by their swept paths: where the two never share a zone neither is held, and where they do, one stops at its last clear point, the tug included (`pushback zone hold`). A pull leg takes this rule only when the taxier has no hold for the tow (A taxier yields to a tow, below). A follower, a runway crosser, a routeless mover and a moving live-traffic shadow are judged the same way, each by a swept path of its own; a shadow or crosser is never held for the tow. The rule, who goes and what it leaves to the older pushback rules are in [conflict-and-visual-detection.md](../conflict-and-visual-detection.md) (A push against a routed taxier).

## A taxier yields to a tow — `GroundConflictDetector.TaxierPastTow.cs`

The mirror of the outline rule: a taxiing aircraft yields to a tug move (a pull or a push under way or stopped partway, judged along its remaining path to its end pose, and an aircraft resting where its tow ended) whose path its turn would foul. `JudgeTaxierPastTow` sweeps the taxier's whole outline along its route ahead (the arc or pivot of its turn included) against the tow's poses, and holds it before the turn at the last clear point so the outline keeps the pair's floor from the tow and its path: the pair's buffer less the slack, 24.5 ft when either aircraft is ADG III-VI and 9.5 ft for an ADG I/II pair, not anchored to where the taxier stands (`PathCrossFloor.PairBuffer`).

The sweep is `GroundOutlineSweep.PathCrossPoses`, the tug rules' query, in a frame on each tow pose. The taxier's path is chord-split like a tow's: a dip under the floor between two clear samples counts, at the clear sample that ends its chord. A clearance that reads NaN counts as a foul. The tow's poses stay point samples, and the taxier's turns in place are not refined: their samples share one along-distance, so no chord between them is split. Splitting them by swing as well was measured over the whole Yaat.Sim test project on real KSFO and KOAK geometry and changed no verdict, so they stay point samples.

The wait runs one way: the tug's own stop or yield against a taxier holding for it lifts, so the tow finishes first. A taxier already rolling inside its turn is never braked by this rule. The tows a taxier held for in the last pass are `AircraftGroundOps.TaxierHeldFor`, snapshotted, so a taxier at rest that was holding for a tow stays held while its own pose fouls the tow's path.

The same sweep also releases a taxier the closing check holds beside an aircraft parked or held at rest (not a tow) while it turns about: `TaxierTurnAboutClearsParked` sweeps the outline along the path the navigator will fly (`TaxierTurnAboutPathAhead`: the brake leg `GroundNavigator.TurnAboutBrake`, the current slow turn, the reversal arc `GroundNavigator.PendingTurnAboutArc`, then the route) and lifts the hold only when `FirstTaxierFoul` finds the pair's floor kept the whole way.

So a taxier turning about beside one parked neighbour taxis out while one whose turn swings into the next stays held. A turn that fouls the pair's floor leaves one other release, for a taxier that starts inside that floor and whose path opens the gap (`TaxierInsideFloorPathOpens`; [conflict-and-visual-detection.md](../conflict-and-visual-detection.md), the `Crossing` row).

A tow's outline check also holds the tow short of a taxier at rest held inside its floor (`TaxierHeldInsideTowFloor`). That pair stops both sides, and `NeedsSingleHolder` keeps `ResolveCrossing` from releasing one: both stay held until the controller acts.

A taxier already inside a tow's floor that never held for it (it is not in `TaxierHeldFor`) gets no verdict from this rule: it falls to the give-way rule and the proximity stop, which is the wedge above. Two pushes that end in one lane facing the same way (KSFO F6 and F7) leave the rear aircraft unable to taxi out first; sending it `TAXI` leaves both held until the held aircraft is itself given `TAXI`.

**Warnings.** One amber/RPO note each, once per tow:

- The tow is at rest at a named end spot and the turn cannot clear it: "UAL300 holding short of A, unable to pass traffic at spot 5A" ("holding on A" when the taxier is already on A).
- The taxier has been held 60 s by a tow that stalls partway (`AircraftGroundOps.TowHoldElapsedSeconds`, counted by `FlightPhysics.UpdateTaxierTowHoldTimer`), by a plain push at rest with no end spot, or is in the standoff above: "UAL300 holding short of A, unable to pass traffic under tow off D4", or "... under tow" when the tow did not start at a stand (`AircraftGroundOps.TowedFromStand`, recorded when the tug move is installed and kept by a redirect of a tow under way).

## A push held beside an aircraft resting off a stand — `GroundConflictDetector.TugFinishShort.cs`

Two pushes into one lane can leave the later one stopped by the outline rule beside an aircraft resting off a stand (`IsRestingOffAStand`: `Rests`, and neither `StandPresence.IsStillOnStand` nor `IsParkedOnStandForOthers`, so one that finished its own push, holds in position, holds after a runway exit or is held at rest; a stop the tow was not planned to wait for, `TowWaitsFor`). Each pass notes every tug-move stop (`NoteTugOutlineStop`, `NoteTugTrafficStop`); `CloseTugFinishShortPass` then judges a push at rest whose stops were all against such aircraft (`JudgeHold`, the hold kept on `AircraftGroundOps.TowPushHold`, a `TugPushHold`). Pulls, pushes whose stop is for a mixed set or a vetoed one, planned waits (`TowWaitsFor`) and pushes waiting on their stand are not judged.

- **Finish short.** The push ends where it rests, as a completed push (`PushbackPhase.FinishShort`, offered through `AircraftGroundOps.TowFinishesShortFor`), only when `PushbackPhase.CanFinishShort` allows it (a push, not a pull, not `PUSHP`, not waiting on its stand, ending off a stand), it is within `GroundConflictDetector.FinishShortWithinFt` (20 ft) of its planned end measured along its remaining path (`PushbackPhase.TowRemainingFt`), and the planner's taxi-out check from that pose is clear (`TugTaxiOutCheck.FirstBlocker`, as in the planner). The later tug moves are dropped, the end spot cleared, and the RPO gets once "UAL100 finished its push short, clear of UAL200".
- **Otherwise it holds.** The push keeps its hold and the RPO gets "UAL100 holding its push for UAL200" once per hold, `PUSHP` and tows to a stand included. The push completes by itself once the blocker leaves. A new tow, even at the same pose, starts a hold of its own, so the line can come again.
- **Veto.** A stop against moving traffic free to keep moving (the lateral pushback yield, `PushbackYieldForTraffic`) vetoes the finish short for that pass without ending the hold.
- **Snapshots.** `TowFinishesShortFor` and `TowPushHold` are not snapshotted: a restore into a hold recomputes them on its first pass and may repeat the holding line once.

At KSFO F6 and F7, sending the other aircraft `TAXI` leaves both in the give-way wedge described in A taxier yields to a tow, until the held aircraft is itself given `TAXI`.

## Writing a push brief

A brief for pushback or tug-move work cites the rules above by section and quotes a probe for every gate, spot or route it names; it never states a push's outcome from reasoning alone. Most dispatches that came back underspecified or blocked did so on a premise the planner's rules falsify.

**Probe before naming a gate.** LayoutInspector shows what the planner reads, not what it decides; it has no push flag.

1. The geometry, through the `layout-inspect` skill: `--parking` / `--spots` for stand and spot positions and headings, `--node N --node-depth 2` for the edges round a gate or spot, `--taxiway T` for a taxiway's edges, `--node-angles` for a junction. Quote the stand heading, the spot, and the taxiway edges behind the stand in the brief.
2. The plan: a test calling `TugMovePlanner.Plan(layout, request, out refusal)` against the real layout, as `TugMovePlannerTests` does; quote the move kinds and the refusal, if any. The client's Push route… preview plans with the same call and refuses in the same words.
3. The flown path, when the shape matters: record the run with `TickRecorder` and render it with `--ticks <json> --html <out>` ([Designing a push shape](#designing-a-push-shape)).

**Premises a brief must not assume.**

- **A plan exists.** "Unable, cannot line up on X from here" is a legal outcome for a spot or lane goal; a stand whose lead-in does not line up with its lane needs T0, T4 or T5, or has no plan.
- **The planner routes round a neighbour.** Past an aircraft at its stand it does, for every form: the push is planned round it (a longer straight back, the same stop with a pull forward, another stop on the taxiway), passed as close as 10 ft with `(passes close to …)`, or refused naming it, and never held at a standstill for it (the plan-time sweep under [The planner](#the-planner--tugmoveplanner)).

  Only past an aircraft held or holding does a push stop short of it at fly time, shown as the yield target, with `(holds short of <callsign>)` in its readback.
- **`PUSH <X> <facing-twy>` tows to the junction.** It stops one routine radius plus half a fuselage short of a near junction, and lined up at the exit when the junction is farther (rule 7).
- **`PUSH <X>` ends lined up on X.** Across (≥ 45° crossing) stops on the centreline across it; a crossing just over 45° ends across the lane; a filleted end stops past the taxiway's end node on the stand heading, not lined up on X (rule 6).
- **Spots abeam on parallel sub-lanes are reached without a reversal** (SFO 6A/6B always reverse; their two best plans differ by 1 ft).
- **The fuselage may cross any taxiway behind.** The flown-path check refuses movement-area pavement outside the 300 ft behind-stand exemption and the leaving/arriving exemption.
- **A plain plan's "as stored" is not a clearance check.** For a `PUSH <twy>` goal `TugMovePlanner.NeighbourRefusal` sweeps no neighbour: a plain push is judged once, on the candidate kept (`FirstStandNeighbourFouled`), so an aircraft at its stand decides it (planned round, passed close or refused).

  One held or holding is flagged by the `(holds short of <callsign>)` note (`NotePassedNeighbours`); a taxilane target can also be cross-checked with the forced plan's `TugForcedPassesNeighbour` note, `PushTargetLiveCheck` or a sim run.
- **The layout knows the ramp's real limits.** Jet bridges, terminal faces and pavement polygons are not in it; a push-off sweep toward the terminal is unchecked.

**Refusal texts**, as the RPO sees them (pin them verbatim in a test):

| Text | Where |
|---|---|
| `Pushback requires aircraft to be at parking` | `GroundCommandHandler.TryPushback` |
| `A tug move requires the aircraft to be at parking, holding after a pushback, or already under tow` | `GroundCommandHandler.TryPushbackMulti` |
| `Unable, a tug move needs at least two points — use PUSH to reach a single one` | `GroundCommandHandler.TryPushbackMulti`, off tow only (at parking or holding after pushback); under tow one point is accepted |
| `No airport ground layout available` | `GroundCommandHandler.ResolvePushTarget` and the other layout-reading handlers |
| `Cannot find taxiway '<X>' near aircraft` | `GroundCommandHandler.ResolvePushToTaxiway` |
| `Cannot find facing taxiway '<F>' near <X>` | `GroundCommandHandler.ResolvePushToTaxiway` |
| `Cannot find spot '<name>'` / `Cannot find parking '<name>'` / `Cannot find node '#<N>'` | `GroundCommandHandler` stand and spot goal resolution, named by `DescribeTugTarget`; the client's Push route… preview refuses a multi-target token the same way |
| `Unable, taxiway X is not behind the aircraft` | `TugMovePlanner` (`TryStraightBackCandidate`: no lead-in junction, Across, Alongside or filleted-end candidate), rule 6 |
| `Unable, <goal> is ahead of the nose — the aircraft has to be pushed back off the stand first` | `TugMovePlanner`, a node goal off a stand |
| `Unable, cannot line up on <goal> from here` | `TugMovePlanner`, no candidate survives |
| `Unable, <hint> is passed through; only the last point takes a facing` | `TugMovePlanner`, a `PUSHM` hint with a facing |
| `Unable, the move to <goal> would swing into <callsign> at <stand>` | `TugPlanBuilder.Judge` (`NeighbourRefusal`) for faced goals; `SwingRefusal` after `TryPlanAround` and `TightPlan` for every goal, the aircraft being at its stand |

**Rules under revision.**

A brief touching one of these names the open issue and says which side of the change it assumes. The open issue is the Across/Alongside split at 45° (YAAT-41).

They also include the tug-versus-parked floor, tow speed by category and the type-blind tight steering angle (YAAT-38).

## Designing a push shape

When it is unclear how a push should be shaped, render the candidate options as LayoutInspector tick-playback HTML, one run per option (TickRecorder JSON → `--ticks --html`, the involved taxiways highlighted and the key nodes annotated), and show them to the user before anything is built. The user picks or corrects the shape from the renders; no push geometry is decided from reasoning alone.

## Notes / footguns

- **The `AtParkingPhase` precondition is reachable by warp.** `WARPG @<gate>` parks the aircraft, so an instructor can set a pushback up directly. A warp onto a spot or a taxiway node leaves it holding, and `PUSH` is still accepted there (`HoldingAfterPushbackPhase`) but plans without the stand push-off.
- **The two best 6A → 6B plans differ by 1 ft** (324 ft push-side T1 vs 323 ft pull-side T2), so which wins can flip with a slightly different start pose. Both give the same push-then-creep-pull kinds.
- **A turn-entry test must not pick its turn from the planner's 5 ft samples**: which turn a test finds then depends on where the samples fall. Judge the braking against every turning step ahead, as `PushbackPhase.TurnEntryLimitKts` does.
- **The tight steering angle (67.5°) is type-blind**: inside a 737's ±78° nose-gear limit, but at or past what a connected towbar rig steers on a B777 (tiller ±70°). It only fires for an explicit `PUSH FACE` over 135°.
- **A `Creep` move runs at 5 kt for most of its length**: the 3 kt creep applies only within `PushbackPhase.AlignCreepFt` (30 ft) of the planned end, not over the whole spot pull-forward distance.
- **A 5 s dwell covers only 4 whole still seconds** at one-second sampling; assert ≥ 4 in an E2E, or sample sub-ticks.
- **`ReplayOneSubTick()` is replay-only**; a live E2E samples per second and bounds |Δnose| by that second's displacement.
- **`RemainingPath` subdivides** the simulation's samples through `TugPathSamples.Subdivide` (pieces no longer than 5 ft, the nose turning no more than 5° over one), the same subdivision the planner's `TugNeighbourSweep` builds its paths with; the samples themselves are not snapshotted, but each cache's anchor is: it is a lazily rebuilt cache whose contents depend on where it was built (the path is reused until the aircraft has moved 2 ft), so a restore that rebuilt it from the live pose would differ at sub-foot precision from a run that never restored, and a decision that reads the path that finely would diverge. `PushbackPhaseDto.MovePathAnchor` and `RunPathAnchor` carry the pose the cache last simulated from, the move's progress then and the continuation it was asked for; a restored phase simulates its first remaining path from the anchor when its first call passes equal moves (by value), else from the live pose, logging `[Push] {Callsign}: restored path anchor dropped, continuation changed`. A re-plan into value-equal moves between capture and that first call is adopted on restore though a live run would have re-simulated, an accepted gap. A snapshot from before schema 62 restores no anchor and simulates from the live pose on first use. A call with a continuation and one without keep separate cache slots, so the two chains can alternate without invalidating each other: at most two chain simulations per 2 ft of travel, not two per sub-tick.
- **Legacy snapshots**: a pre-tug-move spot pushback that had not reached its staging point restores without its pull-forward (Warning logged).
