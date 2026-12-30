# UI text review 2: main window, menus and scopes

Checkout X:/dev/yaat, main, aa7337795. Text: X:/dev/yaat/.tmp/n1230d/uitext/2-main-menus-scopes.md.

## Verdict

The newer text is good: the aircraft menus, their flyouts and the Radar's tooltips say in few words what happens, in a controller's own terms.

The older text around them is weaker. Errors say that something failed and then print the server library's raw message, the unload question never says that every aircraft goes, and the tooltips that explain a greyed item are attached so that a greyed item does not show them. Three hints send the reader to the wrong place: one autocomplete line describes a different trigger, one names a Settings page that does not exist, one names a command that now moves aircraft.

## How I read it

- **Whole:** the extract, 3791 lines, all of it. In screen order from the source: MainWindow.axaml, CommandInputView.axaml, the toolbar and overlays of GroundView.axaml, the head of TerminalPanelView.axaml, ScopeMapFlyout.axaml.
- **In the source, in part:** every C# line quoted here or listed in the fix list, most of them with the code around it. A script then compared the "now" text of all 318 fix rows with the source line it names; all matched.
- **Pictures:** 8 of those in docs/user-guide/img: main-window-overview, menu-scenario, radar-bar-stars, radar-bar-eram, ground-view, terminal-panel, timeline-playback, command-bar.
- **Not read:** the other three extracts, except the names of settings and commands I compared with mine. The app itself was not run, so what a disabled control shows is read from the code.
- **Rules' script:** check_text.py gave 63 findings. By eye, none led to a fault: most are a label listed twice in the extract.
- **Left out as never shown to a user:** the Automation tool descriptions, log messages, exception texts, the "… flyout" names used for keys, and the "[disabled]" and "[dim]" text forms.
- No list of approved lines exists for this repo (docs/agents holds no prose-critic.md), so nothing is marked "approved".

## Wrong about the app

For the orchestrator. Each has the line that contradicts it.

1. **ATFN's autocomplete line describes another trigger.** CommandInputController.cs:1087 says "At fix nautical miles {distance} — trigger at distance from fix". COMMANDS.md:2289 says "ATFN (at final)" and that it fires "within the specified distance (in NM) of the assigned runway threshold".
2. **The VFR refusal sends the user to a page that does not exist.** VfrCommandGate.cs:104 and 109 say "Settings > Scenarios". SettingsNavigation.cs:14 names the page "Scenario defaults".
3. **"set WARP 1 first" no longer changes the speed.** The server's refusal (yaat-server SimControlService.cs:42) reaches the terminal through MainViewModel.cs:4037. CommandRegistry.cs:368 has WARP as "Teleport aircraft to position"; the speed verb is SIMRATE (line 1303). The checkbox's tooltip still says "Not available while warped" (CommandInputView.axaml:528).
4. **"Open a room at a position…"** (MainViewModel.LiveSession.cs:33) is the tooltip of Start Live Session, which opens no room: the item is enabled only inside one (CanStartLiveSession, line 30, through CanLoadScenario, MainViewModel.cs:1073).
5. **A broken sentence in the terminal.** MainViewModel.LiveSession.cs:199 passes "Start live session" to a helper that writes "{action} scenario failed: {message}" (MainViewModel.Scenario.cs:866), so the user reads "Start live session scenario failed: …".
6. **"No approaches at {destination}"** (PtacFlyout.cs:120) also shows when the navigation data is not loaded, as its own comment on line 119 says. The two cases need two texts; I give no row, since the code has to tell them apart first.

## Faults

### 1. Errors that print the library's message

A failed action shows its short name, the word "error" and the exception's text. For a server refusal that text starts "An unexpected error occurred invoking 'KickMember' on the server. HubException:", and the reason comes last, in a status bar that neither wraps nor trims (MainWindow.axaml:641 to 646). The app has a helper that cuts this down to the reason, GfsGridFetcher.RefusalReason, whose comment describes this prefix. (The opening words are SignalR's own; I did not provoke an error to see one.)

- "Kick error: {ex.Message}" — MainViewModel.Rooms.cs:595
- "AS error: {ex.Message}" — MainViewModel.ActivePosition.cs:171
- "SimRate error: {ex.Message}" — MainViewModel.cs:3334
- "Save error: {ex.Message}" — MainViewModel.Weather.cs:791
- "Failed to kick member" — MainViewModel.Rooms.cs:589

**How common:** 44 strings of the form "X error: {…}" in this area, 43 of them with the raw ex.Message and none through the helper, which has 4 callers in the client. The same failure is also worded three ways: "error", "failed" and "refused" or "rejected" (MainViewModel.Rooms.cs:430 and 432 use two of them for one event). Four terminal lines start with "[WARN]" although the terminal already prints WRN before every warning; the other warnings do not.

**Where it comes from:** habit, one catch block copied to the next.

**Rewrite:** "Could not kick: {reason}", with {reason} cut by the helper.

**Before fixing:** MainWindow.axaml.cs:600 tests whether a connection failure starts with "Error:" to decide whether to retry, and MainViewModel.Scope.cs:255 to 279 lists the openings of Radar errors. Change text and test together.

### 2. The unload question does not say what it does

Someone picks Unload Scenario and is asked "Delete All Aircraft?", and the only sentence under it is "2 other client(s) are connected to this room". Nothing says the scenario goes, or that it goes for the others too. Kick has the reverse fault: it also bars the person's CID from the room until an instructor pulls them back (USER_GUIDE.md:3770), and neither button nor tooltip says so. There is no question first.

- "Delete All Aircraft?" — MainWindow.axaml:806
- "{otherCount} other client(s) are connected to this room" — yaat-server RoomEngine.cs:1356, in two pieces
- "Delete Anyway" — MainWindow.axaml:809
- "Kick" — MainWindow.axaml:1273 and 1317
- "Active: {0}" — MainWindow.axaml:1312, bound to a true/false value, so the row under a CRC student reads "Active: True"

**How common:** one of the six questions I read. Restart, Reset, Replace and the two forms of Take Control say what is lost; Exit only asks whether you are sure.

**Rewrite:** title "Unload the scenario?", text "Every aircraft is deleted, for everyone in the room. Others connected: 2.", button "Unload".

### 3. Greyed items whose reason cannot be seen

Six tooltips exist to explain a disabled control, but a disabled control shows its tooltip only with ToolTip.ShowOnDisabled, which none of them sets. The app sets it in Settings, the editors and the flyouts. A student sees a grey Load Scenario and no reason; a mentor, who can use it, is told that it needs a mentor. The sim-rate text exists only while its box is disabled, so it is never seen.

- "Loading a scenario requires a mentor or instructor." — MainWindow.axaml:112 and 118
- "Unloading a scenario requires a mentor or instructor." — MainWindow.axaml:142
- "Live traffic is not enabled on this server." — MainViewModel.LiveSession.cs:33
- "Sim rate is fixed at 1× while Live Traffic is on" — MainViewModel.cs:401

**How common:** 6 controls: MainWindow.axaml:112, 118, 126, 132 and 142, CommandInputView.axaml:274. Read from the code, not seen in the running app. Many more items grey with no tooltip at all (Load Weather, Session Report, Load Recording, Save Recording outside a room): not counted.

**Fix:** set ShowOnDisabled; the texts can stay. They also need the second cause: the same items are grey outside a room and while a scenario loads.

### 4. The code's own words on screen

These lines explain how the program works, in words only its writer has. A busy instructor stops at them and learns nothing to act on.

- "Blank before a filled field, and the present {feet} ft has no word the sim reads as it: type an altitude" — WarpFlyout.cs:145
- "kept: {word} sent in its place, since a gap would shift the slots" — WarpFlyout.cs:234
- "Follow traffic not reported in sight: FOLLOWF folds RTISF in (RPO only)" — AirborneTrafficFlyout.cs:53
- "[AutoTrack] Handoff to {targetLabel} queued (fireAt={fireAt}s, spawnDelay={spawnAt}s, handoffDelay={autoTrack.HandoffDelay}s)" — SimulationEngine.TrackAutomation.cs:153, on screen in radar-bar-stars.png
- "Save the drawn restricted areas and text as ARTCC sidecar JSON, one file per facility, for committing to the repo" — MainWindow.axaml:192
- "Click nodes to add waypoints. Right-click node to finish. Backspace to undo. Esc to cancel." — GroundView.axaml:249

**How common:** 25 rows in the fix list, by eye over the whole extract. "The sim" acts as a person in 7 of the flyout strings (it "keeps", "reads", "answers", "grades").

**Where it comes from:** lines written one at a time; the code comments beside them use the same phrases.

**Rewrite:** "Type an altitude: the present {feet} ft cannot be sent for you".

### 5. One thing, two names

The reader learns a word in one place and does not find it in the next. The worst cases:

| Thing | Names in the app | Glossary (docs/CONTEXT.md) |
|---|---|---|
| The Radar's STARS, ERAM or MIXED setting | "PROFILE" on the button; "layout" in 5 tooltips (ScopeButtonTips.cs:19 to 24); "ERAM mode" (MainViewModel.ScopeMapTools.cs:23); "Radar profile" in the status bar | Scope profile. "Layout" is the saved window arrangement |
| A Radar value set by hand | "forced" and "override" in tooltips (ScopeButtonTips.cs:26 to 29); "(pinned)" in the status bar (MainViewModel.Scope.cs:665) | Pin |
| Circling at a fix (HFIXL) | "Left 360s at fix…" in the menu (MenuCatalog.cs:160); "Hold at {frd} (left)" on a map click (line 1278). "Hold at fix…" is a holding pattern, another command | none |
| The speed flyout | "Assign speed" and "Speed…", one under the other, both open it (MenuCatalog.cs:152 and 153, SharedMenuGroups.cs:855 and 856) | none |
| Taking an aircraft off someone | "Give up control" for your own, "Unassign" for another's (MainViewModel.Rooms.cs:1353 and 1376); one server call | none |
| Aircraft still to appear | "48 pending spawns" on the tab (MainViewModel.cs:1149); "Delayed" in the list (AircraftModel.cs:381) | none |
| A shadow with no fresh report | "coasting" in its menu (SharedMenuGroups.cs:283); "stale" in the summary (MainViewModel.LiveSession.cs:259), which also says "live aircraft", a phrase the glossary rules out | Shadow |
| Flight strips and TDLS | "vStrips" and "vTDLS" on the tabs; "Strips", "TDLS" in the menus (MainWindow.axaml:84, 173, 178) | vStrips, vTDLS |
| The datablock's fourth line | "4TH LINE" in the DB menu, "LINE 4" in BRITE (ScopeToolbarButtons.cs:398 and 449) | none |
| Sending a drawn route | "Send" (taxi), "Send route" (push), "Confirm route" (Radar) | none |

And one name for two things: **"Take control"** ends a playback for the whole room (MainWindow.axaml:451) and also assigns one aircraft to yourself (MainViewModel.Rooms.cs:1345), the TAKE command and Ctrl+T. **"solo"** is a training mode, and also what Shift+Click does to a terminal filter (9 tooltips in TerminalPanelView.axaml).

**How common:** 68 rows in the fix list. Nautical miles: 12 strings show "nm" and 20 show "NM", and AirborneTrafficFlyout.cs has both (lines 99 and 364).

**Rewrite:** "Switches the Radar to the STARS profile."

### 6. The gear flyout: 26 settings, 4 explained, 10 renamed

Session Settings shows 26 controls; 4 have a tooltip. Settings › Scenario defaults explains each of the same settings, but 10 have other names there, so a user cannot look one up.

| In the flyout (CommandInputView.axaml) | In Settings (ScenarioDefaultsSection.axaml) |
|---|---|
| "Auto Cross-Runway:" (496) | "Aircraft cross runways automatically" |
| "Auto Pull-Up to Parallel" (504) | "Auto pull-up to hold short of parallel runway after landing" |
| "Validate DCT Fixes" (580) | "Validate DCT fixes against programmed route" |
| "Show Pilot Speech (RPO)" (582) | "Show sim-initiated pilot transmissions as pilot speech (RPO mode)" |
| "Auto cleared-to-land" (MainViewModel.cs:127) | "Auto-clear aircraft to land" |

"Validate DCT Fixes" says what the code does. The user gets a refusal of DCT to a fix the aircraft's route does not hold.

**Fix:** the same words in both places, and the first sentence of each Settings text as the flyout's tooltip. Scenario Setup has the same fault once: "Parking initial call-up interval" (MainWindow.axaml:938) against "Parking call-up interval:" (CommandInputView.axaml:334).

### 7. Capitals, dots and full stops change from item to item

It costs no understanding, but it shows on every menu. In the Scenario menu "Active Runways…" stands among 12 items ending in three dots. View says "Aircraft list" and "Ground view"; the tabs say "Aircraft List" and "Ground View". "New ground window…" sits above "New Radar window…".

**How common:** in MainWindow.axaml, 40 menu items and tab headers in title case, 21 in sentence case, 27 of one word or a name alone. The aircraft menu's catalog is settled: 98 labels in sentence case; "Initiate Track" and "Favorite Commands" are the only two title-case ones. In the whole area 44 strings end in "..." and 80 in "…". Of 34 tooltips of six words or more in the four main .axaml files, 11 have no full stop.

**Recommendation:** sentence case, "…" and a full stop after a tooltip that is a sentence. That is what the newer text does already.

### 8. Buttons and results with no help

- The Ground toolbar has 13 buttons, and RWY, TWY, HS, PARK, SPOT and the lock have no tooltip (GroundView.axaml:92 to 151). HS, PARK and SPOT have three states (name and mark, mark only, off), which nothing says.
- The lock's label is its state, "LOCK" or "UNLK" (GroundView.axaml.cs:22), so "UNLK" can be read as the thing to press. The Radar's own LOCK button keeps its label and lights up.
- A wrong ".scope" line answers with a usage text of about 960 characters (MainViewModel.Scope.cs:26 to 35). At the size in the pictures the status bar holds about 300, and the rest is cut off.
- "Load by AB ended" (MainViewModel.Scenario.cs:750) is what a room sees after a load that worked; it reads like one that did not.

## Headings and labels

Only the ones to change. The menu items that change only in capitals and dots are in the fix list.

| Where | Now | Better | Why |
|---|---|---|---|
| Unload question | Delete All Aircraft? / Delete Anyway | Unload the scenario? / Unload | Names another action than the one picked |
| Playback bar | Take Control | End playback | "Take control" is the aircraft command |
| Aircraft list menu | Unassign | Remove control | Its siblings all say "control" |
| Map click menu | Hold at SFO090015 (left) | Left 360s at SFO090015 | A hold is another command here |
| All Commands › Vectors | Assign speed, Speed… | Speed… | Two rows, one flyout |
| Room list | Dismiss | Close | Room Members, the same panel, says Close |
| Room Members | Active: True | Active | A programmer's value |
| Land flyout | Keep NODEL | Keep after landing | Says what the user gets |
| DB menu (Radar) | 4TH LINE | LINE 4 | BRITE's name for it |
| Gear flyout | Validate DCT Fixes | Refuse DCT to fixes off the route | Says what the user gets |
| Gear flyout | Auto Cross-Runway: | Aircraft cross runways automatically | The name in Settings |
| Scenario Setup | Parking initial call-up interval | Parking call-up interval | The gear flyout's name |
| Menus | Strips, Open TDLS in Browser | vStrips, Open vTDLS in browser | The names on the tabs |
| Radar draw route | Confirm route | Send route | Ground says Send route |
| Ground toolbar | UNLK | LOCK, lit while locked | A label that is a state |

## A start for a voice guide

There is none. These ten rules would have prevented what is above; the number in brackets is the matching rule in SKILL.md.

| # | Rule | Prevents |
|---|---|---|
| 1 | An error is "Could not {do what}: {reason}." The reason is the server's sentence alone. With no reason, give the next step. (17) | Fault 1 |
| 2 | A question before something is lost names the action picked, what goes and for whom. Its button repeats the verb. (16) | Fault 2 |
| 3 | A greyed control says what it needs, and is set to show its tooltip while greyed. (17) | Fault 3 |
| 4 | Say what the aircraft, the pilot or the room does. Never what the sim, a slot, a node, a snapshot or a row does. (21, 22) | Fault 4 |
| 5 | One thing has the glossary's name everywhere: button, tooltip, status line, Settings, manual. A thing with two names gets a glossary entry. (10) | Faults 5 and 6 |
| 6 | A label says what the user gets, not what the code checks. (9) | "Validate DCT Fixes" |
| 7 | A tooltip opens with a verb in the third person ("Shows", "Sets"), says something the label does not, and ends with a full stop. (4, 9) | Faults 7 and 8 |
| 8 | Sentence case, except product names and buttons copied from a real display. "…" is one character and means that more input follows. | Fault 7 |
| 9 | Units are written one way: NM, ft, kt, and m:ss for a time in the session. | "nm", "T+182s", "t=60s" |
| 10 | A hint that names a page, a menu or a command is searched for whenever that page, menu or command is renamed. | The wrong hints |

## What is good and must stay

- "No aircraft matched — type a callsign (or partial) before the command" — MainViewModel.TextSend.cs:39
- "Field not in sight — issue RFIS first" — ApproachFlyoutModel.cs:208
- "Cancel IFR for {context.Callsign}? The aircraft becomes VFR: no further approach clearances, and VFR pattern entry applies." — ApproachFlyoutModel.cs:689
- "This clears all aircraft and starts the scenario over with new traffic. Session progress is lost." — MainWindow.axaml:833
- "Pilot voice is not set up. You will not hear pilots in this solo session." — MainWindow.axaml:241
- "Which runways are active? Separate with commas, spaces or new lines. D28L = departures only, A28R = arrivals only." — MainWindow.axaml:1048
- "Pilot: will report {miles}-mile final{replaces}" — ReportWhenFlyout.cs:416
- "Ignore ground conflicts (15 s)" — MenuCatalog.cs:276
- "Shows a track's full datablock while you hover over it." — ScopeButtonTips.cs:52
- "MVA {floor} here (sector {sector.Sector})" — AltitudeFlyout.cs:242
- "Extend pattern leg", "Plan 270 at next turn", "Resume taxi": plain labels in the words said on frequency.

They share three things: each names the aircraft, the pilot or the person reading; each gives the next step or the figure; and none mentions the program. The flyouts also show the command each row sends, which teaches it without a word of explanation. A fix must not remove that.

## Looked for and not found

- "null", "payload" or a class name on screen. The nearest are "SmallPlus" (AddCommandSuggester.cs:65) and "{parsed.Type} has no global command handler" (MainViewModel.cs:2999), which should be rare.
- Leaks of hidden information to a student: nothing in the texts I read.
- Changed wording on what copies the real STARS and ERAM displays: their answers and button names stand as they are, and I propose no change to them except LINE 4, a YAAT button.
- Tooltips that only repeat their label are few. By eye, the SSA, CRR and LA/CA/MCI tips say "Shows or hides the … list" to a reader who may not know the letters; two have rows.

## Questions for the owner

1. Sentence case for menus, tabs and dialog titles? Recommended: yes, the aircraft menus and View already use it.
2. Rename the playback button to "End playback" and keep "Take control" for aircraft? Recommended: yes, since TAKE and Ctrl+T are the aircraft command.
3. Should a map click offer a real holding pattern (HOLDP) beside the 360s it sends today? Recommended: rename it to "Left 360s at …" now and book the pattern as a new idea.

## FIX LIST

318 rows, 90 of them marked OWNER: they rename something the manual uses, or need the ruling on sentence case. "{reason}" is the exception's text cut by GfsGridFetcher.RefusalReason. An underscore in a menu item marks its shortcut letter; keep it. Paths are from the root of X:/dev/yaat; yaat-server lies beside it.

### Wrong about the app

| file:line | now | better | |
|---|---|---|---|
| src/Yaat.Client/Services/CommandInputController.cs:1087 | At fix nautical miles {distance} — trigger at distance from fix | On final {distance} — trigger inside that many NM of the assigned runway's threshold |  |
| src/Yaat.Client/Services/VfrCommandGate.cs:104 | — or change Settings > Scenarios > VFR commands for IFR aircraft. | — or change Settings > Scenario defaults > VFR commands for IFR aircraft. |  |
| src/Yaat.Client/Services/VfrCommandGate.cs:109 | or change Settings > Scenarios > VFR commands for IFR aircraft. | or change Settings > Scenario defaults > VFR commands for IFR aircraft. |  |
| src/Yaat.Client/Views/CommandInputView.axaml:528 | Mirror real aircraft from the server's live-traffic feed as shadow targets. Not available while warped. | Shows real aircraft from the server's live-traffic feed in this room. Needs sim rate 1x. |  |
| ../yaat-server/src/Yaat.Server/Simulation/SimControlService.cs:42 | Live traffic cannot be enabled while warped — set WARP 1 first | Live traffic needs sim rate 1x: set SIMRATE 1 first |  |
| src/Yaat.Client/ViewModels/MainViewModel.LiveSession.cs:33 | Open a room at a position with real traffic from the SWIM feed. | Starts a session in this room at a position you choose, with real traffic from the SWIM feed. |  |
| src/Yaat.Client/ViewModels/MainViewModel.Scenario.cs:866 | {action} scenario failed: {message} | Could not {action}: {message} (the callers below pass the object too) |  |
| src/Yaat.Client/ViewModels/MainViewModel.LiveSession.cs:199 | Start live session | start the live session |  |
| src/Yaat.Client/ViewModels/MainViewModel.Scenario.cs:204 | Load | load the scenario |  |
| src/Yaat.Client/ViewModels/MainViewModel.Scenario.cs:386 | Load | load the scenario |  |
| src/Yaat.Client/ViewModels/MainViewModel.Scenario.cs:524 | Load | load the scenario |  |
| src/Yaat.Client/ViewModels/MainViewModel.Scenario.cs:578 | Load | load the scenario |  |
| src/Yaat.Client/ViewModels/MainViewModel.Scenario.cs:790 | Unload | unload the scenario |  |
| src/Yaat.Client/ViewModels/MainViewModel.Scenario.cs:882 | Unload | unload the scenario |  |
| src/Yaat.Client/ViewModels/MainViewModel.Scenario.cs:842 | Restart | restart the scenario |  |
| src/Yaat.Client/ViewModels/MainViewModel.Scenario.cs:851 | Restart | restart the scenario |  |

### Unload question and Kick

| file:line | now | better | |
|---|---|---|---|
| src/Yaat.Client/Views/MainWindow.axaml:806 | Delete All Aircraft? | Unload the scenario? (also the accessible name, line 796) |  |
| ../yaat-server/src/Yaat.Server/Simulation/RoomEngine.cs:1356 | other client(s) are | Every aircraft is deleted, for everyone in the room. Others connected: {otherCount}. |  |
| src/Yaat.Client/Views/MainWindow.axaml:809 | Delete Anyway | Unload |  |
| src/Yaat.Client/Views/MainWindow.axaml:1273 | Kick | Kick, with a tooltip: "Removes this person's every connection and keeps them out until a mentor or instructor pulls them back in." |  |
| src/Yaat.Client/Views/MainWindow.axaml:1317 | Kick | Kick, with the same tooltip |  |
| src/Yaat.Client/Views/MainWindow.axaml:1312 | Active: {0} | Active / Not active (the binding prints True or False today) |  |

### Errors

| file:line | now | better | |
|---|---|---|---|
| src/Yaat.Client/ViewModels/MainViewModel.ActivePosition.cs:171 | AS error: {ex.Message} | Could not switch position: {reason} |  |
| src/Yaat.Client/ViewModels/MainViewModel.Bookmarks.cs:189 | Add bookmark failed | Could not add the bookmark |  |
| src/Yaat.Client/ViewModels/MainViewModel.Bookmarks.cs:194 | Add bookmark error: {ex.Message} | Could not add the bookmark: {reason} |  |
| src/Yaat.Client/ViewModels/MainViewModel.Bookmarks.cs:212 | Rename bookmark error: {ex.Message} | Could not rename the bookmark: {reason} |  |
| src/Yaat.Client/ViewModels/MainViewModel.Bookmarks.cs:234 | Delete bookmark error: {ex.Message} | Could not delete the bookmark: {reason} |  |
| src/Yaat.Client/ViewModels/MainViewModel.LiveSession.cs:142 | Seek refused | Could not move live traffic to that time |  |
| src/Yaat.Client/ViewModels/MainViewModel.LiveSession.cs:147 | Seek error: {ex.Message} | Could not move live traffic to that time: {reason} |  |
| src/Yaat.Client/ViewModels/MainViewModel.LiveSession.cs:222 | Assume live traffic failed: {ex.Message} | Could not assume live traffic: {reason} |  |
| src/Yaat.Client/ViewModels/MainViewModel.LiveSession.cs:280 | Go live refused | Could not go live |  |
| src/Yaat.Client/ViewModels/MainViewModel.LiveSession.cs:295 | Go live error: {ex.Message} | Could not go live: {reason} |  |
| src/Yaat.Client/ViewModels/MainViewModel.Rooms.cs:125 | Error: {ex.Message} | Could not connect: {reason} |  |
| src/Yaat.Client/ViewModels/MainViewModel.Rooms.cs:127 | Error: {ex.Message} | Could not connect: {reason} (MainWindow.axaml.cs:600 tests for the prefix "Error:" to decide whether to retry; change both) |  |
| src/Yaat.Client/ViewModels/MainViewModel.Rooms.cs:312 | Failed to open browser | Could not open the browser: {reason} |  |
| src/Yaat.Client/ViewModels/MainViewModel.Rooms.cs:355 | Failed to open browser | Could not open the browser: {reason} |  |
| src/Yaat.Client/ViewModels/MainViewModel.Rooms.cs:396 | Failed to copy the traffic feed URL | Could not copy the traffic feed URL: {reason} |  |
| src/Yaat.Client/ViewModels/MainViewModel.Rooms.cs:418 | Failed to join newly created room | Room created, but it closed before you could join. Create it again. |  |
| src/Yaat.Client/ViewModels/MainViewModel.Rooms.cs:430 | Create room error: {ex.Message} | Could not create the room: {reason} |  |
| src/Yaat.Client/ViewModels/MainViewModel.Rooms.cs:432 | [WARN] Create room failed: {ex.Message} | Could not create the room: {reason} |  |
| src/Yaat.Client/ViewModels/MainViewModel.Rooms.cs:464 | [WARN] Could not close room {roomId} after joining it failed: {ex.Message} | Could not close the empty room {roomId}: {reason} |  |
| src/Yaat.Client/ViewModels/MainViewModel.Rooms.cs:491 | Join room error: {ex.Message} | Could not join the room: {reason} |  |
| src/Yaat.Client/ViewModels/MainViewModel.Rooms.cs:589 | Failed to kick member | Could not kick: they may have left already |  |
| src/Yaat.Client/ViewModels/MainViewModel.Rooms.cs:595 | Kick error: {ex.Message} | Could not kick: {reason} |  |
| src/Yaat.Client/ViewModels/MainViewModel.Rooms.cs:639 | Failed to pull CRC client — may already be in a room | Could not pull the CRC client: it may already be in a room |  |
| src/Yaat.Client/ViewModels/MainViewModel.Rooms.cs:645 | Pull error: {ex.Message} | Could not pull the CRC client: {reason} |  |
| src/Yaat.Client/ViewModels/MainViewModel.Rooms.cs:689 | Pull error: {ex.Message} | Could not pull {name}: {reason} |  |
| src/Yaat.Client/ViewModels/MainViewModel.Rooms.cs:713 | Failed to kick CRC client | Could not kick the CRC client: it may have left already |  |
| src/Yaat.Client/ViewModels/MainViewModel.Rooms.cs:719 | Kick error: {ex.Message} | Could not kick the CRC client: {reason} |  |
| src/Yaat.Client/ViewModels/MainViewModel.Rooms.cs:1253 | Assign error: {ex.Message} | Could not give control: {reason} |  |
| src/Yaat.Client/ViewModels/MainViewModel.Rooms.cs:1268 | Unassign error: {ex.Message} | Could not remove control: {reason} |  |
| src/Yaat.Client/ViewModels/MainViewModel.Scenario.cs:186 | [WARN] {w} | {w} |  |
| src/Yaat.Client/ViewModels/MainViewModel.Scenario.cs:510 | [WARN] {w} | {w} |  |
| src/Yaat.Client/ViewModels/MainViewModel.Scenario.cs:131 | Export failed: {ex.Message} | Could not export the room: {reason} |  |
| src/Yaat.Client/ViewModels/MainViewModel.Scenario.cs:569 | Scenario load failed | Could not load the scenario: the server returned nothing for it |  |
| src/Yaat.Client/ViewModels/MainViewModel.Scenario.cs:669 | Scenario load failed | Could not load the scenario: the server gave no reason |  |
| src/Yaat.Client/ViewModels/MainViewModel.Scenario.cs:865 | {action} error: {message} | Could not {action}: {message} |  |
| src/Yaat.Client/ViewModels/MainViewModel.TextSend.cs:122 | Chat error: {ex.Message} | Chat not sent: {reason} |  |
| src/Yaat.Client/ViewModels/MainViewModel.TextSend.cs:618 | Command error: {ex.Message} | Command not sent: {reason} |  |
| src/Yaat.Client/ViewModels/MainViewModel.TextSend.cs:673 | Command error: {ex.Message} | Command not sent: {reason} |  |
| src/Yaat.Client/ViewModels/MainViewModel.TextSend.cs:834 | Command error: {ex.Message} | Command not sent: {reason} |  |
| src/Yaat.Client/ViewModels/MainViewModel.Timeline.cs:85 | Playback error: {ex.Message} | Could not pause or resume: {reason} |  |
| src/Yaat.Client/ViewModels/MainViewModel.Timeline.cs:119 | Take control error: {ex.Message} | Could not end playback: {reason} |  |
| src/Yaat.Client/ViewModels/MainViewModel.Timeline.cs:204 | Rewind failed: {result?.Error ?? | Could not rewind: {reason} |  |
| src/Yaat.Client/ViewModels/MainViewModel.Timeline.cs:216 | Rewind error: {ex.Message} | Could not rewind: {reason} |  |
| src/Yaat.Client/ViewModels/MainViewModel.Timeline.cs:331 | Save recording error: {ex.Message} | Could not save the recording: {reason} |  |
| src/Yaat.Client/ViewModels/MainViewModel.Timeline.cs:389 | Save bug report bundle error: {ex.Message} | Could not save the bug report bundle: {reason} |  |
| src/Yaat.Client/ViewModels/MainViewModel.Timeline.cs:649 | Export temp data error: {ex.Message} | Could not export the temp data: {reason} |  |
| src/Yaat.Client/ViewModels/MainViewModel.Timeline.cs:680 | Reset temp data error: {ex.Message} | Could not reset the temp data: {reason} |  |
| src/Yaat.Client/ViewModels/MainViewModel.Timeline.cs:921 | Load recording error: {ex.Message} | Could not load the recording: {reason} |  |
| src/Yaat.Client/ViewModels/MainViewModel.Timeline.cs:941 | Load recording failed: {result?.Error ?? | Could not load the recording: {reason} |  |
| src/Yaat.Client/ViewModels/MainViewModel.Timeline.cs:964 | Load recording error: {ex.Message} | Could not load the recording: {reason} |  |
| src/Yaat.Client/ViewModels/MainViewModel.Weather.cs:369 | Weather load failed | Could not load the weather: the server gave no reason |  |
| src/Yaat.Client/ViewModels/MainViewModel.Weather.cs:376 | Weather error: {ex.Message} | Could not load the weather: {reason} |  |
| src/Yaat.Client/ViewModels/MainViewModel.Weather.cs:403 | Weather load failed | Could not load the weather: the server gave no reason |  |
| src/Yaat.Client/ViewModels/MainViewModel.Weather.cs:410 | Weather error: {ex.Message} | Could not load the weather: {reason} |  |
| src/Yaat.Client/ViewModels/MainViewModel.Weather.cs:427 | No airports found for ARTCC | Live weather: no airports found for {artccId} |  |
| src/Yaat.Client/ViewModels/MainViewModel.Weather.cs:437 | Failed to fetch live weather data | Could not fetch live weather. Try again, or load a weather file. |  |
| src/Yaat.Client/ViewModels/MainViewModel.Weather.cs:452 | Live weather error: {ex.Message} | Could not load live weather: {reason} |  |
| src/Yaat.Client/ViewModels/MainViewModel.Weather.cs:477 | Live weather load failed | Could not load live weather: the server gave no reason |  |
| src/Yaat.Client/ViewModels/MainViewModel.Weather.cs:738 | Weather error: {ex.Message} | Could not clear the weather: {reason} |  |
| src/Yaat.Client/ViewModels/MainViewModel.Weather.cs:791 | Save error: {ex.Message} | Could not save the weather: {reason} |  |
| src/Yaat.Client/ViewModels/MainViewModel.cs:3104 | {verb} error: {ex.Message} | {verb} not sent: {reason} |  |
| src/Yaat.Client/ViewModels/MainViewModel.cs:3156 | {verb} error: {ex.Message} | {verb} not sent: {reason} |  |
| src/Yaat.Client/ViewModels/MainViewModel.cs:3222 | BM error: {ex.Message} | BM not sent: {reason} |  |
| src/Yaat.Client/ViewModels/MainViewModel.cs:3305 | Pause error: {ex.Message} | Could not pause or resume: {reason} |  |
| src/Yaat.Client/ViewModels/MainViewModel.cs:3334 | SimRate error: {ex.Message} | Could not change the sim rate: {reason} |  |
| src/Yaat.Client/ViewModels/MainViewModel.cs:3480 | Command error: {ex.Message} | Command not sent: {reason} |  |
| src/Yaat.Client/ViewModels/MainViewModel.cs:4037 | Live traffic setting rejected | Could not change live traffic: the server gave no reason |  |
| src/Yaat.Client/ViewModels/MainViewModel.cs:4064 | Live traffic filter rejected | Could not change the live traffic filter: the server gave no reason |  |
| src/Yaat.Client/ViewModels/MainViewModel.cs:4065 | Live traffic filter rejected: {result.Message} | Could not change the live traffic filter: {reason} |  |
| src/Yaat.Client/ViewModels/MainViewModel.cs:4071 | Live traffic filter error: {ex.Message} | Could not change the live traffic filter: {reason} |  |
| src/Yaat.Client/Views/MainWindow.axaml.cs:2816 | Failed to fetch weather from API | Could not fetch that weather from vNAS. Try again, or load a weather file. |  |
| src/Yaat.Client/Views/MainWindow.axaml.cs:3065 | Session report error: {ex.Message} | Could not open the session report: {reason} |  |
| src/Yaat.Client/Views/MainWindow.axaml.cs:3091 | Export error: {ex.Message} | Could not export the room: {reason} |  |
| src/Yaat.Client/ViewModels/MainViewModel.SessionSetup.cs:180 | Positions you work ({code}) was refused | Could not set the positions you work to {code} |  |
| src/Yaat.Client/ViewModels/MainViewModel.SessionSetup.cs:348 | Positions you work ({level}) was refused | Could not set the positions you work to {level} |  |
| src/Yaat.Client/Services/CommandStatusResolver.cs:26 | Command rejected with no reason supplied (context: {contextLabel}) — please file an issue | The server refused {contextLabel} and gave no reason. Please report it: Help > Report a Bug. |  |

### Working words of the code

| file:line | now | better | |
|---|---|---|---|
| src/Yaat.Client.Core/ContextMenus/WarpFlyout.cs:134 | left out: the sim keeps {present} | unchanged: {present} |  |
| src/Yaat.Client.Core/ContextMenus/WarpFlyout.cs:145 | Blank before a filled field, and the present {feet} ft has no word the sim reads as it: type an altitude | Type an altitude: the present {feet} ft cannot be sent for you |  |
| src/Yaat.Client.Core/ContextMenus/WarpFlyout.cs:147 | left out: the sim keeps {feet} ft | unchanged: {feet} ft |  |
| src/Yaat.Client.Core/ContextMenus/WarpFlyout.cs:155 | left out: the sim keeps {present} kt | unchanged: {present} kt |  |
| src/Yaat.Client.Core/ContextMenus/WarpFlyout.cs:234 | kept: {word} sent in its place, since a gap would shift the slots | unchanged: sends the present {word} |  |
| src/Yaat.Client.Core/ContextMenus/AirborneTrafficFlyout.cs:53 | Follow traffic not reported in sight: FOLLOWF folds RTISF in (RPO only) | Follows traffic the pilot has not reported in sight (FOLLOWF, RPO only) |  |
| src/Yaat.Client.Core/ContextMenus/AirTaxiFlyout.cs:62 | Keep NODEL | Keep after landing |  |
| src/Yaat.Client.Core/ContextMenus/AirTaxiFlyout.cs:843 | Keep after landing (NODEL): every row and Enter send LAND … NODEL | Adds NODEL, so the aircraft is not deleted after it lands |  |
| src/Yaat.Client.Core/ContextMenus/CoordinationFlyout.cs:87 | No staffed position matches {typed}. Enter sends {Command(verb, typed)} as typed; the sim answers after the flyout closes. | No staffed position matches {typed}. Enter sends {Command(verb, typed)} as typed; the terminal shows the answer. |  |
| src/Yaat.Client.Core/ContextMenus/FieldAdvisoryPanel.cs:43 | not checked: the sim does not grade the field advisory | not scored |  |
| src/Yaat.Client.Core/ContextMenus/AdvisoryFlyoutContent.cs:184 | first; Enter sends nothing. | Set {parts} first, then press Enter. |  |
| src/Yaat.Client/ViewModels/MainViewModel.cs:2999 | {parsed.Type} has no global command handler | {parsed.Type} needs an aircraft: type a callsign before it (check that this is the case that reaches it) |  |
| src/Yaat.Client/ViewModels/MainViewModel.CrcAliases.cs:127 | CRC alias {verb}: unhandled result | CRC alias {verb}: YAAT cannot run it |  |
| src/Yaat.Client/ViewModels/MainViewModel.Timeline.cs:692 | Generating snapshots ({currentSeconds}/{totalSeconds}s)... | Preparing recording ({currentSeconds} of {totalSeconds} s)… |  |
| src/Yaat.Sim/Simulation/SimulationEngine.TrackAutomation.cs:153 | [AutoTrack] Handoff to {targetLabel} queued (fireAt={fireAt}s, spawnDelay={spawnAt}s, handoffDelay={autoTrack.HandoffDelay}s) | [AutoTrack] Handoff to {targetLabel} due at {fireAt as mm:ss} |  |
| src/Yaat.Sim/Simulation/SimulationEngine.TrackAutomation.cs:125 | (autoTrackConditions) | [AutoTrack] Owned by {owner} |  |
| ../yaat-server/src/Yaat.Server/Simulation/RecordingManager.cs:690 | [Rewind] Rewound to t={targetElapsedSeconds:F0}s | [Rewind] Rewound to {mm:ss} |  |
| ../yaat-server/src/Yaat.Server/Simulation/RecordingManager.cs:725 | [Rewind] Rewound to t={replayToSeconds:F0}s (from snapshot at t={snapshotSeconds:F0}s) | [Rewind] Rewound to {mm:ss} |  |
| src/Yaat.Client/ViewModels/MainViewModel.Rooms.cs:787 | session resumed at T+{elapsed}s | session resumed at {mm:ss} |  |
| src/Yaat.Client/Services/AddCommandSuggester.cs:65 | SmallPlus — Upper-small bizjets/commuters | Small+ — larger bizjets, commuters |  |
| src/Yaat.Client/Services/CommandInputController.cs:1090 | Behind {callsign} — alias for give way | Behind {callsign} — same as GIVEWAY |  |
| src/Yaat.Client/Views/Ground/GroundView.axaml:249 | Click nodes to add waypoints. Right-click node to finish. Backspace to undo. Esc to cancel. | Click points on the taxiways to add them. Right-click the last one to finish. Backspace undoes, Esc cancels. |  |
| src/Yaat.Client/Views/MainWindow.axaml:192 | Save the drawn restricted areas and text as ARTCC sidecar JSON, one file per facility, for committing to the repo | Saves the drawn restricted areas and text, one JSON file per facility, for adding to the YAAT project. |  |
| src/Yaat.Client/Views/MainWindow.axaml:198 | Discard everything drawn on the surface displays and go back to the geometry shipped with the project | Deletes everything drawn on the surface displays, in every room on this server, and goes back to YAAT's own areas. |  |
| src/Yaat.Client/Views/MainWindow.axaml:862 | Every area, label, and SET drawn on the surface displays is discarded and each facility goes back to the geometry shipped with the project. This affects the server, not just this room, and cannot be undone. | Deletes every area, label and SET drawn on the surface displays, in every room on this server, and goes back to YAAT's own areas. This cannot be undone. |  |

### One thing, two names

| file:line | now | better | |
|---|---|---|---|
| src/Yaat.Client/Views/Scope/Toolbar/ScopeButtonTips.cs:19 | Opens the layout choice: STARS, ERAM or MIXED. | Opens the profile choice: STARS, ERAM or MIXED. |  |
| src/Yaat.Client/Views/Scope/Toolbar/ScopeButtonTips.cs:20 | Switches this radar to the STARS layout. | Switches the Radar to the STARS profile. |  |
| src/Yaat.Client/Views/Scope/Toolbar/ScopeButtonTips.cs:21 | Switches this radar to the ERAM layout. | Switches the Radar to the ERAM profile. |  |
| src/Yaat.Client/Views/Scope/Toolbar/ScopeButtonTips.cs:22 | Switches this radar to the MIXED layout. | Switches the Radar to the MIXED profile: each track drawn in its owner's style. |  |
| src/Yaat.Client/Views/Scope/Toolbar/ScopeButtonTips.cs:24 | Uses the radar layout's own datablock on every track. | Uses the profile's own datablock on every track. |  |
| src/Yaat.Client/Views/Scope/Toolbar/ScopeButtonTips.cs:26 | lit while you have forced one. | Switches other controllers' datablocks between FULL and PARTIAL; lit while you have pinned one. |  |
| src/Yaat.Client/Views/Scope/Toolbar/ScopeButtonTips.cs:28 | Clears your OTHERS level, vector length, history count and ring-tool overrides | Unpins your OTHERS level, vector length, history count and ring sizes |  |
| src/Yaat.Client/Views/Scope/Toolbar/ScopeButtonTips.cs:29 | so the scope picks them by range again; lit while any override is set. | so the Radar picks them by range again; lit while any is pinned. |  |
| src/Yaat.Client/Views/Scope/Toolbar/ScopeButtonTips.cs:42 | Locks the scope view against panning and zooming. | Locks the Radar against panning and zooming. |  |
| src/Yaat.Client/Views/Scope/Toolbar/ScopeButtonTips.cs:44 | Pans the scope back to the facility's home centre; lit while the view is off it. | Pans the Radar back to the facility's home centre; lit while the view is off it. |  |
| src/Yaat.Client/Views/Scope/Toolbar/ScopeButtonTips.cs:60 | Shows or hides the SSA list. | Shows or hides the SSA: the time, the primary airport's altimeter and the range. |  |
| src/Yaat.Client/Views/Scope/Toolbar/ScopeButtonTips.cs:63 | Shows or hides the CRR list. | Shows or hides the CRR groups: each aircraft's live distance to its group's point. |  |
| src/Yaat.Client/Views/Scope/Toolbar/ScopeButtonTips.cs:79 | Hides the toolbar down to a small SHOW tile. | Hides the toolbar down to a small SHOW BAR tile. |  |
| src/Yaat.Client/ViewModels/MainViewModel.ScopeMapTools.cs:23 | Range rings are not available in ERAM mode | The ERAM profile has no range rings |  |
| src/Yaat.Client/Views/Scope/Toolbar/ScopeToolbarButtons.cs:398 | 4TH LINE | LINE 4, as the BRITE menu has it | OWNER |
| src/Yaat.Client/Views/MainWindow.axaml:451 | Take Control | End playback | OWNER |
| src/Yaat.Client/Views/MainWindow.axaml.cs:3899 | End playback and take control? | End playback? | OWNER |
| src/Yaat.Client/Views/MainWindow.axaml.cs:3910 | Take Control | End playback | OWNER |
| src/Yaat.Client/Views/MainWindow.axaml.cs:121 | Taking control stops the replay and discards the playback timeline, switching to live control. | Ending playback stops the replay, deletes the rest of the timeline and puts the room back under live control. | OWNER |
| src/Yaat.Client/ViewModels/MainViewModel.Timeline.cs:114 | Took control | Playback ended | OWNER |
| src/Yaat.Client/ViewModels/MainViewModel.Rooms.cs:1376 | Unassign | Remove control (with the count for several, as its siblings have) | OWNER |
| src/Yaat.Client.Core/ContextMenus/MenuCatalog.cs:152 | Assign speed | drop this row: Speed… below it opens the same flyout | OWNER |
| src/Yaat.Client.Core/ContextMenus/MenuCatalog.cs:385 | Hold (left) | Left 360s | OWNER |
| src/Yaat.Client.Core/ContextMenus/MenuCatalog.cs:391 | Hold (right) | Right 360s | OWNER |
| src/Yaat.Client.Core/ContextMenus/MenuCatalog.cs:1278 | Hold at {frd} ({side}) | {Side} 360s at {frd} | OWNER |
| src/Yaat.Client/Views/MainWindow.axaml:84 | _Strips | v_Strips | OWNER |
| src/Yaat.Client/Views/MainWindow.axaml:173 | Open Strips in _Browser | Open vStrips in _browser | OWNER |
| src/Yaat.Client/Views/MainWindow.axaml:178 | Open _TDLS in Browser | Open v_TDLS in browser | OWNER |
| src/Yaat.Client/Views/MainWindow.axaml.cs:1619 | _New strips tab… | _New vStrips tab… | OWNER |
| src/Yaat.Client/Views/MainWindow.axaml.cs:1898 | (No accessible TDLS facilities) | (No vTDLS facilities this position can open) |  |
| src/Yaat.Client/ViewModels/MainViewModel.cs:1147 | Aircraft List (No pending spawns) | Aircraft List (none delayed) | OWNER |
| src/Yaat.Client/ViewModels/MainViewModel.cs:1149 | Aircraft List ({PendingDelayedSpawnCount} pending spawns) | Aircraft List ({PendingDelayedSpawnCount} delayed), the same for one | OWNER |
| src/Yaat.Client/ViewModels/MainViewModel.LiveSession.cs:259 | {result.SkippedStale} stale | {result.SkippedStale} coasting |  |
| src/Yaat.Client/ViewModels/MainViewModel.LiveSession.cs:267 | Assumed {result.Assumed} of {result.Considered} live aircraft | Assumed {result.Assumed} of {result.Considered} live-traffic shadows |  |
| src/Yaat.Client/Views/MainWindow.axaml:938 | Parking initial call-up interval | Parking call-up interval |  |
| src/Yaat.Client/Views/MainWindow.axaml:986 | Per-approach chance an AI aircraft on final spontaneously goes around. Saved per scenario. | Chance on each approach that a pilot goes around with no cause in the traffic. Saved per scenario. |  |
| src/Yaat.Client/Views/CommandInputView.axaml:417 | Delete departures beyond (nm) | Auto-delete departures beyond (NM) |  |
| src/Yaat.Client/Views/CommandInputView.axaml:435 | Auto-accept outgoing handoffs after | Auto-accept the student's handoffs after |  |
| src/Yaat.Client/Views/CommandInputView.axaml:496 | Auto Cross-Runway: | Aircraft cross runways automatically |  |
| src/Yaat.Client/Views/CommandInputView.axaml:504 | Auto Pull-Up to Parallel | Auto pull-up to the parallel runway |  |
| src/Yaat.Client/Views/CommandInputView.axaml:507 | Auto Go-Arounds: | Automatic go-arounds |  |
| src/Yaat.Client/Views/CommandInputView.axaml:515 | Auto Rejected Takeoff on Occupied Runway | Auto rejected takeoff when the runway is blocked |  |
| src/Yaat.Client/Views/CommandInputView.axaml:580 | Validate DCT Fixes | Refuse DCT to fixes off the route | OWNER |
| src/Yaat.Client/Views/CommandInputView.axaml:582 | Show Pilot Speech (RPO) | Show pilots' own reports as speech (RPO) | OWNER |
| src/Yaat.Client/ViewModels/MainViewModel.cs:127 | Auto cleared-to-land | Auto-clear aircraft to land |  |
| src/Yaat.Client/Views/Scope/EuroScopeFlyouts/EuroScopeRunwayFlyout.cs:81 | (For other airports: type 'RWY 28L' in the command bar) | (For another airport, type RWY 28L in the command input) |  |
| src/Yaat.Client/Views/Scope/EuroScopeFlyouts/EuroScopeSquawkFlyout.cs:40 | (For specific code: type 'SQ 1234' in the command bar) | (For a code, type SQ 1234 in the command input) |  |
| src/Yaat.Client/Views/Scope/EuroScopeFlyouts/EuroScopeSquawkFlyout.cs:30 | Squawk Normal (SN) | Squawk normal (SN) |  |
| src/Yaat.Client/Views/Scope/EuroScopeFlyouts/EuroScopeSquawkFlyout.cs:31 | Squawk Standby (SS) | Squawk standby (SS) |  |
| src/Yaat.Client/Views/Scope/EuroScopeFlyouts/EuroScopeSquawkFlyout.cs:34 | Random Squawk (RANDSQ) | Squawk random (RANDSQ) |  |
| src/Yaat.Client/Views/Scope/EuroScopeFlyouts/EuroScopeSpeedFlyout.cs:37 | Resume Normal Speed (RNS) | Resume normal speed (RNS) |  |
| src/Yaat.Client/Views/Scope/EuroScopeFlyouts/EuroScopeHandoffFlyout.cs:32 | Position alias | TCP, sector, callsign or frequency |  |
| src/Yaat.Client/Views/Ground/GroundView.axaml.cs:1128 | Send | Send route |  |
| src/Yaat.Client/Views/Scope/ScopeView.DrawRoute.cs:200 | Confirm route | Send route |  |
| src/Yaat.Client/Views/Scope/ScopeView.DrawRoute.cs:59 | Draw route | Draw route… |  |
| src/Yaat.Client/Views/Ground/GroundView.axaml:81 | Toggle YAAT ground layout | Shows or hides YAAT's ground map | OWNER |
| src/Yaat.Client/Views/Ground/GroundView.axaml:225 | No airport layout loaded | No ground map loaded | OWNER |
| src/Yaat.Client.Core/ContextMenus/AirborneTrafficFlyout.cs:364 | nm · | NM · |  |
| src/Yaat.Client.Core/ContextMenus/CanvasMenuItems.cs:181 | {distance:0} nm | {distance:0} NM |  |
| src/Yaat.Client.Core/ContextMenus/FieldAdvisoryPanel.cs:512 | {truth.Miles} nm | {truth.Miles} NM |  |
| src/Yaat.Client.Core/ContextMenus/MapCue.cs:47 | nm | NM |  |
| src/Yaat.Client.Core/ContextMenus/RelativeGeometry.cs:48 | {nm} nm | {nm} NM |  |
| src/Yaat.Client.Core/ContextMenus/SharedMenuGroups.cs:479 | nm, bearing | NM, bearing |  |
| src/Yaat.Client.Core/ContextMenus/SoloTrafficRowButton.cs:133 | nm · | NM · |  |
| src/Yaat.Client/Services/AddCommandSuggester.cs:312 | Distance in nm — spawns on final (e.g. 5, 10) | Distance in NM — spawns on final (e.g. 5, 10) |  |
| src/Yaat.Client/Services/AddCommandSuggester.cs:464 | {distance.Value} nm; | {distance.Value} NM; |  |
| src/Yaat.Client/Views/Scope/ScopeHeadingVectorRenderer.cs:98 | {distNm:0.0}nm | {distNm:0.0} NM |  |
| src/Yaat.Client/Views/Scope/ScopeHeadingVectorRenderer.cs:99 | {distNm:0.0}nm | {distNm:0.0} NM |  |

### Missing or unhelpful help

| file:line | now | better | |
|---|---|---|---|
| src/Yaat.Client/Views/Ground/GroundView.axaml:92 | RWY | RWY, with a tooltip: "Shows or hides runway names" |  |
| src/Yaat.Client/Views/Ground/GroundView.axaml:96 | TWY | TWY, with a tooltip: "Shows or hides taxiway names" |  |
| src/Yaat.Client/Views/Ground/GroundView.axaml:104 | HS | HS, with a tooltip: "Hold-short bars: name and mark, mark only, off" |  |
| src/Yaat.Client/Views/Ground/GroundView.axaml:112 | PARK | PARK, with a tooltip: "Parking: name and mark, mark only, off" |  |
| src/Yaat.Client/Views/Ground/GroundView.axaml:120 | SPOT | SPOT, with a tooltip: "Spots: name and mark, mark only, off" |  |
| src/Yaat.Client/Views/Ground/GroundView.axaml.cs:22 | UNLK | LOCK in both states, lit while locked, with a tooltip: "Locks the view against panning and zooming" | OWNER |
| src/Yaat.Client/ViewModels/MainViewModel.Scope.cs:26 | Usage: .scope range < | Usage: .scope <range\|brite\|map\|db\|pref\|profile\|datablock\|others\|auto\|vector\|hist\|rings\|tdm\|ptl\|lens\|mva\|lock\|center\|rr\|wx\|fix\|dcnf\|bar\|rdb\|declutter>; most show their own usage when typed with no value (replaces lines 26 to 35) |  |
| src/Yaat.Client/Views/TerminalPanelView.axaml:99 | Show commands. Shift+Click: solo (toggle to restore). | Shows commands. Shift+Click shows only these; again brings the rest back. |  |
| src/Yaat.Client/Views/TerminalPanelView.axaml:106 | Show responses. Shift+Click: solo (toggle to restore). | Shows responses. Shift+Click shows only these; again brings the rest back. |  |
| src/Yaat.Client/Views/TerminalPanelView.axaml:113 | Show system messages. Shift+Click: solo (toggle to restore). | Shows system messages. Shift+Click shows only these; again brings the rest back. |  |
| src/Yaat.Client/Views/TerminalPanelView.axaml:120 | Show pilot/SAY transmissions. Shift+Click: solo (toggle to restore). | Shows pilot/SAY transmissions. Shift+Click shows only these; again brings the rest back. |  |
| src/Yaat.Client/Views/TerminalPanelView.axaml:127 | Show warnings. Shift+Click: solo (toggle to restore). | Shows warnings. Shift+Click shows only these; again brings the rest back. |  |
| src/Yaat.Client/Views/TerminalPanelView.axaml:134 | Show errors. Shift+Click: solo (toggle to restore). | Shows errors. Shift+Click shows only these; again brings the rest back. |  |
| src/Yaat.Client/Views/TerminalPanelView.axaml:141 | Show chat. Shift+Click: solo (toggle to restore). | Shows chat. Shift+Click shows only these; again brings the rest back. |  |
| src/Yaat.Client/Views/TerminalPanelView.axaml:148 | Show vTDLS PDC broadcasts. Shift+Click: solo (toggle to restore). | Shows vTDLS PDC broadcasts. Shift+Click shows only these; again brings the rest back. |  |
| src/Yaat.Client/Views/TerminalPanelView.axaml:155 | Show flight-strip commands and feedback. Shift+Click: solo (toggle to restore). | Shows flight-strip commands and feedback. Shift+Click shows only these; again brings the rest back. |  |
| src/Yaat.Client/ViewModels/MainViewModel.Rooms.cs:1387 | ~10 minutes | 10 minutes (every use follows "within") |  |
| src/Yaat.Client/ViewModels/MainViewModel.Scenario.cs:750 | Load by {previous} ended | {previous}'s scenario load has ended |  |
| src/Yaat.Client/Views/MainWindow.axaml:1184 | member(s) | {n} members, 1 member |  |
| src/Yaat.Client/Views/MainWindow.axaml.cs:2402 | tab(s) no longer available: | (tabs no longer available: {names}) |  |
| src/Yaat.Client/Views/MainWindow.axaml.cs:2471 | favorite set(s) no longer exist) | (favorite sets that no longer exist: {n}) |  |
| src/Yaat.Client/Views/MainWindow.axaml.cs:2744 | item(s) from layout | Applied layout "{layout.Name}" in part ({n} of its items) |  |
| src/Yaat.Client/Views/MainWindow.axaml.cs:2767 | Copied {selected.Count} view-setting group(s) from the selected scenario | Copied view settings from the selected scenario (groups: {selected.Count}) |  |

### Capitals and dots

| file:line | now | better | |
|---|---|---|---|
| src/Yaat.Client/Views/MainWindow.axaml:26 | Connect... | Connect… |  |
| src/Yaat.Client/Views/MainWindow.axaml:32 | _Create Room | _Create room | OWNER |
| src/Yaat.Client/Views/MainWindow.axaml:33 | _Join Room... | _Join room… | OWNER |
| src/Yaat.Client/Views/MainWindow.axaml:35 | Room _Members... | Room _members… | OWNER |
| src/Yaat.Client/Views/MainWindow.axaml:37 | _Leave Room | _Leave room | OWNER |
| src/Yaat.Client/Views/MainWindow.axaml:109 | _Load Scenario... | _Load scenario… | OWNER |
| src/Yaat.Client/Views/MainWindow.axaml:115 | Load _Recent Scenario | Load _recent scenario | OWNER |
| src/Yaat.Client/Views/MainWindow.axaml:123 | E_xport Room as Scenario... | E_xport room as scenario… | OWNER |
| src/Yaat.Client/Views/MainWindow.axaml:129 | Start Live _Session... | Start live _session… | OWNER |
| src/Yaat.Client/Views/MainWindow.axaml:135 | _Restart Scenario | _Restart scenario | OWNER |
| src/Yaat.Client/Views/MainWindow.axaml:140 | _Unload Scenario | _Unload scenario | OWNER |
| src/Yaat.Client/Views/MainWindow.axaml:145 | Load _Weather... | Load _weather… | OWNER |
| src/Yaat.Client/Views/MainWindow.axaml:146 | Load Recent W_eather | Load recent w_eather | OWNER |
| src/Yaat.Client/Views/MainWindow.axaml:149 | Load _Live Weather | Load _live weather | OWNER |
| src/Yaat.Client/Views/MainWindow.axaml:151 | _Clear Weather | _Clear weather | OWNER |
| src/Yaat.Client/Views/MainWindow.axaml:152 | Save Weather _As... | Save weather _as… | OWNER |
| src/Yaat.Client/Views/MainWindow.axaml:154 | _New Weather... | _New weather… | OWNER |
| src/Yaat.Client/Views/MainWindow.axaml:155 | Ed_it Weather... | Ed_it weather… | OWNER |
| src/Yaat.Client/Views/MainWindow.axaml:156 | Edit Aircraft _Generators... | Edit aircraft _generators… | OWNER |
| src/Yaat.Client/Views/MainWindow.axaml:157 | Active _Runways… | Active _runways… | OWNER |
| src/Yaat.Client/Views/MainWindow.axaml:159 | _Session Report | _Session report | OWNER |
| src/Yaat.Client/Views/MainWindow.axaml:161 | Load Reco_rding... | Load reco_rding… | OWNER |
| src/Yaat.Client/Views/MainWindow.axaml:162 | Save _Recording... | Save _recording… | OWNER |
| src/Yaat.Client/Views/MainWindow.axaml:163 | _File Bug Report... | _File bug report… | OWNER |
| src/Yaat.Client/Views/MainWindow.axaml:164 | Save _Bug Report Bundle... | Save _bug report bundle… | OWNER |
| src/Yaat.Client/Views/MainWindow.axaml:168 | _Import / Export... | _Import / export… | OWNER |
| src/Yaat.Client/Views/MainWindow.axaml:169 | Scenario _Editor... | Scenario _editor… | OWNER |
| src/Yaat.Client/Views/MainWindow.axaml:170 | _Airport Editor... | _Airport editor… | OWNER |
| src/Yaat.Client/Views/MainWindow.axaml:189 | Export ASDE-X / SAID Temp _Data... | Export ASDE-X / SAID temp _data… | OWNER |
| src/Yaat.Client/Views/MainWindow.axaml:195 | Reset ASDE-X / SAID Temp Data to Defaults... | Reset ASDE-X / SAID temp data to defaults… | OWNER |
| src/Yaat.Client/Views/MainWindow.axaml:201 | Configure _CRC Environments | Configure _CRC environments | OWNER |
| src/Yaat.Client/Views/MainWindow.axaml:204 | _Getting Started | _Getting started | OWNER |
| src/Yaat.Client/Views/MainWindow.axaml:205 | _User Guide | _User guide | OWNER |
| src/Yaat.Client/Views/MainWindow.axaml:206 | _Commands Reference | _Commands reference | OWNER |
| src/Yaat.Client/Views/MainWindow.axaml:207 | Command _Cheatsheet | Command _cheatsheet | OWNER |
| src/Yaat.Client/Views/MainWindow.axaml:210 | _Report a Bug... | _Report a bug… | OWNER |
| src/Yaat.Client/Views/MainWindow.axaml:213 | Chec_k for Updates... | Chec_k for updates… | OWNER |
| src/Yaat.Client/Views/MainWindow.axaml:214 | _About YAAT... | _About YAAT… |  |
| src/Yaat.Client/Views/MainWindow.axaml:382 | Rename... | Rename… |  |
| src/Yaat.Client/Views/MainWindow.axaml:669 | Show speech recognition debugging... | Show speech recognition debugging… |  |
| src/Yaat.Client/Views/MainWindow.axaml:691 | Show speech recognition debugging... | Show speech recognition debugging… |  |
| src/Yaat.Client/Views/MainWindow.axaml:724 | Live Traffic (SWIM) | Live traffic (SWIM) | OWNER |
| src/Yaat.Client/Views/MainWindow.axaml:759 | Ground View | Ground view | OWNER |
| src/Yaat.Client/Views/MainWindow.axaml:821 | Restart Scenario? | Restart the scenario? (and line 831) | OWNER |
| src/Yaat.Client/Views/MainWindow.axaml:850 | Reset ASDE-X / SAID Temp Data? | Reset ASDE-X / SAID temp data? (and line 860) | OWNER |
| src/Yaat.Client/Views/MainWindow.axaml:879 | Replace Scenario? | Replace the scenario? (and line 890) | OWNER |
| src/Yaat.Client/Views/MainWindow.axaml:910 | Scenario Setup | Scenario setup (and line 920) | OWNER |
| src/Yaat.Client/Views/MainWindow.axaml:1144 | Training Rooms | Training rooms (and line 1155) | OWNER |
| src/Yaat.Client/Views/MainWindow.axaml:1211 | Create Room | Create room | OWNER |
| src/Yaat.Client/Views/MainWindow.axaml:1215 | Dismiss | Close, as Room Members has it |  |
| src/Yaat.Client/Views/MainWindow.axaml:1225 | Room Members | Room members (and line 1237) | OWNER |
| src/Yaat.Client/Views/MainWindow.axaml:1292 | CRC Students | CRC students | OWNER |
| src/Yaat.Client/Views/MainWindow.axaml:1336 | YAAT Lobby | YAAT lobby | OWNER |
| src/Yaat.Client/Views/MainWindow.axaml:1377 | CRC Lobby | CRC lobby | OWNER |
| src/Yaat.Client/Views/MainWindow.axaml:460 | Go Live | Go live | OWNER |
| src/Yaat.Client/Views/MainWindow.axaml.cs:2675 | New Ground Window | New ground window | OWNER |
| src/Yaat.Client/Views/MainWindow.axaml.cs:4090 | Confirm Exit | Exit YAAT? | OWNER |
| src/Yaat.Client/Views/MainWindow.axaml.cs:4128 | A scenario is currently loaded. Are you sure you want to exit? | A scenario is loaded. |  |
| src/Yaat.Client/Views/MainWindow.axaml.cs:1099 | Reference Fix | Reference fix | OWNER |
| src/Yaat.Client/Views/MainWindow.axaml.cs:1080 | Fix or FRD... | Fix or FRD… |  |
| src/Yaat.Client/Views/MainWindow.axaml.cs:638 | Creating room... | Creating room… |  |
| src/Yaat.Client/Views/MainWindow.axaml.cs:648 | Fetching scenario {scenarioId}... | Fetching scenario {scenarioId}… |  |
| src/Yaat.Client/Views/MainWindow.ScopeHosting.cs:26 | New Radar _window… | New _radar window…, to match "New ground window…" (or capital G in both) | OWNER |
| src/Yaat.Client.Core/ContextMenus/MenuCatalog.cs:77 | Initiate Track | Initiate track |  |
| src/Yaat.Client.Core/ContextMenus/MenuCatalog.cs:63 | Favorite Commands | Favorite commands | OWNER |
| src/Yaat.Client.Core/ContextMenus/AircraftMenuBuilder.cs:15 | All Commands | All commands | OWNER |
| src/Yaat.Client/Views/CommandInputView.axaml:42 | Save as favorite... | Save as favorite… |  |
| src/Yaat.Client/Views/CommandInputView.axaml:34 | Enter command (FH 270, CM 240...) | Enter command (FH 270, CM 240…) |  |
| src/Yaat.Client/Views/CommandInputView.axaml:298 | Session Settings | Session settings | OWNER |
| src/Yaat.Client/Views/CommandInputView.axaml:300 | Solo Training Mode | Solo training mode | OWNER |
| src/Yaat.Client/Views/CommandInputView.axaml:407 | Auto-Delete: | Auto-delete | OWNER |
| src/Yaat.Client/Views/CommandInputView.axaml:456 | Command Run Delay: | Command run delay | OWNER |
| src/Yaat.Client/Views/CommandInputView.axaml:508 | Runway Occupied | Runway occupied | OWNER |
| src/Yaat.Client/Views/CommandInputView.axaml:509 | Traffic Spacing | Traffic spacing | OWNER |
| src/Yaat.Client/Views/CommandInputView.axaml:510 | Approach Quality | Approach quality | OWNER |
| src/Yaat.Client/Views/CommandInputView.axaml:513 | Run Scenario Strip Moves | Run scenario strip moves | OWNER |
| src/Yaat.Client/Views/CommandInputView.axaml:525 | Live Traffic (SWIM) | Live traffic (SWIM) | OWNER |
| src/Yaat.Client/Views/CommandInputView.axaml:532 | Live Traffic Ceiling: | Live traffic ceiling | OWNER |
| src/Yaat.Client/Views/CommandInputView.axaml:556 | Live Traffic Filters… | Live traffic filters… | OWNER |
| src/Yaat.Client/Views/CommandInputView.axaml:569 | Assume Live Traffic… | Assume live traffic… | OWNER |
| src/Yaat.Client/Views/CommandInputView.axaml:334 | Parking call-up interval: | Parking call-up interval |  |
| src/Yaat.Client/Views/CommandInputView.axaml:359 | Arrival generator rate: | Arrival generator rate |  |
| src/Yaat.Client/Views/CommandInputView.axaml:382 | Pilot go-around probability: | Pilot go-around probability |  |
| src/Yaat.Client/Views/TerminalPanelView.axaml:65 | Filter... | Filter… |  |
| src/Yaat.Client/Views/WeatherTimelineEditorWindow.axaml:18 | Save As... | Save as… | OWNER |
| src/Yaat.Client/ViewModels/MainViewModel.Rooms.cs:31 | Checking server requirements... | Checking server requirements… |  |
| src/Yaat.Client/ViewModels/MainViewModel.Rooms.cs:42 | Signing in with VATSIM... | Signing in with VATSIM… |  |
| src/Yaat.Client/ViewModels/MainViewModel.Rooms.cs:75 | Connecting... | Connecting… |  |
| src/Yaat.Client/ViewModels/MainViewModel.Rooms.cs:729 | Server restarting — reconnecting when back online... | Server restarting — reconnecting when it is back… |  |
| src/Yaat.Client/ViewModels/MainViewModel.Rooms.cs:729 | Connection lost — reconnecting... | Connection lost — reconnecting… |  |
| src/Yaat.Client/ViewModels/MainViewModel.Rooms.cs:854 | Server restart ready — reconnecting shortly... | Server restart ready — reconnecting… |  |
| src/Yaat.Client/ViewModels/MainViewModel.Timeline.cs:200 | Rewinding to {FormatTime(targetSeconds)}... | Rewinding to {FormatTime(targetSeconds)}… |  |
| src/Yaat.Client/ViewModels/MainViewModel.Timeline.cs:282 | Preparing recording... | Preparing recording… |  |
| src/Yaat.Client/ViewModels/MainViewModel.Timeline.cs:406 | Preparing bug report bundle... | Preparing bug report bundle… |  |
| src/Yaat.Client/ViewModels/MainViewModel.Timeline.cs:937 | Loading recording... | Loading recording… |  |
| src/Yaat.Client/ViewModels/MainViewModel.Weather.cs:419 | Fetching live weather... | Fetching live weather… |  |
| src/Yaat.Client/Views/MainWindow.axaml:175 | Open the connected server's web vStrips in your default browser | Opens this server's vStrips page in your browser. |  |
| src/Yaat.Client/Views/MainWindow.axaml:180 | Open the connected server's web vTDLS in your default browser | Opens this server's vTDLS page in your browser. |  |
| src/Yaat.Client/Views/MainWindow.axaml:185 | Copy this room's traffic feed URL (VATSIM datafeed format) to the clipboard | Copies this room's traffic feed URL (VATSIM datafeed format). |  |
| src/Yaat.Client/Views/MainWindow.axaml:466 | Leave playback / pause and rejoin real time | Leaves playback or pause and returns to real time. |  |
| src/Yaat.Client/Views/MainWindow.axaml:500 | Show a bubble at each aircraft a replayed RPO or CRC command goes to | Shows a bubble at each aircraft a replayed RPO or CRC command goes to. |  |
| src/Yaat.Client/Views/MainWindow.axaml:537 | Jump to, rename, or delete bookmarks | Jumps to, renames or deletes bookmarks. |  |
| src/Yaat.Client/Views/Ground/GroundView.axaml:89 | Measure distance and bearing — click two points or aircraft (Alt+drag, or Ctrl+M) | Measures distance and bearing: click two points or aircraft (Alt+drag, or Ctrl+M). |  |
| src/Yaat.Client/Views/Ground/GroundView.axaml:129 | Toggle Arrival/Departure Window marks (only drawn where the facility publishes them) | Shows or hides Arrival/Departure Window marks (drawn only where the facility publishes them). |  |
