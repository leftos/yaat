using System.Text.Json.Nodes;
using Xunit;
using Yaat.Client.ViewModels.Authoring;
using Yaat.Sim.Authoring;
using Yaat.Sim.Data;
using Yaat.Sim.Testing;

namespace Yaat.Client.Tests.Authoring;

/// <summary>
/// Search and replace's view model over a temp-folder store seeded with the committed ZOA scenarios: S1-OAK-2/3/4 as a
/// working copy and S1-OAK-1 as a server mirror with no working copy, through a real browser and editor. Preview lists one
/// row per planned change with its route check; a row adding a route issue comes unticked behind "apply anyway"; Apply
/// checked writes only the ticked rows (a mirror hit to a new working copy, the mirror untouched) and applies the open
/// copy's rows in the editor, unsaved; Revert last apply restores what it wrote and leaves the open copy to Undo.
/// </summary>
public sealed class ScenarioSearchViewModelTests : IDisposable
{
    private const string Zoa = ScenarioEditorFixture.Zoa;

    // The working copy: S1-OAK-2/3/4 | Clean Clearances/Taxiing/VFR, SWA919 a B737/L.
    private const string CopyId = "01H08FSWF5NCDXTQMQ3BWB0BND";

    // The mirror: S1-OAK-1 | Clearances Intro, SWA919 a B737/L.
    private const string MirrorId = "01H06NVK7VN8BS7MCDXHKJZ7MQ";

    private const string CopyName = "S1-OAK-2/3/4 | Clean Clearances/Taxiing/VFR";
    private const string MirrorName = "S1-OAK-1 | Clearances Intro";

    // A second working copy of S1-OAK-2/3/4 under another id.
    private const string OtherId = "01H08FSWF5NCDXTQMQ3BWB0ZZZ";

    private static readonly string TestDataDir = Path.Combine(
        TestRepo.Root("the search and replace tests read the committed scenarios"),
        "tests",
        "Yaat.Sim.Tests",
        "TestData"
    );

    private static readonly ScenarioCopyRef Copy = new(ScenarioSourceKind.WorkingCopy, CopyId);
    private static readonly ScenarioCopyRef Mirror = new(ScenarioSourceKind.Mirror, MirrorId);

    private readonly ScenarioEditorFixture _fx = new();

    public ScenarioSearchViewModelTests()
    {
        TestVnasData.EnsureInitialized();
        _fx.Store.ApplyServerBody(Zoa, MirrorId, Fixture(MirrorId));
        _fx.Store.CreateLocalScenario(Zoa, Fixture(CopyId), CopyId);
    }

    public void Dispose() => _fx.Dispose();

    [Fact]
    public async Task Preview_ListsTheHitsOfTheCopyAndTheMirror_AllTicked_NoNewFindings()
    {
        ScenarioSearchViewModel vm = await NewSearch();
        TypeSwa919(vm);

        await Preview(vm);

        Assert.Null(vm.ErrorText);
        Assert.Equal([Copy, Mirror], vm.Rows.Select(r => r.Change.Copy));
        Assert.All(vm.Rows, r => Assert.Equal("SWA919", r.Callsign));
        Assert.All(vm.Rows, r => Assert.Equal("CNDEL5 KAYEX LOSHN BOILE BLH HYDRR1", r.OldValue));
        Assert.All(vm.Rows, r => Assert.Equal("CNDEL5 KAYEX LOSHN BOILE BLH HYDRR2", r.NewValue));
        Assert.All(vm.Rows, r => Assert.Equal(ScenarioSearchViewModel.NoNewFindingsText, r.RouteText));
        Assert.All(vm.Rows, r => Assert.True(r.IsIncluded));
        Assert.Equal([false, true], vm.Rows.Select(r => r.IsFromMirror));
        Assert.Equal("S1-OAK-1 | Clearances Intro", vm.Rows[1].ScenarioName);
        Assert.Equal("2 hits in 2 scenarios", vm.HitCountText);
        Assert.EndsWith("(2)", vm.ApplyText, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ARowAddingARouteError_IsUnticked_AndNeedsWriteAnyway()
    {
        // SWA919 of the working copy starts at OAK on the navigation path CNDEL5 KAYEX.
        JsonObject scenario = JsonNode.Parse(Fixture(CopyId))!.AsObject();
        scenario["aircraft"]![1]!["startingConditions"] = new JsonObject
        {
            ["type"] = "FixOrFrd",
            ["fix"] = "OAK",
            ["navigationPath"] = "CNDEL5 KAYEX",
        };
        _fx.Store.SaveWorkingCopy(Zoa, CopyId, scenario.ToJsonString());
        ScenarioSearchViewModel vm = await NewSearch();
        vm.Conditions[0].Field = ScenarioSearchFieldOption.Of(ScenarioSearchField.Callsign);
        vm.Conditions[0].Operator = ScenarioSearchOperatorOption.Of(ScenarioSearchOperator.Equals);
        vm.Conditions[0].Value = "SWA919";
        vm.Replace.SelectFields(ScenarioSearchField.NavigationPath);
        vm.Replace.Pairs[0].Find = "CNDEL5";
        vm.Replace.Pairs[0].ReplaceWith = "SYRAH9";

        await Preview(vm);

        Assert.True(Assert.Single(vm.Rows).HasNewError);
        Assert.Equal("SYRAH9 KAYEX", vm.Rows[0].NewValue);
        Assert.All(vm.Rows, r => Assert.StartsWith("New error: ", r.RouteText, StringComparison.Ordinal));
        ScenarioSearchRowViewModel row = vm.Rows[0];
        Assert.False(row.IsIncluded);
        Assert.False(row.CanInclude);
        Assert.True(row.ShowsWriteAnyway);
        row.IsIncluded = true;
        Assert.False(row.IsIncluded);
        Assert.EndsWith("(0)", vm.ApplyText, StringComparison.Ordinal);

        row.WriteAnyway = true;
        row.IsIncluded = true;

        Assert.True(row.IsIncluded);
        Assert.EndsWith("(1)", vm.ApplyText, StringComparison.Ordinal);
    }

    [Fact]
    public async Task WithoutNavigation_ShowsTheRefusal_RouteRowsCannotBeTicked()
    {
        (_, ScenarioEditorViewModel editor) = await _fx.OpenEditor();
        var vm = new ScenarioSearchViewModel(editor.CreateSearchReplaceContext()! with { Navigation = () => null });
        vm.Conditions[0].Field = ScenarioSearchFieldOption.Of(ScenarioSearchField.Callsign);
        vm.Conditions[0].Value = "SWA919";
        vm.Replace.SelectFields(ScenarioSearchField.FlightPlanRoute);
        vm.Replace.Pairs[0].Find = "HYDRR1";
        vm.Replace.Pairs[0].ReplaceWith = "HYDRR2";

        await Preview(vm);

        Assert.Equal(ScenarioSearch.NavigationNotLoadedText, vm.RouteRefusalText);
        Assert.Equal(2, vm.Rows.Count);
        Assert.All(vm.Rows, r => Assert.False(r.CanInclude));
        Assert.All(vm.Rows, r => Assert.False(r.IsIncluded));
    }

    [Fact]
    public async Task Pairs_ApplyInOrder_AToBThenBToC_ShowsTheOriginalAndTheFinalValue()
    {
        ScenarioSearchViewModel vm = await NewSearch();
        TypeSwa919(vm);
        vm.Replace.AddPairCommand.Execute(null);
        vm.Replace.Pairs[1].Find = "HYDRR2";
        vm.Replace.Pairs[1].ReplaceWith = "HYDRR3";

        await Preview(vm);

        Assert.Equal(2, vm.Rows.Count);
        Assert.All(vm.Rows, r => Assert.Equal("CNDEL5 KAYEX LOSHN BOILE BLH HYDRR1", r.OldValue));
        Assert.All(vm.Rows, r => Assert.Equal("CNDEL5 KAYEX LOSHN BOILE BLH HYDRR3", r.NewValue));
    }

    [Fact]
    public async Task APairOverSeveralFields_ReplacesInEachTickedField()
    {
        ScenarioSearchViewModel vm = await NewSearch();
        vm.Conditions[0].Field = ScenarioSearchFieldOption.Of(ScenarioSearchField.Callsign);
        vm.Conditions[0].Operator = ScenarioSearchOperatorOption.Of(ScenarioSearchOperator.Equals);
        vm.Conditions[0].Value = "SWA919";
        vm.Replace.SelectFields(ScenarioSearchField.AircraftType, ScenarioSearchField.FlightPlanAircraftType);
        vm.Replace.Pairs[0].Find = "B737";
        vm.Replace.Pairs[0].ReplaceWith = "B38M";

        await Preview(vm);

        Assert.Equal(
            string.Join(
                ", ",
                ScenarioSearchFieldOption.Of(ScenarioSearchField.AircraftType).Label,
                ScenarioSearchFieldOption.Of(ScenarioSearchField.FlightPlanAircraftType).Label
            ),
            vm.Replace.FieldsText
        );
        Assert.Equal(4, vm.Rows.Count);
        Assert.All(vm.Rows, r => Assert.Equal("B38M/L", r.NewValue));
        Assert.EndsWith(" ZOA", vm.Scope, StringComparison.Ordinal);
    }

    [Fact]
    public async Task NothingToFind_IsShown()
    {
        ScenarioSearchViewModel vm = await NewSearch();

        await Preview(vm);

        Assert.Equal(ScenarioSearchViewModel.NothingToReplaceText, vm.ErrorText);
        Assert.Empty(vm.Rows);
    }

    [Fact]
    public async Task ABadRegex_IsShown_NotThrown()
    {
        ScenarioSearchViewModel vm = await NewSearch();
        vm.Conditions[0].Value = "(";
        vm.Conditions[0].IsRegex = true;
        TypeSwa919Pair(vm);

        await Preview(vm);

        Assert.NotNull(vm.ErrorText);
        Assert.Empty(vm.Rows);
    }

    [Fact]
    public async Task ApplyChecked_WritesOnlyTheTickedRows_AMirrorHitBecomesAWorkingCopy_TheMirrorUnchanged()
    {
        byte[] mirror = File.ReadAllBytes(_fx.Store.GetMirrorPath(Zoa, MirrorId));
        byte[] copy = _fx.CopyBytes(CopyId);
        ScenarioSearchViewModel vm = await NewSearch();
        TypeSwa919(vm);
        await Preview(vm);
        vm.Rows[0].IsIncluded = false;

        vm.ApplyCommand.Execute(null);

        Assert.Equal(copy, _fx.CopyBytes(CopyId));
        Assert.Equal(mirror, File.ReadAllBytes(_fx.Store.GetMirrorPath(Zoa, MirrorId)));
        WorkingCopyEntry made = Assert.Single(_fx.Store.Load(Zoa).WorkingCopies, w => w.Id == MirrorId);
        Assert.Equal(MirrorId, made.OriginId);
        Assert.Contains("HYDRR2", _fx.Store.ReadWorkingCopyText(Zoa, MirrorId), StringComparison.Ordinal);
        Assert.Equal(["S1-OAK-1 | Clearances Intro: saved as a new working copy"], vm.OutcomeLines);
        Assert.True(vm.RevertCommand.CanExecute(null));
    }

    [Fact]
    public async Task PreviewHeader_HidesOnceAnApplyLeftNoRows_AndComesBackWithTheNextPreview()
    {
        ScenarioSearchViewModel vm = await NewSearch();
        List<bool> announced = [];
        vm.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(ScenarioSearchViewModel.ShowsPreviewHeader))
            {
                announced.Add(vm.ShowsPreviewHeader);
            }
        };
        Assert.True(vm.ShowsPreviewHeader);
        TypeSwa919(vm);
        await Preview(vm);
        Assert.True(vm.ShowsPreviewHeader);

        vm.ApplyCommand.Execute(null);

        Assert.Empty(vm.Rows);
        Assert.False(vm.ShowsPreviewHeader);
        Assert.False(announced[^1]);

        vm.Replace.Pairs[0].Find = "HYDRR2";
        vm.Replace.Pairs[0].ReplaceWith = "HYDRR3";
        await Preview(vm);

        Assert.NotEmpty(vm.Rows);
        Assert.True(vm.ShowsPreviewHeader);
        Assert.True(announced[^1]);

        vm.ApplyCommand.Execute(null);
        Assert.False(vm.ShowsPreviewHeader);
        vm.RevertCommand.Execute(null);

        Assert.True(vm.ShowsPreviewHeader);
        Assert.True(announced[^1]);
    }

    [Fact]
    public async Task ApplyChecked_TheOpenCopysRows_AreAppliedInTheEditor_Unsaved()
    {
        byte[] copy = _fx.CopyBytes(CopyId);
        (_, ScenarioEditorViewModel editor) = await _fx.OpenEditorOn(CopyId);
        ScenarioSearchViewModel vm = Assert.IsType<ScenarioSearchViewModel>(editor.CreateSearchReplace());
        TypeSwa919(vm);
        await Preview(vm);
        Assert.True(vm.Rows[0].IsOpenCopy);
        Assert.False(vm.Rows[1].IsOpenCopy);

        vm.ApplyCommand.Execute(null);

        Assert.True(editor.IsDirty);
        Assert.Equal(ScenarioEditorViewModel.SearchReplaceUndoText, editor.UndoDescription);
        Assert.Equal(copy, _fx.CopyBytes(CopyId));
        Assert.Equal(
            "CNDEL5 KAYEX LOSHN BOILE BLH HYDRR2",
            editor.Session!.Document.Scenario.Aircraft.Single(a => a.AircraftId == "SWA919").FlightPlan!.Route
        );
        Assert.Contains("S1-OAK-2/3/4 | Clean Clearances/Taxiing/VFR: " + ScenarioSearchViewModel.AppliedInEditorText, vm.OutcomeLines);
    }

    [Fact]
    public async Task RevertLastApply_RestoresTheWrittenCopies_ReportsTheOpenCopyAsUseUndo()
    {
        _fx.Store.CreateLocalScenario(Zoa, Fixture(CopyId).Replace(CopyId, OtherId, StringComparison.Ordinal), OtherId);
        byte[] other = _fx.CopyBytes(OtherId);
        (_, ScenarioEditorViewModel editor) = await _fx.OpenEditorOn(CopyId);
        ScenarioSearchViewModel vm = Assert.IsType<ScenarioSearchViewModel>(editor.CreateSearchReplace());
        TypeSwa919(vm);
        await Preview(vm);
        Assert.Equal(3, vm.Rows.Count);
        vm.ApplyCommand.Execute(null);
        Assert.NotEqual(other, _fx.CopyBytes(OtherId));

        vm.RevertCommand.Execute(null);

        Assert.Equal(other, _fx.CopyBytes(OtherId));
        Assert.DoesNotContain(_fx.Store.Load(Zoa).WorkingCopies, w => w.Id == MirrorId);
        Assert.Contains("S1-OAK-2/3/4 | Clean Clearances/Taxiing/VFR: " + ScenarioSearchViewModel.UseUndoThereText, vm.OutcomeLines);
        Assert.True(editor.IsDirty);
        Assert.False(vm.RevertCommand.CanExecute(null));
    }

    [Fact]
    public async Task OpenCopyEditedSincePreview_ItsRowsAreRefused_TheSessionUnchanged()
    {
        (_, ScenarioEditorViewModel editor) = await _fx.OpenEditorOn(CopyId);
        ScenarioSearchViewModel vm = Assert.IsType<ScenarioSearchViewModel>(editor.CreateSearchReplace());
        TypeSwa919(vm);
        await Preview(vm);
        EditRoute(editor, "CNDEL5 KAYEX");

        vm.ApplyCommand.Execute(null);

        Assert.Contains(Line(CopyName, ScenarioSearchViewModel.OpenCopyChangedText), vm.OutcomeLines);
        Assert.Equal("The open copy changed since the preview; preview again.", ScenarioSearchViewModel.OpenCopyChangedText);
        Assert.Equal("Edit route", editor.UndoDescription);
        Assert.Equal("CNDEL5 KAYEX", editor.Session!.Document.Scenario.Aircraft.Single(a => a.AircraftId == "SWA919").FlightPlan!.Route);
        Assert.Contains(Line(MirrorName, "saved as a new working copy"), vm.OutcomeLines);
    }

    [Fact]
    public async Task OpenCopyDiscardedAndClosedSincePreview_ItsRowsAreRefused_ItsFileUnchanged()
    {
        _fx.Store.CreateLocalScenario(Zoa, Fixture(CopyId).Replace(CopyId, OtherId, StringComparison.Ordinal), OtherId);
        byte[] copy = _fx.CopyBytes(CopyId);
        (ScenarioBrowserViewModel browser, ScenarioEditorViewModel editor) = await _fx.OpenEditorOn(CopyId);
        ScenarioSearchViewModel vm = Assert.IsType<ScenarioSearchViewModel>(editor.CreateSearchReplace());
        TypeSwa919(vm);
        await Preview(vm);
        EditRoute(editor, "CNDEL5 KAYEX");
        _fx.Prompts.Answers.Enqueue(UnsavedChangesChoice.Discard);
        await _fx.OpenThrough(browser, editor, OtherId);
        Assert.Equal(OtherId, editor.Session?.ScenarioId);

        vm.ApplyCommand.Execute(null);

        Assert.Contains(Line(CopyName, ScenarioSearchViewModel.OpenCopyChangedText), vm.OutcomeLines);
        Assert.Equal(copy, _fx.CopyBytes(CopyId));
    }

    [Fact]
    public async Task ACopyOpenedAfterThePreview_IsRefusedByTheWrite_TheOthersAreWritten()
    {
        byte[] copy = _fx.CopyBytes(CopyId);
        (ScenarioBrowserViewModel browser, ScenarioEditorViewModel editor) = await _fx.OpenEditor();
        ScenarioSearchViewModel vm = Assert.IsType<ScenarioSearchViewModel>(editor.CreateSearchReplace());
        TypeSwa919(vm);
        await Preview(vm);
        Assert.All(vm.Rows, r => Assert.False(r.IsOpenCopy));
        await _fx.OpenThrough(browser, editor, CopyId);

        vm.ApplyCommand.Execute(null);

        Assert.Contains(Line(CopyName, "not written: " + ScenarioSearch.OpenInEditorText), vm.OutcomeLines);
        Assert.Equal(copy, _fx.CopyBytes(CopyId));
        Assert.False(editor.IsDirty);
        Assert.Contains(Line(MirrorName, "saved as a new working copy"), vm.OutcomeLines);
    }

    [Fact]
    public async Task APreviewThatThrows_IsShown_LeavesIsBusyFalse_AndApplyWorksAfterAGoodPreview()
    {
        bool fail = true;
        (_, ScenarioEditorViewModel editor) = await _fx.OpenEditor();
        var vm = new ScenarioSearchViewModel(
            editor.CreateSearchReplaceContext()! with
            {
                Navigation = () => (fail ? throw new InvalidOperationException("navdata exploded") : NavigationDatabase.InstanceOrNull),
            }
        );
        TypeSwa919(vm);

        await Preview(vm);

        Assert.Equal("navdata exploded", vm.ErrorText);
        Assert.False(vm.IsBusy);
        Assert.Empty(vm.Rows);

        fail = false;
        await Preview(vm);

        Assert.Null(vm.ErrorText);
        Assert.False(vm.IsBusy);
        Assert.True(vm.ApplyCommand.CanExecute(null));
    }

    [Fact]
    public async Task AnUnreadableCopy_IsReported_AndNotSearched()
    {
        File.WriteAllText(_fx.Store.GetWorkingCopyPath(Zoa, CopyId), "{ not json");
        ScenarioSearchViewModel vm = await NewSearch();
        TypeSwa919(vm);

        await Preview(vm);

        Assert.StartsWith("1 scenario ", vm.StatusText, StringComparison.Ordinal);
        Assert.Equal([Mirror], vm.Rows.Select(r => r.Change.Copy));
    }

    [Fact]
    public async Task TheUnreadableLine_ClearsOnceAPreviewReadsEveryCopy()
    {
        string path = _fx.Store.GetWorkingCopyPath(Zoa, CopyId);
        string text = File.ReadAllText(path);
        File.WriteAllText(path, "{ not json");
        ScenarioSearchViewModel vm = await NewSearch();
        TypeSwa919(vm);
        await Preview(vm);
        Assert.StartsWith("1 scenario ", vm.StatusText, StringComparison.Ordinal);
        File.WriteAllText(path, text);

        await Preview(vm);

        Assert.Null(vm.StatusText);
        Assert.Equal([Copy, Mirror], vm.Rows.Select(r => r.Change.Copy));
    }

    [Fact]
    public async Task APlanError_StillReportsTheUnreadableCount()
    {
        File.WriteAllText(_fx.Store.GetWorkingCopyPath(Zoa, CopyId), "{ not json");
        ScenarioSearchViewModel vm = await NewSearch();
        TypeSwa919(vm);
        vm.Conditions[0].Value = "(";
        vm.Conditions[0].IsRegex = true;

        await Preview(vm);

        Assert.NotNull(vm.ErrorText);
        Assert.StartsWith("1 scenario ", vm.StatusText, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AnEditorApplyThatRecordsNoUndoStep_IsReportedUnchanged()
    {
        (_, ScenarioEditorViewModel editor) = await _fx.OpenEditorOn(CopyId);
        var vm = new ScenarioSearchViewModel(editor.CreateSearchReplaceContext()! with { ApplyToOpenCopy = _ => 0 });
        TypeSwa919(vm);
        await Preview(vm);

        vm.ApplyCommand.Execute(null);

        Assert.Contains(Line(CopyName, "unchanged: none of its changes still applies"), vm.OutcomeLines);
        Assert.False(editor.IsDirty);
    }

    [Fact]
    public async Task AValueThatCannotBeWritten_GivesANotChangedRow_ThatCannotBeTicked()
    {
        // SWA919 starts at Parking in both files, which would become the kind Nowhereing.
        ScenarioSearchViewModel vm = await NewSearch();
        vm.Conditions[0].Field = ScenarioSearchFieldOption.Of(ScenarioSearchField.Callsign);
        vm.Conditions[0].Operator = ScenarioSearchOperatorOption.Of(ScenarioSearchOperator.Equals);
        vm.Conditions[0].Value = "SWA919";
        vm.Replace.SelectFields(ScenarioSearchField.StartKind);
        vm.Replace.Pairs[0].Find = "Park";
        vm.Replace.Pairs[0].ReplaceWith = "Nowhere";

        await Preview(vm);

        Assert.Equal(2, vm.Rows.Count);
        Assert.All(vm.Rows, r => Assert.Contains("\"Nowhereing\"", r.RouteText, StringComparison.Ordinal));
        Assert.All(vm.Rows, r => Assert.False(r.CanInclude));
        Assert.All(vm.Rows, r => Assert.False(r.IsIncluded));
    }

    [Fact]
    public void TheDefaultFields_AreRouteAndNavPath()
    {
        var form = new ScenarioReplaceFormViewModel();

        Assert.Equal(
            string.Join(
                ", ",
                ScenarioSearchFieldOption.Of(ScenarioSearchField.NavigationPath).Label,
                ScenarioSearchFieldOption.Of(ScenarioSearchField.FlightPlanRoute).Label
            ),
            form.FieldsText
        );
        Assert.Equal(
            [ScenarioSearchField.NavigationPath, ScenarioSearchField.FlightPlanRoute],
            form.Fields.Where(f => f.IsChecked).Select(f => f.Option.Field).Order()
        );
    }

    private static string Fixture(string id) => File.ReadAllText(Path.Combine(TestDataDir, "VnasTraining", id + ".json"));

    // SWA919's route ends HYDRR1 in both files; it becomes HYDRR2 wherever it flies.
    private static void TypeSwa919(ScenarioSearchViewModel vm)
    {
        vm.Conditions[0].Field = ScenarioSearchFieldOption.Of(ScenarioSearchField.Callsign);
        vm.Conditions[0].Operator = ScenarioSearchOperatorOption.Of(ScenarioSearchOperator.Equals);
        vm.Conditions[0].Value = "SWA919";
        vm.Replace.SelectFields(ScenarioSearchField.FlightPlanRoute);
        vm.Replace.Pairs[0].Find = "HYDRR1";
        vm.Replace.Pairs[0].ReplaceWith = "HYDRR2";
    }

    private static void TypeSwa919Pair(ScenarioSearchViewModel vm)
    {
        vm.Replace.Pairs[0].Find = "HYDRR1";
        vm.Replace.Pairs[0].ReplaceWith = "HYDRR2";
    }

    private async Task Preview(ScenarioSearchViewModel vm) => await _fx.Ui.Run(vm.PreviewCommand.ExecuteAsync(null));

    private async Task<ScenarioSearchViewModel> NewSearch()
    {
        (_, ScenarioEditorViewModel editor) = await _fx.OpenEditor();
        ScenarioSearchViewModel vm = Assert.IsType<ScenarioSearchViewModel>(editor.CreateSearchReplace());
        Assert.Equal(Zoa, vm.ArtccId);
        Assert.EndsWith("ZOA", vm.Title, StringComparison.Ordinal);
        return vm;
    }

    private static string Line(string name, string outcome) => $"{name}: {outcome}";

    private static void EditRoute(ScenarioEditorViewModel editor, string route) =>
        Assert.True(editor.Session!.Edit("Edit route", s => s.Aircraft.Single(a => a.AircraftId == "SWA919").FlightPlan!.Route = route));
}
