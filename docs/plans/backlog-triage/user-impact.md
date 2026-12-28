# YAAT open backlog by user impact (read-only analysis)

## Method and limits
- GitHub: 360 issues by non-owners (340 bot-filed, all from Discord threads; 20 external). Subsystem buckets are my hand classification from titles, so treat counts as approximate. 2 unbucketed (#313, #1352). "90 days" = created since 2026-09-27.
- Backlog: 1868 open issues, 916 of kind/label bug. User signal is a text search, not a read of every issue.
- Ranking is judgement over report counts, ordinary-session visibility, issues closed and workarounds; it is not a computed score. Issue lists are picked from cause groups and titles; descriptions were not re-verified against code.

## Headline
- **No user-reported GitHub issue is open.** Only #1462 (held-departures rundown stale after rewind) and #666 (client test hang) are open, both under the owner's login. So none is waiting outside a release.
- **About 30 of 916 open bugs (3%) show any trace to a user or a live session**: 15 cite a user report or user GitHub number (several only in passing), 15 more cite a bug bundle, recording or coaching session. The rest read as agent-found.
- The only vNext items (10) are solo-scoring, tooling and investigation work; none is a user report.
- Open issues that do come from users and are in no release:
  - YAAT-2950 (Typed VP does not accept the CRC F9 form (BOS*BTV C172/G…)
  - YAAT-804 (AI departure controller vectors or releases radar-vectors…)
  - YAAT-2135 (TAXIAUTO prefers a sidecar preferred taxi route the…)
  - YAAT-2136 (Mark pushback points inside sidecar preferred taxi routes)
  - YAAT-2137 (Sidecar gate information: operators and aircraft types or…)
  - YAAT-2138 (Sidecar gate information: pushback per gate)
  - YAAT-2139 (Hand-drawn curved taxiways in the sidecar that replace…)
  - YAAT-2140 (Sidecar frequency areas: ramp versus ground control)
  - YAAT-2305 (Continue the approach in place for a CAPP combined with…)
  - YAAT-2309 (Rebuilt approach transition descends below the IAF's…)
  - YAAT-675 (Keep a follower on the fillet arc when it re-plans at the…)
  - YAAT-1342 (HoldingInPositionPhase rejection text offers RES, which…). (YAAT-804 and 2305/2309 cite bug bundles
  - 2135-2140 are Discord sidecar ideas.)

## Top 15 by user impact
### 1. Taxi routes wrong, refused, or read back wrong
- Project: Taxi routing and airport layouts + Ground commands. Open: 18. Size: a few fixes (two cause groups for detour connectors and destination-runway bars, one for readbacks).
- User sees: a route that loops the long way, folds back or adds a runway crossing, or a readback that claims a different route or gate.
- Workaround: spell the route out by hand; partial.
- Matching reports: #1055 "OAK ramp: TAXI routes through an occupied stand's parking…"; #1193 "A/C unable to taxi when pushed close to the end of a…"; #1334 "taxi issue"; #1448 "Wildcard taxi to KOAK ramp stands 2* or 3* reports no…"; #395 "Weird taxi route SKW6887"; #235 "Weird taxi route to gate F10 for SFO"
- Issues:
  - YAAT-1623 (TAXI F 28L from SFO's L/F hold short routes west and…)
  - YAAT-409 (HS of a taxiway behind the aircraft folds the route back…)
  - YAAT-919 (Refuse a taxi detour connector that brings in an…)
  - YAAT-932 (Stop a detour connector reusing a taxiway cleared before…)
  - YAAT-1273 (Keep the off-taxiway runway fallback to the named…)
  - YAAT-4136 (Bridge search: a node's summed uncleared-runway run is…)
  - YAAT-863 (Refuse a start-bridge turn-back for a type whose turn…)
  - YAAT-1392 (TAXIAUTO reverses where TAXI refuses a turn about, and…)
  - YAAT-1387 (Keep a route search headingless across a zero-length…)
  - YAAT-1905 (Bare TAXI {rwy} past the bar: test every body part for…)
  - YAAT-1906 (TAXI {route} {rwy} from on the destination runway: stop…)
  - YAAT-865 (Pick a stand's lead-out lane deterministically at a…)
  - YAAT-872 (Keep a zero-length named leg in the shown taxi route)
  - YAAT-817 (Keep the TAXI not-in-route notice when a merge-hold…)
  - YAAT-1244 (Taxi readback claims the gate when the route is cut short…)
  - YAAT-1970 (Stop reading out the runway being left as a crossing in a…)
  - YAAT-2002 (Keep cleared M1 in the readback of TAXI M4 M1 M2 $2 at…)
  - YAAT-1323 (Pin the taxi readback cover rule's edge cases: shared…)

### 2. Aircraft stop in the wrong place at hold bars and crossings, including auto-cross
- Project: Hold shorts and runway crossings. Open: 20. Size: a few fixes (three groups: auto-cross at KSFO, nose-only judging, bar binding).
- User sees: aircraft resting inside or far short of the hold line, stuck on or past a runway with auto-cross, or a command answered OK that does nothing.
- Workaround: BREAK or WARP; #1356 shows even those failed once.
- Matching reports: #1356 "N7LJ stuck at the far-side runway hold-short bar at OAK;…"; #1195 "A/C Held short of the runway on the inside of the hold…"; #1423 "Arrival goes around on a 1 nm final for a downfield…"; #54 "bug: SFO - Aircraft holding short of runway are not…"; #314 "SFO - auto crossing runway not working"; #190 "Aircraft pass the hold short line and cross the runway to…"
- Issues:
  - YAAT-3851 (CROSS 19R on a route that ends at 19R's bar crosses the…)
  - YAAT-3852 (TAXI to a departure runway under auto-cross All stops…)
  - YAAT-3853 (Switching auto-cross from All to Off during a taxi leaves…)
  - YAAT-3854 (TAXI from a hold short with auto-cross Off stops at the…)
  - YAAT-3867 (CROSS is refused after HS of the runway a no-destination…)
  - YAAT-410 (Start-node hold aims the centre, not the nose;…)
  - YAAT-1542 (Keep a wide type's wingtip, not only its nose, short of…)
  - YAAT-1757 (Measure a follower's clearance past a hold bar from the…)
  - YAAT-1809 (Make the two G8 fouling judges (FollowingPhase,…)
  - YAAT-3336 (Runway occupancy places a held aircraft half a length too…)
  - YAAT-3572 (Read the nose against hold-short paint whenever the gear…)
  - YAAT-3573 (Judge a hold-short stop by every part of the aircraft,…)
  - YAAT-408 (Taxiway hold short binds at a fillet tangent cut and…)
  - YAAT-468 (Stop at a hold-short bar the parser places at the…)
  - YAAT-471 (Stop on the taxiway centreline at a node-only hold short…)
  - YAAT-583 (Restore the junction target when a hold short ahead is…)
  - YAAT-1704 (No-destination TAXI ... HS J builds a second J hold 23 ft…)
  - YAAT-3586 (CROSS given after a HOLD at a runway hold short leaves…)
  - YAAT-1341 (Reject a CROSS whose runway the aircraft has already…)
  - YAAT-3025 (Let TAXI F2/C2 from line-up-and-wait leave past its own…)

### 3. CRC STARS / ERAM / ASDE-X display and handoff faults
- Project: Server: CRC, ERAM, vEDST and rooms + coordination. Open: 17. Size: a few fixes. Biggest report area (79 reports, 30 in 90 days).
- User sees: a STARS entry refused, a missing conflict alert, stale or ghost targets and strips, or ???? in a flight-plan echo. The student sees these directly.
- Workaround: mostly none for the student; reconnect for stale state.
- Matching reports:
  - #1451 "STARS: typing a runway (29L) and slewing a target is…"
  - #1452 "STARS ATPA cone shows for aircraft far apart vertically…"
  - #1453 "STARS: typing a callsign and slewing its target does not…"
  - #1455 "STARS position list omits the intra-facility routing…"
  - #1463 "ERAM controller list shows ZSE sector 14 as C14 when…"
  - #1405 "A student's point-out is dropped at once, as if…"
  - #1407 "CRC STARS: after a Shift+F12 sector switch the old…"
  - #1408 "CRC rundown: active lists do not appear for a position…"
  - #1411 "CRC rundown: recalling an RD already in the list adds a…"
  - #1469 "vTDLS: deleting an aircraft leaves its entry stuck in the…"
- Issues:
  - YAAT-3804 (Read a digit-sector TCP such as NCT 95 as a handoff in a…)
  - YAAT-3619 (Send STARS conflict alerts to every STARS display a CRC…)
  - YAAT-3620 (Unsubscribe only the CRC topic instance for the facility…)
  - YAAT-3621 (Re-send the ERAM data block flash after an inter-facility…)
  - YAAT-4022 (Check a CRC STARS delta handoff against the facility the…)
  - YAAT-3715 (AS and scenario load give a no-TCP tower student…)
  - YAAT-2840 (CRC rundown: a bare FLID can delete a sent item on…)
  - YAAT-2841 (CRC: binding an already-active lobby client into a room…)
  - YAAT-4234 (CrcBroadcastService drops an airport's queued ASDE-X/SAID…)
  - YAAT-4197 (CRC STARS ghost delete bypasses RemoveFromWorld, skipping…)
  - YAAT-2242 (Mark the vTDLS item changed when the beacon code is…)
  - YAAT-1122 (Releasing a stale CRC connection deletes the reconnected…)
  - YAAT-3808 (Terminal flight-plan echo shows ???? for an empty…)
  - YAAT-2930 (Skip held STARS line numbers when the counter wraps past…)
  - YAAT-3258 (Check whether parking a ghost datablock lets the airport…)
  - YAAT-2848 (Clear the coordination floor mark on landing)
  - YAAT-3035 (Auto-acquire a departure only when it squawks its…)

### 4. Pattern aircraft ignore an assigned altitude or overshoot final
- Project: Traffic pattern and airborne FOLLOW. Open: 18. Size: a few fixes (three cause groups).
- User sees: a C172 descends or climbs through the altitude given, S-turns onto final, overshoots the centreline, or keeps an old heading or approach after going around.
- Workaround: re-issue the altitude or vector; overshoot has none.
- Matching reports: #1454 "Visual approach 29R at FAT turns back to a downwind…"; #1456 "ATC-assigned altitude restriction on pattern entry/visual…"; #1357 "N80ZU goes around for N342T, which took off from 28R with…"; #136 "Planes not following the pattern after given a enter…"; #228 "Trying to switch runways on short final really breaks…"
- Issues:
  - YAAT-1500 (Fly a CM/DM given during a FOLLOW on every join and…)
  - YAAT-2255 (Keep an assigned altitude below field+400 ft at liftoff…)
  - YAAT-2257 (CTO MRC then CM ... OR BELOW: the departure never turns…)
  - YAAT-1085 (Climb a pattern go-around with a heading to pattern…)
  - YAAT-2726 (A 360 or S-turn in the pattern drops a controller…)
  - YAAT-4288 (A 360 on a closed-traffic upwind or crosswind drops the…)
  - YAAT-3154 (No turn lead onto final: aircraft overshoot the…)
  - YAAT-3156 (A single on downwind reaches the 300 ft gate still in its…)
  - YAAT-3157 (PatternEntry S-turns in to a standard downwind offset…)
  - YAAT-3810 (CVA left-traffic circuit from past the departure end…)
  - YAAT-1816 (Descend toward pattern altitude on base when the base leg…)
  - YAAT-1821 (Reach pattern altitude well before the entry when a VFR…)
  - YAAT-2425 (MNA re-plans the downwind descent to the unled base…)
  - YAAT-955 (Clear the assigned heading at every other off-vector site…)
  - YAAT-1084 (Clear the approach clearance on a bare go-around that…)
  - YAAT-1090 (Clear armed pattern and midfield reports when an aircraft…)
  - YAAT-2054 (Clear a queued next-circuit pattern modifier when the…)
  - YAAT-1844 (Take the pattern fixes off the route when a CM or DM ends…)

### 5. Approach clearance does not intercept, or rebuilds wrong
- Project: Approaches and holds. Open: 14. Size: one fix for YAAT-4257, then a few.
- User sees: CAPP never captures the localizer (YAAT-4257, OAK I30), steepens after capture, dips below the IAF altitude, or a go-around behaves differently by route.
- Workaround: re-vector and clear again.
- Matching reports: #1388 "An arrival joining the 30L approach turns direct BORED…"; #1380 "Solo: an aircraft cleared for the approach (CAPP, EAPP)…"; #1381 "Solo: arrivals keep asking for lower (check the YAAT-2249…"; #101 "Aircraft not Joining ILS 12 approach"; #98 "When aircraft cant intercept at the current heading they…"
- Issues:
  - YAAT-4257 (CAPP I30 OAK on a 30-degree intercept 7.5 nm out never…)
  - YAAT-3754 (Keep the intercept spacing ceiling at or above Vapp for…)
  - YAAT-3778 (Scale InterceptCoursePhase's capture lead with the…)
  - YAAT-3791 (Predict the intercept timeout for a JLOC/JFAC flown on…)
  - YAAT-3793 (Report the overshoot of a vectored CAPP that carries a…)
  - YAAT-2424 (Stop a localizer intercept steepening to about 40 degrees…)
  - YAAT-2305 (Continue the approach in place for a CAPP combined with…)
  - YAAT-2309 (Rebuilt approach transition descends below the IAF's…)
  - YAAT-1854 (Decide what a HOLD or a different approach does to a…)
  - YAAT-3163 (Clear an approach clearance's capture fields when the…)
  - YAAT-3726 (A ceiling below the missed-approach trigger completes the…)
  - YAAT-3759 (Fold GA with an altitude on the leading-WAIT and…)
  - YAAT-3774 (Use a CA or VA first leg's altitude when the missed fixes…)
  - YAAT-4201 (Go-around and direct-to disagree on where inside the FAF…)

### 6. SID/STAR legs flown wrong; climb via kept or lost
- Project: SIDs, STARs and climb/descend via. Open: 19. Size: a project (departure leg flying).
- User sees: a departure turns early or skips a leg, levels off at a dropped altitude, or a descend/climb-via speed or altitude is ignored.
- Workaround: vector around it.
- Matching reports: #1410 "LOUPE1 departure turns far too early and skips the 120…"; #1401 "LV 011 FH 329; JRADO SNS264; DCT SHOEY: the departure…"; #1395 "Aircraft with descend via clearance begin descent too…"; #1383 "Aircraft on the BRIXX star go direct the field instead of…"; #289 "NUEVO8 DP out of OAK turns left immediately after…"; #130 "VFR Departures from 28R are turning too soon"
- Issues:
  - YAAT-1483 (Sequence a SID's heading-to-intercept leg when the next…)
  - YAAT-1795 (Sequence a VR leg whose radial is already passed at the…)
  - YAAT-1798 (Convert departure course legs with the published…)
  - YAAT-2446 (Fly an FM leg as a course over the ground, not a heading)
  - YAAT-3961 (ODP course legs: judge 'established' by track, not…)
  - YAAT-4029 (Check a SID's turned DF fix reached during the turn is…)
  - YAAT-1836 (Fly a SID's published coded-leg speeds in the departure…)
  - YAAT-1479 (Cancel a climb via when a SID departure is vectored off…)
  - YAAT-1824 (Decide what a HOLD does to a climb via still in force…)
  - YAAT-1822 (Check in 'level' at a climb via top when the route…)
  - YAAT-3104 (A vector that drops the route leaves the aircraft level…)
  - YAAT-3536 (Measure the IFR 400 ft departure turn gate from the…)
  - YAAT-3537 (Honour a DP's published initial turn altitude above 400 ft)
  - YAAT-3925 (The departure procedure starts at field elevation + 400…)
  - YAAT-2652 (Hold the deferred departure turn below the IFR 400 ft…)
  - YAAT-1845 (Plan a controller descent crossing on a SID departure)
  - YAAT-1870 (Hold a SID departure under an ATC ceiling below its…)
  - YAAT-2739 (Keep published at-or-below STAR speeds on the spawned…)
  - YAAT-3581 (DVIA SPD without a fix silently drops the speed)

### 7. Queued, delayed, WAIT and preset commands run wrong
- Project: Command parser and queue. Open: 20. Size: a few fixes (four cause groups).
- User sees: a later command overtaken or cancelled by an earlier delayed one, part of a chain silently dropped but read back, or a scenario preset losing its condition.
- Workaround: send commands one at a time; presets cannot be worked around in a shared scenario.
- Matching reports: #1400 "Preset AS 1Z RD PMRY fails with 'No active position', and…"; #1418 "A preset refuses server-applied commands such as DA…"; #1420 "A typed WAIT N; HO wipes the aircraft's queued preset…"; #1401 "LV 011 FH 329; JRADO SNS264; DCT SHOEY: the departure…"; #286 "Hung up preset commands"
- Issues:
  - YAAT-2296 (A reaction-delayed command that later fails still answers…)
  - YAAT-3828 (A WAIT sent after a still-delayed instruction fires first…)
  - YAAT-3836 (A delayed altitude expedite wipes a vertical conditional…)
  - YAAT-3848 (Reaction delay: three quick commands can report a false…)
  - YAAT-3860 (SPDN is cancelled by an older approach or via clearance…)
  - YAAT-3204 (A WAIT EAPP firing on the same sub-tick after a WAIT CAPP…)
  - YAAT-525 (FOLLOWG then CROSS on an aircraft with no taxi route…)
  - YAAT-1075 (Check every command of a block against the phase, not…)
  - YAAT-1889 (Dry-run a queued or conditional block as a unit when it…)
  - YAAT-3576 (A queued block whose apply fails under a phase stays…)
  - YAAT-3707 (PA beside EF or CLAND in the pattern is dropped but still…)
  - YAAT-3721 (Find the fired block by position in the HS-before-route…)
  - YAAT-2879 (Hoist a preset's leading AS in the call-up classifier,…)
  - YAAT-3873 (A command after the comma in AT {fix} HO {position}, ……)
  - YAAT-3875 (A typed SAY with ", at {fix}" in its text is cut at the…)
  - YAAT-2236 (Enforce the VFR-only command policy at Sim dispatch, not…)
  - YAAT-2950 (Typed VP does not accept the CRC F9 form (BOS*BTV C172/G…)
  - YAAT-2957 (Typed DA ignores the facility scratchpad length that CRC…)
  - YAAT-3132 (Hold a WAIT-led line that mixes coordination or TDLS…)
  - YAAT-3170 (Inline WAIT with fractional seconds is read as AT {n})

### 8. Arrivals go around (or fail to) because runway occupancy is judged wrong
- Project: Runway safety and solo scoring. Open: 12. Size: one group fix (occupancy lifetime) plus a few.
- User sees: a go-around for traffic that is already clear, or a clearance with no warning about a stopped aircraft.
- Workaround: re-clear; disable nothing else known.
- Matching reports: #1423 "Arrival goes around on a 1 nm final for a downfield…"; #1443 "Arrivals go around for a runway occupant that is clearing…"; #1440 "ASDE-X raises a spurious runway 1L occupied warning at…"
- Issues:
  - YAAT-1369 (Keep an airborne departure a runway user until it crosses…)
  - YAAT-1336 (Check a departure between 400 ft and the runway end still…)
  - YAAT-1474 (Runway occupancy drops a crossing aircraft before its…)
  - YAAT-4249 (An exiting arrival still rolling on the runway reads as…)
  - YAAT-1971 (Judge a stopped exit and the hold after it against the…)
  - YAAT-816 (Judge only the nose on the approach to an uncleared hold…)
  - YAAT-3343 (Live traffic: a phase-less aircraft rolling out after…)
  - YAAT-1377 (Judge an airborne option's opposite direction by track,…)
  - YAAT-3733 (Send an arrival around for an exiting leader commanded to…)
  - YAAT-1371 (Project a braking stop-and-go to its stop before judging…)
  - YAAT-699 (Warn on a landing clearance behind an arrival stopped on…)
  - YAAT-1218 (Takeoff clearance warns about traffic holding in position…)

### 9. Pushback ends in the wrong place or is refused
- Project: Pushback, tug moves and stands. Open: 10. Size: a few fixes.
- User sees: PUSH/PUSHP stops short or past the taxiway, ends about 30° off, tows across another taxiway, or gives a generic refusal.
- Workaround: PUSH with a facing or WARP. The contact-floor rework (YAAT-4238 group, in flight) is mostly KSFO standoffs found by agents, not reported.
- Matching reports: #1447 "PUSH TE FACE S from a KOAK ramp stand is refused as…"; #1424 "PUSHP Command - Push onto taxiway past…"; #162 "Aircraft doesn't push back all the way to the specified…"; #1196 "A/C got stuck on another at the gate when instructed to…"; #233 "Spot issues with push to 5A in SFO"
- Issues:
  - YAAT-746 (Stop the SFO G13S/G14T PUSH B5 target short of taxiway B)
  - YAAT-861 (Bound the alongside push search so SFO G3's bare PUSH B…)
  - YAAT-884 (PUSH B FACE SW from SFO G10 holds 113 ft off taxiway B)
  - YAAT-3391 (PUSHP: refuse a too-sharp turn and a search-limit miss…)
  - YAAT-3415 (PUSHP clearance warning measures along the push taxiway,…)
  - YAAT-3417 (Check PUSH side-taxiway moves for the stop overshoot…)
  - YAAT-3753 (Resolve the PUSHP stop on the same stop line the last leg…)
  - YAAT-3755 (PUSHP on a densely drawn curve: the all-stub fallback…)
  - YAAT-501 (Live PUSH onto a taxiway can tow across other…)
  - YAAT-737 (Keep a stand occupied by a tow until the tow leaves it)

### 10. Ground deadlocks and head-ons between moving aircraft
- Project: Ground traffic: follow, give-way and conflicts. Open: 16. Size: a project.
- User sees: two aircraft stop facing each other for good, one drives through another, or a give-way never releases.
- Workaround: BREAK, DEL or WARP.
- Matching reports: #1196 "A/C got stuck on another at the gate when instructed to…"; #222 "Pushback from gate 25 at Oakland requires BREAK when…"; #224 "Weird routing bug when one aircraft is stopped behind the…"; #1144 "Weird FOLG Route/Interaction"
- Issues:
  - YAAT-911 (Stop a taxiing aircraft before it drives head-on into a…)
  - YAAT-4198 (Head-on on a single taxiway: the right-of-way aircraft…)
  - YAAT-2126 (Keep a deferred give-way waiting when its taxi route…)
  - YAAT-1587 (Judge a deferred GIVEWAY PUSH on the path the push would…)
  - YAAT-1588 (Break a mutual give-way between a deferred GIVEWAY and a…)
  - YAAT-3602 (GIVEWAY stopped-traffic call from ground phases other…)
  - YAAT-2016 (Break the tie when a pushing and a taxiing aircraft yield…)
  - YAAT-690 (Resolve a tail-to-tail pair of pushing aircraft that hold…)
  - YAAT-837 (Brake a yielding taxiing aircraft to a stop instead of…)
  - YAAT-1298 (A taxiing aircraft at rest behind stopped traffic speeds…)
  - YAAT-1316 (Close the ground-conflict carry and trail-stop gaps the…)
  - YAAT-3916 (The taxier's predicted swept path fouls parked neighbours…)
  - YAAT-3917 (TAXI A after a push at KSFO E3K beside E2 turns within…)
  - YAAT-3928 (A held push given TAXI while the aircraft beside it holds…)
  - YAAT-3930 (A taxier held in the give-way wedge with a push gets no…)
  - YAAT-4168 (Old pushback rules deadlock a vacating taxier already…)

### 11. Taxiing aircraft turn, spin or crawl oddly
- Project: Taxi navigator: speed, braking and turns. Open: 15. Size: a few fixes.
- User sees: off-centreline turns, speed falling to 1-2 kt, SPD or EXP ignored.
- Workaround: partial (SPD, re-taxi).
- Matching reports: #1430 "Taxi crawls through gentle curves at KSFO: the L-F…"; #1431 "AAL436 spins in place when told LUAW short of KSFO 28L"; #240 "N346G is spinning a lot and getting dizzy"; #165 "My head is spinning and so is SKW3404"; #161 "Weird spin when aircraft already pointing in the right…"
- Issues:
  - YAAT-467 (Lay a taxi turn from rest at a junction node so it…)
  - YAAT-2750 (End a taxiing aircraft's entry-alignment slow turn on the…)
  - YAAT-685 (Join a fillet arc at the aircraft's true distance after a…)
  - YAAT-1883 (Solve the mid-curve entry alignment turn toward the…)
  - YAAT-2110 (Measure a C208 taxi-out from OAK PCM1 past an occupied…)
  - YAAT-912 (Make the rolling turn-about verdict independent of where…)
  - YAAT-1974 (Judge a rolling turn about on a runway one way at the…)
  - YAAT-510 (Rolling re-route back through a bar it faces away from…)
  - YAAT-3879 (Taxiing aircraft passes a held one at an angle beside its…)
  - YAAT-3471 (Taxi target speed collapses to 1-2 kt when a node is…)
  - YAAT-314 (Ground paths that set taxi speed instead of braking to it…)
  - YAAT-860 (Let ClearRunwayPhase and FollowingPhase honour SPD and…)
  - YAAT-868 (Keep the gap expedite across a taxiway hold short between…)
  - YAAT-1308 (Keep corner limits above the setup ceiling when a ground…)
  - YAAT-1994 (Stop corner-capping opposite-sign centreline jogs (LAX…)

### 12. EXIT accepted then ignored; wrong exit or overrun
- Project: Runway exits and landing rollout. Open: 12. Size: a few fixes.
- User sees: "exit at J" is read back and not flown, or a refusal says no exit ahead when there is one; one B738 rolls off the end of OAK 28R.
- Workaround: re-issue EXIT early; overrun has none.
- Matching reports: #1467 "Aircraft unable to `exit` on runway"; #1429 "Landing aircraft turn off KSFO 28R onto T too slowly…"; #134 "Jets exiting OAK 28L at the wrong spot"; #118 "Investigate why N70CS exited left off 28R"; #52 "bug: SFO - Landing jet aircraft on 28R/28L exit at P"
- Issues:
  - YAAT-3023 (Fly or refuse an EXIT given on the runway-exit hand-off…)
  - YAAT-3024 (Say unable to an EXIT naming nothing ahead instead of…)
  - YAAT-1293 (Refused standard exit says 'no exit ahead' while the…)
  - YAAT-1286 (Give up a CLANDF forced exit once the aircraft is past…)
  - YAAT-376 (Uninstructed missed-exit exclusion keys on Path[0], not…)
  - YAAT-469 (Use one high-speed exit angle threshold for turn-off…)
  - YAAT-513 (Fly the acute runway turn-off onto J along its fillet,…)
  - YAAT-1281 (SFO exits list shows Q at K's 28R bar and H/A1 off 19L…)
  - YAAT-236 (B738 rolls past the end of OAK 28R
  - a cleared follower…)
  - YAAT-353 (Stop a landed aircraft re-accelerating on the exit route…)
  - YAAT-2194 (Clear an arrival's landing clearance once it has landed)
  - YAAT-694 (Clear a finished departure taxi route so rollout HS,…)

### 13. Readbacks missing, doubled or missing a clause
- Project: Pilot readbacks and phraseology. Open: 12. Size: two or three group fixes.
- User sees: in solo or TTS, a command in a chain is not read back, a refusal is silent, or LAHSO/PTAC wording is wrong.
- Workaround: text terminal still shows the truth; students training by ear cannot.
- Matching reports: #211 ""Report" command"; #68 "Read out of what approach the aircraft is cleared for"
- Issues:
  - YAAT-3444 (A refused tower-driver sibling command is likely read…)
  - YAAT-3704 (Read back a DEPART that sits in a later or triggered block)
  - YAAT-3705 (Match each handler readback to the command that built it,…)
  - YAAT-3708 (Read back a tower-path sibling's handler readback without…)
  - YAAT-1421 (Speak a pilot's unable line when a chained command is…)
  - YAAT-3121 (A deferred clearance that fails when it fires gets the…)
  - YAAT-3523 (Voice a short pilot reason in solo unable replies, not…)
  - YAAT-1091 (LAHSO readback says "hold short runway" without "of")
  - YAAT-1092 (PTAC readback omits "until established")
  - YAAT-1128 (Speak the distance condition in a SPD ... UNTIL n readback)
  - YAAT-1129 (Read back an expedite to the present altitude without a…)
  - YAAT-1793 (Read back the pattern altitude of a CTO closed-traffic…)

### 14. Views keep stale state or draw a different route
- Project: Client UI: views, menus and windows. Open: 12. Size: two group fixes.
- User sees: after rewind or a scenario change old assignments and tracks linger; the ground overlay draws a route the aircraft will not fly.
- Workaround: restart the client or ignore the overlay.
- Matching reports: #1469 "vTDLS: deleting an aircraft leaves its entry stuck in the…"; #402 "In DCNF F datablock was dragged by a departure"; #350 "Ground View forgets custom datablock position when…"
- Issues:
  - YAAT-3119 (Rewind leaves the client's RPO assignment map stale)
  - YAAT-2369 (Clear every view's per-track state when a recording…)
  - YAAT-733 (Close or clear the Flight Plan Editor whenever the…)
  - YAAT-2882 (Clear the hold-for-release rundown when a scenario is…)
  - YAAT-196 (Draw the server's remaining line-up instead of…)
  - YAAT-436 (Draw the ground overlay for a ramp-only taxi route)
  - YAAT-444 (Stop drawing the far-end turn-about overlay during a…)
  - YAAT-950 (Pass a clearance's hold shorts to the client's taxi route…)
  - YAAT-2015 (Draw the past-spot line-up's lane, outbound and…)
  - YAAT-2765 (Main aircraft list: a saved sort can restore reversed…)
  - YAAT-3834 (Aircraft List: wrap a long pending command in the…)
  - YAAT-3835 (Aircraft List: keep a row one line high when an aircraft…)

### 15. Speech recognition gets altitudes and callsigns wrong
- Project: STT tuning. Open: 8. Size: a few fixes.
- User sees: altitudes under 1,000 ft become 100 times too high; a clause is dropped silently.
- Workaround: type the command. No user has reported speech accuracy (the one link is the solo feature request).
- Matching reports: #154 "VFR cold calls / solo mode"
- Issues:
  - YAAT-4038 (Speech maps altitudes under 1,000 ft for CM, DM and CFIX…)
  - YAAT-345 (STT: "climb via … except maintain 220 knots" maps the…)
  - YAAT-226 (RTIS type slot takes a stray word
  - LLM prompt renders…)
  - YAAT-3878 (A plain-language line drops a clause it does not…)
  - YAAT-1594 (Context decoder: a wake-turbulence advisory's trailing…)
  - YAAT-1597 (Context decoder: a frequency heard without 'point' after…)
  - YAAT-1709 (Accurate STT: say again on a near-tie between two room…)
  - YAAT-1711 (Accurate STT: handle a restated callsign (United…)

## Worth a look, below the cut
- Scenario loading and spawning (13 reports, 4 recent, few open): YAAT-2361 (STAR spawn route drops the published fly-over flag on its…); YAAT-3124 (A scenario spawn on a STAR runway transition leaves the…); YAAT-2146 (Check that ADD attaches the layout of the aircraft's own…); YAAT-3281 (Overlapping scenario loads can swap the pending scenario…); YAAT-1591 (Check the generator's fallback callsigns against the…); YAAT-4273 (Sweep every vNAS training scenario headless with no AI…).
- Weather (includes #1470 area): YAAT-4184 (Live weather for ZUA: no ARTCC boundary, so the GFS grid…); YAAT-4185 (FD winds-aloft fallback is dead: AWC retired the…).

## Deprioritise or cancel in bulk (many open, few or no user reports)
| Project | Open | Bugs | User reports |
|---|---|---|---|
| Docs, agent tooling and repo hygiene | 75 | 10 | none |
| Client-driver MCP and automation pipe | 72 | 32 | none: an internal agent tool |
| STT tuning | 67 | 28 | none |
| Test fixtures and harness | 59 | 17 | none |
| YAATEdit in YAAT | 52 | 24 | none |
| Solo training: simulated controllers and call-ups | 48 | 16 | 2 |
| Controller-AI coaching | 47 | 4 | none |
| Replay, snapshots and recordings | 42 | 30 | 5, mostly feature requests |
| Gate, test-all and CI runs | 33 | 9 | none |
| Crossing speeds and speed revert | 28 | 20 | none counted |
| Direct-to, CFIX and crossings on approach | 26 | 13 | 3 |
| Navigation data and route geometry | 26 | 15 | 2 |
| GuideCapture, release and Discord tooling | 22 | 11 | none |
| YAAT Scope | 76 | 15 | 8, all feature/ERAM/EuroScope (a roadmap, not defect load) |

Also inside ranked projects: the ODP work (cause groups under SIDs: YAAT-3910, 3929, 3947, 3969, 3986, 3991, 3994 (textual and runtime ODP edge cases)) and the in-flight ground contact-floor slices have no user report behind them. Candidates to keep from the bulk list: YAAT-4038 (speech altitude 100x), YAAT-4185 is weather and listed above.

## User reports by subsystem (all issues / bugs; all time and last 90 days)
| Subsystem | All | All bugs | 90d | 90d bugs |
|---|---|---|---|---|
| Server: CRC/ERAM/vStrips/TDLS | 79 | 67 | 30 | 26 |
| Client UI (views/menus/windows/favorites) | 77 | 33 | 23 | 8 |
| Taxi routing and airport layouts | 28 | 26 | 10 | 8 |
| Hold shorts and runway crossings | 21 | 15 | 4 | 2 |
| Command parser and queue | 18 | 12 | 5 | 4 |
| SIDs, STARs, via | 17 | 16 | 5 | 4 |
| Traffic pattern and airborne FOLLOW | 16 | 10 | 4 | 2 |
| Approaches and holds | 15 | 12 | 3 | 3 |
| Scenarios, spawning, fleets | 13 | 10 | 4 | 4 |
| YAAT Scope (ERAM/EuroScope) | 8 | 4 | 8 | 4 |
| Runway exits and landing rollout | 8 | 5 | 2 | 2 |
| Speed and performance | 7 | 5 | 2 | 1 |
| Taxi navigator | 7 | 7 | 2 | 2 |
| Pushback, tug moves and stands | 7 | 5 | 2 | 1 |
| Pilot readbacks / SAY | 6 | 1 | 0 | 0 |
| Ground commands: grammar/readbacks | 6 | 5 | 3 | 2 |
| Replay/recordings | 5 | 1 | 0 | 0 |
| Weather and winds | 4 | 2 | 2 | 1 |
| Direct-to / CFIX | 3 | 3 | 2 | 2 |
| Other/bot | 2 | 1 | 0 | 0 |
| Solo training call-ups | 2 | 2 | 1 | 1 |
| Coordination/auto-track | 2 | 2 | 0 | 0 |
| Ground traffic: follow/conflicts | 2 | 2 | 1 | 1 |
| Nav data and route geometry | 2 | 1 | 1 | 1 |
| Runway safety and solo scoring | 2 | 2 | 2 | 2 |
| Live traffic | 1 | 1 | 0 | 0 |
