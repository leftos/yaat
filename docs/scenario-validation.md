# Scenario Validation

YAAT validates every vNAS training scenario offline so ARTCC training staff can catch typos, unsupported commands, stale procedure versions and inconsistent aircraft data before students hit them.

The client has no batch validation window (it was removed once the CLI covered it); its one in-app surface is the Scenario Editor's live findings (below). A scenario *load* only reports the data problems `ScenarioLoader` finds while building the aircraft (missing parking, a SID/STAR resolved to a newer version) on `LoadScenarioResult.Warnings` — a separate channel from the validator below.

Three offline surfaces, all driven by `ScenarioValidator.Validate()` (`src/Yaat.Sim/Scenarios/ScenarioValidator.cs`):

1. **yaat-server CLI** — `dotnet run --project tools/Yaat.ScenarioValidator -- --all --json` (or one ARTCC / one file / one folder) fetches the scenarios from the vNAS data API, checks the ground map of every airport they use (below), and prints a text report or JSON: a report object `{ "Scenarios": [ScenarioValidationResult…], "GroundMaps": [GroundMapCheckResult…] }` for one unit, or one such object per ARTCC in multi mode.
2. **Discord CI** — `.github/workflows/discord-scenario-validation.yml` in yaat-server runs the CLI weekly (and on the `/validate` button) and posts one report per ARTCC to that ARTCC's "Scenario Validation" channel. The post is built by hand from the JSON in the workflow's embedded Python (`format_message`), so **a new check only reaches Discord once that function extracts its list** — see "Adding a check".
3. **Local corpus sweep** — `tests/Yaat.Sim.Tests/Scenarios/VnasScenarioParseTests.cs` runs the validator over the cached scenarios under `tests/Yaat.Sim.Tests/TestData/Scenarios/{ARTCC}/` (refreshed by yaat-server's `tools/validate-all-scenarios.py`); it asserts only that the JSON deserialises and logs the findings.

The validator never loads or runs a scenario, so it misses what only shows then: aircraft the loader defers or drops, ARTCC and ground-map problems of the load, generators that fail to spawn, queued spawns that never appear, presets the simulation refuses and ticks that throw.

The scenario sweep finds these: yaat-server's `SweepScenarioRunner` (`src/Yaat.Server/Sweep/`) loads one scenario into a room of its own, runs it to its horizon with nobody controlling and returns each failure as a finding with a class key and a subject. `Yaat.SoakRunner sweep` runs it over a folder of scenarios per ARTCC and writes the findings to tables (yaat-server `docs/server-tools.md`, "Scenario sweep").

## What it checks

`ScenarioValidationResult` carries one list per check. Only the first is a hard failure; the rest are advisories that the report lists but never fails on. The ground-map check (below) runs per unit beside them, and a map that cannot be parsed is also a hard failure.

| List | Check | Typical cause |
|------|-------|---------------|
| `Failures` (`PresetParseFailure`) | Every `presetCommands[].command` parses with `CommandParser.ParseCompound`, given the aircraft's filed route and its departure and destination airports (a fix that is only a CIFP terminal waypoint of those airports resolves) | A typo in ATCTrainer (`WAI T6`, `CFIXX`, `WAIT10`) or a command YAAT does not implement |
| `ProcedureIssues` (`ProcedureIssue`) | Each SID/STAR named in a navigation path resolves; `VersionChanged` when the navdata has a newer revision (`BDEGA3` → `BDEGA4`), `NotFound` otherwise | Scenario authored against an older AIRAC |
| `TransitionFixSubstitutions` | After a version upgrade, the scenario's transition fix still exists on the new procedure; suggests the closest valid one | A transition renamed or dropped between revisions |
| `AircraftTypeMismatches` (`AircraftTypeMismatch`) | The scenario's physical `aircraftType` and its `flightplan.aircraftType` name the same base ICAO type (wake prefix and equipment suffix stripped via `AircraftState.StripTypePrefix`; a blank filed type is not a mismatch) | An editor changed the aircraft (an A388 arriving as a filed B744 — #438). YAAT shows the physical type on the ground view and Tower Cab and the filed type on the radar, strips and flight plan, so the mismatch is visible to students |

### Ground maps

Per unit (an ARTCC, a file or a folder), the validator collects the airports its scenarios use (`ScenarioAirportCollector.AirportsOf`: each scenario's primary airport and every aircraft's airport, FAA-folded), fetches each airport's vNAS ground map once per run (shared across ARTCCs, four parses at a time) and checks it with `GroundMapCheck.Check` (`src/Yaat.Sim/Scenarios/GroundMapCheck.cs`).

The check parses it with `GeoJsonParser.ParseWithDiagnostics` as the runtime does, with the airport's sidecar stand lead-ins and spot edges. Each airport's `GroundMapCheckResult` has one of four outcomes:

| Outcome | Meaning | Reported as |
|---------|---------|-------------|
| `ParseFailed` | vNAS serves a map the parser cannot read at all; `Error` holds the exception's type and message | A failure: listed, and the CLI exits 1 |
| `Ok` with `Issues` | The map loads but features were dropped: an unknown feature type (UNV's `patking`), a feature with no type, or a malformed feature skipped (`GroundMapIssue`: kind, feature index, type, name, message) | An advisory, listed per airport |
| `FetchFailed` | vNAS could not be reached and no cached copy exists | An advisory ("could not fetch") |
| `NoMap` | vNAS has no map for the airport (404), normal for many scenario airports | Not listed; counted in the stderr summary only |

The Discord post and `validate-all-scenarios.py` add a "Ground maps" section after the scenario sections, failures first, then advisories, airports alphabetical; an error message is cut to 200 characters there.

Failures that are known scenario defects rather than parser bugs are catalogued in [scenario-validation-known-failures.md](scenario-validation-known-failures.md); check it before chasing one.

## Live validation in the Scenario Editor

The editor checks the open working copy as the author edits, with `ScenarioEditChecks.Run(scenario, ScenarioEditInputs)` (`src/Yaat.Sim/Authoring/ScenarioEditChecks.cs`). It runs `ScenarioValidator.Validate` once per aircraft (so a finding belongs to that aircraft even when another shares its callsign) and adds the editor's own checks: duplicate callsigns, auto-track without a position, a position no config lists (the ARTCC's and its neighbours'; skipped when a config could not be read), the members a starting-condition kind needs (`StartingConditionKinds.RequiredOf`) and the airport a start looks up, whether each aircraft's first TAXI preset routes from where `ScenarioLoader` places it, and a warning when two aircraft name one stand at one airport and at least one names it as its first TAXI preset's destination. The vNAS ground-map checks (`AddGroundMaps`, over `ScenarioEditInputs.GroundMaps`, the `GroundMapCheckResult` of each airport `ScenarioResourceManifest.MapRequiredAirportIds` names, keyed by FAA id; null means the maps were not fetched and both checks are skipped) add a warning when an airport has no vNAS ground map (`AddGroundMapOutcomes`: keyed to `primaryAirport` when it is the scenario's primary airport, else to the scenario and listed in the Checks list), a `NotChecked` note on the same key when the map could not be fetched or read, and a warning on an aircraft's `parking` field when a Parking start's spot is on neither the airport's parking nor its spot names, only when that map loaded and has stands. Each aircraft's strip steps and spawn placement are checked too (`StripChecks.Check`, from `AddStripChecks`; a check that throws is logged and shown as `NotChecked` on the aircraft's `ScenarioEditFields.FlightStrip`): the steps are replayed over where `StripSpawnDefault` starts the strip and judged by the handlers' own preconditions (`StripPreconditions`), the checks reading the ARTCC config in `ScenarioEditInputs.ArtccConfig`. See [flight-strips.md](flight-strips.md) (Strip editor model).

Each `ScenarioEditIssue` has a severity (`Error`, `Warning`, `Info` or `NotChecked`), the aircraft and preset ids, and a field key from `ScenarioEditFields` (the scenario-level keys `minimumRating`, `name`, `primaryAirport` (the ground-map check), `initializationTriggers` and `aircraft`, and `atc[i]`, `vfrArrivalGenerators[i]` and `overflightGenerators[i]`, carry findings with no aircraft; `ScenarioEditFields.ListItemOf` reads the list and index out of a list key); the client shows it beside that field and in the status bar's Checks list, and the merge totals count it. A preset that does not parse, a procedure not in the navdata, a duplicate callsign, a missing start member and a TAXI that does not route are errors; a changed procedure version, a substituted transition fix, a type that differs from the filed one and an unlisted position are warnings. `Info` is advisory: the scenario runs as written and the note says how YAAT treats it. A TAXI is `NotChecked` when there is no airport map, the destination is `@GATE` or a stand prefix, or the aircraft was not placed. A strip step on a strip that is not where the step needs it, or a bay, rack or half-strip the student cannot use, is an error; an arrival's steps, a step before an approach student's takeoff roll, an arrival spawn placement, a spawn placement for an aircraft that gets no strip at spawn or for a bay the student position cannot target, and arrival strips switched off are warnings; a strip step is `NotChecked` when no ARTCC config is loaded, the scenario names no student position the config resolves, or a pattern aircraft's step names its `ARRIVAL_` strip. The merge window's Apply passes no config and no maps, so it reports strip steps as not checked, which it then drops like every `NotChecked`, and skips the ground-map checks; its "Merged with problems" box lists only errors and warnings, while `Info` notes count in the merge totals.

The checks that need no network, each with its severity and field:

| Finding | Severity | Field |
|---------|----------|-------|
| A type whose flown type (the loader's split, so `B738/L` is fine) `AircraftTypeCatalog` does not know: it flies with generic jet performance; silent while the catalog is empty | Warning | `type` |
| An airline-style callsign whose airline the fleet data (`ScenarioFleetRealism`, over `AirlineFleets`) records as not flying the base type; an unknown airline or type is silent | Info | `type` |
| A delayed IFR runway start with a flight-plan departure that an armed hold-for-release holds until released (REL), presets included | Info | start type |
| No initialization trigger runs ARWY, so the mentor is asked for the active runways at load | Info | `initializationTriggers` |
| A minimum rating YAAT does not recognize | Warning | `minimumRating` |
| A name without an `S1-OAK`-style prefix, which Load Scenario files under "Unknown" | Info | `name` |
| A generator whose initial distance is beyond its max or whose min altitude is above its max | Warning | `vfrArrivalGenerators[i]`, `overflightGenerators[i]` |
| A VFR arrival generator's direct-to that does not resolve (generated arrivals skip it) | Warning | `vfrArrivalGenerators[i]` |
| An overflight generator's exit distance at or inside its max distance | Warning | `overflightGenerators[i]` |
| No aircraft and no generators | Warning | `aircraft` |

With navdata not loaded nothing is checked and the one finding is the scenario-level `ScenarioEditChecks.NavdataNotLoadedText`.

`ScenarioValidationViewModel` (`src/Yaat.Client/ViewModels/Authoring/`) runs the checks off the UI thread on a snapshot of the document after each edit, undo, redo, reload, position-catalog load and ARTCC-config load (`SetArtccConfig`, the config the General tab's pickers read), applies only the latest run and none after the session closes, and fetches each TAXI airport's layout and each map-required airport's layout and vNAS ground map (`ScenarioMapSources.FetchLayout` and `FetchGeoJson`, `ScenarioMapSources.App` over the shared `AirportLayoutDownloader`; `AppGeoJson`) at most once per editor session, concurrently, a failed fetch staying cached. The status bar's text (`ValidationStatusText`) shows only the run-level messages: navdata not loaded and a failed run of the checks. An editor opened before the startup navdata load ends checks itself again once it ends. `ScenarioAircraftViewModel.ApplyIssues` and `ScenarioGeneralViewModel.ApplyIssues` hand the findings to the fields: the General tab shows each as a hint in its severity colour under the name, minimum rating, primary airport, student position, the trigger list and each ATC, VFR arrival and overflight generator row (`ShowIssues`; an Add keeps the row hints, a remove, move, undo, redo or import clears them until the next run, since the rows' indices moved), and the Aircraft tab's header carries the "Empty scenario" finding. `ScenarioFindingRow.ListOf` turns a run into the Checks list (every finding but `NotChecked`, Error first, each with its field path), which `ScenarioEditorViewModel` exposes with the badge's counts and `GoToFinding`; the status bar's Checks badge counts scenario- and aircraft-level findings, and clicking a row selects the aircraft if it has one, then the tab, expands the section and focuses the box (`ScenarioGeneralView.FocusField`).

The export's `WorkingCopyExporter.DefaultChecks` is a separate, narrower check set (see [scenario-loading-and-generation.md](scenario-loading-and-generation.md) File map).

## Adding a check

1. Add the record and a list on `ScenarioValidationResult`, populated by a private `Validate…` method shaped like `ValidateProcedures`, with a unit test beside `ProcedureVersionResolutionTests` (hand-built `Scenario`, assert the list). A check over something several scenarios share (as the ground-map check is, per airport) runs per unit in the CLI instead and adds its own list to the report object beside `Scenarios`.
2. yaat-server `tools/Yaat.ScenarioValidator/Program.cs`: the JSON mode serialises the record automatically; add the counter to the console summary and a section to `PrintTextReport`.
3. yaat-server `.github/workflows/discord-scenario-validation.yml` `format_message`: extract the new list (both PascalCase and camelCase keys), add it to `summary_parts`, and emit its per-scenario lines. Without this step the Discord post silently omits it.
4. yaat-server `tools/validate-all-scenarios.py` `build_report`: the same section for the local report.
5. Update the table above.

## Cross-ARTCC batch validation (Discord CI)

The ARTCC set is duplicated in **four hardcoded lists** that must stay in sync — miss one and the pipeline half-works:

1. `yaat-server/tools/Yaat.ScenarioValidator/Program.cs` — `AllArtccs` (the weekly `--all` CI run)
2. `yaat-server/tools/validate-all-scenarios.py` — `ALL_ARTCCS` (local dev refresh/report tool)
3. `tests/Yaat.Sim.Tests/Scenarios/VnasScenarioParseTests.cs` — `[InlineData]` theory (local-only; skips when `TestData/Scenarios/{ID}` is absent)
4. `tools/discord-bot/validation-channels.json` — ARTCC → Discord channel snowflake (the routing key the weekly cron, `ensure-validation-buttons.js`, and `/validate` all iterate)

Current set (23 of vNAS's 24 ARTCCs): all 20 CONUS ARTCCs plus ZAN (Anchorage), ZHN (Honolulu — vNAS id is `ZHN`, not `HCF`), and
ZSU (San Juan). **ZUA (Guam) is deliberately excluded — 0 training scenarios**, so don't add it for "completeness." Adding an ARTCC
needs a real Discord channel in the "Scenario Validation" category wired into list 4 before the report can post. See [discord-integration.md](discord-integration.md) for the bot side.
