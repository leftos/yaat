# Backlog triage: open defects grouped by cause (YAAT-4278)

Read-only analysis of every open Bug-kind issue, by five explorer passes over the projects in plan order. The full per-project reports (evidence, quotes, path:line) are in [reports/](reports/). All of it has been applied in Linear: the 15 duplicates are merged into their keepers; 5 of the 6 likely-fixed issues are closed and YAAT-1051 stays open, narrowed; every decide item carries an orchestrator decision (from the explorer's reading, or an aviation-sim-expert ruling) or an owner ruling; groups of three or more eligible members are parents named "Cause: …"; groups with fewer stay listed here only. The "test red before the fix, or a rerun of the original steps or recording" rule each fix carries is the repo's TDD rule (CLAUDE.md).

## Owner rulings

* Duplicates: merge all 15 pairs as listed, copying each duplicate's extra detail onto its keeper.
* Likely fixed (6): re-verify each against its issue first; confirmed ones close citing the fixing commit, the rest stay open with a note.
* Decide items: the orchestrator settles each recommendation as an orchestrator decision on its issue (aviation ones through aviation-sim-expert first); the open ones go to the owner in per-project rounds.
* Cause groups: each group of three or more becomes a parent tracking issue with its members as sub-issues.

## Duplicates

| Keep | Merge into it | Evidence |
|---|---|---|
| YAAT-3866 A snapshot restored during a WAIT runs the work before the WAIT again | YAAT-3856 A WAIT behind a squawk may send the squawk again and restart its time after a rewind | 3856: "SQ 1234; WAIT 30; FH 090 applies the squawk at once and defers the rest, but the deferral seems to store the whole typed text"; 3866: "SQ 1234; WAIT 30 FH 090, restored during the WAIT: the squawk is sent again and the 30 seconds start over". 3866 also covers the queued-climb case. |
| YAAT-753 Line up on the end the aircraft holds at when CTO names a combined runway id | YAAT-1892 Decide which runway end a bare CTO departs at a runway-crossing hold (first end of the combined name today) | 753: "A CTO or LUAW from a crossing hold whose TargetName is a combined runway id ... takes End1 whichever end the aircraft is at"; 1892: "A CTO with no runway at a runway-crossing hold ... takes the first end FindRunway finds from the combined name". Code still so: DepartureClearanceHandler.cs:649 and CommandDispatcher.Resolvers.cs:123. Carry over 1892's extra question (assigned departure runway, |
| YAAT-1421 Speak a pilot's unable line when a chained command is refused at fire time (ApplyBlock drops PilotUnable) | YAAT-3449 (project Direct-to, CFIX and crossings on approach) (not open) | 1421: "A chained or conditional command refused when it fires ... goes through ApplyBlock ... CommandResult.PilotUnable is dropped"; 3449: "When the block fires and the crossing is refused, ApplyBlock ... only folds the unable text into NaturalDescription ... the pilot never says it". 3449 is one instance of 1421; keep its test pointer. |
| YAAT-3925 The departure procedure starts at field elevation + 400 ft, not 400 ft above the departure end of the runway | YAAT-3536 Measure the IFR 400 ft departure turn gate from the departure end's elevation | 3925: "the sim's gate that starts DepartureProcedurePhase ... is field elevation + 400 ft"; 3536: "InitialClimbPhase.ArmTurnGate / TurnGateReached put the IFR turn gate at 400 ft above _fieldElevation". |
| YAAT-3147 Keep VerticalSpeed current while ApproachNavigationPhase and LandingPhase move the altitude | YAAT-1886 Report the commanded descent rate on a pre-FAF continuous descent (ApproachNavigationPhase snaps VerticalSpeed to 0) | Cross-project (Approaches and holds / Backlog). 3147: "VerticalSpeed stays 0 while ApproachNavigationPhase moves the altitude"; 1886: "VerticalSpeed reads 0 on a pre-FAF continuous descent". Carry 1886's fix recipe (DesiredVerticalRate on the glidepath branch) into 3147. |
| YAAT-2142 Read a null airport sidecar section or entry as empty instead of aborting every sidecar load | YAAT-3171 Skip a null parkingAreas element in a sidecar instead of throwing in the loader | 2142: "a null entry inside one ... throws a NullReferenceException in AirportSidecarLoader" (lists ParkingAreas); 3171: "A null element inside a sidecar's parkingAreas list ... throws a NullReferenceException". |
| YAAT-1850 Keep a graphic ODP's published altitudes in force under a maintain | YAAT-1861 Keep an obstacle departure procedure's crossing windows under a controller altitude | 1850: "a CTO with an altitude (a maintain) on a graphic ODP drops the ODP's published obstacle altitudes"; 1861: "If an (OBSTACLE) procedure with such a leg reaches this phase, a controller altitude must not lift its window". Carry 1861's coded-leg site. |
| YAAT-1369 Keep an airborne departure a runway user until it crosses the runway end or turns off, not 400 ft AGL (3-9-6.a) | YAAT-1336 Check a departure between 400 ft and the runway end still counts as a preceding departure | 1369: "an airborne departure ... stops being a runway user at 400 ft AGL"; 1336: "A departure past 400 ft AGL that has not yet crossed the runway end or turned is not a phase occupant of any runway". Carry 1336's two DepartureRunway loose ends. |
| YAAT-1732 Show failed and refused speech model actions on the card; close the deferred speech-off swap | YAAT-1694 Speech settings: show a failed model download and word the restart note by direction | 1732: "A failed download (Failed: ...) shows only in the log, not on the model card"; 1694: "A failed or refused model download shows no text in the Settings > Speech model row". Carry 1694's GPU-to-CPU restart wording. |
| YAAT-853 Refuse a rolling takeoff to a Super or heavy that has no aircraft profile (A388, A225, IL76, KC10) | YAAT-3030 Give the A388 and every CWT A–D type a standing start (A388 rolls today) | Cross-project (Backlog / Speed control). 853: "A Super or one of those heavies counts as eligible for a rolling takeoff"; 3030: "Give the A388 and every CWT A-D type a standing start ... (A388 rolls today)". LineUpPhase.cs:934 still returns true for a null profile. Move 3030's A388-profile ask to YAAT-490. |
| YAAT-2809 JRADO: correct for wind on the radial, and trigger the intercept from the right side only | YAAT-2844 JRADO follow-on flies the radial as a heading with no wind correction | Cross-project (Navigation data and route geometry / Approaches and holds). 2809: "No wind correction: BuildJradoInterceptBlock ... sets TargetTrueHeading = trueRadial". 2844: "the JRADO follow-on flies a heading equal to the radial with no wind correction". A comment on 2809 shows YAAT-924 already closed into it for the same bullet. |
| YAAT-2726 A 360 or S-turn in the pattern drops a controller altitude given on the leg | YAAT-4288 A 360 on a closed-traffic upwind or crosswind drops the altitude the controller assigned on that leg | 2726: "DownwindPhase.OnStart and UpwindPhase.OnStart re-target pattern altitude, so a CM/DM given on the leg before the 360 is overwritten". 4288: "after the 360 the resumed leg aims for pattern altitude again". Carry 4288's upwind/crosswind fix note over, and check YAAT-4283's commit (not on main as read) first. |
| YAAT-2725 A 360 or S-turn resume in the pattern re-voices the "turning {leg}" report | YAAT-1055 Stop a re-created pattern leg re-voicing its turn report after a 360 or a rebuild | 2725: "the resumed leg's copy runs OnStart, and PatternReportHelper.EmitTurningLeg voices the armed turning {leg} report again". 1055: "the cloned leg's OnStart says turning downwind again". 2725 carries the owner ruling; move 1055's extra cases (same-runway rebuild, midfield reminder, dropped RejoinTrack/ExitAtMidfield/ShortApproachArmed, in its body and comment) onto it, or keep 1055 and copy th |
| YAAT-4248 A reroute at a ground standoff turns the aircraft about through the other's outline | YAAT-4242 Outside a mutual stop nothing checks outlines on a rerouted taxier's turn-about | Cross-project (Ground traffic keeps, Pushback dup). 4248: "rerouting FFT756 (TAXI A M1 1L) makes it overlap SKW6887 during its turn-about". 4242: "TAXI A M1 1L to FFT756 at the standoff (t=290) makes it turn about, and the swing overlaps SKW6887". Both from the YAAT-4238 debugger; 4248 carries the owner rulings. Copy 4242's "6 passes at about 2 kt" across. |
| YAAT-1958 Apply auto-track (and the tuned-position stamp) on the Sim-side replay load | YAAT-2290 Replaying a solo server recording from t=0 loses the load-time auto-track state | 1958: the Sim-side replay "never calls ApplyAutoTrackConditions, so scenario aircraft lose their autoTrackConditions owner". 2290: "Replaying a solo server recording from t=0 with engine.Replay(recording, 0) therefore loses the server's load-time auto-track state". Already linked as related. Copy 2290's #1381 evidence and the restore-plus-ArmReplay workaround across. |

## Likely fixed on main

| Issue | Evidence |
|---|---|
| YAAT-1051 Gate final-approach speed refusals at the FAF or 5 nm, whichever is closer | Commit 4a00513fe "fix: end speed control at the FAF when it is closer than 5 NM" (YAAT-3520, Done, "Landed 4a00513fe"). src/Yaat.Sim/Commands/FlightCommandHandler.cs InsideFinalGate (about :569-590) judges FinalApproachFix.SpeedAdjustLimitNm = min(published FAF, 5 NM); RefuseInsideFinalGate (about :609) words it by that limit. tests/Yaat.Sim.Tests/SpeedAdjustWindowTests.cs added. YAAT-3470 had bee |
| YAAT-3475 CFR departure reads DateTime.UtcNow inside Yaat.Sim (ActionArms): use the session clock | The replay risk it asks to measure is absent. ActionArms.Cfr (src/Yaat.Sim/Simulation/Actions/ActionArms.cs:998) uses ctx.Input.Baked?.IssuedAtUtc ?? DateTime.UtcNow and stores it in ctx.IssuedAtUtc; the doc comment above says replay anchors to the same instant and the window never affects the simulation. The other read (:990) only formats the CFR status reply. git log -S"Baked?.IssuedAtUtc" gives |
| YAAT-3921 TickPerformanceRegressionTests allocation baseline fails on Windows at main (495 KB vs 472 KB limit) | Commit 4eded0fd3 (Refs YAAT-4075, released v0.22.2-beta) keeps one baseline per runtime; tests/Yaat.Sim.Tests/TestData/tick-allocation-baseline.json has win-x64 495225, against the issue's measured 495,294 (limit is +10%). Its "decide per-platform" question is settled by the same commit. Not run here. YAAT-4089 (osx-arm64 alone) stays open. |
| YAAT-638 GuideCapture live-traffic scene captures no shadow aircraft | yaat-server tools/Yaat.GuideCapture/Scenes/LiveTrafficScene.cs feeds four SWIM tracks into LiveTrafficStore and throws if the shadows do not appear (commit d00a7b7d carries that guard); I viewed docs/user-guide/img/live-traffic.png: four green shadow datablocks and "LIVE · 4 tracks". |
| YAAT-3016 GuideCapture plays the terminal sound cues during screenshot runs | yaat-server b424fcdd "fix: keep GuideCapture runs silent"; tools/Yaat.GuideCapture/ModuleInit.cs:59 sets SoundCueService.OutputFactory to SilentSoundCueOutput. |
| YAAT-4037 CTOPP hover altitude canonical text reads back 100 times too high below 1,000 ft | yaat 3a17f9629 (Refs YAAT-3922, YAAT-4032): CommandDescriber.FormatCtoppHoverAltToken (line 2295) writes AltitudeResolver.FormatHundredsToken, whose contract (AltitudeResolver.cs:83-94) writes 550 as "0550". The round-trip test the issue asks for was not checked; confirm it exists before closing. |

## Decide items

Each is a decision the issue asks for. "Recommended" is the explorer's reading of the issue, a design doc or the code; "open" means nothing favours an option. Items marked av need an aviation ruling first.

### Pilot readbacks and phraseology

| Issue | Question | Options | Recommended |
|---|---|---|---|
| YAAT-1129 Read back an expedite to the present altitude without a climb or descend verb | What should a pilot read back for an expedite to the present altitude? | Read back "maintain {alt}" with no climb/descend verb · Refuse the expedite | maintain (the issue says "likely"; needs aviation review) |
| YAAT-3545 ADCT reads back 'when able direct' for an appended direct | What should the pilot read back for an appended direct (ADCT/ADCTF)? | "then direct {fix}", matching the response text, as a readback-only route · Keep "when able direct" and keep the agreement-test exemption | first: the issue argues "when able" is a different clearance; needs aviation ruling |
| YAAT-3569 CM/DM RSP and readback can pick different verbs for a later or conditional block | For a deferred or conditional CM/DM block, which verb choice wins, the response's or the readback's? | Verb follows altitude in both (at issue) · Verb fixed from the command in both for later blocks | none favoured |
| YAAT-3583 Speak J and Q routes with the letter, not the phonetic word | Speak J and Q routes with the letter instead of the phonetic word? | Yes, per 7110.65 2-5-1 · Keep phonetic | yes (issue cites 7110.65); it asks for owner confirmation |

### Controller-AI coaching

| Issue | Question | Options | Recommended |
|---|---|---|---|
| YAAT-4204 AI Ground keeps no queue of pending requests: early askers starve, no first-come service or urgency priority | Ratify the orchestrator decisions on the AI Ground request queue (tiers, age promotion)? | Ratify as written (implemented on feat/controller-ai, 2e2a8fbfa) · Change them before that branch merges | ratify (implemented; the body marks the decisions open to the owner) |

### YAATEdit in YAAT

| Issue | Question | Options | Recommended |
|---|---|---|---|
| YAAT-2233 Export an intersection line-up and a shadow holding on a runway faithfully | How should scenario export handle an intersection line-up, which vNAS JSON cannot express? | Export as Coordinates and lose the line-up phase · Add a YAAT-only scenario field (contract change, yaat-server tests) | none; Coordinates fits the YAATEdit "export-only to vNAS" rule (my inference) |
| YAAT-3400 Scenario Editor: keep the unexported answer when a switch consent is re-guarded, and keep Cancel in ConfirmLeaveAsync | When a switch is re-guarded, does the earlier unexported-copies answer stand and does Cancel mean stay? | Keep the answer and keep Cancel as stay · Ask again | first: owner ruling D4 quoted in the issue |

### YAAT Scope

| Issue | Question | Options | Recommended |
|---|---|---|---|
| YAAT-4076 ERAM Field E click opens the handoff menu for a special state; CRC always opens the Speed Menu | Should an ERAM Field E click always open the Speed Menu as CRC does? | Follow CRC and reach the handoff menu elsewhere · Keep YAAT's handoff menu for special states | none stated; CRC parity favours the first |
| YAAT-4080 CRC NEXRAD may draw west of true: server sizes the image by mid latitude, CRC reads it by the south latitude | Change the NEXRAD image sizing CRC receives? | Verify live in CRC with real precipitation, then size by the south latitude · Leave as is | first (issue: verify before changing) |

### Runway exits and landing rollout

| Issue | Question | Options | Recommended |
|---|---|---|---|
| YAAT-3023 Fly or refuse an EXIT given on the runway-exit hand-off tick, never acknowledge and drop it | An EXIT on the hand-off tick: refuse it or fly it? | Refuse, as on the next tick · Fly it | none here; docs/plans/sfo-local-technique-tests.md Sim-1 leaves both open |
| YAAT-513 Fly the acute runway turn-off onto J along its fillet, and bound exit-test turn rate | Should the acute right turn-off onto J fly the fillet instead of the straight edge? | Fly the fillet and add a turn-rate bound to the exit tests · Keep the straight edge, add the bound only | fillet (the straight edge has no angle check) |
| YAAT-1882 Enter LandingPhase.State.FullStop or delete it: no code transitions into it | Should a full-stop landing enter LandingPhase.State.FullStop, or is the state deleted? | Wire the transition · Delete state and TickFullStop, keeping snapshot compatibility | delete (nothing has assigned it; my inference) |
| YAAT-1949 CANCLAND during a LAHSO rollout clears the target but the landing still stops at the point | What does CANCLAND after touchdown on a LAHSO landing do to the hold-short? | Keep the hold-short · Cancel it | none; aviation review |
| YAAT-3733 Send an arrival around for an exiting leader commanded to stop with a part inside the runway band | Send an arrival around when an exiting leader commanded to stop will rest inside the runway band? | Yes · No, keep the current projection | yes (issue cites P/CG "clear of the runway" and AIM 4-3-21.b) |
| YAAT-3577 A rollout TAXI V on a LAHSO-held forced rollout is dropped after CROSS: no 28R exit joins its stored route | A rollout TAXI V that no exit ahead joins: what happens? | Re-resolve the TAXI from the exit actually taken · Refuse it at issue | none ("owner did not pick yet") |
| YAAT-236 B738 rolls past the end of OAK 28R; a cleared follower then lands on the occupied runway | Should the occupied-runway go-around be on in soak/solo rooms so a follower does not land on the stopped B738? | On by default · Leave the room setting | none; the rollout distance defect is separate; read the owner steer in the body first |

### Hold shorts and runway crossings

| Issue | Question | Options | Recommended |
|---|---|---|---|
| YAAT-410 Start-node hold aims the centre, not the nose; ILS/approach holds; firm taxi stop rate | Change the 7.5 kt/s firm taxi-stop rate? | Lower it · Keep it | none (aviation review called it high) |
| YAAT-468 Stop at a hold-short bar the parser places at the aircraft's own start on a short leg | A hold-short bar at or behind the start on a very short leg: hold at once, or move the bar? | Hold where it stands · Place the bar no further than the leg allows | none |
| YAAT-1541 Measure whether a long aircraft's plain runway crossing stops with its tail on the crossed runway when the next hold short is close (SFO 1L to 1R on F) | Should a long aircraft be given a plain crossing when an HS of the next runway leaves its tail on the crossed one? | Allow and warn the controller · Refuse the crossing | warn or refuse: comment already rules the HS wins; only this follow-on is open |
| YAAT-1885 Decide whether an aircraft leaving a runway gets a crossing hold on its exit bar (COS A1 bar 83) | Is a crossing hold on the bar where an exiting aircraft leaves the runway intended? | No: fix the annotator and update the test · Yes: keep | no (AIM 4-3-21.b, as the issue argues) |
| YAAT-1890 Decide where a jet rests after crossing COS 35L at A2 with HS A (tail 65 ft back over the runway) | Where does a jet rest after crossing COS 35L at A2 with HS A? | Refuse the clearance · Drive on past the A junction · Keep tail over with warning | refuse, consistent with YAAT-1608's direction |
| YAAT-3586 CROSS given after a HOLD at a runway hold short leaves the HOLD standing | Does a CROSS clearance release a standing HOLD at a runway bar? | Yes, as RES does · No, refuse CROSS until RES | yes (7110.65 3-7-2 reference; YAAT-2123 fixed the RES arms) |
| YAAT-3551 RES naming the held runway both to cross and to hold short re-arms the bar and releases anyway | "RES 28L ... HS 28L" at the 28L bar: refuse, or let HS win? | Refuse the contradiction · HS wins, keep holding | HS wins (owner ruling quoted on YAAT-1541) |
| YAAT-3716 Apply an HS given ahead of a TAXI in one transmission to the new taxi route | Does an HS ahead of a TAXI in one transmission apply to the new route? | Yes · No | yes (issue calls it the realistic reading) |
| YAAT-3730 Let a follower's stored taxiway hold short lapse once its route passes it | When does a follower's stored taxiway hold short lapse? | When the plan's route passes it, or on lead loss / route drop · Never (today) | first (7110.65 3-7-2.a: the next point) |
| YAAT-2005 Reset Unable and the moved stop when a CTO or LUAW re-clears a hold-short bar | Does a CTO/LUAW re-clear reset Unable and the moved stop? | Reset and restore painted stop · Keep | reset; note HoldShortAnnotator.cs:644-646 deliberately keeps it on HS re-arm |

### Command parser and queue

| Issue | Question | Options | Recommended |
|---|---|---|---|
| YAAT-1889 Dry-run a queued or conditional block as a unit when it fires, so a refused altitude does not leave its speed half-applied | Should a queued block dry-run as a unit when it fires? | Yes · No | yes |
| YAAT-3576 A queued block whose apply fails under a phase stays [Active] in Pending Cmds and is never trimmed | A queued block whose apply fails: remove it or show it as failed? | Remove (it already warns) · Show as failed | none |
| YAAT-2384 Make GIVE without initials answer its usage line (the branch is unreachable) | What should a bare GIVE answer? | The usage line · Fall through as today | usage line (title says so) |
| YAAT-3836 A delayed altitude expedite wipes a vertical conditional issued after it | Should a fired WAIT 30 EXP 80 keep pending vertical conditionals? | Yes, pass ctx.PreserveConditionals · No | yes (issue: as every other firing WAIT does) |
| YAAT-3839 An AT command on a point inside a runway crossing never fires, yet shows its condition as if it will | Should CrossingRunwayPhase report the nodes it passes, or should the pending list omit them? | Report nodes · Omit from list | report (inference: the command then does what its text says) |
| YAAT-3850 A climb that replaces another starts the direct queued behind the first one at once | Apply the ruled rule (queued direct waits for the new altitude) to a replaced speed and to EXP too? | Yes · Altitude only | yes (altitude ruled 2026-12-15; consistency) |
| YAAT-2236 Enforce the VFR-only command policy at Sim dispatch, not only in the client | Should the Sim enforce VfrCommandPolicy at dispatch? | Enforce, honouring VfrCommandsForIfr · Client only | enforce |
| YAAT-1860 Parse a crossing speed on a constrained direct-to (DCTF) | Should DCTF accept a crossing speed? | Add syntax (handler already supports it) · No: check COMMANDS.md and leave | none until COMMANDS.md is checked |
| YAAT-2962 A chained global squawk after a phase-starting block never fires | A chained global squawk behind a phase-starting block: refuse or warn? | Refuse at issue · Warn when the queue holds one that cannot fire | none |
| YAAT-3170 Inline WAIT with fractional seconds is read as AT {n} | Inline WAIT with fractional seconds: accept or refuse? | Accept (WaitCommand takes double) · Refuse with a message | accept |
| YAAT-840 Keep ground layout and destination changes consistent after APT | Ratify: a typed APT low over the covered field keeps that layout; use the destination's layout when a command needs one and the aircraft is not low over the current field? | Ratify · Other | ratify (orchestrator decision, open to the owner) |

### Speed control and performance limits

| Issue | Question | Options | Recommended |
|---|---|---|---|
| YAAT-1397 Make AircraftCategorization.Categorize fail loudly on unloaded aircraft tables instead of returning Jet | Should an unloaded aircraft table throw or only log in AircraftCategorization.Categorize? | Throw when tables are unloaded; keep Jet for unknown types · Error log and keep Jet | Throw (the issue says the silent default hid a test failure) |
| YAAT-1810 Maneuver speed follow-ups: C208 Vmo class; or-greater/less bounds through a maneuver | What does a maneuver resume to when the standing speed is an or-greater/or-less bound? | Type default speed clamped within the bound · Keep pinning at the bound | Within the bound (issue); aviation call first |
| YAAT-3516 Give heavies their 91.117(d) minimum-safe-speed relief | Which heavies get the 91.117(d) minimum-safe-speed waiver, and at what speeds? | Listed types with sourced per-type speeds · All CWT A-D above a weight rule · No waiver | none favoured; aviation review |
| YAAT-3719 Approach chain crossing speeds: end at the fix under an ATC speed, cancel on approach clearance, match the route's same-block rule | Does a controller crossing speed on the approach chain end at its fix and the assigned speed resume? | Ends at the fix, assigned speed resumes · Crossing speed stands after the fix | none stated; the title's "end at the fix under an ATC speed" points to resume; aviation review |
| YAAT-1868 Climb at no less than the profile rate toward a far constrained fix | Should planned climbs to a far fix be at least the profile rate? | max(profile, needed), capped at twice standard · Keep gentle rate | max(profile, needed) (issue, AIM 4-4-10) |
| YAAT-1946 Cap the holding speed at SMAX for the holding altitude, not only the AIM caps | What caps holding speed at altitude? | Lower of AIM cap and SMAX at the holding altitude · Lower of AIM cap and Vmo band | AIM cap vs SMAX (issue) |
| YAAT-1584 Correct rotation speeds that stay on raw profile data when the approach speed comes from the ACD (PC12 Vr 110) | What source sets Vr for types whose FAS comes from the ACD? | Scale Vr with the ACD correction · Per-type sourced override · Leave profile Vr | none; issue asks to count affected types first |

### Server: coordination, auto-accept and auto-track

| Issue | Question | Options | Recommended |
|---|---|---|---|
| YAAT-3258 Check whether parking a ghost datablock lets the airport auto-track re-acquire a departure | Does parking a ghost datablock consume the airport auto-track? (reproduce first) | Park consumes it, as DROP does · Allow re-acquire | Consume (parity with YAAT-3249) |

### Approaches and holds

| Issue | Question | Options | Recommended |
|---|---|---|---|
| YAAT-1854 Decide what a HOLD or a different approach does to a pending deferred approach clearance | What do HOLD, or a different approach, do to a pending deferred approach clearance? | Hold flown, clearance stands for after the hold · Hold cancels the clearance | none; aviation ruling |
| YAAT-2069 Decide what an APT in the clearance-limit hold does when a runway is already assigned at the new airport | APT in a clearance-limit hold with a runway already assigned at the new airport: which wins? | End the hold and fly the direct · Keep the hold | none stated |
| YAAT-2068 Recompute a hold's leg length and holding speed when its altitude changes | Do leg length and holding speed follow the altitude in force each circuit? | Leg at next outbound turn, speed at once · Fixed at entry | Follow (issue, AIM 5-3-8.j) |
| YAAT-2235 Check what a same-field IFR departure does after takeoff under the route-end hold | What does a same-field IFR departure do after takeoff under the route-end hold? (reproduce first) | Fly the route and expect vectors · Hold over the field | none; aviation review |
| YAAT-2362 HOLDP to a fix on the route: keep the route and compute the entry at the fix | Does a fix on a SID's pending route count as on the route for HOLDP (and DEPART)? | Yes · Live route only | none |
| YAAT-3793 Report the overshoot of a vectored CAPP that carries a crossing ahead of its join | Overshoot report when a crossing precedes the join: watch it in ApproachNavigationPhase, or keep that chain on the uncapped lead? | Watch in ApproachNavigationPhase · Uncapped lead and advisory only | Watch it (keeps the existing owner ruling's scope) |
| YAAT-4201 Go-around and direct-to disagree on where inside the FAF starts (procedure FAF vs runway-table FAF or 5 nm) | Which definition of inside the FAF applies everywhere? | Cleared procedure's FAF, falling back to table or 5 nm · Runway-table FAF or 5 nm | Procedure FAF (issue) |
| YAAT-2722 Holding pattern entry re-adds the clearance-limit fix, so a fix crossing is logged or not by tick phase | Should hold entry re-add the clearance-limit fix to the route? | Do not re-add · Re-add but sequence independently of tick phase | none |
| YAAT-3979 DF leg after a missed-approach CA sequences its fix abeam 0.8 NM early while still turning (KGRI ILS 35, GRI) | Does a DF leg after a large turn sequence abeam, or only once established or reached? | Only once established toward the fix or reached · Abeam as today | Established (implied by the issue; aviation review) |

### Airport layout data and sidecars

| Issue | Question | Options | Recommended |
|---|---|---|---|
| YAAT-1284 Reconcile OAK 15/33's runway extent and threshold between the vNAS layout and CIFP | Which source sets the layout runway extent and threshold, vNAS or CIFP? | CIFP thresholds override the layout · vNAS layout as drawn · CIFP only where layout has no displaced threshold data | none |
| YAAT-1612 Make GroundArc.IsRamp independent of the fillet's name order | Is a junction arc between a ramp and a taxiway ramp? | Yes if either name is RAMP · Only if both | none |
| YAAT-3829 CMH ground map: taxiway C8 has a coordinate far off the field | Should the parser drop a coordinate far off the field with a warning? | Drop with warning · Keep and report upstream | Drop with warning (check the live map first) |

### STT tuning

| Issue | Question | Options | Recommended |
|---|---|---|---|
| YAAT-3878 A plain-language line drops a clause it does not understand without saying so | When a clause is not understood, refuse the whole line or send the rest with a warning? | Refuse the line · Send the rest and warn | none; issue names it as the owner's choice (speech fillers argue for warn) |
| YAAT-3048 Map "contact NorCal departure [frequency]" to CT | Confirm the aviation-review mapping of "contact NorCal departure [freq]" to CT before building. | Confirm as reviewed · Change mapping | Confirm (issue: orchestrator decision open to owner) |
| YAAT-1633 Linux: keep the CUDA provider from a re-pinned set out of a running client | How is the Linux CUDA provider protected from a re-pin? | Hold a handle or shared lock until first recognizer · Installer refuses replace while a shared lock is held | none |
| YAAT-1737 Speech benchmark fails every GPU row on Linux because GpuMemoryProbe reads no VRAM off Windows | GPU benchmark rows off Windows: skip with a reason, or read VRAM via NVML? | Skip with reason · Read via nvidia-smi/NVML | none; skip is the smaller change |
| YAAT-1629 LM-Kit CUDA uninstall deletes a loaded backend on Windows | Fix the LM-Kit uninstall refusal now, or wait for LM-Kit removal (YAAT-1574)? | Close as moot when 1574 lands · Fix now | Decide with 1574's schedule; 1574 is open and LM-Kit is still referenced |

### Scenarios, spawning and fleets

| Issue | Question | Options | Recommended |
|---|---|---|---|
| YAAT-3838 Check whether a scenario initialization trigger other than ARWY or a squawk command should run (ADD does nothing today) | Which scenario initialization triggers besides SQALL/SNALL/SSALL/ARWY should run? | Run ADD at its time, warn on the rest · Warn on all others | Run ADD (issue says likely); count verbs first |

### Runway safety and solo scoring

| Issue | Question | Options | Recommended |
|---|---|---|---|
| YAAT-1333 Pick a same-runway separation category for types missing from the FAA table (DA62 gets Category III) | Same-runway category fallback for a type missing from the FAA table? | Derive from profile weight/engines · Keep Category III | Derive (issue) |
| YAAT-1355 Judge touch-and-gos and low approaches as departures in the solo evaluator; one CTO departing-ahead policy | One departing-ahead CTO policy: apply the same 3-9-6.a warning and window to every preceding departure? | Same rule and projection window for all · Keep the 3-9-5 anticipation for ordinary departures | none |
| YAAT-1610 Keep ASDE-X CONVERGING when a two-arrival handover finds no RWY OCCUPIED to replace it | Does ASDE-X keep CONVERGING in a two-arrival handover with no replacement alert? | Keep CONVERGING · Drop, matching vNAS | Decide against the vNAS probe (issue) |
| YAAT-1971 Judge a stopped exit and the hold after it against the exit's own bar for runway fouling | Do FoulingBar and HoldingAfterExitPhase judge against the exit's own bar? | Yes, as IsVacating does · Keep nearest-bar with the 200 ft cap | Exit bar (consistency with YAAT-1930); aviation review |
| YAAT-4249 An exiting arrival still rolling on the runway reads as crossing and opens the AI crossing gate | When does an exiting arrival stop counting as on the runway for a crossing release? | Once past the hold line · At exit-path start (today) | Past the hold line (issue cites 7110.65 3-10); aviation gate |
| YAAT-4270 Solo evaluation: judge separation only for the traffic the student works | Residual: do losses after transfer or before first contact score, and do positions below the student's own count? | Score only owned/tuned at time of loss · Include a grace window after transfer | Map decisions 4-6, not settled; main rule already ruled 2026-12-26 |
| YAAT-4271 Solo evaluation: apply 5 NM to IFR pairs under en route control (7110.65 5-5-4) | Model the 3 NM en route exceptions now, or 5 NM flat for Center-worked pairs? | 5 NM flat · Model exceptions | 5 NM flat first (smaller); owner |
| YAAT-4272 Session report: say "not graded" when the student had traffic to work and issued no command | Residual: on-screen form of "not graded". | Mock with lanes, then pick | Ask with a mock (ruled 2026-12-26) |

### SIDs, STARs and climb/descend via

| Issue | Question | Options | Recommended |
|---|---|---|---|
| YAAT-1479 Cancel a climb via when a SID departure is vectored off the procedure | What altitude does a climb-via aircraft vectored off the SID keep? | Present altitude · Climb-via top · Last cleared crossing altitude | none; aviation ruling |
| YAAT-1824 Decide what a HOLD does to a climb via still in force after the route ends | What does a HOLD without an altitude do to a climb via in force? | Cancel the via, hold present altitude · Keep climbing to the via top | none; aviation ruling |
| YAAT-1857 Keep a vectored aircraft's heading when a bare CFIX names a fix on no route it holds | Bare CFIX to a fix off the route while vectored: refuse, or keep heading with crossing pending? | Refuse "not on our route" · Keep heading, crossing pending | Either, never a direct-to (issue); note the large at-risk test set |
| YAAT-1871 Apply a coded-leg CFIX's altitude revert when the departure procedure is abandoned | Does an abandoned coded-leg CFIX apply its altitude revert? | Same revert as sequencing · New lateral clearance governs | none |
| YAAT-2652 Hold the deferred departure turn below the IFR 400 ft gate when DCT or OC arrives in InitialClimbPhase | Hold a DCT/OC turn in InitialClimbPhase until the 400 ft gate? | Hold until the gate · Turn at once (today) | Hold (issue cites 7110.65 4-3-2); owner rules |
| YAAT-2861 DVXM end before a CFIX crossing: the aircraft speeds up briefly past the end fix before slowing for the crossing | After DVXM ends before a lower CFIX crossing, may the aircraft speed up briefly? | Target no faster than held · Keep | No speed-up (matches the stated ruling) |
| YAAT-3947 Textual ODP: an altitude below a published ODP altitude should cancel the ODP (AIM 5-2-9.h.3) | Does an altitude below a published ODP altitude cancel a textual ODP, given ODP altitudes cannot be cancelled (YAAT-1850, AIM 5-2-9.h.11)? | Cancel per 5-2-9.h.3 for textual ODPs only · Keep in force per h.11 | none; ask aviation-sim-expert for 1850, 1861 and 3947 together |
| YAAT-3991 An ODP's ALL clause beside per-runway clauses is never flown (PSP's TRM climb hold) | Is an ODP ALL clause appended to runway clauses or only a fallback? | Append when it adds a hold at a shared last fix · Fallback only | none; survey other airports, aviation review |
| YAAT-3994 ODP with no altitude given climbs to 17,000 past a type's ceiling; ResolveClimbCeiling ignores the clause's crossing and MEA floor | What does a textual ODP with no altitude given climb to? | Crossing or MEA floor · Type ceiling · Refuse and ask for altitude | Crossing/floor (ResolveClimbCeiling ignores them today) |
| YAAT-3981 Climb via: finish a busted floor's climb, and judge the ceiling only on floors still ahead | Busted climb-via floor: finish the climb to the floor, or round? | Finish to the floor · Round and level | none |
| YAAT-3982 Takeoff flyout judges the ODP with the flight-plan destination, CTO with the cleared one, after a destination amendment | After a destination amendment, which destination picks the ODP sector? | Client carries ClearedDestination · Amendment re-clears destination (needs aviation ruling) | Carry ClearedDestination |

### Solo training: simulated controllers and call-ups

| Issue | Question | Options | Recommended |
|---|---|---|---|
| YAAT-337 Solo release auto-takeoff depends on the release request object surviving the jitter window | Keep the solo auto-takeoff tied to the release request object, or add a dedicated flag? | Add a snapshotted flag · Leave as is until something records a request in the window | Flag (issue calls it sturdier); fragile, not broken |
| YAAT-1492 Voice every solo SAY answer, typed or deferred (typed ones are flushed unspoken) | Is every solo SAY answer voiced? | Voice all, typed and deferred · Voice none of the typed ones and do not meter them | Voice all (issue title; the meter already counts them) |
| YAAT-2009 Route a solo VFR pattern aircraft's short-final reminder by its tuned position | Should a VFR pattern short-final reminder be suppressed when the pilot is tuned away? | Warning only unless tuned to student or an AI position · Keep speaking it | Suppress (YAAT-1934/1545 ruling cited in the issue) |
| YAAT-2238 Decide what a taxiway spawn asking for parking does at a layout with no parking | What should a parking taxi request do at a layout with no parking? | Record taxi-in with no parking, left to the instructor · Do not offer taxi to parking | First (matches what YAAT-183 does for an empty pool) |
| YAAT-4116 Count a sector consolidated onto the student as the student's in HandoffUnacceptedRule's withheld-handoff check | May the AI watchdog treat a sector consolidated onto the student as the student? | Yes, read TrackEngine.IsStudentWorkedPosition · No, keep | Yes. Now unblocked: the predicate is in TrackEngine (TrackEngine.cs:263) and HandoffUnacceptedRule.cs:98-104 still uses MatchesPosition |

### Navigation data and route geometry

| Issue | Question | Options | Recommended |
|---|---|---|---|
| YAAT-4000 A filed airway segment across a charted break silently flies direct | Route across a charted airway break: refuse or fly direct with a message? | Refuse with a message · Fly direct and say so | None stated |
| YAAT-947 Refuse JAWY on a military training route; point to CMTR | JAWY on a military route: refuse or add a one-way guard? | Refuse, point to CMTR · Add the guard | Refuse (issue; the flyout already does) |

### Crossing speeds and speed revert

| Issue | Question | Options | Recommended |
|---|---|---|---|
| YAAT-1764 Decide whether a deferred speed cancels crossing speeds by issue time or fire time | Does a deferred speed cancel crossings by issue time or fire time? (aviation ruling) | Issue time · Fire time | Issue time (the code comment describes it) |
| YAAT-1813 Keep or apply a crossing speed revert held by another fix when DEPART replaces the route | What does DEPART do with a speed revert held by another route fix? (aviation) | Apply it now, like DCT · Drop it | Apply now (consistent with DCT, inference) |
| YAAT-1920 Rule and fix two physics gaps the shared published-speed judge exposed (crossing speed under DSR; resume before E) | Under DSR, and for CFIX plus RPS in one transmission, when do a later crossing speed and the resume apply? (aviation) | Crossing binds; resume takes effect at E · Keep today | First (issue cites 5-7-4.d and the consult table) |
| YAAT-1921 Keep an id-0 crossing controller-set when its Mach revert has moved on, or drop id-0 block support | Still support id-0 legacy crossing blocks? | Stamp a synthetic id on restore · Drop the id-0 path | None stated |
| YAAT-1803 Final-gate crossing cancel: skip missed-approach fixes; treat id-0 controller crossings as controller speeds | How is an id-0 controller crossing marked at the final gate? (settle with 1921) | Separate controller-set flag · Synthetic id | Synthetic id if 1921 keeps support |
| YAAT-1653 Find why an OAKES3 arrival accelerates from 280 to 293 kt after DVIA, DSR, RPS before GRUDG's slowdown | Is the 280 to 293 kt acceleration after DVIA, DSR, RPS a defect? | Investigate then fix · Close as expected | Investigate first |

### Server: CRC, ERAM, vEDST and rooms

| Issue | Question | Options | Recommended |
|---|---|---|---|
| YAAT-1865 Skip clients already joined when the CRC session-start notifier runs late | Does a repeat session-started push to a joined client matter? | Skip joined clients · Accept | Skip (cheap; same site as 1003) |
| YAAT-3804 Read a digit-sector TCP such as NCT 95 as a handoff in a STARS implied entry | Read a two-digit implied entry as a TCP? (needs CRC precedence from the decompile) | Widen after checking CRC · Keep scratchpad | Check CRC first |
| YAAT-2930 Skip held STARS line numbers when the counter wraps past 99 | Should line numbers skip held values on wrap? | Skip held · Match STARS if it reuses | Skip held, after checking docs/crc/stars.md |
| YAAT-2601 Read per-room ARTCC config from the room's pinned config in CRC broadcasts, ATPA, hubs and position lookups | Which per-room ARTCC config reads must use the pinned config? | All per-room sites · Rule site by site | Site by site (issue) |

### Direct-to, CFIX and crossings on approach

| Issue | Question | Options | Recommended |
|---|---|---|---|
| YAAT-1033 Honour a CAPP crossing restriction's at-or-above / at-or-below prefix | What altitude holds after a clearance with an at-or-above / at-or-below crossing? (aviation) | Honour the prefix · Keep bare altitude | Honour the prefix (title) |
| YAAT-3407 Decide the speed after a DCT rebuilds the approach from a vectored intercept that had slowed to 1.3 x FAS | After a DCT rebuild from an intercept, resume normal speed or keep 1.3 x FAS? (aviation) | Resume normal speed · Keep slowed | None stated |

### Taxi routing and airport layouts

| Issue | Question | Options | Recommended |
|---|---|---|---|
| YAAT-1615 Give a TAXI on ATL's M - K arc 80-120 ft from bar 710 the approach leg instead of starting at D's bar | Which start node wins when a position is on a straight edge and on an arc ending at the bar? | The arc · The straight edge (today) | The arc (inference from the symptom) |
| YAAT-1906 TAXI {route} {rwy} from on the destination runway: stop saying 'holding short' and stop crossing to the far bar | TAXI {route} {rwy} while on or past the destination runway: what should happen? (aviation) | Hold and say it is on the runway · Refuse · Query | None; the issue rules out crossing |

### Traffic pattern and airborne FOLLOW

| Issue | Question | Options | Recommended |
|---|---|---|---|
| YAAT-2196 Keep a converging follower's turn-out from crossing the lead's final | Turn the long way outward from headings converging past 90 degrees? (aviation before brief) | Reviewer fix plus band in TurnOutCircuitFor · Heading-aware band only · Leave | Reviewer fix (stated; owner approved booking, not the fix) |
| YAAT-2273 FOLLOW turn-out's base turn behind the lead starts too close to the final and overshoots toward the parallel | Where may the turn-out base turn start? (aviation) | Minimum offset from centreline · Extend downwind until room | None stated |
| YAAT-1500 Fly a CM/DM given during a FOLLOW on every join and turn-out circuit, not only the base join | Should every follow-built circuit honour a CM/DM? (aviation) | Yes, as BaseJoinAltitudeFt does · No | Yes (issue) |
| YAAT-1085 Climb a pattern go-around with a heading to pattern altitude on an instrument approach | Which altitude on a pattern go-around with a heading off an instrument approach? (aviation) | Pattern climb-out altitude · Missed-approach altitude | Pattern altitude (matches the visual branch) |
| YAAT-1084 Clear the approach clearance on a bare go-around that re-enters the traffic pattern | Does a bare GA into the pattern drop the approach clearance? (aviation check) | Clear it · Keep and fly the published missed | Clear |
| YAAT-1090 Clear armed pattern and midfield reports when an aircraft leaves the pattern | Does leaving the pattern clear armed leg and midfield reports? | Clear · Keep and fix the comment | Clear (the code comment and YAAT-1032 decision 8 say so) |
| YAAT-2054 Clear a queued next-circuit pattern modifier when the aircraft leaves the pattern | When do queued next-circuit modifiers lapse? | On CLAND, vector/direct, DEL · Never | Lapse (issue) |
| YAAT-1844 Take the pattern fixes off the route when a CM or DM ends pattern entry | What does the aircraft fly after CM/DM ends pattern entry? (aviation) | Present heading · Remaining route without the pattern fixes | None stated |
| YAAT-969 Refuse FOLLOW of traffic other than the one reported in sight | Refuse FOLLOW of traffic other than the reported one? (aviation) | Refuse, FOLLOWF forces · Accept | Refuse (title, AIM 4-4-14) |
| YAAT-1047 Check where a 45-degree downwind entry joins the downwind (abeam the midpoint per AIM 4-3-3) | Should the 45-degree join be abeam midfield? (measure, then aviation) | Move to midfield · Keep | Midfield (AIM 4-3-3 as cited) |
| YAAT-1817 Cap a follower's crosswind widening at the pattern width and extend the downwind instead | Cap crosswind widening and hand spacing to the downwind: what size cap? | Small measured margin past pattern width · Keep 4 nm | Small margin (ruling in issue; size open) |
| YAAT-4287 S-turns on downwind or base skip the rest of that leg instead of resuming it | Should S-turns on downwind or base resume the leg? (aviation) | Resume, as a 360 does · Skip to next leg | Resume (issue) |
| YAAT-4289 After a 360 on upwind or crosswind the resumed leg repeats the turn call and does not rejoin the centerline | Should the 360 resume set the boundary-hold resume flags? (aviation) | Yes: silent and rejoin centreline · No | Yes (2725 ruling already settles the silence) |
| YAAT-2726 A 360 or S-turn in the pattern drops a controller altitude given on the leg | Carry the leg CM/DM through a 360 or S-turn (flagged as an owner behaviour change)? | Carry it · Re-target pattern altitude | Carry (boundary-hold path already does) |

### Taxi navigator: speed, braking and turns

| Issue | Question | Options | Recommended |
|---|---|---|---|
| YAAT-1746 Publish the line-up's straight-segment speed, not the arc speed, on non-arc segments | Which speed does a straight line-up segment publish? | TaxiCornerSpeed · Plan MaxSpeedKts | None stated |
| YAAT-1972 Refuse a ground turn about for skid helicopters | Refuse ground turn-about for skid helicopters if the data can tell? | Refuse, suggest ATXI · Record that ATXI covers it | Refuse if the FAA ACD shows gear type |
| YAAT-1974 Judge a rolling turn about on a runway one way at the gate and the navigator | Which bound judges a rolling turn-about on a runway? | Runway half-width · Taxiway (TDG) half-width | Runway (inference: it is on runway pavement) |
| YAAT-2276 UnableStopCapKts reads a bar scan an AT-node arrival made stale the same sub-tick | Should the unable-stop cap rescan after an AT-node arrival? | Rescan and re-baseline replays · Keep byte-identical | Rescan (BrakeForUnclearedBar already does) |
| YAAT-4256 The ground navigator's turn-about strays from its primitive's exit pose and the reversal's speed cap | Is each turn-about mismatch a navigator defect or a wrong primitive/cap? | Fix navigator · Fix primitive/cap | None stated |

### Ground traffic: follow, give-way and conflicts

| Issue | Question | Options | Recommended |
|---|---|---|---|
| YAAT-3917 TAXI A after a push at KSFO E3K beside E2 turns within the parked aircraft's floor and is not held | Should a taxier whose flown turn enters a parked aircraft's floor be held, or should the push end further back? | Hold the taxier · End the push further back | none stated; measure 3916 first |
| YAAT-1538 After HOLD drops an armed follow at a bar, a CROSS may use the stale pre-FOLLOWG taxi route | After HOLD drops an armed follow, what does CROSS do? | Cross at the held bar and stop clear · Refuse with "request taxi instructions" | none (issue says owner decides) |
| YAAT-2126 Keep a deferred give-way waiting when its taxi route stops building | What happens to a deferred give-way whose taxi route stops building? | Keep waiting on the last route judgement · End with an "unable" the instructor sees | either; issue rules out release on geometry alone |
| YAAT-675 Keep a follower on the fillet arc when it re-plans at the arc's start | Should a re-plan at an arc start begin at the junction behind, or at the arc ahead? | Junction node · The arc about to be driven, so the fillet is flown | the arc (the issue title); the settled ruling covers only the test scope |
| YAAT-1391 Stop a follower planning a head-on merge at the end of its lead's route (OAK TAXI B R, 048° against 228°) | What does a follower do when the lead route ends facing it? | Refuse the merge · Re-plan to another merge | none; needs aviation-sim-expert |
| YAAT-838 Respect runway rank in the ground-conflict tie-break and runway-user skip | Should obstacles on runway pavement that no phase marks as runway users be excluded from the runway-user closing-check skip? | Include physical obstacles · Leave as is | include; needs aviation review |
| YAAT-1316 Close the ground-conflict carry and trail-stop gaps the YAAT-1257 invariant pass found | How does a taxiing trailer brake onto a stopped leader? | Curve-limited braking like crossers · Floored firm-rate stop | none; needs aviation ruling |
| YAAT-690 Resolve a tail-to-tail pair of pushing aircraft that hold each other | How should a mutually held pusher pair resolve? | Losing tug pulls back toward its start · Only raise an anomaly / RPO line | pull back (issue "Wanted") |

### Pushback, tug moves and stands

| Issue | Question | Options | Recommended |
|---|---|---|---|
| YAAT-501 Live PUSH onto a taxiway can tow across other movement-area taxiways | Should a live PUSH that tows across another movement-area taxiway be refused? | Refuse · Warn · Leave | none; aviation review owed |
| YAAT-2951 StandFit and SmallestCoveringSpan disagree at a design-group boundary span | Is a design-group span cap inclusive or exclusive? | Inclusive (StandFit today) · Exclusive (SmallestCoveringSpan today) | none; check the ADG definition in the FAA reference |
| YAAT-884 PUSH B FACE SW from SFO G10 holds 113 ft off taxiway B | Is a FACE push that stops 113 ft off taxiway B intended? | Defect: end on the centreline · Intended: change the reported taxiway | defect (issue expects the centreline) |
| YAAT-3755 PUSHP on a densely drawn curve: the all-stub fallback chord can end the tow ~30° off the centreline | Should the all-stub PUSHP fallback use the last straight run's chord? | Last straight run chord · Keep join-to-stop chord | last straight run (bounds error at 5 ft) |
| YAAT-3909 A new TAXI keeps the taxier's tow-warning latch, so a re-routed taxier meeting the same resting tow is not warned again | Does a new TAXI clearance clear the tow-warning latch? | Prune on phase instance change · Keep the latch | prune on instance |
| YAAT-348 CWT F length fallback overstates turboprops (AN26, DH8D, C130): pick by category | What length should CWT F turboprops fall back to? | About 90 ft by category · Keep 125 ft | 90 ft, via aviation-sim-expert |
| YAAT-2065 Read back the turn-about note when a post-push taxi reverses after a short first leg | How short a first leg should the turn-about note look past? | A fixed distance · Any leg shorter than the turn needs | none; judgement call |

### Ground commands: grammar and readbacks

| Issue | Question | Options | Recommended |
|---|---|---|---|
| YAAT-866 Expedite a CROSS EXP at a taxiway bar | What does "without delay" mean past a taxiway hold short? | Expedite past the bar · Drop the words from the echo | none; docs/plans/ground-expedite.md covers runway crossings only |
| YAAT-1342 HoldingInPositionPhase rejection text offers RES, which the phase rejects | Should HoldingInPositionPhase accept RES, or stop offering it? | Drop RES from the text · Make RES resume a stored route | drop it (smaller; text still says "issue RES" at HoldingInPositionPhase.cs:192) |
| YAAT-634 Apply a stored takeoff clearance only where the taxi ends at its runway | Apply a stored takeoff clearance only at its bar, or refuse to store it against a mid-route HS? | Apply only where the route ends at that bar, else drop and ask · Refuse to store | first (listed as the fix direction) |
| YAAT-833 End LAND @NAME at a taxiway spot holding in position, not parked | Should every LAND form take its end state from the node type resolved? | Yes (orchestrator widening, not owner-ruled) · Only @NAME resolving to a spot | yes; 7110.65 3-11-1.c and AIM 4-3-17.b cited in the issue |

### Replay, snapshots and recordings

| Issue | Question | Options | Recommended |
|---|---|---|---|
| YAAT-2182 Make IssueDerived apply or refuse a RecordedAmendFlightPlan instead of recording it unapplied | Should IssueDerived apply a RecordedAmendFlightPlan or refuse it? | Apply · Refuse | none until callers are listed |
| YAAT-4027 Confirm and announce take-control for weather, generator, live-traffic and web vStrips routes | Do weather, generator, live-traffic and web vStrips routes confirm take-control or get refused during playback? | Confirm and announce, as YAAT-4018 does · Refuse during playback | confirm (matches commands) |
| YAAT-842 Close the replay and hub-contract gaps found in YAAT-828's review | Should the untowered runway pick weigh tailwind when every end is past the limit (item 4)? | Weigh tailwind · Keep straight-in | none; aviation ruling |

### Live traffic

| Issue | Question | Options | Recommended |
|---|---|---|---|
| YAAT-2294 Live traffic descends to the MVA of the chart that governs it, not the highest overlapping chart | Which MVA chart governs a live-traffic aircraft in an overlap? | The facility it is in · Its destination approach control | none; aviation review |
| YAAT-3010 Pattern traffic gets both a departure strip and an arrival strip | Does a local pattern aircraft get one strip or two? | One · Departure and arrival | none; aviation ruling on vStrips practice |

### Weather and winds

| Issue | Question | Options | Recommended |
|---|---|---|---|
| YAAT-4185 FD winds-aloft fallback is dead: AWC retired the wind/temp tables for every region but other_pac | What replaces the dead FD winds fallback? | Remove FD path, GFS only with a clear status · Find the replacement product · Keep other_pac only with its own header levels | remove unless the replacement is found (AWC retired the tables) |
| YAAT-4184 Live weather for ZUA: no ARTCC boundary, so the GFS grid fetch returns NoBoundary | How does ZUA get a GFS box? | Add a boundary polygon to the shared geojson · Build the box from visibilityCenters | visibilityCenters (no other geojson reader is affected) |

### Client UI: views, menus and windows

| Issue | Question | Options | Recommended |
|---|---|---|---|
| YAAT-298 Server admin settings are stored but nothing reads them: wire them up or remove them | Wire up the server admin settings or remove them? | Remove setting, methods, doc rows, hub methods · Build the admin UI | remove unless a UI was intended (nothing calls AdminAuthenticateAsync) |
| YAAT-2247 Give RadarCanvas, GroundCanvas and ScopeCanvas one disposal lifetime (Dispose is never called today) | What disposal lifetime do the map canvases get? | Dispose after last queued draw · Drop IDisposable | none; note the authoring windows now call MapCanvas.Dispose, so the issue text is partly stale |
| YAAT-2743 End a map canvas pan when its button is released outside the window | Should a released-outside pan end (behaviour change on Scope and Ground)? | Capture and end on capture lost · Leave | capture |
| YAAT-3517 Terminal readers and Clear still see recorded lines playback has not reached | Should automation readers and Clear see only visible terminal lines? | Visible only · Keep all | visible only |
| YAAT-3534 Seed the IFR arrival latch for an aircraft spawned in a hold | Seed the IFR arrival latch for an aircraft spawned in a hold? | Seed within IfrArrivalLeaveRadiusNm · Leave | seed (reviewer option) |
| YAAT-2426 Draw the nav-route overlay's hold, procedure-turn and orbit turns at the aircraft's own turn rate, not 3°/s | Which turn rate should hold and procedure-turn overlays draw? | The aircraft TurnRate · Standard rate / 25 degree bank per AIM 5-3-8 | aircraft rate (matches what the sim flies) |

### Context menus and flyouts

| Issue | Question | Options | Recommended |
|---|---|---|---|
| YAAT-954 Refuse or round off-hundred altitudes typed into menu altitude boxes | Should a menu altitude box refuse or round an off-hundred altitude? | Refuse with a note, in one place · Round to the nearest hundred and show it · Send four-digit feet where the verb accepts it | Refuse (code favours: FixValueFlyout.ParseSpeed already refuses off-step values) |
| YAAT-1089 Menu fix boxes accept any text as a known fix before navigation data loads | Should a fix box refuse input while navdata is not loaded? | Keep accepting any word and let the server refuse · Disable the box until navdata loads · Refuse with "navigation data not loaded" | Keep accepting (code favours: FixValueFlyout.TypedFix documents "any word while it is not loaded") |
| YAAT-930 Refuse unresolvable route rows and out-of-range speeds in the Cross fix flyout | What should an unresolvable route row show, and what caps the Speed box? | Grey the row "Not a known fix"; fixed ceiling shared with the parser · Omit the row; ceiling from the aircraft envelope | Grey the row (issue names it first); ceiling: no preference found |
| YAAT-1897 Speed flyout: an unprofiled jet at FL650 gets knots but no Mach rows (non-monotonic SpeedValues) | Is the missing Mach rows case at FL650 worth fixing? | Cancel as unreachable altitude · First probe a real type at a real altitude, fix only if it shows · Make SpeedValues monotonic now | Probe first (the issue says so) |

### Client-driver MCP and automation pipe

| Issue | Question | Options | Recommended |
|---|---|---|---|
| YAAT-1236 crc_stop: take a cancellation token and stop waiting minutes on the gate | May crc_stop cancel a launch in flight? | Yes, stop cancels the launch · No, stop waits only its advertised 10 s and then refuses | None stated |
| YAAT-1049 Make a concurrent second automation-pipe Dispose wait for the first; observe the read-ahead task | Should "nothing connects after Dispose returns" hold for every caller? | Yes, later callers wait for the first · No, close gap 1 and keep only the read-ahead fix | Drop gap 1 (issue: both production callers run on the UI thread); the 2026-10-24 comment says gap 1 needs re-describing |
| YAAT-1249 wait_until answers met:false when its final log read finds the match after the last poll | At the wait_until deadline, how is a log match read after the last poll decided? | Run one last UI poll · Decide met off the UI thread for log-only conditions | None; reproduce red first |
| YAAT-3635 Client-driver processes outlive their session with no parent | Should the keeper also run for a session that launched no app? | Yes, it reaps the orphaned driver · No, make the driver exit on its own | None; find the cause first |
| YAAT-3636 Attach errors an async void UI handler throws after a tool answered | How should late UI-thread errors reach the caller? | Wait briefly after invoke/click · Attach errors since the previous call to the next result | Attach to the next result (no added latency; my inference) |
| YAAT-3637 Refuse a real-mode click_point whose point is over another app's window | Which processes may a real-mode click_point land on, now that real input at CRC is refused (c4d4dbe3, YAAT-3693)? | YAAT only · Any app the session launched or targeted; refuse other apps · Keep as is | YAAT only: the issue's "YAAT or CRC" predates or ignores the CRC refusal |
| YAAT-3679 Route a CRC pipe owned by another user out of CrcAdoption's error catch-all | Is a CRC pipe owned by another user "not our CRC" or an error? | Unrecord with a Warning · Keep the entry and report an error | None; comment adds JsonException and lock-file UnauthorizedAccessException to the same catch |
| YAAT-302 Client driver: prepare_take selects the Radar View tab | Does the issue close on prepare_take alone (done: AutomationTools.Recording.cs:118), or must get_framing report the shown tab? | Close; a comment says it is fixed once feat/yaat-scope merges, which it has · Keep for the get_framing tab field | Close (comment favours); Framing in AutomationTools.Radar.cs has no tab field |

### Test fixtures and harness

| Issue | Question | Options | Recommended |
|---|---|---|---|
| YAAT-2773 Make LayoutCloner.DeepClone copy every serialized runway member | LayoutCloner now documents that it does not copy these members; copy them anyway? | Cancel as intended (helper is for fillet comparison) · Copy every member and pin byte equality | None; the docstring favours cancel |

### Gate, test-all and CI runs

| Issue | Question | Options | Recommended |
|---|---|---|---|
| YAAT-1967 Keep LM-Kit from raising the client and its UI test host to High priority | Should the shipped client and its test host run at High priority after LM-Kit starts? | Restore the captured priority in the product · Restore only in tests (or a seam that skips LM-Kit) | None stated |

### GuideCapture, release and Discord tooling

| Issue | Question | Options | Recommended |
|---|---|---|---|
| YAAT-4297 Make the ERAM radar-bar guide capture reproducible and show the YAAT menu its caption names | Pin NEXRAD data or disable it in guide scenes, and open the menu or fix the caption? | Disable NEXRAD; fix the scene so the YAAT menu is open · Fixed NEXRAD data; change the caption | Disable and open the menu (RadarBarEramScene.cs:10-26 intends the menu open) |
| YAAT-1211 Close the cron-versus-webhook races in the Discord thread rename | Serialize per-thread Discord work or narrow each window? | Durable Object per thread · Compare-and-settle on title plus record shape check · Cancel: races are cosmetic | Narrow the windows (smaller change; my inference) |

### Backlog

| Issue | Question | Options | Recommended |
|---|---|---|---|
| YAAT-696 Clear an unable hold-short bar's moved stop when a CROSS re-arms it | 93dd860a8 says an unable bar keeps its moved stop on re-arm; is that the rule, or should CROSS then HS judge afresh? | Keep current behaviour and cancel · Clear Unable and the moved stop on re-arm | None without an aviation review; code favours current behaviour (HoldShortAnnotator.ReArm comment) |
| YAAT-4225 Some vNAS ground maps author parking headings magnetic; yaat reads them all as true | How should magnetic parking headings be detected? | Find a vNAS authoring field or convention · Per-map median against declination · Per-airport override list | Check for a convention first (issue order) |
| YAAT-3869 Solo plain-language direct to several fixes may send only the first fix | Should solo "direct A B" take every fix or refuse the line? | Take every fix · Refuse naming the unused fix | Either per issue; test the rule mapper first |
| YAAT-3919 Active-runways prompt pre-fills D86 with a value the server refuses as not a runway (S3-FAT-7) | Should the active-runways prompt pre-fill a valid runway or leave the D86 row empty? | Leave it empty · Omit airports with no usable runway · Fix the navdata/pre-fill source | None; find why D86 is not a runway first |

## Cause groups

### Pilot readbacks and phraseology

- **Readback rendered from the typed rule, with no readback route** (PhraseologyVerbalizer.ExtractArgs/RulesByType and PhraseologyRules have no readback-only text: optional words are spoken, DCTF has no rule, ADCT row doubles as the STT pattern): YAAT-703, YAAT-1105, YAAT-3545
- **Handler readbacks lost or mis-matched in multi-command blocks** (Handler-built readbacks are attached to blocks by command type only, or dropped on the tower-driver and deferred-block paths (PilotResponder.BuildClause, CommandDispatcher TowerSiblingMessages / ApplyTowerDriverSiblings)): YAAT-3444, YAAT-3704, YAAT-3705, YAAT-3708
- **Fire-time or refused command not voiced correctly in solo** (Refusals raised after issue lose PilotUnable or speak instructor text (FlightPhysics.ApplyBlock, FireDeferredDispatch, QueueSoloUnableIfNeeded)): YAAT-1421, YAAT-3121, YAAT-3523
- **Missing or wrong clause in PilotResponder builders** (Per-clause omissions in PilotResponder / DepartureClearanceHandler readback builders (same files, not one root cause)): YAAT-1091, YAAT-1092, YAAT-1128, YAAT-1129, YAAT-1793
- **Number and letter speaking in PhraseologyVerbalizer** (SpellDigit says "nine"; SpellRouteElement spells J/Q phonetically; callsign speller pauses in Piper): YAAT-1109, YAAT-3583, YAAT-1151
- **Readback or answer routing differs by path** (RFIS/contact/SAY answers skip the shared routing and ordering (RouteRpoSayReadback, RouteReadback, frequency meter)): YAAT-1496, YAAT-1503, YAAT-1893, YAAT-3718

### Controller-AI coaching

- **PatternCommandHandler resume of an interrupted leg** (360/S-turns rebuild the leg without its state (ClonePatternPhase, TryMakeSTurns). Both are already committed on branch y4206-local-handoff, not main; related open YAAT-4287, 4288, 4289, 2726 are in the traffic-pattern project): YAAT-4268, YAAT-4283

### YAATEdit in YAAT

- **ScenarioBrowser/Editor import, save and store concurrency** (Working copy and sidecar are read, written and restamped without one lock or stamp check (LocalScenarioStore.Authoring, ScenarioEditorViewModel, ScenarioBrowserViewModel)): YAAT-3351, YAAT-3352, YAAT-3353, YAAT-3355, YAAT-3356
- **ScenarioEditor question flow** (Leave/replace/save questions re-judge or stack (ScenarioEditorViewModel, ScenarioBrowserViewModel; YAAT-3240 follow-ups)): YAAT-3369, YAAT-3400, YAAT-3402
- **Export-all and resync status in ScenarioBrowserViewModel** (Resync flags and status overwrite or stick (ScenarioBrowserViewModel.Resync.cs)): YAAT-2961, YAAT-3371
- **Scenario load result versus event arrival order** (Client assumes broadcast/result ordering during a load): YAAT-369, YAAT-3539

### YAAT Scope

- **Client lookup or usage text narrower than the server or parser rule** (Hand-kept client copies of a rule (FLID forms, .view usage, fixed keybind chords)): YAAT-3599, YAAT-4082, YAAT-3485
- **Video map loading and parsing** (VideoMapService / VideoMapParser): YAAT-4051, YAAT-4068

### Runway exits and landing rollout

- **RunwayExitPhase exit-preference identity and restore** (_committedPreference/_lastResolvedPreference compared by reference and rebuilt on restore): YAAT-365, YAAT-368
- **Standing exit expedite judged from RequestedExit** (GroundCommandHandler.KeepsStandingExpedite compares against Phases.RequestedExit, which the hand-off rewrites; one IsExpeditingExit flag): YAAT-397, YAAT-398, YAAT-870
- **EXIT acknowledged then dropped or wrongly worded** (Exit instruction judged differently at or before the hand-off, or with nothing ahead (LandingPhase.JudgeExitReach, TickHandoff)): YAAT-3023, YAAT-3024, YAAT-1293, YAAT-1286
- **Exit geometry: angle and branch node** (AirportGroundLayout exit search (45 vs 46 degree threshold, null angle, Path[0] as branch id, straight edge past the fillet)): YAAT-376, YAAT-469, YAAT-513, YAAT-1281
- **Phase state left behind after landing or takeoff** (Landing clearance, taxi route and LAHSO copy are not cleared when the event completes): YAAT-694, YAAT-1949, YAAT-2194

### Hold shorts and runway crossings

- **TaxiingPhase.RunwayBeingLeft / crossing-underway detection** (Runway being left is inferred from route start node, first matching runway and bar presence): YAAT-756, YAAT-763, YAAT-764, YAAT-1766, YAAT-1771
- **Hold-short stop and fouling judged by nose only, centre, or different bars** (RunwayOccupancy, FollowingPhase, TaxiingPhase and CrossingRunwayPhase each measure differently): YAAT-410, YAAT-1542, YAAT-1757, YAAT-1809, YAAT-3336, YAAT-3572, YAAT-3573
- **Unable / moved-stop state on a hold-short bar** (HoldShortPoint.Unable and StopMoved survive re-clear or re-arm, or are set with no call (HoldShortAnnotator, TaxiingPhase.ReaimAtChangedHoldShort)): YAAT-688, YAAT-1672, YAAT-2005
- **Follower (FollowingPhase) crossing and hold-short commands** (The armed follow and the assigned route hold separate clearances (GroundCommandHandler follow paths)): YAAT-867, YAAT-3730, YAAT-3734, YAAT-3747, YAAT-3748, YAAT-3749, YAAT-3750
- **Refused command leaves clearances changed** (Route crossings and hold shorts are applied before the refusal check (TryApplyRouteCrossingsAndHoldShorts)): YAAT-1748, YAAT-3551, YAAT-3749
- **Auto-cross and route-end holds at a KSFO bar (YAAT-3453 debugger findings)** (Route-end / auto-cross interaction with TaxiRouteAutoCross, TaxiPathfinder, HoldShortAnnotator): YAAT-3851, YAAT-3852, YAAT-3853, YAAT-3854, YAAT-3867
- **Hold-short bar binding and placement** (HoldShortAnnotator / RouteMaterialiser bind the bar at the wrong node or position): YAAT-408, YAAT-468, YAAT-471, YAAT-583, YAAT-1704
- **Tail or crossing length past the far bar** (CrossingRunwayPhase tail clearance stops at the first binding stop): YAAT-1541, YAAT-1608, YAAT-1811, YAAT-1890

### Command parser and queue

- **Deferred WAIT payload kept as full source text** (PeelTransparentHead / DeferredDispatch.FromSnapshot re-run already applied work, or a payload has no SourceText): YAAT-677, YAAT-3856, YAAT-3866
- **Reaction-delayed command ordering and overtake** (CommandDispatcher.Supersede (ApplyOvertakes, ApplyTransparentCommand) and ReactionDelayPolicy): YAAT-2296, YAAT-3828, YAAT-3836, YAAT-3848, YAAT-3860, YAAT-3204
- **Queued or gated block applies partly or is left in a bad state** (Block fire path has no unit dry run or failure state (FlightPhysics.ApplyBlock, phase gate checks driver only)): YAAT-525, YAAT-1075, YAAT-1889, YAAT-3576, YAAT-3707, YAAT-3721
- **Comma and AS splitting done separately by each reader** (Client and router split compound text without the shared rules (ParseCompound, TrySplitSpecialCompound, PresetActingAs.Split)): YAAT-2879, YAAT-3873, YAAT-3875
- **Typed path and CRC or server path disagree** (Same verb has two grammars or two validations): YAAT-2236, YAAT-2950, YAAT-2957
- **Navdata not loaded** (Client and resolver call NavigationDatabase.Instance unguarded): YAAT-617, YAAT-3012

### Speed control and performance limits

- **Static takeoff and ground acceleration data** (Takeoff-roll behaviour keys on per-type profile data most types lack (groundAccelRate, staticRunUpSeconds, IsHeavy)): YAAT-3030, YAAT-3503, YAAT-3435
- **AircraftProfileDatabase sibling and override gaps** (Profile lookup borrows another type or an override-only entry): YAAT-3441, YAAT-3503, YAAT-1956
- **Wrong or borrowed rows in AircraftProfiles.json** (Profile JSON data is corrupt, zero, borrowed or flat): YAAT-3031, YAAT-560, YAAT-1917, YAAT-1956, YAAT-1584, YAAT-3975
- **Speed envelope and Mach limits** (Class Vmo/Mmo figures and ApplyMach / ProfileScheduleFloor judge limits without per-type data): YAAT-1916, YAAT-1917, YAAT-1957, YAAT-1810, YAAT-3105
- **FlightPhysics speed planner lead and lookahead** (UpdateSpeedPlanning / PlanFixSpeed timing and ceilings): YAAT-1684, YAAT-2740
- **FinalApproachPhase configuration stages ignore assigned or released speed** (FinalApproachPhase.OnStart runs TickPreConfigurationStages / latches _spacingCeilingKts without checking HasExplicitSpeedCommand): YAAT-3763, YAAT-3765
- **Approach-chain crossing speed lifecycle** (ApproachNavigationPhase fixes carry crossing stamps that no cancel path on the route reaches): YAAT-3717, YAAT-3719
- **Climb rate and ceiling data** (Climb rate has no decay or ceiling for some types): YAAT-3975, YAAT-3976

### Server: coordination, auto-accept and auto-track

- **Departure auto-track and coordination mark lifecycle** (AircraftTrack flags (AirportAutoTrackConsumed, RemoveCoordinationAtFloor) not set or cleared on every path): YAAT-3258, YAAT-2848, YAAT-3035

### Approaches and holds

- **InterceptCoursePhase capture, ceiling and timeout** (InterceptCoursePhase uses one lead, one flat timeout and a ceiling without the wind additive): YAAT-3754, YAAT-3778, YAAT-3791, YAAT-3793, YAAT-2424
- **Approach clearance rebuild and deferred clearance** (CommandDispatcher / ApplyApproachClearance rebuild paths lose or keep state): YAAT-2305, YAAT-2309, YAAT-1854, YAAT-3163
- **Approach altitude floors across phases and rebuilds** (ApproachNavigationPhase reads restrictions from the running phase only): YAAT-3420, YAAT-2309
- **S-turn resume during approach** (PatternCommandHandler.TryMakeSTurns resume drops the intercept or skips fix sequencing): YAAT-3727, YAAT-3728
- **Holding speed and leg timing** (HoldingPatternPhase.HoldingTargetSpeed / install-time leg length): YAAT-4200, YAAT-2068
- **Hold entry, hold end and route state** (HoldingPatternPhase clears and re-adds the route (OnStart, EndHold)): YAAT-3205, YAAT-2722, YAAT-2362, YAAT-2235, YAAT-2069, YAAT-1854
- **Go-around and missed approach dispatch** (GoAroundPhase / missed-approach trigger and GA fold paths differ): YAAT-3726, YAAT-3759, YAAT-3774, YAAT-4201

### Airport layout data and sidecars

- **Sidecar loader null tolerance** (AirportSidecarLoader reads sections and entries with no null check): YAAT-2142, YAAT-3171
- **GeoJsonParser leniency and culture** (GeoJsonParser.ClassifyFeatures / SanitizeJson / number parsing and warnings): YAAT-2956, YAAT-2686, YAAT-573, YAAT-637
- **Snap index and bar seating stale nodes** (RunwayCrossingDetector edits nodes/edges that CoordinateIndex, lead-ins or snapshots still hold): YAAT-2117, YAAT-1459, YAAT-1340
- **OAK 15/33 and SFO runway geometry source** (Layout geometry disagrees with CIFP/navdata): YAAT-1284, YAAT-2021, YAAT-1306

### STT tuning

- **Speech warm/swap status** (SpeechRecognitionService status is set unconditionally around PrewarmAsync/WarmAsync): YAAT-1673, YAAT-1674, YAAT-1733, YAAT-1732
- **Speech model install failures not surfaced** (SttModelCardViewModel.StateText / installer StatusMessage): YAAT-1694, YAAT-1732, YAAT-1634
- **CUDA backend replace or delete while loaded** (Installer and loader do not guard an in-use native set): YAAT-1629, YAAT-1633, YAAT-1760
- **ContextDecoder callsign resolution** (ContextDecoder.Callsign candidate selection and lead-ins): YAAT-1594, YAAT-1597, YAAT-1709, YAAT-1711
- **Phraseology templates for altitude and speed** (PhraseologyRules / PhraseologyMapper templates): YAAT-4038, YAAT-345, YAAT-226, YAAT-3878
- **Speech benchmark and eval tooling** (SttBenchRunner / sandbox runners measurement and fault reporting): YAAT-1718, YAAT-1737, YAAT-1723, YAAT-1555

### Scenarios, spawning and fleets

- **Due spawns and phase-less aircraft against RunwayStartGate** (RunwayStartGate / RunwayOccupancy classification at spawn): YAAT-3600, YAAT-3601
- **Spawn path omits state the other paths set** (ScenarioLoader / ArrivalRouteResolver / RecordedAppliers drop fields): YAAT-2361, YAAT-3124, YAAT-2146

### Runway safety and solo scoring

- **Runway occupancy lifetime of airborne and exiting aircraft** (RunwayOccupancy.ClassifyByPhase / ClassifyByPosition end or start a runway use at the wrong moment): YAAT-1369, YAAT-1336, YAAT-1474, YAAT-4249, YAAT-1971, YAAT-816, YAAT-3343, YAAT-1377
- **Solo evaluator keys on AssignedRunway and every aircraft** (SoloTrainingEvaluator.TryBuildState and pair loop): YAAT-1337, YAAT-826, YAAT-4270, YAAT-1226, YAAT-235, YAAT-1355
- **Low approach and option judged differently per judge** (RunwaySafetyAdvisor, SameRunwaySeparation and SoloTrainingEvaluator each decide): YAAT-1787, YAAT-1355, YAAT-1377
- **RunwaySafetyAdvisor gates and occupant filter** (WarnIfRunwayOccupied* context, stand-down and occupant tests): YAAT-818, YAAT-1218, YAAT-1480, YAAT-1481, YAAT-699
- **ASDE-X safety logic configuration and hold bars** (SimulationEngine.Asdex stores pushes unvalidated and rebuilds on a narrow key): YAAT-1490, YAAT-1498, YAAT-1502
- **ASDE-X roles per facility and runway pair** (AsdexRunwayUsers / LandedOnRunway / handover): YAAT-1497, YAAT-1582, YAAT-1610
- **Solo evaluation student-traffic filter** (Scoring has no notion of whose traffic it is): YAAT-4270, YAAT-4271, YAAT-4272, YAAT-1226

### SIDs, STARs and climb/descend via

- **IFR 400 ft turn gate** (InitialClimbPhase.IfrTurnAglFloor measured from field elevation): YAAT-3536, YAAT-3537, YAAT-3925, YAAT-2652
- **InitialClimbPhase deferred turn release** (_deferredTurnApplied set on release paths): YAAT-1858, YAAT-3519, YAAT-2652
- **DepartureProcedurePhase leg flying (course, sequence, declination)** (Coded-leg steering and sequencing in DepartureProcedurePhase): YAAT-1483, YAAT-1795, YAAT-1798, YAAT-2446, YAAT-3961, YAAT-4029, YAAT-1836
- **Climb via stays or is dropped wrongly** (Only altitude handlers cancel a climb via; vector and hold paths leave it): YAAT-1479, YAAT-1824, YAAT-1822, YAAT-3104
- **SidViaMode early return in vertical planning** (FlightPhysics.UpdateDescentPlanning returns on SidViaMode and the climb scan leaves the old target): YAAT-1845, YAAT-1870
- **Revert capture on restated or capped crossings** (NavigationCommandHandler CFIX revert/speed-ceiling capture and OverlayPublishedRestrictions): YAAT-1765, YAAT-3944, YAAT-1395
- **Published altitudes read from the wrong or all transitions** (FlownSidLegs / ceiling judge read passed or unidentified transitions): YAAT-1826, YAAT-3981
- **ODP cancellation and altitude rules** (AltitudeRestrictionInForce and ODP cancel paths do not separate graphic ODP, textual ODP and SID): YAAT-1850, YAAT-1861, YAAT-3947
- **Textual ODP extractor and export data** (tools/odp/build_textual_odps.py attributes words to the wrong group or writes false for unset): YAAT-3929, YAAT-3969, YAAT-3887, YAAT-3934
- **ODP runtime resolution** (OdpRouteResolver / ProcedureLegResolver / OdpAirport.ClausesFor / ResolveClimbCeiling): YAAT-3910, YAAT-3986, YAAT-3991, YAAT-3994, YAAT-3982

### Solo training: simulated controllers and call-ups

- **Solo calls routed or gated by the wrong context** (Pilot transmissions are raised on paths that do not know the solo flags or the tuned position: BuildMinimalContext at dispatch, and direct PilotResponder.QueueSoloPilotTransmission in FinalApproachPhase): YAAT-512, YAAT-2009
- **Terminal Say entries and voicing** (What gets voiced is decided by terminal entry kind and by which flush path sends it (RoomEngine.FlushTerminalEntries vs TickProcessor.BroadcastTerminalEntries; TIMER entry in SimulationEngine.Presets)): YAAT-3020, YAAT-1492
- **Departure ground call-up and request tracking** (What a pilot asks ground or delivery for and what closes it (InitialCallupCall, PilotRequestTracker, ReleasedToGround)): YAAT-1190, YAAT-1198, YAAT-4255, YAAT-2238

### Navigation data and route geometry

- **CIFP navaid tables keyed by ident alone or first record** (NavigationDatabase/CifpParser navaid dictionaries are keyed by ident (or ident, region), first record wins): YAAT-3508, YAAT-3513
- **CIFP field-code mapping** (CifpParser maps ARINC 424 codes to the wrong enum (waypoint description; altitude description)): YAAT-3605, YAAT-3162

### Docs, agent tooling and repo hygiene

- **docs-lint dead links and anchors** (Copied upstream manuals and subsystem docs carry anchors and links that resolve nowhere): YAAT-1434, YAAT-1491
- **Stale comments and doc lines** (Text not updated with the code): YAAT-350, YAAT-422

### Crossing speeds and speed revert

- **Delete-speed-restrictions silences controller speeds** (FlightPhysics speed planner and PublishedSpeedApplies treat a controller crossing speed like a published one under SpeedRestrictionsDeleted): YAAT-1763, YAAT-1848, YAAT-1920
- **Speed revert capture and restore** (NavigationCommandHandler.CaptureSpeedRevert/PlaceMachRevert/DispatchDepartFix and FlightPhysics.RestoreSpeedPastFix each handle only some revert shapes): YAAT-1813, YAAT-1846, YAAT-1849, YAAT-1918
- **Final-gate release and crossing cancel** (FlightPhysics.AutoCancelSpeedAtFinal / CancelControllerCrossingSpeedsInsideFinalGate (FlightPhysics.Triggers.cs)): YAAT-1800, YAAT-1801, YAAT-1803
- **Ended published speed survives** (LastCrossedPublishedSpeedKts / SpeedCeiling / rebuilt route keep a published speed after a vector or direct ended it): YAAT-1671, YAAT-1819, YAAT-1913
- **Legacy id-0 and transmission-id stamping** (Which crossing a speed cancels is judged by transmission id; id-0 and deferred blocks break it): YAAT-1764, YAAT-1803, YAAT-1921

### Server: CRC, ERAM, vEDST and rooms

- **Post-reconstruction resync and lifecycle drains** (State the rewind or pause path does not re-push or drain (TickProcessor latches, EramCoastStore, RoomEngine.DrainStateChangesToRoom)): YAAT-3889, YAAT-649, YAAT-1489
- **CRC/vEDST joined-session state** (CrcClientState Join/Session: pushes decided outside _joinedGate or off the push chain): YAAT-1003, YAAT-1017, YAAT-1021, YAAT-1125, YAAT-1324, YAAT-1865
- **Reads and writes outside the room gate** (Hub or periodic paths read mutable room state without the room lock): YAAT-960, YAAT-2243, YAAT-3622
- **Deletes and removals that miss a cleanup** (Track/target delete paths that skip one output (ASDE-X track list reset, ghost delete, TDLS mark, stale release)): YAAT-4234, YAAT-4197, YAAT-2242, YAAT-1122
- **CRC topic subscriptions and conflict re-send (YAAT-108(b) pass)** (CrcBroadcastService / CrcClientState topic handling keyed by name, not facility or owner): YAAT-3619, YAAT-3620, YAAT-3621
- **/vnas and dev-auth gating** (VnasCompatEndpoints and TrainingHub auth gates): YAAT-2711, YAAT-3613, YAAT-3237

### Direct-to, CFIX and crossings on approach

- **Kept or rebuilt approach loses or keeps wrong crossing data** (ApproachCommandHandler.CarryControllerCrossings and ApproachDirectTo rebuild/lead-ins): YAAT-1033, YAAT-3209, YAAT-3211, YAAT-3448, YAAT-3451
- **Constrained direct ends a descend via** (FlightCommandHandler.TakeRouteForConstrainedDirect): YAAT-3857, YAAT-3858
- **Dry run at issue differs from fire-time verdict** (CommandDispatcher.FiredBlock / FlightPhysics.ApplyBlock): YAAT-3847, YAAT-3449, YAAT-3448

### Taxi routing and airport layouts

- **Turn-about rule not applied on every taxi path** (Start bridges, TAXIAUTO, bare TAXI and headingless searches judge reversals differently (SegmentExpander, AutoRouter, TurnAboutFit)): YAAT-863, YAAT-1392, YAAT-1387
- **Detour-connector licensing** (SegmentExpander bridge search (BridgeDropReason, ClearedBefore, UnclearedRunAfterNm, runway fallback)): YAAT-919, YAAT-932, YAAT-1273, YAAT-4136
- **Destination-runway bar handling at or past the bar** (Bare TAXI {rwy} and TAXI {route} {rwy} judge the start bar differently): YAAT-1905, YAAT-1906
- **Lead-in lane and zero-length leg naming** (Junction-vertex lead-outs (RampLaneReposition.LeadOut)): YAAT-865, YAAT-872

### Traffic pattern and airborne FOLLOW

- **Restart copy of a pattern leg drops per-leg state** (PatternCommandHandler.ClonePatternPhase (Upwind/Crosswind/Base arms copy only Waypoints) and DownwindPhase.CloneForResume; YAAT-4283 (In Progress) is changing it): YAAT-1055, YAAT-2725, YAAT-2726, YAAT-4288, YAAT-4289
- **Pattern and approach state not cleared on leaving** (No shared clear point for assigned heading, approach clearance, armed reports, pending modifiers, pattern route fixes): YAAT-955, YAAT-1084, YAAT-1090, YAAT-2054, YAAT-1844
- **Controller altitude not honoured** (Phases overwrite or ignore Targets.AssignedAltitude / ceiling (VfrFollowPhase, TakeoffPhase, UpwindPhase.AtLegalTurnAltitude, pattern go-around)): YAAT-1500, YAAT-2255, YAAT-2257, YAAT-1085, YAAT-2726, YAAT-4288
- **FOLLOW turn-out and final join geometry** (VfrFollowPhase.TurnOut / final-join gate): YAAT-2196, YAAT-2273, YAAT-2216, YAAT-257
- **FOLLOW sequencing and fall-in path measure** (AirborneFollowHelper (LegRemainingNm, IsLeadAheadAcrossLegs, FallInSteer, LeadPathTrail.Project)): YAAT-2148, YAAT-1817, YAAT-1818, YAAT-2793, YAAT-2794, YAAT-2789, YAAT-2786
- **Pattern descent timing and speed (CVA suite)** (PatternEntryPhase / DownwindPhase / BasePhase start descent and turn late): YAAT-3154, YAAT-3156, YAAT-3157, YAAT-3810, YAAT-1816, YAAT-1821, YAAT-2425

### Taxi navigator: speed, braking and turns

- **Stop distance on arcs and past a node** (TaxiRoute.RemainingDistanceFt measures the chord to the end node, unsigned; TickBezier ignores the override stop): YAAT-689, YAAT-1470, YAAT-1975
- **Turn from rest or entry alignment ends off the centreline** (GroundNavigator.SetupSegment / BuildEntryAlignmentArc): YAAT-467, YAAT-2750, YAAT-1883, YAAT-685, YAAT-2110
- **Mid-curve fillet entry and playback** (GroundNavigator entry offset / Bezier resume and step): YAAT-488, YAAT-685, YAAT-1883, YAAT-4267
- **Turn-about verdict depends on where judged** (Turn-about gate and GroundNavigator use different bounds (pavement, hold lines, tie-breaks, category)): YAAT-912, YAAT-1974, YAAT-734, YAAT-735, YAAT-1304, YAAT-1972, YAAT-510, YAAT-4256
- **Speed set or ceiling ignored outside TaxiingPhase** (Ground phases set speed or cap directly (ClearRunwayPhase, FollowingPhase still TaxiSpeed; TaxiingPhase)): YAAT-314, YAAT-860, YAAT-868, YAAT-1308

### Ground traffic: follow, give-way and conflicts

- **Deferred GIVEWAY judged off the wrong model** (A deferred GIVEWAY sets no hold and falls back to the bearing check (FlightPhysics.IsGiveWayMet, SimulationEngine.DeferredCommands.IsGiveWayDeferredMet, which reads TaxiCommand only). 2003 and 2011 are in Ground commands.): YAAT-2126, YAAT-1587, YAAT-1588, YAAT-3602, YAAT-2003, YAAT-2011
- **FOLLOWG/HOLD/CROSS read the stale assigned taxi route** (Under a follow the handlers and CrossingTargets use AssignedTaxiRoute, not the driven route (FollowerRouteOf / DrivenRouteOf / ActiveOrStoredTaxiRoute). 1410 is in Ground commands.): YAAT-1535, YAAT-1538, YAAT-1774, YAAT-1410
- **FollowingPhase runway-clearing route** (FollowingPhase BuildClearingRoute / NextEdgeAway / ClearingTrafficAhead.): YAAT-507, YAAT-508, YAAT-765
- **Follow re-plan and merge rules** (FollowRoutePlanner (StartOf, LeadRouteMatchesPath, head-on merge at the lead path end).): YAAT-675, YAAT-564, YAAT-1391
- **CrossingRunwayPhase built slice under HOLD** (CrossingRunwayPhase re-plan and end-at-rest on a follow break-off.): YAAT-1540, YAAT-1546, YAAT-1996
- **Ground speed limit applied as a one-pass clamp** (A 0 kt limit is applied instantly (FlightPhysics speed update; trail match unfloored).): YAAT-837, YAAT-1316, YAAT-1298
- **Head-on: nothing stops the moving aircraft** (GroundConflictDetector gives no limit to a taxier driving head-on into one already stopped. Check 911 and 4198 after YAAT-4238 lands.): YAAT-911, YAAT-4198
- **Mutual yield with no tie-break** (Two ground aircraft each hold for the other. 690 and 2016 are pusher pairs; 1588 is deferred versus hold. YAAT-3942 is the planned breaker, but its debugger comment says standing cycles are hard by geometry.): YAAT-690, YAAT-2016, YAAT-1588
- **Predicted taxi path differs from the flown one** (Predicted sweeps (TaxierPathAhead, TugTaxiOutCheck stand-in route) disagree with what the navigator flies. 3923 is in Pushback.): YAAT-3916, YAAT-3917, YAAT-3923

### Pushback, tug moves and stands

- **Contact-floor rework (in flight)** (Parent YAAT-4226 and its children: released goers judged at real contact. Already one work stream; leave as is.): YAAT-4226, YAAT-4238, YAAT-4251, YAAT-4252, YAAT-4253, YAAT-4254, YAAT-4265, YAAT-4285, YAAT-4239
- **Pair gets no limit or no outline check** (ClassifyPair Stationary applies nothing; a crosser and a rerouted turn-about are not outline-checked.): YAAT-4240, YAAT-4241, YAAT-4248
- **Parked-neighbour judgement: planner versus detector re-sweep** (TugMovePlanner sweep against GroundConflictDetector TugMoveSweep / PushStandWait sampling and closing gate.): YAAT-3871, YAAT-3886, YAAT-3888, YAAT-3890, YAAT-3892
- **KSFO F6/F7 simultaneous-push standoff** (Same fixture (Yaat3906SimultaneousPushTests): held push will not move, no warning line, heading flicker.): YAAT-3928, YAAT-3930, YAAT-4093
- **Old pairwise pushback rules still reached** (Pairs that drop out of the swept-path call fall back to ResolvePushbackYield / ResolvePushbackSide. YAAT-4150/4151 are Done and these rules are still in GroundConflictDetector.cs.): YAAT-4168, YAAT-4214
- **Stand occupancy recorded at command time** (ParkingSpot is set to the destination when the tow is commanded (GroundCommandHandler.SetParkingSpotAtEnd).): YAAT-737, YAAT-3891
- **PUSHP stop computation and refusals** (GroundCommandHandler.PushPast.cs stop line, gap check and refusal wording; 3417 is the same overshoot rule on PUSH side moves (TugMovePlanner). YAAT-3416 (project Backlog) belongs here.): YAAT-3391, YAAT-3415, YAAT-3417, YAAT-3753, YAAT-3755
- **Push end pose against the target taxiway** (TugMovePlanner taxiway goal: stops too close to B, too far off B, or searches too far sideways.): YAAT-746, YAAT-861, YAAT-884
- **TugPathCheck gaps** (TugPathCheck.Check misses movement-area crossings, swallowed hold-short stubs and fused-arc bends.): YAAT-501, YAAT-2111, YAAT-2113
- **Outline size of towed or envelope footprints** (GroundOutline omits the tug ahead of the nose; envelope footprints take the wrong design group.): YAAT-3907, YAAT-2125

### Ground commands: grammar and readbacks

- **Taxi readback or warning disagrees with the route issued** (GroundCommandHandler taxi result text and cover rule.): YAAT-817, YAAT-1244, YAAT-1970, YAAT-2002, YAAT-1323
- **Readback drops a clearance modifier** (EXP and NODEL missing from readback or canonical form. YAAT-869 (bare CROSS EXP) is adjacent.): YAAT-832, YAAT-866, YAAT-3584
- **@GATE / TAXIAUTO / RTAXI handled unlike TAXI** (Alias resolution and verb lists cover TAXI only.): YAAT-2003, YAAT-2011, YAAT-2058
- **Spoken taxiway ids not spelled** (PilotResponder speaks raw ids (BuildHoldingShortTaxi) or pads connector names.): YAAT-1094, YAAT-1677
- **Departure clearance or runway tied to the wrong route end** (DepartureClearanceHandler / TryTaxi: stored clearance applied anywhere, refused CTO leaves the route, far-side bar assigns a runway. YAAT-635 is adjacent.): YAAT-634, YAAT-1657, YAAT-1714

### Replay, snapshots and recordings

- **Transient state absent from snapshots** (Fields not in AircraftSnapshotDto or the navigator/detector DTOs. 4266 is in Pushback.): YAAT-1505, YAAT-1788, YAAT-2958, YAAT-2745, YAAT-3587, YAAT-4266
- **Capture(restore(S)) is not S** (Restore re-normalises or re-derives stored values, or serialization differs after a round trip.): YAAT-2746, YAAT-2769, YAAT-3438
- **Line-up restore loses maneuver state** (LineUpPhase restore.): YAAT-653, YAAT-655
- **Sim-side replay load differs from the live server load** (ReplayDriver.To / SimulationEngine.LoadScenario skip or reorder load steps (auto-track, attendance, weather). 2290 is also a duplicate of 1958.): YAAT-1958, YAAT-2290, YAAT-2923, YAAT-842
- **Split queued block not rebuilt faithfully** (CommandDispatcher MatchSourceBlock and RebuildKeeping.): YAAT-1583, YAAT-4143
- **Bug-bundle anonymisation** (RecordingPseudonymizer / SessionLogAnonymizer / log scrubbing.): YAAT-730, YAAT-731

### Weather and winds

- **No winds aloft when the GFS box or FD fallback fails** (ZUA has no boundary and AWC retired the FD tables (LiveWeatherService windtemp). YAAT-796 is adjacent.): YAAT-4184, YAAT-4185

### Client UI: views, menus and windows

- **State not cleared when the aircraft list is replaced** (Wipe paths in MainViewModel skip the per-view and per-scenario clears that ReplaceAircraftFromManifest does. YAAT-2368 (project Backlog) belongs here.): YAAT-733, YAAT-2369, YAAT-2882, YAAT-3119
- **Client rebuilds the ground route overlay itself** (GroundViewModel re-plans from the route string, so it differs from the server route. 3902 (Pushback) is adjacent.): YAAT-196, YAAT-436, YAAT-444, YAAT-950, YAAT-2015
- **Global verbs fail or no-op silently** (MainViewModel SendPauseAsync / SendUnpauseAsync / SendSimRateAsync have no try/catch or usage answer. SIMRATE with a bad rate is in both issues.): YAAT-549, YAAT-2393
- **Settings bundle export reads stale or raw values** (UserPreferences / SettingsViewModel.Bundle export.): YAAT-2707, YAAT-3478
- **IfrArrival latch seeding and reset** (SituationClassifier LastFlightRules latch.): YAAT-3534, YAAT-3535
- **Native resources never disposed** (No shutdown or detach lifetime for disposable canvases and PilotVoiceService.): YAAT-2247, YAAT-4235
- **Aircraft list row and sort layout** (DataGridView.axaml columns and row details; MainWindow sort restore.): YAAT-2765, YAAT-3834, YAAT-3835

### Context menus and flyouts

- **Menu paths that assume navdata is loaded** (Menu builders call NavigationDatabase.Instance, or treat "not loaded" as "valid", while the client runs on without navdata (RunwayDesignators.cs:16; FixSuggester.CollectRouteFixNames; FixList.IsKnownFix returns true). YAAT-3012 (Command parser project) is the same class in the same file, FixSuggester.cs:112.): YAAT-922, YAAT-2315, YAAT-1089
- **Fix-value flyout validation** (FixValueFlyout / MenuCatalog.ParseAltitudeFeet accept values the sent command truncates or the parser refuses (2550 goes out as hundreds 025; speed has no ceiling; route rows are unchecked).): YAAT-930, YAAT-954
- **Point-menu Taxi here choices** (ClientMenuHost.GetTaxiChoices and PointTaxiFlyout build choices without handling dropped routes or the destination runway (ClientMenuHost.cs:139-145; PointTaxiFlyout.cs:200).): YAAT-888, YAAT-892

### Client-driver MCP and automation pipe

- **CrcSession launch and teardown lifetime** (One class (yaat-server tools/Yaat.ClientDriver.Mcp/Crc/CrcSession.cs): script start, cancel, hello wait, stop and dispose each miss a token, handle or exit case.): YAAT-1232, YAAT-1234, YAAT-1235, YAAT-1236, YAAT-1237, YAAT-1250, YAAT-3678
- **Std handles leak into child processes** (Process.Start in the MCP redirects no stdin and leaves std handles inheritable (CrcSession.cs:410-416; no SetHandleInformation under tools/). YAAT-392 (give the launched client a closed stdin) is the same class.): YAAT-1232, YAAT-1233
- **App close, kill and session record** (AppCloser.CloseAsync kills the whole tree when the close is not honoured (AppCloser.cs:63), and ProcessTools.StopProcessAsync unrecords whatever the outcome (ProcessTools.cs, "Forget(pid); Unrecord(identity)").): YAAT-237, YAAT-1176, YAAT-3639
- **Session lock and keeper races** (Session/AppLocks.cs and SessionKeeper.cs: liveness judged on the front, one launch marker per lock, read and delete in separate guard runs, orphaned drivers.): YAAT-3635, YAAT-3661, YAAT-3666, YAAT-3667
- **Automation host cancel and dispose** (src/Yaat.Client/Automation: handlers post to the dispatcher with no token; AutomationHost / NamedPipeTransport dispose returns early and drops the read-ahead task.): YAAT-1049, YAAT-1132
- **Tool failures that reach the caller empty or not at all** (I/O errors and async-void exceptions escape the tool result contract (WindowCapture.SavePng has no wrap). Weaker group: three sites, one contract.): YAAT-614, YAAT-3337, YAAT-3636
- **Recording pipeline child handling** (yaat-server Recording/ProcessRecordingBackend.cs misreads the cmd pipeline's children.): YAAT-2559, YAAT-2572

### Test fixtures and harness

- **Process-wide test state written by parallel tests** (Static NavigationDatabase, TestVnasData dir and app-data root are set process-wide and not restored.): YAAT-890, YAAT-2677, YAAT-3165
- **Server test stubs expose live lists** (CapturingLogger.Entries (line 15) and CapturingHubCallerClients.Sends (line 18) are read with no lock.): YAAT-1124, YAAT-1161
- **Tests that skip or pass without proving anything** (A missing file or procedure becomes a skip or an early return.): YAAT-1477, YAAT-1205, YAAT-2448

### GuideCapture, release and Discord tooling

- **GuideCapture scenes not deterministic** (Scenes shoot without waiting for, or pinning, the state shown (terminal order, status text, profile list, live NEXRAD).): YAAT-589, YAAT-1550, YAAT-4297
- **Discord worker thread writes** (tools/discord-bot/src/worker.js: discordPatch drops refusals, prefixThreadTitle (line 589) skips the length cap, rename and archive race across isolates.): YAAT-1207, YAAT-1210, YAAT-1211
- **prepare-release skill gaps** (.claude/skills/prepare-release/SKILL.md: no yaat-server CI check (around line 606 lists only leftos/yaat); hotfix PREV_TAG is the merged-into-main tag (line 29).): YAAT-2231, YAAT-2783

### Backlog

- **Explicit hold-short unable/re-arm handling** (GroundCommandHandler / HoldShortAnnotator: RES HS and re-armed bars do not carry or clear the unable judgement consistently (HoldShortAnnotator.ReArm, around line 632).): YAAT-683, YAAT-696
