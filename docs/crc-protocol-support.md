# CRC Protocol Support

> Reference, not a plan: the unchecked rows are methods YAAT does not emulate and has no scheduled work for. A gap gets worked only when a specific bug report or feature request names it.

Status of yaat-server's support for the CRC WebSocket hub protocol.
Authoritative interface definitions: `..\_ext\vatsim-vnas\messaging\` (sibling repo)

> **vatsim-server-rs is read-only.** Its stubs don't mean a feature isn't needed — YAAT needs
> full two-way interaction. Evaluate mutation-capable methods against vNAS messaging/data interfaces.

## Legend

- [x] **Implemented** — handler exists, processes request, returns correct response
- [~] **Stub** — handler returns nil-ack without processing (CRC won't crash, but feature doesn't work)
- [ ] **Missing** — no handler; falls through to default nil-ack in `HandleInvocation`

---

## Client → Server (CRC calls these on the hub)

### Session Management

- [x] `GetServerConfiguration()` → returns UDP port (6809) as `ServerConfigurationDto`; also answered for direct connections and negotiated joiners, and over the JSON hub protocol (`{"udpPort":6809}`)
- [x] `StartSession(StartSessionDto)` → registers position, returns `SessionInfoDto`
- [x] `ActivateSession()` → sends `ReceiveOpenPositions` + `SetSessionActive(true)` + ack
- [x] `DeactivateSession()` → sends `ReceiveOpenPositions` + `SetSessionActive(false)` + ack
- [x] `EndSession()` — unregisters position, clears active flag, broadcasts updated positions
- [x] `GetSessions()` — nil-ack; confirmed unused by CRC (only referenced from source-generated SignalR proxy; vNAS multi-session API not invoked by the public CRC build)
- [x] `JoinSession(JoinSessionDto)` — nil-ack; confirmed unused by CRC (same)
- [x] `LeaveSession()` — nil-ack; confirmed unused by CRC (`ClientSession.Disconnect()` uses `EndSession`, never `LeaveSession`)

### Position Management

- [x] `SetFrequencies(SetFrequenciesDto)` — stores transmit/receive lists on `CrcClientState`; no rebroadcast (CRC fire-and-forget)
- [x] `SetControllerInfo(string)` — stores per-client; surfaced to peers via `RequestControllerInfo`
- [x] `OpenSecondaryPosition(SecondaryPositionDto)` — registers secondary position, broadcasts OpenPositions, tracks entity ID
- [x] `CloseSecondaryPosition(SecondaryPositionDto)` — unregisters + emits `DeleteOpenPositions` for the secondary entity
- [x] `ActivateSecondaryPosition(SecondaryPositionDto)` — marks secondary as active
- [x] `DeactivateSecondaryPosition(SecondaryPositionDto)` — marks secondary as inactive
- [x] `ChangeActiveEramPosition(ChangeActivePositionDto)` — clone of STARS analogue via shared `HandleChangeActivePosition` body
- [x] `ChangeActiveStarsPosition(ChangeActivePositionDto)` — switches primary position identity; emits `DeleteOpenPositions` for old entity if changed
- [x] `UpdateAutoTrackAirports(UpdateAutoTrackAirportsDto)` — stores auto-track airport list per CRC client

### Topic Subscriptions

- [x] `Subscribe(Topic)` — adds topic, returns initial data via `CrcBroadcastService`
- [x] `Unsubscribe(Topic)` — removes topic

### STARS Commands

- [x] `ProcessStarsCommand(ProcessStarsCommandDto)` — IC, TC, Handoff, Implied (accept handoff, accept pointout, amend filed altitude, temp altitude, scratchpad 1/2, pointout, reject pointout, pilot reported altitude), MultiFunc (basic/full consolidation, deconsolidation), Coordination (stub by design — YAAT client handles via RD/RDACK)

### ERAM Commands

- [x] `ProcessEramMessage(ProcessEramMessageDto)` — QN and implied commands (handoff initiate/accept, data-block offset and leader, FDB/LDB toggle, VCI), QF (FP readout), QL (quick look), RD (route display), QU (route display / direct-to amendment), QT (start track, coast track), QX (drop track, surrender control, remove strip), QZ (assigned alt).

  It also handles QQ (interim / local-interim / procedure alt), QR (reported alt), QS (FDB heading, speed and free text), QH F (freeze), HM / QH (hold), CO (suppress / restore a conflict-alert pair), QP (point-out initiate / accept / minimise, DRI), QB (beacon code, equipment, voice type), AM, VP, DM, LA, LB, LC, LD, LE, LF.

  Unknown verbs return `FORMAT`. The spec-derived command reference these are held to is [`eram/`](./eram/README.md).
- [x] `SetEramSectorConfiguration(EramSectorConfigurationDto)` — per-sector storage + broadcast
- [x] `ToggleEramDwellLock(aircraftId)` — records an absolute `DWELL <facility> <sector> 1|0` for the calling sector (`AircraftEramState.SectorDisplays`)
- [x] `ClearEramPointout(aircraftId, pointoutId)` — ownership-checked (receiving sector only) clear of both R-side and D-side flags on the matching `EramPointoutState`
- [~] `ClearOrDeleteEramCrrGroup(groupLabel)` — nil-ack stub; creation path unresolved (no dedicated hub method; live CRC trace needed)
- [~] `SetEramCrrGroupColor(groupLabel, CrrColor)` — nil-ack stub; blocked on creation path

### Flight Plan Operations

- [x] `CreateFlightPlan(CreateOrAmendFlightPlanDto)` — creates/updates aircraft state from FP fields
- [x] `AmendFlightPlan(CreateOrAmendFlightPlanDto)` — amends aircraft state from FP fields
- [x] `RequestNewBeaconCode(aircraftId)` — assigns next available code from BeaconCodePool
- [x] `SendClearance(aircraftId, ClearanceDto)` — stores clearance fields on AircraftState
- [x] `TdlsDump(aircraftId)` — sets TdlsDumped flag
- [x] `SetHoldAnnotations(aircraftId, HoldAnnotationsDto)` — stores hold annotation fields
- [x] `DeleteHoldAnnotations(aircraftId)` — clears hold annotation fields
- [x] `GetVfrFlightPlanRemarks(aircraftId)` — returns aircraft remarks
- [x] `SetVoiceType(aircraftId, VoiceType)` — sets VoiceType on aircraft state

### Messaging

- [x] `SendRadioMessage(message)` — routes to YAAT terminal + CRC clients in room
- [x] `SendPrivateMessage(to, message)` — an aircraft in the room (callsign only, case-insensitive): a `Chat` terminal entry on its callsign with the sender's position as its initials and the text verbatim (recorded; no pilot reaction, no CRC delivery).

  A controller position in the sender's room (case-insensitive, `CrcClientManager.FindPositionInRoom`): the YAAT terminal line + that CRC client under its own spelling (and its joined connections). Anything else, no recipient, or a sender with no room: an error completion
- [x] `SendAtcMessage(message)` — routes to YAAT terminal + CRC clients in room
- [x] `SendBroadcastMessage(message)` — routes to YAAT terminal + CRC clients in room
- [x] `SendVnasBroadcastMessage(message)` — routes to YAAT terminal + CRC clients in room
- [x] `SendWallopMessage(message)` — routes to YAAT terminal + CRC clients in room

### ASDEX

- [x] `EditAsdexDbFields(EditAsdexDbFieldsDto)` — updates scratchpad fields on aircraft
- [x] `TagAsdexTarget(facilityId, aircraftId)` — nil-ack (all targets associated in sim)
- [x] `TerminateAsdexTrack(facilityId, trackId)` — marks track as terminated
- [x] `SuspendAsdexTrack(facilityId, trackId)` — marks track as suspended
- [x] `UnsuspendAsdexTrack(facilityId, trackId)` — clears suspended flag
- [x] `InhibitAsdexAlerts(facilityId, aircraftId)` — sets alert inhibited flag
- [x] `EnableAllAsdexAlerts(facilityId)` — clears all inhibited alerts
- [x] `AddAsdexTempData(facilityId, AsdexTempDataDto)` — stores temp data item
- [x] `DeleteAsdexTempData(facilityId, tempDataId)` — removes temp data item
- [x] `SaveAsdexTempDataPreset(facilityId, AsdexTempDataPresetDto)` — stores preset
- [x] `ToggleAsdexTempDataPreset(facilityId, tempDataPresetId)` — toggles preset active state
- [x] `DeleteAsdexTempDataPreset(facilityId, tempDataPresetId)` — removes preset
- [x] `UpdateAsdexSafetyLogicConfiguration(facilityId, AsdexSafetyLogicConfigurationDto)` — recorded (`RecordedAsdexSafetyLogicChange`) and stored as scenario state (`SimScenarioState.AsdexSafetyLogicConfigs`, under the pushing facility, via `DtoConverter.FromAsdexSafetyLogicConfigDto`), echoed as one DTO (the stored configuration, not the raw push) to that facility's subscribers; refused with no scenario loaded. No topic clear, so a configuration a rewind drops stays on displays (see [crc-display-state.md](crc-display-state.md))

### Flight Strips

- [x] `CreateStripItem(CreateStripItemDto)` — stores strip item in room state
- [x] `UpdateStripItem(UpdateStripItemDto)` — acknowledged (field update deferred)
- [x] `DeleteStripItem(DeleteStripItemDto)` — removes strip item
- [x] `MoveStripItem(MoveStripItemDto)` — acknowledged (bay layout deferred)
- [x] `RequestFullFlightStripsState(facilityId)` — returns empty state
- [x] `RequestFlightStrip(facilityId, aircraftId)` — creates strip from aircraft data
- [x] `RequestBlankStrip(facilityId)` — creates blank strip

### Information Requests

- [x] `GetRealName(callsign)` — returns stored real name from session
- [x] `RequestControllerInfo(callsign)` — replies via `ReceivePrivateMessage(from=callsign, text=<controllerInfo>)`
- [x] `RequestClientInfo(callsign)` — replies with client name/version/rating/connect-time
- [x] `RequestClientVersion(callsign)` — replies with "ClientName Version" one-liner
- [x] `KillClient(victim, message?)` — supervisor-rating check; pushes `HandleSessionEnded(isForcible=true)` and closes the socket

### Navigation

- [x] `GenerateFrd(GeoPoint)` — `FrdResolver.ToFrd` over the navigation database: the fix name within 0.1 NM, else `{fix}{radial:D3}{dist:D3}` within 50 NM, else the empty string (which CRC and vEDST treat as failure); reads no room, so a room-less direct connection answers too

---

## Server → Client (server pushes these to CRC)

### Session Lifecycle

- [x] `SetSessionActive(bool)` — sent on activate/deactivate
- [x] `HandleSessionStarted(SessionInfoDto)` — pushed after StartSession response (`CrcClientState.Session.cs:84,602-613`)
- [x] `HandleSessionEnded(reason, isForcible)` — pushed on EndSession (`CrcClientState.Session.cs:563,615-626`); `isForcible=true` path awaits KillClient (Bucket B)
- [x] `HandleFsdConnectionStateChanged(bool)` — pushed on StartSession as `true` (`CrcClientState.Session.cs:83,590-600`); yaat-server has no FSD bridge, so never flips

### Open Positions

- [x] `ReceiveOpenPositions(Topic, List<OpenPositionDto>)` — initial data on subscribe + activate/deactivate
- [x] `DeleteOpenPositions(Topic, List<string>)` — wired into `EndSession`, `CloseSecondaryPosition`, WebSocket disconnect (primary + secondary entity IDs), and primary position change when the entity ID differs

### Flight Plans

- [x] `ReceiveFlightPlans(Topic, List<FlightPlanDto>)` — per-tick broadcast + initial data; now includes Clearance + HoldAnnotations + TdlsDumped from AircraftState
- [x] `DeleteFlightPlans(Topic, List<string>)` — aircraft removal

### STARS

- [x] `ReceiveStarsTracks(Topic, List<StarsTrackDto>)` — per-tick broadcast + initial data; VoiceType from AircraftState
- [x] `DeleteStarsTracks(Topic, List<string>)` — aircraft removal / coast-out
- [x] `ReceiveStarsLineNumbers(Topic, List<StarsLineNumberDto>)` — per-tick broadcast (`CrcBroadcastService.cs` + `StarsLineNumberAssigner.cs`)
- [x] `DeleteStarsLineNumbers(Topic, List<string>)` — aircraft removal
- [x] `ReceiveStarsShortTermConflicts(Topic, List<StarsShortTermConflictDto>)` — event-driven; detector is `ConflictAlertDetector` in Yaat.Sim, fan-out at `CrcBroadcastService.BroadcastConflictAlertsAsync`
- [x] `DeleteStarsShortTermConflicts(Topic, List<string>)` — paired with detector
- [x] `ReceiveStarsReadoutArea(StarsReadoutAreaDto)` — direct-push helper on `CrcClientState` (`SendStarsReadoutAreaAsync`); the flight-plan and STARS command handlers push their echo lines through it
- [x] `ReceiveStarsCoordinationLists(Topic, List<StarsCoordinationListDto>)` — coordination channel broadcasts with status/expiry
- [x] `ReceiveStarsConsolidationItems(Topic, List<StarsConsolidationItemDto>)` — consolidation hierarchy broadcasts

### ERAM

- [x] `ReceiveEramTargets(Topic, List<EramTargetDto>)` — per-tick broadcast + initial data
- [x] `DeleteEramTargets(Topic, List<string>)` — aircraft removal
- [x] `ReceiveEramDataBlocks(Topic, List<EramDataBlockDto>)` — per-tick broadcast + initial data
- [x] `DeleteEramDataBlocks(Topic, List<string>)` — aircraft removal
- [x] `ReceiveEramTracks(Topic, List<EramTrackDto>)` — per-tick + initial data; per-client DTO conversion so `OnFrequencySectorIds` reflects each subscriber's sector
- [x] `DeleteEramTracks(Topic, List<string>)` — aircraft removal
- [ ] `DeleteEramTargetHistoryEntries(Topic, List<string>)` — history is a UDP stream per vNAS convention; deferred (Bucket F)
- [x] `ReceiveEramRouteLines(Topic, List<EramRouteLineDto>)` — event-driven (QU / RD); initial data on subscribe
- [x] `DeleteEramRouteLines(Topic, List<string>)` — paired with QU/RD toggle-off
- [ ] `ReceiveEramCrrGroups(Topic, List<EramCrrGroupDto>)` — CRR creation path unresolved
- [ ] `DeleteEramCrrGroups(Topic, List<string>)` — same
- [x] `ReceiveEramSectorConfiguration(Topic, EramSectorConfigurationDto)` — event-driven after `SetEramSectorConfiguration`
- [x] `ReceiveEramShortTermConflicts(Topic, List<EramShortTermConflictDto>)` — `EramConflictDetector`, published by `TickProcessor.ProcessEramConflictAlerts`; a CO-suppressed alert is withheld
- [x] `DeleteEramShortTermConflicts(Topic, List<string>)` — cleared, CO-suppressed, and rewind-resync ids

### ASDEX

- [x] `ReceiveAsdexTargets(Topic, List<AsdexTargetDto>)` — per-tick broadcast + initial data
- [x] `DeleteAsdexTargets(Topic, List<string>)` — aircraft removal
- [x] `ReceiveAsdexTracks(Topic, List<AsdexTrackDto>)` — per-tick broadcast + initial data; VoiceType from AircraftState
- [x] `DeleteAsdexTracks(Topic, List<string>)` — aircraft removal
- [x] `ReceiveAsdexSafetyLogicConfiguration(Topic, AsdexSafetyLogicConfigurationDto)` — one DTO (not a list, as CRC binds it) for the subscribing facility, sent before the ack on subscribe, on a display's push echo and on every scenario load for each seeded ASDE-X facility (`AsdexSafetyLogicSeed.Build`); runway ids are the facility's own pair ids (`28R-10L`), all open, on the runway configuration the active runways select (SFO `L28D01`; empty, i.e. LIMITED, for a facility with none), republished on a live active-runway change and when a tower position's arrival-alert inhibit lapses, through `RoomHost.OnAsdexSafetyLogicConfigsChanged` (`CrcBroadcastService.cs`, `CrcClientState.Asdex.cs`, `ScenarioLifecycleService.cs`)
- [x] `ReceiveAsdexHoldBars(Topic, List<AsdexHoldBarDto>)` — per facility, on that facility's `AsdexHoldBars` topic only. A subscribe gets the whole set with each bar's status when the facility is the loaded layout's airport (the empty list otherwise); later changes and a rewind, restart, recording load or unload resync go out as upserts of whole bars.
  CRC draws only the Active bars from the DTO's `Points`, upserts by id and never deletes a bar, so a bar once sent is only ever set Suppressed. The bars are synthesised from the ground layout, not read from a video map (see [crc-display-state.md](crc-display-state.md), safety-logic section)
- [x] `ReceiveAsdexAlerts(Topic, List<AsdexAlertDto>)` — per facility, on the raising facility's `AsdexAlerts` topic only; `RunwayIds` are single ends, and the aural sequence and `MessageLines[0]` name the end the claimant is using, the claimant ranked by role: a low arrival (airborne within 300 ft of the field), then a departure lined up or rolling, then any other aircraft, alignment breaking ties (the pair id when no claimant is held)
- [x] `DeleteAsdexAlerts(Topic, List<string>)` — paired with the detector, same per-facility topic
- [x] `ReceiveAsdexTempDatas(Topic, List<AsdexTempDataDto>)` — initial + event-driven (`CrcClientState.Asdex.cs`)
- [x] `DeleteAsdexTempDatas(Topic, List<string>)`
- [x] `ReceiveAsdexTempDataPresets(Topic, List<AsdexTempDataPresetDto>)` — initial + event-driven
- [x] `DeleteAsdexTempDataPresets(Topic, List<string>)`

### Tower Cab

- [x] `ReceiveTowerCabAircrafts(Topic, List<TowerCabAircraftDto>)` — per-tick broadcast + initial data; VoiceType from AircraftState
- [x] `DeleteTowerCabAircrafts(Topic, List<string>)` — aircraft removal
- [x] UDP `EntityUpdate` for `TowerCabAircraft` (union tag 24, topic `[10, airport, nil, nil]`, integer `VoiceType`) — a UDP-registered subscriber gets an aircraft's position changes over UDP, as vNAS sends them; new aircraft, the 10 s resend, deletes and the subscribe snapshot stay on the hub, and an unregistered subscriber or a failed send falls back to the hub.

  Tower Cab 3D registers as a negotiated joiner (negotiate, then `?id=` plus `?access_token=`; [vatsim-auth.md](./vatsim-auth.md)), keyed by its own negotiate id
  With no CRC session of its CID to join, `GetSessions` offers it a synthetic `room:<roomId>` session for the room its CID joined most recently and `JoinSession` on it attaches the connection to that room (and lists it in Room Members); `HandleSessionStarted` is pushed when the CID joins a room, and `HandleSessionEnded` with "Session left the room" (leave, disconnect, switch; `isForcible` false), "Room closed" (false) or "Removed from the room" (true, a kick of its CID, which bans the CID from the room, so it is not offered or attached to it until an instructor pull clears the ban; it is then offered the CID's next room, if any). See [vatsim-auth.md](./vatsim-auth.md).

### Ground Targets

- [x] `ReceiveGroundTargets(Topic, List<GroundTargetDto>)` — per-tick broadcast (`CrcBroadcastService.cs` + `DtoConverter.ToGroundTarget`)
- [x] `DeleteGroundTargets(Topic, List<string>)`

### Flight Strips

- [x] `ReceiveStripItems(Topic, List<StripItemDto>)` — `StripBroadcaster.cs` fan-out on every strip mutation
- [x] `ReceiveFlightStripsState(Topic, FlightStripsStateDto)` — initial state on subscribe + full broadcasts on change

### Messaging

- [x] `ReceiveServerMessage(string)` — `CrcClientState.SendServerMessageAsync`, the single path (queued before the handshake, flushed after it). Sent from "SERVER" as "You were kicked from this room. Wait for an instructor to pull you back in." (`TrainingRoom.KickedFromRoomMessage`) to a CRC client whose CID is kicked and has no bindable room, once right after the handshake, and by `TrainingHub.KickMember` to each CRC client the kick unbinds
- [x] `ReceiveServerError(string)` — helper method available on CrcClientState
- [x] `ReceivePrivateMessage(TextMessageDto)` — routed from SendPrivateMessage
- [x] `ReceiveAtcMessage(TextMessageDto)` — routed from SendAtcMessage
- [x] `ReceiveWallopMessage(TextMessageDto)` — routed from SendWallopMessage
- [x] `ReceiveBroadcastMessage(TextMessageDto)` — routed from SendBroadcastMessage
- [x] `ReceiveVnasBroadcastMessage(TextMessageDto)` — routed from SendVnasBroadcastMessage
- [x] `ReceiveRadioMessage(RadioMessageDto)` — routed from SendRadioMessage

### NEXRAD

- [x] `ReceiveNexradData(Topic, NexradDataDto)` — WMS fetch (default; `Nexrad:Enabled=false` is the offline kill-switch) from NOAA opengeo `conus_cref_qcd`, refreshed and broadcast every 5 min, pushed at once on weather load, clear, rewind, recording load and a scenario load or unload (which also fetches the new ARTCC's picture when the one held is older than that); rooms with no weather or live weather get the picture, authored preset weather gets the empty sentinel

---

## Priority Roadmap

### Completed

- [x] Session lifecycle (EndSession, nil-ack stubs for JoinSession/LeaveSession/GetSessions)
- [x] Session lifecycle pushes (HandleSessionStarted, HandleSessionEnded, HandleFsdConnectionStateChanged)
- [x] Nil-ack stubs (SetFrequencies, SetControllerInfo, RequestControllerInfo, etc.)
- [x] Simple data handlers (GetRealName, GetVfrFlightPlanRemarks, SetVoiceType, TdlsDump, GenerateFrd)
- [x] Flight plan mutations (Create/Amend, RequestNewBeaconCode, SendClearance, HoldAnnotations)
- [x] Messaging pipeline (6 send handlers + CRC-to-CRC routing)
- [x] ASDEX management (13 handlers + room state + temp data/preset/safety-config broadcasts)
- [x] Flight strips (7 handlers + room state + ReceiveStripItems/FlightStripsState broadcasts)
- [x] Ground targets broadcast (per-tick)
- [x] Auto-track airports + secondary positions (6 handlers)
- [x] AircraftState fields (VoiceType, TdlsDumped, HoldAnnotation*, Clearance*)
- [x] BeaconCodePool (room-scoped octal code assignment)
- [x] DtoConverter updates (VoiceType, TdlsDumped, Clearance, HoldAnnotations)
- [x] STARS line numbers broadcast (per-tick)
- [x] STARS short-term conflict detection + broadcast

### Bucket B — Session/Info quick wins (done)

- [x] Capture missing `StartSession` fields (`ClientName`, `ClientVersion`, `SysUid`, `ControllerInfo`, `NetworkRating`, `ConnectedAtUtc`) in `ParseStartSessionArgs`
- [x] `CrcClientManager.FindByPositionCallsign` helper (shared by info requests + KillClient)
- [x] `SetControllerInfo` — real storage handler (unblocks `.atis` dot-command)
- [x] `RequestControllerInfo` / `RequestClientInfo` / `RequestClientVersion` — reply via `ReceivePrivateMessage`
- [x] `SetFrequencies` — storage-only handler
- [x] `ChangeActiveEramPosition` — clone of STARS analogue; shared body in `HandleChangeActivePosition`
- [x] `KillClient` — supervisor-rating check + forcible session end
- [x] `DeleteOpenPositions` — wired into WebSocket disconnect, `CloseSecondaryPosition`, position-change

### Bucket C — Easy broadcast stubs (done)

- [x] `ReceiveNexradData` — empty-sentinel broadcast on subscribe
- [x] `ReceiveStarsReadoutArea` — direct-push send helper
- [x] `ReceiveAsdexHoldBars` — the facility's whole set with Active / Suppressed status on subscribe, then upserts of the bars whose status changed

### Bucket D — ERAM milestone MVP (done)

- [x] `Hubs/CrcClientState.Eram.cs` scaffolding + dispatch entries
- [x] `AircraftEramState` (`AircraftState.Eram`) ERAM fields: per-sector `SectorDisplays` (`EramSectorDisplay`: `LeaderDirection`, `LeaderLength`, `IsDwellLocked`, `IsFourthLineSuppressed`), `OnFrequencySectorIds` (the VCI indicator), `InterimAltitude`, `LocalInterimAltitude`, `ProcedureAltitude`, `ControllerEnteredAltitude`
- [x] `TrainingRoom.EramState` (`EramRoomState`) — sector config, route lines, quicklook sets, RD toggles
- [x] `CrcVisibilityTracker.IsVisibleOnEram` predicate (the Sim's coverage hysteresis side, `AircraftEramState.IsVisibleOnEramCoverage`, else the stateless `DisconnectCoastRules.IsVisibleOnEram` floor check; a frozen or QT-coasted track is always visible)
- [x] `ProcessEramMessage` MVP verbs: QN, QF, QL, RD, QU
- [x] `SetEramSectorConfiguration` handler + per-sector broadcast
- [x] `ToggleEramDwellLock` handler
- [x] `ReceiveEramTracks` / `DeleteEramTracks` per-tick stream
- [x] `ReceiveEramSectorConfiguration` event-driven broadcast
- [x] `ReceiveEramRouteLines` / `DeleteEramRouteLines` (driven by QU/RD)

### Bucket E — ERAM expansion (partial)

- [x] Mutation verbs: QT, QZ, QQ, QR, QS
- [x] QP (pointout initiate/accept) — wired via `DispatchQp`; initiate form creates a new `EramPointoutState`, accept form flips `IsAcknowledged`
- [x] `ClearEramPointout` — real handler in `CrcClientState.cs` (receiver-sector ownership check + flip both cleared flags)
- [ ] `ReceiveEramCrrGroups` / `DeleteEramCrrGroups` + `SetEramCrrGroupColor` + `ClearOrDeleteEramCrrGroup`
  - CRR group creation path unresolved — dispatched as nil-ack stubs; prototype test-only hook requires a live CRC wire trace

### Bucket F — Deferred (upstream-blocked)

- [x] Real NEXRAD fetch — `WmsNexradProvider` + `NexradRefreshHostedService` wired by default (5 min cadence, NOAA opengeo WMS, authored-preset-weather gate); `Nexrad:Enabled=false` is the offline kill-switch
- [x] `ReceiveAsdexAlerts` / `DeleteAsdexAlerts` — `AsdexSafetyLogicDetector` in Yaat.Sim (closed-runway / occupied / opposite-direction / converging / taxiway-landing, with only closed-runway raised while the facility's runway configuration is LIMITED; per-tick `SimulationEngine.TickAsdexAlerts`, the diff broadcast by `RoomHost.OnAsdexAlertsChanged`)
- [x] ASDE-X + SAID target history trails — `DtoConverter.BuildSurfaceHistory` from `AircraftState.PositionHistory` (newest-first, cap 5)
- [x] Coasted/dropped surface tracks on disconnect — `SurfaceCoastStore`; 45 s coast/drop per `asdex.md` (individual removals only; bulk wipes hard-delete)
- [x] SAID surface display vertical limit — 2,500 ft AGL field-relative (`CrcVisibilityTracker`)
- [x] ERAM short-term conflict detection + broadcast (`EramConflictDetector`; see [conflict-and-visual-detection.md](./conflict-and-visual-detection.md))
- [x] ERAM target history UDP stream (`EramTargetHistoryEntryDto`, union tag 13); `DeleteEramTargetHistoryEntries` is still open (above)
- [ ] ASDE-X safety-logic parity beyond the hold bars: runway-configuration gating, and use of the positions and the arrival-alert inhibit are missing (see [plans/asdex-safety-logic-parity.md](plans/asdex-safety-logic-parity.md))
- [ ] Remaining Bucket E items (QP pointouts, CRR lifecycle)

---

## Summary

| Category | Implemented | Stubbed | Missing |
|----------|:-----------:|:-------:|:-------:|
| Session management | 8 | 0 | 0 |
| Position management | 9 | 0 | 0 |
| Subscriptions | 2 | 0 | 0 |
| STARS commands | 1 (rich) | 0 | 0 |
| ERAM commands | 4 | 2 | 0 |
| Flight plan ops | 9 | 0 | 0 |
| Messaging | 6 | 0 | 0 |
| ASDEX management | 13 | 0 | 0 |
| Flight strips | 7 | 0 | 0 |
| Info requests | 5 | 0 | 0 |
| Navigation | 1 | 0 | 0 |
| **Client→Server total** | **65** | **2** | **0** |
| Server→Client broadcasts | 44 | 0 | 9 |

**Client→Server:** 2 remaining stubs are ERAM CRR group-color + CRR delete, blocked on the unresolved CRR creation path (no creation hub method; requires a live CRC wire trace).

**Server→Client broadcasts remaining:** ERAM CRR groups Receive/Delete (2), ERAM target history UDP Delete (1). ASDE-X Safety Logic alerts (`ReceiveAsdexAlerts`/`DeleteAsdexAlerts`) and hold bars (`ReceiveAsdexHoldBars`) ship; the remaining items are upstream-blocked.

**ProcessStarsCommand detail:** IC, TC, Handoff, Implied (9 sub-ops), MultiFunc (CONS/DECON), Coordination (stub)
