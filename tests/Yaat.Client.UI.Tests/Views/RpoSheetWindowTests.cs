using System.Net;
using System.Text;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Xunit;
using Yaat.Client.Services;
using Yaat.Client.UI.Tests.Fakes;
using Yaat.Client.UI.Tests.Helpers;
using Yaat.Client.ViewModels.Authoring;
using Yaat.Client.Views;
using Yaat.Client.Views.Authoring;
using Yaat.Sim;
using Yaat.Sim.Authoring;
using Yaat.Sim.Data;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Data.Vnas;

namespace Yaat.Client.UI.Tests.Views;

/// <summary>
/// Export RPO sheet from the Scenario Editor's Tools menu: the item is enabled once an ARTCC is shown, with no copy open,
/// and disabled with none; it opens one modeless window owned by the editor that a second click brings forward; the
/// window lists the ARTCC's working copies, or says it has none with Export disabled; it stays open when another copy
/// opens, closes when the shown ARTCC switches (the next click opens one for the new ARTCC), and closes with the editor.
/// </summary>
public class RpoSheetWindowTests
{
    private const string Zoa = "ZOA";
    private const string Zny = "ZNY";
    private const string CopyId = "01HE9T5V1R7MZQ3KJ8W2NXD4GB";
    private const string OakId = "01HHWYG5C2DCFR09A7S5A0Q0KP";

    [AvaloniaFact]
    public async Task MenuItem_EnabledWithNoCopyOpen()
    {
        ScenarioEditorWindow window = NewEditorWindow(OakStore(), new QuietPrompts());
        try
        {
            await ShowAsync(window);
            MenuItem item = window.FindControl<MenuItem>("RpoSheetMenuItem")!;

            Assert.Equal("Export RPO sheet…", item.Header);
            Assert.Null(window.Editor.Session);
            Assert.True(item.IsEnabled);
        }
        finally
        {
            CloseNow(window);
        }
    }

    [AvaloniaFact]
    public async Task MenuItem_DisabledWithNoArtcc()
    {
        ScenarioEditorWindow window = NewEditorWindow(OakStore(), new QuietPrompts(), []);
        try
        {
            await ShowAsync(window);
            MenuItem item = window.FindControl<MenuItem>("RpoSheetMenuItem")!;

            Assert.False(window.Browser.HasArtcc);
            Assert.False(item.IsEnabled);

            Click(item);

            Assert.Empty(SheetsOf(window));
        }
        finally
        {
            CloseSheets(window);
            CloseNow(window);
        }
    }

    [AvaloniaFact]
    public async Task NoWorkingCopies_ShowsTheNoCopiesText_ExportDisabled()
    {
        var store = new LocalScenarioStore(YaatPaths.Combine("scenario-editor-tests", Guid.NewGuid().ToString("N")));
        ScenarioEditorWindow window = NewEditorWindow(store, new QuietPrompts());
        try
        {
            await ShowAsync(window);
            Click(window.FindControl<MenuItem>("RpoSheetMenuItem")!);
            RpoSheetWindow sheet = Assert.Single(SheetsOf(window));

            TextBlock none = sheet.FindControl<TextBlock>("NoCopiesText")!;
            Assert.True(none.IsVisible);
            Assert.Equal(RpoSheetViewModel.NoCopiesText, none.Text);
            Assert.Equal("No working copies", none.Text);
            Assert.Equal(0, sheet.FindControl<ItemsControl>("CopyList")!.ItemCount);
            Assert.False(sheet.FindControl<Button>("ExportButton")!.IsEffectivelyEnabled);
        }
        finally
        {
            CloseSheets(window);
            CloseNow(window);
        }
    }

    [AvaloniaFact]
    public async Task SwitchingTheArtcc_ClosesTheWindow_TheNextClickOpensOneForTheNewArtcc()
    {
        var shared = new UserPreferences();
        string? lastArtcc = shared.ScenarioEditorLastArtcc;
        ScenarioEditorWindow window = NewEditorWindow(OakStore(), new QuietPrompts(), [Zoa, Zny]);
        try
        {
            await ShowAsync(window);
            ScenarioBrowserViewModel browser = window.Browser;
            string first = browser.SelectedArtcc!;
            string other = (first == Zoa) ? Zny : Zoa;
            MenuItem item = window.FindControl<MenuItem>("RpoSheetMenuItem")!;
            Click(item);
            RpoSheetWindow sheet = Assert.Single(SheetsOf(window));
            Assert.Equal(first, Assert.IsType<RpoSheetViewModel>(sheet.DataContext).ArtccId);

            browser.SelectedArtcc = other;
            await browser.ArtccSwitch.WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);
            MainWindowHost.Pump();

            Assert.Equal(other, browser.SelectedArtcc);
            Assert.Empty(SheetsOf(window));
            Assert.DoesNotContain(sheet, OpenWindows.All);

            Click(item);
            RpoSheetWindow reopened = Assert.Single(SheetsOf(window));
            Assert.NotSame(sheet, reopened);
            Assert.Equal(other, Assert.IsType<RpoSheetViewModel>(reopened.DataContext).ArtccId);
        }
        finally
        {
            CloseSheets(window);
            CloseNow(window);
            if (new UserPreferences().ScenarioEditorLastArtcc != lastArtcc)
            {
                shared.SetScenarioEditorLastArtcc(lastArtcc);
            }
        }
    }

    [AvaloniaFact]
    public async Task OpensOnce_SecondClickActivatesTheSameWindow()
    {
        ScenarioEditorWindow window = NewEditorWindow(OakStore(), new QuietPrompts());
        try
        {
            await ShowAsync(window);
            MenuItem item = window.FindControl<MenuItem>("RpoSheetMenuItem")!;

            Click(item);
            RpoSheetWindow sheet = Assert.Single(SheetsOf(window));
            Assert.True(sheet.IsVisible);

            Click(item);

            Assert.Same(sheet, Assert.Single(SheetsOf(window)));
        }
        finally
        {
            CloseSheets(window);
            CloseNow(window);
        }
    }

    [AvaloniaFact]
    public async Task ListsTheSeededCopies()
    {
        LocalScenarioStore store = OakStore();
        store.CreateLocalScenario(Zoa, $$"""{"id":"{{CopyId}}","name":"SMF_APP - Sacramento Arrivals","artccId":"ZOA"}""", CopyId);
        ScenarioEditorWindow window = NewEditorWindow(store, new QuietPrompts());
        try
        {
            await ShowAsync(window);
            Click(window.FindControl<MenuItem>("RpoSheetMenuItem")!);
            RpoSheetWindow sheet = Assert.Single(SheetsOf(window));
            RpoSheetViewModel viewModel = Assert.IsType<RpoSheetViewModel>(sheet.DataContext);

            Assert.Equal([CopyId, OakId], viewModel.Copies.Select(c => c.Id));
            Assert.Equal("SMF_APP - Sacramento Arrivals", viewModel.Copies[0].Name);
            Assert.Equal(2, sheet.FindControl<ItemsControl>("CopyList")!.ItemCount);
            Assert.False(sheet.FindControl<TextBlock>("NoCopiesText")!.IsVisible);
            Assert.True(sheet.FindControl<Button>("ExportButton")!.IsEffectivelyEnabled);
        }
        finally
        {
            CloseSheets(window);
            CloseNow(window);
        }
    }

    [AvaloniaFact]
    public async Task StaysOpen_WhenAnotherCopyOpens()
    {
        LocalScenarioStore store = OakStore();
        store.CreateLocalScenario(Zoa, $$"""{"id":"{{CopyId}}","name":"SMF_APP - Sacramento Arrivals","artccId":"ZOA"}""", CopyId);
        ScenarioEditorWindow window = NewEditorWindow(store, new QuietPrompts());
        try
        {
            await ShowAsync(window);
            await OpenAsync(window, OakId);
            Click(window.FindControl<MenuItem>("RpoSheetMenuItem")!);
            RpoSheetWindow sheet = Assert.Single(SheetsOf(window));

            await OpenAsync(window, CopyId);

            Assert.Same(sheet, Assert.Single(SheetsOf(window)));
        }
        finally
        {
            CloseSheets(window);
            CloseNow(window);
        }
    }

    [AvaloniaFact]
    public async Task ClosingTheEditor_ClosesTheSheetWindow()
    {
        ScenarioEditorWindow window = NewEditorWindow(OakStore(), new QuietPrompts());
        bool closed = false;
        try
        {
            await ShowAsync(window);
            Click(window.FindControl<MenuItem>("RpoSheetMenuItem")!);
            RpoSheetWindow sheet = Assert.Single(SheetsOf(window));

            CloseNow(window);
            closed = true;
            MainWindowHost.Pump();

            Assert.DoesNotContain(sheet, OpenWindows.All);
        }
        finally
        {
            if (!closed)
            {
                CloseSheets(window);
                CloseNow(window);
            }
        }
    }

    private static RpoSheetWindow[] SheetsOf(ScenarioEditorWindow window) =>
        [.. OpenWindows.All.OfType<RpoSheetWindow>().Where(w => ReferenceEquals(w.Owner, window))];

    private static void CloseSheets(ScenarioEditorWindow window)
    {
        foreach (RpoSheetWindow sheet in SheetsOf(window))
        {
            sheet.Close();
        }

        MainWindowHost.Pump();
    }

    private static void Click(MenuItem item)
    {
        item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        MainWindowHost.Pump();
    }

    private static async Task ShowAsync(ScenarioEditorWindow window)
    {
        window.Show();
        MainWindowHost.Pump();
        await window.BrowserReady.WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);
        MainWindowHost.Pump();
    }

    private static async Task OpenAsync(ScenarioEditorWindow window, string id)
    {
        ScenarioBrowserViewModel browser = window.Browser;
        browser.SelectedTab = ScenarioBrowserTab.Local;
        browser.SelectedLocalRow = browser.LocalRows.Single(row => row.Id == id);
        await browser.OpenCommand.ExecuteAsync(null);
        await window.Editor.OpenTask.WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);
        MainWindowHost.Pump();
    }

    // Closes without the unsaved-changes question, which would show a real dialog and hold the window open.
    private static void CloseNow(ScenarioEditorWindow window)
    {
        window.CanCloseNow = () => Task.FromResult(true);
        window.Close();
    }

    private static LocalScenarioStore OakStore()
    {
        var store = new LocalScenarioStore(YaatPaths.Combine("scenario-editor-tests", Guid.NewGuid().ToString("N")));
        store.CreateLocalScenario(Zoa, File.ReadAllText(SimTestData("issue153-s2-oak-5-2-scenario.json")), OakId);
        return store;
    }

    private static ScenarioEditorWindow NewEditorWindow(LocalScenarioStore store, IScenarioBrowserPrompts prompts, string[]? artccs = null)
    {
        var preferences = new UserPreferences();
        string snapshot = File.ReadAllText(SimTestData("artcc-zoa-snapshot.json"));
        var configs = new ArtccConfigSource(
            new HttpClient(new ZoaOnlyHandler(snapshot)),
            YaatPaths.Combine("scenario-editor-tests", Guid.NewGuid().ToString("N"), "artcc"),
            () => DateTime.UtcNow
        );
        return new ScenarioEditorWindow(
            preferences,
            _ =>
                ScenarioBrowserServices.ForApp(preferences, prompts, new StubAccess(artccs ?? [Zoa])) with
                {
                    Store = store,
                    Download = NeverFinishes,
                    Configs = configs,
                    DownloadVideoMaps = (_, _, _) => Task.FromResult<VideoMapData?>(null),
                },
            _ => new FakeFilePickerService(),
            new ScenarioMapSources(NoLayouts, NoGeoJson),
            Task.CompletedTask
        );
    }

    private static Task<AirportGroundLayout?> NoLayouts(string airportId, CancellationToken ct) => Task.FromResult<AirportGroundLayout?>(null);

    private static Task<HttpCacheResult?> NoGeoJson(string airportId, CancellationToken ct) => Task.FromResult<HttpCacheResult?>(null);

    private static async Task<DownloadReport> NeverFinishes(string artccId, IProgress<DownloadProgress> progress, CancellationToken ct)
    {
        await Task.Delay(Timeout.Infinite, ct);
        throw new OperationCanceledException(ct);
    }

    private static string SimTestData(string name)
    {
        for (DirectoryInfo? dir = new(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            string path = Path.Combine(dir.FullName, "tests", "Yaat.Sim.Tests", "TestData", name);
            if (File.Exists(path))
            {
                return path;
            }
        }

        throw new InvalidOperationException($"Cannot find tests/Yaat.Sim.Tests/TestData/{name}.");
    }

    private sealed class StubAccess(string[] artccs) : IArtccAccessSource
    {
        public Task<IReadOnlyList<string>> GetEditableArtccsAsync(CancellationToken ct) => Task.FromResult<IReadOnlyList<string>>(artccs);
    }

    // The window's dialogs: the unsaved question answers Discard and no other question is asked.
    private sealed class QuietPrompts : IScenarioBrowserPrompts
    {
        public Task<bool> ConfirmDeleteAsync(ScenarioBrowserRowViewModel row) => Task.FromResult(false);

        public Task<bool> ConfirmRemoveAircraftAsync(int count) => Task.FromResult(true);

        public Task<IReadOnlyList<string>> PickImportFilesAsync() => Task.FromResult<IReadOnlyList<string>>([]);

        public Task<string?> PickCompareFileAsync() => Task.FromResult<string?>(null);

        public Task<string?> PickNotesSheetAsync() => Task.FromResult<string?>(null);

        public Task ShowNotesImportReportAsync(string report) => Task.FromException(new NotSupportedException("no import in these tests"));

        public Task<string?> PickSavePathAsync(string suggestedFileName) => Task.FromResult<string?>(null);

        public Task<ImportConflictAnswer> AskImportConflictAsync(ImportConflictQuestion question) =>
            Task.FromException<ImportConflictAnswer>(new NotSupportedException("no import in these tests"));

        public Task<string?> PickExportPathAsync(string suggestedFileName) => Task.FromResult<string?>(null);

        public Task<string?> PickExportZipPathAsync(string suggestedFileName) => Task.FromResult<string?>(null);

        public Task<string?> PickExportFolderAsync() => Task.FromResult<string?>(null);

        public Task<UnsavedChangesChoice> AskUnsavedChangesAsync(string scenarioName, UnsavedChangesContext context) =>
            Task.FromResult(UnsavedChangesChoice.Discard);

        public Task<bool> ConfirmReplaceOpenCopyAsync(string scenarioName) => Task.FromResult(false);

        public Task<bool> ConfirmReplaceRunningScenarioAsync(string scenarioName) => Task.FromResult(false);

        public Task<UnexportedChangesChoice> AskUnexportedChangesAsync(IReadOnlyList<string> names, UnexportedChangesContext context) =>
            Task.FromResult(UnexportedChangesChoice.Leave);

        public Task<UnsavedAndUnexportedChoice> AskUnsavedAndUnexportedAsync(
            string openName,
            IReadOnlyList<string> names,
            UnexportedChangesContext context
        ) => Task.FromResult(UnsavedAndUnexportedChoice.DiscardAndLeave);

        public Task<ScenarioMergeResult?> ShowMergeAsync(ScenarioMergeRequest request) => Task.FromResult<ScenarioMergeResult?>(null);

        public Task<ScenarioComparePick?> PickCompareAsync(ScenarioComparePickerViewModel picker) => Task.FromResult<ScenarioComparePick?>(null);
    }

    // data-api answers ZOA with the snapshot and every other ARTCC as the network being down.
    private sealed class ZoaOnlyHandler(string zoa) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            (request.RequestUri?.AbsolutePath.EndsWith("/" + Zoa, StringComparison.Ordinal) == true)
                ? Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(zoa, Encoding.UTF8, "application/json") })
                : Task.FromException<HttpResponseMessage>(new HttpRequestException("the network is down"));
    }
}
