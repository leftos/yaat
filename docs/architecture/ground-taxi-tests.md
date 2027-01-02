# Ground taxi tests — tasks, tests and footguns

Where the ground taxi and FOLLOWG behaviour is pinned by tests.

## Subsystem docs

- [ground/README.md](../ground/README.md)
- [ground/navigator.md](../ground/navigator.md)

## Test locations

  - **Ground taxi**: `Simulation/GroundTaxi/OakUwFilletCornerTests.cs` (bundle replay: fillet routing + speed profiles). `Simulation/GroundTaxi/HoldOnCurveTests.cs` (a `HOLD` landing mid-fillet keeps the navigator ticking, so `RES` does not write the aircraft backwards onto the stale playback pose — the hold contract in [`ground/navigator.md`](.././ground/navigator.md)).

    `GroundNavigatorRouteEndSpeedTests.cs` (`RouteEndSpeedKts`: a taxi whose destination-runway bar is already covered by a stored clearance arrives rolling, an uncleared one still arrives stopped; plus the two runway-incursion guards — a heavy reaches 0 kt before the roll per 7110.65 §3-9-6.c, and a `CTOC` inside the bar does not cross it).

    `Simulation/SfoCtoIntersectionDepartureE2ETests.cs` (the SFO taxiway-E intersection departure reaches the takeoff roll within the pinned seconds of the clearance and never parks on the runway side of the holding position).

    `Simulation/GroundTaxi/OakSimplePushThenTaxiApproachTests.cs` (unit-level: a PUSH-then-TAXI route starting behind the aircraft is driven to via a free-space leg, not teleported onto). `Simulation/GroundTaxi/OakSimplePushThenTaxiApproachReplayTests.cs` (E2E replay of the same PUSH/TAXI session off a recording).

    `Simulation/GroundTaxi/OakPushTeThenTaxiTests.cs` (YAAT-708: a B737/B738 held on KOAK TE after a bare `PUSH TE` off gate 31 or 29 is accepted `TAXI T U W RWY 30`, `TAXI $E` and `TAXI TE $E`, turning the 117°/104° corner toward T; the taxi to spot E flies the corner before the spot stop).

    `Simulation/GroundTaxi/PushThenTaxiSweepTests.cs` (YAAT-41: for each KOAK/KSFO stand and each taxilane its push menu offers, a B738 pushed by a bare `PUSH {lane}` is accepted a `TAXI` onto every taxiway the lane meets, and moves off or completes its route; the full sweep is `Nightly`, the known OAK/SFO cases run on every change).

    `Simulation/GroundTaxi/TaxiApproachLegTests.cs` (`TaxiApproachLeg.Prepend` unit cover: the four refusal shapes plus the along-runway-roll case, and the runway-bar start measured along the occupied edge). `Simulation/GroundTaxi/TaxiFromShortOfARunwayBarTests.cs` (a TAXI from short of a runway bar gets an approach leg to the bar, and holds at it when the aircraft is within its painted stop). `Simulation/GroundTaxi/TaxiFromAFilletArcToARunwayBarTests.cs` (the same for an aircraft on the fillet arc ending at the bar: approach leg to the bar, nose stopped at the marking). `VirtualNodeTests.cs` (position-hashed virtual-node ids: same position → same id, a foot apart → a different one, cross-process determinism).

    `Simulation/GroundTaxi/OakTaxiMidRunwayCrossingTests.cs` (YAAT-710: a `TAXI` given to a C56X crossing KOAK 28R, on the runway between its bars or off its pavement short of the north marking, keeps 28R cleared and finishes clearing it instead of holding at the far bar).

    `Simulation/GroundTaxi/CrossingUnderwayTests.cs` (a C172 crossing KOAK 28R on B, given `TAXI` again until its tail passes the far marking: the crossing is named and kept cleared, and the aircraft does not stop between the hold lines).

    `Simulation/GroundTaxi/SeaCrossingNotYetReachedTests.cs` (YAAT-732: a C172 on KSEA C past the line through D's 34R marking but short of the crossing is held by a plain HOLD and holds short as written on a re-route that leaves the crossing out). `Simulation/GroundTaxi/OakTaxiToOccupiedStandTests.cs` (YAAT-711: a `TAXI` to a KOAK stand another aircraft is parked on names the occupant in its response, also on the landing rollout, and says nothing for a free stand).

    `Simulation/GroundTaxi/TaxiStartsOnOccupiedTaxiwayTests.cs` (a TAXI to an aircraft mid-way along a straight taxi edge starts on that taxiway, at KOAK C and KSFO B, and one in a fillet arc starts at the arc's end ahead).

    Its route-aware-start cases: a route behind turns a C172 about to the far node, reported `TaxiTurnAboutShape.FromFarEnd` with that node as target until that leg is flown; a route drawn back through a runway holding position, with no leg to it, and a scripted B738 whose node ahead resolves none also report `FromFarEnd`.

    Its gear-fit cases: a B738, lined up or angled 30° across (a reversal of about 150°), refuses "no room to turn around", as do a C25A and an AT76, while a C208 turns about; a B738 angled 60° across (a corner of about 120°) is accepted and turns toward the far node; the angled B738 on a scripted TAXI keeps the route ahead; a scripted TAXI is never refused, and a controller's TAXI after a push (held after a pushback) is accepted too, also across a mid-push snapshot restore.

    Its turn-about cases: a C172 and a C208 cleared to a taxiway behind them on KOAK C, and a C172 on a drawn route to the C node behind, turn about with their centre within the 12.5 ft TDG 1A half-width of C's centreline, at no more than ω·R on their type's turn-about radius (`TurnAboutFit`).

    `Phases/Ground/TurnAboutFitTests.cs` (the gear fit over real FAA records: a C208 and a C172 fit, an E55P, AT76, C25A, B738 and DH8D do not; the C208's 5.85 ft radius; a type absent from the database fits only as a piston or helicopter; with gear figures missing only a TDG 1A non-jet fits; an unrecognised TDG is judged by category).

    `Simulation/GroundTaxi/TaxiwayTurnAboutJunctionTests.cs` (a C172 meeting a reversal of 135° or more at a real KOAK/KSFO taxiway junction, arriving at the node or at a tangent point short of it, keeps rounding the corner at its corner speed instead of turning about at the pivot speed).

    `Simulation/GroundTaxi/TaxiwayTurnAboutAimTests.cs` (where a taxiway turn about's reversal rolls out: N152SP's replay on KOAK D rolls out on D's bearing, holds it to abeam node 366 and turns onto H tangent to H's centreline; a C208, a longer straight and a type with no FAA record re-centre; a C172 at a real acute branch is re-aimed past the junction, not when it holds short there).

    `Simulation/GroundTaxi/TurnAboutAtRunwayBarFootprintTests.cs` (an aircraft at rest short of a KOAK/KSFO runway bar and cleared back over its taxiway turns about with no part past the hold line, else holds, says "unable, no room to turn around on {twy}, holding short of runway {rwy}" once and survives a snapshot; owns `TickOneSecondBySubTick`, the sub-tick stepper mirroring `SimulationEngine.RunSecond`).

    `Simulation/GroundTaxi/TaxiwayDepartureHeadingTests.cs` (`TaxiCoverageRunner.TaxiwayDepartureHeading` faces away from the runway at a bar).
    `Simulation/GroundTaxi/BareTaxiFirstStepHeadingTests.cs` (a bare `TAXI` naming only the taxiway the aircraft is already on is refused and the aircraft stays put: on KOAK B at the south 28L bar, facing either way or holding short of 28L; a directed `TAXI` or one with `HS`/`CROSS` is not bare). `Simulation/GroundTaxi/TaxiReadbackCutTests.cs` (the TAXI readback is cut at the first stopping hold short; a covered `CROSS`/`RES` in the block adds no clause; the continuation readback of a `CROSS`/`RES` mid-route).

    `Simulation/GroundTaxi/SfoSpot10JoinATests.cs` (YAAT-717: SFO spot 10 `TAXI A` takes no T9, its first segment and every junction stay within the turn limit, and three recorded poses hold; with `Issue396GateBridgeDeepeningTests` it covers the start bridge).

    Its stop and restore cases: N152SP stops square to a bar at node 366, also when the hold short is issued on the held straight, and a restore mid-reversal, on the held straight, mid node turn or on the square stop line replays the uninterrupted run.

    `Helpers/AirTaxiStands.cs` (the stands `Commands/AirTaxiRunwayCrossingWarningTests.cs` sends a helicopter to, to assert the per-runway ATXI crossing warning on real layouts).

    `Helpers/KoakTaxiwayC.cs` (KOAK's long straight C edge west of H, `LongEdgeWestOfH`: the mid-edge pose the turn-about and mid-edge taxi tests stand on).

    `Helpers/RunwayBarFixture.cs` (`RunwayBar(airport, designator)`: a real airport's runway with its TestData ground layout and the lowest-numbered hold-short bar abeam the pavement, null when unavailable; the fouling tests place aircraft against it).

    `Phases/CrossingRunwayTailClearTests.cs` (the tail-clearance leg past a runway crossing follows the aircraft's own route first and the layout's straightest continuation only once the route runs out, and the phase hands the route back at the right segment; a type missing from the FAA database clears by half its CWT fallback length).

    `Commands/GroundExpediteCommandTests.cs` (the `EXP` token on `TAXI`/`TAXIAUTO`/`CROSS`: parsing, the bare-`CROSS EXP` and no-runway refusal, readbacks and echoes, what ends a route or crossing expedite).

    `Simulation/GroundTaxi/GroundExpediteTaxiTests.cs` (the expedited taxi and crossing physics: cap, acceleration, per-crossing scope, Super/Heavy and `SPD`).

    `Simulation/GroundExpediteRolloutTests.cs` (`TAXI`/`TAXIAUTO … EXP` on the landing rollout: exit choice at the expedite limit, a standing `EXIT x EXP`).

    `Phases/ClearRunwayPhaseFallbackLengthTests.cs` (`CLRWY`'s pull-forward past the hold bar uses the same CWT fallback length for an unknown type). `Simulation/GroundTaxi/SfoVideoRoutePinTests.cs` (the SFO ground-controller routes from the ZOA familiarization video and SOP — 28/1, 28/28, 19/10, 19/19, 10/10, supers — resolve with exactly the hold-shorts each clearance implies; start points by gate/spot/bar/junction name).

    `Helpers/RecordingGroundData.cs` (the ground data a recording test builds its engine on: `Evergreen(why)` serves today's `TestData` layouts, `VersionPinned(archivePath, why)` the archive's bundled ones, `why` required), `Simulation/RecordingArchiveLayoutGuardTests.cs` (fails a test file that opens a layout-carrying archive without one of the two factories, reads `ReadLayout`/`ReadAllLayouts` directly, or builds `new TestAirportGroundData()` for it).

    `Helpers/SubTickDriver.cs` (`TickSubTicksUntil`: steps the spine a sub-tick at a time, calling back after each) and `Helpers/SpeedLossWatch.cs` (the largest per-sub-tick speed loss, leaving out only a stop's final take from ≤ 3 kt to 0; ground stop tests).
    `Helpers/SfoGroundHarness.cs` (engine + SFO layout builder, name-resolved spawns at parking/spot/hold-short/junction, `TickUntil`, order-preserving hold-short assertion with route dump, `DeadlockGuard` for multi-aircraft choreography).

    `Simulation/SfoBravoToOneLeftConnectorTests.cs` (`TAXI A F1 B 1L` / `C Z B 1L` thread the M1 stub to the 1L bar with the `via M1` note, the engine drives it to the hold; 1R / 28L off B still refuse with the same message; the connector finder's accept/reject cases).

    `Simulation/GroundTaxi/SfoSimultaneousAlleyPushTests.cs` (two tugs pushing into adjacent alley lanes — SFO 5A/5B, SOP 3-5.c.i — both complete with at most a brief in-line yield; a pusher aimed dead at another aircraft still stops while an abeam one clears).

    `Simulation/GroundTaxi/SfoDepartureFunnelTests.cs` (the 28/28 west-plan departure funnel: four B738s stage at F1-on-1R, A1 and the 1R bar, release 3-1-4-2 with RES/FOLLOWG/CROSS, FUN4 clearing 1R first, end in a 28L line 3-4-1-2 ranked 1..4 with nobody on 28L).

    Its `FOLLOWG` release, `Release_3_1_4_2_FollowG_Fun4CrossesFirst`, runs with `GroundConflictDetector` resolving follower-against-other pairs.

    `Phases/Ground/FollowingPhaseHoldShortTests.cs` (a follower reaching its own destination bar holds as a departure, and does not stop at the far-side bar of a runway it is leaving).

    `Pathfinding/ForcedPushLegPlannerTests.cs` (`/PUSH`/`/PULL` legs: only the forced kind after the stand push-off, a `/PUSH` onto a spot ends on the stop, a forced leg with no flyable plan is refused, a pull whose 30 ft tug lead ends on a taxiway is refused, marked points plan onto the pose or are refused on a taxiway, runway or holding position).

    `Data/Airport/TowerCabVideoMapTests.cs` (`TowerCabVideoMap.Read`: which features become two-point segments, file order, the hash, the warnings and the non-FeatureCollection throw; the OAK fixture `TestData/TowerCabMaps/oak.geojson`).
    `Data/Airport/TestAirportGroundDataVideoMapTests.cs` (the shared harness builds OAK on that videomap, so its hold-short points equal the snapped parse and differ from the null-map one).
    `Data/Airport/SpotEdgeBuildTests.cs` (the layout build's spot-edge chains: point resolvers, edge names, skipped entries), `Data/Airport/SpotLinkTests.cs` (the ratchet: every committed layout's spots have an edge, the unlinked ones listed; `Mia_ShippedSpotEdges_LoadAndBuildEveryChain` builds MIA's shipped chains on an unfilleted layout),
    `Data/Airport/StandLeadInTests.cs` (the sidecar `standLeadIns` loader checks and the layout build's lead-in connector, warnings and fall-backs), `Simulation/GroundTaxi/SfoGateD12LeadInFromATests.cs` (SFO D12 joins A, so `TAXI K A @D12` avoids spot 6B), `Helpers/TestStandLeadIns.cs` (an airport's shipped lead-ins for a test that builds its layout).
    `Data/Airport/SidecarHelipadTests.cs` (sidecar `helipads` in the layout build: a listed parking is built as a helipad, a map without the section is unchanged).
    `Data/Airport/HoldShortBarFlagTests.cs` (the layout build marks every runway bar `GroundNode.IsShortBar`, as the cross-track measurement reads it, and no other node).
    `Commands/ParkedStandDepartureTests.cs` (a parked aircraft's stand departure: the layout's answer, the sidecar per-name override and area rule, a helipad as TaxiOut, none off a stand).
    `Commands/PushLegKindAndFreePoseParseTests.cs` (the suffix and `~lat/lon[/facing]` grammar, examples and non-examples, NaN/Infinity refused). `Simulation/GroundTaxi/MarkedPointPushTests.cs` (a marked-point tow flown through the handler ends on the point; a snapshot mid-tow restores to the same end pose and keeps its `KeptPlan` (`PushPlanKind.FreePose`); a mid-tow `FACE` is refused as keeping its plan).

    `Phases/Ground/PushbackMoveBoundaryTests.cs` (SFO E6 `PUSH $6B`, a three-move plan: the tug holds 5 kt through the straight→turn boundary, still stops and dwells before the reversal pull, completes on 6B, and a taxi clearance that cuts a continuing move stops the aircraft dead).

    In the same plan every second's speed change stays within `CategoryPerformance.TugAccelRate`/`TugDecelRate`, the tug holds push speed through the turn instead of easing onto a wingtip cap ahead of it (`HoldsPushSpeedUntilTheTurnBrake`), and every stop is reached at the `FinalApproachKts` crawl first.

    `Pathfinding/TugAlleyClearanceTests.cs` (a push kept off the movement area — a spot, stand or node goal — stays outside a taxiway's Airplane Design Group object-free half-width plus a 5 ft margin: SFO taxiway A is ADG IV at 121.5 ft off a 218 ft parallel to Y).
    `Pathfinding/TugOutlineClearanceTests.cs` (`TugOutlineClearance.Clearance` equals `GroundOutline.Clearance` to the bit over pairs of outlines that overlap and that stand clear).

    The airport's own runway-width bucket shares `AirplaneDesignGroups.FromRunwayWidth`'s buckets with the hold-short wingtip floor, F8→7A and E12→7B stay clear via the straight-then-line push, and D7 `PUSH A F1` — sent onto A — is not held to it.

    `Simulation/GroundTaxi/PushTowSpeedTests.cs` (SFO E1 `PUSH $7` flown end to end through `PushbackPhase` and physics: the tug holds `PushbackSpeed` through turns while the main gear slows by the cosine of the nose-gear steer angle, a creep move only slows to `PushbackAlignSpeed` over its last `AlignCreepFt` = 30 ft, and the final pull onto the lane turns onto the lane heading without passing it).

    `Simulation/GroundTaxi/PushReadbackNotesTests.cs` (a `TugPlan`'s warnings — a long push, a far facing junction, a taxiway foul — reach the RPO as parentheticals on the push/`PUSHM`/`FACE`-amendment readback and never the pilot's spoken readback, which is verbalized from the command).

    `Simulation/GroundTaxi/SfoSixAlleyChoreographyTests.cs` (pusher from D15 into 6A/6B vs an arrival taxiing the other alley lane: never slowed on the far lane to D16; on T6A to gate E9 a moving pusher abreast at ~140 ft costs a bounded hold via the trail limit and a parked one costs nothing — a D-pier push into T6B never enters T6A).

    `Simulation/GroundTaxi/SfoYankeePushTests.cs` (B12: plain `PUSH Y` ends on Y with the nose on the stand heading; a B752 `PUSH A` control).

    `Simulation/GroundTaxi/Issue899DetourConnectorTests.cs` (a taxi detour crosses an uncleared runway only straight and never runs along or turns on it, and between two named taxiways uses only digit-named stubs, RAMP, non-movement taxilanes or taxiways the clearance names; the rest is refused "Unable, A and B do not connect" or "no route from A onto B ahead" and the aircraft stays put).

    KCOS `TAXI A2 C2` is refused, C2 being a high-speed exit, unless a sidecar `crossingPairs` entry declares the pair, which the tests declare in themselves over the real layout, and then a B738 is refused "can't make the turn" while a C172 crosses.

    The search and the post-hoc filter agree on every bridge.

    `Simulation/GroundTaxi/SfoYankeeTaxiOutPinTests.cs` and `Pathfinding/SfoYankeeConnectorChoiceTests.cs` (after `PUSH Y A1`, `TAXI Y A A1 1R` leaves Y through AY3 ahead of the nose, not AY2 behind it: the connector detour ranks candidate bridges by pavement cost plus a reversal charge against the aircraft's pose — the resolver-level pin and the flown taxi-out).

    `Simulation/GroundTaxi/SfoSixAlleyArrivalAheadOfPushTests.cs` (an E6 push to 6B against an arrival taxiing T6A to E9: the arrival is through the alley and parked while the push is still on its first leg, the push completes to 6B afterwards, and the two never close inside 90 ft — the former F-6 wedge pin, now a regression guard against a re-introduced hold).

    `Simulation/Ual58Spot9ReversalTests.cs` (SFO bundle replay of the "UAL58 did a loop" report: after `TAXI A F 28L` off spot 9's T9/A junction, the entry-alignment reversal and the turn onto A must cancel into a net ≤180°/peak ≤210° rotation that gets established on A's 27.6° bearing rather than compound into one ~270° sweep; a second case pins the free-space arc leaving gate G10 against overshooting the 21 ft ramp leg before it settles on spot 9).

    `Simulation/GroundTaxi/ForcedPushTests.cs` (`PUSHF`/`PUSHMF`: parses and describes back to itself, keeps every part of the plain push/tug-move grammar).
    `Simulation/GroundTaxi/PushWaitsOnStandTests.cs` (a push that must wait for an aircraft in its alley waits on the stand and goes by itself; the readback, status, `RES` refusal, `BREAK`, `PUSHF` and new `PUSH`; the late-parked warning and a held tow re-planned, on real KSFO and KOAK stands) with `Simulation/PushbackPairTieBreakTests.cs` (the push-pair tie-break).

    A plain push a parked neighbour or an unnamed taxiway would refuse suggests the forced form, which the neighbour-ranking step keeps the most room to (`TugNeighbourClearance.Shortlist`) and the detector never brakes for. Forcing keeps the runway, holding-position, sanity-guard and start-overlap refusals — with no suggestion — and every `PUSHM` pass-through hint.

    `AircraftGroundOps.ForcedTowIgnoresParked` is set on install and a forced/plain amendment, cleared on completion or a command that clears the tow, and round-trips a snapshot. Each rule a forced plan overrides is noted once on the readback (`TugPlanBuilder.AddOverride` keeps a neighbour at its closest pass).

    A faced goal no template lines up on takes the geometric fallback onto the spot. `Simulation/GroundTaxi/SfoPushOntoATests.cs` (SFO D11, E13T, E13K, F10, C10, C11: a bare `PUSH A` takes the documented Across rule and ends with the aircraft's centre on A on the stand heading; `PUSHF A` installs the identical plan since nothing is about to force past).

    `Simulation/GroundTaxi/SfoPushOntoT7AFromF5Tests.cs` (SFO F5 `PUSH T7A`, whose push lands on T7A's filleted end: accepted, read back as across, ends on the stand heading past T7A's end).

    `Simulation/GroundTaxi/PushmHintE2ETests.cs` (`PUSHM`'s pass-through hints flown end to end on the real SFO ramp beyond the F8 reference case: a hint no arrival passes taken through on a move of its own, and a hint that is a graph node rather than a spot).

    `Simulation/GroundTaxi/FollowGroundBarStopTests.cs` (the KOAK H1 clip: a `FOLLOWG` follower brakes into the runway 33 bar on C at the piston taxi brake rate, rests with its nose at the hold line, and reports holding short; plus an SFO 28R / D scene on `SfoGroundHarness`, where a B77W follower with its tail inside the exit bar turns back across 28R and stops at that bar).

    The same file covers the graph follow at bars: a follower far behind stays on the taxiways and stops at bar 518; one that exited 33 and turns back toward it stops at its bar, and drops the runway by position; closing on the bar behind a slower lead it brakes at the bar's rate; two B738s in trail keep the nose-to-tail stop gap along the path.

    `Simulation/GroundTaxi/FollowGroundOnGraphTests.cs` (KOAK: a follower gives way short of a merge its lead has not passed until the lead's tail clears it, joins behind a lead on its own edge without giving way, turning about first when it faces away, drives on from mid-edge, and holds in position with no plan at runtime).

    Its snapshot cases round-trip the follow route, merge index, lead edge into the merge, give-way, unjoinable latch, navigator and clearing attempts.

    `Simulation/GroundTaxi/ClearedRunwayBarArrivalTests.cs` (a pre-cleared runway crossing hands off to `CrossingRunwayPhase` at the bar, not up to the loose arrival threshold short of it).
    `Simulation/GroundTaxi/ReTaxiArmsUnmakeableBarTests.cs` (a re-`TAXI` to a rolling aircraft flags a taxiway or spot bar inside the firm stopping distance unable at arming, silently; a runway bar keeps the dead stop; a bar placed where the aircraft stands is skipped).
    `Simulation/GroundTaxi/GiveWayStopBrakingTests.cs` (the KOAK H2 clip: a `GIVEWAY` keeps taxiing and brakes at the taxi rate to a stop with its centre clear of the crossing track by wingtip clearance, the traffic crosses unstopped and the hold releases; told inside its taxi-rate stopping distance it brakes at no more than the max-effort rate and never passes the point; a `GIVEWAY` past a cleared bar's hold line never speeds up once the crossing stop curve binds, and a crosser meeting head-on traffic past the far bar stops tail-clear of the runway).

    `GiveWayAutoReleaseTests.cs` and `GiveWayInTrailReleaseTests.cs` (the GIVEWAY release at a shared node: held until the traffic's tail clears it, no 1,500 ft cap, no timeout or stationary-bypass release, mutual give-way releasing the lower callsign, a rejoin in trail not a crossing) and `Simulation/SfoGiveWayCrossingTests.cs` (the SFO 28RT recording: UAL2237's GIVEWAY to UAL926 crossing toward F, about 5,000 ft away, holds it short of the node until UAL926's tail has cleared it), with `Simulation/SfoGiveWayHeadOnTests.cs` (UAL926 coming the other way along UAL2237's route) and `Simulation/SfoGiveWayStartNodeTests.cs` (UAL926 passing the node that route starts on).

    `Simulation/GroundTaxi/GroundNavigatorArcRestoreTests.cs` (a snapshot taken mid entry-alignment turn restores onto the original's positions every second; a saved from-node that does not match the segment drops the playback with a warning; a taxiway turn about restored mid-jog and mid-reversal stays on the original's positions).

    `Simulation/GroundTaxi/CrossingRunwayRestoreTests.cs` (a crossing restored mid-slice, or snapshotted again before its first tick, stays on the original's slice segment and path). `Simulation/GroundTaxi/KoakFollowClip.cs` (helper: loads the KOAK clip scenario and replays a `script.txt` one sim-second at a time)
  - **FOLLOWG planning**: `Phases/Ground/FollowRoutePlannerTests.cs` (KOAK B and SFO M2: a follower behind the lead joins on its trail, one on a crossing taxiway joins ahead of it, one on the lead's edge nearer its far end or on its remaining route is ahead, one behind the lead on its edge joins at that edge's start, a parked lead waits, an island has no path)
  - **FOLLOWG lead path**: `Phases/Ground/FollowRoutePlannerTests.cs` (a mid-turn lead's edge is oriented by its route, a segment it passed before its index moved is behind it, a stale route of a following lead is ignored, a trail with gaps is filled edge to edge — along a one-way lane the way the lead drove it — and a pushed-then-taxied trail has no U-turn)
  - **FOLLOWG behind a departing lead**: `Simulation/GroundTaxi/FollowGroundRunwayOfItsOwnTests.cs` (SFO: which bars a follower holds at as a departure hold versus a crossing, by its own departure runway), `Simulation/GroundTaxi/Oak577FollowBehindDepartingLeadReplay{Tests,DepartedTests,SnapshotTests}.cs` (OAK: a follower behind a lead departing 30 holds at its bar as a departure hold (`Tests`), taxis on when the lead departs first or is deleted after it was seen departing (`DepartedTests`), and keeps the latch across a snapshot (`SnapshotTests`))
  - **FOLLOWG on the graph**: `Simulation/GroundTaxi/FollowGroundOnGraphTests.cs` (give-way at the merge, joining on the lead's edge, the mid-edge lead-in, holding with no plan, snapshot round-trips), `Simulation/GroundTaxi/FollowGroundBarStopTests.cs` (bars, the runway-exit exemption, the nose-to-tail gap along the path), `Simulation/GroundTaxi/Oak1527FollowerBarOnTrailTests.cs` (the YAAT-1527 OAK recording: a follower trailing a lead released across 15/33 holds at the 15/33 bar on C, not the 28R/10L bar on J beside it, and the context menu's Cross keeps it on the lead's trail)
  - **FOLLOWG crossings**: `Simulation/GroundTaxi/FollowGroundCrossOnRouteTests.cs` (a held or moving follower's `CROSS` / `RES CROSS` along its own follow route: pre-clearance spent per runway, a runway off the route refused whole, the carry past an uncleared bar, a chained block firing once the follower is done with every runway named, snapshot round-trips and the V39 migration).
  - **FOLLOWG and auto-cross**: `Simulation/GroundTaxi/AutoCrossReleasesFollowerTests.cs` and `Simulation/GroundTaxi/AutoCrossFollower*Tests.cs` (a follower crossing what the mode covers, the runway `HS` that holds it and what ends it, crossings chained behind `FOLLOWG`, an `HS` taking back a crossing not used yet)

    It also covers `HOLD` breaking off the follow: braking to rest, a held crossing finished by `RES`, and the refused `RES` at rest.
  - **FOLLOWG refusals**: `GroundCommandHandlerTests` `FollowG_*` (unable when ahead of the lead on its route, also when armed at a runway bar; a parked lead is accepted); `Simulation/Issue1144FollowHeadOnMergeTests.cs` (the #1144 recording: a follower whose route meets its lead's head-on turns onto the lead's path where it can and never runs down it; a same-taxiway head-on stays ahead of the lead; FOLLOWG from a node on the lead's route ahead of it, off any bar, is refused; a running follow that finds itself ahead holds and says unable once)
  - **FOLLOWG helpers**: `Helpers/FollowCornerGeometry.cs` (KOAK's taxiway B node chain and fillet-corner finders on any layout, KOAK and KSFO, an engine with or without auto-cross, a lead taxiing `TAXI B W 30` with a trail, followers spawned on its route ahead or at a stand), `Helpers/GraphComponents.cs` (`FindDisconnectedPair`: the first committed test layout with an island no edge joins to its largest part)
