# Training Hub Wire Contract (Client ↔ Server)

> Read this before adding a hub method, adding or changing a DTO field that crosses `/hubs/training`, or wiring a new server→client broadcast. It documents the JSON wire shape between `ServerConnection.cs` (yaat) and the `TrainingHub` partials (yaat-server), the three source-generated JSON contexts, and the one checklist that keeps a new `AircraftUpdated` field from silently never updating. For the server-side internals behind the contract — the hosted tick loop, the `RoomEngine` routing chain, room isolation, and the delta engine — see [server-rooms-and-hub.md](server-rooms-and-hub.md).
>
> For one command's full journey through the parser and dispatcher see [command-pipeline.md](command-pipeline.md); for broadcast *timing* see [tick-loop.md](tick-loop.md); for the parallel CRC (MessagePack) protocol see [crc-display-state.md](crc-display-state.md).

## Authentication

`/hubs/training` is `[Authorize]`-gated (mentor-or-instructor connection gate). Clients present a YAAT session
token: the desktop supplies it via the SignalR `AccessTokenProvider` (→ `access_token` query), the WASM apps via
the same-origin `yaat_session` cookie. The server reads the controller's CID/rating from the token claims, so
room/scenario methods that used to take a `cid`/`accessKey` argument no longer do. See
[vatsim-auth.md](vatsim-auth.md) for the full flow.

## What this contract is

The YAAT client talks to yaat-server over a standard ASP.NET Core SignalR connection using the **JSON** hub protocol on
`/hubs/training`. There is **no shared assembly and no generated wire artifact**. The two ends are two separate sets of
C# `record` types — `ServerConnection.cs` (client, in `Yaat.Client.Core`) and `TrainingDtos.cs` (server) — that the
SignalR `JsonHubProtocol` happens to serialize compatibly. The only binding is **matching JSON property names**. Nothing
at compile time enforces that the two repos agree; the contract is verified by reading both files side by side. That holds for DTO fields; a hub method's **arguments** are positional and their count is checked (see [Changing a hub method's parameters](#changing-a-hub-methods-parameters)).

```
Yaat.Client  ──InvokeAsync<T>("HubMethod", args)──►  TrainingHub      (client → server)
Yaat.Client  ◄──On<T>("EventName", payload)───────  Broadcast layer  (server → client)
                         /hubs/training (JSON)
```

The two ends live in:

- **Client** — `src/Yaat.Client.Core/Services/ServerConnection.cs`: every `InvokeAsync` wrapper, every `On<T>` handler
  (wired in `ConnectAsync`), and the client copies of the DTO records (from
  `AircraftDto` on).
- **Server** — `../yaat-server/src/Yaat.Server/Hubs/TrainingHub*.cs` (the hub methods, one partial class split by area) and `../yaat-server/src/Yaat.Server/Dtos/TrainingDtos.cs` (the server DTO records). The server→client payloads are built by `../yaat-server/src/Yaat.Server/Simulation/DtoConverter.cs` and fanned out by `TrainingBroadcastService.cs`.

## The `AircraftStateDto` ↔ `AircraftDto` pair (the central trap)

The single most-edited wire object is the per-aircraft state. It has a **different C# type name and a different field
order in each repo**, yet it is the *same* wire object:

| | Server | Client |
|---|---|---|
| Type | `AircraftStateDto` (`TrainingDtos.cs`), `required` init properties | `AircraftDto` (`ServerConnection.cs`), init properties with default initializers |
| `Remarks` position | declared right after `IsOnGround` | declared elsewhere, with a `""` initializer |

SignalR's JSON protocol matches a DTO's fields by **property name** (the contexts set `PropertyNameCaseInsensitive = true`), so the
positional/order difference is harmless. (A hub method's own arguments are different: they bind by position.) A side-by-side diff "screams mismatch" to a newcomer — it is not. **The
invariant is property-name + type compatibility, not positional or name identity.** When you add a field you must add it
to *both* records; whether the order matches is irrelevant to the wire, but every server field needs a client
counterpart of a JSON-compatible type or it deserializes to the client default.

`AircraftStateDto` is produced by `DtoConverter.ToTrainingDto`. Note that the server maps
`Assigned*` fields onto the wire `Assigned*` slots — e.g. `ac.Targets.AssignedMagneticHeading` →
`AssignedHeading`, not the transient `Target*` physics goal. The wire DTO is the autopilot/UI
projection, not the raw physics state. The same assigned-vs-actual split applies to the transponder: `ac.Transponder.Code`
→ `BeaconCode` (the reported/current code) and `ac.Transponder.AssignedCode` → `AssignedBeaconCode` (the ATC-assigned
code) cross as **two** fields, so the radar datablock can flag a beacon-code mismatch when the pilot has not yet squawked
the assigned code.

`IsIdenting` is a third transponder field, carrying `ac.Transponder.IsIdenting` verbatim so YAAT's own radar can flash
the `ID` token for the ~18 s the sim keeps the ident alive. Do **not** confuse it with the CRC-side
`StarsTrackDto.TransponderMode`, which `DtoConverter.MapTransponderMode` renders as the flags string `"A, C, Identing"` —
that is a different field on a different wire for a different consumer. The training-hub `TransponderMode` stays the raw
`"C"`/`"Standby"` mode string. **`IsIdenting` must stay in `TrainingDtoFingerprint`**: it is transient state that flips
twice on an otherwise-static aircraft, so without it neither the on- nor the off-edge is ever broadcast and the flash
never starts or stops (`ChangeDetectionTests.IsIdenting_Change_TriggersTrainingDtoFlag_OnBothTransitions` guards this).

`SpeedMax` (bool) is `ac.Targets.SpeedMaxHeld`, true while SMAX (maintain maximum forward speed) is in force; `AssignedSpeed`/`AssignedMach` then carry its live figure, and the client shows `MAX` before it in the ASpd column and `SMAX` in the EuroScope tag. It is part of the change-tracker fingerprint, so a change of the mode alone broadcasts.

`TargetSpeedKts` carries `ac.Targets.TargetSpeed` (the transient physics goal, null when none) — the one `Target*` value on the wire, and it is not `AssignedSpeed`. It exists so the client can run the sim's own parked-or-held classification (`GroundConflictDetector.Rests`, whose at-rest test excludes a `LiningUp` aircraft creeping at 2 kt by its target speed) for the Ground view's push-route preview; it is already part of `TrainingDtoFingerprint`.

`NavigationRoute` (`List<NavRouteFixDto>`) and `NavRouteShapes` (`List<NavRouteShapeDto>`, whose `NavRouteShapeKind` is a wire enum in `Yaat.Sim`, appended to only) also ride `AircraftStateDto`/`AircraftDto`, for the Radar's "Show nav route" overlay and the Scope's pilot-lens intent path; the fields, kinds and looks are in [radar-routes.md](radar-routes.md) ("Nav-route overlay wire contract").

**Heading frame mismatch — `Heading` is TRUE, `AssignedHeading` is MAGNETIC.** The DTO's bare `Heading` field carries
`ac.TrueHeading.Degrees` (in `ToTrainingDto`) — true heading — while `AssignedHeading` carries
`ac.Targets.AssignedMagneticHeading?.Degrees` — magnetic. Client-side, `AircraftModel` reconstructs typed
`TrueHeading`/`MagneticHeading?` structs on receipt; to display the live heading in magnetic (what controllers read), convert at
the aircraft's position via `Heading.ToMagnetic(MagneticDeclination.GetDeclination(Position))`. Both heading structs expose
`ToDisplayString()` (3-digit zero-padded, north = `360`, never `000`) — use it for every UI/readback heading instead of
hand-rolling `:F0`/`:D3` on `.Degrees`.

**`TowbarTrueHeadingDeg` (true, nullable) is the tug's pose.** Present only while a `PushbackPhase` drives the aircraft:
the true heading from the nose gear out along the towbar to the tug, from `ac.Ground.TowbarTrueHeading`
(`PushbackPhase.SteerTowbar`'s bicycle model, [ground/pushback.md](ground/pushback.md)). Null means no tug is attached.
It is in `TrainingDtoFingerprint` on purpose — it is the one thing that moves as the tug swings through a turn, and
without it the client's tug would freeze where the first update left it (`ChangeDetectionTests.TowbarTrueHeading_Change…`).
The client keeps it as `AircraftModel.TowbarHeading` and `GroundRenderer.DrawTug` draws from it.

## Hub method catalog (client → server)

Every row is `ServerConnection` wrapper → the **string literal** passed to `InvokeAsync` → server hub method. The
string literal is the contract; the C# method names on either side are cosmetic. **Several string literals diverge from
both the wrapper name and the hub method's own semantics** — grep for the string, not the method:

| Client wrapper (`ServerConnection.cs`) | Invoke string | Server method (`TrainingHub`) |
|---|---|---|
| `CreateRoomAsync(initials, kind)` | `CreateRoom` | `CreateRoom(initials, kind)` — CID/rating from token claims; the room's `CreatorArtccId` is the token's home ARTCC, else the first operator grant; with neither it throws `HubException` (a blank one under dev auth) |
| `GetMyPermittedArtccsAsync()` | `GetMyPermittedArtccs` | `GetMyPermittedArtccs()` — home ARTCC first, then operator grants (every vNAS ARTCC under dev auth) |
| `GetMyEditableArtccsAsync(ct)` | `GetMyEditableArtccs` | `GetMyEditableArtccs()` → sorted ARTCC ids the caller may edit scenarios for: VATUSA INS/TA/ATM/DATM/FE/WM facilities, else the token's home ARTCC for a caller VATUSA does not know, plus operator grants and `artcc-editors.json` entries; every vNAS ARTCC under dev auth; read by the scenario editor and by `LoadScenario`, never by the other scenario gates |
| `JoinRoomAsync(roomId, initials, artccId, kind)` | `JoinRoom` | `JoinRoom(roomId, initials, artccId, kind)` → `RoomStateDto?`; `null` when the room is gone, or was retired while the join ran (the connection leaves the group and any CRC client bound to the room is unbound) |
| `LeaveRoomAsync()` | `LeaveRoom` | `LeaveRoom()` |
| `CloseRoomAsync(roomId)` | `CloseRoom` | `CloseRoom(roomId)` — the client calls it when its `JoinRoom` right after `CreateRoom` throws; only the room's creator (CID), while no scenario load holds the room and no other connection is a member, else it throws `HubException` (`Room {roomId} does not exist`, `Only the room's creator can close it`, `The room is loading a scenario. Try again when it has loaded.`, `The room has other members; leave it instead`); removes the room with the same teardown as abandoned-room cleanup and evicts (`RoomRetired` `The room's creator closed it.`) any connection that joined meanwhile. A `CreateRoom` that throws after registering the room closes it the same way (`RoomRetired` `The room could not be created.`) before rethrowing |
| `GetActiveRoomsAsync()` | `GetActiveRooms` | `GetActiveRooms()` — lists only the rooms whose creator's or loaded scenario's ARTCC is the caller's home or an operator-granted ARTCC, plus the rooms the caller's CID is a member of, or every room when VATSIM auth is off (`TrainingRoomManager.GetListedRoomInfos`, under the registry lock); each `TrainingRoomInfoDto` carries `ArtccId`, the room's label (scenario's ARTCC, else the creator's), next to `CreatorArtccId`; joining by id, invite or a mentor's pull is not filtered (the rule is shared with `GET /feed/rooms`, see [vatsim-auth.md](vatsim-auth.md)) |
| `FindRoomForMyCidAsync()` | `FindRoomForMyCid` | `FindRoomForMyCid()` — CID from token claims |
| `LoadScenarioAsync(LoadScenarioRequestDto)` | `LoadScenario` | `LoadScenario(LoadScenarioRequestDto request)` → `LoadScenarioResult`; mentor/instructor-gated; a file whose `artccId` the caller may neither work nor edit, or that names none, is refused as a failed load before the room changes ([vatsim-auth.md](vatsim-auth.md)). The request's fields and the load's behaviour are in [The `LoadScenario` request](#the-loadscenario-request) |
| `UploadLayoutOverrideAsync(airportId, geoJson, fileName)` | `UploadLayoutOverride` | `UploadLayoutOverride(airportId, geoJson, fileName)` → `LayoutOverrideUploadResult(Id, Warnings)` (client `LayoutOverrideUploadResultDto`); mentor/instructor-gated, inside a room only. See [Layout override uploads](#layout-override-uploads) |
| `ExportRoomAsScenarioAsync()` | `ExportRoomAsScenario` | `ExportRoomAsScenario()` → `ScenarioExportResultDto(Json, Name, AircraftCount, Flags, DeniedReason)`; mentor/instructor-gated (throws), then `DeniedReason` "Not in a room" / "No scenario is loaded" / "The room has no aircraft to export" with `Json` null. `Flags` lists each aircraft needing review (callsign + reason); the scenario itself is built by `ScenarioExporter` in `Yaat.Sim` |
| `GetScenarioJsonByIdAsync(id)` | `GetScenarioJsonById` | `GetScenarioJsonById(id)` — gated by the scenario's ARTCC (caller's permitted set), then caller rating; the denial reason says the scenario was not found only when vNAS answers 404, and `Could not load the scenario: vNAS did not answer.` for any other failure |
| `GetLoadedScenarioJsonAsync(expectedScenarioId)` | `GetLoadedScenarioJson` | `GetLoadedScenarioJson(string expectedScenarioId)` → `ScenarioJsonResultDto(Json, DeniedReason)`; mentor/instructor-gated (throws), then `DeniedReason` "Not in a room" / "No scenario is loaded" / the catalog's ARTCC refusal text (`ScenarioLifecycleService.ArtccDeniedReason`, the room's scenario's ARTCC against the caller's permitted set) / `TrainingHub.LoadedScenarioChangedReason` when the room's scenario is no longer the one the editor opened on, with `Json` null. `Json` is the text the room's scenario was loaded from, whichever member loaded it; called by the Arrival Generators editor's Save as (`ArrivalGeneratorsSaveAs`), which merges the editor's generators into it |
| `GetScenariosAsync(artccId)` | `GetScenarios` | `GetScenarios(artccId)` — the ARTCC must be in the caller's permitted set, else it throws `HubException`; throws `vNAS did not answer` when vNAS cannot be read and no earlier list of the ARTCC is held; filtered by caller rating; empty for a caller in no room |
| `UnloadScenarioAircraftAsync()` | `UnloadScenarioAircraft` | `UnloadScenarioAircraft()` `:1024` |
| `ConfirmUnloadScenarioAsync()` | `ConfirmUnloadScenario` | `ConfirmUnloadScenario()` `:1068` |
| `RestartScenarioAsync()` | `RestartScenario` | `RestartScenario()` — re-runs the loaded scenario from t=0 with a new RNG seed; **not** mentor-gated (see below) |
| `SendCommandAsync(callsign, command, initials)` | `SendCommand` | `SendCommand(...)` `:1124` |
| `SendScopeEramEntryAsync(entry)` | `SendScopeEramEntry` | `SendScopeEramEntry(ScopeEramEntryDto)` → `ScopeEramEntryResultDto(Ok, Feedback, Response)` — an ERAM entry typed on the Radar (`ScopeEramEntryDto(Tokens, InvertNumericKeypad, Picks)`, one token per whitespace run, uppercase; the client never parses it; `Picks` is a list of `ScopeEramPickDto(TokenIndex, Callsign)` for a clicked track whose text is still in `Tokens`, null for none, and the server sends that token as an FDB-track pick as CRC does, so a picked callsign outside ERAM's FLID format (`N1234567`) is accepted where typed it is refused `FLID FORMAT`; an out-of-range index or empty callsign is ignored; the client sends no pick for a callsign in an SM, SW or WX entry or at or after the first token holding the free-text marker, the backtick or ERAM's clear-weather character). Runs `ScopeEramEntryService` under the room gate: the same ERAM verb dispatch, validation, recorded writes and feedback as a CRC entry, acting as the connection's position, writes marked `EramEntrySource.Scope`. `Feedback` is `ACCEPT` plus the descriptor and ACID, or the one refusal line; `Response` is a readout's text (`QF`, `LA`-`LE`, `UR`, bare `SM`/`RK`). Refusals: `NOT IN A ROOM`, `SESSION NOT ACTIVE` (the connection acts as no position), `NOT ADAPTED` (its position is not an ERAM sector); the client answers `NOT SUPPORTED BY SERVER` when the server has no such method, and asks the playback take-control prompt first for any entry but a readout (`EramEntryVerbs.IsReadoutEntry`) |
| `SendScopeStarsEntryAsync(entry)` | `SendScopeStarsEntry` | `SendScopeStarsEntry(ScopeStarsEntryDto)` → `ScopeStarsEntryResultDto(Ok, Error, Readout)` — a STARS function entered on the Radar, as CRC's `ProcessStarsCommand` carries it (`ScopeStarsEntryDto(Type, Parameter, Track1, Track2, Location1, Location2)`: `Type` is the `StarsCommandType` name and only `FlightData`, `VfrPlan`, `TrackReposition` and `Coordination` are taken; `Parameter` is the typed text after the function key; `Track1`/`Track2` are clicked callsigns; `Location1`/`Location2` are `ScopeLatLonDto(Lat, Lon)` clicked map points, the DA/VP spawn point and the reposition target; each is null for none). Runs `ScopeStarsEntryService` under the room gate: `CrcClientState.DispatchStarsCommand`, the same handlers, validation and recorded writes as the same function entered in CRC, acting as the connection's position. The records are identical to CRC's: there is no Scope source field on them, unlike ERAM's `EramEntrySource.Scope`; only the terminal echo differs, `[SCOPE]` (the DA/VP command row too) where CRC's is `[CRC]`. `Error` is null when accepted, else the refusal: `NOT IN A ROOM`, `SESSION NOT ACTIVE` (the connection acts as no position), `NOT ADAPTED` (its position is not a STARS position), `UNSUPPORTED FUNCTION` (any other `Type`), otherwise CRC's `DisplayError` verbatim. `Readout` (JSON `readout`) is a list of strings, the lines CRC would put in its STARS readout area for the accepted entry (a DA or VP's two plan lines), captured from `CrcClientState.SendStarsReadoutAreaAsync` on the Scope viewer client (a CRC client's `ReceiveStarsReadoutArea` push is unchanged); null when the entry was refused or sent none. The client shows the lines in the STARS preview area with no echo until the next typed key. The client answers `NOT SUPPORTED BY SERVER` against a server without the method, asks the playback take-control prompt first, and shows YAAT's own refusals as they are and a CRC `DisplayError` upper-cased without its trailing period (`ScopeViewModel.StarsRefusalText`) |
| `AssumeLiveTrafficAsync(request)` | `AssumeLiveTraffic` | `AssumeLiveTraffic(AssumeLiveTrafficRequestDto)` → `AssumeLiveTrafficResultDto` — bulk `ASSUME` of live-traffic shadows (All / WithinRadius / Selected); one room gate around a per-callsign `RoomEngine.SendCommandAsync(..., "ASSUME", ...)` loop, so each hand-off is its own recorded command. The mode enum (`AssumeLiveTrafficMode`) lives in `Yaat.Server.LiveTraffic`, not `Yaat.Server.Dtos`: `CrcWireContractTests` requires every enum in `Dtos` to exist in the CRC contract |
| `SendChatAsync(initials, message)` | `SendChat` | `SendChat(...)` `:1952` |
| `AmendFlightPlanAsync(callsign, dto)` | `AmendFlightPlan` | `AmendFlightPlan(...)` `:1900` |
| `RequestNewBeaconCodeAsync(callsign)` | `RequestNewBeaconCode` | `RequestNewBeaconCode(callsign)` `:1922` |
| `RequestFlightStripForAircraftAsync(callsign)` | `RequestFlightStripForAircraft` | `RequestFlightStripForAircraft(callsign)` `:1942` |
| `SendStripInkAsync(stripId, stroke)` (`IStripsTransport`: desktop `ServerConnection`, `BrowserStripsTransport`) | `SendStripInk` | `SendStripInk(string stripId, byte[] stroke)` → `CommandResultDto` — one pen stroke on a strip; `stroke` is the vNAS Annotations bytes holding exactly one stroke (base64 over JSON). `RoomEngine.AddStripInk` records a `RecordedStripInk` and appends it (`StripMutations.AppendInk`); a stroke during playback is refused `ROOM REPLAYING` and leaves the tape alone (a strip request is refused the same way). Refusals: `Not in a room`, `ROOM REPLAYING`, `No active scenario`, `Unreadable ink stroke`, `No such strip`, `Ink stroke too long (512 points max)`, `Strip ink is full (64 strokes)`; a refused stroke is not recorded or broadcast. Success: `Ink stroke N added to {stripId}`, and the strip goes out on `StripItemsChanged` |
| `SetAutoAcceptDelayAsync(seconds)` | `SetAutoAcceptDelay` | `SetAutoAcceptDelay(seconds)` `:1225` |
| `SetAutoDeleteModeAsync(mode)` | `SetAutoDeleteMode` | `SetAutoDeleteMode(mode)` `:1268` |
| `SetDepartureAutoDeleteDistanceAsync(distanceNm)` | `SetDepartureAutoDeleteDistance` | `SetDepartureAutoDeleteDistance(distanceNm)` — returns `CommandResultDto`; null turns it off, a value outside 1–500 nm is refused with the reason and no broadcast |
| `SetValidateDctFixesAsync(validate)` | `SetValidateDctFixes` | `SetValidateDctFixes(...)` `:1814` |
| `SetRpoShowPilotSpeechAsync(enabled)` | `SetRpoShowPilotSpeech` | `SetRpoShowPilotSpeech(...)` `:1836` |
| `SetPilotsSayWhenToDescendAsync(enabled)` | `SetPilotsSayWhenToDescend` | `SetPilotsSayWhenToDescend(...)` — whether pilots in an RPO room say when they need to start down; recorded as a `RecordedSettingChange` |
| `SetSoloTrainingModeAsync(enabled)` → `SessionSetupPromptDto?` | `SetSoloTrainingMode` | `SetSoloTrainingMode(...)` → `SessionSetupPromptDto?` — switched on, the caller's reply carries the prompt's worked-positions section (its `ActiveRunways` section is always null) when the lowest position worked is not settled; null otherwise, for switching off, an unchanged setting and no room. Switching solo on also seeds the level (`StudentLowestWorkedSeeding`) |
| `SetStudentLowestWorkedLevelAsync(level)` | `SetStudentLowestWorkedLevel` | `SetStudentLowestWorkedLevel(level)` → `CommandResultDto` — `level` is a level code (`DEL`, `GND`, `TWR`, `APP`, `CTR`). Refused with the reason outside solo training, with no scenario, for an unknown code, for a student position with no type and for a level above the student's own. The answer is carried as the room's `ScenarioAnswers` entry for the scenario; a changed level is recorded as a `StudentLowestWorkedLevel` setting change and broadcast as `SessionSettingsChanged`, an unchanged one is carried without either |
| `SetSoloPacingRatesAsync(…)` | `SetSoloPacingRates` | `SetSoloPacingRates(...)` `:1880` |
| `SetAutoClearedToLandAsync(enabled)` | `SetAutoClearedToLand` | `SetAutoClearedToLand(...)` `:1319` |
| `SetAutoCrossRunwayModeAsync(mode)` | `SetAutoCrossRunwayMode` | `SetAutoCrossRunwayMode(...)` `:1345` (an undefined `AutoCrossRunwayMode` is a `HubException`) |
| `SetAutoPullUpToParallelAsync(enabled)` | `SetAutoPullUpToParallel` | `SetAutoPullUpToParallel(...)` |
| `SetAutoGoAroundsAsync(reasons)` | `SetAutoGoArounds` | `SetAutoGoArounds(AutoGoAroundReasons)` — the "Automatic go-arounds" flags (`Yaat.Sim.Phases.Tower.AutoGoAroundReasons`: None 0, RunwayOccupied 1, TrafficSpacing 2, ApproachQuality 4); replaces `SetAutoGoAroundOnOccupiedRunway` |
| `SetRunScenarioStripMovesAsync(enabled)` | `SetRunScenarioStripMoves` | `SetRunScenarioStripMoves(...)` — off skips a scenario preset's `STRIP` / `HSM` move; recorded as a `RecordedSettingChange` |
| `SetAutoArrivalSpacingOnOccupiedRunwayAsync(enabled)` | `SetAutoArrivalSpacingOnOccupiedRunway` | `SetAutoArrivalSpacingOnOccupiedRunway(...)` |
| `SetAutoRejectTakeoffOnOccupiedRunwayAsync(enabled)` | `SetAutoRejectTakeoffOnOccupiedRunway` | `SetAutoRejectTakeoffOnOccupiedRunway(...)` |
| `SetLiveTrafficEnabledAsync(enabled)` | `SetLiveTrafficEnabled` | `SetLiveTrafficEnabled(...)` — returns `CommandResultDto`; refused while `SimRate > 1` (the client reverts its checkbox) |
| `SetLiveTrafficCeilingFtAsync(ceilingFt)` | `SetLiveTrafficCeilingFt` | `SetLiveTrafficCeilingFt(...)` — 0 = automatic |
| `RewindToAsync(elapsedSeconds)` | **`RewindTo`** | `RewindTo(...)` `:2007` |
| `RewindFromSnapshotAsync(…)` | `RewindFromSnapshot` | `RewindFromSnapshot(...)` `:2031` |
| `TakeControlAsync()` | `TakeControl` | `TakeControl()` — cuts the tape at the current second and leaves playback; every member's terminal gets a System line `{initials} took control at {m:ss} — the tape after it was discarded` (recorded in the terminal log). A command or Scope entry that takes control announces the same line; `GoLive` and a live session's tape end add none |
| `GoLiveAsync()` | `GoLive` | `GoLive()` → `CommandResultDto`; live session only (`TakeControl` + `Resume`) — refused with "Not a live session" otherwise |
| `StartLiveSessionAsync(LiveSessionRequestDto)` | `StartLiveSession` | `StartLiveSession(...)` → `LoadScenarioResult` (same shape, load flag, progress events and broadcast fan-out as `LoadScenario`, its step table ending in a `live` step; a refusal is `Success=false` with the reason as the first warning); mentor/instructor-gated; `LiveSessionRequestDto.ArtccId` must be in the caller's permitted set, and the position is looked up in it. `LoadScenarioResult` / `ScenarioLoadedDto` / `RoomStateDto` carry `IsLiveSession` (a property of the loaded scenario, not a session setting) |
| `SeekLiveTrafficAsync(feedUtc)` | `SeekLiveTraffic` | `SeekLiveTraffic(...)` → `CommandResultDto`; live session only — stands the room at a feed instant inside the raw-log window (DVR), dropping every non-shadow aircraft; refused with the reason outside the window or past the two-replay cap. `LiveSessionRequestDto.StartUtc` does the same at session start |
| `GetLiveTrafficWindowAsync()` | `GetLiveTrafficWindow` | `GetLiveTrafficWindow()` → `LiveTrafficWindowDto` (retained span, active/max replays, or why there is none). `LiveTrafficStatusDto` also carries `FeedTimeUtc`, `BehindSeconds` (null while live), `Preparing` |
| `GetArtccFacilityTreeAsync(artccId)` | `GetArtccFacilityTree` | `GetArtccFacilityTree(...)` → `FacilityTreeDto?` (facility tree with `PositionSummaryDto`s; `AirportId` when the facility id is an airport, `PrimaryAirportId` from its first STARS area, `Airports` from its STARS configuration) |
| `GetTimelineInfoAsync()` | `GetTimelineInfo` | `GetTimelineInfo()` |
| `GetTerminalLogAsync()` | `GetTerminalLog` | `GetTerminalLog()` → `List<TerminalBroadcastDto>` (recorded terminal stream; client repopulates the terminal after a recording load) |
| `ExportRecordingAsync(clientVersion, clientBuildKind, anonymize)` | `ExportRecording` | `ExportRecording(clientVersion, clientBuildKind, anonymize)` (stream). `anonymize` is required: true for a bug report bundle, which replaces the people in the action and terminal logs with the room's pseudonyms (`RecordingPseudonymizer`, from the list `GetSessionServerLog` returns); false for Save recording, which keeps the real initials |
| `LoadRecordingAsync(bytes)` | `LoadRecording` | `LoadRecording(stream)` → `RewindResultDto`; mentor/instructor-gated (throws), whatever the recording's ARTCC. Drains the upload, also for a caller it then refuses, so the client's stream ends and the reason arrives; then holds the room's load flag like a scenario load: fetches the recording scenario's ARTCC configs and layouts before taking the tick gate, sends no progress events, and replaces the room's resource pin. The room takes the tape's session settings (its t≤0 setting changes applied at load, before any preset dispatches), carried in `RewindResultDto.SessionSettings` (null on a rewind's result), and `SessionSettingsChanged` goes to the room group just before `RecordingLoaded`. A recording past 16 distinct wind grids or 512 KB decompressed per grid is refused before the room is cleared, as a failure `RewindResultDto` carrying "Recording refused: it carries {n} wind grids…" or "Recording refused: wind grid {first 16 hash chars}… is larger than 524,288 bytes.", and the room keeps its scenario |
| `AddBookmarkAsync(timeSeconds, name, initials)` | `AddBookmark` | `AddBookmark(...)` — adds a shared timeline bookmark, broadcasts `BookmarksChanged` |
| `RenameBookmarkAsync(id, name)` | `RenameBookmark` | `RenameBookmark(id, name)` — any RPO may rename any bookmark |
| `DeleteBookmarkAsync(id)` | `DeleteBookmark` | `DeleteBookmark(id)` — any RPO may delete any bookmark |
| `GetSessionServerLogAsync()` | `GetSessionServerLog` | `GetSessionServerLog()` → `SessionServerLogDto(Text, Participants)`: the room-scoped server log, anonymized, and the `LogParticipant` list it was anonymized with, so the client scrubs its own logs to the same pseudonyms. The list is the room's identity ledger in first-seen order (a person's pseudonym is their index), so it holds people who have left; each `LogParticipant` carries `Cid`, `RealName`, `Initials` and, for a person seen under more than one, `OtherInitials` and `OtherRealNames` (camelCase on the wire), all of one pseudonym. The list carries raw CIDs and names and goes only to a caller in that room; not in a room → empty text and list |
| `ExportSurfaceTempDataAsync()` | `ExportSurfaceTempData` | `ExportSurfaceTempData()` — mentor/instructor only; the room's ASDE-X / SAAB SAID drawn geometry as committable ARTCC sidecar JSON, one entry per facility |
| `ResetSurfaceTempDataAsync()` | `ResetSurfaceTempData` | `ResetSurfaceTempData()` — mentor/instructor only; discards drawn geometry (server-side too) and re-seeds every facility from the committed sidecars, returning the facility count |
| `GetAirportGroundLayoutAsync(id)` | `GetAirportGroundLayout` | `GetAirportGroundLayout(id)` — the room's pinned layout; for an airport navdata knows that the room has no layout for (first named mid-session, or any airport in a room with no resource pin) a runways-only `GroundLayoutDto` (navdata runways, no nodes, edges, arcs or marks, `IsRunwaysOnly` true); null only for an airport navdata does not know. `IsLocalOverride` is true for a layout pinned from a local layout override ([Layout override uploads](#layout-override-uploads)). Each `GroundRunwayDto` carries the runway's name, coordinates, width and `HoldShortStandoffFt`, the distance from the centreline the server judges its hold-short bars by (null from an older server and in a runways-only layout: the client then takes it from the width). Each `GroundNodeDto` carries `IsShortBar`, whether a hold-short bar is a short one (true) or its runway's hold line (false); null on other nodes and from an older server, whose bars the client all takes for hold lines. Each `GroundArcDto` carries `CornerNodeId`, the junction its fillet was built for, null where it has none and from an older server |
| `GetFacilityVideoMapsAsync(…)` | `GetFacilityVideoMaps` | `GetFacilityVideoMaps(...)` `:2545` |
| `GetFacilityVideoMapsForArtccAsync(…)` | `GetFacilityVideoMapsForArtcc` | `GetFacilityVideoMapsForArtcc(artccId, airportId)` → `FacilityVideoMapsDto?`. `FacilityId`, `Areas`, `VideoMaps`, `MapGroups` are the STARS facility's for every student. `EramGeoMaps`, `EramGeoMapVideoMaps`: the sector's ERAM facility's, for a room-scenario student at an ERAM sector with no STARS TCP (no STARS facility: its id, empty STARS lists); else empty; null from an older server. `EramCenterLat`, `EramCenterLon` (`double?`): the average of the ARTCC's `visibilityCenters`, null when it lists none. `EramPositionReliefChecklist`, `EramEmergencyChecklist` (string lists): the student's ERAM facility's when its GeoMaps are sent, else the ARTCC's own, empty when absent. `GetFacilityVideoMaps` carries these too, with the ARTCC's own lists. The client keeps them as `ScopeMapSource.EramCenter` and the two checklists |
| `GetApproachReportAsync()` | `GetApproachReport` | `GetApproachReport()` `:1689` |
| `GetSessionReportAsync()` | `GetSessionReport` | `GetSessionReport()` `:1702` |
| `LoadWeatherAsync(json, reconstructMetars)` | `LoadWeather` | `LoadWeather(json, reconstructMetars)` `:1531`; weather naming a grid the room does not pin yet is refused once the room holds `TrainingRoom.MaxRoomWindGrids` (16) grids, or after it closed, as `CommandResultDto(false, msg)` with the same text as `UploadWindGrid`'s refusal and no `HubException`; a success also rebuilds the room's wind grid pins and consumes a pending upload when the weather names a grid |
| `ClearWeatherAsync()` | `ClearWeather` | `ClearWeather()` `:1566` |
| `UploadWindGridAsync(grib2)` | `UploadWindGrid` | `UploadWindGrid(byte[]? grib2)` → `string`, the grid's SHA-256 hash, which the weather JSON names as `windGridHash`; called by `MainViewModel.Weather.cs` before `LoadWeather`, with the grid `GfsGridFetcher` fetched for Load live weather or the one a saved weather file embeds (a `HubException` becomes the GFS terminal warning and the weather loads on the FD layers); any room member, inside a room only. The server decodes and hashes the bytes itself, registers the grid and pins it to the room as its pending upload (a later upload replaces it; a weather load naming any grid consumes it). Refusals are a `HubException`: "Not in a room", "No wind grid bytes were sent.", "The wind grid is {n:N0} bytes; the server accepts at most 524,288 bytes." (`WindGridRegistry.MaxGridBytes`, 512 KB), "This room already holds {n} wind grids; load weather without a new grid or start a new session." (`TrainingRoom.MaxRoomWindGrids`, = `WindGridRegistry.MaxRoomGrids`, 16; `TrainingRoom.WindGridRefusal`, checked before the decode and again when `SetPendingWindGrid` keeps the grid), "The wind grid could not be decoded: {reason}", "The room closed before the wind grid could be kept for it." (`TrainingRoom.ClosedRoomWindGridRefusal`) |
| `GetWindGridAsync(hash)` | `GetWindGrid` | `GetWindGrid(string hash)` `:1650` → `byte[]`, a copy of the grid's raw GRIB2 bytes; called by `MainViewModel.Weather.cs` Save Weather (`WeatherSaveGrid.PrepareAsync`) when the weather names a grid this client holds no bytes for (a member who did not load the weather, or the loader after a restart); any room member, inside a room only, and only a hash in `TrainingRoom.PinnedWindGridHashes`. Refusals are a `HubException`: "Not in a room", and "This room does not hold that wind grid." for a hash that is not 64 lowercase hex characters (or is null), is not pinned by the room, or names a grid the registry no longer holds (the last also logs a warning) |
| `LoadArrivalGeneratorsAsync(json)` | `LoadArrivalGenerators` | `LoadArrivalGenerators(json)` `:1671` |
| `AssignAircraftAsync(callsigns, conn)` | `AssignAircraft` | `AssignAircraft(...)` `:1092` |
| `UnassignAircraftAsync(callsigns)` | `UnassignAircraft` | `UnassignAircraft(...)` `:1104` |
| `GetAircraftAssignmentsAsync()` | `GetAircraftAssignments` | `GetAircraftAssignments()` `:1116` |
| `GetAccessibleFacilitiesAsync()` | `GetAccessibleFacilities` | `GetAccessibleFacilities()` `:3099` |
| `GetFlightStripsConfigForFacilityAsync(id)` | `GetFlightStripsConfigForFacility` | `GetFlightStripsConfigForFacility(id)` `:3123` |
| `GetAccessibleTdlsFacilitiesAsync()` | `GetAccessibleTdlsFacilities` | `GetAccessibleTdlsFacilities()` |
| `GetTdlsFacilityViewAsync(id)` | `GetTdlsFacilityView` | `GetTdlsFacilityView(id)` — one `TdlsConfigDto` per member facility; a consolidated parent returns its children's, plus `StudentFrequencyMhz` (the student position's primary frequency, e.g. `"121.100"`; null when it has none) |
| `RequestFullTdlsStateAsync()` | `RequestFullTdlsState` | `RequestFullTdlsState()` |
| `GetOnlineControllersAsync()` | `GetOnlineControllers` | `GetOnlineControllers()` → `List<OnlineControllerDto>` for the caller's room (empty outside one): the live CRC clients plus the scenario's auto-connect positions (`OnlineControllerService.GetForRoom`). `OnlineControllerDto(Callsign, Name, Frequency, FacilityId, FacilityName, PositionType, Tcp, RadioName, RealName, IsActive, IsScenarioPosition, HandoffCode)`: `Frequency` is preformatted MHz (`121.800`), `Tcp` is `{Subset}{SectorId}` or null, `IsActive` is staffed against standby. `HandoffCode` is the shortest code that names exactly that position to `HO` (`RoomEngine.SelectionCodeFor`: the TCP or ERAM code, else the callsign, else `callsign@code`), null when no scenario is loaded or the position does not resolve to a track owner; the Initiate handoff… flyout sends it. The Controllers tab and the coordination flyouts (`MainViewModel.Controllers.cs`) read this one query |
| `AdminAuthenticateAsync(password)` | `AdminAuthenticate` | `AdminAuthenticate(password)` `:2556` |
| `AdminGetRoomsAsync()` | **`AdminGetScenarios`** | `AdminGetScenarios()` `:2577` |
| `AdminSetRoomFilterAsync(roomId)` | **`AdminSetScenarioFilter`** | `AdminSetScenarioFilter(roomId)` `:2587` |
| `GetCrcLobbyClientsAsync()` | `GetCrcLobbyClients` | `GetCrcLobbyClients()` `:2618` |
| `PullCrcClientAsync(id)` | `PullCrcClient` | `PullCrcClient(id)` (clears a kick of the client's CID once bound; false when a kick unbinds it again during the pull; the sibling `RoomAvailableForCid` push to the CID's other connections carries the caller's room initials as `pulledBy`) |
| `KickCrcClientAsync(id)` | `KickCrcClient` | `KickCrcClient(id)` `:2726` (mentor/instructor only; a client with a CID is kicked as `KickMember` kicks its CID, one with no CID is only unbound) |
| `KickMemberAsync(cid)` | `KickMember` | `KickMember(cid)` `:2790` (kicks the whole CID: every training-hub, CRC and Tower Cab 3D connection of it leaves the room and the CID is banned from it until a `PullRpo`/`PullCrcClient` clears the ban; refuses the caller's own CID and the creator; returns false for a CID with nothing in the room; serialized with pulls per room) |
| `GetCrcRoomMembersAsync()` | `GetCrcRoomMembers` | `GetCrcRoomMembers()` `:2906` |
| `GetRpoLobbyClientsAsync()` | `GetRpoLobbyClients` | `GetRpoLobbyClients()` (mentor-only; every main client not in a room, each `RpoLobbyClientDto` carrying `IsInstructor`) |
| `PullRpoAsync(connectionId)` | `PullRpo` | `PullRpo(connectionId)` (mentor-only; invites/re-admits + auto-joins by pushing `RoomAvailableForCid` with the caller's room initials as `pulledBy`, an instructor target with their own powers; clears the kick block; returns `PullRpoResultDto { Error }`, `Error` null on success, else "you are not in a room", "they are not connected to the lobby" (also a vStrips/vTDLS-only connection) or "they are already in a room") |
| heartbeat loop (`RunHeartbeat`) | `Heartbeat` | `Heartbeat()` `:2552` (no-op) |

`SpawnAircraft` / `DeleteAircraft` are **not** standalone hub methods (the legacy yaat-server CLAUDE.md list is stale on
this). They are routed through `SendCommand` as parsed verbs — `SpawnNowCommand`, `SpawnDelayCommand`, `DeleteCommand` —
see the routing chain in [server-rooms-and-hub.md](server-rooms-and-hub.md). `CreateRoom` now takes a `kind` argument and
`SendCommand` takes `initials`; both also diverge from that stale list.

### The "Not in a room" sentinel

Most hub methods resolve the caller's engine via `TrainingHub.ResolveEngine(connectionId)` and, when it returns null, **return a failure DTO rather than throw** — e.g. `TrainingHub.SendCommand` returns `new CommandResultDto(false, "Not in a room")`. Setters that return `void`/`Task` simply early-return. Clients must check `Success`, not rely on exceptions. `ResolveEngine` also routes admins through their single-room filter (`GetAdminFilter`); an admin with no filter set resolves to null.

### Training staff/instructor gating throws, it doesn't return a failure DTO

The room-lifecycle, export and kick/pull methods call `RequireTrainingStaffOrInstructor()` (`TrainingHub`) — among them `CreateRoom`, `LoadScenario`, `LoadRecording`, `UploadLayoutOverride`,
`StartLiveSession`, `UnloadScenarioAircraft`, `ConfirmUnloadScenario`, `KickMember`, `KickCrcClient`, `PullCrcClient`, `GetRpoLobbyClients`, `PullRpo`, `ExportRoomAsScenario`, `GetLoadedScenarioJson`; `rg` the guard name for the full set. Unlike the
"Not in a room" sentinel above, the guard **throws a `HubException`** ("This action requires a mentor, facility
training staff or an instructor.") *before* any room lookup (`LoadRecording` alone drains its upload first), so the client sees a thrown exception rather than a `Success == false`
DTO. `HubException` is the one exception type SignalR relays verbatim regardless of `EnableDetailedErrors`.
`CreateRoom` throws the same way for a caller with no home ARTCC and no operator grant, and `GetScenarios` for an ARTCC outside the caller's permitted set (see [vatsim-auth.md](vatsim-auth.md) § ARTCC gate) or when vNAS did not answer; the client's `CreateRoomAsync` raises a terminal warning, and the Load Scenario window says why its list could not be read.

Callers must therefore catch, and — this is the bug that reached users — must make the rejection *visible*.
Setting only `StatusText` puts it in small gray text at the bottom of the window, which reads as "nothing
happened"; the client now also raises a terminal warning (`MainViewModel.ReportScenarioActionFailure`) and
disables the controls up front via `CanLoadScenario`/`CanUnloadScenario`.

`RestartScenario` is deliberately **not** in that list: it re-runs the same scenario, so unlike unload it can
neither strand the room nor switch scenarios, and a non-mentor working alone can retry without an instructor.
Note the gate is a **rating tier**, not the RPO position — a mentor working an RPO position is unaffected (the
client flag is `IsNonMentor`; see [`vatsim-auth.md`](vatsim-auth.md) for the lobby-and-pull flow).

### While a scenario loads

`LoadScenario`, `StartLiveSession` and `LoadRecording` each hold the room's **load flag** (`TrainingRoom.TryBeginLoad`) from before their fetches until after their `ScenarioLoaded` / `RecordingLoaded` broadcast, and announce it with `RoomLoadingChanged`. While it is held:

- A second `LoadScenario` or `StartLiveSession` in the room returns `Success = false` at once with first warning `A scenario is already loading in this room (started by {initials}). Wait for it to finish.`, no progress events and an empty `Steps`.
- `UnloadScenarioAircraft`, `ConfirmUnloadScenario` and `CloseRoom` throw `HubException` `The room is loading a scenario. Try again when it has loaded.`; `RestartScenario` (`CommandResultDto`), `RewindTo`, `RewindFromSnapshot` and `LoadRecording` (`RewindResultDto`) return their failure DTO with the same text. Each checks before it waits on the tick gate and again inside it, since a call can wait on the gate while a load commits.
- `SendCommand` still reaches the scenario the room is running; the load's commit discards that scenario, commands and all.

A load that fails returns `Success = false` with the failed step's problem as its first warning (the texts are in **Scenario load progress** below: an unreadable JSON leaves the room running what it had, a failure after the unload leaves it empty), and sends no `ScenarioLoaded`. `RoomStateDto.LoadingBy` carries the initials of whoever holds the flag (null otherwise), so a joiner sees a load is running.

Once the scenario is read, the room group gets the terminal line `{initials} is loading '{name}'…`, sent directly and not recorded in the outgoing scenario's terminal log. A recording load that fails after it cleared the room leaves the room empty and sends the group `ScenarioUnloaded`.

### The `LoadScenario` request

`LoadScenarioRequestDto(ScenarioJson, SoloParkingInitialCallupRatePercent, SoloArrivalGeneratorRatePercent, SoloGoAroundProbabilityPercent, LayoutOverrideIds, ScenarioSidecarJson)`. The client declares `LayoutOverrideIds` as `string[]`, which the WASM client's source-generated context serializes; empty or null names none.

- `ScenarioSidecarJson` null looks up the server's bundled sidecar; non-null (Test in Room: the editor's sidecar text) replaces it for that fresh load, `{}` merging nothing, and a text that does not parse fails the load with `The Test in Room sidecar does not parse: {warnings}`. A restart or rewind reuses the carried sidecar, a session restore keeps the bundled lookup, and a recording load keeps it unless the recording stored the Test in Room sidecar it ran on.
- `LayoutOverrideIds` names uploads this connection made. An id that is not pending, or that another connection uploaded, fails the load. Every load drops the connection's pending uploads, named or not.
- The load holds the room's load flag for its whole run (see **While a scenario loads**), sends the caller `ScenarioLoadProgress` events, and returns the final step table in `Steps` (see **Scenario load progress**).

### Layout override uploads

`UploadLayoutOverride` holds one airport's ground-map GeoJSON on the caller's room under a new id (`TrainingRoom.AddPendingLayoutOverride`), one per airport per connection: a second upload for the airport replaces the first. The upload is dropped at the connection's next load and when the connection leaves the room.

Refusals are a `HubException` carrying the reason (`LayoutOverrideCheck`, yaat-server `Simulation/RoomResourcePin.cs`): no airport or file name, an empty file, more than `LocalLayoutOverrides.MaxUploadEncodedBytes` once JSON-escaped and UTF-8 encoded (the client checks this before sending), a map that does not read or parse, no runway or no taxiway feature, or an airport not within 10 nm of the map's centre.

The load pins each named override in place of the airport's vNAS map for that room alone, whether or not the scenario names the airport, and broadcasts one terminal line per override. `GroundLayoutDto.IsLocalOverride` marks such a layout.

## Server → client broadcast catalog

Every `On<T>` handler is registered in `ServerConnection.ConnectAsync` (`ServerConnection.cs`). Event string →
payload DTO → the `ServerConnection` C# event it re-raises:

| Invoke string | Payload | `ServerConnection` event |
|---|---|---|
| `AircraftUpdated` | `AircraftDto` | `AircraftUpdated` (delta **and** delayed-countdown channel — see below) |
| `AircraftSpawned` | `AircraftDto` | `AircraftSpawned` |
| `AircraftDeleted` | `string` callsign | `AircraftDeleted` |
| `SimulationStateChanged` | `(bool, int, double, bool, double)` | `SimulationStateChanged` |
| `TerminalBroadcast` | `TerminalBroadcastDto` (`PilotKind`: see below; a solo pilot line's `Message` is per viewer, and `Frequency`, see below) | `TerminalEntryReceived` |
| `PilotTransmissionBroadcast` | `PilotTransmissionBroadcastDto` (`Frequency`: see below; `SpeechRateFactor` is the load factor from `PilotSpeechRate.LoadFactor`: 1.1 when the frequency is busy, else 1.0) | `PilotTransmissionReceived` — the client multiplies its Speech Speed setting by `SpeechRateFactor` (`PilotSpeechRateNudge.Apply`) |
| `RoomMemberChanged` | `RoomMemberChangedDto` (carries `RoomMemberDto` — see **Room membership** below) | `RoomMemberChanged` — **not** the client's only source of members; `ApplyRoomState` seeds from `RoomStateDto.Members` because this push can beat the join response |
| `CrcLobbyChanged` | `CrcLobbyChangedDto` | `CrcLobbyChanged` |
| `RpoLobbyChanged` | `RpoLobbyChangedDto` | `RpoLobbyChanged` (every waiting main client, instructors flagged `IsInstructor`, kicked users included) |
| `CrcRoomMembersChanged` | `CrcRoomMembersChangedDto` | `CrcRoomMembersChanged` |
| `WeatherChanged` | `WeatherChangedDto` (`Name`, `WindLayers`, `Precipitation`, `Metars`, `SourceJson`, then `WindGridCycleUtc` and `WindGridForecastHours`: the GFS run and forecast hour of the grid the weather flies on, read from the registered `GriddedWindField`, both null when it names none) | `WeatherChanged` — a load's own broadcast carries that load's weather JSON in `SourceJson` (`RoomEngine` sets `WeatherSourceJson` before broadcasting); the client keys the METAR header's winds-aloft line on it |
| `NexradChanged` | `NexradChangedDto(Image, North, South, West, East)`: `Image` is the NEXRAD composite reflectivity PNG (`byte[]?`, base64 on the wire) and the four bounds are the exact box it covers, in degrees; a null `Image` clears the picture | `NexradChanged` — the client replaces its picture whole (`MainViewModel.OnNexradChanged`) and clears it on leaving the room. Sent to the room group at each NEXRAD refresh for rooms with no weather or live weather (`NexradFeed.IsShownFor`), on a weather load, clear or restore, after a rewind or recording load, and when a scenario load or unload moves the room to another ARTCC, whose picture is then fetched at once unless the one held is younger than the refresh interval; a joiner gets it after the `WeatherChanged` seed, as a clear when nothing applies. Authored preset weather, or no cached picture for the ARTCC, sends a clear |
| `ArrivalGeneratorsChanged` | `ArrivalGeneratorsChangedDto` | `ArrivalGeneratorsChanged` |
| `HeldDeparturesChanged` | `HeldDeparturesChangedDto` (carries `RundownDto`) | `HeldDeparturesChanged` |
| `ActiveRunwaysChanged` | `ActiveRunwaysChangedDto(ByAirport)` — airport → the ends' tokens (`30`, `D28L`, `A28R`) | `ActiveRunwaysChanged` — sent when a live `ARWY` sets or clears an airport's list, and whenever the list differs from the last one sent: each tick beside the timers (a played-back `ARWY`), and at the landing of a scenario load, restart, rewind or recording load. Seeded on join via `RoomStateDto.ActiveRunways` |
| `TimersChanged` | `TimersChangedDto` | `TimersChanged` |
| `BookmarksChanged` | `BookmarksChangedDto` (full shared-bookmark list) | `BookmarksChanged` — also seeded on join via `RoomStateDto.Bookmarks` |
| `LiveTrafficStatusChanged` | `LiveTrafficStatusDto` (feed configured / connected, last-message age, tracks in the room scope) | `LiveTrafficStatusChanged` — also seeded on join via `RoomStateDto.LiveTrafficStatus`; immediate on feed/count change, throttled to 5 s for age churn (`ShadowTrafficSync.BroadcastStatusIfChanged`) |
| `ConflictAlertsChanged` | `ConflictAlertsChangedDto` (full active pair list, STARS CA and ERAM STCA) | `ConflictAlertsChanged` — also seeded on join via `RoomStateDto.ConflictAlerts`. Each `ConflictAlertDto` carries `Kind` (`Stars`/`Eram`, as its number), `Suppressed` and `Acknowledged` (STARS: `CASUP`, and the sim's `IsAcknowledged` from `CAACK`/`CASUP`; false for ERAM), `OwnerFacilityA`, `OwnerFacilityB` (the facility owning each aircraft in the pair's own system: the stored ERAM owner for ERAM, the STARS owner for STARS; null when none) and `ShownFacilities` (ERAM: the owner facilities whose CA settings, `EramRoomSettings.ShowsConflict` facility functions, show the pair; STARS: the distinct STARS facilities owning either aircraft plus each owner's child STARS facilities (`ArtccConfigResolver.StarsViewingFacilities`), sorted ordinal, empty when none owns either, and then no viewer is shown it; empty from an older server), and for ERAM `IntruderCallsign` and `HiddenSectors` (owner facility -> sorted ids of the sectors whose CA display, or for an MCI pair MCI display, hides the pair, from `EramRoomSettings.HiddenSectors`; only facilities with one, empty for STARS and from an older payload). Every STARS pair is sent, suppressed ones included, and each Scope shows it only when its viewer's STARS facility is in `ShownFacilities` (`ScopeStarsConflictGate`; a viewer with no STARS facility is shown every owned pair; an unowned pair is shown to nobody), the LA/CA/MCI list and the ring and CA line alike; an ERAM pair is sent when no `CO` suppressed it and `ShownFacilities` is not empty, and each Scope shows it only when its viewer's ERAM facility is in `ShownFacilities` and its sector is not in that facility's `HiddenSectors` (`ScopeEramConflictGate`; a viewer with no ERAM facility is shown every pair). Signature-guarded in `TickProcessor` on each pair's kind, id, suppressed, acknowledged, intruder, owner, shown facilities and hidden sectors (so a handoff or assume on an open alert re-broadcasts it from the wall-tick owner reconcile, paused rooms included, and so a CA or MCI `DISPLAY` sector entry re-broadcasts, at once even while paused, through `RoomHost.OnEramConflictSettingsChanged`), and re-checked after both the STARS and the ERAM step, so it fires the tick a pair opens, clears or changes state, not every sim-second. A suppressed room (a reconstruction) neither sends nor latches the signature; the rewind, restart or recording-load resync clears the latch and sends the set once, so a paused room's Scope set is current at once. Carries no separation values — the client derives them per frame from live positions |
| `EramCrrGroupsChanged` | `EramCrrGroupsChangedDto(Groups)` (the room's whole ERAM CRR group list, ordered by label; each `EramCrrGroupHubDto(Label, Color, Latitude, Longitude)`, `Color` the `EramCrrColor` member name) | `EramCrrGroupsChanged` — also seeded on join via `RoomStateDto.EramCrrGroups` (a required member after `SessionStartUtc`). Sent beside CRC's `EramCrrGroups` push from the engine's drain (`RoomHost.OnEramCrrGroupsChanged`, `RoomEngine`) when a group is created, replaced, recolored or deleted; an unload with groups sends an empty list; a restart, a rewind and a recording load resend the rebuilt engine's list from `RecordingManager.ResyncEngineStateAsync`. The client keeps it as `MainViewModel.CrrGroups`, replaced whole, and empties it when the scenario is cleared |
| `CoordinationListsChanged` | `CoordinationListsChangedDto(Lists)` (the room's whole set of STARS coordination (RD) lists, unfiltered by position, in the order the scenario holds its channels; each `CoordinationListHubDto(ListId, Title, AutoAcknowledge, SenderTcps, ReceiverTcps, Items)`, `AutoAcknowledge` true when any receiver auto-acknowledges; each item a `CoordinationItemHubDto(Id, Callsign, Status, LineNumber, AircraftType, Beacon, Category, ExitFix, Message, OriginTcp, ExpireElapsedSeconds)` in ascending sequence, Unsent items included) | `CoordinationListsChanged` — also seeded on join via `RoomStateDto.CoordinationLists` (an optional member after `Rundown`; empty with no scenario). Built by `TrainingBroadcastService.BuildCoordinationLists` from the Sim projection `CoordinationListProjection.Build`: `Status` is the `StarsCoordinationStatus` member name; `LineNumber` is the room's STARS line number for the callsign (`TrainingRoom.LineNumbers`, the one CRC shows), null when none is assigned; `AircraftType` is the flight plan's type, `Beacon` the assigned beacon code padded to four digits and `Category` the type's CWT code, all three empty when the engine no longer holds the aircraft; `ExpireElapsedSeconds` is sim-elapsed seconds (not wall clock, unlike CRC's wire), so a paused sim holds the countdown. Sent beside CRC's `StarsCoordination` push from the engine's drain (`RoomHost.OnCoordinationChanged`, `RoomEngine`) and at the end of a scenario load; an unload sends an empty set; a restart, a rewind and a recording load resend the rebuilt engine's set from `RecordingManager.ResyncEngineStateAsync`. A STARS line number assigned or released for an aircraft that sits on a coordination list re-sends the training lists alone (CRC already has the number over `StarsLineNumbers`), in the same tick the CRC pass assigns it (`RoomTickLoopService.PushLineNumberChangesAsync`, right after `BroadcastUpdates`, or the next drain, whichever takes the change first; `StarsLineNumberAssigner.TakeChangedCallsigns`). Not re-sent on a consolidation or `AS` change, since the set is not filtered by position. Nothing is sent while the room's broadcasts are suppressed |
| `AtpaResultsChanged` | `AtpaResultsChangedDto` (full list of `AtpaPairDto(Callsign, LeadCallsign, AllowedSeparationNm, ConeState)`) | `AtpaResultsChanged` — also seeded on join via `RoomStateDto.AtpaResults`. Computed once per room per wall-tick by `AtpaEvaluator` in `RoomTickLoopService.DetectChanges` (cached on `TrainingRoom.AtpaResults`, shared with the CRC pass) and signature-guarded on follower→lead, allowed separation and cone state — the **actual** separation is deliberately not on the wire: the client recomputes it per frame from the two positions, as for CA. `ConeState` is the shared `Yaat.Sim.Data.Vnas.AtpaConeState` enum (same precedent as `StarsDatablockColor`). Every pair is sent regardless of the volume's TCP adaptation; the client shows them all |
| `PositionDisplayChanged` | `PositionDisplayConfigDto(MapGroupMapIds, MapGroupTcpCodes, UnderlyingAirports, TcpCode, ActivePosition, ScratchpadMaxLength, NoStarsDisplay)`; `ScratchpadMaxLength` is the most characters the student facility's STARS scratchpads hold (`ScratchpadRuleEngine.MaxScratchpadLength`: 4 where it allows four-character scratchpads, else 3), 0 from a room restored from an older checkpoint; `NoStarsDisplay` is true for a position with no STARS display (a facility with no STARS configuration, an ERAM sector, or a student position with no TCP): the maps, TCP codes and airports are empty and the config only names the TCP (empty for a student with no TCP) and the active position, and it is false for a STARS facility and from a checkpoint saved before the member existed; `ActivePosition` is a nullable `ActivePositionDto(Callsign, Name, RadioName, Frequency, FacilityId, FacilityName, PositionType, HandoffCode, TrackFacilityId, EramSectorId)`: `TrackFacilityId` is the facility the position's tracks are owned under (the owner's `FacilityId`: NCT for OAK_TWR), the facility the quick list's handoff and pointout rows compare against; `EramSectorId` is the position's ERAM sector id without the `C` (`44`), null for a position without an ERAM configuration; `Frequency` is preformatted MHz (`135.100`), `PositionType` is `Artcc`, `Tracon`, `Atct` or `Other`, `HandoffCode` is the code that names exactly that position to `HO` (`RoomEngine.SelectionCodeFor`) | `PositionDisplayChanged` — sent to the caller after a standalone `AS`, not while replaying, with `ActivePosition` built by `ArtccConfigService.BuildActivePositionDto` for the owner the `AS` selected (a TCP shared by several positions names that one). The same config rides `LoadScenarioResult`, `ScenarioLoadedDto` and `RoomStateDto` as `PositionDisplayConfig`, built for the scenario's student position. `ActivePosition` is null when no position of the owner's callsign resolves in the ARTCC config, and for a room restored from an older checkpoint until the next scenario load; an ERAM student gets `TcpCode` `C{sector}` (`C44`) with a `NoStarsDisplay` config, a student with neither a TCP nor an ERAM sector (a tower without a TCP) gets a `NoStarsDisplay` config with `TcpCode` `""` that carries its `ActivePosition` (`ArtccConfigService.NoStarsDisplayConfig`), and one whose active position does not resolve, or an ARTCC with no config, gets no config at all. Client: `MainViewModel.ActivePosition`, read by the coordination flyouts and the Radar's viewer (`ScopeViewModel.Viewer`), and `MainViewModel.ScratchpadMaxLength`, which the Scratchpad box checks at through `IMenuHost.ScratchpadMaxLength` (0 or less reads as 3) |
| `ScenarioLoaded` | `ScenarioLoadedDto` (its trailing `ArtccId` is the room's label after the load) | `ScenarioLoaded` (+ `StripsConfigChanged`) |
| `ScenarioLoadProgress` | `ScenarioLoadProgressDto(LoadId, Sequence, ScenarioName, IsComplete, Steps)`, each step a `LoadStepDto(Id, Label, State, Detail, Problems)` | Sent to the **caller** of `LoadScenario` / `StartLiveSession` only, with the whole step table at every change (`Sequence` strictly increasing; drop a stale one). The last event has `IsComplete = true` and equals `LoadScenarioResult.Steps`, also after a failure. Step ids, labels, states and texts: **Scenario load progress** below. Client: `MainViewModel.OnScenarioLoadProgress` → `LoadOverlayViewModel` |
| `RoomLoadingChanged` | `string?` — the initials of the member whose load holds the room's load flag; null once it is released | `RoomLoadingChanged` — sent to the **room group** when a `LoadScenario`, `StartLiveSession` or `LoadRecording` takes the load flag, and again with null when the load ends on any path (success, unreadable JSON, exception, room closed). Fire-and-forget; a failed send is logged. Also seeded on join via `RoomStateDto.LoadingBy`. While it is non-null the client disables Load, Start live session, Load recording, Unload, Restart and every rewind and shows `Loading a scenario (by {initials})…` |
| `ScenarioUnloaded` | `ScenarioUnloadedDto(ArtccId)` — the room's label after the unload (the creator's) | `ScenarioUnloaded` (+ `StripsConfigChanged(null)`) |
| `ScenarioRestarted` | `ScenarioRestartedDto(Aircraft, ActiveRunways, SessionStartUtc)` — the room's post-restart manifest (live aircraft + re-queued delayed spawns), the active runways the restart kept and the restarted scenario's new session start (see **Session clock** below); the client also sets its elapsed seconds to 0 | `ScenarioRestarted` — handlers **replace** their aircraft list, never merge, and replace their active runways. The restart tears the world down under `IsBroadcastSuppressed`, so no `AircraftDeleted` is sent for the abandoned run and `AircraftUpdated` only adds or updates; without this payload every aircraft that did not survive stays on the client frozen in place. Group-scoped so every room member re-syncs, not just whoever hit Restart. CRC's equivalent is `RoomEngine.ResyncCrcAfterReload` |
| `ScenarioRewound` | `List<AircraftDto>` — the post-rewind manifest | `ScenarioRewound` — same additive-stream repair as `ScenarioRestarted`, for `RewindTo` / `RewindFromSnapshot`. Sent **`GroupExcept` the caller**: that client applies the identical manifest from `RewindResultDto.Aircraft` instead, so including it would rebuild its list twice. Unlike a restart the client must **keep** its bookmarks — they are timeline-global and `RewindAsync` carries them across the reload |
| `RecordingLoaded` | `RewindResultDto` — the full load result, not just a manifest | `RecordingLoaded` — the third world-replacing reload, and the widest: a recording swaps the scenario *and* enters playback, so scenario identity and tape bounds are needed alongside the aircraft. Clients feed it to the same `ApplyRecordingResult` the loader uses (which applies `SessionSettings`), then fetch `GetTerminalLog` for the recording's tape. `OthersInGroup` — the loader already applied this DTO as its RPC result. Bookmarks arrive separately via `BookmarksChanged`, which `RoomEngine.LoadRecording*Async` fires after seeding them from the archive |
| `AircraftAssignmentsChanged` | `AircraftAssignmentsDto` | `AircraftAssignmentsChanged` — also sent (assignments and members without the leaver) when a member holding assignments leaves, disconnects, is kicked, or loses a join to a kick |
| `SessionSettingsChanged` | `SessionSettingsDto` | `SessionSettingsChanged` — also sent once at the end of every rewind, seek and hybrid replay, and once per playback second in which a tape setting change altered a setting the DTO carries (`SoloRpoCommandsAllowed` and `LiveTrafficFeedTimeUtc` send nothing). Skipped while broadcasts are suppressed; a failed send logs `SessionSettingsChanged could not be sent to room {RoomId}` |
| `KickedFromRoom` | `string` | `KickedFromRoom` |
| `RoomRetired` | `string` reason | `RoomRetired` |
| `ExportRecordingProgress` | `(int, int)` | `ExportRecordingProgress` |
| `RewindStarted` | `(long jumpId, double targetSeconds, string byName, bool isOwn)` — `jumpId` is the room's rising id for this jump, shared by its start and progress; `byName` is the caller's room initials ("Unknown" for a connection outside the room's member list); `isOwn` is true to the caller and false to the rest of the room | `RewindStarted` — sent by `RewindTo` / `RewindFromSnapshot` once the rewind has taken its jump id under the tick gate: `isOwn: true` to the caller, `isOwn: false` to the rest of the room group. Both sends are fire-and-forget, so a start can arrive after its own final `RewindProgress`. `RewindFromSnapshot` reports its replay-to second as the target |
| `RewindProgress` | `(long jumpId, int doneSeconds, int totalSeconds)` | `RewindProgress` — sent to the **room group** by `RewindProgressNotifier` every 30 re-ticked seconds, then once more with `doneSeconds == totalSeconds` when the rewind ends, **always, even when it fails or is refused**: clients take the final one as the jump's end. Fire-and-forget like `ExportRecordingProgress`. The client shows both as a centred overlay and disables the timeline while a jump is in flight |
| `FlightStripsStateChanged` | `FlightStripsStateDto` | `FlightStripsStateChanged` |
| `StripItemsChanged` | `List<StripItemDto>` (each item's `Annotations`: the strip's whole pen ink as vNAS bytes, base64; null when it has none) | `StripItemsChanged` |
| `TdlsItemChanged` / `TdlsItemRemoved` / `TdlsStateChanged` | `TdlsItemDto` / `TdlsItemRemovedDto` / `TdlsStateDto` | matching events |
| `RoomAvailableForCid` | `(string roomId, string? pulledBy)` — `pulledBy` is the pulling instructor's room initials | `RoomAvailableForCid` — sent by `PullRpo` and, to the CID's other connections, after a `PullCrcClient`, with `pulledBy` set; the `CreateRoom` / `JoinRoom` sibling hints send null. The desktop client auto-joins and words its status line from it ("Pulled into {room} by {initials}", else "Joined {room}"). A client built before the second argument registers a one-argument handler, which SignalR no longer matches, so it stops auto-joining until updated; the browser transports (vStrips, vTDLS) still take `Action<string>` and ignore the field |
| `ServerRestarting` | `(DateTime, string, int)` | `ServerRestarting` |
| `ServerRestartReady` | *(none)* | `ServerRestartReady` |
| `ServerRestartComplete` | `List<RestoredRoomInfoDto>` | `ServerRestartComplete` |

- **`SimulationStateChanged` is sent every advancing tick**, not only on discrete state changes. The hosted tick
  loop broadcasts it once per processed wall-second per active (non-paused) room so the client's elapsed clock —
  the timeline label, scrubber position, and the base for the relative +15/−15 skips — stays live. It is also sent
  on the discrete events (pause/unpause, sim-rate change, rewind-complete, end-of-tape). The `double elapsed`
  argument carries `scenario.ElapsedSeconds`.
- **`TerminalBroadcastDto.PilotKind`** (a string; JSON `pilotKind`) tells a pilot's own call from a readback. On a solo pilot transmission's line (`TickProcessor.BroadcastPilotTransmissions`, through `ITrainingBroadcast.BroadcastPilotTerminalEntry`) it is the `PilotTransmissionKind` name: `"Readback"`, `"Proactive"` (a request), `"Report"` or `"SayReadback"`. A line from `TickProcessor.BroadcastPilotReadbacks` carries `"SayReadback"`.

  It is null on every other line, including the RPO `PilotSpeech` line. The terminal `Kind` stays `SayPilot` / `SayReadback` as before, and the client still collapses both to `TerminalEntryKind.Say`; it keeps the value on `TerminalEntry.PilotKind`.

  It is live only: `RecordedTerminalEntry` does not store it, so `GetTerminalLog` and a recording's terminal history return it null.

- **`Frequency`** (JSON `frequency`) is the frequency key a pilot line was spoken on: a position callsign, or `""` for the student's side.

  `PilotTransmissionBroadcastDto.Frequency` (a string) is the queue the transmission was drained from (`PilotTransmission.FrequencyKey`), or the frequency a SAY answer's pilot was tuned to as it answered.

  `TerminalBroadcastDto.Frequency` (`string?`) is set on solo pilot transmissions (garbled ones included) and on SAY-verb answers, voiced or not. It is null on every other line (RPO-mode read-backs, timers, warnings, system lines) and on recorded history; a client reads null as the student's side.

  In a solo session the client voices and cues only the student's frequency (null, `""` or the scenario's student position callsign; with no student position known, only null and `""`), while the terminal shows every line.

- **A solo pilot line's `Message` is per viewer.** A transmission with an RPO form (`PilotTransmission.RpoText`, from `PilotSpeechText.RpoTerminal`: `follow N2468K` against `follow the traffic`) reaches each hub connection of the room separately through `TrainingBroadcastService.BroadcastPilotTerminalEntry`: the student's connection (`RoomEngine.IsStudentConnection`) gets the pilot form, every other connection the RPO form, and while the room can tell no student (no open CRC session at the student position) the whole room gets the pilot form. A line with one form goes to the room group once. The DTO is unchanged; the recorded terminal log, `GetTerminalLog` and the voiced `PilotTransmissionBroadcast` carry the pilot form, except for a garbled line.

  **A garbled call** (`PilotTransmission.IsGarbled`) has `Message` `(blocked)` for the student and `{RPO form, else pilot form} (garbled)` for every other connection, by the same routing, so with no identifiable student everyone gets `(blocked)`. It is `Voiced` false with no `PilotTransmissionBroadcast`. The recorded terminal log and `GetTerminalLog` carry the `(garbled)` form (`PilotTerminalLine.RecordedMessage`).

- **`TerminalBroadcastDto.Voiced`** (a bool, after `PilotKind`; JSON `voiced`) is true only for a line the server also voices with `PilotTransmissionBroadcast`: a solo SAY answer through the tick and a pilot transmission (`TickProcessor.BroadcastPilotTransmissions`). The `BroadcastPilotReadbacks` lines (RPO readbacks) and a directly sent SAY are false. The client's SAY sound cue stays silent only when the pilot voice speaks, its volume is above 0 and the line is `Voiced`. Live only, like `PilotKind`: `GetTerminalLog` returns it false. `ITrainingBroadcast.BroadcastPilotTerminalEntry` takes a `PilotTerminalLine` record (`Kind`, `Callsign`, `Message`, `PilotKind`, `Voiced`, `RpoMessage`, and the `Garbled` property).

## Scenario load progress

`LoadScenario` and `StartLiveSession` report their steps to the caller alone. The hub captures `Clients.Caller` before its first await and hands `ScenarioLoadReporter` (yaat-server `Simulation/ScenarioLoadReporter.cs`) a sink that sends `ScenarioLoadProgress` fire-and-forget: a failed send (the loader disconnected) is logged and never fails the load. Every event carries the **whole** step table, so a lost or reordered event cannot desync the client:

- `ScenarioLoadProgressDto(LoadId, Sequence, ScenarioName, IsComplete, Steps)`: `LoadId` is a new `Guid` ("N" format) per load; `Sequence` goes up by one at every change of the table, item counts included; `ScenarioName` is empty until the `read` step finishes.
- `LoadStepDto(Id, Label, State, Detail, Problems)`: `State` is one of `pending`, `running`, `done`, `warning` (finished, and something it needed is missing: the load went on without it, `Problems` says what), `failed` (the load stopped here) or `notNeeded` (nothing to do).
- A finished step is never reopened. Once a step fails or the load ends, the table is complete: one last event with `IsComplete = true` goes out and nothing follows it. `LoadScenarioResult.Steps` is that same table, so the RPC result alone is enough to render the finished overlay. An unexpected exception fails the step the load had reached (the running one, else the next pending one) with `The load failed: {message}.`, then completes the table.
- A load refused before it started (not in a room, the load flag held elsewhere) sends no events and returns an empty `Steps`. A recording load, and the paths no client watches (`RoomEngine.LoadScenarioAsync` / `LoadScenarioSeededAsync` / `StartLiveSessionAsync`, restore, rewind), report to `ScenarioLoadReporter.None()`, which sends nothing; the unwatched scenario loads still return their table in `Steps`.

  On the server `LoadScenarioResult.Steps` and `RoomStateDto.LoadingBy` are positional members; the client declares them as `init` properties (`LoadScenarioResultDto.Steps` defaults to empty, `RoomStateDto.LoadingBy` to null).

  `LoadScenarioResult` carries the room's active runways as loaded (`ActiveRunways`) and the questions the loader's client is asked at load as `SessionSetup` (`SessionSetupPromptDto?`, a required member on the server and the client; null when nothing is asked, and on a failed load). The prompt has two sections, each null when it does not apply or is already settled.

  `SessionSetupPromptDto.ActiveRunways` (`ActiveRunwaysSetupDto(Prefill, Assigned)`) is non-null only in an RPO room whose scenario has no sidecar naming runways, no carried answer and time-0 `ARWY` triggers that do not cover the primary airport and every offered airport: `Prefill` is the implied guess that pre-fills the mentor's prompt, by airport, with each airport a time-0 `ARWY` trigger sets showing the trigger's runways instead.

  `Assigned` (airport → `RunwayUseCountsDto(Departures, Arrivals, GeneratorArrivalRunways)`, from `ScenarioRunwayUse.CountAssigned`) says what the scenario already decides about runways: how many of its loaded aircraft (immediate and delayed) already have a runway, once each at that runway's airport, as departures when they start on the ground and arrivals when airborne. An aircraft's runway is its spawn runway, else its expected approach, else its first runway-bearing preset command, read without dispatching. At the primary airport it also lists the runway designators the scenario's arrival generators feed.

  An airport with neither is absent. `RoomStateDto.ActiveRunways` is a required member on the server and on the client.

  `SessionSetupPromptDto.WorkedPositions` (`WorkedPositionsSetupDto(Own, Prefill, Choices)`, every value a level code) is non-null only in a solo room whose student position has a type above delivery and whose lowest position worked is not settled (no carried answer and no valid sidecar `studentLowestPosition`).

  `Own` is the student's own level, `Prefill` the scenario's current lowest level else `Own`, `Choices` the levels from `Own` down to `DEL`, highest first. `SetSoloTrainingMode` returns the same prompt shape, with only this section, when solo training is switched on mid-session.

  `ToweredAirports` (airport ids as the ARTCC configs spell them, ordinal-sorted) is the room's towered set: the airports with a tower facility (`Atct`, `AtctTracon`, `AtctRapcon`) in the scenario's own, its roster's or a geographic neighbour's ARTCC config; any other airport is untowered. It is a required, non-null member of `LoadScenarioResult`, `RoomStateDto`, `ScenarioLoadedDto` and `RewindResultDto` (a rewind's or recording load's result and the `RecordingLoaded` broadcast) on the server and the client, empty on a failed load or with no scenario; it lands in `MainViewModel.RoomToweredAirports` (cleared when the room is left). Airport ids match in either spelling (`OAK`/`KOAK`) and, outside the CONUS, through the navigation data's FAA/ICAO index (`ANC`/`PANC`).

  Every other payload that replaces a client's scenario carries the room's list too, as a required member on both sides: `ScenarioLoadedDto.ActiveRunways` (the other members' copy of a load), `RewindResultDto.ActiveRunways` (a rewind's or recording load's result and the `RecordingLoaded` broadcast; empty on a failure) and `ScenarioRestartedDto.ActiveRunways`. A client replaces its copy with each.

  A restart keeps the list in use when it was asked for, whatever set it, and never prompts; only the loader's `LoadScenarioResult` can ask.

The steps, in display order, with their text verbatim (`{…}` is filled in; `ScenarioLoadSteps` holds every string):

| Id | Label | `Detail` while running | `Detail` when finished |
|---|---|---|---|
| `read` | Read scenario | | `{scenario name}` |
| `artcc` | ARTCC configuration | `{done} of {total}: {ids still running}` | `{ids, comma-separated}`; `notNeeded` when the scenario names no ARTCC |
| `layouts` | Airport layouts | `{done} of {total}: {ids still running}` | `{airports with a layout} of {total} airports`, then `; no map: {ids}` for mapless airports that raise no warning; `notNeeded` when the scenario names no airport |
| `aircraft` | Build aircraft | | `{n} aircraft: {immediate} now, {delayed} delayed, {deferred} not placed`; a live session's is `notNeeded` with `A live session has no scripted aircraft` |
| `populate` | Set up the room | `Waiting for the room`, then `Replacing the current scenario` | the student position's callsign, or none |
| `weather` | Re-apply weather | | `{weather name}`; `notNeeded` with `No weather loaded` |
| `live` (live session only) | Start live traffic | | |

`Problems` texts:

- `read`, failed: `The scenario JSON could not be read: {parser message}. The room keeps its current scenario.` Nothing is fetched and the room is untouched.
- `artcc`, warning (a live session's step **fails** instead when the requested ARTCC's config is missing): `{ID}: not found on vNAS (HTTP 404). Positions in {ID} will not resolve.` · `{ID}: vNAS unreachable and nothing cached. Positions in {ID} will not resolve.` · `{ID}: vNAS unreachable; using the copy cached {yyyy-MM-dd HH:mm}Z.`

  The step can also read `{ID}: no longer on vNAS (HTTP 404); using the copy cached {yyyy-MM-dd HH:mm}Z.` · `{ID}: the configuration could not be read ({cause}). Positions in {ID} will not resolve.` · `{ID}: no ERAM letter for neighbouring center {NBR}; a handoff to {NBR} answers SECTOR NOT ADAPTED.` A stale copy with no timestamp reads `using the copy cached at an unknown time.`
- `layouts`, warning: at any airport, `{APT}: vNAS unreachable; using the copy cached {yyyy-MM-dd HH:mm}Z.` · `{APT}: no longer on vNAS (HTTP 404); using the copy cached {yyyy-MM-dd HH:mm}Z.` · `{APT}: the ground map could not be read ({cause}).`

  At a map-required airport only (`ScenarioResourceManifest.MapRequiredAirportIds`: the primary airport and each `Parking` or ground-spawn airport), `{APT}: no ground map on vNAS. Aircraft at {APT} cannot taxi or park.` · `{APT}: vNAS unreachable and nothing cached.` Any other airport with no map joins the `no map:` detail and keeps the step green.
- `aircraft`, warning: each of the loader's `ScenarioLoadResult.Warnings` verbatim (for example `N123AB: No ground layout for SQL`).
- `populate`, warning: `ATC position {id} not found in {artcc}; it won't appear in the controllers list` · `Student position {id} not found in {artcc}; strips, beacon banks and the STARS display settings are not set up.` · `Arrival generator {id} skipped: {reason}`, the reason one of `no primaryAirportId`, `no runway specified`, `runway {rwy} not found at {apt}`. These and the `aircraft` warnings are also the result's `Warnings` and reach the terminal as `Warning` lines.
- `populate`, failed: `The room could not be set up: {message}. The previous scenario was already unloaded; load again.` · `The room was closed while the scenario loaded.` (the room was retired or force-closed during the fetches; it is not repopulated).
- `weather`, warning: `The room's weather could not be re-applied: {message}` (`the weather load gave no reason` when there is no message).
- `live`, failed: `Live traffic is not enabled on this server` · `Position {id} not found in {artcc}` · `Unknown airport {id}` · the enable, filter and seek failures (`Live traffic could not be enabled`, `Bad live-traffic filter`, `The feed cannot start there` when the call gives no message).

Each finished step logs `Scenario load {LoadId} step {Id}: {State} in {ms} ms` on the server. The client's overlay closes itself when the table is complete and every step is `done` or `notNeeded`; a `warning` or `failed` step keeps it open until the user closes it ([client-mainviewmodel.md](client-mainviewmodel.md)).

## Client-version gate (off-hub, before connecting)

`GET /api/client-requirements` → `ClientRequirementsDto(MinimumClientVersion, RecommendedClientVersion)`.
Served by `ClientRequirementsHandler` from `Yaat:ClientVersions` in yaat-server's `appsettings.json`, and
registered ahead of the `/api/{**path}` catch-all so it isn't swallowed by the CRC stub.

It is **unauthenticated and deliberately not a hub method**. The clients this exists to warn are the ones a
hub payload would break, so the answer must be reachable before the SignalR handshake and before VATSIM
sign-in. `ClientRequirementsDto` is **append-only on both sides** for the same reason: a client that cannot
deserialize this response has no way to learn why it was refused.

`ClientVersionGate.EvaluateAsync` (client, `Yaat.Client.Core`) runs it at the top of `AttemptConnectAsync`:

- below `MinimumClientVersion` → connection refused with an explicit "update, then reconnect" message
- below `RecommendedClientVersion` → connects, sets `MainViewModel.ServerUpdateNotice` (dismissible banner)
- otherwise → no-op

Comparison is `Yaat.Sim.ClientVersions`: numeric `major.minor.patch` only, prerelease/metadata suffix
ignored. Every failure path **fails open** — unreachable server, malformed body, unparseable version, or a
server predating the endpoint (whose catch-all returns `[]`) all yield "no objection". A false block leaves
a user with no way forward. The gate is one-way: it refuses clients that are too old, never a server older than the client. An older server accepts the connection, and only a method whose parameter list changed fails, with the logged Warning described in [Changing a hub method's parameters](#changing-a-hub-methods-parameters).

## Changing a hub method's parameters

A hub method's arguments are **positional**, and SignalR's JSON protocol checks their count and types against the server's method before the hub runs. A call that does not match (a client sending 3 arguments to a 2-parameter method, or the reverse) never reaches the hub: the client gets a `HubException` with the bare text `Failed to invoke '<Method>' due to an error on the server.`, and every other call on the connection keeps working. Adding or removing a parameter therefore breaks each client/server pair that straddles the change, so the client and the server must be built from the same version. The release client auto-updates and a source-built server is whatever was last pulled, so a stale source build is the usual case.

yaat-server logs the refusal as a Warning from `BindingFailureLoggingHubProtocol` (target and invocation id, never the arguments); the framework itself logs it only at Debug, under a category the shipped settings cap at Warning ([logging.md](logging.md#hub-calls-rejected-before-the-hub-runs)). A Development server also sends SignalR's detailed error, e.g. `Invocation provides 3 argument(s) but target expects 2.`, to the client.

Bumping the gate is release work, not day-to-day work: `Recommended` moves every release, `Minimum` only when a cycle breaks older clients. See `.claude/skills/prepare-release/SKILL.md` step 2.6.

## Room membership

`RoomMemberDto(Cid, Initials, ArtccId, Kind, JoinedAtUtc, ConnectionId)` is the single member shape across three
surfaces: `RoomStateDto.Members` (the join seed), `RoomMemberChangedDto.Members` (the push), and
`TrainingRoomInfoDto.Members` (the room list **and** `GET /admin/status`). All three are built by
`TrainingRoomManager.BuildMemberDtos` so occupancy never disagrees between them.

**The two repos declare this record separately, on purpose.** Hoisting it into `Yaat.Sim` to
de-duplicate would drag wire-serialization concerns into the simulation library, break the pattern every
other training DTO follows, and has nowhere to put the client copy's display-only members (`KindLabel`,
`JoinedAtText`) — which the server has no business carrying. A cross-repo reflection test is no better:
`Yaat.Client.Core` pulls Avalonia Desktop, DataGrid, Fonts, and Velopack, so referencing it would put a
desktop UI stack in the server's test build.

What the duplication actually risks is silent drift — the repos never meet at compile time, so a field
renamed or retyped on one side costs nothing at build and simply fails to bind at runtime. Both repos
therefore carry an identical `RoomMembershipWireShapeTests` that pins the constructor signature of
`RoomMemberDto` and `TrainingRoomInfoDto` as a literal string. Changing either DTO fails both suites; the
fix is to update the signature **and** the sibling repo, never to edit one expectation until it goes green.

**A member is a connection, not a person.** vStrips and vTDLS join over this same hub with
`ClientKind.VStrips` / `ClientKind.VTdls`, so one controller running the desktop client plus a strips tab is
**two** members sharing a CID and initials. `ConnectionId` is what distinguishes them; `Kind` is what makes a
count interpretable. Any surface that renders a member count without the kind will report a forgotten browser
tab as an occupied room — that was the pre-provenance behavior, and it made `/admin/status` unusable for
deciding whether a deploy would interrupt anyone. Its `occupiedRoomCount` leaves out a paused room held by tabs alone, which the deploy wait ignores.

**`Kind` `towercab` is a viewer on the CRC hub, not a training-hub connection.** Tower Cab 3D (a negotiated joiner attached to the room through a `room:<roomId>` CRC session, or through a joined CRC session) is listed with `Kind = ClientKind.TowerCab`, its user's CID and initials (the CID when the user has no member of their own), the room's ARTCC, and `ConnectionId` = its CRC client id; the DTO signature is unchanged. It is never counted toward attendance or `OpenPositions`, never assignable, never persisted (it reattaches on its own after a planned restart), and does not make its CID a member of the room. Its Kick button sends `KickMember` the row's CID, as every row's does: the kick removes the whole CID from the room (this viewer with it) and bans it.

Two consequences worth knowing before touching this area:

- **The join-time `RoomMemberChanged` push is unreliable for the joiner.** The server broadcasts it to the room
  group from inside `JoinRoom`, and the caller is already in that group, so it can arrive before the client has
  applied the `RoomStateDto` result and assigned `ActiveRoomId` — where `OnRoomMemberChanged`'s room guard drops
  it. `MainViewModel.ApplyRoomState` therefore seeds `RoomMembers` from `RoomStateDto.Members` directly. Do not
  make the panel depend on the push alone.
- **Strips/vTDLS-only rooms auto-pause, then retire.** `ScenarioLifecycleService.PauseIfUnattended` pauses a room once no
  member has `ClientKind.Main` and no CRC client is bound (`CrcClientManager.GetClientsForRoom`). It runs from
  `HandleClientLeft` and from the CRC disconnect path in `CrcWebSocketHandler`, and never auto-resumes. Such a room
  counts as idle (`TrainingRoom.IsIdleForCleanup`), so the abandoned-room countdown starts when the last YAAT or CRC
  client leaves; a strips/vTDLS join does not cancel it, a YAAT join or a CRC bind does. At 5 minutes the room is
  retired and its tabs get `RoomRetired` `Session retired: no YAAT or CRC client was connected for 5 minutes.`
  `GET /admin/status` adds `occupiedRoomCount`: the rooms minus the paused tabs-only ones.

## Three JSON source-gen contexts and the WASM failure mode

SignalR's `JsonHubProtocol` calls `JsonSerializer.Serialize<object>(...)` on every argument and payload. Under a default
.NET 10 **WASM** publish, reflection-based metadata is disabled to keep the bundle slim, so any type without compile-time
metadata throws `JsonSerializerIsReflectionDisabled` **at first use, with no compile error**. The desktop client falls
through to reflection and works fine — so a forgotten registration is invisible until someone runs the browser client.

`HubJsonContractTests` (`tests/Yaat.Client.Tests`) closes part of that gap: it reflects over every public `Task<T>` method on `ServerConnection` (each one an `InvokeAsync<T>` wrapper) and fails the build when a Core-owned return type is missing from `YaatHubJsonContext`.

It covers **Core return types only** — broadcast (`.On<T>`) payloads, method arguments, and the Strips/Tdls contexts aren't reflectable from the method surface and stay unguarded, apart from the `ScenarioLoadProgress` payload: named facts pin `ScenarioLoadProgressDto` and `LoadStepDto` in the context and deserialize the server's load shapes (`Steps`, `LoadingBy`) into the client records.

The fix is a `[JsonSerializable]` registration in one of **three** source-generated contexts, inserted at the head of the
resolver chain in the `AddJsonProtocol` callback inside `ServerConnection.ConnectAsync`,
at chain positions **0 / 1 / 2**:

| Position | Context | Assembly | Owns |
|---|---|---|---|
| 0 | `YaatHubJsonContext` | `Yaat.Client.Core` | room state, aircraft, scenario, weather, CRC, session-settings, reports (`YaatHubJsonContext.cs`) |
| 1 | `YaatStripsHubJsonContext` | `Yaat.Client.Strips` | `FlightStripsStateDto`, `StripItemDto`, `FlightStripsConfigDto`, `AccessibleFacilityDto`, `CommandResultDto`, `byte[]` (the `SendStripInk` argument) (`YaatStripsHubJsonContext.cs`) |
| 2 | `YaatTdlsHubJsonContext` | `Yaat.Client.Tdls` | `TdlsItemDto`, `TdlsStateDto`, `TdlsConfigDto`, … (`YaatTdlsHubJsonContext.cs`) |

The three contexts own **disjoint** DTO sets, split by assembly so the WASM client can ship the Strips/Tdls views
without taking a runtime dependency on Core. `IJsonTypeInfoResolver` chains are consulted per type, so each registration
is self-contained; the chain falls through to the default reflection resolver afterward, which is what keeps the desktop
client working and covers the few primitives source-gen still passes through. Because Strips/Tdls payloads cross the
**same** `/hubs/training` connection, the real contract surface is larger than the Core context's `[JsonSerializable]`
list suggests — `CommandResultDto`, for instance, is registered in the Strips context, not Core. Those payloads are
documented in [flight-strips.md](flight-strips.md) and [vtdls.md](vtdls.md).

## Delta vs full envelope — `AircraftUpdated` is overloaded

`AircraftUpdated` is **not** a "one aircraft spawned" event. New aircraft are announced via `AircraftSpawned`, but
`AircraftUpdated` carries two other kinds of traffic:

1. **Per-tick deltas** — `TrainingBroadcastService.BroadcastTrainingUpdates` sends `AircraftUpdated` for a callsign
   **only when** the tick's change flags include `DtoChangeFlags.TrainingDto` (`TrainingBroadcastService.cs:184`). Those
   flags come from `AircraftChangeTracker.DetectChanges`, which diffs the current state against the last-broadcast
   `TrainingDtoFingerprint` (`AircraftChangeTracker.cs:340`).
2. **Delayed-spawn countdowns** — every delayed-queue entry is broadcast on `AircraftUpdated` **unconditionally every
   tick** (its `Delayed (Ns)` status changes each second), bypassing the delta gate
   (`TrainingBroadcastService.cs:191`-`196`).

**Full state** (the seed a joining/reconnecting client gets) is carried separately: `RoomStateDto.AllAircraft`,
`ScenarioLoadedDto.AllAircraft`, `LoadScenarioResult.AllAircraft`, and `RewindResultDto.Aircraft` all carry the complete
manifest, built by `DtoConverter.ToTrainingDto` for every aircraft regardless of fingerprint.

The same three scenario-activation DTOs — `RoomStateDto`, `ScenarioLoadedDto`, `LoadScenarioResult` — also carry the
generator editor's sources: `AircraftGenerators`, `VfrArrivalGenerators`, `OverflightGenerators` and `Positions`
(`ScenarioPositionDto`, from `ScenarioLifecycleService.BuildPositionDtos`). All three read the **live**
`SimScenarioState` generator lists, so a set replaced through `LoadArrivalGenerators` is what a later joiner receives,
not the scenario's authored set. On `RoomStateDto` the four are required members (empty lists with no scenario);
`ArrivalGeneratorsChanged` is the live push and carries the generators only, since positions are fixed for a scenario.
`RoomStateDto.ArtccId` is the room's label, set in `BuildRoomState` by the rule `TrainingRoomInfoDto.ArtccId` uses (`TrainingRoomManager.ListingArtccOf`: the loaded scenario's ARTCC, else the creator's), never null from the server; the client titles the joined room with it, not with `CreatorArtccId`.
The label changes when a scenario loads or unloads, so the payloads that change it carry the new one and the client rebuilds the title `({label}) {initials}'s Room` from it, keeping the creator's initials from `RoomStateDto`: `LoadScenarioResult.ArtccId` (set after the commit, for `LoadScenario` and `StartLiveSession`), `ScenarioLoadedDto.ArtccId`, `RewindResultDto.ArtccId` (the room label, not the scenario's, in a recording load's result and `RecordingLoaded` broadcast), `ScenarioUnloadedDto.ArtccId` and `UnloadScenarioResultDto.ArtccId` (set only when the solo unload ran). The new members are optional trailing ones (default null); a null or blank label leaves the title unchanged. The browser strips transport binds `ScenarioUnloaded` as the empty `BrowserScenarioUnloadedDto`.
`JoinRoom` builds its `RoomStateDto` under the room's tick gate (`room.GuardAsync`): `BuildRoomState` enumerates live
room collections (the generator lists, the manifest, timers, bookmarks) that a tick or a concurrent hub mutation
rewrites in place.

**Session clock.** `LoadScenarioResult`, `ScenarioLoadedDto`, `RoomStateDto`, `RewindResultDto` and `ScenarioRestartedDto` each carry `SessionStartUtc` (`SimScenarioState.SessionStartUtc` as an ISO UTC instant, Kind Utc; a required member on both sides, null with no scenario and on a failure). A load and a join carry the scenario's start, a restart its freshly drawn start (the elapsed time goes back to 0), a rewind the unchanged start, and a recording load the manifest's resolved start (`RecordingManifest.ResolveSessionStartUtc`). The server marks the instant Kind Utc through `TrainingHub.AsUtc`, since a recording's start may lack the kind. The client keeps it as `MainViewModel.SessionStartUtc` and derives `MainViewModel.SessionNowUtc` (start plus `ScenarioElapsedSeconds`, null with no scenario), so session time stops while paused and runs at the sim rate; the ERAM `LC`/`LD`/`LE` commands measure from the same clock on the server. The Radar's SSA shows the real-world clock instead.

This split is the source of the most common wire bug — see the checklist below.

## Session-settings fan-out

The session-settings fields are duplicated across **four** DTOs and must move in lockstep: `LoadScenarioResult`, `RoomStateDto`, `ScenarioLoadedDto` and `SessionSettingsDto` (all in yaat-server `Dtos/TrainingDtos.cs`) — with the same set on the client side. `RewindResultDto.SessionSettings` is a fifth carrier of the same `SessionSettingsDto` (a recording load's result; null on a rewind's).

The fields: `AutoDeleteOverride`, `EffectiveAutoDeleteMode`, `DepartureAutoDeleteDistanceNm`, `AutoAcceptDelaySeconds`, `AutoClearedToLand`, `AutoCrossRunwayMode` (the `Yaat.Sim.Data.Airport.AutoCrossRunwayMode` enum: Off / All / InactiveOnly), `AutoPullUpToParallel`, `AutoGoArounds` (the `AutoGoAroundReasons` flags as a number, replacing the old `AutoGoAroundOnOccupiedRunway` bool), `RunScenarioStripMoves`, `AutoRejectTakeoffOnOccupiedRunway`, `AutoArrivalSpacingOnOccupiedRunway`, `ValidateDctFixes`, `SoloTrainingMode`. With a scenario loaded every path sends the scenario's own `AutoDeleteOverride`, null included; the room copy's is sent only with no scenario loaded.

The rest are `SoloParkingInitialCallupRatePercent`, `SoloArrivalGeneratorRatePercent`, `SoloGoAroundProbabilityPercent`, `HasSoloParkingInitialCallupSource`, `HasSoloArrivalGeneratorSource`, `RpoShowPilotSpeech`, `CommandRunDelayMinSeconds`, `CommandRunDelayMaxSeconds`, `LiveTrafficEnabled`, `LiveTrafficCeilingFt`, `LiveTrafficFilter`, the two level codes, and `PilotsSayWhenToDescend` (last; a client reads it as off from a server that does not send it).

`PilotsSayWhenToDescend` is also the last field of `LoadScenarioResult`, `RoomStateDto` and `ScenarioLoadedDto`.

The level codes are `StudentLowestWorkedLevel` (the lowest position type the solo student works; null when unset or with no scenario) and `StudentOwnLevel` (the level of the student's own position; null with no typed student position).

`StudentPositionCallsign` is not a session setting; it is a nullable `string?` on `LoadScenarioResult`, `RoomStateDto`, `ScenarioLoadedDto` and `RewindResultDto` (a recording load; null on a rewind's result): the scenario's student position's callsign as CRC knows it (`SJC_APP`), which keys the client's saved Radar view, favourite video maps and METAR stars (`RadarSettingsKey`; a scenario with none is keyed by its own id when file-safe); never the acting position, null when the scenario has no student position.

Both level fields are nullable `string?` level codes (`DEL`, `GND`, `TWR`, `APP`, `CTR`) with a null default, read from the active scenario (`StudentLowestWorkedSeeding.WireLevel` / `WireOwnLevel`), so the `FromRoomCopy` path with no scenario sends null; they are not in `RoomSessionSettings` (the level is a per-scenario answer, carried in `ScenarioAnswers`).

The four DTOs feed three different paths — initial join (`RoomStateDto`), scenario load (`LoadScenarioResult` / `ScenarioLoadedDto`), and live update (`SessionSettingsDto`). Add a setting to fewer than all four and it silently drops on whichever path you missed.

There is a further place a room-level session setting has to be listed: `RoomSessionSettings`
(`yaat-server: …/Simulation/RoomSessionSettings.cs`), the room-level copy that survives a scenario restart or rewind.
The hub DTOs above all read the active `SimScenarioState` and fall back to that room copy when no scenario is loaded.
Miss it and the setting reverts to its default the next time a controller restarts the scenario, while the client's
Session settings panel goes on showing the old value — see
[scenario-loading-and-generation.md](scenario-loading-and-generation.md#session-settings-belong-to-the-room-not-the-scenario-object).

## Streaming methods don't use `InvokeAsync`

`ExportRecording` and `LoadRecording` move large payloads as chunked `IAsyncEnumerable<byte[]>` (16 KB chunks; see
`ServerConnection.ChunkBytes`) via `StreamAsync` / a streamed parameter, not `InvokeAsync<T>`.
Export progress rides a **separate** broadcast side-channel, `ExportRecordingProgress` (a server→client `(int, int)`
event), not the stream itself. Copying the `InvokeAsync<T>` wrapper pattern for a large recording payload will fail.

## Checklist: adding an `AircraftUpdated` field

This is the canonical version of the add-a-field flow. [server-rooms-and-hub.md](server-rooms-and-hub.md) links here
rather than restating it.

1. **Add to `AircraftStateDto`** (`../yaat-server/.../Dtos/TrainingDtos.cs`) — a `required` init property (a missing initializer member then fails the build in `DtoConverter.ToTrainingDto`).
2. **Add to `AircraftDto`** (`src/Yaat.Client.Core/Services/ServerConnection.cs`) — an init property with its default as the initializer (never `required`, so a payload missing the member still deserializes); **same JSON property name** and a
   JSON-compatible type. Order need not match the server.
3. **Set it in `ToTrainingDto`'s object initializer** (`../yaat-server/.../Simulation/DtoConverter.cs`) so the value is
   actually written onto the wire DTO.
4. **Add it to `TrainingDtoFingerprint`** and capture it in `CaptureTrainingDto`
   (`../yaat-server/.../Simulation/AircraftChangeTracker.cs`). **Skip this step and the field round-trips on
   initial join — because the full manifest carries it — but never updates live**, because `DetectChanges` only sets
   `DtoChangeFlags.TrainingDto` when a *fingerprinted* field changes. This is the field-round-trips-but-never-updates
   bug. (If the field is a non-`AircraftDto` topic — STARS/ASDE-X/ERAM/Tower-Cab — it belongs in a *different*
   fingerprint struct; see the struct list in [server-rooms-and-hub.md](server-rooms-and-hub.md).)
5. **Consume it client-side** wherever the `AircraftUpdated`/spawn/manifest handlers land it (typically a sub-VM or the
   radar/aircraft-list projection).
6. **Register the type for source-gen** if you introduced a *new* DTO (not just a field on an existing one): add a
   `[JsonSerializable]` entry to the matching context (Core / Strips / Tdls) or the WASM client throws
   `JsonSerializerIsReflectionDisabled` at runtime.
7. **Docs** — update `COMMANDS.md` / the owning subsystem doc's File map (and a task row in the owning `docs/architecture/<area>.md` for a new kind of change) per `.claude/rules/commands.md` and CLAUDE.md if the field is user-visible.

**Documented exception to step 4 — `AsdexFix`.** The `AsdexFix` field (the ASDE-style ground view / aircraft list
fix, resolved server-side by `DtoConverter.ResolveGroundFix` from the airport's ASDE-X/SAID config) is deliberately
**not** in `TrainingDtoFingerprint`. It is a pure function of `Destination`, `Route`, and `Scratchpad1` (all already
fingerprinted) plus the room's pinned ARTCC config and `AircraftState.AirportId` (both static for an aircraft's lifetime), so any
runtime change to the resolved fix is already driven by a fingerprinted input and rebroadcasts correctly. Adding it
would force the pinned `ArtccConfigRoot` into `CaptureTrainingDto` for zero behavioral gain. This is safe
*only* because the derived field's dynamic inputs are themselves fingerprinted — the general rule (step 4) still holds
for any field whose inputs are not.

**Same exception — `AutoScratchpad1`.** The STARS destination fallback (`DtoConverter.ResolveAutoScratchpad1FromConfig`,
over the pinned `ArtccConfigRoot` → `AutoScratchpadResolver`) follows the identical pattern and is likewise absent from `TrainingDtoFingerprint`. Its
dynamic inputs are `Scratchpad1`, `WasScratchpad1Cleared`, `Departure`, and `Destination`; the STARS facility config and
the student area's `ShowDestination*` adaptation are fixed for the room's lifetime. `Departure`/`Destination`/
`Scratchpad1` were already fingerprinted — **`WasScratchpad1Cleared` was added to `TrainingDtoFingerprint` specifically
to complete that input set**, because clearing SP1 suppresses the fallback and would otherwise not rebroadcast. If you
extend the resolver to depend on a new input, fingerprint that input too.

**Coverage facts that look like gaps but are not.**

- `GroundSpeed` is a computed property (airborne: a function of IAS, wind, altitude, and heading; on the ground: IAS) and is
  fingerprinted, so `IndicatedAirspeed`, `Mach`, `WindDirection`, and `WindSpeed` co-vary with it — none needs its own field.
- `Situation` (`Yaat.Sim.Situation.AircraftSituation`, a number on the wire, `Unknown = 0`, members append-only) is the stored `AircraftSituationState.Current`: the aircraft's situation for the context-menu quick commands, from its phase type (a 360/270 or S-turns takes the phase it resumes), live-traffic flag, flight rules and inbound predicates.

  It is written once a second by the Sim's `Situation` spine step (`SituationClassifier.Classify(ac, simTime, previous)`, with hysteresis at the distance and track edges), and also at a load, a spawn and after an accepted aircraft command (`SimulationEngine.EvaluateBetweenTicks`), so a paused room's menus are current. It is `Unknown` until the first of these.

  Several of its inputs (track against the destination bearing, distance) are not fingerprinted, so the situation itself is (`TrainingDtoFingerprint.Situation`): a change of situation alone rebroadcasts the aircraft. The client carries it as `AircraftModel.Situation`.
- `SituationFlags` (`[Flags] Yaat.Sim.Situation.SituationFlags`, a number on the wire, `None = 0`, members append-only) is the stored `AircraftSituationState.Flags`, computed with `Situation`, at the same times, by `SituationFlagCalculator` (`None` until the first).

  Its members are `HoldShortIsDepartureRunway` = 2, `InsideFinalApproachFix` = 4, `RolloutDecelerating` = 8, `HasReportedFieldInSight` = 16, `HasReportedTrafficInSight` = 32, `HasTakeoffClearance` = 64, `PastV1` = 128 and `ApproachClearedForDescent` = 256, `ExpectedApproachAdvised` = 512, `EstablishedOnExpectedFinal` = 1024, `ApproachClearancePending` = 2048, `TakesTakeoffClearance` = 4096 and `TakesLineUp` = 8192; bit 1 is unused.

  `HasTakeoffClearance` means cleared for takeoff; a line-up-and-wait clearance does not count. `HasReportedTrafficInSight` is set for an aircraft of any flight rule, `HasReportedFieldInSight` for an IFR aircraft only.

  `PastV1` means on the takeoff, airborne or rolling at or above V1, the test `RejectedTakeoff.IsAtOrPastV1` shares with the takeoff-cancel handler. `ApproachClearedForDescent` means an approach clearance with descent on it, not a JFAC/JLOC lateral intercept, and not since ended by a go-around, the missed approach or the hold at its missed-approach fix.

  `ExpectedApproachAdvised` means the aircraft was given an EAPP, `EstablishedOnExpectedFinal` that it is established on the final course of its expected approach by geometry alone (`ExpectedFinalGeometry`, no clearance needed), and `ApproachClearancePending` that a deferred approach clearance is waiting to take effect; they drive Cleared {approach} in the quick lists.

  `TakesTakeoffClearance` and `TakesLineUp` mean a bare `CTO` / `LUAW` would be taken, now or stored for the end of the taxi (`DepartureClearanceHandler.JudgeBareClearance`), and no clearance of that kind is held; neither is set at a runway-crossing bar with no runway assigned. They gate Cleared for takeoff and Line up and wait.

  Several of its inputs (the taxi route, phase internals, the layout distances) are not fingerprinted and the reported-in-sight flags latch, so the flags are fingerprinted as one slot (`TrainingDtoFingerprint.SituationFlags`): a change of flags alone rebroadcasts the aircraft.

  The client carries them as `AircraftModel.SituationFlags` and exposes them to the context menus as `IMenuAircraft.SituationFlags`; the quick-list rules read them, and so do the catalog predicates of Cleared for takeoff and Line up and wait, which All commands follows.
- `NextCrossingRunway` (a string, an `AircraftStateDto` / `AircraftDto` field) is the stored `AircraftSituationState.NextCrossingRunway`, computed in the same `Situation` step by `SituationFlagCalculator.NextCrossingRunway`: while the situation is Taxiing, Holding on ground or Rollout/exit, the runway whose bar is the first uncleared one on the taxi route, as the display designator of the end to name in `CROSS` ("28R").
  The end is the room's active end of the runway, else the end nearest the aircraft (`SituationFlagCalculator.NextCrossingRunway` takes the room's `ActiveRunways`).

  It is null in every other situation, with no taxi route, when the next uncleared bar is the departure runway's or a taxiway's, at an intersection-departure hold-short of the assigned runway, and while the previous runway is not yet crossed (7110.65 §3-7-2.c): while a runway already cleared to cross lies ahead of that bar, or while the aircraft is still on the pavement of a runway whose bar is behind it on its taxi route.

  A cleared bar of the runway the aircraft is on (rolling out, exiting or clearing it) does not count as an uncrossed runway. It reads the unfingerprinted taxi route, so it has its own fingerprint slot (`TrainingDtoFingerprint.NextCrossingRunway`).

  The client carries it as `AircraftModel.NextCrossingRunway` / `IMenuAircraft.NextCrossingRunway`, from which the quick list's Cross entry takes its runway.
- `DepartureClearanceRunway` (a string, an `AircraftStateDto` / `AircraftDto` field) is the stored `AircraftSituationState.DepartureClearanceRunway` (`SituationFlagCalculator.DepartureClearanceRunway`), written with the flags: the runway a bare `CTO` or `LUAW` would clear the aircraft for, as the display designator of the end departed ("28R").
  It is null when neither `TakesTakeoffClearance` nor `TakesLineUp` is set. It has its own fingerprint slot (`TrainingDtoFingerprint.DepartureClearanceRunway`), and the snapshot (`AircraftSituationStateDto`) writes it only when it is not null, with no schema bump.
- `ExitsAhead` (a list of `ExitAheadDto`, `null` by default, an `AircraftStateDto` / `AircraftDto` field) is the stored `AircraftSituationState.ExitsAhead`, computed in the same `Situation` step (`SimulationEngine.ExitsAheadOf`): the named exits the arrival can make, one `ExitAheadDto` (taxiway, `ExitSide`, `DistanceFt` rounded to 100 ft, `Planned`, `TurnOffAngleDeg`) per taxiway and side, left side first and each side nearest first.

  `TurnOffAngleDeg` (JSON `turnOffAngleDeg`) is the exit's turn-off angle from the runway's direction of travel in whole degrees (0 along the runway, 90 square, over 90 bending back; 90 where the layout cannot measure it); the flyout draws its glyph from it and shows it in the row's tooltip.

  It is populated in two phases only. While `LandingPhase` rolls out it is `LandingPhase.ListExitsAhead`, the very search an accepted `EL <twy>` / `ER <twy>` runs, with distances from the aircraft and `Planned` on the exit the aircraft is braking for.

  On final it is `FinalApproachExitForecast.ListExitsAhead`, the same search from the projected touchdown, with distances from the landing threshold and `Planned` on the controller's named exit; it is listed only while a full-stop landing follows, the aircraft is on final for its assigned runway between 1 and 5 nm from the threshold, and the type is fixed-wing.

  It is null in every other phase (`RunwayExitPhase` included), under `CLANDF`, and without the runway's layout or hold-short data; it is empty when a list applies and no exit is makeable. Both are read-only, so the step changes no tick.

  The list changes with position and speed, so it is fingerprinted by value (`TrainingDtoFingerprint.ExitsAhead`, an `ExitsAheadFingerprint` over the rows; an empty list is not equal to null; a row's turn-off angle is part of the value), and the snapshot (`AircraftSituationStateDto.ExitsAhead`) writes it only when it is not null, each row with its `turnOffAngleDeg`.

  The client carries it as `AircraftModel.ExitsAhead` / `IMenuAircraft.ExitsAhead`; the Exit left / Exit right flyouts read it as the menu opens (and once a second while the strip's flyout is open) and never recompute it; the runway-exit search behind the final flyout's "Exit at" box runs in `Yaat.Sim` (`LandingPhase.ListRunwayExits`), not in the client.
- `MeetPoints` (a list of `GroundMeetPointDto(Callsign, NodeId, Position)`, `null` by default, an `AircraftStateDto` / `AircraftDto` field after `ExitsAhead`; JSON `meetPoints`: `[{callsign, nodeId, position:{lat, lon}}]` or null) is the stored `AircraftSituationState.MeetPoints`, computed once a second in the same `Situation` step (`SimulationEngine.TickSituation`) by `GroundConflictDetector.MeetCandidates` and `MeetPointsOf`: one row per other on-ground aircraft at the same airport whose driven route meets this aircraft's.

  The meeting point is the first junction both driven routes (`FollowingPhase.DrivenRouteOf`) reach within the 1,500 ft look-ahead (`GroundConflictDetector.FindSharedUpcomingNode`). A `GIVEWAY` hold judges its own junction over the whole of both routes (`GroundConflictDetector.GiveWayJunctionOf`), so a row is a preview, not the node the hold waits at. There is no ETA test, so a row says where two routes meet, not who gets there first, who gives way or whether either must slow. Pairs whose current-segment from-nodes are more than 3,000 ft apart are skipped.

  `NodeId` is the junction's id in the airport's ground layout and `Position` its position. The list is null for an aircraft that is airborne, parked or driving no route, and when no other aircraft's route meets its own.

  Ruling: the Give way "meets your route" point is this server-predicted point, not a client-side intersection of routes, so the client reads `MeetPoints` and never recomputes it. The CA / ATPA note above keeps the actual separation off `AircraftDto` because the client recomputes it per frame from positions; this is the stated exception, an `AircraftDto` field the server computes because the client holds no other aircraft's driven route.

  The taxi routes are not fingerprinted, so it is fingerprinted by value (`TrainingDtoFingerprint.MeetPoints`, a `MeetPointsFingerprint` over the rows; null equals null only), and the snapshot (`AircraftSituationStateDto.MeetPoints`) writes it only when it is not null, with no schema bump.

  The client carries it as `AircraftDto.MeetPoints` and `AircraftModel.MeetPoints` (observable); nothing draws it yet.
- `TaxiHoldShorts` (a list of `TaxiHoldShortDto(NodeId, Target, Reason, Cleared, HoldsAt)`, `null` by default, an `AircraftStateDto` / `AircraftDto` field; JSON `taxiHoldShorts`: `[{nodeId, target, reason, cleared, holdsAt}]` or null) is `TaxiRoute.HoldShortsAhead` of the active or stored taxi route: the hold shorts still on it, cleared or not, in route order.

  The bar the aircraft is holding at comes first until it leaves it; bars already left, and a runway bar the route only leaves its runway over, are not listed. `reason` is the `HoldShortReason` name and `target` the runway, taxiway or spot, null when the bar names none.

  `holdsAt` (`{lat, lon}`) is where the nose stops for a hold short of a taxiway; it is null for a runway bar or a spot, where the nose stops at the node, and when no stop is computed or the route starts at the bar's node. The list is null without a route and empty when no bar is left.
- `TaxiRouteEndNodeId` (an int, `null` by default, JSON `taxiRouteEndNodeId`) is the ground-layout node that route ends at (`TaxiRoute.EndNodeId`); null without a route. A hold short given after the clearance adds a bar without moving the end.
- `DepartureClearanceStored` (a string, `null` by default, JSON `departureClearanceStored`) is the departure clearance stored for the end of the taxi, `"LineUpAndWait"` or `"ClearedForTakeoff"`; null when none is stored, and once it is used or cancelled.

  All three are read from the aircraft in `DtoConverter` (no snapshot field) and each has its own `TrainingDtoFingerprint` slot, since a `CROSS`, a LUAW or CTO, or a changed route end alters them with nothing else on the DTO; `TaxiHoldShorts` is compared by value (`TaxiHoldShortsFingerprint`; an empty list is not equal to null).

  The client carries them as `AircraftDto` and `AircraftModel` properties of the same names (observable); the ground overlay reads the hold shorts and the end node ([ground-rendering.md](ground-rendering.md)).
- `ArmedReports` (an `ArmedReportsDto(Legs, FinalMiles, Fix, ReachingAltitudeFt, LeavingAltitudeFt)`, `null` by default, the last `AircraftStateDto` / `AircraftDto` field, after `PatternDistanceNm`; JSON `armedReports`: `{legs, finalMiles, fix, reachingAltitudeFt, leavingAltitudeFt}` or null) is the deferred pilot reports `REPORT` armed, built by `ArmedReportsDto.From(ac.Approach)` in `DtoConverter`; null when nothing is armed.

  `legs` is the numeric `ArmedReportLegs` flags: Crosswind 1, Downwind 2, Midfield 4, Base 8, Final 16 (0 with none); `finalMiles` is the armed N-mile-final distance (an integer, null when none), `fix` the armed at-fix report's fix name (null when none), and `reachingAltitudeFt` and `leavingAltitudeFt` the armed `REPORT REACHING` and `REPORT LEAVING` altitudes in feet MSL (`int?`, null when none). `AircraftApproachState` stays the one home of the armed fields; the DTO is a read-only projection of them.

  It has its own `TrainingDtoFingerprint` slot (`ArmedReports`, compared by value as a record), because the sim clears reports on the tick, not only on commands: the mile-final, fix, reaching and leaving reports clear themselves when they fire or lapse and a full-stop landing clears them all.

  There is no snapshot field (the armed state already lives in the approach state's snapshot) and no `YaatHubJsonContext` registration (the record is nested in `AircraftDto`). The client carries it as `AircraftModel.ArmedReports` / `IMenuAircraft.ArmedReports`.
- `TaxiTurnAboutShape` (a string, `null` by default) is `AircraftGroundOps.TaxiTurnAboutShape` by name: `"FromFarEnd"` or `"InPlace"` while the assigned taxi route starts with a turn about on the taxiway the aircraft stood on (`TaxiRoute.TurnAboutShape`) and the aircraft is still on that first segment, null when none is pending. A far-end route with no leg back stops sending it once the aircraft has turned about and reached the target, though it is still on segment 0.

  `TaxiTurnAboutTargetNodeId` (an int, `null` by default) is `AircraftGroundOps.TaxiTurnAboutTargetNodeId`: the occupied edge's far node the turn about turns the aircraft toward (`TaxiRoute.TurnAboutTargetNodeId`), null when none is pending.

  Both go null when the turn-about leg completes with nothing else on the DTO changing (the `TaxiRoute` string is the same), so each has its own fingerprint slot (`TrainingDtoFingerprint.TaxiTurnAboutShape`, `TaxiTurnAboutTargetNodeId`).

  The client parses the name into `AircraftModel.TaxiTurnAboutShape` (an unknown name logs a warning and reads as `None`) and carries `AircraftModel.TaxiTurnAboutTargetNodeId`; the ground overlay draws exactly the sent shape from the sent node ([ground-rendering.md](ground-rendering.md)).
- `StandDeparture` (a string, `null` by default) is how the aircraft leaves the stand it is parked on, by `StandDeparture` name: `"PushBack"`, `"TaxiOut"` or `"Either"` (a tug push and a taxi-out are both normal), from `ParkedStandDeparture.Of(ac, ac.Ground.Layout)` ([ground/pushback.md](ground/pushback.md), "Stand departure").

  It is null when the aircraft is not in `AtParkingPhase`, or its parking spot names no parking stand or helipad of its layout.

  Like `AsdexFix` it is a derived field fingerprinted by its inputs rather than its value, so `CaptureTrainingDto` never computes it per tick: the phase name and `ParkingSpot` are already fingerprinted, the airport sidecars are fixed for the process, and the layout's identity has its own slot (`TrainingDtoFingerprint.GroundLayoutAirportId`).

  The client parses the name into `AircraftModel.StandDeparture` / `IMenuAircraft.StandDeparture` (an unknown name logs a warning and reads as null), and `AircraftCommandApplicability.CanPushBack` hides the push entries for `TaxiOut` only.
- `TrueTrack` (a double, degrees true), `IsManeuvering` (a bool), `PatternLeg` (`PatternEntryLeg?`), `PatternSide` (`PatternDirection?`) and `PatternDistanceNm` (a double?) are the last five `AircraftStateDto` / `AircraftDto` fields, after `StandDeparture`: the inputs of the traffic-advisory matcher that the other fields do not carry.

  They exist so a client can build a `TrafficAdvisoryCandidate` and run the sim's own `TrafficAdvisoryMatcher` ([solo-training-evaluation.md](solo-training-evaluation.md)).

  `DtoConverter` builds them from the sim: `TrueTrack` is `ac.TrueTrack.Degrees`, `IsManeuvering` is `TrafficAdvisoryMatcher.IsManeuvering(ac.BankAngle)` (a bool, so a turn's changing bank does not rebroadcast the aircraft), and the pattern triple is `TrafficAdvisoryCandidate.PatternPositionOf(ac)`: the sim's classification of the active pattern or final phase against the assigned runway (leg, side, distance to the threshold in NM).

  All three pattern fields are null when the aircraft is not in a pattern, and `PatternSide` is null on final. They are sent as numbers and enums, never re-derived on the client. The candidate's `BaseAircraftType` is not on the wire: the client derives it from `AircraftType` (`AircraftState.StripTypePrefix`), and `AssignedRunwayId` is not a separate field.

  Each has its own `TrainingDtoFingerprint` slot (`TrueTrack`, `IsManeuvering`, `PatternLeg`, `PatternSide`, `PatternDistanceNm`, appended after `GroundLayoutAirportId`): the maneuvering flag flips on a bank change alone, and the pattern triple changes on a phase change that may leave every other slot standing.

  The client lands them as `AircraftModel.TrueTrack`, `IsManeuvering` and `PatternPosition` (a `PatternPosition` record built by `AircraftModel.ToPatternPosition`, null unless both the leg and the distance are sent).
- `HasTaxiwayHoldShortAhead` (a bool, right after `HasActiveTaxiRoute` in `AircraftStateDto` / `AircraftDto`) is `FollowingPhase.DrivenRouteOf(aircraft)?.HasTaxiwayHoldShortAhead()` (`DtoConverter`): the route the aircraft drives is incomplete and its next uncleared hold short ahead is a taxiway or spot bar (`TaxiRoute.NextUnclearedHoldShortAhead`, `TaxiRoute.IsTaxiwayClassHoldShort`), a `FOLLOWG` follower's controller `HS` on its follow route included. The client lands it on `AircraftModel` / `IMenuAircraft.HasTaxiwayHoldShortAhead`, where the coaching snapshot (`AutomationTools.Coaching`, `HoldShortAhead`) and the pause-trigger summary (`PauseTriggerMonitor`, ", holding short") read it. It is its own `TrainingDtoFingerprint` field (`AircraftChangeTracker`), since the route's cleared bars are not fingerprinted, so clearing a bar rebroadcasts the aircraft.
- `BareResPreClearsAhead` (a bool, right after `HasTaxiwayHoldShortAhead` in `AircraftStateDto` / `AircraftDto`) is `GroundCommandHandler.BareResMayPreClearAhead(aircraft)` (`DtoConverter`): on the route the aircraft drives (`FollowingPhase.DrivenRouteOf`) it is still being taxied and its next uncleared hold short ahead is a taxiway or spot bar a bare `RES` pre-clears. A `FOLLOWG` follower's controller `HS` on its follow route stays until it holds there, so the flag is false for it. The client lands it on `AircraftModel` / `IMenuAircraft.BareResPreClearsAhead`, and `AircraftCommandApplicability.CanResumeTaxi` offers "Resume taxi" to a rolling aircraft on it. It is its own `TrainingDtoFingerprint` field (`AircraftChangeTracker`), for the same reason.
- `ResumeTaxiRefused` (a bool, right after `BareResPreClearsAhead` in `AircraftStateDto` / `AircraftDto`) is `GroundCommandHandler.RefusesResumeTaxi(aircraft)` (`DtoConverter`): the sim refuses `RES`. That is where a `HOLD` broke off a `FOLLOWG` follow and nothing comes after the hold it ends in, held short ahead of it included, and where the aircraft, on a way of its own and no follow's, was told by `HS` to hold short at the runway bar it stands at, until a `CROSS`.

  Under a `HOLD` at such a bar the flag is false: `RES` ends the `HOLD`, and the answer says it does not apply to the bar, where the aircraft stays.

  The client lands it on `AircraftModel` / `IMenuAircraft.ResumeTaxiRefused`, and `AircraftCommandApplicability.CanResumeTaxi` and `CanResumeFromHoldShort` hide "Resume taxi" on it. It is its own `TrainingDtoFingerprint` slot (`AircraftChangeTracker`), since the phase sequence carries phase names only.
- `PendingPilotRequest` (a `PendingPilotRequestDto(Kind, ResponseState, LastPilotLine, FirstRequestedAtSeconds, LastRequestedAtSeconds)`, `null` by default, after `ArmedReports`; JSON `pendingPilotRequest`: `{kind, responseState, lastPilotLine, firstRequestedAtSeconds, lastRequestedAtSeconds}` or null) is the aircraft's `PilotPendingRequest` while it is open (`IsOpen`: response state `None` or `Standby`), built by `DtoConverter.BuildPendingPilotRequest`. It is null when the aircraft has no request or the request was satisfied, denied or superseded, and while the call that voiced it went out garbled and has not been heard (`PilotPendingRequest.Unheard`).

  `kind` is the `PilotPendingRequestKind` name (`"Taxi"`, `"Takeoff"`, `"Landing"`, `"Approach"`, `"AirspaceEntry"`, `"Clearance"`, `"Release"`, `"Pushback"`, `"Descent"`, `"FurtherClearance"`, `"InitialContact"`), `responseState` the `PilotPendingRequestResponseState` name (`"None"` or `"Standby"`), `lastPilotLine` the terminal form of the pilot's last asking, and the two times are scenario-elapsed seconds of the first and the last asking.

  `HasMadeInitialContact` (a bool, `false` by default, the last field) is `AircraftState.HasMadeInitialContact` (the pilot has made initial contact on the frequency), sent false while a re-call of the pilot's waits (`AircraftState.HasQueuedRecall`) and the controller has not acknowledged the contact (`DtoConverter.WireHasMadeInitialContact`). The mask applies to a queued re-call of any kind.

  A request opens, goes to standby and closes, and the pilot makes contact, with nothing else on the aircraft changing, so each has its own `TrainingDtoFingerprint` slot (`PendingPilotRequest`, compared by value as the wire record; `HasMadeInitialContact`). Neither has a snapshot field of its own (the masks read `PilotPendingRequest.Unheard` and `AircraftState.HasQueuedRecall`, which do) and there is no `YaatHubJsonContext` registration (the record is nested in `AircraftDto`). The client carries both as `AircraftModel.PendingPilotRequest` and `AircraftModel.HasMadeInitialContact` (observable); nothing draws them yet.
- `OwnerFacilityId`, `HandoffPeerFacilityId`, `HandoffRedirectedByCallsign`, `HandoffRedirectedBySectorCode`, `HandoffRedirectedByFacilityId`, `PointoutRecipientCode` and `PointoutSenderCode` (all strings, `null` by default, after `HasMadeInitialContact`, the same names on `AircraftStateDto` / `AircraftDto`) are the identities a client compares with the position it acts as, sent as identities because the acting position is per connection (`AS`) while `AircraftUpdated` is built once per room.
  The first five are the facility of `Track.Owner` and of `Track.HandoffPeer`, and the callsign, sector code (`FormatSectorCode`) and facility of the `Track.HandoffRedirectedBy` position; they sit beside the existing owner and handoff-peer callsign and sector-code fields.

  The two pointout codes are `Tcp.ToString()` of the recipient and the sender (as `PointoutToTcpCode` is), set only while the pointout is pending (`Track.Pointout` with `IsPending`) and null once it is answered; `PointoutToTcpCode` itself is unchanged.
  Each of the seven has its own `TrainingDtoFingerprint` slot (`AircraftChangeTracker`, same order in the struct and `CaptureTrainingDto`), so a change of any one rebroadcasts the aircraft.
- `EramInterimAltitude`, `EramLocalInterimAltitude`, `EramProcedureAltitude`, `EramControllerEnteredAltitude`, `EramReachedAssignedAltitude`, `EramPlanAltitudeFeet`, `TransponderHasReportedModeC`, `EramIsFrozen`, `EramIsCoastTrack` and `EramIsCoverageCoasting` (after `PointoutSenderCode`, the same names on `AircraftStateDto` / `AircraftDto`) are the raw inputs of the ERAM data block's line 2, which the Radar client formats itself.
  The first four are `AircraftEramState`'s interim, local interim, procedure and controller-entered altitudes (nullable, hundreds of feet) and `EramReachedAssignedAltitude` is its vertical-conformance latch; `EramPlanAltitudeFeet` (feet) is the flight-plan altitude an ERAM viewer is sent, `null` without a flight plan.
  `TransponderHasReportedModeC` is `AircraftTransponder.HasReportedModeC`, CRC's own `WasModeCPreviouslyReceived`; the last three are the frozen and the two coast flags.
  Each has its own `TrainingDtoFingerprint` slot, since a scope entry or the conformance latch changes with nothing else on the aircraft changing.
- `EramAssignedHeading`, `EramAssignedSpeed`, `EramFreeText`, `EramOnFrequencySectorIds`, `EramIsCorrelated`, `EramSpcBlinking`, `EramHandoffPeerFieldE`, `EramRecentHandoffFromSectorId`, `EramRecentHandoffFromFacilityId`, `EramRecentHandoffWasForced` and `EramRecentHandoffPeerFieldE` (after `EramIsCoverageCoasting`, the same names on `AircraftStateDto` / `AircraftDto`) are the raw inputs of the ERAM data block's lines 3 and 4, which the Radar client formats itself.
  `EramAssignedHeading`, `EramAssignedSpeed` and `EramFreeText` (`string?`) are the HSF annotations of `AircraftEramState`, raw, never the pilot's targets.
  `EramOnFrequencySectorIds` is the VCI on-frequency sector ids (`null` on the client when absent; `AircraftModel` exposes a never-null list); `EramIsCorrelated` is `TrackCorrelation.IsEramCorrelated`.
  `EramSpcBlinking` is true for the 30 s SPC blink window.
  `EramHandoffPeerFieldE` is the handoff peer's Field E id token as CRC's `GetFieldESectorId` builds it (`DtoConverter.FieldESectorId`): the sector for the same ARTCC, a neighbour center's letter plus sector, the room's own letter plus sector when the owner is outside it, `UNK` when unknown; `null` without a handoff peer.
  A STARS peer's token is formed by the `fieldEFormat` of its entry in the room ARTCC's `neighboringStarsConfigurations` (at ZOA, `Q2B` for NCT's 2B); it is `UNK` with no entry or when the format yields nothing.
  The four `EramRecentHandoff*` members are set only while the 30 s accepted-indicator window is open: the previous owner's sector and facility, whether the accept was forced, and the acceptor's Field E token.
  The client shows the `O` / `K` indicator only to that previous owner's facility and sector.
- `EramDwellLockedSectors` (after the `EramRecentHandoff*` members: a list of `{facility, sector}` pairs, `EramSectorRefDto` on `AircraftStateDto`, `EramSectorKey` on the client, where `AircraftModel` exposes a never-null list) is the ERAM sectors whose Field-A dwell lock holds the track's data block: the `AircraftEramState.SectorDisplays` entries with `IsDwellLocked`, ordered ordinally by facility then sector.
  It is raw: the client compares the pairs with its own viewer's ERAM sector. Its `TrainingDtoFingerprint` slot is `EramDwellLockedSectorKey`, since a lock changes nothing else on the aircraft.
  CRC's dwell click writes it, recorded as `DWELL {facility} {sector} 1|0`. The Radar's own Field-A click is client-only (`DataBlockViewState.DwellLockedCallsigns`) and never reaches the hub or this list.
  With no ERAM position it refuses with `No ERAM sector: select an ERAM position with AS to lock a data block`; an unknown callsign gets `Aircraft '{callsign}' not found`.
  `CrcBroadcastService.ActiveAcceptedIndicatorOwner` is the one judge of the window, shared by the CRC path and `ToTrainingDto`, which takes the sim-elapsed seconds (so does `AircraftChangeTracker.DetectChanges`).
  Each input has its own `TrainingDtoFingerprint` slot, the blink and the window held as their resolved values: a DTO is re-sent when either window closes with nothing else on the aircraft changing.

  The client lands them on `AircraftModel` / `IMenuAircraft`, and `TrackCoordinationView` (Yaat.Sim) judges them against the client's acting position (`ActingPosition`: `ActiveTcp`, the `ActivePositionDto` callsign and `TrackFacilityId`): `IsHandoffToActing`, `IsHandoffFromActing` and `IsPointoutToActing`, with `MatchesActing` re-expressing `TrackOwner.MatchesPosition` over the identity values. The quick list's Cancel handoff and Acknowledge pointout read them, and so does the Scope's handoff field click (Accept for a handoff to the acting position, Cancel for one from it); the quick list's Accept handoff, like All commands, shows for every handoff in progress and reads none of them.
- `EramFourthLineSuppressedSectors` (a list of `{facility, sector}` pairs like `EramDwellLockedSectors`; `AircraftModel.EramFourthLineSuppressedSectors` on the client, read through `EramDwellLock.IsFourthLineSuppressed`) is the ERAM sectors whose fourth-line suppression holds on the track: the `AircraftEramState.SectorDisplays` entries with `IsFourthLineSuppressed`, ordered ordinally by facility then sector.
  A bare `QS {FLID}` (typed, picked, or the Scope's HSF-indicator click) toggles the acting sector's flag, recorded as `LINE4 {facility} {sector} 1|0`; on a slash list each target toggles from its own value. With no ERAM sector it refuses with `SESSION NOT ACTIVE`.
  The Scope's line 4 then shows its DEST/TYPE fallback instead of the HSF data, and the HSF indicator stays. The flag holds until toggled again: new HSF data, `QS *` and a handoff leave it. Its `TrainingDtoFingerprint` slot is its own, since a toggle changes nothing else on the aircraft.
- `EramCrrGroup` (after `EramDwellLockedSectors`: `string?`, required on `AircraftStateDto`, optional on the client's `AircraftDto`) is the label of the ERAM CRR group the track is a member of (`AircraftEramState.CrrGroupLabel`, written by `LF`); `null` when it is in none. `AircraftModel.EramCrrGroup` carries it.
  The group itself arrives on `EramCrrGroupsChanged` and `RoomStateDto.EramCrrGroups`. Its `TrainingDtoFingerprint` slot is `EramCrrGroup`, since an `LF` that adds or drops the track changes nothing else on the aircraft.
- `Cid` (`string`, required on `AircraftStateDto`, `""` by default on `AircraftDto`), `EramAirportLetter` (`string?`) and `EramSymbolType` (`Yaat.Sim.EramTargetSymbolType`, sent as its integer; nullable on `AircraftDto`, `null` from an older server), after `EramCrrGroup`, are inputs of the ERAM data block's line 3 and radar target. `AircraftModel` carries all three; the Scope draws `Cid` and `EramAirportLetter` on the ERAM block's line 3 and takes the ERAM target glyph from `EramSymbolType` (`EramSymbolState.TargetOf`).
  `Cid` is `AircraftState.Cid`. `EramAirportLetter` is the destination's character from the room ARTCC's `airportSingleChars`, matched on the FAA or ICAO id (`DtoConverter.EramAirportLetter`), `null` when it lists none.
  `EramSymbolType` is `DtoConverter.ComputeEramSymbolType` for the live position, not CRC's 12 s swept one, against the room ARTCC's conflict-alert floor and ASR sites.
  `Cid` has its own `TrainingDtoFingerprint` slot. The other two are covered by the slots of their inputs (destination; transponder, correlation, altitude and position); the ARTCC config they read changes only on a config reload.
- `EramPointouts` (a list of `{from: {facility, sector}, to: {facility, sector}, acknowledged, rSideCleared}`, `EramPointoutDto` on both sides, empty when there is none; required on `AircraftStateDto`, nullable on `AircraftDto`, `null` from an older server; `AircraftModel.EramPointouts` is never null) is every ERAM point out on the track (`AircraftEramState.Pointouts`).
  It is raw: the Scope compares it with its viewer's ERAM sector to draw the data block's line-0 `P`/`A` mark.
- `IsCaInhibited` (bool, on `AircraftStateDto` / `AircraftDto`) is the STARS CA inhibit (`CA K`, `AircraftStarsState.IsCaInhibited`), which both conflict detectors honour; the Scope reads it for its inhibit cue. It has its own `TrainingDtoFingerprint` slot, so a `CA K` toggle alone rebroadcasts the aircraft.
- `FlightRules` (a string on `AircraftStateDto` / `AircraftDto`, copied from `AircraftFlightPlan.FlightRules`) is `"IFR"` or `"VFR"`, and for a live-traffic shadow whose feed has not given its rules also `"UNKNOWN"` (`AircraftFlightPlan.UnknownRules`): neither VFR nor IFR, so a client tests for `"VFR"` and `"IFR"` and treats anything else as unknown rules. The flight plan the CRC wire carries for it has a plain (non-VFR) `ParsedAltitude`.
- The live-traffic fields on `AircraftStateDto` / `AircraftDto` are `IsLiveTraffic`, `LiveTrafficStale`, `LiveTrafficSource`, `AssumedFromLiveTraffic` and `LiveTrafficAgeSeconds` (int or null, JSON `liveTrafficAgeSeconds`), each with its own `TrainingDtoFingerprint` slot. `LiveTrafficAgeSeconds` is the feed's delivery silence (`AircraftLiveTraffic.DeliverySilenceSeconds`) floored to a 5 s step, null without a live-traffic satellite (a simulated or assumed aircraft), so the aircraft rebroadcasts only when the age crosses a step; the client shows it as the aircraft list **Age** column and the right-click header's "Last update N s ago" row.
- `AssignedTurnSide` (int or null, JSON `assignedTurnSide`) and `TurnRateDegPerSec` (double, JSON `turnRateDegPerSec`) on `AircraftStateDto` / `AircraftDto` are the pilot lens's turn preview onto `AssignedHeading`. `AssignedTurnSide` is the side the sim turns now, `HeadingTurnPreview.TurnSide` (Yaat.Sim) over `FlightPhysics.ResolveDirection` with `ControlTargets.PreferredTurnDirection`: +1 right, -1 left (a commanded TL/TR the long way, else the short way, the sim's own pick for exactly 180), null with no assigned heading or within the sim's 0.5 degree snap of it; the client never re-derives it. `TurnRateDegPerSec` is `HeadingTurnPreview.TurnRateDegPerSec`, the rate the sim turns the aircraft at now through the same `FlightPhysics.TurnRateFor` the physics uses: `ControlTargets.TurnRateOverride` (TRATE, a phase's pattern turn rate) when set, else `AircraftPerformance.TurnRate` (the type's override, else the category's `CategoryPerformance.TurnRate`: jet 2.5, turboprop and piston 3.0, helicopter 5.0). Both have their own `TrainingDtoFingerprint` slot (the side moves with `PreferredTurnDirection`, which nothing else fingerprints); the client copies them in `AircraftModel.FromDto` and `UpdateFromDto` (defaults null and 0).
- `HasFlightPlanRecord` (bool, on `AircraftStateDto` / `AircraftDto`) is `AircraftFlightPlan.HasFlightPlan`: the aircraft has a flight-plan record, whatever its fields (a live shadow's TAIS en-route plan can have one with no airports or route). It has its own `TrainingDtoFingerprint` slot; the client's unlinked-shadow test (`AircraftModel.IsUnlinkedShadow`) reads it rather than the route/airport-derived `HasFlightPlan`.
- `StudentOwnerSymbol` (string or null, JSON `studentOwnerSymbol`, on `AircraftStateDto` / `AircraftDto`) is the position symbol the student's scope draws after an owner in another facility (`1`, `C`, a centre's NAS letter), computed per room by `StarsPositionSymbol` against the scenario's student position.
  It is null when the student is not on STARS, the owner is in the student's facility, the track is unowned or the owner non-NAS, or no ARTCC config is loaded. Its `TrainingDtoFingerprint` slot is the student's facility, so a change of student position rebroadcasts. The client appends it at `AircraftModel.OwnerDisplay` (`3Y(1)`, during a handoff `3Y(1) >1F`) but hides it when it repeats the owner's first or last letter or digit; the field itself stays the raw symbol. Every ownership comparison stays on the raw owner fields, and the handoff target and the coordination menu's "owned by" header stay bare.
- `PushWaitsOnStand` (bool, JSON `pushWaitsOnStand`, on `AircraftStateDto` / `AircraftDto`) is `StandPresence.PushWaitsOnStandForAircraft(ac)`: true while a push off a stand has not moved the aircraft and it waits there for an aircraft in its path.

  The client lands it on `AircraftModel` / `IMenuAircraft.PushWaitsOnStand`, where the "waiting to push" ground state, the Ignore ground conflicts (`BREAK`) item and the bare Push back item read it. It has its own `TrainingDtoFingerprint` slot (`AircraftChangeTracker`), since the wait starts and ends with the aircraft at rest and nothing else fingerprinted changes with it.
- `SmartStatus` / `SmartStatusSeverity` derive from `AircraftState` inputs, each fingerprinted directly or through a slot of its own (the push wait: `PushWaitsOnStand`, above) (`AircraftStatusView.FromState`
  → `AircraftStatusDescriber.Describe`); the only non-`ac` inputs (`IsDelayed`, `IsAutoClearedToLand`, the latter the scenario's per-aircraft
  `IsAutoClearedToLandFor`, true under a simulated tower) are broadcast parameters `CaptureTrainingDto` cannot see, and they only matter for moving aircraft. No signature threading is needed.
- `HasStoredTaxiRoute` (a bool, right after `HasActiveTaxiRoute` in `AircraftStateDto` / `AircraftDto`) is true while the aircraft has no incomplete active route but `PhaseList.TaxiRoute` holds one a `TAXI`/`TAXIAUTO` on the landing rollout stored behind the exit (`DtoConverter`). Until the exit completes and the route starts, the `TaxiRoute` string and `TaxiDestination` are read from that stored route (`AircraftState.ActiveOrStoredTaxiRoute`), so the strip, the ground view and the status text show it from the moment the TAXI is accepted. The client lands it on `AircraftModel` / `IMenuAircraft.HasStoredTaxiRoute`: the ground view draws the route, and `AircraftCommandApplicability.CanGiveWayTo` / `ShowsGiveWay` offer "Give way to…" on it. It has no fingerprint slot of its own: it co-varies with the `TaxiRoute` string.
- `PendingItems` (a list of `PendingCommandItem(Number, Reason, Command, FiresAtSeconds)`, a `Yaat.Sim.Commands` record shared by both sides; JSON `pendingItems`) is `ConditionalList.Items(ac, simElapsedSeconds)`: the aircraft's queued commands, each with what it waits on. It replaces the old `pendingCommands` text. `FiresAtSeconds` is the scenario second a running timer ends, so it does not change while the timer counts down and the fingerprint slot (a key of the items and the clock) does not rebroadcast a parked aircraft each second; the client subtracts its own clock (`AircraftModel.RefreshPendingText`, also run when the scenario clock changes).
- `ActiveApproachId`, `HasActiveTaxiRoute`, `PointoutToTcpCode` are covered by motion or co-vary with `TaxiRoute` /
  `PointoutStatus`. The pointout sender and recipient codes above are not exempt: they have slots of their own.

**Auditing the fingerprint.** One `ChangeDetectionTests` test per candidate field: mutate *only* that `ac.*` source on an
otherwise-static aircraft and assert `DtoChangeFlags.TrainingDto` fires. A failing test is a genuine gap — a stationary
(stopped, parked, holding, phantom) aircraft would never rebroadcast that field. `AircraftState.WindComponents` has an
`internal` setter and cannot be assigned from the server test assembly; drive IAS instead to exercise the `GroundSpeed`
path. The fingerprint is a `readonly record struct` with compiler-generated equality: add a positional field to both the
struct and the `CaptureTrainingDto` call in the same order. `DtoConverter.IsAutoDeletePending` is `internal` so the
fingerprint captures the exact DTO value.

## Pitfalls

- **Server type name ≠ client type name for the same wire object.** `AircraftStateDto` (server) and `AircraftDto`
  (client) are one wire object with mismatched field order; the wire is property-name based. Don't "fix" the apparent
  mismatch by reordering — the contract is name + type compatibility.
- **The invoke string is the contract; the C# method name is cosmetic.** `AdminGetRoomsAsync` invokes
  `AdminGetScenarios`; `AdminSetRoomFilterAsync` invokes `AdminSetScenarioFilter`; `RewindToAsync` invokes `RewindTo`.
  Grep for the string literal, not the method name.
- **Round-trips on join but never updates live.** A new `AircraftDto` field added on both repos and mapped in
  `DtoConverter` will appear on initial subscribe (the full manifest carries everything) yet stay frozen until you add
  the field to `TrainingDtoFingerprint` (step 4). The fingerprint struct's compiler-generated structural equality is
  what detects change — a field not in the struct is invisible to the delta.
- **`AircraftUpdated` is overloaded.** It is both the per-tick delta channel and the delayed-spawn countdown channel.
  Delayed entries are sent every tick unconditionally, bypassing the delta gate — don't assume all `AircraftUpdated`
  traffic is delta-gated.
- **Session settings fan out across four DTOs.** Add a setting to fewer than all four (`LoadScenarioResult`,
  `RoomStateDto`, `ScenarioLoadedDto`, `SessionSettingsDto`) on both repos and the value drops on the join, load, or
  live-update path you missed.
- **WASM dies silently on a missing source-gen registration.** The desktop client falls through to reflection; the WASM
  client throws `JsonSerializerIsReflectionDisabled` on first use. New cross-boundary types need a `[JsonSerializable]`
  entry in the right context.
- **Streaming methods are not `InvokeAsync`.** `ExportRecording` / `LoadRecording` are chunked `IAsyncEnumerable<byte[]>`
  with `ExportRecordingProgress` as a separate event channel.
- **The strip/TDLS surface is larger than the Core context suggests.** Strip and TDLS DTOs cross the same connection but
  are registered in the Strips/Tdls contexts and documented in [flight-strips.md](flight-strips.md) /
  [vtdls.md](vtdls.md).
- **Beacon code is two fields, not one.** `AircraftTransponder` has `AssignedCode` (what ATC filed/recycled) and `Code`
  (what the pilot is actually squawking); filing a plan or `RequestNewBeaconCode` only writes `AssignedCode`, and the
  pilot keeps squawking the old `Code` until an `SQ` command. The training DTO carries both: `BeaconCode` ← `Code`
  (reported — radar datablock / squawk flyout / duplicate detection) and `AssignedBeaconCode` ← `AssignedCode` (the
  flight-plan squawk the strip and the Flight Plan Editor's BCN box show). Reading `BeaconCode` where you meant the
  assigned code shows `0000` until the pilot squawks — that was the N263FY FPE bug. A third field, `CommandedSquawkVfr`
  ← `Transponder.CommandedSquawkVfr`, is the RPO-display latch that suppresses the radar's assigned-vs-reported mismatch
  flash after a `SQVFR`/`SQV` or `SQ 1200` (released when a new code is assigned, on `SQ` any other code, or on a bare `SQ`); it is in `TrainingDtoFingerprint` so the flash turns
  off / back on live.
