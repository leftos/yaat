# YAAT-4278 part 5 of 5: open-defect triage (read-only)

PROTOCOL: 1 overlay: none, read CLAUDE.md; 2 README: done (head only, to locate docs); 3 Task Index: skipped, the issues name their files; 4 design docs: skipped, no verdict here turned on one; 5 source: done; 6 tree search: done (git grep), as the checks are per issue and no doc covers them

All six projects finished. Heads read: yaat 76c1813e5, yaat-server 845ba125. Nothing was built or run. An issue absent from LIKELY FIXED is not certified as still broken: many were spot-checked by one grep, and some (lock races, UI timing) not at all.

Headline: no confident duplicates, no confident cancel candidates, 4 likely fixed.

## Context menus and flyouts (16 open bugs)

### 1. CAUSE GROUPS
- **Menu paths that assume navdata is loaded**: Menu builders call NavigationDatabase.Instance, or treat "not loaded" as "valid", while the client runs on without navdata (RunwayDesignators.cs:16; FixSuggester.CollectRouteFixNames; FixList.IsKnownFix returns true). YAAT-3012 (Command parser project) is the same class in the same file, FixSuggester.cs:112. IDs: YAAT-922, YAAT-2315, YAAT-1089
- **Fix-value flyout validation**: FixValueFlyout / MenuCatalog.ParseAltitudeFeet accept values the sent command truncates or the parser refuses (2550 goes out as hundreds 025; speed has no ceiling; route rows are unchecked). IDs: YAAT-930, YAAT-954
- **Point-menu Taxi here choices**: ClientMenuHost.GetTaxiChoices and PointTaxiFlyout build choices without handling dropped routes or the destination runway (ClientMenuHost.cs:139-145; PointTaxiFlyout.cs:200). IDs: YAAT-888, YAAT-892

### 2. DUPLICATES
none

### 3. LIKELY FIXED
none

### 4. DECIDE ITEMS
- **YAAT-954**: Should a menu altitude box refuse or round an off-hundred altitude? Options: (a) Refuse with a note, in one place; (b) Round to the nearest hundred and show it; (c) Send four-digit feet where the verb accepts it. Recommended: Refuse (code favours: FixValueFlyout.ParseSpeed already refuses off-step values).
- **YAAT-1089**: Should a fix box refuse input while navdata is not loaded? Options: (a) Keep accepting any word and let the server refuse; (b) Disable the box until navdata loads; (c) Refuse with "navigation data not loaded". Recommended: Keep accepting (code favours: FixValueFlyout.TypedFix documents "any word while it is not loaded").
- **YAAT-930**: What should an unresolvable route row show, and what caps the Speed box? Options: (a) Grey the row "Not a known fix"; fixed ceiling shared with the parser; (b) Omit the row; ceiling from the aircraft envelope. Recommended: Grey the row (issue names it first); ceiling: no preference found.
- **YAAT-1897**: Is the missing Mach rows case at FL650 worth fixing? Options: (a) Cancel as unreachable altitude; (b) First probe a real type at a real altitude, fix only if it shows; (c) Make SpeedValues monotonic now. Recommended: Probe first (the issue says so).

### 5. CANCEL CANDIDATES
none

## Client-driver MCP and automation pipe (32 open bugs)

### 1. CAUSE GROUPS
- **CrcSession launch and teardown lifetime**: One class (yaat-server tools/Yaat.ClientDriver.Mcp/Crc/CrcSession.cs): script start, cancel, hello wait, stop and dispose each miss a token, handle or exit case. IDs: YAAT-1232, YAAT-1234, YAAT-1235, YAAT-1236, YAAT-1237, YAAT-1250, YAAT-3678
- **Std handles leak into child processes**: Process.Start in the MCP redirects no stdin and leaves std handles inheritable (CrcSession.cs:410-416; no SetHandleInformation under tools/). YAAT-392 (give the launched client a closed stdin) is the same class. IDs: YAAT-1232, YAAT-1233
- **App close, kill and session record**: AppCloser.CloseAsync kills the whole tree when the close is not honoured (AppCloser.cs:63), and ProcessTools.StopProcessAsync unrecords whatever the outcome (ProcessTools.cs, "Forget(pid); Unrecord(identity)"). IDs: YAAT-237, YAAT-1176, YAAT-3639
- **Session lock and keeper races**: Session/AppLocks.cs and SessionKeeper.cs: liveness judged on the front, one launch marker per lock, read and delete in separate guard runs, orphaned drivers. IDs: YAAT-3635, YAAT-3661, YAAT-3666, YAAT-3667
- **Automation host cancel and dispose**: src/Yaat.Client/Automation: handlers post to the dispatcher with no token; AutomationHost / NamedPipeTransport dispose returns early and drops the read-ahead task. IDs: YAAT-1049, YAAT-1132
- **Tool failures that reach the caller empty or not at all**: I/O errors and async-void exceptions escape the tool result contract (WindowCapture.SavePng has no wrap). Weaker group: three sites, one contract. IDs: YAAT-614, YAAT-3337, YAAT-3636
- **Recording pipeline child handling**: yaat-server Recording/ProcessRecordingBackend.cs misreads the cmd pipeline's children. IDs: YAAT-2559, YAAT-2572

### 2. DUPLICATES
none

### 3. LIKELY FIXED
none

### 4. DECIDE ITEMS
- **YAAT-1236**: May crc_stop cancel a launch in flight? Options: (a) Yes, stop cancels the launch; (b) No, stop waits only its advertised 10 s and then refuses. Recommended: None stated.
- **YAAT-1049**: Should "nothing connects after Dispose returns" hold for every caller? Options: (a) Yes, later callers wait for the first; (b) No, close gap 1 and keep only the read-ahead fix. Recommended: Drop gap 1 (issue: both production callers run on the UI thread); the 2026-10-24 comment says gap 1 needs re-describing.
- **YAAT-1249**: At the wait_until deadline, how is a log match read after the last poll decided? Options: (a) Run one last UI poll; (b) Decide met off the UI thread for log-only conditions. Recommended: None; reproduce red first.
- **YAAT-3635**: Should the keeper also run for a session that launched no app? Options: (a) Yes, it reaps the orphaned driver; (b) No, make the driver exit on its own. Recommended: None; find the cause first.
- **YAAT-3636**: How should late UI-thread errors reach the caller? Options: (a) Wait briefly after invoke/click; (b) Attach errors since the previous call to the next result. Recommended: Attach to the next result (no added latency; my inference).
- **YAAT-3637**: Which processes may a real-mode click_point land on, now that real input at CRC is refused (c4d4dbe3, YAAT-3693)? Options: (a) YAAT only; (b) Any app the session launched or targeted; refuse other apps; (c) Keep as is. Recommended: YAAT only: the issue's "YAAT or CRC" predates or ignores the CRC refusal.
- **YAAT-3679**: Is a CRC pipe owned by another user "not our CRC" or an error? Options: (a) Unrecord with a Warning; (b) Keep the entry and report an error. Recommended: None; comment adds JsonException and lock-file UnauthorizedAccessException to the same catch.
- **YAAT-302**: Does the issue close on prepare_take alone (done: AutomationTools.Recording.cs:118), or must get_framing report the shown tab? Options: (a) Close; a comment says it is fixed once feat/yaat-scope merges, which it has; (b) Keep for the get_framing tab field. Recommended: Close (comment favours); Framing in AutomationTools.Radar.cs has no tab field.

### 5. CANCEL CANDIDATES
none

## Test fixtures and harness (17 open bugs)

### 1. CAUSE GROUPS
- **Process-wide test state written by parallel tests**: Static NavigationDatabase, TestVnasData dir and app-data root are set process-wide and not restored. IDs: YAAT-890, YAAT-2677, YAAT-3165
- **Server test stubs expose live lists**: CapturingLogger.Entries (line 15) and CapturingHubCallerClients.Sends (line 18) are read with no lock. IDs: YAAT-1124, YAAT-1161
- **Tests that skip or pass without proving anything**: A missing file or procedure becomes a skip or an early return. IDs: YAAT-1477, YAAT-1205, YAAT-2448

### 2. DUPLICATES
none (YAAT-4089 already has YAAT-4172 and YAAT-2967 already has YAAT-3289 closed into it)

### 3. LIKELY FIXED
none

### 4. DECIDE ITEMS
- **YAAT-2773**: LayoutCloner now documents that it does not copy these members; copy them anyway? Options: (a) Cancel as intended (helper is for fillet comparison); (b) Copy every member and pin byte equality. Recommended: None; the docstring favours cancel.

### 5. CANCEL CANDIDATES
none

## Gate, test-all and CI runs (9 open bugs)

### 1. CAUSE GROUPS
none

### 2. DUPLICATES
none

### 3. LIKELY FIXED
- **YAAT-3921**: Commit 4eded0fd3 (Refs YAAT-4075, released v0.22.2-beta) keeps one baseline per runtime; tests/Yaat.Sim.Tests/TestData/tick-allocation-baseline.json has win-x64 495225, against the issue's measured 495,294 (limit is +10%). Its "decide per-platform" question is settled by the same commit. Not run here. YAAT-4089 (osx-arm64 alone) stays open.

### 4. DECIDE ITEMS
- **YAAT-1967**: Should the shipped client and its test host run at High priority after LM-Kit starts? Options: (a) Restore the captured priority in the product; (b) Restore only in tests (or a seam that skips LM-Kit). Recommended: None stated.

### 5. CANCEL CANDIDATES
none

## GuideCapture, release and Discord tooling (11 open bugs)

### 1. CAUSE GROUPS
- **GuideCapture scenes not deterministic**: Scenes shoot without waiting for, or pinning, the state shown (terminal order, status text, profile list, live NEXRAD). IDs: YAAT-589, YAAT-1550, YAAT-4297
- **Discord worker thread writes**: tools/discord-bot/src/worker.js: discordPatch drops refusals, prefixThreadTitle (line 589) skips the length cap, rename and archive race across isolates. IDs: YAAT-1207, YAAT-1210, YAAT-1211
- **prepare-release skill gaps**: .claude/skills/prepare-release/SKILL.md: no yaat-server CI check (around line 606 lists only leftos/yaat); hotfix PREV_TAG is the merged-into-main tag (line 29). IDs: YAAT-2231, YAAT-2783

### 2. DUPLICATES
none

### 3. LIKELY FIXED
- **YAAT-638**: yaat-server tools/Yaat.GuideCapture/Scenes/LiveTrafficScene.cs feeds four SWIM tracks into LiveTrafficStore and throws if the shadows do not appear (commit d00a7b7d carries that guard); I viewed docs/user-guide/img/live-traffic.png: four green shadow datablocks and "LIVE · 4 tracks".
- **YAAT-3016**: yaat-server b424fcdd "fix: keep GuideCapture runs silent"; tools/Yaat.GuideCapture/ModuleInit.cs:59 sets SoundCueService.OutputFactory to SilentSoundCueOutput.

### 4. DECIDE ITEMS
- **YAAT-4297**: Pin NEXRAD data or disable it in guide scenes, and open the menu or fix the caption? Options: (a) Disable NEXRAD; fix the scene so the YAAT menu is open; (b) Fixed NEXRAD data; change the caption. Recommended: Disable and open the menu (RadarBarEramScene.cs:10-26 intends the menu open).
- **YAAT-1211**: Serialize per-thread Discord work or narrow each window? Options: (a) Durable Object per thread; (b) Compare-and-settle on title plus record shape check; (c) Cancel: races are cosmetic. Recommended: Narrow the windows (smaller change; my inference).

### 5. CANCEL CANDIDATES
none

## Backlog (22 open bugs)

### 1. CAUSE GROUPS
- **Explicit hold-short unable/re-arm handling**: GroundCommandHandler / HoldShortAnnotator: RES HS and re-armed bars do not carry or clear the unable judgement consistently (HoldShortAnnotator.ReArm, around line 632). IDs: YAAT-683, YAAT-696

### 2. DUPLICATES
none

### 3. LIKELY FIXED
- **YAAT-4037**: yaat 3a17f9629 (Refs YAAT-3922, YAAT-4032): CommandDescriber.FormatCtoppHoverAltToken (line 2295) writes AltitudeResolver.FormatHundredsToken, whose contract (AltitudeResolver.cs:83-94) writes 550 as "0550". The round-trip test the issue asks for was not checked; confirm it exists before closing.

### 4. DECIDE ITEMS
- **YAAT-696**: 93dd860a8 says an unable bar keeps its moved stop on re-arm; is that the rule, or should CROSS then HS judge afresh? Options: (a) Keep current behaviour and cancel; (b) Clear Unable and the moved stop on re-arm. Recommended: None without an aviation review; code favours current behaviour (HoldShortAnnotator.ReArm comment).
- **YAAT-4225**: How should magnetic parking headings be detected? Options: (a) Find a vNAS authoring field or convention; (b) Per-map median against declination; (c) Per-airport override list. Recommended: Check for a convention first (issue order).
- **YAAT-3869**: Should solo "direct A B" take every fix or refuse the line? Options: (a) Take every fix; (b) Refuse naming the unused fix. Recommended: Either per issue; test the rule mapper first.
- **YAAT-3919**: Should the active-runways prompt pre-fill a valid runway or leave the D86 row empty? Options: (a) Leave it empty; (b) Omit airports with no usable runway; (c) Fix the navdata/pre-fill source. Recommended: None; find why D86 is not a runway first.

### 5. CANCEL CANDIDATES
none

## Notes for the owner rounds

- Already ruled, so not decide items: YAAT-562 (nearest airport with a landable runway, set as destination; ready to work), YAAT-177 and YAAT-3280 (parked until they recur).
- Partly stale bodies: YAAT-888's zero-routes case now answers "No route found" (ClientMenuHost.cs:139-142); the all-RouteChoice-null case remains (:144-145). YAAT-1250's exit message exists in WaitForPipeAsync, but a pipe that breaks before the exit is seen still escapes (LaunchRetries holds only TIMEOUT, CrcSession.cs:106). YAAT-3743 names Phases/Tower/RunwayOccupancy.cs; the file is now src/Yaat.Sim/Simulation/RunwayOccupancy.cs. YAAT-1159 quotes "{max depth}"; the marker is "<max depth>" (ReflectionJson.cs:25, MaxDepth = 4).
- YAAT-4089's comments carry newer measurements (osx-arm64 allocation test alone 496,617 fails; with the class run it measures about 338,000) and belong beside YAAT-4079.

## DOC DRIFT
- docs/discord-integration.md:34 says the thread title is truncated to Discord's limit with its prefixes; tools/discord-bot/src/worker.js:589 (prefixThreadTitle) adds the emoji with no cap. Code is wrong; YAAT-1207 owns the fix.

## TASK INDEX GAP
none (a backlog audit, not a change to one subsystem)

## MISSING ENTRY POINT
none

```json
{"groups":[{"project":"Context menus and flyouts","name":"Menu paths that assume navdata is loaded","cause":"Menu builders call NavigationDatabase.Instance, or treat \"not loaded\" as \"valid\", while the client runs on without navdata (RunwayDesignators.cs:16; FixSuggester.CollectRouteFixNames; FixList.IsKnownFix returns true). YAAT-3012 (Command parser project) is the same class in the same file, FixSuggester.cs:112.","ids":["YAAT-922","YAAT-2315","YAAT-1089"]},{"project":"Context menus and flyouts","name":"Fix-value flyout validation","cause":"FixValueFlyout / MenuCatalog.ParseAltitudeFeet accept values the sent command truncates or the parser refuses (2550 goes out as hundreds 025; speed has no ceiling; route rows are unchecked).","ids":["YAAT-930","YAAT-954"]},{"project":"Context menus and flyouts","name":"Point-menu Taxi here choices","cause":"ClientMenuHost.GetTaxiChoices and PointTaxiFlyout build choices without handling dropped routes or the destination runway (ClientMenuHost.cs:139-145; PointTaxiFlyout.cs:200).","ids":["YAAT-888","YAAT-892"]},{"project":"Client-driver MCP and automation pipe","name":"CrcSession launch and teardown lifetime","cause":"One class (yaat-server tools/Yaat.ClientDriver.Mcp/Crc/CrcSession.cs): script start, cancel, hello wait, stop and dispose each miss a token, handle or exit case.","ids":["YAAT-1232","YAAT-1234","YAAT-1235","YAAT-1236","YAAT-1237","YAAT-1250","YAAT-3678"]},{"project":"Client-driver MCP and automation pipe","name":"Std handles leak into child processes","cause":"Process.Start in the MCP redirects no stdin and leaves std handles inheritable (CrcSession.cs:410-416; no SetHandleInformation under tools/). YAAT-392 (give the launched client a closed stdin) is the same class.","ids":["YAAT-1232","YAAT-1233"]},{"project":"Client-driver MCP and automation pipe","name":"App close, kill and session record","cause":"AppCloser.CloseAsync kills the whole tree when the close is not honoured (AppCloser.cs:63), and ProcessTools.StopProcessAsync unrecords whatever the outcome (ProcessTools.cs, \"Forget(pid); Unrecord(identity)\").","ids":["YAAT-237","YAAT-1176","YAAT-3639"]},{"project":"Client-driver MCP and automation pipe","name":"Session lock and keeper races","cause":"Session/AppLocks.cs and SessionKeeper.cs: liveness judged on the front, one launch marker per lock, read and delete in separate guard runs, orphaned drivers.","ids":["YAAT-3635","YAAT-3661","YAAT-3666","YAAT-3667"]},{"project":"Client-driver MCP and automation pipe","name":"Automation host cancel and dispose","cause":"src/Yaat.Client/Automation: handlers post to the dispatcher with no token; AutomationHost / NamedPipeTransport dispose returns early and drops the read-ahead task.","ids":["YAAT-1049","YAAT-1132"]},{"project":"Client-driver MCP and automation pipe","name":"Tool failures that reach the caller empty or not at all","cause":"I/O errors and async-void exceptions escape the tool result contract (WindowCapture.SavePng has no wrap). Weaker group: three sites, one contract.","ids":["YAAT-614","YAAT-3337","YAAT-3636"]},{"project":"Client-driver MCP and automation pipe","name":"Recording pipeline child handling","cause":"yaat-server Recording/ProcessRecordingBackend.cs misreads the cmd pipeline's children.","ids":["YAAT-2559","YAAT-2572"]},{"project":"Test fixtures and harness","name":"Process-wide test state written by parallel tests","cause":"Static NavigationDatabase, TestVnasData dir and app-data root are set process-wide and not restored.","ids":["YAAT-890","YAAT-2677","YAAT-3165"]},{"project":"Test fixtures and harness","name":"Server test stubs expose live lists","cause":"CapturingLogger.Entries (line 15) and CapturingHubCallerClients.Sends (line 18) are read with no lock.","ids":["YAAT-1124","YAAT-1161"]},{"project":"Test fixtures and harness","name":"Tests that skip or pass without proving anything","cause":"A missing file or procedure becomes a skip or an early return.","ids":["YAAT-1477","YAAT-1205","YAAT-2448"]},{"project":"GuideCapture, release and Discord tooling","name":"GuideCapture scenes not deterministic","cause":"Scenes shoot without waiting for, or pinning, the state shown (terminal order, status text, profile list, live NEXRAD).","ids":["YAAT-589","YAAT-1550","YAAT-4297"]},{"project":"GuideCapture, release and Discord tooling","name":"Discord worker thread writes","cause":"tools/discord-bot/src/worker.js: discordPatch drops refusals, prefixThreadTitle (line 589) skips the length cap, rename and archive race across isolates.","ids":["YAAT-1207","YAAT-1210","YAAT-1211"]},{"project":"GuideCapture, release and Discord tooling","name":"prepare-release skill gaps","cause":".claude/skills/prepare-release/SKILL.md: no yaat-server CI check (around line 606 lists only leftos/yaat); hotfix PREV_TAG is the merged-into-main tag (line 29).","ids":["YAAT-2231","YAAT-2783"]},{"project":"Backlog","name":"Explicit hold-short unable/re-arm handling","cause":"GroundCommandHandler / HoldShortAnnotator: RES HS and re-armed bars do not carry or clear the unable judgement consistently (HoldShortAnnotator.ReArm, around line 632).","ids":["YAAT-683","YAAT-696"]}],"duplicates":[],"fixed":[{"id":"YAAT-3921","evidence":"Commit 4eded0fd3 (Refs YAAT-4075, released v0.22.2-beta) keeps one baseline per runtime; tests/Yaat.Sim.Tests/TestData/tick-allocation-baseline.json has win-x64 495225, against the issue's measured 495,294 (limit is +10%). Its \"decide per-platform\" question is settled by the same commit. Not run here. YAAT-4089 (osx-arm64 alone) stays open."},{"id":"YAAT-638","evidence":"yaat-server tools/Yaat.GuideCapture/Scenes/LiveTrafficScene.cs feeds four SWIM tracks into LiveTrafficStore and throws if the shadows do not appear (commit d00a7b7d carries that guard); I viewed docs/user-guide/img/live-traffic.png: four green shadow datablocks and \"LIVE · 4 tracks\"."},{"id":"YAAT-3016","evidence":"yaat-server b424fcdd \"fix: keep GuideCapture runs silent\"; tools/Yaat.GuideCapture/ModuleInit.cs:59 sets SoundCueService.OutputFactory to SilentSoundCueOutput."},{"id":"YAAT-4037","evidence":"yaat 3a17f9629 (Refs YAAT-3922, YAAT-4032): CommandDescriber.FormatCtoppHoverAltToken (line 2295) writes AltitudeResolver.FormatHundredsToken, whose contract (AltitudeResolver.cs:83-94) writes 550 as \"0550\". The round-trip test the issue asks for was not checked; confirm it exists before closing."}],"decide":[{"id":"YAAT-954","question":"Should a menu altitude box refuse or round an off-hundred altitude?","options":["Refuse with a note, in one place","Round to the nearest hundred and show it","Send four-digit feet where the verb accepts it"],"recommended":"Refuse (code favours: FixValueFlyout.ParseSpeed already refuses off-step values)"},{"id":"YAAT-1089","question":"Should a fix box refuse input while navdata is not loaded?","options":["Keep accepting any word and let the server refuse","Disable the box until navdata loads","Refuse with \"navigation data not loaded\""],"recommended":"Keep accepting (code favours: FixValueFlyout.TypedFix documents \"any word while it is not loaded\")"},{"id":"YAAT-930","question":"What should an unresolvable route row show, and what caps the Speed box?","options":["Grey the row \"Not a known fix\"; fixed ceiling shared with the parser","Omit the row; ceiling from the aircraft envelope"],"recommended":"Grey the row (issue names it first); ceiling: no preference found"},{"id":"YAAT-1897","question":"Is the missing Mach rows case at FL650 worth fixing?","options":["Cancel as unreachable altitude","First probe a real type at a real altitude, fix only if it shows","Make SpeedValues monotonic now"],"recommended":"Probe first (the issue says so)"},{"id":"YAAT-1236","question":"May crc_stop cancel a launch in flight?","options":["Yes, stop cancels the launch","No, stop waits only its advertised 10 s and then refuses"],"recommended":"None stated"},{"id":"YAAT-1049","question":"Should \"nothing connects after Dispose returns\" hold for every caller?","options":["Yes, later callers wait for the first","No, close gap 1 and keep only the read-ahead fix"],"recommended":"Drop gap 1 (issue: both production callers run on the UI thread); the 2026-10-24 comment says gap 1 needs re-describing"},{"id":"YAAT-1249","question":"At the wait_until deadline, how is a log match read after the last poll decided?","options":["Run one last UI poll","Decide met off the UI thread for log-only conditions"],"recommended":"None; reproduce red first"},{"id":"YAAT-3635","question":"Should the keeper also run for a session that launched no app?","options":["Yes, it reaps the orphaned driver","No, make the driver exit on its own"],"recommended":"None; find the cause first"},{"id":"YAAT-3636","question":"How should late UI-thread errors reach the caller?","options":["Wait briefly after invoke/click","Attach errors since the previous call to the next result"],"recommended":"Attach to the next result (no added latency; my inference)"},{"id":"YAAT-3637","question":"Which processes may a real-mode click_point land on, now that real input at CRC is refused (c4d4dbe3, YAAT-3693)?","options":["YAAT only","Any app the session launched or targeted; refuse other apps","Keep as is"],"recommended":"YAAT only: the issue's \"YAAT or CRC\" predates or ignores the CRC refusal"},{"id":"YAAT-3679","question":"Is a CRC pipe owned by another user \"not our CRC\" or an error?","options":["Unrecord with a Warning","Keep the entry and report an error"],"recommended":"None; comment adds JsonException and lock-file UnauthorizedAccessException to the same catch"},{"id":"YAAT-302","question":"Does the issue close on prepare_take alone (done: AutomationTools.Recording.cs:118), or must get_framing report the shown tab?","options":["Close; a comment says it is fixed once feat/yaat-scope merges, which it has","Keep for the get_framing tab field"],"recommended":"Close (comment favours); Framing in AutomationTools.Radar.cs has no tab field"},{"id":"YAAT-1967","question":"Should the shipped client and its test host run at High priority after LM-Kit starts?","options":["Restore the captured priority in the product","Restore only in tests (or a seam that skips LM-Kit)"],"recommended":"None stated"},{"id":"YAAT-4297","question":"Pin NEXRAD data or disable it in guide scenes, and open the menu or fix the caption?","options":["Disable NEXRAD; fix the scene so the YAAT menu is open","Fixed NEXRAD data; change the caption"],"recommended":"Disable and open the menu (RadarBarEramScene.cs:10-26 intends the menu open)"},{"id":"YAAT-1211","question":"Serialize per-thread Discord work or narrow each window?","options":["Durable Object per thread","Compare-and-settle on title plus record shape check","Cancel: races are cosmetic"],"recommended":"Narrow the windows (smaller change; my inference)"},{"id":"YAAT-696","question":"93dd860a8 says an unable bar keeps its moved stop on re-arm; is that the rule, or should CROSS then HS judge afresh?","options":["Keep current behaviour and cancel","Clear Unable and the moved stop on re-arm"],"recommended":"None without an aviation review; code favours current behaviour (HoldShortAnnotator.ReArm comment)"},{"id":"YAAT-4225","question":"How should magnetic parking headings be detected?","options":["Find a vNAS authoring field or convention","Per-map median against declination","Per-airport override list"],"recommended":"Check for a convention first (issue order)"},{"id":"YAAT-3869","question":"Should solo \"direct A B\" take every fix or refuse the line?","options":["Take every fix","Refuse naming the unused fix"],"recommended":"Either per issue; test the rule mapper first"},{"id":"YAAT-3919","question":"Should the active-runways prompt pre-fill a valid runway or leave the D86 row empty?","options":["Leave it empty","Omit airports with no usable runway","Fix the navdata/pre-fill source"],"recommended":"None; find why D86 is not a runway first"},{"id":"YAAT-2773","question":"LayoutCloner now documents that it does not copy these members; copy them anyway?","options":["Cancel as intended (helper is for fillet comparison)","Copy every member and pin byte equality"],"recommended":"None; the docstring favours cancel"}],"cancel":[]}
```
