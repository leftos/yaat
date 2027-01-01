# Client MainViewModel & App Orchestration

> Read this before touching `MainViewModel` (any partial), `MainWindow.axaml.cs`, or wiring up a new SignalR-driven
> client feature. `MainViewModel` is the integration seam between `ServerConnection`, the four sub-VMs
> (`Ground` / `VStrips` / `VTdls`, and the Scope's `ScopeViewModel`s), `UserPreferences`, the speech pipeline, and the window. Almost every
> client feature touches it, and four invariants here bite if you miss them: the **threading/marshaling contract**,
> the **three-path scenario bootstrap**, the **session-settings echo guard**, and the **shutdown re-entrancy protocol**.

This doc owns the orchestration / threading / lifecycle layer. Each partial's files are in the File map below; for what happens once a command leaves the client see [command-pipeline.md](command-pipeline.md) and [command-handlers.md](command-handlers.md); for the wire shapes of the DTOs the VM consumes see [training-hub-contract.md](training-hub-contract.md).

## Overview

`MainViewModel` is a single root view-model (`ObservableObject`, CommunityToolkit.Mvvm) that `MainWindow` constructs directly — there is **no DI** (`MainWindow.axaml.cs`, `new MainViewModel(new AvaloniaFilePickerService(this))`).

It owns one `ServerConnection` (`MainViewModel.cs`), the `UserPreferences` mirror, the `CommandInputController`, the speech-recognition services, and the visible sub-VM `Ground`, the Scope view models (`PrimaryScope`, `ExtraScopeViews`) plus the dynamic `StripsEntries` / `TdlsEntries` collections.

The View talks to the VM through bindings and a small parameterless-event bridge; the VM never reaches a control directly (MVVM).

The class is split across partial files by concern. The split is purely organizational — they all compile into one
`partial class MainViewModel`, so a private field declared in `MainViewModel.cs` is visible from
`MainViewModel.Timeline.cs`, etc.

## File map

| File | Owns |
|---|---|
| `MainViewModel.cs` | The root VM: constructor + event subscriptions; the Session settings panel's `Session*` fields and their echo guard; `SendCommandAsync` (the command line's entry: it hands `CommandText` to `SendTextAsync` in `MainViewModel.TextSend.cs`); nav-data init (`InitializeNavDataAsync`); tab / pop-out index arithmetic (`IsTabVisible` / `FindNextVisibleTabIndex` / `EnsureSelectedTabVisible`); terminal-filter toggles + solo (`_isProgrammaticTerminalToggle`); session-settings echo guard (`_isApplyingSessionSettings`); `BuildSpeechContext`; speech-result handlers; `ApplySimState`; the `GridLayoutReset` / `RequestCommandInputFocus` / `RequestCommandInputSelection` / `TerminalFilterChanged` View-bridge events; `RequestSettings(SettingsSectionId? section)` → `SettingsRequested`, the one path every Settings opener takes (view right-click menus, the Open Settings key, status-bar links, the pilot-voice banner), handled by `MainWindow.ShowSettingsDialogAsync`; a null section (the Open Settings key, Ctrl+, by default) opens the window at General, and a request that reaches an open window from code brings it to the front (at the requested section, or the current one for null). Settings is modal over every window `Views/OpenWindows.cs` lists, pop-outs included, without touching `IsEnabled`: `SettingsWindow` blocks their pointer, key and text input with tunnel handlers and their tap gestures with class handlers, so the windows keep their look for the live preview and a press brings Settings forward; the Open Settings key therefore does nothing while Settings is open (it is not scoped to Settings itself). `ShowSettingsDialogAsync` records the focused element of the active window before opening and `RestoreFocusAfterSettings` puts focus back on close, falling back to the command input when that element is gone, hidden, disabled or in a menu (Tools › Settings… leaves focus on its menu item). `SettingsImported` / `NotifySettingsImported(itemTypes)`: an Import / Export hub opened outside Settings (Tools › Import / export…, the favorites panel, the column chooser) applies at once and raises it; `MainWindow.OnSettingsImported` runs `ApplyCommittedSettings` and re-applies the grid layout to the live grids when it was imported. |
| `MainViewModel.TextSend.cs` | Partial: the text-send resolution chain (see **The command pipeline entry point**): `SendTextAsync(string text, ICommandTextSink sink, CommandScheme scheme)` (the scheme is always passed: the command line sends the user's, the Radar's entry its own per entry), `TryHandleRpoCommand`, `TryDispatchSoloNaturalCommandAsync`. `ICommandTextSink` (`ReportStatus`, `ReportError`, `ClearInput`, `AddHistory`, `AddWarning`) is where the chain reports its outcomes; `CommandLineSink` is the command line's own (and also the `ICallsignPickSink`, see `MainViewModel.CallsignPick.cs`), and the Radar's entry (`ScopeViewModel.Entry.cs`) supplies another. Every handler the text path reaches (the global-verb handlers, the dot handlers, `ResolveAircraft`) writes through the sink it is given, so a Scope entry never touches the command line's text or status. The measurement verbs (`RangeBearingViewState`'s `ArmSilently`, `RemoveSilently`, `ClearSilently`, `PlaceSilently`) and the bookmark seeks (`RewindToSeconds` with a sink) report through it too; the views' own measurement clicks and the timeline controls still use the command line's sink. |
| `MainViewModel.Rooms.cs` | Connect / disconnect / create-join-leave room; CRC lobby + room members; reconnect + server-restart banner; `ApplyRoomState` / `ClearRoomState` (which also seed and clear `RoomLoadingBy`, and keep `_roomCreatorInitials`); `RelabelRoomTitle` (rebuilds `ActiveRoomName` as `({label}) {initials}'s Room` from the `ArtccId` of a scenario load result, `ScenarioLoadedDto`, recording load result or `ScenarioUnloadedDto`; a null or blank label leaves it); `JoinCreatedRoomAsync` (closes a room this client created, via `CloseRoom`, when joining it throws); aircraft assignments + RPO control (`TakeControlAsync` / `GiveControlAsync` / `ReleaseControlAsync`); the browser links. |
| `MainViewModel.Artcc.cs` | The two ARTCCs. The person's own is `UserPreferences.ArtccId` (home at sign-in, or the first permitted one when the stored one is not permitted), which joining a room never changes: the Load Scenario list, the live-session picker and request, the scenario editor's default, the member ARTCC a join sends and Settings read it. `ActiveArtccId` is the loaded scenario's ARTCC (`ApplyScenarioArtcc`, `SetScenarioArtcc`; cleared in `ClearScenarioState`), else the own one: the scopes' and Ground's maps, the extra-view airport picker, live weather and the weather windows, the CRC alias pairing (a change reloads the aliases) and the Discord line read it. The web clients' links carry the own one, since those clients use it only as the member ARTCC of their join. `PermittedArtccs` is the server's answer on connect. |
| `MainViewModel.Scenario.cs` | Scenario load / unload / restart; difficulty + setup plan: the pre-send parse (`ScenarioIdentity`, `ScenarioSetupPlan`, `FilterByDifficulty`) runs off the UI thread under `Task.Run`; **`ApplyScenarioBootstrap`** (the fan-out router); `ApplyScenarioResult` (loader path); `OnScenarioLoaded` (broadcast path). Load and Unload are mentor-only (`CanLoadScenario` / `CanUnloadScenario` gate on `IsNonMentor`); Restart is open to any room member; rejections raise a terminal warning via `ReportScenarioActionFailure`, not just `StatusText`. `ClearScenarioState` (unload, and through `MainViewModel.Rooms.cs`'s `ClearRoomState` on Leave room) also empties every open Strips/TDLS view — `StripsEntries` via `VStripsViewModel.ApplyBayConfig(null)` (primary + secondary VM) and `TdlsEntries` via `VTdlsViewModel.Clear()` — since strips and PDCs are pushed state nothing else retracts. The load overlay's feed and the room-loading gate (`OnScenarioLoadProgress`, `OnRoomLoadingChanged`, `SetRoomLoadingBy`, `RoomLoadingBy` / `IsRoomLoading`, `ReportLoadFailure`; see **Scenario load overlay and the room-loading gate**). The Discord rich-presence publish: `RichPresence` (`IRichPresencePublisher?`, assigned by `MainWindow`, null in headless hosts), `StartRichPresence(elapsedSeconds)` at the end of `ApplyScenarioBootstrap` and of `MainViewModel.Timeline.cs`'s `ApplyRecordingResult`, `RefreshRichPresence` on each Settings Apply and a late scenario name, cleared in `ClearScenarioState`. `ExportRoomAsScenarioAsync` calls the hub, saves the returned JSON via `IFilePickerService`, and returns the aircraft still needing preset commands or deletion for `MainWindow` to show in `ScenarioExportReviewWindow`. |
| `MainViewModel.LoadAvailability.cs` | What follows `CanLoadScenario`, wired by `WireLoadAvailability` off `PropertyChanged` / `Aircraft.CollectionChanged`: `CanExportRoomAsScenario` (also at least one aircraft), which gates Export Room as Scenario, and `LoadRecordingCommand`, since loading a recording needs the same role. |
| `LoadOverlayViewModel.cs` | The scenario-load progress overlay's state (`LoadOverlay`, owned by `MainViewModel`) and its `LoadStepViewModel` rows: `LoadId` / `Sequence` ordering, result-vs-event precedence, close rules. Not a partial. |
| `MainViewModel.Aircraft.cs` | SignalR aircraft handlers (`OnAircraftUpdated` / `OnAircraftSpawned` / `OnAircraftDeleted`); terminal-entry broadcast; speech-bubble attach; `OnPilotTransmissionReceived` → `PilotVoiceService` (the `PilotTransmissionBroadcast` gate); `OnSimulationStateChanged`. |
| `MainViewModel.Timeline.cs` | Rewind / recording / export-progress. Timeline markers: colour-coded finding ticks (red Safety, amber Warning, blue Coach) + grey command ticks from the command-marker buffer (`_commandMarkerHistory` + `_commandMarkerLock`), the periodic poll (`RefreshTimelineMarkersAsync`), click-to-rewind (every jump refused while `IsRoomLoading`: `CanRewind` on the six jump commands, and `RewindToSeconds` itself), hover details, the per-aircraft filter from the Session Report Aircraft tab. Save/load recording injects/reads the `bookmarks.json` archive entry; `ApplyRecordingResult` is a scenario-identity writer outside the bootstrap router, so it makes its own `StartRichPresence` call. Also the shared bug-report bundle writer: `FetchRecordingForBundleAsync` (pause + export with progress) and `WriteBugReportBundleAsync` (recording entries with bookmarks folded in + client/server logs, and `server.json` — the dialled URL's scheme, host and port, host scrubbed — when connected), used by Save bug report bundle and File Bug Report. |
| `MainViewModel.ReplayBubbles.cs` | Partial: the Timeline Bar's replay command bubbles: `ReplayCommandBubbles` (the model the Radar and Ground views draw), the `ShowReplayCommandBubbles` toggle (saved by `UserPreferences.SetShowReplayCommandBubbles`), `UpdateReplayBubbleGate` (a replay, not a live session, with the toggle on), `RevealReplayBubbles` (fed by `MainViewModel.Aircraft.cs` as terminal lines become visible, cleared on a jump or another member's rewind) and the 100 ms timer that ages them while the replay plays |
| `MainViewModel.Bookmarks.cs` | Shared timeline bookmarks — server-authoritative, synced across RPOs (GitHub issue #288): `Bookmarks` mirror collection; add / quick-add / rename / delete route through hub RPCs (`ServerConnection.Add/Rename/DeleteBookmarkAsync`); `ApplyBookmarks` reconciles from the `BookmarksChanged` broadcast / `RoomStateDto.Bookmarks` join seed; `BookmarkNamePromptRequested` event (view shows the name popup); `SnapshotBookmarks` for the recording-save `bookmarks.json` stitch. `FindNextBookmark` / `FindPrevBookmark` compare each bookmark's whole second, where a seek leaves the clock. The right-click Flag… lives here too: `SendFlagAsync` (hub `AddFlag`, outcome in the status line) sends nothing once `RunNumber` has moved on since the click, and `CanFlagLine` takes a terminal line whose second has come and whose sequence is past `RunStartSequence`; a scenario load or restart, a recording load and joining or leaving a room start a new run (a rewind, or a reconnect into the same run, does not). Cleared at session boundaries alongside `Aircraft.Clear()`. Also owns the client half of the `BM` verb (`TryHandleBookmarkLocallyAsync`): `BM LIST` prints to this client's terminal only and `BM GO/NEXT/PREV` drive `RewindToSeconds`, while add/rename/delete fall through to `MainViewModel.HandleBookmarkGlobalCommand` → `SendCommandAsync` → the server. A `FLAG` with no typed callsign goes through `GlobalCommandHandlerFor`; `TimelineBookmarkVm.Label` shows a flag about an aircraft as `callsign: note`. |
| `MainViewModel.RpoPilotSettings.cs` | Partial: the two RPO-mode pilot settings of the Session settings panel, `SessionRpoShowPilotSpeech` and `SessionPilotsSayWhenToDescend`, `SessionPilotsSayWhenToDescendLabel` (the second one's label with the student position's suffix), and `SendRpoPilotSettings`, which sends this user's defaults at scenario bootstrap: for the second one the default of the student's position (`UserPreferences.GetPilotsSayWhenToDescend`), also set on the session property |
| `MainViewModel.PilotVoiceWarning.cs` | Solo missing-pilot-voice warning: `RefreshPilotVoiceWarning` (banner), `ConfirmResumeAsync` (the once-per-session modal through the view's `PilotVoiceWarningPrompt` hook, called by `TogglePauseAsync`, typed `UNPAUSE` and `TogglePlayback`), the banner's Voice settings button (`RequestSettings(SettingsSectionId.Speech)`), `ResetPilotVoiceWarningSession` (scenario/recording load, room change; not a reconnect). See [solo-training-pilot-speech.md](solo-training-pilot-speech.md). |
| `MainViewModel.cs` (solo advisory settings) | `SessionSoloAdvisoryPrefill` (+ `SessionSoloAdvisoryPrefillIndex` for the combo) and `SessionSoloAdvisoryLiveCheck`: client-only session copies of the two preferences, shown while `ShowSessionSoloAdvisorySettings` (solo mode on), never sent to the server. `SeedSessionSoloAdvisorySettings` reseeds them from `_preferences` at the constructor, `OnActiveRoomIdChanged` (a non-null room, so a reconnect to the same room keeps them), the two scenario-load adapters (`ApplySessionSettingsFromScenarioLoaded`, `ApplySessionSettingsFromLoadScenarioResult`) and `ApplyRecordingResult`: the same points as `ResetPilotVoiceWarningSession`. A timeline seek and `ApplySessionSettings` leave them alone. |
| `MainViewModel.Weather.cs` | Weather load / clear commands (Load live weather also fetches and uploads the GFS grid; Save weather and Load weather embed and restore it; every weather loaded is marked as holding true wind directions); `OnWeatherChanged`; `WindsAloftSource` and `WindsAloftLine` (the METAR header's winds-aloft source line, the status bar's final load message); retains the raw METARs (`Metars`) for the METAR window, sorted favorites first (starred per student position, per scenario id when it has none: `RadarSettingsKey.MetarScope`), then alphabetically. |
| `MainViewModel.Nexrad.cs` | Partial: `Nexrad`, the room's precipitation picture: `OnNexradChanged` decodes a push on the thread pool and publishes it on the UI thread unless a newer push or a clear came first; `ApplyNexrad` sets or clears it at once (`ClearRoomState` clears it) |
| `MainViewModel.LiveSession.cs` | Live-traffic sessions (no authored scenario): `IsLiveSession` (server-computed, mirrored from the three activation DTOs: `LoadScenarioResult`, `ScenarioLoaded`, `RoomState`), the `LIVE` / `PAUSED` / `PLAYBACK` badge (`LiveSessionBadgeText` / `DescribeLiveSession`), `ShowGoLive` + `GoLiveCommand`, `StartLiveSessionAsync` (opens the load overlay titled `Live session`, applies the result through `ApplyScenarioResult`, then live weather), `CanStartLiveSession` (`CanLoadScenario` and a live-traffic feed, so it is off while a load runs). See [live-traffic.md](live-traffic.md) "Live sessions". |
| `MainViewModel.Strips.cs` / `MainViewModel.Tdls.cs` | Multi-facility strips / vTDLS tabs (`StripsEntries`): open/close per-facility entries (the same facility may be opened twice; duplicate tabs are told apart by the `DuplicateOrdinal` " #n" title suffix), split/unsplit (`SplitStripsEntryAsync` creates the entry's `SecondaryVm`; split mode + ratio persist for the student entry), strips zoom fan-out + persistence, the `Subscribe*Entry` / `Unsubscribe*Entry` collection-changed plumbing, per-entry pop-out persistence. |
| `MainViewModel.ViewInstances.cs` | Extra Ground windows (#434): `ExtraGroundViews` (`GroundViewInstance`, ordinals ≥ 2), the `CreateGroundViewModel` factory the primary also uses, `OpenExtraGroundView` / `CloseExtraGroundView` / `ReconcileExtraViews` (profiles; Ground only), late seeding from the stashed scenario bootstrap / airport position, and the `AllGroundViews` enumerator every Ground fan-out site loops over. One app-wide `SelectedAircraft`. See **Extra view instances** below. |
| `MainViewModel.CrcAliases.cs` | CRC alias support: the `CrcAliasStore` instance, `BuiltInDotCommands` (the reserved names YAAT's own dot commands own: scope markers, `.rbl` / `.norbl`, `.reloadaliases`, `.scope`, `.view`), `LoadCrcAliasesAsync` (startup + ARTCC change + Settings Apply + `.reloadaliases`; each start is kept as the public `CrcAliasLoad` task, which completes once its terminal line is added and which UI tests await), `TryHandleCrcAlias` / `RunCrcAlias`, and `BuildCrcAliasContext` (flight-plan fields for `$dep`/`$arr`/`$route`/`$fullroute`, read off `SelectedAircraft`). Client-only — nothing here reaches the server. |
| `MainViewModel.Scope.cs` | Radar commands: `TryHandleScopeCommand` (`.scope range <nm>` (the profile's limits: 0.125-256, ERAM 0.25-1300) / `.scope template <id>` / `.scope brite <group> <value>` / `.scope map <id> <on\|off>` / `.scope db <item> <value>` / `.scope pref <save\|saveas\|load\|rename\|delete>` / `.scope profile <stars\|eram\|mixed>` / `.scope datablock <default\|euroscope>`; it runs on `OpenScope`, in `MainViewModel.ScopeHosting.cs`, as typed; `RunScopeCommand(ScopeViewModel, string)` is the toolbar's and cards' entry and runs it on that Scope), the room's Scope profile (`ScopeProfile`, picked once when the student position first arrives; `PickScopeProfileByHand`) and datablock setting (`ScopeDatablock`, picked with it; `PickScopeDatablockByHand`) and `GetCachedVideoMap` (the video-map cache lookup behind the Scope's own map toggles). Client-only. |
| `MainViewModel.ScopeHosting.cs` | Where the Radar lives: `PrimaryScope` (the `ScopeViewModel`, built with the VM and alive until app exit, shown as the main window's Radar tab or popped out), `IsScopePoppedOut` (pref key `ScopeViewKey` = "ScopeView"; its change calls `OnTabPoppedOutChanged`), `ActiveScope` (the Scope whose canvas last took focus) and `OpenScope` (`ActiveScope` else `PrimaryScope`, never null: typed `.scope` / `.view` verbs always act on it), `AllScopeViews`, `SaveOutgoingScopeStates` / `RestoreScopesForSettingsKey` (each Scope's view saved on a load and restored under the Radar settings key: `ActiveRadarSettingsKey`, the student position from `ActiveStudentPositionKey`, else the scenario id when file-safe; none for a live session with no position), `ReconcileExtraScopeViews` (a layout's apply: closes the extras it does not list, opens the missing numbers from their own saved state), and `ScopeStoreFactory` (the pref-set and profile stores; a headless test swaps it). Client-only. |
| `MainViewModel.ScopeFeatures.cs` | The `.scope` verbs the Scope's features add, tried after every built-in verb: it offers the typed verb and its parts to the map tools and the datablocks features and returns the first taker's status text. Client-only. |
| `MainViewModel.ScopeMapTools.cs` | The map tools' `.scope` verbs (`mva`, `lock`, `center`, `rr`, `wx`, `fix`, `dcnf`), the marker verbs `.ff`, `.marker`, `.markers` and `.nomarkers` on the open Scope, and the weather lines its overlay draws. Client-only. |
| `MainViewModel.Measure.cs` | Partial: which map surface the distance measuring tool's typed `.rbl A B` places on — `ActiveMeasureView` (the last Ground or Scope canvas to take focus or a press; the primary Scope before any, and again when the Scope that took it closes), `ActiveMeasureScope`, `SetGroundMeasureActive` (the Ground canvas took focus or a press; a Scope's is `SetActiveMeasureScope`), and `MeasureSurface` (the view tag, track lookup, units and, for a Scope, the owning Scope a line or anchor is stamped with). Client-only. |
| `MainViewModel.Views.cs` | `TryHandleViewCommand` (`.view <name> <on\|off\|dock>` and `.view <name> tear <corner> <dx> <dy>`, names as `ScopeViewModel.IsViewName` takes them, after `TryHandleScopeCommand` in the dot-command chain: opens, closes, docks or tears off a view of the Scope's views dock, echoing even when the state is unchanged; `.view check pos\|emerg` shows that list in the Check List view; bad input gives the `ViewUsage` text) and `RunViewCommand(ScopeViewModel, string)` (the dock and toolbar's entry: runs it on that Scope without command history; `RunViewCommand(string)` runs it on `OpenScope`). Client-only. |
| `MainViewModel.CallsignPick.cs` | Partial: the callsign pick list's send side: `ICallsignPickSink`, `SendFromCommandBox`, `TryKeepPick`, `RefuseAmbiguousCallsign` ([command-input-ux.md](command-input-ux.md)). |
| `MainViewModel.Favorites.cs` | Quick-command favorites bar/panel (ground overrides, blank spacers) over `FavoriteStore`. `DisplayFavorites` = the visible sets' favorites (`FavoriteDisplayEntry`: favorite + container id) in the stored bar order (`FavoriteStore.ComposeDisplay`, ordered by `FavoriteSetOrdering.Normalize` over `UserPreferences.FavoriteSetOrder`); `FavoriteSetRows` feeds the Sets flyout (Global/airport/scenario slots + every named set) and `MoveFavoriteSet` swaps a row with its visible neighbour; mutators are container-aware (`FindFavoriteSlot` routes an edit to the base pool or the owning set): membership-based Add/Update/Delete, container-scoped reorder/blank-insert, `FavoriteContainerOption` picker rows (on-demand airport/scenario containers); set load/unload + all-sets bundle import and zip import/export passthroughs. The ctor subscribes `UserPreferences.FavoriteSetsChanged` → `Dispatcher.UIThread.Post(RefreshDisplayFavorites)` so Favorites Editor mutations reach the live bar. A favorite whose text holds `&1` / `&name` fields is loaded, not sent: `ExecuteFavoriteAsync` and `AppendFavoriteToInput` (Ctrl-click) load it into the command box with the first field selected, `LoadFavoriteFromMenu` does the same for the aircraft menu, and `_favoriteFields` (a `CommandFields`) plus `TryLeaveFavoriteField` carry the field state that Tab and Enter in `CommandInputView` read (command-input-ux.md, Favorite fields). |
| `MainViewModel.ArrivalGenerators.cs` | Live arrival-generator editing: open the editor window (handing it the `ArrivalGeneratorsSaveAsContext`), push edits to the sim. Save as is `ArrivalGeneratorsSaveAs.cs`. |
| `ScenarioBootstrap.cs` | The `ScenarioBootstrap` record — the common projection the three activation paths feed `ApplyScenarioBootstrap` (its `StudentPositionCallsign` sets `ActiveStudentPositionKey`). |
| `RadarSettingsKey.cs` | `RadarSettingsKey.For(studentPositionCallsign, scenarioId)`: the key the Radar's saved view, favourite video maps and favourite METAR stars are kept under — the student position's callsign uppercased, else the scenario id when `ScopePrefSetStore.IsSafeScenarioId`, null with neither (nothing is kept); `MapScope` / `MetarScope` pick the preference scope. |
| `Views/MainWindow.axaml.cs` | View side: creates the VM, subscribes the bridge events, materializes a TabItem-or-Window per tab/entry, owns the shutdown protocol (`OnClosing`). |
| `MainViewModelStartupLoads.cs` | IMainViewModelStartupLoads (nav data + CIFP + NavigationDatabase.Initialize, the vNAS config load, whether the delayed update check runs) and DefaultMainViewModelStartupLoads (the app's own, unchanged); the internal MainViewModel.StartupLoads is read once per constructor and a test host swaps it |
| `MainViewModel.HoldForRelease.cs` | Partial: hold-for-release rundown mirror + REL release commands (HeldDeparturesChanged handler, RoomStateDto.Rundown seed) |
| `MainViewModel.Timers.cs` | Partial: TIMER countdown mirror + cancel command (TimersChanged handler, RoomStateDto.Timers seed, command-bar timers panel) |
| `MainViewModel.Controllers.cs` | Partial: online-controller list (OnlineControllers + CRC-grouped ControllerGroups) for the Controllers tab; refresh via GetOnlineControllers (each OnlineControllerDto carries the HandoffCode the coordination flyouts send for HO), re-fetched on CRC membership + scenario load/unload |
| `MainViewModel.ActivePosition.cs` | Partial: active-position (TCP) indicator/dropdown in the input bar (ActiveTcp + ActiveTcpOptions); seeded from the bootstrap PositionDisplayConfig, follows PositionDisplayChanged (standalone AS only), also keeps the config's ScratchpadMaxLength (3 for a facility with no STARS configuration), an ERAM position shows as C{sector}, a tower student with no TCP keeps an empty ActiveTcp and its ActivePosition, ActivePosition/ActingCallsign/ActingTrackFacilityId raise PropertyChanged, picking a TCP sends AS [TCP] |
| `MainViewModel.ActiveRunways.cs` | Partial: RoomActiveRunways (the client's server-authoritative copy of the room's active runways, replaced wholesale by every payload that carries them; cleared by ClearActiveRunways) and the active-runways section of the session-setup popup (ApplyLoadResultActiveRunways opens it from the loader's own result only, SubmitActiveRunwaysPromptAsync sends one ARWY per airport, Cancel prints the hint) |
| `MainViewModel.SessionSetup.cs` | Partial: the "Session setup" popup that holds the active-runways section and the solo student's "Positions you work" section (ApplyLoadResultSessionSetup, ApplySoloTrainingModeReply, one OK/Cancel for both; closes with the scenario) and the Session settings panel's "Positions you work" row (SessionStudentLowestWorkedLevel, sends SetStudentLowestWorkedLevel at once, puts a refused change back) |
| `MainViewModel.SpeechTelemetry.cs` | Partial: the one-time speech-telemetry opt-in — SpeechTelemetryPrompt (set by the view; null in headless hosts means never prompt), OfferSpeechTelemetryIfDueAsync (raised on first speech enable and once on window open, never two dialogs at once), and the pending-sample upload against the connected server. |
| `MainViewModel.BugReport.cs` | Partial: Scenario → File bug report — BugReportPrompt (view-supplied form), writes a bundle under %LOCALAPPDATA%/yaat/bug-reports/ (recording + logs in a room, client log alone otherwise), opens the prefilled GitHub issue and reveals the bundle via FileReveal. |
| `MainViewModel.ConflictAlerts.cs` | Partial: terminal conflict-alert pairs (ApplyConflictAlerts from ConflictAlertsChanged broadcast/RoomStateDto seed, projected onto AircraftModel.ConflictPeerCallsign for both members; an aircraft in several STARS pairs gets its most urgent one from StarsPairFor: unsuppressed and unacknowledged, then unsuppressed, then the first suppressed, in broadcast order; SeedConflictPeer, which picks the same way, covers an aircraft appearing after the broadcast; ConflictAlerts and ConflictAlertsApplied expose the pairs to the Scope's LA/CA/MCI list). Not carried on AircraftDto — see docs/radar-datablock-layout.md § Conflict alerts. |
| `MainViewModel.AtpaResults.cs` | Partial: ATPA in-trail pairs (ApplyAtpaResults from the AtpaResultsChanged broadcast/RoomStateDto seed, projected onto the trailing aircraft's AtpaLeadCallsign/AtpaAllowedSeparationNm/AtpaConeState; SeedAtpaResult for late-added aircraft). Same never-on-AircraftDto rule — see docs/radar-tools.md § ATPA cones. |
| `MainViewModel.CrrGroups.cs` | Partial: the room's ERAM CRR groups (`CrrGroups`, replaced whole by ApplyCrrGroups from the EramCrrGroupsChanged broadcast/RoomStateDto seed, emptied when the scenario is cleared). Each member's label rides `AircraftModel.EramCrrGroup`; the groups are not projected onto aircraft. |
| `MainViewModel.CoordinationLists.cs` | Partial: the room's STARS coordination (RD) lists (`CoordinationLists`, unfiltered by position, replaced whole by ApplyCoordinationLists from the CoordinationListsChanged hub event/RoomStateDto seed, emptied by ClearScenarioState; one log line per unknown status per push). The Radar view's merged RUNDOWN list reads it through `RundownRows.Build`. |

## Threading & marshaling contract

`ServerConnection` raises its events on a **SignalR background thread**. The Avalonia UI objects the VM mutates —
the `Aircraft`, `TerminalEntries`, `CrcLobbyClients`, `CrcRoomMembers`, `RoomMembers`, `TimelineMarkers`
`ObservableCollection`s and every `[ObservableProperty]` setter — are **UI-thread-only**. So the rule is:

> **Every `ServerConnection` event handler that mutates an `ObservableCollection` or an observable property must wrap
> its body in `Avalonia.Threading.Dispatcher.UIThread.Post(...)`.**

This holds for `OnAircraftUpdated`/`Spawned`/`Deleted`, `OnSimulationStateChanged`, `OnTerminalEntry`, `OnReconnecting`/`OnReconnected`/`OnConnectionClosed`, `OnServerRestarting`/`OnServerRestartReady`/`OnServerRestartComplete`, `OnRoomAvailableForCid`.

It also holds for `OnRoomMemberChanged` (**not** the only writer of `RoomMembers` — `ApplyRoomState` seeds it from `RoomStateDto.Members`, because the server's join-time push can land before `ActiveRoomId` is assigned and get dropped by this handler's room guard).

The rest are `OnCrcLobbyChanged` (logs first, then posts — `MainViewModel.Rooms.cs`), `OnCrcRoomMembersChanged`, `OnWeatherChanged`, `OnArrivalGeneratorsChanged`, `OnPositionDisplayChanged`, `OnAircraftAssignmentsChanged`, `OnScenarioLoaded`/`OnScenarioUnloaded`, `OnSessionSettingsChanged`, `OnKickedFromRoom` and `OnRoomRetired`. `OnNexradChanged` also posts, after decoding the picture on the thread pool.

Omit the `Post` and you get intermittent cross-thread crashes that unit tests will not catch.

**The deliberate exception:** `OnPilotTransmissionReceived` (`MainViewModel.Aircraft.cs`) does **not** marshal. It only reads preference/scalar state and calls `_pilotVoice.Enqueue(...)`; it never touches an `ObservableCollection` or observable property, so it is safe to run on the SignalR thread. The contract is "marshal before touching UI state," not "marshal unconditionally" — but when in doubt, marshal.

These other thread crossings exist outside the plain SignalR handlers:

- **Global PTT key hook.** `GlobalKeyHookService` fires `KeyDown`/`KeyUp` on a background thread (so PTT works while another app is focused). `MainWindow.OnGlobalKeyDown`/`OnGlobalKeyUp` (`MainWindow.axaml.cs`) post to the UI thread before calling `vm.SpeechService.StartPtt()`/`StopPtt()`, edge-triggered via `_globalPttActive`.

  The hook is only installed when `App.GlobalKeyHookEnabled` is set, which `Program.Main` does; headless UI test hosts leave it off so they never install a native OS-wide hook (libuiohook's X11 teardown kills a display-less Linux test host with exit code 1).
- **Speech service callbacks.** `_speechService.StatusChanged` and `CommandReady` fire off-thread; `HandleSpeechServiceStatusChange` and `HandleSpeechServiceCommandReady` (`MainViewModel.cs`) both post.
- **Speech context provider (a *pull*, not a callback).** `SpeechRecognitionService.ProcessPipelineAsync` pulls the
  context provider — `BuildSpeechContext` — on its `Task.Run` background thread at PTT release. `BuildSpeechContext`
  reads UI-thread-only state (`Aircraft`, `SelectedAircraft`, `Ground.DomainLayout`), so it self-marshals with a
  `Dispatcher.UIThread.CheckAccess()` guard and `Dispatcher.UIThread.Invoke(...)` — `Invoke` (blocking, returns the
  value) rather than `Post` because the caller needs the result. No deadlock: the pipeline is fire-and-forget, so the
  UI thread is never blocked waiting on it.
- **Scenario-load progress.** `_connection.ScenarioLoadProgress` → `OnScenarioLoadProgress` and `_connection.RoomLoadingChanged` → `OnRoomLoadingChanged` (`MainViewModel.Scenario.cs`) both post. They are subscribed once in the constructor, not around the invoke, because a progress event can arrive before or after `LoadScenario` returns. The overlay and the gate they feed are described in **Scenario load overlay and the room-loading gate** below.
- **Pre-send scenario parsing.** The parses a load runs before it sends (`ScenarioIdentity.ResolveFromJson`, `ScenarioSetupPlan.Create`, `ScenarioDifficultyHelper.FilterByDifficulty`) run under `Task.Run`, so a large scenario does not freeze the window while the overlay is up.

  The preference values they need are read on the UI thread before the `Task.Run`, and the view-model state they feed (the setup dialog's fields, the difficulty warnings, the per-scenario go-around preference) is applied after the await, back on the UI thread.
- **Export-recording progress.** `_connection.ExportRecordingProgress` → `OnExportRecordingProgress` (`MainViewModel.Timeline.cs`) posts. The download-update progress callback in `UpdateNowAsync` (`MainViewModel.cs`) posts too.

**The one off-UI-thread shared field:** the command-marker buffer. `RecordCommandMarker` (`MainViewModel.Timeline.cs`) appends to `_commandMarkerHistory` under `_commandMarkerLock` (a `System.Threading.Lock`, in `MainViewModel.Timeline.cs`) because the same buffer is read under that lock by the periodic `RefreshTimelineMarkersAsync` poll.

The lock guards only the list; the visible `TimelineMarkers` collection is still mutated via `Dispatcher.UIThread.Post`.

**Per-aircraft broadcasts must never trigger a global rebuild per event.** The server sends one `AircraftUpdated` per aircraft, so a
handler that runs an O(n) rebuild (the shown taxi-route overlay:
`Ground.RefreshShownTaxiRoutes()`) inside `OnAircraftUpdated` is O(n²) per tick — a UI-thread allocation storm that pins the dispatcher
for tens of seconds under dense ground traffic with overlays shown (#280). `OnAircraftUpdated` therefore calls `ScheduleShownRouteRefresh`
(`MainViewModel.Aircraft.cs`), which sets a `_shownRouteRefreshScheduled` flag and posts **one** refresh at
`DispatcherPriority.Background`; the Background job runs after the burst of Default-priority update jobs drains, collapsing N updates into one
rebuild. Apply the same coalesce pattern to any new per-aircraft handler that fans out into global work —
`RefreshShownTaxiRoutes` reconstructs every route on each call, so the ground path is the amplifier.

## Lifecycle: constructor wiring order

`MainViewModel(IFilePickerService)` (in `MainViewModel.cs`) wires things in a deliberate order:

1. **Preferences mirror** — `_isSpeechEnabled`, `_sessionSoloTrainingMode`, etc. seeded from `_preferences`.
2. **Speech pipeline** — order matters: `AudioCaptureService` → `SwappableSttEngine` (wrapping `SttEngineFactory.Create` for the
   preferences' `SttEngine` and `SttMode`) → `SpeechRecognitionService` (needs both, plus an `isModelReady` check).
   `_speechService.StatusChanged`/`CommandReady` are hooked here, and a fire-and-forget `PrewarmSpeechAsync` runs when
   `SpeechEnabled` so the first PTT press doesn't stall on model load. With Accurate mode and the rasr model downloaded, the startup
   engine decodes greedily (building it makes no native call) and the first prewarm runs `ApplySttEngineAsync` under `Warming`, which
   probes the beam and swaps it in. `ApplySttEngineAsync()` rebuilds the engine from the current preferences and swaps it in live (the
   latest request wins); it is the call Settings' Apply makes. `SttBench` (`SttBenchService`, with its `SttEngineSuspender`) is built right after
   the swap scheduler; a benchmark run swaps a stand-in engine in and rebuilds the real one after only if it was swapped out, and `MainWindow` cancels a run on close. See
   [speech-recognition-pipeline.md](speech-recognition-pipeline.md).
3. **Aircraft view filter** — `AircraftView = new DataGridCollectionView(Aircraft)` with the active/text filter.
4. **Sub-VM construction** — `Ground` built with the `SendCommandForViewAsync` callback and an aircraft
   lookup; `Ground.ShownAirportChanged` re-publishes `GroundShownAirportId`.
5. **Strips/TDLS student entries** — `StripsEntries[0]` and `TdlsEntries[0]` are created (always element 0), then
   `Subscribe*Entry` + the `CollectionChanged` hooks are attached.
6. **Pop-out flag restore** — the three fixed views (`IsDataGridPoppedOut`/`IsGroundViewPoppedOut`/`IsScopePoppedOut`/`IsTerminalPoppedOut`) and the **student** strips/TDLS entries restore from preferences, and `ReconcileExtraViews` recreates the extra Ground instances a layout lists from their saved ordinal and airport.
7. **`ServerConnection` event subscriptions** — the `MainViewModel` constructor wires each handler named in the contract above.
8. **Fire-and-forget init** — `InitializeNavDataAsync()`, `_vnasConfigService.InitializeAsync()`,
   `CheckForUpdateAsync()`, all three through the internal `MainViewModel.StartupLoads` (`IMainViewModelStartupLoads` in `MainViewModelStartupLoads.cs`), read once per constructor. The default is the production behaviour; `Yaat.Client.UI.Tests` installs offline loads (committed test navdata, no vNAS config request, no update check).

`InitializeNavDataAsync` (`MainViewModel.cs`) loads NavData + CIFP and calls `NavigationDatabase.Initialize(...)`, then flips `_commandInput.NavDbReady = true` and pushes elevation lookups into `ScopeMaps` / `Ground`. The constructor keeps its task as the public `NavDataInitialization`, which tests that assert `StatusText` await.

Until it completes, `NavigationDatabase.Instance` is null and `BuildSpeechContext` degrades (see Footguns).

## Scenario activation — three paths, one router

A scenario becomes active through **three** distinct entry points, and they all **must** funnel through `ApplyScenarioBootstrap` (`MainViewModel.Scenario.cs`):

| Path | Trigger | Entry method | Carries |
|---|---|---|---|
| **Loader** | This client invoked `LoadScenario` | `ApplyScenarioResult(LoadScenarioResultDto)` (`MainViewModel.Scenario.cs`) | full `AllAircraft`, sim state, session settings, active runways and the active-runways prompt; also pushes **this RPO's** preferences to the server |
| **Broadcast** | Another client loaded a scenario | `OnScenarioLoaded(ScenarioLoadedDto)` (`MainViewModel.Scenario.cs`) | same fields and active runways; does **not** push preferences (only the loading RPO does) and never prompts |
| **Join / reconnect** | `JoinRoom` returned a room with a scenario | `ApplyRoomState(RoomStateDto)` (`MainViewModel.Rooms.cs`) | snapshot incl. `ElapsedSeconds`/`IsPlayback`/`TapeEnd` and active runways |

`ScenarioBootstrap` (`ScenarioBootstrap.cs`) is a small record that exists precisely so the three differently-named
DTOs project into one shape (`ScenarioId`, `ScenarioName`, `PrimaryAirportId`, `PositionDisplayConfig` — its `TcpCode`, `ActivePosition` and `ScratchpadMaxLength` reach `ActiveTcp`, `MainViewModel.ActivePosition` and `MainViewModel.ScratchpadMaxLength` through `SetActivePositionFromServer`, which `OnPositionDisplayChanged` and the scenario unload call too; a pick in the active-position dropdown clears `ActivePosition` until the server answers; an ERAM position sets `ActiveTcp` to `C{sector}` and raises `PropertyChanged` for `ActivePosition`, `ActingCallsign` and `ActingTrackFacilityId` after `ActiveTcp`, which `ScopeViewModel.Viewer` follows —,
`FlightStripsConfig`, `Aircraft`, `ElapsedSeconds`, `SessionStartUtc`). `ElapsedSeconds` is how long the scenario has already been
running when this client picks it up: the loader and broadcast paths pass 0 (both fire as the scenario starts), the
join path passes the room's `RoomStateDto.ElapsedSeconds`. `ApplyScenarioBootstrap` then does the work common to all
three:

- sets `ActiveScenarioId`/`Name`/`PrimaryAirportId`, `SessionStartUtc` and `_commandInput.PrimaryAirportId`,
- rebuilds the `Aircraft` collection from the DTOs (recomputing `InitialDelayedSpawnCount` /
  `PendingDelayedSpawnCount`),
- fans out to `Ground.ApplyScenarioBootstrap`, `ScopeMaps.ApplyScenarioBootstrap` (the
  Radar's facility source, `Services/ScopeMapSource.cs`, which fetches the facility's maps itself and is also fed
  on the timeline/recording load, room position config, nav-db ready and scenario clear), `VStrips.ApplyBayConfig`, and the
  vTDLS bootstrap (`BootstrapStudentTdlsAsync`),
- ends in `StartRichPresence(bootstrap.ElapsedSeconds)`, which stamps the Discord start time (now minus the elapsed
  seconds, so a joiner's timer matches the room's) and publishes through `RefreshRichPresence` — see
  [discord-integration.md](discord-integration.md#desktop-client-rich-presence).

**Per-path extras stay at the call site:** the `ApplySimState` signature differs (the join path passes elapsed/
playback/tape-end; loader & broadcast use the 2-arg form), `_studentPositionType` and `_isAutoClearedToLand` are set
by the loader/broadcast paths, the `ApplySessionSettingsFrom*` adapter differs, and the loader path additionally fires
the `Send*` preference pushes. The join path needs no `_isAutoClearedToLand` line of its own: `ApplySessionSettingsFromRoom`
ends in `ApplyAutoClearedToLandLocally`, which sets the field from the room's shared value and re-stamps every aircraft.

**Every path stashes the generator editor's sources.** `StashScenarioGeneratorsAndPositions`
(`MainViewModel.ArrivalGenerators.cs`) fills `LatestArrivalGenerators` / `LatestVfrArrivalGenerators` /
`LatestOverflightGenerators` / `LatestPositions`, which Tools → "Edit Aircraft Generators…" opens against with no fetch
of its own. All three DTOs carry the four lists and all three entry methods call it; a path that skipped it would open
the editor empty, and Apply from an empty editor replaces the room's generators with nothing (#442).

**A recording load is a second scenario-identity writer.** `ApplyRecordingResult` (`MainViewModel.Timeline.cs`, reached by the loading client and by the `RecordingLoaded` broadcast) sets `ActiveScenarioId`/`Name`/`PrimaryAirportId` and `SessionStartUtc` (the manifest's resolved start) itself; it does not go through the router, so it makes its own `StartRichPresence(result.ElapsedSeconds)` call — the tape position is where the Discord timer starts.

Anything keyed on "the active scenario changed" has to be wired into both `ApplyScenarioBootstrap` and `ApplyRecordingResult`. A rewind or skip (`RewindToSeconds`) goes through neither, and leaves the published start time alone.

**The session clock.** `SessionStartUtc` (the server's `SessionStartUtc`, Kind Utc, null with no scenario; cleared with the scenario identity) and `ScenarioElapsedSeconds` give `SessionNowUtc` (start plus elapsed, null with no scenario), which stops while paused and runs at the sim rate. `ApplyScenarioRestart` takes the restart's new start and sets the elapsed seconds to 0; a rewind keeps the start. `SsaViewModel` does not read it: the SSA shows the real-world clock, `MainViewModel.WallClock`. Wire side: **Session clock** in [training-hub-contract.md](training-hub-contract.md).

`RefreshRichPresence` republishes from the current `ActiveScenario*` properties without touching the start time: the
Settings window calls it on each Apply (so the `DiscordRichPresenceEnabled` toggle takes effect at once), and
`OnRoomMemberChanged` calls it when a scenario name arrives after a bootstrap that had none (until then the first line
is the raw scenario id). `MainViewModel.RichPresence` is a settable `IRichPresencePublisher?` that `MainWindow` assigns;
left null (a headless test host, unless the test assigns a fake) every call is a no-op.

`ClearScenarioState` (`MainViewModel.Scenario.cs`) is the symmetric teardown: it nulls the active-scenario properties, clears the published Discord presence, clears the active runways and closes the session-setup popup, clears `Aircraft`, clears the ground layout / video maps / shown paths, and resets session settings to a neutral `SessionSettingsDto`.

### Active runways and the load prompt

`MainViewModel.ActiveRunways.cs` holds the client's copy of the room's active runways, `RoomActiveRunways` (airport → the ends' tokens as the server spells them, `30` / `D28L` / `A28R`). Whichever payload carrying it arrives last wins, so their order does not matter; `ClearScenarioState` empties it.

It is server-authoritative and replaced wholesale by every payload that carries it: the load result (`ApplyLoadResultActiveRunways`, from `ApplyScenarioResult`), `OnScenarioLoaded`, `ApplyRoomState`, `ApplyRecordingResult` and `ApplyRewindResult` (`RewindResultDto.ActiveRunways`; the rewinder's own result, applied on the UI thread), `OnActiveRunwaysChanged` and `OnScenarioRestarted` (`ScenarioRestartedDto.ActiveRunways`).

The same file holds the active-runways section of the session-setup popup the loading mentor answers. It opens only from the loader's own result when `LoadScenarioResultDto.SessionSetup` carries an `ActiveRunways` section, the client is a mentor (`!IsNonMentor`) and the load result's `IsLiveSession` is false; a restart, a join and another member's load never open it.

The section sits in the "Session setup" overlay in `MainWindow.axaml` (`ShowActiveRunwaysPrompt`) under an "Active runways" heading, with one `ActiveRunwaysRow` per airport (the primary first, then each airport the prefill names), pre-filled from the section's `Prefill`.

Under its title a fixed line says what the list drives: `YAAT's aircraft menus use these to name and suggest runways. Aircraft the scenario already gives a runway keep it.`

`ActiveRunwaysPromptNotes` holds, for each row's airport in row order, its runway line (`ActiveRunwaysEditor.AssignedNote`, from the section's `Assigned`: how many departures and arrivals already have a runway and keep it, or that none does, then the runways the scenario's arrival generators land on) and then its notes on the guess (`ActiveRunwaysEditor.Notes`: no departure or no arrival end implied).

The notes follow the rows, so an airport whose row was accepted loses its lines.

The popup's OK (`ConfirmSessionSetupCommand`) checks every active-runways row with `ActiveRunwaysEditor.ToCommand` (`ActiveRunwaysEditor.cs`, returning an `ActiveRunwaysAnswer`, `ActiveRunwaysAnswer.cs`; it reads the text with `ActiveRunwayListParser.ParseWithNone`, the reader `ARWY` itself uses, so commas, tabs and new lines count as spaces when looking for `NONE`; an empty row sets every end of every runway the navigation data knows there, `NONE` alone clears) and sends nothing if a row fails. Otherwise it sends one `ARWY {FAA} {tokens}` per airport through `SendCommandAsync`, not added to command history. An accepted row leaves the prompt and a refused one stays with the server's message.

Cancel (`CancelSessionSetupCommand`, which closes the positions section too) sends nothing and prints `Active runways not set; use ARWY or Scenario › Active runways…`. The popup also closes on `ClearScenarioState` and on another load (`OnScenarioLoaded`, `ApplyRecordingResult`); an `ActiveRunwaysChanged` leaves it open. Once the prompt closes or reopens while an answer is still sending (an unload, leaving the room, another load), the remaining rows are not sent. `ActiveRunwaysRow` (`ActiveRunwaysRow.cs`) and `ActiveRunwaysEditor` are public so an editor window can reuse the text round trip.

**The window** is `ActiveRunwaysWindowViewModel` (`ActiveRunwaysWindowViewModel.cs`) with `Views/ActiveRunwaysWindow.axaml(.cs)`, opened from **Scenario › Active runways…** (single instance, enabled by `HasScenario`, geometry key `ActiveRunways`). Its rows are the same `ActiveRunwaysRow`s: one per airport of `RoomActiveRunways`, with the primary airport (`ActiveScenarioPrimaryAirportId`) first and the rest in ordinal order, each holding `ActiveRunwaysEditor.ToText` of the room's tokens. The window is its own view model rather than a second prompt — it is a top-level `Window`, not the overlay `Border`.

Rows follow the room: every `RoomActiveRunways` (or primary-airport) change refreshes the rows the user has not typed in, while a row that has been typed in keeps its text; an airport the list newly names gains a row and one it no longer names loses its own. An airport left out of the list entirely would read as an empty row, which means every runway, so the drop matters.

`ApplyAsync(navDb, send)` reads every row with `ActiveRunwaysEditor.ReadRows` — the parse-and-refuse helper `SubmitActiveRunwaysPromptAsync` calls too — and sends one `ARWY` per row whose text differs from the room's current text for that airport. Unlike the prompt it keeps every row and the window open: an accepted row counts as untouched again (so it follows the room once more), a refused one keeps its text with the server's message under it, and the other rows still go. Empty stays every end and `NONE` clears, as `ToCommand` already reads them.

The view model closes (the `IsOpen` flag, which the window watches) on any `ActiveScenarioId` change: an unload and leaving the room null it, another scenario load and a recording load set a new one, and a restart re-activates the same id, so the window ends exactly where the prompt does.

### Session setup popup and the positions you work

`MainViewModel.SessionSetup.cs` owns the "Session setup" overlay in `MainWindow.axaml` (always titled "Session setup") and the Session settings panel's "Positions you work" row.

The overlay has two sections, each shown only while the server asks: the active runways above (`ShowActiveRunwaysPrompt`) and the positions the solo student works (`ShowWorkedPositionsPrompt`). `ShowSessionSetup` is true while either shows, and one OK (`ConfirmSessionSetupCommand`) and one Cancel (`CancelSessionSetupCommand`) serve both.

The positions section opens from the loader's own result (`ApplyLoadResultSessionSetup`, when `SessionSetup.WorkedPositions` is set and the session is not live) or from the reply to switching solo training on (`SendSoloTrainingModeAsync` → `ApplySoloTrainingModeReply`, dropped when another scenario loaded meanwhile).

It shows one radio per level from the student's own down to delivery (`WorkedPositionsChoices.For`, each with a label such as "Ground and Delivery" and a one-line note), the server's `Prefill` selected (the scenario's current level, which a solo load seeds as the student's own position only).

OK sends the active-runways answers first, then the chosen level through `SetStudentLowestWorkedLevelAsync`; an accepted section closes and a refused one stays open with the server's message under it. Cancel closes both and sends nothing, and the popup closes with the rest of the scenario state (`CloseSessionSetup`).

The flyout row (`ShowSessionWorkedPositions`: solo on and the student's own level above delivery) binds `SessionStudentLowestWorkedLevel` over `SessionWorkedPositionsChoices`. A change reaches the hub at once, moves an open popup's radio to it, and a refused one is put back with the reason in the terminal.

## Scenario load overlay and the room-loading gate

**The overlay.** `MainViewModel.LoadOverlay` (`ViewModels/LoadOverlayViewModel.cs`) is the step table of the load *this* client started, drawn by the "Scenario load overlay" `Border` in `MainWindow.axaml` over the main panel: the title, one row per step (`LoadStepViewModel`: a glyph — `✓` done, `⚠` warning, `✗` failed, `•` running, `○` pending, `–` not needed — its label, detail and problem lines; a not-needed step is grey), and a **Close** button shown only when the overlay stays open.

The server's side of the table (step ids, states, texts) is in [training-hub-contract.md](training-hub-contract.md#scenario-load-progress). Every method runs on the UI thread:

- `BeginLocal(title)` opens it at the click, before any parsing, with one local `Read scenario` row running and the previous load's table forgotten and its id retired, so that load's late events are ignored. The title is the catalog scenario's name or the local file's name (`ScenarioLoadTitle`), or `Live session`.
- `ApplyProgress(dto)` takes a `ScenarioLoadProgress` event: an event of a retired load is ignored, the first other event's `LoadId` is adopted and events of another load are ignored, an event whose `Sequence` is not above the last applied one is dropped, a non-empty `ScenarioName` becomes the title, and the event's table replaces the rows.
- `ApplyResult(result)` takes the RPC result: its `Steps` replace the rows unless a complete event already showed them, then the table is complete. The result alone is enough to render the finished overlay when every event was lost.
- `ApplyRefusal()` closes the overlay of a load that never started: a refusal with no steps (not in a room, another member's load holds the room), an exception from the send, or the detour to the Scenario setup dialog, which closes it and reopens it (`SendConfirmedScenarioAsync`) when the user confirms.
- Once complete, nothing changes the table. The overlay closes itself when no server row is `warning` or `failed`; otherwise `CanClose` shows the Close button and it stays open until clicked.

`ReportLoadFailure` handles `Success = false`: with steps the overlay stays open on the failed step, without it closes; either way the first warning, when there is one, goes to the status bar and the terminal (else the status bar reads that it could not load the scenario). Starting a live session (`StartLiveSessionAsync`) drives the same overlay.

**The room-loading gate.** The server refuses load, unload, restart, rewind and recording load while any member's load holds the room; the client disables them all up front. `RoomLoadingBy` holds the loader's initials: seeded from `RoomStateDto.LoadingBy` in `ApplyRoomState`, set and cleared by `RoomLoadingChanged` (null clears it), reseeded by `ApplyRoomState` and cleared on leaving the room (`ClearRoomState`) (`OnScenarioLoaded` no longer clears it).

`IsRoomLoading` is `RoomLoadingBy` set **or** this client's own overlay in flight (`LoadOverlay.IsLoadInFlight`, open and not complete), and it gates `CanLoadScenario` (so the Load menu items, `LoadRecordingCommand` and `CanStartLiveSession` too), `CanUnloadScenario`, `CanRestartScenario` and `CanRewind`, the can-execute of the six timeline jump commands; `NotifyRoomLoadingChanged` re-evaluates them all whenever either input changes.

`RewindToSeconds`, which every timeline jump reaches (buttons, scrubber, markers, bookmarks), also refuses on its own with the status `Rewind unavailable while a scenario loads`.

While `RoomLoadingBy` is set the status bar reads `Loading a scenario (by {initials})…`. It never names the scenario, since mid-load the room state still carries the previous scenario's name; the room's terminal line `{initials} is loading '{name}'…` comes from the server. When the load ends and the status bar still shows that line, it becomes `Load by {initials} ended`. Join, reconnect and restored-room status lines go through `SetStatusUnlessRoomLoading`, so they do not hide a running load. With `UserPreferences.ClearTerminalOnScenarioLoad` on, `SetRoomLoadingBy` empties `TerminalEntries` as the flag rises (the server raises it before the load's own lines), and `ApplyScenarioRestart` empties it and adds one local System line; join, reconnect and recording load/unload never clear it, and the Up/Down recall list (`ReloadCommandHistoryForScenario`) is untouched.

**Closing a room this client could not join.** `CreateRoomAsync` joins its new room through `JoinCreatedRoomAsync`. When `JoinRoom` throws, it calls `ServerConnection.CloseRoomAsync(roomId)` first, so the room does not sit on the server with nobody in it, then rethrows the join's exception to the create's own error handling.

A failed close is logged and reported in the terminal (`[WARN] Could not close room {roomId} after joining it failed: {message}`). A `JoinRoom` that returns null found the room already gone, so there is nothing to close.

Tests: `LoadOverlayViewModelTests` and `MainViewModelLoadOverlayTests` (`tests/Yaat.Client.UI.Tests/ViewModels/`); the DTO shapes in `HubJsonContractTests`.

## Session-settings echo suppression

`ApplySessionSettings` writes the `Session*` `[ObservableProperty]` fields from the fields of `SessionSettingsDto`, and the Session settings panel binds them.

They are `SessionAutoDeleteIndex`, `SessionDepartureAutoDeleteDistanceNm` (a nullable `decimal` for its `NumericUpDown`, blank = off), `SessionAutoAcceptEnabled` + `SessionAutoAcceptDelaySeconds`, the two command-run-delay bounds, `SessionAutoClearedToLand`, `SessionAutoCrossRunwayMode` (+ `SessionAutoCrossRunwayModeIndex`, the flyout combo's index), `SessionAutoPullUpToParallel`, `SessionAutoGoArounds` (the "Automatic go-arounds" flyout checkboxes Runway occupied, Traffic spacing and Approach quality; a change prints "Auto go-arounds: runway occupied, traffic spacing, approach quality" with the flags set, or "Auto go-arounds: none"; the client default is all three, the preference key `autoGoArounds` with the legacy `autoGoAroundOnOccupiedRunway` key read once), `SessionRunScenarioStripMoves` (the "Run scenario strip moves" flyout checkbox; the preference default is `UserPreferences.RunScenarioStripMoves`, pushed at scenario bootstrap by `SendRunScenarioStripMoves`), `SessionAutoRejectTakeoffOnOccupiedRunway` and `SessionAutoArrivalSpacingOnOccupiedRunway`.

They also include `SessionLiveTrafficEnabled` + `SessionLiveTrafficCeilingFt` + `SessionLiveTrafficFilter` (see [live-traffic.md](live-traffic.md) "Client" for the status-bar indicator and the aircraft list tri-state that hang off them), `SessionValidateDctFixes` and `SessionSoloTrainingMode`.

Last come the four solo-pacing fields (the parking call-up rate percent and the interval seconds the slider shows, the arrival generator rate, the go-around probability), the two `SessionHasSolo*Source` flags, `SessionRpoShowPilotSpeech` and `SessionPilotsSayWhenToDescend` (both in `MainViewModel.RpoPilotSettings.cs`).

The two level fields are `SessionStudentLowestWorkedLevel` and `SessionStudentOwnLevel` (level codes, written by `ApplySessionStudentLevels` in `MainViewModel.SessionSetup.cs`). A change the user makes to the first sends `SetStudentLowestWorkedLevel` at once, and the guard below keeps a server push from echoing.

Each has an `OnXxxChanged` partial, and the ones that re-send the new value to the server are what the guard protects. The problem: when the **server** broadcasts a settings change, applying it to the bound property would re-trigger `OnXxxChanged`, which would re-send it — a ping-pong.

Properties the flyout binds that are never sent sit beside them, set or recomputed on the client: `SessionAutoClearedToLandLabel`, `SessionAutoArrivalSpacingLabel` and `SessionPilotsSayWhenToDescendLabel` ("Auto-clear aircraft to land (TWR)": the room holds one flag each, while the Settings defaults are per position type).

So the suffix names the student's position type when it is GND, TWR, APP or CTR and is left off otherwise, and `SetStudentPositionType` raises both. The others are `SessionAutoArrivalSpacingApplies` (false for APP and CTR, which greys the arrival-spacing checkbox), `SessionSoloParkingInitialCallupIntervalLabel` and `SessionLiveTrafficFilterSummary`.

Auto-accept is two flyout controls over one wire value: the hub carries a single delay where any negative value means off.

`SessionAutoAcceptWire` (`Yaat.Client.Core/Services/SessionAutoAcceptWire.cs`) maps between them: `ToWire(enabled, delay)` sends the delay or `-1`, and `FromWire(wireDelay, previousDelay)` turns a negative delay into Enabled false with the previous delay kept, so turning the checkbox back on restores it. The `AutoAccept` commit (`SendAutoAcceptDelayAsync`) sends `ToWire` of the pair, read at commit time.

The guard is `_isApplyingSessionSettings`. `ApplySessionSettings(SessionSettingsDto)` sets it `true`, writes the properties, then sets it `false`. Every sending `OnXxxChanged` handler early-returns while the flag is set (e.g. `OnSessionAutoCrossRunwayModeChanged`, `OnSessionSoloGoAroundProbabilityPercentChanged`), so the broadcast lands without echoing back.

### Typed values and the committer

The four number boxes (departure distance, auto-accept delay, the two run-delay bounds, live-traffic ceiling) do not send from their `OnXxxChanged`; the handler tells `SessionSettingCommitter` (`ViewModels/SessionSettingCommitter.cs`, owned by `MainViewModel`) and the committer decides when the hub call goes out. It is keyed by wire send, not control (`SessionSettingKey`): the auto-accept checkbox and its delay share `AutoAccept`, the two run-delay bounds share `RunDelay`, so each pair goes out as one call carrying the current values of both.

- **When it sends.** `Schedule` waits 1 s idle (a typed value); `ScheduleStep` waits 200 ms trailing (a spinner button, arrow key or wheel tick, signalled by `CommandInputView`'s `NumericUpDown.Spinned` handler); `Flush` sends at once (Enter, or focus leaving the box, wired in `WireSessionSettingBox`); `FlushAll` runs when the flyout closes. The auto-accept checkbox uses `CommitNow`, which also drops a delay still waiting.
- **Departure distance never sends on idle.** It is destructive (a pause after "1" of "15" would delete every departure past 1 nm), so its handler calls `MarkPending`, which waits for Enter, focus loss or close; a blank box (off) is the same. A spinner step on it still gets the 200 ms step delay.
- **A push while pending leaves the typed value alone.** `ApplySessionSettings` checks `SkipPushWhilePending` per key, so a server broadcast does not overwrite a box with a value the user typed and has not sent; the typed value then goes out. The two paired keys differ: for `AutoAccept` only the delay can wait (the checkbox commits at once), so the delay stays, the checkbox follows the push, and the typed delay goes out with the pushed on/off. For `RunDelay`, a push that lands while one bound is typed updates the other bound live and the commit sends the typed half with the pushed half (`ApplyPushedRunDelayHalves`, with `_runDelayMinEdited`/`_runDelayMaxEdited` marking the typed halves); with both bounds typed the push is dropped whole.
- **Discard.** `DiscardAll` drops waiting values without sending when the value's room or scenario is gone: `ClearScenarioState` (unload, leave room, disconnect), `ApplyRecordingResult`, and the room-join, scenario-loaded and load-result adapters.
- **Threading.** Timers come from the injected `TimeProvider` and fire on the thread pool; each only posts its take-and-commit to the UI thread, and a per-key generation lets a commit already queued for a key the user has since re-typed be skipped. Tests use the `internal MainViewModel(IFilePickerService, TimeProvider)` constructor with `ManualTimeProvider`.
Because the same 25 DTO fields arrive under four different DTO shapes, there are **four adapters** that all build a `SessionSettingsDto` and call `ApplySessionSettings`:

- `ApplySessionSettings(SessionSettingsDto)` — the base, used by the live `OnSessionSettingsChanged` broadcast and by `ApplyRecordingResult` for `RewindResultDto.SessionSettings`. A recording load therefore shows the tape's settings (the flyout and "No landing clnc" follow it); the per-position Auto Cleared-to-Land preference is neither read nor written there. A result without settings logs `The recording result for '{Scenario}' carried no session settings; the session's current ones stay`.
- `ApplySessionSettingsFromRoom(RoomStateDto)`.
- `ApplySessionSettingsFromScenarioLoaded(ScenarioLoadedDto)`.
- `ApplySessionSettingsFromLoadScenarioResult(LoadScenarioResultDto)`.

The last three each call `DiscardAll` first.

Add a session setting and **all four** adapters plus the `SessionSettingsDto` (client + server) and the four
source DTOs must change in lockstep — see [training-hub-contract.md](training-hub-contract.md) for the cross-repo
fan-out.

Note the solo-pacing rates funnel through one server call, `SetSoloPacingRatesAsync(parking, arrival, goAround)`, not three separate setters — `OnSessionSoloPacingRateChanged` / `OnSessionSoloParkingInitialCallupIntervalSecondsChanged` / `OnSessionSoloGoAroundProbabilityPercentChanged` all clamp then call it.

The parking pace travels as a rate percent but every control shows an interval; the conversion, the "Paused" / "Once per N sec" label and the load-time defaults (`LoadDefaults`, what a load without the setup dialog sends) live in `Yaat.Client.Core/Services/SoloPacing.cs`, shared by the flyout, the scenario setup dialog and Settings › Scenario defaults. The setup dialog seeds its sliders from the stored defaults and never writes them back; only Settings changes them.

The **terminal-filter solo** feature uses the identical guard pattern under a different flag, `_isProgrammaticTerminalToggle` (`MainViewModel.cs`): `ApplyVisibilityProgrammatic` sets it while flipping the `Show*Entries` toggles so `OnTerminalToggleChanged` skips persistence and the cancel-solo side effect.

There is one `Show<Kind>Entries` toggle per `TerminalEntryKind` (Command/Response/System/Say/Warning/Error/Chat/Tdls/**Strip**).

Adding a channel means touching this toggle set plus `IsEntryVisible`, `CurrentVisibleKinds`, `ApplyVisibilityProgrammatic`, `PersistTerminalFilters`, the constructor seed, the `TerminalPanelView` toggle button + `EnumerateCategoryToggles`, and the `TerminalColorScheme`/colorizer/Settings color row (the `Strip` channel — strip command echoes and feedback tagged by the sim's `StripCommandHandler` — is one such channel).

**Terminal scrub + timestamp mode.** Each `TerminalEntry` carries `ElapsedSeconds` (the scenario-elapsed second it
occurred, stamped server-side into `TerminalBroadcastDto` or from `ScenarioElapsedSeconds` for client-local entries).
`TerminalPanelView`'s right-click "Rewind to this moment" hit-tests the clicked line back to its entry (via the parallel
`_lineEntries` list) and calls `RewindToSeconds(entry.ElapsedSeconds)` — the same seek every rewind affordance uses. The same menu's Flag…, enabled by `CanFlagLine`, reads the line's second and callsign at the click and opens `MenuPopups.ShowFlag`. On
recording load, `LoadRecording` clears and repopulates `TerminalEntries` from `GetTerminalLogAsync()` so the reconstructed
terminal is scrubbable. The recorded lines are kept in a reference set (`RepopulateTerminalFromRecording`), and `IsEntryVisible` hides each until `ScenarioElapsedSeconds` has reached its `ElapsedSeconds` (`HasPlaybackReached`; lines the live session adds always show). `OnScenarioElapsedSecondsChanged` re-judges them on every position change: moving forward raises `TerminalEntriesRevealed` with the reached lines and their `TerminalEntries` indexes (`RevealedTerminalEntry`), and `TerminalPanelView` inserts each at the document line a rebuild would give it (`LineIndexFor`, `InsertLine`) without rebuilding, so a reader scrolled up keeps their place; moving back past a line raises `TerminalFilterChanged` to rebuild. Leaving playback (`OnIsPlaybackModeChanged`) and every new run (`ClearTerminalForNewRun`, whatever `ClearTerminalOnScenarioLoad` says) drop the unreached lines through `ForgetUnreachedRecordedLines`, and the pane's Clear menu calls `ClearTerminal` so the recorded set is forgotten with the lines. `TrimTerminal` holds the 2000-line cap for both paths. The header's timestamp-mode button cycles `TerminalTimestampMode` (WallClock / SimElapsed / Both,
persisted in `UserPreferences`); a change raises `TerminalFilterChanged`, which rebuilds the document via `FormatEntry`.

## The command pipeline entry point — `SendCommandAsync`

`SendTextAsync(text, sink, scheme)` (`MainViewModel.TextSend.cs`) is the client-side resolution chain that runs **before** anything reaches
the server; `SendCommandAsync` (`MainViewModel.cs`) is the command line's entry, calling it with `CommandText` and the command line's `ICommandTextSink` (status line, input box, history, terminal warnings). It does the work that `command-pipeline.md` summarizes in one line ("partial callsign resolution"). In
order:

1. **`** ` override prefix** — strips a leading `** ` and sets `forceOverride`, which re-prepends `** ` onto the
   canonical string before sending (bypasses assignment-ownership checks server-side).
2. **Chat prefix** — a leading `'`, `/`, or `>` routes the remainder to `SendChatAsync` and returns.
3. **Dot commands** — a leading `.` (or the `CRC ` force-alias prefix, which is stripped alongside `** `, or the
   `*T` measuring verb) is handled entirely client-side and returns. `TryHandleScopeMarkerCommand` gets first
   refusal (`.ff` / `.marker` / `.markers` / `.nomarkers`), then `TryHandleMeasureCommand` (`.rbl` / `.norbl` /
   `*T`; `.rbl A B` resolves each token via `MeasureEndpointResolver` and places a line on the active measure surface, the Scope's before any; `*T` takes CRC's grammar, the same as the Scope's STARS preview: bare clears all, `*T<n>` removes line n, `*T####` is a beacon, `*T<fix/callsign>` starts a pending line, and the spaced or one-shot forms answer FORMAT), then
   `TryHandleScopeCommand` (`MainViewModel.Scope.cs`: `.scope range <nm>` (the profile's limits: 0.125-256, ERAM 0.25-1300) / `.scope template <id>` / `.scope brite <group> <value>` / `.scope map <id> <on|off>` / `.scope db <item> <value>` drive
   `OpenScope`, the Radar that last took focus, else the primary Scope (`MainViewModel.ScopeHosting.cs`), never null; toolbar clicks echo but skip
   command history), then `TryHandleViewCommand` (`MainViewModel.Views.cs`: `.view <name> <on|off>` opens or closes a
   view in the Scope's views dock), then
   `TryHandleCrcAlias` (`MainViewModel.CrcAliases.cs`); none claiming it yields "Unknown command or alias". The
   `CRC ` prefix skips the built-in steps so a shadowed alias is still reachable.
4. **Global command** — `CommandSchemeParser.Parse` + `IsGlobalCommand` (`CommandScopes.SendsWithoutSelection`: the room-addressed verbs plus `GHOST` and `TIMER`, whatever is selected); dispatched via `HandleGlobalCommand` with no
   callsign through `GlobalCommandHandlerFor`, the one table of global handlers (a routed verb without a row is a test failure). A malformed one is answered with the server's parse reason. Exception: the `AS {tcp} {track_command}` *prefix* form is per-aircraft (the standalone `AS {tcp}` is
   global), so it is **not** taken here. The typed say again and stand by are rewritten first (`AsUnaddressedAnswer`): `AGAIN CS` always, and a bare `AGAIN` when no aircraft is selected, go as the global `AGAINU` / `AGAINU CS`; a whole-line "BLOCKED, SAY AGAIN", alone or after "AIRCRAFT CALLING (facility), YOU WERE", goes as `AGAINU` always; a bare `STBY` / `STANDBY` with nothing selected goes as `STBYU`. A bare `AGAIN` or `STBY` with an aircraft selected stays addressed.
5. **Single-token select** — if the input is one token with no `,`/`;` and matches a callsign, just select that
   aircraft and return (no command sent).
6. **Macro expand** — `TypedCommandText.TryExpandMacros` (over `MacroExpander`, shared with custom quick commands) so callsign-prefix resolution sees real verbs. Route-fix aliases (`&rte`, `&nav`) are not replaced here: `TryApplyRouteFixAliases` (`RouteFixAliases.TryPickOnSending`) picks them once the callsign prefix has settled the target, except the `&nav` of a part that waits, which stays in the text for the simulator to pick when the part runs (`ActionRouter` `PickOnReceipt` picks the rest of an aircraft-scoped unit on receipt); a refused one reports its reason and sends nothing.
7. **Callsign-prefix resolve** — `CallsignPrefixResolver.Resolve`; `Ambiguous` goes to `RefuseAmbiguousCallsign` (the message, and from the command box the pick list) and aborts;
   `Resolved` sets `target` + strips the prefix from `commandText`. A leading known command verb is never taken as a
   partial callsign (only an exact callsign match overrides), so a bare command whose verb merely appears inside live
   callsigns (`CM` while `CMD2` is up) falls through to the selected aircraft instead of reporting a false ambiguity.
8. **Argument rewrite** — `CallsignArgumentResolver.TryRewrite` canonicalizes partial callsigns inside arguments
   (`FOLLOW UA` → `FOLLOW UAL123`). An ambiguous one aborts the same way.
9. **RPO control commands** — `TryHandleRpoCommand` (`MainViewModel.TextSend.cs`) intercepts `TAKE` / `GIVE <initials>` /
   `GIVEUP` (client-local ownership ops, bypass the command pipeline entirely).
10. **`ParseCompound`** — on failure, falls back to **solo natural-language** dispatch
    (`TryDispatchSoloNaturalCommandAsync`) when `SessionSoloTrainingMode` is on; otherwise reports the parse error.
11. **No-target half-strip** — when no aircraft resolved, `HSC`/`HSA`/`HSD` run globally with an empty callsign
    (`IsHalfStripVerb`); otherwise "No aircraft matched."
12. **VFR gate** — `VfrCommandGate.Evaluate(target, canonical, VfrCommandsForIfr)` (`Services/VfrCommandGate.cs`).
    The simulation does not gate commands on flight rules, so this is what refuses a VFR-only command for an IFR
    aircraft when the controller has not opted in; on rejection it sets `StatusText`, adds a terminal Warning, and
    returns without touching the wire. When the setting *does* let one through, `NoteVfrBypassIfNeeded` emits a
    one-per-aircraft advisory so the acceptance is visible. See [command-handlers.md](command-handlers.md).
13. **Dispatch** — `_connection.SendCommandAsync(callsign, canonical, initials)`. On success,
    `RecordCommandMarker` drops a timeline tick; `AddHistory` records the canonical (callsign stripped via
    `CommandHistoryFormatter`); the input box is cleared; `CommandStatusResolver.Resolve` sets the status text.

The server side picks up from `SendCommand` — see [command-pipeline.md](command-pipeline.md) and
[command-handlers.md](command-handlers.md). `TryDispatchSoloNaturalCommandAsync` (step 10) runs the same gate and
dispatch tail for its mapped canonical, and favorites/macros re-enter through `SendCommandAsync` itself. `MainViewModelCommandLineSendTests` pins the chain through the command line's sink.

**Not every client command flows through this chain.** Sub-VMs (Strips/TDLS) dispatch through the simpler
`SendCommandForViewAsync(callsign, command, initials)`, which skips the resolution chain because the caller already
knows the callsign — and so do the **right-click context menus**: their catalog entries send through `IMenuHost.SendAsync` (`Views/ClientMenuHost.cs`), which calls `SendCommandForViewAsync` on every view.
Anything that must apply to *every* command a controller issues therefore needs a second enforcement point: for the VFR
gate that is `AircraftCommandApplicability`, which the menus consult when deciding which items to build.

The **Favorite commands** submenu is the exception among menus — a favorite carries arbitrary canonical text, so there
is no item-construction gate to rely on. It routes through `SendGatedCommandForViewAsync(target, callsign, command,
initials)`, which runs `VfrCommandGate` and then `SendCommandForViewAsync`; a favorite with fields skips it and loads into the command box (`LoadFavoriteFromMenu`), so the typed path gates it when sent. Any future menu that sends
controller-authored text rather than a fixed verb belongs on that path too.

`HandleSpeechServiceCommandReady` (`MainViewModel.cs`) feeds this chain: it prepends the recognized callsign onto the canonical command (`"SWA123 FH 270"`) so the `CallsignPrefixResolver` path auto-dispatches on Enter, then raises `RequestCommandInputFocus` when the user opted in.

A result with `SpeechResult.SayAgainText` (accurate mode accepted no callsign) sets `StatusText` to it and stages the raw transcript; `SendCommandAsync` then ignores Enter on that unchanged transcript and re-shows the status, and any edit clears the staging so Enter takes the normal path.

## Tabs & pop-out windows

The main tab control has a fixed-index layout, hard-coded in both the VM arithmetic and the View materialization:

```
0 = aircraft list (DataGrid)   1 = ground view   2 = Scope   3 = Controllers   4 = METAR
5 .. 5+StripsEntries.Count-1   = Strips tabs (student entry first)
then TdlsEntries               = vTDLS tabs (student entry first)
```

`GroundViewTabIndex = 1` (`MainViewModel.cs`) is the only named constant; the rest is positional.

`IsTabVisible(index)` and `FindNextVisibleTabIndex` (`MainViewModel.cs`) compute `stripsBase` and `tdlsBase = stripsBase + StripsEntries.Count` directly. `MainWindow.axaml.cs` keeps the physical order in step: `AttachStripsEntry` inserts each strips `TabItem` before the first vTDLS tab, so a strips tab opened after the student vTDLS tab still lands in the strips block, and vTDLS tabs append at the end (`MainWindowTabOrderTests` pins it). Reordering tabs means touching both sides.

`EnsureSelectedTabVisible` (`MainViewModel.cs`) shifts `SelectedTabIndex` off a popped-out tab to the next docked one (wrapping; returns the same index when everything is popped out, in which case the whole tab area is hidden via the `IsAnyTabVisible` binding).

It's called internally on any pop-out flip (`OnTabPoppedOutChanged`) **and** externally by `MainWindow` once the dynamic Strips/TDLS `TabItem`s are materialized — because Avalonia's two-way `SelectedIndex` binding doesn't propagate VM→TabControl when the VM value was set before the dynamic tabs existed (`MainWindow.axaml.cs`).

**The favorites bar is not a tab.** `ShowFavoritesBar` (pref-backed, default on) and the derived `IsFavoritesBarDocked => ShowFavoritesBar && !IsTerminalPoppedOut` drive the bar in `MainWindow.axaml`; the copy inside `TerminalWindow.axaml` binds `ShowFavoritesBar` alone, since the bar follows the Terminal when it pops out.

The Rundowns window is the same shape (`RundownsWindow`, `UserPreferences.IsRundownsWindowOpen`, `SavedLayout.IsRundownsWindowOpen`); the preference reopens it at the next launch, and settings bundles leave it out (`UserPreferences.Bundle.cs`).

The pop-out Favorites Panel is a `FavoritesPanelWindow` singleton per `MainViewModel` (`ShowOrActivate` / `IsOpen` / `Close`); its open state persists as `UserPreferences.IsFavoritesPanelOpen` (restored at startup beside the other pop-outs, not written during shutdown) and both flags ride layouts (`SavedLayout`) as nullable fields — null means "captured before the feature; leave as is", the same convention as `LoadedFavoriteSetIds`, `FavoriteSetOrder` and `OpenTabs`. `LoadedFavoriteSetIds` says which named sets are loaded; the bar order is `FavoriteSetOrder`.

### Extra view instances (`New Ground Window`)

The docked Ground view and its pop-out are the implicit instance #1 and keep today's `IsGroundViewPoppedOut` semantics. The main window's tab 2 is the Scope (`IsScopePoppedOut`, `MainViewModel.ScopeHosting.cs`; `MainWindow.ScopeHosting.cs` opens and closes its `ScopeWindow`); **View → Windows** offers **New Radar window…**: `OpenExtraScopeView` adds a `ScopeViewInstance` (ordinal ≥ 2, lowest free, its own `ScopeViewModel` saving to its own slot of the facility's current state) to `ExtraScopeViews`, `MainWindow.ScopeHosting.cs` opens its window, and `CloseExtraScopeView` disposes it. Traffic and selection stay app-wide; unload, restart, rewind, per-aircraft clears and the weather lines loop `AllScopeViews`; extra Radar windows are not restored at startup, only reopened by applying a layout (`ReconcileExtraScopeViews`).

**View → New ground window** adds an instance ≥ #2 with its **own** `GroundViewModel` (center, range, zoom, rotation, filters, DCB state, `DataBlockState`, shown routes), based on an airport the user picks first (`ExtraViewAirportDialog`: the ARTCC's airports from `ArtccAirportResolver` with the scenario primary preselected, or any nav-db airport by text — a second view has no scenario-inferred target).

The instance is hosted by a `GroundViewWindow` whose *window* DataContext stays `MainViewModel` (the inner view binds `Aircraft` / `GroundShownAirportId` through `$parent[Window]`) while the inner `GroundView` gets the instance VM via `SetViewModel`.

Geometry key `GroundView#n` rides the ordinary `WindowGeometries` store, so layouts capture it through the live-helper walk; the ordinal list (`ExtraGroundViewOrdinals`, on prefs and on `SavedLayout`) says which instances exist, and `ReconcileExtraViews` opens/closes to match without resetting survivors. Closing the window removes the instance (not under shutdown, so it restores next launch).

Invariants:

- **One selected aircraft app-wide.** `MainViewModel.SelectedAircraft` fans out to every instance under
  `_isSyncingSelection`; every instance is constructed with the same `OnChildSelectionChanged` callback, so a click in any
  window selects everywhere, datagrid included. An instance's `SelectedAircraft` is a mirror, never its own selection.
- **Per-instance persistence.** `SettingsKeySuffix` (`"#2"`) keys the per-scenario `GroundSettings`
  slot, and `IsPrimary=false` gates every app-wide preference writer (deconflict mode, ground layers/labels/lock,
  ground rotation) so an extra window's toggles never rewrite the primary's defaults.
- **The base airport decides the instance's data.** A ground extra whose airport equals the primary's **mirrors** (`GroundViewModel.MirrorLayoutFrom`
  copies `Layout` / `BackgroundImage` / `TowerCabMap` / centre / elevation by reference and follows the primary's
  `PropertyChanged`; the loaders are no-ops while `IsMirroring`); a different airport loads its own layout and tower-cab
  image (`SeedGroundAirport`, re-evaluated on every bootstrap). Never `Dispose()` a mirrored image. The
  `SavedExtraView(Ordinal, AirportId)` records on prefs and layouts carry the airport; `ReconcileExtraViews` matches on
  both and reopens an instance whose airport changed.
- **Fan-out sites loop `AllGroundViews` (and `AllScopeViews` for the Scopes)**: nav-db push, selection, weather, MVA hints, primary airport
  id/position, position display config, scenario bootstrap (ground extras get only `SetScenarioId`), recording load,
  `ClearScenarioState`, the coalesced shown-route refresh (one Background post for all instances), manifest replacement,
  aircraft deletion. **Primary-only by design**: `.rbl`
  (the `Measure` store is shared; a Scope line only on the Radar window that placed it), every `Ground.DomainLayout` reader (speech
  context, taxiway/spot/parking name providers), the Copy Settings From window's scenario-views source (Ground settings only).
- Per-tick cost: nothing per-aircraft touches an instance; N instances add N coalesced refreshes per update burst and N
  canvases on the 10 Hz timer. `RefreshShownTaxiRoutes` short-circuits when nothing is shown.

**Pop-out persistence is asymmetric.** The three fixed views and the **student** Strips/TDLS entry (index 0) persist their popped-out flag to `UserPreferences` (`OnStripsEntryPropertyChanged` only calls `SetPoppedOut("VStrips", …)` when `entry.IsStudentEntry`, `MainViewModel.Strips.cs`).

Extra per-facility tabs are session-scoped and always start docked. The `Subscribe*Entry` / `Unsubscribe*Entry` pairing (driven by the `CollectionChanged` handler) must stay balanced or pop-out bookkeeping leaks handlers.

## Aircraft list "Info" column

The Info column text and color come from `Yaat.Sim.AircraftStatusDescriber.Describe(...)`, a pure projection of `AircraftState` (via
`AircraftStatusView.FromState` plus an `AircraftStatusContext` carrying the three non-state inputs: delayed, auto-cleared-to-land, handoff peer
label) to `(SmartStatus, SmartStatusSeverity)`. It runs **once, server-side** in `DtoConverter`, ships on the aircraft DTO, and
`AircraftModel.FromDto` / the DataGrid display the string **verbatim** — there is no client-side status logic, so an Info-column bug is always
in the describer or its projection, never in rendering. Inside the describer, `CheckAlerts` (first-match wins: no landing clearance, landing
without clearance, handoff pending, no altitude assigned) runs after `ComputeNormalStatus`, and an alert **prepends** rather than replaces:
`"{alert} · {normal}"`, keeping the alert's severity. `SmartStatusTests` (Yaat.Client.Tests) is the pinning suite and hand-builds
`AircraftStatusView` without an engine. The flashing `NoLndgClnc` datablock label is a separate path driven by
`AircraftState.NoLandingClearanceWarningActive` (set by `FinalApproachPhase`), not by this text.

Every phase name the describer maps reads as user-facing text, never a raw identifier (`PatternExit` → "Exit right crosswind 28R ↑ 2,500", `LevelBelowBravo` → "Level below Class B", a turn phase → "Right 360"). Before and during a departure, `LiningUp`, `LUAW` and `Takeoff` carry the departure intention once cleared (`AircraftStatusView.DepartureIntent`): "Takeoff 28R, right crosswind dep", "LUAW 30, hdg 270", "Takeoff 28R, → VPCOL", "Takeoff 30, CNDEL6", "Takeoff 30, on course", "Lining up 28R, right traffic". Every closed-traffic leg ends ", closed traffic", and `AircraftStatusView.CircuitEnd` (`Yaat.Sim.CircuitEnd`) names how a circuit ends: a pattern-exit departure's upwind and crosswind end with the exit ("Right upwind 28R, right crosswind dep"), and a touch-and-go, stop-and-go or low approach that goes round adds ", right traffic". Other texts: "CNDEL6 departure, ↑ 5,000", "Procedure turn" (plus the approach), "Teardrop to right downwind 28R", "Holding outside Class B", "Clearing runway 28R"; `InitialClimb` falls back to the line-up runway.

## Window geometry & group raise

Every window restores through `WindowGeometryHelper(window, preferences, "Name", defaultW, defaultH).Restore()` (Yaat.Client.Core), which is also
the single choke point that attaches `WindowGroupRaiser`. Invariants the helper depends on:

- **Restore verbatim; clamping is rescue-only.** An edge-snapped window's frame origin legitimately sits a few pixels *outside* the screen
  (Windows' invisible resize borders), so force-fitting it inside the work area shifts it inward and overlaps tiled neighbors. The pure static
  `ResolveGeometry(geo, screens)` restores the saved rectangle unchanged whenever at least a 50×30 px overlap with any screen's working area
  exists; clamping into the target work area is only the fallback for an unplugged monitor or poisoned data (#361). `WindowGeometryResolveTests`
  (plain `[Fact]`s) pins the resolver directly, without a window.
- **A position is only ever persisted from a window that can still report one.** Avalonia's `Window.Position` getter answers
  `PlatformImpl?.Position ?? PixelPoint.Origin`, and `TopLevel.HandleClosed()` nulls `PlatformImpl` — so a capture taken after the platform
  surface is gone returns `(0,0)` while `Width`/`Height` (styled properties) keep their real values. That shape is indistinguishable from a
  window genuinely parked at the screen's top-left corner, and it silently overwrote good geometry in preferences (#408). `_isClosed` (set from
  `Window.Closed`) short-circuits `SaveCurrentGeometry`, and `CaptureCurrentGeometry` falls back to `_lastNormalGeometry` when there is no
  surface. Discriminate on **window liveness, never on the `(0,0)` value** — a user may legitimately place a window at `(0,0)`.
- **`Closing` is not the universal close signal.** Avalonia closes owned windows through `Window.CloseInternal()`, which disposes the child's
  surface directly; under `WindowClosingBehavior.OwnerWindowOnly` a child never raises `Closing`, so `OnClosing` alone would leave the helper in
  the static `ActiveHelpers` registry with a live auto-save timer aimed at a dead window. `Window.Closed` is where unregistration belongs.
- **The restored geometry is authoritative until the post-open verify has run.** The debounced auto-save is armed *before* the window is shown
  (applying `Topmost` during the restore schedules it) and a `DispatcherTimer` runs at Normal priority, while `VerifyStartupGeometry` is posted
  at Background — so on a slow cold start the save wins the race and persists a startup drift before anything corrects it. While
  `_startupVerifyPending`, both change handlers leave `_lastNormalGeometry` alone and persistence reads it rather than the live frame.
- **An applied geometry is remembered as given, not read back.** `ApplyGeometryToWindow` seeds `_lastNormalGeometry` from the `ResolvedGeometry`
  it just wrote. Reading it back instead loses the value whenever the window is maximized or minimized across the write, because both change
  handlers skip non-Normal states — which is why applying a profile to an already-maximized window used to keep persisting the geometry it was
  supposed to replace.
- **Units are mixed by design.** `SavedWindowGeometry.X/Y` and `Screen.WorkingArea` are device pixels; `Width/Height` (from `Window.Width`) are
  DIPs. Any math combining them must convert through `Screen.Scaling` (`SafeScaling` guards a zero).
- **Minimized-position sentinels differ by platform.** Headless and macOS report `(0,0)`, Win32 reports `(-32000,-32000)`; `IsIconicOrigin`
  matches both, and `OnPositionChanged` must never capture an iconic position as `_lastNormalGeometry` — the event can fire before
  `WindowState` flips to `Minimized`, which is how a profile can end up placing a window at -32000.
- **`WindowGroupRaiser` raises every YAAT window when focus returns from another app** (pref `RaiseWindowsTogether`, default on, read at raise
  time; #392). It deliberately does **not** use Win32 window ownership (CRC's mechanism): owned windows sit permanently above their owner, which
  breaks free stacking among YAAT windows. A raise is a `Topmost = true; Topmost = false` pulse per window (`SetWindowPos` with `HWND_TOPMOST` /
  `HWND_NOTOPMOST` + `SWP_NOACTIVATE` on Win32 — raises without stealing focus), ordered by `Window.SortWindowsByZOrder`, which **throws when any
  window's `PlatformImpl` is null** — hence the try/catch with an MRU-order fallback. `WindowGeometryHelper.OnWindowPropertyChanged` ignores
  `TopmostProperty` while `WindowGroupRaiser.IsRaising`, otherwise the pulse flickers the pinned-title marker and triggers a spurious auto-save.
- **`WindowGroupRaiser.IsSuspended` must wrap the *entire* body** of `ApplyLayoutAsync` (whole-layout and partial applies both go through it): the pop-out flips, `Show()`s and the final `ReclaimFocusAfterLayoutApply` activation would each trigger a competing raise mid-apply.
- **Avalonia raises `Activated` before `IsActive` becomes `true`** — never read the activating window's `IsActive` inside the handler.
  Group-inactive detection is a posted (Background-priority) check that no tracked window is active.
- **Headless caveats.** `Topmost` does not move headless z-order (assert via the internal `GroupRaised` event, not visually), `Deactivated`
  fires only on `Hide()`, and `Activated` is posted at Input priority, so tests need `Dispatcher.UIThread.RunJobs()` after `Show()`.

## View ↔ VM event bridge

The VM cannot reach a control (MVVM), so two parameterless events let it poke the View:

- **`GridLayoutReset`** (`MainViewModel.cs`) — raised by the `ResetGridLayout` command; `MainWindow` subscribes and forwards to `ResetLiveGrid(dataGrid)` (`MainWindow.axaml.cs`).
- **`RequestCommandInputFocus`** (`MainViewModel.cs`) — raised after a speech transcription populates `CommandText` (when `AutoFocusInputAfterSpeech` is set); `MainWindow` forwards to `CommandInputView.FocusCommandInput()` (`MainWindow.axaml.cs`). A new "VM needs to poke a control" requirement should follow this pattern, not a direct control reference.
- **`RequestCommandInputFocus` has a second trigger the bullet above omits.** The app-wide focus-input hotkey (default `` ` ``/`OemTilde`, `UserPreferences.FocusInputKey`) also raises it, via a central class handler in `src/Yaat.Client/Views/WindowHotkeys.cs` (`InputElement.KeyDownEvent.AddClassHandler<Window>`, registered once at `App.OnFrameworkInitializationCompleted`, outside the desktop-lifetime block so headless tests run it too; `WindowHotkeys.cs` → `vm.FocusCommandInput()`).

  Scope: `DataContext is MainViewModel` or `VStripsViewWindow`/`VTdlsViewWindow`; modal dialogs are excluded. The actual forwarding handler, `MainWindow.FocusActiveCommandInput` (`MainWindow.axaml.cs`), branches on `IsTerminalDocked` — docked routes to the embedded `CommandInputView`, popped-out routes to `_terminalWindow.FocusCommandInput()`.

(`TerminalFilterChanged` is a third such event, consumed by the terminal view's filter predicate.)

On the property side, `MainWindow.OnViewModelPropertyChanged` (`MainWindow.axaml.cs`) switches on changed property names to drive side effects the bindings can't express: pop-out window create/close (`IsTerminalDocked`, `IsDataGridPoppedOut`, `IsGroundViewPoppedOut`, `IsScopePoppedOut`), content-grid row resizing (`IsAnyTabVisible`), and recent-menu enablement (`ActiveScenarioId` / `ActiveRoomId`).

## Shutdown protocol

`MainWindow.OnClosing` is `async void` (`MainWindow.axaml.cs`) and **re-enters itself**: when a scenario is loaded it shows a confirm-exit dialog, cancels the first close (`e.Cancel = true`), and a second `OnClosing` fires from the inner `Close()` with a fresh args object.

- **`_isMainWindowClosing` is sticky** — only ever set to `true`, never reset. Without that, when entry #1 resumes after the `await dialog.ShowDialog(this)` it would overwrite the flag back to `false` using its stale `e.Cancel = true`, making the child pop-out windows treat the cascade shutdown as a manual close and clobber their persisted pop-out flags (`MainWindow.axaml.cs`).
- **`AppLifetime.MarkShuttingDown()`** (`AppLifetime.cs`) is the cross-window signal. Pop-out `Closing` handlers call `IsClosingFromShutdown(_isMainWindowClosing)` (`MainWindow.axaml.cs`), which is `isMainWindowClosing || AppLifetime.IsShuttingDown`, and only revert the dock flag when the user closed *that* window manually — covering shutdown paths (File > Exit, Velopack restart, `CancelKeyPress`) that close pop-outs before `MainWindow.OnClosing` runs.
- **Velopack restart bypasses the close pipeline.** `UpdateNowAsync` (`MainViewModel.cs`) calls `WindowGeometryHelper.FlushAllSavedGeometries()` (`MainViewModel.cs`) **before** `ApplyUpdateAndRestart`, because Velopack's restart never fires `Window.Closing`, so the per-window geometry save (hooked there by `WindowGeometryHelper`) would otherwise be lost.

When `_isMainWindowClosing` is set, `OnClosing` also calls `MainWindow.Dispose`, which disposes the global key hook and the Discord presence and cancels the auto-connect CTS. Two rules keep that path from wedging the UI thread (#347):

- **No untimed native waits on the UI thread during shutdown.** SharpHook's `Dispose` is a blocking P/Invoke into libuiohook's `hook_stop()`
  with no timeout; calling it synchronously from `OnClosing` froze the app permanently when the native teardown wedged, and everything after it
  (including the server disconnect) never ran. `GlobalKeyHookService.Dispose` runs the native teardown on a background thread and `Join`s it for
  a bounded 2 s (`TeardownTimeout`), abandoning it on timeout — the hook thread is `IsBackground`, so process exit reaps it. The
  `internal GlobalKeyHookService(IGlobalHook)` seam lets a hanging fake pin this.
- **Pop-out `Closing` handlers clear their window field / dictionary entry *before* flipping the VM's pop-out flag.** CommunityToolkit's
  `PropertyChanged` fan-out is synchronous, so flipping `IsXxxPoppedOut` while `_xxxWindow` is still set re-enters `CloseXxxWindow()` →
  `Close()` on the window already inside its own `Closing` event. Headless Avalonia tolerates the re-entrancy, so only a real run shows the wedge.

## Footguns

- **Marshal SignalR handlers that touch UI state.** Every `ServerConnection` event handler that mutates an
  `ObservableCollection` or observable property wraps its body in `Dispatcher.UIThread.Post`. Omit it and you get
  intermittent cross-thread crashes unit tests won't catch. `OnPilotTransmissionReceived` is the one deliberate
  exception (touches no UI state); don't generalize from it.
- **A command the server refuses mid-load needs the room-loading gate.** A new command that reaches `LoadScenario`, `UnloadScenarioAircraft`, `RestartScenario` or a rewind adds `!IsRoomLoading` to its can-execute and its `NotifyCanExecuteChanged` to `NotifyRoomLoadingChanged`, or it stays clickable while the server refuses it.
- **`AircraftView` currency is fragile — never mutate `Aircraft` incrementally without care.** `AircraftView`
  (`DataGridCollectionView` over `Aircraft`, with the active/text filter) drives the aircraft `DataGrid`, and Avalonia's
  incremental collection handling under a filter+sort is buggy in two directions. **Add:** the sorted-insert mis-places a
  new row when the filter has shrunk the view, so every `Aircraft.Add` in `OnAircraftUpdated`/`OnAircraftSpawned` is
  followed by `RefreshAircraftView()`. **Remove:** `AdjustCurrencyForRemove` dereferences a stale `CurrentPosition` and
  throws `ArgumentOutOfRangeException` (crashing the client) when the grid's currency has drifted out of sync — so
  `OnAircraftDeleted` removes through `RemoveAircraftFromList`, which resets currency to "before first"
  (`AircraftView.MoveCurrentToPosition(-1)`) before `Aircraft.Remove`, wraps it in a logged try/catch that rebuilds the
  view as a last resort, and preserves a selection on a different aircraft (GitHub #237). Don't call `Aircraft.Remove`
  directly.
- **Aircraft-list column sorting must never hand `DataGridCollectionView` a throwing comparer.** `SetupDataGrid`
  wires each column's `CustomSortComparer` from `GetColumnSortComparer` (`MainWindow.axaml.cs`), which resolves the
  sort property from `SortMemberPath` or the column's binding, then wraps it in `GroupStableSortComparer`. The
  `DataGridTextColumn`s carry `x:DataType`, so their bindings **compile** — `bound.Binding` is a `CompiledBinding`, not a
  reflection `Binding` (this changed with the Avalonia 12 upgrade). Read the path from `CompiledBinding.Path`, not only
  `Binding.Path`, and let the no-property fallback return `NoOpSortComparer.Instance` — never `Comparer<object>.Default`,
  which throws `ArgumentException: At least one object must implement IComparable` on the raw `AircraftModel` rows,
  aborting `PrepareLocalArray` mid-sort so the view is left truncated (rows silently vanish from the list while staying on
  Scope/Ground/CRC). `PropertySortComparer` is already null-safe, so an unresolved property degrades to a no-op, not a crash.
- **Three scenario-activation paths, one router.** `ApplyScenarioResult` (loader), `OnScenarioLoaded` (broadcast),
  and `ApplyRoomState` (join/reconnect) all go through `ApplyScenarioBootstrap`. Wiring a new scenario-derived field
  into only the loader path silently breaks it for joiners and restart-restore rejoins. Add it to the
  `ScenarioBootstrap` record so all three paths carry it. `ApplyRecordingResult` writes the scenario identity without
  the router, so a consumer of "the active scenario changed" (the Discord presence publish) is wired there too.
- **Session settings need the echo guard.** A new `Session*` `[ObservableProperty]` with an `OnXxxChanged` that re-sends to the server must early-return on `_isApplyingSessionSettings`, and the field must be added to all four `ApplySessionSettingsFrom*` adapters + `SessionSettingsDto`. Miss the guard and the value ping-pongs with the server or the broadcast overwrites the user's local edit; miss an adapter and it drops on one of the join/load/live paths.

  A setting the flyout shows as two controls over one wire value (auto-accept: `SessionAutoAcceptEnabled` + `SessionAutoAcceptDelaySeconds` through `SessionAutoAcceptWire`) sends the pair from both handlers, each guarded. The terminal-filter toggles use the same pattern under `_isProgrammaticTerminalToggle`.
- **`OnClosing` re-enters; `_isMainWindowClosing` must stay sticky.** Resetting it makes pop-out windows treat the
  cascade shutdown as a manual close and clobber persisted pop-out flags. `AppLifetime.MarkShuttingDown()` is the
  cross-window signal for shutdown paths that don't go through `MainWindow.OnClosing`.
- **Velopack restart skips `Window.Closing`.** Call `WindowGeometryHelper.FlushAllSavedGeometries()` manually before
  `ApplyUpdateAndRestart` or per-window geometry is lost.
- **Tab index arithmetic is positional and fragile.** `0/1/2 = Aircraft/Ground/Scope`, then Strips at base 3, then
  TDLS — the same order `MainWindow.axaml.cs` appends `TabItem`s. `IsTabVisible`/`FindNextVisibleTabIndex` hard-code
  it; reordering tabs requires touching both the VM arithmetic and the View materialization. After wiring the dynamic
  tabs, `MainWindow` pushes `SelectedIndex` explicitly because Avalonia's two-way binding doesn't propagate
  VM→TabControl when the VM value was set before the tabs materialized.
- **The VM can't touch controls.** Focus / grid-reset go through the parameterless `RequestCommandInputFocus` /
  `GridLayoutReset` events that `MainWindow` forwards via `FindControl`. A new "poke a control" need follows this
  pattern, not a direct reference.
- **`BuildSpeechContext` degrades until both NavDb and a ground layout have loaded.** `GroundViewModel` owns the reconstructed domain ground layout (`Ground.DomainLayout`); `BuildSpeechContext` (`MainViewModel.cs`) borrows it for taxiway names and reads `NavigationDatabase.Instance` for runways / custom-fix patterns / procedures.

  Until `InitializeNavDataAsync` completes **and** a ground layout has loaded, the taxiway / runway / procedure sets come back empty and the speech rule mapper skips those checks.
- **Pop-out persistence is asymmetric.** Only the student Strips/TDLS entry (index 0) and the three fixed views
  persist their popped-out flag; extra per-facility tabs are session-scoped and always start docked. Keep the
  `Subscribe*Entry` / `Unsubscribe*Entry` pairing balanced or handler subscriptions leak.
- **`SimulationStateChanged` carries five args.** `OnSimulationStateChanged(paused, rate, elapsed, isPlayback,
  tapeEnd)` and `ApplySimState` share the full set, but `ApplyScenarioResult` / `OnScenarioLoaded` call the 2-arg
  `ApplySimState` form (elapsed defaults to 0). Only the join/reconnect path seeds elapsed/playback/tape-end — don't
  assume a fresh load knows the elapsed clock until the first broadcast lands.
