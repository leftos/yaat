# Authoring checks and notices: a reading of their text

**Verdict.** The live checks, the gate-area messages and the save refusals are mostly good: they name the aircraft, the stand or the file and say what happens. The rest reads as text written for a log: file indexes, enum names, ids and node numbers stand where a scenario, a bay or a taxiway should. Three texts are not true, and one of them, the notice after a full export, says that settings were kept in a file that does not hold them. Fix that one first.

Lines are those of `X:/dev/yaat`, main, aa7337795.

## How I read it

- **Read whole**: `5-authoring-checks.md`, 591 rows from 55 files, before any rule. 11 rows are log templates (by script). For the rest I read the source around each row.
- **In place**: the strings reach the screen through the client. I followed the live checks, the strip checks, the store's notices, the export and import notices, Apply route, Find route, the merge window and the Airport Editor's issue list to the code that shows them. The user guide has no pictures of these windows, and I did not run the app.
- **Left out as not shown**: `AirportMap/MapEdits.cs`, `AirportMap/SnapEngine.cs` and `ScenarioMetrics.cs:58` (exceptions for a programmer), the phrases `FiledCruiseAltitude.cs` and `PreferredRouteSource.cs` match in FAA data, and `PublishedRouteInfo.cs:44`, which nothing in `src` uses. `ScenarioArwyTriggers.cs:154` goes to a list the client does not read.
- **Shared with command answers**: `StripPreconditions.cs` words the refusals of live strip commands too. The issue leaves command answers out, so I left those lines alone.
- **Not read**: the reasons that other files put into these texts, except by a search (`ScenarioValidator`, the taxi route search, `ScenarioLoader`, the scenario sidecar's reader and writer).
- **Rules' script**: `check_text.py` gave 14 findings. By eye none is a fault; most pair two halves of one line.
- **The guide**: the brief says there is none. `docs/ui-text.md` was committed while I was reading (9cabb541f, which changes no source line) and has been edited since; I judged it as it stood at the end. The fix list follows it, also where report 3 differs: "Could not", never "Couldn't", and nm in lower case. The owner's rulings stand in YAAT-4675 (the app's UI text reads clearly and in one voice), which I could not open from here.
- **Looked for and not found**: "null" in a text, a tooltip that repeats its label, jokes, blame, a count written "(s)" outside `LayoutValidator.cs:258`.

**Paths.** `SA/` is `src/Yaat.Sim/Authoring/`, `SD/` is `src/Yaat.Sim/`, `VM/` is `src/Yaat.Client/ViewModels/Authoring/`.

## For the orchestrator: texts that are not true

| Text | Where | What contradicts it |
|---|---|---|
| "Kept YAAT-only parts: …" | `SA/WorkingCopyExporter.cs:276` | It lists every YAAT-only part of the scenario merged with its sidecar (`:88`). A full export writes the copy's own text alone (`:97`), so each part that only the sidecar holds is named as kept and is not in the file. The next sentence says so without naming one. |
| "only runway spawns work." | `SA/ScenarioEditChecks.cs:987` | Airborne starts load too. `SD/Scenarios/ScenarioLoader.cs:586-592` places one with or without a map; only a Parking start is put off for a missing map (`:790-793`). |
| "(facility must enable arrival strips)" | `SA/Strips/StripChecks.cs:21` | The text is shown only when the strip goes to the arrival printer (`:268`), and that is chosen only when the facility has arrival strips on (`SA/Strips/StripSpawnDefault.cs:173-176`, `EnableArrivalStrips`). It sends the reader to check a thing already done. |
| "specify bay: {locations}" | `SA/Strips/HalfStripState.cs:182` | `:181` fills it with the bay's id and a rack counted from 0. Commands take the bay's name and count racks from 1 (`docs/CONTEXT.md`, "Rack"). The live command has the same fault (`SD/Simulation/Strips/StripCommandHandler.cs:1626`). |

"No export was recorded" (`SA/LocalScenarioStore.cs:415`) is true and misleads: the file has been written by then (`VM/ScenarioExportViewModel.cs:44-45`). The reader takes it for a failed export. Report 3 has the feature numbers that count from 0 (`SA/AirportMap/AirportMapValidation.cs:172`, `:177`).

**Code that reads these texts.** A change of wording breaks something in four places:

- `SD/Data/Airport/LayoutValidator.cs`: `AirportMapValidation.cs` finds the place of an issue by reading "#123" out of the message (`NodeIdRegex`). Leave the file as it is and word each code in `AirportEditorIssueRows.TextOf` (`VM/AirportEditorViewModel.cs:1528`).
- `SA/Strips/StripChecks.cs:305-306` looks for "No half-strip matching " and "Multiple half-strips match " at the start of a message. It changes with `HalfStripState.cs:182`.
- `SA/Stamping/RouteStamp.cs:390`: the Apply route window sorts and blocks on the leading "Error:".
- `VM/FlightStripEditorViewModel.cs:632-633` adds ". " after two of the strip texts.

## Faults, in the order a user meets them

### 1. A notice that says "kept" and "not in the file" at once

After a full export the author reads that taxi times and RPO notes were kept, sends the file, and the other side has none of them.

- "Kept YAAT-only parts:" (`SA/WorkingCopyExporter.cs:276`)
- "Its YAAT-only settings in the sidecar are not in the exported file." (`SA/WorkingCopyExporter.cs:279`)
- "only runway spawns work." (`SA/ScenarioEditChecks.cs:987`)
- "(facility must enable arrival strips)" (`SA/Strips/StripChecks.cs:21`)

- **How common**: 3 false texts in this area, by eye, and the misleading "No export was recorded".
- **Where it comes from**: one list of parts is built from the scenario merged with its sidecar and used for a file that is written from the copy alone.
- **Rewrite**: "Kept in the file, though only YAAT reads them: {parts}. Not in the exported file, because only the scenario sidecar holds them: {parts}."

### 2. The program's own words

The guide's rule against words of the code is broken most here. An author cannot tell an index from a mirror, and an engineer who fixes a map cannot find node 412.

- "Nodes[{k}] references #{arcNode.Id} which doesn't exist in layout.Nodes" (`SD/Data/Airport/LayoutValidator.cs:46`)
- "missing: the index lists it but the file is gone" (`SA/LocalScenarioStore.cs:593`)
- "it holds no mirror list" (`SA/LocalScenarioStore.cs:922`)
- "The {point.Kind} point is missing its fields." (`SA/Routes/RoutePointResolver.cs:96`)
- "an external strip step is not written by the editor" (`SA/Strips/StripCommandText.cs:64`)
- "{Label(template.Kind)} {template.Old}: {ids[0]} at {template.Airport} comes only from an ARTCC fragment; choose by hand" (`SA/ProcedureFixup.cs:132`)

- **How common**: all 10 messages of `LayoutValidator.cs`, and 8 of the 16 texts about damaged files in `LocalScenarioStore.cs` name the index, the mirror, the fetched body, local-only or a JSON object (both by eye).
- **Where it comes from**: text written for the log and shown to the user as well.
- **Rewrite**: "Taxiway {name}: the corner turns {turn}° on a radius of only {radius} ft."

The Issues list also shows "unknown feature type" with nothing before it: `SA/AirportMap/AirportMapValidation.cs:106` has the feature's name and number in hand and drops both.

### 3. Names from the code in a slot

The sentence is fine and the slot is not: it prints "A OnRunway start needs a runway" and "Condition 2 (FlightPlanAircraftType)". The window beside it says "On runway" and "FP aircraft type".

- "A {kind} start needs {MemberLabel(member)}" (`SA/ScenarioEditChecks.cs:398`)
- "Condition {i + 1} ({condition.Field})" (`SA/ScenarioSearch.cs:372`)
- "The {aircraft.StartingConditions.Type} start has no navigation path." (`SA/ScenarioSearchFields.cs:82`)
- "{step.Kind} strip steps are read-only" (`SA/Strips/StripCommandText.cs:109`)

- **How common**: 11 texts, by eye.
- **Where it comes from**: a template whose slot takes the enum value. The labels exist (`VM/ScenarioAircraftViewModel.Detail.cs:233-236`, `VM/ScenarioSearchOptions.cs`).
- **Rewrite**: "Start kind On runway needs a runway."

### 4. An id where a name belongs

Scenario, bay and generator ids are 26 characters that nobody can look up.

- "holds scenario {bodyId}, not {id}" (`SA/LocalScenarioStore.cs:636`)
- "working copy {copyId} was written meanwhile" (`SA/LocalScenarioStore.Authoring.cs:459`)
- "spawn bay {bay} is not available to {position}; YAAT default applies" (`SA/Strips/StripChecks.cs:75`)
- "VFR arrival generator {part.Name}" (`SA/WorkingCopyExporter.cs:313`)
- "{m.BayId}/{m.Rack}" (`SA/Strips/HalfStripState.cs:181`)

- **How common**: 10 texts, by eye.
- **Where it comes from**: the simulation library has the id and leaves the name to the client, which does not add it. `VM/ScenarioBrowserRows.cs:59` heads every notice with a file name that is an id.
- **Rewrite**: "{position} has no spawn bay {bay name}; the YAAT default applies."

### 5. The same finding in several wordings

The checks list and the export notice judge the same scenario by the same rules and word it apart. Missing navdata has five sentences.

- "Navigation data is not loaded, so no procedure can be checked." (`SA/ProcedureFixup.cs:21`)
- "Navdata not loaded: the scenario was not checked." (`SA/ScenarioEditChecks.cs:200`)
- "navdata not loaded" (`SA/Routes/RoutePointResolver.cs:38`)
- "is not in the navigation data" (`SA/WorkingCopyExporter.cs:526`)
- "is not in the navdata" (`SA/ScenarioEditChecks.cs:330`)

- **How common**: navdata not loaded in 5 wordings; 3 of the 5 findings that the checks and the export share differ; "stand", "parking spot" and "Parking" for one thing; "ground map", "airport map" and "layout" for another (all by eye). The search tool also says "server scenario" where the rest says "server version".
- **Where it comes from**: each file words its own.
- **Rewrite**: "Navdata is not loaded, so no procedure can be checked."

### 6. Merge rows that cannot be told apart

In the merge window each differing field is a row of its own. Two rows under one generator both read "Distance nm", and the author has to guess which is the initial distance and which the maximum. On the General tab the same label heads a pair of boxes, where it is right.

- "("initialDistance", "Distance nm")" (`SA/ScenarioDiff.cs:205`)
- "("maxDistance", "Distance nm")" (`SA/ScenarioDiff.cs:206`)
- "("autoTrackConfiguration/clearedAltitude", "Auto-track")" (`SA/ScenarioDiff.cs:219`)
- "("facilityId", "Position")" (`SA/ScenarioDiff.cs:83`)

- **How common**: 8 labels cover 21 fields, by eye over the whole table: Position 3, Auto-track 6, and Distance, Altitude, Bay, VFR arrival bearings, Entry bearings and Exit bearings 2 each.
- **Where it comes from**: labels taken from the General tab, where one label serves two boxes.
- **Rewrite**: "Initial distance (nm)" and "Max distance (nm)".

### 7. A text that repeats what stands before it

Find route puts the source's name in front, the export its path, the notice its scenario. The text behind says it again: "csko: csko did not answer the route search".

- "csko did not answer the route search" (`SA/Routes/CskoRouteSource.cs:109`)
- "Preferred routes unavailable: {reason}" (`SA/Routes/PreferredRouteSource.cs:239`)
- "Refusing to write the airport map to {path}: it is inside the vNAS airport cache ({cacheDir}), which only the downloader writes." (`SA/AirportMap/GeoJsonMapWriter.cs:64`)
- "The working copy is not a readable scenario:" (`SA/WorkingCopyExporter.cs:340`)

- **How common**: 5 csko texts, 3 for the preferred routes, both cache refusals and one export refusal, by eye.
- **Where it comes from**: the text is written in one library and its lead in another.
- **Rewrite**: "no answer to the route search; showing its last saved reply".

### 8. No cause, or one that misleads

"The check failed" reads as if the scenario had failed the check. In truth YAAT hit an error and nothing is known.

- "Not checked: the check failed ({ex.Message})" (`SA/ScenarioEditChecks.cs:453`)
- "no arrival strip will print automatically" (`SA/Strips/StripChecks.cs:28`)
- "No export was recorded: the working copy is corrupt, {reason} ({path})." (`SA/LocalScenarioStore.cs:415`)
- "invalid id" (`SA/ScenarioDownloader.cs:73`)

- **How common**: 4 rows say "the check failed" (by script); 3 more texts leave out a cause the code has at hand (by eye).
- **Where it comes from**: lines written one at a time.
- **Rewrite**: "Not checked: YAAT hit an error in this check. The log has the details."

### 9. Small marks

- "The aircraft type {m.ActualType} differs from the filed type {m.FiledType}" (`SA/ScenarioEditChecks.cs:317`)
- "Min altitude is above max altitude." (`SA/ScenarioEditChecks.cs:909`)
- "'{pattern}' matches no stand in this layout." (`SA/Gates/GateAreaRules.cs:331`)
- "YAAT doesn't recognise type {type}; it will fly with generic jet performance." (`SA/ScenarioEditChecks.cs:715`)

- **Full stops.** Of the 37 texts in `ScenarioEditChecks.cs`, 17 end in one and 20 do not (by eye). Two findings on one field are joined by "; " (`VM/ScenarioValidationViewModel.cs`), which gives "performance.; The aircraft type".
- **Quotes.** Names stand in 'single' quotes in 20 rows and in "double" ones in 9 (by script).
- **Case.** 6 strip findings open in lower case beside others that open with a capital (by eye).
- **Units.** "nm" in 7 rows, "NM" in 3; "ft" and "nm" are glued to the number in 3 of the strip editor's locked rows (by eye).
- **Spelling.** 4 rows are British: "recognise" twice, "neighbours'", "neighbouring" (by script).
- **Where it comes from**: habit.
- **Rewrite**: "YAAT doesn't recognize type {type}; it will fly with generic jet performance."

## Headings and labels to change

| Where | Now | Better | Why |
|---|---|---|---|
| Merge, generators | Distance nm (twice) | Initial distance (nm), Max distance (nm) | Two rows, one name |
| Merge, generators | Altitude (twice) | Min altitude (ft), Max altitude (ft) | The same |
| Merge, generators | VFR arrival bearings (twice) | Bearing from (°M), Bearing to (°M) | The same |
| Merge, generators | Entry bearings, Exit bearings (twice each) | Entry bearing from, Entry bearing to, Exit bearing from, Exit bearing to, each with (°M) | The same |
| Merge, generators | Auto-track (five fields) | Auto-track position, handoff delay (seconds), scratchpad, interim altitude, cleared altitude | The same |
| Merge, generators | Spacing nm, Initial VS fpm, Descend to, Exit distance nm | Spacing (nm), Initial VS (fpm), Descend to (ft), Exit distance (nm) | Unit in brackets |
| Merge, ATC positions | Position (three fields) | Position's ARTCC, Position's facility, Position | Two rows, one name |
| Merge, strip bays | Bay (twice) | Facility, Bay | The same |
| Merge, aircraft | Kind | Start kind (owner) | Kind of what? |
| Merge, aircraft | Parking | Stand (owner) | The checks say stand |
| Merge, aircraft | Rules | Flight rules | One name |
| Scenario metrics | On Runway, On Final | On runway, On final | Sentence case |
| Scenario metrics | Arr / Overflights | Arrivals and overflights | An abbreviation with room to spare |
| Gate area, size | Estimate (no maxAdg) | Not set: YAAT estimates it from the stand spacing (owner) | A JSON key |

## The voice guide

`docs/ui-text.md` would have prevented faults 2 to 5 and 7. Three things in it need work for this area:

| The guide now | What it produces here | What it should say |
|---|---|---|
| `.claude/rules/client-ui.md` loads it for `src/Yaat.Client*/**`, the web tools and `.axaml` files | Whoever edits these 55 files never sees it: they all stand in `src/Yaat.Sim`. This is the largest finding here | Add `src/Yaat.Sim/Authoring/**`, `src/Yaat.Sim/Data/AirportSidecarWriter.cs` and `src/Yaat.Sim/Data/Airport/LayoutValidator.cs` to its paths |
| "How the client's text is written" | A writer in the library thinks it is not meant | "… and the checks and notices the simulation library writes for it" |
| "no JSON key" | The gate-area messages lose the one word the engineer has to search for in the sidecar | Add: a key is named only where the user edits that file by hand, beside plain words |

**Rules to add**, for checks and notices:

1. A finding says what is wrong, with the value, in one sentence with a full stop. A second sentence says where to set it. (9)
2. "Not checked: " opens a finding only when YAAT did not look, and the reason follows. It never says that a check failed. (8)
3. One finding has one text, written once and used by the editor, the merge window and the export. (5)
4. A slot takes the label the window shows, never the value the code holds. A scenario, a bay and a generator are named, never numbered by id. (3, 4)
5. A row that stands alone has a label that stands alone. (6)
6. A notice about a list says what is in it, one sentence for each fate: kept, left out, not in the file. (1)
7. A text that says YAAT cannot do something says what still works, and the list is complete. (1)

**Rules that work and must stay**: "A text placed into a template does not repeat the template's lead", "A count has a singular", and the pattern "Could not {do what}: {cause}." and then what to do.

## What is good and must stay

- "'{code}' looks like an IATA two-letter code. Use the ICAO three-letter code (for example UAL)." (`SA/Gates/GateAreaRules.cs:124`)
- "Keep it only if the airport's gate chart says these stands take ADG {declared}; otherwise split the area." (`SA/Gates/GateAreaRules.cs:214`)
- "Set them in Active runways." (`SA/ScenarioEditChecks.cs:208`)
- "both name stand {stand} at {claim.Airport}" (`SA/ScenarioEditChecks.cs:619`)
- "The sidecar was saved, the scenario file was not: it changed on disk since it was opened ({path})." (`SA/ScenarioEditSession.cs:797`)
- "VFR cruise {altitude} ft does not fit magnetic course {courseText} (14 CFR 91.159)" (`SA/Stamping/RouteStamp.cs:621`)
- "{callsign}: listed {listed[callsign].Count} times; the last note given is used" (`SA/NotesSheet.cs:128`)
- "it was left untouched. Fix it by hand, then write again." (`SD/Data/AirportSidecarWriter.cs:711`)

They name the thing in the reader's own terms, give the figure or the paragraph that decides it, and say what YAAT did or what to do next. The sidecar refusals all end on the same words, which is right: the reader learns once that the file is safe. "Kept as written" in Procedure fixup does the same.

## FIX LIST

186 rows. A script confirmed that each "now" stands on the line given; a long text is quoted by a part of it. "Guide" marks a text that `USER_GUIDE.md` quotes, by a search for its words, 20 rows. "OWNER" marks a renamed feature or term, 18 rows. "Replaces report 3" marks a line that is in its list too, 14 rows; its other 21 rows for these files stand as they are.

Text in brackets after a rewrite is a note. Where "better" has a new slot (a name for an id, a label for an enum value), the code has to supply it. An {ex.Message} slot is kept where the reader can act on it (a file in use, no connection, the line of a broken file, a bad search pattern), as the guide allows; in the four failed checks it goes to the log.

| File:line | Now | Better | |
|---|---|---|---|
| `SA/WorkingCopyExporter.cs:196` | Refusing to export to {path}: it is inside the vNAS cache | {path} is inside YAAT's vNAS cache ({cacheDir}), where only downloads are written. Choose another folder. |  |
| `SA/WorkingCopyExporter.cs:273` | Dropped YAAT-only parts: | Left out, because only YAAT reads them: {dropped}. |  |
| `SA/WorkingCopyExporter.cs:276` | Kept YAAT-only parts: | Kept in the file, though only YAAT reads them: {the parts the copy's own text holds}. |  |
| `SA/WorkingCopyExporter.cs:279` | Its YAAT-only settings in the sidecar are not in the exported file. | Not in the exported file, because only the scenario sidecar holds them: {sidecarParts and settings}. (one sentence for lines 279 and 282) | Guide |
| `SA/WorkingCopyExporter.cs:282` | Dropped YAAT-only parts: | Folded into line 279's sentence |  |
| `SA/WorkingCopyExporter.cs:304` | student lowest position | lowest position worked {code} | OWNER; Guide |
| `SA/WorkingCopyExporter.cs:313` | VFR arrival generator {part.Name} | VFR arrival generator {row number}, as the Checks list counts them |  |
| `SA/WorkingCopyExporter.cs:314` | overflight generator {part.Name} | overflight generator {row number} |  |
| `SA/WorkingCopyExporter.cs:315` | live session flag | live session |  |
| `SA/WorkingCopyExporter.cs:316` | enabled flag of aircraft generator {part.Name} | arrival generator {row number} on/off |  |
| `SA/WorkingCopyExporter.cs:340` | The working copy is not a readable scenario: | the working copy can't be read as a scenario: {ex.Message} (it follows "{name}: not exported: ") |  |
| `SA/WorkingCopyExporter.cs:533` | the nearest transition fix is {sub.NewFix} | {sub.AircraftId}: {sub.OldFix} is not on {sub.ProcedureId}; the nearest transition fix, {sub.NewFix}, replaces it |  |
| `VM/ScenarioValidationViewModel.cs:33` | string.Join("; ", all.Select(i => i.Message)) | Join with a line break, so that a finding of two sentences does not run into the next |  |
| `SA/ScenarioEditChecks.cs:200` | Navdata not loaded: the scenario was not checked. | Not checked: navdata is not loaded. | Guide |
| `SA/ScenarioEditChecks.cs:304` | The command does not parse: | YAAT can't read this command: {reason}. (trim the reason's own full stop) | replaces report 3 |
| `SA/ScenarioEditChecks.cs:317` | differs from the filed type | The same text with a full stop |  |
| `SA/ScenarioEditChecks.cs:330` | is not in the navdata | The same text with a full stop |  |
| `SA/ScenarioEditChecks.cs:337` | The procedure {issue.ProcedureId} is now | The same text with a full stop | Guide |
| `SA/ScenarioEditChecks.cs:342` | {newFix} replaces it | the nearest transition fix, {newFix}, replaces it (line 343 ends in a full stop) |  |
| `SA/ScenarioEditChecks.cs:360` | aircraft have the callsign | The same text with a full stop |  |
| `SA/ScenarioEditChecks.cs:374` | Auto-track needs a position | The same text with a full stop |  |
| `SA/ScenarioEditChecks.cs:391` | Unknown starting-condition kind '{kind}' | Unknown start kind "{kind}". | replaces report 3 |
| `SA/ScenarioEditChecks.cs:398` | A {kind} start needs {MemberLabel(member)} | Start kind {label} needs {MemberLabel(member)}. The label is the one the Aircraft tab shows ("On runway"). |  |
| `SA/ScenarioEditChecks.cs:403` | A {kind} start needs an airport | Start kind {label} needs an airport. |  |
| `SA/ScenarioEditChecks.cs:453` | Not checked: the check failed ({ex.Message}) | Not checked: YAAT hit an error in this check. The log has the details. |  |
| `SA/ScenarioEditChecks.cs:484` | is not in the ARTCC's config or its neighbours' | {positionId} is not a position of this ARTCC or its neighbors. |  |
| `SA/ScenarioEditChecks.cs:513` | Not checked: the check failed ({ex.Message}) | Not checked: YAAT hit an error in this check. The log has the details. |  |
| `SA/ScenarioEditChecks.cs:559` | Not checked: the aircraft is not placed ({reason}) | Not checked: YAAT can't place this aircraft ({reason}). |  |
| `SA/ScenarioEditChecks.cs:570` | Not checked: no airport map | Not checked: no ground map for the airport. |  |
| `SA/ScenarioEditChecks.cs:575` | Not checked: a @GATE or stand-prefix destination is not routed yet | Not checked: YAAT does not check a @GATE or stand-prefix destination here. | replaces report 3 |
| `SA/ScenarioEditChecks.cs:591` | The TAXI does not route from the aircraft's start: | No taxi route from the aircraft's start: {reason}. (trim the reason's own full stop) | replaces report 3 |
| `SA/ScenarioEditChecks.cs:619` | both name stand | The same text with a full stop | Guide |
| `SA/ScenarioEditChecks.cs:715` | YAAT doesn't recognise type {type}; it will fly with generic jet performance. | YAAT doesn't recognize type {type}; it will fly with generic jet performance. | replaces report 3; Guide |
| `SA/ScenarioEditChecks.cs:812` | Student lowest position {AtcPositionLevels.Code(lowest)} is above | Lowest position worked ({lowest}) is above the student position {callsign} ({own}); the room ignores it. (lines 812-813) | OWNER; Guide |
| `SA/ScenarioEditChecks.cs:821` | YAAT doesn't recognise minimum rating | YAAT doesn't recognize the minimum rating "{MinimumRating}". | replaces report 3 |
| `SA/ScenarioEditChecks.cs:831` | Name doesn't start with an | The name doesn't start with a prefix like "S1-OAK", so the facility filter in Load Scenario lists it under "Unknown". |  |
| `SA/ScenarioEditChecks.cs:867` | does not resolve; generated arrivals skip it. | YAAT doesn't know the Direct to fix "{directTo}"; generated arrivals skip it. | replaces report 3 |
| `SA/ScenarioEditChecks.cs:873` | Not checked: the check failed ({ex.Message}) | Not checked: YAAT hit an error in this check. The log has the details. |  |
| `SA/ScenarioEditChecks.cs:888` | Exit distance is inside the spawn ring; a transit spawned beyond it is deleted at once. | Exit distance is not beyond max distance: an overflight that spawns past it is deleted at once. | replaces report 3 |
| `SA/ScenarioEditChecks.cs:922` | Scenario has no aircraft and no generators. | The scenario has no aircraft and no generators. |  |
| `SA/ScenarioEditChecks.cs:955` | Not checked: the check failed ({ex.Message}) | Not checked: YAAT hit an error in this check. The log has the details. |  |
| `SA/ScenarioEditChecks.cs:987` | YAAT can't park or taxi aircraft there; only runway spawns work. | vNAS has no ground map for {airport}. YAAT can't park or taxi aircraft there; runway and airborne starts still work. | Guide |
| `SA/ScenarioEditChecks.cs:991` | could not be fetched. | Not checked: could not download the ground map for {airport}. |  |
| `SA/ScenarioEditChecks.cs:995` | could not be read ({result.Error}). | Not checked: could not read the ground map for {airport} ({result.Error}). |  |
| `SA/ScenarioEditChecks.cs:1021` | isn't on the vNAS ground map for {airport}; YAAT may not be able to place this aircraft. | Stand "{spot}" isn't on the vNAS ground map for {airport}; YAAT may not be able to place this aircraft. | replaces report 3; Guide |
| `SA/Strips/HalfStripState.cs:182` | Multiple half-strips match '{callsign}' | {callsign} has several half-strips; name the bay: {bay name}/{rack counted from 1} |  |
| `SA/Strips/StripChecks.cs:21` | (facility must enable arrival strips) | The strip prints when the aircraft is airborne and less than {n} minutes from arrival. | replaces report 3 |
| `SA/Strips/StripChecks.cs:25` | spawn bay is not used for arrival strips; they print to the arrival printer | The spawn bay is not used: arrival strips print to the arrival printer. | replaces report 3 |
| `SA/Strips/StripChecks.cs:28` | no arrival strip will print automatically | No arrival strip will print by itself: the student's facility has arrival strips turned off. | replaces report 3 |
| `SA/Strips/StripChecks.cs:31` | spawn bay is not used: this aircraft gets no strip at spawn | The spawn bay is not used: this aircraft gets no strip at spawn. | replaces report 3; Guide |
| `SA/Strips/StripChecks.cs:37` | Not checked: pattern traffic also gets an arrival strip | Not checked: pattern traffic also gets an arrival strip, and this step names it. |  |
| `SA/Strips/StripChecks.cs:40` | Not checked: no ARTCC config | Not checked: YAAT has no ARTCC config for this scenario. |  |
| `SA/Strips/StripChecks.cs:43` | Not checked: no student position | Not checked: the scenario has no student position. |  |
| `SA/Strips/StripChecks.cs:50` | A half-strip already exists: this makes a second one | This aircraft already has a half-strip. A second one makes every later half-strip step fail, because YAAT can't tell the two apart. |  |
| `SA/Strips/StripChecks.cs:63` | Not checked: this step waits for a condition ({condition}) | The same text with a full stop |  |
| `SA/Strips/StripChecks.cs:68` | Not checked: the editor cannot preview {source} | Not checked: YAAT can't preview {source}. |  |
| `SA/Strips/StripChecks.cs:75` | spawn bay {bay} is not available to {position}; YAAT default applies | {position} has no spawn bay {bay name}; the YAAT default applies. | replaces report 3 (it kept the bay's id); Guide |
| `SA/Strips/StripChecks.cs:86` | (may differ: {conditionalSource} at or after | {message}, unless {conditionalSource}, which runs at T+{time} or later, has changed the strip first. (trim the message's own full stop) | Guide |
| `SA/Strips/StripCommandText.cs:109` | {step.Kind} strip steps are read-only | This kind of strip step can't be edited here |  |
| `SA/Strips/StripCommandText.cs:117` | an annotation step needs a box | Pick a box for the annotation |  |
| `SA/Strips/StripCommandText.cs:144` | a half-strip carries at most {MaxHalfStripUserLines} lines | A half-strip holds at most {n} lines below the callsign |  |
| `SA/Strips/StripCommandText.cs:154` | a half-strip carries at most {MaxHalfStripUserLines} lines | A half-strip holds at most {n} lines below the callsign |  |
| `SA/Strips/StripCommandText.cs:162` | would read as a bay or a half-strip id | The first line can't start with "{head}": the command would take it for a bay or a half-strip id |  |
| `SA/Strips/StripCommandText.cs:188` | {step.Kind} needs a facility, a bay, a rack of 1 or more | Pick a bay and a rack of 1 or more (and a slot of 1 or more, or none, where a slot is allowed) |  |
| `SA/Strips/StripPresets.cs:585` | at {level.Altitude}ft | at {level.Altitude} ft |  |
| `SA/Strips/StripPresets.cs:588` | giveway {giveWay.TargetCallsign} | after giving way to {callsign} |  |
| `SA/Strips/StripPresets.cs:589` | at {final.DistanceNm}nm final | at {n} nm final |  |
| `SA/Strips/StripPresets.cs:638` | after an earlier block | after an earlier part of the preset |  |
| `SA/Strips/StripPresets.cs:666` | after {distance.DistanceNm:0.##}nm | after {n} nm |  |
| `src/Yaat.Client/ViewModels/Authoring/FlightStripEditorViewModel.cs:632` | $"{StripChecks.NoConfigText}. {StudentHintText}" | Drop the full stop between the two slots, since the first text now has its own (also line 633) |  |
| `VM/ScenarioBrowserRows.cs:59` | {p.FileName}: {p.Reason} | {the scenario's name, or the file name when it has none}: {p.Reason} |  |
| `SA/LocalScenarioStore.Authoring.cs:374` | its id {fileId} cannot name a file | its id "{fileId}" can't be used as a file name (only letters, digits, "_" and "-" can); import it as a new copy |  |
| `SA/LocalScenarioStore.Authoring.cs:409` | its id {fileId} cannot name a file | its id "{fileId}" can't be used as a file name (only letters, digits, "_" and "-" can) |  |
| `SA/LocalScenarioStore.Authoring.cs:459` | working copy {copyId} was written meanwhile | a working copy with this id was saved in the meantime; import the file again |  |
| `SA/LocalScenarioStore.Authoring.cs:525` | the server copy {ServerFolder}/{mirrorId}.json can't be used ({reason}); import the file with a new id | the downloaded server version is damaged ({reason}); import the file as a new copy | OWNER (follows the button's name) |
| `SA/LocalScenarioStore.cs:162` | invalid id | its id can't be used as a file name |  |
| `SA/LocalScenarioStore.cs:174` | not a scenario: its id is {bodyId}, not {id} | vNAS sent another scenario for this one (its id is {bodyId}) |  |
| `SA/LocalScenarioStore.cs:415` | No export was recorded: the working copy is corrupt, {reason} ({path}). | The file was exported, but YAAT could not mark this copy as exported: the working copy is damaged, {reason} ({path}). |  |
| `SA/LocalScenarioStore.cs:418` | No export was recorded | The file was exported, but YAAT could not mark this copy as exported |  |
| `SA/LocalScenarioStore.cs:512` | Nothing was written: the working copy is corrupt, {reason} ({path}). | Nothing was written: the working copy is damaged, {reason} ({path}). |  |
| `SA/LocalScenarioStore.cs:593` | missing: the index lists it but the file is gone | the downloaded file is missing; press Refresh to download it again |  |
| `SA/LocalScenarioStore.cs:636` | holds scenario {bodyId}, not {id} | the file holds another scenario (its id is {bodyId}) |  |
| `SA/LocalScenarioStore.cs:852` | ); the working copy is treated as local-only | damaged ({ex.Message}); the link to the server version is lost and the copy counts as local-only |  |
| `SA/LocalScenarioStore.cs:922` | it holds no mirror list | it lists no server versions |  |
| `SA/LocalScenarioStore.cs:981` | not in the index; | not in YAAT's scenario list;  |  |
| `SA/ScenarioDownloader.cs:73` | invalid id | its id can't be used as a file name |  |
| `SA/ScenarioDownloader.cs:92` | could not be stored: | could not save it: {ex.Message} |  |
| `SA/ScenarioEditSession.cs:438` | Couldn't back up the scenario sidecar: | Could not back up the scenario sidecar: {ex.Message} | Guide |
| `SA/ScenarioEditSession.cs:568` | Couldn't write the sidecar: | Could not write the scenario sidecar: {written.Message} | Guide |
| `SA/ScenarioSearch.Store.cs:18` | a working copy of this server scenario already exists | a working copy of this server version already exists |  |
| `SA/ScenarioSearch.Store.cs:27` | the server scenario changed during the write | the server version changed while YAAT was saving |  |
| `SA/ScenarioSearch.Store.cs:291` | the write kept no previous text | YAAT kept no earlier text to go back to |  |
| `SA/ScenarioSearch.cs:17` | Navigation data is not loaded; route checks cannot run. | Navdata is not loaded, so routes can't be checked. |  |
| `SA/ScenarioSearch.cs:98` | nothing was planned. | The find pattern "{find}" took longer than {n} s, so the search stopped. Try a simpler pattern. |  |
| `SA/ScenarioSearch.cs:372` | Condition {i + 1} ({condition.Field}) | Condition {n} ({the field's label}): "{value}" is not a valid regular expression: {ex.Message} |  |
| `SA/ScenarioSearch.cs:393` | Condition {slow.Number} ({slow.Condition.Field}) | Condition {n} ({the field's label}) |  |
| `SA/ScenarioSearchFields.cs:77` | start has no parking spot, runway or fix to replace. | Start kind {label} has no stand, runway or fix to replace. |  |
| `SA/ScenarioSearchFields.cs:78` | {value} is not a time. | "{value}" is not a time. Enter one like 1:30, 1:02:30 or 130. |  |
| `SA/ScenarioSearchFields.cs:80` | is not a starting-condition kind; expected one of | "{value}" is not a start kind. Use one of {kinds}. |  |
| `SA/ScenarioSearchFields.cs:82` | start has no navigation path. | Start kind {label} has no navigation path. |  |
| `SA/ProcedureFixup.Spawn.cs:23` | needs re-spawn: {spawn.Fix} is not on {current.Id} | {fix} is not on {id}; choose another spawn fix by hand |  |
| `SA/ProcedureFixup.cs:21` | Navigation data is not loaded, so no procedure can be checked. | Navdata is not loaded, so no procedure can be checked. |  |
| `SA/ProcedureFixup.cs:132` | comes only from an ARTCC fragment; choose by hand | {SID or STAR} {old}: {id} at {airport} comes only from an ARTCC's own procedure file; choose by hand |  |
| `SA/ProcedureFixup.cs:159` | not published at | {SID or STAR} {name} is not published at {airport} | Guide |
| `SA/ProcedureFixup.cs:177` | is not in the current data at {set.Airport} under any version; choose a procedure by hand | {airport} publishes no version of {SID or STAR} {name} now; choose a procedure by hand |  |
| `SA/ProcedureFixup.cs:270` | which has no en route transitions; re-author the route | {fix} is not on {id}, which has no en route transitions; rewrite the route by hand |  |
| `SA/NotesSheet.cs:176` | the live note is cut to | {name}: note is {length} characters; a session shows the first {max} | Guide |
| `SA/NotesSheet.cs:204` | could not read SPAWN DELAY | {callsign}: could not read SPAWN DELAY {sheet} |  |
| `SA/ScenarioDiff.cs:82` | Position | Position's ARTCC |  |
| `SA/ScenarioDiff.cs:83` | Position | Position's facility |  |
| `SA/ScenarioDiff.cs:89` | Spacing nm | Spacing (nm) |  |
| `SA/ScenarioDiff.cs:91` | VFR arrival bearings | Bearing from (°M) |  |
| `SA/ScenarioDiff.cs:92` | VFR arrival bearings | Bearing to (°M) |  |
| `SA/ScenarioDiff.cs:94` | Initial VS fpm | Initial VS (fpm) |  |
| `SA/ScenarioDiff.cs:95` | Descend to | Descend to (ft) |  |
| `SA/ScenarioDiff.cs:98` | Entry bearings | Entry bearing from (°M) |  |
| `SA/ScenarioDiff.cs:99` | Entry bearings | Entry bearing to (°M) |  |
| `SA/ScenarioDiff.cs:100` | Exit bearings | Exit bearing from (°M) |  |
| `SA/ScenarioDiff.cs:101` | Exit bearings | Exit bearing to (°M) |  |
| `SA/ScenarioDiff.cs:103` | Exit distance nm | Exit distance (nm) |  |
| `SA/ScenarioDiff.cs:105` | "Bay"), ("bayId", "Bay") | Facility, Bay (the first of the two is facilityId) |  |
| `SA/ScenarioDiff.cs:164` | "Kind" | Start kind | OWNER (with the Aircraft tab's label) |
| `SA/ScenarioDiff.cs:165` | "Parking" | Stand | OWNER (with the Aircraft tab's label) |
| `SA/ScenarioDiff.cs:177` | "Rules" | Flight rules |  |
| `SA/ScenarioDiff.cs:205` | Distance nm | Initial distance (nm) |  |
| `SA/ScenarioDiff.cs:206` | Distance nm | Max distance (nm) |  |
| `SA/ScenarioDiff.cs:207` | Altitude | Min altitude (ft) |  |
| `SA/ScenarioDiff.cs:208` | Altitude | Max altitude (ft) |  |
| `SA/ScenarioDiff.cs:215` | "autoTrackConfiguration/positionId", "Auto-track" | Auto-track position; and for lines 216-219: Auto-track handoff delay (seconds), Auto-track scratchpad, Auto-track interim altitude, Auto-track cleared altitude |  |
| `SA/ScenarioMetrics.cs:108` | On Runway | On runway |  |
| `SA/ScenarioMetrics.cs:109` | On Final | On final |  |
| `SA/ScenarioMetrics.cs:173` | Arr / Overflights | Arrivals and overflights |  |
| `SA/Routes/CskoRouteSource.cs:61` | csko returned an unreadable reply | YAAT could not read the reply |  |
| `SA/Routes/CskoRouteSource.cs:109` | csko did not answer the route search | no answer to the route search |  |
| `SA/Routes/CskoRouteSource.cs:110` | csko did not answer the route search; showing its last cached reply | no answer to the route search; showing its last saved reply |  |
| `SA/Routes/CskoRouteSource.cs:115` | csko answered HTTP 404; showing its last cached reply | route search not found (HTTP 404); showing its last saved reply (without the second half when there is none) |  |
| `SA/Routes/PreferredRouteSource.cs:33` | Preferred routes file unreadable | YAAT could not read the FAA file |  |
| `SA/Routes/PreferredRouteSource.cs:235` | Preferred routes from cycle {staleId}; the current file could not be downloaded. | could not download the current file; showing cycle {staleId} |  |
| `SA/Routes/PreferredRouteSource.cs:239` | Preferred routes unavailable: {reason} | {reason} |  |
| `SA/Routes/PreferredRouteSource.cs:345` | the FAA download holds no PFR_BASE.csv | the FAA download has no preferred-routes file (PFR_BASE.csv) |  |
| `SA/Routes/PreferredRouteSource.cs:357` | couldn't save the download: | could not save the download: {ex.Message} |  |
| `SA/Routes/RoutePointResolver.cs:38` | navdata not loaded | Navdata is not loaded. |  |
| `SA/Routes/RoutePointResolver.cs:64` | write the point as an FRD from a unique NAVAID or add a neighbouring fix. | write the point as an FRD from a NAVAID whose name is unique, or add a fix next to it. |  |
| `SA/Routes/RoutePointResolver.cs:96` | The {point.Kind} point is missing its fields. | This point has no latitude or longitude. |  |
| `SA/Routes/RoutePointResolver.cs:97` | Unknown route point kind {(int)point.Kind}. | YAAT doesn't know this kind of point ({n}). |  |
| `SA/Routes/RoutePointResolver.cs:259` | The sim reads {name} as another fix of that name | YAAT reads {name} as another fix of that name, {n} nm away; {advice} |  |
| `SA/Routes/RoutePointResolver.cs:312` | {text} lands {movedNm:0.0} NM from where the point was placed. | {text} lands {n} nm from where the point was placed. |  |
| `SA/Routes/RoutePointResolver.cs:332` | The fix point has no ident. | This fix point has no name. |  |
| `SA/Routes/RoutePointResolver.cs:344` | a distance from 0 to 999 NM. | The FRD point needs a fix, a radial from 1 to 360 and a distance from 0 to 999 nm. |  |
| `SA/Stamping/RouteStamp.cs:287` | parking spots | stands | OWNER (with the field "Parking spots" in the profile editor); Guide |
| `SA/Stamping/RouteStamp.cs:332` | Pool {name} has a blank entry; skipped | A blank entry in the profile's {name} was skipped |  |
| `SA/Stamping/RouteStamp.cs:425` | the route files the bare {parts.Head} | STAR {star} has no {transition} transition; the route names {star} alone |  |
| `SA/Stamping/RouteStamp.cs:476` | Navdata is not loaded; SID and STAR checks skipped | Navdata is not loaded, so SIDs and STARs were not checked |  |
| `SA/AirportMap/AirportMapTaxiProbeReadout.cs:83` | no taxiway reaches it with the shipped config | No taxi route from {from} to {to} (as shipped with YAAT; your unwritten sidecar edits are not used) |  |
| `SA/AirportMap/AirportMapValidation.cs:94` | the airport map could not be parsed: {ex.Message} | YAAT can't read this map: {ex.Message} |  |
| `SA/AirportMap/AirportMapValidation.cs:106` | issue.Message | {FeatureType} {FeatureName} (feature {FeatureIndex + 1}): {Message}, since the text alone is "unknown feature type" |  |
| `SA/AirportMap/GeoJsonMapWriter.cs:64` | Refusing to write the airport map to {path} | that folder is YAAT's vNAS cache, where only downloads are written. Choose another folder. (it follows "Could not export to {path}: ") |  |
| `SA/Gates/GateAreaRules.cs:48` | Estimate (no maxAdg) | Not set: YAAT estimates it from the stand spacing | OWNER; Guide |
| `SA/Gates/GateAreaRules.cs:54` | RPA... as appropriate. | Regional flights match by their own code: a United Express gate also needs SKW, RPA and the like. |  |
| `SA/Gates/GateAreaRules.cs:64` | not in this layout | not on this map | Guide |
| `SA/Gates/GateAreaRules.cs:124` | '{code}' looks like | The same text with "{code}" in double quotes; also lines 129, 135, 377, 382, 405 and 412 (two) |  |
| `SA/Gates/GateAreaRules.cs:288` | of these stands are already in area '{other}', which is matched first | {count} of this area's stands are already in area "{other}", which comes first; this area's airlines and size will not apply to them. ("1 of this area's stands is … to it.") |  |
| `SA/Gates/GateAreaRules.cs:297` | of these stands are already in area '{other}', which comes first in the file; | The same text as line 288 |  |
| `SA/Gates/GateAreaRules.cs:299` | in {otherFile}, which is matched first; | The same text as line 288, with "in {otherFile}" after the area |  |
| `SA/Gates/GateAreaRules.cs:306` | could not be matched entry by entry to what YAAT loads from it | YAAT could not match every gate area in {file} to an entry of the file, so no gate area was written. Check its parkingAreas entries by hand. |  |
| `SA/Gates/GateAreaRules.cs:331` | matches no stand in this layout. | "{pattern}" matches no stand on this map. |  |
| `SA/Gates/GateAreaRules.cs:393` | is listed under nonGateParking, so it is never arrival parking and cannot be tagged. | {stand} is marked as not a gate (nonGateParking in the sidecar), so arrivals never park there and it can't be tagged. |  |
| `SA/YaatCheckout.cs:60` | Reading {root} failed: {ex.Message} | Could not read {root}: {ex.Message} |  |
| `SD/Data/Airport/LayoutValidator.cs:45` | Arc {arc.TaxiwayName} | (arc-missing-node) YAAT built taxiway {name} wrongly here. The fault is YAAT's, not the map's: please report it. | OWNER |
| `SD/Data/Airport/LayoutValidator.cs:59` | Arc {arc.TaxiwayName} | (arc-stale-node-ref) YAAT built taxiway {name} wrongly here. The fault is YAAT's, not the map's: please report it. | OWNER |
| `SD/Data/Airport/LayoutValidator.cs:79` | Edge {edge.TaxiwayName} | (edge-missing-node) YAAT built taxiway {name} wrongly here. The fault is YAAT's, not the map's: please report it. | OWNER |
| `SD/Data/Airport/LayoutValidator.cs:93` | Edge {edge.TaxiwayName} | (edge-stale-node-ref) YAAT built taxiway {name} wrongly here. The fault is YAAT's, not the map's: please report it. | OWNER |
| `SD/Data/Airport/LayoutValidator.cs:145` | Arc {arc.TaxiwayName} | (arc-tangent-misaligned) Taxiway {name}: the rounded corner is {misalignment}° out of line with the taxiway. | OWNER |
| `SD/Data/Airport/LayoutValidator.cs:175` | Arc {arc.TaxiwayName} | (arc-degenerate-radius) Taxiway {name}: the corner turns {turn}° on a radius of only {radius} ft. | OWNER |
| `SD/Data/Airport/LayoutValidator.cs:191` | self-loop at | (self-loop-edge) Taxiway {name}: a segment starts and ends at the same point. | OWNER |
| `SD/Data/Airport/LayoutValidator.cs:199` | self-loop at | (self-loop-arc) Taxiway {name}: a rounded corner starts and ends at the same point. | OWNER |
| `SD/Data/Airport/LayoutValidator.cs:213` | has no edges. Origin: | (orphan-node, no name) This point is not connected to any taxiway. | OWNER |
| `SD/Data/Airport/LayoutValidator.cs:258` | Disconnected taxiway subgraph with | (disconnected-subgraph) {names}: {count} points here are not connected to the rest of the taxiways. | OWNER |
| `SD/Data/AirportSidecarWriter.cs:301` | Settings > Ground > Sidecar checkout folder. | Write sidecar needs a YAAT source checkout. Choose one under Settings › Ground › Sidecar checkout folder. | Guide |
| `SD/Data/AirportSidecarWriter.cs:587` | open the map from the vNAS cache | Write sidecar needs to know the airport: open the map with Open from vNAS…, or from a file named for its airport. | OWNER (follows the menu item's name) |
| `SD/Data/AirportSidecarWriter.cs:676` | Nothing to write: {faaId} has no sidecar, every mark is Inferred, no gate area has a stand | Nothing to write: {faaId} has no sidecar yet, and you marked no taxiway, put no stand in a gate area and changed no corner. |  |
| `SD/Data/AirportSidecarWriter.cs:681` | No marks to write: {faaId} has no sidecar and every mark is Inferred. | Nothing to write: {faaId} has no sidecar yet, and you marked no taxiway. |  |
| `SD/Data/AirportSidecarWriter.cs:682` | every mark is Inferred and no gate area has a stand. | Nothing to write: {faaId} has no sidecar yet, and you marked no taxiway and put no stand in a gate area. |  |
| `SD/Data/AirportSidecarWriter.cs:867` | entry the loader cannot read ({reason}); it was left untouched. | {file}: YAAT can't read entry {i + 1} of cornerFillets ({reason}); the file was left untouched. Fix it by hand, then write again. |  |
| `SD/Data/AirportSidecarWriter.cs:1182` | Writing {path} failed: {ex.Message} | Could not write {path}: {ex.Message} |  |
| `SD/Data/AirportSidecarWriter.cs:1646` | where the editor writes {NameKey} | {entryKey} in {key}, which must be spelled {NameKey} (lines 1686 and 1709 the same way) |  |
