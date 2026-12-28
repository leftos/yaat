# Lessons from ZOA training notes

Controlling rules distilled from privately kept ZOA (VATSIM Oakland ARTCC) training notes, written as rules the controller AI's brains can adopt. Only what the other lesson docs do not already record is here: the new rules by brain, then the rules those docs hold in part, with the gap each leaves.

**No rule here has been checked against the 7110.65.** Each one goes through the `aviation-review-gate` skill before it is encoded. **(verify)** marks a rule that already looks doubtful or contradicts something YAAT records.

## How to read this

- **Position and airport** close each lesson, in italics: where the rule was taught. A rule that names no local fix, taxiway or SOP value applies at any airport.
- **Ids**: `TG` ground, `TL` local, `TA` approach, `TC` center, `TD` delivery, `TX` every position, `TP` partial. An issue or a brief cites the id.
- **Other ids**: `ND`, `NG`, `NT`, `NA`, `NR` are in [`instructor-notes-lessons.md`](instructor-notes-lessons.md); `L` in [`ground-lessons.md`](ground-lessons.md); `G` and `S` in [`sfo-video-lessons.md`](sfo-video-lessons.md); `T` and `K` in [`sfo-local-video-lessons.md`](sfo-local-video-lessons.md). "SOP learnings" ids are in [`zoa-atct-sop-learnings.md`](../zoa-atct-sop-learnings.md).
- **Brains**: Ground is [04](../04-ground-brain.md), Local is [05](../05-tower-brain.md), Approach and Center are the sketches in [06](../06-approach-center.md). Delivery has no brain and none planned.
- **Privacy**: no person, session or date is named, and no note is copied. Quotes are phraseology or impersonal teaching text.

## Ground

### Planning from Local's picture

- **TG1 — Plan an arrival's taxi while it is still on final.** Predict its exit, rollout speed and parking, and give the taxier it will conflict with its conditional first: `AT E, PASS BEHIND AN EMBRAER`, issued while the arrival is still rolling. At SFO, waiting for the arrival to call before making the plan is too late. *Ground, KSFO.*
  - Brain: Ground only reacts to requests. **(verify)**: the `BEHIND` rulings on YAAT-4222 (AI Ground's "behind" and "give way") read 7110.65 §3-7-1.a as barring a conditional on an arrival that is on or approaching a runway. The prediction stands either way; the early conditional may have to be a reroute or a hold.
- **TG2 — Route around a crossing Local cannot give.** Scan who is holding between the runways and whether Local is lining up a departure on the runway an aircraft must cross, then pick a route that does not need that crossing. *Ground, KSFO.*
  - Brain: Ground's route choice ignores Local's runway state.
- **TG3 — Offer Local help.** When Local needs to cross holders, hold your traffic short of the crossover's far taxiway (K) and say `YOU CAN CROSS, I'M PROTECTING THE EXITS`. When a heavy on short final will meet a taxier at an exit, ask Local early to have the heavy exit past it, and expedite the taxier through. *Ground, KSFO.*
  - Brain: Ground-initiated coordination messages. SOP learnings X5 has only the notice that Ground holds traffic short of an exit.
- **TG4 — Never leave an arrival waiting on a runway-exit connector.** If the joining taxiway may be blocked (a widebody on A), route the arrival so that it waits on the parallel (B T A), or give the blocker the conditional instead: an aircraft stopped on E with A blocked shuts the exit for everyone behind it. *Ground, KSFO.*

### Conditionals and pushes

- **TG5 — An issued conditional is not revised to fit a newcomer.** Hold or reroute the newcomer instead. *Ground, KSFO.*
- **TG6 — Prefer a conditional to a hard stop, even when the order is arbitrary.** In a long line, pick a reference aircraft and give the conditional rather than holding. Extends NG8. *Ground, KSFO.*
- **TG7 — Never leave pushback blockers on both parallels.** Put every pushed aircraft that must wait on the same taxiway (A), so the other (B) stays free to weave traffic past. Before a push, check which routes it blocks and which areas it protects. *Ground, KSFO.*
  - Brain: `PushOffStandRule`. G5 only costs taxiing on push taxiways.
- **TG8 — Push past an intersection.** A push onto A goes far enough that it does not block the intersecting taxiway (G). *Ground, KSFO.*
- **TG9 — Do not control what is not a conflict.** No hold short behind an aircraft already stopped ahead on the same route; act only when the other aircraft is moving into the route. Do not protect for traffic that is not there. *Ground, KOAK and KSFO.*

### Taxi wording and SFO spot 2

- **TG10 — Name the taxiway the aircraft is on only when it still has a real distance to taxi along it.** When the first turn is right there, leave the current taxiway out and start with the next one. In the middle of C with B 1,000 ft away, start with C: `TAXI VIA C B`. *Ground, any airport.*
  - Brain: Ground's taxi phraseology, beside L4 and L5. The minimum distance is not set yet; the 1,000 ft is an example of a case that names the taxiway, not the threshold.
- **TG11 — SFO spot 2 to runway 1L is `TAXI VIA B M1`.** Spot 2 is on M2, and M1 cannot be given straight out of the spot: M2 connects to M1 only by A or B, so one of them is named. M2 is left out, since the aircraft is already on it and practically at its edge (TG10). *Ground, KSFO.*

### Transmissions and work under load

- **TG12 — A transmission is only as long as you can afford to wait for its readback.** When an exit needs attention, give a partial taxi and come back: `RUNWAY 1L, TAXI VIA A, EXPECT FURTHER` or `EXPECT RUNWAY 1L, HOLD POSITION`. *Ground, KSFO.*
  - Brain: `AiPacing` has no notion of a transmission's length against urgent work.
- **TG13 — Under load, call the aircraft waiting at the spots before they call.** Taxi spots in a fixed clockwise group order (8, 9, 10, then 7A, 7B, 6B). Take arrivals first with a short holding route (B, hold short of T), then departures. *Ground, KSFO.*
  - Brain: Ground only answers requests; a proactive call also avoids being stepped on.
- **TG14 — Work pushes in cycles under load.** Ask who is ready to push, approve or acknowledge every caller, then taxi them all. Avoid dead air, which invites questions. *Ground, KSFO.*
- **TG15 — When saturated, park arrivals on a simple holding route** (B, B4, A, hold short of B4) rather than weaving them. *Ground, KSFO.*
- **TG16 — Limit how many aircraft wait between the runways,** on every crossover taxiway and not just T. *Ground and Local, KSFO.*
- **TG17 — A conditional frequency change saves a later transmission:** `ONCE PAST U, MONITOR TOWER`. Never give it to two aircraft that could meet before either is clear. *Ground, KOAK.*
  - Brain: a cheaper transfer form for `HandToLocalRule`, with its safety condition.

### Helicopters and departure checks

- **TG18 — Choose the helicopter's taxi by its gear.** A wheeled helicopter is ground-taxied like an aircraft, with a downwash caution. A skid helicopter is air-taxied, coordinated with Local first: `AIR-TAXI VIA [ROUTE or DIRECT] TO [DESTINATION], AVOID [...], REMAIN AT OR BELOW [ALTITUDE], CAUTION [...]`.

  Hover-taxi is the last choice: it need not follow taxiways and small aircraft are kept away from it. *Ground, KOAK.*
  - Brain: helicopters appear in the plans only as a Local non-goal in 05.
- **TG19 — Caution both sides of an air-taxi.** When an air-taxi or a helicopter departure passes near aircraft lined up on a taxiway, caution them. *Ground, KOAK.*
- **TG20 — Check the SID against the runway before passing a departure to Local.** The cases taught are TRUKN with 28L, SNTNA with 1L (K5 has it as 28-only) and a GAPP to an oceanic fix. Fix a mismatch first and mark the strip: `TURN LEFT H, HOLD SHORT OF RUNWAY 1L, EXPECT RUNWAY 28L`. *Ground, KSFO.*
  - Brain: S13 implies the check; no doc assigns it to Ground.

## Local

### Runways and airspace

- **TL1 — Runway 33 departures conflict with 28R departures and with north-west arrivals.** To launch 33 with a 28R departure, the 28R one is told to extend upwind, with traffic. Hold 33 launches when arrivals come from the north-west. *Local, KOAK.*
  - Brain: NT1's corridor groups 30, 28R and 28L and leaves out 33.
- **TL2 — A downwind departure with more than 5 kt of tailwind needs the pilot's approval.** *Local, KOAK.*
- **TL3 — No landing clearance on a delegated runway.** While any part of runway 33 is delegated to Ground, nobody is cleared to land on 33 until the delegation is cancelled. *Local, KOAK.*
  - Brain: a guard on the `CLAND` gate; G17 is Ground's side only.
- **TL4 — Arrival entries respect the neighbour's surface area.** A 4-mile base from the north-east clips the Hayward Class D. South arrivals may enter a left base for the 28s when the final is empty. *Local, KOAK.*
- **TL5 — Keep the downwind inside your own airspace, or coordinate.** *Local, KOAK.*

### VFR departures and helicopters

- **TL6 — Tell a successive VFR departure what the aircraft ahead is doing:** `CIRRUS IN THE UPWIND REMAINS IN THE PATTERN, KEEP HIM OFF YOUR LEFT, MAKE RIGHT CROSSWIND DEPARTURE, RUNWAY 28R, CLEARED FOR TAKEOFF`. *Local, KOAK.*
- **TL7 — Do not hold a helicopter over a VFR entry point** (the Coliseum). If it must hold there, give it an altitude restriction. *Local, KOAK.*
- **TL8 — A helicopter ramp departure is handled as a takeoff clearance.** Separation and the ghost track come first; then the squawk, the ATIS check and departure instructions: `DEPARTURE FROM THE RAMP WILL BE AT YOUR OWN RISK`, `REMAIN NORTH OF RUNWAY 28R EXTENDED CENTERLINE`. *Local, KOAK.*
- **TL9 — A helicopter lands at the ramp or on a taxiway.** `LANDING AT THE RAMP WILL BE AT YOUR OWN RISK`, or `TAXIWAY C AT E, CLEARED TO LAND` after coordinating with Ground. *Local, KOAK.*
- **TL10 — Between helicopters there are no minima, but advisories and alerts are still given (verify).** 7110.65 chapter 3 section 11 does set departure and arrival separation between helicopters. *Local, KOAK.*
- **TL11 — VFR altitude and course wording.** `MAINTAIN VFR AT 2000`, not "climb and maintain 2000"; `ON COURSE DEPARTURE APPROVED` rather than "on departure proceed on course". *Local, KOAK.*

## Approach

[06](../06-approach-center.md) is a sketch and the instructor notes hold only NA1 to NA7, so these are the seed of the Approach subplan.

### Handoffs, control and scan

- **TA1 — Start a jet departure's handoff on initial contact,** so the next scan only checks acceptance and transfers communications. *Approach, KFAT.*
  - Brain: 06 hands off at the boundary.
- **TA2 — Departures do not level off.** Hand off and transfer early enough that the next facility keeps them climbing. *Approach, KFAT.*
- **TA3 — Handoff, communications and control are three separate things.** Initiating a handoff does not mean transferring communications now, and receiving communications does not authorise control outside your airspace unless the LOA says so. *Approach and Center, KFAT.*
- **TA4 — Keep the full data block until the aircraft has left your airspace,** laterally or vertically. *Approach, KFAT.*
  - Brain: a "still mine" check on the track.
- **TA5 — Point out an aircraft that will pass within half the separation minimum of your boundary.** For a short excursion into a neighbour, a point-out beats a handoff (runway 12 at MAE, about 7 nm into NCT).

  An aircraft clipping a neighbour's corner is preferably vectored clear; otherwise hand it to the destination facility and let that facility point it out. Never make two quick frequency changes. *Approach, KFAT.*
- **TA6 — Coordinate before the boundary.** Every affected controller is coordinated with before an aircraft enters their airspace, or before its heading, route, speed or altitude is changed there. Communications transfer before the boundary; control transfers only once conflicts are resolved. *Approach and Center, KFAT.*
- **TA7 — Validate Mode C after every interfacility handoff and on every cold call.** Listen for the altitude in the check-in and ask when it is missing. *Approach, KFAT.*
- **TA8 — A check-in carries the current altitude, the assigned altitude (or "descending via") and the ATIS.** Follow up on whatever is missing. *Approach, KSMF.*
- **TA9 — `RADAR CONTACT` goes to your own departures,** and to VFR departures from Class D towers that auto-acquire. It is never said to an aircraft handed off to you, manually or by automation. *Approach, KFAT and NCT Area C.*
- **TA10 — Radar identification without a position report states the position.** After an ident or a code change: `RADAR CONTACT 2 MILES NORTHWEST OF VISALIA AIRPORT`. *Approach, KFAT.*
- **TA11 — Who gets the altimeter.** All arrivals, en-route aircraft and departures, except scheduled air carriers' departures. Name the altimeter's location when it is not the departure or destination airport's. *Approach, KFAT.*
- **TA12 — Scan the border.** Sweep every track near a boundary and check its handoff state: not started, pending, accepted with communications not transferred, or not actually leaving and needing a turn back. A sweep by colour alone finds the white targets. *Approach, KFAT.*
  - Brain: a watchdog rule. `HandoffUnacceptedRule` only flags late acceptance.
- **TA13 — Look at every aircraft about once a minute.** Does it need an instruction or a handoff, or is it a conflict? Fast jets need attention more often than VFR flight following and slow props. *Approach, KFAT.*
- **TA14 — Start the handoff to tower with the approach clearance,** so the tower handoff never stands in for a clearance that was not given. *Approach, KFAT.*
- **TA15 — Scan altitudes.** An arrival left high close to the airport wrecks the sequence. Arrivals coming over the top of the airspace (from ZOA at 11,000) are descended into it promptly. *Approach, KFAT.*
- **TA16 — Close every open instruction.** Vectors to final, descents and sequencing vectors each get their follow-up. *Approach, NCT Area C.*
  - Brain: every vector has a planned exit, and a watchdog finds an aircraft still flying an old heading.

### Vectors

- **TA17 — Lead the turn.** Aircraft turn wider and slower than expected. Turn to final when the 1-minute projection reaches halfway through the final course. *Approach, KFAT.*
- **TA18 — A vector states its purpose when required.** `FOR SEQUENCE` (merging several to one point), `FOR SPACING` (in trail), `FOR TRAFFIC`, `TO FINAL APPROACH COURSE`, `FOR VISUAL APPROACH`; `VECTOR TO [FIX]` for a shortcut. *Approach, KFAT.*
- **TA19 — A vector off a procedure with restrictions carries an altitude.** Tell the pilot when a vector crosses the expected route. `RADAR VECTORS DIRECT [AIRPORT]` always comes with a heading. *Approach, KFAT.*
- **TA20 — Liberal by default, strict where traffic needs it.** Crossing restrictions, pilot's-discretion descents and `AFTER PASSING [FIX], DESCEND AND MAINTAIN` come first. *Approach, KFAT.*
- **TA21 — Sequence with gentle headings,** since network pilots respond slowly. To put B behind A, point B at A's present position, or ahead of it when the gap is too large. *Approach, KFAT.*
- **TA22 — Opposite-direction merging traffic is called `OPPOSITE DIRECTION`,** not with a cardinal direction. *Approach, KFAT.*
- **TA23 — Exact limits on a vector.** `UNTIL ESTABLISHED ON THE LOCALIZER`, not "until established"; choose between `UNTIL ADVISED` and `FOR NOW` deliberately; keep one consistent vector pattern. *Approach, NCT Area C.*

### Approach clearances

- **TA24 — The clearance form follows where the aircraft is.** On a published segment: `CLEARED [APPROACH]`. Off one: `CLEARED DIRECT [FIX], CROSS [FIX] AT [ALTITUDE], CLEARED [APPROACH]`. Already direct or on route: `CROSS [FIX] AT [ALTITUDE], CLEARED [APPROACH]`. Crossing altitude already given: `AT [FIX], CLEARED [APPROACH]`. *Approach, KFAT and KSMF.*
- **TA25 — Intercept geometry.** Any fix 3 nm or more before the FAF is joined at 30° or less, and an RNAV aircraft joins an IF at 90° or less. A fix with a hold-in-lieu may be joined at more than 90°, since the pilot reverses there; never more than 90° without a published reversal.

  Say `STRAIGHT-IN` when a reversal is published and the intercept is 90° or less. *Approach, KFAT and KSMF.*
- **TA26 — An "at or above" crossing must be safe if the pilot descends at once and levels there.** Check the MVAs all the way to the fix. Never join a segment below its charted altitude, even where the MVA allows it. *Approach, KSMF.*
- **TA27 — Vector to final at or below the glideslope** (300 ft per nm), with the intercept 3 nm or more outside the FAF. A closer intercept means a lower altitude. *Approach, KFAT.*
- **TA28 — No RNAV approach for a non-RNAV aircraft;** use the localizer. *Approach, KFAT.*
- **TA29 — Visual approach preconditions.** The pilot has the airport in sight, or the preceding traffic to the same runway (towered fields only), or a charted landmark. A towered field gets a runway; a nontowered one gets `CLEARED VISUAL APPROACH TO [AIRPORT]`, still an IFR clearance.

  Traffic to follow is called in radar style. Skip the call when the traffic is no factor. *Approach, KFAT.*
- **TA30 — Visuals that go wrong.** A downwind visual and a jet on a straight-in can meet 8 to 10 miles out: keep controlling the visual, or do not issue it. A "follow" visual between two props a few miles apart may fail because the follower never acquires the leader. *Approach, KFAT.*
- **TA31 — Circling, side-step and contact approaches.** Circle only at a towered field with published circling minima, optionally with a side and leg: `CLEARED [APPROACH], CIRCLE TO RUNWAY 11L`. `SIDE-STEP TO RUNWAY 29L` where minima exist.

  A contact approach is only on the pilot's request, with 1 mile ground visibility and separation by an at-or-below altitude. *Approach, KFAT and KSMF.*
- **TA32 — `CRUISE 8000` is an implied approach clearance and a block.** The pilot may climb back into it until reporting leaving an altitude. Low priority. *Approach, KFAT.*

### Sequencing

- **TA33 — Downwind and final distances.** Downwind 4 to 5 nm from the airport (3.5 to 4.5 nm from the final course for TA39). Aim for 4 to 5 nm in trail between similar types on final, to absorb compression. *Approach, KFAT.*
- **TA34 — Turn relative speed into distance.** Twice as fast needs twice the flying miles to the threshold, plus a buffer. A 120 kt prop at the FAF needs about 10 nm to a 180 kt jet behind it. *Approach, KFAT and NCT Area C.*
- **TA35 — Vectors create space; speed keeps it.** Assign a speed after every sequencing vector, or the space is wasted. *Approach, KFAT and NCT Area C.*
- **TA36 — Three consistent speeds.** 250 at the TRACON edge, 210 on the downwind and descent, 180 on base and final (160 only if needed). Avoid "slowest practical" and "maximum forward". *Approach, KFAT, KSMF and NCT Area C.*
- **TA37 — Slowing is one-way.** Never speed an aircraft back up, never give "speed until 10" to one already near 10, and assign the speed again after an approach clearance. *Approach, KFAT, KSMF and NCT Area C.*
- **TA38 — A speed change propagates.** Slowing number two usually means slowing numbers three and four. *Approach, KFAT.*
- **TA39 — Fill a gap from the downwind ("C to A").** A is the last aircraft established and C the one ahead of the gap. With enough miles between them, turn B into the gap just before it is abeam A. *Approach, KFAT.*
- **TA40 — Keep slow aircraft close to the airport.** Never let props fly far out in front of jets; spin them near the field until the gap exists. *Approach, KFAT.*
- **TA41 — Plan the next several aircraft, not the next one.** Work the biggest problem first, usually the primary airport's sequence, and keep the sequence tight when digging out. *Approach, KFAT.*
- **TA42 — Count how many aircraft fit in each gap.** 7 to 10 nm in trail fails at a high arrival rate, and a missed hole loses a slot for the hour. *Approach, NCT Area C.*
- **TA43 — In a tie, keep the straight-in** and sequence the downwind behind it. *Approach, KFAT.*
- **TA44 — Picture the sequence beyond your own airspace.** Lock it in with speeds and altitudes and work it further out, so the final box stays light. "Fan" arrivals out and turn them back in when the space exists. *Approach, NCT Areas A and C.*
- **TA45 — Separate by altitude when many aircraft will share an area.** *Approach, KFAT.*

### Departures and terrain

- **TA46 — Courses diverging by 15° or more need only 1 nm.** Assign successive departures headings more than 15° apart to launch faster. A departure against an arrival needs 2 nm increasing to 3 when tower visual is unavailable. No DVA (diverse vector area) while on a SID. *Approach, KFAT.*
- **TA47 — Direct to the first fix on initial contact is fine below the MVA only under a rule that allows it:** a DVA, or a listed no-obstacle airport within 10 nm. Know which rule is in use. *Approach, KFAT and KSMF.*
- **TA48 — Give a held-back departure its on-course as soon as you can.** One left on runway heading for traffic gets its course, or at least a heading toward it; keep a memory aid. *Approach, KFAT.*
- **TA49 — Altitudes stay inside the shelf.** "At or above 3000" is invalid in a shelf topped at 3000. *Approach, KFAT.*

### VFR service

- **TA50 — Class C service in the outer area.** Sequencing unless declined; wake separation for sequenced VFR; IFR/VFR separation by visual, 500 ft or target resolution. *Approach, KFAT.*
- **TA51 — Ending VFR service.** For an airport without sequencing, terminate about 10 nm out, further for jets; `RADAR SERVICE TERMINATED` is not needed when changing to advisory. `RESUME APPROPRIATE VFR ALTITUDES` ends an altitude contrary to VFR cruising; `RESUME OWN NAVIGATION` frees a heading. *Approach, KFAT.*
- **TA52 — Use the Bravo floor as a free separator.** VFR aircraft stay out of Class B on their own. VFR/IFR conflicts are solved with traffic calls and a descent. *Approach, NCT Area C.*
- **TA53 — VFR-on-top and special VFR.** Special VFR is one in, one out for the surface area, and termination is reported at a nontowered field. Low priority. *Approach, KFAT.*
- **TA54 — `MAINTAIN VISUAL SEPARATION` only when separation is required between the pair.** Advisories and alerts are still given otherwise. *Approach and Local, KFAT.*

### Nontowered fields and satellites

These extend NA6, which has the one-in, one-out principle only.

- **TA55 — One aircraft active per nontowered field.** One approach clearance, never two at once; one arrival or one departure. Keep blocking until the cancellation arrives, even after the landing, and track blocked fields explicitly. *Approach, KFAT.*
- **TA56 — A departure procedure that enters a neighbour's airspace is blocked by the neighbour first.** The Visalia ODP (obstacle departure procedure) to TTE in Bakersfield's airspace is one. Tell them when the block ends. *Approach, KFAT.*
- **TA57 — The nontowered IFR clearance.** Ask `SAY INTENDED DEPARTURE RUNWAY` first. Then `CLEARED FROM [X] AIRPORT TO [Y] AIRPORT VIA ...` with a SID, an ODP, a fix, or a turn or heading. `HOLD FOR RELEASE` ends the clearance itself. *Approach, KFAT, KSMF and NCT Area C.*
- **TA58 — A heading from a nontowered field.** In Class G, only `WHEN ENTERING CONTROLLED AIRSPACE`. In Class E, from the ground, with `VERIFY THIS CLEARANCE WILL ALLOW COMPLIANCE WITH LOCAL TRAFFIC PATTERN AND TERRAIN AND OBSTRUCTION AVOIDANCE`; the terrain part is not needed inside a DVA. *Approach, KFAT, KSMF and NCT Area C.*
- **TA59 — How certain a nontowered departure's path is:** an ODP is best, then a heading, then "as filed". The initial altitude is above the MVA, and a higher one blocks more airspace. Amend the altitude with the release if traffic changed. *Approach, KFAT.*
- **TA60 — The release.** `RELEASED FOR DEPARTURE, CLEARANCE VOID IF NOT OFF IN 5 MINUTES, IF NOT OFF ... ADVISE [FACILITY] OF INTENTIONS WITHIN 10 MINUTES, CHANGE TO ADVISORY FREQUENCY APPROVED`, with the shortest workable void time. A release is not a rolling call: radar-identify on the airborne call. *Approach, KFAT.*
- **TA61 — Restrict the release altitude rather than hold the release.** For an overflight, release to `MAINTAIN 3000` below it instead of 8000 through it. *Approach, KFAT.*
- **TA62 — A pre-placed or auto-acquired track at a nontowered field is not a radar identification.** *Approach, KFAT.*
- **TA63 — Nontowered arrivals, far out.** `SAY APPROACH REQUEST`, then `ADVISE YOU HAVE THE [AIRPORT] WEATHER`; the clearance names the approach and the airport. *Approach, KFAT and NCT Area C.*
- **TA64 — Nontowered arrivals, about 10 nm out on final.** `NO TRAFFIC OBSERVED BETWEEN YOU AND [AIRPORT], REPORT CANCELLATION OF IFR OR MISSED APPROACH ON [FREQUENCY], CHANGE TO ADVISORY FREQUENCY APPROVED`. Keep the tag while the flight is still IFR; answer a cancellation with `IFR CANCELLATION RECEIVED`. *Approach, KFAT and NCT Area C.*
- **TA65 — A one-in, one-out field with a tower that reports terminations (LVK):** get the preceding arrival's termination before the next one passes the FAF. *Approach, NCT Area C.*
- **TA66 — Do not block an IFR flight for VFR targets near a nontowered field.** Give the traffic and switch the IFR to the advisory frequency. *Approach, KFAT.*
- **TA67 — Pop-up IFR.** Identify it with a code, file it VFR first, then IFR with route and altitude when it is cleared. *Approach, KFAT.*

### Practice approaches and holding

- **TA68 — Practice approaches rank below other IFR and VFR traffic.** Always ask `HOW WILL THIS APPROACH TERMINATE`. A VFR one gets IFR separation (500 ft vertical) where a NOTAM says so, `MAINTAIN VFR`, and no published missed approach unless approved. It is released to the advisory frequency with traffic, without "cancel IFR". *Approach, KFAT, KSMF and NCT Area C.*
- **TA69 — The VFR practice-approach vector clearance:** `[N] MILES FROM [FIX], FLY HEADING [X], MAINTAIN VFR, CLEARED [APPROACH]`. *Approach, KSMF.*
- **TA70 — Holding is a change of clearance limit.** A paper stop is `CLEARED TO [FIX], NO DELAY EXPECTED`. A published hold is `CLEARED TO [FIX], HOLD [DIRECTION] AS PUBLISHED [ON THE X], EXPECT FURTHER CLEARANCE [TIME]`; an unpublished one adds the radial, turns and leg length. Prefer a custom hold to a random approach's hold. *Approach, KFAT and KSMF.*
- **TA71 — Leaving a hold.** Either a new clearance limit (`CLEARED TO [AIRPORT] VIA FLY HEADING [X], RADAR VECTORS DIRECT`, or `VIA LAST ROUTING CLEARED`) or an approach clearance from a hold at an IAF. *Approach, KFAT and KSMF.*
- **TA72 — Delay vectors for a nontowered field keep the aircraft near the IAF you intend to use.** *Approach, KFAT.*

### Facility knowledge

Data for the sector and LOA contracts of [10](../10-facility-knowledge.md) (K3).

- **TA73 — FAT airspace and arrival flows.** Surface to 10,000 plus shelves. Runway 11 arrivals via ISESY, 29 via SANGO, south arrivals via ALTTA. ALTTA arrivals to the far side can start down late (a crossing restriction at ALTTA). Jets from ZOA in the north-east arrive high and fast and need vectors to descend. *Approach, KFAT.*
- **TA74 — FAT SOP arrivals.** Downwind visuals and VFR stay at or above 2,500 (3,000 for a B757 and heavies) `UNTIL ADVISED BY THE TOWER`, given with the approach clearance. No IFR bases unless coordinated. *Approach, KFAT.*
- **TA75 — FAT SOP departures.** VFR non-jets at or below 2,000, VFR jets on runway heading; IFR jets reach 2,000 before going direct, props go direct on contact. The Tower identifies only no-service helicopters, so Approach identifies VFR departures. *Approach, KFAT.*
- **TA76 — FAT LOAs.** To NCT, direct to or on a vector to the first NCT fix. To ZOA, on route within FAT's lateral confines at or below 10,000 (or lower filed), 5 nm constant or increasing. Southbound jets go to ZOA, since they climb through 10,000 before BFL. *Approach and Center, KFAT.*
- **TA77 — Area E airports: `EXPECT [CRUISE] 5 MINUTES AFTER DEPARTURE`,** even on an SMF SID whose chart says 10. *Approach and Delivery, KSMF.*
- **TA78 — Point Reyes (PYE) departures:** point out to SUU, climb to 12,000, hand straight to ZOA 41. *Approach and Center, KSMF.*
- **TA79 — SMF parallels.** Parallel visual approaches need no other separation when the paths will not cross, one aircraft is on an acknowledged visual, and both intercept at 30° or less. Instrument approaches to 35L and 35R are not authorised as dependent, so 3 nm applies.

  "Simultaneous independent approaches, 1.5 nm diagonal" mixes the independent and dependent rules **(verify)**. *Approach, KSMF.*
- **TA80 — SMF flows.** The north downwind is constrained, so the sequence is set before aircraft reach it. TUDOR arrivals stay above runway-heading departures climbing to 4,000, or are vectored west. Keep SAC and MHR inbounds separated from SMF jets overhead. *Approach, KSMF.*
- **TA81 — NCT Area C and Hayward.** Southbound HWD departures into Area B (OSI V27 SHOEY BSR) need a release from Foster; north and east ones stay in Area C with a point-out. HWD arrivals need 3 nm or wake separation from both the OAK 28 and 30 finals, which is easier under visual separation. *Approach, NCT Area C.*
- **TA82 — NCT Area C and Oakland.** When accepting OAK downwind arrivals, scan the 28R straight-ins and turn out when in doubt. SCK jet arrivals get their descent and clearance early. Keep runway 30 arrivals on base inside the airspace. Do not hand to a sector that is not above you. *Approach, NCT Area C.*
- **TA83 — NCT Area A: watch EMZOH arrivals against NTELL departures.** *Approach, NCT Area A.*

## Center

- **TC1 — Center takes a departure on its route,** or on a vector to join it, inside the TRACON's lateral confines and at or below the LOA altitude (FAT: 10,000 or lower filed). The receiving centre coordinates further climb. *Center, KFAT.*
- **TC2 — LOA scope.** The LOAs apply to jets and turboprops only and name STARs without their version number. The ZSE LOA rotates the direction-of-flight split to 020–199 and 200–019, so every ZOA-to-ZSE flight is even. *Center and Delivery, KOAK.*
  - ND6 records the ZSE split; the jets-and-turboprops scope is new.

## Delivery

For a future emulation; nothing here has a brain to go to.

- **TD1 — A published TEC (tower en route control) route for the city pair must be used,** with its altitudes even when they look wrong for the direction. A non-TEC route on a short flight inside ZOA is coordinated with the departure sector. A C208 is a turboprop for TEC. *Delivery, KOAK.*
- **TD2 — Clean ZOA/ZLA routing pairs:** MCKEY or YYUNG to TILLT, CISKO to RDHOT, EBAYE to BURGL, LOSHN to CLASN. Prefer RNAV SIDs and STARs, except where the destination wants the conventional one (COAST9 to SAN, SNA and LGB). *Delivery, KOAK and KSFO.*
- **TD3 — A pre-departure clearance (PDC) by TDLS needs no readback and saves airtime.** After amending a plan already sent, do not send a second PDC: give the amendment by voice when the aircraft calls. *Delivery, KOAK.*
- **TD4 — Every spoken amendment is also written to the flight plan,** so the strip and the spoken clearance stay identical. *Delivery, KOAK.*
- **TD5 — "Bay tour" requests:** confirm the initial direction (usually northbound), then give the normal VFR flight-following routing on an abbreviated plan. Low priority. *Delivery, KOAK.*
- **TD6 — A runway change after a no-SID clearance** (28R to 33) means rechecking the clearance's heading and altitude. *Delivery, KOAK.*

## Every position

- **TX1 — Similar callsigns.** Emphasise the part that differs, never abbreviate either, and tell each that the other is on frequency. *All, KOAK.*
- **TX2 — Give a short reason where it helps the pilot comply:** `CROSS RUNWAY 28R AT E WITHOUT DELAY, TRAFFIC SHORT FINAL`; `MAINTAIN BEST FORWARD SPEED, TRAFFIC 2 MILES BEHIND YOU`. *Local and Ground, KOAK.*
- **TX3 — Shed load when behind.** Delivery drops optional items (VFR cruise altitudes, talk about wrong altitudes). Local keeps arrivals outside the airspace, turns pattern work into full stops, denies the option and stops departures. Approach slows the situation down and pries traffic apart. *All, KOAK and NCT Area C.*
  - Brain: past a workload threshold a brain needs a defined degraded mode, not just a longer queue.
- **TX4 — Keep traffic inside your airspace** on downwinds, bases and transitions. If a neighbour has not taken the track by the boundary, call (`RICHMOND, OAKLAND LOCAL, HANDOFF [CALLSIGN]`) or keep the aircraft out. *Local and Approach, KOAK and NCT Area C.*
- **TX5 — Chase the aircraft that should already be talking to you.** Keep a memory aid and send `CONTACT ME`. An arrival that lands or crosses without ever calling is a finding. *Local and Approach, KOAK.*
- **TX6 — Avoid `BREAK`.** It confuses pilots and seldom saves time. Use it only to reach another aircraft at once, never to chain a routine handoff. *All, KOAK.*
- **TX7 — Relief briefing when a position changes hands.** Equipment, neighbours online, flow, runways, weather, altimeter, ATIS, special items, and traffic last (clearance requested, cleared, taxi requested, taxiing, handed off). Frame it `READY FOR BRIEF`, `ANY QUESTIONS`, `MY CONTROL [INITIALS]`, `YOUR CONTROL [INITIALS]`. *All, KOAK.*
  - Brain: when a human takes a position over, the AI can hand over a generated briefing.
- **TX8 — Airways and numbers.** Low airways by word (`VICTOR`, `TANGO`), high airways by letter (J, Q), airway numbers grouped (`VICTOR ONE TWENTY SIX`); `ONE ZERO MINUTES`; altitude thousands digit by digit. *All, KOAK.*
- **TX9 — Military callsigns in separate digits:** `COAST GUARD SIX FIVE THREE ONE`. *All, NCT Area A.*

## Partly recorded lessons

Each names the row that already holds the rule and what that row lacks.

### Ground

- **TP1 — Arrivals on final in Ground's plan.** G1 and G2 put exits first and watch Local's crossings; NG18 times crossing requests to the final. Gap: anticipating landing aircraft from the radar display, and acting before they call (TG1). *Ground, KSFO and KOAK.*
- **TP2 — Gate hold practice.** G9, S21 and SOP learnings P4 and PH3 have the triggers and the release order. Gap: hold at the gate only once F1 and then F are blocked; `MONITOR THIS FREQUENCY FOR UPDATES, EXPECT AROUND A 15 MINUTE DELAY`; read the list out every 15 to 20 minutes (`NUMBER ONE ..., NUMBER TWO ...`).

  Engine start takes 3 to 5 minutes. In a ground stop, approve shutdown with a ready-to-taxi time. A gate hold Ground runs itself keeps a running list. *Ground, KSFO.*
- **TP3 — Release and EDCT times at SFO, off the 1s.** G21 and S19 have the 5-minute lead, the windows, parking on M1 and long waits on L. Gap: under 15 minutes, `RUNWAY 1L, TAXI VIA B M1` with the rest on B M; for 1R, `RUNWAY 1R, TAXI VIA A L L2` strictly in release-time order.

  Over 15 minutes, the "L bump": A G, hold short of 1L, strip marked L and G, and Local crosses at G to L short of M. *Ground, KSFO.*
- **TP4 — Release times in the other configurations.** Gap: with a single departure line, place the aircraft in line at 2 minutes per aircraft ahead plus 5. In 10/10 and 19/10, coordinate Z Z1 with Local (`FLOW TIME IN SEVEN MINUTES, SENDING HIM Z Z1`); in 19/19, stash at 19L. *Ground, KSFO.*
- **TP5 — Split ground.** S20 and SOP learnings F3 hold the area split. Gap: every handoff at a standard point on a standard route (`TAXI TO THE RAMP VIA E A, CONTACT GROUND 124.25`); departures take the standard route, then `MONITOR GROUND 121.8`, even when blocked.

  Keep each conflict on one frequency (28L departures stay with North Ground), and Ground 2 issues no hold shorts. When Clearance is saturated, all calls go to 121.8, then `CONTACT GROUND 124.25` on the first call. *Ground, KSFO.*
- **TP6 — Gate turn-in points.** S15 keeps each gate's taxi-in route constant. Gap: the taxiway that lines up with each gate (K: F8 to F10; Q1: F13 and F15; Q: F22; B1 and B2: F21; B3: F20), as in `TAXI TO F21 VIA B B1`; and a give-way to the arrival turning in for the departure beside the gate. *Ground, KSFO.*
- **TP7 — Turn direction off the runway by parking side.** S22 lists airlines by gate area for scenario realism only. Gap: use it for the exit turn. Southwest to the south field turns left on B; Frontier to the A gates turns left; F11 to F22 are heavy gates; ask a heavy its gate rather than assume. *Ground, KSFO.*
- **TP8 — West End route.** S9 and S10 hold the ownership and the C, Z, B1 route. Gap: `RUNWAY 1L, TAXI VIA Z B1 A G B` with no hold short. In an event a TRUKN uses the West End, and sending it to 28R at E instead means amending it to SNTNA. Break the route with a hold short on Z when arrivals exit right on B. *Ground, KSFO.*
- **TP9 — 19/10 runway split.** Sort at S: northbound to 10L, everything else to 10R. Gap: S14 sends only CIITY3 to 10L, so the two disagree; settle against the SOP. New: alternate the runways so departures get diverging headings, sequence with Q to E, and expect arrivals to cross almost at once after landing. *Ground, KSFO.*
- **TP10 — 19/19 and 10/10 requests.** S17, S18 and G17 cover most. Gap: a 10L request goes via S S1 with south-east-flow (SFOE) routing, and Ground protects 10L with hold shorts once Local takes it, until it is returned; a 19L request goes A E C, hold short of 19R, strip marked. *Ground, KSFO.*
- **TP11 — Crossing no longer needed.** NG14 has the request, the approval and "all crossings complete". Gap: a coordinated crossing that will not happen is cancelled with Local, so the runway is free. *Ground, KOAK.*
- **TP12 — Full route past a taxiway hold short.** NG13 stops the route at a runway. Gap: a hold short of a taxiway does not stop it, so the entire route may be given. *Ground, KOAK.*
- **TP13 — Unavoidable head-on taxiers.** NG10 rejects head-on routes and NG8 names traffic by operator or type. Gap: when head-on cannot be avoided, both get traffic information, by company or type and never by callsign. *Ground, KOAK.*
- **TP14 — Head-on with an arrival not yet landed.** NG10 checks taxiers only. Gap: before taxiing a departure out of Signature on C, scan 10 nm out for arrivals bound for Signature. *Ground, KSFO.*
- **TP15 — Handing off 28L departures early.** G15 and NG21 hand off at the first runway's hold short. Gap: pass the strip and the aircraft early enough that Local could keep it rolling across 1L without stopping. *Ground, KSFO.*
- **TP16 — Help notices to Local.** SOP learnings X5 has "Ground holds traffic short of an exit". Gap: offering crossings while protecting the exits, and asking for a specific exit (TG3). *Ground, KSFO.*
- **TP17 — Transmission length against urgency.** T5 times tower transmissions to gaps. Gap: Ground's version (TG12). *Ground, KSFO.*

### Local

- **TP18 — LAHSO (land and hold short).** 05 lists it as a non-goal, and it stays one. Gap: the rules, if that is ever lifted. The hold short is in the landing clearance and is read back; the pilot may decline; traffic is exchanged between the intersecting runways; it is in the SOP and on the ATIS; VFR only **(verify)**; no tailwind for the aircraft holding short. *Local, KOAK.*
- **TP19 — Anticipated separation behind an arrival.** NT17 anticipates by landmark; 05 declines anticipation, and [13](../13-plan-layer.md) brings it in. Gap: see the arrival turning off with forward momentum before clearing the next departure, since it can roll on to a later exit. *Local, KOAK.*
- **TP20 — Scan from the centre out.** NT7 and T6 order transmissions. Gap: the order of evaluation. Is short final cleared? Does base know whom to follow, and is it cleared? Does downwind have its traffic? Is a departure leaving, with anyone in its way? Then new arrivals, who cannot enter until answered. *Local, KOAK.*
- **TP21 — VFR traffic call content.** NT29 has the format and timing. Gap: start with where to look (left or right, up or down); use visual points (`OVER THE COLISEUM`); give no unverified altitude; say the manufacturer, "bizjet" or "prop" when the type is unknown. Call traffic on the parallel, and extend the downwind until it is in sight. *Local, KOAK.*
- **TP22 — `MAINTAIN VISUAL SEPARATION`.** NT29 pairs it with an IFR reporting a VFR in sight. Gap: only when separation is required, and a VFR need not be told it (TA54). *Local and Approach, KOAK and KFAT.*
- **TP23 — Lined up for the wrong parallel.** T20 says tell the pilot, verify or send around. Gap: a VFR need not go around when landing there is fine: `CHANGE TO RUNWAY 28L, RUNWAY 28L CLEARED TO LAND`. *Local, KOAK.*
- **TP24 — Holding a VFR.** NT25 and NT26 have holds and extended downwinds. Gap: say when the aircraft may leave the hold and join. *Local, KOAK.*
- **TP25 — An intersection departure at E takes control of every exit.** NT19 plans exits to keep E free. Gap: once E holds a departure, every arrival gets positive control (roll past E, plan H or G, exit assigned before short final), and an intersection departure that would conflict is denied. *Local, KOAK.*
- **TP26 — What a gap holds.** NT7 and NT14 cover the order and making holes. Gap: an 8-mile arrival gap fits two, sometimes three, jet departures under same-runway separation. Takeoff and line-up transmissions come before "contact ground" and "continue". *Local, KOAK.*
- **TP27 — No frequency change during a conflict.** NT33 transfers only after acceptance. Gap: keep a VFR bound for SQL or PAO on frequency past your airspace while a collision is likely, since nobody watches it during the switch. *Local, KOAK.*
- **TP28 — A cold call without a position.** NT20 covers the check-in by source. Gap: verify the position first. *Local, KOAK.*
- **TP29 — Helicopter ramp departures.** 05 lists helicopters as a non-goal. Gap: all of it (TG18, TL8 to TL10). The VFR plan, squawk and instructions are given before the handoff to Tower; a ramp departure needs no coordination with Tower, unlike an air-taxi. *Ground and Local, KOAK.*

### Approach

- **TP30 — Handoff to tower.** NA7 ships to tower once cleared. Gap: start the handoff at the approach clearance (TA14). *Approach, KFAT.*
- **TP31 — MVA exceptions.** NA1 checks the MVA on every vector. Gap: the exceptions below it (a DVA, no-obstacle airports within 10 nm, O32's heading limits) and the 3-mile and 1,000 ft obstacle rules (TA47). *Approach, KFAT.*
- **TP32 — Intercepts and clearance forms.** NA3 has the vector clearance and a 30° intercept. Gap: the non-vector forms and the straight-in, hold-in-lieu and RNAV rules (TA24, TA25). *Approach, KFAT and KSMF.*
- **TP33 — Speeds.** NA2 has one speed per stream and none inside 5 nm. Gap: the speed ladder, one-way slowing, propagation, and a new speed after vectors and approach clearances (TA35 to TA38). *Approach, KFAT and NCT Area C.*
- **TP34 — Visual approaches.** NA5 keeps 2 nm at the follow. Gap: the preconditions, the nontowered form, FAT's altitude rule and parallel visuals (TA29, TA74, TA79). *Approach, KFAT and KSMF.*
- **TP35 — Nontowered fields.** NA6 has the principle. Gap: TA55 to TA67. *Approach, KFAT.*
- **TP36 — Pop-up IFR.** NA1 has the terrain question. Gap: the VFR-then-IFR flight plan (TA67), and the heading that goes with `RADAR VECTORS DIRECT` (TA19). *Approach, KFAT.*
- **TP37 — Holding.** 06 lists "no holding" as a bound of its first version. Gap: the phraseology, if that is lifted (TA70, TA71). *Approach, KFAT and KSMF.*
- **TP38 — Approach's advisories and alerts.** NT29 and NT30 are Local's. Gap: `LOW ALTITUDE ALERT ..., CHECK YOUR ALTITUDE IMMEDIATELY`; `TRAFFIC ALERT [CALLSIGN], [POSITION], ADVISE YOU TURN ... IMMEDIATELY`, which starts with those words.

  Merging targets separated only vertically: both aircraft get the advisory, at or above 10,000 or for any turbojet. *Approach, KFAT.*
- **TP39 — Radar contact.** SOP learnings D10 has Local identifying VFR departures and saying so. Gap: Approach never says it to a handoff (TA9). *Approach, KFAT and NCT Area C.*

### Delivery

- **TP40 — SFO climb and frequency by SID.** K5 and S13 list first fixes and the 28-only SIDs. Gap: the climb and frequency columns for KSFO's `departureTables`. "CVS" is climb via SID. *Delivery and Ground, KSFO.*
  - TRUKN2: CVS, 120.9. SSTIK: CVS, 135.1. SNTNA: 28s only, CVS, 120.9. GNNRR: 28s only, CVS, 135.1. WESLA: 28s only, CVS except 3,000, 135.1.
  - GAPP off the 1s: jets maintain 10,000, props 5,000; off the 28s, maintain 3,000. SFO SID off the 1s: jets CVS except 10,000. SEGUL: off the 1s CVS except 10,000, off the 28s CVS except 3,000.
- **TP41 — OAK east-flow departures.** ND4 has only the west table; SOP learnings D11 plans `departureTables`. Gap: the east tables. *Delivery, KOAK.*
  - SFOE jets: OAK6, maintain 3,000 (no CVS); KATFH3, CVS except 3,000 (no YYUNG transition, use KTINA); SKLY1 is the non-RNAV twin. Turboprops and props: heading 090, maintain 3,000, Richmond.
  - OAKE jets: QUAKE2, maintain 5,000. Turboprops and props: heading 090, maintain 3,000, Grove 125.35.
- **TP42 — No-SID headings at OAK.** ND8 has the form with one example. Gap: the table and the change form. *Delivery, KOAK.*
  - Runway 33: jets heading 270, maintain 2,000; turboprops and props heading 315, maintain 3,000. The 28s and 30: jets runway heading, maintain 10,000; turboprops and props runway heading and 10,000 southbound, heading 315 and 3,000 northbound.
  - Taking a flight off its SID: `CHANGE NIMI5 TO READ TURN LEFT HEADING 315, RADAR VECTORS ..., REST OF ROUTE UNCHANGED, MAINTAIN 3000, EXPECT 4000 ONE ZERO MINUTES AFTER DEPARTURE`.
- **TP43 — Amended cruise altitude.** ND4 says the filed cruise is not said. Gap: an amended one is, even when the pilot already agreed: `EXPECT AMENDED FLIGHT LEVEL 310 ONE ZERO MINUTES AFTER DEPARTURE`. *Delivery, KOAK.*
- **TP44 — `CHANGE [X] TO READ [Y]`.** ND7 has the announcement and "the rest of your clearance remains unchanged". Gap: this form for a change mid-route or at the end (`... THEN AS FILED, EXCEPT CHANGE COKTL3 TO READ COKTL4`). *Delivery, KOAK.*
- **TP45 — An airway right after a radar-vector SID.** ND8 joins fixes with DIRECT or an airway and ends a route without a STAR with DIRECT. Gap: `RADAR VECTORS TO JOIN`. *Delivery, KOAK.*
- **TP46 — Taxi a VFR first.** ND11 gives instructions while stationary, then combines them with the taxi. Gap: a VFR caller ready to go may be taxied first and given its squawk and instructions while moving. *Delivery and Ground, KOAK.*
- **TP47 — VFR before IFR clearances.** ND11 has the rule. Gap: the exception, when you are already fully ready with the IFR clearance. *Delivery, KOAK.*

### Every position

- **TP48 — HEAVY.** NR3's range (CWT B to D) is right, and names the case that looks heavy and is not: a B757 is CWT E and takes no suffix. *All, KOAK.*
- **TP49 — Not every caller is answered at once.** NG24 and G19 answer every caller. Gap: a non-urgent call may be left unanswered, without even "standby", when answering would break a plan or delay a safety action; a timely instruction may go out over a caller; and callers during a coordination wait until it is done. *All, KOAK and KFAT.*

## Not encoded

Points a designer may meet elsewhere and wonder about. Each is too vague, or has nothing in the sim to act on.

- **Holding a departure back from Tower while Local crosses the aircraft ahead** (KSFO): the reason is not stated, frequency load or conflict.
- **"The 28s can be crossed anywhere"** (KSFO): ambiguous against K10's limits on multiple crossings per taxiway.
- **LIMA, GH and GC2 procedures** (KSFO): named only.
- **Side-step from the tower** (KOAK): named only.
- **Asking whether a pilot is ready before using a tight gap, or which way it will enter a ramp** (KOAK): sim pilots report ready and follow the route given.
- **Formation flights' larger separation** (KOAK): the sim has no formations.
- **Strip and data-block habits** (hold the strip before talking, never close an arrival's data block, remember an arrival by its spot entry): the AI reads the aircraft's state directly.
- **Event organisation** (a cab voice channel, a controller in charge, telling traffic management about go-arounds or wind shear): human coordination.
- **Pacing of thought** (slow down when it feels fast, no filler words, no restarted clearance): human technique, except the load-shedding rule in TX3.
