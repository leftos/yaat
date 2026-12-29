using System.Globalization;
using System.Text.Json.Serialization.Metadata;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Yaat.Client.Logging;
using Yaat.Client.Tdls.Services;
using Yaat.Sim;
using Yaat.Sim.Logging;
using Yaat.Sim.Simulation.Actions;

namespace Yaat.Client.Services;

public sealed class ServerConnection : IStripsTransport, ITdlsTransport, IAsyncDisposable
{
    private readonly ILogger _log = AppLog.CreateLogger<ServerConnection>();

    /// <summary>Puts the hub's source-generated JSON contexts (Core, Strips, Tdls) at the head of the payload resolver chain.</summary>
    /// <param name="payloadOptions">The SignalR JSON protocol's payload serializer options.</param>
    internal static void UseHubJsonContexts(System.Text.Json.JsonSerializerOptions payloadOptions)
    {
        IList<IJsonTypeInfoResolver> chain = payloadOptions.TypeInfoResolverChain;
        chain.Insert(0, YaatHubJsonContext.Default);
        chain.Insert(1, YaatStripsHubJsonContext.Default);
        chain.Insert(2, YaatTdlsHubJsonContext.Default);
    }

    private HubConnection? _connection;
    private PeriodicTimer? _heartbeatTimer;
    private CancellationTokenSource? _heartbeatCts;

    /// <summary>
    /// One take-control prompt at a time. Every window over this connection — the radar children, vStrips, vTDLS — sends
    /// through <see cref="SendCommandAsync"/>, so a command issued while the modal is up would stack a second dialog on
    /// top of it.
    /// </summary>
    private readonly SemaphoreSlim _takeControlGate = new(1, 1);

    /// <summary>
    /// Whether the room is playing a tape back, as of the last word the server sent: the per-tick
    /// <c>SimulationStateChanged</c> push, a rewind or recording-load result, a join, or a timeline read. Drives
    /// <see cref="WouldTakeControl"/>.
    /// </summary>
    internal bool IsPlaybackMode { get; set; }

    public event Action<AircraftDto>? AircraftUpdated;
    public event Action<string>? AircraftDeleted;
    public event Action<AircraftDto>? AircraftSpawned;

    /// <summary>
    /// A room member restarted the scenario. Carries the room's post-restart aircraft manifest — live
    /// aircraft plus re-queued delayed spawns — because the restart tears the world down with
    /// broadcasts suppressed, so no <see cref="AircraftDeleted"/> arrives for the abandoned run's
    /// aircraft. Handlers must replace their aircraft list wholesale rather than merge. Also carries the
    /// active runways the restart kept, which replace the client's copy.
    /// </summary>
    public event Action<ScenarioRestartedDto>? ScenarioRestarted;

    /// <summary>
    /// Another room member rewound the timeline. Carries the post-rewind manifest for the same reason
    /// <see cref="ScenarioRestarted"/> does. Never raised on the client that issued the rewind — it
    /// applies the identical manifest from the RPC result instead.
    /// </summary>
    public event Action<List<AircraftDto>>? ScenarioRewound;

    /// <summary>
    /// Another room member loaded a recording. Carries the whole load result rather than a manifest —
    /// a recording swaps the scenario and puts the room into playback, so the scope needs the new
    /// scenario identity and tape as well as the aircraft. Never raised on the loading client, which
    /// applies the identical result from the RPC.
    /// </summary>
    public event Action<RewindResultDto>? RecordingLoaded;
    public event Action<bool, int, double, bool, double>? SimulationStateChanged;
    public event Action<string?>? Reconnected;
    public event Action<Exception?>? Reconnecting;
    public event Action<Exception?>? Closed;

    /// <summary>
    /// Fires once after <see cref="ConnectAsync"/> completes a successful
    /// initial handshake. Distinct from <see cref="Reconnected"/>, which only
    /// fires after a transport drop. Subscribers tracking "is the SignalR
    /// link live" need both — without this event the very first connect
    /// goes unnoticed and dependent UI stays in its disconnected state.
    /// </summary>
    public event Action? Connected;
    public event Action<TerminalBroadcastDto>? TerminalEntryReceived;
    public event Action<PilotTransmissionBroadcastDto>? PilotTransmissionReceived;
    public event Action<RoomMemberChangedDto>? RoomMemberChanged;
    public event Action<CrcLobbyChangedDto>? CrcLobbyChanged;
    public event Action<RpoLobbyChangedDto>? RpoLobbyChanged;
    public event Action<CrcRoomMembersChangedDto>? CrcRoomMembersChanged;
    public event Action<WeatherChangedDto>? WeatherChanged;
    public event Action<NexradChangedDto>? NexradChanged;
    public event Action<ArrivalGeneratorsChangedDto>? ArrivalGeneratorsChanged;
    public event Action<HeldDeparturesChangedDto>? HeldDeparturesChanged;
    public event Action<ActiveRunwaysChangedDto>? ActiveRunwaysChanged;
    public event Action<TimersChangedDto>? TimersChanged;
    public event Action<BookmarksChangedDto>? BookmarksChanged;
    public event Action<ConflictAlertsChangedDto>? ConflictAlertsChanged;
    public event Action<EramCrrGroupsChangedDto>? EramCrrGroupsChanged;
    public event Action<CoordinationListsChangedDto>? CoordinationListsChanged;
    public event Action<AtpaResultsChangedDto>? AtpaResultsChanged;
    public event Action<PositionDisplayConfigDto>? PositionDisplayChanged;
    public event Action<ScenarioLoadedDto>? ScenarioLoaded;
    public event Action<ScenarioUnloadedDto>? ScenarioUnloaded;
    public event Action<AircraftAssignmentsDto>? AircraftAssignmentsChanged;
    public event Action<SessionSettingsDto>? SessionSettingsChanged;
    public event Action<LiveTrafficStatusDto>? LiveTrafficStatusChanged;
    public event Action<string>? KickedFromRoom;
    public event Action<string>? RoomRetired;
    public event Action<int, int>? ExportRecordingProgress;

    /// <summary>
    /// A room member started a rewind: the room's id for the jump, its target (sim seconds), the member's initials as the
    /// room shows them, and whether the jump is this client's own.
    /// </summary>
    public event Action<long, double, string, bool>? RewindStarted;

    /// <summary>A rewind's re-run in the room: its jump id, the re-ticked seconds done and the total; done equal to total ends it.</summary>
    public event Action<long, int, int>? RewindProgress;
    public event Action<ScenarioLoadProgressDto>? ScenarioLoadProgress;
    public event Action<string?>? RoomLoadingChanged;
    public event Action<FlightStripsStateDto>? FlightStripsStateChanged;
    public event Action<List<StripItemDto>>? StripItemsChanged;
    public event Action<TdlsItemDto>? TdlsItemChanged;
    public event Action<TdlsItemRemovedDto>? TdlsItemRemoved;
    public event Action<TdlsStateDto>? TdlsStateChanged;
    public event Action<string, string?>? RoomAvailableForCid;
    public event Action<DateTime, string, int>? ServerRestarting;
    public event Action? ServerRestartReady;
    public event Action<List<RestoredRoomInfoDto>>? ServerRestartComplete;

    /// <summary>
    /// Strip-side projection of <see cref="ScenarioLoaded"/> +
    /// <see cref="ScenarioUnloaded"/>. Fires the new
    /// <see cref="FlightStripsConfigDto"/> on scenario load (may be
    /// <c>null</c> if the loaded scenario has no strips support) and
    /// <c>null</c> on scenario unload. Drives <c>VStripsViewModel</c>
    /// without leaking the broader <see cref="ScenarioLoadedDto"/>
    /// (which embeds <c>AircraftDto</c> and would force the
    /// WASM-clean Strips assembly to take a runtime dep on Core).
    /// </summary>
    public event Action<FlightStripsConfigDto?>? StripsConfigChanged;

    /// <summary>
    /// Strip-side projection of <see cref="WeatherChanged"/> — just the raw
    /// METAR strings, so the WASM-clean Strips assembly's
    /// <c>IStripsTransport</c> doesn't take a dep on <see cref="WeatherChangedDto"/>.
    /// Fired alongside <see cref="WeatherChanged"/> from the same hub handler.
    /// </summary>
    public event Action<IReadOnlyList<string>>? MetarsChanged;

    public bool IsConnected => _connection?.State == HubConnectionState.Connected;

    public async Task ConnectAsync(string serverUrl, Func<Task<string?>> accessTokenProvider, CancellationToken ct = default)
    {
        if (_connection is not null)
        {
            await DisconnectAsync();
        }

        string hubUrl = serverUrl.TrimEnd('/') + "/hubs/training";
        _log.ConnectingTo(hubUrl);

        _connection = new HubConnectionBuilder()
            .WithUrl(
                hubUrl,
                options =>
                {
                    // Supplies the YAAT session token as the SignalR access token. It rides as the
                    // access_token query string on the WebSocket negotiate, where the server's
                    // JwtBearer handler lifts it onto the request.
                    options.AccessTokenProvider = accessTokenProvider;
                }
            )
            .WithAutomaticReconnect(new YaatReconnectPolicy())
            .AddJsonProtocol(options =>
            {
                // Insert both source-generated contexts at the head of the
                // chain so SignalR resolves every DTO via compile-time
                // metadata. The Strips context owns the strip-side payloads
                // (FlightStripsStateDto, StripItemDto, FlightStripsConfigDto,
                // AccessibleFacilityDto, CommandResultDto) and lives in
                // Yaat.Client.Strips so the WASM client can ship without
                // Core. The Core context owns everything else (room state,
                // aircraft, weather, CRC). Resolver chains are consulted per
                // type, so each registration is self-contained.
                //
                // Falling through to the default reflection-based resolver
                // afterwards covers the few primitives source-gen still
                // passes through (cancellation tokens, Guid, etc.) and lets
                // the desktop client keep working unchanged. In WASM the
                // chain stops at the matching source-gen entry for any DTO
                // we registered, sidestepping the reflection-disabled-by-
                // default failure that blew up JoinRoom.
                UseHubJsonContexts(options.PayloadSerializerOptions);
            })
            .Build();

        _connection.On<AircraftDto>("AircraftUpdated", dto => AircraftUpdated?.Invoke(dto));

        _connection.On<string>("AircraftDeleted", cs => AircraftDeleted?.Invoke(cs));

        _connection.On<AircraftDto>("AircraftSpawned", dto => AircraftSpawned?.Invoke(dto));

        _connection.On<ScenarioRestartedDto>("ScenarioRestarted", restarted => ScenarioRestarted?.Invoke(restarted));

        _connection.On<List<AircraftDto>>("ScenarioRewound", manifest => ScenarioRewound?.Invoke(manifest));

        _connection.On<RewindResultDto>(
            "RecordingLoaded",
            dto =>
            {
                NotePlaybackMode(dto);
                RecordingLoaded?.Invoke(dto);
            }
        );

        _connection.On<bool, int, double, bool, double>(
            "SimulationStateChanged",
            (paused, rate, elapsed, isPlayback, tapeEnd) =>
            {
                IsPlaybackMode = isPlayback;
                SimulationStateChanged?.Invoke(paused, rate, elapsed, isPlayback, tapeEnd);
            }
        );

        _connection.On<TerminalBroadcastDto>("TerminalBroadcast", dto => TerminalEntryReceived?.Invoke(dto));

        _connection.On<PilotTransmissionBroadcastDto>("PilotTransmissionBroadcast", dto => PilotTransmissionReceived?.Invoke(dto));

        _connection.On<RoomMemberChangedDto>("RoomMemberChanged", dto => RoomMemberChanged?.Invoke(dto));

        _connection.On<CrcLobbyChangedDto>("CrcLobbyChanged", dto => CrcLobbyChanged?.Invoke(dto));

        _connection.On<RpoLobbyChangedDto>("RpoLobbyChanged", dto => RpoLobbyChanged?.Invoke(dto));

        _connection.On<CrcRoomMembersChangedDto>("CrcRoomMembersChanged", dto => CrcRoomMembersChanged?.Invoke(dto));

        _connection.On<WeatherChangedDto>(
            "WeatherChanged",
            dto =>
            {
                WeatherChanged?.Invoke(dto);
                MetarsChanged?.Invoke(dto.Metars ?? []);
            }
        );

        _connection.On<NexradChangedDto>("NexradChanged", dto => NexradChanged?.Invoke(dto));

        _connection.On<ArrivalGeneratorsChangedDto>("ArrivalGeneratorsChanged", dto => ArrivalGeneratorsChanged?.Invoke(dto));
        _connection.On<HeldDeparturesChangedDto>("HeldDeparturesChanged", dto => HeldDeparturesChanged?.Invoke(dto));
        _connection.On<ActiveRunwaysChangedDto>("ActiveRunwaysChanged", dto => ActiveRunwaysChanged?.Invoke(dto));
        _connection.On<TimersChangedDto>("TimersChanged", dto => TimersChanged?.Invoke(dto));
        _connection.On<BookmarksChangedDto>("BookmarksChanged", dto => BookmarksChanged?.Invoke(dto));
        _connection.On<ConflictAlertsChangedDto>("ConflictAlertsChanged", dto => ConflictAlertsChanged?.Invoke(dto));
        _connection.On<EramCrrGroupsChangedDto>("EramCrrGroupsChanged", dto => EramCrrGroupsChanged?.Invoke(dto));
        _connection.On<CoordinationListsChangedDto>("CoordinationListsChanged", dto => CoordinationListsChanged?.Invoke(dto));
        _connection.On<AtpaResultsChangedDto>("AtpaResultsChanged", dto => AtpaResultsChanged?.Invoke(dto));

        _connection.On<PositionDisplayConfigDto>("PositionDisplayChanged", dto => PositionDisplayChanged?.Invoke(dto));

        _connection.On<ScenarioLoadedDto>(
            "ScenarioLoaded",
            dto =>
            {
                ScenarioLoaded?.Invoke(dto);
                StripsConfigChanged?.Invoke(dto.FlightStripsConfig);
            }
        );
        _connection.On<ScenarioUnloadedDto>(
            "ScenarioUnloaded",
            dto =>
            {
                ScenarioUnloaded?.Invoke(dto);
                StripsConfigChanged?.Invoke(null);
            }
        );
        _connection.On<AircraftAssignmentsDto>("AircraftAssignmentsChanged", dto => AircraftAssignmentsChanged?.Invoke(dto));
        _connection.On<SessionSettingsDto>("SessionSettingsChanged", dto => SessionSettingsChanged?.Invoke(dto));
        _connection.On<LiveTrafficStatusDto>("LiveTrafficStatusChanged", dto => LiveTrafficStatusChanged?.Invoke(dto));
        _connection.On<string>("KickedFromRoom", msg => KickedFromRoom?.Invoke(msg));
        _connection.On<string>("RoomRetired", msg => RoomRetired?.Invoke(msg));
        _connection.On<int, int>("ExportRecordingProgress", (current, total) => ExportRecordingProgress?.Invoke(current, total));
        _connection.On<long, double, string, bool>(
            "RewindStarted",
            (jumpId, target, byName, isOwn) => RewindStarted?.Invoke(jumpId, target, byName, isOwn)
        );
        _connection.On<long, int, int>("RewindProgress", (jumpId, done, total) => RewindProgress?.Invoke(jumpId, done, total));
        _connection.On<ScenarioLoadProgressDto>("ScenarioLoadProgress", dto => ScenarioLoadProgress?.Invoke(dto));
        _connection.On<string?>("RoomLoadingChanged", loadingBy => RoomLoadingChanged?.Invoke(loadingBy));
        _connection.On<FlightStripsStateDto>("FlightStripsStateChanged", dto => FlightStripsStateChanged?.Invoke(dto));
        _connection.On<List<StripItemDto>>("StripItemsChanged", items => StripItemsChanged?.Invoke(items));
        _connection.On<TdlsItemDto>("TdlsItemChanged", dto => TdlsItemChanged?.Invoke(dto));
        _connection.On<TdlsItemRemovedDto>("TdlsItemRemoved", dto => TdlsItemRemoved?.Invoke(dto));
        _connection.On<TdlsStateDto>("TdlsStateChanged", dto => TdlsStateChanged?.Invoke(dto));
        _connection.On<string, string?>("RoomAvailableForCid", (roomId, pulledBy) => RoomAvailableForCid?.Invoke(roomId, pulledBy));

        _connection.On<DateTime, string, int>(
            "ServerRestarting",
            (restartAt, reason, drainSeconds) => ServerRestarting?.Invoke(restartAt, reason, drainSeconds)
        );

        _connection.On("ServerRestartReady", () => ServerRestartReady?.Invoke());

        _connection.On<List<RestoredRoomInfoDto>>("ServerRestartComplete", rooms => ServerRestartComplete?.Invoke(rooms));

        _connection.Reconnecting += error =>
        {
            _log.ConnectionLostReconnecting(error);
            Reconnecting?.Invoke(error);
            return Task.CompletedTask;
        };

        _connection.Reconnected += connectionId =>
        {
            _log.ReconnectedWithId(connectionId);
            Reconnected?.Invoke(connectionId);
            return Task.CompletedTask;
        };

        _connection.Closed += error =>
        {
            _log.ConnectionClosedPermanently(error);
            Closed?.Invoke(error);
            return Task.CompletedTask;
        };

        await _connection.StartAsync(ct);
        _log.Connected();
        Connected?.Invoke();

        StartHeartbeat();
    }

    public async Task DisconnectAsync()
    {
        StopHeartbeat();

        if (_connection is null)
        {
            return;
        }

        await _connection.DisposeAsync();
        _connection = null;
        _log.Disconnected();
    }

    // --- Room lifecycle ---

    public async Task<string> CreateRoomAsync(string initials, string artccId, string kind)
    {
        EnsureConnected();
        return await _connection!.InvokeAsync<string>("CreateRoom", initials, artccId, kind);
    }

    /// <summary>
    /// Closes a room this caller created but could not join. The server refuses (throws) unless the caller is the room's
    /// creator and no other connection is a member.
    /// </summary>
    public async Task CloseRoomAsync(string roomId)
    {
        EnsureConnected();
        await _connection!.InvokeAsync("CloseRoom", roomId);
    }

    public async Task<RoomStateDto?> JoinRoomAsync(string roomId, string initials, string artccId, string kind)
    {
        EnsureConnected();
        RoomStateDto? state = await _connection!.InvokeAsync<RoomStateDto?>("JoinRoom", roomId, initials, artccId, kind);
        if (state is not null)
        {
            IsPlaybackMode = state.IsPlayback;
        }

        return state;
    }

    public async Task LeaveRoomAsync()
    {
        EnsureConnected();
        await _connection!.InvokeAsync("LeaveRoom");
    }

    public async Task<List<TrainingRoomInfoDto>> GetActiveRoomsAsync()
    {
        EnsureConnected();
        return await _connection!.InvokeAsync<List<TrainingRoomInfoDto>>("GetActiveRooms");
    }

    public async Task<TrainingRoomInfoDto?> FindRoomForMyCidAsync()
    {
        EnsureConnected();
        return await _connection!.InvokeAsync<TrainingRoomInfoDto?>("FindRoomForMyCid");
    }

    /// <summary>
    /// The ARTCCs whose scenario catalogs this controller may open a room for: the home ARTCC the server
    /// resolved from VATSIM/VATUSA first, then any ARTCC the server operator has granted. Create Room offers
    /// a picker only when there is more than one.
    /// </summary>
    public async Task<List<string>> GetMyPermittedArtccsAsync()
    {
        EnsureConnected();
        return await _connection!.InvokeAsync<List<string>>("GetMyPermittedArtccs");
    }

    /// <summary>
    /// The ARTCCs this controller may edit scenarios for, sorted: the server's answer from VATUSA roles, the home ARTCC for
    /// a controller VATUSA does not know, operator grants and authorized editors; every ARTCC under dev auth. A UI filter
    /// only (vNAS enforces on upload); <see cref="ArtccEditAccess"/> caches it with the stored session.
    /// </summary>
    public async Task<List<string>> GetMyEditableArtccsAsync(CancellationToken ct)
    {
        EnsureConnected();
        return await _connection!.InvokeAsync<List<string>>("GetMyEditableArtccs", ct);
    }

    // --- Scenario lifecycle ---

    /// <summary>
    /// Loads a scenario into the room. The request's <see cref="LoadScenarioRequestDto.ScenarioSidecarJson"/> is the scenario
    /// sidecar file's text a Test in Room load carries, which the server uses in place of its bundled sidecar ("{}" for none);
    /// null for every other load. Its <see cref="LoadScenarioRequestDto.LayoutOverrideIds"/> names the layout overrides this
    /// connection uploaded for this load (<see cref="UploadLayoutOverrideAsync"/>); empty for none, which also drops any this
    /// connection uploaded.
    /// </summary>
    public async Task<LoadScenarioResultDto> LoadScenarioAsync(LoadScenarioRequestDto request)
    {
        EnsureConnected();
        int byteSize = System.Text.Encoding.UTF8.GetByteCount(request.ScenarioJson);
        _log.SendingScenarioJSONToServerBytes(byteSize);
        return await _connection!.InvokeAsync<LoadScenarioResultDto>("LoadScenario", request);
    }

    /// <summary>
    /// ARTCC-tab load path, step 1. Resolves the canonical scenario JSON from the server's catalog,
    /// gated by the caller's permitted ARTCCs (home + operator grants) and verified VATSIM rating, so the
    /// client can run the difficulty/pacing setup before loading it back via <see cref="LoadScenarioAsync"/>.
    /// A non-null AccessDeniedReason means the scenario belongs to another ARTCC, the caller's rating is
    /// below its minimum, or the client isn't in a room — and no JSON is returned.
    /// </summary>
    public async Task<ScenarioJsonResultDto> GetScenarioJsonByIdAsync(string scenarioId)
    {
        EnsureConnected();
        return await _connection!.InvokeAsync<ScenarioJsonResultDto>("GetScenarioJsonById", scenarioId);
    }

    /// <summary>
    /// Fetches the scenario JSON the room's loaded scenario was loaded from, whichever member loaded it, for the generator
    /// editor's Save As, provided the room still runs <paramref name="expectedScenarioId"/>, the scenario the editor opened
    /// on. Mentor/instructor only — the hub throws otherwise. A non-null AccessDeniedReason means the client is not in a
    /// room, no scenario is loaded, the scenario belongs to an ARTCC the caller may not work, or the room's scenario changed
    /// since the editor opened; no JSON is returned then.
    /// </summary>
    public async Task<ScenarioJsonResultDto> GetLoadedScenarioJsonAsync(string expectedScenarioId)
    {
        EnsureConnected();
        return await _connection!.InvokeAsync<ScenarioJsonResultDto>("GetLoadedScenarioJson", expectedScenarioId);
    }

    /// <summary>
    /// Exports every aircraft in the room as scenario JSON (mentor/instructor only — the hub throws otherwise). A non-null
    /// DeniedReason means there was nothing to export and no JSON is returned.
    /// </summary>
    public async Task<ScenarioExportResultDto> ExportRoomAsScenarioAsync()
    {
        EnsureConnected();
        return await _connection!.InvokeAsync<ScenarioExportResultDto>("ExportRoomAsScenario");
    }

    /// <summary>
    /// Returns the scenarios the caller's verified VATSIM rating can load for the room's ARTCC, plus a
    /// count of scenarios hidden by the rating gate. The picker uses the count to surface "N scenarios
    /// hidden — requires a higher rating" inline.
    /// </summary>
    public async Task<ScenarioCatalogResponseDto> GetScenariosAsync()
    {
        EnsureConnected();
        return await _connection!.InvokeAsync<ScenarioCatalogResponseDto>("GetScenarios");
    }

    // --- Flight-strips facility discovery ---

    /// <summary>
    /// Lists every facility the current room's student position can open a
    /// strips window for. Drives the facility-switcher popup and the
    /// 'Open strips window…' picker in the main client.
    /// </summary>
    public async Task<List<AccessibleFacilityDto>> GetAccessibleFacilitiesAsync()
    {
        EnsureConnected();
        return await _connection!.InvokeAsync<List<AccessibleFacilityDto>>("GetAccessibleFacilities");
    }

    /// <summary>
    /// Fetches the bay layout DTO for a specific accessible facility. Returns
    /// null if the facility isn't in the position's accessible set, which the
    /// client treats as 'refuse to switch'.
    /// </summary>
    public async Task<FlightStripsConfigDto?> GetFlightStripsConfigForFacilityAsync(string facilityId)
    {
        EnsureConnected();
        return await _connection!.InvokeAsync<FlightStripsConfigDto?>("GetFlightStripsConfigForFacility", facilityId);
    }

    // --- vTDLS (ITdlsTransport) ---

    /// <summary>Lists facilities accessible to the room's student position that have a TDLS configuration.</summary>
    public async Task<List<AccessibleFacilityDto>> GetAccessibleTdlsFacilitiesAsync()
    {
        EnsureConnected();
        return await _connection!.InvokeAsync<List<AccessibleFacilityDto>>("GetAccessibleTdlsFacilities");
    }

    /// <summary>
    /// Returns the vTDLS bootstrap for a facility page — one config (SIDs, transitions, dropdowns, mandatory flags) per member
    /// facility.
    /// </summary>
    public async Task<TdlsFacilityViewDto?> GetTdlsFacilityViewAsync(string facilityId)
    {
        EnsureConnected();
        return await _connection!.InvokeAsync<TdlsFacilityViewDto?>("GetTdlsFacilityView", facilityId);
    }

    /// <summary>
    /// Asks the server to push the room's current full TDLS state via <see cref="TdlsStateChanged"/>. Used on initial subscribe
    /// and after facility switches.
    /// </summary>
    public async Task RequestFullTdlsStateAsync()
    {
        EnsureConnected();
        await _connection!.InvokeAsync("RequestFullTdlsState");
    }

    // --- Weather ---

    public async Task<CommandResultDto> LoadWeatherAsync(string weatherJson, bool reconstructMetars)
    {
        EnsureConnected();
        return await _connection!.InvokeAsync<CommandResultDto>("LoadWeather", weatherJson, reconstructMetars);
    }

    /// <summary>Uploads a GFS wind grid's raw GRIB2 bytes to the room; returns the hash the weather JSON names it by.</summary>
    /// <exception cref="Microsoft.AspNetCore.SignalR.HubException">The server refused the grid; the message carries its reason.</exception>
    public async Task<string> UploadWindGridAsync(byte[] grib2)
    {
        EnsureConnected();
        return await _connection!.InvokeAsync<string>("UploadWindGrid", grib2);
    }

    /// <summary>
    /// Uploads a local airport layout override (one airport's ground-map GeoJSON) to the room under a new id. Only a
    /// <see cref="LoadScenarioAsync"/> of this connection that names the id applies it, pinning it in place of the airport's
    /// vNAS map; that load drops every other override this connection uploaded. The server refuses a map whose JSON-escaped
    /// UTF-8 size (<see cref="Yaat.Sim.Data.Airport.Precompute.LocalLayoutOverrides.EncodedByteCount"/>) is over
    /// <see cref="Yaat.Sim.Data.Airport.Precompute.LocalLayoutOverrides.MaxUploadEncodedBytes"/>, so check it first.
    /// </summary>
    /// <param name="airportId">The airport the map is of.</param>
    /// <param name="geoJson">The map's GeoJSON.</param>
    /// <param name="fileName">The name of the file the map came from, which the server's load step and terminal line name.</param>
    /// <returns>The override's id, which the load names it by, and the map's validation warnings.</returns>
    /// <exception cref="InvalidOperationException">Not connected.</exception>
    /// <exception cref="Microsoft.AspNetCore.SignalR.HubException">The server refused the map; the message carries its reason.</exception>
    public async Task<LayoutOverrideUploadResultDto> UploadLayoutOverrideAsync(string airportId, string geoJson, string fileName)
    {
        EnsureConnected();
        return await _connection!.InvokeAsync<LayoutOverrideUploadResultDto>("UploadLayoutOverride", airportId, geoJson, fileName);
    }

    /// <summary>Fetches the raw GRIB2 bytes of a GFS wind grid the room pins, by the hash its weather JSON names.</summary>
    /// <exception cref="InvalidOperationException">Not connected.</exception>
    /// <exception cref="Microsoft.AspNetCore.SignalR.HubException">The server refused; the message carries its reason.</exception>
    public async Task<byte[]> GetWindGridAsync(string hash)
    {
        EnsureConnected();
        return await _connection!.InvokeAsync<byte[]>("GetWindGrid", hash);
    }

    public async Task ClearWeatherAsync()
    {
        EnsureConnected();
        await _connection!.InvokeAsync("ClearWeather");
    }

    // --- Arrival generators ---

    public async Task<CommandResultDto> LoadArrivalGeneratorsAsync(string generatorsJson)
    {
        EnsureConnected();
        return await _connection!.InvokeAsync<CommandResultDto>("LoadArrivalGenerators", generatorsJson);
    }

    // --- Aircraft assignments ---

    public async Task AssignAircraftAsync(List<string> callsigns, string targetConnectionId)
    {
        EnsureConnected();
        await _connection!.InvokeAsync("AssignAircraft", callsigns, targetConnectionId);
    }

    public async Task UnassignAircraftAsync(List<string> callsigns)
    {
        EnsureConnected();
        await _connection!.InvokeAsync("UnassignAircraft", callsigns);
    }

    public async Task<AircraftAssignmentsDto?> GetAircraftAssignmentsAsync()
    {
        EnsureConnected();
        return await _connection!.InvokeAsync<AircraftAssignmentsDto?>("GetAircraftAssignments");
    }

    // --- Aircraft commands ---

    /// <summary>
    /// Asked before a command that would cut short a tape the room is playing back — the command takes control, so the
    /// rest of the recording is discarded. Returns false to drop the command unsent. Null (a front-end with no dialog of
    /// its own, e.g. the WASM vStrips/vTDLS apps) sends it as before.
    /// </summary>
    public Func<Task<bool>>? TakeControlConfirmation { get; set; }

    /// <summary>
    /// Whether <paramref name="command"/> would take control of a tape the room is playing back — the question the
    /// confirmation prompt exists for. False off playback whatever the command, and false in playback for a command the
    /// action router never records (the session clock, bookmarks, the queued-conditionals query), which cannot diverge
    /// the tape and so does not truncate it. The leading <c>"** "</c> assignment override comes off first because
    /// <c>RoomEngine.SendCommandAsync</c> strips it before the router ever sees it, and the two sides must decompose the
    /// same text — left attached, the single-command parse fails, the text classifies as a compound, and the client
    /// prompts for a command the server would not take control for.
    /// </summary>
    internal bool WouldTakeControl(string command)
    {
        if (!IsPlaybackMode)
        {
            return false;
        }

        string routed = command.StartsWith("** ", StringComparison.Ordinal) ? command[3..] : command;
        return ActionRouter.WouldRecord(routed);
    }

    public async Task<CommandResultDto> SendCommandAsync(string callsign, string command, string initials)
    {
        EnsureConnected();
        if (!await ConfirmTakeControlAsync(() => WouldTakeControl(command)))
        {
            return new CommandResultDto(false, TakeControlCancelledMessage);
        }

        return await _connection!.InvokeAsync<CommandResultDto>("SendCommand", callsign, command, initials);
    }

    /// <summary>What a send answers when the user declines the playback take-control prompt.</summary>
    public const string TakeControlCancelledMessage = "Cancelled — the room is still playing back the tape";

    /// <summary>
    /// What a Scope ERAM or STARS entry answers when the server has no <c>SendScopeEramEntry</c> or <c>SendScopeStarsEntry</c> method.
    /// </summary>
    public const string NotSupportedByServerMessage = "NOT SUPPORTED BY SERVER";

    /// <summary>
    /// Whether a Scope ERAM <paramref name="entry"/> would take control of a tape the room is playing back: in playback, any
    /// entry but a readout (<see cref="Yaat.Sim.Commands.EramEntryVerbs.IsReadoutEntry"/>: <c>QF</c>, <c>LA</c>-<c>LE</c>, <c>UR</c>,
    /// and a bare <c>SM</c> or <c>RK</c>), which only answers. False off playback.
    /// </summary>
    internal bool WouldTakeControl(ScopeEramEntryDto entry) => IsPlaybackMode && !Yaat.Sim.Commands.EramEntryVerbs.IsReadoutEntry(entry.Tokens);

    /// <summary>
    /// An ERAM entry typed on the Scope (<c>SendScopeEramEntry</c>), run by the server's ERAM dispatch as this connection's
    /// position. In playback a state-changing entry asks first, as a command does. A server without the method answers
    /// <see cref="NotSupportedByServerMessage"/>.
    /// </summary>
    public async Task<ScopeEramEntryResultDto> SendScopeEramEntryAsync(ScopeEramEntryDto entry)
    {
        EnsureConnected();
        if (!await ConfirmTakeControlAsync(() => WouldTakeControl(entry)))
        {
            return new ScopeEramEntryResultDto(false, [TakeControlCancelledMessage], null);
        }

        return await InvokeScopeEramEntryAsync(() => _connection!.InvokeAsync<ScopeEramEntryResultDto>("SendScopeEramEntry", entry));
    }

    /// <summary>
    /// Runs <paramref name="invoke"/>, the <c>SendScopeEramEntry</c> call, and answers <see cref="NotSupportedByServerMessage"/>
    /// when the server has no such method (its "Method does not exist." error); any other error is thrown on.
    /// </summary>
    internal static async Task<ScopeEramEntryResultDto> InvokeScopeEramEntryAsync(Func<Task<ScopeEramEntryResultDto>> invoke)
    {
        try
        {
            return await invoke();
        }
        catch (Microsoft.AspNetCore.SignalR.HubException ex) when (IsMissingMethod(ex))
        {
            return new ScopeEramEntryResultDto(false, [NotSupportedByServerMessage], null);
        }
    }

    // Whether ex is the server's answer to a hub method it does not have (its binder's "Method does not exist.").
    private static bool IsMissingMethod(Microsoft.AspNetCore.SignalR.HubException ex) =>
        ex.Message.Contains("Method does not exist", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// The refusals YAAT itself gives a Scope STARS function, never CRC's: the hub's and the entry service's, an older server's
    /// and a declined playback prompt's. The Scope shows them as they are.
    /// </summary>
    private static readonly HashSet<string> YaatStarsRefusals = new(StringComparer.Ordinal)
    {
        "NOT IN A ROOM",
        "SESSION NOT ACTIVE",
        "NOT ADAPTED",
        "UNSUPPORTED FUNCTION",
        NotSupportedByServerMessage,
        TakeControlCancelledMessage,
    };

    /// <summary>Whether <paramref name="error"/> is a refusal YAAT gives a Scope STARS function rather than a CRC DisplayError.</summary>
    public static bool IsYaatStarsRefusal([System.Diagnostics.CodeAnalysis.NotNullWhen(true)] string? error) =>
        (error is not null) && YaatStarsRefusals.Contains(error);

    /// <summary>
    /// A STARS function entered on the Scope (<c>SendScopeStarsEntry</c>), run by the server's STARS dispatch as this connection's
    /// position. In playback it asks first, as a command does: each function the Scope sends (flight data, VFR plan, track
    /// reposition, coordination) writes. A server without the method answers
    /// <see cref="NotSupportedByServerMessage"/>.
    /// </summary>
    public Task<ScopeStarsEntryResultDto> SendScopeStarsEntryAsync(ScopeStarsEntryDto entry)
    {
        EnsureConnected();
        return GateScopeStarsEntryAsync(() => _connection!.InvokeAsync<ScopeStarsEntryResultDto>("SendScopeStarsEntry", entry));
    }

    /// <summary>
    /// Runs <paramref name="invoke"/>, the <c>SendScopeStarsEntry</c> call, behind the playback take-control prompt: in playback it
    /// asks first and, declined, answers <see cref="TakeControlCancelledMessage"/> without sending; off playback it sends without
    /// asking. A server without the method answers <see cref="NotSupportedByServerMessage"/>.
    /// </summary>
    internal async Task<ScopeStarsEntryResultDto> GateScopeStarsEntryAsync(Func<Task<ScopeStarsEntryResultDto>> invoke)
    {
        if (!await ConfirmTakeControlAsync(() => IsPlaybackMode))
        {
            return new ScopeStarsEntryResultDto(false, TakeControlCancelledMessage, null);
        }

        return await InvokeScopeStarsEntryAsync(invoke);
    }

    /// <summary>
    /// Runs <paramref name="invoke"/>, the <c>SendScopeStarsEntry</c> call, and answers <see cref="NotSupportedByServerMessage"/>
    /// when the server has no such method (its "Method does not exist." error); any other error is thrown on.
    /// </summary>
    internal static async Task<ScopeStarsEntryResultDto> InvokeScopeStarsEntryAsync(Func<Task<ScopeStarsEntryResultDto>> invoke)
    {
        try
        {
            return await invoke();
        }
        catch (Microsoft.AspNetCore.SignalR.HubException ex) when (IsMissingMethod(ex))
        {
            return new ScopeStarsEntryResultDto(false, NotSupportedByServerMessage, null);
        }
    }

    /// <summary>
    /// Asks <see cref="TakeControlConfirmation"/> when <paramref name="wouldTakeControl"/> says the send would cut short a tape
    /// the room is playing back. False when the user declined; true otherwise (no prompt, or no dialog to prompt with).
    /// </summary>
    private async Task<bool> ConfirmTakeControlAsync(Func<bool> wouldTakeControl)
    {
        if (!wouldTakeControl() || TakeControlConfirmation is not { } confirm)
        {
            return true;
        }

        await _takeControlGate.WaitAsync();
        try
        {
            // Re-asked inside the gate: if the send that held it was confirmed, the room has left playback and this one
            // takes no tape with it, so it goes through without a second prompt.
            return !wouldTakeControl() || await confirm();
        }
        finally
        {
            _takeControlGate.Release();
        }
    }

    public async Task SendChatAsync(string initials, string message)
    {
        EnsureConnected();
        await _connection!.InvokeAsync("SendChat", initials, message);
    }

    // --- Timeline bookmarks (shared room state) ---

    public async Task<CommandResultDto> AddBookmarkAsync(double timeSeconds, string? name, string initials)
    {
        EnsureConnected();
        return await _connection!.InvokeAsync<CommandResultDto>("AddBookmark", timeSeconds, name, initials);
    }

    public async Task<CommandResultDto> AddFlagAsync(double timeSeconds, string note, string? callsign, string initials)
    {
        EnsureConnected();
        return await _connection!.InvokeAsync<CommandResultDto>("AddFlag", timeSeconds, note, callsign, initials);
    }

    public async Task<CommandResultDto> RenameBookmarkAsync(string id, string? name)
    {
        EnsureConnected();
        return await _connection!.InvokeAsync<CommandResultDto>("RenameBookmark", id, name);
    }

    public async Task<CommandResultDto> DeleteBookmarkAsync(string id)
    {
        EnsureConnected();
        return await _connection!.InvokeAsync<CommandResultDto>("DeleteBookmark", id);
    }

    public async Task<CommandResultDto> AmendFlightPlanAsync(string callsign, FlightPlanAmendmentDto dto)
    {
        EnsureConnected();
        return await _connection!.InvokeAsync<CommandResultDto>("AmendFlightPlan", callsign, dto);
    }

    /// <summary>
    /// Asks the server to recycle the aircraft's beacon code — releases the current
    /// assigned code back to the pool and assigns a fresh one. Mirrors CRC's recycle
    /// button next to the BCN field in its flight-plan editor.
    /// </summary>
    public async Task<CommandResultDto> RequestNewBeaconCodeAsync(string callsign)
    {
        EnsureConnected();
        return await _connection!.InvokeAsync<CommandResultDto>("RequestNewBeaconCode", callsign);
    }

    /// <summary>
    /// Task #18 — printer-modal "Request Strip" button. Idempotent server-side,
    /// so a double-click doesn't print twice. Returns a descriptive result so
    /// the UI can show success/failure feedback.
    /// </summary>
    public async Task<CommandResultDto> RequestFlightStripForAircraftAsync(string callsign)
    {
        EnsureConnected();
        return await _connection!.InvokeAsync<CommandResultDto>("RequestFlightStripForAircraft", callsign);
    }

    /// <summary>One pen stroke on a strip (the vNAS Annotations bytes of that stroke); the server answers its refusal text.</summary>
    public async Task<CommandResultDto> SendStripInkAsync(string stripId, byte[] stroke)
    {
        EnsureConnected();
        return await _connection!.InvokeAsync<CommandResultDto>("SendStripInk", stripId, stroke);
    }

    public async Task<UnloadScenarioResultDto> UnloadScenarioAircraftAsync()
    {
        EnsureConnected();
        return await _connection!.InvokeAsync<UnloadScenarioResultDto>("UnloadScenarioAircraft");
    }

    public async Task ConfirmUnloadScenarioAsync()
    {
        EnsureConnected();
        await _connection!.InvokeAsync("ConfirmUnloadScenario");
    }

    /// <summary>
    /// Re-runs the loaded scenario from t=0 with freshly generated traffic. Available to every room
    /// member, unlike load/unload.
    /// </summary>
    public async Task<CommandResultDto> RestartScenarioAsync()
    {
        EnsureConnected();
        return await _connection!.InvokeAsync<CommandResultDto>("RestartScenario");
    }

    // --- Simulation state ---

    public async Task SetAutoAcceptDelayAsync(int seconds)
    {
        EnsureConnected();
        await _connection!.InvokeAsync("SetAutoAcceptDelay", seconds);
    }

    public async Task SetCommandRunDelayAsync(int minSeconds, int maxSeconds)
    {
        EnsureConnected();
        await _connection!.InvokeAsync("SetCommandRunDelay", minSeconds, maxSeconds);
    }

    public async Task SetAutoDeleteModeAsync(string? mode)
    {
        EnsureConnected();
        await _connection!.InvokeAsync("SetAutoDeleteMode", mode);
    }

    /// <summary>Sets the room's departure auto-delete distance in nm (null turns it off); the server refuses a value outside 1–500.</summary>
    public async Task<CommandResultDto> SetDepartureAutoDeleteDistanceAsync(double? distanceNm)
    {
        EnsureConnected();
        return await _connection!.InvokeAsync<CommandResultDto>("SetDepartureAutoDeleteDistance", distanceNm);
    }

    public async Task SetValidateDctFixesAsync(bool validate)
    {
        EnsureConnected();
        await _connection!.InvokeAsync("SetValidateDctFixes", validate);
    }

    public async Task SetRpoShowPilotSpeechAsync(bool enabled)
    {
        EnsureConnected();
        await _connection!.InvokeAsync("SetRpoShowPilotSpeech", enabled);
    }

    /// <summary>
    /// Turns solo training on or off. Switched on, the server replies with the session-setup prompt's worked-positions
    /// section when the lowest position worked is not settled; otherwise null.
    /// </summary>
    public async Task<SessionSetupPromptDto?> SetSoloTrainingModeAsync(bool enabled)
    {
        EnsureConnected();
        return await _connection!.InvokeAsync<SessionSetupPromptDto?>("SetSoloTrainingMode", enabled);
    }

    /// <summary>Sets the lowest position type the solo student works, as a level code; the server refuses it outside solo training.</summary>
    public async Task<CommandResultDto> SetStudentLowestWorkedLevelAsync(string level)
    {
        EnsureConnected();
        return await _connection!.InvokeAsync<CommandResultDto>("SetStudentLowestWorkedLevel", level);
    }

    public async Task SetSoloPacingRatesAsync(int parkingInitialCallupRatePercent, int arrivalGeneratorRatePercent, int goAroundProbabilityPercent)
    {
        EnsureConnected();
        await _connection!.InvokeAsync(
            "SetSoloPacingRates",
            parkingInitialCallupRatePercent,
            arrivalGeneratorRatePercent,
            goAroundProbabilityPercent
        );
    }

    public async Task SetAutoClearedToLandAsync(bool enabled)
    {
        EnsureConnected();
        await _connection!.InvokeAsync("SetAutoClearedToLand", enabled);
    }

    public async Task SetAutoCrossRunwayModeAsync(Yaat.Sim.Data.Airport.AutoCrossRunwayMode mode)
    {
        EnsureConnected();
        await _connection!.InvokeAsync("SetAutoCrossRunwayMode", mode);
    }

    public async Task SetAutoPullUpToParallelAsync(bool enabled)
    {
        EnsureConnected();
        await _connection!.InvokeAsync("SetAutoPullUpToParallel", enabled);
    }

    public async Task SetAutoGoAroundsAsync(Yaat.Sim.Phases.Tower.AutoGoAroundReasons reasons)
    {
        EnsureConnected();
        await _connection!.InvokeAsync("SetAutoGoArounds", reasons);
    }

    public async Task SetRunScenarioStripMovesAsync(bool enabled)
    {
        EnsureConnected();
        await _connection!.InvokeAsync("SetRunScenarioStripMoves", enabled);
    }

    public async Task SetAutoRejectTakeoffOnOccupiedRunwayAsync(bool enabled)
    {
        EnsureConnected();
        await _connection!.InvokeAsync("SetAutoRejectTakeoffOnOccupiedRunway", enabled);
    }

    public async Task SetAutoArrivalSpacingOnOccupiedRunwayAsync(bool enabled)
    {
        EnsureConnected();
        await _connection!.InvokeAsync("SetAutoArrivalSpacingOnOccupiedRunway", enabled);
    }

    /// <summary>Returns the server's verdict: enabling is refused while the room is warped.</summary>
    public async Task<CommandResultDto> SetLiveTrafficEnabledAsync(bool enabled)
    {
        EnsureConnected();
        return await _connection!.InvokeAsync<CommandResultDto>("SetLiveTrafficEnabled", enabled);
    }

    public async Task SetLiveTrafficCeilingFtAsync(int ceilingFt)
    {
        EnsureConnected();
        await _connection!.InvokeAsync("SetLiveTrafficCeilingFt", ceilingFt);
    }

    /// <summary>Sets the room's live-traffic filter (canonical string; empty clears). Refused with the reason on a bad filter.</summary>
    public async Task<CommandResultDto> SetLiveTrafficFilterAsync(string filter)
    {
        EnsureConnected();
        return await _connection!.InvokeAsync<CommandResultDto>("SetLiveTrafficFilter", filter);
    }

    // --- Timeline / Rewind ---

    public async Task<RewindResultDto?> RewindToAsync(double elapsedSeconds)
    {
        EnsureConnected();
        return NotePlaybackMode(await _connection!.InvokeAsync<RewindResultDto?>("RewindTo", elapsedSeconds));
    }

    public async Task<RewindResultDto?> RewindFromSnapshotAsync(double snapshotSeconds, double replayToSeconds)
    {
        EnsureConnected();
        return NotePlaybackMode(await _connection!.InvokeAsync<RewindResultDto?>("RewindFromSnapshot", snapshotSeconds, replayToSeconds));
    }

    public async Task TakeControlAsync()
    {
        EnsureConnected();
        await _connection!.InvokeAsync("TakeControl");
        IsPlaybackMode = false;
    }

    /// <summary>Live session only: take control of the tape and resume, rejoining real time.</summary>
    public async Task<CommandResultDto> GoLiveAsync()
    {
        EnsureConnected();
        return await _connection!.InvokeAsync<CommandResultDto>("GoLive");
    }

    /// <summary>
    /// Opens a live-traffic session at a position/airport: the server synthesizes a zero-aircraft scenario, loads it,
    /// turns live traffic on and starts the clock. A refusal is a failed result whose first warning is the reason.
    /// </summary>
    public async Task<LoadScenarioResultDto> StartLiveSessionAsync(LiveSessionRequestDto request)
    {
        EnsureConnected();
        return await _connection!.InvokeAsync<LoadScenarioResultDto>("StartLiveSession", request);
    }

    /// <summary>
    /// Bulk <c>ASSUME</c> of live-traffic shadows: the server picks them (all, within a radius, or the listed callsigns) and
    /// sends each its own recorded <c>ASSUME</c>. A refused request comes back with <see cref="AssumeLiveTrafficResultDto.Error"/> set.
    /// </summary>
    public async Task<AssumeLiveTrafficResultDto> AssumeLiveTrafficAsync(AssumeLiveTrafficRequestDto request)
    {
        EnsureConnected();
        return await _connection!.InvokeAsync<AssumeLiveTrafficResultDto>("AssumeLiveTraffic", request);
    }

    /// <summary>Live session only: stand the room at a feed instant inside the server's raw-log window (DVR seek).</summary>
    public async Task<CommandResultDto> SeekLiveTrafficAsync(DateTimeOffset feedUtc)
    {
        EnsureConnected();
        return await _connection!.InvokeAsync<CommandResultDto>("SeekLiveTraffic", feedUtc);
    }

    /// <summary>What the server's raw feed log can replay: the retained span and the replay cap.</summary>
    public async Task<LiveTrafficWindowDto> GetLiveTrafficWindowAsync()
    {
        EnsureConnected();
        return await _connection!.InvokeAsync<LiveTrafficWindowDto>("GetLiveTrafficWindow");
    }

    /// <summary>The ARTCC's facility tree with positions and tower-cab airports, for the live-session picker.</summary>
    public async Task<FacilityTreeDto?> GetArtccFacilityTreeAsync(string artccId)
    {
        EnsureConnected();
        return await _connection!.InvokeAsync<FacilityTreeDto?>("GetArtccFacilityTree", artccId);
    }

    public async Task<TimelineInfoDto?> GetTimelineInfoAsync()
    {
        EnsureConnected();
        TimelineInfoDto? info = await _connection!.InvokeAsync<TimelineInfoDto?>("GetTimelineInfo");
        if (info is not null)
        {
            IsPlaybackMode = info.IsPlayback;
        }

        return info;
    }

    /// <summary>
    /// Fetches the room's recorded terminal log so the client can repopulate the terminal after
    /// loading a recording. Empty when no scenario is active or the recording predates terminal-log
    /// capture.
    /// </summary>
    public async Task<List<TerminalBroadcastDto>> GetTerminalLogAsync()
    {
        EnsureConnected();
        return await _connection!.InvokeAsync<List<TerminalBroadcastDto>>("GetTerminalLog");
    }

    /// <summary>
    /// Streams the room's recording archive. With <paramref name="anonymize"/> the server replaces the people in it (the
    /// initials of commands, chat and terminal lines) with the session's pseudonyms, as a bug report bundle needs; without
    /// it the recording keeps the real initials, as Save Recording does. Null when the server has no recording.
    /// </summary>
    public async Task<byte[]?> ExportRecordingAsync(
        string clientVersion,
        string clientBuildKind,
        bool anonymize,
        CancellationToken cancellationToken = default
    )
    {
        EnsureConnected();
        var ms = new MemoryStream();
        await foreach (
            byte[]? chunk in _connection!
                .StreamAsync<byte[]>("ExportRecording", clientVersion, clientBuildKind, anonymize, cancellationToken)
                .WithCancellation(cancellationToken)
        )
        {
            await ms.WriteAsync(chunk, cancellationToken);
        }

        return ms.Length == 0 ? null : ms.ToArray();
    }

    /// <summary>
    /// Returns the server's room-scoped, anonymized log slice for the current session, for embedding into
    /// a bug-report bundle, with the participants it was anonymized with. Works against remote servers
    /// (no disk access needed).
    /// </summary>
    public async Task<SessionServerLogDto?> GetSessionServerLogAsync()
    {
        EnsureConnected();
        return await _connection!.InvokeAsync<SessionServerLogDto?>("GetSessionServerLog");
    }

    /// <summary>
    /// The room's current ASDE-X / SAAB SAID temp data as ARTCC sidecar JSON, one entry per facility,
    /// for committing under <c>Data/ARTCCs/{ARTCC}/SurfaceTempData/</c>. Mentor/instructor only.
    /// </summary>
    public async Task<List<SurfaceTempDataExportDto>> ExportSurfaceTempDataAsync()
    {
        EnsureConnected();
        return await _connection!.InvokeAsync<List<SurfaceTempDataExportDto>>("ExportSurfaceTempData") ?? [];
    }

    /// <summary>
    /// Discards controller-drawn ASDE-X / SAAB SAID geometry and puts every facility back on the
    /// committed defaults, on the server's disk as well as in this room. Returns the facility count.
    /// Mentor/instructor only.
    /// </summary>
    public async Task<int> ResetSurfaceTempDataAsync()
    {
        EnsureConnected();
        return await _connection!.InvokeAsync<int>("ResetSurfaceTempData");
    }

    public async Task<RewindResultDto?> LoadRecordingAsync(byte[] recordingBytes, CancellationToken cancellationToken = default)
    {
        EnsureConnected();
        return NotePlaybackMode(
            await _connection!.InvokeAsync<RewindResultDto?>("LoadRecording", ChunkBytes(recordingBytes, cancellationToken), cancellationToken)
        );
    }

    /// <summary>
    /// Records whether the room came back in tape playback, so <see cref="SendCommandAsync"/> knows to ask before a
    /// command cuts the tape short. The per-tick <c>SimulationStateChanged</c> push carries the same flag, but a rewound
    /// room is paused and does not tick — so a rewind, a loaded recording, a join or a timeline read is the only word the
    /// client gets until someone presses play.
    /// </summary>
    private RewindResultDto? NotePlaybackMode(RewindResultDto? result)
    {
        if (result is { Success: true })
        {
            IsPlaybackMode = result.IsPlayback;
        }

        return result;
    }

    private static async IAsyncEnumerable<byte[]> ChunkBytes(
        byte[] bytes,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken
    )
    {
        const int chunkSize = 16 * 1024;
        for (int offset = 0; offset < bytes.Length; offset += chunkSize)
        {
            cancellationToken.ThrowIfCancellationRequested();
            int len = Math.Min(chunkSize, bytes.Length - offset);
            byte[] chunk = new byte[len];
            Buffer.BlockCopy(bytes, offset, chunk, 0, len);
            yield return chunk;
            await Task.Yield();
        }
    }

    // --- Data queries ---

    public async Task<GroundLayoutDto?> GetAirportGroundLayoutAsync(string airportId)
    {
        EnsureConnected();
        return await _connection!.InvokeAsync<GroundLayoutDto?>("GetAirportGroundLayout", airportId);
    }

    public async Task<FacilityVideoMapsDto?> GetFacilityVideoMapsAsync(string artccId, string facilityId)
    {
        EnsureConnected();
        return await _connection!.InvokeAsync<FacilityVideoMapsDto?>("GetFacilityVideoMaps", artccId, facilityId);
    }

    public async Task<FacilityVideoMapsDto?> GetFacilityVideoMapsForArtccAsync(string artccId, string? airportId = null)
    {
        EnsureConnected();
        return await _connection!.InvokeAsync<FacilityVideoMapsDto?>("GetFacilityVideoMapsForArtcc", artccId, airportId);
    }

    public async Task<ApproachReportDto?> GetApproachReportAsync()
    {
        EnsureConnected();
        return await _connection!.InvokeAsync<ApproachReportDto?>("GetApproachReport");
    }

    public async Task<SessionReportDto?> GetSessionReportAsync()
    {
        EnsureConnected();
        return await _connection!.InvokeAsync<SessionReportDto?>("GetSessionReport");
    }

    // --- Admin ---

    public async Task<bool> AdminAuthenticateAsync(string password)
    {
        EnsureConnected();
        return await _connection!.InvokeAsync<bool>("AdminAuthenticate", password);
    }

    public async Task<List<TrainingRoomInfoDto>> AdminGetRoomsAsync()
    {
        EnsureConnected();
        return await _connection!.InvokeAsync<List<TrainingRoomInfoDto>>("AdminGetScenarios");
    }

    public async Task AdminSetRoomFilterAsync(string? roomId)
    {
        EnsureConnected();
        await _connection!.InvokeAsync("AdminSetScenarioFilter", roomId);
    }

    // --- CRC client management ---

    public async Task<List<CrcLobbyClientDto>> GetCrcLobbyClientsAsync()
    {
        EnsureConnected();
        return await _connection!.InvokeAsync<List<CrcLobbyClientDto>>("GetCrcLobbyClients");
    }

    public async Task<bool> PullCrcClientAsync(string clientId)
    {
        EnsureConnected();
        return await _connection!.InvokeAsync<bool>("PullCrcClient", clientId);
    }

    public async Task<bool> KickCrcClientAsync(string clientId)
    {
        EnsureConnected();
        return await _connection!.InvokeAsync<bool>("KickCrcClient", clientId);
    }

    // --- RPO lobby ---

    public async Task<List<RpoLobbyClientDto>> GetRpoLobbyClientsAsync()
    {
        EnsureConnected();
        return await _connection!.InvokeAsync<List<RpoLobbyClientDto>>("GetRpoLobbyClients");
    }

    public async Task<PullRpoResultDto> PullRpoAsync(string connectionId)
    {
        EnsureConnected();
        return await _connection!.InvokeAsync<PullRpoResultDto>("PullRpo", connectionId);
    }

    public async Task<bool> KickMemberAsync(string cid)
    {
        EnsureConnected();
        return await _connection!.InvokeAsync<bool>("KickMember", cid);
    }

    public async Task<List<CrcRoomMemberDto>> GetCrcRoomMembersAsync()
    {
        EnsureConnected();
        return await _connection!.InvokeAsync<List<CrcRoomMemberDto>>("GetCrcRoomMembers");
    }

    public async Task<List<OnlineControllerDto>> GetOnlineControllersAsync()
    {
        EnsureConnected();
        return await _connection!.InvokeAsync<List<OnlineControllerDto>>("GetOnlineControllers");
    }

    // --- Lifecycle ---

    public async ValueTask DisposeAsync()
    {
        StopHeartbeat();
        _takeControlGate.Dispose();
        if (_connection is not null)
        {
            await _connection.DisposeAsync();
        }
    }

    private void EnsureConnected()
    {
        if (_connection is null)
        {
            throw new InvalidOperationException("Not connected.");
        }
    }

    private void StartHeartbeat()
    {
        _heartbeatCts = new CancellationTokenSource();
        _heartbeatTimer = new PeriodicTimer(TimeSpan.FromSeconds(30));
        _ = RunHeartbeat(_heartbeatCts.Token);
    }

    private void StopHeartbeat()
    {
        _heartbeatCts?.Cancel();
        _heartbeatCts?.Dispose();
        _heartbeatCts = null;
        _heartbeatTimer?.Dispose();
        _heartbeatTimer = null;
    }

    private async Task RunHeartbeat(CancellationToken ct)
    {
        try
        {
            while (await _heartbeatTimer!.WaitForNextTickAsync(ct))
            {
                if (_connection?.State == HubConnectionState.Connected)
                {
                    await _connection.InvokeAsync("Heartbeat", ct);
                }
            }
        }
        catch (OperationCanceledException) { }
    }
}

// --- DTOs ---

public record AircraftDto
{
    public string Callsign { get; init; } = "";
    public string AircraftType { get; init; } = "";
    public double Latitude { get; init; }
    public double Longitude { get; init; }
    public double Heading { get; init; }
    public double Altitude { get; init; }
    public double GroundSpeed { get; init; }
    public uint BeaconCode { get; init; }
    public string TransponderMode { get; init; } = "";
    public bool IsIdenting { get; init; }
    public double VerticalSpeed { get; init; }
    public double? AssignedHeading { get; init; }
    public double? AssignedAltitude { get; init; }
    public double? AssignedSpeed { get; init; }
    public string Departure { get; init; } = "";
    public string Destination { get; init; } = "";
    public string Route { get; init; } = "";
    public string FlightRules { get; init; } = "";
    public string Status { get; init; } = "";
    public string Remarks { get; init; } = "";

    /// <summary>The aircraft's queued commands and what each waits on, in list order; empty when nothing is pending.</summary>
    public IReadOnlyList<Yaat.Sim.Commands.PendingCommandItem> PendingItems { get; init; } = [];
    public string NavigatingTo { get; init; } = "";
    public string CurrentPhase { get; init; } = "";
    public string AssignedRunway { get; init; } = "";
    public bool IsOnGround { get; init; }
    public string PhaseSequence { get; init; } = "";
    public int ActivePhaseIndex { get; init; } = -1;
    public string LandingClearance { get; init; } = "";
    public string ClearedRunway { get; init; } = "";
    public string PatternDirection { get; init; } = "";
    public List<Yaat.Sim.NavRouteFixDto>? NavigationRoute { get; init; }
    public string EquipmentSuffix { get; init; } = "";
    public int CruiseAltitude { get; init; }
    public int CruiseSpeed { get; init; }

    // A filed Mach number in hundredths (M078 is 78) or a classified speed (SC); CruiseSpeed is 0 while either is filed.
    public int? CruiseMach { get; init; }
    public bool IsSpeedClassified { get; init; }
    public string TaxiRoute { get; init; } = "";
    public string ParkingSpot { get; init; } = "";
    public string CurrentTaxiway { get; init; } = "";
    public string? Owner { get; init; }
    public string? OwnerSectorCode { get; init; }
    public string? HandoffPeer { get; init; }
    public string? HandoffPeerSectorCode { get; init; }
    public string? PointoutStatus { get; init; }
    public string? Scratchpad1 { get; init; }
    public string? Scratchpad2 { get; init; }
    public int? TemporaryAltitude { get; init; }
    public bool IsAnnotated { get; init; }
    public string? ActiveApproachId { get; init; }
    public string? ExpectedApproach { get; init; }
    public string CwtCode { get; init; } = "";
    public string ActiveSidId { get; init; } = "";
    public string ActiveStarId { get; init; } = "";
    public string DepartureRunway { get; init; } = "";
    public string DestinationRunway { get; init; } = "";
    public double IndicatedAirspeed { get; init; }
    public double Mach { get; init; }
    public double? AssignedMach { get; init; }
    public bool SpeedMax { get; init; }
    public int WindDirection { get; init; }
    public int WindSpeed { get; init; }
    public List<double[]>? PositionHistory { get; init; }
    public string? PatternEntryKind { get; init; }
    public string? FollowingCallsign { get; init; }

    // Callsign of the traffic this aircraft most recently reported in sight (RTIS/RTISF).
    // Null until a successful report. Lets the client gate the "follow this traffic" menu item.
    public string? LastReportedTrafficCallsign { get; init; }
    public string? ExitingRunwayId { get; init; }
    public string FiledAircraftType { get; init; } = "";
    public bool IsUnsupported { get; init; }

    // True when the ghost overlay sits on top of a real aircraft active in the scenario
    // (AID + slew). False for pure phantom STARS data blocks created by DA/VP typing
    // against a callsign with no aircraft body. The Aircraft List filter only hides
    // rows that are IsUnsupported && !IsGhostOverlay.
    public bool IsGhostOverlay { get; init; }
    public bool HasActiveTaxiRoute { get; init; }

    // True while the aircraft has no active taxi route but one a TAXI sent on the landing rollout stored behind the runway exit,
    // started when the exit completes: the ground view draws it, and the menus offer GIVEWAY.
    public bool HasStoredTaxiRoute { get; init; }

    // True while the route the aircraft drives (the follow route for a FOLLOWG follower) has a taxiway or spot bar as its next
    // uncleared hold short ahead, a FOLLOWG follower's controller HS on its follow route included.
    public bool HasTaxiwayHoldShortAhead { get; init; }

    // True while that next uncleared hold short ahead is one a bare RES pre-clears (never a FOLLOWG follower's controller HS, which
    // stays until it holds there), so the menu offers RES to the rolling aircraft.
    public bool BareResPreClearsAhead { get; init; }

    // True where the sim refuses a RES: a HOLD broke off a FOLLOWG follow and nothing comes after the hold it ends in, held short
    // ahead of it included; the menus then offer no RES.
    public bool ResumeTaxiRefused { get; init; }
    public string TaxiDestination { get; init; } = "";

    // The shape of the turn about the assigned taxi route starts with on the taxiway the aircraft stood on, while the
    // aircraft has not finished that leg: the Yaat.Sim TaxiTurnAboutShape name ("FromFarEnd" or "InPlace"), null when none
    // is pending. TaxiTurnAboutTargetNodeId is the far node it turns the aircraft toward, null when none is pending.
    // The ground overlay draws exactly this shape from this node.
    public string? TaxiTurnAboutShape { get; init; }
    public int? TaxiTurnAboutTargetNodeId { get; init; }

    // Hold-state mirror of AircraftGroundOps.Hold. HoldKind is null/empty when free
    // to move, "HoldPosition" for unconditional HOLD, "GiveWay" for a controller
    // GIVEWAY relationship (HoldYieldTarget carries the callsign in that case).
    public string? HoldKind { get; init; }
    public string? HoldYieldTarget { get; init; }

    // Callsign this aircraft is auto-yielding to (GroundConflictDetector picked it as the yielder
    // for a converging / same-edge-trailing pair). Display-only: the aircraft is slowing, not held,
    // so IsHeld stays false. Drives the "→{target} (auto)" badge.
    public string? AutoYieldTarget { get; init; }

    // True when the auto-yield is a same-edge in-trail follow ("Following") vs a converging
    // give-way ("Yielding to"). Drives the right-click menu wording.
    public bool AutoYieldIsFollowing { get; init; }

    // True when the aircraft's push off its stand has not moved it yet and waits for an aircraft in its path
    // (StandPresence.PushWaitsOnStandForAircraft). Drives the "waiting to push" ground state and the BREAK leaf.
    public bool PushWaitsOnStand { get; init; }

    // Runway being crossed during CrossingRunwayPhase (e.g. "28R/10L"). Distinct from
    // AssignedRunway which holds the aircraft's departure / destination runway —
    // those differ when an aircraft taxis across one runway to reach a different
    // departure runway. Null otherwise.
    public string? CrossingRunwayId { get; init; }

    // True while the "approaching final without a landing clearance" warning has fired on
    // the current final approach and the aircraft still lacks a landing clearance. Drives
    // the flashing red "NoLndgClnc" datablock line on the radar.
    public bool NoLandingClearanceWarningActive { get; init; }

    // The STARS CA inhibit (CA K): both conflict detectors skip the aircraft. Carried for the Scope's inhibit cue.
    public bool IsCaInhibited { get; init; }

    // True when a queued ONHS DEL block is armed (or per-aircraft auto-delete has been
    // requested). Drives the small auto-delete marker in the radar / tower-cab datablock.
    public bool AutoDeletePending { get; init; }

    // One-line human-readable status for the Aircraft List Info column, computed server-side
    // by Yaat.Sim.AircraftStatusDescriber. The client displays it verbatim; SmartStatusSeverity
    // drives the column colour.
    public string SmartStatus { get; init; } = "";
    public Yaat.Sim.AircraftStatusSeverity SmartStatusSeverity { get; init; } = Yaat.Sim.AircraftStatusSeverity.Normal;

    // What the controller is most likely to do next with the aircraft, classified server-side by
    // Yaat.Sim.Situation.SituationClassifier and sent as a number.
    public Yaat.Sim.Situation.AircraftSituation Situation { get; init; } = Yaat.Sim.Situation.AircraftSituation.Unknown;

    // The situation flags the server's Situation step computes beside the situation (Yaat.Sim.Situation.SituationFlagCalculator),
    // sent as a number.
    public Yaat.Sim.Situation.SituationFlags SituationFlags { get; init; } = Yaat.Sim.Situation.SituationFlags.None;

    // Airport id of the ground layout this aircraft is on (server AircraftGroundOps.LayoutAirportId,
    // scenario primary airport as fallback). Null when airborne / unknown. Lets the radar surface a
    // ground aircraft's speech bubble when no ground view is currently showing that airport.
    public string? GroundAirportId { get; init; }

    // True when this departure is held for release. Drives the menu header's
    // Release (HFR) item on every view and a held badge.
    public bool HeldForRelease { get; init; }

    // Student-scope STARS view projected by the server (StarsDatablockClassifier) relative to the
    // scenario's student position. Null when there is no student position. Drives the instructor
    // radar's optional datablock color sync, LDB/PDB marker + collapse, and leader-direction sync.
    public Yaat.Sim.StarsDatablockColor? StudentDatablockColor { get; init; }
    public Yaat.Sim.StarsDatablockLevel? StudentDatablockLevel { get; init; }
    public int? StudentLeaderDirection { get; init; }

    // The position symbol the student's STARS scope draws for an owner in another facility (StarsPositionSymbol),
    // shown after the owner's TCP as "3Y(1)". Null when there is no student or no ARTCC config loaded, the student is
    // on ERAM, the track is unowned, the owner is in the student's facility, or the owner is not a NAS position.
    public string? StudentOwnerSymbol { get; init; }

    // Instructor freetext note shown as an extra datablock line on radar + ground. Instructor-only.
    public string Note { get; init; } = "";

    // Instructor TPA overlay on YAAT's own radar (emulates STARS *J/*P). TpaType: 0=None, 1=J-Ring,
    // 2=Cone. TpaSize is the J-Ring radius / Cone length in nm. Instructor-only; never on the student's CRC.
    public int TpaType { get; init; }
    public double TpaSize { get; init; }

    // Sector code of the recipient of a pending point-out the student's own position initiated
    // (e.g. "3E"). Non-null only while that outgoing point-out is still pending; drives the "{code}*"
    // indicator on the owner/scratchpad datablock line. Instructor-only.
    public string? PointoutToTcpCode { get; init; }

    // True while the displayed altitude rounds to 000 (below the acquisition floor, AGL < 100 ft,
    // field-elevation adjusted server-side). The radar withholds the target while set (matching CRC
    // STARS coast/skip); the ground view keeps a ghost overlay visible across liftoff until it clears.
    public bool BelowDisplayFloor { get; init; }

    // True while the aircraft is established on an approach procedure being descended below the MVA
    // (on final/glideslope, or cleared for a full approach and flying it). Computed server-side via
    // PhaseList.IsEstablishedOnApproach(); the radar uses it to inhibit the MVA altitude tint.
    public bool IsEstablishedOnApproach { get; init; }

    // Absolute-UTC bounds of the aircraft's Call-For-Release window (CFR), or null. The client
    // evaluates these against real UTC to raise instructor-facing expiry alerts; they never affect the
    // simulation (GitHub issue #230). Kept name-for-name in sync with the server's AircraftStateDto.
    public DateTime? CfrWindowStartUtc { get; init; }
    public DateTime? CfrWindowEndUtc { get; init; }

    // ASDE-style surface fix shown on the Ground View datablock and the Aircraft List "Fix" column:
    // exit fix or destination per the airport's ASDE-X/SAID facility config, resolved server-side.
    // Kept name-for-name in sync with the server's AircraftStateDto.
    public string AsdexFix { get; init; } = "";

    // Filed-altitude notation fields mirroring PlannedAltitude, populated server-side from
    // AircraftState.FlightPlan.Altitude. CruiseAltitude above is the ceiling/single value;
    // BlockFloorAltitude is the block floor (null = not a block). Kept name-for-name in sync with the
    // server's AircraftStateDto so the client datablock/FPE can render blocks and VFR-on-top.
    public int? BlockFloorAltitude { get; init; }
    public bool IsVfrOnTop { get; init; }
    public bool IsAbove { get; init; }

    // The fix of a fix-qualified altitude (ERAM AM ALT 170/SJC/110), as typed, and the altitude in feet after it; both null
    // for every other form. Kept name-for-name in sync with the server's AircraftStateDto so the Flight Plan Editor shows
    // and resends the fix-qualified altitude unchanged.
    public string? AltitudeFix { get; init; }
    public int? AltitudeAfterFixFeet { get; init; }

    // Controller-assigned beacon code (server Transponder.AssignedCode) — the flight-plan squawk the
    // strip and the Flight Plan Editor's BCN box display. Distinct from BeaconCode above, which is the
    // reported/squawked code (Transponder.Code) and stays 0000 until the pilot squawks the assignment.
    // Kept name-for-name in sync with the server's AircraftStateDto.
    public uint AssignedBeaconCode { get; init; }

    // Active-procedure geometry (hold racetracks, procedure turns, open-ended SID coded legs, military
    // route corridors, orbit circles) and queued holds' racetracks projected for the "Show nav route"
    // overlay. Kept name-for-name in sync with AircraftStateDto.
    public List<Yaat.Sim.NavRouteShapeDto>? NavRouteShapes { get; init; }

    // Latched true when the pilot has been told to squawk VFR (SQVFR/SQV); the Ground view's datablock then drops
    // the assigned-vs-reported beacon-code mismatch line until a new beacon code is assigned. RPO-display
    // only. Kept name-for-name in sync with the server's AircraftStateDto.
    public bool CommandedSquawkVfr { get; init; }

    // Destination airport STARS shows in the primary-scratchpad slot when no controller-entered
    // scratchpad is present, already gated server-side by the student area's display adaptation.
    // The datablock renders it exactly like a real SP1, mirroring what the student sees in CRC.
    // Null when suppressed. Kept name-for-name in sync with the server's AircraftStateDto.
    public string? AutoScratchpad1 { get; init; }

    // 1-based position in the departure line at this aircraft's runway hold-short node, or 0 when not in
    // a countable line. Drives the "#N" ground-datablock callsign suffix. Kept name-for-name in sync with
    // the server's AircraftStateDto.
    public int RunwayQueuePosition { get; init; }

    // Display designator of the runway this aircraft is queued for (e.g. "28R"), empty when not in a line.
    // Shown next to the ordinal on the ground datablock ("28R #3"). Kept in sync with the server's DTO.
    public string RunwayQueueRunway { get; init; } = "";

    // Taxiway name of the intersection this aircraft is departing from (e.g. "E"), empty for a full-length
    // departure or when not in a line. Composed with the runway on the ground datablock ("28R@E #1").
    public string RunwayQueueIntersection { get; init; } = "";

    // AP/1B military training route the aircraft is cleared into (e.g. "IR149"), empty when none.
    // Kept name-for-name in sync with the server's AircraftStateDto.
    public string MilitaryRoute { get; init; } = "";

    // Pre-rendered altitude summary for the strip / Aircraft List. Reports the resolved MSL pair the
    // sim enforced, not the published AGL/MSL notation — see the server DTO for why.
    public string MilitaryRouteAltitudeText { get; init; } = "";

    // True when the route is designated for MARSA operations (FAA JO 7110.65 §9-2-6.c).
    public bool MilitaryRouteMarsa { get; init; }

    // True when an unfired pattern entry is queued. A landing/option clearance issued in this window is
    // pre-issued against that entry, so the clearance verbs stay offered even with no arrival phase yet.
    public bool HasQueuedPatternEntry { get; init; }

    // ClearanceType name of a clearance already pre-issued against that queued entry, empty when none.
    public string PendingLandingClearance { get; init; } = "";

    // ICAO field-10a equipment codes from the flight plan (empty when never entered). Feeds the
    // Flight Plan Editor's ICAO EQ field; CRC derives the ERAM SATCOMM * from the satcom codes.
    public string IcaoEquipmentCodes { get; init; } = "";

    // Live-traffic shadow (a real aircraft mirrored from the server's feed): not commandable until assumed.
    // LiveTrafficStale = the feed has missed its sweeps and the position is dead-reckoned (CST).
    // LiveTrafficAgeSeconds = seconds since the feed last delivered a sample, floored to 5 s steps by the
    // server; null for an aircraft that is not a shadow.
    // AssumedFromLiveTraffic marks a simulated aircraft that was assumed from the feed — the only state
    // UNASSUME accepts, so the menus offer the release-to-the-feed item exactly for those.
    public bool IsLiveTraffic { get; init; }
    public bool LiveTrafficStale { get; init; }
    public string? LiveTrafficSource { get; init; }
    public int? LiveTrafficAgeSeconds { get; init; }
    public bool AssumedFromLiveTraffic { get; init; }

    // The pilot lens's turn preview onto AssignedHeading: AssignedTurnSide is the side the sim turns now (+1 right, -1 left;
    // null with no assigned heading or when already on it) and TurnRateDegPerSec the aircraft's turn rate in degrees per second.
    public int? AssignedTurnSide { get; init; }
    public double TurnRateDegPerSec { get; init; }

    // HasFlightPlanRecord = the sim aircraft has a flight-plan record (AircraftFlightPlan.HasFlightPlan), whatever its
    // fields; a live shadow's TAIS en-route plan can have one with no airports or route. The unlinked-shadow test reads it.
    public bool HasFlightPlanRecord { get; init; }

    // The tug's pose while the aircraft is under tow: the direction from the nose gear out along the towbar to
    // the tug, degrees true, null when no tug is attached. Kept name-for-name in sync with the server's
    // AircraftStateDto; the ground view draws the tug from it.
    public double? TowbarTrueHeadingDeg { get; init; }

    // The speed the aircraft is commanding, knots, null when it commands none. Kept name-for-name in sync with the
    // server's AircraftStateDto; the push-route preview reads it to tell a parked or held neighbour from a creeping one.
    public double? TargetSpeedKts { get; init; }

    // The runway whose bar is the next uncleared one on the taxi route, as the end to name in CROSS ("28R"), computed
    // beside the situation flags; null when the next bar is no runway crossing. Kept name-for-name in sync with the
    // server's AircraftStateDto; the quick list's Cross names and sends it.
    public string? NextCrossingRunway { get; init; }

    // The named exits the arrival can make, in order along the runway, on the last miles of final and on the rollout; empty
    // when none is makeable, null when there is no list. Kept name-for-name in sync with the server's AircraftStateDto; the
    // Exit left / Exit right flyouts offer one row per exit on that side.
    public IReadOnlyList<ExitAheadDto>? ExitsAhead { get; init; }

    // Where the aircraft's taxi route meets other aircraft's routes, as the server's ground conflict detector predicts it: one
    // row per other aircraft (its callsign, the junction's node id and position); null when it meets none or has no route.
    // Kept name-for-name in sync with the server's AircraftStateDto.
    public IReadOnlyList<GroundMeetPointDto>? MeetPoints { get; init; }

    // How the aircraft leaves the stand it is parked on, "PushBack", "TaxiOut" or "Either"; null when it is not at a
    // stand. Kept name-for-name in sync with the server's AircraftStateDto; the menus hide the push entries for a
    // taxi-out stand only.
    public string? StandDeparture { get; init; }

    // The traffic-advisory matcher's inputs the fields above do not carry, kept name-for-name in sync with the server's
    // AircraftStateDto (built there by Yaat.Sim.Commands.TrafficAdvisoryCandidate.From). TrueTrack is the ground track,
    // degrees true; IsManeuvering is the matcher's own bank test. The pattern triple is the sim's classification of the
    // active pattern or final phase (leg, side, distance to the threshold in NM): all null outside a pattern, the side null
    // on final. Sent, never re-derived on the client.
    public double TrueTrack { get; init; }
    public bool IsManeuvering { get; init; }
    public Yaat.Sim.Phases.PatternEntryLeg? PatternLeg { get; init; }
    public Yaat.Sim.Phases.PatternDirection? PatternSide { get; init; }
    public double? PatternDistanceNm { get; init; }

    // The deferred reports armed by REPORT, as the sim projects them (the armed pattern legs, the N-mile final and the fix);
    // null when nothing is armed. Kept name-for-name in sync with the server's AircraftStateDto.
    public ArmedReportsDto? ArmedReports { get; init; }

    // The pilot's request awaiting the controller (unanswered or on standby), null when none is open; and whether the
    // pilot has made initial contact. Kept name-for-name in sync with the server's AircraftStateDto.
    public PendingPilotRequestDto? PendingPilotRequest { get; init; }
    public bool HasMadeInitialContact { get; init; }

    // The ERAM data block's line-2 inputs the YAAT Scope formats as CRC does: the interim, local interim, procedure and
    // controller-entered altitudes (hundreds of feet), the vertical-conformance latch, the flight-plan altitude an ERAM
    // viewer is sent (feet), whether Mode C was ever received, and the frozen and coast flags. Kept name-for-name in sync
    // with the server's AircraftStateDto.
    public int? EramInterimAltitude { get; init; }
    public int? EramLocalInterimAltitude { get; init; }
    public int? EramProcedureAltitude { get; init; }
    public int? EramControllerEnteredAltitude { get; init; }
    public bool EramReachedAssignedAltitude { get; init; }
    public int? EramPlanAltitudeFeet { get; init; }
    public bool TransponderHasReportedModeC { get; init; }
    public bool EramIsFrozen { get; init; }
    public bool EramIsCoastTrack { get; init; }
    public bool EramIsCoverageCoasting { get; init; }

    // The ERAM data block's line-3, line-4 and column-0 inputs: the controller's HSF annotations (heading, speed, free
    // text), the sector ids that marked the aircraft on frequency (VCI), whether the target is correlated, whether its
    // special-purpose code blinks, the handoff peer's Field E id token, and the recently-accepted indicator (the previous
    // owner's sector and facility ids, whether the track was force-taken, and the acceptor's Field E token), set only while its 30 s
    // window is open. Kept name-for-name in sync with the server's AircraftStateDto.
    public string? EramAssignedHeading { get; init; }
    public string? EramAssignedSpeed { get; init; }
    public string? EramFreeText { get; init; }

    // Nullable as the other lists here are: the hub's source-generated JSON sets a missing init-only member to null.
    public List<string>? EramOnFrequencySectorIds { get; init; }
    public bool EramIsCorrelated { get; init; }
    public bool EramSpcBlinking { get; init; }
    public string? EramHandoffPeerFieldE { get; init; }
    public string? EramRecentHandoffFromSectorId { get; init; }
    public string? EramRecentHandoffFromFacilityId { get; init; }
    public bool EramRecentHandoffWasForced { get; init; }
    public string? EramRecentHandoffPeerFieldE { get; init; }

    // The ERAM sectors whose Field-A dwell lock holds this track's data block, ordered ordinally by facility then sector; the
    // client compares the pairs with its own viewer's ERAM sector. Nullable as the other lists here are.
    public List<EramSectorKey>? EramDwellLockedSectors { get; init; }

    // The ERAM sectors whose bare QS {FLID} suppressed this track's fourth line (line 4 shows its DEST/TYPE fallback in place
    // of the HSF data), ordered ordinally by facility then sector. Nullable as the other lists here are.
    public List<EramSectorKey>? EramFourthLineSuppressedSectors { get; init; }

    // The label of the ERAM CRR group this track is a member of; null when it is in none. The groups arrive on
    // EramCrrGroupsChanged and RoomStateDto.EramCrrGroups.
    public string? EramCrrGroup { get; init; }

    // The ERAM data block's line-3 and target inputs: the pilot's CID, the destination's ERAM airport character (null when the
    // room ARTCC lists none) and the radar-target symbol the server computes. Each is null from a server that predates it. Kept
    // name-for-name in sync with the server's AircraftStateDto.
    public string? Cid { get; init; }
    public string? EramAirportLetter { get; init; }
    public Yaat.Sim.EramTargetSymbolType? EramSymbolType { get; init; }

    // The ERAM point outs on this track: each one's initiating and receiving sector, whether the receiver acknowledged it and
    // whether it was R-side cleared; null from a server that predates it. The Scope draws the FDB line-0 P/A mark from them.
    // Kept name-for-name in sync with the server's AircraftStateDto.
    public List<EramPointoutDto>? EramPointouts { get; init; }

    // The identities the client compares with the position it acts as (Yaat.Sim.TrackCoordinationView): the owner's and the
    // handoff peer's facility ids, the position that redirected the handoff, and the pending pointout's recipient and sender
    // TCP codes (null unless the pointout is pending). Kept name-for-name in sync with the server's AircraftStateDto.
    public string? OwnerFacilityId { get; init; }
    public string? HandoffPeerFacilityId { get; init; }
    public string? HandoffRedirectedByCallsign { get; init; }
    public string? HandoffRedirectedBySectorCode { get; init; }
    public string? HandoffRedirectedByFacilityId { get; init; }
    public string? PointoutRecipientCode { get; init; }
    public string? PointoutSenderCode { get; init; }
}

/// <summary>
/// An aircraft's open pilot request, kept name-for-name in sync with the server's <c>PendingPilotRequestDto</c>: the request
/// kind and response state by enum name, the terminal form of the pilot's last asking, and the scenario-elapsed seconds of
/// the first and the last asking.
/// </summary>
public record PendingPilotRequestDto(
    string Kind,
    string ResponseState,
    string LastPilotLine,
    double FirstRequestedAtSeconds,
    double LastRequestedAtSeconds
);

/// <summary>
/// At one airport, how many of the loaded scenario's aircraft already have a runway (on the ground: departures; airborne:
/// arrivals) and the runways its arrival generators feed, designators in ordinal order. Kept name-for-name in sync with
/// the server's RunwayUseCountsDto.
/// </summary>
public record RunwayUseCountsDto(int Departures, int Arrivals, List<string> GeneratorArrivalRunways);

/// <summary>An ERAM entry typed on the Scope (<c>SendScopeEramEntry</c>). Kept name-for-name in sync with the server's.</summary>
/// <param name="Tokens">The typed entry, one token per whitespace run, as CRC's keyboard sends it.</param>
/// <param name="InvertNumericKeypad">CRC's numeric-keypad inversion for leader directions; false on the Scope.</param>
/// <param name="Picks">The tokens that came from a clicked track, each sent as a pick of that aircraft; null for none.</param>
public record ScopeEramEntryDto(List<string> Tokens, bool InvertNumericKeypad, List<ScopeEramPickDto>? Picks);

/// <summary>
/// A token of a Scope ERAM entry that came from a clicked track, sent to the server as a pick of that aircraft rather than as
/// typed text. Kept name-for-name in sync with the server's.
/// </summary>
/// <param name="TokenIndex">The index in <see cref="ScopeEramEntryDto.Tokens"/> of the token the pick stands for.</param>
/// <param name="Callsign">The clicked aircraft's callsign.</param>
public record ScopeEramPickDto(int TokenIndex, string Callsign);

/// <summary>The server's answer to a Scope ERAM entry, as CRC's ERAM shows it. Kept name-for-name in sync with the server's.</summary>
/// <param name="Ok">Whether the entry was accepted.</param>
/// <param name="Feedback">The feedback lines: <c>ACCEPT</c>, the message descriptor and the ACID, or the one refusal line.</param>
/// <param name="Response">A readout's response text (<c>QF</c>, <c>LA</c>, <c>LB</c>, <c>LC</c>), else null.</param>
public record ScopeEramEntryResultDto(bool Ok, List<string> Feedback, string? Response);

/// <summary>A point on the Scope's map, in degrees. Kept name-for-name in sync with the server's.</summary>
public record ScopeLatLonDto(double Lat, double Lon);

/// <summary>
/// A STARS function entered on the Scope (<c>SendScopeStarsEntry</c>), as CRC's ProcessStarsCommand carries it. Kept name-for-name
/// in sync with the server's.
/// </summary>
/// <param name="Type">The STARS function's name: <c>FlightData</c>, <c>VfrPlan</c>, <c>TrackReposition</c> or <c>Coordination</c>.</param>
/// <param name="Parameter">The typed text after the function key, as CRC's parameter string; null for none.</param>
/// <param name="Track1">The callsign of the first clicked track; null for none.</param>
/// <param name="Track2">The callsign of the second clicked track; null for none.</param>
/// <param name="Location1">The first clicked map location (a DA/VP spawn point); null for none.</param>
/// <param name="Location2">The second clicked map location (a reposition target); null for none.</param>
public record ScopeStarsEntryDto(
    string Type,
    string? Parameter,
    string? Track1,
    string? Track2,
    ScopeLatLonDto? Location1,
    ScopeLatLonDto? Location2
);

/// <summary>The server's answer to a Scope STARS function, as CRC's STARS shows it. Kept name-for-name in sync with the server's.</summary>
/// <param name="Ok">Whether the function was accepted.</param>
/// <param name="Error">The refusal: CRC's DisplayError verbatim, or a YAAT refusal; null when accepted.</param>
/// <param name="Readout">
/// The lines CRC's STARS readout area would show for the accepted entry (a DA or VP's two-line plan readout); null when the
/// entry was refused or sends no readout.
/// </param>
public record ScopeStarsEntryResultDto(bool Ok, string? Error, List<string>? Readout);

/// <summary>
/// The session-setup prompt: the questions a load (or solo switched on) puts to this client. A section is null when it
/// does not apply or is already settled; the whole prompt is null when both are. Kept name-for-name in sync with the
/// server's SessionSetupPromptDto.
/// </summary>
/// <param name="ActiveRunways">The mentor's active-runways question; null in a solo room, with a sidecar naming runways, or once answered.</param>
/// <param name="WorkedPositions">
/// The solo student's lowest-position-worked question; null outside solo training, for a student position with no type or a
/// delivery student, and once an answer or the sidecar settles it.
/// </param>
public record SessionSetupPromptDto(ActiveRunwaysSetupDto? ActiveRunways, WorkedPositionsSetupDto? WorkedPositions);

/// <summary>The active-runways section of the session-setup prompt.</summary>
/// <param name="Prefill">The implied guess that pre-fills the section, by airport (tokens as ActiveRunway.ToToken()).</param>
/// <param name="Assigned">What the scenario already decides about runways, by airport: the section's per-airport lines.</param>
public record ActiveRunwaysSetupDto(Dictionary<string, List<string>> Prefill, Dictionary<string, RunwayUseCountsDto> Assigned);

/// <summary>The worked-positions section of the session-setup prompt; every value a level code (DEL, GND, TWR, APP, CTR).</summary>
/// <param name="Own">The student's own position's level.</param>
/// <param name="Prefill">The level the section starts on: the scenario's current lowest worked level, else the student's own.</param>
/// <param name="Choices">The levels the student may pick, from <paramref name="Own"/> down to DEL, highest first.</param>
public record WorkedPositionsSetupDto(string Own, string Prefill, List<string> Choices);

public record LoadScenarioResultDto(
    bool Success,
    string Name,
    string ScenarioId,
    int AircraftCount,
    int DelayedCount,
    bool IsPaused,
    int SimRate,
    string? PrimaryAirportId,
    List<string> Warnings,
    List<AircraftDto> AllAircraft,
    // The room's active runways as loaded, by airport (tokens as ActiveRunway.ToToken()).
    Dictionary<string, List<string>> ActiveRunways,
    // The questions the loader's client is asked; null when none applies, and on a failed load.
    SessionSetupPromptDto? SessionSetup,
    // The airports the room's loaded ARTCC configs give a tower; every other airport is untowered.
    List<string> ToweredAirports,
    // The scenario's session start, Kind Utc: session now is it plus the elapsed seconds (MainViewModel.SessionNowUtc).
    // Null with no scenario, and on a failure.
    DateTime? SessionStartUtc,
    string? WeatherName = null,
    PositionDisplayConfigDto? PositionDisplayConfig = null,
    string? AutoDeleteOverride = null,
    string? EffectiveAutoDeleteMode = null,
    double? DepartureAutoDeleteDistanceNm = null,
    int AutoAcceptDelaySeconds = -1,
    bool AutoClearedToLand = false,
    Yaat.Sim.Data.Airport.AutoCrossRunwayMode AutoCrossRunwayMode = Yaat.Sim.Data.Airport.AutoCrossRunwayMode.Off,
    bool AutoPullUpToParallel = false,
    Yaat.Sim.Phases.Tower.AutoGoAroundReasons AutoGoArounds = Yaat.Sim.Phases.Tower.AutoGoAroundReasonsExtensions.All,
    bool RunScenarioStripMoves = true,
    bool AutoRejectTakeoffOnOccupiedRunway = false,
    bool AutoArrivalSpacingOnOccupiedRunway = false,
    bool ValidateDctFixes = true,
    bool SoloTrainingMode = false,
    int SoloParkingInitialCallupRatePercent = 100,
    int SoloArrivalGeneratorRatePercent = 100,
    int SoloGoAroundProbabilityPercent = 0,
    bool HasSoloParkingInitialCallupSource = false,
    bool HasSoloArrivalGeneratorSource = false,
    bool RpoShowPilotSpeech = false,
    bool IsStudentTowerPosition = true,
    string? StudentPositionType = null,
    FlightStripsConfigDto? FlightStripsConfig = null,
    List<Yaat.Sim.Scenarios.ScenarioGeneratorConfig>? AircraftGenerators = null,
    List<Yaat.Sim.Scenarios.VfrArrivalGeneratorConfig>? VfrArrivalGenerators = null,
    List<Yaat.Sim.Scenarios.OverflightGeneratorConfig>? OverflightGenerators = null,
    List<ScenarioPositionDto>? Positions = null,
    int CommandRunDelayMinSeconds = 0,
    int CommandRunDelayMaxSeconds = 0,
    bool LiveTrafficEnabled = false,
    int LiveTrafficCeilingFt = 0,
    string LiveTrafficFilter = "",
    bool IsLiveSession = false,
    // The ARTCC the room is labelled with, as in the room list (TrainingRoomInfoDto.ArtccId): its loaded scenario's,
    // else the creator's.
    string? ArtccId = null,
    // The lowest position type the solo student works, as a level code (DEL, GND, TWR, APP, CTR); null when unset.
    string? StudentLowestWorkedLevel = null,
    // The level of the student's own position, as a level code; null when the scenario has no typed student position.
    string? StudentOwnLevel = null,
    // The scenario's student position's callsign as CRC knows it (e.g. SJC_APP), which keys the client's saved Radar view and
    // favourites; never the acting position. Null when the scenario has no student position.
    string? StudentPositionCallsign = null
)
{
    /// <summary>
    /// The load's final step table, the one its last <see cref="ScenarioLoadProgressDto"/> carried; empty for a refusal
    /// before the load started.
    /// </summary>
    public List<LoadStepDto> Steps { get; init; } = [];
}

/// <summary>
/// The <c>ScenarioLoadProgress</c> event, sent to the loader's client only: the whole step table of load
/// <paramref name="LoadId"/> at each change, <paramref name="Sequence"/> increasing with every event so a stale one can be
/// dropped. <paramref name="ScenarioName"/> is empty until the read step finishes; the last event has
/// <paramref name="IsComplete"/> set and matches <see cref="LoadScenarioResultDto.Steps"/>.
/// </summary>
public record ScenarioLoadProgressDto(string LoadId, int Sequence, string ScenarioName, bool IsComplete, List<LoadStepDto> Steps);

/// <summary>
/// One step of a scenario load: its id, display label, state (<c>pending</c>, <c>running</c>, <c>done</c>, <c>warning</c>,
/// <c>failed</c> or <c>notNeeded</c>), the detail line, and what it found missing or could not do.
/// </summary>
public record LoadStepDto(string Id, string Label, string State, string? Detail, List<string> Problems);

/// <summary>
/// Server-side scenario summary returned by GetScenarios. Mirrors the shape of the vNAS
/// data-api response and is the unit the picker UI binds to. MinimumRating is the rating
/// gate value used by the server-side filter.
/// </summary>
public sealed record ScenarioSummaryDto(string Id, string Name, string ArtccId, string? PrimaryAirportId, string? MinimumRating);

/// <summary>
/// Wire shape for ServerConnection.GetScenariosAsync. Mirrors the server's
/// ScenarioCatalogResponseDto. HiddenByGateCount > 0 triggers the picker's
/// "N scenarios hidden — requires a higher rating" affordance.
/// </summary>
public sealed record ScenarioCatalogResponseDto(ScenarioSummaryDto[] Visible, int HiddenByGateCount);

/// <summary>
/// Wire shape for ServerConnection.GetScenarioJsonByIdAsync. Mirrors the server's
/// ScenarioJsonResultDto. Exactly one of Json / AccessDeniedReason is non-null: a non-null
/// AccessDeniedReason carries a human-readable gate-denial (or not-in-a-room / not-found) message
/// the client surfaces directly.
/// </summary>
public sealed record ScenarioJsonResultDto(string? Json, string? AccessDeniedReason);

/// <summary>
/// Wire shape for ServerConnection.ExportRoomAsScenarioAsync. Mirrors the server's ScenarioExportResultDto: the room's
/// aircraft as scenario JSON, the scenario's name and aircraft count, and the aircraft that still need preset commands or
/// deletion. Json is null exactly when DeniedReason carries a message the client shows directly (not in a room, no
/// scenario, no aircraft).
/// </summary>
public sealed record ScenarioExportResultDto(string? Json, string? Name, int AircraftCount, List<ScenarioExportFlagDto> Flags, string? DeniedReason);

/// <summary>One exported aircraft that needs the scenario author's attention, and why.</summary>
public sealed record ScenarioExportFlagDto(string Callsign, string Reason);

/// <summary>
/// The display config of the position the controller operates as (<see cref="TcpCode"/>), and that position itself
/// (<see cref="ActivePosition"/>), null when the server does not find its config entry, and the most characters the facility's
/// STARS scratchpads hold (<see cref="ScratchpadMaxLength"/>, 3 or 4); 0 from a room restored from an older checkpoint.
/// <see cref="NoStarsDisplay"/> marks the config of a position with no STARS display — a facility with no STARS configuration
/// (an ERAM sector), or a student position with no TCP: it names the active position only, so the scope keeps its maps; false
/// for a STARS facility and from an older server or checkpoint.
/// </summary>
public record PositionDisplayConfigDto(
    List<int?> MapGroupMapIds,
    List<string> MapGroupTcpCodes,
    List<string> UnderlyingAirports,
    string TcpCode,
    ActivePositionDto? ActivePosition,
    int ScratchpadMaxLength,
    bool NoStarsDisplay = false
);

/// <summary>
/// The position the controller operates as: its callsign, name, radio name, frequency (preformatted MHz, "135.100"), facility,
/// position type (<c>Artcc</c>, <c>Tracon</c>, <c>Atct</c>, <c>Other</c>) and the code that names exactly it to <c>HO</c>.
/// <see cref="FacilityId"/> is the facility the position is listed under (it pairs with <see cref="FacilityName"/>);
/// <see cref="TrackFacilityId"/> is the facility its tracks are owned under (the parent TRACON for a tower cab), the value the
/// aircraft's owner and handoff facility ids carry, so the quick list matches the acting position against it.
/// <see cref="EramSectorId"/> is the position's ERAM sector id (<c>"44"</c>, no <c>C</c>), null for a position without one.
/// </summary>
public record ActivePositionDto(
    string Callsign,
    string Name,
    string? RadioName,
    string Frequency,
    string? FacilityId,
    string? FacilityName,
    string PositionType,
    string HandoffCode,
    string? TrackFacilityId = null,
    string? EramSectorId = null
);

/// <summary>One room in a room list.</summary>
/// <param name="CreatorArtccId">The ARTCC the room was created under.</param>
/// <param name="ArtccId">
/// The ARTCC the room is labelled with: its loaded scenario's ARTCC, else the creator's (the label the server's
/// <c>GET /feed/rooms</c> gives it too).
/// </param>
public record TrainingRoomInfoDto(
    string RoomId,
    string CreatorInitials,
    string CreatorArtccId,
    string? ArtccId,
    string? ScenarioName,
    List<RoomMemberDto> Members,
    bool IsPaused,
    double SimRate,
    double ElapsedSeconds,
    int AircraftCount
);

public record RestoredRoomInfoDto(string RoomId, string? ScenarioName, double ElapsedSeconds, int AircraftCount);

public record RoomStateDto(
    string RoomId,
    string CreatorInitials,
    string CreatorArtccId,
    List<RoomMemberDto> Members,
    string? ScenarioName,
    string? ScenarioId,
    bool IsPaused,
    double SimRate,
    string? PrimaryAirportId,
    List<AircraftDto> AllAircraft,
    // The room's live generator sets and ARTCC position list, so the generator editor opens against the
    // room's configuration on the join path too (the loader and broadcast paths get the same four from
    // LoadScenarioResultDto / ScenarioLoadedDto). Positionally required — hence ahead of the optional
    // tail, since C# forbids a required parameter after an optional one — and nullable so a server that
    // omits them binds null rather than an empty list; the stash treats null as empty.
    List<Yaat.Sim.Scenarios.ScenarioGeneratorConfig>? AircraftGenerators,
    List<Yaat.Sim.Scenarios.VfrArrivalGeneratorConfig>? VfrArrivalGenerators,
    List<Yaat.Sim.Scenarios.OverflightGeneratorConfig>? OverflightGenerators,
    List<ScenarioPositionDto>? Positions,
    // The room's active runways, by airport (tokens as ActiveRunway.ToToken()).
    Dictionary<string, List<string>> ActiveRunways,
    // The airports the room's loaded ARTCC configs give a tower (LoadScenarioResultDto.ToweredAirports).
    List<string> ToweredAirports,
    // The scenario's session start, Kind Utc: session now is it plus the elapsed seconds (MainViewModel.SessionNowUtc).
    // Null with no scenario.
    DateTime? SessionStartUtc,
    // The room's ERAM CRR groups, ordered by label (MainViewModel.CrrGroups); nullable so a server that omits it binds null,
    // which reads as none.
    List<EramCrrGroupHubDto>? EramCrrGroups,
    PositionDisplayConfigDto? PositionDisplayConfig = null,
    double ElapsedSeconds = 0,
    bool IsPlayback = false,
    double TapeEnd = 0,
    string? AutoDeleteOverride = null,
    string? EffectiveAutoDeleteMode = null,
    double? DepartureAutoDeleteDistanceNm = null,
    int AutoAcceptDelaySeconds = -1,
    bool AutoClearedToLand = false,
    Yaat.Sim.Data.Airport.AutoCrossRunwayMode AutoCrossRunwayMode = Yaat.Sim.Data.Airport.AutoCrossRunwayMode.Off,
    bool AutoPullUpToParallel = false,
    Yaat.Sim.Phases.Tower.AutoGoAroundReasons AutoGoArounds = Yaat.Sim.Phases.Tower.AutoGoAroundReasonsExtensions.All,
    bool RunScenarioStripMoves = true,
    bool AutoRejectTakeoffOnOccupiedRunway = false,
    bool AutoArrivalSpacingOnOccupiedRunway = false,
    bool ValidateDctFixes = true,
    bool SoloTrainingMode = false,
    int SoloParkingInitialCallupRatePercent = 100,
    int SoloArrivalGeneratorRatePercent = 100,
    int SoloGoAroundProbabilityPercent = 0,
    bool HasSoloParkingInitialCallupSource = false,
    bool HasSoloArrivalGeneratorSource = false,
    bool RpoShowPilotSpeech = false,
    FlightStripsConfigDto? FlightStripsConfig = null,
    RundownDto? Rundown = null,
    // The room's STARS coordination (RD) lists, so a joining / reconnecting client holds them before the next push.
    List<CoordinationListHubDto>? CoordinationLists = null,
    List<TimerDto>? Timers = null,
    List<TimelineBookmarkDto>? Bookmarks = null,
    List<ConflictAlertDto>? ConflictAlerts = null,
    // Active ATPA in-trail pairings so a client joining mid-sequence shows the cones immediately rather
    // than waiting for the pair set to next change.
    List<AtpaPairDto>? AtpaResults = null,
    int CommandRunDelayMinSeconds = 0,
    int CommandRunDelayMaxSeconds = 0,
    // Student position type (APP/CTR/GND/TWR) for seeding user-local position-based defaults on join.
    string? StudentPositionType = null,
    bool LiveTrafficEnabled = false,
    int LiveTrafficCeilingFt = 0,
    string LiveTrafficFilter = "",
    LiveTrafficStatusDto? LiveTrafficStatus = null,
    bool IsLiveSession = false,
    // The ARTCC the room is labelled with, as in the room list (TrainingRoomInfoDto.ArtccId): its loaded scenario's,
    // else the creator's.
    string? ArtccId = null,
    // The lowest position type the solo student works, as a level code (DEL, GND, TWR, APP, CTR); null when unset or with no scenario.
    string? StudentLowestWorkedLevel = null,
    // The level of the student's own position, as a level code; null when the scenario has no typed student position.
    string? StudentOwnLevel = null,
    // The scenario's student position's callsign as CRC knows it (e.g. SJC_APP), which keys the client's saved Radar view and
    // favourites; never the acting position. Null when the scenario has no student position.
    string? StudentPositionCallsign = null
)
{
    /// <summary>The initials of the member whose scenario load is running in the room; null when none is.</summary>
    public string? LoadingBy { get; init; }
}

/// <summary>Live-traffic feed health for the room: feed configured / connected, last-message age, tracks in scope.</summary>
public record LiveTrafficStatusDto(
    bool FeedConfigured,
    bool Connected,
    double? LastMessageAgeSeconds,
    int TracksInScope,
    // The feed instant the room stands at (real time, or the replay position while behind); null while live traffic is off.
    DateTimeOffset? FeedTimeUtc,
    // How far behind real time the room stands while it replays the raw log; null while it reads the live store.
    double? BehindSeconds,
    // The replay's lead-in is still running: shadows are frozen until the store is ready.
    bool Preparing
);

/// <summary>What the raw feed log can replay for a room: the retained span, and how many rooms may replay at once.</summary>
public record LiveTrafficWindowDto(
    bool Available,
    DateTimeOffset? StartUtc,
    DateTimeOffset? EndUtc,
    int ActiveReplays,
    int MaxReplays,
    string? Reason
);

/// <summary>
/// What the client asks for when it opens a live-traffic session: the position to stand at, the airport to show,
/// and the traffic filter in <see cref="Yaat.Sim.LiveTraffic.LiveTrafficFilter"/> canonical form (null/empty = everything).
/// </summary>
public record LiveSessionRequestDto(string PositionId, string PrimaryAirportId, int CeilingFt, DateTimeOffset? StartUtc, string? Filter);

/// <summary>
/// What <see cref="ServerConnection.LoadScenarioAsync"/> sends: the scenario JSON, the solo rates, the ids of the layout
/// overrides this connection uploaded for this load (empty for none) and the scenario sidecar text a Test in Room load
/// carries ("{}" for none; null for every other load). The ids are an array, which the WASM client's source-generated
/// context serializes.
/// </summary>
public record LoadScenarioRequestDto(
    string ScenarioJson,
    int SoloParkingInitialCallupRatePercent,
    int SoloArrivalGeneratorRatePercent,
    int SoloGoAroundProbabilityPercent,
    string[] LayoutOverrideIds,
    string? ScenarioSidecarJson
);

/// <summary>Which live-traffic shadows a bulk assume takes. Serialized as its number; keep the order the server's copy has.</summary>
public enum AssumeLiveTrafficMode
{
    All,
    WithinRadius,
    Selected,
}

/// <summary>
/// A bulk <c>ASSUME</c> of live-traffic shadows. <c>All</c> and <c>WithinRadius</c> let the server pick every shadow that passes
/// <see cref="Rules"/> (and lies within <see cref="RadiusNm"/> of <see cref="Center"/>); <c>Selected</c> sends <see cref="Callsigns"/>.
/// </summary>
public record AssumeLiveTrafficRequestDto
{
    public required AssumeLiveTrafficMode Mode { get; init; }
    public required string? Center { get; init; }
    public required double? RadiusNm { get; init; }
    public required Yaat.Sim.LiveTraffic.LiveTrafficRulesFilter Rules { get; init; }
    public required List<string> Callsigns { get; init; }
    public required string Initials { get; init; }
}

/// <summary>What a bulk assume did; <see cref="Refused"/> holds "CALLSIGN: message", <see cref="Error"/> a refused request.</summary>
public record AssumeLiveTrafficResultDto
{
    public required int Considered { get; init; }
    public required int Assumed { get; init; }
    public required int SkippedOnGround { get; init; }
    public required int SkippedStale { get; init; }
    public required List<string> Refused { get; init; }
    public required string? Error { get; init; }
}

/// <summary>One position as the live-session picker lists it; <c>Frequency</c> in Hz as vNAS stores it.</summary>
public record PositionSummaryDto(string Id, string Name, string Callsign, long Frequency, bool Starred);

/// <summary>
/// One node of an ARTCC's facility tree for the live-session picker. <c>AirportId</c> is the facility's own airport (a tower
/// whose id is an airport); <c>PrimaryAirportId</c> the first airport of its first STARS area (a TRACON's primary);
/// <c>Airports</c> every airport its STARS configuration names.
/// </summary>
public record FacilityTreeDto(
    string Id,
    string Type,
    string Name,
    string? AirportId,
    string? PrimaryAirportId,
    List<string> Airports,
    List<PositionSummaryDto> Positions,
    List<FacilityTreeDto> Children
);

public record ScenarioLoadedDto(
    string ScenarioId,
    string ScenarioName,
    string? PrimaryAirportId,
    bool IsPaused,
    int SimRate,
    List<AircraftDto> AllAircraft,
    // The room's active runways as loaded, by airport (tokens as ActiveRunway.ToToken()); replaces the client's copy.
    Dictionary<string, List<string>> ActiveRunways,
    // The airports the room's loaded ARTCC configs give a tower (LoadScenarioResultDto.ToweredAirports).
    List<string> ToweredAirports,
    // The scenario's session start, Kind Utc: session now is it plus the elapsed seconds (MainViewModel.SessionNowUtc).
    // Null with no scenario.
    DateTime? SessionStartUtc,
    PositionDisplayConfigDto? PositionDisplayConfig = null,
    bool IsStudentTowerPosition = true,
    string? StudentPositionType = null,
    string? AutoDeleteOverride = null,
    string? EffectiveAutoDeleteMode = null,
    double? DepartureAutoDeleteDistanceNm = null,
    int AutoAcceptDelaySeconds = -1,
    bool AutoClearedToLand = false,
    Yaat.Sim.Data.Airport.AutoCrossRunwayMode AutoCrossRunwayMode = Yaat.Sim.Data.Airport.AutoCrossRunwayMode.Off,
    bool AutoPullUpToParallel = false,
    Yaat.Sim.Phases.Tower.AutoGoAroundReasons AutoGoArounds = Yaat.Sim.Phases.Tower.AutoGoAroundReasonsExtensions.All,
    bool RunScenarioStripMoves = true,
    bool AutoRejectTakeoffOnOccupiedRunway = false,
    bool AutoArrivalSpacingOnOccupiedRunway = false,
    bool ValidateDctFixes = true,
    bool SoloTrainingMode = false,
    int SoloParkingInitialCallupRatePercent = 100,
    int SoloArrivalGeneratorRatePercent = 100,
    int SoloGoAroundProbabilityPercent = 0,
    bool HasSoloParkingInitialCallupSource = false,
    bool HasSoloArrivalGeneratorSource = false,
    bool RpoShowPilotSpeech = false,
    FlightStripsConfigDto? FlightStripsConfig = null,
    List<Yaat.Sim.Scenarios.ScenarioGeneratorConfig>? AircraftGenerators = null,
    List<Yaat.Sim.Scenarios.VfrArrivalGeneratorConfig>? VfrArrivalGenerators = null,
    List<Yaat.Sim.Scenarios.OverflightGeneratorConfig>? OverflightGenerators = null,
    List<ScenarioPositionDto>? Positions = null,
    int CommandRunDelayMinSeconds = 0,
    int CommandRunDelayMaxSeconds = 0,
    bool LiveTrafficEnabled = false,
    int LiveTrafficCeilingFt = 0,
    string LiveTrafficFilter = "",
    bool IsLiveSession = false,
    // The ARTCC the room is labelled with, as in the room list (TrainingRoomInfoDto.ArtccId): its loaded scenario's,
    // else the creator's.
    string? ArtccId = null,
    // The lowest position type the solo student works, as a level code; null when unset.
    string? StudentLowestWorkedLevel = null,
    // The level of the student's own position, as a level code; null when the scenario has no typed student position.
    string? StudentOwnLevel = null,
    // The scenario's student position's callsign as CRC knows it (e.g. SJC_APP), which keys the client's saved Radar view and
    // favourites; never the acting position. Null when the scenario has no student position.
    string? StudentPositionCallsign = null
);

/// <summary>The <c>ScenarioUnloaded</c> event.</summary>
/// <param name="ArtccId">
/// The ARTCC the room is labelled with after the unload, as in the room list (TrainingRoomInfoDto.ArtccId): the creator's.
/// </param>
public record ScenarioUnloadedDto(string ArtccId);

public record ScenarioPositionDto(string Id, string Callsign, string Name);

public record ArrivalGeneratorsChangedDto(
    List<Yaat.Sim.Scenarios.ScenarioGeneratorConfig> Generators,
    List<Yaat.Sim.Scenarios.VfrArrivalGeneratorConfig> VfrArrivalGenerators,
    List<Yaat.Sim.Scenarios.OverflightGeneratorConfig> OverflightGenerators
);

/// <summary>One held departure in the hold-for-release rundown.</summary>
public record HeldDepartureDto(string Callsign, string Airport, string AircraftType, string Destination, bool IsGroundDeparture, string Status);

/// <summary>The hold-for-release rundown: airports currently armed and the departures held at them.</summary>
public record RundownDto(List<string> ArmedAirports, List<HeldDepartureDto> Held);

/// <summary>Pushed whenever the hold-for-release state changes (arm/disarm/release).</summary>
public record HeldDeparturesChangedDto(RundownDto Rundown);

/// <summary>Pushed whenever an <c>ARWY</c> sets or clears an airport's active runways: every airport's list of end tokens.</summary>
public record ActiveRunwaysChangedDto(Dictionary<string, List<string>> ByAirport);

/// <summary>One active TIMER countdown for the timers panel. Callsign is null for a global
/// (instructor) timer, or the aircraft the expiry SAY is attributed to.</summary>
public record TimerDto(int Id, string? Callsign, string? Message, int RemainingSeconds, int TotalSeconds);

/// <summary>Pushed whenever the active TIMER set changes (set/cancel/expire) or a second ticks down.</summary>
public record TimersChangedDto(List<TimerDto> Timers);

/// <summary>One shared timeline bookmark. <see cref="CreatorInitials"/> identifies the RPO who placed
/// it (null when unknown, e.g. a legacy recording).</summary>
public record TimelineBookmarkDto(string Id, double TimeSeconds, string? Name, string? CreatorInitials)
{
    /// <summary>Callsign of the aircraft a <c>FLAG</c> is about; null for a flag about none and for every other bookmark.</summary>
    public string? Callsign { get; init; }

    /// <summary>Why an AI controller gave that aircraft its last command by then; null when none had.</summary>
    public string? Reason { get; init; }
}

/// <summary>Pushed whenever the room's shared bookmark set changes (add/rename/delete or recording load).</summary>
public record BookmarksChangedDto(List<TimelineBookmarkDto> Bookmarks);

/// <summary>Which detector raised a <see cref="ConflictAlertDto"/>. Serialized as its number; keep the order the server's copy has.</summary>
public enum ConflictAlertKind
{
    /// <summary>The terminal STARS conflict alert (<c>CA_</c> ids).</summary>
    Stars,

    /// <summary>The ERAM Short-Term Conflict Alert (<c>ESTCA_</c> ids).</summary>
    Eram,
}

/// <summary>
/// One active conflict-alert pair, STARS or ERAM (<see cref="Kind"/>). <see cref="Id"/> is the detector's stable pair key.
/// Separation values are not carried here — the radar derives them from the pair's live positions each
/// frame, because this broadcast only fires when the pair set or a pair's state changes.
/// </summary>
/// <param name="Kind">The detector that raised the pair.</param>
/// <param name="Suppressed">STARS only: <c>CASUP</c> suppressed the alert. ERAM pairs a <c>CO</c> suppressed are not sent.</param>
/// <param name="Acknowledged">STARS only: the sim's <c>IsAcknowledged</c> (set by <c>CAACK</c> and <c>CASUP</c>); false for ERAM.</param>
/// <param name="IntruderCallsign">ERAM only: the untracked, uncorrelated Mode C side of an MCI-class pair, else null.</param>
/// <param name="OwnerFacilityA">
/// The facility owning <see cref="CallsignA"/> under the pair's kind: the ERAM facility for an ERAM pair, the STARS facility for a
/// STARS pair; null when it is not owned so.
/// </param>
/// <param name="OwnerFacilityB">
/// The facility owning <see cref="CallsignB"/> under the pair's kind: the ERAM facility for an ERAM pair, the STARS facility for a
/// STARS pair; null when it is not owned so.
/// </param>
public record ConflictAlertDto(
    string Id,
    string CallsignA,
    string CallsignB,
    ConflictAlertKind Kind = ConflictAlertKind.Stars,
    bool Suppressed = false,
    bool Acknowledged = false,
    string? IntruderCallsign = null,
    string? OwnerFacilityA = null,
    string? OwnerFacilityB = null
)
{
    /// <summary>
    /// The facilities a Scope viewer may be in to be shown the pair. ERAM: the owner facilities whose ERAM CA settings show it
    /// (<c>ScopeEramConflictGate</c>). STARS: the distinct STARS owner facilities and each owner's child STARS facilities,
    /// sorted; empty when no STARS facility owns either aircraft, which shows the pair to nobody
    /// (<c>ScopeStarsConflictGate</c>). The source-generated reader assigns a missing member null, which reads as empty.
    /// </summary>
    public List<string> ShownFacilities
    {
        get => _shownFacilities;
        init => _shownFacilities = value ?? [];
    }

    private readonly List<string> _shownFacilities = [];

    /// <summary>
    /// ERAM only: for each facility in <see cref="ShownFacilities"/> with at least one, the sector ids (sorted ordinal) whose
    /// CA display, or for an MCI pair MCI display, hides the pair; a Scope viewer acting as one of them is not shown it
    /// (<c>ScopeEramConflictGate</c>). Empty for STARS. The source-generated reader assigns a missing member null, which reads
    /// as empty.
    /// </summary>
    public Dictionary<string, List<string>> HiddenSectors
    {
        get => _hiddenSectors;
        init => _hiddenSectors = value ?? [];
    }

    private readonly Dictionary<string, List<string>> _hiddenSectors = [];
}

/// <summary>The full set of active conflict alerts, pushed whenever a pair opens, clears or changes state.</summary>
public record ConflictAlertsChangedDto(List<ConflictAlertDto> Conflicts);

/// <summary>
/// One ERAM Continuous Range Readout group: its label, its CRR colour as the <c>EramCrrColor</c> member name
/// (<c>White</c>, <c>Coral</c>, ...), and the point ranges are measured from.
/// </summary>
public record EramCrrGroupHubDto(string Label, string Color, double Latitude, double Longitude);

/// <summary>The room's whole CRR group list, ordered by label, pushed whenever a group is created, replaced, recolored or deleted.</summary>
public record EramCrrGroupsChangedDto(List<EramCrrGroupHubDto> Groups);

/// <summary>
/// One STARS coordination item as the training hub carries it. <see cref="Status"/> is the <c>StarsCoordinationStatus</c>
/// member name; <see cref="LineNumber"/> is the room's STARS line number for the callsign (null when none is assigned);
/// <see cref="ExpireElapsedSeconds"/> is sim-elapsed seconds, so a paused sim holds the countdown.
/// </summary>
public record CoordinationItemHubDto(
    string Id,
    string Callsign,
    string Status,
    int? LineNumber,
    string AircraftType,
    string Beacon,
    string Category,
    string ExitFix,
    string Message,
    string OriginTcp,
    double? ExpireElapsedSeconds
);

/// <summary>
/// One STARS coordination (RD) list: the channel's list id and adapted title, whether any receiver auto-acknowledges,
/// its sender and receiver TCPs, and every item in ascending sequence order.
/// </summary>
public record CoordinationListHubDto(
    string ListId,
    string Title,
    bool AutoAcknowledge,
    List<string> SenderTcps,
    List<string> ReceiverTcps,
    List<CoordinationItemHubDto> Items
);

/// <summary>The room's whole set of STARS coordination lists, unfiltered by position, pushed whenever any of them changes.</summary>
public record CoordinationListsChangedDto(List<CoordinationListHubDto> Lists);

/// <summary>
/// One ATPA in-trail pairing: <see cref="Callsign"/> is the trailing (subject) aircraft and
/// <see cref="LeadCallsign"/> the aircraft immediately ahead of it on the same final.
/// <see cref="AllowedSeparationNm"/> is the required in-trail separation and <see cref="ConeState"/>
/// the live advisory level.
/// <para>
/// The actual separation is deliberately not carried. This push is signature-guarded — it fires only
/// when the pair set or a cone state changes — so a wire separation value would freeze between pushes
/// and render a stale number. The radar recomputes it per frame from the pair's live positions, exactly
/// as it does for conflict alerts.
/// </para>
/// </summary>
public record AtpaPairDto(string Callsign, string LeadCallsign, double AllowedSeparationNm, Yaat.Sim.Data.Vnas.AtpaConeState ConeState);

/// <summary>The full set of ATPA in-trail pairings, pushed whenever a pairing forms, clears, or changes cone state.</summary>
public record AtpaResultsChangedDto(List<AtpaPairDto> Pairs);

public record SessionSettingsDto(
    string? AutoDeleteOverride,
    string? EffectiveAutoDeleteMode,
    double? DepartureAutoDeleteDistanceNm,
    int AutoAcceptDelaySeconds,
    bool AutoClearedToLand,
    Yaat.Sim.Data.Airport.AutoCrossRunwayMode AutoCrossRunwayMode,
    bool AutoPullUpToParallel,
    Yaat.Sim.Phases.Tower.AutoGoAroundReasons AutoGoArounds,
    bool RunScenarioStripMoves,
    bool AutoRejectTakeoffOnOccupiedRunway,
    bool AutoArrivalSpacingOnOccupiedRunway,
    bool ValidateDctFixes,
    bool SoloTrainingMode,
    int SoloParkingInitialCallupRatePercent,
    int SoloArrivalGeneratorRatePercent,
    int SoloGoAroundProbabilityPercent,
    bool HasSoloParkingInitialCallupSource,
    bool HasSoloArrivalGeneratorSource,
    bool RpoShowPilotSpeech,
    int CommandRunDelayMinSeconds = 0,
    int CommandRunDelayMaxSeconds = 0,
    bool LiveTrafficEnabled = false,
    int LiveTrafficCeilingFt = 0,
    string LiveTrafficFilter = "",
    // The lowest position type the solo student works, as a level code; null when unset or with no scenario.
    string? StudentLowestWorkedLevel = null,
    // The level of the student's own position, as a level code; null when the scenario has no typed student position.
    string? StudentOwnLevel = null
);

/// <summary>
/// A room member. One controller can hold several at once — a desktop client plus a vStrips or
/// vTDLS browser tab each join separately — so <paramref name="ConnectionId" /> is what tells two
/// of their connections apart, and <paramref name="Kind" /> / <paramref name="JoinedAtUtc" />
/// explain why a room reports the member count it does.
/// </summary>
public record RoomMemberDto(string Cid, string Initials, string ArtccId, string Kind, DateTime JoinedAtUtc, string ConnectionId)
{
    /// <summary>Badge text naming the app this member is running, e.g. "Flight Strips".</summary>
    public string KindLabel => Yaat.Sim.ClientKind.DisplayName(Kind);

    /// <summary>Local clock time this member joined, so a connection nobody remembers opening is obvious.</summary>
    public string JoinedAtText => JoinedAtUtc.ToLocalTime().ToString("HH:mm", CultureInfo.InvariantCulture);
}

public record RoomMemberChangedDto(string RoomId, List<RoomMemberDto> Members, string? ScenarioName);

public record UnloadScenarioResultDto(
    bool RequiresConfirmation,
    int OtherClientCount,
    string? Message,
    // The ARTCC the room is labelled with after the call, as in the room list (TrainingRoomInfoDto.ArtccId): with no scenario,
    // the creator's. Null when the unload waits on a confirmation or the caller has no room.
    string? ArtccId = null
);

// PilotKind is the PilotTransmissionKind name ("Readback", "Proactive", "Report", "SayReadback") of a solo pilot
// transmission's line; null on every other line and on recorded history. Voiced is true exactly when the server also voices
// the line with a PilotTransmissionBroadcast, so the SAY sound cue stays silent while the pilot voice speaks it; false on every
// other line and on recorded history. Frequency is the sim's frequency key (a position callsign, "" for the student's side),
// set on solo pilot transmissions (garbled ones included) and SAY-verb answers; null on everything else, RPO-mode
// read-backs and recorded history included, and read as the student's side. Kept name-for-name in sync with the server.
public record TerminalBroadcastDto(
    string Initials,
    string Kind,
    string Callsign,
    string Message,
    DateTime Timestamp,
    double? ElapsedSeconds,
    string? PilotKind,
    bool Voiced,
    string? Frequency
);

public record PilotTransmissionBroadcastDto(
    string ScenarioId,
    string Callsign,
    string Text,
    string SourceKind,
    int SpeakerId,
    double ElapsedSeconds,
    DateTime Timestamp,
    // The load factor the server computes for the frequency's band; the client multiplies its speech speed by it.
    double SpeechRateFactor,
    // The frequency key the line was spoken on: a position callsign, "" for the student's side. The client voices only the
    // student's frequency (SoundCueRules.IsOnTheStudentsFrequency).
    string Frequency
);

public record CrcLobbyClientDto(string ClientId, string? Cid, string? DisplayName, string? ArtccId, string? PositionId, bool IsActive);

public record CrcLobbyChangedDto(List<CrcLobbyClientDto> Clients);

/// <summary>A YAAT desktop client waiting in the lobby to be pulled in as an RPO; <c>IsInstructor</c> marks a mentor-classified user.</summary>
public record RpoLobbyClientDto(string ConnectionId, string Cid, string Name, string Rating, bool IsInstructor)
{
    /// <summary>The name the RPO lobby list shows: an instructor's carries " (instructor)".</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public string DisplayName => IsInstructor ? $"{Name} (instructor)" : Name;
}

/// <summary>The outcome of a pull: <c>Error</c> is null when the user was pulled, else the plain reason it was refused.</summary>
public record PullRpoResultDto(string? Error);

public record RpoLobbyChangedDto(List<RpoLobbyClientDto> Clients);

public record CrcRoomMemberDto(string ClientId, string? Cid, string? DisplayName, string? PositionId, bool IsActive);

public record CrcRoomMembersChangedDto(string RoomId, List<CrcRoomMemberDto> Members);

public record OnlineControllerDto(
    string Callsign,
    string Name,
    string Frequency,
    string? FacilityId,
    string? FacilityName,
    string PositionType,
    string? Tcp,
    string? RadioName,
    string RealName,
    bool IsActive,
    bool IsScenarioPosition,
    string? HandoffCode
)
{
    public string StatusText => IsActive ? "Active" : "Standby";

    public string SourceText => IsScenarioPosition ? "Scenario" : "CRC";

    /// <summary>Left-column handoff/sector id for the CRC-style list; falls back to the facility id.</summary>
    public string HandoffId => !string.IsNullOrEmpty(Tcp) ? Tcp : (FacilityId ?? "");

    /// <summary>CRC identifies controllers by position name, not callsign.</summary>
    public string DisplayName => !string.IsNullOrEmpty(Name) ? Name : Callsign;

    /// <summary>Hover tooltip: callsign + controller name.</summary>
    public string Tooltip => $"{Callsign} — {RealName}" + (IsScenarioPosition ? " (scenario)" : "");
}

/// <summary>
/// An airport's ground layout as the Ground View draws it. <paramref name="IsRunwaysOnly"/> marks a layout the server built
/// from navdata for an airport the room has no ground layout for: its runways alone, with no taxi graph, drawn for display
/// only.
/// </summary>
public record GroundLayoutDto(
    string AirportId,
    List<GroundNodeDto> Nodes,
    List<GroundEdgeDto> Edges,
    List<GroundArcDto>? Arcs,
    List<GroundRunwayDto>? Runways,
    List<GroundAdwMarkDto>? AdwMarks,
    bool IsRunwaysOnly
)
{
    /// <summary>
    /// Gets a value indicating whether the layout is a local layout override the room's load pinned in place of the airport's
    /// vNAS map, whose stands have no shipped push seed; false for a vNAS or runways-only layout.
    /// </summary>
    public bool IsLocalOverride { get; init; }
}

/// <summary>
/// The server's answer to an uploaded layout override (<see cref="ServerConnection.UploadLayoutOverrideAsync"/>): the id a
/// scenario load names it by, and the map's validation warnings.
/// </summary>
public record LayoutOverrideUploadResultDto(string Id, List<string> Warnings);

public record GroundNodeDto(int Id, double Latitude, double Longitude, string Type, string? Name, double? Heading, string? RunwayId);

public record GroundEdgeDto(int FromNodeId, int ToNodeId, string TaxiwayName, double DistanceNm, List<double[]>? IntermediatePoints)
{
    public bool IsRunway => TaxiwayName.StartsWith("RWY", StringComparison.OrdinalIgnoreCase);

    /// <summary>A runway centerline edge: a <c>RWY…</c> name that is not a <c>:link</c> crossing connector.</summary>
    public bool IsRunwayCenterline => IsRunway && !TaxiwayName.Contains(":link", StringComparison.OrdinalIgnoreCase);

    public bool IsRamp => string.Equals(TaxiwayName, "RAMP", StringComparison.OrdinalIgnoreCase);
}

public record GroundArcDto(
    int FromNodeId,
    int ToNodeId,
    string[] TaxiwayNames,
    double P1Lat,
    double P1Lon,
    double P2Lat,
    double P2Lon,
    double MinRadiusOfCurvatureFt,
    double DistanceNm,
    double TurnAngleDeg,
    bool HiddenInGroundView = false
);

public record GroundRunwayDto(string Name, List<double[]> Coordinates, double WidthFt);

/// <summary>
/// One Arrival/Departure Window reference mark, resolved server-side into a line across the arrival
/// runway's final approach course. <see cref="Kind"/> is <c>Outer</c> or <c>Inner</c>. Drawn in Ground
/// View as a controller reference; nothing in the simulation acts on it.
/// </summary>
public record GroundAdwMarkDto(string ArrivalRunway, string DepartureRunway, string Kind, double Lat1, double Lon1, double Lat2, double Lon2);

public record VideoMapInfoDto(
    string Id,
    string Name,
    string ShortName,
    List<string> Tags,
    string BrightnessCategory,
    int StarsId,
    bool AlwaysVisible,
    bool TdmOnly
);

public record StarsAreaDto(string Id, string Name, double CenterLat, double CenterLon, double SurveillanceRange, List<string> VideoMapIds);

public record MapGroupDto(List<int?> MapIds, List<string> TcpCodes);

/// <summary>
/// The video maps the server sends for an ARTCC. &lt;see cref="FacilityId"/&gt;, &lt;see cref="Areas"/&gt;, &lt;see cref="VideoMaps"/&gt; and
/// &lt;see cref="MapGroups"/&gt; are the STARS facility's for every student. &lt;see cref="EramGeoMaps"/&gt; holds the GeoMaps of the ERAM
/// facility that owns the student's sector when the student works one, and &lt;see cref="EramGeoMapVideoMaps"/&gt; their video maps;
/// both are empty for any other student, and null from a server that predates the fields. &lt;see cref="EramCenterLat"/&gt; and
/// &lt;see cref="EramCenterLon"/&gt; are the ERAM display's centre, the average of the ARTCC's visibility centres (null when it lists
/// none); &lt;see cref="EramPositionReliefChecklist"/&gt; and &lt;see cref="EramEmergencyChecklist"/&gt; are the ERAM check lists. All four
/// are null from a server that predates them.
/// </summary>
public record FacilityVideoMapsDto(
    string ArtccId,
    string FacilityId,
    List<StarsAreaDto> Areas,
    List<VideoMapInfoDto> VideoMaps,
    List<MapGroupDto> MapGroups,
    List<Yaat.Sim.Data.Vnas.EramGeoMapConfig>? EramGeoMaps = null,
    List<VideoMapInfoDto>? EramGeoMapVideoMaps = null,
    double? EramCenterLat = null,
    double? EramCenterLon = null,
    List<string>? EramPositionReliefChecklist = null,
    List<string>? EramEmergencyChecklist = null
);

/// <summary>
/// The room's active weather. <see cref="WindGridCycleUtc"/> and <see cref="WindGridForecastHours"/> are the GFS run and forecast
/// hour of the wind grid the weather flies on, both null when it names no registered grid.
/// </summary>
public record WeatherChangedDto(
    string? Name,
    List<WindLayerDto>? WindLayers,
    string? Precipitation,
    List<string>? Metars,
    string? SourceJson,
    DateTime? WindGridCycleUtc,
    int? WindGridForecastHours
);

public record WindLayerDto(int Altitude, int Direction, int Speed, int? Gusts);

/// <summary>
/// The room's NEXRAD composite reflectivity picture (<c>NexradChanged</c>): <see cref="Image"/> is the PNG (base64 on the
/// wire), null to clear the picture, and the four bounds are the exact box it covers, in degrees.
/// </summary>
public record NexradChangedDto(byte[]? Image, double North, double South, double West, double East);

public record FlightPlanAmendmentDto(
    string? AircraftType = null,
    string? EquipmentSuffix = null,
    string? Departure = null,
    string? Destination = null,
    int? CruiseSpeed = null,
    Yaat.Sim.PlannedAltitude? Altitude = null,
    string? FlightRules = null,
    string? Route = null,
    string? Remarks = null,
    string? Scratchpad1 = null,
    string? Scratchpad2 = null,
    uint? BeaconCode = null,
    string? IcaoEquipmentCodes = null
);

// --- Approach Report DTOs ---

public record ApproachScoreDto(
    string Callsign,
    string AircraftType,
    string ApproachId,
    string RunwayId,
    double InterceptAngleDeg,
    double InterceptDistanceNm,
    double MinInterceptDistanceNm,
    double GlideSlopeDeviationFt,
    double SpeedAtInterceptKts,
    bool WasForced,
    bool IsPatternTraffic,
    bool IsInterceptAngleLegal,
    bool IsInterceptDistanceLegal,
    string Grade,
    double EstablishedAtSeconds,
    double? LandedAtSeconds,
    double? SeparationNm,
    double? GlideSlopeDeviationAtFafFt,
    double? GlideSlopeDeviationAtInterceptFt
);

public record RunwayStatsDto(
    string RunwayId,
    int LandingCount,
    double ArrivalRatePerHour,
    double AverageTimeBetweenLandingsSec,
    double? MinSeparationNm
);

public record ApproachReportDto(
    List<ApproachScoreDto> Approaches,
    List<RunwayStatsDto> RunwayStats,
    double ScenarioElapsedSeconds,
    string OverallGrade
);

public record SoloTrainingScoreBucketDto(string Name, int PointsAvailable, int PointsLost);

public record SoloTrainingEventDto(
    string Id,
    string Category,
    string Severity,
    string Title,
    string Description,
    string RuleReference,
    double StartedAtSeconds,
    double LastObservedAtSeconds,
    double ExposureSeconds,
    bool IsActive,
    List<string> Callsigns,
    string? RunwayId,
    double? RequiredHorizontalNm,
    double? ActualHorizontalNm,
    double? RequiredVerticalFt,
    double? ActualVerticalFt,
    string? RequiredText,
    string? ActualText
);

public record SessionReportDto(
    bool SoloTrainingMode,
    double ScenarioElapsedSeconds,
    int Score,
    string Grade,
    List<SoloTrainingScoreBucketDto> ScoreBuckets,
    List<SoloTrainingEventDto> ActiveEvents,
    List<SoloTrainingEventDto> Timeline,
    List<string> CoachingNotes,
    ApproachReportDto ApproachReport,
    List<AircraftDebriefDto> AircraftDebriefs
);

public record AircraftDebriefDto(
    string Callsign,
    string AircraftType,
    string? FiledDeparture,
    string? FiledDestination,
    string Operation,
    double SpawnedAtSeconds,
    double? CompletedAtSeconds,
    string CompletionReason,
    string? CompletionDetail,
    int SeparationFindingCount,
    int RunwayWakeFindingCount,
    int AdvisoryFindingCount,
    int ApproachFindingCount,
    int CoachFindingCount,
    int WarningFindingCount,
    int SafetyFindingCount,
    string CoachingNote,
    List<string> FindingIds
);

public record TimelineInfoDto(double ElapsedSeconds, double TapeEnd, bool IsPlayback, bool IsAvailable);

/// <summary>
/// The room's anonymized server-log slice and the participants it was anonymized with, in pseudonym order
/// (index 0 is <c>A0</c>), so the client logs in a bug report bundle use the same pseudonyms.
/// </summary>
public record SessionServerLogDto(string Text, IReadOnlyList<LogParticipant> Participants);

/// <summary>
/// A rewind's or a recording load's result (and, for a recording load, another member's <c>RecordingLoaded</c>
/// broadcast). <see cref="ActiveRunways"/> is the room's list after it, by airport; empty on a failure.
/// <see cref="SessionSettings"/> is the loaded tape's session settings, carried by a recording load's result alone.
/// </summary>
public record RewindResultDto(
    bool Success,
    string? Error,
    Dictionary<string, List<string>> ActiveRunways,
    // The airports the room's loaded ARTCC configs give a tower (LoadScenarioResultDto.ToweredAirports); empty on a failure.
    List<string> ToweredAirports,
    // The scenario's session start, Kind Utc: session now is it plus the elapsed seconds (MainViewModel.SessionNowUtc).
    // Null with no scenario, and on a failure.
    DateTime? SessionStartUtc,
    List<AircraftDto>? Aircraft = null,
    string? ScenarioId = null,
    string? ScenarioName = null,
    string? PrimaryAirportId = null,
    // The room's label (its loaded scenario's ARTCC, else the creator's), as in the room list; also read for video-map and
    // tower-cab loading.
    string? ArtccId = null,
    string? StudentPositionType = null,
    bool IsPaused = true,
    int SimRate = 1,
    double ElapsedSeconds = 0,
    bool IsPlayback = false,
    double TapeEnd = 0,
    SessionSettingsDto? SessionSettings = null,
    // The scenario's student position's callsign as CRC knows it (e.g. SJC_APP), which keys the client's saved Radar view and
    // favourites; never the acting position. Null when the recording's scenario has no student position, and on a rewind or a failure.
    string? StudentPositionCallsign = null
);

/// <summary>
/// The room's <c>ScenarioRestarted</c> broadcast: the post-restart aircraft manifest, which replaces the aircraft list
/// wholesale, the active runways the restart kept, by airport, and the restarted scenario's session start (Kind Utc),
/// which a restart draws afresh while the elapsed time goes back to zero.
/// </summary>
public record ScenarioRestartedDto(List<AircraftDto> Aircraft, Dictionary<string, List<string>> ActiveRunways, DateTime? SessionStartUtc);

public record AssignableMemberDto(string ConnectionId, string Initials);

public record AircraftAssignmentsDto(Dictionary<string, string> Assignments, List<AssignableMemberDto> Members);

/// <summary>One facility's surface temp data rendered as committable ARTCC sidecar JSON.</summary>
public record SurfaceTempDataExportDto(string FacilityId, string Json);

/// <summary>
/// One ERAM point out, as <see cref="AircraftDto.EramPointouts"/> lists it: the initiating and the receiving sector, whether the
/// receiver acknowledged it, and whether it was R-side cleared.
/// </summary>
public record EramPointoutDto(EramSectorKey From, EramSectorKey To, bool Acknowledged, bool RSideCleared);

internal static partial class ServerConnectionLog
{
    [LoggerMessage(Level = LogLevel.Information, Message = "Connecting to {Url}")]
    internal static partial void ConnectingTo(this ILogger logger, string url);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Connection lost, reconnecting")]
    internal static partial void ConnectionLostReconnecting(this ILogger logger, Exception? ex);

    [LoggerMessage(Level = LogLevel.Information, Message = "Reconnected with id {Id}")]
    internal static partial void ReconnectedWithId(this ILogger logger, string? id);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Connection closed permanently")]
    internal static partial void ConnectionClosedPermanently(this ILogger logger, Exception? ex);

    [LoggerMessage(Level = LogLevel.Information, Message = "Connected")]
    internal static partial void Connected(this ILogger logger);

    [LoggerMessage(Level = LogLevel.Information, Message = "Disconnected")]
    internal static partial void Disconnected(this ILogger logger);

    [LoggerMessage(Level = LogLevel.Information, Message = "Sending scenario JSON to server ({ByteSize} bytes)")]
    internal static partial void SendingScenarioJSONToServerBytes(this ILogger logger, int byteSize);
}
