# YAAT-4278 part 1: open-bug triage (7 projects, 204 issues)

PROTOCOL: 1 overlay: none, read the head of CLAUDE.md instead; 2 README: done (head only); 3 Task Index: skipped, issue bodies named the files and rg confirmed them; 4 design docs: skipped except an rg of docs/plans/sfo-local-technique-tests.md; 5 source: done for a subset of issues (named below); 6 tree search: rg and git log in both repos, plus a text-similarity pass over every open issue for cross-project duplicates.

All 204 descriptions were read (long ones with the middle elided). All seven projects are covered. Code checks cover only the issues cited; group causes rest on the issue descriptions unless a path is given. Comments were read for the duplicate-relevant and decide-relevant subset only, not for every decide item.

Headlines: 32 cause groups, 3 duplicate sets, 0 fixed on main, 37 decide items, 0 cancel candidates.

## Pilot readbacks and phraseology

### 1. CAUSE GROUPS
- **Readback rendered from the typed rule, with no readback route**: PhraseologyVerbalizer.ExtractArgs/RulesByType and PhraseologyRules have no readback-only text: optional words are spoken, DCTF has no rule, ADCT row doubles as the STT pattern. YAAT-703, YAAT-1105, YAAT-3545
- **Handler readbacks lost or mis-matched in multi-command blocks**: Handler-built readbacks are attached to blocks by command type only, or dropped on the tower-driver and deferred-block paths (PilotResponder.BuildClause, CommandDispatcher TowerSiblingMessages / ApplyTowerDriverSiblings). YAAT-3444, YAAT-3704, YAAT-3705, YAAT-3708
- **Fire-time or refused command not voiced correctly in solo**: Refusals raised after issue lose PilotUnable or speak instructor text (FlightPhysics.ApplyBlock, FireDeferredDispatch, QueueSoloUnableIfNeeded). YAAT-1421, YAAT-3121, YAAT-3523
- **Missing or wrong clause in PilotResponder builders**: Per-clause omissions in PilotResponder / DepartureClearanceHandler readback builders (same files, not one root cause). YAAT-1091, YAAT-1092, YAAT-1128, YAAT-1129, YAAT-1793
- **Number and letter speaking in PhraseologyVerbalizer**: SpellDigit says "nine"; SpellRouteElement spells J/Q phonetically; callsign speller pauses in Piper. YAAT-1109, YAAT-3583, YAAT-1151
- **Readback or answer routing differs by path**: RFIS/contact/SAY answers skip the shared routing and ordering (RouteRpoSayReadback, RouteReadback, frequency meter). YAAT-1496, YAAT-1503, YAAT-1893, YAAT-3718

### 2. DUPLICATES
- keep YAAT-1421, duplicate YAAT-3449 (project Direct-to, CFIX and crossings on approach). 1421: "A chained or conditional command refused when it fires ... goes through ApplyBlock ... CommandResult.PilotUnable is dropped"; 3449: "When the block fires and the crossing is refused, ApplyBlock ... only folds the unable text into NaturalDescription ... the pilot never says it". 3449 is one instance of 1421; keep its test pointer.

### 3. LIKELY FIXED
none on main

### 4. DECIDE ITEMS
- **YAAT-1129**: What should a pilot read back for an expedite to the present altitude? Options: (1) Read back "maintain {alt}" with no climb/descend verb; (2) Refuse the expedite. Recommended: maintain (the issue says "likely"; needs aviation review).
- **YAAT-3545**: What should the pilot read back for an appended direct (ADCT/ADCTF)? Options: (1) "then direct {fix}", matching the response text, as a readback-only route; (2) Keep "when able direct" and keep the agreement-test exemption. Recommended: first: the issue argues "when able" is a different clearance; needs aviation ruling.
- **YAAT-3569**: For a deferred or conditional CM/DM block, which verb choice wins, the response's or the readback's? Options: (1) Verb follows altitude in both (at issue); (2) Verb fixed from the command in both for later blocks. Recommended: none favoured.
- **YAAT-3583**: Speak J and Q routes with the letter instead of the phonetic word? Options: (1) Yes, per 7110.65 2-5-1; (2) Keep phonetic. Recommended: yes (issue cites 7110.65); it asks for owner confirmation.

### 5. CANCEL CANDIDATES
none

## Controller-AI coaching

### 1. CAUSE GROUPS
- **PatternCommandHandler resume of an interrupted leg**: 360/S-turns rebuild the leg without its state (ClonePatternPhase, TryMakeSTurns). Both are already committed on branch y4206-local-handoff, not main; related open YAAT-4287, 4288, 4289, 2726 are in the traffic-pattern project. YAAT-4268, YAAT-4283

### 2. DUPLICATES
none

### 3. LIKELY FIXED
none on main. Fixed on unmerged branches, so do not cancel yet: YAAT-4204 (feat/controller-ai, 2e2a8fbfa), YAAT-4268 (y4206-local-handoff, 5a6ecdb0f), YAAT-4283 (same branch, c7c7cb97a). On main, PatternCommandHandler.cs:3732-3747 still has no PatternExitPhase arm.

### 4. DECIDE ITEMS
- **YAAT-4204**: Ratify the orchestrator decisions on the AI Ground request queue (tiers, age promotion)? Options: (1) Ratify as written (implemented on feat/controller-ai, 2e2a8fbfa); (2) Change them before that branch merges. Recommended: ratify (implemented; the body marks the decisions open to the owner).

### 5. CANCEL CANDIDATES
none

## YAATEdit in YAAT

### 1. CAUSE GROUPS
- **ScenarioBrowser/Editor import, save and store concurrency**: Working copy and sidecar are read, written and restamped without one lock or stamp check (LocalScenarioStore.Authoring, ScenarioEditorViewModel, ScenarioBrowserViewModel). YAAT-3351, YAAT-3352, YAAT-3353, YAAT-3355, YAAT-3356
- **ScenarioEditor question flow**: Leave/replace/save questions re-judge or stack (ScenarioEditorViewModel, ScenarioBrowserViewModel; YAAT-3240 follow-ups). YAAT-3369, YAAT-3400, YAAT-3402
- **Export-all and resync status in ScenarioBrowserViewModel**: Resync flags and status overwrite or stick (ScenarioBrowserViewModel.Resync.cs). YAAT-2961, YAAT-3371
- **Scenario load result versus event arrival order**: Client assumes broadcast/result ordering during a load. YAAT-369, YAAT-3539

### 2. DUPLICATES
none

### 3. LIKELY FIXED
none on main

### 4. DECIDE ITEMS
- **YAAT-2233**: How should scenario export handle an intersection line-up, which vNAS JSON cannot express? Options: (1) Export as Coordinates and lose the line-up phase; (2) Add a YAAT-only scenario field (contract change, yaat-server tests). Recommended: none; Coordinates fits the YAATEdit "export-only to vNAS" rule (my inference).
- **YAAT-3400**: When a switch is re-guarded, does the earlier unexported-copies answer stand and does Cancel mean stay? Options: (1) Keep the answer and keep Cancel as stay; (2) Ask again. Recommended: first: owner ruling D4 quoted in the issue.

### 5. CANCEL CANDIDATES
none

## YAAT Scope

### 1. CAUSE GROUPS
- **Client lookup or usage text narrower than the server or parser rule**: Hand-kept client copies of a rule (FLID forms, .view usage, fixed keybind chords). YAAT-3599, YAAT-4082, YAAT-3485
- **Video map loading and parsing**: VideoMapService / VideoMapParser. YAAT-4051, YAAT-4068

### 2. DUPLICATES
none

### 3. LIKELY FIXED
none on main

### 4. DECIDE ITEMS
- **YAAT-4076**: Should an ERAM Field E click always open the Speed Menu as CRC does? Options: (1) Follow CRC and reach the handoff menu elsewhere; (2) Keep YAAT's handoff menu for special states. Recommended: none stated; CRC parity favours the first.
- **YAAT-4080**: Change the NEXRAD image sizing CRC receives? Options: (1) Verify live in CRC with real precipitation, then size by the south latitude; (2) Leave as is. Recommended: first (issue: verify before changing).

### 5. CANCEL CANDIDATES
none

## Runway exits and landing rollout

### 1. CAUSE GROUPS
- **RunwayExitPhase exit-preference identity and restore**: _committedPreference/_lastResolvedPreference compared by reference and rebuilt on restore. YAAT-365, YAAT-368
- **Standing exit expedite judged from RequestedExit**: GroundCommandHandler.KeepsStandingExpedite compares against Phases.RequestedExit, which the hand-off rewrites; one IsExpeditingExit flag. YAAT-397, YAAT-398, YAAT-870
- **EXIT acknowledged then dropped or wrongly worded**: Exit instruction judged differently at or before the hand-off, or with nothing ahead (LandingPhase.JudgeExitReach, TickHandoff). YAAT-3023, YAAT-3024, YAAT-1293, YAAT-1286
- **Exit geometry: angle and branch node**: AirportGroundLayout exit search (45 vs 46 degree threshold, null angle, Path[0] as branch id, straight edge past the fillet). YAAT-376, YAAT-469, YAAT-513, YAAT-1281
- **Phase state left behind after landing or takeoff**: Landing clearance, taxi route and LAHSO copy are not cleared when the event completes. YAAT-694, YAAT-1949, YAAT-2194

### 2. DUPLICATES
none

### 3. LIKELY FIXED
none on main. YAAT-1901 is half fixed: d8ae7007f replaced the rolling "no exit found" warning with a planned stop; the stopped-path warning (RunwayExitPhase.cs:1380) still reads _timeSinceLastLog, which only TickRolling advances and resets (:643-646), so keep it, narrowed.

### 4. DECIDE ITEMS
- **YAAT-3023**: An EXIT on the hand-off tick: refuse it or fly it? Options: (1) Refuse, as on the next tick; (2) Fly it. Recommended: none here; docs/plans/sfo-local-technique-tests.md Sim-1 leaves both open.
- **YAAT-513**: Should the acute right turn-off onto J fly the fillet instead of the straight edge? Options: (1) Fly the fillet and add a turn-rate bound to the exit tests; (2) Keep the straight edge, add the bound only. Recommended: fillet (the straight edge has no angle check).
- **YAAT-1882**: Should a full-stop landing enter LandingPhase.State.FullStop, or is the state deleted? Options: (1) Wire the transition; (2) Delete state and TickFullStop, keeping snapshot compatibility. Recommended: delete (nothing has assigned it; my inference).
- **YAAT-1949**: What does CANCLAND after touchdown on a LAHSO landing do to the hold-short? Options: (1) Keep the hold-short; (2) Cancel it. Recommended: none; aviation review.
- **YAAT-3733**: Send an arrival around when an exiting leader commanded to stop will rest inside the runway band? Options: (1) Yes; (2) No, keep the current projection. Recommended: yes (issue cites P/CG "clear of the runway" and AIM 4-3-21.b).
- **YAAT-3577**: A rollout TAXI V that no exit ahead joins: what happens? Options: (1) Re-resolve the TAXI from the exit actually taken; (2) Refuse it at issue. Recommended: none ("owner did not pick yet").
- **YAAT-236**: Should the occupied-runway go-around be on in soak/solo rooms so a follower does not land on the stopped B738? Options: (1) On by default; (2) Leave the room setting. Recommended: none; the rollout distance defect is separate; read the owner steer in the body first.

### 5. CANCEL CANDIDATES
none

## Hold shorts and runway crossings

### 1. CAUSE GROUPS
- **TaxiingPhase.RunwayBeingLeft / crossing-underway detection**: Runway being left is inferred from route start node, first matching runway and bar presence. YAAT-756, YAAT-763, YAAT-764, YAAT-1766, YAAT-1771
- **Hold-short stop and fouling judged by nose only, centre, or different bars**: RunwayOccupancy, FollowingPhase, TaxiingPhase and CrossingRunwayPhase each measure differently. YAAT-410, YAAT-1542, YAAT-1757, YAAT-1809, YAAT-3336, YAAT-3572, YAAT-3573
- **Unable / moved-stop state on a hold-short bar**: HoldShortPoint.Unable and StopMoved survive re-clear or re-arm, or are set with no call (HoldShortAnnotator, TaxiingPhase.ReaimAtChangedHoldShort). YAAT-688, YAAT-1672, YAAT-2005
- **Follower (FollowingPhase) crossing and hold-short commands**: The armed follow and the assigned route hold separate clearances (GroundCommandHandler follow paths). YAAT-867, YAAT-3730, YAAT-3734, YAAT-3747, YAAT-3748, YAAT-3749, YAAT-3750
- **Refused command leaves clearances changed**: Route crossings and hold shorts are applied before the refusal check (TryApplyRouteCrossingsAndHoldShorts). YAAT-1748, YAAT-3551, YAAT-3749
- **Auto-cross and route-end holds at a KSFO bar (YAAT-3453 debugger findings)**: Route-end / auto-cross interaction with TaxiRouteAutoCross, TaxiPathfinder, HoldShortAnnotator. YAAT-3851, YAAT-3852, YAAT-3853, YAAT-3854, YAAT-3867
- **Hold-short bar binding and placement**: HoldShortAnnotator / RouteMaterialiser bind the bar at the wrong node or position. YAAT-408, YAAT-468, YAAT-471, YAAT-583, YAAT-1704
- **Tail or crossing length past the far bar**: CrossingRunwayPhase tail clearance stops at the first binding stop. YAAT-1541, YAAT-1608, YAAT-1811, YAAT-1890

### 2. DUPLICATES
none

### 3. LIKELY FIXED
none on main

### 4. DECIDE ITEMS
- **YAAT-410**: Change the 7.5 kt/s firm taxi-stop rate? Options: (1) Lower it; (2) Keep it. Recommended: none (aviation review called it high).
- **YAAT-468**: A hold-short bar at or behind the start on a very short leg: hold at once, or move the bar? Options: (1) Hold where it stands; (2) Place the bar no further than the leg allows. Recommended: none.
- **YAAT-1541**: Should a long aircraft be given a plain crossing when an HS of the next runway leaves its tail on the crossed one? Options: (1) Allow and warn the controller; (2) Refuse the crossing. Recommended: warn or refuse: comment already rules the HS wins; only this follow-on is open.
- **YAAT-1885**: Is a crossing hold on the bar where an exiting aircraft leaves the runway intended? Options: (1) No: fix the annotator and update the test; (2) Yes: keep. Recommended: no (AIM 4-3-21.b, as the issue argues).
- **YAAT-1890**: Where does a jet rest after crossing COS 35L at A2 with HS A? Options: (1) Refuse the clearance; (2) Drive on past the A junction; (3) Keep tail over with warning. Recommended: refuse, consistent with YAAT-1608's direction.
- **YAAT-3586**: Does a CROSS clearance release a standing HOLD at a runway bar? Options: (1) Yes, as RES does; (2) No, refuse CROSS until RES. Recommended: yes (7110.65 3-7-2 reference; YAAT-2123 fixed the RES arms).
- **YAAT-3551**: "RES 28L ... HS 28L" at the 28L bar: refuse, or let HS win? Options: (1) Refuse the contradiction; (2) HS wins, keep holding. Recommended: HS wins (owner ruling quoted on YAAT-1541).
- **YAAT-3716**: Does an HS ahead of a TAXI in one transmission apply to the new route? Options: (1) Yes; (2) No. Recommended: yes (issue calls it the realistic reading).
- **YAAT-3730**: When does a follower's stored taxiway hold short lapse? Options: (1) When the plan's route passes it, or on lead loss / route drop; (2) Never (today). Recommended: first (7110.65 3-7-2.a: the next point).
- **YAAT-2005**: Does a CTO/LUAW re-clear reset Unable and the moved stop? Options: (1) Reset and restore painted stop; (2) Keep. Recommended: reset; note HoldShortAnnotator.cs:644-646 deliberately keeps it on HS re-arm.

### 5. CANCEL CANDIDATES
none

## Command parser and queue

### 1. CAUSE GROUPS
- **Deferred WAIT payload kept as full source text**: PeelTransparentHead / DeferredDispatch.FromSnapshot re-run already applied work, or a payload has no SourceText. YAAT-677, YAAT-3856, YAAT-3866
- **Reaction-delayed command ordering and overtake**: CommandDispatcher.Supersede (ApplyOvertakes, ApplyTransparentCommand) and ReactionDelayPolicy. YAAT-2296, YAAT-3828, YAAT-3836, YAAT-3848, YAAT-3860, YAAT-3204
- **Queued or gated block applies partly or is left in a bad state**: Block fire path has no unit dry run or failure state (FlightPhysics.ApplyBlock, phase gate checks driver only). YAAT-525, YAAT-1075, YAAT-1889, YAAT-3576, YAAT-3707, YAAT-3721
- **Comma and AS splitting done separately by each reader**: Client and router split compound text without the shared rules (ParseCompound, TrySplitSpecialCompound, PresetActingAs.Split). YAAT-2879, YAAT-3873, YAAT-3875
- **Typed path and CRC or server path disagree**: Same verb has two grammars or two validations. YAAT-2236, YAAT-2950, YAAT-2957
- **Navdata not loaded**: Client and resolver call NavigationDatabase.Instance unguarded. YAAT-617, YAAT-3012

### 2. DUPLICATES
- keep YAAT-3866, duplicate YAAT-3856. 3856: "SQ 1234; WAIT 30; FH 090 applies the squawk at once and defers the rest, but the deferral seems to store the whole typed text"; 3866: "SQ 1234; WAIT 30 FH 090, restored during the WAIT: the squawk is sent again and the 30 seconds start over". 3866 also covers the queued-climb case.
- keep YAAT-753, duplicate YAAT-1892. 753: "A CTO or LUAW from a crossing hold whose TargetName is a combined runway id ... takes End1 whichever end the aircraft is at"; 1892: "A CTO with no runway at a runway-crossing hold ... takes the first end FindRunway finds from the combined name". Code still so: DepartureClearanceHandler.cs:649 and CommandDispatcher.Resolvers.cs:123. Carry over 1892's extra question (assigned departure runway, or ask to confirm).

### 3. LIKELY FIXED
none on main

### 4. DECIDE ITEMS
- **YAAT-1889**: Should a queued block dry-run as a unit when it fires? Options: (1) Yes; (2) No. Recommended: yes.
- **YAAT-3576**: A queued block whose apply fails: remove it or show it as failed? Options: (1) Remove (it already warns); (2) Show as failed. Recommended: none.
- **YAAT-2384**: What should a bare GIVE answer? Options: (1) The usage line; (2) Fall through as today. Recommended: usage line (title says so).
- **YAAT-3836**: Should a fired WAIT 30 EXP 80 keep pending vertical conditionals? Options: (1) Yes, pass ctx.PreserveConditionals; (2) No. Recommended: yes (issue: as every other firing WAIT does).
- **YAAT-3839**: Should CrossingRunwayPhase report the nodes it passes, or should the pending list omit them? Options: (1) Report nodes; (2) Omit from list. Recommended: report (inference: the command then does what its text says).
- **YAAT-3850**: Apply the ruled rule (queued direct waits for the new altitude) to a replaced speed and to EXP too? Options: (1) Yes; (2) Altitude only. Recommended: yes (altitude ruled 2026-12-15; consistency).
- **YAAT-2236**: Should the Sim enforce VfrCommandPolicy at dispatch? Options: (1) Enforce, honouring VfrCommandsForIfr; (2) Client only. Recommended: enforce.
- **YAAT-1860**: Should DCTF accept a crossing speed? Options: (1) Add syntax (handler already supports it); (2) No: check COMMANDS.md and leave. Recommended: none until COMMANDS.md is checked.
- **YAAT-2962**: A chained global squawk behind a phase-starting block: refuse or warn? Options: (1) Refuse at issue; (2) Warn when the queue holds one that cannot fire. Recommended: none.
- **YAAT-3170**: Inline WAIT with fractional seconds: accept or refuse? Options: (1) Accept (WaitCommand takes double); (2) Refuse with a message. Recommended: accept.
- **YAAT-840**: Ratify: a typed APT low over the covered field keeps that layout; use the destination's layout when a command needs one and the aircraft is not low over the current field? Options: (1) Ratify; (2) Other. Recommended: ratify (orchestrator decision, open to the owner).

### 5. CANCEL CANDIDATES
none (YAAT-3856 is listed as a duplicate)

## Code checks run (still open on main)
- YAAT-1109: PhraseologyVerbalizer.cs:1959 says "nine".
- YAAT-1143: CommandDispatcher.ApplyCommand.cs:299 with ApproachClearance.cs:103-110 and :152-158; BareCappAsVisual does not test Force, so a CAPPF also takes this arm and is relabelled ClearedApproach.
- YAAT-771: AirportSidecarLoader.cs:985 calls entry.CwtThreshold.Trim() with no null check.
- YAAT-469: AirportGroundLayout.cs:3038 and :5060 still use 45 degrees.
- YAAT-2926: only the classic ScopeToolbar brings a focused tile into view (ScopeToolbar.axaml.cs:311); DcbBar.axaml:13 has no handler.
- YAAT-3012: CommandInputController.cs:42 declares NavDbReady; rg over Client/Services finds no read.
- YAAT-4051: VideoMapService.cs:83 adds without the lock used at :99.
- YAAT-4068: VideoMapParser.cs:144 returns on missing coordinates before the GeometryCollection test at :149.
- YAAT-2384: MainViewModel.TextSend.cs trims before testing "GIVE ".
- YAAT-4082: MainViewModel.Views.cs:12 usage lists ssa|ca|rpoq|crr only.
- YAAT-4080: WmsNexradProvider.cs:117 uses the mid latitude.
- YAAT-753/1892: DepartureClearanceHandler.cs:649, CommandDispatcher.Resolvers.cs:123.

## Cross-project notes (not duplicates)
- YAAT-4283/4268 relate to YAAT-2726, 4287, 4288, 4289 (Traffic pattern project); YAAT-4288 looks like a subset of YAAT-2726 (both outside part 1, for that part's triager).
- YAAT-696 and 2005 share the Unable latch; YAAT-771 sits with YAAT-2142 and 3171 (sidecar loader null handling); YAAT-3024 overlaps 1902.
- YAAT-1151 already has YAAT-1227 marked duplicate.

## DOC DRIFT
- COMMANDS.md:269 gives "BEHIND DAL423; TAXI S T U W" as a condition chain; per YAAT-4293 the parser (CommandParser ~:277-306) reads it otherwise. Parser side not re-read in this run; the doc is the side to fix; owner COMMANDS.md (tracked as YAAT-4293).

## TASK INDEX GAP
none (a cross-subsystem triage, not a change task).

## MISSING ENTRY POINT
none

```json
{"groups":[{"project":"Pilot readbacks and phraseology","name":"Readback rendered from the typed rule, with no readback route","cause":"PhraseologyVerbalizer.ExtractArgs/RulesByType and PhraseologyRules have no readback-only text: optional words are spoken, DCTF has no rule, ADCT row doubles as the STT pattern","ids":["YAAT-703","YAAT-1105","YAAT-3545"]},{"project":"Pilot readbacks and phraseology","name":"Handler readbacks lost or mis-matched in multi-command blocks","cause":"Handler-built readbacks are attached to blocks by command type only, or dropped on the tower-driver and deferred-block paths (PilotResponder.BuildClause, CommandDispatcher TowerSiblingMessages / ApplyTowerDriverSiblings)","ids":["YAAT-3444","YAAT-3704","YAAT-3705","YAAT-3708"]},{"project":"Pilot readbacks and phraseology","name":"Fire-time or refused command not voiced correctly in solo","cause":"Refusals raised after issue lose PilotUnable or speak instructor text (FlightPhysics.ApplyBlock, FireDeferredDispatch, QueueSoloUnableIfNeeded)","ids":["YAAT-1421","YAAT-3121","YAAT-3523"]},{"project":"Pilot readbacks and phraseology","name":"Missing or wrong clause in PilotResponder builders","cause":"Per-clause omissions in PilotResponder / DepartureClearanceHandler readback builders (same files, not one root cause)","ids":["YAAT-1091","YAAT-1092","YAAT-1128","YAAT-1129","YAAT-1793"]},{"project":"Pilot readbacks and phraseology","name":"Number and letter speaking in PhraseologyVerbalizer","cause":"SpellDigit says \"nine\"; SpellRouteElement spells J/Q phonetically; callsign speller pauses in Piper","ids":["YAAT-1109","YAAT-3583","YAAT-1151"]},{"project":"Pilot readbacks and phraseology","name":"Readback or answer routing differs by path","cause":"RFIS/contact/SAY answers skip the shared routing and ordering (RouteRpoSayReadback, RouteReadback, frequency meter)","ids":["YAAT-1496","YAAT-1503","YAAT-1893","YAAT-3718"]},{"project":"Controller-AI coaching","name":"PatternCommandHandler resume of an interrupted leg","cause":"360/S-turns rebuild the leg without its state (ClonePatternPhase, TryMakeSTurns). Both are already committed on branch y4206-local-handoff, not main; related open YAAT-4287, 4288, 4289, 2726 are in the traffic-pattern project","ids":["YAAT-4268","YAAT-4283"]},{"project":"YAATEdit in YAAT","name":"ScenarioBrowser/Editor import, save and store concurrency","cause":"Working copy and sidecar are read, written and restamped without one lock or stamp check (LocalScenarioStore.Authoring, ScenarioEditorViewModel, ScenarioBrowserViewModel)","ids":["YAAT-3351","YAAT-3352","YAAT-3353","YAAT-3355","YAAT-3356"]},{"project":"YAATEdit in YAAT","name":"ScenarioEditor question flow","cause":"Leave/replace/save questions re-judge or stack (ScenarioEditorViewModel, ScenarioBrowserViewModel; YAAT-3240 follow-ups)","ids":["YAAT-3369","YAAT-3400","YAAT-3402"]},{"project":"YAATEdit in YAAT","name":"Export-all and resync status in ScenarioBrowserViewModel","cause":"Resync flags and status overwrite or stick (ScenarioBrowserViewModel.Resync.cs)","ids":["YAAT-2961","YAAT-3371"]},{"project":"YAATEdit in YAAT","name":"Scenario load result versus event arrival order","cause":"Client assumes broadcast/result ordering during a load","ids":["YAAT-369","YAAT-3539"]},{"project":"YAAT Scope","name":"Client lookup or usage text narrower than the server or parser rule","cause":"Hand-kept client copies of a rule (FLID forms, .view usage, fixed keybind chords)","ids":["YAAT-3599","YAAT-4082","YAAT-3485"]},{"project":"YAAT Scope","name":"Video map loading and parsing","cause":"VideoMapService / VideoMapParser","ids":["YAAT-4051","YAAT-4068"]},{"project":"Runway exits and landing rollout","name":"RunwayExitPhase exit-preference identity and restore","cause":"_committedPreference/_lastResolvedPreference compared by reference and rebuilt on restore","ids":["YAAT-365","YAAT-368"]},{"project":"Runway exits and landing rollout","name":"Standing exit expedite judged from RequestedExit","cause":"GroundCommandHandler.KeepsStandingExpedite compares against Phases.RequestedExit, which the hand-off rewrites; one IsExpeditingExit flag","ids":["YAAT-397","YAAT-398","YAAT-870"]},{"project":"Runway exits and landing rollout","name":"EXIT acknowledged then dropped or wrongly worded","cause":"Exit instruction judged differently at or before the hand-off, or with nothing ahead (LandingPhase.JudgeExitReach, TickHandoff)","ids":["YAAT-3023","YAAT-3024","YAAT-1293","YAAT-1286"]},{"project":"Runway exits and landing rollout","name":"Exit geometry: angle and branch node","cause":"AirportGroundLayout exit search (45 vs 46 degree threshold, null angle, Path[0] as branch id, straight edge past the fillet)","ids":["YAAT-376","YAAT-469","YAAT-513","YAAT-1281"]},{"project":"Runway exits and landing rollout","name":"Phase state left behind after landing or takeoff","cause":"Landing clearance, taxi route and LAHSO copy are not cleared when the event completes","ids":["YAAT-694","YAAT-1949","YAAT-2194"]},{"project":"Hold shorts and runway crossings","name":"TaxiingPhase.RunwayBeingLeft / crossing-underway detection","cause":"Runway being left is inferred from route start node, first matching runway and bar presence","ids":["YAAT-756","YAAT-763","YAAT-764","YAAT-1766","YAAT-1771"]},{"project":"Hold shorts and runway crossings","name":"Hold-short stop and fouling judged by nose only, centre, or different bars","cause":"RunwayOccupancy, FollowingPhase, TaxiingPhase and CrossingRunwayPhase each measure differently","ids":["YAAT-410","YAAT-1542","YAAT-1757","YAAT-1809","YAAT-3336","YAAT-3572","YAAT-3573"]},{"project":"Hold shorts and runway crossings","name":"Unable / moved-stop state on a hold-short bar","cause":"HoldShortPoint.Unable and StopMoved survive re-clear or re-arm, or are set with no call (HoldShortAnnotator, TaxiingPhase.ReaimAtChangedHoldShort)","ids":["YAAT-688","YAAT-1672","YAAT-2005"]},{"project":"Hold shorts and runway crossings","name":"Follower (FollowingPhase) crossing and hold-short commands","cause":"The armed follow and the assigned route hold separate clearances (GroundCommandHandler follow paths)","ids":["YAAT-867","YAAT-3730","YAAT-3734","YAAT-3747","YAAT-3748","YAAT-3749","YAAT-3750"]},{"project":"Hold shorts and runway crossings","name":"Refused command leaves clearances changed","cause":"Route crossings and hold shorts are applied before the refusal check (TryApplyRouteCrossingsAndHoldShorts)","ids":["YAAT-1748","YAAT-3551","YAAT-3749"]},{"project":"Hold shorts and runway crossings","name":"Auto-cross and route-end holds at a KSFO bar (YAAT-3453 debugger findings)","cause":"Route-end / auto-cross interaction with TaxiRouteAutoCross, TaxiPathfinder, HoldShortAnnotator","ids":["YAAT-3851","YAAT-3852","YAAT-3853","YAAT-3854","YAAT-3867"]},{"project":"Hold shorts and runway crossings","name":"Hold-short bar binding and placement","cause":"HoldShortAnnotator / RouteMaterialiser bind the bar at the wrong node or position","ids":["YAAT-408","YAAT-468","YAAT-471","YAAT-583","YAAT-1704"]},{"project":"Hold shorts and runway crossings","name":"Tail or crossing length past the far bar","cause":"CrossingRunwayPhase tail clearance stops at the first binding stop","ids":["YAAT-1541","YAAT-1608","YAAT-1811","YAAT-1890"]},{"project":"Command parser and queue","name":"Deferred WAIT payload kept as full source text","cause":"PeelTransparentHead / DeferredDispatch.FromSnapshot re-run already applied work, or a payload has no SourceText","ids":["YAAT-677","YAAT-3856","YAAT-3866"]},{"project":"Command parser and queue","name":"Reaction-delayed command ordering and overtake","cause":"CommandDispatcher.Supersede (ApplyOvertakes, ApplyTransparentCommand) and ReactionDelayPolicy","ids":["YAAT-2296","YAAT-3828","YAAT-3836","YAAT-3848","YAAT-3860","YAAT-3204"]},{"project":"Command parser and queue","name":"Queued or gated block applies partly or is left in a bad state","cause":"Block fire path has no unit dry run or failure state (FlightPhysics.ApplyBlock, phase gate checks driver only)","ids":["YAAT-525","YAAT-1075","YAAT-1889","YAAT-3576","YAAT-3707","YAAT-3721"]},{"project":"Command parser and queue","name":"Comma and AS splitting done separately by each reader","cause":"Client and router split compound text without the shared rules (ParseCompound, TrySplitSpecialCompound, PresetActingAs.Split)","ids":["YAAT-2879","YAAT-3873","YAAT-3875"]},{"project":"Command parser and queue","name":"Typed path and CRC or server path disagree","cause":"Same verb has two grammars or two validations","ids":["YAAT-2236","YAAT-2950","YAAT-2957"]},{"project":"Command parser and queue","name":"Navdata not loaded","cause":"Client and resolver call NavigationDatabase.Instance unguarded","ids":["YAAT-617","YAAT-3012"]}],"duplicates":[{"keep":"YAAT-3866","dups":["YAAT-3856"],"evidence":"3856: \"SQ 1234; WAIT 30; FH 090 applies the squawk at once and defers the rest, but the deferral seems to store the whole typed text\"; 3866: \"SQ 1234; WAIT 30 FH 090, restored during the WAIT: the squawk is sent again and the 30 seconds start over\". 3866 also covers the queued-climb case."},{"keep":"YAAT-753","dups":["YAAT-1892"],"evidence":"753: \"A CTO or LUAW from a crossing hold whose TargetName is a combined runway id ... takes End1 whichever end the aircraft is at\"; 1892: \"A CTO with no runway at a runway-crossing hold ... takes the first end FindRunway finds from the combined name\". Code still so: DepartureClearanceHandler.cs:649 and CommandDispatcher.Resolvers.cs:123. Carry over 1892's extra question (assigned departure runway, or ask to confirm)."},{"keep":"YAAT-1421","dups":["YAAT-3449 (project Direct-to, CFIX and crossings on approach)"],"evidence":"1421: \"A chained or conditional command refused when it fires ... goes through ApplyBlock ... CommandResult.PilotUnable is dropped\"; 3449: \"When the block fires and the crossing is refused, ApplyBlock ... only folds the unable text into NaturalDescription ... the pilot never says it\". 3449 is one instance of 1421; keep its test pointer."}],"fixed":[],"decide":[{"id":"YAAT-1129","question":"What should a pilot read back for an expedite to the present altitude?","options":["Read back \"maintain {alt}\" with no climb/descend verb","Refuse the expedite"],"recommended":"maintain (the issue says \"likely\"; needs aviation review)"},{"id":"YAAT-3545","question":"What should the pilot read back for an appended direct (ADCT/ADCTF)?","options":["\"then direct {fix}\", matching the response text, as a readback-only route","Keep \"when able direct\" and keep the agreement-test exemption"],"recommended":"first: the issue argues \"when able\" is a different clearance; needs aviation ruling"},{"id":"YAAT-3569","question":"For a deferred or conditional CM/DM block, which verb choice wins, the response's or the readback's?","options":["Verb follows altitude in both (at issue)","Verb fixed from the command in both for later blocks"],"recommended":"none favoured"},{"id":"YAAT-3583","question":"Speak J and Q routes with the letter instead of the phonetic word?","options":["Yes, per 7110.65 2-5-1","Keep phonetic"],"recommended":"yes (issue cites 7110.65); it asks for owner confirmation"},{"id":"YAAT-4204","question":"Ratify the orchestrator decisions on the AI Ground request queue (tiers, age promotion)?","options":["Ratify as written (implemented on feat/controller-ai, 2e2a8fbfa)","Change them before that branch merges"],"recommended":"ratify (implemented; the body marks the decisions open to the owner)"},{"id":"YAAT-2233","question":"How should scenario export handle an intersection line-up, which vNAS JSON cannot express?","options":["Export as Coordinates and lose the line-up phase","Add a YAAT-only scenario field (contract change, yaat-server tests)"],"recommended":"none; Coordinates fits the YAATEdit \"export-only to vNAS\" rule (my inference)"},{"id":"YAAT-3400","question":"When a switch is re-guarded, does the earlier unexported-copies answer stand and does Cancel mean stay?","options":["Keep the answer and keep Cancel as stay","Ask again"],"recommended":"first: owner ruling D4 quoted in the issue"},{"id":"YAAT-4076","question":"Should an ERAM Field E click always open the Speed Menu as CRC does?","options":["Follow CRC and reach the handoff menu elsewhere","Keep YAAT's handoff menu for special states"],"recommended":"none stated; CRC parity favours the first"},{"id":"YAAT-4080","question":"Change the NEXRAD image sizing CRC receives?","options":["Verify live in CRC with real precipitation, then size by the south latitude","Leave as is"],"recommended":"first (issue: verify before changing)"},{"id":"YAAT-3023","question":"An EXIT on the hand-off tick: refuse it or fly it?","options":["Refuse, as on the next tick","Fly it"],"recommended":"none here; docs/plans/sfo-local-technique-tests.md Sim-1 leaves both open"},{"id":"YAAT-513","question":"Should the acute right turn-off onto J fly the fillet instead of the straight edge?","options":["Fly the fillet and add a turn-rate bound to the exit tests","Keep the straight edge, add the bound only"],"recommended":"fillet (the straight edge has no angle check)"},{"id":"YAAT-1882","question":"Should a full-stop landing enter LandingPhase.State.FullStop, or is the state deleted?","options":["Wire the transition","Delete state and TickFullStop, keeping snapshot compatibility"],"recommended":"delete (nothing has assigned it; my inference)"},{"id":"YAAT-1949","question":"What does CANCLAND after touchdown on a LAHSO landing do to the hold-short?","options":["Keep the hold-short","Cancel it"],"recommended":"none; aviation review"},{"id":"YAAT-3733","question":"Send an arrival around when an exiting leader commanded to stop will rest inside the runway band?","options":["Yes","No, keep the current projection"],"recommended":"yes (issue cites P/CG \"clear of the runway\" and AIM 4-3-21.b)"},{"id":"YAAT-3577","question":"A rollout TAXI V that no exit ahead joins: what happens?","options":["Re-resolve the TAXI from the exit actually taken","Refuse it at issue"],"recommended":"none (\"owner did not pick yet\")"},{"id":"YAAT-236","question":"Should the occupied-runway go-around be on in soak/solo rooms so a follower does not land on the stopped B738?","options":["On by default","Leave the room setting"],"recommended":"none; the rollout distance defect is separate; read the owner steer in the body first"},{"id":"YAAT-410","question":"Change the 7.5 kt/s firm taxi-stop rate?","options":["Lower it","Keep it"],"recommended":"none (aviation review called it high)"},{"id":"YAAT-468","question":"A hold-short bar at or behind the start on a very short leg: hold at once, or move the bar?","options":["Hold where it stands","Place the bar no further than the leg allows"],"recommended":"none"},{"id":"YAAT-1541","question":"Should a long aircraft be given a plain crossing when an HS of the next runway leaves its tail on the crossed one?","options":["Allow and warn the controller","Refuse the crossing"],"recommended":"warn or refuse: comment already rules the HS wins; only this follow-on is open"},{"id":"YAAT-1885","question":"Is a crossing hold on the bar where an exiting aircraft leaves the runway intended?","options":["No: fix the annotator and update the test","Yes: keep"],"recommended":"no (AIM 4-3-21.b, as the issue argues)"},{"id":"YAAT-1890","question":"Where does a jet rest after crossing COS 35L at A2 with HS A?","options":["Refuse the clearance","Drive on past the A junction","Keep tail over with warning"],"recommended":"refuse, consistent with YAAT-1608's direction"},{"id":"YAAT-3586","question":"Does a CROSS clearance release a standing HOLD at a runway bar?","options":["Yes, as RES does","No, refuse CROSS until RES"],"recommended":"yes (7110.65 3-7-2 reference; YAAT-2123 fixed the RES arms)"},{"id":"YAAT-3551","question":"\"RES 28L ... HS 28L\" at the 28L bar: refuse, or let HS win?","options":["Refuse the contradiction","HS wins, keep holding"],"recommended":"HS wins (owner ruling quoted on YAAT-1541)"},{"id":"YAAT-3716","question":"Does an HS ahead of a TAXI in one transmission apply to the new route?","options":["Yes","No"],"recommended":"yes (issue calls it the realistic reading)"},{"id":"YAAT-3730","question":"When does a follower's stored taxiway hold short lapse?","options":["When the plan's route passes it, or on lead loss / route drop","Never (today)"],"recommended":"first (7110.65 3-7-2.a: the next point)"},{"id":"YAAT-2005","question":"Does a CTO/LUAW re-clear reset Unable and the moved stop?","options":["Reset and restore painted stop","Keep"],"recommended":"reset; note HoldShortAnnotator.cs:644-646 deliberately keeps it on HS re-arm"},{"id":"YAAT-1889","question":"Should a queued block dry-run as a unit when it fires?","options":["Yes","No"],"recommended":"yes"},{"id":"YAAT-3576","question":"A queued block whose apply fails: remove it or show it as failed?","options":["Remove (it already warns)","Show as failed"],"recommended":"none"},{"id":"YAAT-2384","question":"What should a bare GIVE answer?","options":["The usage line","Fall through as today"],"recommended":"usage line (title says so)"},{"id":"YAAT-3836","question":"Should a fired WAIT 30 EXP 80 keep pending vertical conditionals?","options":["Yes, pass ctx.PreserveConditionals","No"],"recommended":"yes (issue: as every other firing WAIT does)"},{"id":"YAAT-3839","question":"Should CrossingRunwayPhase report the nodes it passes, or should the pending list omit them?","options":["Report nodes","Omit from list"],"recommended":"report (inference: the command then does what its text says)"},{"id":"YAAT-3850","question":"Apply the ruled rule (queued direct waits for the new altitude) to a replaced speed and to EXP too?","options":["Yes","Altitude only"],"recommended":"yes (altitude ruled 2026-12-15; consistency)"},{"id":"YAAT-2236","question":"Should the Sim enforce VfrCommandPolicy at dispatch?","options":["Enforce, honouring VfrCommandsForIfr","Client only"],"recommended":"enforce"},{"id":"YAAT-1860","question":"Should DCTF accept a crossing speed?","options":["Add syntax (handler already supports it)","No: check COMMANDS.md and leave"],"recommended":"none until COMMANDS.md is checked"},{"id":"YAAT-2962","question":"A chained global squawk behind a phase-starting block: refuse or warn?","options":["Refuse at issue","Warn when the queue holds one that cannot fire"],"recommended":"none"},{"id":"YAAT-3170","question":"Inline WAIT with fractional seconds: accept or refuse?","options":["Accept (WaitCommand takes double)","Refuse with a message"],"recommended":"accept"},{"id":"YAAT-840","question":"Ratify: a typed APT low over the covered field keeps that layout; use the destination's layout when a command needs one and the aircraft is not low over the current field?","options":["Ratify","Other"],"recommended":"ratify (orchestrator decision, open to the owner)"}],"cancel":[]}
```
