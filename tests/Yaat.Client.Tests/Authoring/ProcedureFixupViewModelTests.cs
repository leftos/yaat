using System.Text.Json.Nodes;
using Xunit;
using Yaat.Client.ViewModels.Authoring;
using Yaat.Sim.Authoring;
using Yaat.Sim.Data;
using Yaat.Sim.Scenarios;
using Yaat.Sim.Testing;

namespace Yaat.Client.Tests.Authoring;

/// <summary>
/// Procedure fixup's view model over a temp-folder store seeded as ProcedureFixupArtccTests seeds it: two working copies of
/// the committed OAK scenario and one corrupt copy, through a real browser and editor on real navdata. The ARTCC scope lists
/// the rows ProcedureFixup.AnalyzeArtcc returns, grouped by copy then aircraft, AUTO ticked, SUGGEST unticked and LIST or
/// REFUSE not selectable, the corrupt copy with its reason; nothing is written until Fix selected, which writes both copies
/// and reports one line per copy.
/// </summary>
public sealed class ProcedureFixupViewModelTests : IDisposable
{
    private const string Zoa = ScenarioEditorFixture.Zoa;
    private const string CopyA = "01HHWYG5C2DCFR09A7S5A0Q0KP";
    private const string CopyB = "01HHWYG5C2DCFR09A7S5A0Q0ZZ";
    private const string Broken = "BROKEN-1";
    private const string ScenarioFileName = "issue153-s2-oak-5-2-scenario.json";
    private const string CndelOld = "CNDEL5";
    private const string CndelNew = "CNDEL6";

    private static readonly string TestDataDir = Path.Combine(
        TestRepo.Root("the procedure fixup tests read the committed scenario"),
        "tests",
        "Yaat.Sim.Tests",
        "TestData"
    );

    private readonly ScenarioEditorFixture _fx = new();

    public ProcedureFixupViewModelTests()
    {
        TestVnasData.EnsureInitialized();
        _fx.Store.SaveWorkingCopy(Zoa, CopyA, ScenarioText());
        _fx.Store.SaveWorkingCopy(Zoa, CopyB, ScenarioText());
        _fx.Store.SaveWorkingCopy(Zoa, Broken, "{ broken");
    }

    public void Dispose() => _fx.Dispose();

    [Fact]
    public async Task ArtccScope_ListsTheRowsAnalyzeArtccReturns_GroupedByCopyThenAircraft()
    {
        ProcedureFixupViewModel vm = await NewFixup();
        Assert.Equal([vm.AllScopeText], vm.ScopeOptions);
        Assert.Equal(vm.AllScopeText, vm.Scope);

        await Analyse(vm);

        ProcedureFixupArtccPlan expected = ProcedureFixup.AnalyzeArtcc(
            _fx.Store,
            Zoa,
            new Dictionary<string, Scenario>(StringComparer.Ordinal),
            NavigationDatabase.Instance
        );
        Assert.Equal([CopyA, CopyB, Broken], vm.Scenarios.Select(s => s.CopyId).Order(StringComparer.Ordinal));
        foreach (ProcedureFixupCopy copy in expected.Copies.Where(c => c.Plan is not null))
        {
            ProcedureFixupScenarioViewModel group = Assert.Single(vm.Scenarios, s => s.CopyId == copy.CopyId);
            Assert.Null(group.Reason);
            Assert.Equal(copy.Name, group.Name);
            Assert.Equal(copy.Plan!.Rows.Select(Key), group.Aircraft.SelectMany(a => a.Rows).Select(r => Key(r.Row)));
            Assert.Equal(copy.Plan.Rows.Select(r => r.AircraftId).Distinct(), group.Aircraft.Select(a => a.AircraftId));
            Assert.All(group.Aircraft, a => Assert.All(a.Rows, r => Assert.Equal(a.AircraftId, r.Row.AircraftId)));
        }
    }

    [Fact]
    public async Task AutoRowsStartTicked_SuggestUnticked_ListAndRefuseCannotBeTicked()
    {
        ProcedureFixupViewModel vm = await NewFixup();

        await Analyse(vm);

        ProcedureFixupRowViewModel[] rows = [.. vm.Rows];
        Assert.Contains(rows, r => (r.Row.Action == ProcedureFixupAction.Auto) && (r.Row.Old == CndelOld) && (r.Row.New == CndelNew));
        Assert.Contains(rows, r => r.Row.Action == ProcedureFixupAction.List);
        Assert.All(rows.Where(r => r.Row.Action == ProcedureFixupAction.Auto && r.Row.IsRewrite), r => Assert.True(r.IsSelected));
        Assert.All(rows.Where(r => r.Row.Action == ProcedureFixupAction.Suggest), r => Assert.False(r.IsSelected));
        foreach (ProcedureFixupRowViewModel row in rows.Where(r => r.Row.Action is ProcedureFixupAction.List or ProcedureFixupAction.Refuse))
        {
            Assert.False(row.CanSelect);
            row.IsSelected = true;
            Assert.False(row.IsSelected);
        }
    }

    [Fact]
    public async Task TheCorruptCopy_ShowsItsReason_AndNoRows()
    {
        ProcedureFixupViewModel vm = await NewFixup();

        await Analyse(vm);

        ProcedureFixupScenarioViewModel broken = Assert.Single(vm.Scenarios, s => s.CopyId == Broken);
        string? reason = LocalScenarioStore.CheckScenario("{ broken", out JsonObject? _);
        Assert.Contains(reason!, broken.Reason, StringComparison.Ordinal);
        Assert.Empty(broken.Aircraft);
    }

    [Fact]
    public async Task FixSelected_IsEnabledOnlyWhileARowIsTicked()
    {
        ProcedureFixupViewModel vm = await NewFixup();
        await Analyse(vm);
        Assert.True(vm.FixSelectedCommand.CanExecute(null));

        foreach (ProcedureFixupRowViewModel row in vm.Rows)
        {
            row.IsSelected = false;
        }

        Assert.Equal(0, vm.SelectedCount);
        Assert.Equal("Fix selected (0)", vm.FixSelectedText);
        Assert.False(vm.FixSelectedCommand.CanExecute(null));
        vm.Rows.First(r => r.CanSelect).IsSelected = true;
        Assert.True(vm.FixSelectedCommand.CanExecute(null));
    }

    [Fact]
    public async Task ThisScenario_IsOfferedOnlyWithACopyOpen_AndIsThenTheDefault()
    {
        (_, ScenarioEditorViewModel editor) = await _fx.OpenEditorOn(CopyA);

        ProcedureFixupViewModel vm = Assert.IsType<ProcedureFixupViewModel>(editor.CreateProcedureFixup());

        Assert.Equal([ProcedureFixupViewModel.ThisScenarioText, vm.AllScopeText], vm.ScopeOptions);
        Assert.Equal(ProcedureFixupViewModel.ThisScenarioText, vm.Scope);
    }

    [Fact]
    public async Task NothingOnDisk_ChangesBeforeFixSelected()
    {
        byte[][] before = [_fx.CopyBytes(CopyA), _fx.CopyBytes(CopyB), _fx.CopyBytes(Broken)];
        ProcedureFixupViewModel vm = await NewFixup();

        await Analyse(vm);
        await Analyse(vm);

        Assert.NotEmpty(vm.Rows);
        Assert.Equal(before, [_fx.CopyBytes(CopyA), _fx.CopyBytes(CopyB), _fx.CopyBytes(Broken)]);
    }

    [Fact]
    public async Task FixSelected_InArtccScope_WritesBothCopies_AndReportsOneLinePerCopy()
    {
        byte[] broken = _fx.CopyBytes(Broken);
        ProcedureFixupViewModel vm = await NewFixup();
        await Analyse(vm);
        string name = vm.Scenarios.First(s => s.CopyId == CopyA).Name;

        await _fx.Ui.Run(vm.FixSelectedCommand.ExecuteAsync(null));
        await _fx.Ui.Run(vm.Analysis);

        AssertCurrentCndel(CopyA);
        AssertCurrentCndel(CopyB);
        Assert.Equal(broken, _fx.CopyBytes(Broken));
        Assert.Equal([$"{name}: {ProcedureFixupViewModel.WrittenText}", $"{name}: {ProcedureFixupViewModel.WrittenText}"], vm.ResultLines);
        Assert.DoesNotContain(vm.Rows, r => (r.Row.Old == CndelOld) && (r.Row.New == CndelNew));
    }

    private static (string, ProcedureFixupField, int, int, string, string?, ProcedureFixupAction) Key(ProcedureFixupRow r) =>
        (r.AircraftId, r.Field, r.ItemIndex, r.TokenIndex, r.Old, r.New, r.Action);

    [Fact]
    public async Task ThisScenario_WithTheCopyClosed_FallsBackToTheArtccScope_BeforeTheScopeListChanges()
    {
        (_, ScenarioEditorViewModel editor) = await _fx.OpenEditorOn(CopyA);
        ProcedureFixupContext context = editor.CreateProcedureFixupContext()!;
        bool open = true;
        var vm = new ProcedureFixupViewModel(
            context with
            {
                OpenCopyId = () => open ? context.OpenCopyId() : null,
                OpenCopyScenario = () => open ? context.OpenCopyScenario() : null,
                OpenCopyText = () => open ? context.OpenCopyText() : null,
            }
        );
        Assert.Equal(ProcedureFixupViewModel.ThisScenarioText, vm.Scope);
        await Analyse(vm);
        Assert.Equal(CopyA, Assert.Single(vm.Scenarios).CopyId);
        var changed = new List<string?>();
        vm.PropertyChanged += (_, e) => changed.Add(e.PropertyName);

        open = false;
        await Analyse(vm);

        Assert.Equal(vm.AllScopeText, vm.Scope);
        Assert.Equal([vm.AllScopeText], vm.ScopeOptions);
        Assert.True(changed.IndexOf(nameof(ProcedureFixupViewModel.Scope)) < changed.IndexOf(nameof(ProcedureFixupViewModel.ScopeOptions)));
        Assert.Equal([CopyA, CopyB, Broken], vm.Scenarios.Select(s => s.CopyId).Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task TwoAnalysesStartedBackToBack_ShowOnlyTheSecondsRows()
    {
        (_, ScenarioEditorViewModel editor) = await _fx.OpenEditorOn(CopyA);
        ProcedureFixupViewModel vm = Assert.IsType<ProcedureFixupViewModel>(editor.CreateProcedureFixup());

        vm.Scope = vm.AllScopeText;
        Task first = vm.Analysis;
        vm.Scope = ProcedureFixupViewModel.ThisScenarioText;
        Task second = vm.Analysis;
        await _fx.Ui.Run(Task.WhenAll(first, second));

        Assert.NotSame(first, second);
        Assert.Equal(CopyA, Assert.Single(vm.Scenarios).CopyId);
        Assert.False(vm.IsBusy);
    }

    [Fact]
    public async Task ResultLines_StayThroughTheReanalysisAfterFixSelected_AndClearOnRefresh()
    {
        ProcedureFixupViewModel vm = await NewFixup();
        await Analyse(vm);
        await _fx.Ui.Run(vm.FixSelectedCommand.ExecuteAsync(null));
        await _fx.Ui.Run(vm.Analysis);
        Assert.NotEmpty(vm.ResultLines);

        await Analyse(vm);

        Assert.Empty(vm.ResultLines);
    }

    // The copy on disk names CNDEL6 and no longer CNDEL5 in any aircraft's route.
    private void AssertCurrentCndel(string id)
    {
        string text = _fx.Store.ReadWorkingCopyText(Zoa, id);
        Scenario written = ScenarioDocument.Read(text).Scenario;
        Assert.DoesNotContain(written.Aircraft, a => a.FlightPlan?.Route.Contains(CndelOld, StringComparison.Ordinal) == true);
        Assert.Contains(CndelNew, text, StringComparison.Ordinal);
    }

    private static string ScenarioText() => File.ReadAllText(Path.Combine(TestDataDir, ScenarioFileName));

    private async Task Analyse(ProcedureFixupViewModel vm) => await _fx.Ui.Run(vm.RefreshCommand.ExecuteAsync(null));

    private async Task<ProcedureFixupViewModel> NewFixup()
    {
        (_, ScenarioEditorViewModel editor) = await _fx.OpenEditor();
        ProcedureFixupViewModel vm = Assert.IsType<ProcedureFixupViewModel>(editor.CreateProcedureFixup());
        Assert.Equal(Zoa, vm.ArtccId);
        Assert.EndsWith("ZOA", vm.Title, StringComparison.Ordinal);
        return vm;
    }

    [Theory]
    [InlineData(ProcedureFixupAction.Auto, ProcedureFixupRowViewModel.RenameText)]
    [InlineData(ProcedureFixupAction.Suggest, ProcedureFixupRowViewModel.SuggestedText)]
    [InlineData(ProcedureFixupAction.List, ProcedureFixupRowViewModel.ByHandText)]
    [InlineData(ProcedureFixupAction.Refuse, ProcedureFixupRowViewModel.LeftAsIsText)]
    public void ActionText_EachActionHasItsOwn(ProcedureFixupAction action, string expected)
    {
        var row = new ProcedureFixupRow
        {
            AircraftId = "01KAAL1",
            Callsign = "AAL1",
            Field = ProcedureFixupField.Route,
            TokenIndex = 0,
            Old = CndelOld,
            Action = action,
            Class = ProcedureFixupClass.RenameOnly,
            Kind = ProcedureFixupKind.Sid,
            Reason = "out of date",
            Airport = "KOAK",
        };

        Assert.Equal(expected, new ProcedureFixupRowViewModel(CopyA, row).ActionText);
    }
}
