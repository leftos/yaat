using ClosedXML.Excel;
using Xunit;
using Yaat.Client.ViewModels.Authoring;
using Yaat.Sim.Authoring;
using Yaat.Sim.Scenarios;

namespace Yaat.Client.Tests.Authoring;

/// <summary>
/// The Export RPO sheet chooser over a real store in a temp folder, seeded with the committed real ZOA scenarios and one
/// copy whose file is not a scenario: it lists the copies in the store's order with the unreadable one disabled, Select
/// none disables Export, Export writes one workbook whose sheets are the ticked scenarios' and leaves every working copy's
/// bytes as they were, and a guard that answers Cancel writes nothing.
/// </summary>
public sealed class RpoSheetViewModelTests : IDisposable
{
    private const string Zoa = "ZOA";
    private const string IdA = "01H06NVK7VN8BS7MCDXHKJZ7MQ";
    private const string IdB = "01H08FSWF5NCDXTQMQ3BWB0BND";
    private const string BrokenId = "01HHWYG5C2DCFR09A7S5A0Q0KP";

    private static readonly string TestDataDir = Path.Combine(
        TestRepo.Root("the RPO sheet chooser tests read the committed scenarios"),
        "tests",
        "Yaat.Sim.Tests",
        "TestData"
    );

    private readonly string _root = Path.Combine(Path.GetTempPath(), "yaat-rpo-chooser-" + Guid.NewGuid().ToString("N"));
    private readonly LocalScenarioStore _store;
    private readonly List<(string ArtccId, string Id)> _guarded = [];
    private readonly List<string> _suggested = [];

    public RpoSheetViewModelTests()
    {
        _store = new LocalScenarioStore(Path.Combine(_root, "store"));
        _store.CreateLocalScenario(Zoa, Fixture(Path.Combine("VnasTraining", IdA + ".json")), IdA);
        _store.CreateLocalScenario(Zoa, Fixture(Path.Combine("VnasTraining", IdB + ".json")), IdB);
        _store.CreateLocalScenario(Zoa, Fixture("issue153-s2-oak-5-2-scenario.json"), BrokenId);
        File.WriteAllText(_store.GetWorkingCopyPath(Zoa, BrokenId), "[1, 2]");
    }

    private string OutputPath => Path.Combine(_root, "out", Zoa + "-RPO-sheet.xlsx");

    public void Dispose()
    {
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }

    [Fact]
    public void ListsTheCopies_InTheStoreOrder_TheUnreadableOneDisabled()
    {
        RpoSheetViewModel vm = NewViewModel(allow: true);

        Assert.Equal([IdA, IdB, BrokenId], vm.Copies.Select(c => c.Id));
        Assert.Equal(ScenarioName(IdA), vm.Copies[0].Name);
        Assert.Equal(ScenarioName(IdB), vm.Copies[1].Name);
        Assert.True(vm.Copies[0].IsReadable);
        Assert.True(vm.Copies[0].IsSelected);
        Assert.True(vm.Copies[1].IsSelected);
        RpoSheetCopyViewModel broken = vm.Copies[2];
        Assert.False(broken.IsReadable);
        Assert.False(broken.IsSelected);
        Assert.Contains("(unreadable)", broken.DetailText, StringComparison.Ordinal);
        Assert.True(vm.HasCopies);
        Assert.True(vm.ExportCommand.CanExecute(null));
    }

    [Fact]
    public void SelectNone_DisablesExport_SelectAllTicksOnlyTheReadableCopies()
    {
        RpoSheetViewModel vm = NewViewModel(allow: true);

        vm.SelectNoneCommand.Execute(null);

        Assert.All(vm.Copies, c => Assert.False(c.IsSelected));
        Assert.False(vm.ExportCommand.CanExecute(null));

        vm.SelectAllCommand.Execute(null);

        Assert.Equal([true, true, false], vm.Copies.Select(c => c.IsSelected));
        Assert.True(vm.ExportCommand.CanExecute(null));
    }

    [Fact]
    public async Task Export_WritesTheTickedScenariosSheets_AndLeavesTheCopiesUnchanged()
    {
        Dictionary<string, byte[]> before = Bytes();
        RpoSheetViewModel vm = NewViewModel(allow: true);
        string[] expected = [.. RpoSheet.BuildAll([Scenario(IdA), Scenario(IdB)]).Select(s => s.Name)];

        await vm.ExportCommand.ExecuteAsync(null);

        Assert.Equal([Zoa + "-RPO-sheet.xlsx"], _suggested);
        Assert.Equal([(Zoa, IdA), (Zoa, IdB)], _guarded);
        Assert.True(File.Exists(OutputPath), vm.StatusText);
        using (var workbook = new XLWorkbook(OutputPath))
        {
            Assert.Equal([RpoSheet.SummarySheetName, .. expected], workbook.Worksheets.Select(w => w.Name));
        }

        Assert.Equal($"Wrote 2 scenarios to {Path.GetFileName(OutputPath)}", vm.StatusText);
        Dictionary<string, byte[]> after = Bytes();
        Assert.Equal(before.Keys.Order(), after.Keys.Order());
        Assert.All(before, pair => Assert.Equal(pair.Value, after[pair.Key]));
    }

    [Fact]
    public async Task GuardCancel_WritesNothing()
    {
        RpoSheetViewModel vm = NewViewModel(allow: false);

        await vm.ExportCommand.ExecuteAsync(null);

        Assert.Equal([(Zoa, IdA)], _guarded);
        Assert.Empty(_suggested);
        Assert.False(File.Exists(OutputPath));
        Assert.False(Directory.Exists(Path.GetDirectoryName(OutputPath)));
        Assert.Equal("Export cancelled", vm.StatusText);
    }

    [Fact]
    public void AnArtccWithNoCopies_HasNone_AndExportIsDisabled()
    {
        RpoSheetViewModel vm = NewViewModel(allow: true, artccId: "ZNY");

        Assert.Empty(vm.Copies);
        Assert.False(vm.HasCopies);
        Assert.False(vm.ExportCommand.CanExecute(null));
    }

    [Fact]
    public async Task ACopyDeletedAfterTheListOpened_IsSkippedAndNamed()
    {
        RpoSheetViewModel vm = NewViewModel(allow: true);
        string nameB = ScenarioName(IdB);
        string expected = RpoSheet.BuildAll([Scenario(IdA)])[0].Name;
        File.Delete(_store.GetWorkingCopyPath(Zoa, IdB));

        await vm.ExportCommand.ExecuteAsync(null);

        Assert.Equal($"Wrote 1 scenario to {Path.GetFileName(OutputPath)}; skipped unreadable: {nameB}", vm.StatusText);
        using var workbook = new XLWorkbook(OutputPath);
        Assert.Equal([RpoSheet.SummarySheetName, expected], workbook.Worksheets.Select(w => w.Name));
    }

    [Fact]
    public async Task EveryTickedCopyUnreadable_WritesNothing()
    {
        RpoSheetViewModel vm = NewViewModel(allow: true);
        string nameA = ScenarioName(IdA);
        string nameB = ScenarioName(IdB);
        File.Delete(_store.GetWorkingCopyPath(Zoa, IdA));
        File.Delete(_store.GetWorkingCopyPath(Zoa, IdB));

        await vm.ExportCommand.ExecuteAsync(null);

        Assert.Equal($"Nothing written: no ticked copy could be read ({nameA}, {nameB})", vm.StatusText);
        Assert.False(File.Exists(OutputPath));
    }

    [Fact]
    public async Task AWriteFailure_IsTheStatus()
    {
        // The picked path is a folder, which no workbook can be saved over.
        string folder = Path.Combine(_root, "a-folder.xlsx");
        Directory.CreateDirectory(folder);
        RpoSheetViewModel vm = NewViewModel(allow: true, path: folder);

        await vm.ExportCommand.ExecuteAsync(null);

        Assert.StartsWith("Couldn't write the RPO sheet: ", vm.StatusText, StringComparison.Ordinal);
        Assert.False(File.Exists(folder));
    }

    [Fact]
    public async Task TheEditorsGuard_OpenCopyWithUnsavedEdits_CancelWritesNothing()
    {
        using var fx = new ScenarioEditorFixture();
        fx.AddCopy("L1", "Lima");
        byte[] before = fx.CopyBytes("L1");
        (_, ScenarioEditorViewModel editor) = await fx.OpenEditorOn("L1");
        Assert.True(editor.Session!.Edit("Rename", s => s.Name = "Lima Two"));
        Assert.True(editor.IsDirty);
        fx.Prompts.Answers.Enqueue(UnsavedChangesChoice.Cancel);
        List<string> picked = [];
        RpoSheetViewModel vm = Assert.IsType<RpoSheetViewModel>(
            editor.CreateRpoSheet(name =>
            {
                picked.Add(name);
                return Task.FromResult<string?>(OutputPath);
            })
        );
        Assert.True(Assert.Single(vm.Copies).IsSelected);

        await fx.Ui.Run(vm.ExportCommand.ExecuteAsync(null));

        Assert.Equal(["Lima Two"], fx.Prompts.UnsavedAsked);
        Assert.Equal([UnsavedChangesContext.Export], fx.Prompts.UnsavedContexts);
        Assert.Empty(picked);
        Assert.False(File.Exists(OutputPath));
        Assert.Equal("Export cancelled", vm.StatusText);
        Assert.True(editor.IsDirty);
        Assert.Equal(before, fx.CopyBytes("L1"));
    }

    [Fact]
    public async Task SidecarRpoNote_ReachesItsAircraftsWorkbookRow()
    {
        string checkout = SidecarCheckoutTestFolder.Create(
            Zoa,
            IdA,
            """{"aircraft": {"01H06NVK7VN8BS7MCDXHKJZ7MR": {"yaatRpoNote": "Hold for release"}}}"""
        );
        try
        {
            RpoSheetViewModel vm = NewViewModel(allow: true, checkout: checkout);

            await vm.ExportCommand.ExecuteAsync(null);

            using var workbook = new XLWorkbook(OutputPath);
            IXLWorksheet sheet = workbook.Worksheet(ScenarioName(IdA));
            IXLCell callsign = sheet.CellsUsed().Single(cell => cell.GetString() == "SWA5456");
            IXLCell notesHeader = sheet
                .CellsUsed()
                .Where(cell => (cell.GetString() == "Notes") && (cell.Address.ColumnNumber > callsign.Address.ColumnNumber))
                .OrderBy(cell => cell.Address.ColumnNumber)
                .First();
            Assert.Equal("Hold for release", sheet.Cell(callsign.Address.RowNumber, notesHeader.Address.ColumnNumber).GetString());
        }
        finally
        {
            Directory.Delete(checkout, recursive: true);
        }
    }

    [Fact]
    public async Task UnreadableSidecar_ItsCopyIsStillWritten()
    {
        string checkout = SidecarCheckoutTestFolder.Create(Zoa, IdA, "{ not json");
        try
        {
            RpoSheetViewModel vm = NewViewModel(allow: true, checkout: checkout);
            string[] expected = [.. RpoSheet.BuildAll([Scenario(IdA), Scenario(IdB)]).Select(s => s.Name)];

            await vm.ExportCommand.ExecuteAsync(null);

            Assert.Equal($"Wrote 2 scenarios to {Path.GetFileName(OutputPath)}", vm.StatusText);
            using var workbook = new XLWorkbook(OutputPath);
            Assert.Equal([RpoSheet.SummarySheetName, .. expected], workbook.Worksheets.Select(w => w.Name));
        }
        finally
        {
            Directory.Delete(checkout, recursive: true);
        }
    }

    private RpoSheetViewModel NewViewModel(bool allow, string? path = null, string artccId = Zoa, string? checkout = null) =>
        new(
            _store,
            artccId,
            (artccId, id) =>
            {
                _guarded.Add((artccId, id));
                return Task.FromResult(allow);
            },
            suggested =>
            {
                _suggested.Add(suggested);
                if (path is not null)
                {
                    return Task.FromResult<string?>(path);
                }

                Directory.CreateDirectory(Path.GetDirectoryName(OutputPath)!);
                return Task.FromResult<string?>(OutputPath);
            },
            () => checkout
        );

    private Scenario Scenario(string id) => ScenarioDocument.Read(_store.ReadWorkingCopyText(Zoa, id)).Scenario;

    private string ScenarioName(string id) => Scenario(id).Name;

    // Every file under the ARTCC's local folder, by path, so a rewritten copy or sidecar shows.
    private Dictionary<string, byte[]> Bytes() =>
        Directory
            .EnumerateFiles(Path.GetDirectoryName(_store.GetWorkingCopyPath(Zoa, IdA))!)
            .ToDictionary(path => path, File.ReadAllBytes, StringComparer.OrdinalIgnoreCase);

    private static string Fixture(string relative) => File.ReadAllText(Path.Combine(TestDataDir, relative));
}
