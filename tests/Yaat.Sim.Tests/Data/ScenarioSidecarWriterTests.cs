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
            new ScenarioSidecar { ActiveRunways = Runways("28L", "28R"), StudentLowestPosition = AtcPositionLevel.Tower }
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
            ActiveRunways = Runways("28L", "28R"),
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
        Assert.Equal(ActiveRunwayListParser.ToTokenLists(content.ActiveRunways), ActiveRunwayListParser.ToTokenLists(read.ActiveRunways!));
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
            new ScenarioSidecar { ActiveRunways = Runways("28R"), StudentLowestPosition = AtcPositionLevel.Tower }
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
            new ScenarioSidecar { ActiveRunways = Runways("28R"), StudentLowestPosition = AtcPositionLevel.Tower }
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

        ScenarioSidecarWriteResult result = Write("kept", new ScenarioSidecar { ActiveRunways = Runways("28L") });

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
        var content = new ScenarioSidecar { ActiveRunways = Runways("28L", "28R"), StudentLowestPosition = AtcPositionLevel.Tower };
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
        ScenarioSidecarWriteResult result = ScenarioSidecarWriter.Write(_root, artccId, scenarioId, new ScenarioSidecar { LiveSession = true }, []);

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
            _root,
            "ZOA",
            "01ABC",
            new ScenarioSidecar { StudentLowestPosition = AtcPositionLevel.Tower },
            []
        );

        Assert.True(result.Written, result.Message);
        Assert.Equal(path, Assert.Single(Directory.GetFiles(Scenarios)));
        Assert.Equal(path, result.FilePath);
        Assert.Equal("{\n  \"custom\": 1,\n  \"studentLowestPosition\": \"TWR\"\n}\n", File.ReadAllText(path));
    }

    private static ActiveRunways Runways(params string[] tokens) =>
        ActiveRunwayListParser.FromTokenLists(new Dictionary<string, List<string>?> { ["OAK"] = [.. tokens] }, "test", []);

    private static string Crlf(string text) => text.Replace("\n", "\r\n", StringComparison.Ordinal);

    private ScenarioSidecarWriteResult Write(string scenarioId, ScenarioSidecar content, params string[] removeKeys) =>
        ScenarioSidecarWriter.Write(_root, "ZOA", scenarioId, content, removeKeys);

    private string Existing(string scenarioId, string text)
    {
        string path = Path.Combine(Directory.CreateDirectory(Scenarios).FullName, scenarioId + ".json");
        File.WriteAllText(path, text);
        return path;
    }

    private void AssertRefusedUntouched(string text, string reason)
    {
        string path = Existing("refused", text);

        ScenarioSidecarWriteResult result = Write("refused", new ScenarioSidecar { ActiveRunways = Runways("28L"), LiveSession = true });

        Assert.Equal(ScenarioSidecarWriteStatus.UnreadableSidecar, result.Status);
        Assert.StartsWith("src/Yaat.Sim/Data/ARTCCs/ZOA/Scenarios/refused.json ", result.Message, StringComparison.Ordinal);
        Assert.Contains(reason, result.Message, StringComparison.Ordinal);
        Assert.EndsWith("; it was left untouched.", result.Message, StringComparison.Ordinal);
        Assert.Equal(text, File.ReadAllText(path));
    }
}
