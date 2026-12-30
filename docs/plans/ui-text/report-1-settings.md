# Prose review 1: the Settings window

## Verdict

The Settings window explains nearly everything, and it is hard to read at speed. About a fifth of its descriptions are paragraphs, many say how the code works, and others repeat their checkbox. Fix the false statements first: two settings do nothing at all, two texts give the wrong default, and one gives the wrong distance. After that, one case, one colon rule and one name for each thing would do more than any single rewrite.

## How I read it

- Read whole: the extract `1-settings.md`, and in screen order the source of General, Speech, Scenario defaults, Radar and Keys. The other pages I read in the extract's order, which is the order of the file.
- Pictures: `settings-window.png`, `settings-radar.png`, `settings-ground.png`, `settings-keys.png` and `settings-quick-commands.png`. The other pages have no picture, so how their long texts wrap is not judged.
- C# rows: I read the source line of every row I quote or change.
- Not shown to a user, left out: the reasons in `UserPreferences.Bundle.cs:205-314` (a developer's list), log templates, search aliases, the `SuppressMessage` text in `SttModelInstaller.cs`, window keys such as "Main" and "Terminal" in `UserPreferences.cs`.
- Not judged: `SoundCueService.cs:374` and the messages for a damaged settings file in `SettingsBundleItems.cs`, whose place on screen I did not trace. The status lines of the CUDA, Piper and GPU runtime installers show on the Speech page but stand in area 4's extract.
- Counts come from `X:/dev/yaat/.tmp/n1230d/uitext/count-1-settings.py` over every literal in `Views/Settings/*.axaml` and `SettingsWindow.axaml`: 409 texts, 111 of them descriptions. C# text is counted only where I say so.
- `check_text.py` gave 8 findings. By eye one is real ("Solo training", finding 5); the other seven are siblings that are right to match, such as "Snap to spots" and "Snap to helipads".
- There is no repo overlay (`docs/agents/prose-critic.md`) and no list of approved lines, so no finding is marked "approved".
- Looked for and not found: "null", exceptions or class names on a page (one enum name, `ToolsCall`, is there), jokes or moods in a tool's voice, errors that blame the user, two texts that contradict each other on one page.

## Wrong about the app

For the orchestrator. I compared the text with the source; I did not run the app.

| # | Text | What the source does |
|---|---|---|
| 1 | "Instructor TPA cone half-angle (°):" and its description (`RadarSection.axaml:221, 232`) | **The setting does nothing.** Outside the preferences and Settings itself no file reads `TpaConeHalfAngleDegrees`. The Radar draws every cone at a constant: `src/Yaat.Client/Views/Scope/ScopeRingGeometry.cs:134`, `ConeHalfAngleDeg = 2.0`. `USER_GUIDE.md:1966, 1972, 4293` promise it too. |
| 2 | "Signature Help Placement:" and "Controls whether the command signature help tooltip appears above or below the command input." (`CommandInputSection.axaml:14, 22`) | **The setting does nothing.** No file outside the preferences and Settings reads `SignatureHelpPlacement`; the popup is fixed: `src/Yaat.Client/Views/CommandInputView.axaml:51`, `Placement="Top"`. Also `USER_GUIDE.md:4390`. |
| 3 | "Show ATPA cones and in-trail distance on the radar" and its description (`RadarSection.axaml:79, 81`) | The setting starts the distance text only. The cones are on whatever it says: `ScopeViewModel.Display.cs:324-326` (`AtpaAlertCones: true`, `AtpaMonitorCones: true`) and `ScopeRenderer.cs:839`. It is read once, when a Radar is made (`ScopeViewModel.cs:305`), so Apply does not change an open one. |
| 4 | "... Applies to VFR and untracked traffic too. Default off." (`RadarSection.axaml:61`) | It is on by default: `src/Yaat.Client.Core/Services/UserPreferences.cs:3400`, `GetFieldOr(obj, "showConflictAlerts", true)`. The guide says On. |
| 5 | The same text: "a red 'CA' field flashes on both datablocks", "a 3 nm ring" | True of a STARS datablock. `TrackPresenter.cs:1040`: "ERAM shows a conflict by flashing the block, never with the STARS CA line", and an ERAM pair above FL230 gets a 5 nm ring (`ScopeRingGeometry.cs:206`). |
| 6 | "... Both on by default." (`ScenarioDefaultsSection.axaml:279`) | Tower is off: `UserPreferences.cs:3425`, `GetFieldOr(obj, "autoArrivalSpacingOnOccupiedRunwayTwr", false)`. The guide says On / Off. |
| 7 | "(1 nm from threshold, or 1000 ft above minimums on a published approach)" (`RadarSection.axaml:51`) | The flash starts at 2 nm: `src/Yaat.Sim/Phases/Tower/FinalApproachPhase.cs:81`, `NoClearanceFlashDistNm = 2.0`, used at line 1295. 1 nm is the pilot's spoken reminder. |
| 8 | "Pin pop-out windows above all other windows." (`GeneralSection.axaml:85`) | The first checkbox under it is "Main Window" (line 92). |
| 9 | "Always on top → General" on the page Strips and vTDLS (`StripsAndTdlsSection.axaml:12`) | General has a "Flight Strips" checkbox and none for vTDLS (`GeneralSection.axaml:92-98`). |
| 10 | "... whichever mic Windows is currently set to." and "... whichever output Windows is currently set to." (`AudioDevicesSection.axaml:14, 24`) | YAAT runs on macOS as well; the Appearance page has a card for it (`AppearanceSection.axaml:149`, `IsMacOs`). |
| 11 | "or change Settings > Scenarios > VFR commands for IFR aircraft." (`src/Yaat.Client/Services/VfrCommandGate.cs:104, 109`; area 2's file) | There is no page "Scenarios". It is "Scenario defaults" (`SettingsNavigation.cs:14`). |
| 12 | "Review samples in the Speech Debug window" (`SpeechSection.axaml:596`) | The window's title is "Speech Recognition Debug" (`src/Yaat.Client/Views/SpeechDebugWindow.axaml:10`). |

A failed or cancelled speech model download shows no error at all: `SttModelCardViewModel.cs:112-117` shows "Failed: ..." only for a refusal and otherwise the plain size, so the card goes back to "2.55 GB" as if nothing had happened. That needs code as well as words; see finding 7.

I checked and found true: the conflict alert's 3 nm, 1000 ft and 5 seconds, the 4 to 12 second bubble, the four tint defaults, Right Ctrl, the ~534 MB CUDA figure, the three right-click menu paths, the MVA button and View › Bars › Rundowns…. I did not check the go-around conditions, the 10 nm and 30 second figures of Scenario defaults, or the DCT rule.

## Findings

### 1. Labels in two cases, with and without a colon

The first thing a user sees on Radar, Ground and Scenario defaults is that the rows do not match. The eye reads a change of form as a change of meaning, and here there is none. The sidebar, the View menu and most checkboxes are in sentence case with no colon.

- "Tint Color:" (`RadarSection.axaml:266`), under the checkbox "Tint my assigned aircraft" (`RadarSection.axaml:263`)
- "STARS DCB scale" (`RadarSection.axaml:94`) beside "Scroll / zoom sensitivity:" (`RadarSection.axaml:237`)
- "Default Auto-Delete:" (`ScenarioDefaultsSection.axaml:139`) beside "Auto-delete departures beyond (nm)" (`ScenarioDefaultsSection.axaml:154`)
- "Font Sizes" (`AppearanceSection.axaml:35`) beside "Scope text" (`AppearanceSection.axaml:102`), two cards on one page
- "Always on Top" (`GeneralSection.axaml:83`), where five links say "Always on top → General" (`RadarSection.axaml:15`)

How common: 55 labels end in a colon and 34 labels beside a control do not (the 34 by eye). The script finds 55 labels in title case; by eye 53 are real ("Uninstall CUDA" and "Import / Export..." are not). In C#, 13 key labels add "key:" (`SettingsViewModel.cs:137`).

Where it comes from: lines written one at a time.

Rewrite: "Tint Color:" becomes "Tint color".

### 2. Descriptions that are paragraphs

A user opens Settings in the middle of a session to change one thing. These texts put the answer behind the exceptions, in small gray type.

- "A follower that cannot keep its spacing behind the traffic it follows goes around on final, on base or late on base ("unable to maintain separation"), and one on a visual approach goes around when it loses sight of that traffic close in (about 1,000 ft above the field or lower) without the field in sight. Off, a follower that cannot keep spacing may still report "unable to maintain separation" and drop the follow." (`ScenarioDefaultsSection.axaml:241`)
- "The size of each Scope bar, 50-300% in 10% steps: the STARS DCB under the STARS profile, the ERAM Master Toolbar under ERAM and the YAAT Scope bar under Mixed. Its menus, submenus and tray, and the SHOW tile of a hidden bar, scale with it; a bar wider than the window scrolls sideways. Changes show at once and are undone by Cancel. Default 100%." (`RadarSection.axaml:109`)
- "Before a save, an import, a merge or a delete replaces a working copy, its old text (and the scenario sidecar kept beside it, when there is one) is kept in the scenarios folder under _backups, by ARTCC and scenario id. Only the newest this many are kept per scenario; 0 keeps none. A lower count removes the extra backups at that scenario's next backup." (`ScenarioEditorSection.axaml:23`)
- "Width of the instructor J-Ring/Cone overlay's cone, drawn on your radar to emulate the STARS TPA cone (CONE / *P). CRC draws a razor-thin 2° cone along the aircraft's track; raise this to make the wedge easier to read on your scope. The J-Ring is unaffected, and the overlay is never shown on the student's CRC. Default 2°." (`RadarSection.axaml:232`)

How common: 24 of 111 descriptions have more than 40 words and 8 have more than 60; the longest has 74, the median 23. Nineteen of the 24 stand on two pages, Scenario defaults (10) and Radar (9).

Where it comes from: habit, as far as the text shows. The user guide has a table row for the same settings, so the page tries to hold what the guide holds.

Rewrite of the first: "A follower on final or base goes around when it cannot keep its spacing, or, on a visual approach below about 1,000 ft, when it loses sight of its traffic without the field in sight. Off, it may still report "unable to maintain separation" and drop the follow."

### 3. One thing under two or three names

An instructor who reads "session flyout" looks for something called that, and nothing on screen is.

**The room's settings.** The gear's tooltip and its panel say "Session settings" and "Session Settings" (`CommandInputView.axaml:292, 298`). The Settings window says "session flyout" four times (`ScenarioDefaultsSection.axaml:11, 32, 58, 319`) and "session dropdown" once (line 147). `docs/CONTEXT.md` says "session flyout", so the glossary entry changes with it.

**The same switches in both places.** Twelve settings of Scenario defaults have another name in Session settings (`src/Yaat.Client/Views/CommandInputView.axaml`, area 2):

| Settings | Session settings, line |
|---|---|
| "Solo training mode" | "Solo Training Mode", 300 |
| "Pilot go-around probability (default)" | "Pilot go-around probability:", 382 |
| "Default Auto-Delete:" | "Auto-Delete:", 407 |
| "Auto-delete departures beyond (nm)" | "Delete departures beyond (nm)", 417 |
| "Auto-accept the student's outgoing handoffs" | "Auto-accept outgoing handoffs after", 435 |
| "Command run delay (seconds):" | "Command Run Delay:", 456 |
| "Aircraft cross runways automatically" | "Auto Cross-Runway:", 496 |
| "Auto pull-up to hold short of parallel runway after landing" | "Auto Pull-Up to Parallel", 504 |
| "Automatic go-arounds" | "Auto Go-Arounds:", 507 |
| "Auto rejected takeoff when the runway is blocked ahead" | "Auto Rejected Takeoff on Occupied Runway", 515 |
| "Validate DCT fixes against programmed route" | "Validate DCT Fixes", 580 |
| "Show sim-initiated pilot transmissions as pilot speech (RPO mode)" | "Show Pilot Speech (RPO)", 582 |

Give both places the same words. The names in the fix list fit both.

**On the Settings pages themselves:**

- Warnings: "Play a sound for WRN" (`TerminalSection.axaml:54`), "Warning:" (`TerminalSection.axaml:140`), "Also show WARN messages as speech bubbles (amber)" (`RadarSection.axaml:200`). The terminal's badge reads "WRN".
- Downloads: "✓ downloaded" and "✓ cached" (`SpeechSection.axaml:75, 353`); "Delete", "Delete cached", "Remove GPU runtime" and "Uninstall CUDA" (lines 142, 375, 325, 516), all on one page.
- Two GPU downloads: "Download GPU runtime (~1.1 GB)" (`SpeechSection.axaml:319`) and "Download CUDA 13 runtime" (`SpeechSection.axaml:509`). Nothing on the page says that the first serves the speech model and the second serves the LM-Kit models.
- Push-to-talk files: "recordings" (line 580) and "samples" (lines 588, 615, 616).
- Speech recognition: "Speech-to-text (STT)" (line 45), "Speech recognition model" (line 54), "Whisper Model (speech-to-text)" (line 344). The mic menu says "Enable speech recognition".
- The Radar: "YAAT Scope bar scale" (`RadarSection.axaml:104`), "Scope text" (`AppearanceSection.axaml:102`), "Radar view", "radar". The glossary says Radar, and "Avoid: Scope in menus and docs". 13 texts write Radar, 5 write radar (the student's or a real one included), 3 write "Radar view".
- "datablock" in 20 texts, "data block" in 2 (`RadarSection.axaml:29, 38`).
- The backtick key: a row shows it as "~", and `SettingsViewModel.cs:1904` calls it "the backtick".

Where it comes from: lines written one at a time, and the code's own names.

Rewrite: "Delete cached" becomes "Delete".

### 4. Code talk

These words name parts of the program. A user can only guess what "typed" or "seed" means here.

- "Speaks typed solo-training pilot transmissions with the local Piper voice pack. Off by default." (`SpeechSection.axaml:636`): "typed" is the code's word for a message type.
- "Define reusable command shortcuts. Use !NAME to invoke a macro. Inferred params: Name=HC, Expansion=FH &1, CM &2. Explicit params: Name=HC &hdg &alt, Expansion=FH &hdg, CM &alt. Explicit params control argument order." (`MacrosSection.axaml:15`)
- "The width of each rate-per-interval bucket in the Scenario Metrics window, from 1 to 120 minutes." (`ScenarioEditorSection.axaml:44`)
- "Brightness scales the opacity of infrastructure elements (taxiways, runways, nodes) while keeping aircraft at full visibility." (`GroundSection.axaml:143`)
- "These defaults seed each scenario by the student's position type" (`RadarSection.axaml:153`)
- "When on, every PTT recording + pipeline trace is saved locally." (`SpeechSection.axaml:596`)
- "ToolsCall", an enum name in the model's description (`src/Yaat.Client/Services/LmKitModelCatalog.cs:416`)

How common: 18 of the 409 texts, by eye.

Where it comes from: the code's own words, written down as they stood.

Rewrite of the third: "How many minutes each rate in the Scenario Metrics window covers, 1 to 120."

### 5. Text that repeats what stands beside it

- "When enabled, moving the mouse over an aircraft on the ground view temporarily draws its taxi route. On by default." (`GroundSection.axaml:32`), under "Show taxi route when hovering an aircraft" (`GroundSection.axaml:30`)
- "Color for aircraft no RPO is assigned to. Default: gray." (`RadarSection.axaml:295`), under "Tint unassigned aircraft" (`RadarSection.axaml:283`)
- "Off: the menu lists its quick commands as text rows instead of icons." (`QuickCommandsSection.axaml:18`), and in the text below it "Turn off Show quick command icons to list them as text rows instead."
- "(click, then press a key combo)" (`KeysSection.axaml:37`) on each of 13 rows
- "Takes effect at once; Cancel doesn't undo it." seven times on the Speech page
- Headings: "Command Input" under the page title "Command input", "Keybinds" under "Keys", "Solo training" under the checkbox "Solo training mode"
- "Radar Display" and "Radar View" on one page, and "Ground Display" and "Ground View" on another. Neither pair says which card has the colors.

How common: seven descriptions or tooltips add nothing and can go (`GroundSection.axaml:32`, `RadarSection.axaml:275, 295, 315, 333`, `TerminalSection.axaml:45, 64`), by eye over all 111. Seven of the 111 open with "When enabled", which the checkbox says already.

Where it comes from: a pattern, one gray line under every control.

Rewrite: "When enabled, bubbles ignore the duration timer and stay on screen until you click them ..." (`RadarSection.axaml:176`) becomes "Applies to the green SAY and pilot bubbles and the amber warning bubbles."

### 6. Defaults written into the text

- "Default on.", "Default off.", "Default Tabbed.", "Default 100%.", "Default: green." (all `RadarSection.axaml`)
- "On by default.", "All on by default.", "Both on by default.", "Defaults to EF only", "Default off — preserves the orange Warning text." (all `ScenarioDefaultsSection.axaml`)

How common: 25 of the 409 texts state a default, in ten or so wordings, while other settings beside them state none. Two of the 25 are false (rows 4 and 6 above).

Where it comes from: typed by hand. The Keys page builds its "Default: Ctrl + T" from the real value (`SettingsViewModel.cs:155`), and cannot go wrong.

Rewrite: leave the sentence out. **Reset section** restores the defaults and the guide's tables list them.

### 7. Errors and grayed controls that give no cause or no next step

- "Invalid macro name" and "Invalid pref set name" (`src/Yaat.Client.Core/Services/SettingsImportPlanner.cs:492, 497`): the code knows the rule and does not say it.
- "Duplicate rename" (line 202)
- "Download did not complete" and "Delete did not clear {Path.GetFileName(path)}" (`LmKitModelCatalog.cs:201, 143`)
- "No CRC installation detected — aliases are unavailable" (`SettingsViewModel.cs:726`)
- The speech model card after a failed download: the size, as if nothing had happened (`SttModelCardViewModel.cs:112-117`). Show "Failed: {message}", which the installer already sets.
- "STARS size" and "ERAM size" are gray while the text is Compact, and "Export Selected..." while no row is selected (`AppearanceSection.axaml:117, 135`, `MacrosSection.axaml:44`). None says why.

How common: nine messages in C#, by eye (`SettingsImportPlanner.cs:202, 492, 497`, `LmKitModelCatalog.cs:143, 151, 156, 201`, `SettingsViewModel.cs:726, 1700`), and three grayed controls out of the 14 with an `IsEnabled` binding or value.

Where it comes from: lines written one at a time.

Rewrite: "Invalid pref set name" becomes "Use 1 to 16 letters, digits, _ or -".

### 8. Small marks that differ

- 11 texts end in "..." and 2 buttons in "…" ("Add command…", "Benchmark this machine…"), over the 409. The user guide writes "Browse…" for the button that says "Browse...".
- "nm" in four texts and "NM" in one (`ScenarioEditorSection.axaml:53`).
- "right-click > Display > ..." twice, "View › Bars › Rundowns…" and "Tools › N-number finder" once each.
- "View licence" and "off-centre" are British; "color" and "favorites" are American.

Rewrite: "Browse..." becomes "Browse…".

## Headings and labels to change

Rows marked "colon", "capitals" or "one ellipsis" change only that. "Delete" means the control or heading beside it already says it.

| Where | Now | Better | Why |
|---|---|---|---|
| GeneralSection.axaml:19 | Initials (2 letters): | Initials (2 letters) | colon |
| GeneralSection.axaml:29 | ARTCC: | (delete the label; the next line says it) | a label with no value beside it |
| GeneralSection.axaml:41 | Settings Files | Settings files | capitals |
| GeneralSection.axaml:43 | Import / Export... | Import / Export… | one ellipsis |
| GeneralSection.axaml:83 | Always on Top | Always on top | capitals; the five links to it already say "Always on top" |
| GeneralSection.axaml:92 | Main Window | Main window | capitals |
| GeneralSection.axaml:93 | Ground View | Ground view | capitals |
| GeneralSection.axaml:95 | Aircraft List | Aircraft list | capitals |
| GeneralSection.axaml:97 | Flight Strips | Flight strips | capitals |
| AppearanceSection.axaml:22 | TDLS theme | vTDLS theme | the app calls it vTDLS, 67 lines lower too |
| AppearanceSection.axaml:35 | Font Sizes | Font sizes | capitals |
| AppearanceSection.axaml:37 | Aircraft List | Aircraft list | capitals |
| AppearanceSection.axaml:42 | Radar Datablock | Radar datablock | capitals |
| AppearanceSection.axaml:58 | Ground Datablock | Ground datablock | capitals |
| AppearanceSection.axaml:66 | Ground Labels (taxi/runway/node) | Ground labels (taxiway, runway, node) | capitals |
| AppearanceSection.axaml:74 | Terminal (output + input) | Terminal (output and input) | words for the sign |
| AppearanceSection.axaml:87 | Strips Zoom % | Strips zoom (%) | capitals |
| AppearanceSection.axaml:89 | vTDLS Zoom % | vTDLS zoom (%) | capitals |
| AppearanceSection.axaml:50 | Radar Tag Flyouts | EuroScope tag flyouts **OWNER** | says which tags: only the EuroScope datablock has them |
| AppearanceSection.axaml:102 | Scope text | Radar datablock text **OWNER** | "Scope" is the code word; the size applies to datablocks |
| AppearanceSection.axaml:112 | STARS size | STARS size (Realistic only) | grayed out under Compact with no reason |
| AppearanceSection.axaml:130 | ERAM size | ERAM size (Realistic only) | grayed out under Compact with no reason |
| AppearanceSection.axaml:152 | Renderer: | Renderer | colon |
| AudioDevicesSection.axaml:11 | Input device: | Input device | colon |
| AudioDevicesSection.axaml:21 | Output device: | Output device | colon |
| CommandInputSection.axaml:12 | Command Input | (delete the heading) | repeats the page title |
| CommandInputSection.axaml:14 | Signature Help Placement: | (remove the row, or make the setting work; then "Command help position") **OWNER** | the setting does nothing: see "Wrong about the app" |
| CommandInputSection.axaml:29 | Auto-expand highlighted suggestion on Enter | Insert the highlighted suggestion on Enter | says what Enter does |
| CommandVerbsSection.axaml:11 | Try it out: | Try it out | colon |
| CommandVerbsSection.axaml:32 | Import... | Import… | one ellipsis |
| CommandVerbsSection.axaml:33 | Export... | Export… | one ellipsis |
| CommandVerbsSection.axaml:53 | Verb(s) | Verbs | "(s)" says nothing more |
| GroundSection.axaml:21 | Ground Display | Datablocks and taxi routes **OWNER** | "Ground Display" and "Ground View" head two cards on one page |
| GroundSection.axaml:49 | Ground View | Colors **OWNER** | see line 21 |
| GroundSection.axaml:52 | Background Color: | Background color | colon and capitals |
| GroundSection.axaml:61 | Taxiway Color: | Taxiway color | colon and capitals |
| GroundSection.axaml:70 | Taxiway Label Color: | Taxiway label color | colon and capitals |
| GroundSection.axaml:88 | Hold Short Color: | Hold short color | colon and capitals |
| GroundSection.axaml:97 | Runway Fill Color: | Runway fill color | colon and capitals |
| GroundSection.axaml:106 | Runway Outline Color: | Runway outline color | colon and capitals |
| GroundSection.axaml:115 | Aircraft Color: | Aircraft color | colon and capitals |
| GroundSection.axaml:124 | Datablock Text Color: | Datablock text color | colon and capitals |
| GroundSection.axaml:151 | Satellite Image: | Satellite image | colon and capitals |
| GroundSection.axaml:168 | Video Map Overlay: | Video map overlay | colon and capitals |
| GroundSection.axaml:185 | YAAT Layout: | YAAT layout | colon and capitals |
| GroundSection.axaml:212 | Imagery Brightness: | Imagery brightness | colon and capitals |
| GroundSection.axaml:79 | RAMP Edge Color: | Ramp lane color **OWNER** | "RAMP edge" is a data term, and "ramp edge" is another thing in the glossary |
| GroundSection.axaml:133 | Brightness: | Brightness | colon |
| GroundSection.axaml:149 | Layer Brightness | Layer brightness | capitals |
| GroundSection.axaml:209 | Airport Editor Imagery | Airport Editor imagery | capitals |
| GroundSection.axaml:236 | Airport Editor Snapping | Airport Editor snapping | capitals |
| GroundSection.axaml:238 | Snap distance (ft): | Snap distance (ft) | colon |
| GroundSection.axaml:264 | Browse... | Browse… | one ellipsis |
| KeysSection.axaml:15 | Keybinds | (delete the heading) | the page is already called Keys |
| MacrosSection.axaml:20 | CRC Aliases | CRC aliases | capitals |
| MacrosSection.axaml:29 | Browse... | Browse… | one ellipsis |
| MacrosSection.axaml:41 | Add Macro | Add macro | capitals |
| MacrosSection.axaml:42 | Import... | Import… | one ellipsis |
| MacrosSection.axaml:43 | Export... | Export… | one ellipsis |
| MacrosSection.axaml:44 | Export Selected... | Export selected… (and a tooltip while grayed out: "Select one or more macros first.") | capitals; no reason while grayed out |
| QuickCommandsSection.axaml:75 | Add custom | Add custom command | "Add custom" lacks its noun |
| QuickCommandsSection.axaml:77 | Reset all | Reset all situations | all of what |
| RadarSection.axaml:19 | Radar Display | Datablocks and alerts **OWNER** | "Radar Display" and "Radar View" head two cards on one page |
| RadarSection.axaml:47 | Flash 'NoLndgClnc' on datablock when approaching final without landing clearance | Flash NoLndgClnc on arrivals with no landing clearance | 10 words to 8 |
| RadarSection.axaml:59 | Show conflict alerts (CA) on the radar | Show conflict alerts (CA) | the page is Radar |
| RadarSection.axaml:69 | Highlight filed-vs-actual aircraft type mismatches | Highlight aircraft whose type is not the one filed | "filed-vs-actual mismatches" is a report title |
| RadarSection.axaml:79 | Show ATPA cones and in-trail distance on the radar | Show ATPA in-trail distance **OWNER** | the setting does not turn the cones on or off |
| RadarSection.axaml:92 | Toolbar Scale | Toolbar scale | capitals |
| RadarSection.axaml:99 | ERAM toolbar scale | ERAM Master Toolbar scale | the name its own description uses |
| RadarSection.axaml:104 | YAAT Scope bar scale | Mixed toolbar scale **OWNER** | the only place a user meets "YAAT Scope bar" |
| RadarSection.axaml:118 | Student Scope Sync | Student scope sync | capitals |
| RadarSection.axaml:128 | Mark limited datablocks with (LDB) / (PDB) | Mark datablocks the student sees as limited or partial (LDB / PDB) | says whose view it is |
| RadarSection.axaml:149 | Overlays | Overlays (and two more headings: "Speech bubbles" above line 165, "Scrolling" above line 237) **OWNER** | three subjects under one heading; links from Ground lead here |
| RadarSection.axaml:151 | Tint datablock altitude by MVA (red below, amber at) | Color datablock altitude by MVA | "amber at" is only clear after the text below it |
| RadarSection.axaml:174 | Keep bubbles on screen until clicked to dismiss | Keep bubbles until clicked | says it once |
| RadarSection.axaml:183 | Duration multiplier: | Bubble duration (×) | duration of what |
| RadarSection.axaml:200 | Also show WARN messages as speech bubbles (amber) | Also show warnings (WRN) as bubbles, in amber | the terminal badge reads WRN; WARN is a third name |
| RadarSection.axaml:209 | Always show ground aircraft bubbles on the Radar view | Always show ground aircraft's bubbles on the Radar | the view is called Radar |
| RadarSection.axaml:221 | Instructor TPA cone half-angle (°): | (remove the row, or make the setting work; then "TPA cone half-angle (°)") **OWNER** | the setting does nothing: see "Wrong about the app" |
| RadarSection.axaml:237 | Scroll / zoom sensitivity: | Scroll sensitivity | the link to it says "Scroll sensitivity" |
| RadarSection.axaml:261 | Radar View | Aircraft colors **OWNER** | see line 19 |
| RadarSection.axaml:266 | Tint Color: | Tint color | colon and capitals |
| RadarSection.axaml:286 | Tint Color: | Tint color | colon and capitals |
| RadarSection.axaml:306 | Tint Color: | Tint color | colon and capitals |
| RadarSection.axaml:303 | Assigned to other RPOs | Tint aircraft assigned to other RPOs | its two siblings start with Tint; this one names a state |
| RadarSection.axaml:324 | Selected Aircraft Color: | Selected aircraft color | colon and capitals |
| ScenarioDefaultsSection.axaml:30 | Pilot go-around probability (default) | Pilot go-around probability | the page is already "Scenario defaults" |
| ScenarioDefaultsSection.axaml:56 | Solo training | Solo pacing and advisories | "Solo training" under a checkbox "Solo training mode" |
| ScenarioDefaultsSection.axaml:64 | Parking call-up interval: | Parking call-up interval | colon |
| ScenarioDefaultsSection.axaml:82 | Arrival generator rate: | Arrival generator rate | colon |
| ScenarioDefaultsSection.axaml:113 | Delay (seconds): | Delay (seconds) | colon |
| ScenarioDefaultsSection.axaml:124 | Command run delay (seconds): | Command run delay (seconds) | colon |
| ScenarioDefaultsSection.axaml:139 | Default Auto-Delete: | Auto-delete | "Default" repeats the page; the session panel says "Auto-Delete" |
| ScenarioDefaultsSection.axaml:179 | Simulation Shortcuts | Automatic behavior **OWNER** | nine settings, of which few are shortcuts |
| ScenarioDefaultsSection.axaml:213 | Auto pull-up to hold short of parallel runway after landing | Taxi up to the parallel runway after landing **OWNER** | "pull up" is a climb to a pilot; the session panel says "Auto Pull-Up to Parallel" |
| ScenarioDefaultsSection.axaml:267 | Auto rejected takeoff when the runway is blocked ahead | Reject takeoffs when the runway is blocked ahead **OWNER** | "Auto rejected takeoff" is a noun with a checkbox |
| ScenarioDefaultsSection.axaml:277 | Auto arrival spacing behind traffic on the runway | Space arrivals behind traffic on the runway **OWNER** | says who does what |
| ScenarioDefaultsSection.axaml:291 | VFR commands for IFR aircraft: | VFR commands for IFR aircraft | colon |
| ScenarioDefaultsSection.axaml:306 | Show sim-initiated pilot transmissions as pilot speech (RPO mode) | Show automatic pilot reports as pilot speech (RPO mode) | "sim-initiated" is code talk |
| ScenarioDefaultsSection.axaml:319 | Room only: set in the session flyout | Set in the room, not here **OWNER** | the text below names the place |
| ScenarioEditorSection.axaml:53 | N-number finder radius (NM) | N-number finder radius (nm) | nm elsewhere on these pages |
| ScenarioEditorSection.axaml:75 | N-number finder hides helicopters | Hide helicopters in the N-number finder | a checkbox says what checking it does |
| ScenarioEditorSection.axaml:87 | Reset hidden metric cards | Show hidden metric cards | it hides nothing and resets nothing the user can see |
| ServerAdminSection.axaml:12 | Server Admin Mode | Server admin mode | capitals |
| ServerAdminSection.axaml:14 | Admin Password: | Admin password | colon and capitals |
| SpeechSection.axaml:45 | Speech-to-text (STT) | Speech recognition (push-to-talk) **OWNER** | the mic menu says "Enable speech recognition" |
| SpeechSection.axaml:49 | Auto-focus command input after PTT | Focus the command input after push-to-talk | PTT is spelled out in the text beside it |
| SpeechSection.axaml:75 | ✓ downloaded | ✓ Downloaded | sentence start |
| SpeechSection.axaml:179 | View licence | View license | American elsewhere: color, favorites |
| SpeechSection.axaml:303 | GPU runtime | Speech recognition GPU runtime **OWNER** | two GPU downloads on one page, both "runtime" |
| SpeechSection.axaml:325 | Remove GPU runtime | Delete GPU runtime | one verb for one act |
| SpeechSection.axaml:344 | Whisper Model (speech-to-text) | Whisper model | capitals; the heading group says speech |
| SpeechSection.axaml:353 | ✓ cached | ✓ Downloaded | cached and downloaded are one state |
| SpeechSection.axaml:423 | ✓ cached | ✓ Downloaded | as line 353 |
| SpeechSection.axaml:370 | Download now | Download | the other card says "Download" |
| SpeechSection.axaml:440 | Download now | Download | as line 370 |
| SpeechSection.axaml:375 | Delete cached | Delete | the other card says "Delete" |
| SpeechSection.axaml:445 | Delete cached | Delete | as line 375 |
| SpeechSection.axaml:408 | LLM Model (command interpretation) | Language model (turns speech into commands) **OWNER** | "LLM Model" says model twice |
| SpeechSection.axaml:471 | Or use a custom GGUF: | Or use your own GGUF model file | what a GGUF is |
| SpeechSection.axaml:476 | Browse... | Browse… | one ellipsis |
| SpeechSection.axaml:487 | Acceleration | Language model GPU **OWNER** | "Acceleration" of what |
| SpeechSection.axaml:516 | Uninstall CUDA | Delete CUDA 13 runtime | the button that got it says "Download CUDA 13 runtime" |
| SpeechSection.axaml:531 | LLM GPU layers: | Language model GPU layers **OWNER** | colon; as line 408 |
| SpeechSection.axaml:542 | Push-to-Talk | Push-to-talk | capitals |
| SpeechSection.axaml:544 | PTT key: | Push-to-talk key | the link to it says "Push-to-talk key" |
| SpeechSection.axaml:588 | Save my push-to-talk samples locally for review | Save my push-to-talk recordings on this computer | "samples" and "recordings" are one thing; the line above says recordings |
| SpeechSection.axaml:605 | Max retained audio: | Keep up to | reads on into the box and its unit |
| SpeechSection.axaml:615 | Open samples folder | Open recordings folder | as line 588 |
| SpeechSection.axaml:616 | Delete all saved samples | Delete all saved recordings | as line 588 |
| SpeechSection.axaml:630 | Text-to-speech (TTS) | Pilot voice **OWNER** | an abbreviation for the feature the user hears |
| SpeechSection.axaml:642 | Volume: | Volume | colon |
| SpeechSection.axaml:652 | Speed: | Speed | colon |
| SpeechSection.axaml:693 | Delete cached | Delete Piper voice pack | the button that got it names it |
| TerminalSection.axaml:19 | Terminal History | Terminal history | capitals |
| TerminalSection.axaml:37 | SAY sound: | SAY sound | colon |
| TerminalSection.axaml:56 | WRN sound: | WRN sound | colon |
| TerminalSection.axaml:47 | Choose file... | Choose file… | one ellipsis |
| TerminalSection.axaml:66 | Choose file... | Choose file… | one ellipsis |
| TerminalSection.axaml:54 | Play a sound for WRN | Play a sound for warnings (WRN) | the first use says what WRN is |
| TerminalSection.axaml:73 | Cue volume: | Sound volume | "cue" is said nowhere else on the page |
| TerminalSection.axaml:92 | Terminal Channels | Terminal colors **OWNER** | the rows are colors; "Terminal Channels" is what they color |
| TerminalSection.axaml:95 | Command: | Command | colon |
| TerminalSection.axaml:104 | Response: | Response | colon |
| TerminalSection.axaml:113 | System: | System | colon |
| TerminalSection.axaml:122 | SAY (controller): | SAY (controller) | colon |
| TerminalSection.axaml:140 | Warning: | Warning (WRN) | colon; ties the row to its badge |
| TerminalSection.axaml:149 | Error: | Error | colon |
| TerminalSection.axaml:158 | Chat: | Chat | colon |
| TerminalSection.axaml:167 | vTDLS (PDC): | vTDLS (PDC) | colon |
| TerminalSection.axaml:176 | Flight strips: | Flight strips | colon |
| TerminalSection.axaml:131 | Pilot Speech: | Pilot speech | colon and capitals |
| SettingsViewModel.cs:137 | {Name} key: | {Name} | the page is Keys; 13 labels end "key:" |
| SettingsViewModel.cs:916 | Use Scenario Setting | Use the scenario's setting | capitals |
| SettingsViewModel.cs:916 | On Landing | On landing | capitals |
| SettingsViewModel.cs:916 | On Parking | On parking | capitals |
| SettingsViewModel.cs:936 | Never — require CIFR first | None: issue CIFR first | answers "which commands" |
| SettingsViewModel.cs:1794 | Aircraft select | Select aircraft | its siblings are verbs: Take control, Pop out terminal |
| SettingsViewModel.cs:1821 | Quick bookmark | Add bookmark **OWNER** | a verb, as its siblings |
| SettingsViewModel.cs:1884 | Favorites bar | Show or hide favorites bar | a verb, as its siblings |
| SettingsViewModel.cs:1902 | Radar dialect (STARS Δ / ERAM clear weather) | STARS Δ / ERAM clear weather **OWNER** | "dialect" is explained nowhere on screen |
| SettingsViewModel.SoundCues.cs:26 | Own file... | Own file… | one ellipsis |
| ViewSettingsCopyCatalog.cs:62 | Radar view | Radar | the glossary and the View menu say Radar |
| SettingsWindow.axaml.cs:624 | Select LLM Model File (GGUF) | Select a language model file (GGUF) | capitals |
| SettingsWindow.axaml.cs:624 | GGUF Models | GGUF models | capitals |
| SettingsWindow.axaml.cs:659 | Select CRC Aliases Folder | Select the CRC aliases folder | capitals; "Select a YAAT source checkout" beside it |
| SettingsNavigation.cs:10 | General | App **OWNER** | a group and its first page are both General |

## The voice guide

There is none, so no sentence of a guide caused these faults. Ten rules that would have prevented them, as the start of one:

1. Labels, headings and buttons are in sentence case, with no colon and no full stop. Names of products and of FAA or vNAS systems keep their own capitals.
2. A description says what the user gets or what changes, never how the program does it. If it only repeats the label, there is no description.
3. A description has at most 50 words and at most one exception. The rest goes into the user guide.
4. "On, ..." and "Off, ..." describe a switch. No description opens with "When enabled".
5. No text states a default by hand. A default on screen is built from the preferences.
6. One thing has one name, the one in `docs/CONTEXT.md`, on every page, menu, panel and message. A setting that also stands in Session settings has the same label there.
7. A code word never reaches the screen: Scope for the Radar, flyout, seed, typed, payload, snapshot, sim-initiated.
8. An error says what went wrong and what to do next. If a rule was broken, it states the rule.
9. A grayed control says what would enable it.
10. "…" is one character and marks a button that opens a window or asks for more. Distances are in nm, menu paths use ›, spelling is American.

## What is good and must stay

- "Imports land in this window: nothing changes until you press OK or Apply, and Cancel drops them." (`GeneralSection.axaml:45`)
- "Clicking any YAAT window raises all YAAT windows above other apps, like CRC. Minimized windows stay minimized." (`GeneralSection.axaml:77`)
- "Several hypotheses, checked against the room's callsigns, fixes and taxiways" (`SpeechSection.axaml:229`) and "Best guess only, lowest latency" (`SpeechSection.axaml:243`)
- "Less accurate than fp32: it gets more words and callsigns wrong. Pick it when memory or download size matters more." (`SttModelCardViewModel.cs:23`)
- "Not measured: run the benchmark" (`SttModelCardViewModel.cs:19`) and "Needs the GPU runtime below" (`SpeechSection.axaml:277`)
- "Each recording, its transcripts and the scenario context are sent to the official YAAT server, tagged with your VATSIM CID. Requires saving samples locally." (`SpeechSection.axaml:585`)
- "A vertex or point drawn or dragged in the Airport Editor within this distance of a checked target lands exactly on it; 0 turns snapping off." (`GroundSection.axaml:247`)
- "Off: every runway crossing needs a CROSS. All runways: taxiing aircraft cross every runway without stopping. Inactive runways only: crossings of runways in the active-runway list still need a CROSS; with none set, every runway counts as inactive. Hold-short commands and destination-runway hold-shorts still apply." (`ScenarioDefaultsSection.axaml:205`) It is 45 words long and reads fast, since each choice has its own sentence and opens with its name.
- "Clears all macros and sets the CRC aliases folder back to auto-detect. Apply or OK keeps the change; Cancel discards it." (`SettingsViewModel.cs:2368, 2329`), and the clash message on a grayed OK button, which names both keys and the page.

They share three things. Each names the user's own action or gain, puts one fact in a sentence, and stops. A shorter version of the consent text or of the Discord privacy line would be worse than a long one.

## Notes for the fixer

- **A label and its search entry are matched by text.** `SettingsSearchCatalog.cs` finds a control on the page by its label, so both files change together. The fix list gives every catalog line that holds the same text; where it gives several ("Browse...", "Tint Color:", "Import..."), take the one for that control. A heading named in the constants at the top of that file (lines 33-56) counts too.
- `USER_GUIDE.md` names nearly every label in bold and must follow.
- Rows that move a fact out of the text rely on the guide. I saw the guide's rows for Radar, Ground, Scenario defaults and Speech; check the row before you cut.
- Rows for the two dead settings and for ATPA wait for the owner's word.

## FIX LIST

293 rows. OWNER marks 33 that need the owner's word. "Now" is the whole string, copied from the source.

| file:line | now | better |
|---|---|---|
| src/Yaat.Client/Views/Settings/GeneralSection.axaml:19; src/Yaat.Client/Views/Settings/SettingsSearchCatalog.cs:111 | Initials (2 letters): | Initials (2 letters) |
| src/Yaat.Client/Views/Settings/GeneralSection.axaml:29 | ARTCC: | (delete the label; the next line says it) |
| src/Yaat.Client/Views/Settings/GeneralSection.axaml:31 | Set automatically from your VATSIM/VATUSA profile when you sign in. | Your ARTCC comes from your VATSIM/VATUSA profile when you sign in. |
| src/Yaat.Client/Views/Settings/GeneralSection.axaml:41; src/Yaat.Client/Views/Settings/SettingsSearchCatalog.cs:112 | Settings Files | Settings files |
| src/Yaat.Client/Views/Settings/GeneralSection.axaml:43; src/Yaat.Client/Views/Settings/SettingsSearchCatalog.cs:112 | Import / Export... | Import / Export… |
| src/Yaat.Client/Views/Settings/GeneralSection.axaml:60 | Uses Discord Rich Presence on this computer. Shows the scenario name, ARTCC and airport — never the room or other people. | (delete the tooltip) |
| src/Yaat.Client/Views/Settings/GeneralSection.axaml:63 | Your Discord profile shows the scenario name, your ARTCC and the airport while a scenario is loaded, and nothing when one isn't. | Your Discord profile shows the scenario name, your ARTCC and the airport while a scenario is loaded, never the room or other people. It shows nothing when no scenario is loaded. |
| src/Yaat.Client/Views/Settings/GeneralSection.axaml:83; src/Yaat.Client/Views/Settings/SettingsSearchCatalog.cs:33 | Always on Top | Always on top |
| src/Yaat.Client/Views/Settings/GeneralSection.axaml:85 | Pin pop-out windows above all other windows. | Keep the checked windows above all other windows. |
| src/Yaat.Client/Views/Settings/GeneralSection.axaml:92; src/Yaat.Client/Views/Settings/SettingsSearchCatalog.cs:115 | Main Window | Main window |
| src/Yaat.Client/Views/Settings/GeneralSection.axaml:93; src/Yaat.Client/Views/Settings/SettingsSearchCatalog.cs:116 | Ground View | Ground view |
| src/Yaat.Client/Views/Settings/GeneralSection.axaml:95; src/Yaat.Client/Views/Settings/SettingsSearchCatalog.cs:118, 132 | Aircraft List | Aircraft list |
| src/Yaat.Client/Views/Settings/GeneralSection.axaml:97; src/Yaat.Client/Views/Settings/SettingsSearchCatalog.cs:120 | Flight Strips | Flight strips |
| src/Yaat.Client/Views/Settings/AppearanceSection.axaml:22; src/Yaat.Client/Views/Settings/SettingsSearchCatalog.cs:131 | TDLS theme | vTDLS theme |
| src/Yaat.Client/Views/Settings/AppearanceSection.axaml:35; src/Yaat.Client/Views/Settings/SettingsSearchCatalog.cs:34 | Font Sizes | Font sizes |
| src/Yaat.Client/Views/Settings/AppearanceSection.axaml:37; src/Yaat.Client/Views/Settings/SettingsSearchCatalog.cs:118, 132 | Aircraft List | Aircraft list |
| src/Yaat.Client/Views/Settings/AppearanceSection.axaml:42; src/Yaat.Client/Views/Settings/SettingsSearchCatalog.cs:133 | Radar Datablock | Radar datablock |
| src/Yaat.Client/Views/Settings/AppearanceSection.axaml:58; src/Yaat.Client/Views/Settings/SettingsSearchCatalog.cs:135 | Ground Datablock | Ground datablock |
| src/Yaat.Client/Views/Settings/AppearanceSection.axaml:66; src/Yaat.Client/Views/Settings/SettingsSearchCatalog.cs:136 | Ground Labels (taxi/runway/node) | Ground labels (taxiway, runway, node) |
| src/Yaat.Client/Views/Settings/AppearanceSection.axaml:74; src/Yaat.Client/Views/Settings/SettingsSearchCatalog.cs:137 | Terminal (output + input) | Terminal (output and input) |
| src/Yaat.Client/Views/Settings/AppearanceSection.axaml:87; src/Yaat.Client/Views/Settings/SettingsSearchCatalog.cs:139 | Strips Zoom % | Strips zoom (%) |
| src/Yaat.Client/Views/Settings/AppearanceSection.axaml:89; src/Yaat.Client/Views/Settings/SettingsSearchCatalog.cs:140 | vTDLS Zoom % | vTDLS zoom (%) |
| src/Yaat.Client/Views/Settings/AppearanceSection.axaml:50; src/Yaat.Client/Views/Settings/SettingsSearchCatalog.cs:134 | Radar Tag Flyouts | EuroScope tag flyouts **OWNER** |
| src/Yaat.Client/Views/Settings/AppearanceSection.axaml:93 | Defaults: 12 for datablocks/lists/terminal/interface, 13 for ground labels, Strips 80% / vTDLS 100%. Aircraft list also responds to Ctrl+Plus / Ctrl+Minus / Ctrl+0 while focused; Strips also has on-panel zoom buttons. | The aircraft list also responds to Ctrl+Plus, Ctrl+Minus and Ctrl+0 while focused, and the strips have zoom buttons on their own panel. |
| src/Yaat.Client/Views/Settings/AppearanceSection.axaml:102; src/Yaat.Client/Views/Settings/SettingsSearchCatalog.cs:35 | Scope text | Radar datablock text **OWNER** |
| src/Yaat.Client/Views/Settings/AppearanceSection.axaml:112; src/Yaat.Client/Views/Settings/SettingsSearchCatalog.cs:142 | STARS size | STARS size (Realistic only) |
| src/Yaat.Client/Views/Settings/AppearanceSection.axaml:130; src/Yaat.Client/Views/Settings/SettingsSearchCatalog.cs:144 | ERAM size | ERAM size (Realistic only) |
| src/Yaat.Client/Views/Settings/AppearanceSection.axaml:142 | Compact uses the system monospace font at each Scope's CHAR size; Realistic uses Terminus Bold at CRC's text sizes. | Compact: the system monospace font at each Radar's own CHAR size, which starts at the Radar datablock size above. Realistic: Terminus Bold at CRC's sizes, set here. |
| src/Yaat.Client/Views/Settings/AppearanceSection.axaml:152; src/Yaat.Client/Views/Settings/SettingsSearchCatalog.cs:145 | Renderer: | Renderer |
| src/Yaat.Client/Views/Settings/AudioDevicesSection.axaml:11; src/Yaat.Client/Views/Settings/SettingsSearchCatalog.cs:390 | Input device: | Input device |
| src/Yaat.Client/Views/Settings/AudioDevicesSection.axaml:14 | Pick the microphone YAAT should record from for push-to-talk speech recognition, or leave on System default to use whichever mic Windows is currently set to. | The microphone for push-to-talk. System default follows your computer's own setting. |
| src/Yaat.Client/Views/Settings/AudioDevicesSection.axaml:21; src/Yaat.Client/Views/Settings/SettingsSearchCatalog.cs:391 | Output device: | Output device |
| src/Yaat.Client/Views/Settings/AudioDevicesSection.axaml:24 | Used for pilot text-to-speech playback and the SAY/warning notification chime. Leave on System default to follow whichever output Windows is currently set to. | Plays the pilot voice and the SAY and WRN sounds. System default follows your computer's own setting. |
| src/Yaat.Client/Views/Settings/CommandInputSection.axaml:12 | Command Input | (delete the heading) |
| src/Yaat.Client/Views/Settings/CommandInputSection.axaml:14; src/Yaat.Client/Views/Settings/SettingsSearchCatalog.cs:306 | Signature Help Placement: | (remove the row, or make the setting work; then "Command help position") **OWNER** |
| src/Yaat.Client/Views/Settings/CommandInputSection.axaml:22 | Controls whether the command signature help tooltip appears above or below the command input. | (remove with its row; if it stays: "Where the command help shows: above or below the command input.") **OWNER** |
| src/Yaat.Client/Views/Settings/CommandInputSection.axaml:29; src/Yaat.Client/Views/Settings/SettingsSearchCatalog.cs:307 | Auto-expand highlighted suggestion on Enter | Insert the highlighted suggestion on Enter |
| src/Yaat.Client/Views/Settings/CommandInputSection.axaml:31 | The top suggestion is highlighted automatically once you've typed part of a value (or manually via Up/Down); pressing Enter inserts the highlighted suggestion before sending — equivalent to pressing Tab then Enter. When off, Enter sends the typed text as-is. | The top suggestion is highlighted once you've typed part of a value; Up and Down move the highlight. On, Enter inserts it and sends, like Tab then Enter. Off, Enter sends the text as typed. |
| src/Yaat.Client/Views/Settings/CommandVerbsSection.axaml:11; src/Yaat.Client/Views/Settings/SettingsSearchCatalog.cs:308 | Try it out: | Try it out |
| src/Yaat.Client/Views/Settings/CommandVerbsSection.axaml:32; src/Yaat.Client/Views/Settings/SettingsSearchCatalog.cs:309, 314 | Import... | Import… |
| src/Yaat.Client/Views/Settings/CommandVerbsSection.axaml:33; src/Yaat.Client/Views/Settings/SettingsSearchCatalog.cs:310, 315 | Export... | Export… |
| src/Yaat.Client/Views/Settings/CommandVerbsSection.axaml:53 | Verb(s) | Verbs |
| src/Yaat.Client/Views/Settings/GroundSection.axaml:21 | Ground Display | Datablocks and taxi routes **OWNER** |
| src/Yaat.Client/Views/Settings/GroundSection.axaml:25 | When enabled, aircraft datablocks on the ground view are hidden by default. Use right-click > Display > Show datablock or middle-click to reveal individual datablocks. | To show one, middle-click the aircraft or use right-click › Display › Show datablock. |
| src/Yaat.Client/Views/Settings/GroundSection.axaml:32 | When enabled, moving the mouse over an aircraft on the ground view temporarily draws its taxi route. On by default. | (delete) |
| src/Yaat.Client/Views/Settings/GroundSection.axaml:39 | When enabled, every taxiing aircraft's route is drawn on the ground view by default. Use right-click > Display > Taxi route > Always hide to opt an individual aircraft out. | To hide one aircraft's route, use right-click › Display › Taxi route › Always hide. |
| src/Yaat.Client/Views/Settings/GroundSection.axaml:49; src/Yaat.Client/Views/Settings/SettingsSearchCatalog.cs:116 | Ground View | Colors **OWNER** |
| src/Yaat.Client/Views/Settings/GroundSection.axaml:52; src/Yaat.Client/Views/Settings/SettingsSearchCatalog.cs:236 | Background Color: | Background color |
| src/Yaat.Client/Views/Settings/GroundSection.axaml:61; src/Yaat.Client/Views/Settings/SettingsSearchCatalog.cs:237 | Taxiway Color: | Taxiway color |
| src/Yaat.Client/Views/Settings/GroundSection.axaml:70; src/Yaat.Client/Views/Settings/SettingsSearchCatalog.cs:238 | Taxiway Label Color: | Taxiway label color |
| src/Yaat.Client/Views/Settings/GroundSection.axaml:88; src/Yaat.Client/Views/Settings/SettingsSearchCatalog.cs:240 | Hold Short Color: | Hold short color |
| src/Yaat.Client/Views/Settings/GroundSection.axaml:97; src/Yaat.Client/Views/Settings/SettingsSearchCatalog.cs:241 | Runway Fill Color: | Runway fill color |
| src/Yaat.Client/Views/Settings/GroundSection.axaml:106; src/Yaat.Client/Views/Settings/SettingsSearchCatalog.cs:242 | Runway Outline Color: | Runway outline color |
| src/Yaat.Client/Views/Settings/GroundSection.axaml:115; src/Yaat.Client/Views/Settings/SettingsSearchCatalog.cs:243 | Aircraft Color: | Aircraft color |
| src/Yaat.Client/Views/Settings/GroundSection.axaml:124; src/Yaat.Client/Views/Settings/SettingsSearchCatalog.cs:244 | Datablock Text Color: | Datablock text color |
| src/Yaat.Client/Views/Settings/GroundSection.axaml:151; src/Yaat.Client/Views/Settings/SettingsSearchCatalog.cs:246 | Satellite Image: | Satellite image |
| src/Yaat.Client/Views/Settings/GroundSection.axaml:168; src/Yaat.Client/Views/Settings/SettingsSearchCatalog.cs:247 | Video Map Overlay: | Video map overlay |
| src/Yaat.Client/Views/Settings/GroundSection.axaml:185; src/Yaat.Client/Views/Settings/SettingsSearchCatalog.cs:248 | YAAT Layout: | YAAT layout |
| src/Yaat.Client/Views/Settings/GroundSection.axaml:212; src/Yaat.Client/Views/Settings/SettingsSearchCatalog.cs:250 | Imagery Brightness: | Imagery brightness |
| src/Yaat.Client/Views/Settings/GroundSection.axaml:79; src/Yaat.Client/Views/Settings/SettingsSearchCatalog.cs:239 | RAMP Edge Color: | Ramp lane color **OWNER** |
| src/Yaat.Client/Views/Settings/GroundSection.axaml:133; src/Yaat.Client/Views/Settings/SettingsSearchCatalog.cs:245 | Brightness: | Brightness |
| src/Yaat.Client/Views/Settings/GroundSection.axaml:143 | Brightness scales the opacity of infrastructure elements (taxiways, runways, nodes) while keeping aircraft at full visibility. | Dims the taxiways, runways and nodes; aircraft stay at full brightness. |
| src/Yaat.Client/Views/Settings/GroundSection.axaml:149; src/Yaat.Client/Views/Settings/SettingsSearchCatalog.cs:42 | Layer Brightness | Layer brightness |
| src/Yaat.Client/Views/Settings/GroundSection.axaml:202 | Adjust opacity for each ground view layer independently. Satellite and video map layers come from vNAS tower cab data. | The satellite image and video map come from vNAS tower cab data. |
| src/Yaat.Client/Views/Settings/GroundSection.axaml:209; src/Yaat.Client/Views/Settings/SettingsSearchCatalog.cs:43 | Airport Editor Imagery | Airport Editor imagery |
| src/Yaat.Client/Views/Settings/GroundSection.axaml:229 | The Airport Editor draws the airport's vNAS tower cab image under its map. The editor's Imagery button sets the same toggle. | The airport's vNAS tower cab image. The editor's Imagery button is the same switch. |
| src/Yaat.Client/Views/Settings/GroundSection.axaml:236; src/Yaat.Client/Views/Settings/SettingsSearchCatalog.cs:44 | Airport Editor Snapping | Airport Editor snapping |
| src/Yaat.Client/Views/Settings/GroundSection.axaml:238; src/Yaat.Client/Views/Settings/SettingsSearchCatalog.cs:251 | Snap distance (ft): | Snap distance (ft) |
| src/Yaat.Client/Views/Settings/GroundSection.axaml:256 | Where the Airport Editor's Write sidecar writes airport sidecars: a YAAT source checkout. An edit there reaches a hosted server only once it is merged into YAAT and released. | The YAAT source checkout (a clone of the yaat repository) the Airport Editor's Write sidecar writes to. A change there reaches a hosted server only once it is merged into YAAT and released. |
| src/Yaat.Client/Views/Settings/GroundSection.axaml:264; src/Yaat.Client/Views/Settings/SettingsSearchCatalog.cs:258, 312, 366 | Browse... | Browse… |
| src/Yaat.Client/Views/Settings/KeysSection.axaml:15 | Keybinds | (delete the heading) |
| src/Yaat.Client/Views/Settings/KeysSection.axaml:37 | (click, then press a key combo) | (delete from the row; once, at the top of the page: "Click a key, then press the new one.") |
| src/Yaat.Client/Views/Settings/MacrosSection.axaml:15 | Define reusable command shortcuts. Use !NAME to invoke a macro. Inferred params: Name=HC, Expansion=FH &1, CM &2. Explicit params: Name=HC &hdg &alt, Expansion=FH &hdg, CM &alt. Explicit params control argument order. | Type !NAME to run a macro. With numbered values: name HC, expansion FH &1, CM &2. With named values: name HC &hdg &alt, expansion FH &hdg, CM &alt; you type the values in the order the name lists them. |
| src/Yaat.Client/Views/Settings/MacrosSection.axaml:20; src/Yaat.Client/Views/Settings/SettingsSearchCatalog.cs:311, 312 | CRC Aliases | CRC aliases |
| src/Yaat.Client/Views/Settings/MacrosSection.axaml:25 | YAAT reads your CRC alias files and runs .NAME the way CRC does. Same two files CRC uses: your ARTCC's file plus MyAliases.txt. Supported verbs: .echo, .openurl, and the .ff/.marker/.markers/.nomarkers scope markers. Prefix with CRC to reach an alias a YAAT command shadows, e.g. CRC .FF. Type .reloadaliases to re-read the files. | YAAT runs .NAME aliases as CRC does, from the same two files: your ARTCC's and MyAliases.txt. .echo, .openurl, .ff, .marker, .markers and .nomarkers work too. Where a YAAT command has the same name, type CRC first: CRC .FF. After editing the files, type .reloadaliases. |
| src/Yaat.Client/Views/Settings/MacrosSection.axaml:28 | Auto-detect the installed CRC | Blank finds the installed CRC |
| src/Yaat.Client/Views/Settings/MacrosSection.axaml:29; src/Yaat.Client/Views/Settings/SettingsSearchCatalog.cs:258, 312, 366 | Browse... | Browse… |
| src/Yaat.Client/Views/Settings/MacrosSection.axaml:41; src/Yaat.Client/Views/Settings/SettingsSearchCatalog.cs:313 | Add Macro | Add macro |
| src/Yaat.Client/Views/Settings/MacrosSection.axaml:42; src/Yaat.Client/Views/Settings/SettingsSearchCatalog.cs:309, 314 | Import... | Import… |
| src/Yaat.Client/Views/Settings/MacrosSection.axaml:43; src/Yaat.Client/Views/Settings/SettingsSearchCatalog.cs:310, 315 | Export... | Export… |
| src/Yaat.Client/Views/Settings/MacrosSection.axaml:44; src/Yaat.Client/Views/Settings/SettingsSearchCatalog.cs:316 | Export Selected... | Export selected… (and a tooltip while grayed out: "Select one or more macros first.") |
| src/Yaat.Client/Views/Settings/QuickCommandsSection.axaml:18 | Off: the menu lists its quick commands as text rows instead of icons. | Off, the menu lists them as text rows. |
| src/Yaat.Client/Views/Settings/QuickCommandsSection.axaml:28 | The commands an aircraft's right-click menu offers first, situation by situation. Every command with an icon shows on the icon strip at the top of the menu, grouped by category in this list's order; the rest list as text below it. Turn off Show quick command icons to list them as text rows instead. Drag a row by its handle to reorder it. | What an aircraft's right-click menu offers first in each situation. Commands with an icon show on the icon strip, grouped by category in this list's order; the rest follow as text. Drag a row by its handle to reorder it. |
| src/Yaat.Client/Views/Settings/QuickCommandsSection.axaml:75; src/Yaat.Client/Views/Settings/SettingsSearchCatalog.cs:325 | Add custom | Add custom command |
| src/Yaat.Client/Views/Settings/QuickCommandsSection.axaml:77; src/Yaat.Client/Views/Settings/SettingsSearchCatalog.cs:327 | Reset all | Reset all situations |
| src/Yaat.Client/Views/Settings/RadarSection.axaml:19 | Radar Display | Datablocks and alerts **OWNER** |
| src/Yaat.Client/Views/Settings/RadarSection.axaml:29 | What a click on an ERAM data block's altitude, heading or speed opens. Simple (CRC): CRC's compact pick menu, with an ERAM \| PILOT chip. Tabbed: the detailed menu, one column at a time behind an ERAM \| PILOT tab strip, opening on the tab you last sent from. Side by side: the detailed menu with both columns at once. Default Tabbed. | What a click on an ERAM datablock's altitude, heading or speed opens. Simple (CRC): CRC's compact menu, with an ERAM \| PILOT switch. Tabbed: the detailed menu, on the tab you last sent from. Side by side: the detailed menu, both columns at once. |
| src/Yaat.Client/Views/Settings/RadarSection.axaml:38 | Off (as in CRC's STARS): a click on a STARS data block field only selects the track. On: altitude, speed, beacon and line-3 fields open pick menus, in the ERAM field menus style. | On, a click on a STARS datablock's altitude, speed, beacon or line 3 opens a menu in the ERAM field menus style. Off, as in CRC, it only selects the track. |
| src/Yaat.Client/Views/Settings/RadarSection.axaml:47; src/Yaat.Client/Views/Settings/SettingsSearchCatalog.cs:193 | Flash 'NoLndgClnc' on datablock when approaching final without landing clearance | Flash NoLndgClnc on arrivals with no landing clearance |
| src/Yaat.Client/Views/Settings/RadarSection.axaml:51 | When the aircraft hits the no-landing-clearance warning point (1 nm from threshold, or 1000 ft above minimums on a published approach), a red 'NoLndgClnc' line flashes on the radar datablock until clearance is granted. Default on. | A red line flashes on the datablock from 2 nm out on a visual approach, or 1,000 ft above minimums on a published one, until the aircraft is cleared to land. |
| src/Yaat.Client/Views/Settings/RadarSection.axaml:59; src/Yaat.Client/Views/Settings/SettingsSearchCatalog.cs:194 | Show conflict alerts (CA) on the radar | Show conflict alerts (CA) |
| src/Yaat.Client/Views/Settings/RadarSection.axaml:61 | When two Mode C aircraft come within 3 nm and 1000 ft (or are predicted to within 5 seconds), a red 'CA' field flashes on both datablocks showing current horizontal separation in nautical miles and vertical separation in feet, and a 3 nm ring is drawn around each target. Applies to VFR and untracked traffic too. Default off. | On STARS datablocks, two Mode C aircraft within 3 nm and 1,000 ft, or predicted to be within 5 seconds, get a flashing red CA with the distance (nm) and altitude difference (ft) between them, and a 3 nm ring. VFR and untracked traffic count too. |
| src/Yaat.Client/Views/Settings/RadarSection.axaml:69; src/Yaat.Client/Views/Settings/SettingsSearchCatalog.cs:195 | Highlight filed-vs-actual aircraft type mismatches | Highlight aircraft whose type is not the one filed |
| src/Yaat.Client/Views/Settings/RadarSection.axaml:71 | When an aircraft is physically a different type than its flight plan files (e.g. an A388 filed as a B744), the radar datablock draws the type token amber. Instructor-only — the student's scope shows the filed type either way. The Aircraft List's 'Filed' column shows the same mismatches regardless; hide it via the column chooser. | The type shows amber, e.g. an A388 filed as a B744. The student's scope shows the filed type either way. The aircraft list's Filed column always shows the difference; right-click a column header to hide it. |
| src/Yaat.Client/Views/Settings/RadarSection.axaml:79; src/Yaat.Client/Views/Settings/SettingsSearchCatalog.cs:196 | Show ATPA cones and in-trail distance on the radar | Show ATPA in-trail distance **OWNER** |
| src/Yaat.Client/Views/Settings/RadarSection.axaml:81 | For an arrival established behind another on the same final, draws the STARS ATPA cone from the trailing aircraft toward its leader, as long as the required in-trail separation, and adds the current in-trail distance to its datablock. Blue while separation is healthy (Monitor), yellow when a loss is predicted (Warning), orange when separation is lost (Alert). An ATPA cone replaces a manual Cone on that track; J-Rings still draw. Default off. | Adds the in-trail distance to an arrival's datablock when it follows another on the same final. This is the start value for a Radar with no saved state; ATPA DIST in its DB menu switches it live. ALERT CONES and MONITOR CONES there switch the cones. **OWNER** |
| src/Yaat.Client/Views/Settings/RadarSection.axaml:92; src/Yaat.Client/Views/Settings/SettingsSearchCatalog.cs:36 | Toolbar Scale | Toolbar scale |
| src/Yaat.Client/Views/Settings/RadarSection.axaml:99; src/Yaat.Client/Views/Settings/SettingsSearchCatalog.cs:198 | ERAM toolbar scale | ERAM Master Toolbar scale |
| src/Yaat.Client/Views/Settings/RadarSection.axaml:104; src/Yaat.Client/Views/Settings/SettingsSearchCatalog.cs:199 | YAAT Scope bar scale | Mixed toolbar scale **OWNER** |
| src/Yaat.Client/Views/Settings/RadarSection.axaml:109 | The size of each Scope bar, 50-300% in 10% steps: the STARS DCB under the STARS profile, the ERAM Master Toolbar under ERAM and the YAAT Scope bar under Mixed. Its menus, submenus and tray, and the SHOW tile of a hidden bar, scale with it; a bar wider than the window scrolls sideways. Changes show at once and are undone by Cancel. Default 100%. | 50 to 300%, in steps of 10. Each profile has its own bar: STARS the DCB, ERAM the Master Toolbar, Mixed a YAAT one. A bar's menus and tray scale with it, and a bar wider than the window scrolls sideways. Changes show at once; Cancel undoes them. **OWNER** |
| src/Yaat.Client/Views/Settings/RadarSection.axaml:118 | Student Scope Sync | Student scope sync |
| src/Yaat.Client/Views/Settings/RadarSection.axaml:122 | Colors each datablock the way the student sees it in STARS: white = owned by the student, green = owned by another controller, yellow = pointed out to the student, cyan = highlighted by the student. Default on. | White: the student's own track. Green: another controller's. Yellow: pointed out to the student. Cyan: highlighted by the student. |
| src/Yaat.Client/Views/Settings/RadarSection.axaml:128; src/Yaat.Client/Views/Settings/SettingsSearchCatalog.cs:201 | Mark limited datablocks with (LDB) / (PDB) | Mark datablocks the student sees as limited or partial (LDB / PDB) |
| src/Yaat.Client/Views/Settings/RadarSection.axaml:130 | Appends (LDB) when the student sees only a limited (unassociated) datablock, and (PDB) when they see a partial datablock owned by another controller, while you keep the full datablock. Default on. | Adds (LDB) when the student sees a limited datablock and (PDB) when they see a partial one, owned by another controller. You keep the full datablock. |
| src/Yaat.Client/Views/Settings/RadarSection.axaml:138 | Orients each datablock's leader line in the direction the student set in STARS. Datablocks you have dragged keep their position; use 'Reset datablock position' in the Display submenu of the aircraft's right-click menu to snap one back. Default off. | Points each leader line the way the student set it in STARS. A datablock you dragged stays put; right-click › Display › Reset datablock position puts it back. |
| src/Yaat.Client/Views/Settings/RadarSection.axaml:149 | Overlays | Overlays (and two more headings: "Speech bubbles" above line 165, "Scrolling" above line 237) **OWNER** |
| src/Yaat.Client/Views/Settings/RadarSection.axaml:151; src/Yaat.Client/Views/Settings/SettingsSearchCatalog.cs:41 | Tint datablock altitude by MVA (red below, amber at) | Color datablock altitude by MVA |
| src/Yaat.Client/Views/Settings/RadarSection.axaml:153 | An airborne IFR aircraft's datablock altitude is drawn red when below the FAA-charted Minimum Vectoring Altitude for its position and amber when within 100 ft of it. No indicator outside charted coverage or for VFR (MSAW-inhibited by default). These defaults seed each scenario by the student's position type; toggle live with the MVA button on the Radar's toolbar. | An airborne IFR aircraft's altitude shows red below the FAA-charted Minimum Vectoring Altitude and amber within 100 ft of it; nothing shows for VFR or outside the charts. Each box is the start state for that student position; the MVA button on the Radar's toolbar switches it live. |
| src/Yaat.Client/Views/Settings/RadarSection.axaml:167 | When enabled, SAY-family verbs (SAY, SALT, SHDG, SPOS, SSPD, SMACH, SEAPP) and RPO pilot transmissions briefly overlay the aircraft on the Radar and Ground views with a transient bubble. Off in solo-training mode (TTS plays the pilot voice instead). A ground aircraft's bubble also appears on the Radar view when no Ground view is currently showing its airport, so prompts aren't missed. | Each SAY command (SAY, SALT, SHDG, SPOS, SSPD, SMACH, SEAPP) and RPO pilot transmission shows for a few seconds beside its aircraft, on the Radar and Ground views. Not in solo training, where the pilot voice speaks instead. |
| src/Yaat.Client/Views/Settings/RadarSection.axaml:174; src/Yaat.Client/Views/Settings/SettingsSearchCatalog.cs:208 | Keep bubbles on screen until clicked to dismiss | Keep bubbles until clicked |
| src/Yaat.Client/Views/Settings/RadarSection.axaml:176 | When enabled, bubbles ignore the duration timer and stay on screen until you click them on the Radar or Ground view to acknowledge and dismiss them. Applies to both green SAY/pilot bubbles and amber WARN bubbles. | Applies to the green SAY and pilot bubbles and the amber warning bubbles. |
| src/Yaat.Client/Views/Settings/RadarSection.axaml:183; src/Yaat.Client/Views/Settings/SettingsSearchCatalog.cs:209 | Duration multiplier: | Bubble duration (×) |
| src/Yaat.Client/Views/Settings/RadarSection.axaml:194 | Scales how long a bubble stays on screen. Bubble length is derived from the message length (about 4–12 s); 1.00 leaves it unchanged, higher values keep bubbles up proportionally longer. | At 1.00 a bubble stays about 4 to 12 seconds, by the length of its message. 2.00 doubles that. |
| src/Yaat.Client/Views/Settings/RadarSection.axaml:200; src/Yaat.Client/Views/Settings/SettingsSearchCatalog.cs:210 | Also show WARN messages as speech bubbles (amber) | Also show warnings (WRN) as bubbles, in amber |
| src/Yaat.Client/Views/Settings/RadarSection.axaml:202 | When enabled, warning-channel messages (e.g. a cleared command queue or a vector off procedure without an altitude) also overlay the aircraft as an amber bubble, distinct from green pilot/SAY bubbles. Shown in solo-training mode too. | E.g. a cleared command queue, or a vector off a procedure with no altitude. Shown in solo training too. |
| src/Yaat.Client/Views/Settings/RadarSection.axaml:209; src/Yaat.Client/Views/Settings/SettingsSearchCatalog.cs:211 | Always show ground aircraft bubbles on the Radar view | Always show ground aircraft's bubbles on the Radar |
| src/Yaat.Client/Views/Settings/RadarSection.axaml:214 | By default a ground aircraft's bubble appears on the Radar view only when no Ground view is showing its airport. Enable this to always show ground aircraft bubbles on the Radar view, even when a Ground view for that airport is open and in focus. | Off, the Radar shows them only while no Ground view is showing that airport. |
| src/Yaat.Client/Views/Settings/RadarSection.axaml:221; src/Yaat.Client/Views/Settings/SettingsSearchCatalog.cs:212 | Instructor TPA cone half-angle (°): | (remove the row, or make the setting work; then "TPA cone half-angle (°)") **OWNER** |
| src/Yaat.Client/Views/Settings/RadarSection.axaml:232 | Width of the instructor J-Ring/Cone overlay's cone, drawn on your radar to emulate the STARS TPA cone (CONE / *P). CRC draws a razor-thin 2° cone along the aircraft's track; raise this to make the wedge easier to read on your scope. The J-Ring is unaffected, and the overlay is never shown on the student's CRC. Default 2°. | (remove with its row; if it stays: "CRC draws the TPA cone 2° to each side of the aircraft's track, which is hard to read. A larger angle widens it on your radar only.") **OWNER** |
| src/Yaat.Client/Views/Settings/RadarSection.axaml:237; src/Yaat.Client/Views/Settings/SettingsSearchCatalog.cs:213 | Scroll / zoom sensitivity: | Scroll sensitivity |
| src/Yaat.Client/Views/Settings/RadarSection.axaml:251 | Scales how fast the mouse wheel or trackpad scrolls when zooming the Radar and Ground views (and stepping the Radar toolbar's spinners). 100% keeps the current speed; lower values slow scrolling, which tames a too-fast Mac trackpad. Default 100%. | How fast the mouse wheel or trackpad zooms the Radar and Ground views and steps the numbers on the Radar's toolbar. Lower it if a Mac trackpad zooms too fast. |
| src/Yaat.Client/Views/Settings/RadarSection.axaml:261 | Radar View | Aircraft colors **OWNER** |
| src/Yaat.Client/Views/Settings/RadarSection.axaml:266; src/Yaat.Client/Views/Settings/SettingsSearchCatalog.cs:215, 217, 219 | Tint Color: | Tint color |
| src/Yaat.Client/Views/Settings/RadarSection.axaml:286; src/Yaat.Client/Views/Settings/SettingsSearchCatalog.cs:215, 217, 219 | Tint Color: | Tint color |
| src/Yaat.Client/Views/Settings/RadarSection.axaml:306; src/Yaat.Client/Views/Settings/SettingsSearchCatalog.cs:215, 217, 219 | Tint Color: | Tint color |
| src/Yaat.Client/Views/Settings/RadarSection.axaml:275 | Color for targets and datablocks of aircraft assigned to you. Default: green. | (delete) |
| src/Yaat.Client/Views/Settings/RadarSection.axaml:295 | Color for aircraft no RPO is assigned to. Default: gray. | (delete) |
| src/Yaat.Client/Views/Settings/RadarSection.axaml:315 | Color for aircraft assigned to an RPO who is not you. Default: orange. | (delete) |
| src/Yaat.Client/Views/Settings/RadarSection.axaml:333 | Color for the currently selected aircraft's symbol and datablock. Default: white. | (delete) |
| src/Yaat.Client/Views/Settings/RadarSection.axaml:303; src/Yaat.Client/Views/Settings/SettingsSearchCatalog.cs:218, 219 | Assigned to other RPOs | Tint aircraft assigned to other RPOs |
| src/Yaat.Client/Views/Settings/RadarSection.axaml:324; src/Yaat.Client/Views/Settings/SettingsSearchCatalog.cs:220 | Selected Aircraft Color: | Selected aircraft color |
| src/Yaat.Client/Views/Settings/ScenarioDefaultsSection.axaml:11 | Defaults for new rooms, applied when a scenario loads. The room's live values are in the session flyout (the gear in the command bar). | Defaults for new rooms, applied when a scenario loads. To change the room you are in, open Session settings (the gear in the command bar). **OWNER** |
| src/Yaat.Client/Views/Settings/ScenarioDefaultsSection.axaml:22 | Aircraft make their own pilot transmissions and typed natural-language ATC commands can be mapped to YAAT commands after normal parsing fails. | Aircraft make their own pilot transmissions, and you can type clearances in plain words: a line that is not a YAAT command is tried as natural language. |
| src/Yaat.Client/Views/Settings/ScenarioDefaultsSection.axaml:30; src/Yaat.Client/Views/Settings/SettingsSearchCatalog.cs:155 | Pilot go-around probability (default) | Pilot go-around probability |
| src/Yaat.Client/Views/Settings/ScenarioDefaultsSection.axaml:32 | Per-approach chance that AI aircraft in solo training spontaneously go around on final. The default for new rooms, used for a scenario with no saved value of its own; the room's live value is in the session flyout. | The chance, on each approach in solo training, that a pilot goes around for no reason. A scenario with a saved value of its own keeps that value. |
| src/Yaat.Client/Views/Settings/ScenarioDefaultsSection.axaml:56; src/Yaat.Client/Views/Settings/SettingsSearchCatalog.cs:156, 157, 158, 159 | Solo training | Solo pacing and advisories |
| src/Yaat.Client/Views/Settings/ScenarioDefaultsSection.axaml:58 | How often parked aircraft call up for taxi, how fast arrival generators spawn traffic, and how traffic advisories are pre-filled and checked, in solo training. Defaults for new rooms; the scenario setup dialog starts from them, and the room's live values are in the session flyout. | For solo training only; the scenario setup dialog starts from these. Live advisory check grades the student's traffic advisory as they type it. |
| src/Yaat.Client/Views/Settings/ScenarioDefaultsSection.axaml:64; src/Yaat.Client/Views/Settings/SettingsSearchCatalog.cs:156 | Parking call-up interval: | Parking call-up interval |
| src/Yaat.Client/Views/Settings/ScenarioDefaultsSection.axaml:82; src/Yaat.Client/Views/Settings/SettingsSearchCatalog.cs:157 | Arrival generator rate: | Arrival generator rate |
| src/Yaat.Client/Views/Settings/ScenarioDefaultsSection.axaml:113; src/Yaat.Client/Views/Settings/SettingsSearchCatalog.cs:161 | Delay (seconds): | Delay (seconds) |
| src/Yaat.Client/Views/Settings/ScenarioDefaultsSection.axaml:116 | Handoffs are automatically accepted after this delay. Set to 0 for immediate acceptance. | 0 accepts at once. |
| src/Yaat.Client/Views/Settings/ScenarioDefaultsSection.axaml:124; src/Yaat.Client/Views/Settings/SettingsSearchCatalog.cs:37 | Command run delay (seconds): | Command run delay (seconds) |
| src/Yaat.Client/Views/Settings/ScenarioDefaultsSection.axaml:132 | Simulates pilot reaction / FMC setup time: commands take effect after a random delay in this range (set both equal for a fixed delay). A few seconds (e.g. 3-8) is realistic. Frequency changes are never delayed. Set max to 0 to disable. | Pilot reaction and FMC time: each command waits a random time in this range; 3 to 8 seconds is realistic. Set both the same for a fixed delay, or Max to 0 for none. Frequency changes never wait. |
| src/Yaat.Client/Views/Settings/ScenarioDefaultsSection.axaml:139; src/Yaat.Client/Views/Settings/SettingsSearchCatalog.cs:164 | Default Auto-Delete: | Auto-delete |
| src/Yaat.Client/Views/Settings/ScenarioDefaultsSection.axaml:147 | Your default preference, applied when you load a scenario. Other RPOs can change the active setting via the session dropdown in the command bar. | Applies to scenarios you load. Any RPO can change it for the room in Session settings. **OWNER** |
| src/Yaat.Client/Views/Settings/ScenarioDefaultsSection.axaml:168 | When enabled, DCT to a fix not in the aircraft's route or expected approach is rejected. Use DCTF to override. Requires issuing EAPP (Expect Approach) to program approach fixes. | Rejects DCT to a fix outside the aircraft's route or expected approach; DCTF overrides. Issue EAPP first to add an approach's fixes. |
| src/Yaat.Client/Views/Settings/ScenarioDefaultsSection.axaml:179 | Simulation Shortcuts | Automatic behavior **OWNER** |
| src/Yaat.Client/Views/Settings/ScenarioDefaultsSection.axaml:183 | Aircraft on final approach are automatically cleared to land without requiring a CLAND command. Configure per position type. | Aircraft on final are cleared to land without a CLAND. Set for each student position. |
| src/Yaat.Client/Views/Settings/ScenarioDefaultsSection.axaml:213; src/Yaat.Client/Views/Settings/SettingsSearchCatalog.cs:172 | Auto pull-up to hold short of parallel runway after landing | Taxi up to the parallel runway after landing **OWNER** |
| src/Yaat.Client/Views/Settings/ScenarioDefaultsSection.axaml:215 | After exiting the landing runway, aircraft automatically pull up to the parallel runway hold-short without a TAXI command. On by default. | After leaving the landing runway, aircraft taxi to the parallel runway's hold-short without a TAXI command. |
| src/Yaat.Client/Views/Settings/ScenarioDefaultsSection.axaml:225 | The reasons simulated pilots go around on their own, a simulated tower's arrivals included. All on by default. An arrival with no landing clearance always goes around, and the solo pilot go-around probability is its own setting. | Each box is a reason simulated pilots go around on their own, a simulated tower's arrivals included. An arrival with no landing clearance always goes around, and the solo pilot go-around probability is separate. |
| src/Yaat.Client/Views/Settings/ScenarioDefaultsSection.axaml:233 | Arrivals about 30 seconds from the threshold go around when another aircraft is on their runway, unless it has landed or departed far enough down the runway (7110.65 3-10-3); a follower too late on base to turn out behind a lead still landing goes around. | An arrival about 30 seconds from the threshold goes around when another aircraft is on its runway, unless that one has landed or departed far enough down it (7110.65 3-10-3). So does a follower too late on base to turn out behind a lead still landing. |
| src/Yaat.Client/Views/Settings/ScenarioDefaultsSection.axaml:241 | A follower that cannot keep its spacing behind the traffic it follows goes around on final, on base or late on base ("unable to maintain separation"), and one on a visual approach goes around when it loses sight of that traffic close in (about 1,000 ft above the field or lower) without the field in sight. Off, a follower that cannot keep spacing may still report "unable to maintain separation" and drop the follow. | A follower on final or base goes around when it cannot keep its spacing, or, on a visual approach below about 1,000 ft, when it loses sight of its traffic without the field in sight. Off, it may still report "unable to maintain separation" and drop the follow. |
| src/Yaat.Client/Views/Settings/ScenarioDefaultsSection.axaml:249 | Arrivals go around for an unstable approach, for being too high at the missed approach point, for not being lined up with the runway, or on a visual approach when the pilot loses sight of the field close in (about 1,000 ft or lower). Off, an unstable, high or misaligned arrival lands anyway, which can mean a long or off-centre landing. | An arrival goes around when it is unstable, too high at the missed approach point, not lined up, or, close in on a visual (below about 1,000 ft), has lost sight of the field. Off, an unstable, high or misaligned one lands anyway, perhaps long or off center. |
| src/Yaat.Client/Views/Settings/ScenarioDefaultsSection.axaml:259 | Scenario presets move flight strips between bays as scripted. Off, those moves are skipped so you push the strips by hand; strips still print and annotations still apply. On by default. | Scenario presets move flight strips between bays as scripted. Off, those moves are skipped so you push the strips by hand; strips still print and annotations still apply. |
| src/Yaat.Client/Views/Settings/ScenarioDefaultsSection.axaml:267; src/Yaat.Client/Views/Settings/SettingsSearchCatalog.cs:177 | Auto rejected takeoff when the runway is blocked ahead | Reject takeoffs when the runway is blocked ahead **OWNER** |
| src/Yaat.Client/Views/Settings/ScenarioDefaultsSection.axaml:269 | A departure on its takeoff roll aborts on its own when another aircraft blocks the runway ahead: always at low speed, at high speed only when the blocker cannot be safely overflown. It brakes to a stop and holds in position awaiting instructions. On by default. | A departure on its takeoff roll stops when another aircraft blocks the runway: always at low speed, at high speed only when it cannot safely fly over it. It then holds in position for instructions. |
| src/Yaat.Client/Views/Settings/ScenarioDefaultsSection.axaml:277; src/Yaat.Client/Views/Settings/SettingsSearchCatalog.cs:39 | Auto arrival spacing behind traffic on the runway | Space arrivals behind traffic on the runway **OWNER** |
| src/Yaat.Client/Views/Settings/ScenarioDefaultsSection.axaml:279 | The simulated approach controller slows a scenario arrival whose leader will still be on the runway when it reaches the threshold; inside 10 nm with you on Ground, the simulated tower assigns final approach speed instead. Applies when you work Ground or Tower; a student on Approach or Center is the approach controller. Both on by default. | The simulated approach controller slows an arrival whose leader would still be on the runway when it reaches the threshold; inside 10 nm, with you on Ground, the simulated tower assigns final approach speed instead. Works only while you work Ground or Tower. |
| src/Yaat.Client/Views/Settings/ScenarioDefaultsSection.axaml:291; src/Yaat.Client/Views/Settings/SettingsSearchCatalog.cs:180 | VFR commands for IFR aircraft: | VFR commands for IFR aircraft |
| src/Yaat.Client/Views/Settings/ScenarioDefaultsSection.axaml:299 | Which VFR-only commands (pattern entry and maneuvers, touch-and-go, low approach, cleared for the option, FOLLOW, VFR holds, CM A/B, and the pattern CTO modifiers) you can give an IFR aircraft without issuing CIFR first. The aircraft stays IFR either way. Defaults to EF only, so an IFR arrival on a visual can be moved to another runway. | The VFR-only commands an IFR aircraft takes without CIFR first: pattern entry and maneuvers, touch-and-go, low approach, the option, FOLLOW, VFR holds, CM A/B and the pattern CTO modifiers. It stays IFR. EF alone lets you move an IFR arrival on a visual to another runway. |
| src/Yaat.Client/Views/Settings/ScenarioDefaultsSection.axaml:306; src/Yaat.Client/Views/Settings/SettingsSearchCatalog.cs:181 | Show sim-initiated pilot transmissions as pilot speech (RPO mode) | Show automatic pilot reports as pilot speech (RPO mode) |
| src/Yaat.Client/Views/Settings/ScenarioDefaultsSection.axaml:308 | Renders auto-generated pilot reports (traffic in sight, holding short, going around, midfield/short-final reminders, etc.) as green pilot speech: the terminal and speech bubble show the pilot's written line (e.g. "holding short runway 28R."). Default off — preserves the orange Warning text. | Reports pilots make on their own (traffic in sight, holding short, going around, midfield and short-final reminders) show in green in their own words, e.g. "holding short runway 28R", in the terminal and the speech bubble. Off, they show as orange warnings. |
| src/Yaat.Client/Views/Settings/ScenarioDefaultsSection.axaml:319 | Room only: set in the session flyout | Set in the room, not here **OWNER** |
| src/Yaat.Client/Views/Settings/ScenarioDefaultsSection.axaml:321 | These have no default here: they belong to the room, and any RPO in it changes them from the command bar. | These have no default: any RPO in the room changes them from the command bar. |
| src/Yaat.Client/Views/Settings/ScenarioEditorSection.axaml:23 | Before a save, an import, a merge or a delete replaces a working copy, its old text (and the scenario sidecar kept beside it, when there is one) is kept in the scenarios folder under _backups, by ARTCC and scenario id. Only the newest this many are kept per scenario; 0 keeps none. A lower count removes the extra backups at that scenario's next backup. | YAAT keeps a working copy's old text, and any scenario sidecar beside it, before a save, import, merge or delete replaces it. Backups are in the scenarios folder under _backups, by ARTCC and scenario id. 0 keeps none; a lower number removes the extra ones at that scenario's next backup. |
| src/Yaat.Client/Views/Settings/ScenarioEditorSection.axaml:44 | The width of each rate-per-interval bucket in the Scenario Metrics window, from 1 to 120 minutes. | How many minutes each rate in the Scenario Metrics window covers, 1 to 120. |
| src/Yaat.Client/Views/Settings/ScenarioEditorSection.axaml:53; src/Yaat.Client/Views/Settings/SettingsSearchCatalog.cs:89 | N-number finder radius (NM) | N-number finder radius (nm) |
| src/Yaat.Client/Views/Settings/ScenarioEditorSection.axaml:75; src/Yaat.Client/Views/Settings/SettingsSearchCatalog.cs:91 | N-number finder hides helicopters | Hide helicopters in the N-number finder |
| src/Yaat.Client/Views/Settings/ScenarioEditorSection.axaml:87; src/Yaat.Client/Views/Settings/SettingsSearchCatalog.cs:86 | Reset hidden metric cards | Show hidden metric cards |
| src/Yaat.Client/Views/Settings/ScenarioEditorSection.axaml:89 | Shows every card again in the Scenario Metrics window, whose Categories dialog hides the cards chosen there. | Shows every card again that was hidden in the Scenario Metrics window's Categories dialog. |
| src/Yaat.Client/Views/Settings/ServerAdminSection.axaml:12; src/Yaat.Client/Views/Settings/SettingsSearchCatalog.cs:396 | Server Admin Mode | Server admin mode |
| src/Yaat.Client/Views/Settings/ServerAdminSection.axaml:14; src/Yaat.Client/Views/Settings/SettingsSearchCatalog.cs:397 | Admin Password: | Admin password |
| src/Yaat.Client/Views/Settings/ServerAdminSection.axaml:27 | Admin mode allows you to see all scenarios running on the server, filter the aircraft list by scenario, and manage aircraft across all scenarios. | See and manage every scenario running on the server, and filter the aircraft list by scenario. |
| src/Yaat.Client/Views/Settings/SpeechSection.axaml:45; src/Yaat.Client/Views/Settings/SettingsSearchCatalog.cs:345 | Speech-to-text (STT) | Speech recognition (push-to-talk) **OWNER** |
| src/Yaat.Client/Views/Settings/SpeechSection.axaml:49; src/Yaat.Client/Views/Settings/SettingsSearchCatalog.cs:346 | Auto-focus command input after PTT | Focus the command input after push-to-talk |
| src/Yaat.Client/Views/Settings/SpeechSection.axaml:51 | When PTT/STT produces a transcript, focus the command input box so you can press Enter to send without mousing for it. | Puts the cursor in the command input once your speech is recognized, so Enter sends it. |
| src/Yaat.Client/Views/Settings/SpeechSection.axaml:75 | ✓ downloaded | ✓ Downloaded |
| src/Yaat.Client/Views/Settings/SpeechSection.axaml:179; src/Yaat.Client/Views/Settings/SettingsSearchCatalog.cs:351 | View licence | View license |
| src/Yaat.Client/Views/Settings/SpeechSection.axaml:185 | Takes effect at once; Cancel doesn't undo it. | Downloading and deleting on this page take effect at once; Cancel does not undo them. (once, under the page title) |
| src/Yaat.Client/Views/Settings/SpeechSection.axaml:335 | Takes effect at once; Cancel doesn't undo it. | (delete; said once at the top) |
| src/Yaat.Client/Views/Settings/SpeechSection.axaml:394 | Takes effect at once; Cancel doesn't undo it. | (delete; said once at the top) |
| src/Yaat.Client/Views/Settings/SpeechSection.axaml:464 | Takes effect at once; Cancel doesn't undo it. | (delete; said once at the top) |
| src/Yaat.Client/Views/Settings/SpeechSection.axaml:523 | Takes effect at once; Cancel doesn't undo it. | (delete; said once at the top) |
| src/Yaat.Client/Views/Settings/SpeechSection.axaml:619 | Takes effect at once; Cancel doesn't undo it. | (delete; said once at the top) |
| src/Yaat.Client/Views/Settings/SpeechSection.axaml:700 | Takes effect at once; Cancel doesn't undo it. | (delete; said once at the top) |
| src/Yaat.Client/Views/Settings/SpeechSection.axaml:303; src/Yaat.Client/Views/Settings/SettingsSearchCatalog.cs:342 | GPU runtime | Speech recognition GPU runtime **OWNER** |
| src/Yaat.Client/Views/Settings/SpeechSection.axaml:325; src/Yaat.Client/Views/Settings/SettingsSearchCatalog.cs:359 | Remove GPU runtime | Delete GPU runtime |
| src/Yaat.Client/Views/Settings/SpeechSection.axaml:344; src/Yaat.Client/Views/Settings/SettingsSearchCatalog.cs:52 | Whisper Model (speech-to-text) | Whisper model |
| src/Yaat.Client/Views/Settings/SpeechSection.axaml:353 | ✓ cached | ✓ Downloaded |
| src/Yaat.Client/Views/Settings/SpeechSection.axaml:423 | ✓ cached | ✓ Downloaded |
| src/Yaat.Client/Views/Settings/SpeechSection.axaml:370; src/Yaat.Client/Views/Settings/SettingsSearchCatalog.cs:361, 364 | Download now | Download |
| src/Yaat.Client/Views/Settings/SpeechSection.axaml:440; src/Yaat.Client/Views/Settings/SettingsSearchCatalog.cs:361, 364 | Download now | Download |
| src/Yaat.Client/Views/Settings/SpeechSection.axaml:375; src/Yaat.Client/Views/Settings/SettingsSearchCatalog.cs:362, 365, 384 | Delete cached | Delete |
| src/Yaat.Client/Views/Settings/SpeechSection.axaml:445; src/Yaat.Client/Views/Settings/SettingsSearchCatalog.cs:362, 365, 384 | Delete cached | Delete |
| src/Yaat.Client/Views/Settings/SpeechSection.axaml:400 | Pre-downloading here avoids the multi-second stall on your first PTT press. LM-Kit caches models under %LOCALAPPDATA%/LM-Kit/Models/ and reuses them across runs. | Download now so that your first push-to-talk press doesn't wait. Models are kept in %LOCALAPPDATA%/LM-Kit/Models/. |
| src/Yaat.Client/Views/Settings/SpeechSection.axaml:408; src/Yaat.Client/Views/Settings/SettingsSearchCatalog.cs:53 | LLM Model (command interpretation) | Language model (turns speech into commands) **OWNER** |
| src/Yaat.Client/Views/Settings/SpeechSection.axaml:471 | Or use a custom GGUF: | Or use your own GGUF model file |
| src/Yaat.Client/Views/Settings/SpeechSection.axaml:476; src/Yaat.Client/Views/Settings/SettingsSearchCatalog.cs:258, 312, 366 | Browse... | Browse… |
| src/Yaat.Client/Views/Settings/SpeechSection.axaml:487; src/Yaat.Client/Views/Settings/SettingsSearchCatalog.cs:54 | Acceleration | Language model GPU **OWNER** |
| src/Yaat.Client/Views/Settings/SpeechSection.axaml:491 | Vulkan and CPU backends ship with the application. NVIDIA CUDA 13 is a separate download (~534 MB compressed, ~700 MB on disk) because bundling it into the installer doubled its size. | Vulkan and CPU support is built in. NVIDIA CUDA 13 is a separate download (~534 MB, ~700 MB on disk), for LM-Kit models only. |
| src/Yaat.Client/Views/Settings/SpeechSection.axaml:516; src/Yaat.Client/Views/Settings/SettingsSearchCatalog.cs:369 | Uninstall CUDA | Delete CUDA 13 runtime |
| src/Yaat.Client/Views/Settings/SpeechSection.axaml:531; src/Yaat.Client/Views/Settings/SettingsSearchCatalog.cs:370 | LLM GPU layers: | Language model GPU layers **OWNER** |
| src/Yaat.Client/Views/Settings/SpeechSection.axaml:534 | (-1 = auto, 0 = CPU only, N = offload N layers) | (-1 = automatic, 0 = CPU only, N = N layers on the GPU) |
| src/Yaat.Client/Views/Settings/SpeechSection.axaml:542; src/Yaat.Client/Views/Settings/SettingsSearchCatalog.cs:371 | Push-to-Talk | Push-to-talk |
| src/Yaat.Client/Views/Settings/SpeechSection.axaml:544; src/Yaat.Client/Views/Settings/SettingsSearchCatalog.cs:371 | PTT key: | Push-to-talk key |
| src/Yaat.Client/Views/Settings/SpeechSection.axaml:568 | Hold this key to record speech. Default: Right Ctrl. | Hold this key while you talk. |
| src/Yaat.Client/Views/Settings/SpeechSection.axaml:588; src/Yaat.Client/Views/Settings/SettingsSearchCatalog.cs:374 | Save my push-to-talk samples locally for review | Save my push-to-talk recordings on this computer |
| src/Yaat.Client/Views/Settings/SpeechSection.axaml:596 | When on, every PTT recording + pipeline trace is saved locally. Review samples in the Speech Debug window and export the ones you want the devs to see, then attach them to a GitHub issue. | Review them in the Speech Recognition Debug window, export the ones you want the developers to see, and attach them to a GitHub issue. |
| src/Yaat.Client/Views/Settings/SpeechSection.axaml:602 | Saved per session: audio recording, transcript at each pipeline stage, and active scenario context (callsigns, fixes, runways). | Each recording is saved with its transcript at every step and the scenario context (callsigns, fixes, runways). |
| src/Yaat.Client/Views/Settings/SpeechSection.axaml:605; src/Yaat.Client/Views/Settings/SettingsSearchCatalog.cs:375 | Max retained audio: | Keep up to |
| src/Yaat.Client/Views/Settings/SpeechSection.axaml:608 | MB (oldest samples drop when full) | MB; the oldest are deleted when it is full |
| src/Yaat.Client/Views/Settings/SpeechSection.axaml:615; src/Yaat.Client/Views/Settings/SettingsSearchCatalog.cs:376 | Open samples folder | Open recordings folder |
| src/Yaat.Client/Views/Settings/SpeechSection.axaml:616; src/Yaat.Client/Views/Settings/SettingsSearchCatalog.cs:377 | Delete all saved samples | Delete all saved recordings |
| src/Yaat.Client/Views/Settings/SpeechSection.axaml:630; src/Yaat.Client/Views/Settings/SettingsSearchCatalog.cs:378 | Text-to-speech (TTS) | Pilot voice **OWNER** |
| src/Yaat.Client/Views/Settings/SpeechSection.axaml:636 | Speaks typed solo-training pilot transmissions with the local Piper voice pack. Off by default. | Speaks pilot transmissions in solo training with the Piper voice pack, on this computer. |
| src/Yaat.Client/Views/Settings/SpeechSection.axaml:642; src/Yaat.Client/Views/Settings/SettingsSearchCatalog.cs:379 | Volume: | Volume |
| src/Yaat.Client/Views/Settings/SpeechSection.axaml:652; src/Yaat.Client/Views/Settings/SettingsSearchCatalog.cs:380 | Speed: | Speed |
| src/Yaat.Client/Views/Settings/SpeechSection.axaml:693; src/Yaat.Client/Views/Settings/SettingsSearchCatalog.cs:362, 365, 384 | Delete cached | Delete Piper voice pack |
| src/Yaat.Client/Views/Settings/SpeechSection.axaml:706 | The voice pack is shared across app upgrades and stored under YAAT app data. | Kept when YAAT updates. |
| src/Yaat.Client/Views/Settings/TerminalSection.axaml:19; src/Yaat.Client/Views/Settings/SettingsSearchCatalog.cs:47 | Terminal History | Terminal history |
| src/Yaat.Client/Views/Settings/TerminalSection.axaml:37; src/Yaat.Client/Views/Settings/SettingsSearchCatalog.cs:49 | SAY sound: | SAY sound |
| src/Yaat.Client/Views/Settings/TerminalSection.axaml:56; src/Yaat.Client/Views/Settings/SettingsSearchCatalog.cs:50 | WRN sound: | WRN sound |
| src/Yaat.Client/Views/Settings/TerminalSection.axaml:47; src/Yaat.Client/Views/Settings/SettingsSearchCatalog.cs:279, 286 | Choose file... | Choose file… |
| src/Yaat.Client/Views/Settings/TerminalSection.axaml:66; src/Yaat.Client/Views/Settings/SettingsSearchCatalog.cs:279, 286 | Choose file... | Choose file… |
| src/Yaat.Client/Views/Settings/TerminalSection.axaml:54; src/Yaat.Client/Views/Settings/SettingsSearchCatalog.cs:280 | Play a sound for WRN | Play a sound for warnings (WRN) |
| src/Yaat.Client/Views/Settings/TerminalSection.axaml:73; src/Yaat.Client/Views/Settings/SettingsSearchCatalog.cs:290 | Cue volume: | Sound volume |
| src/Yaat.Client/Views/Settings/TerminalSection.axaml:45 | Play | (delete) |
| src/Yaat.Client/Views/Settings/TerminalSection.axaml:64 | Play | (delete) |
| src/Yaat.Client/Views/Settings/TerminalSection.axaml:83 | SAY sounds only when the transmission is not spoken aloud. | The SAY sound plays only when the transmission is not spoken aloud. |
| src/Yaat.Client/Views/Settings/TerminalSection.axaml:92; src/Yaat.Client/Views/Settings/SettingsSearchCatalog.cs:46 | Terminal Channels | Terminal colors **OWNER** |
| src/Yaat.Client/Views/Settings/TerminalSection.axaml:95; src/Yaat.Client/Views/Settings/SettingsSearchCatalog.cs:291 | Command: | Command |
| src/Yaat.Client/Views/Settings/TerminalSection.axaml:104; src/Yaat.Client/Views/Settings/SettingsSearchCatalog.cs:292 | Response: | Response |
| src/Yaat.Client/Views/Settings/TerminalSection.axaml:113; src/Yaat.Client/Views/Settings/SettingsSearchCatalog.cs:293 | System: | System |
| src/Yaat.Client/Views/Settings/TerminalSection.axaml:122; src/Yaat.Client/Views/Settings/SettingsSearchCatalog.cs:294 | SAY (controller): | SAY (controller) |
| src/Yaat.Client/Views/Settings/TerminalSection.axaml:140; src/Yaat.Client/Views/Settings/SettingsSearchCatalog.cs:296 | Warning: | Warning (WRN) |
| src/Yaat.Client/Views/Settings/TerminalSection.axaml:149; src/Yaat.Client/Views/Settings/SettingsSearchCatalog.cs:297 | Error: | Error |
| src/Yaat.Client/Views/Settings/TerminalSection.axaml:158; src/Yaat.Client/Views/Settings/SettingsSearchCatalog.cs:298 | Chat: | Chat |
| src/Yaat.Client/Views/Settings/TerminalSection.axaml:167; src/Yaat.Client/Views/Settings/SettingsSearchCatalog.cs:299 | vTDLS (PDC): | vTDLS (PDC) |
| src/Yaat.Client/Views/Settings/TerminalSection.axaml:176; src/Yaat.Client/Views/Settings/SettingsSearchCatalog.cs:300 | Flight strips: | Flight strips |
| src/Yaat.Client/Views/Settings/TerminalSection.axaml:131; src/Yaat.Client/Views/Settings/SettingsSearchCatalog.cs:295 | Pilot Speech: | Pilot speech |
| src/Yaat.Client/Views/Settings/TerminalSection.axaml:185 | Foreground colors per terminal channel. Pilot Speech is sim-initiated transmissions in RPO mode; SAY is controller-issued SAY-class verbs; vTDLS is the ACARS-style PDC delivery line; Flight strips is strip-command echoes and feedback. Applied settings take effect in the live terminal immediately. | SAY: what you send with a SAY command. Pilot speech: reports pilots make on their own in RPO mode. vTDLS: PDC deliveries. Flight strips: strip commands and their results. |
| src/Yaat.Client/ViewModels/SettingsViewModel.cs:137 | {Name} key: | {Name} |
| src/Yaat.Client/ViewModels/SettingsViewModel.cs:146 | Press a key combo... | Press the new key… |
| src/Yaat.Client/ViewModels/SettingsViewModel.cs:726 | No CRC installation detected — aliases are unavailable | CRC was not found, so aliases are off. Use Browse to pick the folder with your alias files. |
| src/Yaat.Client/ViewModels/SettingsViewModel.cs:738 | No folder chosen. The Airport Editor's Write sidecar writes airport sidecars into a YAAT source checkout (a clone of the yaat repository). | No folder chosen. |
| src/Yaat.Client/ViewModels/SettingsViewModel.cs:916 | Use Scenario Setting | Use the scenario's setting |
| src/Yaat.Client/ViewModels/SettingsViewModel.cs:916 | On Landing | On landing |
| src/Yaat.Client/ViewModels/SettingsViewModel.cs:916 | On Parking | On parking |
| src/Yaat.Client/ViewModels/SettingsViewModel.cs:936 | Never — require CIFR first | None: issue CIFR first |
| src/Yaat.Client/ViewModels/SettingsViewModel.cs:1700 | Unrecognized command | No command matches that. Check the verb in the list below. |
| src/Yaat.Client/ViewModels/SettingsViewModel.cs:1794 | Aircraft select | Select aircraft |
| src/Yaat.Client/ViewModels/SettingsViewModel.cs:1795 | Pressing this key in the command input selects the aircraft matching the typed callsign without sending a command. | In the command input, selects the aircraft whose callsign you typed, without sending a command. |
| src/Yaat.Client/ViewModels/SettingsViewModel.cs:1804 | Pressing this key from anywhere in the app puts focus on the command input. | Works from anywhere in the app. |
| src/Yaat.Client/ViewModels/SettingsViewModel.cs:1813 | Pressing this key combo assigns the selected aircraft to yourself (RPO take control). | Assigns the selected aircraft to you. |
| src/Yaat.Client/ViewModels/SettingsViewModel.cs:1821 | Quick bookmark | Add bookmark **OWNER** |
| src/Yaat.Client/ViewModels/SettingsViewModel.cs:1822 | Pressing this key combo drops an unnamed bookmark on the timeline at the current position. | Adds an unnamed bookmark at the current time. |
| src/Yaat.Client/ViewModels/SettingsViewModel.cs:1884 | Favorites bar | Show or hide favorites bar |
| src/Yaat.Client/ViewModels/SettingsViewModel.cs:1885 | Shows or hides the favorites bar, from any YAAT window. | Works from any YAAT window. |
| src/Yaat.Client/ViewModels/SettingsViewModel.cs:1894 | Opens this Settings window, from any YAAT working window. | Works from any YAAT window. |
| src/Yaat.Client/ViewModels/SettingsViewModel.cs:1902 | Radar dialect (STARS Δ / ERAM clear weather) | STARS Δ / ERAM clear weather **OWNER** |
| src/Yaat.Client/ViewModels/SettingsViewModel.cs:1903 | With the Radar focused, pressing this key types the STARS delta on a STARS Radar and the clear-weather marker on an ERAM one.  | While the Radar has the focus, types the delta on a STARS Radar and the clear-weather marker on an ERAM one.  |
| src/Yaat.Client/ViewModels/SettingsViewModel.cs:1904 | Left unset, it is the backtick, or Ctrl+backtick while another key here is the backtick. | Left unset, it is ~, or Ctrl + ~ while another key here is ~. |
| src/Yaat.Client/ViewModels/SettingsViewModel.cs:2131 | (fixed) | (built in, cannot be changed) |
| src/Yaat.Client/ViewModels/SettingsViewModel.cs:2372 | the CUDA backend | the CUDA 13 runtime |
| src/Yaat.Client/ViewModels/SettingsViewModel.cs:2899 |  Running on CPU |  Speech runs on the CPU. |
| src/Yaat.Client/ViewModels/SettingsViewModel.QuickCommands.cs:566 | Quick commands to fix:  | Fix the custom commands in:  |
| src/Yaat.Client/ViewModels/SettingsViewModel.SoundCues.cs:26 | Own file... | Own file… |
| src/Yaat.Client/ViewModels/SttModelCardViewModel.cs:94 | One hypothesis only, so accurate mode is unavailable. Removed in a later release. | One hypothesis only, so it has no Accurate mode. A later release will remove it. |
| src/Yaat.Client/Services/LmKitModelCatalog.cs:143 | Delete did not clear {Path.GetFileName(path)} | Could not delete {Path.GetFileName(path)}. Restart YAAT and try again. |
| src/Yaat.Client/Services/LmKitModelCatalog.cs:151 | Cannot delete: {ex.Message} | Could not delete: {ex.Message} If the model is in use, restart YAAT and try again. |
| src/Yaat.Client/Services/LmKitModelCatalog.cs:156 | Cannot delete: {ex.Message} | Could not delete: {ex.Message} |
| src/Yaat.Client/Services/LmKitModelCatalog.cs:175 | Starting download... | Starting download… |
| src/Yaat.Client/Services/LmKitModelCatalog.cs:201 | Download did not complete | The download stopped before it finished. Try again. |
| src/Yaat.Client/Services/LmKitModelCatalog.cs:416 | ToolsCall | Tools |
| src/Yaat.Client/Services/LmKitModelCatalog.cs:469 | No compatible GPU detected — models will run on CPU. | No compatible GPU found, so models run on the CPU. |
| src/Yaat.Client/Services/ViewSettingsCopyCatalog.cs:62 | Radar view | Radar |
| src/Yaat.Client/Services/ViewSettingsCopyCatalog.cs:217 | HS:{Filter(s.ShowHoldShort)} Pk:{Filter(s.ShowParking)} Sp:{Filter(s.ShowSpot)} | Hold short {Filter(s.ShowHoldShort)} · Parking {Filter(s.ShowParking)} · Spots {Filter(s.ShowSpot)} |
| src/Yaat.Client/Services/ViewSettingsCopyCatalog.cs:332 | {columns} cols, {hidden} hidden | {columns} columns, {hidden} hidden |
| src/Yaat.Client.Core/Services/SettingsImportPlanner.cs:202 | Duplicate rename | Two items have this new name |
| src/Yaat.Client.Core/Services/SettingsImportPlanner.cs:487 | Name is required | Enter a name |
| src/Yaat.Client.Core/Services/SettingsImportPlanner.cs:492 | Invalid macro name | Use letters, digits and _, 30 at most, not starting with a digit |
| src/Yaat.Client.Core/Services/SettingsImportPlanner.cs:497 | Invalid pref set name | Use 1 to 16 letters, digits, _ or - |
| src/Yaat.Client.Core/Services/SettingsImportPlanner.cs:500 | Name already exists | That name is taken |
| src/Yaat.Client.Core/Services/SettingsBundleFile.cs:249 | this version does not know the item type '{listed.ItemType}' | this version of YAAT cannot read '{listed.ItemType}' items |
| src/Yaat.Client.Core/Services/SettingsBundleFile.cs:253 | this version does not know the format '{listed.Format}' | this version of YAAT cannot read the format '{listed.Format}' |
| src/Yaat.Client.Core/Services/SettingsBundleFile.cs:257 | the bundle lists this item type twice; the first entry is imported | it is in the file twice; only the first is imported |
| src/Yaat.Client.Core/Services/SettingsBundleFile.cs:261 | the file '{listed.FileName}' is missing from the bundle | '{listed.FileName}' is missing from the settings file |
| src/Yaat.Client.Core/Services/SettingsBundleItems.cs:129 | layout {i + 1} is empty or has no name or window geometries | layout {i + 1} is empty, or has no name or window positions |
| src/Yaat.Client/Views/SettingsWindow.axaml.cs:624 | Select LLM Model File (GGUF) | Select a language model file (GGUF) |
| src/Yaat.Client/Views/SettingsWindow.axaml.cs:624 | GGUF Models | GGUF models |
| src/Yaat.Client/Views/SettingsWindow.axaml.cs:659 | Select CRC Aliases Folder | Select the CRC aliases folder |
| src/Yaat.Client/Views/Settings/SettingsNavigation.cs:10 | General | App **OWNER** |
