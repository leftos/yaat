# Local lessons from the SFO Local familiarization video

The tower (Local Control) technique taught in ZOA's "SFO LCL Fam Video Draft 1" (YouTube `OyADVdJ2aGk`, 1:48:00, posted 2025-04-11 by the ZOA EC), written as rules the controller AI's Tower brain and solo coaching can adopt. Tower-side companion of [`sfo-video-lessons.md`](sfo-video-lessons.md), which holds the Ground lessons from the same author's SFO Ground video.

The same video was studied for sim test coverage in [`../../sfo-local-technique-tests.md`](../../sfo-local-technique-tests.md); rows here cite that doc's ids as "tests B4", the Ground lessons' ids as "G15" or "S12", and do not repeat its probe measurements or command forms.

## Sources and how each lesson was checked

- **Video**: paraphrased, with the timestamp where the point is made (`h:mm:ss`, link with `&t=<seconds>`). The author says the numbers are rough estimates for a standard airliner and that heavies differ.
- **Transcript**: YouTube's automatic captions, which mishear fix names, taxiways, facilities and callsigns (see [Caption corrections](#caption-corrections)). The timestamped transcript, the caption file, the SOP text and the probe sources are kept out of the repo in `G:\My Drive\Private Config\yaat\sfo-lcl-video\`.
- **SFO ATCT SOP v1.11**, Section 4 (Local Control, 4-1 to 4-8) and Section 5 (Local Assist), with the Section 3 crossing and departure-route paragraphs the video leans on; ZOA reference library ("For Simulation Use Only"). Cited as "SOP 4-5.b".
- **CIFP** (`tests/Yaat.Sim.Tests/TestData/FAACIFP18.gz`) for SID first legs, fixes, FAF altitudes and missed approaches; layout facts come from `sfo.geojson` through the tests doc.
- **7110.65 / AIM** (`.claude/reference/faa/`), cited by paragraph in the Order's lettering (5-8-2.d, not item 4).
- **Review**: every row was checked by `aviation-sim-expert` against all of the above (timestamp, paraphrase, SOP citation, 7110.65/AIM), and its findings are folded in.

**Precedence**: the SOP outranks the video, and 7110.65 outranks both for a rule. Where the video differs from either, the lesson states the correct rule and the Check column says so; [Where the video is wrong or differs](#where-the-video-is-wrong-or-differs) lists every case.

**Check** is one of:
- **SOP** — the SOP states the rule (cited by paragraph).
- **SOP differs** — the SOP says otherwise; the lesson is written to the SOP.
- **Video** — technique the SOP does not address and 7110.65 does not forbid.
- **7110** — a generic rule 7110.65 or the AIM states (cited by paragraph).

**Target** is one of: a TowerBrain rule in [`../05-tower-brain.md`](../05-tower-brain.md); an entry in a future `src/Yaat.Sim/Data/FacilityOps/KSFO.json` ([`../10-facility-knowledge.md`](../10-facility-knowledge.md)); the GC–LC coordination bus ([`../02-positions-and-handoffs.md`](../02-positions-and-handoffs.md)); solo coaching (a note or finding for a tower student); or scenario data.

## Generic Tower rules

Rules a Tower brain applies at any airport; SFO is where the video shows them.

| # | Lesson | Video | Check | Target | Relation |
|---|---|---|---|---|---|
| T1 | Intersecting-runway cut-offs: a departure crossing an arrival runway is cleared from LUAW no later than the arrival at 1.5 NM and from the hold short no later than 2.5 NM; send the arrival around if the departure has not reached the first downfield marker by the arrival's 1 NM. Move each cut-off one marker out for a CWT A/B departure. | 0:09:33–0:12:40 | Video; 7110 §3-10-4.a.1, §3-9-5 | TowerBrain CTO and GA gates (§3-10-4 is a v1 non-goal today) | tests B4; K1 |
| T2 | Parallel departures under 2,500 ft apart: tower-applied visual from liftoff to 1 NM (one aircraft kept on frequency), or both on RNAV SIDs with a 1,000 ft release stagger and at least 15° divergence, or 1 NM and 15°. None of these when wake separation is required; then the §3-9-6.f intervals hold. | 0:02:45–0:05:53 | 7110 §5-8-3.a, §5-8-3.c.2, §7-2-1.a.1(a)/(e), §3-9-6.f (the video's 10° is wrong here) | TowerBrain CTO gates; solo coaching (no evaluator rule for parallel-runway divergence today) | tests B1; K4 |
| T3 | "RNAV to (fix)" is required only for simultaneous parallel RNAV departures; drop it once departures are staggered or in trail. | 0:08:31 | 7110 §5-8-2.d | TowerBrain CTO phraseology | tests B2 |
| T4 | Every CTO to a runway that intersects an active arrival runway carries traffic for the intersecting runway; the runway precedes "cleared for takeoff". | 0:19:39 | 7110 §3-9-8.a, §3-9-10.a | TowerBrain CTO phraseology | tests B3 |
| T5 | Time a needed transmission so it ends at the gap; build its length only from pertinent content (wind, intersecting-runway traffic, RNAV-to, wake cautionary), never pad it. | 0:19:39–0:21:15 | Video for the timing; 7110 §2-4-5 forbids the padding the video suggests | TowerBrain transmission scheduler | tests D6, B3 |
| T6 | Transmission priority: launch, load, cross, clear. While committed to a lander on the east-west runway work east-west moves (its crossings); once the north-south departures roll, work north-south moves. | 0:28:42–0:31:51, 0:58:42, 1:46:16 | Video; consistent with §2-1-2 | TowerBrain per-tick action priority; solo coaching (priority coaching) | tests D7; G2 |
| T7 | Transfer a departure about 0.5 NM past the runway end, after it has turned toward its assigned heading or first fix; under tower-applied visual keep one of the pair until 1 NM exists; transfer the one turning toward the busier sector first. | 0:22:55–0:25:30 | 7110 §3-9-3.b.1, §7-2-1.a.1(a); SOP 4-5.a; Video for the order (the video's radar-ID reason is the wrong paragraph) | TowerBrain CT rule (already §3-9-3.b.1); solo coaching | tests B7; K6 |
| T8 | Say nothing to a lander until it is at taxi speed (about 30–40 kt ground speed); a nearer exit it must take before then goes with the landing clearance as "if able". | 0:16:51–0:18:36, 0:33:23 | 7110 §3-10-9.a NOTE; AIM 2-1-6.b.2 | TowerBrain exit rule; solo coaching (40-kt coaching) | tests A2, A3 |
| T9 | Always assign the exit and the hold short of the next parallel, and get the hold-short readback. | 0:15:19 | 7110 §3-10-9.a/d, §2-4-3.b; Video for "always" | TowerBrain exit rule | tests A1; G14 |
| T10 | An exiting or crossing aircraft is clear of the runway at the edge line only while moving with nothing to stop it before the hold marking; a stacked or stopped aircraft must have its tail past the marking. | 0:41:50–0:43:53, 0:57:08 | 7110 (P/CG via AIM 4-3-21.b) | TowerBrain CTO/CLAND gates (`RunwayOccupancy` already applies the rule) | tests A5, A6 |
| T11 | When crossing the first of a stacked pair, give it a route clear of the crossover and a hold short on the parallel, then "contact ground", so the second can follow it clear. A flush (every holder crossed at once) goes only when every crosser will be past the far hold marking before the next arrival crosses the threshold, and Ground is told first. | 0:57:40–0:58:12, 1:13:24 | Video; 7110 §3-7-2.a, §3-7-2.g.2(a); SOP 4-4.c | TowerBrain crossing rules; coordination bus | tests A7, A8; G2, G16 |
| T12 | A departure in position that will not make the gap is taxied off the runway on a bailout taxiway before the arrival's cut-off, in place of a go-around; Ground is told. | 0:39:43–0:40:15, 1:16:55 | Video; 7110 §3-8-1, §3-9-4 ("TAXI OFF THE RUNWAY"); SOP 4-4.g | TowerBrain LUAW and GA rules; coordination bus | tests A10; K9 |
| T13 | Line up only for traffic, never to wait for a release or a flow time; no more than about 90 s in position without further instructions. Hold a timed departure at the hold short until its window is open. | 1:45:46 | 7110 §3-9-4.a and NOTE (the video's LUAW-for-timing is wrong) | TowerBrain LUAW rule | tests B13; G21 |
| T14 | Cancel a takeoff clearance once rolling only for safety, never for a flow time. | 1:29:32 | 7110 §3-9-11 and NOTE | TowerBrain GA/CTOC rule (already) | tests B11 |
| T15 | Intersection departures: name the intersection in the clearance, apply the §3-9-7 intervals behind CWT A–D, and accept the pilot's request for full length. | 0:43:53–0:44:56 | 7110 §3-9-7.a, §3-9-10.b, §3-9-4.m; AIM 4-3-10.a/b | TowerBrain CTO/LUAW rules (a v1 non-goal today) | tests B6, B14; S9 |
| T16 | A go-around from an instrument approach flies the published missed unless separation needs the facility's alternatives; one from a visual approach always gets a heading and altitude. Coordinate route and altitude with the radar sector. | 0:45:28–0:47:05 | 7110 §4-8-9.a, §7-4-1.a; SOP 4-6.a/b | TowerBrain GA rule plus the facility table (K14) | tests C3 |
| T17 | Successive departures on one route: release the next when the leader is 1 NM from the field for 3 NM in trail, 2 NM for 5 NM; correct for the wind on the upwind and after the turn. | 1:13:55 | Video; 7110 §5-5-4.a | TowerBrain CTO gates | tests B9 |
| T18 | Pair departures by CWT: no wake interval when the heavier aircraft follows; look up both letters before pairing. | 1:00:48–1:03:57 | 7110 §3-9-6.f, §5-5-4.g TBL 5-5-1 | TowerBrain wake gate (already) | tests D9; G13 |
| T19 | Amend a SID at the runway only with time for the crew to reprogram, with "hold short of runway (n)" or "hold in position" appended; never a heavy's SID or runway. | 1:11:17–1:11:51, 1:17:25 | 7110 §3-9-4.k; Video for the heavy | TowerBrain; solo coaching | tests B8; S13 |
| T20 | A track not lined up for its runway is a wrong-surface case: tell the pilot, then verify or send it around; never clear it to land for a runway it is not lined up with without saying so. | 0:14:48–0:15:19 | 7110 §3-10-5.d | TowerBrain CLAND gate | tests C2 |
| T21 | VFR in Class B against turbojets or aircraft over 19,000 lb: 1.5 NM, 500 ft, or visual separation; behind a heavy only pilot-applied visual ("traffic in sight", "maintain visual separation") with the wake cautionary. | 0:49:42–0:50:46 | 7110 §7-9-4.b, §7-2-1.a.1(e), §7-2-1.a.2 | TowerBrain VFR rules (absent today); solo coaching | tests D4 |
| T22 | Re-identify a VFR coming from a non-radar tower in one transmission: ident, the Class B clearance, its restrictions, "radar contact (position)", "say altitude"; the pilot replies with the readback and its altitude. | 0:52:52–0:54:57 | 7110 §5-3-3.a, §5-3-6, §5-3-7.a, §5-2-15.b, §7-9-2.a (the video's "cleared into" and "verify altitude" are non-standard) | TowerBrain VFR rules | tests D3 |
| T23 | A VFR leaving the Bravo: "leaving (name) Bravo airspace, radar service terminated, (code), contact (facility) (frequency)". | 0:51:48–0:52:52 | 7110 §7-9-2.d, §5-1-9.a | TowerBrain VFR rules | tests D2 |
| T24 | Exit a lander onto an intersecting runway only with that runway protected (no departure rolling or in position on it), with taxi instructions off it, and with Ground told; it is not a default tool. | 1:15:51 | 7110 §3-10-9.a/b.2, §3-9-8.b; AIM 4-3-21.a; SOP 4-4.g | TowerBrain exit rule; coordination bus | tests A9; S12 |

## SFO facility knowledge (KSFO.json candidates)

| # | Lesson | Video | Check | Target | Relation |
|---|---|---|---|---|---|
| K1 | 1s departures against 28 arrivals: the markers are M and G. The departure must have passed M before the arrival's 1 NM and G before its 0.5 NM; CTO no later than the arrival at 1.5 NM from LUAW, 2.5 NM from the hold short. | 0:09:33–0:12:40 | Video | KSFO.json; TowerBrain CTO gate (T1) | tests B4 |
| K2 | 28 departures: in position by the arrival's 3 NM, rolling by 2 NM; a 5 NM gap fits any one operation. | 0:28:09–0:28:42 | Video; 7110 §3-10-3.a.2 | KSFO.json; TowerBrain CTO gate | tests B5 |
| K3 | 10s departures against 19L arrivals: cut-off 2.5 NM. | 1:21:28–1:22:38 | Video | KSFO.json; TowerBrain CTO gate | tests B10 |
| K4 | 1L/1R are 750 ft apart: RNAV release stagger 1,000 ft (not with wake required); IMC 1R first, 1L when 1R passes G; night (NIITE) 1L SSTIK first, 1R at G; tower-applied visual until 1 NM. | 0:02:45–0:08:31 | SOP 4-5.b–c for the stagger and tower visual; Video for the IMC/night order and G | KSFO.json; TowerBrain CTO gate (T2) | tests B1 |
| K5 | First fixes off the 1s: TRUKN2 TYDYE (right), NIITE4 MDBAY (right), SSTIK5 SSTIK (left), SEGUL1 SEPDY (left); SSTIK–MDBAY 2.79 NM. WESLA5, GNNRR3 and SNTNA2 are 28-only. | 0:06:57–0:07:59 | CIFP (the catalogue's 1s WESLA/GNNRR is wrong) | KSFO.json (SID pairing for T2, T3) | tests B1 |
| K6 | Transfer the 1L (left-turn) departure first; the facility name is "NorCal Departure". | 0:23:56–0:25:30 | Video; 7110 §2-1-17.b.1 | KSFO.json; TowerBrain CT rule (T7) | tests B7 |
| K7 | 28R at E: assignable per SOP 3-4.c.iv/v; it may launch with 1L and 1R together when 28R is clear and no §3-9-7 interval runs, and only for a type that accepts the remaining length. | 0:43:53–0:44:56 | SOP 3-4.c.iv/v; 7110 §3-9-7.a; AIM 4-3-10.b | KSFO.json; TowerBrain CTO gate (T15) | tests B6; S9 |
| K8 | Crossover capacity: T and Q hold two CRJ9/E175 at most (two B738 only just), D, E and K one; the second must be wholly past 28R's hold marking. A second aircraft above CWT G sent onto an occupied T or Q says unable. | 0:56:05–0:57:08 | Video; sidecar `exitCapacity` already caps it | KSFO.json; TowerBrain exit rule | tests A6; S12 |
| K9 | Bailout taxiways: F2 off 28L (south side), C2 off 28R (north side). | 0:39:43, 1:16:55 | Video; layout | KSFO.json (T12) | tests A10 |
| K10 | Multiple runway crossings in one clearance only on the SOP 3-3.b.i/ii routes; never on H, Q or T, where each runway is crossed separately. | 0:29:46–0:32:53, 0:59:14 | SOP 3-3.b; 7110 §3-7-2.c | KSFO.json `multipleRunwayCrossings`; TowerBrain crossing rules | tests A4, A11; S12, G17 |
| K11 | Holding between runways closes the runway behind: B748 or A380 at any taxiway; A346 or B77W except on H, T, Q; A35K on E or F1. No arrival crosses the threshold and no departure begins its roll on that runway. A super on B beside 28L closes 28L (video practice, not SOP text). Supers default to 28R; Ground sends them to H, Tower gives the rest of the route. | 0:59:14–1:00:18 | SOP 4-8.d, 3-3.b.iii; Video for the B closure and the 28R default | KSFO.json; TowerBrain CLAND/CTO gates; solo coaching | tests A11; S11, S12 |
| K12 | Runway restrictions: no A380, DC10, MD11 or L1011 departs 1L; nothing on L directly behind a full-length 1R roll; no 4-engine or super on A1. | (SOP only) | SOP 4-8.a–c | KSFO.json `runwayAssignmentPolicy` and taxiway restrictions; TowerBrain; solo coaching | tests A12; S8 |
| K13 | Night line up and wait only at the intersections 1R/M, 1L/M, 1L/H, 10L/S2, 10L/R, 10R/S3, 10R/R, one aircraft per runway, sunset to sunrise; always name the intersection. | (SOP only) | SOP 4-4.j; 7110 §3-9-4.f, §3-9-4.m | KSFO.json; TowerBrain LUAW rule | tests B14 |
| K14 | Go-around table: 28s fly the published missed; for separation runway heading or 260 at 3,100 (preferred), 315 at 3,000. 19s fly the published missed; 170 at 3,100; runway heading at 4,000 only on a 1.2 NM final or more **and** at or above 500 ft. Sutro (135.10) takes every go-around. | 0:45:28–0:47:05, 1:27:58–1:29:00 | SOP 4-6.a–c; SOP differs from the video's "or" on the 19s | KSFO.json; TowerBrain GA rule (T16) | tests C3 |
| K15 | 10s headings: 10L "fly heading 085" (Richmond departures only; not a super, heavy, A321, B717 or B38M); 10R runway heading; climb and maintain FL190; verbal auto-release with NCT. The video's 120 off 10R only as coordinated with NCT. | 1:22:38–1:27:26 | SOP 4-5.d; SOP differs for the 120 | KSFO.json; TowerBrain CTO/LUAW rules | tests B10 |
| K16 | Releases: runway 01 departures to Napa CX, runway 01 GAPP# oceanic-bound jets, SFOE departures to the San Jose complex. The video's 19R GAPP release is ZOA practice. | 1:36:22–1:37:25 | SOP 4-1.c; Video for the 19R case | KSFO.json; solo (simulated NorCal release) | tests B12; S17 |
| K17 | No S-turns or 360s on the final approach course; a pilot who asks gets missed-approach instructions for resequencing. | (SOP only) | SOP 4-4.i (7110.65 does not forbid 360s) | KSFO.json; TowerBrain; solo coaching | tests C6 |
| K18 | Arrivals are not handed off: Local quick-looks the NCT finals, Foster (1F, north final, scratchpad RGT) and Woodside (1W, south final, LFT), and identifies the runway by owner, scratchpad and alignment together. | 0:12:40–0:15:19 | SOP 4-4.b.ii | KSFO.json; scenario data (auto-track owner and scratchpad) | tests C1 |
| K19 | ILS 19L crosses the OAK 12 final: SFO arrivals at or above 2,800 at SHAKE, OAK arrivals at 1,800 at PLAZA; a 19L arrival low at SHAKE gets a climb or a go-around. | 1:30:10–1:31:12 | Video; CIFP | KSFO.json; TowerBrain landing gate | tests C5 |
| K20 | 28 departure corridor: from the approach ends of runways 1 clockwise to abeam Fullers Point, including overhead SFO. While launching 28s across the 1s, southbound transitions north of Hunters Point stay north of it until the 28 departures are 2 NM west, and northbound ones hold east of the runway-1 approach ends. Bayshore transitions follow US-101, "maintain VFR at or below 2,000", "remain west and south of the 101"; NCT clears them into the Bravo. | 0:47:05–0:51:18 | SOP 4-7.a–c, 4-1.a.i; Video for the 360s west of the freeway | KSFO.json; TowerBrain VFR rules; scenario data | tests D1, D4 |
| K21 | San Carlos: southbound, "leaving the San Francisco Bravo airspace, radar service terminated, keep the code, contact San Carlos tower 119.0"; northbound from SQL the aircraft is not radar identified (T22). | 0:51:48–0:54:57 | Video (LOA practice for the code); 7110 §7-9-2.d | KSFO.json; TowerBrain VFR rules | tests D2, D3 |
| K22 | Helicopter routes: Hunters Point departure (heading 350, at or below 500 ft until clear), Gap departure, 101 departure (its low crossing of the 28s is approved and protected like a runway crossing); answered "(route) departure approved", then radar identified. | 1:04:29–1:06:34 | Video; SOP 4-1.a.iii, 4-4.e; 7110 §3-11-2.a | KSFO.json; scenario data | tests D5 |
| K23 | Verbal coordination with NCT: departures from a non-advertised runway, 28R departures in 28/01 and 28/28 SO, any departure whose DP is not on the strip; NCT has turns above 1,500 ft. | (SOP only) | SOP 4-1.b, 4-1.d | KSFO.json; coordination bus | S17 |
| K24 | Local Assist monitors separation, makes handoffs and coordination, keeps the strips and marks each acknowledged landing clearance, and owns flow times. | 1:40:35–1:45:14 | SOP 5-1.a; 7110 §2-10-3.c.2 | KSFO.json (position duties) | tests D10 |

## Where the video is wrong or differs

Each lesson above is written to the correct rule; this list says what the video teaches instead.

Against 7110.65 or the AIM:

- **10° RNAV divergence applied to 1L/1R** (0:02:45, 0:04:19; T2, K4). §5-8-3.c.1 is for the same runway; parallels under 2,500 ft need 15° (§5-8-3.a) or the §5-8-3.c.2 stagger with 15°. The flown SIDs diverge 25–44°, so only the rule as taught is wrong.
- **Tower-applied visual and the stagger taught without the wake exclusion** (0:03:17–0:05:53; T2, K4). §7-2-1.a.1(e) and the §5-8-3.c NOTE exclude wake cases, and the §3-9-6.f intervals apply between 1L and 1R; SOP 4-5.b.ii states the exclusion for the stagger.
- **Transfer before the runway end reasoned from radar identification** (0:22:55; T7). §5-3-2.a is the radar controller's identification method; the transfer rule is §3-9-3.b.1 (about 0.5 NM past the runway end). The outcome is the same.
- **Blocking the frequency with information the pilot may not need** (0:20:11; T5). §2-4-5; the timing is kept, the padding dropped.
- **LUAW used to wait for a flow time** (1:45:46; T13). §3-9-4.a and its NOTE; the video's "2 minutes before, 1 minute after" is the CFR window (§4-3-4.e), and an EDCT is ±5 minutes (§4-3-4.d).
- **RWSL described as an ATC alarm that forces go-arounds** (0:16:51–0:18:36; T8). Runway status lights are pilot-facing (AIM 2-1-6.a); ATC alerts come from ASDE-X safety logic.
- **28R at E called "the easiest aircraft to get up"** (0:43:53; T15, K7) without the §3-9-7.a.3 intersection-departure wake intervals or the pilot's right to decline (AIM 4-3-10.a/b).
- **Exit onto 1L/1R** (1:15:51; T24) without saying that the runway, active for departures in 28/01, must be protected.
- **"Break rules about DVAs and MVAs to avoid a midair"** (1:37:57). Collision avoidance comes first, but the taught tools are the SOP 4-6 headings, cancelling the takeoff clearance (§3-9-11) and a safety alert (§2-1-6); an AI never vectors below the MVA outside a published missed or DVA (§4-8-9.d). Not encoded as a rule.
- **"Cleared into the Class Bravo" and "verify altitude"** (0:52:52; T22): the standard words are "cleared through / to enter Bravo airspace" (§7-9-2.a) and "say altitude" (§5-2-15.b.1); "verify altitude" is the invalid-readout form (§5-2-15.d.1).

Against the SOP:

- **19s go-around runway heading with "or"** (1:27:58; K14). SOP 4-6.c requires a 1.2 NM final or more **and** at or above 500 ft; the SOP also allows 170 at 3,100 at any range, where the video keeps it for short final.
- **120 heading off 10R** (1:24:44; K15). SOP 4-5.d gives 10R runway heading only.
- **19R GAPP release** (1:36:54; K16). SOP 4-1.c lists runway 01 GAPP# only; the 19R case is ZOA practice.
- **A super on B closes 28L** (0:59:14; K11) goes beyond SOP 4-8.d.i, which speaks only of holding between runways; kept as video practice.
- **"Above 1,800" at SHAKE** (1:30:42; K19) is a slip for 2,800, which the next sentence says.

The SOP against the CIFP: SOP 4-6.b gives 3,000 for the 28L/28R published missed, but the CIFP ILS 28L missed climbs to 4,000 (OLYMM); its 3,000 matches 28R (VIKYU). K14 follows the CIFP, since SOP 4-6.b's own instruction is "published missed".

## Caption corrections

| Caption | Meaning | Confirmed by |
|---|---|---|
| tie-dye | TYDYE, TRUKN2's first fix off the 1s (there is no TIDDY) | CIFP |
| stick | SSTIK, SSTIK5's first fix | CIFP |
| septi | SEPDY, SEGUL1's first fix off the 1s | CIFP |
| seagulls | SEGUL1 SID (SEGUL) | CIFP |
| midbay | MDBAY, NIITE4's first fix | CIFP |
| Wesla, Gunner, Santana | WESLA5, GNNRR3, SNTNA2: 28-only SIDs | CIFP |
| trucking | TRUKN2 SID | CIFP |
| Dead Head, Grateful | DEDHD and GRTFL transitions | CIFP |
| Mogi | MOGEE transition | CIFP |
| shake | SHAKE, the ILS 19L FAF | CIFP |
| Plaza | PLAZA, the KOAK ILS 12 FAF | CIFP |
| SRA | probably SYRAH (inferred from sound and direction; unconfirmed) | CIFP has the fix, the match is inferred |
| Cina | unresolved: no CINA or CINNY waypoint; CINNY is only a GNNRR3 transition name | CIFP (not found) |
| Fuller's point | Fullers Point (SOP 4-7 spelling): Point San Bruno / Oyster Point, the point the instructor shows in the video, near the OYSTERPOINT custom fix; no fix of that name exists in NavData, the CIFP or the ZOA custom fixes | owner |
| Hunter's point, Candlestick | HUNTERSPOINT and CANDLESTICK custom fixes (SOP v1.11 moved the hold point from Candlestick Point to Hunters Point) | ZOA custom fixes |
| fox shot two, Fra 2, flagshot too | taxiway F2, the 28L bailout stub | layout |
| Charlie two | taxiway C2, the 28R bailout stub | layout |
| Fox, Lima Fox | taxiway F; L, F | layout |
| Mike, Golf (on the 1s) | taxiways M and G, the 1s departure markers | layout |
| to it left, to it right | runways 28L, 28R | context |
| two rated echo | 28R at E (intersection departure) | layout, SOP 3-4.c |
| RNA 2, RF2, ARNAV | "RNAV to" | 7110 §5-8-2.d |
| recap, recat | RECAT, now CWT | 7110 §3-9-6.f |
| 110 126 Bravo | JO 7110.126B (CWT) | context |
| weight separation, weight turbines | wake separation, wake turbulence | context |
| goons | go-arounds | context |
| Norcow, Marco, Norcco, snorcow | NorCal (NCT) | ZOA config ("NorCal Departure", 135.100) |
| Sutro | NCT Area D Sutro, TCP 1U, 135.10 | ZOA config, SOP 4-6 |
| Woodside, Foster | NCT Area B Woodside (TCP 1W, south final) and Foster (TCP 1F, north final) | ZOA config |
| F7 Lima, the sector ID, the leader direction | STARS multi-function `L(ID) (1-9)`: leader direction for every track a TCP owns | `docs/crc/stars.md` |
| contact 2 miles west of San Carlos | "radar contact, two miles west of San Carlos" | 7110 §5-3-7.a |
| St. Carlos, S. Carlos | San Carlos (KSQL) | NavData |
| 109er.0 | 119.0, the video's San Carlos tower frequency | context |
| Beayshore, baseore | Bayshore transition | SOP 4-7 |
| Shermark | SHAMROCK, Aer Lingus (EIN) | callsign data |
| Dynasty | China Airlines (CAL) | callsign data |
| Moxy, Mari, Moxi | MOXY, Breeze Airways (MXY); missing from YAAT's callsign data | callsign data |
| catfish, Makovi | not checked: the catalogue's guesses (an OAK SID, a fix) were never confirmed | — |

## Sim support these lessons need

The command-surface and behaviour gaps are tasks in the tests doc's [Tasks](../../sfo-local-technique-tests.md#tasks); each line here names the task labels it depends on.

- T1, T17, K1–K3: per-type takeoff performance (Sim-8 to Sim-11), then the cut-off rules (AI-2).
- T2, T3, K4, K5: the parallel-departure facility entry and scoring (AI-2, Solo-6), and the RNAV-to readback (Cmd-6).
- T4, T13–T15, T18, T19, K6, K7, K15, K23: the Tower brain departure rules (AI-8).
- T5, T6: the push-to-talk model (Solo-1) and priority coaching (Solo-4); the Tower brain scheduler (AI-1).
- T7, K6: the transfer findings (Solo-5) and the departure speech rule (Cmd-7).
- T8–T12, T20, T24: the Tower brain runway rules (AI-7).
- T8, T9: the exit-tick fix (Sim-1) and 40-kt coaching (Solo-3).
- T10, T11, K8: real crossover bars (Data-1), the second-jet "unable" (Sim-6) and the YAAT-834 recheck (Sim-7).
- T12, K9: the bailout taxi fix (Sim-3).
- T13, K16: EDCT (Data-4) and the simulated NorCal release (Solo-2).
- T15, K7, K13: intersection readbacks and the length check (Sim-12, Sim-13) and night LUAW (AI-3).
- T16, K14: the published-missed fixes (Sim-15, Sim-16) and the go-around table (AI-4).
- T19: the amended-departure voice verb (Cmd-3).
- T20: misalignment injection and the pilot's wrong-runway reply (Cmd-12).
- T21–T23, K20, K21: the visual-separation verb and VFR speech (Cmd-9, Cmd-10, Cmd-11, Sim-18), highways (Data-3, Cmd-13), the Fullers Point fix (Data-2), the corridor rule (AI-6) and the Tower brain VFR rules (AI-9).
- T24: `EXIT <runway>` (Cmd-2).
- K10–K12: the SOP 4-8 and crossing restrictions (AI-5).
- K17: S-turns before the FAF (Sim-17) and the SFO ban (AI-4).
- K18, K19, K24: the remaining facility entries (AI-10).
- K22: helicopter fixes and routes (Sim-19, Sim-20, Cmd-14, AI-9).
