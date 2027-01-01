# CRC Display State & Broadcast

> Read this before touching `CrcClientState`, `CrcBroadcastService`, `CrcVisibilityTracker`, `DtoConverter`, or any `CrcDtos*.cs` file. Adding fields to ERAM/STARS/ASDEX/TowerCab data without following the contract here leads to silent gaps where mid-session subscribers don't see state.
>
> For the consolidation hierarchy and per-track shared display state (STARS/ERAM pointouts, consolidation ownership) that rides these topics, see [track-sharing-and-consolidation.md](track-sharing-and-consolidation.md).

## Architecture in one diagram

```
                    ┌────────────────────────────────────────┐
                    │ AircraftState  +  RoomEngine (Sim)     │
                    └─────────────────┬──────────────────────┘
                                      │
                  ┌───────────────────┼─────────────────────┐
                  ▼                   ▼                     ▼
          DtoConverter.To*     CrcVisibilityTracker    PositionRegistry
          (per-DTO mapping)    (visibility + coast)    (TCP attendance)
                  │                   │                     │
                  └───────┬───────────┴──────────┬──────────┘
                          ▼                      ▼
                  CrcBroadcastService.BroadcastUpdates / Broadcast<Topic>
                                  │
                                  ▼   (MessagePack, SignalR Receive*)
                       per-CrcClientState subscribers
```

CRC clients connect over a separate WebSocket (not the YAAT SignalR hub). YAAT's own clients use JSON; CRC uses MessagePack. The same `RoomEngine` / `AircraftState` feeds both.

## `CrcClientState` — per-connection identity & subscription

(`yaat-server: src/Yaat.Server/Hubs/CrcClientState*.cs`)

Split across many partial classes (`CrcClientState.cs`, `CrcClientState.Session.cs`, `CrcClientState.Stars.cs`, `CrcClientState.Eram*.cs`, `CrcClientState.Asdex.cs`, `CrcClientState.FlightPlan.cs`, `CrcClientState.Strips.cs`, `CrcClientState.Messaging.cs`, `CrcClientState.Secondary.cs`, `CrcClientState.Info.cs`).

Per-connection fields:

- `_clientId` — GUID prefix used as a token.
- `_cid` — VATSIM CID (resolved during the negotiate handshake from `CrcNegotiateTokenStore`).
- `_artccId`, `_currentPositionId` — position context.
- `_displayName`, `_realName` — controller identity.
- `_isActive` — session activation flag.
- `_subscribedTopics`, `_subscriptions` — subscription state.
- `_roomEngine` — the room this client is attached to (`null` while in lobby).
- `_sysUid` — signed 32-bit hash, **not** the CID. CRC computes this client-side; we just trust it.

## Topics

A topic is a subscription channel keyed by `(Name, FacilityId, Subset?, SectorId?)`.

A client holds each topic once: a repeat `Subscribe` for a topic it already holds (CRC sends one on every reconnect) replaces the entry rather than adding a second, which would double every per-subscription broadcast, and moves it to the end, since the ERAM conflict sector is read from the last `EramDataBlocks` entry; the repeat is still acknowledged with the topic's initial snapshot (`CrcClientState.AddSubscription`).

Subscribers receive `Receive<Topic>` (updates) and `Delete<Topic>` (removals). Categories:

- **Position / Consolidation**: `OpenPositions`, `StarsConsolidation`. The Controller List's handoff string depends on the viewer: the topic's facility is CRC's primary facility, and `CrcBroadcastService.BuildOpenPositionsData` (and the single-position build in `CrcClientState.Session.cs`) resolves it with `ArtccConfigService.ResolveOpenPositionsViewer`: a STARS viewer for a facility with a STARS configuration, else an ERAM viewer for an ERAM center (the ARTCC's own or another's), null for neither. `ArtccConfigService.BuildOpenPositionDto` gives a position whose TCP belongs to another STARS facility, one the viewer facility's `starsHandoffIds` lists, the interfacility handoff ID (`ArtccConfigResolver.FormatStarsHandoffId`: handoff number, subset, sector, so FAT sees NCT's 1M as `11M`, a tower on its parent TRACON's TCP by the TRACON's number, a ZLA BFL position as `21N`) as its only valid handoff string. An own-facility position, a facility the viewer lists no number for and an unresolved TCP keep the bare `{subset}{sectorId}`. An ERAM position is `C{sector}` for a STARS or unresolved viewer; an ERAM viewer sees it as the bare sector id (`14`) inside its own ARTCC, as the center's letter plus the sector (`L25`) for a neighbouring center's, and as `C{sector}` when no letter is known. `ValidHandoffStrings` for an ERAM position stay `C` and the sector.

  The one ERAM-viewer exception for a TCP: when the viewer's ERAM configuration gives the TCP's STARS facility a `singleCharacterStarsId`, the primary is that letter and the TCP (ZOA sees NCT's 1M as `Q1M`, FAT's 1F as `F1F`), and the sector, the TCP and the lettered form are all valid.
- **STARS**: `StarsTracks`, `StarsLineNumbers`, `StarsShortTermConflicts` (ATPA), `StarsCoordination`.
- **ERAM**: `EramTargets`, `EramDataBlocks`, `EramTracks`, `EramSectorConfiguration`, `EramRouteLines`, `EramShortTermConflicts`, `EramCrrGroups`.
- **ASDEX**: `AsdexTargets`, `AsdexTracks`, `AsdexTempData`, `AsdexTempDataPresets`, `AsdexSafetyLogicConfiguration`, `AsdexHoldBars`, `AsdexAlerts`.
- **SAAB SAID** (CRC 2.17 surface display — ASDE-X family, minus alerts/safety-logic/hold-bars): `SaabSaidTargets`, `SaabSaidTracks`, `SaabSaidTempData`, `SaabSaidTempDataPresets`. The track DTO adds a `HasFlightPlanData` flag (Key 2) that CRC never reads (an unidentified track is decided by a null `BeaconCode`, see "SAAB SAID surface display"); facility config is the nested `saidConfiguration.saabConfiguration` shape and carries no range/ceiling (defaults to the ASDE-X 15 nm / 1500 ft).
- **Tower Cab / Ground**: `TowerCabAircraft`, `GroundTargets`.
- **Flight data**: `FlightPlans`, `FlightStrips`.
- **Weather**: `NexradData`.

## Broadcast triggers — `CrcBroadcastService.cs`

Two broadcast modes:

### Periodic — `BroadcastUpdates`

Runs once per sim-second after PostPhysics ([tick-loop.md](tick-loop.md)). For each aircraft:

1. `CrcVisibilityTracker.Evaluate` decides STARS visibility, coast phase, Tower Cab visibility, ground-target status, and diffs the Sim's ASDE-X / SAID membership into per-airport transitions.
2. `DtoChangeFlags` from per-aircraft change tracking (duplicate beacon codes, ATPA, etc.) coalesce with fingerprint changes.
   - **Surface history trail.** The ASDE-X and SAID target fingerprints (`AsdexTargetFingerprint`, `SaidTargetFingerprint` in yaat-server's `AircraftChangeTracker`) carry a `PositionHistoryToken`: the count and an FNV-style hash of the newest `DtoConverter.SurfaceHistoryMaxPoints` (5) `PositionHistory` samples, which are exactly the dots CRC draws from `HistoryLocations` (CRC keeps no trail of its own).

     A stopped target still gains a sample every `PositionHistorySampleSeconds`, so it is re-sent while those dots shift, and goes quiet once all five sit on the same spot. A sample that moves only the part of the buffer CRC is never sent does not re-send the target. Regression: yaat-server `ChangeDetectionTests`.
3. For each subscription that overlaps, emit either an update payload or a delete.

### Event-driven

Triggered by specific state changes:

| Helper | When it fires |
|---|---|
| `BroadcastOpenPositionsAsync` | RegisterPosition / SetPositionActive / disconnect |
| `BroadcastStarsConsolidationAsync` | position registry changes (TCP attendance); the bound room's whole coordination topic follows, since CRC builds list items only on a coordination push |
| `BroadcastConflictAlertsAsync` | a STARS conflict alert opens, clears, is `CASUP`-suppressed or restored; reaches each `StarsShortTermConflicts` topic whose facility owns one aircraft of the pair or is a child STARS facility of an owner |
| `ReconcileConflictOwnersAsync` | every wall tick, each room with an open alert, paused rooms included (`RoomTickLoopService.ReconcileConflictAlertOwnersAsync`): a handoff, assume or drop on an open STARS or ERAM alert deletes it from a facility that no longer sees it and sends it to one that now does |
| `BroadcastCoordinationAsync` | coordination list / tower list changes (a line number assigned or released for a listed aircraft re-pushes only the training hub's lists, not this topic) |
| `BroadcastDeletesAsync` / `BroadcastStarsDeletesAsync` | aircraft departure |
| `BroadcastEramSectorConfigurationAsync` | targeted facility update |
| `BroadcastNexradDataAsync` | each NEXRAD refresh; a weather load, clear, rewind or recording load; a scenario load or unload, and the fetch it asks for (empty data clears the picture) |
| `BroadcastToTopicSubscribersAsync` | generic by topic + facility filter |
| `BroadcastToCrcClientsAsync` | room-wide with optional client/callsign filter |

### Rewind / recording-load resync

A timeline scrub (`RewindAsync` / `RewindFromSnapshotAsync`) or recording load (`LoadRecordingAsync` / `LoadRecordingArchiveAsync`) clears the world and rebuilds it at the target time. Because CRC is **additive**, the `RoomEngine` wrappers around those four operations capture the callsigns present *before* the reload and, on success, call `BroadcastDeletesAsync` for each (`ResyncCrcAfterReload`) so tracks not active at the target time don't linger on STARS / Tower Cab.

They also re-broadcast `BroadcastOpenPositionsAsync` + `BroadcastStarsConsolidationAsync` so the owning-sector display matches the restored state. Aircraft present at the target time are re-added by the next periodic broadcast — the reload clears the change tracker, forcing a full re-send. `BroadcastDeletesAsync` also purges that callsign's `room.CrcVisibility` state, so a wholesale world swap doesn't leave stale "visible on STARS / Tower Cab" flags.

The conflict-alert topics are additive and event-diff only, so a reconstruction resyncs them too: `RecordingManager.ResyncEngineStateAsync` takes the alert ids the engine held before the teardown (`PriorEngineView.ConflictIds` / `EramConflictIds`), deletes them, then republishes every alert the rebuilt engine holds that no `CASUP` / `CO` suppressed (`ResyncConflictAlertsAsync` for `StarsShortTermConflicts`, `ResyncEramConflictsAsync` for `EramShortTermConflicts` through the §377 facility gate). The same resync clears `TrainingRoom.LastBroadcastConflictSignature` and calls `TickProcessor.BroadcastConflictAlertsIfChanged`, which sends the training hub's `ConflictAlertsChanged` once (the reconstruction itself sent none, and a paused room has no tick to do it).

The ASDE-X hold-bar topic is upsert-only too, so the same resync re-sends every facility's whole bar set and sets Suppressed the bars the abandoned run had lit (`ResyncAsdexHoldBarsAsync`, from `PriorEngineView.LitHoldBars`); see "Hold bars" in the safety-logic section.

A `CASUP` or `CAINH` before the target time therefore holds, and one after it is undone (pins: `StarsConflictAlertPlaybackTests`, `EramConformanceCoTests`).

While the room replays a tape, a CRC write (STARS or ERAM entry, strips, clearance, hold annotation, CRR, ASDEX, SAID) is refused and never takes control: a STARS entry shows `ROOM REPLAYING`, an ERAM entry the coined `YaatRoomReplaying` error, and a handler with no error path back to CRC logs the refusal (`CrcClientState.LogIfRefused`). Only a YAAT Scope viewer's entry takes control (`CrcClientState.Takeover`); readouts still work (pin: `PlaybackCrcRefusalTests`).

A STARS alert is shown to a `StarsShortTermConflicts` topic only while that topic's facility owns one aircraft of the pair or is a child STARS facility of an owner (`ConflictAlertVisibility`; ordinal facility compare; `ArtccConfigResolver.StarsViewingFacilities` lists an owner and its descendants with a facility-level STARS configuration or a STARS position, so OAK sees NCT's pairs but NCT does not see OAK's); a pair no STARS facility owns is shown to nobody, and Detection and the AI controllers still see it. Every STARS conflicts topic a client holds is served, so a client displaying two facilities gets each one's alerts on its own topic; deletes go unfiltered to all of them. The initial data and the owner reconcile use the same judge, and a facility that sees the alert before and after a change of hands gets nothing, so CRC's tone is not re-armed.

What each ERAM session is shown also follows the room's conflict-alert settings (`CA`, read back with `RK`): `EramRoomSettings` in the Sim holds each facility's CA and MCI function and the sectors whose CA or MCI display is off.

Detection and the AI controllers see every alert; `CrcBroadcastService` filters the `EramShortTermConflicts` topic, the FDB conflict flash and the MCI intruder's CDB per client by one sector, the client's `EramDataBlocks` subscription sector (else its acting sector), since CRC subscribes the conflicts topic facility-only.

A settings change, or a client whose data-block sector moves, deletes what that client held and re-sends what it is now shown; an alert that turns from a CA pair into an MCI pair or back is deleted and re-added through the filter, and the settings are part of the data-block re-send key (pins: `CrcEramConflictSettingsTests`).

CRC has no ERAM view for sector messages or significant weather, so both arrive as private messages. `SM` stores one message per (facility, sector) in the Sim's `EramSectorMessages` (recorded as `RecordedEramRoomEntry` `SM {sector} {text}` / `SMDE {sector}`, snapshotted as `ServerSnapshotDto.EramSectorMessages`) and pushes it from `SECTOR <sender sector>` to every session acting as an addressed sector; `SM` reads the entering sector's message back into the Response Area and `SM DE` clears it.

`SW` stores nothing and pushes each `>>`-separated line as its own message from `SIGWX` to every ERAM session of the sender's facility, since CRC's chat does not break lines. Each push is recorded once as `RecordedChat` and shown as a chat line in the instructor terminal, live and on playback alike; replay never re-sends it to CRC, and direct connections (vEDST) get no push (pins: `CrcEramSectorMessageTests`).

Every ERAM message a CRC client enters is echoed to the instructor terminal, as STARS commands are (`CrcClientState.Eram.cs` `BroadcastEramEcho`, through `BroadcastStarsAction`): `[CRC] {owner} {verb}: {operands}` when accepted, `[CRC] {owner} {verb} rejected ({feedback}): {operands}` when refused, the command line only for a readout (never the Response Area text), and `[CRC] {owner} ERAM: {operands}` for an implied command (a lone data-block click echoes the picked callsign).

A picked aircraft fills the terminal's Callsign column, as the STARS echo does. An empty message, or one from a client with no resolved position, echoes nothing. Unlike an applied STARS track action's Command line (below), it is live-only: nothing enters the terminal log, so a recording or bundle does not carry it (pins: `EramTerminalEchoTests`).

An applied CRC or Scope STARS track action or data-block edit on an aircraft (handoff and its accept or cancel, point-out, CA inhibit or acknowledge, ghost, coordination) writes a `Command` terminal line instead of its success System row: initials `[CRC] {tcp}` or `[SCOPE] {tcp}`, text the canonical command without its `AS` prefix (`HO 4U`, `DROP`). `RoomEngine.RecordAndDispatch` writes it from the `CrcWriter.EchoSource` the handler's `Writer` carries, so the line is recorded and replay shows it as a CRC bubble. A datablock reposition (`RPOSLOC`, `RPOSMOVE`) keeps its System row, and a refused action, a verb with no callsign and the tracks dropped when a secondary position is released write no Command line (pins: `CrcTrackActionTerminalLineTests`).

The reconstruction runs under `room.IsBroadcastSuppressed = true` for the whole teardown→rebuild window, and `BroadcastUpdatesAsync` **skips suppressed rooms** (mirroring `DetectChanges`).

This is load-bearing: the reload briefly repopulates the world with the *full initial scenario* before restoring the target snapshot, and the periodic CRC broadcast runs outside the tick gate — without the skip it would snapshot that transient world and push `ReceiveStarsTracks` adds for aircraft absent at the target time.

Those additive tracks are never deleted (the aircraft is gone from the world, so `EvaluateSnapshot` never processes it again), so they survive as STARS ghost tracks until the CRC client reconnects and `BuildInitialData` rebuilds from the live snapshot.

### Initial data on subscribe

`CrcClientState.HandleSubscribe` calls `BuildInitialData(topic, _roomEngine)` so newly-subscribed clients see the current snapshot of that topic, not just future deltas. **If you forget to extend the initial-data builder when adding a field, mid-session subscribers won't see it until the next change.** This is the biggest footgun — see "Adding fields" below.

The build reads room state the tick thread writes, so it always runs under the room gate: a bound client's `Subscribe` arrives through `HandleInvocation`, which dispatches every invocation inside `room.GuardAsync`, and a lobby client's replay when it binds (`TryBindToRoom` → `SendInitialDataForSubscriptionsAsync`) takes the gate once per topic around the surface temp-data seed and the build, then sends outside it.

The gate is not re-entrant, so `TryBindToRoom` must never be called from inside `GuardAsync`, and `HandleSubscribe` must never take it.

A client unbound or rebound while its replay waits for the gate replays nothing more (pins: `CrcBindTickGateTests`). **Accepted race:** a client (a joiner or a primary) that subscribes between `TryBindToRoom`'s engine swap (`CrcClientState.cs` ~:207) and the start of its replay loop (~:230-243) gets that topic's initial data twice, once from its own `Subscribe` and once from the replay.

It is left as is: the window is a few synchronous lines needing a second thread inside it, the duplicate is the same set sent twice, and closing it needs a per-topic sent marker (a snapshot taken before the swap would instead lose a subscribe made between snapshot and swap).

A track's `AircraftCrcState.VisibleAsdexAirports` / `VisibleSaidAirports` hold the Sim's surface membership as the last evaluation saw it (immutable sets, replaced by reference on every `Evaluate*` write). They are only the "previous" side of the diff: the disconnect path (`BroadcastDisconnectAsync`) reads no tracker set, it reads the Sim's registered coast (`room.ActiveScenario?.DisconnectCoasts[callsign]`).

## DTO mapping — `DtoConverter.cs`

Pure transformations from internal state to wire DTOs:

- `ToStarsTrack(ac)` — `AircraftState` → `StarsTrackDto` (coast phase, ATPA targets, owner, line, scratchpads, temp alt, cruise, …). The `AtpaResult` it takes comes from `TrainingRoom.AtpaResults`, the per-wall-tick cache `AtpaEvaluator` fills in `RoomTickLoopService.DetectChanges` (the subscribe-time `BuildInitialData` computes its own via `AtpaEvaluator.Compute`); the same cache feeds the training hub's `AtpaResultsChanged`.
  - `StarsTrackDto.TpaType` (Key 30, CRC's `RemoteTpaType`) is **reserved for the automatic ATPA cone** — it is set only from the server-computed `AtpaResult` cone state via `MapAtpaTpaType`.

    The instructor's manual `JRING`/`CONE` (`ac.Stars.TpaType` + `TpaSize`) is **not** mapped here: it is an instructor-only overlay drawn on YAAT's own Scope (`AircraftStateDto.TpaType`/`TpaSize` → `ScopeRenderer.DrawRings`), never projected to the student's CRC. CRC controllers draw their own manual TPA graphics locally and sync them via shared track state.
- `ToParkedDataBlock(ac)` — STARS Track Reposition (`TRK RPOS`) Form 2: when `ac.DataBlock.Binding == Parked`, the broadcast loop emits a **second** `StarsTrackDto` (id `RPOS{callsign}`, `IsUnsupported`, no surveillance) at the parked location carrying the flight plan, while `ToStarsTrack` renders the aircraft's own track as a bare unassociated LDB (blank `AircraftId`, `Owner = null`).

  `CrcVisibilityTracker` keeps a parked aircraft visible regardless of the floor; `AircraftChangeTracker` fingerprints `DataBlock`, and the broadcast layer deletes the stale `RPOS{callsign}` id on un-park or removal (CRC is additive).
- `ToFlightPlan(ac)` — filed alt/route/clearance.
- `ToEramTarget` / `ToEramTrack` / `ToEramDataBlock` — position-based ERAM symbology. Target and track take an `EramSweptPosition` (the aircraft's last 12 s sweep, below), never the live position. `ApplySectorDisplay` writes the subscriber sector's per-aircraft display onto the block (leader, DRI halo, `IsDwellLocked`, and `SuppressFourthLine` from `EramSectorDisplay.IsFourthLineSuppressed`), for coast blocks too; the local key `AircraftChangeTracker.BuildEramDataBlockLocalKey` holds it, so a toggle on a paused sim re-sends. CRC only blanks the HSF branches of line 4 on it (the DEST/TYPE fallback shows, the HSF indicator stays); it is set by a bare `QS {FLID}`.
- `ToAsdexTarget` / `ToAsdexTrack` — airport range/altitude envelope filtering.
- `ToTowerCab(ac, fieldElev)` — AGL gate.
- `ToStarsConsolidationItem(tcp, …)` — TCP hierarchy plus defaults.
- `ToShortTermConflict`, `ToStarsCoordinationList`, `ToTowerListDto` — multi-aircraft state.

### ERAM target symbol resolution — `ComputeEramSymbolType`

`ToEramTarget(ac, swept, conflictAlertFloorFeet, asrSites)` resolves the radar-target symbol (`docs/crc/eram.md` Table 1) from the
transponder plus the subscribing facility's ERAM config. Precedence:

1. **Standby or Off transponder (`AircraftTransponder.IsNotReplying`; `IsNotReplyingMode` for a mode string, any case) → primary**: `CorrelatedPrimary` when `IsEramCorrelated` (filed and tracked: the track continues, 7110.65 §5-2-10), else `UncorrelatedPrimaryStrong` (filed untracked, or no flight plan). A transponder not replying
   precedes ident (it cannot ident) and nulls `BeaconCode` / `AdjustedAltitude` / `VerticalSpeed`;
   `GroundSpeed` / `GroundTrack` stay (primary radar still gives position). `WasModeCPreviouslyReceived` comes from the
   sim-side `Transponder.HasReportedModeC` latch, so an aircraft that reported Mode C before going standby or off renders CRC's
   "recently lost Mode C" forms — CRC only consults that field when the altitude is null.
2. **Ident** → `IdentingBeacon`, a transient override on any beacon target, correlated or not.
3. **Correlated** = `TrackCorrelation.IsEramCorrelated`: a flight plan and either a track (any owner, on any code, 1200
   included, or not replying; 7110.65 5-4-6e2 NOTE: a tracked aircraft that changes code stays associated) or, with the
   transponder on, the code its flight plan assigned when that is not 1200 (5-2-1b2 NOTE, §5-3-3d: automatic association
   needs a discrete assigned code). 1200 is the non-discrete universal VFR code and never starts a correlation (AIM §4-1-20);
   an untracked filed aircraft squawking another code (after `RANDSQ`) is uncorrelated, as is an unowned live shadow whose rules are UNKNOWN (a YAAT display rule, not ERAM's). Correlated →
   `ReducedSeparation` inside single-sensor ASR coverage, else `CorrelatedBeacon`, so a tracked aircraft that changes to 1200
   never draws `Vfr` or `Mci`.
4. **Uncorrelated** (so never a tracked aircraft) → `Mci` inside the MCI band (`EramConflictDetector.IsMciAltitudeEligible`: the floor below to 99,500 ft, inclusive), 1200 included; outside it `Vfr` for 1200, else `UncorrelatedBeacon` (CRC manual Table 1).

Other target and track fields that follow ERAM rather than the raw state: a standby or off aircraft's ERAM **track** `Altitude` is null too while the track is `Normal` (a frozen or coasting track keeps its snapshot), so CRC draws `X`/`XXX`.

The target's `GroundSpeed` is null at 0 kt (Field E shows speed only when it is nonzero), and `BlinkSpc` blinks for `CrcBroadcastService.EramSpcBlinkSeconds` (30 s) after a special code first appears, from the sim-side `AircraftTransponder.SpcStartedAt` latch (stamped by the `Transponders` spine step, cleared on any code change, snapshotted), with `AircraftChangeTracker.UpdateEramSpcBlinkState` re-sending a stationary target when the blink ends.

ERAM Field B's interim altitude is `Eram.InterimAltitude` only; a STARS temporary altitude never falls into it. The track's `ReachedAssignedAltitude` is the sim-side latch `AircraftEramState.ReachedAssignedAltitude` (spine step `EramVerticalConformance`, see `docs/tick-loop.md`), set only with both the live altitude and that of `AircraftEramState.LastEramSweep` (the live one alone with none) inside the band, so it agrees with the altitude CRC is shown, never recomputed in `DtoConverter`, so a level aircraft that has left its reached altitude shows `-` or `+` rather than an arrow.

Facility config drives two of those splits, so `EramTargets` is recomputed per subscribing facility at send time
(`CrcBroadcastService.ResolveEramTargetConfig` → `ArtccConfigService.GetEramFacilityConfig`, over the raw
`batch.EramTargetAircraft`), the same deferral `EramTrackAircraft` uses:

- **Reduced separation is ASR coverage, not a blanket ≤FL230.** `EramFacilityConfig.AsrSites` (`EramAsrSite { Location,
  Range = 60 NM, Ceiling = 23,000 ft }`): within a site's range *and* at/below its ceiling (7110.65 §5-5-4). A center with no
  ASR sites never renders it. The ≤FL230 line in `eram.md` is the STCA 3/5 NM split — a different code path; do not reuse
  `EramConflictDetector`'s constant here.
- **MCI floor = `EramFacilityConfig.ConflictAlertFloor`**, and 12,500 ft (the SRS INTF default) when a center ships 0 (`EramConflictDetector.ResolveMciFloorFeet`); the ceiling is 99,500 ft (INTC). The same band gates the MCI symbol and ERAM MCI alerts.
- **`BlinkSpc` is the six-code vNAS special-purpose set** {1276 ADIZ, 7400 lost link, 7500, 7600, 7700, 7777 AFIO}
  (`DtoConverter.IsSpc`), not just 7500/7600/7700.

Wire encoding is MessagePack with `[Key(N)]`-attributed records; payloads are written via `MessagePackWriter` and pushed through SignalR `Receive*` invocations.

A client that opens the socket with the SignalR JSON protocol (the vEDST web client) gets the same traffic translated at the socket edge: `CrcJsonTranscoder` turns its JSON invocations into the MessagePack invocations the handlers read and the outbound MessagePack frames into camelCase JSON, for a fixed list of methods and callbacks (anything else is refused inbound and dropped outbound).

Every JSON frame is a WebSocket Text message; MessagePack traffic is unchanged. Both protocols reassemble a message until its end, cap it at 1 MiB (close 1009), send through the connection's `CrcSendQueue` (below), and answer an invocation whose handler throws with an error completion. `Unsubscribe` completes with a nil ack.

vEDST attaches to a CRC controller's session rather than starting its own: it opens the socket **directly** (no negotiate `?id=`, authenticated by `?access_token=`), lists the controller's sessions with `GetSessions`, and calls `JoinSession` on one.

A **joined session** (`CrcClientState.Join.cs`) links the connection to that session, its **primary**, and reads the primary's room, ARTCC, position, display name and ERAM sector through it, so its `Subscribe` gets the primary's FlightPlans, EramTracks and OpenPositions and its ERAM entries act as the primary's position.

It registers no position of its own (attendance and OpenPositions are not double-counted), stays out of the lobby and the room-member lists (except Tower Cab 3D, which is listed as a viewer, never counted — see [vatsim-auth.md](./vatsim-auth.md)), and — like every direct connection — may call only `Subscribe`, `Unsubscribe`, `GetSessions`, `JoinSession`, `LeaveSession`, `GenerateFrd`, `AmendFlightPlan`, `SetHoldAnnotations`, `DeleteHoldAnnotations`, `SendPrivateMessage` and `ProcessEramMessage` (anything else gets an error completion).

`JoinSession` answers with `HandleFsdConnectionStateChanged(true)` and `SetSessionActive`, never `HandleSessionStarted` (vEDST's handler would join again); a repeat join is a plain ack, and `LeaveSession` detaches and clears the joiner's subscriptions. A join starts with no subscriptions, so a rejoin never holds a topic twice.

The primary fans its session events out to its joiners: `SetSessionActive` on each activate and deactivate; a `ReceiveFlightPlans` resend (and a conflict resend when the ERAM sector moves) when it switches between an ERAM and a non-ERAM position; the initial data for the joiner's own subscriptions when it binds to a room; ERAM `SM`/`SW` pushes addressed to its sector; and CRC private messages sent to its callsign.

When the session ends the joiners get `HandleSessionEnded` and are detached: `Session ended` on `EndSession` and `Session left the room` on an unbind, room move or kick to the lobby (both leave the session joinable again), the KillClient reason with `isForcible` true on a kill, and `CRC session disconnected` when the primary's socket closes.

The list is copied and cleared in one lock and a joiner is told only when its link to this primary is the one cleared, so a join racing the end is never detached untold; a join that found the primary just before its `EndSession` is refused (`No session {id} to join`) because `LinkToPrimary` also checks, inside the same lock, that the primary still holds a registered position.

Every send to a joiner is fire-and-forget with its fault logged (pins: `CrcJoinSessionTests`, `CrcJoinFanOutTests`, `CrcEramSectorMessageTests`).

An accepted vEDST `JoinSession` answer is queued, not returned, under the primary's join lock, which the primary's `SetSessionActive` pushes hold too, so the joiner hears the answer and a racing active-state push in the order the state changed.

### The send queue — `CrcSendQueue.cs`

Each connection owns one bounded `CrcSendQueue`, the socket's only writer. The tick loop, a gated dispatch, a hub call and every fan-out (`CrcClientManager.BroadcastAsync`, which skips a client whose queue is closed before building its payload) only enqueue and never wait on a socket; one drain per client sends in enqueue order. The returned task is always complete.

A client is dropped (queue discarded, later enqueues ignored, socket `Abort()` once so the read loop ends and the release runs) when its oldest unsent message is 10 s old, its queue would pass 32 MiB, or one send runs past 30 s. A once-a-second watchdog enforces the send deadline; sends carry no cancellation token, which keeps ManagedWebSocket's uncancellable fast path.

The handshake reply is always the first frame: the queue is held from accept (`HoldSendsUntilHandshake`) and a server message asked for before the handshake holds it too, until the reply goes to the head. Time held does not count toward the 10 s limit.

A reply built under the room gate is queued inside it (`HandleInvocation`), returning null to the read loop, so it goes out after the state it reports and before any later tick's delta; the initial data of `SendInitialDataForSubscriptionsAsync` is queued inside the per-topic gate the same way.

Replies that must be ordered are one write: `StartSession` answers with the InvocationResponse, `HandleFsdConnectionStateChanged(true)` and `HandleSessionStarted`; `EndSession` with a nil ack then `HandleSessionEnded`. A close is a terminal item queued behind earlier messages and waits at most 5 s before aborting.

The accept also sets a per-connection WebSocket keep-alive (15 s interval, 15 s timeout, `CrcWebSocketHandler.CrcAcceptContext`) so a peer whose network vanished is aborted and released about 30 s after its last frame. `ReleaseClient` runs once per connection and closes the queue first, so the dying connection is sent nothing more (pins: `CrcSendQueueTests`, `CrcSendQueueDropTests`, `CrcStalledSocketTickLoopTests`).

## WebSocket lifecycle — `CrcWebSocketHandler.cs`

1. **Negotiate** — client POSTs an empty body; server returns `{}\x1e`. The CID is supplied via a separate negotiate-token endpoint and stored in `CrcNegotiateTokenStore`.
2. **Connect** — accept WebSocket; resolve `(cid, room) → RoomEngine`; create `CrcClientState`; register in `CrcClientManager`.
3. **Handshake** — first inbound byte is `{` (handshake JSON); consume and ack with `{}\x1e`.
4. **Receive loop** — parse MessagePack frames as SignalR invocations; dispatch to handlers (`HandleStartSession`, `HandleSubscribe`, `HandleProcessStarsCommand`, …).
5. **Disconnect** — clean up primary + secondary positions, unregister from `CrcClientManager`, broadcast consolidation/lobby state.

`HandleStartSession` parses a 12-element MessagePack array: `[ArtccId, FacilityId, PositionId, Role, Rating, ClientName, ClientVersion, RealName, ControllerInfo, SysUid, EramType?, IsPseudoController]`.

## `CrcVisibilityTracker.cs`

Per-aircraft state machine (`AircraftCrcState`). The state lives in the room, not the tracker: `TrainingRoom.CrcVisibility` (`CrcRoomVisibilityState`) holds each aircraft's `AircraftCrcState` keyed by callsign, because callsigns are per room — a process-wide dictionary let two rooms with the same callsign overwrite each other's visibility.

The singleton `CrcVisibilityTracker` keeps only the Tower Cab airport lists and the evaluation logic (`Evaluate(roomState, ac, simSeconds)`); `Remove` is on the room state.

ASDE-X / SAID membership is not decided here: the Sim owns it, hysteresis included (`SimulationEngine.EvaluateSurfaceMembership(aircraft)`, run by the tick step, at every spawn (a scenario load's aircraft included; a live-traffic shadow once, at its latency-aged position) and after every successful aircraft command, so a paused room's displays are current), and the tracker only diffs it.

- **Airport lists per ARTCC.** `AddAirports` (fired by every ARTCC config load, the 30-minute refresh included) stores that ARTCC's Tower Cab airports as its own slice with a load sequence, then rebuilds the flat list most recent slice first: an id two ARTCCs list (case-insensitive) resolves to the latest loader's copy, and falls back to the other's when the latest drops it.

  Test airports (`AddAirportsForTest`) form a slice that outranks every ARTCC. The list serves Tower Cab (`EvaluateTowerCab` reports an airport a refresh drops as removed, so CRC gets the deletes); ASDE-X / SAID follow the room's own ARTCC config through the Sim. Regression: `CrcVisibilityAirportRefreshTests`.

- `IsVisibleOnStars` + `IsCoasting` — an aircraft on the airport surface (`AircraftState.IsOnGround`) is **never** on STARS/ERAM and is **always** a ground target, regardless of altitude — a hard veto checked before the floor, mirroring `AircraftVisibility.FilterAircraft` (which hides on-ground aircraft outright). This keeps a taxiing aircraft off terminal radar even when field-elevation resolution drifts below its stored altitude or stale hysteresis survives a timeline scrub.

  For airborne aircraft the STARS floor is AGL ≥ 100 ft (`FieldElevationResolver.AcquisitionFloorAglFt`); on exit, hysteresis to field elevation; coast for 12 s before delete (`CoastDurationSeconds`, ~2 missed ASR sweeps); re-ascent during coast cancels deletion.

  Airborne ghosts auto-resolve. YAAT's own radar mirrors this floor: the training-hub DTO carries `BelowDisplayFloor` (same `FieldElevationResolver` field-elevation logic) and `AircraftVisibility.FilterAircraft` withholds an airborne target while its displayed altitude rounds to `000`.
- **ERAM commanded frozen (`QH F`) and coast (`QT … CT`) tracks** are unpaired from their target. `EvaluateEram` keeps sending the *track* at its frozen or coasted position (never auto-dropped, never coverage-coasted), while the real *target* follows the normal ERAM coverage lifecycle (Update above the floor less hysteresis, Delete below it or on the ground).

  CRC 2.18.2 draws them apart (checked live: coast shows a `#` symbol with `CST`, freeze a boxed FDB with `FRZN`; the target slash keeps moving with the aircraft) and a plain `QT` re-pairs them.

  The coast position is Sim state (`AircraftEramState.CoastPositionAt`, a pure function of the recorded anchor and sim time), and `ToEramTrack` takes it with the coast speed, course and altitude through `EramMotion`. A coasted or frozen aircraft that disconnects gets no disconnect coast (`EramCoastStore`, which is only for aircraft that leave the world).
- **ERAM 12 s sweep (#464).** CRC draws every ERAM update it receives, so the server throttles ERAM position to a 12 s sweep per aircraft, like the SWIM feed. `AircraftChangeTracker` keeps a per-callsign sweep state (locked; the subscribe replay reads it from the hub thread): the swept position (`EramSweptPosition`), a 10-dot history ring and the coast state.

  An aircraft's phase is FNV-1a over its callsign mod 12 s (the Sim's `EramSweepGrid`, shared with the disconnect-coast deadline; cached; never `string.GetHashCode`), and a sweep is due when `floor((simElapsed − offset) / 12)` passes the last swept index, so sim rates above 1 and rewinds work.

  Position (location, altitude, vertical speed, ground speed, track, and the symbol derived from them) comes only from the swept position; a state change (owner, handoff peer, point-out, HSF, VCI, beacon, Mode C, ident, correlation, SPC blink, freeze, coast anchor) goes out on the next tick at the last swept position.

  A newly visible aircraft, one back from a coverage coast, and any aircraft after a tracker `Remove`/`Clear` (rewind, restart) is swept at once; that first sweep also deletes `{callsign}_0..9` so CRC drops a trail from an abandoned run. STARS-only changes no longer re-send the ERAM track, and data blocks are not re-sent for position.

  The **history trail** is one dot per sweep (a 120 s trail), ids `{callsign}_{sweepIndex % 10}` because CRC keys history by id and never evicts, `CreatedAt` = `DtoConverter.EramHistoryEpoch` + the sweep's sim seconds; the 5 s `PositionHistory` stays for STARS and YAAT's radar.

  Coverage, QT and disconnect coasts advance per sweep; a disconnect coast starts from the last swept position (`AircraftChangeTracker.Remove` returns it) and expires 24 s (`SimScenarioState.EramDisconnectCoastSeconds`, two sweeps) after the callsign's last grid sweep at or before its removal, not before its spawn (`SimulationEngine.RegisterDisconnectCoast`; a forced off-grid sweep is not counted, so such a coast can end up to 12 s early).

  The coverage coast is Sim state: the spine step `EramCoverageCoast` (`Simulation/Coast/EramCoverageCoast.cs`, before `AutoAccept`) runs the hysteresis (200 ft over the 1,500 ft AGL floor) and the 24 s coast on `AircraftEramState` (`IsVisibleOnEramCoverage`, `IsCoverageCoasting`, `CoverageCoastStartSeconds`, `CoverageCoastAnchor`, `LastEramSweep`), and `CrcVisibilityTracker.EvaluateEram` only reads it. The anchor is the aircraft's `LastEramSweep` (position, track, speed, altitude, sim second; sampled on each grid sweep and on turning visible), the coast dead-reckons from that sweep's time, and its first frame, sent between sweeps, is the swept point itself (`CrcVisibilityResult.EramCoastAnchor`); later sweeps advance it. `AddEramUpdates` sets the coast state after a fresh sweep without counting an edge, so a rewind or reload does not jump the track back to the anchor.

  A coverage-coasting aircraft that is removed keeps the running coast: its ERAM `DisconnectCoastFacet` carries the coast's `EramAnchor`, expires 24 s after the coast's start, and `CrcBroadcastService.RegisterEramDisconnectCoast` anchors the `EramCoastStore` entry there. A QH-frozen or QT-coasted track gets no ERAM facet.

  A QT without a location records the pose CRC showed on its `RecordedEramEntry` (`EramCoastEntryFor`: the coverage-coast point, else the last sweep). The subscribe replay (`BuildInitialData`) includes coverage-coasting tracks as Coasting at their broadcast position (`BuildEramTrack`, shared with the tick path). Regression: `CrcEramSweepTests`.
- `VisibleAsdexAirports` / `VisibleSaidAirports` — membership is the Sim's (`AircraftStarsState`, written by the `SurfaceMembership` spine step: range + altitude ceiling per config, ±600 ft hysteresis at the ceiling, SAID ceiling field elevation + 2,500 ft).

  `EvaluateAsdex` / `EvaluateSaid` are pure diffs of that set against the per-callsign previous set (Active = Sim set, NewlyVisible = Sim − previous, Removed = previous − Sim), so there is no hysteresis on the server. The subscribe replay (`CrcBroadcastService`, the ASDE-X and SAID topics) reads the same Sim sets, so a display subscribing mid-session gets exactly the members, hysteresis band included (`SurfaceSubscribeReplayTests`).
- **Rewind, restart and recording load reset nothing in the tracker for surface membership:** `RoomEngine.ResyncCrcAfterReload` bulk-deletes and calls `CrcVisibility.Remove`, so aircraft still present come back NewlyVisible.
- **Pure phantoms are excluded from every surface display; ghost *overlays* are not** — ASDE-X and SAAB SAID (the Sim's `SurfaceMembership`, which gives a phantom no set), Tower Cab (`GetVisibleTowerCabAirports` / `EvaluateTowerCab`), and `GroundTargets` all early-out on `CrcVisibilityTracker.IsPurePhantom` — `ac.Ghost.IsUnsupported && !ac.Ghost.IsOverlay`.

  A manually typed STARS data block (DA/VP) is an uncorrelated radar-scope annotation with no surface return / physical body, so it belongs on the STARS scope only (it sits at field level over the airport, which would otherwise pass every surface range+ceiling gate).

  The Sim membership step empties a phantom's sets, so the per-tick diff emits deletes for any airport a track was on when it becomes a phantom (#293). A **ghost overlay** (`GHOST` placed on a real scenario aircraft — e.g. a departure ghost off the runway end) rides an aeroplane that exists: only its *STARS* position is displaced, and it must stay on every surface display.

  Gating the surface displays on `IsUnsupported` alone made ghosted departures vanish from Tower Cab until the 100 ft AGL auto-resolve in `EvaluateStars` cleared the flag (#300). This matches the client-side rule in `MainViewModel.ShouldShowAircraft` / `GroundCanvas`.
- **Tower Cab periodic resend** — CRC's tower cab has no coast or expiry, so an aircraft whose create CRC missed would never come back on its own (the suspected shape of #440). Every 10 s of sim time (`TowerCabResendIntervalSeconds`), and on a room's first broadcast or whenever sim time moves backwards (rewind, reload), `CrcRoomVisibilityState.TakeTowerCabResendDue` forces every tower-cab-visible aircraft into its cab's batch, unchanged or not. One clock per room; a paused room sends none.
- **Tower Cab over UDP** — `CrcBroadcastService.AddTowerCabUpdates` splits the per-tick Tower Cab batch. A newly visible aircraft and the periodic resend go to the hub (CRC creates a Tower Cab aircraft only from a hub receive and drops a UDP update for one it has not seen).

  A plain position change goes to each subscriber registered on UDP (`IUdpEntitySink.IsRegistered` on the client's **own** `ConnectionToken`, never a joined session's primary's) as a vNAS `EntityUpdate` (union tag 24, `UdpTowerCabAircraftDto.FromHub`; the hub DTO's string `VoiceType` cannot go on UDP).

  An unregistered subscriber, or a send that fails, gets the move on the hub. The broadcast runs once per wall second whatever the sim rate, so each aircraft sends at most one datagram a second. A registration silent for 45 s pauses (UDP sends fall back to the hub; ERAM history, UDP-only, stops) until its endpoint pings again; it is removed when its WebSocket closes or after 10 min of silence (`UdpEntityServer`). With `Yaat:Udp:Enabled=false` the port is never bound, so no client registers: the moves go over the hub and ERAM history, UDP-only, is not sent.
- `GetVisibleTowerCabAirports` / `EvaluateTowerCab` — **per-airport, like ASDE-X and SAID**, returning every cab within 20 nm whose configured ceiling the aircraft is at or below. Each entry carries *that airport's* field elevation, because `TowerCabAircraftDto.AltitudeAgl` is measured against the receiving cab's own surface.

  The batch is keyed by facility (`BroadcastBatch.TowerCabAircraft`) and flushed per `sub.FacilityId`; `BuildInitialData` filters to `topic.FacilityId`. Do not collapse this back to a single first-match result — OAK and SFO are ~10 nm apart, so their rings overlap, and a shared result fans one cab's traffic (with the wrong field elevation) out to every cab in the ARTCC.
- The ceiling is the facility's configured `aircraftVisibilityCeiling` (`TowerCabAirportInfo.VisibilityCeiling`), which is **MSL**, not AGL — same datum as the ASDE-X `targetVisibilityCeiling`. Real ZOA data settles it: every facility is 6000 except Reno at 10000, and Reno is the only high-elevation field (4415 ft). Don't reintroduce a `fieldElevation + N` form here; it silently under-covers high-elevation towers.
- `IsVisibleAsGroundTarget` — inverse of STARS for non-ghost aircraft: on-ground aircraft (or those below the AGL threshold) feed the surface display / `GroundTargets`.
- **On-ground → immediate delete, not coast.** The `IsOnGround` veto returns `CrcAction.Delete` right away (clearing any coast state) rather than routing a landed/taxiing aircraft through the STARS coast — a surface target is never a coasting terminal return (coast bridges *airborne* missed returns, 7110.65 §5-3-4).

  The coast timer that *does* apply is measured in **sim-elapsed seconds**, not wall-clock: `Evaluate`/`EvaluateStars` take a required `double simElapsedSeconds` (fed `room.ActiveScenario.ElapsedSeconds`), so a 12 s coast stays 12 s regardless of `SimRate`. A wall-clock timer lingered up to 5×`SimRate` seconds because the host advances `SimRate` sim-seconds per tick while broadcasting once per tick.

Room-isolation is enforced here: visibility uses the room's airport list (subscribed from ARTCC config).

## `CrcSessionLifecycle.cs` — the right way to mutate position state

Two helpers that wrap `PositionRegistry` mutations with the required broadcasts:

- `RegisterPosition(...)` — register + broadcast `OpenPositions`.
- `SetPositionActive(...)` — flip active flag + broadcast `StarsConsolidation` + `OpenPositions`.

**Always go through these.** Calling `PositionRegistry` directly from `HandleStartSession` / `HandleActivateSession` / `HandleDeactivateSession` skips the broadcasts and leaves peer clients with stale consolidation/lobby state. See the `project_crc_session_lifecycle` memory.

## STARS entries are recorded commands

A STARS keyboard entry that changes sim or room state goes through `RoomEngine.RecordAndDispatch` as the typed verb's canonical text under the position's `AS {tcp}` prefix (`CrcClientState.DispatchCrc`), so it is a `RecordedCommand` a rewind or a bundle export re-applies.

Such entries are the track verbs, the F13 coordination entries (`DispatchCoordination` — the sender's single list is filled in so the text names it), and the console consolidation forms `C{receiving}{sending}[+]` / bare `C` (`CONS` / `CONS+` / `DECON`).

A CRC client's position is synced onto its RPO connection the same way — `RoomEngine.SyncCrcPositionToRpo` issues that connection's own `AS {code}`. The router does not echo to the terminal, so the `[CRC] … consolidated` action line stays a `BroadcastStarsAction` of the handler.

The CRC entries that write state no typed verb covers record a derived action instead, through `RoomEngine.ApplyAndRecord` (tick-path 3d-5b). They are a position's per-TCP shared display state (`UpdateStarsSharedTrackState` → `RecordedStarsSharedStateChange`), the flight-plan editor's clearance (`RecordedClearanceChange`) and the flight-plan editor's hold annotation set / delete (`RecordedHoldAnnotationChange`).

They also include the ERAM keyboard entries QT / QH / HM / QQ / QR / QS / LF (`RecordedEramEntry`, one per aircraft, applied by the Sim's `EramEntryEngine`) and the CRR-group create / recolor / delete (`RecordedEramCrrGroup`, applied by `SimulationEngine.ApplyCrrGroup`). An ERAM entry typed on the Radar runs through the same dispatch (`SendScopeEramEntry`, see [training-hub-contract.md](training-hub-contract.md)) and writes the same records, marked `EramEntrySource.Scope`; its instructor-terminal echo reads `[SCOPE] {owner} {verb}: {operands}` where a CRC entry's reads `[CRC] …`. A STARS function typed on the Radar (flight data, VFR plan, track reposition, coordination; `SendScopeStarsEntry`) runs the same `DispatchStarsCommand` as CRC's `ProcessStarsCommand` and writes records identical to CRC's, with no Scope source field; only its echo reads `[SCOPE]`.

The group definitions are engine state, snapshotted, and the room re-pushes the whole `EramCrrGroups` topic from the engine's dirty flag, and the training hub's `EramCrrGroupsChanged` list beside it; a delete is still the handler's own push, and a rewind or restart clears the labels the new engine no longer holds.

The handler keeps its wire parsing, validation and CRC feedback (`NOT YOUR TRACK`, `FORMAT`, `ALREADY TRACKED`, the FDB check) and calls `ApplyAndRecord` for the write, which applies through the router's one body and records only when it applied. Surface temp data (drawn areas, labels, presets) is facility furniture the `FacilityTempDataStore` persists across rooms and is deliberately not recorded.

The vStrips *Request Strip* action (`RecordedStripRequest`: the own facility plus the strip id minted live) and the ASDE-X `UpdateAsdexSafetyLogicConfiguration` push (`RecordedAsdexSafetyLogicChange`: the facility plus the Sim-native `Yaat.Sim.Asdex.AsdexSafetyLogicConfig` that `DtoConverter.FromAsdexSafetyLogicConfigDto` projects the wire DTO to) record the same way.

Both apply through engine bodies (`StripRequests.PrintRequestedStrip`, `SimulationEngine.ApplyRecordedAsdexSafetyLogic`) because strips and the safety-logic configuration are engine state, and the handlers still publish their topics when fresh.

The safety-logic configuration is scenario state, one per ASDE-X facility — `SimScenarioState.AsdexSafetyLogicConfigs`, an ordinal map keyed by facility id and carried by the Sim snapshot — so `CrcBroadcastService.BuildAsdexSafetyLogicConfiguration` and the Sim alert step `SimulationEngine.TickAsdexAlerts` both read it (the server as `room.ActiveScenario?.AsdexSafetyLogicConfigs`), with `DtoConverter.ToAsdexSafetyLogicConfig` projecting an entry back to the MessagePack DTO.

A push is stored under the pushing facility and echoed as one `AsdexSafetyLogicConfigurationDto` (not a list: CRC's `ReceiveAsdexSafetyLogicConfiguration(Topic, AsdexSafetyLogicConfigurationDto)` binds a single payload) by `ICrcBroadcast.BroadcastAsdexSafetyLogicConfigurationAsync`, to that facility's subscribers only. The echo is the stored configuration the Sim made of the push, not the raw DTO: the hub sends nothing itself, and a push, an `ARWY` re-pick and an inhibit's lapse all reach the displays through one channel (below).

A subscribe to the topic gets the subscribing facility's own configuration and then the ack, or only the ack when that facility has none.

Every scenario load seeds the map before the first tick (`AsdexSafetyLogicSeed.Build` over the ARTCC config, navdata and active runways, in both load paths: `SimulationEngine`'s scenario load and `ScenarioLifecycleService.BuildScenarioState` for a room load or reload), so snapshot 0 carries it and a rewind before any push returns to it.

The seed is derived, not recorded: one entry per facility with an `asdexConfiguration` and navdata runways, and nothing with no ARTCC config, no `asdexConfiguration` or no navdata runways.

Seeded runway ids are the facility's own pair ids from its ASDE-X positions (SFO `1L-19R`, `1R-19L`, `28L-10R`, `28R-10L`), with `{end1}-{end2}` for a runway no position names; every runway starts open.

The seeded runway configuration id is a named configuration, not CRC's `LIMITED` default: `AsdexSafetyLogicSeed.SelectRunwayConfigurationId` takes the facility's `runwayConfigurations` entry whose arrival and departure runway ids cover the airport's active runways (the fewest distinct runway ends, facility order on a tie), the first entry when no runway is active or none covers them, and `""` (LIMITED) for a facility with no entries, such as OAK. The engine's load seeds from the scenario's active runways; `ScenarioLifecycleService` builds the room's seed before they exist and re-picks it once they do, before the load's publish.

A configuration a CRC user pushes is kept: `ApplyRecordedAsdexSafetyLogic` sets `AsdexSafetyLogicConfig.RunwayConfigurationChosen` when a push names a different id than the facility held (other than a superseded one, below), and from then on a change of the active runways no longer re-picks it. The flag is kept in snapshots and left off the CRC wire and the recording (`JsonIgnore`), so a replay derives it again.

A live active-runway change (`ARWY`) re-picks each facility whose airport's active runways changed and whose configuration no user chose (`SimulationEngine.RepickAsdexRunwayConfigurations`, called from the `ARWY` body). A re-pick that changes the id empties the facility's inhibit list and remembers the id it moved away from as a superseded configuration, with the sim second of the re-pick (`AsdexSafetyLogicConfig.SupersededConfigurationIds`). A load's own re-pick supersedes nothing, since no display holds the seed yet.

A push carrying a superseded id within `SupersededIdWindowSeconds` (10 sim seconds) is a stale display's, not a choice: the stored id and inhibits stay and only the push's closures apply, so a late CRC push cannot pin an outdated configuration. Older entries are dropped on the next re-pick or push. A push whose id differs and is not superseded is a choice, as before, and empties the inhibit list.

Closures are compared by runway id: order and runways beyond the stored ones are ignored, and an extra runway counts only if open. A push's inhibit list applies only when it carries the stored id and its closures match the stored ones; otherwise the stored list stays, so a stale display cannot bring back an inhibit that lapsed or was cleared.

A tower position's arrival-alert inhibit lapses `InhibitLapseSeconds` (180) sim seconds after it was set (`AsdexSafetyLogicConfig.InhibitStartSeconds`, position id to start second). A push that keeps a position keeps its start; one that adds a position starts it at the push's recorded second. `SimulationEngine.LapseAsdexInhibits` runs in the alert step, works from stored state and records nothing, so it pauses with the sim, scales with its rate and lapses on the same second in a live run, a replay and a restore. The inhibit still suppresses no alert.

Every change to a stored configuration (a push, a re-pick, a lapse) marks its facility, and the engine hands the marked facilities to the host as `IStateChangeConsumer.OnAsdexSafetyLogicConfigsChanged(facilityIds)` on its next drain (`SimulationEngine.DrainAsdexSafetyLogicConfigChanges` is the public drain; `RoomEngine.DrainStateChangesToRoom` calls it for a path outside the action router's and the tick's drains). `RoomHost.OnAsdexSafetyLogicConfigsChanged` sends each named facility's stored configuration to its subscribers, logging a failed send, whenever broadcasts are not suppressed, tape playback included. `RoomHost.OnActiveRunwaysChanged` no longer republishes. The marks are transient, and a snapshot restore drops pending ones (the room's resync sends every restored configuration).

Alerts are gated by the configuration each tick (`AsdexSafetyLogicSeed.NamesRunwayConfiguration`): when the id is `limited`, empty or not among the facility's `runwayConfigurations` (or the facility or ARTCC config is missing) only ClosedRunway alerts are raised, as the CRC manual says (`docs/crc/asdex.md`), and under any named configuration every alert kind is raised on every runway, the runway lists playing no part (measured on vNAS Test).

After a load, `ScenarioLifecycleService.PublishAsdexSafetyLogicSeed` sends each facility's seed to the displays already subscribed, because CRC subscribes once per display and nothing else would send it. A prepared restart (session restore) runs with broadcasts suppressed, so `SessionPersistenceService.PublishRestoredAsdexStateAsync` sends each restored facility's configuration and standing alerts once the restore settles, and a rewind or recording load re-sends them from `RecordingManager.ResyncEngineStateAsync`.

A push with no scenario loaded is refused by `ApplyAndRecord` (`No scenario loaded`) and acked without an echo.

A rewind to before the push drops the configuration, a rewind to after it rebuilds it from the record, and a prepared restart restores it with the snapshot; the inhibit starts and superseded ids are snapshotted too (written only when non-empty, no schema bump), and a snapshot holding an inhibited position with no start restores it as set at the snapshot's own second. The topic has no clear, and CRC merges a configuration's runways by id and never removes one (decompiled `AsdexSafetyLogicConfigurationRepository`), keeps its own runway configuration when sent an id it does not know, and replaces the inhibit list wholesale. So a configuration the rebuilt scenario no longer holds is withdrawn by sending the facility's prior configuration with every runway `IsClosed=false`, its unchanged `RunwayConfigurationId` and an empty inhibit list (`ScenarioLifecycleService.WithdrawnAsdexSafetyLogicConfig`). A scenario unload sends that for every facility (`ClearRoomScenarioState`); the resync after a rewind, restart or recording load sends it for each facility the rebuilt scenario lacks and re-sends the others whole (`RecordingManager.ResyncAsdexSafetyLogicConfigsAsync`).

Pushing an empty configuration withdraws only the inhibit list, so it is never used to withdraw a configuration.

The standing alert set is closed the same way: a scenario unload sends `DeleteAsdexAlerts` for every facility's standing ids, and the resync after a rewind, restart or recording load re-sends every alert the rebuilt state holds and deletes each id the abandoned run held that it lacks (`RecordingManager.ResyncAsdexAlertsAsync`).

**Hold bars.** The `AsdexHoldBars` topic carries the facility's whole hold-bar set, each bar an `AsdexHoldBarDto` of id, two `Points` and Active / Suppressed. CRC draws only the Active bars from the DTO's own points, keys its list by id and never deletes a bar, so a bar once sent is only ever set Suppressed.

- A subscribe gets `SimulationEngine.AsdexHoldBarStates(facilityId)`: the bars with the statuses last reported (all Suppressed before the first tick), or the empty list for a facility that is not the loaded layout's airport. Later changes go out as upserts of the changed bars (`ICrcBroadcast.BroadcastAsdexHoldBarsAsync`, from `RoomHost.OnAsdexHoldBarsChanged`, to that facility's subscribers only), converted by `DtoConverter.ToAsdexHoldBar`.
- The set is one bar per taxiway hold-short node of a safety-logic runway, drawn at the runway edge (half the navdata runway width from the centreline) parallel to the runway, 190 ft divided by the sine of the taxiway's angle to the runway (angle floored at 30°) long.

  Same-side bars of one runway merge when their spans overlap or are 60 ft apart or less. At each runway crossing there is a bar across each runway on both sides of the other; a runway that only meets another gets one, on its own side. Ids are `{protected runway}|{surface}|{L/R}` with a `|n` suffix to tell apart, deterministic from the layout. SFO has 92 bars.
- A bar is Active when a runway user of its runway has it ahead, recomputed every tick with no memory. The runway user is `AsdexRunwayUsers`, the one rule every ASDE-X alert kind reads too, and bars and alerts read the same per-facility runway cache (`SimulationEngine.CurrentAsdexRunways`), so a configuration whose runway list changes switches them in the same tick. A runway user is aligned with the runway by true track against the runway's true bearing from navdata (within 35°, the heading standing in below 1 kt) and is either an arrival airborne within 6,000 ft of the landing threshold along the extended centreline, within 1,000 ft laterally (the runway with the smallest offset) and below 1,500 ft above field, or an aircraft inside the runway footprint at its rolling speed or more (60 kt as an arrival, 50 kt for a departure or any other ground aircraft) that is on the ground or below 200 ft above the runway (height measured from the mean of the runway's end elevations).

  So an arrival lights its runway's bars inside 6,000 ft and they clear as it passes them, an arrival's bars all clear below 60 kt, on climbing through 200 ft, or on crossing the threshold high; a departure lights the bars ahead of it from 50 kt, and taxiing, crossing and line-up-and-wait aircraft light nothing.

  The runway configuration never gates a bar and an individually alert-inhibited target still counts. The 1,000 ft and 1,500 ft limits are judgement calls. Aircraft more than 3 NM from the facility's runways are skipped.
- A rewind, restart or recording load re-sends each facility's whole set with the rebuilt engine's statuses and sets Suppressed every bar the abandoned run had lit (`RecordingManager.ResyncAsdexHoldBarsAsync`, from `PriorEngineView.LitHoldBars`); a scenario unload sends the lit bars Suppressed (`ScenarioLifecycleService.ClearRoomScenarioState`). Like the configuration and alerts above, nothing is left lit.

The `AsdexAlerts` topic has two sources, both over the same scenario state. The standing set is `SimScenarioState.ActiveAsdexAlerts` (keyed by facility id, then alert id), maintained by `SimulationEngine.TickAsdexAlerts` per facility and carried by the Sim snapshot (`ScenarioSnapshotDto.ActiveAsdexAlerts`, each entry with its `FacilityId`), so a rewind and a prepared restart land on the alerts the target second held.

Per tick, the step hands the host a diff through `IStateChangeConsumer.OnAsdexAlertsChanged(facilityId, newAlerts, clearedAlertIds)`, once per facility that moved, and `RoomHost` sends it with `ICrcBroadcast.BroadcastAsdexAlertsAsync(room, facilityId, …)` — `ReceiveAsdexAlerts` for the new alerts, `DeleteAsdexAlerts` for the cleared ids — on the raising facility's `AsdexAlerts` topic only, unless `Room.IsBroadcastSuppressed`.

A newly subscribing display gets that facility's standing set from `CrcBroadcastService.BuildAsdexAlertsData`, projected by `DtoConverter.ToAsdexAlert`.

An alert's `RunwayIds` are single runway ends, and the aural sequence and `MessageLines[0]` name the end the claimant is using; a converging alert is the exception (below), carrying its own ends. The detector ranks an alert's aircraft with `AsdexRunwayUsers.First` when it raises the alert and stores them in that order in `Callsigns`; the server reads the stored order and never re-ranks at send time, so line 1's end and line 2's first aircraft name the same aircraft. The ranking is by role (`AsdexRunwayUsers.Role`). An airborne aircraft inside a runway's arrival box is an arrival, unless it is a sim aircraft in a departure phase, and a ground aircraft below its rolling speed (60 kt as an arrival, 50 kt otherwise) is Other whatever its phase. Otherwise the role comes from the current phase: an arrival (final approach, landing, runway exit, touch-and-go, stop-and-go, low approach, go-around, helicopter approach or landing), then a departure (lining up, lined up and waiting, takeoff, rejected takeoff, initial climb, helicopter takeoff, and a touch-and-go once re-accelerating or a stop-and-go after its stop), then any other aircraft (taxiing, crossing, back-taxiing, a LAHSO hold on the runway, no phase). A live-traffic shadow has no phase and gets a kinematic role: airborne it is an arrival unless climbing, on the ground decelerating is an arrival and accelerating a departure, and with no acceleration reading an arrival if it landed on the runway, else a departure. Within a role the faster over the ground comes first, then the ordinal callsign.

Every alert kind reads `AsdexRunwayUsers` (`Detect` takes `AsdexSafetyLogicRunways`: navdata-resolved runway surfaces plus footprints, from the same cache as the hold bars). A closed-runway departure alerts from 50 kt over the footprint with `RWY CLOSED`. A closed-runway arrival alerts from 1 NM out with `RWY CLOSED, GO AROUND`, for any airborne aircraft inside the arrival box that is not a sim aircraft in a departure phase. An occupied-runway alert for an airborne arrival fires once the arrival is over the footprint, and one for a departure or a rolling-out lander from the start of its roll, each against an occupant in its path (an aircraft in the footprint on the ground, or airborne below 200 ft above the runway). An occupant is in the path when it is ahead of the runway user in the user's direction of travel (`AsdexRunwayUsers.HasAhead`, over the `IsAhead` test the hold bars share), or is itself a runway user with the claimant ahead of it; one behind every runway user of the pair raises nothing, so an aircraft lining up, crossing or back-taxiing behind a rolling departure or a rolling-out lander is silent, and a lander over an aircraft lined up at its threshold alerts while that aircraft is ahead and clears once it is past. Lined-up and stopped aircraft raise nothing, and every alert clears when its user drops below its rolling speed (60 kt as an arrival, 50 kt otherwise) or climbs through 200 ft. A configured runway that navdata does not resolve still suppresses TAXIWAY LANDING, and a closed runway with no footprint can still alert for an arrival on its final. `ArrivalAglCeilingFt` (300 ft) is the taxiway-landing check's ceiling alone.

TAXIWAY LANDING alerts on a taxiway of the loaded layout only when the arrival is landing along it: the nearest centerline within reach whose bearing is within `TaxiwayLandingMaxTrackOffsetDeg` (30°, a YAAT convention mirroring the 30° maximum intercept of 7110.65 5-9-1) of the arrival's ground track either way, so an arrival crossing a taxiway at a runway end does not alert. Reach and the 300 ft ceiling are unchanged. It alerts on any such taxiway unless the airport's sidecar lists `asdexLandingTaxiways`, when only the taxiways it names alert (`[]` alerts on none). `SimulationEngine.TickAsdexAlerts` filters the layout's taxiway segments (built once per layout instance and cached per facility, never snapshotted) through `AsdexConfiguredTaxiways.Filter` before `Detect`. The list is not recorded or snapshotted, so a replay across an edit of it can differ.

The server names the end of the first held aircraft in the stored order whose course is under 90° of an end. No aligned aircraft names the first end; the detector's runway id is kept when no claimant is held.

The alert texts and ids mirror what the measured vNAS server sends (yaat-server `docs/plans/asdex-probe-sfo/README.md`, the YAAT-1068 probe). `MessageLines[0]` is `RWY 28L` (the runway end with a `RWY ` prefix); line 2 is the aircraft joined by `, ` (`UAL4065, DAL345`), the runway user first, and an aircraft whose ASDE-X track callsign is empty shows its 4-digit beacon; line 3 is `RWY OCCUPIED`, `RWY CLOSED`, or `RWY CLOSED, GO AROUND` for an arrival by role (a departure, including a touch-and-go once re-accelerating or a stop-and-go after its stop, reads `RWY CLOSED`). The go-around is carried as data, `AsdexSafetyAlert.GoAround` (snapshotted as `AsdexSafetyAlertDto.GoAround`): the server ends that alert's aural with `GoAround` where any other closed-runway alert ends with `Closed`.

`AsdexAlertKind` is ClosedRunway=0, OccupiedRunway=1, TaxiwayLanding=3, OppDirTaxi=4, OppDirDeparture=5, OppDirLander=6, Converging=7 (2 is retired: there is no taxi-onto-active-runway alert, and an aircraft on an active runway in front of a claimant raises RWY OCCUPIED). An occupied-runway alert is one per conflicting pair, id `OccupiedRunway|28R|ASA138,UAL959`. The id names the pair in ordinal order, so a speed crossover or a touchdown never deletes and re-raises it (vNAS sends an alert once). `Callsigns` and line 2 keep the ranked order the alert was raised in (`UAL959, ASA138`), and the standing alert is never rewritten. A closed-runway alert is one per aircraft.

The three opposite-direction kinds replace RWY OCCUPIED for a pair heading opposite ways along the runway and closing; line 3 reads `OPP DIR TAXI`, `OPP DIR DEPARTURE` or `OPP DIR LANDER`, and the CRC aural ends with the matching `OppDir` token. OPP DIR DEPARTURE lists the departure first and OPP DIR LANDER the lander on the ground or further past its threshold; OPP DIR TAXI lists the runway user first and needs the occupant at 5 kt or more (slower reads RWY OCCUPIED). The LIMITED configuration raises none of them.

**OPP DIR LANDER region.** An arrival over the runway against an aircraft on the ground heading at it at 5 kt or more, no further than `AsdexRunwayUsers.OppDirLanderRegionFt` (1,500 ft) past that aircraft's own landing threshold, raises OPP DIR LANDER whatever the other's role or speed (a taxi, or a departure under or over 50 kt); a threshold displaced behind it counts as inside. The arrival comes first, unless the other is an arrival or departure by role, when `LandedFurther` orders the pair. vNAS raised it at 1,024 ft and read a departure at about 2,180 ft as OPP DIR DEPARTURE and a taxi at 3,129 ft as OPP DIR TAXI; the 1,500 ft edge is a YAAT judgement inside that bracket (probe README, "Opposite-direction LANDER").

**Alert-id rule.** An opposite-direction alert keeps one id, and the kind and order it was raised with, while an aircraft becomes a runway user or lifts off. It changes kind, under a new id, only when an aircraft that was a runway user stops being one; the pair's kind and order are then worked out afresh.

**Converging.** Two runway users on two different open runways raise CONVERGING: an arrival against a departure, or two arrivals (7110.65 3-6-4.c.3; vNAS stays silent for two landings, YAAT raises it). `AsdexRunwayUsers.ConvergesAhead` decides: the centrelines (`AsdexRunwayAxis.TryCrossing`, none within `ParallelToleranceDeg` of parallel, so SFO's 28L/28R never cross) meet ahead of each aircraft in its direction of travel, past the threshold it enters over, and within `ConvergingBeyondEndFt` (1 NM) beyond the departure end of at least one of the two runways (7110.65 3-9-9.b). That covers nonintersecting runways whose extended centrelines cross close in (IAH 15L/33R with 8L/26R or 8R/26L) and not OAK 30 with 28L/28R. How far either aircraft is from the crossing plays no part, and two departures raise nothing.

A pair gives way to the same-runway alerts (RWY OCCUPIED and the rest) only when a lander occupies the other aircraft's runway, on the ground or below 200 ft over it. Neither LIMITED nor a closed runway on either side raises it. It is one alert per aircraft pair, id `Converging|1R-19L,28L-10R|DAL1,UAL2` (the two configured runway ids and the callsigns, each in ordinal order).

Line 1 reads `RWY 1R, RWY 28L`, one runway end per aircraft with the departure first (else the arrival on the runway configured first), line 2 the two callsigns in the same order, line 3 `CONVERGING`; `RunwayIds` are the two ends and the aural is Warning, Runway, one end, Runway, the other end, Converging. The ends travel as data, `AsdexSafetyAlert.RunwayEnds` (snapshotted as `AsdexSafetyAlertDto.RunwayEnds`, written only on a converging alert, so no schema version change), because the claimant search that names a single end does not apply. `DtoConverter.ToAsdexAlert` returns null for a converging alert without ends, logging a warning, and both callers (the per-tick diff broadcast and `BuildAsdexAlertsData`) leave it off the wire.

**Pair memory.** After any OPP DIR alert the pair raises no RWY OCCUPIED until one of the two leaves the runway (left the footprint, removed, inhibited, the runway closed or unconfigured, or LIMITED); if they head opposite again the OPP DIR alert is re-raised. The memory is `SimScenarioState.AsdexOppDirPairs` (facility id, then pair key): `AsdexSafetyLogicDetector.Detect` takes it and returns it with the findings (`AsdexDetection`), so detection depends on the previous tick. Each pair also remembers what it was last raised with (`AsdexOppDirRaise`: kind, the callsign named first, and whether each aircraft in ordinal order was a runway user); the alert-id rule reads it, and a carried pair whose recorded user stopped being one keeps its key (RWY OCCUPIED stays held back) but loses the raise, so its kind is re-derived on the next raise. It is never broadcast, and `ScenarioSnapshotDto.AsdexOppDirPairs` (`[{FacilityId, PairKey, Kind?, FirstCallsign?, OrdinalFirstIsUser?, OrdinalSecondIsUser?}]`) carries it, omitted when empty and read as empty when absent; an entry without the raise fields (an older snapshot) restores with none, and an unusable raise restores as none with a warning.

**Footgun:** the standing set is an ordinal `ImmutableSortedDictionary` that every write replaces by reference, precisely because that initial-data build runs off the tick gate — `CrcClientState.TryBindToRoom` → `SendInitialDataForSubscriptionsAsync` → `BuildInitialData` executes on the connection's thread while the tick may be writing.

A reader takes the reference once and enumerates that instance; reading the property twice in one body can straddle a tick and see two different sets, and a mutable collection here would throw mid-enumeration. `RecordingManager` captures the ids once, before the teardown, for the same reason.

## Flight strips — slightly different

Strip mutations from CRC flow:

```
CRC strip DTO → StripCommandTranslator.Build*Canonical → canonical command string
              → RoomEngine.RecordAndDispatchStrip → same path as terminal-typed strip commands
```

Strips are **item-based** (bay/rack/index), not aircraft-owned. Mutations replay through the same recorded-command path, so history stays divergence-free.

`BuildFlightStripsData` emits the full `FlightStripsStateDto` on subscribe — bay/printer layout, one `ItemIds` row per rack from 0 to the bay's highest (an empty row for a rack it does not hold), built by the same `StripBroadcaster.BuildState` as the training hub's; the YAAT-only `AutoSortedRacks` property is `[IgnoreMember]` and never reaches CRC — so mid-session subscribers don't see a pile of unparented strip items.

A `StripItemDto` is the six keys the installed CRC (3.4.1) reads plus a trailing key 6, `Annotations`: the newer vNAS messaging package's pen-ink field, which that CRC does not have and skips. It carries the strip's pen ink as raw-DEFLATE bytes (MessagePack bin), nil when the strip has none; `DtoConverter.ToStripItem` writes it from the record's decoded strokes with `StripInkCodec`. CRC cannot write ink: `StripCommandTranslator` ignores an inbound `Annotations` on a create or update, and a six-key array from an older peer still reads.

See [flight-strips.md](flight-strips.md) for the full strip architecture.

## `TrackOwner` & how ownership broadcasts

`TrackOwner` is `(Callsign, FacilityId, Subset, SectorId, OwnerType)` (MessagePack `[Key 0..4]`). It rides along inside `StarsTrackDto.Owner` / `HandoffRedirectedBy` — there is **no separate ownership topic**. Ownership changes coalesce with the next `StarsTracks` update.

CRC draws the owner's position symbol itself (`TrackManager.UpdateOwnerPositionSymbol`), from the owner's facility compared with the viewer's: the same facility shows the owner's sector letter; another STARS facility shows the first digit of that facility's entry in the viewer facility's STARS handoff list, else `C`; a centre owner shows its NAS id letter when it is a neighbouring centre or the ZOB case applies, else `C`; a non-NAS owner shows `C`. The symbol is not on the wire, so YAAT's Radar reproduces it (`StarsPositionSymbol`, sent as `StudentOwnerSymbol`) and shows it after an owner in another facility, as `3Y(1)`, unless it matches the first or last letter or digit of the owner text (case-insensitive; `AircraftModel.OwnerDisplay`, `SymbolRepeatsOwner`): a ZOA centre sector `C44` stays bare, a neighbouring centre `C25` shows `C25(L)`.

## Adding fields to display state — the contract

A field can differ by **viewer type**, not only by facility or sector: the FlightPlans topic is built per connection (`CrcBroadcastService.BuildClientPayloads` and `BuildInitialData` rebuild from `FlightPlanAircraft` for each subscriber).

`DtoConverter.ToFlightPlan(ac, time, isEramViewer)` gives an ERAM position (`CrcClientState.ActingEramSector` with a sector) the altitude in effect (`EramAltitudeFeet`, the second half of a passed fix-qualified altitude) in `ParsedAltitude.Altitude`, and every other position the first altitude.

CRC's STARS reads that field for its `R{alt}` requested-altitude fallback and the DF readout; ERAM Field B falls back to it after the interim, local interim and procedure altitudes. The `Altitude` text (`170/SJC/110`) is the same for every viewer.

Per connection is the finest split: CRC keeps one flight-plan repository per session, so a CRC instance with both a STARS and an ERAM display gets the altitude of the position it is acting as, and a switch between an ERAM and a non-ERAM position resends the whole topic (`HandleChangeActivePosition`). That handler also resends the full StarsTracks payload for every StarsTracks topic the client holds, because CRC's STARS `TrackManager` computes `IsOurTrack` only inside a track's own update, so tracks CRC already holds would keep the previous position's ownership. Response order: FlightPlans resend (viewer-type change only), StarsTracks resend, conflict resend, ack last. Both variants are built once per tick (`FlightPlansEram` / `FlightPlansOther`), so every viewer sees the same snapshot.

When you add a field that should appear on a CRC client, you must touch **all** of these:

1. **DTO** — add the field to the appropriate `*Dto` record with the next free `[Key(N)]`.
2. **`DtoConverter.To<X>`** — populate from `AircraftState` or room state.
3. **Change tracking** — extend `DtoChangeFlags` (or the relevant change tracker) so periodic broadcasts notice when the field changes.
4. **Initial-data builder** — `BuildInitialData` for that topic, so subscribers joining mid-session see the current value.
5. **Snapshot** — wire `ToSnapshot` / `FromSnapshot` if it's per-aircraft state. Don't defer with "runtime-only" unless the field genuinely re-derives from other state on the next tick.
6. **Visibility tracker** — only if the field affects visibility / scope (room isolation, per-facility, etc.).

Skip step 4 and you'll see the field update for clients that were subscribed when it changed, but newly-subscribed clients won't see it. Skip step 5 and the field disappears across snapshot round-trips. The `feedback_serialize_display_state` memory was written after we hit this exact bug.

## SAAB SAID surface display

CRC 2.17 (2026-06) added **SAAB SAID**, a surface-awareness display in the ASDE-X family. YAAT emulates it server-side only — real CRC clients render it; there is no YAAT instructor view (same posture as ASDE-X). SAID ≈ **ASDE-X minus alerts / safety-logic / hold-bars**, with its own correlation rule (below), behind a `SaidVendor {UAvionix, Saab, Indra}` abstraction (only Saab implemented).

Every site mirrors the ASDE-X stack: `Said*` state on `AircraftStarsState` (separate fields, not reused `Asdex*`) and `SaidConfig`/`SaabSaidConfig` in `ArtccConfig.cs`.

Then come `SaidRoomState` (the one-shot terminate marker) + `SimulationEngine.ApplySaidMutation` (the recorded mutation body, engine-owned — `TrackEngine.SetSaidField` / `HandleSaidVerb`); `DtoConverter.ToSaid*`; `SaidTarget`/`SaidTrack` fingerprints; `CrcVisibilityTracker.EvaluateSaid` (a diff of the Sim's SAID membership set); `CrcClientState.Said.cs` (reuses the ASDE-X wire helpers).

`saidConfiguration` JSON is vendor-nested with **no range/ceiling**, so it reuses the ASDE-X defaults (15 nm / 1500 ft + 600 ft hysteresis, tower-centered). Topic categories serialize as **string names**, so the mid-enum vNAS `SaabSaid*` `TopicCategory` insertions don't shift yaat-server parsing — just add the four string cases.

- **Unidentified is a null `BeaconCode`.** CRC draws a SAID track as unidentified (teal icon, callsign only) when `SaabSaidTrack.IsUnidentified => !BeaconCode.HasValue`; it never reads `HasFlightPlanData`. `DtoConverter.ToSaidTrack` sends a correlated track with the squawked code and an uncorrelated one with a null `BeaconCode`, `HasFlightPlanData` false and empty type, category and fix. Correlated means the aircraft has a flight plan, a non-zero assigned code, and a squawk equal to it, so `RANDSQ`, a cold call on 1200, or no flight plan all show unidentified. A stored `SaidBeaconCodeOverride` still wins. The SAID track fingerprint carries the assigned code and flight-plan presence, so the track re-sends when either changes.

  A SAID data-block edit echoes every field back, beacon included. `CrcClientState.Said.cs` drops the beacon from the edit when it equals what the track shows (`DtoConverter.ResolveSaidBeaconCode`; unidentified echoes as an empty string), so an edit that only touched a scratchpad does not pin the beacon and the live squawk-vs-assigned rule keeps deciding. A changed beacon is still stored as an override.

  ASDE-X's cyan means no correlated track, while SAID's teal comes from a null beacon: the displays look alike but work differently, so don't copy the ASDE-X beacon mapping into SAID.
- **Suspend mirrors ASDE-X; don't hide/clamp.** `DtoConverter.ToSaidTrack` emits `Suspended` when `stars.SaidSuspended` (parallels `ToAsdexTrack`); the aircraft stays on the surface display, only the track status changes, and only `SaidTerminated` removes it.

  CRC once crashed rendering a `Suspended` SAID track (its "mega font" only supported `FontType.Asdex`); YAAT had a temporary hide+clamp workaround, but **CRC fixed it and the workaround was reverted — do not re-introduce a hide or status-clamping.**
- **Disconnect must delete the surface target for *every* coast status, not just `Dropped`.** A coasting surface track has no live return — CRC draws the coast icon from the *track*, and a target left alive orphans an uncorrelated blip that NRE-crashes CRC on click (`GetByCorrelatedAircraftId` returns null). `CrcBroadcastService.BroadcastDisconnectAsync` sends `DeleteSaabSaidTargets`/`DeleteAsdexTargets` for all coast statuses.

  What coasts is the Sim's registered coast, `room.ActiveScenario?.DisconnectCoasts[callsign]` (no entry means a hard delete): its ERAM facet drives the ERAM coast, and each ASDE-X / SAID facet's `IsDrop` decides drop or coast, so the display stores hold exactly the Sim's facets.

  A subscribed facility with no Sim facet (the tracker last showed the aircraft there, the Sim's set no longer holds it) gets the track deletes too (`DeleteAsdexTracks` / `DeleteSaabSaidTracks`), and the target topics delete for every subscribed facility, so no stale track or target is left. Regression: `CrcDisconnectSurfaceTargetTests`, `DisconnectCoastWiringTests`.

## Surface temp data — the drawn geometry on ASDE-X / SAAB SAID

CRC's surface displays let a controller draw **temp data**: `RestrictedArea` / `ClosedArea` polygons and
`Text` labels, optionally filed into a numbered **SET** (1–88) that can be toggled on and off as a group.
vZOA uses this for the SFO 28L/28R extended final-approach centerlines and their per-mile marks, so local control
can see which parallel an arrival is lined up on. ASDE-X and SAAB SAID keep separate object sets; the wire
DTOs are field-identical, so one record (`SurfaceTempDataItem`) and one store serve both.

**Three layers, merged in this order** (`FacilityTempDataStore`):

1. **Committed ARTCC sidecar** — `Data/ARTCCs/{ARTCC}/SurfaceTempData/{FACILITY}.json`, shipped with the
   build. See the [ARTCCs README](../src/Yaat.Sim/Data/ARTCCs/README.md) for the schema.
2. **Runtime overlay** — `{Yaat:FacilityDataPath}/{ARTCC}/{FACILITY}.json` on the server's disk, written
   through on every mutation. Overlay entries win by id; deleting a sidecar-seeded object records a
   tombstone here rather than editing the sidecar.
3. **Room state** — `AsdexState.Surface` / `SaidState.Surface`, seeded lazily from (1)+(2) the first time
   any client subscribes to that facility's temp-data topic (`CrcClientState.SeedSurfaceTempDataIfNeeded`).
   Both entry points into that seed have to call it: `HandleSubscribe` for a client that already had a room,
   and `SendInitialDataForSubscriptionsAsync` for one pulled in from the lobby afterwards.

Room edits write through to the overlay but are **not** pushed into other live rooms — another room picks
them up when it next seeds. That keeps room isolation intact while still making the geometry permanent.
A mentor turns a room's live state into committable sidecar JSON via **Tools → Export ASDE-X / SAID
Temp Data...** in the client (`TrainingHub.ExportSurfaceTempData` → `SurfaceTempDataExporter`), and can
discard everything drawn via **Tools → Reset ASDE-X / SAID Temp Data to Defaults...**
(`TrainingHub.ResetSurfaceTempData` → `SurfaceTempDataResetter`). The reset is the only way out of a bad
draw: the overlay otherwise only accumulates, and deleting a sidecar-seeded object leaves a tombstone that
suppresses it for every future room. Because CRC is additive, the reset broadcast carries explicit deletes
for what went away *and* re-sends the restored set — the restored set alone would leave discarded drawings
on screen.

Wire-format contract, all of which YAAT got wrong before #312 — check these when touching the handlers:

- **CRC sends the facility id as the FIRST SignalR argument**, with the DTO second:
  `AddAsdexTempData(facilityId, dto)`, `DeleteAsdexTempData(facilityId, tempDataId)`,
  `SaveAsdexTempDataPreset(facilityId, preset)`, `ToggleAsdexTempDataPreset(facilityId, presetId)`,
  `UpdateAsdexSafetyLogicConfiguration(facilityId, config)`. Reading slot 0 as the DTO throws inside
  MessagePack, and the exception is swallowed by the dispatch try/catch — the mutation silently vanishes.
  `EditAsdexDbFields(dto)` is the exception: one argument, whose *field* 0 is the facility id.
- **A `Receive*` method that takes one entity needs a single payload, not a one-element list**: `ReceiveAsdexSafetyLogicConfiguration(Topic, AsdexSafetyLogicConfigurationDto)` binds one DTO, and a list there fails to bind on CRC. The wire-contract dump (`CrcWireDump`, diffed by `CrcWireContractTests`) covers DTO layouts, not hub-method signatures, so it cannot catch this: read the method's parameter list in the decompiled CRC.
- **`TempDataType` is on the wire as a string** (`"RestrictedArea"`), not an int. Deserialize the DTO type
  rather than hand-rolling the reader, so `StringEnumFormatter` handles it.
- **The preset id is the controller's SET number**, sent by CRC. The server stores what it is given; it must
  not assign its own. `SaveAsdexTempDataPreset` is `Task<int?>` on the client: **nil** = saved,
  **-1** = "INVALID SET", **any positive value** = "DATA IN SET nn" (that object is already filed there).
  Saving also stamps `PresetId` onto the referenced object and re-broadcasts it — CRC hides objects whose
  SET is inactive, so without the stamp toggling a SET does nothing.
- **An area is filled, so its ring must enclose real area.** CRC's `DisplayEngine.ConstructPolygon`
  tessellates a temp-data ring; a zero-area outline (an out-and-back `A→B→A` list, or collinear points)
  produces no triangles and throws `vertexCount ('0') must be greater than or equal to '1'` in
  `WindowElementTempData.BuildArea`. A ring is drawn as an outline *plus* a hatched fill, so a line has to
  be a quad narrow enough to stay sub-pixel (10 ft, per `LINE_WIDTH_NM`) — at a visible width the hatch
  shows and the overlay reads as a band rather than a line. That throw is uniquely destructive: `BuildArea` constructs the polygon
  *before* registering it in `mRestrictedAreas`, and the build loop selects on `!ContainsKey(id)`, so the
  bad object is retried on every `RefreshTempDataRequested` forever — dropping every later object and SET
  mid-batch and freezing the DCB. None of it is logged, because CRC builds its hub with no
  `ConfigureLogging`, so server→client handler exceptions are swallowed. Draw a line as a thin quad;
  `FacilityTempDataStore` drops degenerate rings and `SurfaceTempDataGeometryTests` guards the committed
  sidecars.
- **An area is a `GeoRegion`, not a bare point list.** vNAS types three fields as `GeoRegion`
  (`vatsim-vnas/common/GeoRegion.cs`) — a `[MessagePackObject]` whose `[Key(0)]` is the point list, so the
  wire form is `[[[lat,lon],[lat,lon]]]`: one element *containing* the points. Those three are
  `AsdexTempDataDto.Area` (Key 6), `SaabSaidTempDataDto.Area` (Key 6), and `AsdexRunwayDto.Area` (Key 1).
  Everything else that looks like a point list is genuinely flat `List<GeoPoint>` — hold-bar `Points`,
  `AsdexTargetDto.HistoryLocations`, `EramRouteLineDto.Points` — so do not sweep the wrapper across them.
  Getting this wrong breaks both directions silently: CRC throws mid-decode, and because
  `ClientSpoke.ReceiveAsdexTempDatas` decodes the whole list in one pass, a single bad area drops every
  object in the message and the display just stays empty. Inbound, the dispatch try/catch swallows it and
  the drawn area vanishes. Round-tripping our own DTOs cannot catch it — both sides agree on whatever we
  write — so `CrcGeoRegionWireShapeTests` asserts the literal bytes and decodes hand-written vNAS-shaped
  bytes back.
- **Broadcasts must carry the facility id.** CRC keys subscriptions on the whole `Topic` record, facility
  included (`EntitySubscriptionManager`: `where e.Topic == topic`), so a push addressed to a null facility
  is silently dropped client-side. `BuildInitialData` gets this right for free by echoing the subscribed
  topic; the live push path has to pass it explicitly.

Tests: `CrcSurfaceTempDataWireTests` (wire shape), `CrcGeoRegionWireShapeTests` (the `GeoRegion` byte
encoding, both directions), `SurfaceTempDataStoreTests` (merge, tombstones, restart persistence),
`SurfaceTempDataSeedingTests` (room seeding, cross-room, lobby pull, unload),
`CrcTempDataPropagationTests` (fan-out to the other displays, over the real broadcast service),
`SurfaceTempDataExportTests`.

## STARS keyboard & slew commands — `CrcClientState.Stars.cs`

CRC STARS per-track keyboard/slew amends are handled in `CrcClientState.Stars.cs`. Most route through the single-owner canonical pipeline via `DispatchCrc(callsign, "<verb>", identity)` → `RecordAndDispatch` (replay-durable, inheriting ownership/undo/broadcasts for free): `SP1`/`SP2`, `PRA n`, `TA n`, `CRUISE n`, `CAINH`, `DROP`. Only two paths mutate state directly and warrant scrutiny: Mode-C inhibit (a display bool) and beacon.

- **Beacon amend sets `AssignedCode` only, never `Code`.** A STARS beacon amend (`M<FLID> ####`, the FP Editor beacon field, or `AmendFlightPlan(BeaconCode:)`) writes `Transponder.AssignedCode`; the pilot keeps squawking `Transponder.Code` until told `SQ` (which snaps `Code = AssignedCode`). The datablock mismatch until then is intentional, and `FpCreatorAutoTrack` correctly won't auto-acquire while `Code != AssignedCode`. Beacon input is **octal** — reject digits 8/9 with `FORMAT`.
- **Keyboard `<HND OFF>` arrives with `TrackId = null`.** A bare keyboard handoff-accept carries `Type=Handoff, Param=<callsign>, TrackId=null` (CRC auto-fills the nearest inbound handoff's callsign); clicking the datablock instead sends `Implied` with the trackId.

  When `type==Handoff && trackId==null && param non-empty`, resolve the aircraft by the trailing FLID token (`ResolveKeyboardFlid`), then `CrcHandoffCommand` routes it (single token = accept inbound / recall outbound via `CrcHandoffAcceptOrRecall`; two tokens = initiate). Resolving only by the clicked `trackId` regressed the keyboard path to `TRACK NOT FOUND`.
- **What each flight-plan-create surface does about an existing plan.** Four entries can file a plan and they do not share one rule — the discriminator is the *existing* plan's flight rules, not whether one exists:

  | Surface | No plan | Existing VFR | Existing IFR (incl. OTP) |
  |---|---|---|---|
  | `DA` (F6 / abbreviated, `CreateAbbreviatedFlightPlanCommand`) | create | `DUP NEW ID` | `DUP NEW ID` |
  | `VP` (F9 / implied, `CreateFlightPlanCommand` filing VFR) | create | amend | `DUP NEW ID` |
  | `FP` (the same command filing IFR/OTP) | create | amend | amend |
  | ERAM `VP` keyboard (`CrcClientState.DispatchVp`) | create | amend | `DUP NEW ID` |
  | CRC FP-editor File (`HandleCreateOrAmendFlightPlanAsync`) | create | amend | amend |

  `DA` is create-only because `docs/crc/stars.md` Table 23 calls it "Create abbreviated flight plan". Table 23 reads "Create **or amend** VFR flight plan" for the F9 form, and *VFR* is load-bearing on **both** sides of that sentence.

  `VP` and `FP` are one `CreateFlightPlanCommand` under two spellings — the canonical carries the rules, so `CommandParser` files `VP` as `VFR` and promotes an `OTP/NNN` altitude to `OTP`, while `CommandDescriber.FormatCreateFlightPlanCanonical` emits `VP …` only for VFR rules.

  The guard therefore keys on the *incoming* rules as well as the existing plan: a **VFR filing** over a non-VFR plan is `DUP NEW ID`, because it would silently convert that plan to VFR and drop its cruise altitude, while `FP` amends whatever is on file and is the only typed way to edit an IFR plan wholesale.

  A VFR-on-top plan counts as non-VFR (YAAT normalises OTP's `FlightRules` to `IFR`; VFR-on-top is an IFR clearance, AIM 4-4-8). ERAM `VP` hard-codes `FlightRules: "VFR"`, so it is always a VFR filing and always takes the reject. The FP editor is the exception: it is a general flight-plan dialog rather than the `VP` command, so it amends whatever is on file.

  It gets there by branching on `isCreate && !ac.FlightPlan.HasFlightPlan` — a create against an existing plan falls through to `HandleStructuredAmend` instead of `RecordAndDispatchFlightPlan`, so the dialog's speed, remarks and assigned beacon are applied rather than dropped by the four-field `CreateFlightPlanCommand`, and it inherits that path's `ILL TRK` ownership gate.

  Two notes for the next reader. ERAM `VP`'s row deliberately diverges from `docs/crc/eram.md` §VP Command, which describes it as filing "for a Track with no active flight plan": that wording names no rejection response and the string `DUP` appears nowhere in `eram.md`, so the blanket create-only guard there had been inferred rather than transcribed.

  And because refiling overwrites a plan already on file, ERAM `VP` also takes `RejectIfNotEditable` (7110.65 §5-13-3), the same flight-data edit gate as `QZ`/`QQ`/`QU`/`AM` — unowned filed freely, another sector's track `NOT YOUR TRACK`, no active position `NOT ACTIVE`. That guard's absence had been masked by the create-only rejection.
- **TRK RPOS Forms 1 & 3 un-park in place.** (Form 2's parked-datablock split is under **DTO mapping**, above.) Forms 1/3 emit `RPOSMOVE {from} {to}`; because YAAT has one surveillance source per callsign, a parked datablock can only re-bind to its *own* track (AID must match — enforced `from==to` in the hub→handler); cross-flight rebind is rejected `ILL TRK`.

  `RPOSLOC`/`RPOSMOVE` are server-internal canonicals (CRC-handler only, never user-typed), routed through `DispatchCrc` + a `RecordingManager` Reposition kind. Snapshot schema went V13→V14 (`DataBlock` nullable, defaults `Bound`).

## Automatic primary scratchpad

STARS shows the **destination airport** in the primary-scratchpad slot when no controller-entered SP1 is present, so a
controller can see where a track is going without anyone typing a scratchpad. In real CRC this is a *render-time*
fallback (`DisplayElementTracks.GetScratchpads`) — it never crosses the wire. YAAT's instructor radar has no CRC
renderer, so the server projects the same value into `AircraftStateDto.AutoScratchpad1` for its own client only.

Rules, ported from the decompile (`AutoScratchpadResolver`, first-match wins):

| Condition | Result |
|---|---|
| `Scratchpad1` non-empty | null — the real scratchpad renders instead |
| `WasScratchpad1Cleared` | null — an explicit clear must stick |
| primary arrival && `area.ShowDestinationPrimaryArrivals` | destination |
| satellite arrival && `area.ShowDestinationSatelliteArrivals` | destination |
| departure && `area.ShowDestinationDepartures` | destination |
| otherwise (incl. overflights) | null |

Classification (`TrackManager.UpdateFlightType`): departure/destination resolve to **FAA ids** first
(`NavigationDatabase.TryResolveFaaId`), then a track is a *departure* when its departure airport is in
`StarsConfig.InternalAirports`, an *arrival* when its destination is, and a *primary arrival* when the destination
equals **`area.TowerListConfigurations[0].AirportId`** — **not** `UnderlyingAirports`, which is unrelated here and
genuinely differs in real config (ZOA NCT area D: tower list `OAK`, underlying `SFO`). Areas with no tower list have no
primary airport, so every facility arrival there is a satellite arrival. A flight both departing and arriving inside the
facility hits the arrival branches first. Neither endpoint internal ⇒ overflight ⇒ no fallback.

**The fallback is not truncated.** STARS applies the 3-character (4 with `Allow4CharacterScratchpad`) limit only to
controller-entered text — `GetScratchpads` calls `Substring` on the `track.Scratchpad1` branch alone and assigns
`destination` verbatim in all three fallback branches. Clipping it would render a `CYVR` departure as `CYV`, which
reads like an adapted 3-letter code.

Three things to preserve:

- **Never persist it to `ac.Stars.Scratchpad1`.** That field ships to CRC on `StarsTrackDto`, so CRC would treat the
  synthetic destination as a controller entry — bypassing its own per-area gating and breaking the SP1 clear/undo
  toggle for the student. The projection is display-only and YAAT-wire-only; `ToStarsTrack` is deliberately untouched.
- **The CRC wire needs no change.** CRC already receives `Scratchpad1`, `WasScratchpad1Cleared`, and
  `FlightPlanDto.Destination`, and computes this fallback itself.
- **`ScratchpadRuleEngine.Apply` honors the cleared flag too** — it runs at every track-acquisition event, so without
  that guard an accepted handoff would silently re-populate a scratchpad the controller had just cleared.

Tests: `AutoScratchpadResolverTests` (branch matrix against the real ZOA snapshot).

## Scenario unload — resetting per-room CRC state

`TrainingRoom` is reused across scenarios, so its per-room CRC session state leaks into the next scenario unless `ScenarioLifecycleService.ExecuteUnloadScenario` resets **and re-broadcasts** it (both the hub-unload path and load-over-existing go through here). CRC topics are additive, so a server-side `Reset()` alone leaves stale items on screen — the broadcast is the load-bearing half.

- `StripState.Reset()` + `StripBroadcaster.BroadcastFullStateAsync`; `TdlsState.Reset()` + `TdlsBroadcaster.BroadcastFullStateAsync`.
- `LineNumbers.Reset()` (server-only; the per-callsign delete loop already emits `DeleteStarsLineNumbers`).
- `EramState.ClearScenarioArtifacts()` (route lines) + `BroadcastEramRouteLinesClearAsync` — the per-callsign delete loop only clears *per-aircraft* artifacts, so non-per-aircraft ones need this room-wide topic clear.
- `AsdexState.Reset()` / `SaidState.Reset()` clear the per-tick termination drain and the coasting surface tracks — but **not** temp data or presets. Those are facility furniture, not scenario state; see "Surface temp data" below. The ASDE-X safety-logic configuration and the alerts it drives are scenario state (`SimScenarioState.AsdexSafetyLogicConfigs` / `.ActiveAsdexAlerts`), so they go with the engine the unload drops; once the engine is dropped the unload deletes every standing alert id and pushes each facility's configuration with every runway open and no inhibits, since CRC never removes a runway it was sent.
- ERAM FDB-open and point-out minimize are per-aircraft Sim state (`AircraftEramState.FdbOpenSectors` / `PointoutMinimizedSectors`, keyed by facility and sector), set by the recorded `FDB` / `MIN` entries and cleared by a successful `PO` apply, so they replay, rewind and leave with the aircraft; the unload has nothing room-wide to clear for them.
- **Preserve** ERAM `SectorConfigurations` (velocity-vector length, CRR color) and `QuickLook` — controller-workstation display *preferences*, not scenario data; wiping them on unload is a regression.

This is a different "four" than the *simulation* spawn queues that [scenario-loading-and-generation.md](scenario-loading-and-generation.md) says unload clears. Tests: `ScenarioUnloadWipesStateTests`.

## Pitfalls

- **Don't call `PositionRegistry` from session handlers.** Use `CrcSessionLifecycle` so the broadcasts fire.
- **`CrcClientState.Subscriptions` is a snapshot on purpose.** A client's read loop writes it on every `Subscribe`/`Unsubscribe` while the broadcast thread reads it — `CrcBroadcastService` both `foreach`es over it and runs LINQ against it in a dozen places.

  It is a `volatile Topic[]` replaced wholesale, never a mutable list: enumerating a `List<T>` that another thread is adding to throws `Collection was modified`, which would surface as an intermittent broadcast failure for whichever client happened to be subscribing at that moment (`CrcSubscriptionConcurrencyTests`). Writes are single-threaded per client, so the read-modify-write in `AddSubscription` needs no lock.
- **A fire-and-forget fan-out has to log its own failures.** The surface temp-data handlers start `BroadcastSurfaceTopicAsync` without awaiting it, so the ack doesn't wait on every subscriber's socket — which leaves the discarded task as the only place an exception could surface, and nothing observes it. It catches and logs for itself; strip that and a broken push vanishes with no trace on either side, since CRC's hub has no logging either (`CrcSurfaceFanOutFailureTests`).
- **CRC's delta keypress is U+0080, not backtick.** Normalize once at the parser boundary; don't add per-handler workarounds. (See `project_crc_delta_wire_encoding`.)
- **A delta-prefixed implied entry is an interfacility handoff, not a scratchpad.** After normalization, a leading backtick on an implied slew (e.g. `` `3`` → FAT, `` `31H`` → FAT Chandler) decodes via the sender facility's `starsHandoffIds` (`ArtccConfigResolver.ResolveStarsHandoffCode`) and initiates a handoff — it must never fall through to the `SP1` primary-scratchpad write. A receiving facility the sender's ARTCC config does not hold (FAT's `` `21N`` → ZLA's BFL_N_APP) resolves from the scenario roster (`ResolvedAtcPosition`, by facility and TCP; the required `roster` parameter of `ResolveStarsHandoffCode`), with no default sector there, so a bare number to it stays unresolved.

  `ResolveTcpToOwner` chains `ResolveTcpCode → ResolveEramCode → ResolveStarsHandoffCode` so the canonical `HO `{code}` resolves the same way the inbound implied path routes it. A delta entry that doesn't decode (including a neighbouring-ARTCC position not on the roster) returns `ILL POS`.
- **An implied entry is a TCP handoff only with TCP shape.** Without a delta, an implied slew is read as a handoff only when the text is one subset digit plus one sector letter (`2B`), as CRC's own client reads it (`ArtccConfigResolver.ExpandTcpShorthand` returns null for anything longer); a runway such as `29L` or `12A` falls through to scratchpad 1. A TCP-shaped entry that names no TCP is still `ILL POS` (`CrcImpliedTcpShapeTests`).
- **An implied callsign plus a slew on a planless, untracked target files a plan and starts the track.** Typing a callsign and slewing its target files an abbreviated VFR plan (assigned beacon code, empty type, route, departure and destination) and starts the track owned by the slewing position; the readout is `{cs} {code} {tcp}` (`NO ROUTE` as the second line), and a typed type keeps its echo with the TCP appended. A callsign plus ENTER files the plan only (`{cs} {code}` / `NO ROUTE`). An empty filed type omits the `????` placeholder from the STARS readout. A failed create starts no track and sends no readout. An explicit `INIT CNTL` on a planless track still answers `NO FLIGHT` (`CrcClientState.Stars.cs` `CrcImpliedCallsignSlewAsync`; `Yaat3798CallsignSlewPlanlessTests`).
- **Mid-session subscribers see only initial data + future deltas.** If your "update" only fires through change tracking, late joiners get whatever `BuildInitialData` returns — extend both.
- **`SysUid` is not the CID.** It's a signed 32-bit hash CRC computes client-side. Don't try to map it back to a VATSIM CID.
- **MessagePack `[Key]` is positional and load-bearing.** Renumbering breaks every connected CRC client. Always append.
- **Tower-vs-TRACON facility resolution is sticky.** Bays resolve through the facility hierarchy; getting this wrong sends a strip command to the wrong facility (see [flight-strips.md](flight-strips.md) for the gotcha).
- **`Ground.Layout` is `[JsonIgnore]`.** ASDEX visibility uses runtime layout, not snapshot data — restore re-resolves layouts by airport ID.
- **CRC FP amendment sends equipment in two fields.** `CreateOrAmendFlightPlan` Key 2 `Equipment` is an ICAO display string (e.g. `C182/L-DOV/C`); Key 16 `FaaEquipmentSuffix` is the canonical suffix. Use `FlightPlanNormalization.ResolveTypeAndSuffix`: split Key 2 on the first `/` for the type, prefer Key 16 for the suffix. Slash-splitting Key 2 for the suffix yields garbage like `L-DOV/C`, so with Key 16 empty the Key 2 tail counts only when it is a single letter (an FAA suffix); an ICAO display-form tail (`M-V/N`, `L-DOV/C`) is ignored (amend leaves the suffix unedited, create files the type bare and the new-plan `A` default applies).
- **An FPE amend on a planless target files the plan.** YAAT emits a blank `FlightPlanDto` for radar-only cold-call targets (`DtoConverter.ToFlightPlan`, `HasFlightPlan==false` branch), so CRC's Flight Plan Editor submits an `AmendFlightPlan` (not Create) for them.

  `SimulationEngine.AmendFlightPlan` therefore promotes a planless target to a filed plan — sets `HasFlightPlan=true` and draws a discrete beacon from `BeaconCodePool` (by the rules and destination as amended, [scenario-loading-and-generation.md](scenario-loading-and-generation.md)) when `AssignedCode==0` — so the editor surfaces a code. A recycle ("new code" button, `RequestNewBeaconCode`) on a planless target assigns nothing: the sim refuses it with `<callsign> has no flight plan`, CRC STARS answers `NO FLIGHT`, and the refused request is not recorded. The blank `FlightPlanDto` is why CRC's beacon button is live for planless aircraft at all. The same rule covers STARS multifunction `M` with four digits on an owned planless track (`NO FLIGHT`) and the ERAM bare `QB <flid>`, a `QB` list holding a planless flight (the whole list is rejected) and `DQ <flid>` (`NO FLIGHT PLAN`).

  It is the single owner of "filing establishes the plan + assigns a beacon"; the typed `DA`/`VP`/`NEW` create path reaches it through its own amend. `RequestNewBeaconCode` (recycle) releases the code and draws another by the plan's rules and destination as they stand, so a changed destination can move the flight to another bank. It is recorded as `RecordedRequestNewBeaconCode` so it replays on rewind, and the `BeaconCodePool` cursors and random stream round-trip in `BeaconCodePoolDto`.
- **CRC clients are born in the lobby with `RoomId=""`.** Position-registry entries are created at `HandleStartSession` (before any room bind), so `TryBindToRoom`/`UnbindFromRoom` must call `SyncRegistryRoomId` → `CrcSessionLifecycle.SetPositionRoom` for the primary and every secondary.

  Otherwise the derived attendance set (`PositionRegistry.AttendedPositionIds`: `IsActive` AND `RoomId==roomId`) misses the active student, the engine's `Attendance` never records it, and the auto-accept gate steals the track.
- **A lobby client subscribes before it has a room, so the bind path has to redo the subscribe's work.** CRC subscribes once, at session start. When the CID doesn't match any room, every `HandleSubscribe` returns an ack and withholds initial data; `TryBindToRoom` → `SendInitialDataForSubscriptionsAsync` replays it later.

  Anything `HandleSubscribe` does *besides* `BuildInitialData` has to happen on the replay too — temp-data seeding was missed, so a pulled client got tracks and targets but drew an empty surface (no finals) for the rest of the session.

  Local dev always takes this path: `/auth/dev` mints CID `0000001` for the training client while CRC negotiates with the real VATSIM CID, so the CID-keyed bind can never match. `DevCrcAutoBind.ResolveSoleRoom` covers that gap in Development only — one room, its members all one CID, one unbound CRC client — from `CrcWebSocketHandler` on connect and from `TrainingHub.CreateRoom` for the reverse ordering.

  Outside Development, and any time those conditions don't hold, "Pull" in Room Members is the only way in. Widening that gate hands a CRC display someone else's room, so `DevCrcAutoBindTests` covers each refusal reason.
- **Duplicate-beacon detection must filter to discrete codes.** `ComputeDuplicateBeaconCodes` skips non-discrete (XX00) codes to mirror CRC's `IsDiscrete`; without it, shared codes like 1200 (VFR) and the SPCs render "DB" on STARS / "DUP BCN" on ASDEX. CRC trusts the `IsDuplicateBeaconCode` flag wholesale, so the server is the only place to prevent false positives.
- **There is no "blue" STARS datablock.** Datablock colors are white = `sColorOwnedDataBlock`, LimeGreen = `sColorUnownedDataBlock`, yellow = `sColorPointOut`, cyan = `sColorHighlightedDataBlock` (from the decompiled CRC — see [README.md](README.md) → Reference material for the repo path). The blue `FromArgb(30,120,255)` is the target *symbol* color, not a datablock — don't reach for a "blue datablock" state that doesn't exist.
- **Unsupported (ghost) STARS tracks carry no history trail.** A ghost overlay (`GHOST` command → `ac.Ghost.IsUnsupported` + `Ghost.Latitude/Longitude`) overrides `StarsTrackDto.Location` to the placed lat/lon, but CRC draws the blue history trail (`sColorHistoryTrails`) at each `History[i].Location` *independently* of `Location`.

  If `DtoConverter.ToStarsTrack` populated `History` from the aircraft's real `PositionHistory`, the trail rendered as a stray blue dot offset from the ghost (the aircraft is typically parked/below-floor, so all samples cluster at one real spot). `ToStarsTrack` therefore emits `History = []` for an unsupported ghost, matching `ToParkedDataBlock` and real STARS (an unsupported data block "is not currently supported by radar data, and never was" — `docs/crc/stars.md`).
- **The STARS readout (preview) area is the single-client push channel.** `CrcClientState.SendStarsReadoutAreaAsync(lines)` sends an unsolicited `ReceiveStarsReadoutArea` (`StarsReadoutAreaDto{Tcp, Lines}`) over *this* client's own WebSocket; CRC renders it in the STARS preview area, pixel-identical to a native command rejection like `ILL TRK`, auto-clearing after 15 s. It is scoped by the client's own TCP, so it reaches only the requesting controller.

  Use it to give feedback on tool-window actions whose ack CRC discards — e.g. an FP-editor `AmendFlightPlan` or `RequestNewBeaconCode` rejected for a track another sector owns, surfaced as `ILL TRK` (the STARS-native `RequireOwnership` term); the amend hub method is a void `Task` the client never reads, so a bare nil-ack is indistinguishable from a bug.

  Do **not** reach for `BroadcastCrcTerminal` for this — it sends a `TerminalBroadcast` to the *instructor's* YAAT client over the training hub, not the student's CRC scope.

## File map

One entry per file; paths are relative to `src/Yaat.Sim/`.

```
# Simulation/Eram/ — ERAM CRR-group, conflict-alert-settings and sector-message core types, engine-owned (SimulationEngine.Eram.cs owns the dictionary, the settings + dirty flags)
EramRoomSettings.cs            # The room's per-facility conflict-alert settings (CA and MCI function, sectors whose CA or MCI display is off). Copy-on-write: every write publishes a
                               # new immutable FrozenDictionary of EramFacilityConflictSettings records and bumps Version (unique across instances, so an engine swap never reads as
                               # unchanged), so the CRC broadcast reads without the room gate. TryApply takes a RecordedEramRoomEntry's four absolute shapes (CA {CA|MCI} FUNCTION
                               # {ON|OFF}, CA {CA|MCI} DISPLAY {sector}… {ON|OFF}); a facility back at the defaults is dropped; ShowsConflict(facility, sector, isMciPair) is the per-sector filter and HiddenSectors(facility, isMciPair) its sector half as a list, which the conflict broadcast carries
EramWeatherReports.cs          # The room's ERAM `WX` weather reports, keyed by ICAO station (last entry wins); expire at the first :53 after entry by sim time (`SimulationEngine.ExpireEramWeatherReports` in the end-of-second weather step); snapshotted, recorded, replayed; never broadcast to clients
EramSectorMessages.cs          # The room's ERAM sector messages: one EramSectorMessage(FacilityId, SectorId, Text) per facility and sector, copy-on-write like EramRoomSettings (one volatile swap of a
                               # FrozenDictionary). TryApply takes a RecordedEramRoomEntry's two absolute shapes (SM {sector} {text} stores or overwrites, SMDE {sector} deletes) and refuses anything else;
                               # TryGet / Messages read, Replace / Clear serve snapshot restore and replay t=0
EramCrrGroup.cs                # EramCrrGroup(Label, EramCrrColor Color, Latitude, Longitude) + the EramCrrColor enum mirroring the wire CrrColor (parity pinned on
                               # both sides); the wire EramCrrGroupDto stays server-side behind DtoConverter.ToEramCrrGroupDto
```
