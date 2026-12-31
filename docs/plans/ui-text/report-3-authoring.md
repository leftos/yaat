# Scenario authoring: a reading of its text

**Verdict.** The authoring windows are clear where they speak of scenarios: the save conflicts, the sidecar questions and most checks say what happened and what each choice does. They fail in three places. The Yes/No questions hide that No throws edits away, the same field or file has up to six names across the tools, and the Airport Editor, the notices and the ground-graph issues talk about the program instead of the map. Ten texts are not true.

Lines are those of `X:/dev/yaat`, main, aa7337795.

## How I read it

- **Read whole**: `3-authoring.md`, 1726 rows in 123 files, before the rules. By the script's own marks 1151 of them are C# strings; I went to the source for the ones I quote and left out log text, exception texts and designer data.
- **In place**: most windows in the order of their `.axaml`. The user guide has no pictures of these windows, so I used eight captures of an earlier build in `docs/plans/yaatedit/drive-3295/`; some of what they show has been fixed since, and nothing below rests on a capture alone.
- **A gap in the extract**: the live checks, the strip checks, the gate-area messages, the notices about damaged files and the Airport Editor's issues live in `src/Yaat.Sim`, which none of the four extracts covers. They are most of the "warnings and validation messages" of this area. I read them as lines found by search in `src/Yaat.Sim/Authoring`, `AirportSidecarWriter.cs` and `LayoutValidator.cs`, not each in its place, so that part is a sample.
- **By script**: `check_text.py` over the whole extract gave 68 findings. By eye most are false alarms for a tool (a full stop on a sentence, "From" beside "To"); it pointed at nothing I had not marked. My own counts come from searches of the same rows, and each says so.
- **Looked for and not found**: "..." against "…" (all 49 lines with an ellipsis use "…"), "null" or class names in ordinary messages, and tooltips that only repeat their label, except one in the route finder.
- **Not read**: `ScenarioValidator.cs` parse reasons, vStrips and vTDLS, command answers.

**Paths.** `VM/` is `src/Yaat.Client/ViewModels/Authoring/`, `V/` is `src/Yaat.Client/Views/Authoring/`, `SA/` is `src/Yaat.Sim/Authoring/`, `SD/` is `src/Yaat.Sim/`.

## Faults, in the order a user meets them

### 1. Yes/No questions that do not say what No does

"Save your changes before exporting it?" with Yes, No and Cancel reads as if No exports what is on screen. No drops the edits and uses the last saved file; only the user guide says so. This is the one fault here that can cost someone work.

- "Save your changes to "{scenarioName}" before exporting it?" (`ScenarioBrowserPrompts.cs:268`)
- "Save your changes to "{scenarioName}" before testing it in the room?" (`ScenarioBrowserPrompts.cs:269`)
- "Save your changes to "{scenarioName}" before merging?" (`ScenarioBrowserPrompts.cs:270`)
- "Replace the running scenario? "{scenarioName}" loads in its place." (`ScenarioBrowserPrompts.cs:154`)

- **How common**: 3 of the 13 question boxes of the area use Yes and No (by eye, over every message box and dialog call). The unsaved-changes box has five wordings, and one of them says what No does.
- **Where it comes from**: the standard message box. The other ten name their buttons: "Discard and close", "Reload from disk", "Write and open".
- **Rewrite**: buttons "Save", "Discard changes" and "Cancel" under "Save your changes to "{scenarioName}" before exporting it? Discard changes exports the last saved version."

### 2. One thing under several names

Someone who fills in "Spawn delay" on the Aircraft tab has to look for "Spawn time" in Search and replace. The tools were written one by one, and each named the fields again.

| The thing | Its names | Use |
|---|---|---|
| How an aircraft starts | "Kind" (`ScenarioAircraftView.axaml:275`), "Start" (`:130`), "Start kind" and "Start detail" (`ScenarioSearchOptions.cs:18-19`), "Start Type" (`ScenarioMetrics.cs:79`), "starting-condition kind" (`ScenarioEditChecks.cs:391`) | Start kind |
| Its time | "Spawn delay" (`ScenarioAircraftView.axaml:193`), "Spawn time" (`ScenarioSearchOptions.cs:29`) | Spawn delay |
| Its filed type | "Filed type" (`ScenarioAircraftView.axaml:471`), "FP aircraft type" (`ScenarioSearchOptions.cs:23`) | Filed type |
| Its path | "Navigation path" (`ScenarioAircraftView.axaml:396`), "Nav path" (`ScenarioSearchOptions.cs:20`, `ProcedureFixupViewModel.cs:555`) | Navigation path |
| Its rules | "Rules" (`ScenarioAircraftView.axaml:436`), "Flight rules" (`SpawnPlannerWindow.axaml:66`), "Flight Rules" (`ScenarioMetrics.cs:83`) | Flight rules |
| Its destination and approach | "Destination", "Approach" (Aircraft tab); "Arrival Airport", "Expected Approach" (`ScenarioMetrics.cs:85`, `:87`) | Destination, Approach |
| Where it parks | "Parking" (field), "a parking spot" (`ScenarioEditChecks.cs:420`), "stand" (`ParkingPickerWindow.axaml.cs:30`), "gate" (`ScenarioAircraftView.axaml:306`) | stand; a "spot" is a taxi spot in the Airport Editor |
| Where its strip starts | "Starts in" and "flight strip configuration" (`FlightStripEditorWindow.axaml:109`, `:116`), "Strip bays" (General tab), "spawn bay" (`StripChecks.cs:25`, and the glossary) | Spawn bay |
| The author's copy | "working copy" (23 rows, by script), "local copies" (`ScenarioBrowserView.axaml:148`), "separate local copy" (`ImportConflictDialog.axaml.cs:33`), "downloaded copy" (`ScenarioBadgeLook.cs:35`) | working copy |
| The published scenario | "server version", "server scenario", "mirror" (`ScenarioSearchViewModel.cs:67`) | server version |
| What the student works | "Student lowest position" (`ScenarioGeneralView.axaml:321`), "Positions you work" (main window), "Lowest position worked" (glossary) | Lowest position worked |
| What the checks find | "Checks", "4 checks for …" (`ScenarioEditorViewModel.cs:207`), "No problems" (`:35`), "No new findings" (`ScenarioSearchViewModel.cs:70`), "Issues" (Airport Editor) | findings; "Checks" stays as the badge |
| A tick | "Tick", "Untick", "Checked", "unchecked", "Apply checked", "Fix selected" | tick |

**One name for two things.**

- "Start kind" is Parking, On runway or On final in Search and replace, and Departure, Arrival or Overflight in the Spawn planner (`SpawnPlannerWindow.axaml:68`, choices in `SpawnPlannerViewModel.View.cs:9`).
- "Refresh" downloads the vNAS scenarios on the toolbar, draws new callsigns and routes in Apply Route (`ApplyRouteViewModel.Refresh.cs:62`), and runs the check again in Procedure fixup.
- "Server" is vNAS on the scenario list's tab and the YAAT server in "No ARTCCs to edit on this server." (`ScenarioBrowserViewModel.cs:20`).

- **How common**: 13 things in the table and 3 names with two meanings, by eye over the whole area.
- **Where it comes from**: habit. The merge window shares its labels with the editor through `ScenarioDiff.cs`; Search, Metrics, the planner and the checks do not.
- **Rewrite**: "FP aircraft type" becomes "Filed type".

**The same generators have a second editor**, Edit Aircraft Generators, in another critic's area. It says "Active", "Max time (s)" and "Interval time (s)" where the General tab says "Enabled", "Stop" and "Every". It also gives every unit ("Bearing from (°M)", "Min altitude (ft)"), which the General tab leaves out for bearings and altitudes.

### 3. The program's own words

File names, JSON keys, ids and the names of internal steps stand where a scenario's name or a plain verb belongs. The reader cannot act on them and wonders whether something is broken.

- "mirror → new working copy" (`ScenarioSearchViewModel.cs:67`)
- "{name}: its artccId names another ARTCC; {verb} {artcc}" (`ScenarioBrowserViewModel.Import.cs:666`)
- "A scenario sidecar already exists for {newId}; it was kept." (`ScenarioBrowserViewModel.Commands.cs:273`)
- "missing; rebuilt from the server mirror and the working-copy sidecars" (`LocalScenarioStore.cs:893`)
- "Stamp a library or found route and a profile onto this aircraft" (`ScenarioAircraftView.axaml:502`)
- "Nodes[{k}] references #{arcNode.Id} which doesn't exist in layout.Nodes" (`LayoutValidator.cs:46`)

- **How common**: all 10 messages of `LayoutValidator.cs` (by script) are written for a developer and reach the Airport Editor's Issues list; one of them, the unconnected node, is reworded, and only when the node has a name. Five messages put a scenario's 26-character id where its name belongs, and five more notices about damaged files speak of the index, the mirror or the fetched body (by eye).
- **Where it comes from**: text written for the log and shown to the user as well, and names taken from the code ("mirror", "stamp").
- **Rewrite**: "server version → new working copy".

### 4. Errors with no action, no field or no next step

Many errors open well: "Couldn't read {file}: {reason}". Others leave out what was being done, which box is wrong, or what to do now.

- "{name}: {ex.Message}" (`ScenarioBrowserViewModel.Commands.cs:380`)
- "Unexported changes: {ex.Message}" (`ScenarioBrowserViewModel.cs:1283`)
- "Enter a number, 0 or more." (`ScenarioFieldText.cs:40`)
- "No position for airport {id}." (`NNumberFinderViewModel.cs:530`)
- "A warning above starts with Error:; fix the profile or the route before applying." (`ApplyRouteWindow.axaml:79`)
- "does not hold a value a scenario can read." (`ScenarioMergeViewModel.Apply.cs:512`)

- **How common**: 28 C# rows end in the exception's own message (by script); in 6 of them nothing says what failed (by eye). At `Commands.cs:380` the code has the action in hand and writes it to the log only.
- **The generator rows** are the worst place for "Enter a number, 0 or more.": it stands under a row of number boxes and names none of them; only the box's red edge does.
- **Where it comes from**: one shared text for every box, and helpers that pass the message on.
- **Rewrite**: "YAAT doesn't know where airport {id} is. Check the primary airport on the General tab." The strip editor already does this: "Set the student position on the General tab."

### 5. The fillet and movement-area texts report the generator's steps

A facility engineer sees a corner the program did not round and wants to know why and what to change. Many reasons answer with "the pass", "tangent cuts", "nodes" and "the radius floor", words the window never explains. The movement-area verdicts end in "(rule 4)" with no list of rules in the window.

- "No corner of the junction survived its tangent cuts." (`AirportEditorCornerPanel.cs:178`)
- "One arm has no tangent cut for this corner." (`AirportEditorCornerPanel.cs:185`)
- "The arms leave room only for an arc tighter than the radius floor." (`AirportEditorCornerPanel.cs:183`)
- "Not applied: the fillet pass never reaches this corner." (`AirportEditorCornerPanel.cs:358`)
- "Overridden (R F P)" (`AirportEditorRenderer.Fillet.cs:35`)
- "Movement area · {name} joins two lettered taxiways (rule 4)" (`AirportEditorMarkPanel.cs:173`)

- **How common**: 11 of the 24 reasons need the generator's own words (by eye). The others are good: "The arms are nearly parallel: a hairpin no aircraft turns through."
- **Where it comes from**: each reason is the code's name for the case, spelled out as a sentence.
- **Rewrite**: "The arms leave room only for an arc tighter than YAAT's minimum radius."

### 6. Grayed controls that do not say why

Test in Room is the button an author wants most. It is gray when there is no connection, no room or no mentor role, and nothing says which.

- "Test in Room" (`ScenarioEditorWindow.axaml:243`)
- "Pick on map" (`ScenarioAircraftView.axaml:298`)
- "Spawn planner…" (`ScenarioEditorWindow.axaml:182`)
- "Apply Route…" (`ScenarioEditorWindow.axaml:186`)
- "Merge server changes…" (`ScenarioBrowserView.axaml:109`)

- **How common**: 12 are silent, by eye: those five, Assign Gate, Route composer, Scenario metrics, N-number finder, the planner's Extend, and Delete and Apply in the Apply Route window. Seven explain themselves: Force, both strip tabs, the student's lowest position, Active runways, Show base and the merge window's Apply.
- **Where it comes from**: habit; no rule asks for it.
- **Rewrite**: a tooltip shown while Test in Room is disabled, "Needs a readable working copy selected, a room you are in, and the mentor or instructor role".

### 7. Labels cut until they mean nothing

Some labels save a few letters and lose the meaning, though their boxes have the room.

- "+ s" (`SpawnPlannerWindow.axaml:104`)
- "Past the length" (`SpawnPlannerWindow.axaml:208`)
- "Not departing" (`SpawnPlannerWindow.axaml:83`)
- "(no span)" (`ScenarioMetricsViewModel.cs:27`)
- "Rnd" (`ScenarioDiff.cs:211`)
- "Fresh copy beside" (`ScenarioMergeWindow.axaml:436`)

- **How common**: about 15, by eye; they are in the labels table.
- **Details**: "+ s" and "− s" are what the errors below them call "Jitter" and "Minus jitter". "Rnd" fits a 34-pixel column in the editor, where a tooltip explains it; the merge window repeats it as a field name with neither excuse. The Checks badge shows three bare numbers, "0 0 4".
- **Where it comes from**: lines written one at a time.
- **Rewrite**: "Past the length" becomes "If spawns run past it", under the heading Length.

### 8. Merge words shift inside one window

"Mine" and "Theirs" work as column heads, since each has its caption beside it. In sentences they do not, and in a two-way merge the counter says "difference 1 of 2" while the menu offers "Keep mine for every clash".

- "Mine changed on disk since this window opened; nothing was written." (`ScenarioMergeViewModel.Apply.cs:21`)
- "Keep mine for every clash" (`ScenarioMergeWindow.axaml:427`)
- "Take mine for everything" (`ScenarioMergeWindow.axaml:433`)
- "{Plan.AutoMergedCount} merged by themselves, {Plan.ClashCount} chosen." (`ScenarioMergeViewModel.cs:333`)
- "Compare needs a working copy on the Mine side: start one first." (`ScenarioBrowserViewModel.Merge.cs:19`)

- **How common**: 8 texts, by eye.
- **Where it comes from**: the vocabulary of version control. "Clash" and "auto-merged" are in the glossary and are clear enough to keep.
- **Rewrite**: "Your working copy changed on disk since this window opened; nothing was written. Close this window and open it again to merge the new version."

### 9. A paragraph beside a number box

The Spawn planner's minimum gap has one box and 107 words of guidance under it, always shown, in a column 360 pixels wide.

- "The minimum gap is a time between spawns at one origin, not a separation standard." (`SpawnPlannerViewModel.cs:39`)
- "Blue boxes are the controller annotation boxes (8A, 8B, 10-18)" (`FlightStripEditorViewModel.cs:93`)
- "A mark names a whole taxiway, so it cannot show a movement-area boundary partway along it:" (`AirportEditorMarkPanel.cs:39`)

- **How common**: the words, by script: 107 in the gap guidance, 45 in the strip hint, 35 in the movement-area tooltip, 28 in the planner's working-time help. Only the first is too long for its place.
- **Where it comes from**: not known; it reads like review notes kept in the label.
- **Rewrite**: in the fix list, 49 words; the distances in NM move to a tooltip.

### 10. Small things that differ for no reason

- **Capitals.** 28 rows are in Title Case by script. Seven name an editor window; the other 21 have siblings in sentence case. The Tools menu has "Route composer…" and "Apply Route…"; one right-click menu has "Zoom to feature" and "Delete Vertex".
- **Window titles.** " - " in 5 titles, " — " in 7, ":" in the Flight Strip Editor (by script).
- **Failures.** "Couldn't" in 22 rows, "Could not" in 19, of which 7 open a message; "Cannot" opens 2 (by script, openings by eye).
- **Units.** "nm" in 5 rows, "NM" in 6; "Distance nm" on the General tab and "Distance from runway (nm)" on the Aircraft tab (by script).
- **Plurals.** Two messages use "(s)"; all others have both forms.
- **Quotes.** Names stand in "straight" quotes 16 times, in 'single' ones 3 times and in “curly” ones once (by script).
- **Spelling.** "Colour" and "Centre" in 5 rows here, "Color" throughout Settings, "centerline" in the same panel as "Centre on".
- **Lower case.** 6 of the strip checks open in lower case beside others that open with a capital (by eye).
- **Where it comes from**: habit.
- **Rewrite**: "Could not rank stands: {ex.Message}" becomes "Couldn't rank the stands: {ex.Message}".

## Headings and labels to change

| Where | Now | Better | Why |
|---|---|---|---|
| Scenario list, tab | Server | vNAS (owner) | The YAAT server is also "server" |
| Scenario list, empty | No local copies yet. | No working copies yet. | The name used everywhere else |
| General | Student lowest position | Lowest position worked (owner) | The glossary's name |
| General, generators | Distance nm | Distance (nm) | Units in brackets, as on the Aircraft tab |
| General, generators | Altitude | Altitude (ft) | No unit |
| General, generators | VFR arrival bearings | Bearings (°M) | The row already says VFR arrival; true or magnetic is not said |
| General, generators | Initial VS fpm | Initial VS (fpm) | Units in brackets |
| Aircraft | Rules | Flight rules | One name |
| Aircraft | Assign Gate | Assign gate (owner) | Its window says "Assign gate" |
| Aircraft | Find Route…, Apply Route… | Find route…, Apply route… (owner) | Sentence case, as the other tools |
| Parking picker | Random, In area, From map | Anywhere, In area, On map (owner) | Three places, in one form |
| Apply Route | After Apply | After | The column beside it is "Now" |
| Apply Route | Write the route | Apply the route | Its siblings all say Apply |
| Apply Route | Refresh the selection (3) | Update the selection (3) (owner) | Refresh means download; the result line says "updated" |
| Strip editor | Starts in | Spawn bay (owner) | The checks and the glossary say spawn bay |
| Strip editor | + Move half | + Move half-strip | Half of what? |
| Merge | Fresh copy beside | Add the server version as a new copy (owner) | Says what the user gets |
| Merge, field | Rnd | Randomize interval | No room is saved here |
| Import question | This id is already in use | A scenario with this id already exists | The user thinks of scenarios |
| Import question | New id | Import as a new copy (owner) | A button is a verb |
| Spawn planner | Start kind | Traffic (owner) | It lists Departure, Arrival, Overflight |
| Spawn planner | Not departing | Leave out departures from (owner) | Matches "Leave out callsigns" |
| Spawn planner | Not arriving | Leave out arrivals at (owner) | The same |
| Spawn planner | + s, − s | Jitter + (s), Jitter − (s) | The errors call it jitter |
| Spawn planner | Graph bucket (s) | Graph step (s) | "Bucket" is a programmer's word |
| Spawn planner | Past the length | If spawns run past it | A label left hanging |
| Spawn planner | Extend | Extend planning length | Extend what? |
| Search and replace | FP aircraft type | Filed type (owner) | One name |
| Search and replace | Start detail | Parking, runway or fix (owner) | Says what it searches |
| Search and replace | Spawn time | Spawn delay (owner) | One name |
| Search and replace | Apply checked (3) | Apply ticked (3) (owner) | One word for a tick |
| Search and replace | remove | Remove | A button like the others |
| Procedure fixup | AUTO, SUGGEST, LIST, REFUSE | Rename, Suggested, By hand, Left as is (owner) | The code's names; REFUSE reads as an error |
| Procedure fixup | Why | Reason | A noun, as its neighbors |
| N-number finder | Rows: | Max rows: | It is a limit |
| N-number finder | Rebuild | Download again | What it does |
| Scenario metrics | In Air, On Ground, Rate Per Interval, Show All | In the air, On the ground, Rate per interval, Show all | Sentence case |
| Airport Editor | Open from vNAS cache… | Open from vNAS… (owner) | It asks vNAS first and uses the cache only when that fails |
| Airport Editor | Parse failed | Map can't be read | Plain words |
| Airport Editor | Centre on | Show on map | A label left hanging |
| Airport Editor, legend | Overridden (R F P) | Overridden (R radius, F force, P pins) | A key must explain its letters |
| Airport Editor, legend | Orphaned override | Override with no corner | Plain words |
| Airport Editor, legend | Ambiguous override | Override matching several corners | Plain words |

"Live session" on the General tab (`ScenarioGeneralView.axaml:345`) is a bare tick box with no tooltip. It needs a sentence on what changes in the room; I have no source for that sentence.

## For the orchestrator: texts that are not true

| Text | Where | What contradicts it |
|---|---|---|
| "Preview — nothing written yet" | `ScenarioSearchWindow.axaml:128` | A fixed header. After Apply the rows are cleared (`ScenarioSearchViewModel.Apply.cs:41`) and it still stands there, over "0 hits in 0 scenarios" and "Last apply …: saved 5" |
| "Show the airport's vNAS tower-cab image under the map" | `AirportEditorWindow.axaml:115` | USGS tiles are drawn when vNAS has no image or cannot be asked (`AirportEditorViewModel.cs:225-226`). The Settings text for the same switch says the same thing |
| "; each can be overridden." | `RouteFinderViewModel.cs:161` | From and To are read-only boxes (`RouteFinderView.axaml:93`, `:98`) |
| "Closes on Apply, Esc or a click outside." | `RouteFinderView.axaml:254` | Cancel stands beside it and also closes it (`:253`) |
| "{stand}: {reason}; assigned anyway" | `ParkingPickerWindow.axaml.cs:281` | Nothing is assigned until OK |
| "Connect to the internet and press Refresh." | `ScenarioBrowserView.axaml:193` | Shown whenever the list is empty (`:186-190`), online and during a download too |
| "Click one to go to it." | `ScenarioYaatOnlyViewModel.cs:23` | Only the tab name at the end of the row is a button (`ScenarioEditorWindow.axaml:434-443`) |
| "You changed this copy since it was downloaded." | `ScenarioBadgeLook.cs:24` | A working copy is not downloaded; it is started from a server version, which a later download never touches (glossary, "Working copy") |
| "Feature {index} has no properties." and "… has no geometry." | `AirportMapValidation.cs:172`, `:177` | Counts from 0; the Properties panel counts from 1 (`AirportEditorViewModel.cs:1635`), so it names the feature before the faulty one |
| "Open from vNAS cache…" | `AirportEditorWindow.axaml:92` | The map is fetched from vNAS; the cached copy is the fallback (`AirportMapSourceLoader.cs:234`) |

Also: the command in `IAirportEditorPrompts.cs:185` ends in a full stop, so a copied "--check." fails. `ScenarioEditChecks.cs` and `WorkingCopyExporter.cs` word the same findings twice ("not in the navdata", "not in the navigation data").

## The start of a voice guide

There is none yet. These ten rules would have prevented what I found; the number in brackets is the fault.

| | Rule | Produced today without it |
|---|---|---|
| 1 | A question's buttons are verbs, never Yes and No. If a choice drops work, the text says so. (1) | "Save your changes … before exporting it?" Yes / No / Cancel |
| 2 | A field has one name, the one on the Aircraft or General tab. Every tool reuses it, letter for letter. (2) | "FP aircraft type" |
| 3 | No text shows a file's inside: no JSON key, id, index, node number or class name. Use the scenario's name. The id goes to the log. (3) | "its artccId names another ARTCC" |
| 4 | An error is "Couldn't {do what}: {cause}." and then what to do, when something can be done. (4) | "{name}: {ex.Message}" |
| 5 | A message about a box names the box when more than one stands there. (4) | "Enter a number, 0 or more." |
| 6 | The program is "YAAT". It has no passes, generators or loaders that act by themselves. (5) | "the fillet pass refused it." |
| 7 | A disabled control has a tooltip that names what is missing. (6) | Test in Room |
| 8 | A label stands alone: a noun with its unit in brackets, or a verb with its object. An abbreviation needs a column too narrow for the word and a tooltip. (7) | "Past the length", "Rnd" |
| 9 | A help text beside a control has 50 words at most. References and exceptions go in a tooltip or the user guide. (9) | The minimum gap guidance |
| 10 | Sentence case everywhere except the names of windows called Editor; " — " in window titles; American spelling; straight double quotes round names; both plural forms, never "(s)". (10) | "Delete Vertex" beside "Zoom to feature" |

## What is good and must stay

- "Overwrite replaces the change on disk with your edits. Reload from disk drops your edits and opens the files as they are now." (`ScenarioBrowserPrompts.cs:40`)
- "Sidecar changes not written: the {listed} for {airportName} are kept only in this editor." (`IAirportEditorPrompts.cs:178`)
- "Remove {count} aircraft from this scenario? Undo brings them back." (`ScenarioBrowserPrompts.cs:76`)
- "The arms are nearly parallel: a hairpin no aircraft turns through." (`AirportEditorCornerPanel.cs:182`)
- "RAMP is apron, never movement area: it cannot be marked." (`AirportEditorMarkPanel.cs:237`)
- "No flight plan and no DA, FP or VP preset: YAAT prints no strip for this aircraft" (`FlightStripEditorViewModel.cs:89`)
- "YAAT can't park or taxi aircraft there; only runway spawns work." (`ScenarioEditChecks.cs:987`)
- "Set them in Active runways." (`ScenarioEditChecks.cs:208`)
- "Enter a time like 1:30, 1:02:30 or 130." (`ScenarioFieldText.cs:46`)

They share three things. Each names a real object (the runway, the file, the preset), each says what will happen in the room or on disk, and each ends once the fact or the next step is told. The toolbar tooltips of the Airport Editor do the same in one line with the key in brackets: "Draw a runway: click one end, then the other (R)". The import question's four lines, one for each button, are the best model here for a hard choice.

## FIX LIST

271 rows. A script confirmed that each "now" stands on the line given; a long text is quoted by its first words. "Guide" marks a text that `USER_GUIDE.md` quotes or names, by a search for its first words, so the guide changes in the same commit; short labels were not searched. "OWNER" marks a renamed feature or term, 25 rows.

No row says how a slot is filled. Where "better" has a new slot (a name for an id, a field's name), the code has to supply it. Two rows say "the Server tab"; they follow the owner's answer on that tab's name.

| File:line | Now | Better | |
|---|---|---|---|
| `V/ScenarioBrowserPrompts.cs:69` | `ButtonEnum.YesNo` | Buttons "Delete" and "Cancel" |  |
| `V/ScenarioBrowserPrompts.cs:114` | `ButtonEnum.YesNoCancel` | Buttons "Save", "Discard changes", "Cancel" |  |
| `V/ScenarioBrowserPrompts.cs:155` | `ButtonEnum.YesNo` | Buttons "Replace" and "Cancel" |  |
| `V/ScenarioBrowserPrompts.cs:268` | Save your changes to "{scenarioName}" before exporting it? | Save your changes to "{scenarioName}" before exporting it? Discard changes exports the last saved version. | Guide |
| `V/ScenarioBrowserPrompts.cs:269` | Save your changes to "{scenarioName}" before testing it in the room? | Save your changes to "{scenarioName}" before testing it in the room? Discard changes tests the last saved version. | Guide |
| `V/ScenarioBrowserPrompts.cs:270` | Save your changes to "{scenarioName}" before merging? | Save your changes to "{scenarioName}" before merging? Discard changes merges the last saved version. | Guide |
| `V/ScenarioBrowserPrompts.cs:272` | No discards them and opens the imported version. | Discard changes opens the imported version. |  |
| `V/ScenarioBrowserPrompts.cs:280` | ; its server link and merge base are deleted. | . The link to its server version is lost. | Guide |
| `VM/IRouteComposerPrompts.cs:27` | The route "{routeName}" has unsaved changes. | Save your changes to the route "{routeName}"? |  |
| `V/ScenarioSearchWindow.axaml:128` | `PreviewHeaderText` | Hide the header line once Apply has run and no rows are left (its text is ScenarioSearchViewModel.cs:58) |  |
| `VM/ScenarioSearchViewModel.cs:58` | Preview — nothing written yet | Preview: nothing is written until you apply | Guide |
| `V/AirportEditorWindow.axaml:115` | Show the airport's vNAS tower-cab image under the map | Show an aerial image under the map: the vNAS tower-cab image, or USGS imagery where vNAS has none |  |
| `VM/RouteFinderViewModel.cs:161` | ; each can be overridden. | . You can change all but From and To. |  |
| `V/RouteFinderView.axaml:254` | Closes on Apply, Esc or a click outside. | Remove the line |  |
| `V/ParkingPickerWindow.axaml.cs:281` | {candidate.Stand}: {reason}; assigned anyway | {candidate.Stand}: {reason}; OK assigns it anyway |  |
| `V/ParkingPickerWindow.axaml.cs:30` | Click a stand, then OK, or double-click it. A stand that does not fit is assigned anyway. | Click a stand, then OK, or double-click it. You can pick a stand that does not fit. |  |
| `V/ScenarioBrowserView.axaml:193` | Connect to the internet and press Refresh. | Press Refresh to download them; it needs the internet. |  |
| `VM/ScenarioYaatOnlyViewModel.cs:23` | Remove these to make the scenario ATCTrainer-compatible. Click one to go to it. | Remove these to make the scenario ATCTrainer-compatible. Click the tab name beside one to go to it. |  |
| `V/ScenarioBadgeLook.cs:24` | You changed this copy since it was downloaded. | You changed this copy since you started it from the server version. |  |
| `SA/AirportMap/AirportMapValidation.cs:172` | Feature {index} has no properties. | Feature {index + 1} has no properties. |  |
| `SA/AirportMap/AirportMapValidation.cs:177` | Feature {index} has no geometry. | Feature {index + 1} has no geometry. |  |
| `V/ScenarioBrowserView.axaml:148` | No local copies yet. | No working copies yet. |  |
| `V/ScenarioBrowserView.axaml:149` | Use New or Import to add one. | Double-click a scenario on the Server tab, or use New or Import. |  |
| `V/ScenarioBrowserView.axaml:160` | Server | vNAS | OWNER |
| `V/ScenarioEditorWindow.axaml:612` | Open a scenario from the list to edit it. | Double-click a scenario in the list to edit it. |  |
| `VM/ScenarioBrowserViewModel.cs:20` | No ARTCCs to edit on this server. | This YAAT server lists no ARTCC you may edit. | Guide |
| `V/ScenarioBadgeLook.cs:35` | This scenario is no longer on the server. Your downloaded copy is kept. | The server no longer lists this scenario. Your copy is kept. |  |
| `V/ScenarioEditorWindow.axaml:472` | Live checks: click for the list | {errors} errors, {warnings} warnings, {notes} notes: click for the list |  |
| `V/ScenarioEditorWindow.axaml:403` | YAAT-only settings: click for the list | Settings only YAAT reads: click for the list |  |
| `VM/ScenarioEditorViewModel.cs:207` | {((Findings.Count == 1) ? "check" : "checks")} for | {n} findings in {name} ("1 finding in {name}") |  |
| `V/ScenarioEditorWindow.axaml:243` | Test in Room | Add a tooltip shown while disabled: "Needs a readable working copy selected, a room you are in, and the mentor or instructor role" |  |
| `V/ScenarioEditorWindow.axaml:182` | Spawn planner… | Add a tooltip shown while disabled: "Open a scenario first" (also lines 183, 189 and 191) |  |
| `V/ScenarioEditorWindow.axaml:186` | Apply Route… | Apply route… (tooltip while disabled: "Select an aircraft first") | OWNER |
| `VM/ScenarioYaatOnlyViewModel.cs:134` | Arrival generator Enabled | Arrival generator on/off |  |
| `V/YaatOnlyBadgeStyles.axaml:8` | Needs the scenario's sidecar: a scenario that uses this is no longer ATCTrainer-compatible. | Only YAAT reads this. A scenario that uses it is not ATCTrainer-compatible. | Guide |
| `VM/ScenarioBrowserViewModel.Commands.cs:380` | {name}: {ex.Message} | Couldn't {action} {name}: {ex.Message}, with the action the call already passes for the log |  |
| `VM/ScenarioBrowserViewModel.Commands.cs:414` | {name}: {ex.Message} | Couldn't open the question about {name}: {ex.Message} |  |
| `VM/ScenarioBrowserRows.cs:50` | {artccId}: {ex.Message} | Couldn't read the scenarios of {artccId}: {ex.Message} |  |
| `VM/ScenarioBrowserViewModel.cs:1283` | Unexported changes: {ex.Message} | Couldn't check for unexported changes: {ex.Message} |  |
| `VM/ScenarioBrowserViewModel.cs:1341` | Unexported changes: {ex.Message} | Couldn't check for unexported changes: {ex.Message} |  |
| `VM/ScenarioBrowserViewModel.cs:1469` | Unexported changes: {ex.Message} | Couldn't check for unexported changes: {ex.Message} |  |
| `VM/ScenarioBrowserViewModel.Commands.cs:273` | A scenario sidecar already exists for {newId}; it was kept. | {name} already had a sidecar with YAAT-only settings; it was kept. | Guide |
| `VM/ScenarioBrowserViewModel.Import.cs:653` | A scenario sidecar already exists for {result.Id}; it was kept. | {name} already had a sidecar with YAAT-only settings; it was kept. | Guide |
| `VM/ScenarioBrowserViewModel.Import.cs:312` | The entry {entry.FullName} is larger than {MaxScenarioZipEntryBytes} bytes. | {entry.FullName} in the zip is too large to be a scenario (over {n} MB). |  |
| `VM/ScenarioBrowserViewModel.Import.cs:666` | {name}: its artccId names another ARTCC; {verb} {artcc} | {name}: written for another ARTCC; {verb} {artcc} |  |
| `VM/ScenarioBrowserViewModel.Export.cs:101` | Could not export {first.Name}: {first.Reason} | Couldn't export {first.Name}: {first.Reason} | Guide |
| `VM/ScenarioEditorViewModel.cs:253` | Couldn't open {id}: | Couldn't open {name}: …, with the scenario's name; the id only when it has none | Guide |
| `VM/ScenarioEditorViewModel.cs:839` | Couldn't open {id}: | Couldn't open {name}: …, with the scenario's name; the id only when it has none | Guide |
| `VM/ScenarioEditorViewModel.cs:872` | Couldn't open {id}: | Couldn't open {name}: …, with the scenario's name; the id only when it has none | Guide |
| `SA/LocalScenarioStore.cs:703` | ; replaced by the fetched body | ; downloaded again |  |
| `SA/LocalScenarioStore.cs:765` | its working copy {LocalFolder}/{id}.json is missing; not a working copy | its working copy is missing, so YAAT ignores this file |  |
| `SA/LocalScenarioStore.cs:842` | missing; the working copy is treated as local-only | missing; the link to the server version is lost and the copy counts as local-only |  |
| `SA/LocalScenarioStore.cs:893` | missing; rebuilt from the server mirror and the working-copy sidecars | missing; YAAT rebuilt the scenario list from the files on disk |  |
| `SA/LocalScenarioStore.cs:908` | corrupt ({reason}); kept as {kept} and rebuilt | damaged ({reason}); YAAT rebuilt the scenario list and kept the old file as {kept} |  |
| `VM/ScenarioBrowserViewModel.Merge.cs:16` | This copy has no saved base version, so every difference is yours to choose. | YAAT has no record of the version this copy started from, so you choose every difference. | Guide |
| `VM/ScenarioBrowserViewModel.Merge.cs:19` | Compare needs a working copy on the Mine side: start one first. | Compare changes a working copy, and this ARTCC has none. Double-click a scenario on the Server tab to start one. | Guide |
| `VM/ScenarioBrowserViewModel.Merge.cs:22` | These two scenarios share no saved base version, so every difference is yours to choose. | These two scenarios have no common starting version, so you choose every difference. | Guide |
| `VM/ScenarioBrowserViewModel.Import.cs:52` | The file and this scenario share no saved base version, so every difference is yours to choose. | The file and this scenario have no common starting version, so you choose every difference. |  |
| `V/ScenarioComparePickerWindow.axaml:15` | Mine is the working copy Apply writes. Theirs is the scenario it is compared with. | Mine: the working copy your choices are saved to. Theirs: the scenario to compare it with. | Guide |
| `V/ScenarioMergeWindow.axaml:427` | Keep mine for every clash | In a two-way merge: Keep mine for every difference | Guide |
| `V/ScenarioMergeWindow.axaml:430` | Keep theirs for every clash | In a two-way merge: Keep theirs for every difference |  |
| `V/ScenarioMergeWindow.axaml:433` | Take mine for everything | Take mine for everything, auto-merged changes too |  |
| `V/ScenarioMergeWindow.axaml:434` | Take theirs for everything | Take theirs for everything, auto-merged changes too | Guide |
| `V/ScenarioMergeWindow.axaml:436` | Fresh copy beside | Add the server version as a new copy | OWNER, Guide |
| `VM/ScenarioMergeViewModel.cs:333` | All differences resolved: {Plan.AutoMergedCount} merged by themselves, {Plan.ClashCount} chosen. | All differences resolved: {Plan.AutoMergedCount} auto-merged, {Plan.ClashCount} chosen. |  |
| `VM/ScenarioMergeViewModel.Apply.cs:21` | Mine changed on disk since this window opened; nothing was written. Close and reopen the comparison to merge against the new text. | Your working copy changed on disk since this window opened; nothing was written. Close this window and open it again to merge the new version. |  |
| `VM/ScenarioMergeViewModel.Apply.cs:512` | Can't apply: {field} of {callsign} does not hold a value a scenario can read. | Can't apply: {field} of {callsign} has a value YAAT can't read. Edit it, then apply again. |  |
| `VM/ScenarioMergeViewModel.Apply.cs:513` | Can't apply: {field} does not hold a value a scenario can read. | Can't apply: {field} has a value YAAT can't read. Edit it, then apply again. |  |
| `SA/ScenarioDiff.cs:211` | Rnd | Randomize interval |  |
| `V/ImportConflictDialog.axaml:15` | This id is already in use | A scenario with this id already exists |  |
| `V/ImportConflictDialog.axaml:32` | New id | Import as a new copy | OWNER |
| `V/ImportConflictDialog.axaml.cs:31` | The scenario “{question.ScenarioName}” has the id {question.ScenarioId}, which | The scenario "{name}" has the id {id}, which … (straight quotes, as in every other question) |  |
| `V/ImportConflictDialog.axaml.cs:33` | New id imports it as a separate local copy with a fresh id. | New id imports it as a separate working copy with a new id. |  |
| `V/ImportConflictDialog.axaml.cs:59` | Keep id: this file becomes the working copy of this server scenario. | Keep id makes this file the working copy of that server scenario. |  |
| `V/ScenarioGeneralView.axaml:21` | Distance nm | Distance (nm) |  |
| `V/ScenarioGeneralView.axaml:645` | Spacing nm | Spacing (nm) |  |
| `V/ScenarioGeneralView.axaml:780` | VFR arrival bearings | Bearings (°M) |  |
| `V/ScenarioGeneralView.axaml:794` | Altitude | Altitude (ft) |  |
| `V/ScenarioGeneralView.axaml:810` | Initial VS fpm | Initial VS (fpm) |  |
| `V/ScenarioGeneralView.axaml:817` | Descend to | Descend to (ft) |  |
| `V/ScenarioGeneralView.axaml:977` | Entry bearings | Entry bearings (°M) |  |
| `V/ScenarioGeneralView.axaml:991` | Exit bearings | Exit bearings (°M) |  |
| `V/ScenarioGeneralView.axaml:1005` | Altitude | Altitude (ft) |  |
| `V/ScenarioGeneralView.axaml:1020` | Exit distance nm | Exit distance (nm) |  |
| `V/ScenarioGeneralView.axaml:321` | Student lowest position | Lowest position worked | OWNER, Guide |
| `VM/ScenarioGeneralViewModel.Sidecar.cs:24` | (none) | None |  |
| `VM/ScenarioGeneralViewModel.cs:412` | the ARTCC config for {artccId} could not be read | Couldn't read the ARTCC config for {artccId}; type position ids by hand |  |
| `VM/ScenarioGeneralViewModel.cs:430` | positions of {string.Join( | couldn't read the positions of {names} |  |
| `VM/ScenarioGeneratorRowViewModel.cs:24` | Checked runs the generator between its start and stop times; unchecked turns it off. | Ticked: the generator runs between its start and stop times. Unticked: it is off. |  |
| `VM/ScenarioGeneratorRowViewModel.cs:27` | On from the start, ignoring its start and stop times (an older setting). Untick to turn it off. | Runs from the start of the scenario and ignores its start and stop times (an older setting). Untick to turn it off. |  |
| `VM/ScenarioFieldText.cs:40` | Enter a number, 0 or more. | In a generator row: "{Column}: enter a number, 0 or more." (also lines 34, 37, 43, 46 and 55) |  |
| `VM/ScenarioValidationViewModel.cs:306` | The live checks failed: {ex.Message} | The checks stopped with an error, so this scenario is not checked: {ex.Message} |  |
| `V/ScenarioAircraftView.axaml:436` | Rules | Flight rules |  |
| `V/ScenarioAircraftView.axaml:298` | Pick on map | Add a tooltip shown while disabled: "Set the aircraft's airport first" (also line 306) |  |
| `V/ScenarioAircraftView.axaml:306` | Assign Gate | Assign gate | OWNER |
| `V/ScenarioAircraftView.axaml:488` | Find Route… | Find route… | OWNER |
| `V/ScenarioAircraftView.axaml:501` | Apply Route… | Apply route… | OWNER |
| `V/ScenarioAircraftView.axaml:502` | Stamp a library or found route and a profile onto this aircraft | Fill in this aircraft from a saved or found route and a profile |  |
| `V/ParkingPickerWindow.axaml:25` | Random | Anywhere | OWNER |
| `V/ParkingPickerWindow.axaml:28` | From map | On map | OWNER |
| `VM/ScenarioAircraftViewModel.ParkingPicker.cs:144` | Navdata loading; ranking without airline tags | Navdata is still loading, so airlines' own gates are not known yet | Guide |
| `V/ParkingPickerWindow.axaml.cs:138` | Could not load the vNAS map for {airportId}: {ex.Message} | Couldn't load the vNAS map for {airportId}: {ex.Message} |  |
| `V/ParkingPickerWindow.axaml.cs:241` | Could not rank stands: {ex.Message} | Couldn't rank the stands: {ex.Message} |  |
| `V/ApplyRouteWindow.axaml:79` | A warning above starts with Error:; fix the profile or the route before applying. | Fix the line marked Error above, in the profile or the route, then preview again. |  |
| `V/ApplyRouteWindow.axaml:172` | After Apply | After |  |
| `V/ApplyRouteWindow.axaml:199` | Callsign · Route (now → after Refresh) | Callsign and route (now → after) |  |
| `V/ApplyRouteWindow.axaml:290` | Write the route | Apply the route |  |
| `VM/ApplyRouteViewModel.Refresh.cs:56` | Refresh the selection ({SelectionCount}) | Update the selection ({SelectionCount}) | OWNER, Guide |
| `VM/ApplyRouteViewModel.Refresh.cs:59` | Refresh {SelectionCount} aircraft | Update {SelectionCount} aircraft | OWNER |
| `VM/ApplyRouteViewModel.Refresh.cs:62` | Refresh | Update | OWNER |
| `VM/StampProfileEditorViewModel.cs:283` | The profile id "{Id}" can't be used as a file name. | This profile can't be saved: its id "{Id}" is not a valid file name. |  |
| `VM/StampProfileEditorViewModel.cs:318` | The profile id "{id}" can't be used as a file name. | This profile can't be deleted: its id "{id}" is not a valid file name. |  |
| `SA/Stamping/RouteStamp.cs:125` | is wake class {wake}; the profile stamps Heavy only | is wake class {wake}; this profile is for Heavy aircraft only |  |
| `VM/RouteFinderViewModel.cs:437` | Find Route failed: | Couldn't search for routes: |  |
| `V/RouteFinderView.axaml:231` | Show all navdata routes | Also list the routes only the navdata offers |  |
| `V/FlightStripEditorWindow.axaml:109` | Starts in | Spawn bay | OWNER |
| `V/FlightStripEditorWindow.axaml:116` | The bay the strip is in when the aircraft spawns (the scenario's flight strip configuration) | The bay the strip is in when the aircraft spawns. The General tab lists it under Strip bays. |  |
| `V/FlightStripEditorWindow.axaml:257` | + Move half | + Move half-strip |  |
| `V/FlightStripEditorWindow.axaml:259` | + Offset half | + Offset half-strip | Guide |
| `V/FlightStripEditorWindow.axaml:260` | + Slide half | + Slide half-strip |  |
| `V/FlightStripEditorWindow.axaml:261` | + Delete half | + Delete half-strip | Guide |
| `V/FlightStripEditorWindow.axaml:332` | Edit in Preset Commands | Edit in Preset commands | Guide |
| `VM/FlightStripEditorViewModel.cs:74` | No strip bays the student position can target. | The student position can reach no strip bay. |  |
| `VM/FlightStripEditorViewModel.cs:96` | Slot in the rack, 1 = bottom. 0 or blank appends at the top, above the strips already there. | Slot in the rack, 1 = bottom. Blank or 0 puts it on top. |  |
| `VM/FlightStripEditorViewModel.cs:366` | Enter a slot of 1 or more, or 0 or blank to append. | Enter a slot of 1 or more, or leave it blank for the top. |  |
| `VM/FlightStripEditorViewModel.HalfStrip.cs:20` | Slot in the rack, 1 = bottom. 0 or blank also puts it at the bottom (slot 1), as YAAT's HSM does. | Slot in the rack, 1 = bottom. Blank or 0 puts it at the bottom. |  |
| `VM/FlightStripEditorViewModel.HalfStrip.cs:23` | A half-strip is deleted at this time. Move the view time to create a new one. | The half-strip is deleted at exactly this time. Pick another time above to create a new one. |  |
| `VM/FlightStripEditorViewModel.HalfStrip.cs:204` | Enter a slot of 1 or more, or 0 or blank for the bottom. | Enter a slot of 1 or more, or leave it blank for the bottom. |  |
| `SA/Strips/StripChecks.cs:21` | prints when airborne and less than | Prints when airborne and less than … |  |
| `SA/Strips/StripChecks.cs:25` | spawn bay is not used for arrival strips; they print to the arrival printer | The spawn bay is not used: arrival strips print to the arrival printer |  |
| `SA/Strips/StripChecks.cs:28` | no arrival strip will print automatically | No arrival strip will print by itself |  |
| `SA/Strips/StripChecks.cs:31` | spawn bay is not used: this aircraft gets no strip at spawn | The spawn bay is not used: this aircraft gets no strip at spawn | Guide |
| `SA/Strips/StripChecks.cs:75` | spawn bay {bay} is not available to {position}; YAAT default applies | {position} has no spawn bay {bay}; the YAAT default applies | Guide |
| `SA/Strips/StripChecks.cs:100` | the strip appears in the {bayName} bay when | The strip appears in the {bayName} bay when … |  |
| `V/RouteComposerWindow.axaml:37` | Colour (hex) | Color (hex) |  |
| `VM/RouteComposerViewModel.cs:84` | The colour must be #RRGGBB. | The color must be six hex digits after a #, such as #00FF80. |  |
| `VM/RouteComposerViewModel.cs:256` | Could not load the video maps of | Couldn't load the video maps of … | Guide |
| `VM/RouteComposerViewModel.cs:320` | Could not load the video map {layer.Name} | Couldn't load the video map {layer.Name}: … | Guide |
| `VM/RouteComposerViewModel.cs:336` | The video map {layer.Name} is not cached; it needs one online open. | The video map {layer.Name} is not on this PC yet. Connect to the internet and tick it again. | Guide |
| `V/NNumberFinderWindow.axaml:29` | Rows: | Max rows: |  |
| `V/NNumberFinderWindow.axaml:57` | Rebuild | Download again |  |
| `VM/NNumberFinderViewModel.cs:70` | The scenario has no primary airport. | The scenario has no primary airport. Set one on the General tab. | Guide |
| `VM/NNumberFinderViewModel.cs:530` | No position for airport {id}. | YAAT doesn't know where airport {id} is. Check the primary airport on the General tab. |  |
| `VM/RpoSheetViewModel.cs:163` | {text}; skipped unreadable: | {text}; could not read: |  |
| `V/ScenarioMetricsWindow.axaml:40` | (departures by taxi time when set) | Departures count from their taxi time when one is set | Guide |
| `VM/ScenarioMetricsViewModel.cs:18` | Rate Per Interval | Rate per interval (the title is also the hidden-card key) | Guide |
| `VM/ScenarioMetricsViewModel.cs:21` | Hourly Rate | Hourly rate (the title is also the hidden-card key) |  |
| `VM/ScenarioMetricsViewModel.cs:27` | (no span) | (all at one time) |  |
| `VM/ScenarioMetricsViewModel.cs:65` | Total: {Result.Summary.Total} \| In Air: {Result.Summary.InAir} \| On Ground: {Result.Summary.OnGround} | Total: {n} · In the air: {n} · On the ground: {n} |  |
| `V/ScenarioMetricsWindow.axaml.cs:95` | Show All | Show all |  |
| `SA/ScenarioMetrics.cs:79` | Start Type | Start kind (these titles are also hidden-card keys) |  |
| `SA/ScenarioMetrics.cs:81` | Aircraft Type | Aircraft type | Guide |
| `SA/ScenarioMetrics.cs:83` | Flight Rules | Flight rules |  |
| `SA/ScenarioMetrics.cs:84` | Departure Airport | Departure | Guide |
| `SA/ScenarioMetrics.cs:85` | Arrival Airport | Destination | Guide |
| `SA/ScenarioMetrics.cs:86` | Primary Airport | Airport | Guide |
| `SA/ScenarioMetrics.cs:87` | Expected Approach | Approach | Guide |
| `VM/ScenarioSearchViewModel.cs:64` | open in editor (undo step, unsaved) | open in the editor: changed there, not saved | Guide |
| `VM/ScenarioSearchViewModel.cs:67` | mirror → new working copy | server version → new working copy | Guide |
| `VM/ScenarioSearchViewModel.cs:73` | write anyway | apply anyway |  |
| `VM/ScenarioSearchViewModel.cs:166` | Apply checked ({CheckedCount}) | Apply ticked ({CheckedCount}) | OWNER, Guide |
| `VM/ScenarioSearchViewModel.cs:235` | {read.Unreadable} scenario(s) could not be read and were not searched. | {n} scenarios could not be read and were not searched. ("1 scenario … was not searched.") |  |
| `VM/ScenarioSearchViewModel.Apply.cs:37` | Last apply {_context.Clock.GetLocalNow():HH:mm}: saved {saved}, skipped {routeSkipped} (route check), | Last apply {HH:mm}: {saved} changes saved, {routeSkipped} skipped by the route check, |  |
| `VM/ScenarioSearchViewModel.Apply.cs:38` | {appliedInEditor} left as an unsaved undo step in the editor | {appliedInEditor} made in the open scenario and not saved yet |  |
| `V/ScenarioSearchWindow.axaml:59` | remove | Remove |  |
| `V/ScenarioSearchWindow.axaml:80` | remove | Remove |  |
| `VM/ScenarioSearchOptions.cs:19` | Start detail | Parking, runway or fix | OWNER |
| `VM/ScenarioSearchOptions.cs:20` | Nav path | Navigation path |  |
| `VM/ScenarioSearchOptions.cs:23` | FP aircraft type | Filed type | OWNER |
| `VM/ScenarioSearchOptions.cs:25` | Rules | Flight rules |  |
| `VM/ScenarioSearchOptions.cs:29` | Spawn time | Spawn delay | OWNER |
| `VM/ProcedureFixupViewModel.cs:65` | open in editor (undo step, unsaved) | open in the editor: changed there, not saved | Guide |
| `VM/ProcedureFixupViewModel.cs:478` | Could not be analysed: {copy.Reason} | Couldn't check this scenario: {copy.Reason} |  |
| `VM/ProcedureFixupViewModel.cs:545` | `ToUpperInvariant()` | AUTO "Rename", SUGGEST "Suggested", LIST "By hand", REFUSE "Left as is" | OWNER |
| `VM/ProcedureFixupViewModel.cs:555` | Nav path | Navigation path |  |
| `VM/ProcedureFixupViewModel.cs:567` | Candidates: | Choose from: |  |
| `V/ProcedureFixupWindow.axaml:91` | Nothing changes until Fix selected | Nothing changes until you press Fix selected | Guide |
| `V/ProcedureFixupWindow.axaml:111` | Why | Reason |  |
| `V/SpawnPlannerWindow.axaml:68` | Start kind | Traffic | OWNER |
| `V/SpawnPlannerWindow.axaml:83` | Not departing | Leave out departures from | OWNER, Guide |
| `V/SpawnPlannerWindow.axaml:85` | Not arriving | Leave out arrivals at | OWNER |
| `V/SpawnPlannerWindow.axaml:104` | + s | Jitter + (s) |  |
| `V/SpawnPlannerWindow.axaml:105` | − s | Jitter − (s) |  |
| `V/SpawnPlannerWindow.axaml:149` | Graph bucket (s) | Graph step (s) | Guide |
| `V/SpawnPlannerWindow.axaml:208` | Past the length | If spawns run past it | Guide |
| `V/SpawnPlannerWindow.axaml:225` | Extend | Extend planning length |  |
| `V/SpawnPlannerWindow.axaml.cs:28` | Could not open the file picker: | Couldn't open the file picker: |  |
| `VM/SpawnPlannerViewModel.cs:39` | The minimum gap is a time between spawns at one origin, not a separation standard. | Time between spawns at one origin, not a separation standard. 60 s suits departures and terminal fixes; use 90-120 s for en route fixes, mixed speeds and starts on final. 120 s also clears the wake waits behind a heavy, and 180 s behind a super (7110.65 3-9-6f, 5-5-4). Replaces lines 39-43; the distances in NM move to a tooltip. |  |
| `VM/SpawnPlannerViewModel.cs:50` | Compress the intervals would bring same-origin spawns to {gapSec} s apart, under the {minGapSec} s minimum gap. | Compressing the intervals would put same-origin spawns {gapSec} s apart, under your {minGapSec} s minimum gap. | Guide |
| `VM/SpawnPlannerViewModel.cs:58` | leaves {freeSec} s of the {workingTimeMinutes} min working time. | leaves {m:ss} to work it; the plan asks for {workingTimeMinutes} min. |  |
| `VM/SpawnPlannerViewModel.cs:360` | Cannot write the plan file: {ex.Message} | Couldn't write the plan file: {ex.Message} |  |
| `VM/SpawnPlannerViewModel.Bands.cs:80` | Minus jitter is at least the interval: spawns in this band can change order. | The − jitter is as long as the interval or longer, so spawns in this band can change order. |  |
| `VM/SpawnPlan.cs:182` | Cannot read the plan file: {ex.Message} | Couldn't read the plan file: {ex.Message} |  |
| `VM/ProcedureFixupViewModel.cs:118` | Procedure fixup - {ArtccId} | Procedure fixup — {ArtccId} | Guide |
| `VM/ScenarioSearchViewModel.cs:128` | Search and replace - {ArtccId} | Search and replace — {ArtccId} | Guide |
| `V/NNumberFinderWindow.axaml.cs:42` | N-number finder - {scenarioName} | N-number finder — {scenarioName} | Guide |
| `V/RpoSheetWindow.axaml.cs:33` | Export RPO sheet - {viewModel.ArtccId} | Export RPO sheet — {viewModel.ArtccId} | Guide |
| `V/ScenarioMetricsWindow.axaml.cs:38` | Scenario metrics - {scenarioName} | Scenario metrics — {scenarioName} | Guide |
| `VM/FlightStripEditorViewModel.cs:578` | Flight Strip Editor: {_callsign} | Flight Strip Editor — {_callsign} | Guide |
| `V/AirportEditorWindow.axaml:92` | Open from vNAS cache… | Open from vNAS… | OWNER, Guide |
| `VM/AirportMapSourceLoader.cs:230` | {faaCode} (vNAS cache) | {faaCode} (vNAS) | OWNER |
| `VM/AirportMapSourceLoader.cs:54` | vNAS not reachable; showing the cached copy. | Couldn't reach vNAS; showing the cached copy. |  |
| `V/AirportEditorWindow.axaml:121` | Draw the ground graph the map builds over it, with its issues listed beside the map | Draw the taxi graph YAAT builds from this map, and list its issues |  |
| `V/AirportEditorWindow.axaml:184` | Probe the taxi route between two nodes: click one, then another (Esc clears) | Show the route an aircraft would taxi between two nodes: click one, then another (Esc clears) |  |
| `V/AirportEditorWindow.axaml:190` | Inspect the fillet corners the map builds: click a corner (F; Esc clears) | See how YAAT rounds a taxiway corner, and change it: click a corner (F; Esc clears) |  |
| `V/AirportEditorWindow.axaml:221` | Parse failed | Map can't be read |  |
| `V/AirportEditorWindow.axaml:502` | The radius this corner's fillet asks for; blank for the generator's own | Radius for this corner; blank for YAAT's own |  |
| `V/AirportEditorWindow.axaml:574` | Remove every override edit of this corner | Undo every change to this corner: removal, radius, force and pins |  |
| `V/AirportEditorWindow.axaml:608` | Centre on | Show on map |  |
| `V/AirportEditorWindow.axaml:611` | Centre the map on the override's saved apex | Center the map on the override's saved corner point |  |
| `V/AirportEditorWindow.axaml:1092` | Centre the map on the issue | Center the map on the issue |  |
| `VM/AirportEditorViewModel.Probe.cs:117` | Shipped ARTCC config (unsaved sidecar edits not used) | As shipped with YAAT; your unwritten sidecar edits are not used | Guide |
| `VM/IAirportEditorPrompts.cs:185` | Wrote {file}. Run the precompute check before committing: dotnet run -c Release --project tools/Yaat.PrecomputeCache -- --check. | Same text without the last full stop, which would be copied with the command |  |
| `VM/AirportEditorViewModel.cs:1347` | the map could not be validated: {ex.Message} | YAAT couldn't check this map: {ex.Message} |  |
| `VM/AirportEditorViewModel.cs:1536` | {node.Type} {node.Name} has no edges. | {node.Type} {node.Name} is not connected to any taxiway. |  |
| `SD/Data/Airport/LayoutValidator.cs:46` | references #{arcNode.Id} which doesn't exist in layout.Nodes | All ten messages of this file: a plain sentence for each code in AirportEditorIssueRows.TextOf (AirportEditorViewModel.cs:1528), with taxiway names and no node numbers; the current text stays in the log | OWNER |
| `V/AirportEditorCanvas.Draw.cs:210` | Add Parking Here | Add parking here | Guide |
| `V/AirportEditorCanvas.Draw.cs:211` | Add Spot Here | Add spot here | Guide |
| `V/AirportEditorCanvas.Draw.cs:212` | Add Helipad Here | Add helipad here | Guide |
| `V/AirportEditorCanvas.cs:1001` | Delete | Delete feature |  |
| `V/AirportEditorCanvas.cs:1012` | Delete Vertex | Delete vertex | Guide |
| `V/AirportEditorCanvas.cs:1015` | Split Taxiway Here | Split taxiway here | Guide |
| `V/AirportEditorCanvas.cs:1030` | Insert Vertex Here | Insert vertex here | Guide |
| `V/AirportEditorCanvas.cs:1036` | Split Taxiway Here | Split taxiway here | Guide |
| `V/AirportEditorRenderer.Fillet.cs:35` | Overridden (R F P) | Overridden (R radius, F force, P pins) |  |
| `V/AirportEditorRenderer.Fillet.cs:40` | Orphaned override | Override with no corner |  |
| `V/AirportEditorRenderer.Fillet.cs:41` | Ambiguous override | Override matching several corners | Guide |
| `VM/AirportEditorMarkPanel.cs:39` | A mark names a whole taxiway, so it cannot show a movement-area boundary partway along it: | A mark covers the whole taxiway. Where the movement area ends partway along it, choose the verdict for the part where aircraft call ground. Mark only an exception you have checked against the real airport. (lines 39-40) |  |
| `VM/AirportEditorMarkPanel.cs:113` | Marked: written to the sidecar's movementAreaTaxiways on Write sidecar. | Marked. File › Write sidecar saves it, under movementAreaTaxiways. |  |
| `VM/AirportEditorMarkPanel.cs:114` | Marked: written to the sidecar's nonMovementTaxilanes on Write sidecar. | Marked. File › Write sidecar saves it, under nonMovementTaxilanes. |  |
| `VM/AirportEditorMarkPanel.cs:152` | tug moves and push targets that use it change, and the airport's push-target precompute goes stale. | tug moves and push targets that use it change, and the airport's push targets must be precomputed again. |  |
| `VM/AirportEditorMarkPanel.cs:168` | Non-movement · apron (rule 1) | Non-movement · apron (drop the rule number, here and in lines 169-174) |  |
| `VM/AirportEditorMarkPanel.cs:175` | Verdict unknown (the layout did not build): this mark may or may not change it. | YAAT couldn't build the layout, so it can't tell whether this mark changes anything. |  |
| `VM/AirportEditorMarkPanel.cs:199` | Same as the inferred verdict (rule {(int)decided}): choose Inferred to drop the entry instead. | Same as YAAT's own verdict: choose Inferred and the entry is not needed. |  |
| `VM/AirportEditorMarkPanel.cs:200` | Matches the inferred verdict (rule {(int)decided}); this entry has no effect. | Same as YAAT's own verdict; this entry has no effect. |  |
| `VM/AirportEditorPropertyEditor.cs:65` | threshold is two distances in feet, end 1 - end 2 (e.g. 0 - 957) | threshold must be two distances in feet, end 1 - end 2 (e.g. 0 - 957) |  |
| `VM/AirportEditorPropertyEditor.cs:66` | noTurnoff is two lists of taxiway names ([["A"], ["B"]]) | noTurnoff must be two lists of taxiway names, such as [["A"], ["B"]] |  |
| `VM/AirportEditorPropertyEditor.cs:80` | heading is a whole number from 0 to 360 | heading must be a whole number from 0 to 360 |  |
| `VM/AirportEditorPropertyEditor.cs:82` | circular is true or false | circular must be true or false |  |
| `VM/AirportEditorPropertyEditor.cs:84` | turnoff is left or right | turnoff must be left or right |  |
| `VM/AirportEditorCornerPanel.cs:111` | Why | Reason |  |
| `VM/AirportEditorCornerPanel.cs:176` | The pass does not fillet this intersection: a same-name bend, a lone runway edge or a centerline projection. | YAAT rounds no corner at this kind of junction: a bend in one taxiway, a lone runway edge or a point on a runway centerline. |  |
| `VM/AirportEditorCornerPanel.cs:178` | No corner of the junction survived its tangent cuts. | No corner of this junction leaves room for an arc. |  |
| `VM/AirportEditorCornerPanel.cs:179` | Both arms reach the same next node. | Both arms lead to the same next point. |  |
| `VM/AirportEditorCornerPanel.cs:183` | The arms leave room only for an arc tighter than the radius floor. | The arms leave room only for an arc tighter than YAAT's minimum radius. |  |
| `VM/AirportEditorCornerPanel.cs:184` | The tangent cuts leave too tight an arc, so the corner gets a straight connector. | There is only room for an arc that is too tight, so YAAT joins the arms with a straight line. |  |
| `VM/AirportEditorCornerPanel.cs:185` | One arm has no tangent cut for this corner. | YAAT found no point on one arm where this arc could start. |  |
| `VM/AirportEditorCornerPanel.cs:186` | The two tangent cuts fall on the same point. | The arc would start and end at the same point. |  |
| `VM/AirportEditorCornerPanel.cs:188` | An end of the arc found no node when it was built. | One end of the arc meets no point of the taxiway. |  |
| `VM/AirportEditorCornerPanel.cs:192` | The forced cut would leave too short a straight before the next junction's cut. | The forced arc would end too close to the next junction's arc. |  |
| `VM/AirportEditorCornerPanel.cs:197` | A pinned tangent point overlaps the next junction's cut on their shared arm. | A pinned tangent point runs into the next junction's arc on the arm they share. |  |
| `VM/AirportEditorCornerPanel.cs:232` | Fillet this corner where the generator skips it. | Round this corner although YAAT skipped it. |  |
| `VM/AirportEditorCornerPanel.cs:269` | It already has a fillet. | it already has a fillet. |  |
| `VM/AirportEditorCornerPanel.cs:358` | Not applied: the fillet pass never reaches this corner. | Not applied: YAAT rounds no corner at this junction. |  |
| `VM/AirportEditorCornerPanel.cs:404` | the fillet pass refused it. | YAAT could not build it. |  |
| `VM/AirportEditorViewModel.Fillets.cs:170` | Fillet overrides not written: the last check of the map failed. | Fillet overrides were not written: YAAT couldn't check the map. Fix its errors, then write again. | Guide |
| `VM/AirportEditorViewModel.Fillets.cs:204` | rejected fillet override(s) | rejected fillet overrides ("1 rejected fillet override") | Guide |
| `VM/AirportEditorViewModel.Fillets.cs:555` | Unforce fillet | Stop forcing fillet |  |
| `SA/ScenarioEditChecks.cs:304` | The command does not parse: | YAAT can't read this command: {reason} |  |
| `SA/ScenarioEditChecks.cs:391` | Unknown starting-condition kind '{kind}' | Unknown start kind '{kind}' |  |
| `SA/ScenarioEditChecks.cs:420` | a parking spot | a stand | Guide |
| `SA/ScenarioEditChecks.cs:575` | Not checked: a @GATE or stand-prefix destination is not routed yet | Not checked: YAAT does not check a @GATE or stand-prefix destination here |  |
| `SA/ScenarioEditChecks.cs:591` | The TAXI does not route from the aircraft's start: | No taxi route from the aircraft's start: {reason} |  |
| `SA/ScenarioEditChecks.cs:715` | YAAT doesn't recognise type | YAAT doesn't recognize type {type}; … | Guide |
| `SA/ScenarioEditChecks.cs:821` | YAAT doesn't recognise minimum rating | YAAT doesn't recognize the minimum rating "…". |  |
| `SA/ScenarioEditChecks.cs:867` | Direct-to "{directTo}" does not resolve; generated arrivals skip it. | YAAT doesn't know the Direct to fix "{directTo}"; generated arrivals skip it. |  |
| `SA/ScenarioEditChecks.cs:888` | Exit distance is inside the spawn ring; a transit spawned beyond it is deleted at once. | Exit distance is shorter than the spawn distance: an overflight that spawns beyond it is deleted at once. |  |
| `SA/ScenarioEditChecks.cs:1021` | Parking spot "{spot}" isn't on the vNAS ground map for {airport} | Stand "{spot}" isn't on the vNAS ground map for {airport}; … | Guide |
| `VM/ScenarioMergeFieldEditors.cs:532` | The command does not parse: | YAAT can't read this command: {reason} |  |
| `SA/WorkingCopyExporter.cs:234` | does not parse ( | {AircraftId}: YAAT can't read the preset command "{Command}" ({reason}) |  |
| `SA/WorkingCopyExporter.cs:526` | is not in the navigation data | {AircraftId}: the procedure {ProcedureId} is not in the navdata |  |
