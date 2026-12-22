using System.Text.Json.Serialization;

namespace Yaat.Client.Services;

/// <summary>
/// Source-generated <see cref="System.Text.Json.Serialization.JsonSerializerContext"/>
/// covering every type that crosses <c>/hubs/training</c>. SignalR's
/// <c>JsonHubProtocol</c> calls <c>JsonSerializer.Serialize&lt;object&gt;(...)</c>
/// on every method argument and broadcast payload, which under default
/// .NET 10 WASM publishes throws <c>JsonSerializerIsReflectionDisabled</c>
/// — reflection-based metadata is off to keep the bundle slim.
///
/// The fix is compile-time metadata: for every type the hub sees, register
/// a <c>[JsonSerializable]</c> attribute on this partial. The
/// <see cref="ServerConnection.ConfigureHubJsonProtocol"/> hook then inserts
/// <c>YaatHubJsonContext.Default</c> at the head of the
/// <c>TypeInfoResolverChain</c>, so every serialize/deserialize call routes
/// through compiled code instead of runtime reflection.
///
/// Top-level types are split into three groups for readability — broadcast
/// payloads (server-to-client), method return types (server-to-client), and
/// method argument types (client-to-server). Nested types are picked up
/// automatically from public properties on the listed types, but a few that
/// only appear inside lists or arrays are listed explicitly so the source
/// generator emits collection metadata for them.
/// </summary>
[JsonSourceGenerationOptions(WriteIndented = false, PropertyNameCaseInsensitive = true)]
// --- Built-in primitives + arrays / lists used as raw method args. ---
// Nullable reference types can't appear in typeof, but at runtime
// `string?` and `string` are the same Type, so one entry covers both.
[JsonSerializable(typeof(string))]
[JsonSerializable(typeof(bool))]
[JsonSerializable(typeof(int))]
[JsonSerializable(typeof(int?))]
[JsonSerializable(typeof(double))]
[JsonSerializable(typeof(byte[]))]
[JsonSerializable(typeof(string[]))]
[JsonSerializable(typeof(List<string>))]
[JsonSerializable(typeof(Yaat.Sim.NavRouteFixDto))]
[JsonSerializable(typeof(List<Yaat.Sim.NavRouteFixDto>))]
[JsonSerializable(typeof(Yaat.Sim.NavRouteShapeDto))]
[JsonSerializable(typeof(List<Yaat.Sim.NavRouteShapeDto>))]
// --- Broadcast payloads (server.On<T>). ---
[JsonSerializable(typeof(AircraftDto))]
// ScenarioRewound's post-rewind manifest — a root type here, not just a RewindResultDto member.
[JsonSerializable(typeof(List<AircraftDto>))]
[JsonSerializable(typeof(ScenarioRestartedDto))]
[JsonSerializable(typeof(TerminalBroadcastDto))]
[JsonSerializable(typeof(List<TerminalBroadcastDto>))]
[JsonSerializable(typeof(PilotTransmissionBroadcastDto))]
[JsonSerializable(typeof(RoomMemberChangedDto))]
[JsonSerializable(typeof(CrcLobbyChangedDto))]
[JsonSerializable(typeof(RpoLobbyChangedDto))]
[JsonSerializable(typeof(PullRpoResultDto))]
[JsonSerializable(typeof(CrcRoomMembersChangedDto))]
[JsonSerializable(typeof(WeatherChangedDto))]
[JsonSerializable(typeof(NexradChangedDto))]
[JsonSerializable(typeof(ArrivalGeneratorsChangedDto))]
[JsonSerializable(typeof(HeldDeparturesChangedDto))]
[JsonSerializable(typeof(ActiveRunwaysChangedDto))]
[JsonSerializable(typeof(RundownDto))]
[JsonSerializable(typeof(HeldDepartureDto))]
[JsonSerializable(typeof(PositionDisplayConfigDto))]
[JsonSerializable(typeof(ScenarioLoadedDto))]
[JsonSerializable(typeof(ScenarioUnloadedDto))]
[JsonSerializable(typeof(ScenarioLoadProgressDto))]
[JsonSerializable(typeof(LoadStepDto))]
[JsonSerializable(typeof(AircraftAssignmentsDto))]
[JsonSerializable(typeof(List<SurfaceTempDataExportDto>))]
[JsonSerializable(typeof(SessionSettingsDto))]
[JsonSerializable(typeof(LiveTrafficStatusDto))]
[JsonSerializable(typeof(LiveSessionRequestDto))]
[JsonSerializable(typeof(LoadScenarioRequestDto))]
[JsonSerializable(typeof(AssumeLiveTrafficRequestDto))]
[JsonSerializable(typeof(AssumeLiveTrafficResultDto))]
[JsonSerializable(typeof(ScopeEramEntryDto))]
[JsonSerializable(typeof(ScopeEramPickDto))]
[JsonSerializable(typeof(ScopeEramEntryResultDto))]
[JsonSerializable(typeof(ScopeLatLonDto))]
[JsonSerializable(typeof(ScopeStarsEntryDto))]
[JsonSerializable(typeof(ScopeStarsEntryResultDto))]
[JsonSerializable(typeof(LiveTrafficWindowDto))]
[JsonSerializable(typeof(FacilityTreeDto))]
[JsonSerializable(typeof(PositionSummaryDto))]
[JsonSerializable(typeof(BookmarksChangedDto))]
[JsonSerializable(typeof(TimelineBookmarkDto))]
[JsonSerializable(typeof(AtpaResultsChangedDto))]
[JsonSerializable(typeof(AtpaPairDto))]
[JsonSerializable(typeof(List<AtpaPairDto>))]
[JsonSerializable(typeof(TimersChangedDto))]
[JsonSerializable(typeof(ConflictAlertsChangedDto))]
[JsonSerializable(typeof(EramCrrGroupsChangedDto))]
[JsonSerializable(typeof(EramCrrGroupHubDto))]
[JsonSerializable(typeof(CoordinationListsChangedDto))]
[JsonSerializable(typeof(CoordinationListHubDto))]
[JsonSerializable(typeof(CoordinationItemHubDto))]
// Strip-side broadcast payloads (FlightStripsStateDto, List<StripItemDto>)
// live in YaatStripsHubJsonContext (Yaat.Client.Strips) so the WASM client
// can ship without Core. The resolver chain in
// ServerConnection.ConfigureHubJsonProtocol consults both contexts.
// --- Hub method return types (client InvokeAsync<T>). ---
[JsonSerializable(typeof(RoomStateDto))]
[JsonSerializable(typeof(List<TrainingRoomInfoDto>))]
[JsonSerializable(typeof(TrainingRoomInfoDto))]
[JsonSerializable(typeof(List<RestoredRoomInfoDto>))]
[JsonSerializable(typeof(RestoredRoomInfoDto))]
[JsonSerializable(typeof(LoadScenarioResultDto))]
[JsonSerializable(typeof(SessionSetupPromptDto))]
[JsonSerializable(typeof(ScenarioSummaryDto))]
[JsonSerializable(typeof(ScenarioSummaryDto[]))]
[JsonSerializable(typeof(ScenarioCatalogResponseDto))]
[JsonSerializable(typeof(ScenarioJsonResultDto))]
[JsonSerializable(typeof(ScenarioExportResultDto))]
[JsonSerializable(typeof(List<ScenarioExportFlagDto>))]
// List<AccessibleFacilityDto>, FlightStripsConfigDto, CommandResultDto live
// in YaatStripsHubJsonContext.
[JsonSerializable(typeof(UnloadScenarioResultDto))]
[JsonSerializable(typeof(RewindResultDto))]
[JsonSerializable(typeof(TimelineInfoDto))]
[JsonSerializable(typeof(SessionServerLogDto))]
[JsonSerializable(typeof(GroundLayoutDto))]
[JsonSerializable(typeof(LayoutOverrideUploadResultDto))]
[JsonSerializable(typeof(FacilityVideoMapsDto))]
[JsonSerializable(typeof(ApproachReportDto))]
[JsonSerializable(typeof(SessionReportDto))]
[JsonSerializable(typeof(List<CrcLobbyClientDto>))]
[JsonSerializable(typeof(List<RpoLobbyClientDto>))]
[JsonSerializable(typeof(List<CrcRoomMemberDto>))]
[JsonSerializable(typeof(List<OnlineControllerDto>))]
// --- Method argument types beyond primitives. ---
[JsonSerializable(typeof(FlightPlanAmendmentDto))]
// --- Nested types that appear inside lists / arrays of registered types
//     and are also occasionally referenced bare (defensive). ---
// StripItemDto, StripBayConfigDto, StripBayContentsDto, AccessibleFacilityDto
// are registered in YaatStripsHubJsonContext (Yaat.Client.Strips).
[JsonSerializable(typeof(RoomMemberDto))]
[JsonSerializable(typeof(CrcLobbyClientDto))]
[JsonSerializable(typeof(RpoLobbyClientDto))]
[JsonSerializable(typeof(CrcRoomMemberDto))]
[JsonSerializable(typeof(OnlineControllerDto))]
[JsonSerializable(typeof(WindLayerDto))]
[JsonSerializable(typeof(Yaat.Sim.Scenarios.ScenarioGeneratorConfig))]
[JsonSerializable(typeof(List<Yaat.Sim.Scenarios.ScenarioGeneratorConfig>))]
[JsonSerializable(typeof(Yaat.Sim.Scenarios.VfrArrivalGeneratorConfig))]
[JsonSerializable(typeof(List<Yaat.Sim.Scenarios.VfrArrivalGeneratorConfig>))]
[JsonSerializable(typeof(Yaat.Sim.Scenarios.OverflightGeneratorConfig))]
[JsonSerializable(typeof(List<Yaat.Sim.Scenarios.OverflightGeneratorConfig>))]
[JsonSerializable(typeof(Yaat.Sim.Scenarios.GeneratorsPayload))]
[JsonSerializable(typeof(Yaat.Sim.Scenarios.AutoTrackConditions))]
[JsonSerializable(typeof(ScenarioPositionDto))]
[JsonSerializable(typeof(List<ScenarioPositionDto>))]
[JsonSerializable(typeof(GroundNodeDto))]
[JsonSerializable(typeof(GroundEdgeDto))]
[JsonSerializable(typeof(GroundArcDto))]
[JsonSerializable(typeof(GroundRunwayDto))]
[JsonSerializable(typeof(GroundAdwMarkDto))]
[JsonSerializable(typeof(VideoMapInfoDto))]
[JsonSerializable(typeof(StarsAreaDto))]
[JsonSerializable(typeof(MapGroupDto))]
[JsonSerializable(typeof(Yaat.Sim.Data.Vnas.EramGeoMapConfig))]
[JsonSerializable(typeof(Yaat.Sim.Data.Vnas.EramGeoMapFilterConfig))]
[JsonSerializable(typeof(AssignableMemberDto))]
[JsonSerializable(typeof(ApproachScoreDto))]
[JsonSerializable(typeof(RunwayStatsDto))]
[JsonSerializable(typeof(SoloTrainingScoreBucketDto))]
[JsonSerializable(typeof(SoloTrainingEventDto))]
[JsonSerializable(typeof(ClientRequirementsDto))]
internal partial class YaatHubJsonContext : JsonSerializerContext;
