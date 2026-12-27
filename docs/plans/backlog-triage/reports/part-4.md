PROTOCOL: 1 overlay: none (no docs/agents/explore.md), read CLAUDE.md; 2 README: skipped, the task is triage over issue text that already names files; 3 Task Index: skipped, same reason; 4 design docs: skipped, rulings read from issue descriptions and a few comment threads; 5 source: done, targeted rg and reads on the fix and duplicate candidates; 6 tree search: done (git log of both repos since 2026-09-01 for all IDs, title/description similarity against the open-team list).

# YAAT-4278 part 4: 189 open bugs, all descriptions read

All seven projects are covered. No commit since 2026-09-01 in either repo names one of these IDs as a fix (the hits are "docs:" plan snapshots), so "likely fixed" rests on targeted code checks, not on every issue: most issues were not re-checked against current code. Code cites are for X:/dev/yaat main.

## Ground traffic: follow, give-way and conflicts

### 1. CAUSE GROUPS

- **Deferred GIVEWAY judged off the wrong model**: A deferred GIVEWAY sets no hold and falls back to the bearing check (FlightPhysics.IsGiveWayMet, SimulationEngine.DeferredCommands.IsGiveWayDeferredMet, which reads TaxiCommand only). 2003 and 2011 are in Ground commands. Members: YAAT-2126, YAAT-1587, YAAT-1588, YAAT-3602, YAAT-2003, YAAT-2011.
- **FOLLOWG/HOLD/CROSS read the stale assigned taxi route**: Under a follow the handlers and CrossingTargets use AssignedTaxiRoute, not the driven route (FollowerRouteOf / DrivenRouteOf / ActiveOrStoredTaxiRoute). 1410 is in Ground commands. Members: YAAT-1535, YAAT-1538, YAAT-1774, YAAT-1410.
- **FollowingPhase runway-clearing route**: FollowingPhase BuildClearingRoute / NextEdgeAway / ClearingTrafficAhead. Members: YAAT-507, YAAT-508, YAAT-765.
- **Follow re-plan and merge rules**: FollowRoutePlanner (StartOf, LeadRouteMatchesPath, head-on merge at the lead path end). Members: YAAT-675, YAAT-564, YAAT-1391.
- **CrossingRunwayPhase built slice under HOLD**: CrossingRunwayPhase re-plan and end-at-rest on a follow break-off. Members: YAAT-1540, YAAT-1546, YAAT-1996.
- **Ground speed limit applied as a one-pass clamp**: A 0 kt limit is applied instantly (FlightPhysics speed update; trail match unfloored). Members: YAAT-837, YAAT-1316, YAAT-1298.
- **Head-on: nothing stops the moving aircraft**: GroundConflictDetector gives no limit to a taxier driving head-on into one already stopped. Check 911 and 4198 after YAAT-4238 lands. Members: YAAT-911, YAAT-4198.
- **Mutual yield with no tie-break**: Two ground aircraft each hold for the other. 690 and 2016 are pusher pairs; 1588 is deferred versus hold. YAAT-3942 is the planned breaker, but its debugger comment says standing cycles are hard by geometry. Members: YAAT-690, YAAT-2016, YAAT-1588.
- **Predicted taxi path differs from the flown one**: Predicted sweeps (TaxierPathAhead, TugTaxiOutCheck stand-in route) disagree with what the navigator flies. 3923 is in Pushback. Members: YAAT-3916, YAAT-3917, YAAT-3923.

### 2. DUPLICATES

- Keep YAAT-4248, duplicate YAAT-4242. Cross-project (Ground traffic keeps, Pushback dup). 4248: "rerouting FFT756 (TAXI A M1 1L) makes it overlap SKW6887 during its turn-about". 4242: "TAXI A M1 1L to FFT756 at the standoff (t=290) makes it turn about, and the swing overlaps SKW6887". Both from the YAAT-4238 debugger; 4248 carries the owner rulings. Copy 4242's "6 passes at about 2 kt" across.

### 3. LIKELY FIXED

none

### 4. DECIDE ITEMS

- YAAT-3917: Should a taxier whose flown turn enters a parked aircraft's floor be held, or should the push end further back? Options: (a) Hold the taxier; (b) End the push further back. Recommended: none stated; measure 3916 first.
- YAAT-1538: After HOLD drops an armed follow, what does CROSS do? Options: (a) Cross at the held bar and stop clear; (b) Refuse with "request taxi instructions". Recommended: none (issue says owner decides).
- YAAT-2126: What happens to a deferred give-way whose taxi route stops building? Options: (a) Keep waiting on the last route judgement; (b) End with an "unable" the instructor sees. Recommended: either; issue rules out release on geometry alone.
- YAAT-675: Should a re-plan at an arc start begin at the junction behind, or at the arc ahead? Options: (a) Junction node; (b) The arc about to be driven, so the fillet is flown. Recommended: the arc (the issue title); the settled ruling covers only the test scope.
- YAAT-1391: What does a follower do when the lead route ends facing it? Options: (a) Refuse the merge; (b) Re-plan to another merge. Recommended: none; needs aviation-sim-expert.
- YAAT-838: Should obstacles on runway pavement that no phase marks as runway users be excluded from the runway-user closing-check skip? Options: (a) Include physical obstacles; (b) Leave as is. Recommended: include; needs aviation review.
- YAAT-1316: How does a taxiing trailer brake onto a stopped leader? Options: (a) Curve-limited braking like crossers; (b) Floored firm-rate stop. Recommended: none; needs aviation ruling.
- YAAT-690: How should a mutually held pusher pair resolve? Options: (a) Losing tug pulls back toward its start; (b) Only raise an anomaly / RPO line. Recommended: pull back (issue "Wanted").

### 5. CANCEL CANDIDATES

none

## Pushback, tug moves and stands

### 1. CAUSE GROUPS

- **Contact-floor rework (in flight)**: Parent YAAT-4226 and its children: released goers judged at real contact. Already one work stream; leave as is. Members: YAAT-4226, YAAT-4238, YAAT-4251, YAAT-4252, YAAT-4253, YAAT-4254, YAAT-4265, YAAT-4285, YAAT-4239.
- **Pair gets no limit or no outline check**: ClassifyPair Stationary applies nothing; a crosser and a rerouted turn-about are not outline-checked. Members: YAAT-4240, YAAT-4241, YAAT-4248.
- **Parked-neighbour judgement: planner versus detector re-sweep**: TugMovePlanner sweep against GroundConflictDetector TugMoveSweep / PushStandWait sampling and closing gate. Members: YAAT-3871, YAAT-3886, YAAT-3888, YAAT-3890, YAAT-3892.
- **KSFO F6/F7 simultaneous-push standoff**: Same fixture (Yaat3906SimultaneousPushTests): held push will not move, no warning line, heading flicker. Members: YAAT-3928, YAAT-3930, YAAT-4093.
- **Old pairwise pushback rules still reached**: Pairs that drop out of the swept-path call fall back to ResolvePushbackYield / ResolvePushbackSide. YAAT-4150/4151 are Done and these rules are still in GroundConflictDetector.cs. Members: YAAT-4168, YAAT-4214.
- **Stand occupancy recorded at command time**: ParkingSpot is set to the destination when the tow is commanded (GroundCommandHandler.SetParkingSpotAtEnd). Members: YAAT-737, YAAT-3891.
- **PUSHP stop computation and refusals**: GroundCommandHandler.PushPast.cs stop line, gap check and refusal wording; 3417 is the same overshoot rule on PUSH side moves (TugMovePlanner). YAAT-3416 (project Backlog) belongs here. Members: YAAT-3391, YAAT-3415, YAAT-3417, YAAT-3753, YAAT-3755.
- **Push end pose against the target taxiway**: TugMovePlanner taxiway goal: stops too close to B, too far off B, or searches too far sideways. Members: YAAT-746, YAAT-861, YAAT-884.
- **TugPathCheck gaps**: TugPathCheck.Check misses movement-area crossings, swallowed hold-short stubs and fused-arc bends. Members: YAAT-501, YAAT-2111, YAAT-2113.
- **Outline size of towed or envelope footprints**: GroundOutline omits the tug ahead of the nose; envelope footprints take the wrong design group. Members: YAAT-3907, YAAT-2125.

### 2. DUPLICATES

none

### 3. LIKELY FIXED

none

### 4. DECIDE ITEMS

- YAAT-501: Should a live PUSH that tows across another movement-area taxiway be refused? Options: (a) Refuse; (b) Warn; (c) Leave. Recommended: none; aviation review owed.
- YAAT-2951: Is a design-group span cap inclusive or exclusive? Options: (a) Inclusive (StandFit today); (b) Exclusive (SmallestCoveringSpan today). Recommended: none; check the ADG definition in the FAA reference.
- YAAT-884: Is a FACE push that stops 113 ft off taxiway B intended? Options: (a) Defect: end on the centreline; (b) Intended: change the reported taxiway. Recommended: defect (issue expects the centreline).
- YAAT-3755: Should the all-stub PUSHP fallback use the last straight run's chord? Options: (a) Last straight run chord; (b) Keep join-to-stop chord. Recommended: last straight run (bounds error at 5 ft).
- YAAT-3909: Does a new TAXI clearance clear the tow-warning latch? Options: (a) Prune on phase instance change; (b) Keep the latch. Recommended: prune on instance.
- YAAT-348: What length should CWT F turboprops fall back to? Options: (a) About 90 ft by category; (b) Keep 125 ft. Recommended: 90 ft, via aviation-sim-expert.
- YAAT-2065: How short a first leg should the turn-about note look past? Options: (a) A fixed distance; (b) Any leg shorter than the turn needs. Recommended: none; judgement call.

### 5. CANCEL CANDIDATES

none (4242 is listed under duplicates; 3892 says to close it only if a real KSFO staging does not exist, which is unmeasured)

## Ground commands: grammar and readbacks

### 1. CAUSE GROUPS

- **Taxi readback or warning disagrees with the route issued**: GroundCommandHandler taxi result text and cover rule. Members: YAAT-817, YAAT-1244, YAAT-1970, YAAT-2002, YAAT-1323.
- **Readback drops a clearance modifier**: EXP and NODEL missing from readback or canonical form. YAAT-869 (bare CROSS EXP) is adjacent. Members: YAAT-832, YAAT-866, YAAT-3584.
- **@GATE / TAXIAUTO / RTAXI handled unlike TAXI**: Alias resolution and verb lists cover TAXI only. Members: YAAT-2003, YAAT-2011, YAAT-2058.
- **Spoken taxiway ids not spelled**: PilotResponder speaks raw ids (BuildHoldingShortTaxi) or pads connector names. Members: YAAT-1094, YAAT-1677.
- **Departure clearance or runway tied to the wrong route end**: DepartureClearanceHandler / TryTaxi: stored clearance applied anywhere, refused CTO leaves the route, far-side bar assigns a runway. YAAT-635 is adjacent. Members: YAAT-634, YAAT-1657, YAAT-1714.

### 2. DUPLICATES

none

### 3. LIKELY FIXED

none

### 4. DECIDE ITEMS

- YAAT-866: What does "without delay" mean past a taxiway hold short? Options: (a) Expedite past the bar; (b) Drop the words from the echo. Recommended: none; docs/plans/ground-expedite.md covers runway crossings only.
- YAAT-1342: Should HoldingInPositionPhase accept RES, or stop offering it? Options: (a) Drop RES from the text; (b) Make RES resume a stored route. Recommended: drop it (smaller; text still says "issue RES" at HoldingInPositionPhase.cs:192).
- YAAT-634: Apply a stored takeoff clearance only at its bar, or refuse to store it against a mid-route HS? Options: (a) Apply only where the route ends at that bar, else drop and ask; (b) Refuse to store. Recommended: first (listed as the fix direction).
- YAAT-833: Should every LAND form take its end state from the node type resolved? Options: (a) Yes (orchestrator widening, not owner-ruled); (b) Only @NAME resolving to a spot. Recommended: yes; 7110.65 3-11-1.c and AIM 4-3-17.b cited in the issue.

### 5. CANCEL CANDIDATES

none

## Replay, snapshots and recordings

### 1. CAUSE GROUPS

- **Transient state absent from snapshots**: Fields not in AircraftSnapshotDto or the navigator/detector DTOs. 4266 is in Pushback. Members: YAAT-1505, YAAT-1788, YAAT-2958, YAAT-2745, YAAT-3587, YAAT-4266.
- **Capture(restore(S)) is not S**: Restore re-normalises or re-derives stored values, or serialization differs after a round trip. Members: YAAT-2746, YAAT-2769, YAAT-3438.
- **Line-up restore loses maneuver state**: LineUpPhase restore. Members: YAAT-653, YAAT-655.
- **Sim-side replay load differs from the live server load**: ReplayDriver.To / SimulationEngine.LoadScenario skip or reorder load steps (auto-track, attendance, weather). 2290 is also a duplicate of 1958. Members: YAAT-1958, YAAT-2290, YAAT-2923, YAAT-842.
- **Split queued block not rebuilt faithfully**: CommandDispatcher MatchSourceBlock and RebuildKeeping. Members: YAAT-1583, YAAT-4143.
- **Bug-bundle anonymisation**: RecordingPseudonymizer / SessionLogAnonymizer / log scrubbing. Members: YAAT-730, YAAT-731.

### 2. DUPLICATES

- Keep YAAT-1958, duplicate YAAT-2290. 1958: the Sim-side replay "never calls ApplyAutoTrackConditions, so scenario aircraft lose their autoTrackConditions owner". 2290: "Replaying a solo server recording from t=0 with engine.Replay(recording, 0) therefore loses the server's load-time auto-track state". Already linked as related. Copy 2290's #1381 evidence and the restore-plus-ArmReplay workaround across.

### 3. LIKELY FIXED

- YAAT-3475: The replay risk it asks to measure is absent. ActionArms.Cfr (src/Yaat.Sim/Simulation/Actions/ActionArms.cs:998) uses ctx.Input.Baked?.IssuedAtUtc ?? DateTime.UtcNow and stores it in ctx.IssuedAtUtc; the doc comment above says replay anchors to the same instant and the window never affects the simulation. The other read (:990) only formats the CFR status reply. git log -S"Baked?.IssuedAtUtc" gives 61545f957 (2026-09-05). No replay test was run or looked for.

### 4. DECIDE ITEMS

- YAAT-2182: Should IssueDerived apply a RecordedAmendFlightPlan or refuse it? Options: (a) Apply; (b) Refuse. Recommended: none until callers are listed.
- YAAT-4027: Do weather, generator, live-traffic and web vStrips routes confirm take-control or get refused during playback? Options: (a) Confirm and announce, as YAAT-4018 does; (b) Refuse during playback. Recommended: confirm (matches commands).
- YAAT-842: Should the untowered runway pick weigh tailwind when every end is past the limit (item 4)? Options: (a) Weigh tailwind; (b) Keep straight-in. Recommended: none; aviation ruling.

### 5. CANCEL CANDIDATES

none

## Live traffic

### 1. CAUSE GROUPS

none (the open bugs here have separate causes and code sites)

### 2. DUPLICATES

none

### 3. LIKELY FIXED

none

### 4. DECIDE ITEMS

- YAAT-2294: Which MVA chart governs a live-traffic aircraft in an overlap? Options: (a) The facility it is in; (b) Its destination approach control. Recommended: none; aviation review.
- YAAT-3010: Does a local pattern aircraft get one strip or two? Options: (a) One; (b) Departure and arrival. Recommended: none; aviation ruling on vStrips practice.

### 5. CANCEL CANDIDATES

none

## Weather and winds

### 1. CAUSE GROUPS

- **No winds aloft when the GFS box or FD fallback fails**: ZUA has no boundary and AWC retired the FD tables (LiveWeatherService windtemp). YAAT-796 is adjacent. Members: YAAT-4184, YAAT-4185.

### 2. DUPLICATES

none

### 3. LIKELY FIXED

none

### 4. DECIDE ITEMS

- YAAT-4185: What replaces the dead FD winds fallback? Options: (a) Remove FD path, GFS only with a clear status; (b) Find the replacement product; (c) Keep other_pac only with its own header levels. Recommended: remove unless the replacement is found (AWC retired the tables).
- YAAT-4184: How does ZUA get a GFS box? Options: (a) Add a boundary polygon to the shared geojson; (b) Build the box from visibilityCenters. Recommended: visibilityCenters (no other geojson reader is affected).

### 5. CANCEL CANDIDATES

none

## Client UI: views, menus and windows

### 1. CAUSE GROUPS

- **State not cleared when the aircraft list is replaced**: Wipe paths in MainViewModel skip the per-view and per-scenario clears that ReplaceAircraftFromManifest does. YAAT-2368 (project Backlog) belongs here. Members: YAAT-733, YAAT-2369, YAAT-2882, YAAT-3119.
- **Client rebuilds the ground route overlay itself**: GroundViewModel re-plans from the route string, so it differs from the server route. 3902 (Pushback) is adjacent. Members: YAAT-196, YAAT-436, YAAT-444, YAAT-950, YAAT-2015.
- **Global verbs fail or no-op silently**: MainViewModel SendPauseAsync / SendUnpauseAsync / SendSimRateAsync have no try/catch or usage answer. SIMRATE with a bad rate is in both issues. Members: YAAT-549, YAAT-2393.
- **Settings bundle export reads stale or raw values**: UserPreferences / SettingsViewModel.Bundle export. Members: YAAT-2707, YAAT-3478.
- **IfrArrival latch seeding and reset**: SituationClassifier LastFlightRules latch. Members: YAAT-3534, YAAT-3535.
- **Native resources never disposed**: No shutdown or detach lifetime for disposable canvases and PilotVoiceService. Members: YAAT-2247, YAAT-4235.
- **Aircraft list row and sort layout**: DataGridView.axaml columns and row details; MainWindow sort restore. Members: YAAT-2765, YAAT-3834, YAAT-3835.

### 2. DUPLICATES

none

### 3. LIKELY FIXED

none

### 4. DECIDE ITEMS

- YAAT-298: Wire up the server admin settings or remove them? Options: (a) Remove setting, methods, doc rows, hub methods; (b) Build the admin UI. Recommended: remove unless a UI was intended (nothing calls AdminAuthenticateAsync).
- YAAT-2247: What disposal lifetime do the map canvases get? Options: (a) Dispose after last queued draw; (b) Drop IDisposable. Recommended: none; note the authoring windows now call MapCanvas.Dispose, so the issue text is partly stale.
- YAAT-2743: Should a released-outside pan end (behaviour change on Scope and Ground)? Options: (a) Capture and end on capture lost; (b) Leave. Recommended: capture.
- YAAT-3517: Should automation readers and Clear see only visible terminal lines? Options: (a) Visible only; (b) Keep all. Recommended: visible only.
- YAAT-3534: Seed the IFR arrival latch for an aircraft spawned in a hold? Options: (a) Seed within IfrArrivalLeaveRadiusNm; (b) Leave. Recommended: seed (reviewer option).
- YAAT-2426: Which turn rate should hold and procedure-turn overlays draw? Options: (a) The aircraft TurnRate; (b) Standard rate / 25 degree bank per AIM 5-3-8. Recommended: aircraft rate (matches what the sim flies).

### 5. CANCEL CANDIDATES

none

## Checked and still present on main (not fixed; do not close)

- 832 (CommandDescriber.cs:783-785 LAND canonical has no NODEL); 833 (GroundCommandHandler.cs `land.IsTaxiSpot ? null : resolvedName`, so @NAME spot still parks); 1331 (PhraseologyVerbalizer.RenderResume says "runway" for every cross); 1342; 2011 (IsGiveWayConditionVerb lacks TAXIAUTO/RTAXI); 4143 (RebuildKeeping's `ctx with` omits IsScenarioScripted); 2769 (IGroundEdge.Origin has no JsonIgnore); 474 (ReadLayoutEntry uses the raw id); 258 (no same-position check in LiveTrafficOwnerResolver); 549 (no try/catch); 380 (BlockOtherWindows still first in OnOpened); 1094; 3439 (Guid strip ids in StripMutations); 4185 (windtemp fetch still in LiveWeatherService).

## Cross-project adjacencies (not duplicates; batch them)

- 4265 (A5) and YAAT-4267 (fillet playback, Taxi navigator): the A4/A5 decisions book the fillet case separately, and a later orchestrator decision designs one carry for both.
- 4251 and YAAT-4256 (turn-about exit pose); 866 and YAAT-869, 867, 868 (CROSS EXP); 2202 and YAAT-2201 (hold short arming); 634 and YAAT-635; 1538 and YAAT-3748; 791 and YAAT-796; 2369 and YAAT-2368.

## DOC DRIFT

- USER_GUIDE.md:3621 says surface shadows cannot be assumed; COMMANDS.md:2829-2830 implies an explicit hand-off works. Code not checked here; already YAAT-2191.
- ../yaat-server/docs/plans/live-traffic-swim/04-swim-ingest.md:251 says 30 days; already YAAT-4279 (says 45). The doc owns it.

## TASK INDEX GAP

none (no question here was answered through the Task Index)

## MISSING ENTRY POINT

none

```json
{"groups":[{"project":"Ground traffic: follow, give-way and conflicts","name":"Deferred GIVEWAY judged off the wrong model","cause":"A deferred GIVEWAY sets no hold and falls back to the bearing check (FlightPhysics.IsGiveWayMet, SimulationEngine.DeferredCommands.IsGiveWayDeferredMet, which reads TaxiCommand only). 2003 and 2011 are in Ground commands.","ids":["YAAT-2126","YAAT-1587","YAAT-1588","YAAT-3602","YAAT-2003","YAAT-2011"]},{"project":"Ground traffic: follow, give-way and conflicts","name":"FOLLOWG/HOLD/CROSS read the stale assigned taxi route","cause":"Under a follow the handlers and CrossingTargets use AssignedTaxiRoute, not the driven route (FollowerRouteOf / DrivenRouteOf / ActiveOrStoredTaxiRoute). 1410 is in Ground commands.","ids":["YAAT-1535","YAAT-1538","YAAT-1774","YAAT-1410"]},{"project":"Ground traffic: follow, give-way and conflicts","name":"FollowingPhase runway-clearing route","cause":"FollowingPhase BuildClearingRoute / NextEdgeAway / ClearingTrafficAhead.","ids":["YAAT-507","YAAT-508","YAAT-765"]},{"project":"Ground traffic: follow, give-way and conflicts","name":"Follow re-plan and merge rules","cause":"FollowRoutePlanner (StartOf, LeadRouteMatchesPath, head-on merge at the lead path end).","ids":["YAAT-675","YAAT-564","YAAT-1391"]},{"project":"Ground traffic: follow, give-way and conflicts","name":"CrossingRunwayPhase built slice under HOLD","cause":"CrossingRunwayPhase re-plan and end-at-rest on a follow break-off.","ids":["YAAT-1540","YAAT-1546","YAAT-1996"]},{"project":"Ground traffic: follow, give-way and conflicts","name":"Ground speed limit applied as a one-pass clamp","cause":"A 0 kt limit is applied instantly (FlightPhysics speed update; trail match unfloored).","ids":["YAAT-837","YAAT-1316","YAAT-1298"]},{"project":"Ground traffic: follow, give-way and conflicts","name":"Head-on: nothing stops the moving aircraft","cause":"GroundConflictDetector gives no limit to a taxier driving head-on into one already stopped. Check 911 and 4198 after YAAT-4238 lands.","ids":["YAAT-911","YAAT-4198"]},{"project":"Ground traffic: follow, give-way and conflicts","name":"Mutual yield with no tie-break","cause":"Two ground aircraft each hold for the other. 690 and 2016 are pusher pairs; 1588 is deferred versus hold. YAAT-3942 is the planned breaker, but its debugger comment says standing cycles are hard by geometry.","ids":["YAAT-690","YAAT-2016","YAAT-1588"]},{"project":"Ground traffic: follow, give-way and conflicts","name":"Predicted taxi path differs from the flown one","cause":"Predicted sweeps (TaxierPathAhead, TugTaxiOutCheck stand-in route) disagree with what the navigator flies. 3923 is in Pushback.","ids":["YAAT-3916","YAAT-3917","YAAT-3923"]},{"project":"Pushback, tug moves and stands","name":"Contact-floor rework (in flight)","cause":"Parent YAAT-4226 and its children: released goers judged at real contact. Already one work stream; leave as is.","ids":["YAAT-4226","YAAT-4238","YAAT-4251","YAAT-4252","YAAT-4253","YAAT-4254","YAAT-4265","YAAT-4285","YAAT-4239"]},{"project":"Pushback, tug moves and stands","name":"Pair gets no limit or no outline check","cause":"ClassifyPair Stationary applies nothing; a crosser and a rerouted turn-about are not outline-checked.","ids":["YAAT-4240","YAAT-4241","YAAT-4248"]},{"project":"Pushback, tug moves and stands","name":"Parked-neighbour judgement: planner versus detector re-sweep","cause":"TugMovePlanner sweep against GroundConflictDetector TugMoveSweep / PushStandWait sampling and closing gate.","ids":["YAAT-3871","YAAT-3886","YAAT-3888","YAAT-3890","YAAT-3892"]},{"project":"Pushback, tug moves and stands","name":"KSFO F6/F7 simultaneous-push standoff","cause":"Same fixture (Yaat3906SimultaneousPushTests): held push will not move, no warning line, heading flicker.","ids":["YAAT-3928","YAAT-3930","YAAT-4093"]},{"project":"Pushback, tug moves and stands","name":"Old pairwise pushback rules still reached","cause":"Pairs that drop out of the swept-path call fall back to ResolvePushbackYield / ResolvePushbackSide. YAAT-4150/4151 are Done and these rules are still in GroundConflictDetector.cs.","ids":["YAAT-4168","YAAT-4214"]},{"project":"Pushback, tug moves and stands","name":"Stand occupancy recorded at command time","cause":"ParkingSpot is set to the destination when the tow is commanded (GroundCommandHandler.SetParkingSpotAtEnd).","ids":["YAAT-737","YAAT-3891"]},{"project":"Pushback, tug moves and stands","name":"PUSHP stop computation and refusals","cause":"GroundCommandHandler.PushPast.cs stop line, gap check and refusal wording; 3417 is the same overshoot rule on PUSH side moves (TugMovePlanner). YAAT-3416 (project Backlog) belongs here.","ids":["YAAT-3391","YAAT-3415","YAAT-3417","YAAT-3753","YAAT-3755"]},{"project":"Pushback, tug moves and stands","name":"Push end pose against the target taxiway","cause":"TugMovePlanner taxiway goal: stops too close to B, too far off B, or searches too far sideways.","ids":["YAAT-746","YAAT-861","YAAT-884"]},{"project":"Pushback, tug moves and stands","name":"TugPathCheck gaps","cause":"TugPathCheck.Check misses movement-area crossings, swallowed hold-short stubs and fused-arc bends.","ids":["YAAT-501","YAAT-2111","YAAT-2113"]},{"project":"Pushback, tug moves and stands","name":"Outline size of towed or envelope footprints","cause":"GroundOutline omits the tug ahead of the nose; envelope footprints take the wrong design group.","ids":["YAAT-3907","YAAT-2125"]},{"project":"Ground commands: grammar and readbacks","name":"Taxi readback or warning disagrees with the route issued","cause":"GroundCommandHandler taxi result text and cover rule.","ids":["YAAT-817","YAAT-1244","YAAT-1970","YAAT-2002","YAAT-1323"]},{"project":"Ground commands: grammar and readbacks","name":"Readback drops a clearance modifier","cause":"EXP and NODEL missing from readback or canonical form. YAAT-869 (bare CROSS EXP) is adjacent.","ids":["YAAT-832","YAAT-866","YAAT-3584"]},{"project":"Ground commands: grammar and readbacks","name":"@GATE / TAXIAUTO / RTAXI handled unlike TAXI","cause":"Alias resolution and verb lists cover TAXI only.","ids":["YAAT-2003","YAAT-2011","YAAT-2058"]},{"project":"Ground commands: grammar and readbacks","name":"Spoken taxiway ids not spelled","cause":"PilotResponder speaks raw ids (BuildHoldingShortTaxi) or pads connector names.","ids":["YAAT-1094","YAAT-1677"]},{"project":"Ground commands: grammar and readbacks","name":"Departure clearance or runway tied to the wrong route end","cause":"DepartureClearanceHandler / TryTaxi: stored clearance applied anywhere, refused CTO leaves the route, far-side bar assigns a runway. YAAT-635 is adjacent.","ids":["YAAT-634","YAAT-1657","YAAT-1714"]},{"project":"Replay, snapshots and recordings","name":"Transient state absent from snapshots","cause":"Fields not in AircraftSnapshotDto or the navigator/detector DTOs. 4266 is in Pushback.","ids":["YAAT-1505","YAAT-1788","YAAT-2958","YAAT-2745","YAAT-3587","YAAT-4266"]},{"project":"Replay, snapshots and recordings","name":"Capture(restore(S)) is not S","cause":"Restore re-normalises or re-derives stored values, or serialization differs after a round trip.","ids":["YAAT-2746","YAAT-2769","YAAT-3438"]},{"project":"Replay, snapshots and recordings","name":"Line-up restore loses maneuver state","cause":"LineUpPhase restore.","ids":["YAAT-653","YAAT-655"]},{"project":"Replay, snapshots and recordings","name":"Sim-side replay load differs from the live server load","cause":"ReplayDriver.To / SimulationEngine.LoadScenario skip or reorder load steps (auto-track, attendance, weather). 2290 is also a duplicate of 1958.","ids":["YAAT-1958","YAAT-2290","YAAT-2923","YAAT-842"]},{"project":"Replay, snapshots and recordings","name":"Split queued block not rebuilt faithfully","cause":"CommandDispatcher MatchSourceBlock and RebuildKeeping.","ids":["YAAT-1583","YAAT-4143"]},{"project":"Replay, snapshots and recordings","name":"Bug-bundle anonymisation","cause":"RecordingPseudonymizer / SessionLogAnonymizer / log scrubbing.","ids":["YAAT-730","YAAT-731"]},{"project":"Weather and winds","name":"No winds aloft when the GFS box or FD fallback fails","cause":"ZUA has no boundary and AWC retired the FD tables (LiveWeatherService windtemp). YAAT-796 is adjacent.","ids":["YAAT-4184","YAAT-4185"]},{"project":"Client UI: views, menus and windows","name":"State not cleared when the aircraft list is replaced","cause":"Wipe paths in MainViewModel skip the per-view and per-scenario clears that ReplaceAircraftFromManifest does. YAAT-2368 (project Backlog) belongs here.","ids":["YAAT-733","YAAT-2369","YAAT-2882","YAAT-3119"]},{"project":"Client UI: views, menus and windows","name":"Client rebuilds the ground route overlay itself","cause":"GroundViewModel re-plans from the route string, so it differs from the server route. 3902 (Pushback) is adjacent.","ids":["YAAT-196","YAAT-436","YAAT-444","YAAT-950","YAAT-2015"]},{"project":"Client UI: views, menus and windows","name":"Global verbs fail or no-op silently","cause":"MainViewModel SendPauseAsync / SendUnpauseAsync / SendSimRateAsync have no try/catch or usage answer. SIMRATE with a bad rate is in both issues.","ids":["YAAT-549","YAAT-2393"]},{"project":"Client UI: views, menus and windows","name":"Settings bundle export reads stale or raw values","cause":"UserPreferences / SettingsViewModel.Bundle export.","ids":["YAAT-2707","YAAT-3478"]},{"project":"Client UI: views, menus and windows","name":"IfrArrival latch seeding and reset","cause":"SituationClassifier LastFlightRules latch.","ids":["YAAT-3534","YAAT-3535"]},{"project":"Client UI: views, menus and windows","name":"Native resources never disposed","cause":"No shutdown or detach lifetime for disposable canvases and PilotVoiceService.","ids":["YAAT-2247","YAAT-4235"]},{"project":"Client UI: views, menus and windows","name":"Aircraft list row and sort layout","cause":"DataGridView.axaml columns and row details; MainWindow sort restore.","ids":["YAAT-2765","YAAT-3834","YAAT-3835"]}],"duplicates":[{"keep":"YAAT-4248","dups":["YAAT-4242"],"evidence":"Cross-project (Ground traffic keeps, Pushback dup). 4248: \"rerouting FFT756 (TAXI A M1 1L) makes it overlap SKW6887 during its turn-about\". 4242: \"TAXI A M1 1L to FFT756 at the standoff (t=290) makes it turn about, and the swing overlaps SKW6887\". Both from the YAAT-4238 debugger; 4248 carries the owner rulings. Copy 4242's \"6 passes at about 2 kt\" across."},{"keep":"YAAT-1958","dups":["YAAT-2290"],"evidence":"1958: the Sim-side replay \"never calls ApplyAutoTrackConditions, so scenario aircraft lose their autoTrackConditions owner\". 2290: \"Replaying a solo server recording from t=0 with engine.Replay(recording, 0) therefore loses the server's load-time auto-track state\". Already linked as related. Copy 2290's #1381 evidence and the restore-plus-ArmReplay workaround across."}],"fixed":[{"id":"YAAT-3475","evidence":"The replay risk it asks to measure is absent. ActionArms.Cfr (src/Yaat.Sim/Simulation/Actions/ActionArms.cs:998) uses ctx.Input.Baked?.IssuedAtUtc ?? DateTime.UtcNow and stores it in ctx.IssuedAtUtc; the doc comment above says replay anchors to the same instant and the window never affects the simulation. The other read (:990) only formats the CFR status reply. git log -S\"Baked?.IssuedAtUtc\" gives 61545f957 (2026-09-05). No replay test was run or looked for."}],"decide":[{"id":"YAAT-3917","question":"Should a taxier whose flown turn enters a parked aircraft's floor be held, or should the push end further back?","options":["Hold the taxier","End the push further back"],"recommended":"none stated; measure 3916 first"},{"id":"YAAT-1538","question":"After HOLD drops an armed follow, what does CROSS do?","options":["Cross at the held bar and stop clear","Refuse with \"request taxi instructions\""],"recommended":"none (issue says owner decides)"},{"id":"YAAT-2126","question":"What happens to a deferred give-way whose taxi route stops building?","options":["Keep waiting on the last route judgement","End with an \"unable\" the instructor sees"],"recommended":"either; issue rules out release on geometry alone"},{"id":"YAAT-675","question":"Should a re-plan at an arc start begin at the junction behind, or at the arc ahead?","options":["Junction node","The arc about to be driven, so the fillet is flown"],"recommended":"the arc (the issue title); the settled ruling covers only the test scope"},{"id":"YAAT-1391","question":"What does a follower do when the lead route ends facing it?","options":["Refuse the merge","Re-plan to another merge"],"recommended":"none; needs aviation-sim-expert"},{"id":"YAAT-838","question":"Should obstacles on runway pavement that no phase marks as runway users be excluded from the runway-user closing-check skip?","options":["Include physical obstacles","Leave as is"],"recommended":"include; needs aviation review"},{"id":"YAAT-1316","question":"How does a taxiing trailer brake onto a stopped leader?","options":["Curve-limited braking like crossers","Floored firm-rate stop"],"recommended":"none; needs aviation ruling"},{"id":"YAAT-690","question":"How should a mutually held pusher pair resolve?","options":["Losing tug pulls back toward its start","Only raise an anomaly / RPO line"],"recommended":"pull back (issue \"Wanted\")"},{"id":"YAAT-501","question":"Should a live PUSH that tows across another movement-area taxiway be refused?","options":["Refuse","Warn","Leave"],"recommended":"none; aviation review owed"},{"id":"YAAT-2951","question":"Is a design-group span cap inclusive or exclusive?","options":["Inclusive (StandFit today)","Exclusive (SmallestCoveringSpan today)"],"recommended":"none; check the ADG definition in the FAA reference"},{"id":"YAAT-884","question":"Is a FACE push that stops 113 ft off taxiway B intended?","options":["Defect: end on the centreline","Intended: change the reported taxiway"],"recommended":"defect (issue expects the centreline)"},{"id":"YAAT-3755","question":"Should the all-stub PUSHP fallback use the last straight run's chord?","options":["Last straight run chord","Keep join-to-stop chord"],"recommended":"last straight run (bounds error at 5 ft)"},{"id":"YAAT-3909","question":"Does a new TAXI clearance clear the tow-warning latch?","options":["Prune on phase instance change","Keep the latch"],"recommended":"prune on instance"},{"id":"YAAT-348","question":"What length should CWT F turboprops fall back to?","options":["About 90 ft by category","Keep 125 ft"],"recommended":"90 ft, via aviation-sim-expert"},{"id":"YAAT-2065","question":"How short a first leg should the turn-about note look past?","options":["A fixed distance","Any leg shorter than the turn needs"],"recommended":"none; judgement call"},{"id":"YAAT-866","question":"What does \"without delay\" mean past a taxiway hold short?","options":["Expedite past the bar","Drop the words from the echo"],"recommended":"none; docs/plans/ground-expedite.md covers runway crossings only"},{"id":"YAAT-1342","question":"Should HoldingInPositionPhase accept RES, or stop offering it?","options":["Drop RES from the text","Make RES resume a stored route"],"recommended":"drop it (smaller; text still says \"issue RES\" at HoldingInPositionPhase.cs:192)"},{"id":"YAAT-634","question":"Apply a stored takeoff clearance only at its bar, or refuse to store it against a mid-route HS?","options":["Apply only where the route ends at that bar, else drop and ask","Refuse to store"],"recommended":"first (listed as the fix direction)"},{"id":"YAAT-833","question":"Should every LAND form take its end state from the node type resolved?","options":["Yes (orchestrator widening, not owner-ruled)","Only @NAME resolving to a spot"],"recommended":"yes; 7110.65 3-11-1.c and AIM 4-3-17.b cited in the issue"},{"id":"YAAT-2182","question":"Should IssueDerived apply a RecordedAmendFlightPlan or refuse it?","options":["Apply","Refuse"],"recommended":"none until callers are listed"},{"id":"YAAT-4027","question":"Do weather, generator, live-traffic and web vStrips routes confirm take-control or get refused during playback?","options":["Confirm and announce, as YAAT-4018 does","Refuse during playback"],"recommended":"confirm (matches commands)"},{"id":"YAAT-842","question":"Should the untowered runway pick weigh tailwind when every end is past the limit (item 4)?","options":["Weigh tailwind","Keep straight-in"],"recommended":"none; aviation ruling"},{"id":"YAAT-2294","question":"Which MVA chart governs a live-traffic aircraft in an overlap?","options":["The facility it is in","Its destination approach control"],"recommended":"none; aviation review"},{"id":"YAAT-3010","question":"Does a local pattern aircraft get one strip or two?","options":["One","Departure and arrival"],"recommended":"none; aviation ruling on vStrips practice"},{"id":"YAAT-4185","question":"What replaces the dead FD winds fallback?","options":["Remove FD path, GFS only with a clear status","Find the replacement product","Keep other_pac only with its own header levels"],"recommended":"remove unless the replacement is found (AWC retired the tables)"},{"id":"YAAT-4184","question":"How does ZUA get a GFS box?","options":["Add a boundary polygon to the shared geojson","Build the box from visibilityCenters"],"recommended":"visibilityCenters (no other geojson reader is affected)"},{"id":"YAAT-298","question":"Wire up the server admin settings or remove them?","options":["Remove setting, methods, doc rows, hub methods","Build the admin UI"],"recommended":"remove unless a UI was intended (nothing calls AdminAuthenticateAsync)"},{"id":"YAAT-2247","question":"What disposal lifetime do the map canvases get?","options":["Dispose after last queued draw","Drop IDisposable"],"recommended":"none; note the authoring windows now call MapCanvas.Dispose, so the issue text is partly stale"},{"id":"YAAT-2743","question":"Should a released-outside pan end (behaviour change on Scope and Ground)?","options":["Capture and end on capture lost","Leave"],"recommended":"capture"},{"id":"YAAT-3517","question":"Should automation readers and Clear see only visible terminal lines?","options":["Visible only","Keep all"],"recommended":"visible only"},{"id":"YAAT-3534","question":"Seed the IFR arrival latch for an aircraft spawned in a hold?","options":["Seed within IfrArrivalLeaveRadiusNm","Leave"],"recommended":"seed (reviewer option)"},{"id":"YAAT-2426","question":"Which turn rate should hold and procedure-turn overlays draw?","options":["The aircraft TurnRate","Standard rate / 25 degree bank per AIM 5-3-8"],"recommended":"aircraft rate (matches what the sim flies)"}],"cancel":[]}
```
