using Xunit;
using Yaat.Sim.Data;

namespace Yaat.Sim.Tests.Data;

/// <summary>
/// <see cref="ScenarioSidecarFiles.CopyToNewId"/>: a scenario's sidecar copied to a new id in a YAAT source checkout; and
/// <see cref="ScenarioSidecarLoader.ReadText"/>: a carried sidecar's text read as a file is.
/// </summary>
public sealed class ScenarioSidecarFilesTests : IDisposable
{
    private const string SourceText =
        "{\n  \"zeta\": 1,\n  \"activeRunways\": {\n    \"OAK\": [\n      \"30\"\n    ]\n  },\n  \"custom\": \"x\"\n}\n";

    private readonly string _root = Path.Combine(Path.GetTempPath(), "yaat-scenario-sidecar-files-" + Guid.NewGuid().ToString("N"));

    public ScenarioSidecarFilesTests()
    {
        File.WriteAllText(Path.Combine(Directory.CreateDirectory(_root).FullName, "yaat.slnx"), "<Solution />");
        Directory.CreateDirectory(Scenarios);
    }

    private string Scenarios => Path.Combine(_root, "src", "Yaat.Sim", "Data", "ARTCCs", "ZOA", "Scenarios");

    public void Dispose() => Directory.Delete(_root, recursive: true);

    [Fact]
    public void CopyToNewId_CopiesEveryByte_UnknownKeysKept()
    {
        string source = WriteSource("src-1");

        ScenarioSidecarCopyResult result = ScenarioSidecarFiles.CopyToNewId(_root, "ZOA", "src-1", "new-1");

        Assert.Equal(ScenarioSidecarCopyStatus.Copied, result.Status);
        Assert.Equal(File.ReadAllBytes(source), File.ReadAllBytes(PathOf("new-1")));
        Assert.Contains("\"custom\": \"x\"", File.ReadAllText(PathOf("new-1")), StringComparison.Ordinal);
        Assert.Equal(SourceText, File.ReadAllText(source));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("  ")]
    public void CopyToNewId_NoCheckout_NoSource(string? checkout)
    {
        WriteSource("src-2");

        ScenarioSidecarCopyResult result = ScenarioSidecarFiles.CopyToNewId(checkout, "ZOA", "src-2", "new-2");

        Assert.Equal(ScenarioSidecarCopyStatus.NoSource, result.Status);
        Assert.False(File.Exists(PathOf("new-2")));
    }

    [Fact]
    public void CopyToNewId_NotACheckout_NoSource()
    {
        string notACheckout = Path.Combine(_root, "src");

        ScenarioSidecarCopyResult result = ScenarioSidecarFiles.CopyToNewId(notACheckout, "ZOA", "src-3", "new-3");

        Assert.Equal(ScenarioSidecarCopyStatus.NoSource, result.Status);
    }

    [Fact]
    public void CopyToNewId_NoSourceFile_NoSource_WritesNothing()
    {
        ScenarioSidecarCopyResult result = ScenarioSidecarFiles.CopyToNewId(_root, "ZOA", "src-4", "new-4");

        Assert.Equal(ScenarioSidecarCopyStatus.NoSource, result.Status);
        Assert.False(File.Exists(PathOf("new-4")));
    }

    [Fact]
    public void CopyToNewId_TargetExists_LeavesItUntouched()
    {
        WriteSource("src-5");
        const string Existing = "{ \"studentLowestPosition\": \"GND\" }";
        File.WriteAllText(PathOf("new-5"), Existing);

        ScenarioSidecarCopyResult result = ScenarioSidecarFiles.CopyToNewId(_root, "ZOA", "src-5", "new-5");

        Assert.Equal(ScenarioSidecarCopyStatus.TargetExists, result.Status);
        Assert.Equal(Existing, File.ReadAllText(PathOf("new-5")));
    }

    [Fact]
    public void ReadText_EmptyObject_GivesASidecarThatSetsNothing()
    {
        var warnings = new List<string>();

        ScenarioSidecar? sidecar = ScenarioSidecarLoader.ReadText("Test in Room sidecar", "{}", warnings);

        Assert.NotNull(sidecar);
        Assert.Empty(warnings);
        Assert.Null(sidecar.ActiveRunways);
        Assert.Null(sidecar.StudentLowestPosition);
        Assert.Null(sidecar.VfrArrivalGenerators);
        Assert.Null(sidecar.OverflightGenerators);
        Assert.Null(sidecar.LiveSession);
        Assert.Null(sidecar.AircraftGeneratorsEnabled);
        Assert.Null(sidecar.Aircraft);
        const string Json = "{ \"id\": \"a\", \"artccId\": \"ZOA\", \"aircraft\": [] }";
        Assert.Same(Json, ScenarioSidecarMerge.Merge(Json, sidecar, warnings));
    }

    [Fact]
    public void ReadText_ActiveRunways_ReadsThem()
    {
        var warnings = new List<string>();

        ScenarioSidecar? sidecar = ScenarioSidecarLoader.ReadText("Test in Room sidecar", SourceText, warnings);

        Assert.NotNull(sidecar);
        Assert.Empty(warnings);
        Assert.Equal(["30"], sidecar.ActiveRunwayTokens!["OAK"]);
        Assert.NotNull(sidecar.ActiveRunways);
    }

    [Fact]
    public void ReadText_NotJson_GivesNone_AndAWarningNamingTheLabel()
    {
        var warnings = new List<string>();

        ScenarioSidecar? sidecar = ScenarioSidecarLoader.ReadText("Test in Room sidecar", "{ not json", warnings);

        Assert.Null(sidecar);
        Assert.Contains(warnings, warning => warning.StartsWith("Test in Room sidecar", StringComparison.Ordinal));
    }

    private string WriteSource(string id)
    {
        string path = Path.Combine(Scenarios, id + ".json");
        File.WriteAllText(path, SourceText);
        return path;
    }

    private string PathOf(string id) => ScenarioSidecarWriter.Resolve(new ScenarioSidecarTarget(_root, "ZOA", id)).Path!;
}
