# YAAT — architecture

YAAT is the instructor and RPO desktop client for VATSIM ATC training. Its layers run from `Yaat.Sim` (all aviation logic and the simulation, no UI) through the WASM-clean strip and vTDLS layers and `Yaat.Client.Core` to the `Yaat.Client` desktop app; of the repo's projects `Yaat.Sim` references only `Yaat.ControllerAi` (the controller AI's core) and `Yaat.Phraseology` (the radio words), which reference none, and the sibling yaat-server hosts the rooms on top of it.

To change something, find its area in the table below, read that area's doc for the files of the task, its footguns and its tests, then read the subsystem doc it links. A task that crosses areas is listed in the area of the first file its row names.

Per-file detail lives in each subsystem doc's `## File map`, listed in [README.md](README.md). Terms used in a project sense are in the glossary, [CONTEXT.md](CONTEXT.md).

## Areas

| Area | A task in it | Subsystem docs |
|------|--------------|----------------|
| [Controller AI](architecture/controller-ai.md) | A rule of the AI that staffs open positions | [controller-ai](controller-ai.md), [controller-ai/core](controller-ai/core.md), [controller-ai/host](controller-ai/host.md), [controller-ai/rules-and-gates](controller-ai/rules-and-gates.md), [facility-ops-knowledge](facility-ops-knowledge.md) |
| [Tooling and automation](architecture/tooling-and-automation.md) | Repo scripts, the automation pipe, logging, test harness, Discord | [repo-files-and-tools](repo-files-and-tools.md), [test-harness](test-harness.md), [logging](logging.md) |
| [Pilot and speech](architecture/pilot-and-speech.md) | What a simulated pilot says, or how push-to-talk is understood | [solo-training-pilot-speech](solo-training-pilot-speech.md), [pilot-phraseology](pilot-phraseology.md), [speech-recognition-pipeline](speech-recognition-pipeline.md) |
| [Scope input](architecture/scope-input.md) | A Scope entry, toolbar button, profile or preference | [radar-rendering](radar-rendering.md) |
| [Map views](architecture/map-views.md) | Something drawn or clicked on the Radar or Ground view | [radar-rendering](radar-rendering.md), [ground-rendering](ground-rendering.md) |
| [Quick commands](architecture/quick-commands.md) | A quick-command strip, flyout, favorite or sound cue | [client-context-menus](client-context-menus.md) |
| [Context menus](architecture/context-menus.md) | An item of an aircraft or map right-click menu | [client-context-menus](client-context-menus.md) |
| [Scenario authoring](architecture/scenario-authoring.md) | Editing, saving or validating a scenario | [scenario-loading-and-generation](scenario-loading-and-generation.md), [scenario-validation](scenario-validation.md) |
| [Airport and route authoring](architecture/airport-and-route-authoring.md) | An Airport Editor tool or a route-authoring window | [airport-editor](airport-editor.md) |
| [Strips, vTDLS and ASDE-X](architecture/strips-tdls-asdex.md) | A flight strip, a PDC, a coordination item or an ASDE-X alert | [flight-strips](flight-strips.md), [vtdls](vtdls.md), [hold-for-release](hold-for-release.md) |
| [Client settings and windows](architecture/client-settings-and-windows.md) | A setting, a window, the View menu or a layout | [client-settings-and-menus](client-settings-and-menus.md) |
| [Client app](architecture/client-app.md) | `MainViewModel`, the command input or other client code | [client-mainviewmodel](client-mainviewmodel.md), [command-input-ux](command-input-ux.md), [client-file-map](client-file-map.md) |
| [Server](architecture/server.md) | A hub method, a wire field, a room or a CRC message | [server-rooms-and-hub](server-rooms-and-hub.md), [training-hub-contract](training-hub-contract.md), [crc-display-state](crc-display-state.md) |
| [Ground taxi](architecture/ground-taxi.md) | How an aircraft taxis, pushes back or avoids others on the ground | [ground/README](ground/README.md), [ground/navigator](ground/navigator.md), [ground/pushback](ground/pushback.md) |
| [Ground taxi tests](architecture/ground-taxi-tests.md) | Finding where a taxi or FOLLOWG behaviour is pinned | [ground/README](ground/README.md), [ground/navigator](ground/navigator.md) |
| [Airport ground layout](architecture/airport-ground-layout.md) | The ground graph, fillets, hold-short bars or pathfinding | [ground-layout-generation](ground-layout-generation.md), [ground/README](ground/README.md), [ground/fillet-generator](ground/fillet-generator.md) |
| [Tower, approach and pattern](architecture/tower-approach-pattern.md) | Line up, takeoff, landing, exit, pattern, approach or follow | [approach-and-pattern-geometry](approach-and-pattern-geometry.md), [landing-and-runway-exit](landing-and-runway-exit.md), [phases](phases.md) |
| [Phases and physics](architecture/phases-and-physics.md) | Flight physics, performance, weather or live traffic | [phases](phases.md), [flight-physics](flight-physics.md), [weather-and-wind](weather-and-wind.md) |
| [Command parsing](architecture/command-parsing.md) | A new verb, its syntax, its help or its completion | [command-pipeline](command-pipeline.md) |
| [Command handlers](architecture/command-handlers.md) | What one command does to an aircraft | [command-handlers](command-handlers.md) |
| [Command dispatch](architecture/command-dispatch.md) | Routing, chaining, conditions or acceptance of commands | [command-pipeline](command-pipeline.md), [command-chaining](command-chaining.md) |
| [Data and navigation](architecture/data-and-navigation.md) | Navdata, routes, airspace, MVA or a data tool | [navigation-database](navigation-database.md), [military-training-routes](military-training-routes.md), [minimum-vectoring-altitude](minimum-vectoring-altitude.md) |
| [Simulation engine and replay](architecture/sim-engine-and-replay.md) | The tick, spawning, recording, rewind or snapshots | [snapshots-and-replay](snapshots-and-replay.md), [tick-loop](tick-loop.md), [scenario-loading-and-generation](scenario-loading-and-generation.md) |
| [Aircraft and world](architecture/aircraft-and-world.md) | A per-aircraft field or the `SimulationWorld` | [aircraft-data-model](aircraft-data-model.md), [sim-core-file-map](sim-core-file-map.md) |

## Layers

One entry per project: what it owns, what it may reference, and what it must never depend on. The project-reference direction is `Yaat.Client` → `Yaat.Client.Core` → `Yaat.Client.Tdls` → `Yaat.Client.Strips` → `Yaat.Sim` → `Yaat.ControllerAi` and `Yaat.Phraseology`; a type used by both the desktop app and a web front-end goes in Strips or Tdls, never in `Yaat.Client`.

- **`Yaat.Sim`** (`src/Yaat.Sim/`): owns all aviation logic and the simulation: flight physics, phases, commands, the tick spine, snapshots and replay, scenario loading, UI-free scenario editing logic (`Authoring/`, which must not depend on the client), navdata, pilot and controller AI, the STT rule engine, and the wire and state types the server and clients share.

  References `Yaat.ControllerAi` and `Yaat.Phraseology` and no other project in the repo (packages: Geo, Google.Protobuf, Microsoft.Extensions.Logging.Abstractions at run time, and Grpc.Tools at build time only, `PrivateAssets="All"`); never Avalonia, SkiaSharp, LM-Kit or any client project.
- **`Yaat.ControllerAi`** (`src/Yaat.ControllerAi/`): the controller AI's core, which other games can host too: the picture types, the instruction types and reports, the desk (pacing, aircraft memory, instruction numbers), the findings, the wait graph, the flat field geometry, the route conflicts (`Routes/RouteConflicts`), the push check the host answers (`IPushCheck`) and the rules that have moved in (hand-to-departure, hand-to-Local, the crossing gate, the takeoff gate with its crossing claims and crossing-runway rules, the landing gate, Ground's asking for runway crossings, the Tower's crossing approval with its ledger, runway claims and crossing safety, the choice among push targets, the choice of taxi (`Rules/TaxiChoice`) and the answer to a taxi request (`Rules/TaxiAnswer`), the two rules that answer taxi requests (`Rules/AnswerTaxiOut`, `Rules/AnswerTaxiIn`), the hold of a taxi request for a reserved alley and the standbys owed to requests passed over (`Rules/ReservedHold`, `Rules/TaxiDeferrals`)), and the wake interval table and same-runway distance minima `Yaat.Sim` reads.

  References no project in the repo, so never `Yaat.Sim`.

  `BannedSymbols.txt` bans the clock, random draws and math that can differ between machines. `Yaat.Sim` is its host (`ControllerAi/Host/`).
- **`Yaat.Phraseology`** (`src/Yaat.Phraseology/`): the words controllers and pilots say, so far the spellers that read no data, what controllers say on the ground (`ControllerWords`) and the words of pilots' first call-ups, their clearance, release, taxi-in and closed-traffic requests, and their airborne check-ins and on-final, approach-assignment, re-call and say-again calls, their position and altitude reports, their follow and spacing calls and their runway-exit unables (`PilotWords`).

  `Yaat.Sim` references it and another game can host it. References no project in the repo (`BorderTests`); never a `Yaat.Sim` type, and `BannedSymbols.txt` keeps out what would make a text differ between runs or machines.
- **`Yaat.Client.Strips`** (`src/Yaat.Client.Strips/`): the vStrips UI (strip bays, find, printing) and the shared theme (`Theming/`: the `Palette.axaml` brushes, `ThemeKeys`, `ThemePin`, `ThemeResources`, the context-menu styles), WASM-clean. References `Yaat.Sim`; never Avalonia.Desktop, Velopack, file IO, `Yaat.Client.Core` or `Yaat.Client`.
- **`Yaat.Client.Tdls`** (`src/Yaat.Client.Tdls/`): the vTDLS UI, WASM-clean. References `Yaat.Sim` and `Yaat.Client.Strips`; never the desktop-only projects.
- **`Yaat.Client.Core`** (`src/Yaat.Client.Core/`): the LM-Kit-free desktop client core: `ServerConnection` (SignalR and DTOs), `UserPreferences`, `AppLog`, `ClientVersionGate`, `UpdateService`, CRC alias parsing, the shared context-menu catalog, `ConnectViewModel`. References `Yaat.Sim`, `Yaat.Client.Strips` and `Yaat.Client.Tdls` (packages include Avalonia.Desktop and Velopack); never `Yaat.Client` or LM-Kit.
- **`Yaat.Client.InputSynthesis`** (`src/Yaat.Client.InputSynthesis/`): raw mouse input through a window's own platform input callback. References no project in the repo; only `Yaat.Client` references it.
- **`Yaat.Client`** (`src/Yaat.Client/`): the Avalonia desktop app: `MainViewModel`, radar and ground rendering, the instructor's windows, the automation pipe, speech. The sole owner of LM-Kit.NET. References `Yaat.Client.Core`, `Yaat.Client.InputSynthesis` and `Yaat.Sim`; nothing references it but tests, `tools/Yaat.SpeechSandbox` and yaat-server's GuideCapture and client-driver tests.
- **`tools/Yaat.VStrips.Web`, `tools/Yaat.VTdls.Web`**: the Avalonia Browser (WASM) front-ends over Strips, and over Tdls with Strips. Never `Yaat.Client.Core` or `Yaat.Client`. yaat-server builds and hosts them from `src/Yaat.Server/Dockerfile` through `extern/yaat/`, which is why `wasm-tools` is a build prerequisite.
- **Other tools**: `tools/Yaat.LayoutInspector`, `tools/Yaat.CifpInspector` and `tools/Yaat.PrecomputeCache` reference `Yaat.Sim` only; `tools/Yaat.SpeechSandbox` references `Yaat.Client`. `tools/Yaat.RecordingConsolidator` (dedupes the test-data recordings; the `consolidate-recordings` skill) and `tools/Yaat.Scratch` (a bare project for throwaway experiments) reference no project.
- **Tests**: `Yaat.ControllerAi.Tests` references `Yaat.ControllerAi`; `Yaat.Phraseology.Tests` references `Yaat.Phraseology`; `Yaat.Sim.Tests` references `Yaat.Sim`; `Yaat.Client.Tests` references `Yaat.Client`, `Yaat.Client.Core` and `Yaat.SpeechSandbox`; `Yaat.Client.UI.Tests` references `Yaat.Client`, `Yaat.Client.Core` and `Yaat.Sim`; `Yaat.Client.UI.Render.Tests` references `Yaat.Client`; `Yaat.LayoutInspector.Tests` and `Yaat.PrecomputeCache.Tests` reference their tool.
- **yaat-server** (sibling repo): `Yaat.Server` references `Yaat.Sim` as a project reference; of its tools only GuideCapture references `Yaat.Client`, the client-driver MCP compiles yaat's `src/Yaat.Client/Automation/Protocol/*.cs` as linked source, and the MCP's tests reference `Yaat.Client`, `Yaat.Client.Core` and `Yaat.Sim`; yaat references no yaat-server project (see the footgun below). Its own Task Index, layers and file maps are in `docs/architecture.md` of the yaat-server repo.

## Integration Footguns

- **Restore an `AircraftState` holding an approach clearance** (`AircraftState` / `PhaseList` / `PendingApproachInfo` `FromSnapshot`) → `NavigationDatabase` must be initialized first: `ApproachClearance.FromSnapshot` re-resolves `Procedure` from it, and without it the restore throws (`NavigationDatabase.Instance` is not initialized)
- **Modify `AircraftState`** → must mirror changes in `AircraftSnapshotDto.cs` + add migration in `SnapshotSchemaMigrator.cs`
- **New command type** → must add to `CanonicalCommandType` enum, `CommandRegistry` definitions, AND the verb's parse (`CommandParser.cs` switch), AND classify it in `TowerPlanWriter.WriteOf` (the build fails until it is). `CommandScheme.Default()` is derived from `CommandRegistry.All`, so it needs no edit. Tests enforce completeness.
- **New phase** → must add `[JsonDerivedType]` attribute in `PhaseSnapshotDto.cs` for serialization
- **A new project that `Yaat.Sim` or a WASM front-end references** → add it to yaat-server's `src/Yaat.Server/Dockerfile`, which copies each project by name (its `.csproj` for the restore layer, then its source); a `dotnet build` of either repo does not catch the omission.
- **yaat compiles no yaat-server project** → `yaat.slnx` names none and no yaat project references one (GuideCapture, which hosts the server in-process, is a yaat-server tool). A yaat build, prek's pre-push `dotnet build` included, therefore does not compile yaat-server: a `Yaat.Sim` change that breaks it is caught by `tools/test-all.ps1` and the yaat-server step of yaat CI, not by the push hook. The two WASM projects' post-publish `wwwroot` copy is a file copy, not a compile edge.
- **A test project (or a tools/ project a test references) added to `yaat.slnx`** → add it to `tools/yaat.tests.slnf` too, or `tools/test-all.ps1` never builds or runs it: the script fails fast, naming the `tests/` project, when one in `yaat.slnx` is missing from the filter
- **New scenario-JSON field that names an airport or ARTCC** → add it to `ScenarioResourceManifest` as well as the loader, or the server's load never prefetches it (`ScenarioResourceManifestTests.Corpus_LoaderAsksForNoAirportOutsideTheManifest` catches the airport half)
- **A drag gated on `IsLeftButtonPressed` in a pointer-move handler** → breaks on a touch-display Mac, where the emulated mouse's moves carry no button flag; latch whether an earlier move of the gesture carried it and cancel only when it did, as `VStripsView` does (`MovePress`, `MoveDrag`, `_heldButton`). The shared `HeldButtonLatch` (`src/Yaat.Client.Strips/Input/`; `Reset` at press, `ReleasedElsewhere` per move) backs the scope datablock and RUNDOWN drags, the favorites bar's drag-to-reorder, the Airport Editor's Space+left pan and `VStripsView`'s strip drag and press. Any new drag handler uses it rather than reading the flag.

## Test locations

> Before adding a test, open [`docs/test-map.md`](./test-map.md): it maps every *class* of test (shape → folder → what it pins → harness → placement rule) by subsystem, so you can tell whether a behaviour is already pinned and where the new test belongs. The list below is the flagship-file index; the map is the almanac.

Each area doc lists the test locations of its area. The test projects are these.

- **Phraseology tests**: `tests/Yaat.Phraseology.Tests/` — the spellers (`NumberWordsTests`, `NameWordsTests`, `CompactTests`, `NatoSpellingTests`, `FacilityShortnameTableTests`), the controllers' words (`ControllerWordsTests`, `TrafficWordsTests`), `PilotWordsTests` (the words of pilots' own calls) and `BorderTests` (the library references no YAAT assembly)
- **Sim tests**: `tests/Yaat.Sim.Tests/` — commands, phases, physics, parsers, nav data
- **Client tests**: `tests/Yaat.Client.Tests/` — view model logic, command input
- **UI tests**: `tests/Yaat.Client.UI.Tests/` — headless window tests for views and layout. `Views/MessageBoxDialogTests.cs` drives a custom and a standard MsBox dialog to a button click so a MessageBox.Avalonia pin that does not load against the shipped Avalonia (the 3.x line under Avalonia 12, GitHub #437) fails there instead of in a user's dialog. `Views/ClearedForTakeoffFlyoutTests.cs` drives the Cleared for takeoff flyout's boxes and rows (VFR and IFR) against the commands they send.

  `Views/ScopeMenuCueTests.cs` (the host's cue and highlight reach the open Scope, its canvas places the cue against the frame's tracks and repaints on a change).

  `Automation/AutomationWaitUntilTests.cs` (the pipe's `wait_until` on a stub `IAutomationState`: each condition kind holds and reports its last value, `mode: all`, a timeout answers met=false rather than an error, an absent callsign reads `absent`).
  `Automation/AutomationPointerTests.cs` (`SyntheticMouse` hover raises PointerEntered once and sets IsPointerOver on a context-menu item; a drag captures on the press, delivers every held move through the capture, releases at the target and loses the capture once; the settings quick-commands drag reorders a row; the ground runway menu hover previews the route; the pipe `hover`/`drag` answer the element type, the site and the steps, a selector hover lands on the element centre, a hover outside the client area is OUT_OF_BOUNDS, a hover in a disabled window is ELEMENT_DISABLED, a hover during a drag is UNSUPPORTED_OPERATION, and bad params are INVALID_PARAM naming the param; the tests whose input must reach a shown window skip without an interactive desktop, through the linked `InteractiveDesktop.cs` probe).

  `log_matches` sees only lines added after the call (also across a log trim) and skips `IsHistory` lines, bad kinds, regexes and rates are `INVALID_PARAM`, the screenshot is taken at the matching poll, `then` actions run in order on a match and not on a timeout
- **UI render tests**: `tests/Yaat.Client.UI.Render.Tests/` — headless tests that need real pixels (`UseHeadlessDrawing = false` + Skia, as yaat-server's `tools/Yaat.GuideCapture`), a separate assembly because the headless setting is per-assembly; `Automation/AutomationScreenshotTests.cs` (the pipe's `screenshot`: window and element captures at the render scale, overlay popups included).

  It links `AutomationHostFixture.cs`, `AutomationPipeTestClient.cs` and `ModuleInit.cs` from `Yaat.Client.UI.Tests` rather than copying them.
- **Shared loader**: `TestVnasData.EnsureInitialized()` — always use this, never synthetic stubs

## Deep docs

Docs that no area doc links. The annotated list with summaries is [README.md](README.md), Subsystem docs.

| Area | Deep-dive doc(s) |
|------|------------------|
| Test class almanac (shape → folder → what it pins → harness → placement rule) | [test-map.md](test-map.md) |
| yaat-server (its Task Index, layers and file maps) | `docs/architecture.md` in the yaat-server repo |
