using System.Text.Json.Nodes;
using Xunit;
using Yaat.Sim.Authoring;
using Yaat.Sim.Data;

namespace Yaat.Sim.Tests.Data;

/// <summary>
/// <see cref="ScenarioSidecarFiles.Merge"/>: a working copy's scenario sidecar read from beside it in the local store;
/// <see cref="ScenarioSidecarFiles.FindBundled"/>: the sidecar YAAT ships for an id; and
/// <see cref="ScenarioSidecarLoader.ReadText"/>: a carried sidecar's text read as a file is.
/// </summary>
public sealed class ScenarioSidecarFilesTests : IDisposable
{
    private const string SourceText =
        "{\n  \"zeta\": 1,\n  \"activeRunways\": {\n    \"OAK\": [\n      \"30\"\n    ]\n  },\n  \"custom\": \"x\"\n}\n";

    private const string CopyText = """{"id": "S1", "artccId": "ZOA", "aircraft": [{"id": "A1", "aircraftId": "N1"}]}""";

    private const string LocalText = "{\n  \"liveSession\": true\n}\n";

    private const string NoPlaceNote = "Sidecar writing is off: the working copy has no place for a sidecar.";

    private readonly string _root = Path.Combine(Path.GetTempPath(), "yaat-scenario-sidecar-files-" + Guid.NewGuid().ToString("N"));

    private readonly LocalScenarioStore _store;

    public ScenarioSidecarFilesTests()
    {
        Directory.CreateDirectory(_root);
        _store = new LocalScenarioStore(StoreRoot);
    }

    private string Artccs => Path.Combine(_root, "ARTCCs");

    private string StoreRoot => _root + "-store";

    public void Dispose()
    {
        Directory.Delete(_root, recursive: true);
        if (Directory.Exists(StoreRoot))
        {
            Directory.Delete(StoreRoot, recursive: true);
        }
    }

    [Fact]
    public void Merge_NoLocalFile_HomeIsTheLocalSidecar_TextIsTheCopy()
    {
        ScenarioMergedCopy merged = ScenarioSidecarFiles.Merge(CopyText, LocalPath("S1"));

        Assert.Equal(ScenarioSidecarOff.None, merged.Off);
        Assert.Equal(LocalPath("S1"), merged.SidecarPath);
        Assert.Equal(ScenarioFileStamp.Absent, merged.SidecarStamp);
        Assert.Null(merged.OffNote);
        Assert.Equal(CopyText, merged.Text);
    }

    [Fact]
    public void Merge_LocalFile_IsMergedIn()
    {
        string local = WriteLocal("S1", LocalText);

        ScenarioMergedCopy merged = ScenarioSidecarFiles.Merge(CopyText, local);

        Assert.Equal(ScenarioSidecarOff.None, merged.Off);
        Assert.True(Live(merged));
        Assert.Equal(local, merged.SidecarPath);
        Assert.Equal(ScenarioFileStamp.Of(LocalText), merged.SidecarStamp);
    }

    [Fact]
    public void Merge_UnparsableLocalFile_IsUnreadable()
    {
        string local = WriteLocal("S1", "{ not json");

        ScenarioMergedCopy merged = ScenarioSidecarFiles.Merge(CopyText, local);

        Assert.Equal(ScenarioSidecarOff.UnreadableSidecar, merged.Off);
        Assert.Null(merged.SidecarPath);
        Assert.StartsWith("Sidecar writing is off:", merged.OffNote, StringComparison.Ordinal);
        Assert.Equal(CopyText, merged.Text);
    }

    [Fact]
    public void Merge_NoLocalSidecarPath_IsNoPlace_WithItsNote()
    {
        ScenarioMergedCopy merged = ScenarioSidecarFiles.Merge(CopyText, null);

        Assert.Equal(ScenarioSidecarOff.NoPlace, merged.Off);
        Assert.Equal(NoPlaceNote, merged.OffNote);
        Assert.Null(merged.SidecarPath);
        Assert.Null(merged.SidecarPath);
        Assert.Equal(CopyText, merged.Text);
    }

    [Fact]
    public void Merge_JsonIdDiffersFromTheStoreId_StillMergesTheLocalFile()
    {
        string local = WriteLocal("S1", LocalText);
        string otherId = CopyText.Replace("\"S1\"", "\"OTHER\"", StringComparison.Ordinal).Replace("\"ZOA\"", "\"ZLA\"", StringComparison.Ordinal);

        ScenarioMergedCopy merged = ScenarioSidecarFiles.Merge(otherId, local);

        Assert.Equal(ScenarioSidecarOff.None, merged.Off);
        Assert.True(Live(merged));
        Assert.Equal(local, merged.SidecarPath);
    }

    [Fact]
    public void FindBundled_MatchesTheArtccFolderAndTheIdAsTheLoaderDoes()
    {
        string scenarios = Directory.CreateDirectory(Path.Combine(Artccs, "zoa", "Scenarios")).FullName;
        string bundled = Path.Combine(scenarios, "OAK-Pattern.json");
        File.WriteAllText(bundled, SourceText);

        Assert.Equal(bundled, ScenarioSidecarFiles.FindBundled(Artccs, "ZOA", "oak-pattern"));
        Assert.Null(ScenarioSidecarFiles.FindBundled(Artccs, "ZOA", "other"));
        Assert.Null(ScenarioSidecarFiles.FindBundled(Artccs, "ZLA", "oak-pattern"));
        Assert.Null(ScenarioSidecarFiles.FindBundled(Path.Combine(_root, "missing"), "ZOA", "oak-pattern"));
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

    private string LocalPath(string id) => _store.GetScenarioSidecarPath("ZOA", id);

    private string WriteLocal(string id, string text)
    {
        string path = LocalPath(id);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
        return path;
    }

    private static bool Live(ScenarioMergedCopy merged) => JsonNode.Parse(merged.Text)!["liveSession"]?.GetValue<bool>() == true;
}
