# Lessons from the instructor's student notes

The controlling lessons, corrections and techniques the owner taught S1-OAK (Clearance Delivery and Ground), S2-OAK and S2-BAY (Tower) and a few S3 (Approach) students after theory and sweatbox sessions run in YAAT, written as rules the controller AI's brains can adopt, and checked against what those brains do today or plan.

Companion to [`ground-lessons.md`](ground-lessons.md) (rules taught live to Claude as a coaching student), [`sfo-video-lessons.md`](sfo-video-lessons.md) and [`sfo-local-video-lessons.md`](sfo-local-video-lessons.md).

## Summary

The notes agree with the Ground brain on the big structure (runway exits first, crossings served at once, jets to 30 and props to the 28s, transfer once sequenced) and confirm most of [`ground-lessons.md`](ground-lessons.md): L3 to L9 and L11 each recur in the notes. No note contradicts a ground lesson.

The gaps cluster in three places:

- **Tower departures at OAK.** The instructor's most repeated IFR correction is that 30, 28R and 28L are one departure corridor: successive IFR departures are spaced as if they used one runway, three miles in the air, never by same-runway (SRS) distances alone, and never across runways as if they were independent. [05](../05-tower-brain.md) does the opposite: it gates on SRS distance and treats runways independently.
- **Protecting the go-around and calling traffic.** Every landing clearance is taught as a bet the aircraft lands: no departure that a go-around from another corridor runway could climb into, and no VFR in the missed-approach path. Late or missing traffic advisories are the single most frequent S2 correction. The Tower brain plan has neither, beyond the LUAW traffic call.
- **Ground's order of work and its conditional tools.** The instructor ranks the transfer to Tower above taxi requests; GroundBrain serves it after its whole queue. A departure to the far parallel is handed to Local at the near runway's hold short, since Local owns the taxiways between the runways; GroundBrain coordinates the crossing itself. "Behind" and "give way", the S1 students' most repeated missed tool, have no rule (v1 Ground is reactive).

Delivery has no brain and none planned, so its lessons are listed briefly for a future Clearance Delivery emulation. The S3 notes add a few rules the Approach sketch in [06](../06-approach-center.md) should take into its subplan, chief among them an MVA check before every vector or descent.

## Sources and method

- **Notes**: the owner's session notes for S1-OAK, S1-SFO, S2-OAK, S2-BAY and S3-FAT students, plus the instructor's taxi handout template, kept on the owner's Google Drive and out of the repo. All are plain Markdown; none are Google Docs shortcuts. They were read in full; no note is copied here.
- **Privacy**: lessons are written without any student's name, identifier or session date. Quotes are the instructor's impersonal teaching text or standard phraseology.
- **Frequency** words ("recurring", "most repeated") come from one reading pass and are approximate. Several notes reuse a standard handout, which inflates how often a handout point appears.
- **Precedence**: the notes teach OAK ATCT SOP and 7110.65 practice as the instructor applies them. They were not re-checked against the pinned 7110.65 here; a lesson that becomes a rule goes through the `aviation-review-gate` skill first.

Each lesson below gives the teaching, the brain it bears on, what YAAT does today or plans (doc or symbol), and a **verdict**:

- **in ground-lessons** — already a row of [`ground-lessons.md`](ground-lessons.md) (the note confirms it);
- **covered** — the brain does it, or a plan doc already specifies it (named);
- **gap** — neither the brain nor a plan does it; a one-line suggested rule follows;
- **conflicts** — the brain or its plan does something the instructor corrects; a one-line suggested rule follows.

Ids are `ND` (delivery), `NG` (ground), `NT` (tower), `NA` (approach) and `NR` (radio discipline, every position), distinct from the `L`, `G`, `S`, `T` and `K` rows of the companion files.

## S1 Delivery

No Delivery brain exists: [`AiPositionResolver`](../02-positions-and-handoffs.md) keeps `_DEL` out of every role unless overridden, and [10](../10-facility-knowledge.md) names `departureTables` only for Ground's runway and DP sanity check and a "later Clearance Delivery emulation". Every lesson here is therefore a **gap** for that future position; the suggested rule is what it would do.

### Clearances

- **ND1 — CRAFT, with the prescribed words.** Clearance limit, route, altitude, departure frequency, transponder, in that order: `SWA7231, CLEARED TO LAS VEGAS AIRPORT, CNDEL5 DEPARTURE, NTELL TRANSITION, THEN AS FILED, CLIMB VIA SID, DEPARTURE FREQUENCY 135.1, SQUAWK 2225`. The limit always says "AIRPORT", since a limit can be a fix and OAK is also a VOR. Get "ready to copy" first; never read a clearance straight after talking to another aircraft.
  - Brain: Delivery (none). Verdict: **gap**. Rule: build every clearance from the strip (limit, route, squawk) plus the SOP 2-2 table (climb, frequency) in CRAFT order.
- **ND2 — "THEN AS FILED" is mandatory and follows a filed fix.** It is what makes an abbreviated clearance legal; leaving it out or rewording it is the most common delivery error. It must follow a fix that is on the filed route: keep naming fixes until one is.
  - Brain: Delivery (none). Verdict: **gap**. Rule: an abbreviated clearance always ends "THEN AS FILED" after the first fix shared with the filed route.
- **ND3 — SID phraseology by SID type.** A radar-vector SID takes `RADAR VECTORS [FIX]` and never a transition (`OAK6 DEPARTURE, RADAR VECTORS MOGEE`); a pilot-nav SID takes `[FIX] TRANSITION`; a hybrid takes the form of its last segment (COAST9 ends pilot-nav). An exit fix that is not a charted transition (MCKEY on the COAST9) is said without "transition". The OAK VOR after an RV SID in the filed route is not spoken.
  - Brain: Delivery (none). Verdict: **gap**. Rule: derive the route phrase from the SID's leg types in the CIFP, not from the filed string.
- **ND4 — Initial climb and frequency from the SOP 2-2 table, capped at the filed altitude.** OAK# northbound `CLIMB VIA SID EXCEPT MAINTAIN FLIGHT LEVEL ONE NINER ZERO` with Richmond 120.9; OAK# oceanic `...EXCEPT MAINTAIN ONE ZERO THOUSAND` with Sutro 135.1; CNDEL# `CLIMB VIA SID` with 135.1; NIMI# `MAINTAIN THREE THOUSAND` (no "climb via", so never "except") with 120.9. A lower filed altitude wins (filed 7,000 on the COAST9 is `...EXCEPT MAINTAIN 7000`).

  The filed cruise is not said; the chart says to expect it ten minutes after departure.
  - Brain: Delivery (none); data for [10](../10-facility-knowledge.md) `departureTables` (planned, K1b). Verdict: **gap**. Rule: `departureTables` carries climb and frequency per SID and direction; the clearance takes the lower of that top and the filed altitude.
- **ND5 — SID choice by aircraft class and first fix.** Jets northbound or oceanic get OAK#; props and turboprops get NIMI#, never OAK# (the most common major S1-OAK-5/7 mistake); southbound RNAV jets get CNDEL#, with SKYL# for non-RNAV. The first fix decides, not the destination (a flight to Korea filed via RBL is northbound). RNAV needs /G or /L; /A and /W are not RNAV. Runway 33 has no SID.
  - Brain: Delivery (none); `SopAircraftClassifier` already gives P/T/J. Verdict: **gap**. Rule: `departureTables` selects the SID by SOP class, first fix and equipment suffix.
- **ND6 — Check the plan left to right, change as little as possible.** Type, suffix, destination, altitude, route, each constraining the next. Fix direction-of-flight altitudes (NEODD/SWEVEN; the ZSE LOA rotates the split to 020–199 odd), non-RVSM aircraft below FL290, and required LOA entry fixes; leave LOA altitude restrictions and distant airways to downstream controllers.

  Build a route backwards from the required fix to a SID with the fewest fixes, and justify every change from the SOP or an LOA.
  - Brain: Delivery (none). Verdict: **gap**. Rule: amend only what an SOP, LOA or direction-of-flight rule requires; next lower valid altitude when busy.
- **ND7 — Amendments.** Announce first: `AMENDED CLEARANCE AVAILABLE, ADVISE READY TO COPY` ("clearance available" alone sounds unchanged). If only the SID changed, give the abbreviated amendment, not the full route; if the route was replaced, the full route. Partial changes after delivery end `THE REST OF YOUR CLEARANCE REMAINS UNCHANGED`. Offer a change as `...INVALID FOR DIRECTION OF FLIGHT, CAN YOU ACCEPT FLIGHT LEVEL THREE ONE ZERO`.
  - Brain: Delivery (none). Verdict: **gap**. Rule: the shortest amendment form that names every changed item.
- **ND8 — Full-route and no-SID clearances.** Warn first (`FULL ROUTE CLEARANCE AVAILABLE, ADVISE READY TO COPY`); join every fix pair with DIRECT or an airway, never both; end a route without a STAR with DIRECT. A no-SID clearance (runway 33, or a pilot refusing the SID) carries the departure path to the first fix and the expected altitude: `CLEARED TO KAPC AIRPORT VIA TURN LEFT HEADING 315, RADAR VECTORS SAU VOR, DIRECT, MAINTAIN 3000, EXPECT 5000 10 MINUTES AFTER DEPARTURE`.
  - Brain: Delivery (none). Verdict: **gap**. Rule: a no-SID clearance always carries heading, first fix and the "expect" altitude.
- **ND9 — Queueing callers.** `CLEARANCE ON REQUEST, STANDBY, NUMBER TWO` ("on request", never "requested"); later `CLEARANCE AVAILABLE, ADVISE READY TO COPY`.
  - Brain: Delivery (none). Verdict: **gap**. Rule: a clearance request that cannot be served at once gets "on request, standby" with its queue number.

### IFR and VFR departures

- **ND10 — Classify the VFR request.** A destination means flight following: VFR departure instructions in RAFT order (route, altitude, frequency, transponder), never "cleared", from the SOP 4-6 table (north-west: follow I-880 at or below 2,000, Richmond; north-east: on course at or below 2,500; east and south-east: remain north of Lake Chabot at or below 2,500, Grove; south: below the Bravo to a neighbour tower). A direction only or pattern work gets a squawk alone.

  Every VFR aircraft in the Class C needs a discrete code. Do not give an IFR flight VFR instructions, or a VFR flight an IFR route.
  - Brain: Delivery (none); the Tower restates the restrictions (NT10). Verdict: **gap**. Rule: VFR flight following gets RAFT from the SOP 4-6 table; everything else a squawk.
- **ND11 — VFR before IFR clearances.** VFR aircraft have engines running; IFR aircraft usually sit on ground power. Give a VFR aircraft its instructions while it is stationary, then combine `SQUAWK [CODE], SQUAWK MODE C, RUNWAY 28R, TAXI VIA ...` in one transmission.
  - Brain: Delivery (none); Ground answers the taxi. Verdict: **gap**. Rule: VFR requests outrank IFR clearance requests in the queue.
- **ND12 — Pattern work, runway 33 and intersection departures go through Local first.** `LOCAL, GROUND, [CALLSIGN] REQUESTING PATTERN WORK`; Local picks the pattern direction. Runway 33 is active but not advertised, so every 33 departure is coordinated, and so is every intersection departure; ask Local before refusing one, since it is Local's runway and sequence.
  - Brain: Ground, the coordination bus ([02](../02-positions-and-handoffs.md)). [04](../04-ground-brain.md) lists intersection departures and the §3-1-4 notifications as v1 non-goals. Verdict: **gap** (a v1 non-goal). Rule: a non-advertised runway or intersection request becomes a bus request to Local before Ground answers.

### Readback correction

- **ND13 — Correcting readbacks.** One error: `READBACK CORRECT EXCEPT DEPARTURE FREQUENCY 135.1`. More than one: restate the corrected items and wait for a correct readback. "Readback correct" is said only for IFR clearances, never after taxi or VFR departure instructions. Combine on a good readback: `READBACK CORRECT, ADVISE YOU HAVE INFORMATION MIKE, CALL FOR TAXI`. Missed readback errors (a wrong frequency, climb or squawk) are a top recurring mistake.
  - Brain: Delivery (none); the pilot AI reads back correctly, so nothing exercises this. Verdict: **gap**. Rule: when the pilot side can inject readback errors, every brain compares the readback with what it sent and corrects only the wrong items.
- **ND14 — The current ATIS, confirmed by the pilot, before the Tower transfer.** `ADVISE YOU HAVE INFORMATION B`, `INFORMATION B IS CURRENT` or `CALL FOR TAXI WITH INFORMATION B`; "will pick up" does not count, and it is marked only once the pilot reports it.
  - Brain: Delivery, then Ground ([04](../04-ground-brain.md) has no ATIS step). Verdict: **gap**. Rule: Ground confirms the current ATIS letter before `HandToLocalRule` transfers, unless the pilot reported it.

### Common S1 delivery mistakes

Leaving out or rewording "THEN AS FILED"; calling an RV-SID fix a transition or MCKEY a transition; not capping the climb at a lower filed altitude; OAK# on a prop; full-route readouts where an abbreviated amendment would do; missed readback errors; thinking mid-transmission.

## S1 Ground

### Pushback

- **NG1 — Push approval only onto the movement area; conditional pushes.** Gates that push onto T or B (the tip of Terminal 1) get `CALL FOR PUSH`, then `PUSHBACK ONTO T APPROVED`, never "at your discretion"; all others get `PUSHBACK AT PILOT'S DISCRETION, CALL FOR TAXI`. A push that must wait for one passing taxier is issued conditionally: `BEHIND THE SOUTHWEST TAXIING EAST ON T, PUSH ONTO T APPROVED`, and taxiers toward the push are told to give way. Confirm the stand first.
  - Brain: Ground, `PushOffStandRule` (answers `STBY` naming the traffic while a taxier's route reaches the alley). Verdict: **in ground-lessons** (L3) for discretion; the conditional push is a **gap**. Rule: when one named taxier passing the alley mouth is the only blocker, issue the push "behind" it instead of standby.

### Taxi routing

- **NG2 — Taxi phraseology.** To a runway, runway first: `RUNWAY 30, TAXI VIA B W`, never "taxi to runway 30" and never without "TAXI"; anywhere else `TAXI TO THE RAMP VIA W V T`. The route starts where the aircraft is; the full-length connector is dropped only when it is the runway's numbered version of the last taxiway (W1 for 30), and kept otherwise (`RUNWAY 28R, TAXI VIA C B`). A changed route is simply the new route, without "amend".
  - Brain: Ground, `AnswerTaxiOutRule` (`TAXIAUTO`). Verdict: **in ground-lessons** (L4, L5).
- **NG3 — OAK standard routes, adapted to traffic.** Off 30 to the terminals W V T from W5 or west, V T from W4; FedEx and cargo W B (fewest turns for heavies); to 30 (T) U W or B W. Do not route arrivals W U to the ramp beside departures U W to 30 (head-on on U), and do not use W B T, which ties up B for southbound heavies and north-field departures.

  North field: New T's (C) D; Old T's by the north route (`C D, HOLD SHORT RUNWAY 33 ON D`, then `CROSS RUNWAY 33 ON D, CONTINUE VIA F`) or the south route (`HOLD SHORT RUNWAY 33 APPROACH ON C`, then `CROSS RUNWAY 33 APPROACH ON C, CONTINUE VIA C F`); Pac Valley arrivals off 28R C B across both 28s; JSX parks north but departs 30, so C B across the 28s, then B W.
  - Brain: Ground; KOAK standard routes. Verdict: **in ground-lessons** (L8) for the south field; the north-field routes are a **gap**. Rule: add the north-field routes (New T's, Old T's both ways, Pac Valley, JSX) to the KOAK standard-route knowledge beside L8.
- **NG4 — Pick the route the traffic leaves open.** An exam failure sent every Old T's arrival via the runway 33 approach end, where a departure waited on the far side; the other route kept traffic moving. Use the C/D/J triangle and the 33 departure end as a one-way flow to and from the Old T's.
  - Brain: Ground route choice (the pathfinder's shortest route). Verdict: **in ground-lessons** (L9; also SFO G3).
- **NG5 — Name every element of a crossing, including runway approach areas.** `CROSS RUNWAY 33 APPROACH ON C` ("approach", because 33 does not reach C), `RUNWAY 15 ON F/D` at the far end, and the 28R approach on A. A missing explicit hold short let an aircraft cross the 33 approach uncoordinated.
  - Brain: Ground, `RunwayCrossingRule` and the phases' hold-shorts. Not checked whether the KOAK layout models the runway 33 approach hold bars. Verdict: **gap** (unverified). Rule: approach-area hold bars on C and A are crossings like any runway bar, named "runway 33 approach".
- **NG6 — Parking for known operators.** SWA to Terminal 2, FDX to the FedEx ramp, PCM (Pac Valley, not PXT) north of FedEx, UPS to the cargo ramp at B/S, JSX north of C between B and E; anyone else `SAY PARKING`.
  - Brain: Ground, `AnswerTaxiInRule` (the pilot names the spot, `ArrivalParkingPicker`). Verdict: **covered**.
- **NG7 — Progressive taxi for an unfamiliar pilot.** `TAXI EAST ON W, TURN LEFT ON V, HOLD SHORT OF B AT THE NEXT INTERSECTION`, then `CONTINUE TAXI TO THE RAMP STRAIGHT AHEAD ON T`; check each turn against the diagram.
  - Brain: Ground. The pilot side never asks for it. Verdict: **gap** (low). Rule: answer a pilot's progressive-taxi request with the route split at each turn.

### Sequencing and conflict tools

- **NG8 — "Behind" and "give way", given early.** The condition comes first, so the pilot hears it before anything they could act on: `BEHIND THE HAWAIIAN HEAVY TAXIING RIGHT TO LEFT ON T, RUNWAY 30, TAXI VIA U W`. Name traffic by operator or type, not both, using what is painted (`THE BUSINESS JET`); tell the cut-off aircraft to give way too; never "after". Not using conditionals, and holding aircraft short or answering standby instead, is the S1 students' most repeated mistake.
  - Brain: Ground. [04](../04-ground-brain.md) rule 3 is reactive: the give-way physics resolve meetings, and active `HS`/give-way resolution is deferred to v1.1. Verdict: **gap**. Rule: when two taxi routes will meet at a junction, issue the later one with "behind [traffic]" in its taxi instruction instead of waiting.
- **NG9 — "Follow" replaces the route.** `RUNWAY 30, FOLLOW THE SOUTHWEST BOEING 737`; "company" only for the same operator, never GA.
  - Brain: Ground. Verdict: **in ground-lessons** (L6).
- **NG10 — Scan every route before issuing it; never leave a head-on to fix later.** Play the move out first. B and D are head-to-head hotspots, and only very small aircraft can turn in place; a crossing request that put two aircraft nose to nose on B blocked it. Hold position beats a wrong or over-complex conditional.
  - Brain: Ground (reactive); the CA1 soak's W gridlock is this failure ([README](../README.md), CA1 soak findings). Verdict: **gap**. Rule: reject a candidate route that meets an opposing taxier head-on on a single-lane taxiway; choose another route, a "behind", or a hold.
- **NG11 — Departure order for Local.** Heavies behind lighter aircraft for wake; alternate a weight class by direction, SID or transition; sequence only while there is a line (if a plane could have been airborne in the time it takes to say "continue taxi", you are over-sequencing).
  - Brain: Ground; departure sequencing is a v1 non-goal. Verdict: **gap** (confirms SFO G11 to G13). Rule: as SFO G11 to G13.
- **NG12 — HOLD POSITION first when an aircraft does something unexpected,** then sort it out and issue new instructions.
  - Brain: Ground. No deviation watchdog exists; `StuckAircraftRule` catches only stalls. Verdict: **gap**. Rule: a taxier that leaves its cleared route gets `HP` before anything else.

### Runway crossings

- **NG13 — Never taxi past a hold-short point.** Split it: `RUNWAY 30, TAXI VIA C B, HOLD SHORT RUNWAY 28R ON B`, coordinate, then `CROSS RUNWAY 28R RUNWAY 28L ON B, CONTINUE TAXI VIA B W`. A crossing is always explicit ("continue taxi" never implies it), "runway" precedes every number, and the destination runway needs no hold short.
  - Brain: Ground; `TAXIAUTO` routes stop at every bar and `RunwayCrossingRule` issues `CROSS`. Verdict: **covered**.
- **NG14 — The crossing coordination protocol.** `LOCAL, GROUND.` / `LOCAL.` / `CROSS RUNWAY 28R ON B WITH 1.` / `...WITH 1 APPROVED.` / operating initials both ways. Read back any condition Local adds (`BEHIND THE LANDING SKYHAWK, CROSS ...`) instead of echoing "approved"; one taxiway per coordination; "with one" covers exactly one aircraft; talk to no pilot until the initials close it. When every crossing is done, give the runways back with the same exchange and `ALL CROSSINGS COMPLETE`.
  - Brain: Ground and Local. Today one terminal line (`[AI-COORD] OAK_GND requests cross runway 28R at B for N123AB`) and `CoordinationTimeout`; CA2's coordination bus, the §3-1-3.c completion report (README K1-lite follow-ups) and spoken interphone (YAAT-1539) are planned. Verdict: **gap** in the protocol's shape. Rule: a bus request carries runway, taxiway and count; an approval may carry a "behind" condition the requester reads back; "all crossings complete" returns the runways.
- **NG15 — 28R and 28L are crossed together, only on B.**
  - Brain: Ground; `RunwayCrossingRule` crosses one runway per `CROSS`. [04](../04-ground-brain.md) enables multiple crossings from facility knowledge (`multipleRunwayCrossings`, K1b). Verdict: **covered** by plan (K1b), not built.
- **NG16 — An approved crossing is the next transmission,** after a conflict scan and ahead of any clearance; a crosser should never have to ask. If Local says expedite, relay it at once.
  - Brain: Ground, `GroundRequestQueue` (a crossing for an aircraft moving to its bar is tier 1; one stopped at a bar tier 2). Verdict: **covered**.
- **NG17 — Check the far side before asking.** Do not request a crossing that puts the crosser head to head with traffic on the other side; Local will not save you.
  - Brain: Ground, `RunwayCrossingRule` and `RunwayCrossingGate` (the gate checks the runway, not the far-side taxiway). Verdict: **gap**. Rule: request or issue a crossing only when the route beyond the far bar is free of opposing traffic.
- **NG18 — Time crossing requests to the final.** Do not hold aircraft short for a crossing that cannot happen with traffic on short final; predict the next window from the arrivals.
  - Brain: Ground. Verdict: **gap** (low). Rule: route a taxi-in that would wait at a bar inside an arrival's final gate to another crossing, or hold it before the bar.

### Hold short

- **NG19 — Hold-short readbacks are mandatory, and challenged at once.** `[CALLSIGN], READ BACK ALL HOLD SHORT INSTRUCTIONS, CONFIRM HOLD SHORT RUNWAY 28R ON B`, without repeating the whole route; the runway must also appear in a taxi readback, and a crossing approval read back with the wrong runway is the same error between controllers.
  - Brain: Ground; the pilot AI never omits a hold short. Verdict: **gap** (confirms SFO G14). Rule: as ND13, once readback errors can be injected.

### Handoff to Tower

- **NG20 — Transfer once sequenced.** On W east of U (about W3), on the north field about east of E; `CONTACT TOWER 127.2` by default, `MONITOR` when Local asks.
  - Brain: Ground, `HandToLocalRule` (1,200 ft short of the departure bar); `MON` is RADIO-10 in [11](../11-radio-model.md). Verdict: **in ground-lessons** (L7).
- **NG21 — A departure to the far parallel is handed off at the near runway's hold short.** Local owns the taxiways between the 28s, so an aircraft for the far 28 is told to hold short of the first runway and transferred, with no crossing coordination; Local crosses it and launches it. With KOAK sending props to 28R, every south-field prop is this case (B north, hold short of 28L).
  - Brain: Ground. `RunwayCrossingRule` asks Local to cross the near runway and `HandToLocalRule` waits until every crossing is behind. Verdict: **conflicts** (generalises SFO G15). Rule: when the taxiway between the parallels is Local's (KOAK knowledge, `jurisdictionOverrides` in K1b), hand the departure off at the near runway's hold short and leave the crossing to Local.
- **NG22 — A transfer is not held behind later taxi calls.** It is quick, so it goes out ahead of taxi requests; converging conflicts are resolved first.
  - Brain: Ground; `GroundBrain.Tick` runs `HandToLocalRule` after the whole queue, so every taxi and push request transmits first. Verdict: **conflicts**. Rule: rank the transfer after runway exits and crossings, ahead of taxi and pushback requests.

### Order of work

- **NG23 — Priorities.** Moving aircraft (scan), runway exits, transfers to Tower, taxi requests, then IFR clearances, with VFR callers ahead of clearances; within a "behind", the aircraft on a runway exit goes first (OAK SOP 3-1). First come, first served still applies within a level.
  - Brain: Ground, `GroundRequestQueue` tiers (exit or crossing, stopped on the movement area, stand taxi, push). Verdict: **covered** except the transfer's place (NG22); confirms SFO G1.
- **NG24 — Acknowledge every caller.** A caller you cannot serve soon gets `STANDBY`, so it does not keep calling; never key over a pilot.
  - Brain: Ground; `AiRuleScope.TryAnswer` waits silently through think time and pacing, and only `PushOffStandRule` and L11 answer standby. Verdict: **gap** (confirms SFO G19). Rule: a pilot request still unanswered after one full pacing round gets "standby".

### Common S1 ground mistakes

Not using "behind", "give way" and "follow"; missed or unchallenged hold-short readbacks and hold shorts without "on [taxiway]"; Old T's against New T's routing and a missing runway 33 hold short; letting arrivals sit on runway exits; strips not passed with the transfer; a wrong runway read back on a crossing approval.

## S2 Tower

### Departures

- **NT1 — 30, 28R and 28L are one IFR departure corridor.** Every OAK SID except the NIMI# (an immediate right turn to 315) converges before it diverges, so "if you wouldn't launch them back to back on the same runway, don't launch them off two runways". Think of every non-NIMI departure as rolling on 30 (28R full length is about 30 at W3). The earlier departure must have crossed the other runway's path or turned clear.

  Two miles between a 30 and a 28L departure, or a 30 heavy launched with a 28R departure barely airborne, are disqualifying.
  - Brain: Local. [05](../05-tower-brain.md) treats runways independently and refuses geometry that needs dependency logic; its facility quirk names only 10/12. Verdict: **conflicts**. Rule: KOAK knowledge groups {30, 28R, 28L} (and {10L/10R, 12} for the east configurations) as one corridor; the departure gates apply across the group, the NIMI# and 315-heading departures exempt.
- **NT2 — Successive IFR departures are spaced for radar, not by SRS.** Hand NorCal aircraft already three miles or 1,000 ft apart, since departure has no tower visual. On 30, clear the second when the first crosses the departure end ("two on the ground gives three in the air"); add margin when the second is already in position, departs 28R full length, is faster, or follows a heavy (look up the wake pairing). Launch fast before slow.

  For a flow restriction, spacing off the runway is a third of the en-route spacing.
  - Brain: Local, `CTO` gates 3 (SRS distance) and 4 (wake). Verdict: **conflicts**. Rule: a non-diverging IFR departure behind an IFR departure in the same corridor waits until the leader passes the corridor's departure end, padded as above, whatever the SRS distance says.
- **NT3 — Wake intervals and the caution.** Two minutes behind CWT B, C or D (behind C for E to I followers, and I behind E), three behind A; an intersection departure behind a full-length one, three. Phraseology puts information first and the clearance last: `CAUTION WAKE TURBULENCE, PRECEDING DEPARTURE A HEAVY MD11, RUNWAY 28R, CLEARED FOR TAKEOFF`, only where a real requirement exists, and "heavy" from the type, not the operator.
  - Brain: Local, `CTO` gate 4. Verdict: **covered** (intervals); the cautionary phrase is a **gap** for the controller verbalizer. Rule: a wake-timed `CTO` carries the cautionary with the preceding aircraft's type.
- **NT4 — Protect the go-around.** A landing clearance is a bet the aircraft lands. With a 30 arrival on final the only departure that can go is a NIMI#; no 30 IFR departure with a 28R arrival on a 1.5-mile final; no 28R IFR departure with a 28L arrival on short final until it is down and decelerating. Runway 30 go-arounds are the dangerous ones. Keep VFR out of the missed-approach path (no transition over the 30 numbers at 1,400 with an IFR inside four miles).

  This is the most recurring tower correction after traffic calls.
  - Brain: Local. [05](../05-tower-brain.md)'s gates and go-around rule look at one runway. Verdict: **gap**. Rule: a `CTO` on any corridor runway waits while an arrival to another corridor runway is inside about two miles and not yet down and decelerating, unless the departure diverges.
- **NT5 — SOP go-around instructions, adjusted to the traffic.** 28L/28R `FLY HEADING 315, CLIMB AND MAINTAIN 3,000`; 30 `FLY RUNWAY HEADING, CLIMB AND MAINTAIN 2,000`; the east configurations differ. Instruct the pilot, start the handoff to the departure sector, then `RICHMOND, OAKLAND LOCAL, GO AROUND, [CALLSIGN], [INSTRUCTIONS]` (Grove in OAKE), read back what departure adds, and `CONTACT NORCAL DEPARTURE`.

  The SOP is a default: scan the missed path first and change the altitude or turn, or restrict the VFR, when something is in it.
  - Brain: Local; [05](../05-tower-brain.md) facility overlay `missedApproachTables` (K1b) names heading, altitude and sector. Verdict: **covered** by plan for the table; the traffic-aware adjustment is a **gap**. Rule: before issuing the table's instruction, check the missed path for traffic and take the SOP's alternate heading when it is occupied.
- **NT6 — Line up and wait.** Never with a landing or option clearance on the same runway (OAK has SAID, not full safety logic): to line up behind a cleared arrival, `CANCEL LANDING CLEARANCE, RUNWAY 30, CONTINUE`, line up, re-clear once rolling. Traffic both ways every time, from about eight miles: `RUNWAY 30, LINE UP AND WAIT, TRAFFIC 6 MILE FINAL` and `RUNWAY 30, CONTINUE, TRAFFIC HOLDING IN POSITION`.

  Only to beat an arrival; at most 90 seconds; never before a release; never conditional on the runway (`BEHIND THE LANDING TRAFFIC, LINE UP AND WAIT` is an immediate fail).
  - Brain: Local, [05](../05-tower-brain.md) LUAW subset (no cleared arrival, traffic within six flying miles, no conditional, never to absorb wake). Verdict: **covered**, except the arrival's "traffic holding in position" call, which is a **gap**. Rule: every LUAW is paired with a `CONTINUE` plus traffic to the arrival.
- **NT7 — Order the transmissions to save one.** Launch the aircraft in position first, then answer the arrival's check-in with its landing clearance: two transmissions, not three. The most time-critical transmission goes first, and the one that unlocks the most later ones.
  - Brain: Local; per-tick action priority is undesigned. Verdict: **gap** (confirms SFO T6). Rule: within a tick, a pending `CTO` outranks `CLAND`, which outranks `CT` ground.
- **NT8 — Intersection departures name the intersection.** `RUNWAY 28R AT E, CLEARED FOR TAKEOFF`; `RUNWAY 28R FULL LENGTH, LINE UP AND WAIT` when another aircraft waits at an intersection of the same runway. Approve Ground's request for E unless badly behind; you still choose when it goes.
  - Brain: Local; intersection departures are a v1 non-goal. Verdict: **gap** (confirms SFO T15). Rule: as SFO T15.
- **NT9 — Check the strip before every LUAW and takeoff clearance.** IFR or VFR, release needed or not; VFR instructions to an IFR and an unreleased IFR launch were repeated mistakes.
  - Brain: Local reads the flight plan and `Ground.HeldForRelease` directly ([02](../02-positions-and-handoffs.md)). Verdict: **covered**.
- **NT10 — VFR takeoff clearances carry a pattern exit and the SOP restrictions.** `MAKE RIGHT DOWNWIND DEPARTURE, RUNWAY 28R, CLEARED FOR TAKEOFF`, then before takeoff or once airborne the lateral and vertical restriction (`REMAIN NORTH OF LAKE CHABOT, MAINTAIN VFR AT OR BELOW 2,500`), two or three items a transmission. Local must restate them; Ground's copy is for planning only.

  The SOP table governs how the aircraft leaves the airspace, not the runway: pick the exit the traffic allows, and a straight-out always works. A routing is not an exit (`MAKE RIGHT CROSSWIND DEPARTURE, THEN FOLLOW I-880 NORTHBOUND`). No headings to VFR (a heading with an altitude is a vector that must meet the MVA). Pattern work gets `MAKE RIGHT CLOSED TRAFFIC`, not a departure.
  - Brain: Local. [05](../05-tower-brain.md): "VFR departures: same as IFR minus release gating". Verdict: **gap**. Rule: a VFR `CTO` carries an exit chosen from the pattern traffic plus the SOP 4-6 restriction for the direction, from new KOAK VFR-departure knowledge.
- **NT11 — Watch altitude compliance after liftoff.** Reissue the cap the moment a departure trends out the top (departures were found inside the Bravo); ask the altitude only once it is about 300 ft up.
  - Brain: Local. Verdict: **gap**. Rule: a VFR departure above its cap gets the restriction again.

### Release and spacing

- **NT12 — Releases.** The NIMI#, NUEVO#, headings 270 and 315 in SFOW, 090 or runway heading in the east configurations, and any DVA or no-SID heading need a verbal release from Richmond: `RICHMOND, OAKLAND LOCAL, RELEASE` / `RICHMOND` / `N513CJ, NIMITZ SEVEN DEPARTURE, RUNWAY 28R` / `RELEASED`. Airborne within three minutes; a timed release from two minutes before to one after. Know which departures need one before they hold short, and ask only when you can meet the window.
  - Brain: Local, `CTO` gate 1 and the real HFR/REL machinery; `releaseRules` in K1b. Verdict: **covered** by plan; asking only when the window can be met is a **gap**. Rule: request a release only when the departure could be airborne within the window given the runway's queue and arrivals.
- **NT13 — NIMI handling.** Do not assign 315 to a NIMI (it reads as taking it off the SID); transfer a NIMI or 315-heading departure only once established on 315, later than the usual half mile.
  - Brain: Local, `CT` about half a mile past the runway end (§3-9-3.b.1). Verdict: **gap**. Rule: a NIMI or 315-heading departure is transferred once its heading is within a few degrees of 315.
- **NT14 — Create departure holes; do not wait for them.** With three or four waiting, delay airborne VFR (extend, base from Lake Chabot, move to 28L) to launch them; run downfield crossings while someone is in position anyway. `REDUCE TO FINAL APPROACH SPEED` only outside five miles and sparingly; in a push, ask Grove for gaps.
  - Brain: Local; TOWER-01 is first-come-first-served ([12](../12-milestone-v1-scope.md)). Verdict: **gap**. Rule: past a departure-queue threshold, Local extends VFR arrivals to open a gap.
- **NT15 — Judge gaps in time, not miles.** Distance over groundspeed: a C172 on a four-mile final is two to three minutes away, and a departure needs 45 to 60 seconds to be airborne. Scan both finals before every takeoff clearance.
  - Brain: Local, `CTO` gate 5 (fixed two- or five-mile final gate). Verdict: **covered** (conservatively). Rule (refinement): size the final gate from the arrival's groundspeed.

### Arrivals

- **NT16 — Clear to land early.** Issue the landing clearance as soon as the aircraft is sequenced and separation is expected at the threshold, not on short final; a pilot without one assumes a hazard and goes around. If separation will not exist, create it now (`EXTEND DOWNWIND, I'LL CALL YOUR BASE`) or send it around with a pattern instruction.
  - Brain: Local; [05](../05-tower-brain.md) clears only on a gate already satisfied and declines anticipated separation (CA7). Verdict: **conflicts**. Rule: clear an arrival once the preceding operation will satisfy §3-10-3 when it crosses the threshold.
- **NT17 — SRS and anticipated separation by landmark.** A touch-and-go counts as a landing; the follower's category sets the distance for Category I and II; behind a lander there is no anticipation (all of it off the runway). On 28R, 3,000 ft is about H, so clear a Category I follower when the leader is about at E. Once an aircraft is in position, anticipation for an arrival still vacating is gone. With a close follower, `RUNWAY 28R, UNABLE STOP-AND-GO, OTHER OPTIONS APPROVED`.
  - Brain: Local, `SameRunwaySeparation` helpers. Verdict: **covered** (minima); anticipation as NT16; the "unable stop-and-go" option is a **gap** for pattern work (CA7).
- **NT18 — The tower's IFR toolbox.** Cleared for takeoff, line up and wait, cleared to land, continue, go around; no vectors on an approach. Arrival behind arrival: visual (NorCal's `+VS` scratchpad), tower-applied visual, three miles or 1,000 ft, and the SOP's 2.5 miles on the 30 final (not behind a heavy). Below about eight miles visibility, tell NorCal tower-applied visual between the 28 and 30 finals is unavailable.
  - Brain: Local; `separationAuthorizations` in K1b. Verdict: **covered** by plan.
- **NT19 — Exits.** Say nothing in the flare or on short final; at taxi speed `EXIT RIGHT WHEN ABLE, CONTACT GROUND POINT SEVEN FIVE`. Plan the exit early with the next movement in mind (`PLAN TO EXIT RIGHT AT H` keeps E free for intersection departures). A 28L lander stays with Local between the runways: `TAXI VIA J, HOLD SHORT OF RUNWAY 28R`, then the crossing and `CONTACT GROUND`.
  - Brain: Local; exits are autonomous, and [04](../04-ground-brain.md) rule 4 has Local retain the §3-10-9.b.2 case. Verdict: **covered** (confirms SFO T8, T9); exit planning is a **gap**. Rule: a lander whose next movement needs a particular exit gets `PLAN TO EXIT` with the landing clearance.
- **NT20 — First-contact duties.** Every aircraft not handed off by NorCal gets the ATIS check and altimeter in one transmission (`OAKLAND ALTIMETER 3004, VERIFY YOU HAVE INFORMATION ALPHA`) and is asked its type.

  A handoff from a Class D (PAO, SQL, HWD) is "a convenience, not a radar identification": identify it (`SQUAWK [CODE] AND IDENT`, never a bare squawk), `RADAR CONTACT` with a position only when the pilot's report is missing or wrong, verify the altitude (valid under 300 ft difference), and ask the ATIS only if it lands. Missing the altimeter is a recurring exam-prep mistake.
  - Brain: Local; [05](../05-tower-brain.md) has no check-in handling. Verdict: **gap**. Rule: Local's answer to a first call depends on its source: NorCal nothing extra, a radar tower the altimeter (and ATIS if landing), a Class D or cold call the full identification sequence.
- **NT21 — Answer with a plan, or standby.** Answering with the callsign establishes two-way communication and lets the aircraft into the Class C; if there is no plan yet, `REMAIN OUTSIDE CHARLIE AIRSPACE AND STANDBY`. Call quiet pilots yourself with the instruction in the same call.
  - Brain: Local. Verdict: **gap**. Rule: a VFR inbound without a plan gets "remain outside Charlie airspace and standby".

### Pattern work

- **NT22 — VFR arrivals: place, path, entry.** Decide its place in the sequence first, then a visual path (Mormon Temple, the Coliseum, Lake Chabot, the 30 numbers, chained with THEN), then the entry (`ENTER RIGHT DOWNWIND FOR RUNWAY 28R`, never "arrival").

  Plan descent at about 300 ft a mile; never route an arrival opposite the pattern; base entries from Lake Chabot build a final stream parallel to the downwind and cross departures vertically. "Aircraft aren't on rails", but no recipe either: detours follow the traffic.
  - Brain: Local; pattern management is a v1 non-goal (CA7). Verdict: **gap**. Rule: CA7's arrival rule picks the entry from the sequence and the departure flow, not the shortest path.
- **NT23 — Sequence from flying miles, then lock it with follows.** Add about three miles for anyone flying a downwind; break ties at once; point number two at number one's present position; traffic, `REPORT IN SIGHT`, then `FOLLOW THAT TRAFFIC, RUNWAY 28R CLEARED FOR THE OPTION, NUMBER TWO`. The control instruction comes before the traffic (`EXTEND DOWNWIND, I'LL CALL YOUR BASE, TRAFFIC ON A TWO MILE FINAL, REPORT IN SIGHT`); extend the leader, not the follower.

  Late sequencing is "the thing that catches the most S2 students".
  - Brain: Local (CA7). Verdict: **gap**. Rule: CA7 sequences by remaining track distance and hands spacing to the follower with a follow once traffic is in sight.
- **NT24 — Use 28L.** Split pattern traffic by performance (a DA42 at about 100 kt overtakes C172s at about 70), change runway on the go (`ON THE GO, MAKE LEFT CLOSED TRAFFIC RUNWAY 28L`), and pay the 28R crossing early (`EXIT RIGHT WHEN ABLE, HOLD SHORT OF RUNWAY 28R`). The 28L pattern is at 600 ft, north of the 30 traffic. Leaving 28L idle beside a queue on 28R is a recurring mistake.
  - Brain: Local; `patternPreferences` in K1b, pattern rules in CA7. Verdict: **gap** (knowledge planned). Rule: CA7 assigns pattern traffic to the parallel by speed class.
- **NT25 — Closed traffic.** Pilots fly their own turns; the controller clears the option or extends. A midfield report asks for the next instruction. Never forget an extended aircraft, which flies away until told to turn (`BASE TURN APPROVED, RUNWAY 28L, CLEARED FOR THE OPTION`); clear by midfield, at worst abeam the numbers.
  - Brain: Local (CA7). Verdict: **gap**. Rule: an extended pattern aircraft with no base call by a set distance is a watchdog anomaly.
- **NT26 — Move the VFR, never the IFR.** Inside five miles an IFR arrival cannot be moved; the VFR gets the 360, the hold over a landmark, the cardinal direction or the follow, and the IFR gets the traffic call first.
  - Brain: Local. Verdict: **gap**. Rule: Local's conflict resolution acts on the VFR aircraft of a VFR/IFR pair.
- **NT27 — Transitions and the departure corridor.** Southbound via a right 270 over the 30 numbers at 1,400, then the San Mateo Bridge midspan; northbound at 2,000; keep crossers out of the departure corridor and the 30 missed path; pick the neighbour by destination (SQL for SQL and south-west, PAO for PAO and SJC). Do not put every transition on the same "train tracks".
  - Brain: Local; VFR transitions are outside [05](../05-tower-brain.md). Verdict: **gap**. Rule: KOAK knowledge gains the SOP 4-7 transition route and neighbour-by-destination table.

### LAHSO

These notes teach no LAHSO; the ZOA training notes do, in TP18 of [`training-notes-lessons.md`](training-notes-lessons.md). LAHSO stays a non-goal in [05](../05-tower-brain.md).

### Runway crossings

- **NT28 — Approving Ground's crossings.** Check the final, not only the surface: a crossing approved in front of a short-final arrival forced go-arounds and blocked sign-offs. Confirm the far side is clear. Read the request back when approving (`CROSS RUNWAY 28R ON B WITH TWO, APPROVED`); a condition (`BEHIND THE LANDING LEARJET, CROSS ...`) is for coordination only, never to a pilot. Do not over-hold: a two-mile base leaves time to cross both 28s.

  Close arrival: `CROSS RUNWAY 28R AT B, NO DELAY` with traffic; a lineup with a downfield crossing gets traffic both ways.
  - Brain: Local, [05](../05-tower-brain.md) crossing approvals (§3-7-2.a.7 timing, denied when no estimate). Verdict: **covered** for the timing; the far-side check, conditional approvals and the lineup-plus-crossing traffic calls are a **gap**. Rule: Local may approve "behind [named arrival]" on the bus, and both aircraft of a lineup-plus-downfield-crossing get traffic.

### Traffic advisories and safety alerts

- **NT29 — Traffic calls, early and both ways.** Late or missing traffic advisories are the most frequent S2 correction. Call while the geometry develops, five to ten seconds earlier than feels necessary; converging, crossing and opposite-direction traffic both ways. Format: position (clock, or a pattern leg or landmark for VFR), distance, direction, type, altitude (none for pattern traffic), then `REPORT IN SIGHT`. Decide by time, not miles.

  An IFR that reports a VFR in sight gets `MAINTAIN VISUAL SEPARATION`.
  - Brain: Local; [05](../05-tower-brain.md) calls traffic only with LUAW. Verdict: **gap**. Rule: Local advises both aircraft of a pair whose one-minute projections converge without separation, before they are a minute apart.
- **NT30 — Safety alerts.** `TRAFFIC ALERT` before the callsign, inside a mile, converging at the same altitude, ending with the suggested action (`ADVISE YOU TURN RIGHT IMMEDIATELY`); when imminent, the control instruction goes first. An alert usually means an earlier advisory was missed.
  - Brain: Local; `ConflictAlertInAiJurisdictionRule` only records the alert. Verdict: **gap**. Rule: a conflict alert on an AI-controlled pair produces a traffic alert with a suggested turn.
- **NT31 — VFR/VFR separation in the Class C: the notes disagree.** Older notes teach traffic advisories only; newer notes teach 500 ft or tower-applied visual when targets will merge. It bears on the README's open follow-up to exempt VFR pattern pairs from the conflict detector.
  - Brain: Local and the detectors. Verdict: **conflicts** (between notes). Rule: settle against the pinned 7110.65 §7-8-2/§7-8-3 through the `aviation-review-gate` before writing the VFR conflict rule.

### Handoff to departure and neighbours

- **NT32 — IFR departure transfer.** The strip pass at the takeoff clearance is the rolling call; transfer about half a mile past the runway end, `CONTACT NORCAL DEPARTURE` (the frequency came with the clearance). Do not radar identify IFR departures; NorCal does.
  - Brain: Local, `CT` at half a mile ([05](../05-tower-brain.md)). Verdict: **covered** (except NT13).
- **NT33 — VFR handoffs: early, comms late.** Start the handoff as soon as the track is yours and clear of conflict; switch only at the airspace edge and only after acceptance ("don't pass the trash"); pick the neighbour by route. Termination: `RADAR SERVICE TERMINATED, KEEP YOUR CODE, CONTACT SAN CARLOS TOWER 119.0`; without flight following `RADAR SERVICE TERMINATED, SQUAWK VFR, FREQUENCY CHANGE APPROVED`; NorCal offline `DEPARTURE OFFLINE, FREQUENCY CHANGE APPROVED`.

  Drop the track only after the readback.
  - Brain: Local. `HandoffUnacceptedRule` only watches radar roles. Verdict: **gap**. Rule: Local hands a leaving VFR track off once deconflicted and transfers comms at the boundary after acceptance.
- **NT34 — Point-outs to Hayward.** Automated first, then verbal, position before callsign: `POINTOUT, TWO MILES SOUTH OF HAYWARD, N436MS, A SKYHAWK, ONE THOUSAND FOUR HUNDRED, TURNING SOUTHBOUND`. "Approved" means they protect it and you get it out quickly; "radar contact" makes it a handoff.
  - Brain: Local; point-outs appear only for radar positions. Verdict: **gap**. Rule: a VFR route clipping a neighbour's surface area triggers a point-out before entry.

### Common S2 mistakes

Late or missing traffic calls; LUAW with a landing or option clearance on the same runway; IFR departures off two runways spaced as if independent; launching into another runway's go-around path; missing the altimeter and ATIS on cold calls; VFR caps not given or not enforced; transfers before acceptance or to the wrong neighbour; pattern aircraft forgotten on an extended downwind; 28L left idle; late landing clearances.

## S3 Approach

The Approach brain is a sketch ([06](../06-approach-center.md): descend to a feeder gate, greedy first-by-ETA to one final, vector base and final, clear the approach, `CT` tower around the FAF). The S3 notes are few; these are the rules its subplan should take.

- **NA1 — MVA before every vector or descent.** Vector only at or above the MVA, checked along the path; a pop-up below it is asked `ARE YOU ABLE TO MAINTAIN YOUR OWN TERRAIN AND OBSTRUCTION CLEARANCE UNTIL REACHING [MVA]`. Verdict: **gap**. Rule: every `FH`, `DM` and `CM` from the Approach brain is checked against the MVA along the resulting path.
- **NA2 — Speed and descent planning.** Plan descents back from the FAF; slow aircraft before the final but not early (a configured aircraft cannot speed up); one speed for the whole line, assigned back to front (`MAINTAIN ONE SEVEN ZERO KNOTS UNTIL FIVE MILE FINAL`); no speed changes inside five miles; plan with groundspeed. Verdict: **gap** (06 names only `SPD`). Rule: the subplan assigns one in-trail speed per stream and none inside five miles.
- **NA3 — PTAC, every element, at a 30-degree intercept.** Position, turn, altitude, clearance; the altitude is the element most often dropped. Intercept at up to 30 degrees well outside the FAF; resolve traffic before clearing the approach, since the clearance lets the aircraft descend. Verdict: **covered** in outline (06 `PTAC`); the intercept and traffic-first rules are a **gap**.
- **NA4 — Sequence by geometry, take every mile.** Not check-in order; box out the tail; a slow aircraft cannot hold the airspace hostage. Verdict: **covered** (first-by-ETA).
- **NA5 — Visual approaches and visual separation.** Follow-and-clear (`FOLLOW THAT TRAFFIC, CLEARED VISUAL APPROACH RUNWAY TWO NINER RIGHT`) not much under two miles, or the tower loses same-runway separation; pair `MAINTAIN VISUAL SEPARATION` with a climb or descent. Verdict: **gap**. Rule: the subplan's visual rule keeps at least two miles at the follow.
- **NA6 — Non-towered fields: one in, one out.** Hold for release with a void time; hold an arrival until the one ahead cancels; protect the ODP or missed path. Verdict: **gap** (06 is single-airport and towered). Rule: a later Approach milestone owns non-towered satellites with one-in-one-out.
- **NA7 — Ship to tower once cleared and nothing is left.** Verdict: **covered** (06: `CT` around the FAF).

## Radio discipline (every position)

- **NR1 — Identify the facility on first contact only.** `[CALLSIGN], OAKLAND GROUND` once; plain "Ground" is for interphone. A recurring S1 and S2 mistake. Brain: the controller-phraseology verbalizer for AI voices (README captured steer; YAAT-1539). Verdict: **gap**. Rule: the verbalizer adds the facility name on a position's first transmission to an aircraft only.
- **NR2 — Information first, clearance last.** Traffic, wind (magnetic; required with a tailwind, given to props over about 5 kt and airliners over about 10 kt of crosswind), wake caution, then the action. Verdict: **gap** for the verbalizer (confirms SFO T5).
- **NR3 — Callsign and number form.** "HEAVY" for CWT B to D and "SUPER" for A, from the type (a B757 is CWT E and takes no suffix); airline numbers in pairs, GA registrations digit by digit, the N kept when shortened; "RUNWAY" before every runway; `CORRECTION`, never a restart. Verdict: **gap** for the verbalizer.
- **NR4 — No bare call-ups; repeat the instruction.** Put the instruction in the first call; a pilot who does not answer gets the instruction again, not the callsign alone. Brain: every rule issues instructions directly, with bounded retries (`AiAircraftMemo`). Verdict: **covered**.
- **NR5 — Do not mark an aircraft switched before its readback.** Brain: `AiAircraftMemo` effect deadlines and RADIO-06's exchange lock ([11](../11-radio-model.md)). Verdict: **covered**.

## Ranked gaps worth plan items

1. **OAK departure corridor and IFR departure spacing** (NT1, NT2): one corridor for 30, 28R and 28L, spaced by the leader passing the departure end, NIMI and 315 exempt. Conflicts with [05](../05-tower-brain.md) gate 3 and its runway independence; a KOAK knowledge entry plus a `CTO` gate.
2. **Go-around protection across runways** (NT4, NT5): no departure into another corridor runway's go-around path, and a traffic-aware go-around instruction. Without it an AI Local reproduces the instructor's most frequent disqualifying error.
3. **Traffic advisories and safety alerts for Local** (NT29, NT30, NT26): both-ways advisories from projected convergence, traffic alerts from the conflict alert, and VFR-moves-not-IFR resolution. Settle NT31 first.
4. **Landing clearances on anticipated separation** (NT16): clearing only on a satisfied gate delays clearances to short final, which the notes say causes go-arounds. Bring the CA7 item forward into CA2.
5. **Ground transfer ranking and the far-parallel handoff** (NG22, NG21): rank `HandToLocalRule` above taxi and push requests, and hand far-28 departures to Local at the near hold short. Small changes to shipped code.
6. **Ground conditional taxi and head-on avoidance** (NG8, NG10, NG1): "behind" and "give way" in taxi and push instructions and a head-on route check; the instructor's most repeated S1 point, and the CA1 W gridlock finding.
7. **VFR departures and first-contact duties for Local** (NT10, NT11, NT20, NT21): pattern exit plus SOP 4-6 restriction in every VFR `CTO`, and the source-dependent check-in sequence.
8. **Crossing coordination protocol** (NG14, NG15, NG17, NT28): count-carrying requests, conditional approvals read back, "all crossings complete", both 28s on B, and the far-side check. Fold into CA2's bus design.
9. **LUAW arrival-side call and transmission order** (NT6, NT7): "continue, traffic holding in position" with every LUAW, and launch before clearing to land.
10. **NIMI and 315-heading transfer timing** (NT13): transfer only once established on 315. A one-condition change to the planned `CT` rule.
11. **Approach subplan rules** (NA1, NA2, NA3, NA5): MVA check on every vector and descent, one-speed streams, PTAC with traffic resolved first, visual follow spacing.
12. **Acknowledge waiting callers** (NG24): standby after one pacing round instead of silence.
13. **A Clearance Delivery emulation, if wanted** (ND1 to ND14): CRAFT with "THEN AS FILED", SID and climb from a `departureTables` entry, VFR before IFR. No plan item exists for the position at all; this needs an owner decision before it becomes one.
