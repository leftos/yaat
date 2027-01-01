using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using Xunit;
using Yaat.Client.Services;
using Yaat.Sim.Phases.Tower;

namespace Yaat.Client.Tests;

// Guards the SignalR JSON wire contract for the Core source-gen context.
//
// ServerConnection wraps every /hubs/training InvokeAsync<T> in a public
// Task<T> method, so its return types ARE the set the JsonHubProtocol must
// deserialize. Under the WASM publish System.Text.Json reflection metadata is
// off, so a return type without a [JsonSerializable] registration throws
// JsonSerializerIsReflectionDisabled at first use — invisible on the desktop
// client, which falls through to reflection. This fails the build instead.
//
// Scope: InvokeAsync<T> return types owned by the Yaat.Client.Core assembly,
// checked against YaatHubJsonContext. Strips/Tdls-defined return types
// (CommandResultDto, AccessibleFacilityDto, FlightStripsConfigDto,
// TdlsConfigDto) are registered in their own contexts and excluded here.
// Broadcast (.On<T>) and argument payloads share the same contexts but aren't
// reflectable from the method surface, so they aren't covered.
public class HubJsonContractTests
{
    private static readonly Assembly CoreAssembly = typeof(YaatHubJsonContext).Assembly;

    public static TheoryData<string, Type> CoreInvokeReturnTypes()
    {
        var rows = new TheoryData<string, Type>();
        var seen = new HashSet<Type>();

        foreach (MethodInfo method in typeof(ServerConnection).GetMethods(BindingFlags.Public | BindingFlags.Instance))
        {
            if (method.IsSpecialName)
            {
                continue;
            }

            Type returnType = method.ReturnType;
            if (!returnType.IsGenericType || returnType.GetGenericTypeDefinition() != typeof(Task<>))
            {
                continue;
            }

            Type payload = returnType.GetGenericArguments()[0];
            if (!IsOwnedByCore(payload) || !seen.Add(payload))
            {
                continue;
            }

            rows.Add(method.Name, payload);
        }

        return rows;
    }

    [Theory]
    [MemberData(nameof(CoreInvokeReturnTypes))]
    public void EveryCoreInvokeReturnType_HasSourceGenMetadata(string methodName, Type payloadType)
    {
        JsonTypeInfo? info = YaatHubJsonContext.Default.GetTypeInfo(payloadType);

        Assert.True(
            info is not null,
            $"ServerConnection.{methodName} returns Task<{FriendlyName(payloadType)}> via InvokeAsync, but {FriendlyName(payloadType)} "
                + "has no [JsonSerializable] registration in YaatHubJsonContext. It will throw JsonSerializerIsReflectionDisabled in "
                + $"the WASM client. Add [JsonSerializable(typeof({FriendlyName(payloadType)}))] to YaatHubJsonContext."
        );
    }

    // The ScenarioLoadProgress event payload is a broadcast (.On<T>), not a method return type, so the theory above does not
    // see it; these pin its registration and the server's wire shape.
    [Fact]
    public void ScenarioLoadProgressDto_ResolvesThroughYaatHubJsonContext() =>
        Assert.NotNull(YaatHubJsonContext.Default.GetTypeInfo(typeof(ScenarioLoadProgressDto)));

    [Fact]
    public void LoadStepDto_ResolvesThroughYaatHubJsonContext() => Assert.NotNull(YaatHubJsonContext.Default.GetTypeInfo(typeof(LoadStepDto)));

    // The TimersChanged / ConflictAlertsChanged broadcast envelopes are Core-owned .On<T> payloads (not method return types,
    // so the theory above does not see them) and are not reachable from any registered type — RoomStateDto carries the inner
    // List<TimerDto> / List<ConflictAlertDto>, not the envelopes. Without their own registration the WASM client throws
    // JsonSerializerIsReflectionDisabled on the first timer or conflict-alert push. Their sibling AtpaResultsChangedDto is
    // registered; these pin the same guarantee for them.
    [Fact]
    public void TimersChangedDto_ResolvesThroughYaatHubJsonContext() =>
        Assert.NotNull(YaatHubJsonContext.Default.GetTypeInfo(typeof(TimersChangedDto)));

    [Fact]
    public void ConflictAlertsChangedDto_ResolvesThroughYaatHubJsonContext() =>
        Assert.NotNull(YaatHubJsonContext.Default.GetTypeInfo(typeof(ConflictAlertsChangedDto)));

    // The CRR group push and its element type, read through the source-gen context with the server's wire names.
    [Fact]
    public void EramCrrGroupsChangedDto_ReadsTheServersWireNamesThroughYaatHubJsonContext()
    {
        Assert.NotNull(YaatHubJsonContext.Default.GetTypeInfo(typeof(EramCrrGroupHubDto)));
        const string json = "{\"groups\":[{\"label\":\"BOSOX\",\"color\":\"Coral\",\"latitude\":37.7,\"longitude\":-122.2}]}";

        var dto = (EramCrrGroupsChangedDto?)
            JsonSerializer.Deserialize(json, YaatHubJsonContext.Default.GetTypeInfo(typeof(EramCrrGroupsChangedDto))!);

        Assert.NotNull(dto);
        Assert.Equal(new EramCrrGroupHubDto("BOSOX", "Coral", 37.7, -122.2), Assert.Single(dto.Groups));
    }

    // The coordination list push and its element types, read through the source-gen context with the server's wire names.
    [Fact]
    public void CoordinationListsChangedDto_ReadsTheServersWireNamesThroughYaatHubJsonContext()
    {
        Assert.NotNull(YaatHubJsonContext.Default.GetTypeInfo(typeof(CoordinationListHubDto)));
        Assert.NotNull(YaatHubJsonContext.Default.GetTypeInfo(typeof(CoordinationItemHubDto)));
        const string json = """
            {
              "lists": [
                {
                  "listId": "POAK",
                  "title": "OAK DEP",
                  "autoAcknowledge": true,
                  "senderTcps": [
                    "3O"
                  ],
                  "receiverTcps": [
                    "4U"
                  ],
                  "items": [
                    {
                      "id": "POAK-1",
                      "callsign": "SWA1234",
                      "status": "Acknowledged",
                      "lineNumber": 7,
                      "aircraftType": "B738",
                      "beacon": "0425",
                      "category": "F",
                      "exitFix": "SJC",
                      "message": "RWY 30",
                      "originTcp": "3O",
                      "expireElapsedSeconds": 123.5
                    }
                  ]
                }
              ]
            }
            """;

        var dto = (CoordinationListsChangedDto?)
            JsonSerializer.Deserialize(json, YaatHubJsonContext.Default.GetTypeInfo(typeof(CoordinationListsChangedDto))!);

        Assert.NotNull(dto);
        CoordinationListHubDto list = Assert.Single(dto.Lists);
        Assert.Equal("POAK", list.ListId);
        Assert.Equal("OAK DEP", list.Title);
        Assert.True(list.AutoAcknowledge);
        Assert.Equal(["3O"], list.SenderTcps);
        Assert.Equal(["4U"], list.ReceiverTcps);
        Assert.Equal(
            new CoordinationItemHubDto("POAK-1", "SWA1234", "Acknowledged", 7, "B738", "0425", "F", "SJC", "RWY 30", "3O", 123.5),
            Assert.Single(list.Items)
        );
    }

    // An older server sends a conflict pair with only its id and callsigns: the pair reads as an unsuppressed, unacknowledged
    // STARS pair shown to no ERAM facility.
    [Fact]
    public void ConflictAlertsChangedDto_ReadsAPairWithoutTheNewFieldsAsStars()
    {
        const string json = "{\"conflicts\":[{\"id\":\"CA_AAL1_UAL2\",\"callsignA\":\"AAL1\",\"callsignB\":\"UAL2\"}]}";

        var dto = (ConflictAlertsChangedDto?)
            JsonSerializer.Deserialize(json, YaatHubJsonContext.Default.GetTypeInfo(typeof(ConflictAlertsChangedDto))!);

        Assert.NotNull(dto);
        ConflictAlertDto pair = Assert.Single(dto.Conflicts);
        Assert.Equal(("CA_AAL1_UAL2", "AAL1", "UAL2"), (pair.Id, pair.CallsignA, pair.CallsignB));
        Assert.Equal(ConflictAlertKind.Stars, pair.Kind);
        Assert.False(pair.Suppressed);
        Assert.False(pair.Acknowledged);
        Assert.Null(pair.IntruderCallsign);
        Assert.Empty(pair.ShownFacilities);
        Assert.Empty(pair.HiddenSectors);
    }

    // An ERAM pair's hidden sectors, per owner facility, read through the source-gen context.
    [Fact]
    public void ConflictAlertsChangedDto_ReadsAnEramPairsHiddenSectors()
    {
        const string json =
            "{\"conflicts\":[{\"id\":\"ESTCA_AAL1_UAL2\",\"callsignA\":\"AAL1\",\"callsignB\":\"UAL2\",\"kind\":1,"
            + "\"ownerFacilityA\":\"ZOA\",\"shownFacilities\":[\"ZOA\"],\"hiddenSectors\":{\"ZOA\":[\"44\",\"46\"]}}]}";

        var dto = (ConflictAlertsChangedDto?)
            JsonSerializer.Deserialize(json, YaatHubJsonContext.Default.GetTypeInfo(typeof(ConflictAlertsChangedDto))!);

        Assert.NotNull(dto);
        ConflictAlertDto pair = Assert.Single(dto.Conflicts);
        Assert.Equal(["44", "46"], Assert.Single(pair.HiddenSectors, kv => kv.Key == "ZOA").Value);
    }

    // An aircraft update's nav-route fixes carry restriction tokens (text and latency per token, one list per label line)
    // through the source-gen context and back; a fix from an older server, with lines only, reads with no tokens.
    [Fact]
    public void AircraftDto_NavRouteRestrictionTokens_RoundTripThroughYaatHubJsonContext()
    {
        const string json =
            """{"Callsign":"UAL1","NavigationRoute":["""
            + """{"Name":"SKUNK","Lat":37.9,"Lon":-122.4,"RestrictionLines":["≥8000  210"],"""
            + """ "RestrictionTokens":[[{"Text":"≥8000","Latent":true},{"Text":"210","Latent":false}]]},"""
            + """{"Name":"DOCKR","Lat":37.84,"Lon":-122.3,"RestrictionLines":["11000"]}]}""";

        AircraftDto first = Assert.IsType<AircraftDto>(JsonSerializer.Deserialize(json, YaatHubJsonContext.Default.AircraftDto));
        string written = JsonSerializer.Serialize(first, YaatHubJsonContext.Default.AircraftDto);
        AircraftDto again = Assert.IsType<AircraftDto>(JsonSerializer.Deserialize(written, YaatHubJsonContext.Default.AircraftDto));

        List<Yaat.Sim.NavRouteFixDto> route = Assert.IsType<List<Yaat.Sim.NavRouteFixDto>>(again.NavigationRoute);
        List<List<Yaat.Sim.NavRouteRestrictionToken>> tokens = Assert.IsType<List<List<Yaat.Sim.NavRouteRestrictionToken>>>(
            route[0].RestrictionTokens
        );
        Assert.Equal(
            [new Yaat.Sim.NavRouteRestrictionToken("≥8000", true), new Yaat.Sim.NavRouteRestrictionToken("210", false)],
            Assert.Single(tokens)
        );
        Assert.Null(route[1].RestrictionTokens);
        Assert.Equal(["11000"], route[1].RestrictionLines);
    }

    // A nav-route shape crosses as its integer kind: a queued hold (4) and an orbit circle (5) round-trip through the
    // source-gen context, and a kind this client does not know (99, from a newer server) reads without throwing.
    [Fact]
    public void NavRouteShapeDto_NewAndUnknownKinds_RoundTripThroughYaatHubJsonContext()
    {
        const string json =
            """[{"Kind":4,"Points":[[37.6,-121.9],[37.61,-121.9]],"Labels":null,"LabelLat":null,"LabelLon":null},"""
            + """{"Kind":5,"Points":[[37.75,-122.1]],"Labels":null,"LabelLat":null,"LabelLon":null},"""
            + """{"Kind":6,"Points":[[37.0,-122.0]],"Labels":null,"LabelLat":null,"LabelLon":null},"""
            + """{"Kind":7,"Points":[[37.0,-122.0]],"Labels":null,"LabelLat":null,"LabelLon":null},"""
            + """{"Kind":8,"Points":[[37.0,-122.0]],"Labels":null,"LabelLat":null,"LabelLon":null},"""
            + """{"Kind":9,"Points":[[37.0,-122.0]],"Labels":null,"LabelLat":null,"LabelLon":null},"""
            + """{"Kind":10,"Points":[[37.0,-122.0]],"Labels":null,"LabelLat":null,"LabelLon":null},"""
            + """{"Kind":11,"Points":[[37.0,-122.0]],"Labels":null,"LabelLat":null,"LabelLon":null},"""
            + """{"Kind":99,"Points":[[37.0,-122.0]],"Labels":null,"LabelLat":null,"LabelLon":null}]""";

        List<Yaat.Sim.NavRouteShapeDto> first = Assert.IsType<List<Yaat.Sim.NavRouteShapeDto>>(
            JsonSerializer.Deserialize(json, YaatHubJsonContext.Default.ListNavRouteShapeDto)
        );
        string written = JsonSerializer.Serialize(first, YaatHubJsonContext.Default.ListNavRouteShapeDto);
        List<Yaat.Sim.NavRouteShapeDto> again = Assert.IsType<List<Yaat.Sim.NavRouteShapeDto>>(
            JsonSerializer.Deserialize(written, YaatHubJsonContext.Default.ListNavRouteShapeDto)
        );

        Assert.Equal(
            [
                Yaat.Sim.NavRouteShapeKind.PendingHoldRacetrack,
                Yaat.Sim.NavRouteShapeKind.OrbitCircle,
                Yaat.Sim.NavRouteShapeKind.RouteEndCourse,
                Yaat.Sim.NavRouteShapeKind.HeadingVector,
                Yaat.Sim.NavRouteShapeKind.FinalApproachCourse,
                Yaat.Sim.NavRouteShapeKind.ExpectedFinalApproachCourse,
                Yaat.Sim.NavRouteShapeKind.PendingDepartHeading,
                Yaat.Sim.NavRouteShapeKind.PendingJoinRadial,
                (Yaat.Sim.NavRouteShapeKind)99,
            ],
            again.Select(s => s.Kind)
        );
        Assert.Equal([37.61, -121.9], again[0].Points[1]);
    }

    // The active-runways broadcast, the room-join field and the load result's session-setup prompt (both sections, the
    // assigned-runway counts included) and lowest worked level, in the server's wire shape.
    [Fact]
    public void ActiveRunwaysShapes_DeserializeIntoClientRecords()
    {
        const string changedJson = """{"ByAirport":{"OAK":["D28L","A28R"],"SFO":["28R"]}}""";
        const string resultJson =
            """{"Success":true,"Name":"OAK","ScenarioId":"s-1","Warnings":[],"AllAircraft":[],"Steps":[],"ActiveRunways":{},"""
            + """ "SessionSetup":{"ActiveRunways":{"Prefill":{"OAK":["D30"]},"""
            + """ "Assigned":{"OAK":{"Departures":2,"Arrivals":1,"GeneratorArrivalRunways":["28R","30"]}}},"""
            + """ "WorkedPositions":{"Own":"GND","Prefill":"GND","Choices":["GND","DEL"]}},"""
            + """ "StudentLowestWorkedLevel":"GND"}""";
        const string roomJson =
            """{"RoomId":"room-1","CreatorInitials":"CX","CreatorArtccId":"ZOA","Members":[],"AllAircraft":[],"""
            + """ "AircraftGenerators":[],"VfrArrivalGenerators":[],"OverflightGenerators":[],"Positions":[],"LoadingBy":null,"""
            + """ "ActiveRunways":{"OAK":["30"]}}""";

        ActiveRunwaysChangedDto? changed = JsonSerializer.Deserialize(changedJson, YaatHubJsonContext.Default.ActiveRunwaysChangedDto);
        LoadScenarioResultDto? result = JsonSerializer.Deserialize(resultJson, YaatHubJsonContext.Default.LoadScenarioResultDto);
        RoomStateDto? room = JsonSerializer.Deserialize(roomJson, YaatHubJsonContext.Default.RoomStateDto);

        Assert.NotNull(changed);
        Assert.Equal(["D28L", "A28R"], changed.ByAirport["OAK"]);
        Assert.Equal(["28R"], changed.ByAirport["SFO"]);
        Assert.NotNull(result);
        Assert.Empty(result.ActiveRunways);
        ActiveRunwaysSetupDto? runways = result.SessionSetup?.ActiveRunways;
        Assert.NotNull(runways);
        Assert.Equal(["D30"], runways.Prefill["OAK"]);
        RunwayUseCountsDto oak = runways.Assigned["OAK"];
        Assert.Equal((2, 1), (oak.Departures, oak.Arrivals));
        Assert.Equal(["28R", "30"], oak.GeneratorArrivalRunways);
        WorkedPositionsSetupDto? positions = result.SessionSetup?.WorkedPositions;
        Assert.NotNull(positions);
        Assert.Equal(("GND", "GND"), (positions.Own, positions.Prefill));
        Assert.Equal(["GND", "DEL"], positions.Choices);
        Assert.Equal("GND", result.StudentLowestWorkedLevel);
        Assert.NotNull(room);
        Assert.Equal(["30"], room.ActiveRunways["OAK"]);
    }

    // The lowest worked level rides every session-settings carrier: the settings broadcast, the room join and the
    // scenario-loaded broadcast, and back out through the source-gen context unchanged.
    [Fact]
    public void SessionSettings_StudentLowestWorkedLevel_RoundTrips()
    {
        const string settingsJson =
            """{"AutoDeleteOverride":null,"EffectiveAutoDeleteMode":null,"DepartureAutoDeleteDistanceNm":null,"AutoAcceptDelaySeconds":-1,"""
            + """ "AutoClearedToLand":false,"AutoCrossRunwayMode":0,"AutoPullUpToParallel":false,"AutoGoArounds":6,"""
            + """ "AutoRejectTakeoffOnOccupiedRunway":false,"AutoArrivalSpacingOnOccupiedRunway":false,"ValidateDctFixes":true,"""
            + """ "SoloTrainingMode":true,"SoloParkingInitialCallupRatePercent":100,"SoloArrivalGeneratorRatePercent":100,"""
            + """ "SoloGoAroundProbabilityPercent":0,"HasSoloParkingInitialCallupSource":false,"HasSoloArrivalGeneratorSource":false,"""
            + """ "RpoShowPilotSpeech":false,"StudentLowestWorkedLevel":"DEL","PilotsSayWhenToDescend":false}""";
        const string roomJson =
            """{"RoomId":"room-1","CreatorInitials":"CX","CreatorArtccId":"ZOA","Members":[],"AllAircraft":[],"""
            + """ "AircraftGenerators":[],"VfrArrivalGenerators":[],"OverflightGenerators":[],"Positions":[],"LoadingBy":null,"""
            + """ "ActiveRunways":{},"StudentLowestWorkedLevel":"TWR"}""";
        const string loadedJson =
            """{"ScenarioId":"s-1","ScenarioName":"OAK","PrimaryAirportId":"OAK","IsPaused":true,"SimRate":1,"AllAircraft":[],"""
            + """ "ActiveRunways":{},"StudentLowestWorkedLevel":"GND"}""";

        SessionSettingsDto? settings = JsonSerializer.Deserialize(settingsJson, YaatHubJsonContext.Default.SessionSettingsDto);
        RoomStateDto? room = JsonSerializer.Deserialize(roomJson, YaatHubJsonContext.Default.RoomStateDto);
        ScenarioLoadedDto? loaded = JsonSerializer.Deserialize(loadedJson, YaatHubJsonContext.Default.ScenarioLoadedDto);

        Assert.NotNull(settings);
        Assert.Equal("DEL", settings.StudentLowestWorkedLevel);
        SessionSettingsDto? again = JsonSerializer.Deserialize(
            JsonSerializer.Serialize(settings, YaatHubJsonContext.Default.SessionSettingsDto),
            YaatHubJsonContext.Default.SessionSettingsDto
        );
        Assert.Equal(settings, again);
        Assert.Equal("TWR", room?.StudentLowestWorkedLevel);
        Assert.Equal("GND", loaded?.StudentLowestWorkedLevel);
    }

    // The "Automatic go-arounds" setting rides every session-settings carrier as the reasons' number, the way AutoCrossRunwayMode
    // does, between AutoPullUpToParallel and RunScenarioStripMoves; a room join or a scenario-loaded broadcast from a server that
    // does not send it reads as every reason, the setting's default.
    [Fact]
    public void SessionSettings_AutoGoArounds_RidesAsTheReasonsNumber_AndDefaultsToEveryReasonWhenAbsent()
    {
        const string settingsJson =
            """{"AutoDeleteOverride":null,"EffectiveAutoDeleteMode":null,"DepartureAutoDeleteDistanceNm":null,"AutoAcceptDelaySeconds":-1,"""
            + """ "AutoClearedToLand":false,"AutoCrossRunwayMode":0,"AutoPullUpToParallel":false,"AutoGoArounds":5,"""
            + """ "RunScenarioStripMoves":true,"AutoRejectTakeoffOnOccupiedRunway":false,"AutoArrivalSpacingOnOccupiedRunway":false,"""
            + """ "ValidateDctFixes":true,"SoloTrainingMode":false,"SoloParkingInitialCallupRatePercent":100,"""
            + """ "SoloArrivalGeneratorRatePercent":100,"SoloGoAroundProbabilityPercent":0,"HasSoloParkingInitialCallupSource":false,"""
            + """ "HasSoloArrivalGeneratorSource":false,"RpoShowPilotSpeech":false,"PilotsSayWhenToDescend":false}""";
        const string roomJson =
            """{"RoomId":"room-1","CreatorInitials":"CX","CreatorArtccId":"ZOA","Members":[],"AllAircraft":[],"""
            + """ "AircraftGenerators":[],"VfrArrivalGenerators":[],"OverflightGenerators":[],"Positions":[],"LoadingBy":null,"""
            + """ "ActiveRunways":{}}""";
        const string loadedJson =
            """{"ScenarioId":"s-1","ScenarioName":"OAK","PrimaryAirportId":"OAK","IsPaused":true,"SimRate":1,"AllAircraft":[],"""
            + """ "ActiveRunways":{}}""";

        SessionSettingsDto? settings = JsonSerializer.Deserialize(settingsJson, YaatHubJsonContext.Default.SessionSettingsDto);
        RoomStateDto? room = JsonSerializer.Deserialize(roomJson, YaatHubJsonContext.Default.RoomStateDto);
        ScenarioLoadedDto? loaded = JsonSerializer.Deserialize(loadedJson, YaatHubJsonContext.Default.ScenarioLoadedDto);

        Assert.NotNull(settings);
        Assert.Equal(AutoGoAroundReasons.RunwayOccupied | AutoGoAroundReasons.ApproachQuality, settings.AutoGoArounds);
        Assert.Contains(
            "\"AutoPullUpToParallel\":false,\"AutoGoArounds\":5,\"RunScenarioStripMoves\":true",
            JsonSerializer.Serialize(settings, YaatHubJsonContext.Default.SessionSettingsDto)
        );
        Assert.Equal(AutoGoAroundReasonsExtensions.All, room?.AutoGoArounds);
        Assert.Equal(AutoGoAroundReasonsExtensions.All, loaded?.AutoGoArounds);
    }

    // The "Run scenario strip moves" setting rides the settings broadcast as sent; a room join or a scenario-loaded broadcast
    // from a server that does not send it reads as on, the setting's default.
    [Fact]
    public void SessionSettings_RunScenarioStripMoves_RoundTrips_AndDefaultsOnWhenAbsent()
    {
        const string settingsJson =
            """{"AutoDeleteOverride":null,"EffectiveAutoDeleteMode":null,"DepartureAutoDeleteDistanceNm":null,"AutoAcceptDelaySeconds":-1,"""
            + """ "AutoClearedToLand":false,"AutoCrossRunwayMode":0,"AutoPullUpToParallel":false,"AutoGoArounds":6,"""
            + """ "RunScenarioStripMoves":false,"AutoRejectTakeoffOnOccupiedRunway":false,"AutoArrivalSpacingOnOccupiedRunway":false,"""
            + """ "ValidateDctFixes":true,"SoloTrainingMode":false,"SoloParkingInitialCallupRatePercent":100,"""
            + """ "SoloArrivalGeneratorRatePercent":100,"SoloGoAroundProbabilityPercent":0,"HasSoloParkingInitialCallupSource":false,"""
            + """ "HasSoloArrivalGeneratorSource":false,"RpoShowPilotSpeech":false,"PilotsSayWhenToDescend":false}""";
        const string roomJson =
            """{"RoomId":"room-1","CreatorInitials":"CX","CreatorArtccId":"ZOA","Members":[],"AllAircraft":[],"""
            + """ "AircraftGenerators":[],"VfrArrivalGenerators":[],"OverflightGenerators":[],"Positions":[],"LoadingBy":null,"""
            + """ "ActiveRunways":{}}""";
        const string loadedJson =
            """{"ScenarioId":"s-1","ScenarioName":"OAK","PrimaryAirportId":"OAK","IsPaused":true,"SimRate":1,"AllAircraft":[],"""
            + """ "ActiveRunways":{}}""";

        SessionSettingsDto? settings = JsonSerializer.Deserialize(settingsJson, YaatHubJsonContext.Default.SessionSettingsDto);
        RoomStateDto? room = JsonSerializer.Deserialize(roomJson, YaatHubJsonContext.Default.RoomStateDto);
        ScenarioLoadedDto? loaded = JsonSerializer.Deserialize(loadedJson, YaatHubJsonContext.Default.ScenarioLoadedDto);

        Assert.NotNull(settings);
        Assert.False(settings.RunScenarioStripMoves);
        Assert.Contains("\"RunScenarioStripMoves\":false", JsonSerializer.Serialize(settings, YaatHubJsonContext.Default.SessionSettingsDto));
        Assert.True(room?.RunScenarioStripMoves);
        Assert.True(loaded?.RunScenarioStripMoves);
    }

    // "Pilots say when they need to start down" rides the settings broadcast as sent; any carrier from a server that does not
    // send it reads as off, the setting's default.
    [Fact]
    public void SessionSettings_PilotsSayWhenToDescend_RoundTrips_AndDefaultsOffWhenAbsent()
    {
        const string withoutIt =
            """{"AutoDeleteOverride":null,"EffectiveAutoDeleteMode":null,"DepartureAutoDeleteDistanceNm":null,"AutoAcceptDelaySeconds":-1,"""
            + """ "AutoClearedToLand":false,"AutoCrossRunwayMode":0,"AutoPullUpToParallel":false,"AutoGoArounds":6,"""
            + """ "RunScenarioStripMoves":false,"AutoRejectTakeoffOnOccupiedRunway":false,"AutoArrivalSpacingOnOccupiedRunway":false,"""
            + """ "ValidateDctFixes":true,"SoloTrainingMode":false,"SoloParkingInitialCallupRatePercent":100,"""
            + """ "SoloArrivalGeneratorRatePercent":100,"SoloGoAroundProbabilityPercent":0,"HasSoloParkingInitialCallupSource":false,"""
            + """ "HasSoloArrivalGeneratorSource":false,"RpoShowPilotSpeech":false""";
        const string resultJson =
            """{"Success":true,"Name":"OAK","ScenarioId":"s-1","AircraftCount":0,"DelayedCount":0,"IsPaused":true,"SimRate":1,"""
            + """ "PrimaryAirportId":"OAK","Warnings":[],"AllAircraft":[],"ActiveRunways":{}}""";
        const string roomJson =
            """{"RoomId":"room-1","CreatorInitials":"CX","CreatorArtccId":"ZOA","Members":[],"AllAircraft":[],"""
            + """ "AircraftGenerators":[],"VfrArrivalGenerators":[],"OverflightGenerators":[],"Positions":[],"LoadingBy":null,"""
            + """ "ActiveRunways":{}}""";
        const string loadedJson =
            """{"ScenarioId":"s-1","ScenarioName":"OAK","PrimaryAirportId":"OAK","IsPaused":true,"SimRate":1,"AllAircraft":[],"""
            + """ "ActiveRunways":{}}""";
        YaatHubJsonContext context = YaatHubJsonContext.Default;

        SessionSettingsDto? sent = JsonSerializer.Deserialize(withoutIt + ""","PilotsSayWhenToDescend":true}""", context.SessionSettingsDto);

        Assert.NotNull(sent);
        Assert.True(sent.PilotsSayWhenToDescend);
        Assert.EndsWith("\"PilotsSayWhenToDescend\":true}", JsonSerializer.Serialize(sent, context.SessionSettingsDto), StringComparison.Ordinal);
        Assert.False(JsonSerializer.Deserialize(withoutIt + "}", context.SessionSettingsDto)?.PilotsSayWhenToDescend);
        Assert.False(JsonSerializer.Deserialize(resultJson, context.LoadScenarioResultDto)?.PilotsSayWhenToDescend);
        Assert.False(JsonSerializer.Deserialize(roomJson, context.RoomStateDto)?.PilotsSayWhenToDescend);
        Assert.False(JsonSerializer.Deserialize(loadedJson, context.ScenarioLoadedDto)?.PilotsSayWhenToDescend);
    }

    // The strips state broadcast in the server's camelCase wire shape (yaat-server's
    // FlightStripsStateDtoJsonTests.JsonHubPayload_CarriesTheAutoSortedRacks writes this payload): the YAAT-only
    // autoSortedRacks map must reach the client record.
    [Fact]
    public void FlightStripsStateShape_DeserializesTheAutoSortedRacks()
    {
        const string stateJson =
            """{"printerItems":[],"bayItems":[{"bayId":"bay1","itemIds":[[],[],[]]}],"newItemInPrinter":false,"""
            + """ "newItemInArrivalPrinter":false,"newItemInBayId":null,"itemMovedOrCreatedBySessionId":null,"""
            + """ "autoSortedRacks":{"bay1":[0,2]}}""";

        FlightStripsStateDto? state = JsonSerializer.Deserialize(stateJson, YaatStripsHubJsonContext.Default.FlightStripsStateDto);

        Assert.NotNull(state);
        Assert.Equal(3, Assert.Single(state.BayItems).ItemIds.Length);
        Assert.Equal([0, 2], state.AutoSortedRacks["bay1"]);
    }

    // A strip's pen ink crosses the strips hub as base64: the client reads a StripItemDto's annotations from it (null
    // when the strip has none) and writes SendStripInk's byte[] stroke argument as a base64 string.
    [Fact]
    public void StripsContext_ReadsBase64Annotations_AndWritesTheInkArgumentAsBase64()
    {
        byte[] ink = [0x63, 0x64, 0x00, 0xFF, 0x10];
        string base64 = Convert.ToBase64String(ink);
        string inkedJson =
            """{"id":"STRIP_AAL100","aircraftId":"AAL100","isDisconnected":false,"type":0,"isOffset":false,"fieldValues":["AAL100"],"""
            + $$""" "facilityId":"OAK","bayId":"bay1","annotations":"{{base64}}"}""";
        const string cleanJson =
            """{"id":"STRIP_AAL100","aircraftId":"AAL100","isDisconnected":false,"type":0,"isOffset":false,"fieldValues":["AAL100"],"""
            + """ "facilityId":"OAK","bayId":"bay1","annotations":null}""";

        StripItemDto? inked = JsonSerializer.Deserialize(inkedJson, YaatStripsHubJsonContext.Default.StripItemDto);
        StripItemDto? clean = JsonSerializer.Deserialize(cleanJson, YaatStripsHubJsonContext.Default.StripItemDto);

        Assert.Equal(ink, inked?.Annotations);
        Assert.NotNull(clean);
        Assert.Null(clean.Annotations);
        Assert.Equal($"\"{base64}\"", JsonSerializer.Serialize(ink, YaatStripsHubJsonContext.Default.ByteArray));
    }

    // The scenario-loaded broadcast, the rewind and recording-load result and the restart broadcast each carry the room's
    // active runways, in the server's wire shape.
    [Fact]
    public void ActiveRunwaysCarriers_DeserializeIntoClientRecords()
    {
        const string loadedJson =
            """{"ScenarioId":"s-1","ScenarioName":"OAK","PrimaryAirportId":"OAK","IsPaused":true,"SimRate":1,"AllAircraft":[],"""
            + """ "ActiveRunways":{"OAK":["D28L","A28R"]}}""";
        const string rewindJson = """{"Success":true,"Error":null,"ActiveRunways":{"OAK":["30"]},"ToweredAirports":["OAK"],"Aircraft":[]}""";
        const string restartedJson = """{"Aircraft":[],"ActiveRunways":{"SFO":["28R"],"OAK":[]}}""";

        ScenarioLoadedDto? loaded = JsonSerializer.Deserialize(loadedJson, YaatHubJsonContext.Default.ScenarioLoadedDto);
        RewindResultDto? rewind = JsonSerializer.Deserialize(rewindJson, YaatHubJsonContext.Default.RewindResultDto);
        ScenarioRestartedDto? restarted = JsonSerializer.Deserialize(restartedJson, YaatHubJsonContext.Default.ScenarioRestartedDto);

        Assert.NotNull(loaded);
        Assert.Equal(["D28L", "A28R"], loaded.ActiveRunways["OAK"]);
        Assert.NotNull(rewind);
        Assert.Equal(["OAK"], rewind.ToweredAirports);
        Assert.Equal(["30"], rewind.ActiveRunways["OAK"]);
        Assert.NotNull(restarted);
        Assert.Empty(restarted.Aircraft);
        Assert.Equal(["28R"], restarted.ActiveRunways["SFO"]);
        Assert.Empty(restarted.ActiveRunways["OAK"]);
    }

    // The five records that set the client's session clock carry the scenario's session start as a UTC instant; a
    // payload without one (no scenario) binds null.
    [Fact]
    public void SessionStartUtc_DeserializesIntoAllFiveCarriers_AsUtc_AndNullWhenAbsent()
    {
        const string start = "\"SessionStartUtc\":\"2026-08-26T12:00:00Z\"";
        var expected = new DateTime(2026, 8, 26, 12, 0, 0, DateTimeKind.Utc);
        DateTime?[] withStart =
        [
            JsonSerializer.Deserialize("{" + start + "}", YaatHubJsonContext.Default.LoadScenarioResultDto)!.SessionStartUtc,
            JsonSerializer.Deserialize("{" + start + "}", YaatHubJsonContext.Default.ScenarioLoadedDto)!.SessionStartUtc,
            JsonSerializer.Deserialize("{" + start + "}", YaatHubJsonContext.Default.RoomStateDto)!.SessionStartUtc,
            JsonSerializer.Deserialize("{" + start + "}", YaatHubJsonContext.Default.RewindResultDto)!.SessionStartUtc,
            JsonSerializer.Deserialize("{" + start + "}", YaatHubJsonContext.Default.ScenarioRestartedDto)!.SessionStartUtc,
        ];
        DateTime?[] without =
        [
            JsonSerializer.Deserialize("{}", YaatHubJsonContext.Default.LoadScenarioResultDto)!.SessionStartUtc,
            JsonSerializer.Deserialize("{}", YaatHubJsonContext.Default.ScenarioLoadedDto)!.SessionStartUtc,
            JsonSerializer.Deserialize("{}", YaatHubJsonContext.Default.RoomStateDto)!.SessionStartUtc,
            JsonSerializer.Deserialize("{}", YaatHubJsonContext.Default.RewindResultDto)!.SessionStartUtc,
            JsonSerializer.Deserialize("{}", YaatHubJsonContext.Default.ScenarioRestartedDto)!.SessionStartUtc,
        ];

        Assert.All(withStart, s => Assert.Equal(expected, s));
        Assert.All(withStart, s => Assert.Equal(DateTimeKind.Utc, s!.Value.Kind));
        Assert.All(without, s => Assert.Null(s));
    }

    [Fact]
    public void ServerLoadShapes_DeserializeIntoClientRecords()
    {
        const string step =
            """{"Id":"layouts","Label":"Airport layouts","State":"warning","Detail":"1 of 2 airports","Problems":["""
            + """ "SQL: no ground map on vNAS. Aircraft at SQL cannot taxi or park."]}""";
        string progressJson = $$"""{"LoadId":"0a1b","Sequence":3,"ScenarioName":"OAK Ground 7","IsComplete":true,"Steps":[{{step}}]}""";
        string resultJson =
            $$"""{"Success":false,"Name":"OAK Ground 7","ScenarioId":"s-7","Warnings":["The load failed: boom."],"AllAircraft":[],"""
            + $$""" "Steps":[{{step}}]}""";
        const string roomJson =
            """{"RoomId":"room-1","CreatorInitials":"CX","CreatorArtccId":"ZOA","Members":[],"AllAircraft":[],"""
            + """ "AircraftGenerators":[],"VfrArrivalGenerators":[],"OverflightGenerators":[],"""
            + """ "Positions":[],"LoadingBy":"AB"}""";

        ScenarioLoadProgressDto? progress = JsonSerializer.Deserialize(progressJson, YaatHubJsonContext.Default.ScenarioLoadProgressDto);
        LoadScenarioResultDto? result = JsonSerializer.Deserialize(resultJson, YaatHubJsonContext.Default.LoadScenarioResultDto);
        RoomStateDto? room = JsonSerializer.Deserialize(roomJson, YaatHubJsonContext.Default.RoomStateDto);

        Assert.NotNull(progress);
        Assert.Equal(("0a1b", 3, "OAK Ground 7", true), (progress.LoadId, progress.Sequence, progress.ScenarioName, progress.IsComplete));
        LoadStepDto progressStep = Assert.Single(progress.Steps);
        Assert.Equal(
            ("layouts", "Airport layouts", "warning", "1 of 2 airports"),
            (progressStep.Id, progressStep.Label, progressStep.State, progressStep.Detail)
        );
        Assert.Equal("SQL: no ground map on vNAS. Aircraft at SQL cannot taxi or park.", Assert.Single(progressStep.Problems));
        Assert.NotNull(result);
        Assert.False(result.Success);
        Assert.Equal("warning", Assert.Single(result.Steps).State);
        Assert.NotNull(room);
        Assert.Equal("AB", room.LoadingBy);
    }

    // A return type belongs to the Core context when the payload's underlying
    // DTO is defined in Yaat.Client.Core. The element of List<T> / T[] is the
    // discriminator: List<AccessibleFacilityDto> resolves to a Strips type and
    // is skipped, while List<TrainingRoomInfoDto> resolves to a Core type.
    // Framework primitives (string, bool, byte[]) fall out the same way.
    private static bool IsOwnedByCore(Type type) => UnderlyingDtoType(type).Assembly == CoreAssembly;

    private static Type UnderlyingDtoType(Type type)
    {
        if (type.IsArray)
        {
            return type.GetElementType()!;
        }

        if (type.IsGenericType)
        {
            return type.GetGenericArguments()[^1];
        }

        return type;
    }

    private static string FriendlyName(Type type)
    {
        if (!type.IsGenericType)
        {
            return type.Name;
        }

        string baseName = type.Name[..type.Name.IndexOf('`', StringComparison.Ordinal)];
        string args = string.Join(", ", type.GetGenericArguments().Select(FriendlyName));
        return $"{baseName}<{args}>";
    }
}
