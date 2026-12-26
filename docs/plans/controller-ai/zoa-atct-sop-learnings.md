# ZOA ATCT SOP learnings for the controller AI

What the Oakland ARTCC (VATSIM) tower SOPs teach a rule-based AI Ground and AI Local, each rule set against what the controller-AI brains do today or plan to do, with a verdict and, for every gap or conflict, a one-line change. It is research input for [04-ground-brain.md](04-ground-brain.md), [05-tower-brain.md](05-tower-brain.md) and the facility-knowledge files of [10-facility-knowledge.md](10-facility-knowledge.md).

The SFO SOPs were already checked row by row in [coaching/sfo-video-lessons.md](coaching/sfo-video-lessons.md) (Ground, ids G and S) and [coaching/sfo-local-video-lessons.md](coaching/sfo-local-video-lessons.md) (Local, ids T and K). Where a learning here repeats one of those rows it cites the row id instead of restating its detail.

## Summary

The ZOA tower SOPs share one skeleton (CPS-004 plus a per-airport SOP with Clearance Delivery, Ground and Local sections), so most of what matters for the brains is generic across OAK, SFO, SJC, SMF, RNO, MRY and the Class D towers, not SFO-specific.

What YAAT already matches: full-length departures only, a facility runway-in-use with OAK's selection and assignment rules, priority for aircraft still on a runway, one runway crossing at a time with Local's approval, push holds that protect taxiers in the alley, first-come-first-served takeoffs, and a planned overlay for OAK's release, missed-approach and multiple-crossing rules.

The gaps that matter most are generic rules the plan does not have yet:

- Every ZOA tower gives Local the taxiways between active runways, and YAAT's jurisdiction has no such rule.
- Releases at Class C fields run through the STARS rundown list (enter, acknowledged means released, call after three minutes, depart in run-down order, release valid two or three minutes), and the AI Local plan only reads hold-for-release.
- Closely spaced parallels (OAK 28L/28R, SFO 1L/1R and 28L/28R, SJC, SMF, RNO) are dependent for departures, and the Tower plan treats runways independently.
- VFR jet departures need a release, and VFR departures get SOP departure instructions, radar identification and a handoff; the Tower plan says VFR is "same as IFR minus release gating".
- Non-movement-area pushes are "push back your discretion" with advisories only, and inbounds "taxi to the ramp"; the Ground brain holds pushes with standby and taxis arrivals to the gate.

Two conflicts are smaller: the Ground brain coordinates crossings of inactive runways that the SOPs give to Ground outright, and the combined-position Ground clears crossings when no Local is staffed, where CPS-004 gives an unmanned tower to the overlying approach sector.

## Sources and method

The documents were found through `zoa-reference-cli`'s procedure catalog (`zoa sop --list`, which fetches the ZOA reference library's procedures list); the PDFs it names were downloaded and their text extracted with pypdf, the library the CLI itself uses for SOP headings. Read in full:

- ATCT Policies and Procedures, CPS-004, version 1.2 (effective 09/04/2025), cited "CPS-004 1.13.4"
- Oakland ATCT SOP, version 1.7 (04SEP2025), cited "OAK 3-3.a"
- San Francisco ATCT SOP, version 1.11 (04SEP2025), cited "SFO 3-5.a"
- San Francisco Ramp Tower SOP, version 1.0 (04SEP2025), cited "SFO Ramp 1-6"
- San Jose ATCT SOP, version 1.7 (04SEP2025), cited "SJC 3-2.a"
- Sacramento International ATCT SOP, version 1.9 (04SEP2025), cited "SMF 3-3.a"
- Reno-Tahoe ATCT SOP, version 1.10 (19FEB2026), cited "RNO 3-3.b"
- Monterey Regional ATCT SOP, version 1.5 (04SEP2025), cited "MRY 3-1.d"
- ZOA Class D Airports SOP, version 1.11 (04SEP2025), Section 1 and the per-airport GC/LC jurisdiction and crossing paragraphs, cited "Class D 1-6.a" or by airport section ("Class D 3-2.b" is KCCR)
- NORCAL TRACON SOP, version 1.13, only 1-7 (aircraft classes) and 1-8 (rundown duty)

The Bucholz (PKWA) ATCT SOP is outside the Bay Area towers and was not used. Attachments (field maps, jurisdiction diagrams, gate maps) are images and were not read.

The YAAT side was read from the `feat/controller-ai` worktree: [docs/controller-ai.md](../../controller-ai.md), [README.md](README.md), [04-ground-brain.md](04-ground-brain.md), [05-tower-brain.md](05-tower-brain.md), [10-facility-knowledge.md](10-facility-knowledge.md), [11-radio-model.md](11-radio-model.md), [12-milestone-v1-scope.md](12-milestone-v1-scope.md), [coaching/ground-lessons.md](coaching/ground-lessons.md) and `src/Yaat.Sim/Data/FacilityOps/KOAK.json`.

Source was read only to confirm a claim; each such check names the symbol.

**Verdicts:** **covered** (YAAT does it, or a plan doc commits to it, named in the row); **gap** (neither; "captured" when a coaching lesson already holds it as an open row); **conflicts** (YAAT does or plans something the SOP says otherwise); **N/A** (not applicable to the sim or to v1's scope by a stated non-goal).

## Pushback and ramp/alley procedure

- **P1** (Ground): **conflicts**
  - SOP: Non-movement pushes are the pilot's: SMF 3-3.a "Upon push back requests, all aircraft should be instructed 'push back your discretion'"; SMF 3-3.b "Do not issue control instructions in the non-movement area"; SFO 3-5.f "Do not issue control instructions to aircraft in the non-movement area. Use only advisory phrases in exchange of traffic information."
  - YAAT: `PushOffStandRule` answers `STBY` while a same-ramp pusher, an inbound alley taxier or no clear target blocks, and `HP` withdraws a pending push; no "your discretion" form exists in `src/Yaat.Sim` (searched). Lessons L3 and L10 in ground-lessons.md and G6 in sfo-video-lessons.md hold the same point as open (YAAT-1240).
  - Change: For a push that ends on non-movement pavement, issue "push back your discretion" at once with the blocking traffic as an advisory, and move the alley wait into the pilot's own push logic.

- **P2** (Ground): **covered (control); gap (phraseology)**
  - SOP: A push onto a movement-area taxiway is approved by ATC in the surface's words: MRY 3-1.d "All aircraft that push back onto taxiway A must be instructed as follows: PUSH BACK ONTO TAXIWAY ALPHA APPROVED"; SFO 3-5.b "push back your discretion, hold short of taxiway Alpha" when it must wait; RNO 3-3.b "Aircraft pushing from Gates B11, C11, C12, and Cargo 9 & 10 always push onto Taxiway Alpha and require ATC authorization to do so."
  - YAAT: `PushOffStandRule` already controls these pushes (one per ramp area, standby while a taxier's route reaches the alley within `InboundHorizonFt`), but says the same `PUSH` whatever the target surface.
  - Change: When the push target is a movement-area taxiway say "push back onto taxiway (name) approved"; when only taxiway traffic blocks, issue "push back your discretion, hold short of taxiway (name)" instead of `STBY` (needs a `PUSH … HS` form, row A6 of `docs/sfo-ground-technique-tests.md` on the `feat/controller-ai` branch).

- **P3** (Ground): **conflicts (at SFO, once KSFO knowledge lands)**
  - SOP: Most SFO gate pushes belong to Ramp Tower: SFO 2-1.f "Instruct aircraft that will push onto taxiway A, or onto the non-movement areas between boarding areas C and D, boarding areas D and E, and taxilane Y … to contact Ground Control prior to pushback. All other aircraft will be instructed to report ready to taxi unless gate hold procedures are in effect." Ramp Tower's lines and spots are SFO Ramp 2-3, 2-4, 3-3, 3-4, 4-3.
  - YAAT: No ramp position exists; the AI Ground answers every pushback request from a push-back stand. Captured as S1–S6 for a future `KSFO.json`.
  - Change: Give facility knowledge a per-stand-area "push owned by ramp" flag; Ground then answers those aircraft only at their spot, ready to taxi.

- **P4** (Ground): **gap (captured)**
  - SOP: Gate hold meters departures from the gate: SFO 6-1.j "normally, no fewer than 5 and no more than 10 aircraft should be at the departure runway(s)"; SFO 6-1.l "normally one aircraft should be released to Ground Control each time an aircraft departs, unless arrival traffic is light".
  - YAAT: Push gating is by ramp area only; metering is a v1 non-goal (04, "Non-goals v1"). Captured as G9 and S21.
  - Change: A per-facility departure-queue cap: above it, a push request gets `STBY` with a delay estimate and the "gate hold procedures are in effect" phrase (SFO 6-1.f).

- **P5** (Ground): **covered**
  - SOP: Ground deconflicts the ramp even where it is not a ramp controller: RNO 3-3.a "While GC does not perform the functions of a Ramp Controller, common sense and good judgment must be applied to deconflict arriving and departing aircraft."
  - YAAT: `PushOffStandRule` holds a push while a ground taxier's route reaches the stand's alley within 1,000 ft (`InboundHorizonFt`).

## Taxi routing and standard routes

- **T1** (Ground): **covered**
  - SOP: Full length unless coordinated: OAK 3-2 (its second item a) "Ground Control must ensure all aircraft taxi 'full length' to the assigned runway, unless otherwise coordinated." Same text in SMF 3-2.b and SJC 3-2.a.
  - YAAT: `TAXIAUTO <runway>` resolves a runway destination to its full-length line-up hold-short (`AutoRouter` via `RouteMaterialiser.FindFullLengthLineupHoldShort`); intersection departures are a v1 non-goal (04).

- **T2** (Ground): **gap**
  - SOP: A facility can name its "full length" point: SJC 3-2.a "Due to airport configuration, aircraft on the west side (terminal side) will be taxied to runway 30L @ B and 12R @ M respectively"; SJC 3-2.a.i.1 "TWY D at 30L is considered a hot spot area and use of this intersection for departures is not recommended."
  - YAAT: No `KSJC.json`; the router picks the geometric full-length entry (whether that is B at SJC was not checked against the SJC layout).
  - Change: A per-runway, per-side standard departure entry in facility knowledge, used by rule 1 when present.

- **T3** (Ground): **N/A (v1)**
  - SOP: A facility can make an intersection the default: MRY 3-1.e "When runways 28L/28R are in use for departures, taxi aircraft from the north ramp for an intersection departure of Runway 28L at taxiway L unless a full-length departure is requested by the pilot."
  - YAAT: Full length only (04 non-goal: intersection-departure taxi optimization; 05: §3-9-7 intervals out of scope).
  - Change: When intersection departures are taken up, seed them from SOP defaults like this one, with the §3-1-4.b notification to Local.

- **T4** (Ground): **gap (planned K2)**
  - SOP: Runway by parking side and turn direction: SFO 3-4.b.ii "Aircraft south of Runway 28L – Runway 28L"; "Aircraft north of Runway 28R – Runway 28R"; SFO 3-4.b.i "Right Turns – Runway 01R", "Left Turns – Runway 01L"; SFO 3-4.c sends north-ramp departures around the west end in L28/D01.
  - YAAT: `FacilityRunwayAssigner.AssignDepartureRunway` gives an unconstrained aircraft the nearest departure threshold, which approximates the parking-side rule; turn direction is not read. `KSFO.json` is milestone K2. Captured as S8, S9.
  - Change: `runwayAssignmentPolicy` rules keyed on the SID's first-turn side and the parking side, in `KSFO.json`.

- **T5** (Ground): **gap (captured)**
  - SOP: Name the first turn out of a ramp where the way is ambiguous: SFO 3-2.e "GC must issue an initial turn instruction for taxiway C for the aircraft", example "N451RY, runway 1R taxi via right turn C, Z, B1, A".
  - YAAT: `TAXIAUTO` issues the route; no turn word in the taxi phraseology. Captured as S9.
  - Change: Facility knowledge marks ramp exits that need a turn word; the taxi readback carries it.

- **T6** (Ground): **gap (captured)**
  - SOP: Sequence while taxiing: SFO 3-4.a "Sequence taxiing aircraft to provide for minimal delay and an optimal order for expeditious takeoff clearance by Local Control. Aircraft subject to in-trail restrictions should be alternately sequenced with unrestricted departures." CPS-004 4.8.1 has Ground order strips "Bottom (closest to runway) to Top (farthest from runway)".
  - YAAT: Rule 3 is reactive only; flow sequencing is a v1 non-goal (04). Captured as G11, G12, G13.
  - Change: After v1: a sequencing rule that alternates restricted and unrestricted departures while demand exists.

- **T7** (Ground): **gap (low)**
  - SOP: Send run-ups to the run-up area: SJC 3-1.e "Aircraft requiring a run-up prior to departure, to the extent possible, will be instructed to taxi to the run-up area."
  - YAAT: No run-up area in the Ground brain; a run-up exists only as the brakes-held start of a static-start takeoff (`TakeoffPhase`, `GroundRollProfile`).
  - Change: When GA pistons are soaked at a field with a run-up area, taxi them to it first and take "run-up complete" as the next taxi request.

## Runway crossings and hold-short practice

- **X1** (Both): **gap**
  - SOP: Local owns the taxiways between active runways: OAK 3-1.b.i "Ground control has jurisdiction over all taxiways except for those between active runways"; OAK 4-1.b "LC has jurisdiction of all taxiways between active runways"; SFO 3-1.a.ii; SJC 4-1.c; RNO 3-1.b.ii "LC has control over all runways and taxiways between the parallel runways"; Class D 3-2.b (KCCR) "Ground control has jurisdiction over all taxiways and inactive runways, except between active runways."
  - YAAT: `PositionJurisdiction` gives Local only an aircraft on or along a runway (§3-1-3.a.4) and gives a crossing occupant to Ground; nothing assigns the pavement between two active runways (searched `ControllerAi`). [10](10-facility-knowledge.md) plans `jurisdictionOverrides` for config-dependent splits only. G15 in sfo-video-lessons.md holds the transfer pattern.
  - Change: A generic jurisdiction rule: a taxiway segment between two active runways is Local's; Ground transfers a departure at the first active runway's hold-short and Local issues the crossing and the rest of the route.

- **X2** (Ground): **conflicts (over-coordinates, conservative)**
  - SOP: Inactive runways are Ground's: SFO 3-1.a.i "The inactive runways shall be released to Ground Control"; SFO 3-2.b "Ground Control has jurisdiction over all inactive/closed runways and coordination with Local Control to use those runways is not required." Class D 3-2.b (KCCR) also gives GC "inactive runways".
  - YAAT: `RunwayCrossingRule` asks Local (or, with no Local, applies `RunwayCrossingGate`) for every runway on the route; the active set only picks which end to name (`TaxiRouteProgress.CrossingEnd`). Captured as G17.
  - Change: Skip the Local request and the combined-position gate for a runway outside the active set; still issue an explicit `CROSS` (§3-7-2).

- **X3** (Ground, Local): **gap (planned K1b)**
  - SOP: Approved multiple-runway crossings: OAK 3-3.a "OAK is approved to conduct multiple runway crossings in accordance with JO 7210.3 on RWY 28R/L at Taxiway Bravo, which is separated by less than 1000 feet between runway center lines"; SFO 3-3.b (routes listed; 3-3.b.iii "Multiple runway crossings are not authorized on taxiways H, Q or T"); SJC 3-3.a (B, C, D, J, L, M); RNO 3-4.a "Any crossing point may be used between runways 17L/35R and 17R/35L except for taxiway N";

    MRY 3-2.a (N, L, K).
  - YAAT: One runway per `CROSS`: `RunwayCrossingRule.CrossingSiteFor` pairs a bar only with the same runway's far bar within `FarBarMaxRouteFt`. [04](04-ground-brain.md) gates the §3-7-2.a.3 exception on `multipleRunwayCrossings` knowledge; `KOAK.json` has none yet (K1b). Captured as K10.
  - Change: Add `multipleRunwayCrossings` (28R/28L at B) to `KOAK.json` and let rule 2 clear both runways in one `CROSS` there.

- **X4** (Ground): **covered (planned Phase 4)**
  - SOP: Crossings are coordinated by voice and reported clear: OAK 3-2.a "Intra-facility direct voice coordination may include, but not limited to; active runway crossings"; SFO 3-2.a "Coordinate with LC for the use and/or crossing of an active runway and the West End. Report when runway/West End is clear."
  - YAAT: With Local staffed, one paced `[AI-COORD]` terminal line and `CoordinationTimeout` after 120 s; the coordination bus is Phase 4 of [12](12-milestone-v1-scope.md); the §3-1-3.c completion report is a README open follow-up.

- **X5** (Ground): **covered (priority); gap (the notice)**
  - SOP: Hold the exits clear: OAK 3-1.d.i "GC will yield or hold traffic for aircraft exiting the runway(s)"; OAK 3-1.d.ii "Avoid blocking runway exits and advise LC when ground traffic will hold short of runway exits." Same in SJC, SMF and RNO 3-1.d.
  - YAAT: `GroundRequestQueue` tier 1 puts an aircraft whose tail is still inside a runway first, and give-way physics yields; Ground never tells Local it is holding traffic short of an exit.
  - Change: When Ground holds an aircraft short of a taxiway that is a runway exit, post a bus notice to Local so its exit choice avoids it.

## Departure sequencing, release and hand-off to departure

- **D1** (Local): **gap**
  - SOP: Releases run through the rundown list: CPS-004 1.13.4 "Enter the aircraft in the appropriate list within 3 minutes of departure", "Consider aircraft released when TRACON steadies the flash", "Call the TRACON for release if the TRACON has not steadied the flash within 3 minutes", "Depart IFR aircraft in the order they are run-down unless verbally coordinated".

    SMF 4-1.c, RNO 4-1.c and MRY 4-1.c: "Tower must obtain a release for each IFR or VFR jet departure via the rundown list."
  - YAAT: The STARS rundown exists for human positions (coordination channels, `SimulationEngine.TickCoordinationTimers`, the "Release (Rundown)" command). [05](05-tower-brain.md) CTO gate 1 only reads `Ground.HeldForRelease`; [06](06-approach-center.md) has the Approach brain release "via the HFR rundown". Nothing makes AI Local enter a departure.
  - Change: AI Local enters each IFR and VFR-jet departure in the departure sector's rundown list (with the SOP's freetext, e.g. SJC 4-3.d, RNO 4-3.c) as it nears the runway, treats acknowledgement as the release, and calls for release after 180 s.

- **D2** (Local): **covered (planned K1b, OAK); gap (SJC, SFO files)**
  - SOP: Auto-release with listed exceptions: OAK 4-1.d "Aircraft are automatically released except for the following IFR departures (LC must verbally CFR after using EFSTS)": NIMI and NUEVO DPs, 270° and 315° headings in SFOW, 090° in SFOE and OAKE, runway heading in SFOE. SJC 4-1.h auto-releases the ALMDN, BMRNG, LOUPE, SJC, SPTNS and TECKY DPs; SFO 4-1.c lists its release-required departures.
  - YAAT: [05](05-tower-brain.md) "Facility-knowledge overlay": release rules tighten CTO gate 1; scheduled as K1b with CA2 (README, K1-lite follow-ups). Captured as K16.

- **D3** (Local): **gap**
  - SOP: A release is valid for a short window: CPS-004 1.10.4.3 "TWR must ensure aircraft depart within three (3) minutes of obtaining a release"; Class D 1-6.a.ii "Towers underlying NCT and CCR ATCT must ensure aircraft depart within 2 minutes after obtaining a release"; a timed release is airborne "within a window from 2 minutes prior and 1 minute after the assigned time" (CPS-004 1.10.4.3).
  - YAAT: [05](05-tower-brain.md) names no validity window; `HeldReleaseService` stamps `AircraftGroundOps.ReleasedAtSeconds` (whether anything voids an old release was not checked).
  - Change: A CTO gate: a release older than the facility's window (3 min Class B/C, 2 min NCT Class D) is void and re-requested.

- **D4** (Local): **gap (with CA5)**
  - SOP: A radar hold stops every departure: SJC 4-1.j "When NCT verbally holds departures, SJC must hold all departures regardless of heading or DP."
  - YAAT: No departure-hold state from Approach to Local.
  - Change: A coordination-bus "hold departures" state the CTO gate honours until the next release.

- **D5** (Local): **gap**
  - SOP: Each departure is announced to the radar side: CPS-004 1.11.1 "Rolling calls shall be used when an overlying radar facility is online unless otherwise coordinated, for aircraft that do not require a call for release"; CPS-004 1.12.2 "the Drag and Drop function will be used when a takeoff clearance is issued to the appropriate Departure Control Bay"; OAK 4-1.c "Utilize the Electronic Flight Strip Transfer System (EFSTS) as notification for each departure."
  - YAAT: The AI moves no strip and makes no rolling call.
  - Change: With a radar position staffed by a human, AI Local moves the strip to the departure bay (or posts a rolling-call line) when it issues `CTO`.

- **D6** (Local): **covered (timing); gap (turn condition)**
  - SOP: Transfer early, but only once turned: CPS-004 1.10.2 "TWR shall instruct departing aircraft to contact departure as soon as practical"; OAK 4-1.e "LC must ensure all IFR departures assigned a 315° heading, or the NIMI DP are established on the route prior to frequency change"; SFO 4-5.a (simultaneous departures) "LC shall ensure aircraft turn onto their assigned heading or toward their assigned RNAV fix prior to transfer of communications."
  - YAAT: [05](05-tower-brain.md) "Frequency changes": `CT` about 1/2 mile past the runway end (§3-9-3.b.1), with no turn condition. Captured as T7.
  - Change: The `CT` rule waits for the turn toward the assigned heading or first fix where a facility rule (OAK 4-1.e, SFO 4-5.a) applies.

- **D7** (Local): **covered**
  - SOP: Departure order follows the line: CPS-004 4.8.1 (strips closest to the runway at the bottom) and CPS-004 1.13.4 "Depart IFR aircraft in the order they are run-down unless verbally coordinated".
  - YAAT: TOWER-01: takeoff clearances first-come-first-served ([12](12-milestone-v1-scope.md)).

- **D8** (Local): **gap**
  - SOP: Close parallels are dependent: SFO 4-5.b.i "SFO parallels are spaced by 750 feet so a 1000 foot stagger shall be utilized when applying these procedures"; SFO 4-5.c "simultaneous departures shall be spaced by 1 mile separation" when a conventional DP is involved; OAK 3-3.a gives 28L/28R "less than 1000 feet between runway center lines"; OAK 4-1.f "During SFOE and OAKE operations runway 12/10 are considered the same runway for jet departures."
  - YAAT: [05](05-tower-brain.md) never mentions parallel runways and "treats runways independently" for its intersecting/converging non-goal; OAK's 10/12 quirk is in its overlay. Captured as T2, K4.
  - Change: Treat parallels closer than 2,500 ft as one runway in the CTO gates (§5-8-3, §3-9-6 wake) unless a facility rule such as SFO 4-5.b relaxes it.

- **D9** (Both): **covered (vacuous in v1)**
  - SOP: Off-advertised runways are coordinated: OAK 4-3.b "LC must coordinate when using any runway other than the designated active runway"; SFO 4-1.b.i verbally coordinates "All departures from a non-advertised runway" with NCT; MRY 3-1.c.i has GC coordinate it with LC.
  - YAAT: One facility runway-in-use; the §3-1-4.a notification is vacuous in v1 (04 non-goals).

- **D10** (Local): **conflicts (VFR jets); gap (radar ID, handoff, instructions)**
  - SOP: VFR departures differ from IFR: CPS-004 1.13.2 "the rundown list is used for all IFR departures and all VFR jet departures"; OAK 4-1.a.ii "LC radar identifies all VFR departures and advises them of radar contact. LC makes handoffs for VFR departures to NCT" (SJC, SMF and MRY 4-1.a.ii for non-jets; RNO 4-1.b.ii NOTE "Reno ATCT does not advise aircraft of 'radar contact.'"); flight-following VFR departures get SOP instructions by direction (OAK 4-6, SJC 4-6, SFO 4-4.f).
  - YAAT: [05](05-tower-brain.md) "VFR departures": "Same as IFR minus release gating."
  - Change: Release-gate VFR jets like IFR; issue the SOP VFR departure instruction with `CTO`; radar-identify and hand off flight-following VFR departures.

- **D11** (Local): **covered (planned K1b)**
  - SOP: Local needs the departure sector to transfer to: OAK 2-2 tables give a "DEP SECTOR" (Richmond, Sutro, Grove) per configuration, route and aircraft class.
  - YAAT: `departureTables` (with `departureSector`) is in the [10](10-facility-knowledge.md) schema, scheduled for K1b.

## Arrival exit and taxi-in

- **A1** (Local): **gap**
  - SOP: Local gives exits and the instructions that must be complied with before the switch: SFO 4-4.g "Issue taxi instructions to aircraft exiting the runways when compliance will be required prior to changing that aircraft to Ground Control frequency. Inform Ground Control when an aircraft is instructed to turn onto a taxiway that is Ground Control's jurisdiction"; RNO 4-1.d "LC has authority to issue instructions to join any active taxiway for aircraft exiting the runway";

    SJC 3-1.d.ii gives LC the right of way to continue onto taxiway Y (east) and W (west) unless coordinated.
  - YAAT: [05](05-tower-brain.md) "Frequency changes": arrival clear of the runway, `CT` ground, except the §3-10-9.b.2 case where Local retains it (04 rule 4); no exit assignment. Captured as T8, T9.
  - Change: Local assigns the exit and, where the exit joins a parallel taxiway, the join or hold-short, then posts a bus notice to Ground before `CT`.

- **A2** (Ground): **conflicts**
  - SOP: Inbounds are taxied to the ramp, not the gate: SFO 3-5.e "All inbound traffic shall be instructed to 'taxi to the ramp.' Specific instruction shall be given when operationally necessary"; SMF 3-3.b and SFO 3-5.f keep control instructions out of the non-movement area.
  - YAAT: `AnswerTaxiInRule` issues `TAXIAUTO @<spot>` to the parking the pilot named, route and all. Lesson L4 (route starts and ends on the movement area) is open.
  - Change: Phrase the answer "taxi to the ramp (via spot N)" when the route ends in a non-movement ramp, and keep `TAXIAUTO @spot` as the pilot's own route past the ramp entry.

- **A3** (Ground): **gap (captured)**
  - SOP: Ramp entry spots: SFO 3-5.h "Aircraft entering the A or G ramps shall be advised to enter via spots 1 or 11", with ADG exceptions; SFO Ramp 1-6.f "YOUR GATE IS STILL OCCUPIED, PROCEED TO <LOCATION> AND HOLD".
  - YAAT: `AnswerTaxiInRule` re-picks the parking when the spot was taken meanwhile; no entry spot or holding location. Captured as S5, S6, G10.
  - Change: Entry spots and holding spots per ramp in `KSFO.json`; Ground names the spot in A2's phrase.

- **A4** (Local): **covered**
  - SOP: The tower need not accept arrival handoffs first: OAK 4-1.a.iii "NCT shall make radar handoffs of IFR arrivals and VFR arrivals/overflights to LC. LC need not accept the handoff before NCT transfers communications"; SFO 4-4.b.ii "NCT shall not make radar handoffs for IFR arrivals to LC".
  - YAAT: `HandoffUnacceptedRule` watches radar roles only, so an unaccepted handoff to Local files nothing.

- **A5** (Local): **covered (planned K1b, OAK); gap (the notice to Approach; SJC/SMF/RNO/MRY files)**
  - SOP: Missed approaches follow a facility table and are coordinated: OAK 4-4.d (runway 30 "RWY 2,000", 28 "315° 3,000"); OAK 4-4.c "Coordinate missed approaches with Richmond in SFOW/SFOE and Grove in OAKE"; MRY 4-4.a "Issue heading 330, maintain 3,000 for all unplanned missed approaches"; MRY 4-4.c "Verbally notify NCT immediately when an unplanned missed approach/go-around occur";

    Class D 1-6.b.iv "Towers underlying NCT must advise the overlying sector of 'missed approach' or 'go around.'" SJC 4-4.c, SMF 4-4.d and RNO 4-4.d have their own tables.
  - YAAT: [05](05-tower-brain.md) GA rule with a generic instruction; the overlay replaces it with the facility table and names the sector (`missedApproachTables`, K1b). Captured as K14 for SFO.
  - Change: After a `GA`, AI Local posts "missed approach (callsign)" to the radar position on the bus, whoever staffs it.

## Phraseology the SOPs prescribe

- **PH1** (Ground): **gap (captured)**
  - SOP: Push words by surface: "push back onto taxiway Alpha approved", "push back your discretion, hold short of taxiway Alpha", "push back your discretion, spot 5A" (SFO 3-5.a–c); "push back your discretion" (SMF 3-3.a, SFO 3-5.d); "PUSH BACK ONTO TAXIWAY ALPHA APPROVED" (MRY 3-1.d).
  - YAAT: One `PUSH` form; no discretion form in `src/Yaat.Sim` (searched). L3 and G6 open (YAAT-1240).
  - Change: See P1 and P2; the pilot readback must say the same words.

- **PH2** (Ground): **conflicts**
  - SOP: Inbound: "taxi to the ramp" (SFO 3-5.e).
  - YAAT: Taxi to the named parking.
  - Change: See A2.

- **PH3** (Ground): **gap (captured)**
  - SOP: Gate hold: "GATEHOLD PROCEDURES ARE IN EFFECT. CONTACT (position name) ON (frequency) WHEN READY FOR ENGINE START OR PUSHBACK" (SFO 6-1.f); release to Ground with "(Callsign), MONITOR GROUND ON 121.800" (SFO 6-1.l.ii); Clearance Delivery's "READBACK CORRECT, CONTACT GROUND ON (frequency) WHEN READY FOR PUSHBACK" (SFO 2-1.j).
  - YAAT: No gate hold (P4).
  - Change: Comes with P4.

- **PH4** (Ground): **covered (RADIO-10 built; `HandToLocalRule` still issues `CT`)**
  - SOP: Ground may switch a departure with "monitor": SFO 3-2.d "After a correct readback, instruct the aircraft to monitor or contact LC as appropriate."
  - YAAT: `HandToLocalRule` issues `CT`; `MON` as a ground-only transfer with no check-in is RADIO-10 in [11](11-radio-model.md).

- **PH5** (Both): **gap (captured, K2)**
  - SOP: West end coordination words: "ONCE AROUND THE WEST END / TWICE AROUND THE WEST END", "WEST OF THE RIGHT BEHIND <CALLSIGN 1>", "WEST END TO GROUND" (SFO 3-1.a.vi) and "WEST END TO LOCAL" (SFO 4-2.a.vi).
  - YAAT: No west end concept. Captured as S10.
  - Change: Bus vocabulary for a surface handed between GC and LC, modelled on these phrases.

- **PH6** (Ground): **gap (low)**
  - SOP: Density altitude: RNO 3-1.e "Advise departing general aviation aircraft to 'check density altitude' when issuing the temperature if the temperature is 23.7°C/75°F or above."
  - YAAT: Not issued.
  - Change: Append "check density altitude" to a GA departure's taxi clearance at RNO when the temperature is at or above 23.7 °C.

- **PH7** (no brain): **N/A**
  - SOP: Clearance-delivery forms: "CLEARED TO (airport) AIRPORT, VIA TURN LEFT/RIGHT (heading) / FLY RUNWAY HEADING, RADAR VECTORS (first fix/airway)" (OAK, SJC, SMF 2-1.c); SFO 2-3.c "CLEARED OUT OF SAN FRANCISCO BRAVO AIRSPACE, MAINTAIN VFR AT OR BELOW 2,000 WHILE IN BRAVO AIRSPACE".
  - YAAT: No AI Clearance Delivery: `AiPositionResolver` skips `_DEL` unless overridden.

- **PH8** (Local): **N/A (v1)**
  - SOP: Opposite-direction traffic: "<CALLSIGN>, opposite direction traffic, <DISTANCE>, <TYPE AIRCRAFT>" (MRY 4-5.c).
  - YAAT: Opposite-direction operations are a v1 non-goal (05).

## Frequency use and position splits

- **F1** (Both): **covered**
  - SOP: Each SOP's positions table fixes callsigns, radio names and frequencies, e.g. OAK 1-5 "Ground Control OAK_GND Oakland Ground 121.750", and SMF 1-5's radio name differs from the field's: "Ground Control SMF_GND Capitol Ground 121.700".
  - YAAT: `AiPositionConfig` takes the radio name and frequency from the ARTCC configuration, not from a hand-kept table.

- **F2** (Both): **conflicts (a soak simplification)**
  - SOP: An unmanned tower falls to approach: CPS-004 1.4.1 "When a TWR position is unmanned, the overlying approach sector will assume tower management responsibility."
  - YAAT: `PositionJurisdiction` lets an unstaffed cab fall through to the radar track owner, but `RunwayCrossingRule` makes Ground a combined position that clears crossings itself whenever nobody holds Local (`CabStaffing.LocalIsStaffed`).
  - Change: When an approach position (AI or human) is staffed and Local is not, route the crossing request to it; keep Ground-as-combined as an explicit harness mode for `--positions GC`.

- **F3** (Both): **gap (tracked)**
  - SOP: Split ground by area: SFO 2-1.i assigns GC1 "Gates D9-G14, Signature Aviation, UAL Maintenance Operations Center, the superway, and all cargo aircraft" and GC2 "Gates A1-D8"; SFO 7-1.b "Ground control must not be split in configurations other than 28/01"; SFO 4-4.h has Local send arrivals parking in GC2's area that exit the 28s west of D to GC1.
  - YAAT: One Ground per airport; same-type positions need a runway or area predicate before multi-position staffing (README, CA0a follow-ups; [11](11-radio-model.md) scopes them out). Captured as S20.
  - Change: An area predicate per Ground position from facility knowledge, read by `PilotContactRoster` and by Local's `CT`.

- **F4** (no brain): **N/A (v1)**
  - SOP: Event-only positions: SFO 1-6 lists Gate Hold, Ground Control 2 and Local Assist with "* Indicates event only position".
  - YAAT: Not modelled.

- **F5** (Both): **N/A**
  - SOP: Wrong-frequency calls: CPS-004 4.5 "Aircraft that initiate communications with the wrong frequency may be issued the appropriate frequency for the pilot's requested function".
  - YAAT: Sim pilots call the responsible position through `PilotContactRoster`, so a wrong-frequency call does not arise.

- **F6** (no brain): **N/A (v1)**
  - SOP: ATIS duties: CPS-004 1.8.2 lets a Ground without a Tower above run the ATIS; SFO 2-1.h issues a new D-ATIS when gate hold starts.
  - YAAT: ATIS management is a v1 non-goal (05).

## Airport-specific rules: OAK

- **O1** (Both): **covered**
  - SOP: Runway selection: OAK 4-2.a "When the wind is reported as less than 10kts, use the runway 30/28 configuration"; 4-2.b most nearly aligned at 10 kt or more; 4-2.c "When SFO ATCT is in SFOE configuration, OAK shall use the runway 12/10 configuration."
  - YAAT: `KOAK.json` `runwaySelection` (`calmWindBelowKt` 10, the KSFO SFOE coupling) through `FacilityRunwaySelector`, behind `RunwayUsabilityGate`.

- **O2** (Ground): **covered**
  - SOP: Runway assignment: OAK 3-4.a keeps turbojets and turbofans, turboprops over 17,000 lb and four-engine pistons off 28L/28R.
  - YAAT: `KOAK.json` `runwayAssignmentPolicy` (three Exclude rules).

- **O3** (Ground): **gap (planned K1b)**
  - SOP: Multiple crossings at B (OAK 3-3.a).
  - YAAT: See X3.
  - Change: See X3.

- **O4** (Local): **covered (planned K1b)**
  - SOP: Release exceptions (OAK 4-1.d).
  - YAAT: See D2.

- **O5** (Local): **gap**
  - SOP: 315° and NIMI departures established before the switch (OAK 4-1.e).
  - YAAT: See D6.
  - Change: See D6.

- **O6** (Local): **covered (planned K1b)**
  - SOP: Same-runway quirk: OAK 4-1.f "During SFOE and OAKE operations runway 12/10 are considered the same runway for jet departures."
  - YAAT: [05](05-tower-brain.md) overlay names it (`sameRunwayQuirks`).

- **O7** (Local (mostly Approach)): **covered (planned)**
  - SOP: Reduced final spacing: OAK 4-1.g "The use of two and one half (2.5) NM separation between successive runway 30 arrivals is authorized, provided both aircraft are established on the final approach course and are within 10NM of runway 30."
  - YAAT: [05](05-tower-brain.md) overlay names it (`separationAuthorizations`); spacing on final is Approach's work (CA5).

- **O8** (Local): **gap (with CA5)**
  - SOP: Converging arrivals: OAK 4-3.c "Notify NCT if unable to provide tower-applied visual separation between 30 and 28 arrivals."
  - YAAT: No such notice; converging operations are a v1 non-goal (05).
  - Change: A bus notice to Approach when 30 and 28 arrivals are both inside the tower's area and visual separation is not applied.

- **O9** (Local): **N/A (v1)**
  - SOP: Pattern work: OAK 4-1.h "During West Plan, runway 28L is the preferred closed pattern runway. The pattern altitude for 28L is 600 feet"; 4-1.h.i.1 restricts the 28L pattern north of runway 30; 4-3.d coordinates runway 30 pattern use with NCT.
  - YAAT: Pattern management is a v1 non-goal (05), CA7.
  - Change: Seed CA7's `patternPreferences` from 4-1.h.

- **O10** (Local): **covered (planned K1b)**
  - SOP: Missed approaches (OAK 4-4.c, 4-4.d).
  - YAAT: See A5.

- **O11** (Ground): **gap (captured)**
  - SOP: The SOP is silent on taxi routes; the coaching sessions supply them: L7 (transfer once sequenced, on W east of U), L8 (taxi-in from 30 via W, V, T), L9 (separate lanes).
  - YAAT: Open lessons in [coaching/ground-lessons.md](coaching/ground-lessons.md); `HandToLocalRule` transfers 1,200 ft short of the bar (`HandoffDistanceFt`).

- **O12** (no brain): **N/A**
  - SOP: Noise abatement is optional: OAK 2-4.a "Noise abatement procedures are not required to be applied"; CPS-004 1.2.1 applies no real-world restriction unless the facility SOP includes it.
  - YAAT: Not modelled.

## Airport-specific rules: SFO

Most SFO rules are already rows in the two SFO lesson docs; this table adds only what those leave out or what bears on the generic findings above.

- **S-1** (Both): **conflicts (at SFO, once K2 lands)**
  - SOP: Runway use waiver: SFO 1-5.a "Tower may operate on runways 28R/L and 01R/L with up to a 25-knot crosswind component on DRY runways, and up to a 10-knot tailwind component on runways 'not clear or not dry'. This waiver must NOT be used for runways 10/19"; 1-5.b runways 01 departure-only under it.
  - YAAT: `RunwayUsabilityGate` prunes departure runways over 10 kt dry and 5 kt wet tailwind; a crosswind gate is a K1-lite follow-up (README).
  - Change: `KSFO.json` carries the waiver limits, which override the generic wet-tailwind limit for 28/01 only.

- **S-2** (Both): **gap (K2)**
  - SOP: Preferential runway table: SFO 1-8 orders configurations by preference, day and night (daytime West Plan "28/01" first).
  - YAAT: No `KSFO.json`; the K1 schema has `windAlignedCandidates` and a calm configuration but no preference order.
  - Change: A preference-ordered candidate list in `runwaySelection`.

- **S-3** (Both): **gap (planned K2)**
  - SOP: Config-dependent GC/LC surfaces: SFO 3-1.a.iii–vi and 4-2.a (taxiways east of A1 when departing 01 or 19, south of M2 when landing 01 or departing 19, the West End).
  - YAAT: `jurisdictionOverrides` is in the [10](10-facility-knowledge.md) schema; captured as S10.
  - Change: Build it on X1's generic rule.

- **S-4** (Ground): **gap (K2)**
  - SOP: Hold-shorts the SOP requires: SFO 3-2.d (FBO aircraft eastbound on C in 28/01 "hold short of taxiway E"); SFO 3-2.f "When runways 01 are used for landing, ensure that all aircraft taxiing to Runway 01R are instructed to hold short of Mike 1."
  - YAAT: Not in the Ground brain; S9 covers 3-2.d.
  - Change: Facility "mandatory hold-short" entries per configuration, appended by rule 1 to the taxi clearance.

- **S-5** (Both): **gap (captured)**
  - SOP: Holding between runways closes the runway behind (SFO 4-8.d); runway and taxiway restrictions (SFO 4-8.a–c).
  - YAAT: Captured as K11, K12.

- **S-6** (Local): **covered (conservative)**
  - SOP: Night LUAW only at listed intersections, one aircraft per runway (SFO 4-4.j.i–ii); SFO "can be assumed" to have full safety logic (4-4.j).
  - YAAT: v1 LUAW is full-length, never behind another LUAW, and declines the full-core-alert relief (05).

- **S-7** (Local): **gap (captured)**
  - SOP: Simultaneous runway 10 departures: SFO 4-5.d (10L "Issue a heading of 085°", "Aircraft cannot be a super, heavy, A321, B717, or B38M"; 10R "Issue runway heading").
  - YAAT: Captured as K15.

- **S-8** (Local): **gap (captured)**
  - SOP: No S-turns or 360s on final: SFO 4-4.i.
  - YAAT: Captured as K17.

- **S-9** (no brain): **N/A**
  - SOP: Gate assignment by Ramp Control at about 30 NM (SFO Ramp 1-7.d).
  - YAAT: `ArrivalParkingPicker` lets the pilot name a spot.

## Top gaps worth plan items

Ranked by how much of the gate-to-gate loop they touch and how many ZOA towers share them.

1. **Local owns the taxiways between active runways (X1).** Every ZOA tower SOP says it, and YAAT's jurisdiction has no such rule; it decides who clears a crossing between parallels and where Ground transfers a departure (G15). Add a generic between-active-runways rule to `PositionJurisdiction` and a matching Ground transfer point.
2. **AI Local releases through the rundown list (D1, D3, D4).** Every Class C tower obtains IFR and VFR-jet releases this way, with a 3-minute call-for-release, run-down order and a 2–3-minute validity. Without it an AI Local cannot work beside a human NorCal on CRC, and CA5 has nothing to answer.
3. **Close parallels as one runway for departures (D8).** OAK 28L/28R, SFO 1L/1R and 28L/28R, and the SJC, SMF and RNO pairs are under 2,500 ft apart; [05](05-tower-brain.md) treats runways independently, which is a separation-gate hole for CA2.
4. **VFR departures (D10).** VFR jets need a release, and VFR departures need the SOP instruction, radar identification and a handoff; [05](05-tower-brain.md) currently says the opposite for the release.
5. **Non-movement area discipline (P1, A2, P3).** "Push back your discretion" with advisories, "taxi to the ramp", and SFO's ramp-owned pushes; today the Ground brain holds ramp pushes and taxis arrivals to the gate. Needs the pilot-side alley wait and the readback forms (YAAT-1240).
6. **Local assigns exits and tells Ground; Ground tells Local when it blocks an exit (A1, X5).** Both halves are bus messages Phase 4 can carry.
7. **Crossings of inactive runways without coordination (X2).** A small change to `RunwayCrossingRule` that removes needless Local requests and `CoordinationTimeout`s.
8. **Transfer to departure only once turned, where the facility says so (D6).**
9. **Schedule K1b's OAK content (X3, D2, D11, A5, O6).** Multiple crossings at B, release exceptions, departure sectors, the missed-approach table and the 10/12 quirk are all planned but not yet in `KOAK.json`.
10. **Departure flow: gate hold and Ground sequencing (P4, T6).** Already captured as G9, G11–G13; after v1.
11. **Runway knowledge for SJC, SMF, RNO and MRY (T2 and the 4-2 calm-wind rules).** SJC's calm wind follows the other Bay Area airports (SJC 4-2.a), SMF's calm runways are 17L/17R (SMF 4-2.a), RNO's is RNOS with no tailwind over 10 kt (RNO 4-2.a), and SJC's terminal side departs 30L at B; small JSON files, low urgency until those fields are soaked.
12. **Combined Ground versus CPS-004 1.4.1 (F2).** Low: keep it as a harness mode, but route crossings to a staffed approach position when one exists.
