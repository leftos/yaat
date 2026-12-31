# Dialogs, notices, vStrips and vTDLS: a reading of the UI text

## Verdict

Most of this text does its job: the long explanations, the import screen and the solo notes are clear and written for a busy instructor. The weak part is what the app says when something goes wrong or is not possible: raw exception text, six ways to say "it did not work", and grayed buttons that keep their reason to themselves.

Five texts state something the code contradicts, and the browser versions of vStrips and vTDLS, which students open, show the most developer language of all.

## How I read it

- **Whole**: the extract `4-dialogs-strips-notices.md`, all 2,069 rows in 237 files. `count-4.py`, beside this report, drops the rows nobody sees (logs, analyzer attributes, the automation tools, registry parsing, canonical commands) and leaves 1,495 rows in 161 files. All counts are over those, unless a line says "by eye".
- **In source**: every C# row outside those dropped groups with its neighboring lines. In screen order from the .axaml: Connect, the update banner, Rundowns, Active Runways, Apply and Manage Layouts, Live Session, the traffic filters, Load Scenario, Load Weather, Assume Live Traffic, Session Report, both speech windows, the weather editor, the aircraft list and Import / Export.
- **In pictures**: 16 captures from `docs/user-guide/img`. The Session Report, Apply Layout, Live Session and Speech Debug windows have none.
- **Not read**: text that comes from the server or `Yaat.Sim`, the other three areas (searched only for second names), and strings the extraction skips, such as those on a `throw` line. I ran neither the app nor the browser pages.
- **The rules' script** gave 72 findings over the 1,495 rows. I read them all; most say that a sentence in a text block "has a period", which is correct there. Rule 3 found nothing worth fixing.
- **Looked for and not found**: jokes, praise words, tooltips that only repeat a visible label (the vTDLS dropdown tooltips repeat a name, but no label stands there), and missing glossary terms in vStrips, whose words match `docs/crc/vstrips.md`.

## Claims that no longer hold

| Text | What the code says |
|---|---|
| src/Yaat.Client/Views/LoadWeatherWindow.axaml.cs:79 "Set ARTCC ID in Settings first." | It cannot be set there. Settings › General has a line "ARTCC:" that says "Set automatically from your VATSIM/VATUSA profile when you sign in." (src/Yaat.Client/Views/Settings/GeneralSection.axaml:29-31). The ARTCC comes from the sign-in (src/Yaat.Client.Core/ViewModels/ConnectViewModel.cs:194, and the Connect window says so at line 72). |
| src/Yaat.Client.Core/Views/ConnectWindow.axaml:47 "Re-add any missing default servers (YAAT1, Local)…" | The only default server is YAAT1 (src/Yaat.Client.Core/Services/UserPreferences.cs:3586). |
| src/Yaat.Client/Views/SaveLayoutDialog.axaml.cs:59 "…already exists — saving will overwrite it." | True for a save. Manage Layouts opens the same dialog to rename (src/Yaat.Client/Views/ManageLayoutsDialog.axaml.cs:128), and `RenameLayout` refuses a taken name (src/Yaat.Client.Core/Services/UserPreferences.cs:1232-1235). |
| src/Yaat.Client/Views/SpeechDebugWindow.axaml:313 "Enable 'Help improve speech recognition' in Settings to start capturing samples." | That is a heading with two checkboxes under it. The first sends recordings to the developers; the one that only saves them is "Save my push-to-talk samples locally for review" (src/Yaat.Client/Views/Settings/SpeechSection.axaml:578-588). The text steers a user toward sharing. |
| src/Yaat.Client/Views/AboutWindow.axaml:51 "…feeds CRC clients via the standard CRC protocol." | The server does that; CRC connects to the server (README.md:17). |

Two more are true only in part:

- src/Yaat.Client/Views/LoadWeatherWindow.axaml.cs:96 "No weather profiles found." also shows when the download failed, because `GetWeatherProfilesAsync` returns an empty list on any exception (src/Yaat.Client/Services/TrainingDataService.cs:33-36). The fix needs code.
- src/Yaat.Client/Views/LiveSessionWindow.axaml:38 "(up to 24 h back)" is the server's default (yaat-server `SwimOptions.cs:107`), which a server can change.

## Faults, in the order a user meets them

### 1. Failures reported in the program's words

The reader learns that something broke, not what it means or what to do. The browser pages are the worst: a student opens vStrips at the start of a session and reads this in the status line.

- "JoinRoom {roomId} returned null — room may have ended" (tools/Yaat.VStrips.Web/MainView.axaml.cs:620, and vTDLS :562)
- "Auto-join lookup failed: {ex.Message}" (tools/Yaat.VStrips.Web/MainView.axaml.cs:602, and vTDLS :544), and "(same-origin)" for the server's name when the page has no address for it (:556 and :498)
- "server returned no flight-strips config (no scenario loaded?)" (tools/Yaat.VStrips.Web/MainView.axaml.cs:650)
- "Failed to serialize the generator payload" (src/Yaat.Client/ViewModels/ArrivalGeneratorsSaveAs.cs:122)
- "the server's grid did not match its hash" (src/Yaat.Client/Services/WeatherSaveGrid.cs:26)
- "Infinite recursion detected. Possible self-referential alias." (src/Yaat.Client.Core/Services/CrcAliasStore.cs:194)

**How common**: 38 rows in 19 files print the raw exception message. That is right as a last part and wrong as the whole text, as in "Failed: {ex.Message}", which stands in 6 rows (by eye).

**Where from**: lines written one at a time beside the catch block.

**Rewrite**: "Room {roomId} not joined — it may have ended".

### 2. Six wordings for one event

"It did not work" is said as "X failed:", "Could not X", "X could not be Y", "Error Xing", "X error:" and "X refused". Two of them can follow each other in the same status line of the generators window.

- "Apply failed: {result.Message}" and "Apply error: {ex.Message}" (src/Yaat.Client/Views/ArrivalGeneratorsEditorWindow.axaml.cs:55 and :60)
- "Save error: {ex.Message}" (same file :104) beside "Save As failed: " (src/Yaat.Client/ViewModels/ArrivalGeneratorsSaveAs.cs:41)
- "Error dumping flight plan" and "Error sending PDC" (src/Yaat.Client.Tdls/ViewModels/VTdlsViewModel.cs:1016 and :1037)
- "Could not create set \"{dlg.SetName}\"." (src/Yaat.Client/Views/FavoritesEditorWindow.axaml.cs:266), which knows the cause (the name is taken) and keeps it back

**How common**: "failed:" 31 rows in 17 files, "could not" 22 in 13, "error" 7 real of 8 in 4.

**Where from**: no rule. The best wording is already in vStrips: "Ink not sent: the server refused the stroke" (src/Yaat.Client.Strips/ViewModels/VStripsViewModel.cs:1295).

**Rewrite**: "Not applied: {ex.Message}".

### 3. Benchmark failures that stack and do not fit

The row writes "failed: " before a text that has its own lead (src/Yaat.Client/ViewModels/SpeechBenchmarkRowViewModel.cs:98), so a user reads "failed: failed: exit 1" or "failed: bench failed: …".

- "failed: exit {child.ExitCode}" (src/Yaat.Client/Services/Speech/Bench/SttBenchProcess.cs:182)
- "bench failed: {ex.Message}" (src/Yaat.Client/Services/Speech/Bench/SttBenchChild.cs:114)
- "load failed: {ex.Message}" (src/Yaat.Client/Services/Speech/Bench/SttBenchRunner.cs:230)
- "GPU mode asked, but the process's GPU memory rose only {…} MB through model load: the native library is CPU-only or…" (src/Yaat.Client/Services/Speech/GpuMemoryProbe.cs:165-166)

The last one lands, behind "failed: GPU not used: ", in 364 pixels that end in an ellipsis with no tooltip (src/Yaat.Client/Views/SpeechBenchmarkWindow.axaml:147 and :164-173). The cause is the part that is cut.

**How common**: 5 of the texts that reach the row carry their own "failed" (by eye). **Where from**: the "failed: " template.

**Rewrite**: "failed: the benchmark process ended with code {child.ExitCode}".

### 4. Grayed buttons that do not say why

- "Open GitHub Issue" (src/Yaat.Client/Views/FileBugReportDialog.axaml:37) waits for the title and "What happened?". Two fields are optional and only one says so.
- "Export…" (src/Yaat.Client/Views/ImportExportWindow.axaml:35) stands beside "0 items". The sentence that would help, "Tick at least one item to export.", can only show after a click that the grayed button does not take (src/Yaat.Client/ViewModels/ImportExportViewModel.cs:176).
- "Show on Timeline" (src/Yaat.Client/Views/SessionReportWindow.axaml:199) needs a selected row; the hint beside it says "{…} aircraft tracked this session."
- "Edit — parity placeholder; review a sent PDC by selecting it in the PDC list" (src/Yaat.Client.Tdls/Views/VTdls/VTdlsView.axaml:691). The button is always grayed, and Avalonia shows no tooltip on a grayed control unless `ToolTip.ShowOnDisabled` is set. This file does not set it, so nobody sees the hint.

**How common**: 8 in this area (by eye): the four above, the flight plan's Amend, Paste for favorites, Start in the live session window, and "Export selected…" in Speech Debug.

**Where from**: habit. Settings and the authoring windows already use `ShowOnDisabled`.

**Rewrite**: "Edit — not available; to review a sent PDC, select it in the PDC list".

### 5. One thing, several names

| Thing | Names on screen |
|---|---|
| The speech window | "Speech Recognition Debug" (title, src/Yaat.Client/Views/SpeechDebugWindow.axaml:10), "Speech recognition debugger" (heading, :105), "Show speech recognition debugging..." (menu, src/Yaat.Client/Views/MainWindow.axaml:669), "Speech Debug window" (Settings and the user guide) |
| One push-to-talk | "session" (:152, :226), "recording" (:172), "audio sample" (:130), "sample" (:648), "speech sample bundle" (src/Yaat.Client/Views/SpeechDebugWindow.axaml.cs:168) |
| The Radar | "Scope pref sets and state" and five more rows, all in src/Yaat.Client/ViewModels/ImportExportViewModel.cs. `docs/CONTEXT.md`, "Radar", says to avoid Scope in menus |
| A PDC you remove | "PDC" in the tooltip, "flight plan" in the error (src/Yaat.Client.Tdls/Views/VTdls/VTdlsView.axaml:682; src/Yaat.Client.Tdls/ViewModels/VTdlsViewModel.cs:1016) |
| An empty favorite | "blank slot", "blank", "spacer" (src/Yaat.Client/Views/FavoritesBarView.axaml.cs:431, :474, :1218) |
| An overflight | "Overflights" on the tab, "Transits" and "Transit geometry" inside it (src/Yaat.Client/Views/ArrivalGeneratorsEditorWindow.axaml:245, :291, :269) |
| A rewind | "Rewinding to…" and "{who}'s jump" (src/Yaat.Client/ViewModels/RewindOverlayViewModel.cs:294 and :63) |
| Playback | "playback" everywhere else, "the tape" in src/Yaat.Client.Core/Services/ServerConnection.cs:656 |
| vStrips | "vStrips" on the tab, "Flight Strips" as a window, "Strips" in the menu |

I leave the last row alone: vStrips is the product and flight strips are what it shows. The menu's "Strips" belongs to the main window's report.

### 6. One name, two things

- "Edit Aircraft Generators (Live Session)" (src/Yaat.Client/Views/ArrivalGeneratorsEditorWindow.axaml:8). Everywhere else a live session is one fed by real traffic ("Start Live Session"); here it means the room as it runs now.
- "GS @ intercept" and "GS @ FAF" (src/Yaat.Client/Views/SessionReportWindow.axaml:242 and :249) are feet off the glideslope. "GS" in the aircraft list is ground speed (src/Yaat.Client/Views/DataGridView.axaml:203), and the next column in the report is "Speed".
- "Avg Spacing" (:298) is a time in seconds; "Min Sep" beside it (:305) is a distance in NM.
- "Apply Layout" (src/Yaat.Client/Views/ApplyLayoutDialog.axaml:5) also copies another scenario's Ground View settings. `docs/CONTEXT.md` says a layout never holds those. This one needs the owner, since the user guide uses the title.

**How common**: 4, by eye. **Rewrite**: "Off glideslope at intercept (ft)".

### 7. Figures without a unit or a key

A student reads the Session Report once, after the session, and has to guess. Eight of the nine measurement columns in the Approaches tab name no unit: src/Yaat.Client/Views/SessionReportWindow.axaml:228, :235, :242, :249, :256, :263, :298 and :305. The findings column prints a code nobody explains.

- "{total} ({…}S / {…}W / {…}C)" (src/Yaat.Client/Views/SessionReportRows.cs:118)
- "Angle", "Dist", "Sep" (src/Yaat.Client/Views/SessionReportWindow.axaml:228, :235, :263)
- "p50 ms", "WER", "Reference (CI)" (src/Yaat.Client/Views/SpeechBenchmarkWindow.axaml:136, :140, :131)

**Where from**: headers named after the bound property. The weather and generator editors name every unit.

**Rewrite**: "{total}: 1 safety, 1 warning, 1 coaching".

### 8. Developer words in windows meant for users

- "Final canonical command" and "no canonical" (src/Yaat.Client/Views/SpeechDebugWindow.axaml:567 and :504)
- "Capture: OFF — enable in Settings to save samples" (src/Yaat.Client/ViewModels/SpeechDebugViewModel.cs:110)
- "Stitching CUDA runtime…" (src/Yaat.Client/Services/CudaBackendInstaller.cs:293)
- "Accurate needs the n-best native; running Fast" (src/Yaat.Client/Services/Speech/SherpaNativeLoader.cs:110)
- "release (installed via Velopack)" (src/Yaat.Client/Views/AboutWindow.axaml.cs:18)
- "debrief rows appear as aircraft enter the world" (src/Yaat.Client/Views/SessionReportWindow.axaml.cs:109)

Speech Debug may stay technical, since its readers export recordings for the developers, but its lead-in lines are for everyone. **How common**: not counted. **Rewrite**: "No aircraft yet. Each one gets a row when it spawns."

### 9. Buttons that hide what they do

- "Delete settings" (src/Yaat.Client/Views/FavoritesBarView.axaml.cs:1582) empties the button and leaves a blank slot. It sits above "Delete", and neither name tells them apart.
- "Batch" beside "Blank" (:488 and :474) adds several blanks.
- "Toggle", and "Last" across from "Top" (src/Yaat.Client/Views/ColumnChooserWindow.axaml:35, :34, :31)
- Yes and No under a question: src/Yaat.Client/Views/FavoritesEditorWindow.axaml.cs:348 and :516, src/Yaat.Client/Views/ManageLayoutsDialog.axaml.cs:155, src/Yaat.Client/Views/NotesWindow.axaml.cs:197, src/Yaat.Client/Services/CrcInstallPrompt.cs:45 and :51

**How common**: 5 Yes/No dialogs in this area. The speech benchmark does it well: "Cancel the run?" with "Cancel the run" and "Keep running" (src/Yaat.Client/Views/SpeechBenchmarkWindow.axaml:62-65).

**Rewrite**: "Delete set" and "Cancel".

### 10. Headers cut off by their column

In the capture `weather-editor.png` five of the six wind headers are cut: "Dir (°", "Speed", "Gusts (", "±Var" and "V". The units are lost, which is what the headers were written for (src/Yaat.Client/Views/WeatherEditorControl.axaml:37-41). The words are right and the widths are too small.

The Session Report's "GS @ intercept" at 110 pixels may do the same; there is no picture to check.

### 11. Two styles for case, ellipsis and paths

- **Case**: among YAAT's own buttons and menu items of two or more words, 22 use title case and 16 sentence case, leaving out those copied from vStrips and vTDLS. The favorites editor has "Move Up" beside "Duplicate set..." (src/Yaat.Client/Views/FavoritesEditorWindow.axaml:27 and :18). Window titles are title case in 24 of 26.
- **Ellipsis**: 33 rows use "...", 37 use "…". The generators window's button says "Save As..." and the dialog it opens "Save Scenario As…" (src/Yaat.Client/Views/ArrivalGeneratorsEditorWindow.axaml:26; .axaml.cs:77).
- **Paths**: "Settings > Speech" in 5 rows, "Settings → Speech" in 1; the user guide and the scenario checks also use "›".
- **Spelling**: "centre" in 3 rows, "center" in 3.

**Where from**: no rule; newer windows use sentence case and "…". I recommend sentence case for everything except window titles and copied displays, "…", "›" and US spelling. The main window's menus must follow, or this area should not start alone.

### 12. "(s)" and "1 scenarios"

- "{activeSafety} safety issue(s), {activeWarning} warning(s), {approaches} approach(es), {landed} landing(s)." (src/Yaat.Client/Views/SessionReportWindow.axaml.cs:96)
- "Delete {selected.Count} favorite(s) everywhere, from every set?" (src/Yaat.Client/Views/FavoritesEditorWindow.axaml.cs:515)
- "{_allLocalItems.Count} scenarios" (src/Yaat.Client/Views/LoadScenarioWindow.axaml.cs:539) says "1 scenarios"; the other tab of the same window handles one correctly (:284)

**How common**: 6 rows with "(s)", 4 counts that go wrong at one (LoadScenarioWindow :539 and :871, LoadWeatherWindow :106 and :162). **Rewrite**: "1 safety issue, 2 warnings, 3 approaches, 1 landing."

### 13. Live traffic told from the server's side

- "Which real aircraft the room shadows." (src/Yaat.Client/Views/LiveSessionWindow.axaml:66 and src/Yaat.Client/Views/LiveTrafficFilterWindow.axaml:23). "Shadow" is in the glossary, but the window never explains it, and the tooltip on the same tab says "are shown" (:83).
- "Open the session at a past time inside the server's feed log (up to 24 h back): the room replays real traffic from there, behind real time, until you Go Live." (:38)
- "…each with its own ASSUME." (src/Yaat.Client/Views/AssumeLiveTrafficWindow.axaml:22)

**How common**: 4 texts, by eye. **Rewrite**: "Which real aircraft the room shows. You can change all of this later in Session Settings."

## Headings and labels to change

Those that change only in case are in the fix list, marked "OWNER (case)".

| Screen | Now | Better | Why |
|---|---|---|---|
| Speech Debug | Speech Recognition Debug / Speech recognition debugger | Speech Debug | One name, the one the guide uses |
| Speech Debug | Recent sessions | Recent transmissions | A session is the room's |
| Speech Debug | Final canonical command | Final command | Internal word |
| Speech Debug | Export this sample… / Delete saved sample | Export this recording… / Delete this recording | One name for a recording |
| Speech benchmark | Reference (CI) | Reference run | Build jargon |
| Generators | Edit Aircraft Generators (Live Session) | Edit Aircraft Generators | "Live session" means real traffic |
| Generators | Where they appear | Spawn position | The siblings are nouns |
| Generators | Transit geometry | Flight path | Plain words |
| Generators | Coming from / …through / Going to / …through | Entry from / Entry to / Exit from / Exit to | "…through" twice; the Scenario Editor says entry and exit |
| Session Report | Angle, Dist, Speed, Sep | Angle (°), Dist (NM), Speed (kt), Sep (NM) | Units |
| Session Report | GS @ intercept, GS @ FAF | Off glideslope at intercept (ft), … at FAF (ft) | GS is ground speed elsewhere |
| Session Report | Avg Spacing, Min Sep | Avg gap (s), Min sep (NM) | One is time, one distance |
| Import / Export | What is in it | Contents | Noun |
| Import / Export | In the file | Item | Same column as on the Export tab |
| Import / Export | How | Mode | Holds the merge or replace choice |
| Import / Export | Scope pref sets and state | Radar pref sets and state | Glossary |
| Favorites | Cols | Columns | There is room |
| Favorites | In | Sets | Stands before a list of sets |
| Favorites | Delete settings (OWNER) | Empty this button | Says what happens |
| Favorites | Batch (OWNER) | Several blanks | Says what is added |
| Choose Columns | Last | Bottom | Pairs with Top |
| Choose Columns | Toggle | Show/hide | Says what is toggled |
| Apply Layout | Apply Layout (OWNER) | Copy Settings From | It copies more than layouts |
| Apply Layout | Window geometry | Window sizes and positions | Plain words |
| Bug report | What did you expect to happen? | … (optional) | The button does not wait for it |
| CRC prompt | YAAT — CRC Configuration | Add YAAT to CRC | Names the question |

## The voice guide

There is none, so no sentence of it caused a fault. These ten rules would have prevented most of what stands above.

1. A failure says what did not happen, then the cause, then what to do: "Not saved: {cause}. {step}". One wording for all: "Not saved", "Not applied", "Not sent".
2. No method, type, format or library name on screen: no null, JSON, payload, hash, canonical, pipeline or native. A log file may be named as the place for details.
3. A text that goes into a template does not repeat the template's lead.
4. A control that is grayed for longer than a moment says what it waits for, in a tooltip with `ShowOnDisabled` or in a line beside it.
5. A thing has the name `docs/CONTEXT.md` gives it, and a window has one name in its title, its heading, its menu item and the guide.
6. A column or field that shows a measurement names its unit, and an abbreviation has one meaning in the whole app.
7. A confirmation's buttons are its verbs: "Delete set" and "Cancel", never Yes and No.
8. Window titles use title case; buttons, menu items, tabs, labels and headers use sentence case. Text copied from CRC, STARS, ERAM or ASDE-X keeps its own.
9. "…" is one character and follows a command that opens a dialog, or work in progress. A path is "Settings › Speech". Spelling is American.
10. A count has a singular ("1 scenario"), never "(s)".

A text that names a setting, a server or a limit should also read it from the code: three of the five wrong claims are names typed by hand.

## What is good and must stay

- "Delete \"{set.DisplayName}\"? Its favorites are kept — any not in another set move to \"Not in any set\"." (src/Yaat.Client/Views/FavoritesEditorWindow.axaml.cs:347)
- "Deletes your {…}, then adds the file's {…}." and its siblings (src/Yaat.Client/ViewModels/ImportExportViewModel.cs:856-872)
- "Copy the selection into another set as new favorites (an edit changes only that copy)" beside "(the same favorite in both: an edit changes both)" (src/Yaat.Client/Views/FavoritesEditorWindow.axaml:41 and :34)
- "Departures call you ready to taxi; no clearance requests." and the other four notes on worked positions (src/Yaat.Client/ViewModels/WorkedPositionsChoices.cs:76-80)
- "It may recover on its own. If it does not, close YAAT and reopen it." (src/Yaat.Client/Services/UiThreadWatchdog.cs:282)
- "{hidden} {noun} hidden — requires a higher VATSIM rating." (src/Yaat.Client/Views/LoadScenarioWindow.axaml.cs:232)
- "No NVIDIA GPU driver found; GPU speech needs an NVIDIA card with driver 580 or newer." (src/Yaat.Client/Services/Speech/CudaDriverProbe.cs:69)
- "No commands issued, so nothing was scored." (src/Yaat.Client/Views/SessionReportWindow.axaml:63)
- The whole recordings opt-in (src/Yaat.Client/Views/SpeechTelemetryOptInDialog.axaml:15-24): what is sent, where, tagged with what, and a copy kept here.

They share one habit: they say what will happen to the reader's own things, with the figure or the limit, and stop. Where two choices look alike, each states the difference. Keep their length; a rule that shortens all text would ruin them.

## FIX LIST

267 rows, each "now" checked against the source line at aa7337795. 40 need the owner's word: 35 marked "OWNER (case)" wait on the case rule, 5 rename something the user guide names or the glossary defines. Text in brackets after a rewrite is a note, not part of the string. "Now" is a piece of the line where the whole would not fit.

| file:line | now | better | owner |
|---|---|---|---|
| src/Yaat.Client.Core/Services/CrcAliasStore.cs:194 | `Infinite recursion detected. Possible self-referential alias.` | This alias calls itself, so it never ends |  |
| src/Yaat.Client.Core/Services/MacroDefinition.cs:119 | `Parameter &{param} declared in name but not found in expansion` | &{param} is in the macro's name but not in its expansion |  |
| src/Yaat.Client.Core/Services/ServerConnection.cs:656 | `Cancelled — the room is still playing back the tape` | Cancelled — the room is still in playback |  |
| src/Yaat.Client.Core/Views/ConnectWindow.axaml:47 | `Re-add any missing default servers (YAAT1, Local) and reset their URLs to the default values. Custom entries are not touched.` | Adds the YAAT1 server back if it is missing and resets its URL. Your other servers stay as they are. |  |
| src/Yaat.Client.Core/Views/ConnectWindow.axaml:88 | `Connecting...` | Connecting… |  |
| src/Yaat.Client.Tdls/ViewModels/VTdlsViewModel.cs:499 | `Error opening {newValue.AircraftId}: no sent clearance` | {newValue.AircraftId} not opened: it has no sent PDC |  |
| src/Yaat.Client.Tdls/ViewModels/VTdlsViewModel.cs:507 | `Error opening {newValue.AircraftId}: {ex.Message}` | {newValue.AircraftId} not opened: {ex.Message} |  |
| src/Yaat.Client.Tdls/ViewModels/VTdlsViewModel.cs:1016 | `Error dumping flight plan` | PDC not dumped |  |
| src/Yaat.Client.Tdls/ViewModels/VTdlsViewModel.cs:1037 | `Error sending PDC` | PDC not sent |  |
| src/Yaat.Client.Tdls/ViewModels/VTdlsViewModel.cs:1059 | `no response from server` | the server did not answer |  |
| src/Yaat.Client.Tdls/Views/VTdls/VTdlsView.axaml:682 | `Dump (F4) — remove this PDC and lock the aircraft out for the session` | Dump (F4) — remove this PDC; the aircraft gets no other this session, so clear it by voice |  |
| src/Yaat.Client.Tdls/Views/VTdls/VTdlsView.axaml:691 | `Edit — parity placeholder; review a sent PDC by selecting it in the PDC list` | Edit — not available; to review a sent PDC, select it in the PDC list (needs `ToolTip.ShowOnDisabled="True"` to be seen) |  |
| src/Yaat.Client.Tdls/Views/VTdls/VTdlsView.axaml.cs:543 | `(no TDLS facilities accessible)` | (no TDLS facility to show) |  |
| src/Yaat.Client/Program.cs:277 | `install it in Settings > Speech.` | install it in Settings › Speech. |  |
| src/Yaat.Client/Services/CrcInstallPrompt.cs:45 | `Yes` | Add to CRC (button wider than 80) |  |
| src/Yaat.Client/Services/CrcInstallPrompt.cs:51 | `No` | Don't add |  |
| src/Yaat.Client/Services/CrcInstallPrompt.cs:58 | `YAAT — CRC Configuration` | Add YAAT to CRC |  |
| src/Yaat.Client/Services/CrcInstallPrompt.cs:71 | `CRC is installed on this computer.\nWould you like to add YAAT server environments to CRC?` | CRC is installed on this computer.\nAdd the YAAT servers to CRC's list of environments? |  |
| src/Yaat.Client/Services/CudaBackendInstaller.cs:174 | `Install failed — see yaat-client.log.` | Not installed. Try again; yaat-client.log has the details. |  |
| src/Yaat.Client/Services/CudaBackendInstaller.cs:185 | `Failed: {ex.Message}` | Not installed: {ex.Message} |  |
| src/Yaat.Client/Services/CudaBackendInstaller.cs:237 | `Downloading LM-Kit CUDA backend (1 of 3)…` | Downloading CUDA runtime (1 of 3)… |  |
| src/Yaat.Client/Services/CudaBackendInstaller.cs:293 | `Stitching CUDA runtime…` | Finishing the CUDA runtime… |  |
| src/Yaat.Client/Services/GfsGridFetcher.cs:58 | `NOMADS request failed` | NOAA did not send the forecast |  |
| src/Yaat.Client/Services/GfsGridFetcher.cs:61 | `grid over the upload limit` | the forecast file is too large to send |  |
| src/Yaat.Client/Services/GfsGridFetcher.cs:93 | `Fetching GFS winds aloft ({cycleUtc:HH}Z f{forecastHour:D3})...` | Downloading GFS winds aloft ({cycleUtc:HH}Z, +{forecastHour} h)… |  |
| src/Yaat.Client/Services/LayoutOverrideFileReader.cs:130 | `could not be read: it holds text a message to the server cannot carry.` | cannot be sent: it holds characters the server does not accept. |  |
| src/Yaat.Client/Services/MacroExpander.cs:99 | `expects {paramNames.Count} parameter(s), got {p}{hint}` | needs {paramNames.Count} parameters, you gave {p}{hint} ("needs 1 parameter" for one) |  |
| src/Yaat.Client/Services/PiperVoiceInstaller.cs:82 | `Install failed - voice pack is incomplete.` | Not installed: the voice pack is incomplete. Download it again. |  |
| src/Yaat.Client/Services/PiperVoiceInstaller.cs:93 | `Failed: {ex.Message}` | Not installed: {ex.Message} |  |
| src/Yaat.Client/Services/PiperVoiceInstaller.cs:139 | `Downloading Piper voice pack...` | Downloading Piper voice pack… |  |
| src/Yaat.Client/Services/PiperVoiceInstaller.cs:142 | `Extracting Piper voice pack...` | Extracting Piper voice pack… |  |
| src/Yaat.Client/Services/SavedWeatherGrid.cs:25 | `grid not in the saved file` | the saved file has no GFS wind data |  |
| src/Yaat.Client/Services/Speech/Bench/SttBenchChild.cs:114 | `bench failed: {ex.Message}` | {ex.Message} (the row already says "failed:") |  |
| src/Yaat.Client/Services/Speech/Bench/SttBenchProcess.cs:182 | `$"failed: exit {child.ExitCode}"` | $"the benchmark process ended with code {child.ExitCode}" |  |
| src/Yaat.Client/Services/Speech/Bench/SttBenchProcess.cs:182 | `$"failed: exit {child.ExitCode}: {firstLine}"` | $"the benchmark process ended with code {child.ExitCode}: {firstLine}" |  |
| src/Yaat.Client/Services/Speech/Bench/SttBenchRunner.cs:224 | `transcribe failed on {clip.Id}: {ex.Message}` | {clip.Id} not transcribed: {ex.Message} |  |
| src/Yaat.Client/Services/Speech/Bench/SttBenchRunner.cs:230 | `load failed: {ex.Message}` | model not loaded: {ex.Message} |  |
| src/Yaat.Client/Services/Speech/GpuMemoryProbe.cs:165 | `GPU mode asked, but the process's GPU memory rose only {Megabytes(riseBytes)} MB through model load: ` | ran on the CPU; GPU memory rose only {Megabytes(riseBytes)} MB  |  |
| src/Yaat.Client/Services/Speech/GpuMemoryProbe.cs:166 | `the native library is CPU-only or the provider fell back to the CPU (see ` | (see  (cause moves to the log, or to the row's tooltip) |  |
| src/Yaat.Client/Services/Speech/SherpaCudaInstaller.cs:67 | `Switch Speech > Device to CPU, restart YAAT, then try again.` | Set Settings › Speech › Device to CPU, restart YAAT, then try again. |  |
| src/Yaat.Client/Services/Speech/SherpaCudaInstaller.cs:349 | `Install failed — see yaat-client.log.` | Not installed. Try again; yaat-client.log has the details. |  |
| src/Yaat.Client/Services/Speech/SherpaCudaInstaller.cs:368 | `Failed: {ex.Message}` | Not installed: {ex.Message} |  |
| src/Yaat.Client/Services/Speech/SherpaCudaInstaller.cs:425 | `Failed: {ex.Message}` | Not removed: {ex.Message} |  |
| src/Yaat.Client/Services/Speech/SherpaCudaInstaller.cs:458 | `Failed: {ex.Message}` | Not removed: {ex.Message} |  |
| src/Yaat.Client/Services/Speech/SherpaCudaInstaller.cs:734 | `Failed: {ex.Message}` | Not removed: {ex.Message} |  |
| src/Yaat.Client/Services/Speech/SherpaNativeLoader.cs:108 | `Whisper gives one hypothesis only; running Fast` | Whisper has no Accurate mode; running Fast |  |
| src/Yaat.Client/Services/Speech/SherpaNativeLoader.cs:110 | `Accurate needs the n-best native; running Fast` | This install has no Accurate mode; running Fast |  |
| src/Yaat.Client/Services/Speech/SherpaNativeLoader.cs:229 | `reinstall it in Settings > Speech.` | reinstall it in Settings › Speech. |  |
| src/Yaat.Client/Services/Speech/SherpaNativeLoader.cs:230 | `install it in Settings > Speech.` | install it in Settings › Speech. |  |
| src/Yaat.Client/Services/SpeechRecognitionService.cs:898 | `LLM mapper returned null` | the LLM gave no command |  |
| src/Yaat.Client/Services/WeatherSaveGrid.cs:26 | `the server's grid did not match its hash` | the server sent the wrong wind data |  |
| src/Yaat.Client/Services/WeatherSaveGrid.cs:29 | `the server's grid could not be decoded` | the server's wind data could not be read |  |
| src/Yaat.Client/ViewModels/ActiveRunwaysEditor.cs:33 | `No departure end implied at {airport}` | {airport}: no departure runway suggested; add one if you need it |  |
| src/Yaat.Client/ViewModels/ActiveRunwaysEditor.cs:38 | `No arrival end implied at {airport}` | {airport}: no arrival runway suggested; add one if you need it |  |
| src/Yaat.Client/ViewModels/ActiveRunwaysWindowViewModel.cs:113 | `ARWY {row.Airport} was refused` | The server refused these runways for {row.Airport} and gave no reason |  |
| src/Yaat.Client/ViewModels/ArrivalGeneratorsEditorViewModel.cs:29 | `SmallPlus` | Small+ (display text only; the stored value stays) |  |
| src/Yaat.Client/ViewModels/ArrivalGeneratorsEditorViewModel.cs:157 | `Reverted to initial state` | Back to the generators this window opened with |  |
| src/Yaat.Client/ViewModels/ArrivalGeneratorsSaveAs.cs:36 | `Save As refused: the room's scenario changed since this editor opened; reopen the editor` | Not saved: the room has loaded another scenario. Close this window and open it again. |  |
| src/Yaat.Client/ViewModels/ArrivalGeneratorsSaveAs.cs:39 | `Save As needs the originally-loaded scenario JSON; none is available` | Not saved: the server has no copy of the loaded scenario. |  |
| src/Yaat.Client/ViewModels/ArrivalGeneratorsSaveAs.cs:41 | `Save As failed: ` | Not saved:  |  |
| src/Yaat.Client/ViewModels/ArrivalGeneratorsSaveAs.cs:114 | `Loaded scenario JSON is not an object` | Not saved: the loaded scenario file is damaged. |  |
| src/Yaat.Client/ViewModels/ArrivalGeneratorsSaveAs.cs:122 | `Failed to serialize the generator payload` | Not saved: the generators could not be written. |  |
| src/Yaat.Client/ViewModels/ImportExportViewModel.cs:304 | `Import failed: {ex.Message}. Items applied before the failure stay applied.` | Import failed: {ex.Message.TrimEnd('.')}. Items applied before the failure stay applied. |  |
| src/Yaat.Client/ViewModels/ImportExportViewModel.cs:543 | `ItemCount(ticked)` | "Tick the items to export" while ticked is 0, else ItemCount(ticked) |  |
| src/Yaat.Client/ViewModels/ImportExportViewModel.cs:562 | `Scope pref sets and state` | Radar pref sets and state |  |
| src/Yaat.Client/ViewModels/ImportExportViewModel.cs:576 | `Every Scope pref set and saved Scope state` | Every Radar pref set and saved Radar state |  |
| src/Yaat.Client/ViewModels/ImportExportViewModel.cs:599 | `Scope pref sets that clash` | Radar pref sets that clash |  |
| src/Yaat.Client/ViewModels/ImportExportViewModel.cs:881 | `your other Scope files stay.` | your other Radar files stay. |  |
| src/Yaat.Client/ViewModels/ImportExportViewModel.cs:909 | `("Scope file", "Scope files")` | ("Radar file", "Radar files") |  |
| src/Yaat.Client/ViewModels/RewindOverlayViewModel.cs:63 | `Rewind unavailable while {who}'s jump runs` | Rewind unavailable: {who}'s rewind is still running |  |
| src/Yaat.Client/ViewModels/SpeechBenchmarkViewModel.cs:37 | `WER and callsign recall come from YAAT's reference run, not from this machine.` | The word error rate (WER) and the share of callsigns heard come from YAAT's reference run, not from this machine. |  |
| src/Yaat.Client/ViewModels/SpeechBenchmarkViewModel.cs:43 | `install it in Settings > Speech > Device, then run again.` | install it in Settings › Speech › Device, then run again. |  |
| src/Yaat.Client/ViewModels/SpeechBenchmarkViewModel.cs:286 | `Apply failed: {ex.Message}` | Not applied: {ex.Message} |  |
| src/Yaat.Client/ViewModels/SpeechDebugViewModel.cs:110 | `Capture: OFF — enable in Settings to save samples` | Saving audio: off — turn it on in Settings › Speech |  |
| src/Yaat.Client/ViewModels/SpeechDebugViewModel.cs:115 | `Capture: ON · {usedMb:F1} / {maxMb} MB · {count} saved` | Saving audio: on · {usedMb:F1} / {maxMb} MB · {count} saved |  |
| src/Yaat.Client/Views/AboutWindow.axaml:51 | `Instructor / RPO desktop client for ATC training. Connects to a yaat-server instance and feeds CRC clients via the standard CRC protocol.` | Desktop client for instructors and RPOs. It connects to a YAAT server, which runs the simulation and feeds CRC. |  |
| src/Yaat.Client/Views/AboutWindow.axaml.cs:18 | `release (installed via Velopack)` | release |  |
| src/Yaat.Client/Views/AboutWindow.axaml.cs:18 | `dev build (not installed via Velopack)` | dev build |  |
| src/Yaat.Client/Views/ApplyLayoutDialog.axaml:5 | `Apply Layout` | Copy Settings From (it also copies Ground View settings, which are no layout) | OWNER |
| src/Yaat.Client/Views/ApplyLayoutDialog.axaml:51 | `Apply Selected` | Apply selected | OWNER (case) |
| src/Yaat.Client/Views/ApplyLayoutDialog.axaml.cs:184 | `Ground view` | Ground View |  |
| src/Yaat.Client/Views/ApplyLayoutDialog.axaml.cs:187 | `(source scenario has no saved ground settings)` | (that scenario has no saved Ground View settings) |  |
| src/Yaat.Client/Views/ApplyLayoutDialog.axaml.cs:239 | `Window geometry` | Window sizes and positions |  |
| src/Yaat.Client/Views/ApplyLayoutDialog.axaml.cs:243 | `(layout captured no window geometry)` | (this layout has no saved window positions) |  |
| src/Yaat.Client/Views/ArrivalGeneratorsEditorWindow.axaml:8 | `Edit Aircraft Generators (Live Session)` | Edit Aircraft Generators |  |
| src/Yaat.Client/Views/ArrivalGeneratorsEditorWindow.axaml:15 | `Indeterminate: follow the start offset / max time window below.` | Filled square: spawning only between the start offset and the max time below. |  |
| src/Yaat.Client/Views/ArrivalGeneratorsEditorWindow.axaml:25 | `Apply to Sim` | Apply to sim | OWNER (case) |
| src/Yaat.Client/Views/ArrivalGeneratorsEditorWindow.axaml:26 | `Save As...` | Save As… |  |
| src/Yaat.Client/Views/ArrivalGeneratorsEditorWindow.axaml:33 | `IFR Arrivals` | IFR arrivals | OWNER (case) |
| src/Yaat.Client/Views/ArrivalGeneratorsEditorWindow.axaml:131 | `VFR Arrivals` | VFR arrivals | OWNER (case) |
| src/Yaat.Client/Views/ArrivalGeneratorsEditorWindow.axaml:155 | `Where they appear` | Spawn position |  |
| src/Yaat.Client/Views/ArrivalGeneratorsEditorWindow.axaml:173 | `Spawns are re-rolled until clear of Class B/C and standard separation from existing traffic.` | YAAT picks another spot until the aircraft is outside Class B and C airspace and has standard separation from other traffic. |  |
| src/Yaat.Client/Views/ArrivalGeneratorsEditorWindow.axaml:269 | `Transit geometry` | Flight path |  |
| src/Yaat.Client/Views/ArrivalGeneratorsEditorWindow.axaml:271 | `Coming from (°M)` | Entry from (°M) |  |
| src/Yaat.Client/Views/ArrivalGeneratorsEditorWindow.axaml:273 | `…through (°M)` | Entry to (°M) |  |
| src/Yaat.Client/Views/ArrivalGeneratorsEditorWindow.axaml:275 | `Going to (°M)` | Exit from (°M) |  |
| src/Yaat.Client/Views/ArrivalGeneratorsEditorWindow.axaml:277 | `…through (°M)` | Exit to (°M) |  |
| src/Yaat.Client/Views/ArrivalGeneratorsEditorWindow.axaml:291 | `Transits are deleted once they pass the exit distance, unless a controller owns the track.` | Overflights are deleted once they pass the exit distance, unless a controller owns the track. |  |
| src/Yaat.Client/Views/ArrivalGeneratorsEditorWindow.axaml.cs:54 | `Applied {total} generator(s)` | Applied {total} generators ("Applied 1 generator" for one) |  |
| src/Yaat.Client/Views/ArrivalGeneratorsEditorWindow.axaml.cs:55 | `Apply failed: {result.Message}` | Not applied: {result.Message} |  |
| src/Yaat.Client/Views/ArrivalGeneratorsEditorWindow.axaml.cs:60 | `Apply error: {ex.Message}` | Not applied: {ex.Message} |  |
| src/Yaat.Client/Views/ArrivalGeneratorsEditorWindow.axaml.cs:104 | `Save error: {ex.Message}` | Not saved: {ex.Message} |  |
| src/Yaat.Client/Views/AssumeLiveTrafficWindow.axaml:22 | `Hand real aircraft to the room as simulated aircraft, each with its own ASSUME. Aircraft on the ground and stale targets are skipped.` | Turn real aircraft into simulated ones, as if you typed ASSUME for each. Aircraft on the ground and stale targets are skipped. |  |
| src/Yaat.Client/Views/ColumnChooserWindow.axaml:34 | `Last` | Bottom |  |
| src/Yaat.Client/Views/ColumnChooserWindow.axaml:35 | `Toggle` | Show/hide |  |
| src/Yaat.Client/Views/ColumnChooserWindow.axaml:39 | `Export...` | Export… |  |
| src/Yaat.Client/Views/ColumnChooserWindow.axaml:40 | `Import...` | Import… |  |
| src/Yaat.Client/Views/ColumnChooserWindow.axaml:41 | `Reset to Defaults` | Reset to defaults | OWNER (case) |
| src/Yaat.Client/Views/DataGridView.axaml:18 | `Search aircraft (callsign, type, squawk, dep, dest...)` | Search aircraft (callsign, type, squawk, dep, dest…) |  |
| src/Yaat.Client/Views/FavoritesBarView.axaml.cs:194 | `Cols` | Columns |  |
| src/Yaat.Client/Views/FavoritesBarView.axaml.cs:488 | `Batch` | Several blanks | OWNER |
| src/Yaat.Client/Views/FavoritesBarView.axaml.cs:843 | `"In"` | "Sets" |  |
| src/Yaat.Client/Views/FavoritesBarView.axaml.cs:1133 | `Move Left` | Move left | OWNER (case) |
| src/Yaat.Client/Views/FavoritesBarView.axaml.cs:1134 | `Move Right` | Move right | OWNER (case) |
| src/Yaat.Client/Views/FavoritesBarView.axaml.cs:1135 | `Blank Before` | Blank before | OWNER (case) |
| src/Yaat.Client/Views/FavoritesBarView.axaml.cs:1136 | `Blank After` | Blank after | OWNER (case) |
| src/Yaat.Client/Views/FavoritesBarView.axaml.cs:1218 | `Label (leave blank for spacer)` | Label (leave empty for a blank slot) |  |
| src/Yaat.Client/Views/FavoritesBarView.axaml.cs:1242 | `Move Left` | Move left | OWNER (case) |
| src/Yaat.Client/Views/FavoritesBarView.axaml.cs:1243 | `Move Right` | Move right | OWNER (case) |
| src/Yaat.Client/Views/FavoritesBarView.axaml.cs:1244 | `Blank Before` | Blank before | OWNER (case) |
| src/Yaat.Client/Views/FavoritesBarView.axaml.cs:1245 | `Blank After` | Blank after | OWNER (case) |
| src/Yaat.Client/Views/FavoritesBarView.axaml.cs:1323 | `Add Blanks` | Add blanks | OWNER (case) |
| src/Yaat.Client/Views/FavoritesBarView.axaml.cs:1330 | `Batch Add Blank Slots` | Add several blank slots | OWNER |
| src/Yaat.Client/Views/FavoritesBarView.axaml.cs:1337 | `"In"` | "Sets" |  |
| src/Yaat.Client/Views/FavoritesBarView.axaml.cs:1408 | `"In"` | "Sets" |  |
| src/Yaat.Client/Views/FavoritesBarView.axaml.cs:1556 | `Replace this button with a copy of the copied button, or with the cut button` | same text; while the button is grayed: "Copy or cut a button first." (`ShowOnDisabled`) |  |
| src/Yaat.Client/Views/FavoritesBarView.axaml.cs:1582 | `Delete settings` | Empty this button | OWNER |
| src/Yaat.Client/Views/FavoritesBarView.axaml.cs:1587 | `Empty this button in this set, keeping its place and size` | Leaves a blank slot of the same size in this set only | OWNER |
| src/Yaat.Client/Views/FavoritesEditorWindow.axaml:14 | `New...` | New… |  |
| src/Yaat.Client/Views/FavoritesEditorWindow.axaml:15 | `Rename...` | Rename… |  |
| src/Yaat.Client/Views/FavoritesEditorWindow.axaml:18 | `Duplicate set...` | Duplicate set… |  |
| src/Yaat.Client/Views/FavoritesEditorWindow.axaml:27 | `Move Up` | Move up | OWNER (case) |
| src/Yaat.Client/Views/FavoritesEditorWindow.axaml:28 | `Move Down` | Move down | OWNER (case) |
| src/Yaat.Client/Views/FavoritesEditorWindow.axaml:31 | `Link to...` | Link to… |  |
| src/Yaat.Client/Views/FavoritesEditorWindow.axaml:38 | `Duplicate to...` | Duplicate to… |  |
| src/Yaat.Client/Views/FavoritesEditorWindow.axaml:45 | `Move to...` | Move to… |  |
| src/Yaat.Client/Views/FavoritesEditorWindow.axaml.cs:266 | `Could not create set \"{dlg.SetName}\".` | \"{dlg.SetName}\" not created: another set has that name. |  |
| src/Yaat.Client/Views/FavoritesEditorWindow.axaml.cs:294 | `Could not create set \"{dlg.SetName}\".` | \"{dlg.SetName}\" not created: another set has that name. |  |
| src/Yaat.Client/Views/FavoritesEditorWindow.axaml.cs:322 | `Could not rename to \"{dlg.SetName}\".` | Not renamed: another set is called \"{dlg.SetName}\". |  |
| src/Yaat.Client/Views/FavoritesEditorWindow.axaml.cs:348 | `ButtonEnum.YesNo` | buttons "Delete set" and "Cancel" (`ShowCustomAsync`) |  |
| src/Yaat.Client/Views/FavoritesEditorWindow.axaml.cs:440 | `Could not create set \"{dlg.SetName}\".` | \"{dlg.SetName}\" not created: another set has that name. |  |
| src/Yaat.Client/Views/FavoritesEditorWindow.axaml.cs:482 | `Favorites in \"Not in any set\" belong to no set to remove them from.` | These favorites are in no set. Use Delete to get rid of them. |  |
| src/Yaat.Client/Views/FavoritesEditorWindow.axaml.cs:515 | `Delete {selected.Count} favorite(s) everywhere, from every set?` | Delete {selected.Count} favorites from every set? ("Delete 1 favorite …" for one) |  |
| src/Yaat.Client/Views/FavoritesEditorWindow.axaml.cs:516 | `ButtonEnum.YesNo` | buttons "Delete favorites" and "Cancel" |  |
| src/Yaat.Client/Views/FileBugReportDialog.axaml:28 | `What did you expect to happen?` | What did you expect to happen? (optional) |  |
| src/Yaat.Client/Views/FileBugReportDialog.axaml:32 | `Callsign(s) involved (optional)` | Callsigns involved (optional) |  |
| src/Yaat.Client/Views/FileBugReportDialog.axaml:37 | `Open GitHub Issue` | Open GitHub issue, with "Fill in the title and what happened first." as its tooltip while it is grayed (`ShowOnDisabled`) | OWNER (case) |
| src/Yaat.Client/Views/FlightPlanEditorWindow.axaml:97 | `Amend` | Amend, with the tooltip "Nothing changed yet." while it is grayed (`ShowOnDisabled`) |  |
| src/Yaat.Client/Views/FlightPlanEditorWindow.axaml.cs:358 | `(recycle failed: {message})` | (no new beacon code: {message}) |  |
| src/Yaat.Client/Views/ImportExportWindow.axaml:40 | `What is in it` | Contents |  |
| src/Yaat.Client/Views/ImportExportWindow.axaml:125 | `In the file` | Item |  |
| src/Yaat.Client/Views/ImportExportWindow.axaml:127 | `How` | Mode |  |
| src/Yaat.Client/Views/ImportExportWindow.axaml:240 | `Open Folder` | Open folder | OWNER (case) |
| src/Yaat.Client/Views/LiveSessionWindow.axaml:17 | `Start` | Start, with the tooltip "Pick a position and a primary airport first." while it is grayed (`ShowOnDisabled`) |  |
| src/Yaat.Client/Views/LiveSessionWindow.axaml:26 | `Real traffic from the SWIM feed fills the room; there is no authored scenario. Aircraft on the FAA LADD block list never appear.` | Real traffic from the FAA's SWIM feed fills the room; no scenario is loaded. Aircraft on the FAA's LADD block list never appear. |  |
| src/Yaat.Client/Views/LiveSessionWindow.axaml:38 | `Open the session at a past time inside the server's feed log (up to 24 h back): the room replays real traffic from there, behind real time, until you Go Live.` | Start in the past, up to 24 h back if the server has a feed log. The room replays real traffic from that time until you press Go Live. |  |
| src/Yaat.Client/Views/LiveSessionWindow.axaml:50 | `the radar centre follow it.` | the radar center follow it. |  |
| src/Yaat.Client/Views/LiveSessionWindow.axaml:66 | `Which real aircraft the room shadows. Everything can be changed later from the session settings.` | Which real aircraft the room shows. You can change all of this later in Session Settings. |  |
| src/Yaat.Client/Views/LiveTrafficDvrFlyout.cs:55 | `Go Live` | Go live | OWNER (case) |
| src/Yaat.Client/Views/LiveTrafficFilterEditor.axaml.cs:101 | `Set a radius for the centre (or clear it)` | Set a radius, or clear the center |  |
| src/Yaat.Client/Views/LiveTrafficFilterEditor.axaml.cs:101 | `Name the centre for the radius (or set it to 0)` | Name a center, or set the radius to 0 |  |
| src/Yaat.Client/Views/LiveTrafficFilterWindow.axaml:23 | `Which real aircraft this room shadows. Tightening a filter removes the excluded aircraft; loosening one lets them appear on the next update.` | Which real aircraft the room shows. A tighter filter removes aircraft; a looser one adds them at the next update. |  |
| src/Yaat.Client/Views/LoadScenarioWindow.axaml:70 | `ARTCC Scenarios` | ARTCC scenarios | OWNER (case) |
| src/Yaat.Client/Views/LoadScenarioWindow.axaml:107 | `Local Files` | Local files | OWNER (case) |
| src/Yaat.Client/Views/LoadScenarioWindow.axaml:111 | `Load File…` | Load file… | OWNER (case) |
| src/Yaat.Client/Views/LoadScenarioWindow.axaml.cs:539 | `{_allLocalItems.Count} scenarios` | {_allLocalItems.Count} scenarios ("1 scenario" for one) |  |
| src/Yaat.Client/Views/LoadScenarioWindow.axaml.cs:871 | `{allItems.Count} scenarios` | {allItems.Count} scenarios ("1 scenario" for one) |  |
| src/Yaat.Client/Views/LoadWeatherWindow.axaml:24 | `ARTCC Weather` | ARTCC weather | OWNER (case) |
| src/Yaat.Client/Views/LoadWeatherWindow.axaml:47 | `Local Files` | Local files | OWNER (case) |
| src/Yaat.Client/Views/LoadWeatherWindow.axaml.cs:79 | `Set ARTCC ID in Settings first.` | ARTCC not set — create or join a room first. |  |
| src/Yaat.Client/Views/LoadWeatherWindow.axaml.cs:96 | `No weather profiles found.` | No weather profiles found. (only when the list is truly empty; after a failed request: "Weather profiles not loaded: {reason}") |  |
| src/Yaat.Client/Views/LoadWeatherWindow.axaml.cs:106 | `{_allArtccItems.Count} weather profiles` | {_allArtccItems.Count} weather profiles ("1 weather profile" for one) |  |
| src/Yaat.Client/Views/LoadWeatherWindow.axaml.cs:162 | `{_allLocalItems.Count} weather profiles` | {_allLocalItems.Count} weather profiles ("1 weather profile" for one) |  |
| src/Yaat.Client/Views/ManageLayoutsDialog.axaml:15 | `Update from Current` | Update from current | OWNER (case) |
| src/Yaat.Client/Views/ManageLayoutsDialog.axaml:16 | `Rename...` | Rename… |  |
| src/Yaat.Client/Views/ManageLayoutsDialog.axaml.cs:138 | `Could not rename to \"{dlg.LayoutName}\".` | Not renamed: another layout is called \"{dlg.LayoutName}\". |  |
| src/Yaat.Client/Views/ManageLayoutsDialog.axaml.cs:155 | `ButtonEnum.YesNo` | buttons "Delete layout" and "Cancel" |  |
| src/Yaat.Client/Views/NotesWindow.axaml:35 | `Save as...` | Save as… |  |
| src/Yaat.Client/Views/NotesWindow.axaml.cs:197 | `ButtonEnum.YesNo` | buttons "Clear notes" and "Cancel" |  |
| src/Yaat.Client/Views/RundownsWindow.axaml:66 | `Arm with HFR &lt;airport&gt;; release here or with REL.` | HFR &lt;airport&gt; holds departures there for release. Release them here or with REL. |  |
| src/Yaat.Client/Views/SaveLayoutDialog.axaml.cs:59 | `already exists — saving will overwrite it.` | already exists. Choose another name. (only when the dialog renames; the text stays for a save) |  |
| src/Yaat.Client/Views/ScenarioExportReviewWindow.axaml:19 | `These aircraft need preset commands or deletion before the scenario is usable:` | Give these aircraft preset commands, or delete them, before you use the scenario: |  |
| src/Yaat.Client/Views/SessionReportRows.cs:118 | `{total} ({dto.SafetyFindingCount}S / {dto.WarningFindingCount}W / {dto.CoachFindingCount}C)` | {total}: {dto.SafetyFindingCount} safety, {dto.WarningFindingCount} warning, {dto.CoachFindingCount} coaching (column 110 → 230) |  |
| src/Yaat.Client/Views/SessionReportWindow.axaml:92 | `Coaching Notes` | Coaching notes | OWNER (case) |
| src/Yaat.Client/Views/SessionReportWindow.axaml:97 | `Active Issues` | Active issues | OWNER (case) |
| src/Yaat.Client/Views/SessionReportWindow.axaml:117 | `Safety &amp; Separation` | Safety &amp; separation | OWNER (case) |
| src/Yaat.Client/Views/SessionReportWindow.axaml:199 | `Show on Timeline` | Show on timeline | OWNER (case) |
| src/Yaat.Client/Views/SessionReportWindow.axaml:228 | `Angle` | Angle (°) |  |
| src/Yaat.Client/Views/SessionReportWindow.axaml:235 | `Dist` | Dist (NM) |  |
| src/Yaat.Client/Views/SessionReportWindow.axaml:242 | `GS @ intercept` | Off glideslope at intercept (ft) (wider column) |  |
| src/Yaat.Client/Views/SessionReportWindow.axaml:249 | `GS @ FAF` | Off glideslope at FAF (ft) (wider column) |  |
| src/Yaat.Client/Views/SessionReportWindow.axaml:256 | `Speed` | Speed (kt) |  |
| src/Yaat.Client/Views/SessionReportWindow.axaml:263 | `Sep` | Sep (NM) |  |
| src/Yaat.Client/Views/SessionReportWindow.axaml:298 | `Avg Spacing` | Avg gap (s) |  |
| src/Yaat.Client/Views/SessionReportWindow.axaml:305 | `Min Sep` | Min sep (NM) |  |
| src/Yaat.Client/Views/SessionReportWindow.axaml.cs:96 | `{activeSafety} safety issue(s), {activeWarning} warning(s), {approaches} approach(es), {landed} landing(s).` | {activeSafety} safety issues, {activeWarning} warnings, {approaches} approaches, {landed} landings. (each singular for one) |  |
| src/Yaat.Client/Views/SessionReportWindow.axaml.cs:109 | `No aircraft yet — debrief rows appear as aircraft enter the world.` | No aircraft yet. Each one gets a row when it spawns. |  |
| src/Yaat.Client/Views/SessionReportWindow.axaml.cs:110 | `{report.AircraftDebriefs.Count} aircraft tracked this session.` | {report.AircraftDebriefs.Count} aircraft tracked. Select one to show it on the timeline. |  |
| src/Yaat.Client/Views/SpeechBenchmarkWindow.axaml:8 | `Speech benchmark` | Speech Benchmark | OWNER (case) |
| src/Yaat.Client/Views/SpeechBenchmarkWindow.axaml:131 | `Reference (CI)` | Reference run |  |
| src/Yaat.Client/Views/SpeechBenchmarkWindow.axaml:136 | `p50 ms` | p50 ms, with the tooltip "Half the clips took no longer than this." |  |
| src/Yaat.Client/Views/SpeechBenchmarkWindow.axaml:137 | `p90 ms` | p90 ms, with the tooltip "9 of 10 clips took no longer than this." |  |
| src/Yaat.Client/Views/SpeechBenchmarkWindow.axaml:140 | `WER` | WER, with the tooltip "Word error rate: the share of words heard wrong. Lower is better." |  |
| src/Yaat.Client/Views/SpeechDebugWindow.axaml:10 | `Speech Recognition Debug` | Speech Debug |  |
| src/Yaat.Client/Views/SpeechDebugWindow.axaml:105 | `Speech recognition debugger` | Speech Debug |  |
| src/Yaat.Client/Views/SpeechDebugWindow.axaml:125 | `Open the Speech section in Settings to toggle capture and adjust the MB cap.` | Open Settings › Speech to turn audio saving on or off and set how many MB it may use. |  |
| src/Yaat.Client/Views/SpeechDebugWindow.axaml:130 | `Tick every row that has a saved audio sample.` | Tick every recording with saved audio. |  |
| src/Yaat.Client/Views/SpeechDebugWindow.axaml:136 | `Save the checked recordings as one .yaat-speech-sample.zip you can attach to a GitHub issue.` | same text; while the button is grayed: "Tick a recording first." (`ShowOnDisabled`) |  |
| src/Yaat.Client/Views/SpeechDebugWindow.axaml:152 | `Recent sessions` | Recent transmissions |  |
| src/Yaat.Client/Views/SpeechDebugWindow.axaml:172 | `Include this recording in the export bundle.` | Include this recording in the export. |  |
| src/Yaat.Client/Views/SpeechDebugWindow.axaml:198 | `Audio + pipeline trace saved to disk` | The audio and each recognition step are saved on this computer. |  |
| src/Yaat.Client/Views/SpeechDebugWindow.axaml:226 | `Select a session on the left to see its full pipeline trace.` | Select a transmission on the left to see each recognition step. |  |
| src/Yaat.Client/Views/SpeechDebugWindow.axaml:313 | `No audio saved for this session. Enable 'Help improve speech recognition' in Settings to start capturing samples.` | No audio saved for this transmission. To save it from now on, tick 'Save my push-to-talk samples locally for review' in Settings › Speech. |  |
| src/Yaat.Client/Views/SpeechDebugWindow.axaml:504 | `no canonical` | no command |  |
| src/Yaat.Client/Views/SpeechDebugWindow.axaml:567 | `Final canonical command` | Final command |  |
| src/Yaat.Client/Views/SpeechDebugWindow.axaml:587 | `Final canonical command` | Final command |  |
| src/Yaat.Client/Views/SpeechDebugWindow.axaml:596 | `No pipeline trace was captured (the pipeline failed before transcription).` | Nothing to show: recognition failed before the transcript. |  |
| src/Yaat.Client/Views/SpeechDebugWindow.axaml:648 | `Export this sample…` | Export this recording… |  |
| src/Yaat.Client/Views/SpeechDebugWindow.axaml:654 | `Delete saved sample` | Delete this recording |  |
| src/Yaat.Client/Views/SpeechDebugWindow.axaml.cs:102 | `Playback error: {args.Exception.Message}` | Playback stopped: {args.Exception.Message} |  |
| src/Yaat.Client/Views/SpeechDebugWindow.axaml.cs:112 | `Playback failed (see log)` | Not played: yaat-client.log has the reason |  |
| src/Yaat.Client/Views/SpeechDebugWindow.axaml.cs:168 | `Save speech sample bundle` | Export Speech Recordings |  |
| src/Yaat.Client/Views/SpeechTelemetryOptInDialog.axaml:5 | `Help improve speech recognition` | Help Improve Speech Recognition | OWNER (case) |
| src/Yaat.Client/Views/SpeechTelemetryOptInDialog.axaml:21 | `Settings → Speech.` | Settings › Speech. |  |
| src/Yaat.Client/Views/UpdateNotificationView.axaml:22 | `Check for Update` | Check for updates | OWNER (case) |
| src/Yaat.Client/Views/UpdateNotificationView.axaml:72 | `Update Now` | Update now | OWNER (case) |
| src/Yaat.Client/Views/WeatherEditorControl.axaml:23 | `Wind Layers` | Wind layers | OWNER (case) |
| src/Yaat.Client/Views/WeatherEditorControl.axaml:37 | `Width="70"` | Width="95", same text "Dir (°T)" |  |
| src/Yaat.Client/Views/WeatherEditorControl.axaml:38 | `Width="80"` | Width="105", same text "Speed (kt)" |  |
| src/Yaat.Client/Views/WeatherEditorControl.axaml:39 | `Width="80"` | Width="105", same text "Gusts (kt)" |  |
| src/Yaat.Client/Views/WeatherEditorControl.axaml:40 | `Width="70"` | Width="90", same text "±Var (°)" |  |
| src/Yaat.Client/Views/WeatherEditorControl.axaml:41 | `Width="50"` | Width="70", same text "VRB" |  |
| src/Yaat.Client/Views/WeatherEditorControl.axaml:59 | `Add Layer` | Add layer | OWNER (case) |
| tools/Yaat.VStrips.Web/MainView.axaml:16 | `Initializing...` | Initializing… |  |
| tools/Yaat.VStrips.Web/MainView.axaml.cs:166 | `Missing initials/ARTCC — reload /vstrips/ to sign in and set them.` | No initials or ARTCC in the page address. Open /vstrips/ again to sign in and set them. |  |
| tools/Yaat.VStrips.Web/MainView.axaml.cs:308 | `Session expired — reload this page and sign in` | Sign-in expired — reload this page and sign in |  |
| tools/Yaat.VStrips.Web/MainView.axaml.cs:408 | `Connection lost — reconnecting...` | Connection lost — reconnecting… |  |
| tools/Yaat.VStrips.Web/MainView.axaml.cs:556 | `"(same-origin)"` | "the YAAT server" |  |
| tools/Yaat.VStrips.Web/MainView.axaml.cs:558 | `Connecting to {what}...` | Connecting to {what}… |  |
| tools/Yaat.VStrips.Web/MainView.axaml.cs:560 | `Connected to {what} — looking up room...` | Connected to {what} — looking for your room… |  |
| tools/Yaat.VStrips.Web/MainView.axaml.cs:565 | `Connect failed: {ex.Message}` | Not connected — reload this page to try again ({ex.Message}) |  |
| tools/Yaat.VStrips.Web/MainView.axaml.cs:571 | `Joining room {explicitRoomId}...` | Joining room {explicitRoomId}… |  |
| tools/Yaat.VStrips.Web/MainView.axaml.cs:592 | `Connected — no active room yet. Waiting for one to become available...` | Connected — waiting for a room to open… |  |
| tools/Yaat.VStrips.Web/MainView.axaml.cs:596 | `Connected, found room {room.RoomId} ({room.CreatorInitials}) — joining...` | Connected — joining room {room.RoomId} ({room.CreatorInitials})… |  |
| tools/Yaat.VStrips.Web/MainView.axaml.cs:602 | `Auto-join lookup failed: {ex.Message}` | Could not look for your room — reload this page to try again ({ex.Message}) |  |
| tools/Yaat.VStrips.Web/MainView.axaml.cs:620 | `JoinRoom {roomId} returned null — room may have ended` | Room {roomId} not joined — it may have ended |  |
| tools/Yaat.VStrips.Web/MainView.axaml.cs:643 | `JoinRoom {roomId} failed: {ex.Message}` | Room {roomId} not joined: {ex.Message} |  |
| tools/Yaat.VStrips.Web/MainView.axaml.cs:650 | `server returned no flight-strips config (no scenario loaded?)` | no flight strips; load a scenario to get them |  |
| tools/Yaat.VStrips.Web/MainView.axaml.cs:651 | `{bayCount} bay(s)` | {bayCount} bays ("1 bay" for one) |  |
| tools/Yaat.VStrips.Web/MainView.axaml.cs:698 | `Reconnected — rejoining room {last.RoomId}...` | Reconnected — rejoining room {last.RoomId}… |  |
| tools/Yaat.VTdls.Web/MainView.axaml:25 | `Initializing...` | Initializing… |  |
| tools/Yaat.VTdls.Web/MainView.axaml.cs:151 | `Missing initials/ARTCC — reload /vtdls/ to sign in and set them.` | No initials or ARTCC in the page address. Open /vtdls/ again to sign in and set them. |  |
| tools/Yaat.VTdls.Web/MainView.axaml.cs:254 | `Session expired — reload this page and sign in` | Sign-in expired — reload this page and sign in |  |
| tools/Yaat.VTdls.Web/MainView.axaml.cs:354 | `Connection lost — reconnecting...` | Connection lost — reconnecting… |  |
| tools/Yaat.VTdls.Web/MainView.axaml.cs:498 | `"(same-origin)"` | "the YAAT server" |  |
| tools/Yaat.VTdls.Web/MainView.axaml.cs:500 | `Connecting to {what}...` | Connecting to {what}… |  |
| tools/Yaat.VTdls.Web/MainView.axaml.cs:502 | `Connected to {what} — looking up room...` | Connected to {what} — looking for your room… |  |
| tools/Yaat.VTdls.Web/MainView.axaml.cs:507 | `Connect failed: {ex.Message}` | Not connected — reload this page to try again ({ex.Message}) |  |
| tools/Yaat.VTdls.Web/MainView.axaml.cs:513 | `Joining room {explicitRoomId}...` | Joining room {explicitRoomId}… |  |
| tools/Yaat.VTdls.Web/MainView.axaml.cs:534 | `Connected — no active room yet. Waiting for one to become available...` | Connected — waiting for a room to open… |  |
| tools/Yaat.VTdls.Web/MainView.axaml.cs:538 | `Connected, found room {room.RoomId} ({room.CreatorInitials}) — joining...` | Connected — joining room {room.RoomId} ({room.CreatorInitials})… |  |
| tools/Yaat.VTdls.Web/MainView.axaml.cs:544 | `Auto-join lookup failed: {ex.Message}` | Could not look for your room — reload this page to try again ({ex.Message}) |  |
| tools/Yaat.VTdls.Web/MainView.axaml.cs:562 | `JoinRoom {roomId} returned null — room may have ended` | Room {roomId} not joined — it may have ended |  |
| tools/Yaat.VTdls.Web/MainView.axaml.cs:571 | `fetching TDLS state...` | loading vTDLS… |  |
| tools/Yaat.VTdls.Web/MainView.axaml.cs:578 | `JoinRoom {roomId} failed: {ex.Message}` | Room {roomId} not joined: {ex.Message} |  |
| tools/Yaat.VTdls.Web/MainView.axaml.cs:603 | `no TDLS facility accessible` | no TDLS facility to show |  |
| tools/Yaat.VTdls.Web/MainView.axaml.cs:679 | `Reconnected — rejoining room {last.RoomId}...` | Reconnected — rejoining room {last.RoomId}… |  |
