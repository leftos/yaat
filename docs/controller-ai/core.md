# Controller AI: core

The core, `src/Yaat.ControllerAi/`, and how `Yaat.Sim` hosts it: its decisions, route choice and files. Part of [controller-ai.md](../controller-ai.md).

## Core and host

The core, `src/Yaat.ControllerAi/`, decides from a plain picture of the traffic (`TrafficPicture`, `RunwayPicture` for a runway, `TakeoffQuestion` for a takeoff, `LandingQuestion` for a landing, `PushQuestion` for the choice among a stand's push targets, graded by the host's `IPushCheck`) and answers with structured instructions given at a position's desk (`Desk`), for a crossing with a `CrossingAnswer`, for Ground's crossing of a `CrossingAsk` with a `CrossingServed` (which may carry a `Finding`), for a stretch another position owns with a `StretchServed`, between positions with `CoordinationSaid` or `StretchSaid`, for a takeoff or a landing with a `GateResult`, for a push with a `PushChoice`, or for a taxi request with a `TaxiServed` (a standby, or a `TaxiReply`). It references nothing of `Yaat.Sim`.

The core asks the host for taxi routes through `IRouteSearch`, which `Host/RouteService` answers for one tick. The core's choice of taxi (`Rules/TaxiChoice`) asks through it.

`Rules/TaxiAnswer` gives what it chooses at the desk as an `Instruction.Taxi`, which may carry a `TrafficCondition`, or an `Instruction.Standby`.

The two rules that answer taxi requests (`Rules/AnswerTaxiOut` and `Rules/AnswerTaxiIn`, over `Rules/TaxiRequestRule`) find the goal, apply the reserved hold and call that answer.

`Rules/AnswerStoppedGiveWay` (rule `answer-stopped-give-way`, run by `AnswerStoppedGiveWayRule`) answers a pilot who holds under any `GIVEWAY` on Ground's frequency and reports the traffic stopped.

It gives `Instruction.Resume` when the stopped aircraft stands clear of what is left of his route, no route conflict or line waiting behind it is in the way, and neither of the two is by a runway. Else it gives an `Instruction.Standby`, once per asking, and judges again every `TaxiChoice.HeldRecheckSeconds`.

While they serve a request they ask the host through `ITaxiAnswerHost`, which `Host/TaxiAnswerHost` answers: the runway in use, the stand, the rough route, the route search and how the asker could wait for an aircraft its route meets, each only when the answer needs it. `TaxiChooser` is the shell AI Ground runs those rules through: it sends what they decide in the words of `Host/InstructionWords`.

The first choice is the router's route (`Host/TaxiFlow`). When that route drives a stretch against the one-way flow of a runway in use ([facility-ops-knowledge.md](../facility-ops-knowledge.md)), the same ends on the map are searched once more with the stretches' cost added. The router's route is kept when that search finds none, and when the route found would turn the aircraft about as it sets out and the router's would not (one on a stand is exempt: its tug turns it); a Debug line says which.

Before that, the facility file's `setOutAheadOff` is read. An arrival still holding where it left a listed runway end, on the listed side, whose router's route to a stand, spot or helipad would turn it about, is searched again from a node ahead, with the move back forbidden and the binding stretches' cost added (`TaxiFlow`, `AheadOffTheRunway`). When no such route exists, the flow choice above applies; a Debug line says which.

After either choice the facility file's `crossesNoRunwayOff` is read. An arrival still holding where it left a listed runway end, on the listed side, whose chosen route to a stand, spot or helipad across that runway's centreline drives onto a runway's hold-short bar, is searched again with every move onto a bar forbidden and the binding stretches' cost added (`TaxiFlow`, `RoundTheRunways`).

The search forbids its first move back only where the router's route would turn the aircraft about. When no such way exists, the chosen route stays; a Debug line says which.

A held push judges an arrival, and a departure, by the same choice (`ReservedTaxiHold`). A reroute round traffic and a person's `TAXI` or `TAXIAUTO` do not read the flow. A reroute does keep off the runways where the route it replaces does so for the facility (`TaxiFlow.KeepsOffTheRunways`): neither its search nor its words drive onto a runway's bar, and where that leaves no way round the traffic there is no reroute, so the aircraft waits (in a circle of waits, the circle's rule without a reroute applies).

An aircraft may stand between map nodes, so that its route starts off the map. The flow search, and a reroute of such a route, set out as `Host/SearchStart` says: from a map node, with the leg from the aircraft put back in front of the route found, unless `TaxiApproachLeg.Prepend` refuses that leg for the way the route leaves the node.

An aircraft standing mid-way along a taxiway is never turned back over the pavement behind it: where the router's route starts at the end behind it (a light type it means to turn about), the search runs from the end ahead. A route found that would still turn an aircraft standing off a map node about (halfway round a fillet, say) counts as none, so there is no reroute.

The host is `Yaat.Sim`: `ControllerAi/Host/` builds the picture, keeps the desk's memory of each aircraft in the memos, and words each instruction.

The host answers each instruction number with an `InstructionReport`. A command that waits out the pilot's reaction delay is reported `Accepted`, then `Carried`, `Refused` or `Dropped` once the delay is over; a refusal then is counted against the retry limit like an immediate one.

An AI position's bare `RES` is `Dropped` when it comes due and would end a `HOLD`, a `GIVEWAY` or a stop behind traffic that began meanwhile (`Host/DelayedRelease`). Nothing is shown, and the request goes on. The `RES` to a pilot still holding under the `GIVEWAY` he reported stopped does release that hold; its words and readback name nothing past a hold that stands.

A moved rule keeps its class in `Yaat.Sim` as a shell that builds the picture and calls the core, as `HandToDepartureRule`, `HandToLocalRule`, `TaxiRouteProgress`, `RunwayCrossingGate`, `ApproveCrossingRule`, `RunwayClaims`, `RunwayCrossingRule`, `AnswerTaxiOutRule`, `AnswerTaxiInRule`, `AnswerStoppedGiveWayRule`, `TaxiChooser`, `AiCoordinationBus`, the takeoff gate (`Gates/TakeoffGate`) and the landing gate (`Gates/LandingGate`) do.

So does `ReservedTaxiHold`, which keeps the rough route: the core holds a taxi request for a reservation (`Rules/ReservedHold`) and keeps the requests passed over (`Rules/TaxiDeferrals`), and `TaxiChooser` sends each standby.

`PushOffStandRule` calls the core for the choice of push target (`PushChoice`), with `Host/PushService` answering its push check, and keeps the ramp and alley holds, the re-check and the rest itself. The tower's rules run from the core's `Rules/LocalConductor`, which `LocalBrain` calls after its watchdogs.

The rules for a borrowed stretch ([facility-ops-knowledge.md](../facility-ops-knowledge.md)), Ground's `Rules/BorrowStretch` and the tower's `Rules/ApproveStretch`, are in the core too: `BorrowStretchRule` is Ground's shell over the one, `LocalConductor` runs the other over `Host/TickStretchChecks`, and `Host/StretchRows` finds the stretches on the map. Once the stretch is not borrowed any more, Ground releases the aircraft without asking, and still judges the departures first. The other rules are still decided in `Yaat.Sim`. `GroundWaitGraph` is such a shell over the core's `WaitGraph`, and reads each aircraft's yields for it.

`GroundReservations` is one over the core's `Reservations`, which judges who may hold an alley reservation, whether an aircraft stands in the alley, whether a route enters it and which reservation is taken first.

The picture says of each aircraft on the ground whether it is rolling (faster than one knot). Of a rolling one, like one the route check may judge where it stands, it says whether it is on the movement area, worked out only when a rule reads it; a runway user has no answer.

One that only keeps its distance behind the aircraft ahead and still rolls is held up `InTrail`, and its route is timed as a moving one's. What an aircraft was told lists each aircraft an order waits for now ([controller-ai.md](../controller-ai.md#what-counts-as-a-wait)).

An aircraft told to wait for the asker stands where it is for the route check once it holds, or while its order has not begun and it does not roll. One still rolling keeps the route it drives in the check, without any taxi issued to it after that. The circle rule follows the same test: an order of a rolling aircraft is no wait in a circle, while whatever holds it up counts, rolling or not. A conditional taxi just issued is such an order until a report comes (`IssuedRoute.WaitsNotYetSeen`).

The picture carries what a route check needs, and the core finds route conflicts from it (`Routes/RouteConflicts`). `TaxiRouteConflicts` puts those answers in terms of aircraft and taxi routes; only tests read it. The taxi issued but not yet driven, the held taxi request and the wait that never ends are kept in the core's `AircraftMemory`.

A head-on, a junction both reach at about the same time, or an aircraft standing on a route's pavement, keeps the route from being issued plain. A standing aircraft counts when it is on the movement area, faces against the route and has nothing saying when it moves.

A junction counts on the movement area only (7110.65 §3-7-2 NOTE 2), and only when the asker reaches it within 120 seconds. Traffic in trail ahead that merely took another way between two places of the asker's route (a square corner against a curve) is none. The reroute also keeps out of a junction the way the first choice enters it.

When no reroute is within bounds, the first choice is issued with a condition (`Rules/ConditionalTaxi`) instead of a standby, if exactly one aircraft is in the way, head-on or at a junction.

That aircraft must be rolling on the movement area under a taxi clearance, with nothing ahead of it but in-trail spacing, no order to come, no taxi just issued to it and no part in a runway's use (7110.65 §3-7-1.a). The wait must also not close a circle, and a `BEHIND` asker's route must meet no third aircraft head-on.

A `GIVEWAY` stops the asker clear of the named aircraft's wings alone. So none is given when a wider one with no known start is ahead of the named one on the way to the meeting place, entering it from the same side: it could not pass the asker.

The host names the form (`ITaxiAnswerHost.ConditionFor`). `GIVEWAY` lets the asker taxi up to short of the meeting place; `BEHIND` keeps it where it stands, as a head-on always does. The host gives none unless the traffic clears the place before its next stop by itself (the first uncleared bar with its setback, else its route's end), and the asker waiting there leaves it room along all that is left of its route.

An asker with its tail inside a runway is held at no junction and told to wait for nobody. One stopped on its runway exit with its tail clear takes the condition before any reroute when a junction is in the way; when none can be given, junctions do not hold it. When a blocker waits on the asker, junctions hold nobody.

A pushed aircraft, one pushing or holding where its push ended, counts on any pavement, the ramp included, whichever way it faces, when nothing says when it moves and it is within wingtip distance (half of both spans and a buffer) of the route ahead. It does not count while it waits for the asker, or when it is behind the point the asker sets out from. A circle of waits never drives the asker up to it.

Geometry in the core is flat: the host projects each ground layout around its airport reference point (`Host/FieldFrame`), and `FieldMath` measures in feet there. The order of the moves is in [plans/controller-ai/15-shared-core.md](../plans/controller-ai/15-shared-core.md).

## File map

One entry per file. Paths are relative to `src/Yaat.ControllerAi/`.

```
# src/Yaat.ControllerAi/ — the core: no project references
BannedSymbols.txt        # What the core may not call: clocks, random draws, math whose last bit can differ between machines
Desks/Desk.cs            # One position's desk for its life: tick start, settling of reports and deadlines, MemoryOf / CanAct / IsStanding / MarkSeen / Notice / NoticeThoughtOver / Forget, paced issue (TryIssue, TryGive for an instruction that does not stand, TryInstruct, TryAnswer (also with an instruction, which does not stand), TryTransmit), Reset
Desks/Pacing.cs          # A frequency is serial: one transmission per position per tick, a 5 ± 2 s gap drawn from seed, position and transmission count, a 2–8 s per-aircraft think time (FNV-1a on callsign + rule)
Desks/AircraftIntent.cs  # What a controller last did for an aircraft, and so what it waits to see
Desks/AircraftMemory.cs  # What one controller remembers of one aircraft: thinking rule, instruction in flight and deadline, awaited numbers, retry ledger (2 retries, backoff, GaveUp; a standby carried out does not reset the count of refusals), standing instruction, the rules that have seen it, the last intent, the crossing's bar and when it was asked for, the taxi issued and not yet assigned (RememberedTaxi, with the aircraft it says passes first; IssuedRoute gives it to the route check), the taxi request that waits (RememberedStandby) and when the request whose wait never ends was first made; a refusal of the last instruction issued, in flight or accepted, clears the intent
Desks/IAircraftMemories.cs  # Where a desk keeps its memories (a host may keep them beside its own data) + AircraftMemories, the plain store
StandbyCause.cs          # Why a request waits, as far as the crew is told: one aircraft on the route, several, no route that can be put into words, a push off a stand ahead that holds the alley, or not said
InstructionNumbers.cs    # The counter every position of a run shares
InstructionReport.cs     # InstructionReport and ReportKind (Accepted, Carried, Refused, Dropped)
Instruction.cs           # Instruction (Contact, Taxi with its TrafficCondition and TrafficConditionForm, Standby with the stand a push ahead leaves, Cross, Resume), Reason, IssuedInstruction
Finding.cs               # Something wrong a controller sees, found again on every tick it lasts (CoordinationTimeout, StretchTimeout, EndlessTaxiWait); the host opens and closes the episode and words it
Picture/TrafficPicture.cs  # The picture at one instant: now, the pilot's longest reaction time, aircraft, tower-cab positions, fields
Picture/AircraftPicture.cs  # AircraftPicture (with its field, responsible position, place, driven route, assigned route number, position, facing, runway use, open taxi or stopped-traffic request (answered or not, when heard and first asked), nearest map node (looked up when first read), tail inside a runway and stopped on a runway exit), MapNode, PilotAsk and AskKind, AircraftKind, DepartureOut, HeldUp and HoldCause, PendingOrder and OrderKind
Picture/Place.cs         # Place and PlaceKind (what an aircraft is doing where it is), HoldBar and BarKind
Picture/FieldRoute.cs    # RouteLeg, RouteBar and FieldRoute: a whole taxi route of an aircraft (each leg with its ends, length, shape and the corner a curve cuts), its bars beside the legs, how much is driven, when it starts, the straight distance left on the leg in progress and whether the start bar is still ahead
Picture/TaxiGoal.cs       # Where a taxi goes: a runway end or a stand
Picture/FieldPoint.cs     # FieldPoint (feet east and north in a field's flat frame) and FieldDirection (a unit vector there)
Picture/FieldMath.cs      # Flat geometry by arithmetic and square roots alone: distances to a segment and a polyline, the nearest leg of a route, what is left of a line from a point (LineFrom), the dot product of two directions
Waits/WaitGraph.cs        # Who waits on whom, by aircraft id: the edges each rule records until it clears them; Reach follows them and the yields the host answers, breadth first in ordinal order
Waits/Reservations.cs     # Reservation (the alley, or the radius round the stand, one held push keeps for a tick; CanHold, EntersAlley) and Reservations (in the order made; TakenBy gives the first that holds a taxi request, none for a tail inside a runway or an arrival stopped on its exit)
Picture/FieldPicture.cs  # A field with an aircraft on its surface, and its tower by the name a pilot is told (null while nobody works it)
Picture/PositionPicture.cs  # CabRoles, StaffedBy, PositionPicture
Picture/RunwayPicture.cs  # RunwayPicture (one runway and the aircraft using it, by id), RunwayUser, RunwayUserKind
Picture/CrossingTrafficRow.cs  # CrossingTrafficRow, CrossingPreceding, CrossingPrecedingKind, CrossingArrival, CrossingWake: another aircraft on a runway whose pavement or flight path crosses the departure's, as the takeoff gate judges it or only tells of it
Picture/DepartureRow.cs  # DepartureRow (one departure as the takeoff gate judges it) and SeparationAfterRoll (the seconds of its roll after which an arrival of each category has its separation)
Picture/ArrivalRow.cs     # One arrival to the runway end in use: category, least time and remaining path to the threshold
Picture/LandingRow.cs     # The arrival judged for a landing clearance: category, time and remaining path to the threshold
Picture/LandingLeader.cs  # LandingLeader: a departure or another arrival ahead, or an aircraft in position (ClearedDeparture, RollingDeparture, ArrivalAhead, InPosition)
Picture/SurfaceUse.cs     # SurfaceUse and SurfaceUseKind: one aircraft's use of the runway surface as a departure from it sees it
Picture/LeaderRow.cs      # LeaderRow, OtherEndUse, LeaderSpacing, LeaderWake, LeaderRunway, LeaderDeparture: another aircraft that is, was or will be a departure, or uses the runway from the other end, as the judged departure sees it
Picture/WakeCategory.cs   # The consolidated wake turbulence category (A to I)
Picture/RunwayCategory.cs  # The same-runway separation category (I, II, III)
Picture/PictureCheck.cs  # Refuses a picture whose lists are unsorted or repeat an id, an aircraft at a field it does not hold, a place whose bar does not match HoldingShort, an unsound route, held-up entries out of order, a number that is not finite and a taxi request first asked after it was heard; for a TakeoffQuestion also a leader or a row of crossing traffic that is the departure itself, and a number that is not finite; also checks the claim rows and the crossing check; for a LandingQuestion its lists (the arrival in none, no aircraft both ahead and on the surface, no cleared departure in position and done lining up) and no number not finite or negative where it cannot be
Routes/RouteAhead.cs     # The bar an aircraft stops at next: the next runway crossing, or the departure bar, with its distance along the route
Coordination/CrossingAsk.cs  # One aircraft whose next stop is an uncleared crossing, as Ground weighs it
Routes/RerouteBounds.cs   # How much worse than the shortest route a reroute may be: the cost bounds and the turn-about test
Routes/RouteConflicts.cs  # TrafficFor (driven, issued-not-yet-driven and standing aircraft on the asker's field, not those using a runway), Find (HeadOn, Occupied: facing against the route, or pushed and facing any way; Junction; one per aircraft), HasAWiderOneHeldUpBefore, MeetsAWiderOneHeldUpWith, StandsClearOf, TaxiSeconds and IsPushed; RouteTraffic, RouteConflict, RouteConflictKind, IssuedRoute
Routes/TimedRoute.cs      # A route from where its aircraft is now, with the distance and time at each place it passes (NodePass), at the aircraft's taxi speed
Coordination/CrossingRequest.cs  # One crossing one position has asked another for, per aircraft and bar, and its approval once given
Coordination/CrossingLedger.cs  # The requests and approvals of one run: Request / Approve / WithdrawApproval / Use / KeepRequests / Prune / Clear; lists ordered by request time, aircraft, bar
Coordination/CoordinationSaid.cs  # CoordinationStep and CoordinationSaid: one line of the talk between positions
Coordination/ClaimRow.cs  # ClaimRunway, AcrossBy and ClaimRow: what one aircraft is to a runway its crossing may claim
Coordination/RunwayClaims.cs  # Of: the aircraft whose crossing claims a runway (approved in the ledger, crossing it, or cleared across a bar held at or within PreClearDistanceFt, so a human's CROSS counts); no takeoff, line-up or landing rule calls it
Coordination/CrossingCheck.cs  # Everything that decides a crossing but the approvals: CrossingCheck, TakeoffHolder, OtherTakeoffRunway, Claimant, OwnBar
Coordination/CrossingSafety.cs  # IsSafe (7110.65 §3-1-3): the crosser not held, CrossingGate clear, and no other aircraft holding a takeoff clearance for the runway that it can use (not held for release, not waiting on the crosser, no crossing still ahead, not behind the crosser at its bar)
                          # It also refuses a crossing that would free the crosser's takeoff clearance onto a claimed runway, with no crossing of a third runway left on the way; not counted: a claimant waiting on or queued behind the crosser, or stuck short of its own bar behind another uncleared there
                          # IsSafeButForClaims and WouldHoldUp tell ApproveCrossing whether a newer crossing would keep an older one's departure waiting
Coordination/ICrossingChecks.cs  # Internal: the host's traffic as ApproveCrossing and RunwayCrossing ask about it, one crossing at a time
Coordination/StretchAsk.cs  # One aircraft with an uncleared hold short of a stretch another position owns, or owned until now (IsBorrowed), as Ground weighs it
Coordination/StretchRequest.cs  # One stretch one position has asked its owner for, per aircraft and hold, and its approval once given
Coordination/StretchLedger.cs  # The stretch requests and approvals of one run, apart from the crossings' (an approval here claims no runway): Request / Approve / WithdrawApproval / MarkKept / MarkReleased / Reopen / KeepRequests / Prune / Clear; lists ordered by request time, aircraft, hold
Coordination/StretchSaid.cs  # StretchSaid: one line of the talk between positions about a stretch
Coordination/IStretchChecks.cs  # Internal: the host's traffic as BorrowStretch and ApproveStretch ask about it (is the aircraft there, would a release do nothing but clear its hold, is a departure in the way): StretchCheck, StretchBlock, StretchBlockCause
Rules/ApproveCrossing.cs  # Tower rule (7110.65 §3-1-3): answers each field's requests in turn, earliest first at each; approves once the think time is over, CrossingSafety.IsSafe holds and no older departure would be held up (7110.65 §2-1-4; each holds newer ones back for at most the coordination timeout, then lets one go), else leaves it open; withdraws an unused approval that is no longer safe, before and again after the approvals, so two conflicting ones never both stand after a tick
Rules/RunwayCrossing.cs  # Ground rule (7110.65 §3-1-3.a), run as a pass (BeginPass) and then each crossing in turn (Serve): while the tower is unworked, or the runway is inactive, Ground clears the crossing once CrossingSafety.IsSafe; else it asks the tower, which keeps the crossing, and issues CROSS on the approval while still safe; a request unapproved after 120 s is a Finding and is made again; a CROSS given is waited for until its effect deadline, whoever approved it, before it is given or asked for again
Rules/BorrowStretch.cs   # Ground rule, run as a pass (BeginPass) and then each waiting aircraft in turn (Serve): near the hold it asks the tower, again after RunwayCrossing's coordination timeout (with a StretchTimeout), and issues Resume on an approval while still safe; with the tower unworked it judges alone; once the stretch is not borrowed any more it issues Resume unasked, judged the same way; a release reported Dropped puts its request back in its old place (StretchLedger.Reopen)
Rules/ApproveStretch.cs  # Tower rule: approves each field's stretch requests, earliest first per stretch, once the think time is over and no departure is in the way; withdraws an unused approval that is no longer safe
Rules/LocalConductor.cs  # The tower's rules in the order they run at one desk over one LocalTick (ApproveCrossing, then ApproveStretch where the host gives it stretches, then HandToDeparture): instructions are left on the desk; what was said about crossings is returned, and what was said about stretches goes to LocalStretches.Say
Rules/IControllerRule.cs  # One decision rule of a controller; its name feeds the think-time draw
Runways/TakeoffGate.cs   # TakeoffRunway, TakeoffQuestion and Judge: the departure's own state, the surface of its runway, the crossings that claim it, the departures ahead and their wake, traffic from the other end, the next arrivals to its end and the traffic on runways that cross its path; of another aircraft's runway-use, claim and crossing-traffic blocks only the one that ends last is listed, with any wake block beside it; an open gate with an arrival behind it or on a crossing runway says when it closes
Runways/LandingGate.cs   # LandingQuestion and Judge: whether an arrival may be cleared to land to a full stop, by every aircraft ahead, the surface, crossing claims and traffic from the other end, one block per aircraft; an open gate names the traffic ahead to tell (nothing calls it)
Runways/LandingTraffic.cs  # What each aircraft ahead or on the surface means for a landing (3-10-3, 3-10-5.e.1, 3-10-6): a block, or traffic that will be out of the way in time
Runways/CrossingRunways.cs  # Traffic on runways that cross the departure's path: one still in its way (3-9-8.b.1 departure, .b.2 lander), the next arrivals there (3-10-4.a), the wake where the paths cross (3-9-8.b.4) and the traffic an open gate names (3-9-8.a)
Runways/RunwayUseBlocks.cs  # At most one block per other aircraft for its use of the runway: from the other end first, then lining up or landed, then a departure ahead, then the rest
Runways/DepartureSpacing.cs  # 3-9-6.a behind a departure ahead: when the distance must exist, and the block until it does
Runways/DepartureWake.cs  # Wake intervals behind an earlier departure on the same runway or a parallel in the same direction, from its roll start or its liftoff (3-9-6.f to .h, 3-9-7)
Runways/OppositeDirection.cs  # Traffic on the runway or a parallel under 2,500 ft from the other end (blocks outright) and the opposite-direction wake intervals (3-9-6.j, .k, .m), judged for a takeoff or a landing (JudgedOperation; a landing owes no .m or 3-9-7.a.1 interval)
Runways/WakeOwed.cs      # Behind: the wake interval that ends last behind the leaders' departures, either direction, and nothing else of the traffic
Runways/WakeIntervals.cs  # WakeInterval and the interval table between two departures by category (3-9-6.f, .g)
Runways/SameRunwayMinima.cs  # The same-runway distance minima by category and their satisfied tests (3-9-6.a, 3-10-3.a)
Runways/SurfaceBlocks.cs  # The block each surface use makes: a departure at the hold short may be cleared behind a lander turning off that will be clear 5 s before its earliest roll start, one in position waits until it is clear
Runways/ArrivalSpacing.cs  # The time test against the next arrival (3-10-3.a.2 from the latest roll start, 10 s to spare, and a category III cut-off distance) and the block it makes, which has no opening time
Runways/TakeoffTiming.cs  # Earliest and latest roll start, and the spares behind preceding traffic (and for a lander ahead of an arrival) and ahead of the next arrival
Runways/GateResult.cs    # GateResult (every block, ordered by kind then aircraft id; IsOpen, OpensAtSeconds, ClosesAtSeconds, TrafficToTell), GateBlock (kind, aircraft, 7110.65 paragraph, opening time) and GateBlockKind
Runways/CrossingGate.cs  # Judge: whether a crossing is clear (7110.65 3-7-2.g), else the blocking aircraft and its cause (CrossingQuestion, CrossingBars per runway end, CrossingAnswer, CrossingBlock); releases for departures, landers, turn-offs and back-taxis; the final gate (3 NM or 90 s)
Rules/HandToDeparture.cs  # Decides the transfer to departure: IFR non-helicopter at its transfer point, watched out to 10 NM, not yet with the next position; a military turbine waits for 2,500 ft above the runway (3-9-3.b.2)
Rules/TaxiRequestRule.cs  # What the two taxi rules share: a pass over the position's aircraft, then one request at its turn (think time, goal, reserved hold, answer) and the deferrals it keeps; TaxiTurn, TaxiServed, TaxiPlan
Rules/AnswerTaxiOut.cs    # Ground rule: a departure that asks to taxi goes to the runway in use (7110.65 §3-7-2)
Rules/AnswerTaxiIn.cs     # Ground rule: an arrival that asks to taxi in goes to the stand the host names; none leaves it for a person
Rules/AnswerStoppedGiveWay.cs  # Ground rule: a pilot giving way to stopped traffic is told to go on or to stand by; StoppedGiveWayReply
Rules/TaxiQuestion.cs    # What the answer to a taxi request is chosen from: the asker, its goal, the traffic, the host's route search, the taxis issued, the wait graph, whether a route enters a reserved alley and how the asker could wait for an aircraft it meets
Rules/TaxiChoice.cs      # TaxiChoice (Issue, Standby, Reserved): Of chooses the first route, a reroute, the first route with a condition or a standby, and breaks a circle of waits; ForRequest reuses a standby until HeldRecheckSeconds are over; YieldsOf
Rules/ConditionalTaxi.cs  # Of: the condition a taxi may carry when one aircraft is in the way (GiveWay or Behind, the host's form), or none; WordsOf
Rules/TaxiAnswer.cs      # TaxiAnswer.To: answers a taxi request with what TaxiChoice chooses (a taxi, or a standby once per asking), keeps its wait and finds one that never ends; TaxiRequest, TaxiReply, TaxiAnswerOutcome
Rules/ReservedHold.cs    # Judge, ReservationOn and StandBy: a taxi request whose route enters a reserved alley waits on the holder, its crew told once per asking to stand by; HoldQuestion, HeldRequest, StandbyAnswer
Rules/TaxiDeferrals.cs   # The requests one taxi rule passed over because the position could not transmit, by aircraft id and first ask: a plain standby is owed once per asking
Rules/PushChoice.cs      # PushQuestion and PushChoice.Of: the way out to push to (a free lane preferred over the first clear one), each verdict as a reason lists it, and whether the wait is hopeless (no blocker can clear)
Rules/PushWait.cs        # What one aircraft's wait for a push keeps between passes: unflyable ways out, the last pass's blockers, whether any was clear
Rules/HandToLocal.cs     # Decides the transfer to the tower: a departure within 1,200 ft of its departure bar (HandoffDistanceFt) or standing at it, no crossing left to drive (cleared or not, one from the route's start node included; none once it stands at that bar), while the tower is worked (7110.65 2-1-17.a); think time starts NoticeFt before it is due; one that comes due with none running, for an aircraft an earlier pass saw, is ready at once
Services/IRouteSearch.cs  # The host's taxi route search: Find (a route under a ticket) and Word (the taxiways said and the route they give), with RouteQuery, RouteInMind and WordedRoute
Services/ITaxiAnswerHost.cs  # What the host answers while a taxi request is served: the route search, the departure runway, the arrival's stand, the rough route and the form of a condition (ConditionFor, ConditionQuery); DepartureRunway, ArrivalStand
Services/IPushCheck.cs   # The host's check of a stand's ways out: Check (every one, graded, in the order preferred) and CheckOne (the one of a push already given), PushOption and PushVerdict
```
