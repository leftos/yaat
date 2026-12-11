using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Xunit;
using Yaat.Sim.Asdex;
using Yaat.Sim.LiveTraffic;
using Yaat.Sim.Simulation;
using Yaat.Sim.Simulation.Snapshots;
using Yaat.Sim.Simulation.Strips;

namespace Yaat.Sim.Tests.Simulation;

/// <summary>
/// Guards the polymorphic action log a recording is written from and read back through. Every
/// <see cref="RecordedAction"/> subtype has to be registered as a <see cref="JsonDerivedTypeAttribute"/>
/// on the base record and has to survive a write/read cycle through
/// <see cref="RecordingJsonOptions.Default"/> — the options
/// <see cref="RecordingArchiveWriter.WriteActions"/> writes <c>actions.json.br</c> with. A subtype added
/// without a registration serializes without a discriminator and fails only when a recording is loaded;
/// these tests turn that into a compile-time-adjacent failure instead.
/// </summary>
public class RecordedActionSerializationTests
{
    private const string DiscriminatorProperty = "$type";

    [Fact]
    public void EverySubtypeIsRegisteredAsDerivedType()
    {
        IReadOnlyList<JsonDerivedTypeAttribute> registrations = DerivedTypeRegistrations();
        var registeredTypes = registrations.Select(r => r.DerivedType).ToHashSet();

        var unregistered = ConcreteSubtypes()
            .Where(t => !registeredTypes.Contains(t))
            .Select(t => t.Name)
            .OrderBy(n => n, StringComparer.Ordinal)
            .ToList();
        Assert.True(
            unregistered.Count == 0,
            $"RecordedAction subtypes missing a [JsonDerivedType] registration on RecordedAction: {string.Join(", ", unregistered)}. "
                + "An unregistered subtype serializes without a discriminator and breaks recording load."
        );

        var stale = registeredTypes.Where(t => !ConcreteSubtypes().Contains(t)).Select(t => t.Name).OrderBy(n => n, StringComparer.Ordinal).ToList();
        Assert.True(
            stale.Count == 0,
            $"[JsonDerivedType] registrations naming types that are not concrete RecordedAction subtypes: {string.Join(", ", stale)}."
        );

        var missingDiscriminator = registrations.Where(r => r.TypeDiscriminator is null).Select(r => r.DerivedType.Name).ToList();
        Assert.True(
            missingDiscriminator.Count == 0,
            $"[JsonDerivedType] registrations without an explicit discriminator: {string.Join(", ", missingDiscriminator)}."
        );

        var duplicates = registrations
            .GroupBy(r => r.TypeDiscriminator!.ToString(), StringComparer.Ordinal)
            .Where(g => g.Count() > 1)
            .Select(g => $"{g.Key} -> [{string.Join(", ", g.Select(r => r.DerivedType.Name))}]")
            .ToList();
        Assert.True(duplicates.Count == 0, $"Duplicate [JsonDerivedType] discriminators on RecordedAction: {string.Join("; ", duplicates)}.");
    }

    [Fact]
    public void EverySubtypeRoundTripsThroughTheActionLogSerializer()
    {
        Dictionary<Type, RecordedAction> samples = BuildSamples();

        var uncovered = ConcreteSubtypes().Where(t => !samples.ContainsKey(t)).Select(t => t.Name).OrderBy(n => n, StringComparer.Ordinal).ToList();
        Assert.True(
            uncovered.Count == 0,
            $"RecordedAction subtypes without a sample in BuildSamples(): {string.Join(", ", uncovered)}. "
                + "Add one so the round trip covers the new subtype."
        );

        var discriminators = DerivedTypeRegistrations().ToDictionary(r => r.DerivedType, r => r.TypeDiscriminator!.ToString()!);

        foreach ((Type? type, RecordedAction? sample) in samples)
        {
            Assert.Equal(type, sample.GetType());

            // Serialized as the base type, exactly as RecordingArchiveWriter.WriteActions does with its List<RecordedAction>,
            // so System.Text.Json emits the discriminator.
            string json = JsonSerializer.Serialize<RecordedAction>(sample, RecordingJsonOptions.Default);
            Assert.Contains($"\"{DiscriminatorProperty}\":\"{discriminators[type]}\"", json);

            RecordedAction? roundTripped = JsonSerializer.Deserialize<RecordedAction>(json, RecordingJsonOptions.Default);
            Assert.NotNull(roundTripped);
            Assert.Equal(type, roundTripped.GetType());
            Assert.Equal(sample.ElapsedSeconds, roundTripped.ElapsedSeconds);
        }
    }

    [Fact]
    public void RecordedEramEntry_WithoutSweptFields_LoadsWithNullSweptPosition()
    {
        // A recording written before ERAM entries carried the swept position has no Swept* properties at all.
        var current = new RecordedEramEntry(100.0, "AAL100", "COAST T100", "07", 37.5, -122.25, 270.0, 96.0, EramEntrySource.Crc);
        JsonObject json = JsonSerializer.SerializeToNode<RecordedAction>(current, RecordingJsonOptions.Default)!.AsObject();
        List<string> sweptProperties = [.. json.Select(p => p.Key).Where(k => k.StartsWith("swept", StringComparison.OrdinalIgnoreCase))];
        Assert.Equal(4, sweptProperties.Count);
        foreach (string property in sweptProperties)
        {
            json.Remove(property);
        }

        RecordedEramEntry old = Assert.IsType<RecordedEramEntry>(JsonSerializer.Deserialize<RecordedAction>(json, RecordingJsonOptions.Default));

        Assert.Equal(current with { SweptLat = null, SweptLon = null, SweptTrackDeg = null, SweptSimSeconds = null }, old);
    }

    /// <summary>
    /// The chosen flag is derived when a push applies, so a recorded push never carries it: a config holding it serializes
    /// without the member and reads back as not chosen.
    /// </summary>
    [Fact]
    public void RecordedAsdexSafetyLogicChange_LeavesTheChosenFlagOutOfTheRecording()
    {
        var change = new RecordedAsdexSafetyLogicChange(
            115.0,
            "SFO",
            new AsdexSafetyLogicConfig(
                [new AsdexRunwayConfig("28R", [new LatLon(37.6213, -122.3790), new LatLon(37.6188, -122.3581)], IsClosed: false)],
                "cfg-1",
                ["SFO_TWR"],
                RunwayConfigurationChosen: true,
                AsdexSafetyLogicConfig.NoSeconds,
                AsdexSafetyLogicConfig.NoSeconds
            )
        );

        JsonObject json = JsonSerializer.SerializeToNode<RecordedAction>(change, RecordingJsonOptions.Default)!.AsObject();
        JsonObject config = json.Single(p => p.Key.Equals("config", StringComparison.OrdinalIgnoreCase)).Value!.AsObject();
        Assert.DoesNotContain(config, p => p.Key.Equals("RunwayConfigurationChosen", StringComparison.OrdinalIgnoreCase));

        RecordedAsdexSafetyLogicChange reread = Assert.IsType<RecordedAsdexSafetyLogicChange>(
            JsonSerializer.Deserialize<RecordedAction>(json, RecordingJsonOptions.Default)
        );
        AsdexSafetyLogicConfig expected = change.Config with { RunwayConfigurationChosen = false };
        Assert.Equal(expected.RunwayConfigurationId, reread.Config.RunwayConfigurationId);
        Assert.Equal(expected.InhibitedArrivalAlertPositionIds, reread.Config.InhibitedArrivalAlertPositionIds);
        Assert.Equal(expected.Runways.Select(r => (r.Id, r.IsClosed)), reread.Config.Runways.Select(r => (r.Id, r.IsClosed)));
        Assert.Equal(expected.Runways.SelectMany(r => r.AreaPoints), reread.Config.Runways.SelectMany(r => r.AreaPoints));
        Assert.Equal(expected.RunwayConfigurationChosen, reread.Config.RunwayConfigurationChosen);
    }

    /// <summary>
    /// The inhibit starts and the superseded configuration ids are derived when a push applies, like the chosen flag, so a
    /// recorded push never carries them: a config holding both serializes without either member and reads back empty.
    /// </summary>
    [Fact]
    public void RecordedAsdexSafetyLogicChange_LeavesTheDerivedSecondsOutOfTheRecording()
    {
        var change = new RecordedAsdexSafetyLogicChange(
            115.0,
            "SFO",
            new AsdexSafetyLogicConfig(
                [new AsdexRunwayConfig("28R", [new LatLon(37.6213, -122.3790), new LatLon(37.6188, -122.3581)], IsClosed: false)],
                "cfg-1",
                ["SFO_TWR"],
                RunwayConfigurationChosen: false,
                AsdexSafetyLogicConfig.Seconds([KeyValuePair.Create("SFO_TWR", 100.0)]),
                AsdexSafetyLogicConfig.Seconds([KeyValuePair.Create("cfg-0", 110.0)])
            )
        );

        JsonObject json = JsonSerializer.SerializeToNode<RecordedAction>(change, RecordingJsonOptions.Default)!.AsObject();
        JsonObject config = json.Single(p => p.Key.Equals("config", StringComparison.OrdinalIgnoreCase)).Value!.AsObject();
        Assert.DoesNotContain(config, p => p.Key.Equals("InhibitStartSeconds", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(config, p => p.Key.Equals("SupersededConfigurationIds", StringComparison.OrdinalIgnoreCase));

        RecordedAsdexSafetyLogicChange reread = Assert.IsType<RecordedAsdexSafetyLogicChange>(
            JsonSerializer.Deserialize<RecordedAction>(json, RecordingJsonOptions.Default)
        );
        Assert.Equal(["SFO_TWR"], reread.Config.InhibitedArrivalAlertPositionIds);
        Assert.Empty(reread.Config.InhibitStartSeconds);
        Assert.Empty(reread.Config.SupersededConfigurationIds);
    }

    /// <summary>
    /// A command recorded before ERAM entries carried their source (and before the navaid-capability check) has neither
    /// member: it reads with no source and unchecked, every other field as written.
    /// </summary>
    [Fact]
    public void RecordedCommand_WithoutSource_ReadsWithNoSource()
    {
        const string Old = """
            {
              "$type":"Command","ElapsedSeconds":12.5,"Callsign":"AAL100","Command":"D SUNOL","Initials":"LA","ConnectionId":"conn-a1b2",
              "ReactionDelaySeconds":1.75,"SpawnJitterSeconds":4,"SpawnedAircraft":null,"IssuedAtUtc":"2026-05-01T17:42:13Z",
              "StripId":"SEP_3","Accepted":true,"IssuedByStudent":false
            }
            """;

        RecordedCommand read = Assert.IsType<RecordedCommand>(JsonSerializer.Deserialize<RecordedAction>(Old, RecordingJsonOptions.Default));

        var expected = new RecordedCommand(12.5, "AAL100", "D SUNOL", "LA", "conn-a1b2")
        {
            ReactionDelaySeconds = 1.75,
            SpawnJitterSeconds = 4,
            SpawnedAircraft = null,
            IssuedAtUtc = new DateTime(2026, 5, 1, 17, 42, 13, DateTimeKind.Utc),
            StripId = "SEP_3",
            Accepted = true,
            IssuedByStudent = false,
            Source = null,
            ChecksNavaidCapability = false,
        };
        Assert.Equal(expected, read);
        Assert.Equal(DateTimeKind.Utc, read.IssuedAtUtc!.Value.Kind);
        Assert.Null(read.Source);
    }

    /// <summary>
    /// A flight-plan amendment recorded before ERAM entries carried their source has no Source member: it reads with no
    /// source, the amendment and the strip id as written.
    /// </summary>
    [Fact]
    public void RecordedAmendFlightPlan_WithoutSource_ReadsWithNoSource()
    {
        const string Old = """
            {
              "$type":"AmendFlightPlan","ElapsedSeconds":24,"Callsign":"SWA22",
              "Amendment":{
                "ClearBeaconCode":false,"AircraftType":"B737","EquipmentSuffix":"L","Departure":"KOAK","Destination":"KSJC",
                "CruiseSpeed":280,"Altitude":null,"FlightRules":"IFR","Route":"OAK6 SUNOL","Remarks":"PDC RECEIVED",
                "Scratchpad1":"SJC","Scratchpad2":null,"BeaconCode":4321,"BeaconAssignedByFacilityId":"NCT",
                "BeaconAssignedBySectorId":"OAK","IcaoEquipmentCodes":null,"RequestedAltitude":null,
                "SpecialAircraftIndicator":null,"NumberOfAircraft":null
              },
              "StripId":"STRIP_7"
            }
            """;

        RecordedAmendFlightPlan read = Assert.IsType<RecordedAmendFlightPlan>(
            JsonSerializer.Deserialize<RecordedAction>(Old, RecordingJsonOptions.Default)
        );

        var expected = new RecordedAmendFlightPlan(
            24.0,
            "SWA22",
            new FlightPlanAmendment(
                ClearBeaconCode: false,
                AircraftType: "B737",
                EquipmentSuffix: "L",
                Departure: "KOAK",
                Destination: "KSJC",
                CruiseSpeed: 280,
                FlightRules: "IFR",
                Route: "OAK6 SUNOL",
                Remarks: "PDC RECEIVED",
                Scratchpad1: "SJC",
                BeaconCode: 4321,
                BeaconAssignedByFacilityId: "NCT",
                BeaconAssignedBySectorId: "OAK"
            ),
            "STRIP_7",
            Source: null
        );
        Assert.Equal(expected, read);
        Assert.Null(read.Source);
    }

    private static IReadOnlyList<JsonDerivedTypeAttribute> DerivedTypeRegistrations() =>
        [.. typeof(RecordedAction).GetCustomAttributes<JsonDerivedTypeAttribute>(inherit: false)];

    private static IReadOnlyList<Type> ConcreteSubtypes() =>
        [
            .. typeof(RecordedAction)
                .Assembly.GetTypes()
                .Where(t => !t.IsAbstract && t.IsAssignableTo(typeof(RecordedAction)))
                .OrderBy(t => t.Name, StringComparer.Ordinal),
        ];

    /// <summary>
    /// One realistic sample per concrete subtype. Hand-written rather than reflected so the round trip
    /// exercises populated payloads (nested DTOs, collections, nullable extras) instead of default-valued shells.
    /// </summary>
    private static Dictionary<Type, RecordedAction> BuildSamples()
    {
        var samples = new List<RecordedAction>
        {
            new RecordedCommand(12.5, "AAL100", "D SUNOL", "LA", "conn-a1b2")
            {
                ReactionDelaySeconds = 1.75,
                SpawnJitterSeconds = 4,
                SpawnedAircraft = SampleAircraft("AAL100", "B738"),
                IssuedAtUtc = new DateTime(2026, 5, 1, 17, 42, 13, DateTimeKind.Utc),
                StripId = "SEP_3",
                Accepted = true,
            },
            new RecordedChat(18.0, "LA", "SWA22 will be number two behind the RJ", null),
            new RecordedAmendFlightPlan(
                24.0,
                "SWA22",
                new FlightPlanAmendment(
                    ClearBeaconCode: false,
                    AircraftType: "B737",
                    EquipmentSuffix: "L",
                    Departure: "KOAK",
                    Destination: "KSJC",
                    CruiseSpeed: 280,
                    Route: "OAK6 SUNOL",
                    Remarks: "PDC RECEIVED",
                    Scratchpad1: "SJC",
                    BeaconCode: 4321,
                    BeaconAssignedByFacilityId: "NCT",
                    BeaconAssignedBySectorId: "OAK"
                ),
                "STRIP_7",
                null
            ),
            new RecordedRequestNewBeaconCode(31.0, "N123AB", "ZOA", "40", null),
            new RecordedWeatherChange(40.0, "{\"metars\":[\"KOAK 011253Z 29012KT 10SM FEW015 18/11 A2992\"]}", ReconstructMetars: true),
            new RecordedSettingChange(45.0, "AutoCrossRunway", "true"),
            new RecordedArrivalGeneratorsChange(50.0, "[{\"Fix\":\"SUNOL\",\"IntervalSeconds\":180,\"Enabled\":true}]"),
            new RecordedAircraftSpawn(55.0, SampleAircraft("SKW5555", "CRJ2")) { IsSynthetic = true },
            new RecordedLiveTrafficSample(
                60.0,
                "UAL1234",
                new LiveTrafficSample(
                    ObservedAtSimSeconds: 60.0,
                    Lat: 37.7213,
                    Lon: -122.2208,
                    AltitudeFt: 3500,
                    GroundSpeedKts: 210,
                    TrueTrackDeg: 118,
                    VerticalSpeedFpm: -700,
                    Source: LiveTrafficSource.Stars,
                    BeaconCode: 4321
                )
                {
                    Instance = "NCT",
                    ObservedAtUtc = new DateTimeOffset(2026, 5, 1, 17, 43, 0, TimeSpan.Zero),
                    AssignedAltitudeFt = 4000,
                    ClearedHeadingDeg = 280,
                    ClearedSpeedKts = 210,
                },
                SampleAircraft("UAL1234", "B739")
            ),
            new RecordedLiveTrafficRemoval(65.0, "UAL1234", LiveTrafficRemovalReason.OutOfScope),
            new RecordedLiveTrafficStatus(
                70.0,
                new DateTimeOffset(2026, 5, 1, 17, 43, 10, TimeSpan.Zero),
                FeedConfigured: true,
                Connected: true,
                LastMessageAgeSeconds: 1.25,
                TracksInScope: 14
            ),
            new RecordedAsdexMutation(75.0, "EditDbFields", "ac-0042", "SKW5555", "1234", "L", "CRJ2", "SUNOL", "SJC", "27"),
            new RecordedSaidMutation(80.0, "Tag", "ac-0043", "N123AB", "0431", "S", "C172", "OAK", "VFR", null),
            new RecordedStarsSharedStateChange(
                85.0,
                "AAL100",
                "OAK_TWR",
                new SharedStateDto
                {
                    ForceFdb = true,
                    IsHighlighted = false,
                    LeaderDirection = 90,
                    QueriedUntilElapsedSeconds = 92.0,
                    WasPreviouslyOwned = true,
                    TpaType = 1,
                    TpaSize = 3.0,
                    IsRecentlyAcceptedIncomingPointout = true,
                }
            ),
            new RecordedClearanceChange(
                90.0,
                "SWA22",
                new AircraftClearanceDto
                {
                    Expect = "AS FILED",
                    Sid = "OAK6",
                    Transition = "SUNOL",
                    Climbout = "RV",
                    Climbvia = "N",
                    InitialAlt = "5000",
                    ContactInfo = "NORCAL DEPARTURE 135.65",
                    LocalInfo = "RWY 30",
                    DepFreq = "135.65",
                }
            ),
            new RecordedHoldAnnotationChange(
                95.0,
                "AAL100",
                new AircraftHoldAnnotationDto
                {
                    Fix = "SUNOL",
                    Direction = 1,
                    Turns = 1,
                    LegLength = 5,
                    LegLengthInNm = true,
                    Efc = 1815,
                }
            ),
            new RecordedEramEntry(100.0, "AAL100", "QR 350", "07", 37.5, -122.25, 270.0, 96.0, EramEntrySource.Crc),
            new RecordedEramCrrGroup(105.0, "ALPHA", "Green", 37.7213, -122.2208, EramEntrySource.Crc),
            new RecordedEramRoomEntry(107.0, "ZOA", "CA MCI DISPLAY 44 45 OFF", EramEntrySource.Crc),
            new RecordedStripRequest(110.0, "AAL100", "OAK", "STRIP_11"),
            new RecordedStripInk(112.0, "STRIP_AAL100", SampleInkStroke()),
            new RecordedAsdexSafetyLogicChange(
                115.0,
                "OAK",
                new AsdexSafetyLogicConfig(
                    [new AsdexRunwayConfig("30", [new LatLon(37.7213, -122.2208), new LatLon(37.7222, -122.2101)], IsClosed: true)],
                    "cfg-1",
                    ["OAK_TWR"],
                    RunwayConfigurationChosen: false,
                    AsdexSafetyLogicConfig.NoSeconds,
                    AsdexSafetyLogicConfig.NoSeconds
                )
            ),
            new RecordedAttendanceChange(120.0, ["OAK_TWR", "OAK_GND", "NCT_W_APP"]),
            new RecordedAutoTrackChange(125.0, "OAK_TWR", ["OAK", "-HWD"]),
        };

        return samples.ToDictionary(s => s.GetType());
    }

    private static byte[] SampleInkStroke() =>
        StripInkCodec.Encode(new StripInk([new StripInkStroke(1, 20, false, [new StripInkPoint(16, 8), new StripInkPoint(24, 4)], [])]));

    /// <summary>A strip-ink record keeps the stroke bytes the client sent, byte for byte, through the action log.</summary>
    [Fact]
    public void RecordedStripInk_RoundTripsItsStrokeBytes()
    {
        var ink = new RecordedStripInk(112.0, "STRIP_AAL100", SampleInkStroke());

        string json = JsonSerializer.Serialize<RecordedAction>(ink, RecordingJsonOptions.Default);
        RecordedStripInk read = Assert.IsType<RecordedStripInk>(JsonSerializer.Deserialize<RecordedAction>(json, RecordingJsonOptions.Default));

        Assert.Equal((ink.ElapsedSeconds, ink.StripId), (read.ElapsedSeconds, read.StripId));
        Assert.Equal(ink.Stroke, read.Stroke);
    }

    private static AircraftSnapshotDto SampleAircraft(string callsign, string aircraftType) =>
        new AircraftState
        {
            Callsign = callsign,
            AircraftType = aircraftType,
            Cid = "1234567",
            AirportId = "OAK",
            Position = new LatLon(37.7213, -122.2208),
            Altitude = 3000,
            IndicatedAirspeed = 210,
        }.ToSnapshot();
}
