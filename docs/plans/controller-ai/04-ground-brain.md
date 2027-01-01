# 04 — Ground Brain v1

Part of [Controller AI + Soak Harness](README.md). Rule set for the AI Ground position (7110.65
§3-7-2 taxi operations, §3-1-3 use of active runways / GC–LC crossing approval, §3-1-4 GC→LC
notifications, §3-5-1 runway selection). Framework mechanics in [03](03-decision-framework.md);
jurisdiction and handoff flow in [02](02-positions-and-handoffs.md). Reviewed against the local
7110.65 reference by `aviation-sim-expert` 2026-09-01; corrections folded in.

## Rules (priority order)

The numbers label the rules; they are not the serving order. Rules 0, 1, 2, 4 and 5 serve one request queue (see "Request queue" in the CA1 implementation notes).

1. **Answer ready-to-taxi.** Open `Taxi` pilot request → the **facility runway-in-use**
   (scenario/room configuration if present; else resolved once per weather update into shared AI
   state read by both Ground and Local — never per-aircraft): the usable runway most nearly aligned
   with the wind when **≥ 5 kt**, or the configured **calm-wind runway when < 5 kt** (§3-5-1.b);
   deterministic tiebreak by runway id. Alignment compares **magnetic** wind against the magnetic
   runway bearing (METAR raw wind is true — convert via declination before comparing).
   Runway-in-use designation is a supervisor/CIC function (§3-5-1.a) the AI stands in for; a
   mid-session change is a v1 non-goal. Then `TAXI <rwy>` — the existing pathfinder routes; phases
   enforce hold-shorts along the way. Ground names the route itself only to clear other traffic ("Taxi route check" in the CA1 implementation notes).
2. **Runway crossings.** For **each** runway the assigned route crosses, in route order: request
   Local's approval via the coordination bus (§3-1-3.a — approval must name the runway and the
   point/intersection), issue `CROSS <rwy>` at that point on approval, and report completion
   (§3-1-3.c, the report not built) before requesting the next. §3-7-2.a.3 forbids issuing a second crossing clearance
   before the first is crossed; v1 does not implement the ≤ 1,300 ft multiple-crossing exception
   (facility-approval-gated). The crosser stays under Ground's jurisdiction throughout
   ([02](02-positions-and-handoffs.md)). With a human Local: hold short + one paced terminal
   request line. An inactive runway is
   the exception: Ground crosses it itself without asking (see Rule 2 in the CA1 implementation notes).
3. **Reactive sequencing only.** v1 leans on the existing ground-movement give-way physics; Ground
   intervenes only reactively. A detected mutual deadlock is an **anomaly first** — that is a sim
   bug to find, not something the brain should paper over. Active `HS`/give-way resolution is
   deferred to v1.1. The taxi route check below acts before a clearance is issued, not on aircraft already taxiing.
4. **Arrival taxi-in.** A rolled-out arrival `CT`'d by Local → answer its taxi request → taxi to
   parking. Where clearing the landing runway requires entering another runway, **Local retains the
   aircraft and issues the exit + crossing itself before the `CT`** (§3-10-9.b.2), and both
   positions protect the intersection (§3-10-9.c) — Ground does not answer a taxi request from an
   aircraft not yet clear in that sense. (Exact canonical for taxi-to-parking to be confirmed at
   implementation — flagged in README risks.)
5. **Hand to Local.** Once the last runway crossing is done, approaching or holding short of the departure runway → `CT`.

## Facility-knowledge overlay

Where a `FacilityOps` file exists ([10](10-facility-knowledge.md)), it refines these rules: the
facility's own runway-selection rules and configuration coupling replace the generic §3-5-1
computation in rule 1 (e.g. OAK's 10-kt threshold and "SFO in SFOE ⇒ OAK 10s/12") — behind the
tailwind usability gate (10 kt dry / 5 kt wet, gust-inclusive; unusable departure runways are pruned and
only an empty set files `KnowledgeConflict` and hands the generic rule the decision; the decision then
holds until the wind moves 30° / 5 kt) — and the assignment policy picks each aircraft's runway within the configuration
(OAK: no jets on the 28s; shipped as K1-lite 2026-09-01, `docs/facility-ops-knowledge.md`); approved
multiple-runway-crossing routes enable the §3-7-2.a.3 ≤ 1,300 ft exception in rule 2; runway
assignment policy constrains rule 1's runway pick (e.g. OAK: no jets on 28L/R). Without a knowledge
file, the generic rules above stand alone.

## Non-goals v1 (explicit)

- Pushback conflict management beyond the existing `PUSH` behavior and the push-off-stand rule's standby holds.
- Intersection-departure taxi optimization.
- Deicing/gate conflicts, metering or flow sequencing, multi-airport ground splits, vehicle ops.
- Mid-session runway-in-use changes (§3-5-1.a supervisor function).
- §3-1-4.a/b GC→LC notifications (off-designated-runway departures, intersection departures) —
  vacuous in v1 given a single facility runway-in-use and full-length-only departures; required the
  moment either non-goal is relaxed.

Rationale: none are needed to soak the taxi/runway/phase machinery, and each adds rule surface that
would obscure v1 signal.

## Verification

- TDD per rule with real airport layouts (KOAK first — richest existing test fixtures), including a
  multi-crossing route (sequential per-runway request/approve/CROSS/complete cycles) and the
  §3-10-9.b.2 Local-retains exit geometry.
- `aviation-sim-expert` re-review of the final rule *code* (this doc's rules were design-reviewed
  2026-09-01).
- Soak target for CA1: departures parking → hold-short and arrivals runway-exit → parking, N
  sim-hours, zero Hard/Progress findings on a known-good scenario.

## CA1 implementation notes (2026-09-01)

- **Request queue** — `GroundRequestQueue` is derived from the jurisdiction each tick, never stored. Its entries are every open pilot request Ground answers and has heard, every crossing rule 2 would clear and every transfer to Local rule 5 owes.

  `GroundBrain` walks it in order and asks each entry's owning rule to serve it; pacing lets only the first transmission through. Watchdogs run before the walk.

  Urgency tiers, most urgent first:

  1. An aircraft whose tail is still inside a runway, asking to taxi; a crossing for an aircraft moving to its bar.
  2. A crossing for an aircraft stopped at its bar; a taxi request from an aircraft holding after its runway exit or a `CLRWY`.
  3. A transfer to Local.
  4. A taxi request from an aircraft holding after its push, or stopped on a movement-area taxiway (in position or short of a taxiway bar).
  5. Any other taxi request (a stand, spot or ramp).
  6. A pushback request.

  Within a tier crossings and transfers come first, by distance to the bar, then pilot requests by when their call was heard; the callsign breaks ties. A request heard more than `AgePromotionSeconds` = 300 s ago ranks one tier higher, once.

  The think time of an answer to a pilot request runs from when its call was heard (`AiRuleScope.TryAnswer`; `PilotPendingRequest.ControllerHeardAtSeconds`, the end of its first clean airing), which never transmits on the tick the rule first notices the request. A push waits silently while an earlier pushback asker on the same ramp area is still inside its think time.

  A held pushback reserves what it waits for ("Stage B: reservations" below); any other held entry reserves nothing, and an entry that takes nothing reserved is still served while it waits.
- **Rule 0** — `PushOffStandRule`: a jet or turboprop's pushback request from a push-back stand ⇒ `PUSH` to a target of the stand's plan that the live check grades Clear, one push at a time per ramp area, else `STBY`; a standby held by a same-ramp pusher or an inbound alley taxier carries its reason, naming the traffic by operator and type with its stand and the stand's noun (`STBY company B738 pushing off gate S5`), and one with no clear target is bare.

  It also answers `STBY` (logged "{callsigns} taxiing into the same alley", said as "DAL A321 taxiing into the alley behind you", or "traffic …" for two or more) while a ground taxier's remaining route, active or stored for the end of a rollout, reaches the stand's alley within `PushOffStandRule.InboundHorizonFt` = 1,000 ft along the route from its position.

  The alley is the RAMP pavement the stand reaches, minus the junctions at its mouth, plus, when the lead-out lane is a ramp taxilane, the edges of the stand's ramp-taxilane family minus their mouth junctions. A stand with no lead-out lane uses `RampAreaRadiusFt` = 600 ft around the stand within the same horizon.

  A taxier under a hold, yielding to the asking aircraft, or bound for the asking aircraft's own stand never holds the push.

  While the issued `PUSH` is still in the pilot's reaction delay, each AI tick re-checks it as it was issued: same-ramp-area pushers, inbound alley taxiers and the live target check. A blocked target with another one clear gets a new `PUSH` (usual think time and pacing), which replaces the pending one.

  A same-ramp-area pusher, an inbound alley taxier or no clear target makes the rule send `HP`, which withdraws the pending push and returns the request to standby; it pushes once a target clears. A push from another issuer or a `WAIT` also pending on the aircraft leaves it alone. A pending AI push counts its aircraft as pushing in its ramp area, and a withdrawn one does not ([command-pipeline.md](../../command-pipeline.md), Deferred dispatch).
- **Stage B: reservations** (YAAT-4208) — a push held by a same-ramp pusher, an inbound alley taxier or no clear target reserves its ramp area and stand alley (`GroundReservations`, built afresh each tick; the core's `Waits/Reservations` judges whom each one holds).

  Every held push's reservation is decided, in queue order, before the walk serves any entry (`PushOffStandRule.DecideHolds`), so it holds a taxi request wherever either stands in the queue. Each answer is still said when the walk reaches its entry.

  A push decided later in that ramp area hears `STBY behind {traffic} at {stand} for push`. A taxi-out or taxi-in request whose route enters the alley hears `STBY {traffic} pushing off {stand} ahead of you` and is taxied once the push goes (`ReservedTaxiHold`).

  The route checked is approximate (the same first choice as a taxi's, `TaxiFlow`, from the stand or the nearest node, with no horizon); no route found holds nothing.

  A reservation never holds the holder, an aircraft its push reaches through any chain of waits, or an unparked aircraft already stopped inside the alley. While the held push's memo cannot act, its last reservation stands; an aircraft Ground has given up on reserves nothing. A push held by another's reservation, a silent wait behind an earlier asker and the `HP` withdrawal of a pending push reserve nothing.

  A reservation never holds a taxi request whose tail is still inside a runway (base tier 1) or an arrival stopped on its runway exit or `CLRWY` hold (`GroundReservations.TakenBy`); that arrival is taxied as before, and YAAT-4210 adds a hold short at the reserved alley's entrance. Any other taxier is held, one age-promoted or stopped on a taxiway included.

  Every AI Ground hold records its wait in one graph (`GroundWaitGraph`, brain memory carried tick to tick by `GroundBrain` and handed to rules as `AiRuleScope.Waits`, cleared on reset).

  A push held for a resource waits on its target blockers, same-ramp pushers or inbound alley taxiers; a push held by a ramp reservation, and a taxi request held by an alley reservation, wait on the reservation's holder; a push waiting silently waits on the asker ahead; a taxi request held by the taxi route check waits on the traffic. Only the rule that wrote a waiter's edges clears them.

  The invariant is that a reservation never holds an aircraft its push reaches through any chain of waits (`GroundWaitGraph.Reach`), so no reservation closes a cycle of waits. A reservation stores only the push's direct waits; each hold decision recomputes the reach from the graph as it then stands, each reached aircraft's physical yield (`AutoYieldTarget`) included.

  A hopeless push (no push plan, or no target blocked by something that can clear: an aircraft parked waiting on it, one with no open request or one Ground has given up on cannot) reserves nothing and opens `PushbackHeld` at its first standby.

  Any other held push opens `PushbackHeld` at its first standby once the request is `PushOffStandRule.PushbackHeldAgeSeconds` (600 s) old, counted from when its call was heard.

  A taxi request passed over because the position could not transmit, and still unanswerable when next reached (no runway in use; the requested stand taken and no other fitting), gets a plain `STBY`, once per asking (`TaxiDeferrals`). A deferral is forgotten once its aircraft leaves Ground's jurisdiction.
- **Taxi route check** (YAAT-4431) — rules 1 and 4 answer through `TaxiChooser`. Every taxi it issues is a `TAXI` naming the taxiways (`TAXI T U W 30`, `TAXI W U TE @29`), or the bare destination when the route names none. A last taxiway that is a numbered variant of the one before it is left out for a full-length departure (`W1` for 30, 7110.65 3-7-2), as long as the shorter words drive the same route. An intersection departure names it, and a lettered one is always named (`TAXI C B 28R`).

  The first choice is the router's route, searched once more between the same ends on the map with a cost added when it drives a stretch against a runway's one-way flow (`TaxiFlow`, [facility-ops-knowledge.md](../../facility-ops-knowledge.md)). The router's route is kept when the search finds none, or when only the route found would turn the aircraft about (off a stand). An arrival stopped off a runway side the facility file lists (`setOutAheadOff`) whose route turns it about is first searched a way ahead. A reroute does not read the flow.

  For an aircraft between map nodes, the flow search and a reroute set out from a map node, with the approach leg put back in front (`SearchStart`). An aircraft mid-way along a taxiway is never turned back over it.

  The first choice is put into words (`TaxiInstruction.For`), and the route those words give is the one compared, remembered and issued. A wording that ends elsewhere than that route does not count.

  With no wording the crew hears `STBY working on your route` and `UnansweredPilotRequest` opens, held open until the request is answered.

  The route the words give is compared with what is left of every other ground aircraft's route (`RouteConflicts`), an AI taxi issued but not yet driven included. An aircraft landing, lining up or taking off is not traffic; one stopped on its runway exit is.

  Three things keep a route from being issued plain. A **head-on** is pavement both drive in opposite directions within `HeadOnMarginSeconds` of each other, overlap assumed when the traffic's time is unknown.

  The other is an aircraft standing on the route: one on the movement area facing against it, or a pushed one (pushing or holding after its push) on any pavement, ramp included, whichever way it faces, within wingtip distance of the route ahead. A pushed one does not count while it waits for the asker or when it is behind the point the asker sets out from. The third is a **junction** on the movement area that both reach at about the same time, within 120 s of the asker setting out; traffic in trail that only took another way between two places of the asker's route is none.

  Ground then issues a reroute, worded the same way, if a clear route costs no more than `RerouteBounds.MaxExtraSeconds` over the first choice or `RerouteBounds.MaxFactor` times it (either bound) and, off a stand, does not start by turning about, more than 100 degrees off its nose (`RerouteBounds.TurnsAbout`).

  A reroute never drives against a one-way lane, adds an avoided taxiway the first choice did not use, or enters an alley a held push has reserved. With no such route the crew hears `STBY traffic …` (`GroundTrafficSaid`) once per asking, and the request is judged again every `HeldRecheckSeconds`.

  When the traffic waits, through any chain, on the asker (a circle of waits), the length and turn-about bounds are lifted. With no reroute even then, the first choice is issued if every blocker only stands in the way, was not left there by a tug, itself waits on the asker and has no taxi request of its own.

  An RPO's `GIVEWAY` or `BEHIND` naming the asker counts as such a wait. Traffic under one stands where it is until the asker has passed, so it blocks only a route that runs into it.

  Otherwise, when exactly one aircraft is in the way, rolling on the movement area with nothing to wait for, the first choice is issued as `TAXI …, GIVEWAY X` or `BEHIND X TAXI …` (always `BEHIND` head-on; `Rules/ConditionalTaxi`, 7110.65 3-7-1.a), provided the traffic clears the meeting place before its next stop by itself.

  Failing that the crew stands by and `UnansweredPilotRequest` opens, held open until the request is answered. Re-judging a wait that never ends (YAAT-4433), `BEHIND` in a pushback approval (YAAT-4434) and a route check for pushes are not built.
- **Rule 1** — `AnswerTaxiOutRule`: an open ready-to-taxi request (`PendingPilotRequest` Taxi with no `ParkingName`) from a parked or
  pushed-back aircraft ⇒ a taxi to the runway (a `TAXI` naming the taxiways, through the taxi route check). The runway comes from `AiControllerService.RunwayInUse` (`RunwayInUseState`, one decision
  per airport, held until the weather profile changes): the `ControllerAiConfig.RunwayInUse` override for the primary airport, else
  `RunwayInUseResolver` — wind ≥ 5 kt ⇒ the runway end most nearly aligned with the magnetic surface wind (`WindLayers[0]`, runway
  true headings converted at the session's magnetic-model date), longer pavement then designator as tiebreaks; calm/variable ⇒ the
  longest pavement, its end toward any residual wind, else by designator (an arbitrary stand-in for the facility's calm-wind runway —
  at OAK that yields `12`; K1's knowledge overlay and `--runway` are the real answers).
- **Rule 2** — `RunwayCrossingRule`: `TaxiRouteProgress.NextUnclearedCrossing` finds the first uncleared runway-crossing bar ahead (an
  uncleared taxiway hold or the departure bar coming first means "not yet"); the rule acts when the aircraft is holding at it or within
  `PreClearDistanceFt` = 500 ft of it. **Nobody works Local** (no active AI Local, no human on a Local position — `IAiStaffing.
  IsHumanHeld(AiPositionConfig)` — and no `PersonWorksUnstaffedTower`, which a room that is not solo sets) ⇒ combined-position semantics: `CROSS <end>` (the runway's active end, else the end nearest the aircraft, `RunwayCrossingEnd.Spoken`)
  once `CrossingSafety.IsSafe` holds, which takes the crossing gate clear — no other aircraft Departing / Landing / OnSurface / ShortFinal on the pavement, none inside the
  final gate (3 NM, or 90 s to the threshold within 10 NM, on the approach course and not climbing, below 2,500 ft AGL — an
  overflight is not an arrival), the crosser not under a hold; a merely crossing occupant elsewhere does not close it. A departure
  past the crossing point by its own length, or airborne and turned away, no longer closes it; a landing aircraft closes it until it has completed its landing roll and is past the farther crossing bar by the lander margin (its own length, or half its length plus the crosser's half wingspan when that is more), stopped or tracking within 90° of its landing heading, and never while it has reported no exit ahead. **Local staffed, runway not inactive**
  ⇒ one `[AI-COORD] OAK_GND requests cross runway 28R at B for N123AB` line on the aircraft's warning lane, then `CoordinationTimeout`
  after 120 s with no approval. The request is also posted on the coordination bus, and an AI Local answers it (`ApproveCrossingRule`, [02](02-positions-and-handoffs.md)).
  Ground issues `CROSS` on the approval while the crossing is still safe: the gate clear, and no other aircraft holding a usable takeoff clearance for the runway without having started its roll, from the moment that clearance is issued ([02-positions-and-handoffs.md](02-positions-and-handoffs.md) says what makes it usable). A human Local answers by clearing the crossing. One crossing at a time falls out of "first uncleared bar": the next bar is only pending once the previous one is cleared.
  `AutoCrossRunway` pre-clears every bar at taxi time, so it is standing approval with no special case.

  **Local staffed, inactive runway** ⇒ Ground issues the `CROSS` itself behind the same gate (blocked ⇒ hold and retry), with no request and so no `CoordinationTimeout`; the intent's rationale reads `runway {end} inactive, Local not asked; clear (no traffic); cross at {taxiway or "the bar"}`.

  A runway is inactive when the room's active-runway list for the airport is non-empty, lists neither end, and no other aircraft has a takeoff or landing on it still ahead: on the ground, its departure or assigned runway (an arrival exiting, holding after its exit or clearing the runway excepted); airborne, a landing clearance, an approach, or the runway of the pattern, final or landing phase it is flying (a departure's climb excepted).

  An empty list is unknown, so every crossing is asked. A crossing already asked for stays with Local.
- **Rule 3** stays reactive; the E2E surfaced the deadlock class it exists to catch (README findings).
- **Rule 4** — `AnswerTaxiInRule`: the taxi-in request names the pilot's parking (`ParkingName`); Ground answers with a `TAXI` naming the taxiways to `@<spot>` (through the taxi route check), or
  re-picks with the pilot's next choice when the spot has been taken meanwhile (`ArrivalParkingPicker.TakenSpots`: parked on, taxied to,
  or asked for by another open request).
- **Rule 5** — `HandToLocalRule`: `CT <Local callsign>` (from `AiPositionResolver.Catalog`) once no runway crossing is left to
  drive, a cleared one included (a cleared explicit hold short at a runway bar is one, and so is a crossing from the bar the taxi was given at, until the tail is across): within `HandoffDistanceFt` = 1,200 ft of the departure bar along the route, or standing at that bar. An aircraft standing there has none left, whatever its route says (a `FOLLOWG` follower drives none of its own). A pilot given `CT` back to Ground is sent again.

  The pilot's "holding short, ready" call (`HoldingShortPhase`, roster-resolved) then goes to Local. At the bar, a pilot still on AI Ground's frequency stays in Ground's jurisdiction and waits to be sent to Tower, for up to `ReadyCallOnGroundWaitSeconds` (60 s); with nobody on Tower to send to, the call is made at once. Where a person works Tower, a pilot there tuned to nothing is sent too, unless it is already on the student's frequency.

  The core decides it (`Yaat.ControllerAi` `Rules/HandToLocal.cs`), and `HandToLocalRule` is its shell. A transfer that was given stands in the core's memory of the aircraft, which the memo reads as `GroundIntent.HandedToLocal`.

  The transfer is a request-queue entry. Its think time starts `TransferNoticeLeadFt` = 400 ft before the transfer comes due, so the `CT` is ready by then.

  A transfer that comes due with no think time running for it (Local signs on, or the last crossing ahead is completed, with the aircraft already within 1,200 ft) is ready at once; on the rule's first pass over an aircraft it waits its think time. Either way the position's transmission pacing applies.
- **The pilot side** (`Pilot/TaxiInRequest.cs`): `RunwayExitPhase.CompleteExit` sets `AircraftGroundOps.AwaitingTaxiInCall`; the idle
  phase the exit ends in (`HoldingAfterExitPhase`, or `HoldingInPositionPhase` after a pull-up crossing) makes the call three seconds
  later to whoever answers ground calls (`PilotContactRoster.ResolveFor(… "GND" …)` without the airborne transfer-SOP check — a landed
  aircraft is the cab's) — `Oakland Ground, clear of runway 28R at W, taxi to gate 29.` (AIM 4-3-21.c) — recording a Taxi request with
  the parking; any taxi clearance clears the flag. Solo Ground students get the same call.
- **Aviation review 2026-09-01 (folded in):** the gate also closes for an aircraft *over* the pavement — a go-around or
  low approach flown on the runway (phase-based) or anything inside the footprint below 1,500 ft AGL, whatever its vertical
  speed (§3-7-2.a.7.1: only a §3-10-10 altitude-restricted low approach authorizes a crossing under an aircraft, and the AI
  never asks for one); the taxi-in call waits for the tower's release (`AircraftGroundOps.ReleasedToGround`, set by a `CT`
  to a ground position or an `FCA`) whenever a *separately* staffed Local answers at the airport (AIM 4-3-14.c, 4-3-21.c) —
  a combined cab needs no release; rule 5 transfers only while someone works Local (a combined cab transfers nothing,
  §2-1-17.a — the `--positions GC` soak issues no `CT`); the terminal request line is paced like any transmission, names
  the taxiway the route reaches the bar on, else one at the bar (§3-1-3.a), and is repeated at every timeout instead of going silent.
