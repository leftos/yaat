# 14 — Tower gates: takeoff, landing, line up and wait

The rules the AI Tower's gates follow, with their numbers. The gates are pure predicates the planner and the executor share ([13-plan-layer.md](13-plan-layer.md)); they replace the fixed gates of [05-tower-brain.md](05-tower-brain.md). The local copy of 7110.65 numbers what the order letters, so 3-9-6 item 6 is written 3-9-6.f here.

Labels: **REG** = 7110.65 or AIM minimum. **NOTE** = owner's field note. **JUDGEMENT** = a tunable judgement. Runway distances are computed from `TestData/FAACIFP18.gz`. Roll times are computed from the sim's `GroundRollProfile` constants (standing start, still air, no margin), not from a flown test.

## Read this first

1. **"Blocked solely by the arrival gate" is no LUAW rule.** It describes the one case where line up and wait is wrong: an airborne arrival to the same runway cannot be waited out by an aircraft sitting on that runway. LUAW is for waiting out traffic that leaves: a lander rolling out, a preceding departure, or traffic on an intersecting runway.
2. **OAK 15/33 does not intersect 28L or 28R.** Its south-east pavement end stops 441 ft short of 28R's centreline and 1,704 ft short of 28L's (728 and 1,993 ft from 33's landing threshold, 286 ft in). The guard's `Intersecting` test sees nothing there, yet 33 arrivals fly over both 28s, 15 departures do too, and so can a 15 lander that rolls on or goes around. SFO's 1s and 28s do intersect.
3. **A takeoff clearance does not end the LUAW landing veto; the start of the roll does** (3-9-4.c.1(a), 3-10-5.e.1). `RunwaySafetyAdvisor.AwaitsTakeoffClearanceOnRunway` stops counting the aircraft once it is cleared, so making it internal and reusing it as the map proposes would clear an arrival too early.
4. **"Present ground speed is safe for both gates" is wrong for a leader.** It makes the leader land, and so clear the runway, too early on paper.
5. **Checking only the latest departure for wake misses an interval** (B752, then B738, then C172; see decision 8).

## Shared timing model

Every prediction uses two start times, never one. All times run from the moment the clearance is issued.

**Wake is the exception:** it is judged at the moment of the clearance, since the clearance should not be issued until the interval has passed (3-9-6.e NOTE 2). The interval runs from the leader's last runway use (`AircraftState.LastRunwayUse`): from its roll start after a takeoff, from the moment it was airborne after a touch-and-go, stop-and-go, low approach or go-around (3-9-7.a.4 NOTE, 3-8-2).

| Quantity | In position | At the hold short | Source |
|---|---|---|---|
| Earliest roll start | 0 s | 10 s | JUDGEMENT. Used for "is the preceding traffic gone when it rolls" |
| Latest roll start | lag | lag + 26 s | 26 s is the 1 NM between K1's and K2's paired cut-offs at 140 kt |
| Lag (readback and pilot reaction) | 5 s | 5 s | JUDGEMENT. Pass it in as one input, so the executor does not add it a second time |

Use the later of 5 s and the scenario's `CommandRunDelayMaxSeconds` for the lag.

Computed times from the start of the roll:

| Type and event | Seconds |
|---|---|
| B738 airborne (3,560 ft) | 31.0 |
| B738 airborne and 6,000 ft past SFO 28R's landing threshold (300 ft displaced) | 41.5 |
| B738 off 1L, tail past 28L's far edge / past 28R's far edge | 35.4 / 38.3 |
| B738 off 1R, tail past 28R's far edge | 39.2 |
| B738 off OAK 28R, past runway 33's final approach path | 34.9 |
| C172 airborne (1,127 ft) / 3,000 ft / 4,500 ft down the runway | 23.4 / 39.3 / 52.0 |

The sum for a jet from the hold short (26 + 31 = 57 s to airborne) agrees with NT15's 45 to 60 s.

## 1. Anticipation margin

**Ruling, takeoff against an arrival.** Open when the arrival's threshold time is at least: latest roll start + time to satisfy 3-10-3.a.2 + **10 s**. For an SRS Category III arrival at SFO, also require K2's cut-off: rolling by the arrival's 2 NM. The more restrictive of the two wins. K2's other half, in position by 3 NM, applies to line up and wait (decision 2); an aircraft cleared from the hold short rolls straight through.

**Ruling, landing.** Open when the preceding aircraft is predicted to satisfy 3-10-3.a at least this long before the follower crosses the landing threshold:

| Preceding aircraft | Margin | Class |
|---|---|---|
| Departure, rolling or cleared for takeoff | 10 s | JUDGEMENT |
| Lander on the ground (live rollout) | 5 s | JUDGEMENT |
| Lander still airborne | leader's threshold time + 75 s jet or turboprop, 70 s piston; nothing added | existing sim constants, mean + 1 sigma, already a margin |

**Ruling, takeoff behind a departure or a lander.** The preceding traffic must meet 3-9-6 at the *earliest* roll start, with 5 s to spare (JUDGEMENT).

- The regulation gives no seconds. It asks for "reasonable assurance" at the start of the roll (3-9-5) and that separation "will exist" at the threshold (3-10-6.a). What must exist is REG: 3,000, 4,500 or 6,000 ft, the runway end, or clear of the runway.
- A flying leader is projected along the runway at only the part of its ground speed that lies along it, never backwards.
- 10 s is chosen because it reproduces K2: rolling at 2.0 NM and 140 kt leaves 51.4 s, and the B738 needs 41.5 s, so 9.9 s is spare.
- The cut-offs are distances for jet finals. For a Category I or II arrival use time alone (NT15): a C172 at 2 NM and 65 kt is 111 s away.
- A departure not yet cleared is not anticipated by the landing gate. An aircraft in position, or taxiing to it, closes it, cleared for takeoff or not, until it starts its takeoff roll or leaves the runway (3-10-5.e.1).

**What the landing gate has of this.** It is built in the core (`Runways/LandingGate`, `Runways/LandingTraffic`) for a full-stop landing behind traffic of its own runway, traffic from the other end and crossings that claim the runway. It has the three margins above, and it tests every aircraft ahead, not the nearest alone.

- **A cleared departure** that has not rolled closes it when held for release, when it has a crossing left, or once its latest roll start is past.
- **Traffic to tell** is `GateResult.TrafficToTell`, on an open gate: the aircraft ahead that will be out of the way in time, soonest first.
- **The `Yaat.Sim` rows** (`Gates/LandingGate`, `Host/LandingRows`) cover the arrival, rolling and airborne departures ahead, aircraft in position, the surface, crossing claims and the other end. A departure cleared for takeoff and still on its way to the roll is given as cleared, with the time since its clearance.

  That time is zero until the pilot has reacted and the departure is at its bar; it then starts at no more than the reaction lag and runs on, so a departure that never moves closes the gate in the end. One behind another in the line at its bar closes it.

  One lined up or running up, told to line up and wait, or on the runway and not lining up is given as in position, and closes the gate until it rolls.
- **Not built:** the `Yaat.Sim` rows for arrivals ahead in the air (YAAT-4524), traffic on crossing runways, and the anticipation full core alert would allow over an aircraft in position (section 2). An open answer is therefore not enough to clear anyone. Nothing calls it.

**Worked case, SFO 28R.** B738 in position, B738 arrival at 140 kt. Needed: 5 + 41.5 + 10 = 56.5 s, which is 2.2 NM. At 2.5 NM (64 s): clear it; it rolls as the arrival passes 2.3 NM. At 2.0 NM (51 s): closed. From the hold short: 82.5 s, 3.2 NM. 05's 5 NM would waste that gap.

## 2. Line up and wait

**Ruling.** LUAW opens when takeoff is closed, every takeoff blocker is on the allowed list with a known opening time, and the takeoff test passes when evaluated at that opening time instead of now.

| Blocker | LUAW? | Why |
|---|---|---|
| Preceding departure, same runway | Yes | 3-9-4.a names it |
| Lander on the runway, rolling out or turning off, clear time predicted | Yes | 3-9-4.a names "another aircraft which has landed" |
| Arrival, lander or departure on an **intersecting** runway | Yes | 3-9-4.j gives the exchange: "line up and wait, traffic landing Runway Three-One" |
| Aircraft already crossing downfield, moving, clear time predicted | Yes | NT14 runs crossings with someone in position, and no paragraph read forbids it |
| Airborne arrival to the **same** runway as the blocker | **No** | It cannot be waited out |
| Wake interval | No | REG for a small behind a super or heavy (3-9-6.d); blanket ban is 05's choice, keep it |
| Held for release, flow time | No | T13, NT6; not "because of traffic" |
| Route crossing not made, runway fouled by a stopped aircraft, unknown | No | No opening time |
| Another aircraft lined up on this runway | No | REG by day unless local assist is staffed (3-9-4.h); keep it absolute |

**All of these must also hold:**

- Next same-runway arrival time is at least: roll start after the opening + time to satisfy 3-10-3.a.2 + 10 s.
- For an SRS III arrival the aircraft is in position by the arrival's 3 NM (K2). With 31 s to get there, that means issuing at about **4.2 NM at 140 kt**. No flat distance serves. K2 is an SFO note; using it at OAK too is JUDGEMENT.
- Predicted wait in position is 90 s or less (3-9-4.b NOTE, NT6). The NOTE says "should not"; NT6 makes it a limit.
- By night, no LUAW at an intersection unless the runway is departure-only and a facility directive allows it (3-9-4.f). Slice 1: refuse any intersection LUAW.
- The result carries the closest arrival within **6 flying miles** (REG, 3-9-4.d) and the arrival owed "traffic holding in position" (REG, 3-10-5.f).

**When 3-9-4 forbids it with an arrival cleared to land.** Without a safety logic system, or with it in limited configuration, LUAW is closed while *any* airborne aircraft holds a full-stop, touch-and-go, stop-and-go, low approach or option clearance on that runway, at any distance (3-9-4.c.1(b)). A clearance on the parallel or on an intersecting runway does not count.

The mirror (3-9-4.c.1(a), 3-10-5.e.1): no such clearance is issued while an aircraft is in position or taxiing to line up, until it has **left the runway or started its takeoff roll**. An aircraft cleared for takeoff from the hold short is not in LUAW and does not trigger this.

With safety logic in **full core alert** configuration both are allowed, unless the ceiling is below 800 ft or visibility is below 2 miles (3-9-4.c.2, 3-10-5.e.2). Only then may the landing gate anticipate over an aircraft in position (3-10-6.b).

**What each airport has:**

| | OAK | SFO |
|---|---|---|
| Local FAA references | In neither AIM table (4-5-5). No source here states its safety logic | AIM TBL 4-5-2: *projected* to receive ASSC. It does not say it is in service, or in full core alert |
| Owner notes and SOP | NT6: "OAK has SAID, not full safety logic" | `sfo-video-lessons.md` glossary: the real system is ASSC. SOP 4-4.j, as quoted in `zoa-atct-sop-learnings.md` S-6: "can be assumed" to have full safety logic |
| vNAS config (`artcc-zoa-snapshot.json`) | `saidConfiguration`, vendor Saab; no ASDE-X | `asdexConfiguration` with named runway configurations |
| Gate | Restricted, always | Relief only while the room's live configuration is a named one and the weather is 800-2 or better |

The FAA references do not mention SAID. Code the switch as one required input, `fullCoreSafetyLogic`, from `AsdexSafetyLogicSeed.OccupiedRunwayAlertingIsLive` plus the weather. A LIMITED or missing configuration gives false; so does unknown weather.

**Worked cases.**

- OAK 30: lander rolling out, clear in 40 s; next B738 at 4.5 NM and 140 kt (116 s), not cleared. In position at 31 s, cleared at 40, rolling at 45, separated at 85.8, plus 10 is 95.8 s. LUAW is right.
- Same, but the arrival is already cleared to land: closed at OAK, with `LandingClearanceOutstanding` naming it. At SFO in a named configuration and good weather: open.
- Same, arrival at 3.5 NM (90 s): closed at both.
- SFO 1L with a 28R lander passing 1 NM: takeoff is closed by the intersecting runway, and LUAW on 1L is right.

## 3. When a lander may be predicted clear

**Ruling, for a takeoff clearance.** All must be true:

1. It is on the ground and in `RunwayExitPhase`, turning off with momentum (TP19). A lander still on the centreline gives an estimated opening time but does not open the gate, since it may roll to a later exit.
2. `TryBuildRollout` returns a value and `SecondsToRunwayClear` is finite.
3. Nothing stops it before its tail passes the hold line: no hold, no give-way, no stopped aircraft on the same exit or crossover, not `StopsTailInsideRunwayLine` (T10).
4. That time + 5 s is no later than the departure's earliest roll start.
5. The departure is at the hold short. **If it is already in position, the lander must actually be clear** (NT17: anticipation for an arrival still vacating is gone). 3-9-5 would permit more; the note is stricter and wins.

In practice 4 leaves a takeoff clearance from the hold short only when the lander will be clear within 5 s. That is intended.

**Ruling, for a landing clearance.** Conditions 2 and 3, with the margins of decision 1. A lander on the centreline with a resolved exit counts, and so does an airborne leader that holds a landing clearance, through the 75/75/70 s interval. 3-10-6.a's own example clears "number two following a United Seven-Thirty-Seven two mile final".

**What "clear" means** (AIM 4-3-21.b): all parts past the runway edge and no restriction to continued movement past the hold line. Stopped or restricted, the tail must be past the hold line. `RunwayOccupancy.Classify` returning `Fouling` is therefore a blocker with no opening time. The rollout helper measures to the hold line, which is later and safe.

**Worked case, OAK 28R.** A lander has turned at the exit at 15 kt and is predicted clear in 4 s: clear a C172 at the hold short. A lander still rolling on the centreline toward that exit, predicted clear in 25 s: closed, with an opening time. The same lander stopped with its tail over the hold line behind another aircraft: closed, no opening time.

## 4. Daylight and landmark credit behind a lander

**Ruling.** Agree: omit the 3-10-3.a.1 credit and require the lander clear. NT17 asks for the same ("all of it off the runway"), so it is a rule and not a gap; no daylight item is needed for these gates.

- Only a.1 is limited to sunrise to sunset. The distances behind a **departure** (3-9-6.a, 3-10-3.a.2) are not, so keep them day and night.
- A touch-and-go is a departure from touchdown, and a stop-and-go from its stop (3-8-2). Judge them by a.2: airborne and at the distance.

**Worked case, OAK 28R.** A C172 follows a C172 that has landed and is 3,200 ft down the runway at taxi speed. By day 3-10-3.a.1 would allow the landing. The gate stays closed until the leader is clear. If the leader is a touch-and-go, airborne at 3,200 ft, it opens.

## 5. Arrival time estimate

**Ruling.** Use two estimates by role.

- The aircraft that arrives **behind** the operation (the next arrival, the follower): present ground speed. It slows down, so the estimate is early, which is safe.
- The aircraft that must be **gone first** (a leader still airborne, a lander on an intersecting runway): the later of present ground speed and distance at its landing ground speed (final approach speed less headwind).

An aircraft speeding up on a leg reads up to about 2 s late at present ground speed, which the 10 s spare of decision 1 covers (measured: a C172 at 70 kt on the downwind).

**Worked case, SFO 28L.** A leader at 5 NM doing 170 kt reads 106 s. At 140 kt for the whole distance it takes 129 s. With the first figure the follower's landing clearance opens up to 23 s too soon.

**Who is ahead of a follower.** Another arrival to the same runway end is ahead if the path it has left is shorter **or** its present-speed time is less, or if the two cannot be compared. A slow aircraft on a short path and a fast one on a long path are so ahead of each other, which is a conflict for the planner. Of two level in both, the lower aircraft id is ahead.

## 6. Arrivals not yet on final

**Ruling.** Count every airborne aircraft assigned or cleared to the runway that is on base, turning final, on a short approach, or on downwind past abeam the numbers, by path distance over ground speed.

The gate measures the pattern path itself (`ArrivalPath`): on the downwind, to where `DownwindPhase` starts the base turn, with both turns as arcs; on the base, or entering it, with the turn onto the final as an arc. `AirborneFollowHelper.SequenceRemainingPathNm` is not used there, since it measures the square-cornered circuit to the planned base turn point, longer than the path flown, so the arrival would read late.

Do not limit it to aircraft inside the margin; the time test does that.

- A downwind aircraft before abeam counts only if it holds a landing or option clearance, or has been told to make a short approach.
- An unmeasurable path for an aircraft on base blocks, with no opening time.
- 3-10-3 protects the threshold from any arrival, not only one aligned with final.

**Worked case, OAK 28R.** A C172 on right base, 1.11 NM of path to run at 65 kt, is about 62 s out. A C172 at the hold short needs 5 + 26 + 39.3 + 10 = 80.3 s: closed. `IsOnFinal` alone would miss it and launch.

## 7. Wake between parallels

**Ruling.** Agree, include them. The intervals run from the lead's start of takeoff roll (REG).

| Parallel spacing | Interval | Paragraph |
|---|---|---|
| Under 2,500 ft | A lead 3 min; B or D lead 2 min; C lead 2 min for E to I followers | 3-9-6.f |
| Under 700 ft | I behind E, 2 min | 3-9-6.g.1 |
| 700 ft or more, flight paths will cross | I behind E, 2 min | 3-9-6.g.2 (missing from the map) |
| 2,500 ft or more, flight paths will cross | as 3-9-6.f | 3-9-6.h (missing from the map) |

OAK 28L/28R are 1,000 ft apart; SFO 28L/28R and 1L/1R are 750 ft. All fall under 3-9-6.f, and none under g.1.

**Worked case, SFO.** A B77W (category B) rolls on 28L; a B738 on 28R waits 120 s. A B752 (category E) rolls on OAK 28L; a C172 on 28R going straight out does not wait, but one whose departure crosses the B752's path waits 120 s.

A leader on a parallel that has not started its roll counts only once it holds a takeoff clearance: a line-up there alone owes no wake.

## 8. Behind a category C

**Ruling.** Agree with the code's table. Followers B, C and D have no interval behind C (3-9-6.f.3).

- **The B757 is not category D.** In the repo's table the B752 and B753 are **E**; the B738 and A320 are **F**, which needs no interval ahead of a category I.
- **Check every earlier departure, not only the last.** OAK 28R: a B752 rolls at 0 s, a B738 at 60 s, a C172 is ready at 100 s. Behind the B738 nothing is owed, so a latest-only check opens at once. The B752 still owes 120 s, so the gate opens at 120 s. `SimulatedTowerRunwayGuard` takes its wake wait from the gate's rules, behind every earlier departure.

**Worked case, SFO.** B763 (C) then B77W (B): no interval. B763 then B738: 120 s.

## 9. Intersecting runways

**Ruling.** "Past the intersection" is the right separation test for both gates, but it is not enough alone. And use prediction here too: the guard's 3 NM or 90 s final gate would forbid the standard SFO 1s-between-28s operation that T1 and K1 teach.

| Preceding traffic | Released when | Paragraph |
|---|---|---|
| Departure | **airborne** and tail past the other runway's far edge, or turning to avoid any conflict | 3-9-8.b.1, 3-10-4.a.1 |
| Lander | clear of its runway; or landing roll complete and turning off before the intersection; or tail past the intersection | 3-9-8.b.2, 3-10-4.a.2 |
| Lander told to hold short | landing roll complete and hold short acknowledged | 3-9-8.b.2(b). Read from the hold-short instruction a lander has taken; the AI gives none itself, since land and hold short stays out |

"Airborne" is my reading of "has departed and passed". For a prediction, a lander's clear-of-runway time is a safe stand-in for its passing time.

**What must be added:**

1. **The later arrival on the other runway.** It must not cross its landing threshold, *or the other aircraft's flight path*, until the departure is past (3-10-4.a). Require latest roll start + time to pass + 10 s. At SFO also apply T1 and K1: cleared no later than the arrival's 1.5 NM from position, 2.5 NM from the hold short; K3: 2.5 NM for 10s against 19L.
2. **Wake.** Where flight paths cross: 3 min behind A, 2 min behind B or D, 2 min for E to I behind C, 2 min for I behind E (3-9-8.b.4 for takeoffs, 3-10-4.c for landings). It does not apply where the heavier aircraft is still on the ground at the crossing. If liftoff cannot be placed, apply it.
3. **Go-around.** A lander on the other runway that goes around is airborne through the intersection. Treat it as a departure.
4. **Traffic both ways** (3-9-8.a, 3-10-4, 3-9-4.j). The result carries the callsign.

**What the takeoff gate has of this.** It is built (`Host/CrossingTrafficRows`, core `Runways/CrossingRunways`); the landing gate does not judge crossing runways yet, and the line-up gate is not built. No controller calls either gate.

- **Still on the ground at the crossing** (for wake) is judged by the liftoff place in its last runway use. A touch-and-go or stop-and-go that touched down past the crossing flew over it and was not. With neither a roll nor a touchdown recorded, it is judged by where it is seen now, else its type's ground run from where its roll began.
- **A departure in the air** is judged by its track, straight on. While that meets the judged departure's path it is in the way, until its tail is past. Off the path it is out of the way once it is past it, or once it has turned away short of it; short of it and not turned, it is in the way.
- **An aircraft released by a turn, an exit or a hold short** has no row, since nothing records when that was. A lander that stays short is still named as traffic.
- **The hold short** read for a lander is `PhaseList.LahsoHoldShort`, which only a `LAHSO` clearance sets.
- **SFO's cut-offs** apply to a category III arrival at the clearance: 1.5 NM with the departure in position, 2.5 NM from the hold short or still lining up, and 2.5 NM for 10L or 10R against 19L.
- **Traffic to tell** is `GateResult.TrafficToTell`, on an open gate: the arrivals, those ahead not out of the way yet, those lined up there with no takeoff clearance and landers staying short.

**OAK 15/33 needs its own geometry.** 3-9-9.b applies the intersecting-runway rules when an extended centreline crosses within 1 NM of a departure end. 3-10-4.a covers a non-intersecting runway whose flight path crosses.

| Operation | Against 28R | Against 28L |
|---|---|---|
| Landing 33 | path crosses 728 ft before the 33 threshold, 4,452 ft from 28R's | 1,993 ft before, 3,681 ft from 28L's |
| Departing 15 | path crosses 441 ft past the pavement end | 1,704 ft past |
| Departing 33 | straight-out paths do not cross; TL1's 28R right turn does | same |

`TryResolveRunwayRelation` finds the 15 case as `ProjectedConverging`, which the guard ignores. It returns nothing for 33, because its search starts at the threshold. The gate needs the final approach side as well, out to 1 NM. Time a 33 arrival to 28L's path, which it reaches 18 s before its threshold at 65 kt.

**OAK 30 and the 28s** cross about 2.5 to 3.5 NM beyond the runway ends, outside the 1 NM rule. That conflict is go-around protection (NT4), not this gate.

**OAK 15 against arrivals to 30**: a departure from 15 crosses 30's final about 2,500 ft before its start, 2.7 NM along 15. The last mile of a final counts at any distance (3-10-4.a sets no limit).

**OAK 12 and 15** cross for each other: about 2,500 ft past 12's departure end, inside the 1 NM rule, and 12,700 ft past 15's. A departure from either counts the other's traffic. A lander counts up to 1 NM past its own runway's far end, so a 12 lander counts against a 15 departure and a 15 lander does not count against a 12 departure.

**Worked cases.**

- SFO 1L, B738 in position, 28R arrival at 140 kt. Needed: 5 + 38.3 + 10 = 53.3 s, 2.1 NM. At 2.5 NM: clear it. At 1.6 NM: K1 alone says yes, the time test says no; hold. The time test is right.
- SFO 1L, 28R lander at 40 kt turning off before 1L: open. Same lander still rolling toward 1L: closed until its tail is past.
- OAK 28R, C172 ready, a jet on a 1 NM final to 33 at 110 kt reaches 28L's path in 22 s and 28R's in 29 s. The C172 needs 5 + 26 + 52.3 + 10 = 93.3 s: closed. The present guard would clear it.

**K1's marker check should not become a test.** From the arrival's 1.5 NM to its 0.5 NM is 26 s at 140 kt. In 26 s of roll the sim's B738 has covered about 2,440 ft, and 28R is 5,300 ft down 1L. The coaching file already makes per-type takeoff performance a precondition.

## 10. Commands issued but not yet applied

**Ruling.** A clearance counts from the moment it is issued. The gate reads pending commands for the runway: takeoff, line up, landing family, go-around and cancel.

- `IsReactionDelay` entries count as issued: a pending LUAW is an aircraft taxiing to line up, and a pending landing clearance closes LUAW at OAK.
- A pending cancel or go-around does **not** release anything until the aircraft complies.
- A controller-authored WAIT or BEHIND is not a clearance yet; do not count it. Its own check runs when it fires.
- An aircraft still at the bar in the second its line-up or takeoff clearance takes effect counts as lining up, for the takeoff and landing gates and from the other end.
- Commands still in the transmit queue are invisible on the aircraft. The executor must pass them in, so slice 2's brief has to say so.

**Worked case, OAK 28R.** `CLAND` is issued to an arrival with 4 s of reaction delay left. In that window the LUAW gate must report `LandingClearanceOutstanding`. Reading phases alone, it would line someone up in front of a cleared arrival.

## What the gate table gets wrong or leaves out

- **Intersection departures.** Full length cannot be assumed: K7 and ND12 put aircraft at 28R/E. There the interval is 3 min, not 2, behind B, C or D, and a category I waits 3 min behind E, F, G or H, all timed from the lead being airborne (3-9-7.a). The same intervals apply between parallels under 2,500 ft whose starts are more than 500 ft apart (3-9-7.a.3; 3-9-7.b.2 owes no intersection interval at 500 ft or less): SFO 19L/19R and OAK 10L/10R at full length. A start more than 500 ft from the full length counts as an intersection. Behind a category E only a departure from an intersection owes these (3-9-7.a.2), on a parallel too; behind the other categories, offset thresholds under 2,500 ft owe them at full length (a.3).
- **Touch-and-go and stop-and-go leads and followers** count as intersection departures for wake (3-9-7.a.4 NOTE). The gate does not owe the intersection interval for a lead's lack of a takeoff roll alone: a departure at full length owes the full-length interval (3-9-6), timed from the lead's liftoff or threshold crossing, unless offset thresholds bring in a.3.
- **Opposite direction**, same runway or parallels under 2,500 ft: 4 min behind A, 3 min behind B, C or D as listed (3-9-6.j), I behind E 3 min (3-9-6.k), I behind F or G 3 min on the same runway only (3-9-6.m). On a parallel of 700 ft or more, I behind E waits only when the projected flight paths cross (3-9-6.k).

  A landing is bound by the departed wake as a takeoff is (3-9-6.j and .k), but owes neither the 3-9-6.m interval, which names takeoffs, nor the one behind a category H from an intersection (3-9-7.a.1). Slice 1: block opposite-direction traffic outright.
- **A low approach or go-around ahead** has no takeoff roll time. For distance it is a departure once past the threshold (3-8-2). Until then an arrival ahead that is going around, or means to do something other than land to a full stop, closes the landing gate with no opening time.

  From the other end, a go-around or low approach is opposite-direction traffic short of its landing threshold too, however slowly it flies, until it passes the threshold or turns 30° away. One that ended short of the threshold (a use still to come) counts on the same terms, at most 240 s past the predicted crossing. A turn toward a close parallel is no turn away until that centreline is crossed, and an aircraft holding its place has not turned.
- **Displaced thresholds** (3-9-6.i): only if flight paths cross between an arrival and a departure. State it as not modelled. It should not arise at SFO's 300 ft on the 28s.
- **Go-around protection across runways** (NT4) is not in these gates. 13 makes it a planner constraint; slice 2's brief must carry it, or the AI repeats the notes' most frequent disqualifying error.
- **OAK 10 and 12 count as one runway for jet departures** (SOP 4-1.f), so "same runway" needs a facility lookup.
- **3-10-3.b wake for a lander** behind a departure is an advisory, not an interval. Do not block a landing for it on the same runway.
- **The delegated runway veto** (TL3) belongs to YAAT-4423, but leave a block kind for it.

## Owner rulings

- The AI Tower may clear the next arrival to land while the one ahead is still on the runway, when the lander ahead is predicted fully off it before the follower crosses the threshold. No credit is given for a landing roll distance.
- The AI Tower may cancel a landing clearance to line a departure up (NT6: cancel, "continue", line up, clear again once the departure rolls), only when the arrival is far enough out for the departure to line up and roll. The gate reports the block; cancelling is the planner's lever.
- At SFO the AI Tower relies on full-core safety logic with a ceiling of at least 800 ft and visibility of at least 2 miles. Oakland has none.
- Line up and wait with a downfield crossing in progress follows NT14: allowed when the crossing aircraft is moving and its clear time is predicted.
