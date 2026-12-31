# Taxi back over the landing runway: get clear first, then turn

The design of YAAT-4566 (an arrival or a crosser told to taxi back over a runway gets all of itself past the hold line before it turns or holds). The rulings are in the issue; its sub-issues are the briefs of section 5. Line numbers were read at main 288c65f3f; nothing here was run. Distances come from LayoutInspector on the committed layouts, aircraft figures from `tests/Yaat.Sim.Tests/TestData/FaaAcd.json`.

Paths are under `src/Yaat.Sim/` unless given in full. Short names:

| Short | File |
|---|---|
| GCH | `Commands/GroundCommandHandler.cs` |
| CC | `Commands/GroundCommandHandler.CarriedCrossing.cs` |
| TP | `Phases/Ground/TaxiingPhase.cs` |
| CRP | `Phases/Ground/CrossingRunwayPhase.cs` |
| REP | `Phases/Ground/RunwayExitPhase.cs` |
| HP | `Data/Airport/TaxiRoute.HoldPasses.cs` |

## 0. Four findings that shape the design

1. **The settled route shape already has its machinery.**
   - Write the route as `… → E → V → E → …`, where E is the exit bar and V a virtual clear point. E then has an Exit row and an Entry row instead of one `Both` row (`Data/Airport/RouteRunwayBars.cs:148-160`).
   - `ExitPassArrival` (HP:169-180) then exempts the way out, and the hold binds only on the way back. This is YAAT-4564's mechanism. No second stop and no new hold field are needed.

2. **The navigator does not fly it today. Two one-line edits are needed.**
   - *Arrival at V.* A 180° corner makes `StraightArrivalThresholdNm` return the whole leg length (`GroundNavigator.Tick.cs:310-324`), so the aircraft would "arrive" at V as soon as it is on the leg.
   - *The turn at V.* `_segmentFromIsVirtual` is true only for segment 0 (`GroundNavigator.Setup.cs:41`). At V, `ReversalTaxiwayEdge` therefore returns null (`GroundNavigator.TurnAboutGeometry.cs:743`), and the wide arc swings off the taxiway.

3. **A refused command never reaches the live aircraft.**
   - The dispatcher runs the block on a clone and returns the first refusal (`Commands/CommandDispatcher.cs:1008-1012`).
   - "Refused, but pulls clear" can therefore be `Success=false` only where the aircraft is already doing it (RunwayExitPhase). Everywhere else the TAXI must be accepted with an unable answer. The precedent is the end hold it cannot make (GCH:1069-1071, 1343-1350).

4. **Every fitting type clears the line at the ordinary clear point (½ length + 10 ft).**
   - The wing's reach back toward the line in the turn is about ½ span − pivot radius:

   | Type | Reach back | Clear point |
   |---|---|---|
   | C172 | 13.9 ft | 23.6 ft |
   | PC12 | 19.0 ft | 33.7 ft |
   | BE20 | 18.7 ft | 31.9 ft |

   - So "rolls further if its sweep needs it" (test case 7) fires only when V falls too near a graph node or off a straight edge. Keep it as a dry-run guard.

## 1. Route shape

**Segments:** `lead (aircraft → E)` + `out (E → n1 … → V)` + `back (V → … n1 → E)` + `onward (from E)`.

- **lead**: the ordinary resolution of a synthetic path `#E` from the aircraft's pose. It reuses start picking, the approach leg and resuming mid-curve (GCH:1204-1216). It is empty once the centre is past E.
- **out**: the crossing's tail walk. `WalkAhead`, `AppendWalkedPath`, `CutStraight` and `AppendShapedCut` (CRP:1683-1929) already build whole edges plus one cut leg to a `VirtualNode`, clamped short of another runway's bar (CRP:1650-1676). They are private, so brief 1 extracts them.
- **back**: the same nodes reversed. Its first leg, V → last real node, is made with `VirtualNode.CreateSegment` and carries the taxiway's name.
- **onward**: the TAXI resolved for a stand-in aircraft at V, already turned about and in `HoldingInPositionPhase`. This gives what the sim would answer there, so bars, HS, destinations and pair refusals need no second set of rules.

**Placing V.** Start at ½L + `MarginFt` (`RunwayTailClearance.cs:27,34`). For a type that fits, step on 5 ft at a time until all of these hold:
- V is on a straight turn-about taxiway edge.
- V is more than one pivot radius from both edge ends (`TurnAboutTaxiwayEdge`, `TurnAboutGeometry.cs:719-728`).
- `GroundNavigator.FirstTurnFrom` (`GroundNavigator.FirstTurn.cs:59`), run on a scratch route starting at V, is not `HeldUnable`. It must turn the same way with E cleared and uncleared, because a cleared runway drops out of the footprint check (`GroundNavigator.TurnAbout.cs:203, 215-221`).

Stop looking at the first junction past the ordinary clear point. If no spot is found, treat the type as not fitting.

**Turn-about point.** `TaxiRoute.IsTurnAboutPoint(nodeId)` is derived, not stored: a negative node id whose in-leg starts where its out-leg ends. `TaxiingPhase.IsHoldShortCleared` (TP:1811-1815) returns false for it, so the navigator plans a stop there as at a bar. `ArriveAtNode` finds no hold there and goes on (TP:2438, 2500).

**Exemption.** `StampExitPasses` never exempts a DestinationRunway hold (HP:160). The builder sets E's exemption itself after stamping, so `TAXI D RWY 28R` from exit D also pulls clear first.

**Alternative considered:** a `ClearRunwayPhase` leg followed by a route that starts at V. The navigator would need no edit. But the assigned route would not contain the way out, the exit pass would be invisible to occupancy and AI readers, and a TAXI repeated on the way out would have two representations. It is not plainly better, so keep the settled shape.

### Consumer inventory

| Reader | Sees | Verdict |
|---|---|---|
| `RouteRunwayBars.Of` / `FarBarOf` | E as Exit, then E as Entry with its partner | Works |
| `RouteMaterialiser.AnnotateHoldShorts` (:269) | Runs per resolution, never on the composite | Builder merges onward's holds, then stamps |
| `ComputeHoldShortPositions` → `OffsetBefore` | `PassAfterExit` walks back along V → E (`VirtualNode.cs:453-462`) | Works; run on the composite |
| `CarryPriorRunwayCrossing` | First bar is an exit pass, so nothing is cleared (CC:46-50) | Works. For a crosser it still names the crossing; replace the words |
| `TaxiRouteAutoCross`, `ApplyCrossKeywords`, `CROSS` | One uncleared hold at E, the way back | Works; next-only is right |
| `RouteCrossings.BeingLeft` / `JustLeft` | Exit row ahead or just passed | Works |
| TP `TryHoldAtSetBackStop` (:1453) | Along-route distance to the stop, about 10 ft at V; takes the hold at ≤ 3 ft (TP:58) | Works, 5 ft spare after arrival tolerance; pin it |
| TP `PaintAwareDistanceToHoldShortFt` | Guarded by `ReachesBarAtSegmentEnd` (:780) | Works on the way out |
| `CrossingSegments`, crossing tail | Skips exit passes (HP:89); slice ends ½L past the bar, before V | Works |
| CRP `FindOnwardStop` (:772) | Does not see V as a stop, so it can hand over too fast | **Edit** (brief 5) |
| `RunwayOccupancy.IsClearedPastTheMarking` (:755), `RouteStopsShortOfTheMarking` (:820) | Free on the way out; first stop is nose at the line, outside | Works |
| `OccupiedRunwayGoAround.RouteStopPose` (:663) | The stop on the way back | Works |
| `SituationFlagCalculator`, `TaxiRouteProgress`, `RunwayCrossingRule` | Pass-aware through `HoldAtSegmentEnd` | Works; AI may CROSS early, which clears the way back only |
| Conflict sweeps (`GroundConflictDetector.Sweeps.cs:265-320`) | Out and back in route order; the real arcs once the turn starts | Works, no edit |
| `BuildOccupiedHoldShortNodes` (`SimulationEngine.Tick.cs:1604`) | A TaxiingPhase claims no bar, so an arrival may pick the blocked exit | Today's gap; follow-up issue |
| `ToSummary`, `FormatTaxiwaySequence` | `D D` collapses to `D` | Works |
| Readback walk (`PhraseologyVerbalizer.cs:1156-1256`) | Skips the exit pass, stops at E | Works |
| yaat-server DTO (`../yaat-server/src/Yaat.Server/Simulation/DtoConverter.cs:1790`) | Taxiway string only | No change |
| Client drawn route (`src/Yaat.Client/ViewModels/GroundViewModel.cs:3728`) | Re-resolves from names | Draws no loop to V; accept |
| Snapshot (`TaxiRoute.cs:783-869`) | Virtual ends saved by position, ids a function of position | Works, no bump |
| Copy sites (`TaxiRoute.cs:243`, `RolloutTaxi.cs:1120`, `RampEdgeHold.cs:294`) | Must copy the one new field of brief 6 | Edit in brief 6 |

## 2. Where the decision is taken

**Hook:** the last line of `ResolveTaxiFromPosition` (GCH:1196). The hook is pure, so previews and the dry run agree with the live TAXI. New code goes in `Commands/GroundCommandHandler.PullClear.cs` and `Phases/Ground/RunwayBeingCleared.cs`.

**Site.** A part of the aircraft is inside runway R's lines and it is leaving by bar E:

| Phase | Where E comes from | What happens to the phase |
|---|---|---|
| RunwayExitPhase, path committed | `ExitPathForHoldShort` (REP:3033, already internal) | Fits: replaced by TaxiingPhase on the composite. Refused: untouched |
| TaxiingPhase between the bars | The exit row ahead or just passed (`RouteCrossings`) | Replaced either way |
| CrossingRunwayPhase | `TargetNodeId` | Replaced by TaxiingPhase, as every TAXI mid-crossing does today |
| HoldingAfterExit, HoldingShort, HoldingInPosition with the tail inside, facing away | Nearest same-side bar | Replaced either way |
| HoldingAfterExit, tail clear | – | Today's path; the composite only if today's turn is `HeldUnable` and the type fits |
| LandingPhase (rollout) | – | Unchanged: a stored route must head on from the exit (`JoinStoredRoute`, `RolloutTaxi.cs:986`) |

**Trigger.** The site exists, and today's resolution does one of these:
- Its route turns about where it stands (`TurnAboutShape` not None).
- Its route meets E as `Both`, or ends there on an uncleared hold.
- Its first bar of R is not E's exit.
- It was refused for want of room to turn.

A route that names a loop by another taxiway meets E as a plain Exit and is untouched.

**Crossers.** The predicted rest point is the nose past the near marking (`CrossingRunwayPhase.NosePastMarkingFt`, CRP:637) plus `StoppingDistanceFt` at `TaxiDecelRate`:

| Predicted nose at rest | Result |
|---|---|
| At or short of the line | Today's path |
| Past by ≤ L/3, type fits, nothing over the edge (`AnyPartOverStrictPavement`), dry-run turn clears the pavement | Turn on the near side |
| Anything else | Finish, with E = the far bar |

A near-side turn needs a footprint exception. Today only parts already past the line at the start are judged against pavement (`HoldLineFootprint.cs:136-143`), so the C172's wing is refused. That is the "holds and says unable" at s = 11 and 12. The route carries `TurnsBackShortOfRunway` (string, additive in the snapshot) to say the whole aircraft is judged against that runway's pavement.

## 3. The refusal

- **Marker:** `CommandResult.NoRoomToTurnAround`, set where GCH:2377-2415 builds the refusal. Those methods move to the new file, which shrinks GCH.
- **RunwayExitPhase:** `Success=false` with the new words. The exit runs on to its own stop past the bar (REP:2092) and reports clear as today.
- **Every other site:** `Success=true`, with the unable as message and readback.
  - It installs `TaxiingPhase` over lead + out, ending at V, then `HoldingInPositionPhase`.
  - `CompleteRoute` keeps a queued phase (TP:2554).
  - If the stop was cut back at another runway with the tail still inside, it queues `HoldingInPositionPhase(other, cleared)`, which says "not clear" (`HoldingInPositionPhase.cs:32, 94-97`).
- **An earlier accepted route is dropped.** I read "holds there for another route" that way. It departs from "a refused TAXI drops nothing", so check it.
- **Words:** as settled. Already clear: today's line. A crosser that cannot turn gets the "Unable …" line, not "Already crossing …".

## 4. Invariants

1. After a TAXI while leaving or crossing, the aircraft never rests with a part inside the lines, except for HOLD, traffic, or another runway's line.
2. No part passes back over the line in the turn, cleared or not (near-side turns excepted).
3. The way back holds at E unless auto-cross or a CROSS given with or after this TAXI cleared it.
4. One TAXI gives one decision and one answer; a restore says nothing again.
5. The same TAXI repeated while pulling clear gives the same V and clears nothing.
6. A refusal never brakes a rolling aircraft.
7. The nose never passes another runway's line.
8. The runway stays occupied until every part is past or back behind the line.
9. A TAXI that leads on, or names a loop, resolves exactly as today.

### Case table

"Holds short" means nose at the line, all parts outside. "Refused" means pulls clear and holds for a route.

| Where the TAXI lands | C172 | PC12 | B738 | B77W |
|---|---|---|---|---|
| Exit, short of or over the line | Clears, turns, holds short | Same, V at 33.7 ft | Refused, exit runs on | Same |
| Taxiing out, tail inside | Same as above | Same | Refused; old route dropped; holds at V | Same |
| At rest, tail inside, no HOLD | Moves up, turns, holds short | Same | Refused, moves up by itself | Same |
| Holding after exit, tail clear | Turns there, holds short | Same | Today's refusal, does not move | Same |
| Crossing, nose at rest ≤ L/3 past | Turns on near side, taxis back | Same | Finishes, refused | Same |
| Crossing, further on | Finishes, turns, holds short of the way back | Same | Finishes, refused | Same |
| Crossing, can stop short | Today's path | Same | Same | Same |

| Modifier | End state |
|---|---|
| Auto-cross on | Clears, turns, crosses without stopping at E; crossing starts only after the turn |
| Auto-cross on + HS 28R | Holds short on the way back |
| CROSS in the same line, or while pulling clear | Clears the way back only |
| TAXI repeated while pulling clear | Same V, nothing cleared |
| TAXI repeated at the hold | Today's rule: an RPO room clears it, solo does not |
| HOLD | Stops and stays, not clear; RES goes on to V |
| Traffic ahead | Waits; after 3 s says not clear; goes on when free |
| Next taxiway closer than L (KOAK G, C 98 ft past the line) | C172 and PC12 turn before C; a longer type stops across C, tail 10 ft past |
| Another runway's line close (KSFO K, B772) | Nose at 28L's line, "not clear of 28R" |
| `TAXI D RWY 28R` | Clears, turns, holds short as a departure |

## 5. Brief split, in landing order

**YAAT-4238's files:** I call `FirstTurnFrom` (`GroundNavigator.FirstTurn.cs`) and read `ExitPathForHoldShort` (REP). I edit none of RunwayExitPhase.cs, GroundNavigator.cs, .Tick.cs, .FirstTurn.cs or GroundConflictDetector*.cs. A signature change to those two members there would touch this work.

**1. Extract the tail walk (no behaviour change).**
- Files: new `Phases/Ground/TailWalk.cs`, CRP (about 250 lines out), new `TailWalkTests`.
- Test: the C172 walk past #361 on KOAK G ends 23.6 ft on, on edge #1119-#1146.
- At risk: `Issue1356FarBarTailWalkStaysOnTaxiwayTests`, `Issue905BareCrossingEndTests`. Keep unedited.

**2. The out-and-back leg and the navigator.**
- Files: new `Data/Airport/TaxiRoute.TurnAboutPoints.cs`, new `Phases/Ground/PullClearLeg.cs`, TP:1814 (in place), `GroundNavigator.TurnAboutGeometry.cs:743` (in place), new `PullClearLegTests`.
- Red tests, KOAK G off 28R, composite route installed by the test, C172 and PC12:
  - The turn starts within 3 ft of V.
  - No part comes inside the line at any tick.
  - It ends in `HoldingShortPhase` at #361.
  - The same holds after a restore on the way out, in the jog and in the reversal.
- At risk: `TaxiwayTurnAboutAimTests`, `TaxiStartsOnOccupiedTaxiwayTests`, `HoldLinePassTests`. Keep unedited.

**3. The TAXI after an exit, types that fit.**
- Files: new `GroundCommandHandler.PullClear.cs`, new `RunwayBeingCleared.cs`, GCH (hook; move GCH:2377-2415 out), new `PullClearTaxiTests`, `COMMANDS.md:1171`, `USER_GUIDE.md:967`.
- Red tests: `TAXI G RWY 28L` at every second of the exit at G, solo and RPO, asserts `TickOutOverTheLine` then `AssertHoldsShortOnTheWayBack`. Add auto-cross, HS, CROSS in line, CROSS later, a repeat, and `RWY 28R`.

At-risk tests for brief 3:

| Test | Ruling |
|---|---|
| `TaxiRepeatedOnTheRunwayTests.ShortOfTheExitBar_…_SaysTheCrossing` (20-28 s) | Change to "clears, holds short at G's bar" |
| `CarriedCrossingAfterExitTests.Exiting_TaxiOverTheRunwayToTheFarBar_SaysTheCrossing` | Same change |
| `TaxiRepeatedOnTheRunwayTests.TaxiingToTheFarBar_SameTaxiAgain_…` | Rewrite as "repeat clears nothing until the hold" |
| `SecondTaxiWhileGettingClear_NeverStopsInsideTheLines` | Keep; add the tail-clear assertion |
| `TaxiBackOverTheLine_…`, `ExitPassCommandTests`, `TurnAboutAtRunwayBarFootprintTests` | Keep unedited |

**4. The refusal, arrivals.**
- Files: `PullClear.cs`, `RunwayBeingCleared.cs`, `Pilot/PilotResponder.cs`, new `PullClearRefusalTests`, `CarriedCrossingAfterExitTests.cs`, `docs/pilot-phraseology.md`.
- Red tests:
  - B738 and B77W off KSFO 28R at D: refused, speed never falls to 0 inside, tail ≥ 10 ft past.
  - B738 at rest inside: moves up with no command.
  - B772 on K: not-clear call.
- Check B77W at D/#833: 28L's bar is about 253 ft on, so the stop is cut back about 1 ft with the tail still clear.
- At risk: the `B738, J` rows of `TailStillInsideTheBarLeftBy_…` change to refused and clear. 15/33's bar #517 lies about 100 ft from J's 28R bar, so check whether the walk meets it before asserting where it stops.

**5. A crosser finishes.**
- Files: `PullClear.cs`, `RunwayBeingCleared.cs`, CRP:772 (V counts as a stop), `CrossingUnderwayTests.cs`, new `CrosserTaxiedBackTests`, `COMMANDS.md`.
- Red tests: remove the `turnsBack` exemption (`CrossingUnderwayTests.cs:86-94`); C172 past a third finishes, turns, holds short, needs CROSS; B738 with the nose 2 ft over finishes and is refused.
- Until brief 6 lands, near-side crossers also finish. That is safe, but not yet the ruling.
- At risk: the "said once" assertion of that sweep moves to the new words where the route turns back.

**6. The near-side turn.** Seven files, because the field and its DTO go together.
- Files: new `CrossingTurnBack.cs`, `TaxiRoute.cs` with `TaxiRouteDto.cs` and the copy sites, `HoldLineFootprint.cs`, `GroundNavigator.TurnAbout.cs:191-205`, `CC` (say no crossing), `CrosserTaxiedBackTests`.
- Red tests: C172 released at KOAK 28R, TAXI back at 1 and 2 s (predicted nose about 1 to 3 ft over): stops, turns, all parts behind the near line, occupied until then; at 4 s it finishes.

**7. Holds, traffic, restores, docs.**
- Files: new `PullClearReport.cs`, TP (one call, paid for by moving a helper out), new `PullClearInterruptionTests`, `docs/ground/pathfinder.md`, `docs/ground/navigator.md`, `docs/architecture/ground-taxi.md`.
- Red tests: traffic ahead gives one not-clear call after 3 s, reusing `BuildHoldingPositionNotClearTrafficAhead`. HOLD then RES, and restores in all three stages, may already pass; keep them as pins.

Briefs 3 to 6 each need the aviation review and the full `test-all`. Stop and report any recording replay whose hold list changes outside these cases.

## 6. Two rows the case table leaves open

1. **HOLD, then a refused TAXI**: the aircraft stays held, says "unable, no room to turn around on D, request another route", and waits for `RES` or a new route. It does not claim to be taxiing clear.
2. **TAXIAUTO for a type that cannot turn, given inside the lines**: refused like a TAXI. Looking for a way ahead first is an issue of its own.
