using System.IO.Compression;
using System.Text.Json;
using System.Text.Json.Nodes;
using Xunit;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Simulation;
using Yaat.Sim.Simulation.Snapshots;

namespace Yaat.Sim.Tests.Simulation;

/// <summary>
/// The surgical upgrader migrates recorded snapshots to the current schema by transforming JSON in
/// place — never by re-simulating. Each test asserts the schema bumps AND a distinctive recorded field
/// (aircraft altitude) is preserved byte-for-byte, which is what proves no re-simulation happened.
/// </summary>
public class RecordingSchemaUpgraderTests
{
    private const double DistinctiveAltitude = 12345.0;
    private const int CurrentVersion = SnapshotSchemaMigrator.CurrentSchemaVersion;

    /// <summary>The last snapshot schema before CTO and LUAW took a runway.</summary>
    private const int PreCtoRunwayGrammarVersion = 41;

    /// <summary>The last snapshot schema before consolidation moved to CONS / CONS+ and CON became a contact alias.</summary>
    private const int PreConsVerbVersion = 65;

    /// <summary>The last snapshot schema before a shadow spawn state carried the pilot's filed altitude.</summary>
    private const int PreFiledCruiseAltitudeVersion = 54;

    // A snapshot pinned at schema 3 with an empty filed aircraft type — the 3→4 migration seeds the
    // filed type from the top-level type, so a correct surgical upgrade produces FlightPlan.AircraftType
    // == "B738" while leaving Altitude untouched.
    private static StateSnapshotDto SnapshotAtV3()
    {
        AircraftSnapshotDto aircraft = new AircraftState
        {
            Callsign = "AAL1",
            AircraftType = "B738",
            Altitude = DistinctiveAltitude,
        }.ToSnapshot();

        return new StateSnapshotDto
        {
            SchemaVersion = 3,
            ElapsedSeconds = 5,
            Rng = new RngState(1, 2, 3, 4),
            Aircraft = [aircraft],
            Scenario = MinimalScenario(5),
        };
    }

    private static ScenarioSnapshotDto MinimalScenario(double elapsed) =>
        new()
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
        };

    private static SessionRecording RecordingWith(StateSnapshotDto state) =>
        new()
        {
            Version = 2,
            ScenarioJson = "{}",
            RngSeed = 42,
            Actions = [],
            TotalElapsedSeconds = 5,
            Snapshots =
            [
                new TimedSnapshot
                {
                    ElapsedSeconds = state.ElapsedSeconds,
                    ActionIndex = 0,
                    State = state,
                },
            ],
        };

    private static void AssertMigratedAircraft(StateSnapshotDto snapshot)
    {
        Assert.Equal(CurrentVersion, snapshot.SchemaVersion);
        AircraftSnapshotDto aircraft = Assert.Single(snapshot.Aircraft);
        Assert.Equal("B738", aircraft.FlightPlan.AircraftType); // 3→4 seed applied
        Assert.Equal(DistinctiveAltitude, aircraft.Altitude); // preserved — NOT re-simulated
    }

    [Fact]
    public void Upgrade_NonZipSessionRecording_MigratesSnapshotsInPlace()
    {
        byte[] json = JsonSerializer.SerializeToUtf8Bytes(RecordingWith(SnapshotAtV3()), RecordingJsonOptions.Default);
        byte[] input = RecordingCompression.Compress(json);

        RecordingUpgradeResult result = RecordingSchemaUpgrader.Upgrade(input);

        Assert.True(result.Changed);
        Assert.False(result.NeedsResimulation);
        SessionRecording? upgraded = JsonSerializer.Deserialize<SessionRecording>(
            RecordingCompression.Decompress(result.Output),
            RecordingJsonOptions.Default
        );
        AssertMigratedAircraft(upgraded!.Snapshots![0].State);
    }

    [Fact]
    public void Upgrade_V4Archive_MigratesSnapshotsAndPreservesOtherEntries()
    {
        byte[] input = BuildArchiveWithLayout(SnapshotAtV3());

        RecordingUpgradeResult result = RecordingSchemaUpgrader.Upgrade(input);

        Assert.True(result.Changed);
        Assert.False(result.NeedsResimulation);
        using var archive = RecordingArchive.Open(new MemoryStream(result.Output));
        AssertMigratedAircraft(archive.ReadSnapshot(0));
        // The unrelated layout entry survives the surgical rewrite verbatim.
        Assert.Equal("KOAK", archive.ReadLayout("KOAK").AirportId);
    }

    [Fact]
    public void Upgrade_V4Archive_KeepsTheScenarioSidecarEntryVerbatim()
    {
        const string Sidecar = """{ "activeRunways": { "OAK": ["D28R", "A28L"] } }""";
        byte[] input = BuildArchive(SnapshotAtV3(), [], Sidecar);

        RecordingUpgradeResult result = RecordingSchemaUpgrader.Upgrade(input);

        Assert.True(result.Changed);
        using var archive = RecordingArchive.Open(new MemoryStream(result.Output));
        AssertMigratedAircraft(archive.ReadSnapshot(0));
        Assert.Equal(Sidecar, archive.ReadScenarioSidecarJson());
        Assert.Equal(ReadEntry(input, "scenario-sidecar.json.br"), ReadEntry(result.Output, "scenario-sidecar.json.br"));
    }

    [Fact]
    public void Upgrade_NestedBugReportBundle_MigratesInnerArchiveAndPreservesLogs()
    {
        byte[] innerArchive = BuildArchiveWithLayout(SnapshotAtV3());
        byte[] bundle = BuildBundle(innerArchive, ("logs/yaat-server.log", "room-scoped log text"));

        RecordingUpgradeResult result = RecordingSchemaUpgrader.Upgrade(bundle);

        Assert.True(result.Changed);
        Assert.False(result.NeedsResimulation);
        byte[] newInner = ReadEntry(result.Output, "recording.yaat-recording.zip");
        using var archive = RecordingArchive.Open(new MemoryStream(newInner));
        AssertMigratedAircraft(archive.ReadSnapshot(0));
        // The bug-bundle log entry is preserved untouched.
        Assert.Equal("room-scoped log text", System.Text.Encoding.UTF8.GetString(ReadEntry(result.Output, "logs/yaat-server.log")));
    }

    [Fact]
    public void Upgrade_AlreadyCurrentArchive_ReturnsUnchanged()
    {
        var current = new StateSnapshotDto
        {
            ElapsedSeconds = 5,
            Rng = new RngState(1, 2, 3, 4),
            Aircraft = [],
            Scenario = MinimalScenario(5),
        };
        Assert.Equal(CurrentVersion, current.SchemaVersion); // default is current
        byte[] input = RecordingArchiveWriter.WriteToBytes(RecordingWith(current));

        RecordingUpgradeResult result = RecordingSchemaUpgrader.Upgrade(input);

        Assert.False(result.Changed);
        Assert.False(result.NeedsResimulation);
        Assert.Same(input, result.Output);
    }

    [Fact]
    public void Upgrade_V4Archive_RewritesRetiredHseActions_EvenWithoutArtccConfig()
    {
        // No artcc-config entry → no bay qualification possible, but the retired-verb
        // rewrite must still run so every recorded HSE becomes HSA's id form.
        var current = new StateSnapshotDto
        {
            ElapsedSeconds = 5,
            Rng = new RngState(1, 2, 3, 4),
            Aircraft = [],
            Scenario = MinimalScenario(5),
        };
        List<RecordedAction> actions =
        [
            new RecordedCommand(1, "", @"HSE HSTRIP_x a\b", "TS", "c1"),
            new RecordedCommand(2, "", @"HSA HSTRIP_y already\x", "TS", "c1"),
            new RecordedCommand(3, "N1", "HSE HSTRIP_x a; AN 3 RV", "TS", "c1"),
        ];
        byte[] input = BuildArchive(current, actions, null);

        RecordingUpgradeResult result = RecordingSchemaUpgrader.Upgrade(input);

        Assert.True(result.Changed);
        Assert.False(result.NeedsResimulation);
        using var archive = RecordingArchive.Open(new MemoryStream(result.Output));
        var rewritten = archive.ReadActions().Cast<RecordedCommand>().Select(c => c.Command).ToList();
        Assert.Equal([@"HSA HSTRIP_x a\b", @"HSA HSTRIP_y already\x", "HSA HSTRIP_x a; AN 3 RV"], rewritten);
        // Callsign / timing survive the rewrite untouched.
        Assert.Equal("N1", Assert.IsType<RecordedCommand>(archive.ReadActions()[2]).Callsign);

        RecordingUpgradeResult again = RecordingSchemaUpgrader.Upgrade(result.Output);
        Assert.False(again.Changed);
    }

    [Fact]
    public void Upgrade_V4ArchiveBelowV30_RewritesRecordedHoldEfcZeroToNull()
    {
        // Before V30 a hold's Efc of 0 meant "no EFC"; the recorded hold changes must say so as null,
        // exactly as the V30 snapshot migration does, or replaying the actions shows EFC 0000.
        byte[] input = BuildArchive(EmptySnapshotAt(29), HoldChanges(), null);

        RecordingUpgradeResult result = RecordingSchemaUpgrader.Upgrade(input);

        Assert.True(result.Changed);
        using var archive = RecordingArchive.Open(new MemoryStream(result.Output));
        Assert.Equal([null, 1234], RecordedEfcs(archive.ReadActions()));
        Assert.Equal("N1", Assert.IsType<RecordedHoldAnnotationChange>(archive.ReadActions()[0]).Callsign);
    }

    [Fact]
    public void Upgrade_NonZipSessionRecordingBelowV30_RewritesRecordedHoldEfcZeroToNull()
    {
        SessionRecording recording = RecordingWith(EmptySnapshotAt(29));
        recording.Actions.AddRange(HoldChanges());
        byte[] input = RecordingCompression.Compress(JsonSerializer.SerializeToUtf8Bytes(recording, RecordingJsonOptions.Default));

        RecordingUpgradeResult result = RecordingSchemaUpgrader.Upgrade(input);

        Assert.True(result.Changed);
        SessionRecording? upgraded = JsonSerializer.Deserialize<SessionRecording>(
            RecordingCompression.Decompress(result.Output),
            RecordingJsonOptions.Default
        );
        Assert.Equal([null, 1234], RecordedEfcs(upgraded!.Actions));
    }

    [Fact]
    public void Upgrade_V4ArchiveAtV30_KeepsRecordedHoldEfcZero()
    {
        // From V30 on, Efc 0 is a real EFC of 0000 and must survive the upgrade, which lifts the V30 snapshot to the
        // current schema.
        byte[] input = BuildArchive(EmptySnapshotAt(30), HoldChanges(), null);

        RecordingUpgradeResult result = RecordingSchemaUpgrader.Upgrade(input);

        Assert.True(result.Changed);
        using var archive = RecordingArchive.Open(new MemoryStream(result.Output));
        Assert.Equal([0, 1234], RecordedEfcs(archive.ReadActions()));
    }

    [Fact]
    public void Upgrade_V4ArchiveBelowV42_RewritesRecordedCtoToThePreRunwayGrammar()
    {
        // Before V42 a 1-2 digit CTO argument was a heading and CTO/LUAW took no runway (those commands were refused). The
        // upgrade keeps them as recorded: the heading becomes three digits, the runway form text the parser still refuses.
        byte[] input = BuildArchive(EmptySnapshotAt(PreCtoRunwayGrammarVersion), CtoCommands(), null);

        RecordingUpgradeResult result = RecordingSchemaUpgrader.Upgrade(input);

        Assert.True(result.Changed);
        using var archive = RecordingArchive.Open(new MemoryStream(result.Output));
        Assert.Equal(["CTO 028", "CTO RWY 28R", "LUAW RWY 28L", "CTO 330"], RecordedCommandTexts(archive.ReadActions()));

        RecordingUpgradeResult again = RecordingSchemaUpgrader.Upgrade(result.Output);
        Assert.False(again.Changed);
        Assert.Same(result.Output, again.Output);
    }

    [Fact]
    public void Upgrade_V4ArchiveAtCurrentSchema_KeepsRecordedCtoRunway()
    {
        // From V42 on, CTO 28 names runway 28; an archive already at the current schema is left alone.
        byte[] input = BuildArchive(EmptySnapshotAt(CurrentVersion), CtoCommands(), null);

        RecordingUpgradeResult result = RecordingSchemaUpgrader.Upgrade(input);

        Assert.False(result.Changed);
        Assert.Same(input, result.Output);
        using var archive = RecordingArchive.Open(new MemoryStream(result.Output));
        Assert.Equal(["CTO 28", "CTO 28R", "LUAW 28L", "CTO 330"], RecordedCommandTexts(archive.ReadActions()));
    }

    [Fact]
    public void Upgrade_V4ArchiveBelowV66_RewritesRecordedConToCons()
    {
        // Before V66 CON / CON+ consolidated; the upgrade keeps them consolidations under the CONS / CONS+ verbs, after an AS
        // prefix too, and a second upgrade leaves the archive alone.
        byte[] input = BuildArchive(EmptySnapshotAt(PreConsVerbVersion), ConCommands(), null);

        RecordingUpgradeResult result = RecordingSchemaUpgrader.Upgrade(input);

        Assert.True(result.Changed);
        using var archive = RecordingArchive.Open(new MemoryStream(result.Output));
        Assert.Equal(["CONS 1T 1F", "CONS+ 1N 1R", "AS NCT_APP CONS 1T 1F"], RecordedCommandTexts(archive.ReadActions()));

        RecordingUpgradeResult again = RecordingSchemaUpgrader.Upgrade(result.Output);
        Assert.False(again.Changed);
        Assert.Same(result.Output, again.Output);
    }

    [Fact]
    public void Upgrade_V4ArchiveAtCurrentSchema_KeepsRecordedConAsContact()
    {
        // From V66 on, CON is a contact alias; an archive already at the current schema is left alone.
        byte[] input = BuildArchive(EmptySnapshotAt(CurrentVersion), [new RecordedCommand(1, "N1", "CON OAK_TWR", "TS", "c1")], null);

        RecordingUpgradeResult result = RecordingSchemaUpgrader.Upgrade(input);

        Assert.False(result.Changed);
        using var archive = RecordingArchive.Open(new MemoryStream(result.Output));
        Assert.Equal(["CON OAK_TWR"], RecordedCommandTexts(archive.ReadActions()));
    }

    /// <summary>
    /// Before V55 a shadow spawn state carried no pilot filed altitude; the upgrade seeds a recorded shadow spawn state's
    /// <c>FiledCruiseAltitudeFt</c> from its plan altitude, as the V55 snapshot migration does, in an archive and in a
    /// non-zip recording alike.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Upgrade_BelowV55_SeedsARecordedShadowSpawnStatesFiledAltitudeFromItsPlan(bool archive)
    {
        List<RecordedAction> actions = [ShadowSpawnSamples.ShadowSpawnSample()];

        List<RecordedAction> upgraded = archive ? UpgradeArchiveActions(actions) : UpgradeNonZipActions(actions);

        RecordedLiveTrafficSample sample = Assert.IsType<RecordedLiveTrafficSample>(Assert.Single(upgraded));
        Assert.Equal(23000, Assert.IsType<AircraftSnapshotDto>(sample.SpawnState).FiledCruiseAltitudeFt);
    }

    /// <summary>
    /// Before V55 a generated-aircraft spawn carried no pilot filed altitude; the upgrade seeds its aircraft's
    /// <c>FiledCruiseAltitudeFt</c> from its plan altitude, as the V55 snapshot migration does, in an archive and in a
    /// non-zip recording alike.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Upgrade_SeedsAGeneratedSpawnsFiledAltitude(bool archive)
    {
        List<RecordedAction> actions = [ShadowSpawnSamples.GeneratedSpawn(23000)];

        List<RecordedAction> upgraded = archive ? UpgradeArchiveActions(actions) : UpgradeNonZipActions(actions);

        RecordedAircraftSpawn spawn = Assert.IsType<RecordedAircraftSpawn>(Assert.Single(upgraded));
        Assert.Equal(23000, spawn.Aircraft.FiledCruiseAltitudeFt);
    }

    private static List<RecordedAction> UpgradeArchiveActions(List<RecordedAction> actions)
    {
        RecordingUpgradeResult result = RecordingSchemaUpgrader.Upgrade(BuildArchive(EmptySnapshotAt(PreFiledCruiseAltitudeVersion), actions, null));
        Assert.True(result.Changed);
        using var upgraded = RecordingArchive.Open(new MemoryStream(result.Output));
        return [.. upgraded.ReadActions()];
    }

    private static List<RecordedAction> UpgradeNonZipActions(List<RecordedAction> actions)
    {
        SessionRecording recording = RecordingWith(EmptySnapshotAt(PreFiledCruiseAltitudeVersion));
        recording.Actions.AddRange(actions);
        byte[] input = RecordingCompression.Compress(JsonSerializer.SerializeToUtf8Bytes(recording, RecordingJsonOptions.Default));
        RecordingUpgradeResult result = RecordingSchemaUpgrader.Upgrade(input);
        Assert.True(result.Changed);
        return JsonSerializer.Deserialize<SessionRecording>(RecordingCompression.Decompress(result.Output), RecordingJsonOptions.Default)!.Actions;
    }

    private static List<RecordedAction> CtoCommands() =>
        [
            new RecordedCommand(1, "N1", "CTO 28", "TS", "c1"),
            new RecordedCommand(2, "N2", "CTO 28R", "TS", "c1"),
            new RecordedCommand(3, "N3", "LUAW 28L", "TS", "c1"),
            new RecordedCommand(4, "N4", "CTO 330", "TS", "c1"),
        ];

    private static List<RecordedAction> ConCommands() =>
        [
            new RecordedCommand(1, "", "CON 1T 1F", "TS", "c1"),
            new RecordedCommand(2, "", "CON+ 1N 1R", "TS", "c1"),
            new RecordedCommand(3, "", "AS NCT_APP CON 1T 1F", "TS", "c1"),
        ];

    private static List<string> RecordedCommandTexts(IEnumerable<RecordedAction> actions) =>
        [.. actions.Cast<RecordedCommand>().Select(c => c.Command)];

    private static StateSnapshotDto EmptySnapshotAt(int schemaVersion) =>
        new()
        {
            SchemaVersion = schemaVersion,
            ElapsedSeconds = 5,
            Rng = new RngState(1, 2, 3, 4),
            Aircraft = [],
            Scenario = MinimalScenario(5),
        };

    private static List<RecordedAction> HoldChanges() =>
        [
            new RecordedHoldAnnotationChange(
                1,
                "N1",
                new AircraftHoldAnnotationDto
                {
                    Fix = "SUNOL",
                    LegLengthInNm = false,
                    Efc = 0,
                }
            ),
            new RecordedHoldAnnotationChange(
                2,
                "N2",
                new AircraftHoldAnnotationDto
                {
                    Fix = "SUNOL",
                    LegLengthInNm = false,
                    Efc = 1234,
                }
            ),
        ];

    private static List<int?> RecordedEfcs(IEnumerable<RecordedAction> actions) =>
        [.. actions.Cast<RecordedHoldAnnotationChange>().Select(c => c.HoldAnnotation!.Efc)];

    [Fact]
    public void SnapshotJsonWithoutDisconnectCoasts_DeserializesNull_AndTheMigratorKeepsIt()
    {
        // A pre-feature snapshot: the field is not in the JSON at all. It deserializes as null — absent already means
        // an empty coast set — and the migrator has nothing to transform, so the schema version does not move.
        byte[] json = JsonSerializer.SerializeToUtf8Bytes(EmptySnapshotAt(CurrentVersion));
        JsonObject node = JsonNode.Parse(json)!.AsObject();
        Assert.True(node["Scenario"]!.AsObject().Remove("DisconnectCoasts"));

        StateSnapshotDto snapshot = node.Deserialize<StateSnapshotDto>()!;
        Assert.Null(snapshot.Scenario.DisconnectCoasts);

        SnapshotSchemaMigrator.Migrate(snapshot);

        Assert.Null(snapshot.Scenario.DisconnectCoasts);
        Assert.Equal(CurrentVersion, snapshot.SchemaVersion);
    }

    [Fact]
    public void Upgrade_V1RecordingWithoutSnapshots_ReportsNeedsResimulation()
    {
        var v1 = new SessionRecording
        {
            Version = 1,
            ScenarioJson = "{}",
            RngSeed = 42,
            Actions = [],
            TotalElapsedSeconds = 0,
            Snapshots = null,
        };
        byte[] input = RecordingCompression.Compress(JsonSerializer.SerializeToUtf8Bytes(v1, RecordingJsonOptions.Default));

        RecordingUpgradeResult result = RecordingSchemaUpgrader.Upgrade(input);

        Assert.True(result.NeedsResimulation);
        Assert.False(result.Changed);
    }

    // --- fixtures ---

    private static byte[] BuildArchiveWithLayout(StateSnapshotDto snapshot) => BuildArchive(snapshot, [], null);

    private static byte[] BuildArchive(StateSnapshotDto snapshot, List<RecordedAction> actions, string? scenarioSidecarJson)
    {
        using var ms = new MemoryStream();
        using (var writer = new RecordingArchiveWriter(ms))
        {
            writer.WriteScenario("{}");
            writer.WriteScenarioSidecar(scenarioSidecarJson);
            writer.WriteActions(actions);
            writer.WriteSnapshot(0, snapshot.ElapsedSeconds, 0, snapshot);
            writer.WriteLayout(new AirportGroundLayout { AirportId = "KOAK" });
            writer.Finish(
                new RecordingMetadata
                {
                    RngSeed = 42,
                    TotalElapsedSeconds = 5,
                    ScenarioName = "t",
                    ScenarioId = "t-1",
                    ArtccId = "ZOA",
                }
            );
        }

        return ms.ToArray();
    }

    private static byte[] BuildBundle(byte[] innerArchive, params (string Name, string Text)[] extraEntries)
    {
        using var ms = new MemoryStream();
        using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
        {
            ZipArchiveEntry inner = zip.CreateEntry("recording.yaat-recording.zip", CompressionLevel.Optimal);
            using (Stream s = inner.Open())
            {
                s.Write(innerArchive);
            }

            foreach ((string? name, string? text) in extraEntries)
            {
                ZipArchiveEntry entry = zip.CreateEntry(name, CompressionLevel.Optimal);
                using Stream s = entry.Open();
                s.Write(System.Text.Encoding.UTF8.GetBytes(text));
            }
        }

        return ms.ToArray();
    }

    private static byte[] ReadEntry(byte[] zipBytes, string entryName)
    {
        using var ms = new MemoryStream(zipBytes);
        using var zip = new ZipArchive(ms, ZipArchiveMode.Read);
        ZipArchiveEntry entry = zip.GetEntry(entryName) ?? throw new InvalidOperationException($"Entry not found: {entryName}");
        using Stream es = entry.Open();
        using var outMs = new MemoryStream();
        es.CopyTo(outMs);
        return outMs.ToArray();
    }
}
