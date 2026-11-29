using Xunit;
using Yaat.Client.ViewModels.Authoring;
using Yaat.Sim.Authoring;
using Yaat.Sim.Scenarios;

namespace Yaat.Client.Tests.Authoring;

/// <summary>
/// The open copy as Search and replace sees it and writes it, over the committed ZOA scenario S1-OAK-1 opened through a
/// real browser on a temp-folder store: the search reads the open session's unsaved edits, and a replacement applied to
/// the open copy is one undo step "Search and replace" that leaves the copy dirty and its file untouched until Save.
/// </summary>
public sealed class ScenarioEditorSearchTests : IDisposable
{
    private const string Zoa = ScenarioEditorFixture.Zoa;
    private const string CopyId = "01H06NVK7VN8BS7MCDXHKJZ7MQ";

    // SWA919 in the committed file is a B737/L.
    private const string Swa919Id = "01H06NVK7VN8BS7MCDXHKJZ7MS";

    private static readonly string TestDataDir = Path.Combine(
        TestRepo.Root("the editor search tests read the committed scenarios"),
        "tests",
        "Yaat.Sim.Tests",
        "TestData"
    );

    private readonly ScenarioEditorFixture _fx = new();

    public ScenarioEditorSearchTests() =>
        _fx.Store.CreateLocalScenario(Zoa, File.ReadAllText(Path.Combine(TestDataDir, "VnasTraining", CopyId + ".json")), CopyId);

    public void Dispose() => _fx.Dispose();

    [Fact]
    public async Task OpenCopySearchSource_WithNoCopyOpen_IsNull()
    {
        (_, ScenarioEditorViewModel editor) = await _fx.OpenEditor();

        Assert.Null(editor.OpenCopySearchSource());
    }

    [Fact]
    public async Task OpenCopySearchSource_SeesAnUnsavedEdit()
    {
        (_, ScenarioEditorViewModel editor) = await _fx.OpenEditorOn(CopyId);
        ScenarioGeneralViewModel general = editor.General!;
        general.Name = "Clearances Revised";
        general.CommitNameCommand.Execute(null);
        Assert.True(editor.IsDirty);

        ScenarioSearchSource source = Assert.IsType<ScenarioSearchSource>(editor.OpenCopySearchSource());
        ScenarioSearchResult found = ScenarioSearch.Find(
            [source],
            Filter(ScenarioSearchField.ScenarioName, ScenarioSearchOperator.Equals, "Clearances Revised")
        );

        Assert.Equal(new ScenarioCopyRef(ScenarioSourceKind.WorkingCopy, CopyId), source.Copy);
        Assert.Null(found.Error);
        Assert.Equal(18, found.Hits.Count);
    }

    [Fact]
    public async Task ApplyToOpenCopy_IsOneUndoStep_Dirty_FileUntouchedUntilSave()
    {
        byte[] before = _fx.CopyBytes(CopyId);
        (_, ScenarioEditorViewModel editor) = await _fx.OpenEditorOn(CopyId);
        IReadOnlyList<ScenarioChange> changes = PlanSwa919Type(editor);

        int applied = editor.ApplyToOpenCopy(changes);

        Assert.Equal(1, applied);
        Assert.Equal("Search and replace", editor.UndoDescription);
        Assert.True(editor.IsDirty);
        Assert.Equal("B38M/L", Swa919(editor).AircraftType);
        Assert.Equal(before, _fx.CopyBytes(CopyId));

        await _fx.Ui.Run(editor.SaveCommand.ExecuteAsync(null));

        Assert.NotEqual(before, _fx.CopyBytes(CopyId));
        Assert.Contains("\"B38M/L\"", File.ReadAllText(_fx.Store.GetWorkingCopyPath(Zoa, CopyId)), StringComparison.Ordinal);
    }

    [Fact]
    public async Task UndoAfterApplyToOpenCopy_RestoresTheField_Clean()
    {
        (_, ScenarioEditorViewModel editor) = await _fx.OpenEditorOn(CopyId);
        editor.ApplyToOpenCopy(PlanSwa919Type(editor));

        editor.UndoCommand.Execute(null);

        Assert.Equal("B737/L", Swa919(editor).AircraftType);
        Assert.False(editor.IsDirty);
        Assert.False(editor.UndoCommand.CanExecute(null));
    }

    [Fact]
    public async Task ApplyToOpenCopy_WithNothingThatApplies_ReturnsZero_RecordsNoUndoStep()
    {
        (_, ScenarioEditorViewModel editor) = await _fx.OpenEditorOn(CopyId);
        var gone = new ScenarioChange(
            new ScenarioCopyRef(ScenarioSourceKind.WorkingCopy, CopyId),
            "01HNOSUCHAIRCRAFT000000000",
            "NONE1",
            ScenarioSearchField.AircraftType,
            ScenarioChangeKind.Set,
            null,
            "B737/L",
            "B38M/L",
            null
        );

        Assert.Equal(0, editor.ApplyToOpenCopy([gone]));
        Assert.False(editor.UndoCommand.CanExecute(null));
        Assert.False(editor.IsDirty);
    }

    private static ScenarioSearchFilter Filter(ScenarioSearchField field, ScenarioSearchOperator op, string value) =>
        new([new ScenarioSearchCondition(field, op, value, false)], ScenarioSearchJoin.All);

    // SWA919's aircraft type B737/L becomes B38M/L, planned over the open copy.
    private static IReadOnlyList<ScenarioChange> PlanSwa919Type(ScenarioEditorViewModel editor)
    {
        ScenarioReplacePlan plan = ScenarioSearch.Plan(
            [editor.OpenCopySearchSource()!],
            Filter(ScenarioSearchField.Callsign, ScenarioSearchOperator.Equals, "SWA919"),
            new ScenarioReplaceSpec(ScenarioSearchField.AircraftType, ScenarioReplaceMode.Replace, "B38M/L", "", false, false),
            DateTimeOffset.UtcNow,
            new Random(3)
        );
        Assert.Null(plan.Error);
        return plan.Changes;
    }

    private static ScenarioAircraft Swa919(ScenarioEditorViewModel editor) =>
        editor.Session!.Document.Scenario.Aircraft.Single(a => a.Id == Swa919Id);
}
