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
/// Search and replace from the Scenario Editor's Tools menu: the item is directly before Procedure fixup, enabled with no copy open; it
/// opens one modeless window owned by the editor, titled with the shown ARTCC, that a second click brings forward; the
/// window stays open when another copy opens, closes when the shown ARTCC switches and when the editor closes; Preview
/// fills its list with one row per planned change.
/// </summary>
public class ScenarioSearchWindowTests
{
    private const string Zoa = "ZOA";
    private const string Zny = "ZNY";
    private const string CopyId = "01HE9T5V1R7MZQ3KJ8W2NXD4GB";
    private const string OakId = "01HHWYG5C2DCFR09A7S5A0Q0KP";

    [AvaloniaFact]
    public async Task MenuItem_IsDirectlyBeforeProcedureFixup_EnabledWithNoCopyOpen()
    {
        ScenarioEditorWindow window = NewEditorWindow(OakStore(), new QuietPrompts());
        try
        {
            await ShowAsync(window);
            MenuItem item = window.FindControl<MenuItem>("SearchReplaceMenuItem")!;
            MenuItem tools = window.FindControl<MenuItem>("ToolsMenu")!;

            Assert.Equal("Search and replace…", item.Header);
            MenuItem[] items = [.. tools.Items.OfType<MenuItem>()];
            Assert.Same(window.FindControl<MenuItem>("ProcedureFixupMenuItem"), items[Array.IndexOf(items, item) + 1]);
            Assert.Null(window.Editor.Session);
            Assert.True(item.IsEnabled);
        }
        finally
        {
            CloseNow(window);
        }
    }

    [AvaloniaFact]
    public async Task OpensOnce_TitledWithTheArtcc_SecondClickActivatesTheSameWindow()
    {
        ScenarioEditorWindow window = NewEditorWindow(OakStore(), new QuietPrompts());
        try
        {
            await ShowAsync(window);
            MenuItem item = window.FindControl<MenuItem>("SearchReplaceMenuItem")!;

            Click(item);
            ScenarioSearchWindow search = Assert.Single(SearchesOf(window));
            Assert.True(search.IsVisible);
            Assert.EndsWith("ZOA", search.Title, StringComparison.Ordinal);

            Click(item);

            Assert.Same(search, Assert.Single(SearchesOf(window)));
        }
        finally
        {
            CloseSearches(window);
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
            Click(window.FindControl<MenuItem>("SearchReplaceMenuItem")!);
            ScenarioSearchWindow search = Assert.Single(SearchesOf(window));

            await OpenAsync(window, CopyId);

            Assert.Same(search, Assert.Single(SearchesOf(window)));
        }
        finally
        {
            CloseSearches(window);
            CloseNow(window);
        }
    }

    [AvaloniaFact]
    public async Task SwitchingTheArtcc_ClosesTheWindow()
    {
        var shared = new UserPreferences();
        string? lastArtcc = shared.ScenarioEditorLastArtcc;
        ScenarioEditorWindow window = NewEditorWindow(OakStore(), new QuietPrompts(), [Zoa, Zny]);
        try
        {
            await ShowAsync(window);
            ScenarioBrowserViewModel browser = window.Browser;
            string other = (browser.SelectedArtcc == Zoa) ? Zny : Zoa;
            Click(window.FindControl<MenuItem>("SearchReplaceMenuItem")!);
            ScenarioSearchWindow search = Assert.Single(SearchesOf(window));

            browser.SelectedArtcc = other;
            await browser.ArtccSwitch.WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);
            MainWindowHost.Pump();

            Assert.Empty(SearchesOf(window));
            Assert.DoesNotContain(search, OpenWindows.All);
        }
        finally
        {
            CloseSearches(window);
            CloseNow(window);
            if (new UserPreferences().ScenarioEditorLastArtcc != lastArtcc)
            {
                shared.SetScenarioEditorLastArtcc(lastArtcc);
            }
        }
    }

    [AvaloniaFact]
    public async Task ClosingTheEditor_ClosesTheSearchWindow()
    {
        ScenarioEditorWindow window = NewEditorWindow(OakStore(), new QuietPrompts());
        bool closed = false;
        try
        {
            await ShowAsync(window);
            Click(window.FindControl<MenuItem>("SearchReplaceMenuItem")!);
            ScenarioSearchWindow search = Assert.Single(SearchesOf(window));

            CloseNow(window);
            closed = true;
            MainWindowHost.Pump();

            Assert.DoesNotContain(search, OpenWindows.All);
        }
        finally
        {
            if (!closed)
            {
                CloseSearches(window);
                CloseNow(window);
            }
        }
    }

    [AvaloniaFact]
    public async Task Preview_ListsOneRowPerPlannedChange()
    {
        ScenarioEditorWindow window = NewEditorWindow(OakStore(), new QuietPrompts());
        try
        {
            await ShowAsync(window);
            Click(window.FindControl<MenuItem>("SearchReplaceMenuItem")!);
            ScenarioSearchWindow search = Assert.Single(SearchesOf(window));
            ScenarioSearchViewModel vm = Assert.IsType<ScenarioSearchViewModel>(search.DataContext);
            vm.Replace.SelectFields(ScenarioSearchField.FlightPlanRules);
            vm.Replace.Pairs[0].Find = "IFR";
            vm.Replace.Pairs[0].ReplaceWith = "VFR";

            await vm.PreviewCommand.ExecuteAsync(null).WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);
            MainWindowHost.Pump();

            Assert.NotEmpty(vm.Rows);
            Assert.Equal(vm.Rows.Count, search.FindControl<ItemsControl>("RowList")!.ItemCount);
            Assert.Equal(vm.HitCountText, search.FindControl<TextBlock>("HitCountText")!.Text);
            Assert.Equal(vm.ApplyText, search.FindControl<Button>("ApplyButton")!.Content);
            Assert.False(search.FindControl<Button>("RevertButton")!.IsEffectivelyEnabled);
        }
        finally
        {
            CloseSearches(window);
            CloseNow(window);
        }
    }

    private static ScenarioSearchWindow[] SearchesOf(ScenarioEditorWindow window) =>
        [.. OpenWindows.All.OfType<ScenarioSearchWindow>().Where(w => ReferenceEquals(w.Owner, window))];

    private static void CloseSearches(ScenarioEditorWindow window)
    {
        foreach (ScenarioSearchWindow search in SearchesOf(window))
        {
            search.Close();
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

    private static ScenarioEditorWindow NewEditorWindow(LocalScenarioStore store, IScenarioBrowserPrompts prompts) =>
        NewEditorWindow(store, prompts, [Zoa]);

    private static ScenarioEditorWindow NewEditorWindow(LocalScenarioStore store, IScenarioBrowserPrompts prompts, string[] artccs)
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
                ScenarioBrowserServices.ForApp(preferences, prompts, new StubAccess(artccs)) with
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
