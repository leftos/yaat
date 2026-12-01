using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using Xunit;
using Yaat.Sim.Data;
using Yaat.Sim.Pilot;
using Yaat.Sim.Scenarios;
using Yaat.Sim.Simulation;

namespace Yaat.Sim.Tests.Data;

/// <summary>
/// <see cref="ScenarioSidecarWriter.Write"/>: a scenario sidecar written into a YAAT source checkout, editing only the keys
/// it owns, read back by <see cref="ScenarioSidecarLoader"/>.
/// </summary>
public sealed class ScenarioSidecarWriterTests : IDisposable
{
    private const string Golden =
        "{\n  \"activeRunways\": {\n    \"OAK\": [\n      \"28L\",\n      \"28R\"\n    ]\n  },\n  \"studentLowestPosition\": \"TWR\"\n}\n";

    private const string ZetaFile = "{\n  \"zeta\": 1,\n  \"activeRunways\": {\n    \"OAK\": [\n      \"30\"\n    ]\n  },\n  \"custom\": \"x\"\n}\n";

    private const string ZetaWritten =
        "{\n  \"zeta\": 1,\n  \"activeRunways\": {\n    \"OAK\": [\n      \"28R\"\n    ]\n  },\n"
        + "  \"custom\": \"x\",\n  \"studentLowestPosition\": \"TWR\"\n}\n";

    private static readonly JsonSerializerOptions WriterOptions = new()
    {
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        NewLine = "\n",
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    private static readonly DateTime OldStamp = new(2000, 1, 1, 0, 0, 0, DateTimeKind.Utc);

    private static readonly ScenarioSidecar Tower = new() { StudentLowestPosition = AtcPositionLevel.Tower };

    private readonly string _root = Path.Combine(Path.GetTempPath(), "yaat-scenario-sidecar-writer-" + Guid.NewGuid().ToString("N"));

    public ScenarioSidecarWriterTests()
    {
        File.WriteAllText(Path.Combine(Directory.CreateDirectory(_root).FullName, "yaat.slnx"), "<Solution />");
        Directory.CreateDirectory(Path.Combine(Artccs, "ZOA"));
    }

    private string Artccs => Path.Combine(_root, "src", "Yaat.Sim", "Data", "ARTCCs");

    private string Scenarios => Path.Combine(Artccs, "ZOA", "Scenarios");

    public void Dispose() => Directory.Delete(_root, recursive: true);

    [Fact]
    public void NewFile_WritesTheGolden()
    {
        ScenarioSidecarWriteResult result = Write(
            "oak-golden",
            new ScenarioSidecar { ActiveRunwayTokens = Runways("28L", "28R"), StudentLowestPosition = AtcPositionLevel.Tower }
        );

        string path = Path.Combine(Scenarios, "oak-golden.json");
        Assert.True(result.Written, result.Message);
        Assert.Equal(path, result.FilePath);
        Assert.Equal(Golden, File.ReadAllText(path));
        ScenarioSidecarLoadResult loaded = ScenarioSidecarLoader.LoadAll(Artccs);
        Assert.Empty(loaded.Warnings);
        ScenarioSidecar sidecar = loaded.Find("ZOA", "oak-golden")!;
        Assert.Equal(["28L", "28R"], sidecar.ActiveRunways!.For("OAK").Select(r => r.ToToken()));
        Assert.Equal(AtcPositionLevel.Tower, sidecar.StudentLowestPosition);
    }

    [Fact]
    public void EveryPart_RoundTrips()
    {
        var content = new ScenarioSidecar
        {
            ActiveRunwayTokens = Runways("28L", "28R"),
            StudentLowestPosition = AtcPositionLevel.Tower,
            LiveSession = true,
            VfrArrivalGenerators =
            [
                new VfrArrivalGeneratorConfig
                {
                    Id = "vfr-1",
                    BearingFrom = 90,
                    BearingTo = 180,
                },
            ],
            OverflightGenerators = [new OverflightGeneratorConfig { Id = "ovf-1", AltitudeMin = 5500 }],
            AircraftGeneratorsEnabled = new Dictionary<string, bool> { ["ifr-1"] = false },
            Aircraft = new Dictionary<string, ScenarioSidecarAircraft>
            {
                ["01HZY3K8Q0"] = new() { YaatTaxiSeconds = 90, YaatRpoNote = "note" },
            },
        };

        Assert.True(Write("every-part", content).Written);

        ScenarioSidecarLoadResult loaded = ScenarioSidecarLoader.LoadAll(Artccs);
        Assert.Empty(loaded.Warnings);
        ScenarioSidecar read = loaded.Find("ZOA", "every-part")!;
        Assert.Equal(ActiveRunwayListParser.ToTokenLists(content.ActiveRunways!), ActiveRunwayListParser.ToTokenLists(read.ActiveRunways!));
        Assert.Equal(AtcPositionLevel.Tower, read.StudentLowestPosition);
        Assert.True(read.LiveSession);
        Assert.Equal(
            JsonSerializer.Serialize(content.VfrArrivalGenerators, WriterOptions),
            JsonSerializer.Serialize(read.VfrArrivalGenerators, WriterOptions)
        );
        Assert.Equal(
            JsonSerializer.Serialize(content.OverflightGenerators, WriterOptions),
            JsonSerializer.Serialize(read.OverflightGenerators, WriterOptions)
        );
        Assert.Equal(content.AircraftGeneratorsEnabled, read.AircraftGeneratorsEnabled!);
        ScenarioSidecarAircraft aircraft = Assert.Single(read.Aircraft!).Value;
        Assert.Equal("01HZY3K8Q0", Assert.Single(read.Aircraft!).Key);
        Assert.Equal(90, aircraft.YaatTaxiSeconds);
        Assert.Equal("note", aircraft.YaatRpoNote);
    }

    [Fact]
    public void ExistingFile_KeepsOtherKeysAndOrder()
    {
        string path = Existing("zeta", ZetaFile);

        ScenarioSidecarWriteResult result = Write(
            "zeta",
            new ScenarioSidecar { ActiveRunwayTokens = Runways("28R"), StudentLowestPosition = AtcPositionLevel.Tower }
        );

        Assert.True(result.Written, result.Message);
        Assert.Equal(ZetaWritten, File.ReadAllText(path));
    }

    [Fact]
    public void ExistingFile_Crlf_StaysCrlf()
    {
        string path = Existing("zeta", Crlf(ZetaFile));

        ScenarioSidecarWriteResult result = Write(
            "zeta",
            new ScenarioSidecar { ActiveRunwayTokens = Runways("28R"), StudentLowestPosition = AtcPositionLevel.Tower }
        );

        Assert.True(result.Written, result.Message);
        Assert.Equal(Crlf(ZetaWritten), File.ReadAllText(path));
    }

    [Fact]
    public void NullPart_KeepsItsKeyByteForByte()
    {
        const string Generators = "[ { \"id\": \"vfr-1\",   \"bearingFrom\": 90 },\n      42 ]";
        string before = "{\n  \"vfrArrivalGenerators\": " + Generators + ",\n  \"custom\": \"x\"";
        string path = Existing("kept", before + "\n}\n");

        ScenarioSidecarWriteResult result = Write("kept", new ScenarioSidecar { ActiveRunwayTokens = Runways("28L") });

        Assert.True(result.Written, result.Message);
        string appended = ",\n  \"activeRunways\": {\n    \"OAK\": [\n      \"28L\"\n    ]\n  }";
        Assert.Equal(before + appended + "\n}\n", File.ReadAllText(path));
    }

    [Fact]
    public void RemoveKeys_RemovesOnlyTheNamedKeys()
    {
        string path = Existing(
            "removed",
            "{\n  \"activeRunways\": {\n    \"OAK\": [\n      \"30\"\n    ]\n  },\n  \"custom\": \"x\",\n  \"liveSession\": true\n}\n"
        );

        ScenarioSidecarWriteResult result = Write("removed", new ScenarioSidecar(), "activeRunways");

        Assert.True(result.Written, result.Message);
        Assert.Equal("{\n  \"custom\": \"x\",\n  \"liveSession\": true\n}\n", File.ReadAllText(path));
    }

    [Fact]
    public void AllOwnedKeysRemoved_WritesAnEmptyObject()
    {
        string path = Existing("emptied", "{\n  \"activeRunways\": {\n    \"OAK\": [\n      \"30\"\n    ]\n  }\n}\n");

        ScenarioSidecarWriteResult result = Write("emptied", new ScenarioSidecar(), "activeRunways");

        Assert.True(result.Written, result.Message);
        Assert.True(File.Exists(path));
        Assert.Equal("{\n}\n", File.ReadAllText(path));
    }

    [Fact]
    public void RemoveKeys_UnknownName_Throws()
    {
        string path = Existing("throws", "{ \"activeRunways\": ");

        Assert.Throws<ArgumentException>(() => Write("throws", new ScenarioSidecar(), "custom"));
        Assert.Equal("{ \"activeRunways\": ", File.ReadAllText(path));
    }

    [Fact]
    public void RemoveKeys_NamedPartAlsoSet_Throws()
    {
        string path = Existing("throws", "{ \"activeRunways\": ");

        Assert.Throws<ArgumentException>(() => Write("throws", new ScenarioSidecar { LiveSession = true }, "liveSession"));
        Assert.Equal("{ \"activeRunways\": ", File.ReadAllText(path));
    }

    [Fact]
    public void NothingToWrite_NoFile_CreatesNothing()
    {
        ScenarioSidecarWriteResult result = Write("nothing", new ScenarioSidecar());

        Assert.Equal(ScenarioSidecarWriteStatus.Unchanged, result.Status);
        Assert.False(File.Exists(Path.Combine(Scenarios, "nothing.json")));
    }

    [Fact]
    public void SameContent_Unchanged()
    {
        var content = new ScenarioSidecar { ActiveRunwayTokens = Runways("28L", "28R"), StudentLowestPosition = AtcPositionLevel.Tower };
        Assert.True(Write("same", content).Written);
        string path = Path.Combine(Scenarios, "same.json");
        byte[] before = File.ReadAllBytes(path);
        DateTime writtenAt = File.GetLastWriteTimeUtc(path);

        ScenarioSidecarWriteResult result = Write("same", content);

        Assert.Equal(ScenarioSidecarWriteStatus.Unchanged, result.Status);
        Assert.Equal(before, File.ReadAllBytes(path));
        Assert.Equal(writtenAt, File.GetLastWriteTimeUtc(path));
    }

    [Fact]
    public void NotACheckout_RefusesAndWritesNothing()
    {
        File.Delete(Path.Combine(_root, "yaat.slnx"));

        ScenarioSidecarWriteResult result = Write("refused", new ScenarioSidecar { LiveSession = true });

        Assert.Equal(ScenarioSidecarWriteStatus.NotACheckout, result.Status);
        Assert.Null(result.FilePath);
        Assert.Equal(ScenarioSidecarWriter.NotACheckoutMessage, result.Message);
        Assert.False(Directory.Exists(Scenarios));
    }

    [Theory]
    [InlineData(null, "oak")]
    [InlineData("ZOA", " ")]
    public void BlankIds_UnknownScenario(string? artccId, string? scenarioId)
    {
        ScenarioSidecarWriteResult result = ScenarioSidecarWriter.Write(
            new ScenarioSidecarTarget(_root, artccId, scenarioId),
            new ScenarioSidecar { LiveSession = true },
            [],
            ScenarioFileStamp.Absent
        );

        Assert.Equal(ScenarioSidecarWriteStatus.UnknownScenario, result.Status);
        Assert.Null(result.FilePath);
        Assert.Equal("Writing the scenario sidecar needs the scenario's ARTCC and id.", result.Message);
        Assert.False(Directory.Exists(Scenarios));
    }

    [Theory]
    [InlineData("../../x")]
    [InlineData("a/b")]
    [InlineData("a\\b")]
    public void Write_IdWithPathSeparators_RefusedAndWritesNothing(string scenarioId)
    {
        ScenarioSidecarWriteResult result = Write(scenarioId, new ScenarioSidecar { LiveSession = true });

        Assert.Equal(ScenarioSidecarWriteStatus.UnknownScenario, result.Status);
        Assert.Null(result.FilePath);
        Assert.Equal("Writing the scenario sidecar needs the scenario's ARTCC and id.", result.Message);
        Assert.False(Directory.Exists(Scenarios));
        Assert.Equal(["yaat.slnx"], Directory.GetFiles(_root).Select(Path.GetFileName));
    }

    [Fact]
    public void RemoveKeys_KeyTheFileLacks_Unchanged()
    {
        const string Text = "{\n  \"custom\": \"x\"\n}\n";
        string path = Existing("lacks", Text);

        ScenarioSidecarWriteResult result = Write("lacks", new ScenarioSidecar(), "activeRunways");

        Assert.Equal(ScenarioSidecarWriteStatus.Unchanged, result.Status);
        Assert.Equal(Text, File.ReadAllText(path));
    }

    [Fact]
    public void RemoveOnlyKeyAndSetAnother_WritesOnlyTheNewKey()
    {
        string path = Existing("swap", "{\n  \"activeRunways\": {\n    \"OAK\": [\n      \"30\"\n    ]\n  }\n}\n");

        ScenarioSidecarWriteResult result = Write("swap", new ScenarioSidecar { StudentLowestPosition = AtcPositionLevel.Tower }, "activeRunways");

        Assert.True(result.Written, result.Message);
        Assert.Equal("{\n  \"studentLowestPosition\": \"TWR\"\n}\n", File.ReadAllText(path));
    }

    [Fact]
    public void UnparseableFile_RefusedUntouched() => AssertRefusedUntouched("{ \"activeRunways\": ", "is not valid JSON");

    [Fact]
    public void DuplicateKey_RefusedUntouched() =>
        AssertRefusedUntouched("{ \"activeRunways\": { \"OAK\": [\"30\"] }, \"activeRunways\": { \"OAK\": [\"28L\"] } }", "is not valid JSON");

    [Fact]
    public void CaseVariantOwnedKey_RefusedUntouched() =>
        AssertRefusedUntouched("{ \"ActiveRunways\": { \"OAK\": [\"30\"] } }", "spells ActiveRunways where the editor writes activeRunways");

    [Fact]
    public void CaseVariantFileName_EditedInPlace()
    {
        string path = Existing("01abc", "{\n  \"custom\": 1\n}\n");

        ScenarioSidecarWriteResult result = ScenarioSidecarWriter.Write(
            new ScenarioSidecarTarget(_root, "ZOA", "01ABC"),
            new ScenarioSidecar { StudentLowestPosition = AtcPositionLevel.Tower },
            [],
            ScenarioFileStamp.OfFile(path)
        );

        Assert.True(result.Written, result.Message);
        Assert.Equal(path, Assert.Single(Directory.GetFiles(Scenarios)));
        Assert.Equal(path, result.FilePath);
        Assert.Equal("{\n  \"custom\": 1,\n  \"studentLowestPosition\": \"TWR\"\n}\n", File.ReadAllText(path));
    }

    [Fact]
    public void NoneAirport_RoundTripsAsEmptyList()
    {
        var tokens = new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal) { ["OAK"] = [], ["SFO"] = ["28L", "28R"] };

        ScenarioSidecarWriteResult result = Write("none-beside", new ScenarioSidecar { ActiveRunwayTokens = tokens });

        string path = Path.Combine(Scenarios, "none-beside.json");
        Assert.True(result.Written, result.Message);
        const string expected = "{\n  \"activeRunways\": {\n    \"OAK\": [],\n    \"SFO\": [\n      \"28L\",\n      \"28R\"\n    ]\n  }\n}\n";
        Assert.Equal(expected, File.ReadAllText(path));
        ScenarioSidecarLoadResult loaded = ScenarioSidecarLoader.LoadAll(Artccs);
        Assert.Empty(loaded.Warnings);
        ScenarioSidecar read = loaded.Find("ZOA", "none-beside")!;
        Assert.Empty(read.ActiveRunwayTokens!["OAK"]);
        Assert.Equal(["28L", "28R"], read.ActiveRunwayTokens["SFO"]);
        Assert.Empty(read.ActiveRunways!.For("OAK"));
        Assert.Equal(ScenarioSidecarWriteStatus.Unchanged, Write("none-beside", read).Status);
        Assert.Equal(expected, File.ReadAllText(path));
    }

    [Fact]
    public void NoneOnly_WritesEmptyList()
    {
        var tokens = new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal) { ["OAK"] = [] };

        ScenarioSidecarWriteResult result = Write("none-only", new ScenarioSidecar { ActiveRunwayTokens = tokens });

        Assert.True(result.Written, result.Message);
        Assert.Equal("{\n  \"activeRunways\": {\n    \"OAK\": []\n  }\n}\n", File.ReadAllText(Path.Combine(Scenarios, "none-only.json")));
    }

    private static string Crlf(string text) => text.Replace("\n", "\r\n", StringComparison.Ordinal);

    [Fact]
    public void StaleStamp_RefusedBeforeTheFirstByte()
    {
        string path = Existing("stale", ZetaFile);
        File.SetLastWriteTimeUtc(path, OldStamp);
        byte[] before = File.ReadAllBytes(path);

        ScenarioSidecarWriteResult result = WriteExpecting("stale", Tower, ScenarioFileStamp.Of(Golden));

        Assert.Equal(ScenarioSidecarWriteStatus.ChangedOnDisk, result.Status);
        Assert.Equal(ScenarioFileStamp.Of(ZetaFile), result.Stamp);
        Assert.Equal(path, result.FilePath);
        Assert.Equal(before, File.ReadAllBytes(path));
        Assert.Equal(OldStamp, File.GetLastWriteTimeUtc(path));
    }

    [Fact]
    public void FilePresent_AbsentExpected_Refused()
    {
        string path = Existing("present", ZetaFile);
        File.SetLastWriteTimeUtc(path, OldStamp);

        ScenarioSidecarWriteResult result = WriteExpecting("present", Tower, ScenarioFileStamp.Absent);

        Assert.Equal(ScenarioSidecarWriteStatus.ChangedOnDisk, result.Status);
        Assert.Equal(ScenarioFileStamp.Of(ZetaFile), result.Stamp);
        Assert.Equal(ZetaFile, File.ReadAllText(path));
        Assert.Equal(OldStamp, File.GetLastWriteTimeUtc(path));
    }

    [Fact]
    public void NoFile_StampExpected_Refused()
    {
        ScenarioSidecarWriteResult result = WriteExpecting("gone", Tower, ScenarioFileStamp.Of(ZetaFile));

        Assert.Equal(ScenarioSidecarWriteStatus.ChangedOnDisk, result.Status);
        Assert.Equal(ScenarioFileStamp.Absent, result.Stamp);
        Assert.False(File.Exists(Path.Combine(Scenarios, "gone.json")));
    }

    [Fact]
    public void MatchingStamp_Writes_ReturnsTheWrittenTextsStamp()
    {
        string path = Existing("zeta", ZetaFile);

        ScenarioSidecarWriteResult result = WriteExpecting("zeta", Tower, ScenarioFileStamp.Of(ZetaFile));

        Assert.True(result.Written, result.Message);
        Assert.Equal(ScenarioFileStamp.Of(File.ReadAllText(path)), result.Stamp);
        Assert.NotEqual(ScenarioFileStamp.Of(ZetaFile), result.Stamp);
    }

    [Fact]
    public void NoFile_AbsentExpected_Creates_ReturnsTheWrittenTextsStamp()
    {
        ScenarioSidecarWriteResult result = WriteExpecting("fresh", Tower, ScenarioFileStamp.Absent);

        Assert.True(result.Written, result.Message);
        Assert.Equal(ScenarioFileStamp.Of(File.ReadAllText(Path.Combine(Scenarios, "fresh.json"))), result.Stamp);
    }

    [Fact]
    public void BomOnlyDifference_StillMatches()
    {
        string path = Path.Combine(Directory.CreateDirectory(Scenarios).FullName, "bom.json");
        File.WriteAllText(path, ZetaFile, new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));

        ScenarioSidecarWriteResult result = WriteExpecting("bom", Tower, ScenarioFileStamp.Of(ZetaFile));

        Assert.True(result.Written, result.Message);
    }

    [Fact]
    public void LineEndingDifference_Refused()
    {
        string path = Existing("crlf", Crlf(ZetaFile));

        ScenarioSidecarWriteResult result = WriteExpecting("crlf", Tower, ScenarioFileStamp.Of(ZetaFile));

        Assert.Equal(ScenarioSidecarWriteStatus.ChangedOnDisk, result.Status);
        Assert.Equal(Crlf(ZetaFile), File.ReadAllText(path));
    }

    [Fact]
    public void Unchanged_ReturnsTheCurrentStamp()
    {
        string path = Existing("golden", Golden);
        var content = new ScenarioSidecar { ActiveRunwayTokens = Runways("28L", "28R"), StudentLowestPosition = AtcPositionLevel.Tower };

        ScenarioSidecarWriteResult result = WriteExpecting("golden", content, ScenarioFileStamp.Of(Golden));

        Assert.Equal(ScenarioSidecarWriteStatus.Unchanged, result.Status);
        Assert.Equal(ScenarioFileStamp.OfFile(path), result.Stamp);
    }

    [Fact]
    public void NothingToWrite_NoFile_UnchangedWithAbsent()
    {
        ScenarioSidecarWriteResult result = WriteExpecting("nothing", new ScenarioSidecar(), ScenarioFileStamp.Absent);

        Assert.Equal(ScenarioSidecarWriteStatus.Unchanged, result.Status);
        Assert.Equal(ScenarioFileStamp.Absent, result.Stamp);
    }

    [Fact]
    public void FileCreatedAfterResolve_RefusedAsChangedOnDisk()
    {
        var target = new ScenarioSidecarTarget(_root, "ZOA", "late");
        ScenarioSidecarResolve resolved = ScenarioSidecarWriter.Resolve(target);
        Assert.False(File.Exists(resolved.Path));
        Directory.CreateDirectory(Scenarios);
        File.WriteAllText(resolved.Path!, "{}\n");

        ScenarioSidecarWriteResult result = ScenarioSidecarWriter.Write(target, Tower, [], ScenarioFileStamp.Absent);

        Assert.Equal(ScenarioSidecarWriteStatus.ChangedOnDisk, result.Status);
        Assert.Equal(ScenarioFileStamp.Of("{}\n"), result.Stamp);
        Assert.Equal("{}\n", File.ReadAllText(resolved.Path!));
    }

    [Fact]
    public void CreateNew_FileAlreadyThere_RefusedAsChangedOnDisk_Untouched()
    {
        string path = Existing("raced", ZetaFile);
        File.SetLastWriteTimeUtc(path, OldStamp);
        byte[] before = File.ReadAllBytes(path);

        ScenarioSidecarWriteResult result = ScenarioSidecarWriter.CreateNew(path, "raced.json", Tower, ScenarioFileStamp.Absent);

        Assert.Equal(ScenarioSidecarWriteStatus.ChangedOnDisk, result.Status);
        Assert.Equal(ScenarioFileStamp.Of(ZetaFile), result.Stamp);
        Assert.Equal(before, File.ReadAllBytes(path));
        Assert.Equal(OldStamp, File.GetLastWriteTimeUtc(path));
        Assert.Equal(path, Assert.Single(Directory.GetFiles(Scenarios)));
    }

    private static Dictionary<string, IReadOnlyList<string>> Runways(params string[] tokens) => new(StringComparer.Ordinal) { ["OAK"] = [.. tokens] };

    // Writes with the stamp of the file as it is now, as a caller that just read it would.
    private ScenarioSidecarWriteResult Write(string scenarioId, ScenarioSidecar content, params string[] removeKeys)
    {
        var target = new ScenarioSidecarTarget(_root, "ZOA", scenarioId);
        string stamp = ScenarioSidecarWriter.Resolve(target).Path is { } path ? ScenarioFileStamp.OfFile(path) : ScenarioFileStamp.Absent;
        return ScenarioSidecarWriter.Write(target, content, removeKeys, stamp);
    }

    private ScenarioSidecarWriteResult WriteExpecting(string scenarioId, ScenarioSidecar content, string expectedStamp) =>
        ScenarioSidecarWriter.Write(new ScenarioSidecarTarget(_root, "ZOA", scenarioId), content, [], expectedStamp);

    private string Existing(string scenarioId, string text)
    {
        string path = Path.Combine(Directory.CreateDirectory(Scenarios).FullName, scenarioId + ".json");
        File.WriteAllText(path, text);
        return path;
    }

    private void AssertRefusedUntouched(string text, string reason)
    {
        string path = Existing("refused", text);

        ScenarioSidecarWriteResult result = Write("refused", new ScenarioSidecar { ActiveRunwayTokens = Runways("28L"), LiveSession = true });

        Assert.Equal(ScenarioSidecarWriteStatus.UnreadableSidecar, result.Status);
        Assert.StartsWith("src/Yaat.Sim/Data/ARTCCs/ZOA/Scenarios/refused.json ", result.Message, StringComparison.Ordinal);
        Assert.Contains(reason, result.Message, StringComparison.Ordinal);
        Assert.EndsWith("; it was left untouched.", result.Message, StringComparison.Ordinal);
        Assert.Equal(text, File.ReadAllText(path));
    }
}
