using Xunit;
using Yaat.Client.ViewModels.Authoring;
using Yaat.Sim.Authoring;
using Yaat.Sim.Scenarios;
using Yaat.Sim.Testing;

namespace Yaat.Client.Tests.Authoring;

/// <summary>
/// The open copy as Procedure fixup sees it and fixes it, over two working copies of the committed OAK scenario opened
/// through a real browser on a temp-folder store: "This scenario" fixes the open copy as one undo step "Procedure fixup",
/// dirty and its file untouched until Save; the ARTCC scope writes the closed copy on disk and fixes the open one from its
/// unsaved document as one undo step, its file never written.
/// </summary>
public sealed class ScenarioEditorProcedureFixupTests : IDisposable
{
    private const string Zoa = ScenarioEditorFixture.Zoa;
    private const string CopyA = "01HHWYG5C2DCFR09A7S5A0Q0KP";
    private const string CopyB = "01HHWYG5C2DCFR09A7S5A0Q0ZZ";
    private const string ScenarioFileName = "issue153-s2-oak-5-2-scenario.json";
    private const string CndelOld = "CNDEL5";
    private const string CndelNew = "CNDEL6";
    private const string UnsavedCallsign = "FIX123";

    private static readonly string TestDataDir = Path.Combine(
        TestRepo.Root("the editor procedure fixup tests read the committed scenario"),
        "tests",
        "Yaat.Sim.Tests",
        "TestData"
    );

    private readonly ScenarioEditorFixture _fx = new();

    public ScenarioEditorProcedureFixupTests()
    {
        TestVnasData.EnsureInitialized();
        _fx.Store.SaveWorkingCopy(Zoa, CopyA, ScenarioText());
        _fx.Store.SaveWorkingCopy(Zoa, CopyB, ScenarioText());
    }

    public void Dispose() => _fx.Dispose();

    [Fact]
    public async Task ThisScenario_FixSelected_IsOneUndoStep_Dirty_FileUntouchedUntilSave()
    {
        byte[] before = _fx.CopyBytes(CopyA);
        (_, ScenarioEditorViewModel editor) = await _fx.OpenEditorOn(CopyA);
        ProcedureFixupViewModel vm = Assert.IsType<ProcedureFixupViewModel>(editor.CreateProcedureFixup());
        await Analyse(vm);
        Assert.Equal(CopyA, Assert.Single(vm.Scenarios).CopyId);

        await _fx.Ui.Run(vm.FixSelectedCommand.ExecuteAsync(null));
        await _fx.Ui.Run(vm.Analysis);

        Assert.Equal(ScenarioEditorViewModel.ProcedureFixupUndoText, editor.UndoDescription);
        Assert.Equal("Procedure fixup", editor.UndoDescription);
        Assert.True(editor.IsDirty);
        Assert.DoesNotContain(Routes(editor), r => r.Contains(CndelOld, StringComparison.Ordinal));
        Assert.Equal(before, _fx.CopyBytes(CopyA));
        Assert.Equal([$"{vm.Scenarios[0].Name}: {ProcedureFixupViewModel.FixedInEditorText}"], vm.ResultLines);

        await _fx.Ui.Run(editor.SaveCommand.ExecuteAsync(null));

        Assert.Contains(CndelNew, File.ReadAllText(_fx.Store.GetWorkingCopyPath(Zoa, CopyA)), StringComparison.Ordinal);
    }

    [Fact]
    public async Task UndoAfterThisScenarioFix_RestoresTheRoutes_Clean()
    {
        (_, ScenarioEditorViewModel editor) = await _fx.OpenEditorOn(CopyA);
        string[] before = Routes(editor);
        ProcedureFixupViewModel vm = Assert.IsType<ProcedureFixupViewModel>(editor.CreateProcedureFixup());
        await Analyse(vm);
        await _fx.Ui.Run(vm.FixSelectedCommand.ExecuteAsync(null));
        await _fx.Ui.Run(vm.Analysis);
        Assert.NotEqual(before, Routes(editor));

        editor.UndoCommand.Execute(null);

        Assert.Equal(before, Routes(editor));
        Assert.False(editor.IsDirty);
        Assert.False(editor.UndoCommand.CanExecute(null));
    }

    [Fact]
    public async Task ArtccScope_WithCopyAOpen_WritesCopyB_LeavesAsFileAlone_AndFixesAInOneUndoStep()
    {
        byte[] before = _fx.CopyBytes(CopyA);
        (_, ScenarioEditorViewModel editor) = await _fx.OpenEditorOn(CopyA);
        ScenarioAircraft renamed = editor.Session!.Document.Scenario.Aircraft.First(a =>
            a.FlightPlan?.Route.Contains(CndelOld, StringComparison.Ordinal) == true
        );
        string renamedId = renamed.Id;
        Assert.True(editor.Session.Edit("Edit callsign", s => s.Aircraft.Single(a => a.Id == renamedId).AircraftId = UnsavedCallsign));
        ProcedureFixupViewModel vm = Assert.IsType<ProcedureFixupViewModel>(editor.CreateProcedureFixup());

        vm.Scope = vm.AllScopeText;
        await _fx.Ui.Run(vm.Analysis);

        ProcedureFixupScenarioViewModel open = Assert.Single(vm.Scenarios, s => s.CopyId == CopyA);
        Assert.True(open.IsOpenCopy);
        Assert.Contains(open.Aircraft, a => a.Callsign == UnsavedCallsign);
        Assert.DoesNotContain(Assert.Single(vm.Scenarios, s => s.CopyId == CopyB).Aircraft, a => a.Callsign == UnsavedCallsign);
        string name = open.Name;

        await _fx.Ui.Run(vm.FixSelectedCommand.ExecuteAsync(null));
        await _fx.Ui.Run(vm.Analysis);

        Assert.Equal(before, _fx.CopyBytes(CopyA));
        string written = _fx.Store.ReadWorkingCopyText(Zoa, CopyB);
        Assert.Contains(CndelNew, written, StringComparison.Ordinal);
        Assert.DoesNotContain(
            ScenarioDocument.Read(written).Scenario.Aircraft,
            a => a.FlightPlan?.Route.Contains(CndelOld, StringComparison.Ordinal) == true
        );
        Assert.Equal("Procedure fixup", editor.UndoDescription);
        Assert.True(editor.IsDirty);
        Assert.DoesNotContain(Routes(editor), r => r.Contains(CndelOld, StringComparison.Ordinal));
        Assert.Equal([$"{name}: {ProcedureFixupViewModel.FixedInEditorText}", $"{name}: {ProcedureFixupViewModel.WrittenText}"], vm.ResultLines);

        editor.UndoCommand.Execute(null);

        Assert.Equal("Edit callsign", editor.UndoDescription);
        Assert.Contains(Routes(editor), r => r.Contains(CndelOld, StringComparison.Ordinal));
    }

    [Fact]
    public async Task ThisScenario_FixAfterAnEditSinceTheAnalysis_AppliesNothing_AndSaysSo()
    {
        (_, ScenarioEditorViewModel editor) = await _fx.OpenEditorOn(CopyA);
        ProcedureFixupViewModel vm = Assert.IsType<ProcedureFixupViewModel>(editor.CreateProcedureFixup());
        await Analyse(vm);
        string name = Assert.Single(vm.Scenarios).Name;
        EditFirstCndelRoute(editor);
        string[] before = Routes(editor);

        await _fx.Ui.Run(vm.FixSelectedCommand.ExecuteAsync(null));
        await _fx.Ui.Run(vm.Analysis);

        Assert.Equal([$"{name}: {ProcedureFixupViewModel.ChangedSinceAnalysisText}"], vm.ResultLines);
        Assert.Equal("changed since the analysis; refresh and fix again", ProcedureFixupViewModel.ChangedSinceAnalysisText);
        Assert.Equal("Edit route", editor.UndoDescription);
        Assert.Equal(before, Routes(editor));
    }

    [Fact]
    public async Task ArtccScope_FixAfterAnEditSinceTheAnalysis_LeavesTheOpenCopy_AndStillWritesCopyB()
    {
        byte[] before = _fx.CopyBytes(CopyA);
        (_, ScenarioEditorViewModel editor) = await _fx.OpenEditorOn(CopyA);
        ProcedureFixupViewModel vm = Assert.IsType<ProcedureFixupViewModel>(editor.CreateProcedureFixup());
        vm.Scope = vm.AllScopeText;
        await _fx.Ui.Run(vm.Analysis);
        string name = vm.Scenarios.First(s => s.CopyId == CopyA).Name;
        EditFirstCndelRoute(editor);
        string[] routes = Routes(editor);

        await _fx.Ui.Run(vm.FixSelectedCommand.ExecuteAsync(null));
        await _fx.Ui.Run(vm.Analysis);

        Assert.Equal(
            [$"{name}: {ProcedureFixupViewModel.ChangedSinceAnalysisText}", $"{name}: {ProcedureFixupViewModel.WrittenText}"],
            vm.ResultLines
        );
        Assert.Equal("Edit route", editor.UndoDescription);
        Assert.Equal(routes, Routes(editor));
        Assert.Equal(before, _fx.CopyBytes(CopyA));
        Assert.Contains(CndelNew, _fx.Store.ReadWorkingCopyText(Zoa, CopyB), StringComparison.Ordinal);
    }

    [Fact]
    public async Task ResultLines_ClearWhenTheScopeChanges()
    {
        (_, ScenarioEditorViewModel editor) = await _fx.OpenEditorOn(CopyA);
        ProcedureFixupViewModel vm = Assert.IsType<ProcedureFixupViewModel>(editor.CreateProcedureFixup());
        await Analyse(vm);
        await _fx.Ui.Run(vm.FixSelectedCommand.ExecuteAsync(null));
        await _fx.Ui.Run(vm.Analysis);
        Assert.NotEmpty(vm.ResultLines);

        vm.Scope = vm.AllScopeText;
        await _fx.Ui.Run(vm.Analysis);

        Assert.Empty(vm.ResultLines);
    }

    // The first aircraft filed on CNDEL5 is moved to CNDEL6 by hand, an edit after the analysis.
    private static void EditFirstCndelRoute(ScenarioEditorViewModel editor)
    {
        string id = editor
            .Session!.Document.Scenario.Aircraft.First(a => a.FlightPlan?.Route.Contains(CndelOld, StringComparison.Ordinal) == true)
            .Id;
        Assert.True(
            editor.Session.Edit(
                "Edit route",
                s =>
                {
                    ScenarioAircraft aircraft = s.Aircraft.Single(a => a.Id == id);
                    aircraft.FlightPlan!.Route = aircraft.FlightPlan.Route.Replace(CndelOld, CndelNew, StringComparison.Ordinal);
                }
            )
        );
    }

    private static string[] Routes(ScenarioEditorViewModel editor) =>
        [.. editor.Session!.Document.Scenario.Aircraft.Select(a => a.FlightPlan?.Route ?? "")];

    private static string ScenarioText() => File.ReadAllText(Path.Combine(TestDataDir, ScenarioFileName));

    private async Task Analyse(ProcedureFixupViewModel vm) => await _fx.Ui.Run(vm.RefreshCommand.ExecuteAsync(null));
}
