using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Xunit;
using Yaat.Sim.ControllerAi;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Data.Airport.Precompute;
using Yaat.Sim.Simulation;
using Yaat.Sim.Simulation.Snapshots;
using Yaat.Sim.Tests.Fillet;
using Yaat.Sim.Tests.Weather;
using Yaat.Sim.Weather;

namespace Yaat.Sim.Tests.Simulation;

public sealed class RecordingArchiveTests : IDisposable
{
    private readonly IDisposable _isolation;

    public RecordingArchiveTests() => _isolation = WindGridRegistry.IsolateForTests();

    public void Dispose() => _isolation.Dispose();

    private static SessionRecording CreateTestRecording(int snapshotCount, string? scenarioSidecarJson)
    {
        var actions = new List<RecordedAction>
        {
            new RecordedCommand(0, "AAL100", "H270", "LF", "conn1"),
            new RecordedCommand(3, "AAL100", "D050", "LF", "conn1"),
            new RecordedCommand(8, "UAL200", "CVA28R", "LF", "conn1"),
        };

        var snapshots = new List<TimedSnapshot>();
        for (int i = 0; i < snapshotCount; i++)
        {
            snapshots.Add(
                new TimedSnapshot
                {
                    ElapsedSeconds = i * 5,
                    ActionIndex = Math.Min(i, actions.Count - 1),
                    State = CreateMinimalSnapshot(i * 5),
                }
            );
        }

        return new SessionRecording
        {
            Version = 2,
            ScenarioJson = """{"scenarioId":"test-123","name":"Test Scenario"}""",
            RngSeed = 42,
            WeatherJson = """{"metar":"KOAK 010000Z 27010KT 10SM FEW250 20/10 A2992"}""",
            Actions = actions,
            TotalElapsedSeconds = (snapshotCount - 1) * 5,
            Snapshots = snapshots,
            ScenarioName = "Test Scenario",
            ScenarioId = "test-123",
            ArtccId = "ZOA",
            RecordedAtUtc = new DateTime(2026, 3, 21, 12, 0, 0, DateTimeKind.Utc),
            RecordedBy = "unit-test",
            ScenarioSidecarJson = scenarioSidecarJson,
        };
    }

    private static StateSnapshotDto CreateMinimalSnapshot(double elapsed)
    {
        return new StateSnapshotDto
        {
            ElapsedSeconds = elapsed,
            Rng = new Yaat.Sim.RngState(1, 2, 3, 4),
            Aircraft = [],
            Scenario = new ScenarioSnapshotDto
            {
                ScenarioId = "test-123",
                ScenarioName = "Test Scenario",
                RngSeed = 42,
                ElapsedSeconds = elapsed,
                AutoClearedToLand = false,
                AutoCrossRunwayMode = AutoCrossRunwayMode.Off,
                ValidateDctFixes = false,
                IsPaused = false,
                SimRate = 1.0,
                AutoAcceptDelaySeconds = 0,
                IsStudentTowerPosition = false,
            },
        };
    }

    [Fact]
    public void WriteToBytes_ThenOpen_RoundTripsManifest()
    {
        SessionRecording recording = CreateTestRecording(snapshotCount: 4, scenarioSidecarJson: null);
        byte[] bytes = RecordingArchiveWriter.WriteToBytes(recording);

        using var ms = new MemoryStream(bytes);
        using var archive = RecordingArchive.Open(ms);
        RecordingManifest manifest = archive.Manifest;

        Assert.Equal(4, manifest.Version);
        Assert.Equal(42, manifest.RngSeed);
        Assert.Equal(15.0, manifest.TotalElapsedSeconds);
        Assert.Equal(3, manifest.ActionCount);
        Assert.True(manifest.HasWeather);
        Assert.Equal("Test Scenario", manifest.ScenarioName);
        Assert.Equal("test-123", manifest.ScenarioId);
        Assert.Equal("ZOA", manifest.ArtccId);
        Assert.Equal("unit-test", manifest.RecordedBy);
        Assert.Equal(4, manifest.Snapshots.Count);
        Assert.Equal(0.0, manifest.Snapshots[0].ElapsedSeconds);
        Assert.Equal(5.0, manifest.Snapshots[1].ElapsedSeconds);
        Assert.Equal(10.0, manifest.Snapshots[2].ElapsedSeconds);
        Assert.Equal(15.0, manifest.Snapshots[3].ElapsedSeconds);
    }

    private const string CarriedScenarioSidecar = """{ "activeRunways": { "OAK": ["D28R", "A28L"] } }""";

    [Fact]
    public void WriteToBytes_WithAScenarioSidecar_RoundTripsItThroughItsEntryAndBothRecordingBuilders()
    {
        SessionRecording recording = CreateTestRecording(snapshotCount: 2, scenarioSidecarJson: CarriedScenarioSidecar);
        byte[] bytes = RecordingArchiveWriter.WriteToBytes(recording);

        using (var zip = new ZipArchive(new MemoryStream(bytes), ZipArchiveMode.Read))
        {
            Assert.NotNull(zip.GetEntry("scenario-sidecar.json.br"));
        }

        using var ms = new MemoryStream(bytes);
        using var archive = RecordingArchive.Open(ms);
        Assert.Equal(4, archive.Manifest.Version);
        Assert.Equal(CarriedScenarioSidecar, archive.ReadScenarioSidecarJson());
        var full = archive.ToSessionRecording();
        SessionRecording baseRecording = archive.ToBaseSessionRecording();
        full.WindGridPins?.Dispose();
        baseRecording.WindGridPins?.Dispose();
        Assert.Equal(CarriedScenarioSidecar, full.ScenarioSidecarJson);
        Assert.Equal(CarriedScenarioSidecar, baseRecording.ScenarioSidecarJson);

        // The legacy single-file JSON shape carries the same field.
        string legacyJson = JsonSerializer.Serialize(recording, RecordingJsonOptions.Default);
        Assert.Equal(
            CarriedScenarioSidecar,
            JsonSerializer.Deserialize<SessionRecording>(legacyJson, RecordingJsonOptions.Default)!.ScenarioSidecarJson
        );
    }

    [Fact]
    public void WriteToBytes_WithoutAScenarioSidecar_WritesNoEntry_AndEveryReaderReadsNull()
    {
        byte[] bytes = RecordingArchiveWriter.WriteToBytes(CreateTestRecording(snapshotCount: 2, scenarioSidecarJson: null));

        using (var zip = new ZipArchive(new MemoryStream(bytes), ZipArchiveMode.Read))
        {
            Assert.Null(zip.GetEntry("scenario-sidecar.json.br"));
        }

        using var ms = new MemoryStream(bytes);
        using var archive = RecordingArchive.Open(ms);
        Assert.Null(archive.ReadScenarioSidecarJson());
        var full = archive.ToSessionRecording();
        SessionRecording baseRecording = archive.ToBaseSessionRecording();
        full.WindGridPins?.Dispose();
        baseRecording.WindGridPins?.Dispose();
        Assert.Null(full.ScenarioSidecarJson);
        Assert.Null(baseRecording.ScenarioSidecarJson);
    }

    /// <summary>
    /// A controller-AI session's configuration rides snapshot 0 into the archive, and both recording builders read it back as
    /// <see cref="SessionRecording.InitialControllerAi"/>, the field a replay publishes the AI-staffed positions from.
    /// </summary>
    [Fact]
    public void WriteToBytes_WithAControllerAiScenario_RestoresItsConfigurationAsTheInitialControllerAi()
    {
        ControllerAiConfigDto config = new ControllerAiConfig
        {
            Seed = 9,
            EnabledPositionIds = ["pos-ground", "pos-tower"],
            RoleOverrides = new Dictionary<string, ControlRole>(StringComparer.Ordinal),
            RunwayInUse = "30",
            RunwayConfigurations = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase),
        }.ToSnapshot();
        JsonNode state = JsonNode.Parse(JsonSerializer.Serialize(CreateMinimalSnapshot(0), RecordingJsonOptions.Default))!;
        state["Scenario"]!["ControllerAi"] = JsonNode.Parse(JsonSerializer.Serialize(config, RecordingJsonOptions.Default));
        StateSnapshotDto withAi = JsonSerializer.Deserialize<StateSnapshotDto>(state.ToJsonString(), RecordingJsonOptions.Default)!;
        var recording = new SessionRecording
        {
            Version = 2,
            ScenarioJson = """{"scenarioId":"test-123","name":"Test Scenario"}""",
            RngSeed = 42,
            Actions = [new RecordedCommand(0, "AAL100", "H270", "LF", "conn1")],
            TotalElapsedSeconds = 5,
            Snapshots =
            [
                new TimedSnapshot
                {
                    ElapsedSeconds = 0,
                    ActionIndex = 0,
                    State = withAi,
                },
                new TimedSnapshot
                {
                    ElapsedSeconds = 5,
                    ActionIndex = 0,
                    State = CreateMinimalSnapshot(5),
                },
            ],
        };

        using var ms = new MemoryStream(RecordingArchiveWriter.WriteToBytes(recording));
        using var archive = RecordingArchive.Open(ms);
        SessionRecording baseRecording = archive.ToBaseSessionRecording();
        var full = archive.ToSessionRecording();
        baseRecording.WindGridPins?.Dispose();
        full.WindGridPins?.Dispose();

        foreach (SessionRecording read in new[] { baseRecording, full })
        {
            Assert.NotNull(read.InitialControllerAi);
            Assert.Equal(["pos-ground", "pos-tower"], read.InitialControllerAi.EnabledPositionIds);
            Assert.Equal(9, read.InitialControllerAi.Seed);
            Assert.Equal("30", read.InitialControllerAi.RunwayInUse);
        }
    }

    [Fact]
    public void ManifestOnly_DoesNotLoadSnapshots()
    {
        SessionRecording recording = CreateTestRecording(snapshotCount: 10, scenarioSidecarJson: null);
        byte[] bytes = RecordingArchiveWriter.WriteToBytes(recording);

        using var ms = new MemoryStream(bytes);
        using var archive = RecordingArchive.Open(ms);

        // Reading just the manifest should succeed without loading any snapshot entries
        Assert.Equal(10, archive.Manifest.Snapshots.Count);
        Assert.Equal(45.0, archive.Manifest.TotalElapsedSeconds);
    }

    [Fact]
    public void ReadSnapshot_LoadsSingleEntry()
    {
        SessionRecording recording = CreateTestRecording(snapshotCount: 5, scenarioSidecarJson: null);
        byte[] bytes = RecordingArchiveWriter.WriteToBytes(recording);

        using var ms = new MemoryStream(bytes);
        using var archive = RecordingArchive.Open(ms);

        // Load only snapshot at index 2 (t=10)
        StateSnapshotDto snapshot = archive.ReadSnapshot(2);
        Assert.Equal(10.0, snapshot.ElapsedSeconds);
    }

    [Fact]
    public void ReadTimedSnapshot_CombinesIndexAndState()
    {
        SessionRecording recording = CreateTestRecording(snapshotCount: 3, scenarioSidecarJson: null);
        byte[] bytes = RecordingArchiveWriter.WriteToBytes(recording);

        using var ms = new MemoryStream(bytes);
        using var archive = RecordingArchive.Open(ms);

        TimedSnapshot timed = archive.ReadTimedSnapshot(1);
        Assert.Equal(5.0, timed.ElapsedSeconds);
        Assert.Equal(5.0, timed.State.ElapsedSeconds);
        Assert.Equal(1, timed.ActionIndex);
    }

    [Fact]
    public void ReadScenarioJson_RoundTrips()
    {
        SessionRecording recording = CreateTestRecording(snapshotCount: 1, scenarioSidecarJson: null);
        byte[] bytes = RecordingArchiveWriter.WriteToBytes(recording);

        using var ms = new MemoryStream(bytes);
        using var archive = RecordingArchive.Open(ms);

        string scenarioJson = archive.ReadScenarioJson();
        Assert.Equal(recording.ScenarioJson, scenarioJson);
    }

    [Fact]
    public void ReadWeatherJson_RoundTrips()
    {
        SessionRecording recording = CreateTestRecording(snapshotCount: 1, scenarioSidecarJson: null);
        byte[] bytes = RecordingArchiveWriter.WriteToBytes(recording);

        using var ms = new MemoryStream(bytes);
        using var archive = RecordingArchive.Open(ms);

        string? weather = archive.ReadWeatherJson();
        Assert.Equal(recording.WeatherJson, weather);
    }

    [Fact]
    public void ReadActions_RoundTrips()
    {
        SessionRecording recording = CreateTestRecording(snapshotCount: 1, scenarioSidecarJson: null);
        byte[] bytes = RecordingArchiveWriter.WriteToBytes(recording);

        using var ms = new MemoryStream(bytes);
        using var archive = RecordingArchive.Open(ms);

        List<RecordedAction> actions = archive.ReadActions();
        Assert.Equal(3, actions.Count);

        RecordedCommand cmd = Assert.IsType<RecordedCommand>(actions[0]);
        Assert.Equal("AAL100", cmd.Callsign);
        Assert.Equal("H270", cmd.Command);
    }

    [Fact]
    public void ReadArtccConfigJson_RoundTrips()
    {
        string configJson = """{"id":"ZOA","facility":{"id":"ZOA","name":"Oakland ARTCC","positions":[]}}""";
        SessionRecording basis = CreateTestRecording(snapshotCount: 1, scenarioSidecarJson: null);
        var recording = new SessionRecording
        {
            Version = basis.Version,
            ScenarioJson = basis.ScenarioJson,
            RngSeed = basis.RngSeed,
            WeatherJson = basis.WeatherJson,
            ArtccConfigJson = configJson,
            Actions = basis.Actions,
            TotalElapsedSeconds = basis.TotalElapsedSeconds,
            Snapshots = basis.Snapshots,
            ScenarioName = basis.ScenarioName,
            ScenarioId = basis.ScenarioId,
            ArtccId = basis.ArtccId,
            RecordedAtUtc = basis.RecordedAtUtc,
            RecordedBy = basis.RecordedBy,
        };

        byte[] bytes = RecordingArchiveWriter.WriteToBytes(recording);

        using var ms = new MemoryStream(bytes);
        using var archive = RecordingArchive.Open(ms);

        Assert.True(archive.Manifest.HasArtccConfig);
        Assert.Equal(configJson, archive.ReadArtccConfigJson());
    }

    [Fact]
    public void NoArtccConfig_ReturnsNullAndManifestFlagFalse()
    {
        SessionRecording recording = CreateTestRecording(snapshotCount: 1, scenarioSidecarJson: null);

        byte[] bytes = RecordingArchiveWriter.WriteToBytes(recording);

        using var ms = new MemoryStream(bytes);
        using var archive = RecordingArchive.Open(ms);

        Assert.False(archive.Manifest.HasArtccConfig);
        Assert.Null(archive.ReadArtccConfigJson());
    }

    [Fact]
    public void OldBundleManifest_WithoutHasArtccConfigField_DeserializesAsFalse()
    {
        // Older bundles predate the HasArtccConfig field; their manifests have no such
        // property. System.Text.Json should default the bool to false on deserialization.
        string oldStyleManifest = """
            {
              "Version": 4,
              "RngSeed": 42,
              "TotalElapsedSeconds": 0,
              "ActionCount": 0,
              "HasWeather": false,
              "Snapshots": []
            }
            """;
        RecordingManifest? manifest = JsonSerializer.Deserialize<RecordingManifest>(oldStyleManifest, RecordingJsonOptions.Default);
        Assert.NotNull(manifest);
        Assert.False(manifest!.HasArtccConfig);
    }

    [Fact]
    public void OldBundleManifest_WithoutAirportGeoJsonIds_DeserializesAsNull()
    {
        string oldStyleManifest = """
            {
              "Version": 4,
              "RngSeed": 42,
              "TotalElapsedSeconds": 0,
              "ActionCount": 0,
              "HasWeather": false,
              "Snapshots": []
            }
            """;
        RecordingManifest? manifest = JsonSerializer.Deserialize<RecordingManifest>(oldStyleManifest, RecordingJsonOptions.Default);
        Assert.NotNull(manifest);
        Assert.Null(manifest!.AirportGeoJsonIds);
    }

    [Fact]
    public void Finish_WithServerName_RoundTripsThroughTheManifest()
    {
        using var ms = new MemoryStream();
        using (var writer = new RecordingArchiveWriter(ms))
        {
            writer.WriteScenario("{}");
            writer.WriteActions([]);
            writer.Finish(
                new RecordingMetadata
                {
                    RngSeed = 42,
                    TotalElapsedSeconds = 0,
                    ServerName = "yaat1.leftos.dev",
                }
            );
        }

        ms.Position = 0;
        using var archive = RecordingArchive.Open(ms);
        Assert.Equal("yaat1.leftos.dev", archive.Manifest.ServerName);
    }

    [Fact]
    public void OldBundleManifest_WithoutServerName_DeserializesAsNull()
    {
        string oldStyleManifest = """
            {
              "Version": 4,
              "RngSeed": 42,
              "TotalElapsedSeconds": 0,
              "ActionCount": 0,
              "HasWeather": false,
              "Snapshots": []
            }
            """;
        RecordingManifest? manifest = JsonSerializer.Deserialize<RecordingManifest>(oldStyleManifest, RecordingJsonOptions.Default);
        Assert.NotNull(manifest);
        Assert.Null(manifest!.ServerName);
    }

    [Fact]
    public void WriteMissingLayoutAirportIds_RoundTripsThroughTheManifest()
    {
        using var ms = new MemoryStream();
        using (var writer = new RecordingArchiveWriter(ms))
        {
            writer.WriteScenario("{}");
            writer.WriteActions([]);
            writer.WriteMissingLayoutAirportIds(["SFO", "SQL"]);
            writer.Finish(new RecordingMetadata { RngSeed = 42, TotalElapsedSeconds = 0 });
        }

        ms.Position = 0;
        using var archive = RecordingArchive.Open(ms);
        Assert.Equal(["SFO", "SQL"], archive.Manifest.MissingLayoutAirportIds);
    }

    [Fact]
    public void Finish_ListsOnlyTheOverriddenLayoutsAirports_ByFaaCode()
    {
        var overridden = new AirportGroundLayout { AirportId = "KOAK" };
        LocalLayoutOverrides.Mark(overridden);
        using var ms = new MemoryStream();
        using (var writer = new RecordingArchiveWriter(ms))
        {
            writer.WriteScenario("{}");
            writer.WriteActions([]);
            writer.WriteLayout(overridden);
            writer.WriteLayout(new AirportGroundLayout { AirportId = "KSFO" });
            writer.Finish(new RecordingMetadata { RngSeed = 42, TotalElapsedSeconds = 0 });
        }

        ms.Position = 0;
        using var archive = RecordingArchive.Open(ms);
        Assert.Equal(["KOAK", "KSFO"], archive.Manifest.LayoutAirportIds);
        Assert.Equal(["OAK"], archive.Manifest.OverrideLayoutAirportIds);
    }

    [Fact]
    public void Finish_WithNoOverriddenLayout_LeavesTheOverrideListOutOfTheManifest()
    {
        using var ms = new MemoryStream();
        using (var writer = new RecordingArchiveWriter(ms))
        {
            writer.WriteScenario("{}");
            writer.WriteActions([]);
            writer.WriteLayout(new AirportGroundLayout { AirportId = "KOAK" });
            writer.Finish(new RecordingMetadata { RngSeed = 42, TotalElapsedSeconds = 0 });
        }

        ms.Position = 0;
        using (var zip = new ZipArchive(ms, ZipArchiveMode.Read, leaveOpen: true))
        using (var reader = new StreamReader(zip.GetEntry("manifest.json")!.Open()))
        {
            Assert.DoesNotContain("OverrideLayoutAirportIds", reader.ReadToEnd(), StringComparison.OrdinalIgnoreCase);
        }

        ms.Position = 0;
        using var archive = RecordingArchive.Open(ms);
        Assert.Null(archive.Manifest.OverrideLayoutAirportIds);
    }

    [Fact]
    public void OldBundleManifest_WithoutMissingLayoutAirportIds_DeserializesAsEmpty()
    {
        string oldStyleManifest = """
            {
              "Version": 4,
              "RngSeed": 42,
              "TotalElapsedSeconds": 0,
              "ActionCount": 0,
              "HasWeather": false,
              "Snapshots": []
            }
            """;
        RecordingManifest? manifest = JsonSerializer.Deserialize<RecordingManifest>(oldStyleManifest, RecordingJsonOptions.Default);
        Assert.NotNull(manifest);
        Assert.Empty(manifest!.MissingLayoutAirportIds);
    }

    [Fact]
    public void NoWeather_ReturnsNull()
    {
        var recording = new SessionRecording
        {
            Version = 2,
            ScenarioJson = "{}",
            RngSeed = 1,
            WeatherJson = null,
            Actions = [],
            TotalElapsedSeconds = 0,
            Snapshots = [],
        };

        byte[] bytes = RecordingArchiveWriter.WriteToBytes(recording);

        using var ms = new MemoryStream(bytes);
        using var archive = RecordingArchive.Open(ms);

        Assert.False(archive.Manifest.HasWeather);
        Assert.Null(archive.ReadWeatherJson());
    }

    [Fact]
    public void ToSessionRecording_MaterializesEverything()
    {
        SessionRecording original = CreateTestRecording(snapshotCount: 3, scenarioSidecarJson: null);
        byte[] bytes = RecordingArchiveWriter.WriteToBytes(original);

        using var ms = new MemoryStream(bytes);
        using var archive = RecordingArchive.Open(ms);

        var restored = archive.ToSessionRecording();
        Assert.Equal(4, restored.Version);
        Assert.Equal(original.ScenarioJson, restored.ScenarioJson);
        Assert.Equal(original.RngSeed, restored.RngSeed);
        Assert.Equal(original.WeatherJson, restored.WeatherJson);
        Assert.Equal(original.Actions.Count, restored.Actions.Count);
        Assert.Equal(original.TotalElapsedSeconds, restored.TotalElapsedSeconds);
        Assert.NotNull(restored.Snapshots);
        Assert.Equal(3, restored.Snapshots!.Count);
        Assert.Equal(original.ScenarioName, restored.ScenarioName);
        Assert.Equal(original.ArtccId, restored.ArtccId);
    }

    [Fact]
    public void IsZipArchive_DetectsV3Format()
    {
        SessionRecording recording = CreateTestRecording(snapshotCount: 1, scenarioSidecarJson: null);
        byte[] bytes = RecordingArchiveWriter.WriteToBytes(recording);

        Assert.True(RecordingCompression.IsZipArchive(bytes));
    }

    [Fact]
    public void IsZipArchive_RejectsBrotli()
    {
        byte[] json = """{"Version":1,"ScenarioJson":"{}","RngSeed":1,"Actions":[],"TotalElapsedSeconds":0}"""u8.ToArray();
        byte[] brotli = RecordingCompression.Compress(json);

        Assert.False(RecordingCompression.IsZipArchive(brotli));
    }

    [Fact]
    public void ZipEntryLayout_MatchesExpectedStructure()
    {
        SessionRecording recording = CreateTestRecording(snapshotCount: 3, scenarioSidecarJson: null);
        byte[] bytes = RecordingArchiveWriter.WriteToBytes(recording);

        using var ms = new MemoryStream(bytes);
        using var zip = new ZipArchive(ms, ZipArchiveMode.Read);

        var entryNames = zip.Entries.Select(e => e.FullName).OrderBy(n => n).ToList();

        Assert.Contains("manifest.json", entryNames);
        Assert.Contains("scenario.json.br", entryNames);
        Assert.Contains("weather.json", entryNames);
        Assert.Contains("actions.json.br", entryNames);
        Assert.Contains("snapshots/000.json.br", entryNames);
        Assert.Contains("snapshots/001.json.br", entryNames);
        Assert.Contains("snapshots/002.json.br", entryNames);
    }

    [Fact]
    public void ReadLayout_RoundTripsGroundLayout()
    {
        var layout = new AirportGroundLayout { AirportId = "KOAK" };
        layout.Runways.Add(
            new GroundRunway
            {
                Name = "10R/28L",
                Coordinates = [(37.72, -122.22), (37.73, -122.23)],
                WidthFt = 150.0,
            }
        );

        using var ms = new MemoryStream();
        using (var writer = new RecordingArchiveWriter(ms))
        {
            writer.WriteScenario("{}");
            writer.WriteActions([]);
            writer.WriteLayout(layout);
            writer.Finish(
                new RecordingMetadata
                {
                    RngSeed = 42,
                    TotalElapsedSeconds = 0,
                    ScenarioName = "test",
                    ScenarioId = "test-1",
                    ArtccId = "ZOA",
                }
            );
        }

        ms.Position = 0;
        using var archive = RecordingArchive.Open(ms);

        AirportGroundLayout restored = archive.ReadLayout("KOAK");
        Assert.Equal("KOAK", restored.AirportId);
        Assert.Single(restored.Runways);
        Assert.Equal("10R/28L", restored.Runways[0].Name);
    }

    /// <summary>
    /// A real layout read back from an archive behaves as the parsed one it was written from: the pathfinder finds the same
    /// routes between a fixed set of parking spots and runway hold-shorts, every node has the same adjacency, and every
    /// arc carries, bit for bit, the turn geometry that corner speeds and route costs read, and every runway end its
    /// turnoff side, no-turnoff taxiways and threshold displacement, looked up by its designator in either case.
    /// </summary>
    [Theory]
    [InlineData("OAK", "oak.geojson")]
    [InlineData("SFO", "sfo.geojson")]
    public void ReadLayout_OfARealLayout_RoutesAndTurnsAsTheParsedOne(string airportId, string geoJsonFile)
    {
        AirportGroundLayout parsed = GeoJsonParser.Parse(
            airportId,
            File.ReadAllText(Path.Combine("TestData", geoJsonFile)),
            null,
            new LayoutInputs([], VideoMap: null, SpotEdges: [], CornerFillets: CornerFilletOverrides.None, Helipads: [])
        );
        AirportGroundLayout restored = WriteAndReadLayout(parsed);

        List<string> parsedRunwayEnds = RunwayEndKeys(parsed, end => end);
        Assert.Equal(parsedRunwayEnds, RunwayEndKeys(restored, end => end));
        Assert.Equal(parsedRunwayEnds, RunwayEndKeys(restored, end => end.ToLowerInvariant()));
        Assert.Contains(
            parsed.Runways,
            r =>
                r.EndDesignators.Any(e =>
                    (r.TurnoffForEnd(e) is not null) || (r.NoTurnoffForEnd(e).Count > 0) || (r.ThresholdDisplacementForEnd(e) != 0)
                )
        );

        Assert.Equal(parsed.Nodes.Keys.Order(), restored.Nodes.Keys.Order());
        Assert.Equal(parsed.Runways.Select(r => r.Coordinates), restored.Runways.Select(r => r.Coordinates));
        Assert.Equal(parsed.Edges.Select(e => e.IntermediatePoints), restored.Edges.Select(e => e.IntermediatePoints));
        foreach (GroundNode node in parsed.Nodes.Values)
        {
            Assert.Equal(EdgeKeys(node.Edges), EdgeKeys(restored.Nodes[node.Id].Edges));
        }

        var restoredArcs = restored.Arcs.ToDictionary(a => (a.Nodes[0].Id, a.Nodes[1].Id));
        Assert.Equal(parsed.Arcs.Count, restoredArcs.Count);
        Assert.Contains(parsed.Arcs, a => a.TurnAngleDeg > 1.0);
        foreach (GroundArc arc in parsed.Arcs)
        {
            GroundArc read = restoredArcs[(arc.Nodes[0].Id, arc.Nodes[1].Id)];
            Assert.Equal(arc.TurnAngleDeg, read.TurnAngleDeg);
            Assert.Equal(arc.EdgeBearingAtNode0Deg, read.EdgeBearingAtNode0Deg);
            Assert.Equal(arc.EdgeBearingAtNode1Deg, read.EdgeBearingAtNode1Deg);
        }

        List<GroundNode> parking =
        [
            .. parsed.Nodes.Values.Where(n => n.Type == GroundNodeType.Parking).OrderBy(n => n.Id).Where((_, i) => i % 15 == 0),
        ];
        List<GroundNode> holdShorts =
        [
            .. parsed.Nodes.Values.Where(n => n.Type == GroundNodeType.RunwayHoldShort).OrderBy(n => n.Id).Where((_, i) => i % 10 == 0),
        ];
        Assert.True(parking.Count >= 4, $"{parking.Count} parking spots sampled");
        Assert.True(holdShorts.Count >= 4, $"{holdShorts.Count} hold-shorts sampled");
        int routed = 0;
        foreach (GroundNode from in parking)
        {
            foreach (GroundNode to in holdShorts)
            {
                List<string>? expected = RouteKeys(parsed, from.Id, to.Id);
                Assert.Equal(expected, RouteKeys(restored, from.Id, to.Id));
                routed += expected is null ? 0 : 1;
            }
        }

        Assert.True(routed > 0, "no sampled pair routed");
    }

    /// <summary>
    /// A layout built with sidecar corner fillet overrides is recorded as built and replays as built: the archive round trip
    /// returns the overridden graph byte for byte, with the same node ids and arc turn geometry, so neither the pre-override
    /// layout nor an override the pass did not apply can reach a recording's airport.
    /// </summary>
    [Fact]
    public void ReadLayout_OfAnOverriddenLayout_IsTheLayoutThatWasRecorded()
    {
        string geoJson = File.ReadAllText(Path.Combine("TestData", "oak.geojson"));
        LayoutInputs plain = TestLayoutInputs.For("OAK", videoMap: null);
        LayoutInputs overridden = plain with { CornerFillets = new CornerFilletOverrides(SidecarFilletOverrides.Entries()) };

        AirportGroundLayout parsed = GeoJsonParser.Parse("OAK", geoJson, null, overridden);
        AirportGroundLayout restored = WriteAndReadLayout(parsed);

        // Origin is a build-time label the archive does not keep: GroundEdge.Origin is [JsonIgnore] but is written through
        // the IGroundEdge contract of the layout's Edges list, and every read edge comes back with it null.
        Assert.Equal(SerializedWithoutEdgeOrigins(parsed), SerializedWithoutEdgeOrigins(restored));
        Assert.Equal(parsed.Nodes.Keys.Order(), restored.Nodes.Keys.Order());

        var restoredArcs = restored.Arcs.ToDictionary(a => (a.Nodes[0].Id, a.Nodes[1].Id));
        Assert.Equal(parsed.Arcs.Count, restoredArcs.Count);
        foreach (GroundArc arc in parsed.Arcs)
        {
            GroundArc read = restoredArcs[(arc.Nodes[0].Id, arc.Nodes[1].Id)];
            Assert.Equal(arc.TurnAngleDeg, read.TurnAngleDeg);
            Assert.Equal(arc.EdgeBearingAtNode0Deg, read.EdgeBearingAtNode0Deg);
            Assert.Equal(arc.EdgeBearingAtNode1Deg, read.EdgeBearingAtNode1Deg);
        }

        AirportGroundLayout plainParsed = GeoJsonParser.Parse("OAK", geoJson, null, plain);
        Assert.NotEqual(GroundLayoutSerializer.Serialize(plainParsed), GroundLayoutSerializer.Serialize(parsed));
    }

    /// <summary>The layout's serialized JSON with every edge's build-time <see cref="IGroundEdge.Origin"/> removed.</summary>
    private static string SerializedWithoutEdgeOrigins(AirportGroundLayout layout)
    {
        JsonNode root = JsonNode.Parse(GroundLayoutSerializer.Serialize(layout)) ?? throw new InvalidOperationException("layout serialized to null");
        StripOrigins(root);
        return root.ToJsonString();
    }

    private static void StripOrigins(JsonNode node)
    {
        switch (node)
        {
            case JsonObject obj:
                obj.Remove("Origin");
                foreach (JsonNode? child in obj.Select(property => property.Value))
                {
                    if (child is not null)
                    {
                        StripOrigins(child);
                    }
                }

                break;
            case JsonArray array:
                foreach (JsonNode? item in array)
                {
                    if (item is not null)
                    {
                        StripOrigins(item);
                    }
                }

                break;
        }
    }

    private static AirportGroundLayout WriteAndReadLayout(AirportGroundLayout layout)
    {
        using var ms = new MemoryStream();
        using (var writer = new RecordingArchiveWriter(ms))
        {
            writer.WriteScenario("{}");
            writer.WriteActions([]);
            writer.WriteLayout(layout);
            writer.Finish(
                new RecordingMetadata
                {
                    RngSeed = 42,
                    TotalElapsedSeconds = 0,
                    ScenarioName = "test",
                    ScenarioId = "test-1",
                    ArtccId = "ZOA",
                }
            );
        }

        ms.Position = 0;
        using var archive = RecordingArchive.Open(ms);
        return archive.ReadLayout(layout.AirportId);
    }

    // Each runway end as "<runway> <end> | <turnoff side> | <no-turnoff taxiways> | <threshold displacement ft> | <landing threshold>",
    // its per-end data looked up by the designator as spell(end) writes it.
    private static List<string> RunwayEndKeys(AirportGroundLayout layout, Func<string, string> spell) =>
        [.. layout.Runways.SelectMany(r => r.EndDesignators.Select(end => RunwayEndKey(r, end, spell(end))))];

    private static string RunwayEndKey(GroundRunway runway, string end, string lookup) =>
        string.Join(
            " | ",
            $"{runway.Name} {end}",
            runway.TurnoffForEnd(lookup),
            string.Join(",", runway.NoTurnoffForEnd(lookup)),
            $"{runway.ThresholdDisplacementForEnd(lookup):R}",
            runway.LandingThresholdForEnd(end)
        );

    private static List<string> EdgeKeys(IEnumerable<IGroundEdge> edges) =>
        [.. edges.Select(e => $"{e.GetType().Name} {e.TaxiwayName} {e.Nodes[0].Id}-{e.Nodes[1].Id} {e.DistanceNm:R}")];

    private static List<string>? RouteKeys(AirportGroundLayout layout, int fromNodeId, int toNodeId)
    {
        TaxiRoute? route = TaxiPathfinder.FindRoute(layout, fromNodeId, toNodeId, AircraftCategory.Jet, WakeTurbulenceData.WakeClass.Large);
        return route is null ? null : [.. route.Segments.Select(s => $"{s.FromNodeId}>{s.ToNodeId} {s.TaxiwayName}")];
    }

    [Fact]
    public void ReadAllLayouts_ReturnsAllLayouts()
    {
        using var ms = new MemoryStream();
        using (var writer = new RecordingArchiveWriter(ms))
        {
            writer.WriteScenario("{}");
            writer.WriteActions([]);
            writer.WriteLayout(new AirportGroundLayout { AirportId = "KOAK" });
            writer.WriteLayout(new AirportGroundLayout { AirportId = "KSFO" });
            writer.Finish(
                new RecordingMetadata
                {
                    RngSeed = 42,
                    TotalElapsedSeconds = 0,
                    ScenarioName = "test",
                    ScenarioId = "test-1",
                    ArtccId = "ZOA",
                }
            );
        }

        ms.Position = 0;
        using var archive = RecordingArchive.Open(ms);

        Dictionary<string, AirportGroundLayout> layouts = archive.ReadAllLayouts();
        Assert.Equal(2, layouts.Count);
        Assert.True(layouts.ContainsKey("KOAK"));
        Assert.True(layouts.ContainsKey("KSFO"));
    }

    [Fact]
    public void ReadAirportGeoJson_RoundTripsSourceGeoJson()
    {
        const string airportId = "KOAK";
        const string sourceGeoJson = """{"type":"FeatureCollection","features":[]}""";

        using var ms = new MemoryStream();
        using (var writer = new RecordingArchiveWriter(ms))
        {
            writer.WriteScenario("{}");
            writer.WriteActions([]);
            writer.WriteAirportGeoJson(airportId, sourceGeoJson);
            writer.Finish(
                new RecordingMetadata
                {
                    RngSeed = 42,
                    TotalElapsedSeconds = 0,
                    ScenarioName = "test",
                    ScenarioId = "test-1",
                    ArtccId = "ZOA",
                }
            );
        }

        ms.Position = 0;
        using var archive = RecordingArchive.Open(ms);

        Assert.NotNull(archive.Manifest.AirportGeoJsonIds);
        Assert.Contains(airportId, archive.Manifest.AirportGeoJsonIds);
        Assert.Equal(sourceGeoJson, archive.ReadAirportGeoJson(airportId));
        Assert.Equal(sourceGeoJson, archive.ReadAirportGeoJson("koak"));
        Assert.Equal(sourceGeoJson, Assert.Single(archive.ReadAllAirportGeoJsons()).Value);
    }

    [Fact]
    public void WriteAirportGeoJson_DeduplicatesByAirportId()
    {
        using var ms = new MemoryStream();
        using (var writer = new RecordingArchiveWriter(ms))
        {
            writer.WriteScenario("{}");
            writer.WriteActions([]);
            writer.WriteAirportGeoJson("KOAK", """{"type":"FeatureCollection","features":[]}""");
            writer.WriteAirportGeoJson("koak", """{"ignored":true}""");
            writer.Finish(
                new RecordingMetadata
                {
                    RngSeed = 42,
                    TotalElapsedSeconds = 0,
                    ScenarioName = "test",
                    ScenarioId = "test-1",
                    ArtccId = "ZOA",
                }
            );
        }

        ms.Position = 0;
        using var zip = new ZipArchive(ms, ZipArchiveMode.Read);
        Assert.Single(zip.Entries, e => e.FullName.StartsWith("airport-geojson/", StringComparison.Ordinal));
    }

    [Fact]
    public void SnapshotTimestamps_ReturnsManifestIndex()
    {
        SessionRecording recording = CreateTestRecording(snapshotCount: 4, scenarioSidecarJson: null);
        byte[] bytes = RecordingArchiveWriter.WriteToBytes(recording);

        using var ms = new MemoryStream(bytes);
        using var archive = RecordingArchive.Open(ms);

        IReadOnlyList<SnapshotIndexEntry> timestamps = archive.SnapshotTimestamps;
        Assert.Equal(4, timestamps.Count);
        Assert.Equal(0.0, timestamps[0].ElapsedSeconds);
        Assert.Equal(5.0, timestamps[1].ElapsedSeconds);
        Assert.Equal(10.0, timestamps[2].ElapsedSeconds);
        Assert.Equal(15.0, timestamps[3].ElapsedSeconds);
    }

    [Fact]
    public void FindNearestSnapshotIndex_ReturnsClosestBefore()
    {
        SessionRecording recording = CreateTestRecording(snapshotCount: 4, scenarioSidecarJson: null); // t=0, 5, 10, 15
        byte[] bytes = RecordingArchiveWriter.WriteToBytes(recording);

        using var ms = new MemoryStream(bytes);
        using var archive = RecordingArchive.Open(ms);

        Assert.Equal(2, archive.FindNearestSnapshotIndex(12.0)); // closest <= 12 is index 2 (t=10)
        Assert.Equal(3, archive.FindNearestSnapshotIndex(15.0)); // exact match
        Assert.Equal(0, archive.FindNearestSnapshotIndex(0.0)); // exact match at start
        Assert.Equal(3, archive.FindNearestSnapshotIndex(999.0)); // past end -> last
        Assert.Null(archive.FindNearestSnapshotIndex(-1.0)); // before all -> null
    }

    [Fact]
    public void ReadSnapshotAt_LoadsNearestSnapshot()
    {
        SessionRecording recording = CreateTestRecording(snapshotCount: 4, scenarioSidecarJson: null); // t=0, 5, 10, 15
        byte[] bytes = RecordingArchiveWriter.WriteToBytes(recording);

        using var ms = new MemoryStream(bytes);
        using var archive = RecordingArchive.Open(ms);

        TimedSnapshot? snapshot = archive.ReadSnapshotAt(7.0);
        Assert.NotNull(snapshot);
        Assert.Equal(5.0, snapshot!.ElapsedSeconds);
    }

    [Fact]
    public void ToBaseSessionRecording_ExcludesSnapshots()
    {
        SessionRecording recording = CreateTestRecording(snapshotCount: 10, scenarioSidecarJson: null);
        byte[] bytes = RecordingArchiveWriter.WriteToBytes(recording);

        using var ms = new MemoryStream(bytes);
        using var archive = RecordingArchive.Open(ms);

        SessionRecording base_ = archive.ToBaseSessionRecording();
        Assert.Equal(recording.ScenarioJson, base_.ScenarioJson);
        Assert.Equal(recording.RngSeed, base_.RngSeed);
        Assert.Equal(recording.WeatherJson, base_.WeatherJson);
        Assert.Equal(3, base_.Actions.Count);
        Assert.Null(base_.Snapshots);
    }

    [Fact]
    public void ToBaseSessionRecording_SynthesizesAircraftSpawnActionsFromSnapshots()
    {
        var recording = new SessionRecording
        {
            Version = 2,
            ScenarioJson = "{}",
            RngSeed = 1,
            WeatherJson = null,
            Actions = [],
            TotalElapsedSeconds = 5,
            Snapshots =
            [
                new TimedSnapshot
                {
                    ElapsedSeconds = 0,
                    ActionIndex = -1,
                    State = CreateMinimalSnapshot(0),
                },
                new TimedSnapshot
                {
                    ElapsedSeconds = 5,
                    ActionIndex = -1,
                    State = CreateSnapshotWithAircraft(5, "ENY3196", "P28A"),
                },
            ],
        };

        byte[] bytes = RecordingArchiveWriter.WriteToBytes(recording);

        using var ms = new MemoryStream(bytes);
        using var archive = RecordingArchive.Open(ms);

        SessionRecording baseRecording = archive.ToBaseSessionRecording();
        RecordedAircraftSpawn spawn = Assert.Single(baseRecording.Actions.OfType<RecordedAircraftSpawn>());
        Assert.Equal(5, spawn.ElapsedSeconds);
        Assert.Equal("ENY3196", spawn.Aircraft.Callsign);
        Assert.Equal("P28A", spawn.Aircraft.AircraftType);
        Assert.Null(baseRecording.Snapshots);
    }

    [Fact]
    public void WriteLayout_CreatesLayoutEntry()
    {
        var layout = new AirportGroundLayout { AirportId = "KOAK" };
        layout.Runways.Add(
            new GroundRunway
            {
                Name = "10R/28L",
                Coordinates = [(37.72, -122.22), (37.73, -122.23)],
                WidthFt = 150.0,
            }
        );

        using var ms = new MemoryStream();
        using (var writer = new RecordingArchiveWriter(ms))
        {
            writer.WriteScenario("{}");
            writer.WriteActions([]);
            writer.WriteLayout(layout);
            writer.Finish(
                new RecordingMetadata
                {
                    RngSeed = 42,
                    TotalElapsedSeconds = 0,
                    ScenarioName = "test",
                    ScenarioId = "test-1",
                    ArtccId = "ZOA",
                }
            );
        }

        ms.Position = 0;
        using var zip = new ZipArchive(ms, ZipArchiveMode.Read);
        Assert.NotNull(zip.GetEntry("layouts/KOAK.json.br"));

        // Verify manifest declares the layout
        ms.Position = 0;
        using var archive = RecordingArchive.Open(ms);
        Assert.Equal(4, archive.Manifest.Version);
        Assert.NotNull(archive.Manifest.LayoutAirportIds);
        Assert.Contains("KOAK", archive.Manifest.LayoutAirportIds);
    }

    [Fact]
    public void AirportGroundLayout_JsonRoundTrip()
    {
        var layout = new AirportGroundLayout { AirportId = "KOAK" };

        var node1 = new GroundNode
        {
            Id = 1,
            Position = new LatLon(37.72, -122.22),
            Type = GroundNodeType.TaxiwayIntersection,
            Name = "J",
        };
        var node2 = new GroundNode
        {
            Id = 2,
            Position = new LatLon(37.73, -122.23),
            Type = GroundNodeType.RunwayHoldShort,
            Name = "HS-28L",
            RunwayId = RunwayIdentifier.Parse("10R/28L"),
            TrueHeading = new TrueHeading(280.0),
        };

        var edge = new GroundEdge
        {
            Nodes = [node1, node2],
            TaxiwayName = "J",
            DistanceNm = 0.05,
            IntermediatePoints = [(37.725, -122.225)],
        };

        node1.Edges.Add(edge);
        node2.Edges.Add(edge);
        layout.Nodes[1] = node1;
        layout.Nodes[2] = node2;
        layout.Edges.Add(edge);
        layout.Runways.Add(
            new GroundRunway
            {
                Name = "10R/28L",
                Coordinates = [(37.72, -122.22), (37.73, -122.23)],
                WidthFt = 150.0,
            }
        );

        string json = JsonSerializer.Serialize(layout, RecordingJsonOptions.Default);
        AirportGroundLayout restored = JsonSerializer.Deserialize<AirportGroundLayout>(json, RecordingJsonOptions.Default)!;
        restored.RebuildAdjacencyLists();

        Assert.Equal("KOAK", restored.AirportId);
        Assert.Equal(2, restored.Nodes.Count);
        Assert.Single(restored.Edges);
        Assert.Single(restored.Runways);

        GroundNode restoredNode1 = restored.Nodes[1];
        Assert.Equal("J", restoredNode1.Name);
        Assert.Single(restoredNode1.Edges);
        Assert.Equal("J", restoredNode1.Edges[0].TaxiwayName);
        GroundEdge restoredEdge = Assert.IsType<GroundEdge>(restoredNode1.Edges[0]);
        Assert.Single(restoredEdge.IntermediatePoints);

        GroundNode restoredNode2 = restored.Nodes[2];
        Assert.Equal(GroundNodeType.RunwayHoldShort, restoredNode2.Type);
        Assert.NotNull(restoredNode2.RunwayId);
        Assert.True(restoredNode2.RunwayId.Value.Contains("28L"));
        Assert.NotNull(restoredNode2.TrueHeading);
        Assert.Equal(280.0, restoredNode2.TrueHeading.Value.Degrees, 0.01);

        Assert.Equal("10R/28L", restored.Runways[0].Name);
        Assert.Equal(150.0, restored.Runways[0].WidthFt);
    }

    [Fact]
    public void AircraftState_GroundLayout_ExcludedFromJson()
    {
        var layout = new AirportGroundLayout { AirportId = "KOAK" };
        var ac = new AircraftState
        {
            Callsign = "AAL100",
            AircraftType = "B738",
            Ground = new AircraftGroundOps { Layout = layout },
        };

        string json = JsonSerializer.Serialize(ac);

        // Layout object must not appear in JSON
        Assert.DoesNotContain("\"Nodes\"", json);
        Assert.DoesNotContain("\"Edges\"", json);
        // But LayoutAirportId must be preserved
        Assert.Contains("\"LayoutAirportId\"", json);
        Assert.Contains("KOAK", json);
    }

    [Fact]
    public void AircraftState_GroundLayoutAirportId_RoundTrips()
    {
        var layout = new AirportGroundLayout { AirportId = "KOAK" };
        var ac = new AircraftState
        {
            Callsign = "AAL100",
            AircraftType = "B738",
            Ground = new AircraftGroundOps { Layout = layout },
        };

        string json = JsonSerializer.Serialize(ac);
        AircraftState restored = JsonSerializer.Deserialize<AircraftState>(json)!;

        Assert.Null(restored.Ground.Layout);
        Assert.Equal("KOAK", restored.Ground.LayoutAirportId);
    }

    [Fact]
    public void AircraftState_GroundLayoutAirportId_NullWhenNoLayout()
    {
        var ac = new AircraftState { Callsign = "AAL100", AircraftType = "B738" };

        Assert.Null(ac.Ground.LayoutAirportId);
    }

    [Fact]
    public void WriteBookmarks_ThenReadBookmarks_RoundTrips()
    {
        SessionRecording recording = CreateTestRecording(snapshotCount: 2, scenarioSidecarJson: null);
        byte[] bytes = RecordingArchiveWriter.WriteToBytes(recording);

        var bookmarks = new List<TimelineBookmark> { new("bm-12.000-0", 12.0, "Go-around", "JD"), new("bm-305.500-1", 305.5, null, null) };
        byte[] withBookmarks = RecordingArchive.WriteBookmarks(bytes, bookmarks);

        using var ms = new MemoryStream(withBookmarks);
        using var archive = RecordingArchive.Open(ms);

        IReadOnlyList<TimelineBookmark> read = archive.ReadBookmarks();
        Assert.Equal(2, read.Count);
        Assert.Equal("bm-12.000-0", read[0].Id);
        Assert.Equal(12.0, read[0].TimeSeconds);
        Assert.Equal("Go-around", read[0].Name);
        Assert.Equal("JD", read[0].CreatorInitials);
        Assert.Equal(305.5, read[1].TimeSeconds);
        Assert.Null(read[1].Name);
        Assert.Null(read[1].CreatorInitials);
    }

    [Fact]
    public void ReadBookmarks_ReturnsEmpty_WhenEntryAbsent()
    {
        SessionRecording recording = CreateTestRecording(snapshotCount: 1, scenarioSidecarJson: null);
        byte[] bytes = RecordingArchiveWriter.WriteToBytes(recording);

        using var ms = new MemoryStream(bytes);
        using var archive = RecordingArchive.Open(ms);

        Assert.Empty(archive.ReadBookmarks());
    }

    [Fact]
    public void WriteBookmarks_PreservesExistingEntries()
    {
        SessionRecording recording = CreateTestRecording(snapshotCount: 3, scenarioSidecarJson: null);
        byte[] bytes = RecordingArchiveWriter.WriteToBytes(recording);

        byte[] withBookmarks = RecordingArchive.WriteBookmarks(bytes, [new("bm-0.000-0", 0.0, "Start", null)]);

        using var ms = new MemoryStream(withBookmarks);
        using var archive = RecordingArchive.Open(ms);

        Assert.Equal(4, archive.Manifest.Version);
        Assert.Equal(recording.ScenarioJson, archive.ReadScenarioJson());
        Assert.Equal(recording.WeatherJson, archive.ReadWeatherJson());
        Assert.Equal(3, archive.ReadActions().Count);
        Assert.Equal(3, archive.Manifest.Snapshots.Count);
        Assert.Equal(10.0, archive.ReadSnapshot(2).ElapsedSeconds);
    }

    [Fact]
    public void WriteBookmarks_Overwrites_WithoutDuplicateEntry()
    {
        SessionRecording recording = CreateTestRecording(snapshotCount: 1, scenarioSidecarJson: null);
        byte[] bytes = RecordingArchiveWriter.WriteToBytes(recording);

        byte[] first = RecordingArchive.WriteBookmarks(bytes, [new("bm-1.000-0", 1.0, "First", null)]);
        byte[] second = RecordingArchive.WriteBookmarks(first, [new("bm-2.000-0", 2.0, "Second", null)]);

        using var ms = new MemoryStream(second);
        using var zip = new ZipArchive(ms, ZipArchiveMode.Read);
        Assert.Single(zip.Entries, e => e.FullName == "bookmarks.json");

        ms.Position = 0;
        using var archive = RecordingArchive.Open(ms);
        IReadOnlyList<TimelineBookmark> read = archive.ReadBookmarks();
        Assert.Equal("Second", Assert.Single(read).Name);
    }

    [Fact]
    public void WriteBookmarks_EmptyList_RoundTripsEmpty()
    {
        SessionRecording recording = CreateTestRecording(snapshotCount: 1, scenarioSidecarJson: null);
        byte[] bytes = RecordingArchiveWriter.WriteToBytes(recording);

        byte[] withBookmarks = RecordingArchive.WriteBookmarks(bytes, []);

        using var ms = new MemoryStream(withBookmarks);
        using var archive = RecordingArchive.Open(ms);
        Assert.Empty(archive.ReadBookmarks());
    }

    [Fact]
    public void WriteToBytes_TerminalLog_RoundTrips()
    {
        SessionRecording basis = CreateTestRecording(snapshotCount: 1, scenarioSidecarJson: null);
        var recording = new SessionRecording
        {
            Version = basis.Version,
            ScenarioJson = basis.ScenarioJson,
            RngSeed = basis.RngSeed,
            WeatherJson = basis.WeatherJson,
            Actions = [.. basis.Actions, new RecordedChat(5.0, "LF", "traffic is your three o'clock", null)],
            TerminalLog =
            [
                new RecordedTerminalEntry(0.0, new DateTime(2026, 3, 21, 12, 0, 0, DateTimeKind.Utc), "LF", "Command", "AAL100", "H270"),
                new RecordedTerminalEntry(
                    5.0,
                    new DateTime(2026, 3, 21, 12, 0, 5, DateTimeKind.Utc),
                    "LF",
                    "Chat",
                    "",
                    "traffic is your three o'clock"
                ),
            ],
            TotalElapsedSeconds = basis.TotalElapsedSeconds,
            Snapshots = basis.Snapshots,
            ScenarioName = basis.ScenarioName,
            ScenarioId = basis.ScenarioId,
            ArtccId = basis.ArtccId,
            RecordedAtUtc = basis.RecordedAtUtc,
            RecordedBy = basis.RecordedBy,
        };

        byte[] bytes = RecordingArchiveWriter.WriteToBytes(recording);

        using var ms = new MemoryStream(bytes);
        using var archive = RecordingArchive.Open(ms);

        Assert.True(archive.Manifest.HasTerminalLog);
        List<RecordedTerminalEntry> log = archive.ReadTerminalLog();
        Assert.Equal(2, log.Count);
        Assert.Equal("Command", log[0].Kind);
        Assert.Equal(0.0, log[0].ElapsedSeconds);
        Assert.Equal("H270", log[0].Message);
        Assert.Equal("Chat", log[1].Kind);
        Assert.Equal(5.0, log[1].ElapsedSeconds);

        // Chat also survives as a first-class action (bug-bundle tooling / forward-playback echo).
        RecordedChat chat = Assert.Single(archive.ReadActions().OfType<RecordedChat>());
        Assert.Equal("traffic is your three o'clock", chat.Message);

        // The materialized session recording carries the terminal log through.
        Assert.Equal(2, archive.ToBaseSessionRecording().TerminalLog.Count);
    }

    [Fact]
    public void NoTerminalLog_ReadTerminalLog_ReturnsEmptyAndFlagFalse()
    {
        SessionRecording recording = CreateTestRecording(snapshotCount: 1, scenarioSidecarJson: null);
        byte[] bytes = RecordingArchiveWriter.WriteToBytes(recording);

        using var ms = new MemoryStream(bytes);
        using var archive = RecordingArchive.Open(ms);

        Assert.False(archive.Manifest.HasTerminalLog);
        Assert.Empty(archive.ReadTerminalLog());
    }

    [Fact]
    public void OldBundleManifest_WithoutHasTerminalLog_DeserializesAsFalse()
    {
        string oldStyleManifest = """
            {
              "Version": 4,
              "RngSeed": 42,
              "TotalElapsedSeconds": 0,
              "ActionCount": 0,
              "HasWeather": false,
              "Snapshots": []
            }
            """;
        RecordingManifest? manifest = JsonSerializer.Deserialize<RecordingManifest>(oldStyleManifest, RecordingJsonOptions.Default);
        Assert.NotNull(manifest);
        Assert.False(manifest!.HasTerminalLog);
    }

    private static StateSnapshotDto CreateSnapshotWithAircraft(double elapsed, string callsign, string aircraftType)
    {
        StateSnapshotDto snapshot = CreateMinimalSnapshot(elapsed);
        snapshot.Aircraft.Add(new AircraftState { Callsign = callsign, AircraftType = aircraftType }.ToSnapshot());
        return snapshot;
    }

    // --- GFS wind grids, recorded once by hash ---

    [Fact]
    public void WindGrid_WrittenOnce_ReadBackAndRegistered()
    {
        WindGridRegistry.ResetForTests();
        byte[] sample = Grib2ReaderTests.LoadSample();
        string hash = WindGridRegistry.Register(sample);
        byte[] bytes = RecordingArchiveWriter.WriteToBytes(CreateGridRecording(hash));

        using (var zip = new ZipArchive(new MemoryStream(bytes), ZipArchiveMode.Read))
        {
            ZipArchiveEntry gridEntry = Assert.Single(zip.Entries, e => e.FullName.StartsWith("wind-grids/", StringComparison.Ordinal));
            Assert.Equal($"wind-grids/{hash}.grib2.br", gridEntry.FullName);
        }

        WindGridRegistry.ResetForTests();
        using var archive = RecordingArchive.Open(new MemoryStream(bytes));
        Assert.Equal([hash], archive.Manifest.WindGridHashes);
        var loaded = archive.ToSessionRecording();

        Assert.True(WindGridRegistry.TryGetBytes(hash, out ReadOnlyMemory<byte> registered));
        Assert.Equal(sample, registered.ToArray());
        Assert.Equal([hash], loaded.WindGridPins!.Hashes);
        Assert.NotNull(WindGridRegistryTests.ParseProfile(loaded.WeatherJson!).WindGrid);
    }

    [Fact]
    public void WindGrid_EntryWithWrongHash_IsSkippedWithAWarning()
    {
        WindGridRegistry.ResetForTests();
        string hash = WindGridRegistry.Register(Grib2ReaderTests.LoadSample());
        byte[] other = WindGridRegistryTests.DistinctGrids(1)[0];
        byte[] tampered = ReplaceEntry(RecordingArchiveWriter.WriteToBytes(CreateGridRecording(hash)), $"wind-grids/{hash}.grib2.br", Brotli(other));
        WindGridRegistry.ResetForTests();

        var warnings = WarningLogCapture.Install();
        using var archive = RecordingArchive.Open(new MemoryStream(tampered));
        using WindGridPins pins = archive.RegisterWindGrids();

        Assert.Empty(pins.Hashes);
        Assert.Equal(0, WindGridRegistry.Count);
        Assert.Contains(warnings.Warnings, w => w.Contains(hash, StringComparison.Ordinal) && w.Contains("hashing to", StringComparison.Ordinal));
    }

    [Fact]
    public void WindGrid_EntryThatIsNotBrotli_IsSkippedAndTheRestLoads()
    {
        WindGridRegistry.ResetForTests();
        string hash = WindGridRegistry.Register(Grib2ReaderTests.LoadSample());
        byte[] corrupt = ReplaceEntry(
            RecordingArchiveWriter.WriteToBytes(CreateGridRecording(hash)),
            $"wind-grids/{hash}.grib2.br",
            Grib2ReaderTests.LoadSample()
        );
        WindGridRegistry.ResetForTests();

        var warnings = WarningLogCapture.Install();
        using var archive = RecordingArchive.Open(new MemoryStream(corrupt));
        var loaded = archive.ToSessionRecording();

        Assert.Empty(loaded.WindGridPins!.Hashes);
        Assert.Equal(0, WindGridRegistry.Count);
        Assert.Equal(5, loaded.Actions.Count);
        Assert.Equal(2, loaded.Snapshots!.Count);
        Assert.Contains(warnings.Warnings, w => w.Contains(hash, StringComparison.Ordinal) && w.Contains("cannot be read", StringComparison.Ordinal));
    }

    [Fact]
    public void Referenced_CollectsInitialAndRecordedChanges_Distinct()
    {
        string first = new('a', 64);
        string second = new('b', 64);
        List<RecordedAction> actions =
        [
            new RecordedWeatherChange(5, WindGridRegistryTests.LiveWeatherJson(second), false),
            new RecordedCommand(6, "DAL45", "H270", "LF", "conn1"),
            new RecordedWeatherChange(9, WindGridRegistryTests.LiveWeatherJson(first), false),
            new RecordedWeatherChange(12, null, false),
            new RecordedWeatherChange(15, """{"metars":[],"windLayers":[{"altitude":0,"direction":270,"speed":5}]}""", false),
            new RecordedWeatherChange(18, WindGridRegistryTests.LiveWeatherJson(second), false),
        ];

        Assert.Equal([first, second], WindGridHashes.Referenced(WindGridRegistryTests.LiveWeatherJson(first), actions, []));
        Assert.Equal([second, first], WindGridHashes.Referenced(null, actions, []));
        Assert.Empty(WindGridHashes.Referenced("""{"periods":[],"windGridHash":"cc"}""", [], []));
    }

    [Fact]
    public void Referenced_CollectsSnapshotWeather()
    {
        string initial = new('a', 64);
        string snapshotOnly = new('c', 64);

        IReadOnlyList<string> hashes = WindGridHashes.Referenced(
            WindGridRegistryTests.LiveWeatherJson(initial),
            [],
            [null, WindGridRegistryTests.LiveWeatherJson(initial), WindGridRegistryTests.LiveWeatherJson(snapshotOnly)]
        );

        Assert.Equal([initial, snapshotOnly], hashes);
    }

    [Fact]
    public void Referenced_CapitalPeriods_IsAProfileAndItsHashIsCollected()
    {
        // The parser detects a timeline by a case-sensitive "periods" array; "Periods" parses as a v1 profile and attaches.
        WindGridRegistry.ResetForTests();
        string hash = WindGridRegistry.Register(Grib2ReaderTests.LoadSample());
        string json = WindGridRegistryTests.LiveWeatherJson(hash).Replace("\"id\"", "\"Periods\": [], \"id\"", StringComparison.Ordinal);

        Assert.NotNull(WindGridRegistryTests.ParseProfile(json).WindGrid);
        Assert.Equal([hash], WindGridHashes.Referenced(json, [], []));
    }

    [Theory]
    [InlineData(41, "CTO 028", "CTO RWY 28R", "LUAW RWY 28L")]
    [InlineData(SnapshotSchemaMigrator.CurrentSchemaVersion, "CTO 28", "CTO 28R", "LUAW 28L")]
    public void ReadActionsForReplay_RewritesCtoTextOnlyForAPreRunwayGrammarRecording(
        int firstSnapshotSchema,
        string expectedHeading,
        string expectedCtoRunway,
        string expectedLuawRunway
    )
    {
        // Snapshot schema 42 gave CTO and LUAW a runway argument; a recording made before it reads its 1-2 digit CTO
        // argument as the heading it was, and its runway forms as text the parser still refuses, as they were then.
        SessionRecording recording = CreateTestRecording(1, scenarioSidecarJson: null);
        recording.Actions.Clear();
        recording.Actions.AddRange([
            new RecordedCommand(1, "N1", "CTO 28", "LF", "conn1"),
            new RecordedCommand(2, "N2", "CTO 28R", "LF", "conn1"),
            new RecordedCommand(3, "N3", "LUAW 28L", "LF", "conn1"),
        ]);
        recording.Snapshots![0].State.SchemaVersion = firstSnapshotSchema;

        using var archive = RecordingArchive.Open(new MemoryStream(RecordingArchiveWriter.WriteToBytes(recording)));

        List<string> commands = [.. archive.ReadActionsForReplay().OfType<RecordedCommand>().Select(c => c.Command)];
        Assert.Equal([expectedHeading, expectedCtoRunway, expectedLuawRunway], commands);
    }

    /// <summary>
    /// Snapshot schema 66 moved consolidation from CON / CON+ to CONS / CONS+ and made CON a contact alias. A recording made
    /// before it replays its CON text, after any AS prefix, as the consolidation it was; from 66 on CON is a contact and stays.
    /// </summary>
    [Theory]
    [InlineData(65, "CONS 1T 1F", "CONS+ 1N 1R", "AS NCT_APP CONS 1T 1F", "CONS OAK_TWR")]
    [InlineData(SnapshotSchemaMigrator.CurrentSchemaVersion, "CON 1T 1F", "CON+ 1N 1R", "AS NCT_APP CON 1T 1F", "CON OAK_TWR")]
    public void ReadActionsForReplay_RewritesConToConsOnlyForAPre66Recording(
        int firstSnapshotSchema,
        string expectedBasic,
        string expectedFull,
        string expectedPrefixed,
        string expectedContact
    )
    {
        SessionRecording recording = CreateTestRecording(1, scenarioSidecarJson: null);
        recording.Actions.Clear();
        recording.Actions.AddRange([
            new RecordedCommand(1, "", "CON 1T 1F", "LF", "conn1"),
            new RecordedCommand(2, "", "CON+ 1N 1R", "LF", "conn1"),
            new RecordedCommand(3, "", "AS NCT_APP CON 1T 1F", "LF", "conn1"),
            new RecordedCommand(4, "N4", "CON OAK_TWR", "LF", "conn1"),
        ]);
        recording.Snapshots![0].State.SchemaVersion = firstSnapshotSchema;

        using var archive = RecordingArchive.Open(new MemoryStream(RecordingArchiveWriter.WriteToBytes(recording)));

        List<string> commands = [.. archive.ReadActionsForReplay().OfType<RecordedCommand>().Select(c => c.Command)];
        Assert.Equal([expectedBasic, expectedFull, expectedPrefixed, expectedContact], commands);
    }

    /// <summary>
    /// Before snapshot schema 55 a recorded shadow spawn state carried no pilot filed altitude: a recording made before it
    /// reads its spawn state seeded from the plan's altitude, so the replayed shadow climbs to it once assumed. From 55 on a
    /// null is what was recorded (the feed filed none when the shadow spawned) and stays null.
    /// </summary>
    [Theory]
    [InlineData(54, 23000)]
    [InlineData(SnapshotSchemaMigrator.CurrentSchemaVersion, null)]
    public void ReadActionsForReplay_SeedsAShadowSpawnStatesFiledAltitudeOnlyForAPre55Recording(int firstSnapshotSchema, int? expected)
    {
        SessionRecording recording = CreateTestRecording(1, scenarioSidecarJson: null);
        recording.Actions.Clear();
        recording.Actions.Add(ShadowSpawnSamples.ShadowSpawnSample(planAltitudeFt: 23000));
        recording.Snapshots![0].State.SchemaVersion = firstSnapshotSchema;

        using var archive = RecordingArchive.Open(new MemoryStream(RecordingArchiveWriter.WriteToBytes(recording)));

        RecordedLiveTrafficSample sample = Assert.Single(archive.ReadActionsForReplay().OfType<RecordedLiveTrafficSample>());
        Assert.Equal(expected, Assert.IsType<AircraftSnapshotDto>(sample.SpawnState).FiledCruiseAltitudeFt);
    }

    /// <summary>
    /// Before snapshot schema 55 a generated-aircraft spawn's aircraft carried no pilot filed altitude: a recording made
    /// before it reads the spawn seeded from the plan's altitude, so playing through agrees with seeking to a snapshot. From
    /// 55 on a null is what was recorded and stays null.
    /// </summary>
    [Theory]
    [InlineData(54, 23000)]
    [InlineData(SnapshotSchemaMigrator.CurrentSchemaVersion, null)]
    public void ReadActionsForReplay_SeedsAGeneratedSpawnsFiledAltitudeOnlyForAPre55Recording(int firstSnapshotSchema, int? expected)
    {
        SessionRecording recording = CreateTestRecording(1, scenarioSidecarJson: null);
        recording.Actions.Clear();
        recording.Actions.Add(ShadowSpawnSamples.GeneratedSpawn(23000));
        recording.Snapshots![0].State.SchemaVersion = firstSnapshotSchema;

        using var archive = RecordingArchive.Open(new MemoryStream(RecordingArchiveWriter.WriteToBytes(recording)));

        RecordedAircraftSpawn spawn = Assert.Single(archive.ReadActionsForReplay().OfType<RecordedAircraftSpawn>());
        Assert.False(spawn.IsSynthetic);
        Assert.Equal(expected, spawn.Aircraft.FiledCruiseAltitudeFt);
    }

    /// <summary>
    /// A tape written before aircraft spawns were logged as actions synthesizes a spawn for each callsign first seen after
    /// its first snapshot. Before snapshot schema 55 such a snapshot carried no pilot filed altitude: the synthesized spawn's
    /// aircraft is seeded from its plan's altitude too, so playing through agrees with seeking to the snapshot. From 55 on a
    /// null is what was recorded and stays null.
    /// </summary>
    [Theory]
    [InlineData(54, 23000)]
    [InlineData(SnapshotSchemaMigrator.CurrentSchemaVersion, null)]
    public void ReadActionsForReplay_SeedsASyntheticSpawnsFiledAltitudeOnlyForAPre55Recording(int firstSnapshotSchema, int? expected)
    {
        SessionRecording recording = CreateTestRecording(snapshotCount: 2, scenarioSidecarJson: null);
        recording.Actions.Clear();
        recording.Snapshots![0].State.SchemaVersion = firstSnapshotSchema;
        recording.Snapshots[1].State.SchemaVersion = firstSnapshotSchema;
        recording.Snapshots[1].State.Aircraft.Add(ShadowSpawnSamples.GeneratedSpawn(23000).Aircraft);

        using var archive = RecordingArchive.Open(new MemoryStream(RecordingArchiveWriter.WriteToBytes(recording)));

        RecordedAircraftSpawn spawn = Assert.Single(archive.ReadActionsForReplay().OfType<RecordedAircraftSpawn>());
        Assert.True(spawn.IsSynthetic);
        Assert.Equal(expected, spawn.Aircraft.FiledCruiseAltitudeFt);
    }

    [Fact]
    public void SchemaUpgrader_KeepsWindGridEntries()
    {
        WindGridRegistry.ResetForTests();
        byte[] sample = Grib2ReaderTests.LoadSample();
        string hash = WindGridRegistry.Register(sample);
        SessionRecording recording = CreateGridRecording(hash);
        recording.Snapshots![0].State.SchemaVersion = SnapshotSchemaMigrator.CurrentSchemaVersion - 1;

        RecordingUpgradeResult upgraded = RecordingSchemaUpgrader.Upgrade(RecordingArchiveWriter.WriteToBytes(recording));

        Assert.True(upgraded.Changed);
        WindGridRegistry.ResetForTests();
        using var archive = RecordingArchive.Open(new MemoryStream(upgraded.Output));
        using WindGridPins pins = archive.RegisterWindGrids();
        Assert.Equal([hash], pins.Hashes);
        Assert.True(WindGridRegistry.TryGetBytes(hash, out ReadOnlyMemory<byte> registered));
        Assert.Equal(sample, registered.ToArray());
    }

    [Fact]
    public void WindGrid_MoreDistinctGridsThanTheRoomLimit_IsRefusedAndRegistersNothing()
    {
        byte[] bytes = WriteMultiGridRecording(WindGridRegistryTests.DistinctGrids(WindGridRegistry.MaxRoomGrids + 1));

        using var archive = RecordingArchive.Open(new MemoryStream(bytes));
        Assert.Equal(WindGridRegistry.MaxRoomGrids + 1, archive.Manifest.WindGridHashes!.Count);
        WindGridLimitException ex = Assert.Throws<WindGridLimitException>(() => archive.ToSessionRecording());

        Assert.Equal("Recording refused: it carries 17 wind grids; the limit is 16.", ex.Message);
        Assert.Equal(0, WindGridRegistry.Count);
    }

    [Fact]
    public void WindGrid_EntryThatDecompressesPastTheByteLimit_IsRefusedAndRegistersNothing()
    {
        WindGridRegistry.ResetForTests();
        byte[] sample = Grib2ReaderTests.LoadSample();
        string hash = WindGridRegistry.Register(sample);
        // The real grid with a run of zeros after it: one byte past the limit once decompressed, a small entry in the archive.
        byte[] oversized = [.. sample, .. new byte[WindGridRegistry.MaxGridBytes + 1 - sample.Length]];
        byte[] compressed = Brotli(oversized);
        Assert.True(compressed.Length < (oversized.Length / 4), $"the entry is {compressed.Length} bytes");
        byte[] archiveBytes = ReplaceEntry(
            RecordingArchiveWriter.WriteToBytes(CreateGridRecording(hash)),
            RecordingArchive.WindGridEntryName(hash),
            compressed
        );
        WindGridRegistry.ResetForTests();

        using var archive = RecordingArchive.Open(new MemoryStream(archiveBytes));
        WindGridLimitException ex = Assert.Throws<WindGridLimitException>(() => archive.RegisterWindGrids());

        Assert.Equal($"Recording refused: wind grid {hash[..16]}… is larger than 524,288 bytes.", ex.Message);
        Assert.Equal(0, WindGridRegistry.Count);
    }

    [Fact]
    public void WindGrid_OneHashListedTwentyTimes_CountsOnceAndLoads()
    {
        WindGridRegistry.ResetForTests();
        string hash = WindGridRegistry.Register(Grib2ReaderTests.LoadSample());
        byte[] bytes = WithManifestWindGridHashes(RecordingArchiveWriter.WriteToBytes(CreateGridRecording(hash)), Enumerable.Repeat(hash, 20));
        WindGridRegistry.ResetForTests();

        using var archive = RecordingArchive.Open(new MemoryStream(bytes));
        Assert.Equal(20, archive.Manifest.WindGridHashes!.Count);
        var loaded = archive.ToSessionRecording();

        Assert.Equal([hash], loaded.WindGridPins!.Hashes);
        Assert.Equal(1, WindGridRegistry.Count);
    }

    [Fact]
    public void WindGrid_ExactlyTheRoomLimitOfDistinctGrids_Loads()
    {
        List<byte[]> grids = WindGridRegistryTests.DistinctGrids(WindGridRegistry.MaxRoomGrids);
        byte[] bytes = WriteMultiGridRecording(grids);

        using var archive = RecordingArchive.Open(new MemoryStream(bytes));
        var loaded = archive.ToSessionRecording();

        Assert.Equal(grids.Select(grid => WindGridRegistry.HashOf(grid)), loaded.WindGridPins!.Hashes);
        Assert.Equal(WindGridRegistry.MaxRoomGrids, WindGridRegistry.Count);
    }

    [Fact]
    public void WindGrid_SecondEntryPastTheByteLimit_IsRefusedAndReleasesTheFirstGridsPin()
    {
        List<byte[]> grids = WindGridRegistryTests.DistinctGrids(2 + WindGridRegistry.MaxUnpinned);
        string first = WindGridRegistry.HashOf(grids[0]);
        string second = WindGridRegistry.HashOf(grids[1]);
        byte[] archiveBytes = ReplaceEntry(
            WriteMultiGridRecording([.. grids.Take(2)]),
            RecordingArchive.WindGridEntryName(second),
            Brotli(PastTheByteLimit(grids[1]))
        );

        using var archive = RecordingArchive.Open(new MemoryStream(archiveBytes));
        Assert.Throws<WindGridLimitException>(() => archive.RegisterWindGrids());

        // The first grid registered and was pinned before the second refused; with its pin released, the registry's
        // least-recently-used bound evicts it once that many newer grids register.
        Assert.True(WindGridRegistry.TryGetField(first, out _), "the first grid registered before the refusal");
        foreach (byte[] grid in grids.Skip(2))
        {
            WindGridRegistry.Register(grid);
        }

        Assert.False(WindGridRegistry.TryGetField(first, out _), "the first grid is still pinned after the refusal");
    }

    [Fact]
    public void WindGridLimitRefusal_ExactlyTheRoomLimitOfDistinctGrids_IsNone()
    {
        byte[] bytes = WriteMultiGridRecording(WindGridRegistryTests.DistinctGrids(WindGridRegistry.MaxRoomGrids));

        using var archive = RecordingArchive.Open(new MemoryStream(bytes));

        Assert.Null(archive.WindGridLimitRefusal());
        Assert.Equal(0, WindGridRegistry.Count);
    }

    [Fact]
    public void WindGridLimitRefusal_OneGridPastTheRoomLimit_RefusesOnTheCount()
    {
        byte[] bytes = WriteMultiGridRecording(WindGridRegistryTests.DistinctGrids(WindGridRegistry.MaxRoomGrids + 1));

        using var archive = RecordingArchive.Open(new MemoryStream(bytes));

        Assert.Equal("Recording refused: it carries 17 wind grids; the limit is 16.", archive.WindGridLimitRefusal());
        Assert.Equal(0, WindGridRegistry.Count);
    }

    [Fact]
    public void WindGridLimitRefusal_OneHashListedTwentyTimes_IsNone()
    {
        WindGridRegistry.ResetForTests();
        string hash = WindGridRegistry.Register(Grib2ReaderTests.LoadSample());
        byte[] bytes = WithManifestWindGridHashes(RecordingArchiveWriter.WriteToBytes(CreateGridRecording(hash)), Enumerable.Repeat(hash, 20));
        WindGridRegistry.ResetForTests();

        using var archive = RecordingArchive.Open(new MemoryStream(bytes));

        Assert.Null(archive.WindGridLimitRefusal());
        Assert.Equal(0, WindGridRegistry.Count);
    }

    [Fact]
    public void WindGridLimitRefusal_EntryPastTheByteLimit_RefusesOnTheSize()
    {
        WindGridRegistry.ResetForTests();
        byte[] sample = Grib2ReaderTests.LoadSample();
        string hash = WindGridRegistry.Register(sample);
        byte[] archiveBytes = ReplaceEntry(
            RecordingArchiveWriter.WriteToBytes(CreateGridRecording(hash)),
            RecordingArchive.WindGridEntryName(hash),
            Brotli(PastTheByteLimit(sample))
        );
        WindGridRegistry.ResetForTests();

        using var archive = RecordingArchive.Open(new MemoryStream(archiveBytes));

        Assert.Equal($"Recording refused: wind grid {hash[..16]}… is larger than 524,288 bytes.", archive.WindGridLimitRefusal());
        Assert.Equal(0, WindGridRegistry.Count);
    }

    [Fact]
    public void WindGridLimitRefusal_EntryThatIsNotBrotli_IsNoneAndLeftForTheLoadToSkip()
    {
        WindGridRegistry.ResetForTests();
        string hash = WindGridRegistry.Register(Grib2ReaderTests.LoadSample());
        byte[] corrupt = ReplaceEntry(
            RecordingArchiveWriter.WriteToBytes(CreateGridRecording(hash)),
            RecordingArchive.WindGridEntryName(hash),
            Grib2ReaderTests.LoadSample()
        );
        WindGridRegistry.ResetForTests();

        using var archive = RecordingArchive.Open(new MemoryStream(corrupt));

        Assert.Null(archive.WindGridLimitRefusal());
        Assert.Equal(0, WindGridRegistry.Count);
    }

    /// <summary><paramref name="grid"/> with a run of zeros after it: one byte past the limit, and highly compressible.</summary>
    private static byte[] PastTheByteLimit(byte[] grid) => [.. grid, .. new byte[WindGridRegistry.MaxGridBytes + 1 - grid.Length]];

    /// <summary>
    /// An archive whose weather names each of <paramref name="grids"/>, each written once as its own entry; the registry is
    /// left empty.
    /// </summary>
    private static byte[] WriteMultiGridRecording(List<byte[]> grids)
    {
        WindGridRegistry.ResetForTests();
        // Pinned while the archive is written: the writer reads each grid from the registry, which keeps only eight unpinned.
        List<IDisposable> pins = [.. grids.Select(grid => WindGridRegistry.RegisterAndPin(grid, out _))];
        try
        {
            List<string> hashes = [.. grids.Select(grid => WindGridRegistry.HashOf(grid))];
            SessionRecording recording = CreateGridRecording(hashes[0]);
            recording.Actions.AddRange(
                hashes.Select((hash, i) => new RecordedWeatherChange(10 + i, WindGridRegistryTests.LiveWeatherJson(hash), false))
            );
            return RecordingArchiveWriter.WriteToBytes(recording);
        }
        finally
        {
            pins.ForEach(pin => pin.Dispose());
            WindGridRegistry.ResetForTests();
        }
    }

    /// <summary>A copy of the archive whose manifest lists <paramref name="hashes"/> as its wind grids.</summary>
    private static byte[] WithManifestWindGridHashes(byte[] archiveBytes, IEnumerable<string> hashes)
    {
        JsonObject manifest;
        using (var zip = new ZipArchive(new MemoryStream(archiveBytes), ZipArchiveMode.Read))
        using (Stream read = zip.GetEntry("manifest.json")!.Open())
        {
            manifest = JsonNode.Parse(read)!.AsObject();
        }

        string key = manifest
            .Select(pair => pair.Key)
            .Single(name => name.Equals(nameof(RecordingManifest.WindGridHashes), StringComparison.OrdinalIgnoreCase));
        manifest[key] = new JsonArray([.. hashes.Select(hash => JsonValue.Create(hash))]);
        return ReplaceEntry(archiveBytes, "manifest.json", Encoding.UTF8.GetBytes(manifest.ToJsonString()));
    }

    /// <summary>A recording whose initial weather and two recorded weather changes all fly the grid <paramref name="hash"/>.</summary>
    private static SessionRecording CreateGridRecording(string hash)
    {
        SessionRecording template = CreateTestRecording(snapshotCount: 2, scenarioSidecarJson: null);
        string weatherJson = WindGridRegistryTests.LiveWeatherJson(hash);
        return new SessionRecording
        {
            Version = template.Version,
            ScenarioJson = template.ScenarioJson,
            RngSeed = template.RngSeed,
            WeatherJson = weatherJson,
            Actions = [.. template.Actions, new RecordedWeatherChange(4, weatherJson, false), new RecordedWeatherChange(9, weatherJson, false)],
            TotalElapsedSeconds = template.TotalElapsedSeconds,
            Snapshots = template.Snapshots,
            ScenarioName = template.ScenarioName,
            ScenarioId = template.ScenarioId,
            ArtccId = template.ArtccId,
            RecordedAtUtc = template.RecordedAtUtc,
            RecordedBy = template.RecordedBy,
        };
    }

    private static byte[] Brotli(byte[] data)
    {
        using var output = new MemoryStream();
        using (var brotli = new BrotliStream(output, CompressionLevel.Optimal, leaveOpen: true))
        {
            brotli.Write(data);
        }

        return output.ToArray();
    }

    /// <summary>A copy of the archive with <paramref name="entryName"/>'s content replaced by <paramref name="content"/>.</summary>
    private static byte[] ReplaceEntry(byte[] archiveBytes, string entryName, byte[] content)
    {
        using var source = new ZipArchive(new MemoryStream(archiveBytes), ZipArchiveMode.Read);
        using var output = new MemoryStream();
        using (var dest = new ZipArchive(output, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (ZipArchiveEntry entry in source.Entries)
            {
                using Stream destStream = dest.CreateEntry(entry.FullName, CompressionLevel.NoCompression).Open();
                if (entry.FullName == entryName)
                {
                    destStream.Write(content);
                    continue;
                }

                using Stream sourceStream = entry.Open();
                sourceStream.CopyTo(destStream);
            }
        }

        return output.ToArray();
    }
}
