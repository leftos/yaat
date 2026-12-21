using System.IO.Compression;
using System.Net;
using System.Text;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using Xunit;
using Yaat.Client.Services;
using Yaat.Client.Services.Registry;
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
using Yaat.Sim.Testing;

namespace Yaat.Client.UI.Tests.Views;

/// <summary>
/// The N-number finder window from the Scenario Editor's Tools menu, its registry store built from the committed extract
/// (tests/Yaat.Client.Tests/TestData/Registry) through a stub HTTP handler, so no test reaches the network: the item needs
/// an open copy, opens one modeless window a second click brings forward, shows the progress and Cancel while a build runs
/// and a cancel leaves no store, a pick updates the aircraft grid, taken rows are greyed, and the window closes with the
/// copy and the editor and disposes its view model.
/// </summary>
public sealed class NNumberFinderWindowTests : IDisposable
{
    private const string Zoa = "ZOA";
    private const string CopyId = "01HE9T5V1R7MZQ3KJ8W2NXD4GB";
    private const string OakId = "01HHWYG5C2DCFR09A7S5A0Q0KP";

    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(30);

    private readonly string _dir = YaatPaths.Combine("nnumber-finder-window-tests", Guid.NewGuid().ToString("N"));
    private readonly StubRegistryHandler _handler = new();
    private readonly List<NNumberStoreCache> _caches = [];

    public NNumberFinderWindowTests() => TestVnasData.EnsureAircraftDataInitialized();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private string StorePath => Path.Combine(_dir, "nnumber.sqlite");

    public void Dispose()
    {
        foreach (NNumberStoreCache cache in _caches)
        {
            cache.Dispose();
        }

        if (Directory.Exists(_dir))
        {
            Directory.Delete(_dir, recursive: true);
        }
    }

    [AvaloniaFact]
    public async Task MenuItem_DisabledWithNoCopy_EnabledWithOne()
    {
        ScenarioEditorWindow window = NewEditorWindow(OakStore(), new QuietPrompts(), NewCache());
        try
        {
            await ShowAsync(window);
            MenuItem item = window.FindControl<MenuItem>("NNumberFinderMenuItem")!;
            Assert.Equal("N-number finder…", item.Header);
            Assert.False(item.IsEnabled);

            await OpenOakAsync(window);

            Assert.True(item.IsEnabled);
        }
        finally
        {
            CloseNow(window);
        }
    }

    [AvaloniaFact]
    public async Task OpensOnce_SecondClickActivatesTheSameWindow()
    {
        ScenarioEditorWindow window = NewEditorWindow(OakStore(), new QuietPrompts(), await BuiltCacheAsync());
        try
        {
            await ShowAsync(window);
            await OpenOakAsync(window);
            MenuItem item = window.FindControl<MenuItem>("NNumberFinderMenuItem")!;

            Click(item);
            NNumberFinderWindow finder = Assert.Single(FindersOf(window));
            Assert.True(finder.IsVisible);
            Assert.StartsWith("N-number finder - ", finder.Title, StringComparison.Ordinal);

            Click(item);

            Assert.Same(finder, Assert.Single(FindersOf(window)));
        }
        finally
        {
            CloseFinders(window);
            CloseNow(window);
        }
    }

    [AvaloniaFact]
    public async Task Build_ShowsProgressAndCancel_AndACancelLeavesNoStore()
    {
        NNumberStoreCache cache = NewCache();
        ScenarioEditorWindow window = NewEditorWindow(OakStore(), new QuietPrompts(), cache);
        try
        {
            await ShowAsync(window);
            await OpenOakAsync(window);
            Click(window.FindControl<MenuItem>("NNumberFinderMenuItem")!);
            NNumberFinderWindow finder = Assert.Single(FindersOf(window));
            NNumberFinderViewModel viewModel = Assert.IsType<NNumberFinderViewModel>(finder.DataContext);
            await WaitUntilAsync(() => viewModel.DownloadText.StartsWith("Download (about ", StringComparison.Ordinal));
            Button download = finder.FindControl<Button>("DownloadButton")!;
            Assert.True(download.IsEffectivelyVisible);
            Assert.Equal(viewModel.DownloadText, download.Content);

            _handler.Hold = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            Click(download);
            await WaitUntilAsync(() => viewModel.Status == NNumberFinderStatus.Building);

            Assert.True(finder.FindControl<ProgressBar>("BuildProgress")!.IsEffectivelyVisible);
            Assert.False(string.IsNullOrEmpty(finder.FindControl<TextBlock>("StageText")!.Text));
            Button cancel = finder.FindControl<Button>("CancelButton")!;
            Assert.True(cancel.IsEffectivelyVisible);
            Assert.Equal("Cancel", cancel.Content);
            Assert.False(download.IsEffectivelyVisible);

            Click(cancel);
            await WaitUntilAsync(() => viewModel.Status == NNumberFinderStatus.NeedsDownload);

            Assert.Equal(NNumberStoreStatus.Missing, cache.GetState().Status);
            Assert.False(File.Exists(StorePath));
            Assert.True(download.IsEffectivelyVisible);
        }
        finally
        {
            CloseFinders(window);
            CloseNow(window);
        }
    }

    [AvaloniaFact]
    public async Task Pick_UpdatesTheAircraftGrid()
    {
        ScenarioEditorWindow window = NewEditorWindow(OakStore(), new QuietPrompts(), await BuiltCacheAsync());
        try
        {
            await ShowAsync(window);
            await OpenOakAsync(window);
            ScenarioAircraftViewModel aircraft = window.Editor.Aircraft!;
            aircraft.Selected = aircraft.Rows.Single(r => r.Callsign == "SWA1822");
            Click(window.FindControl<MenuItem>("NNumberFinderMenuItem")!);
            NNumberFinderWindow finder = Assert.Single(FindersOf(window));
            NNumberFinderViewModel viewModel = Assert.IsType<NNumberFinderViewModel>(finder.DataContext);
            await WaitUntilAsync(() => viewModel.Rows.Any(r => r.NNumber == "N6605D"));

            finder.FindControl<ListBox>("RowList")!.SelectedItem = viewModel.Rows.Single(r => r.NNumber == "N6605D");
            MainWindowHost.Pump();
            Button pick = finder.FindControl<Button>("PickButton")!;
            Assert.Equal("Use for selected aircraft", pick.Content);
            Assert.True(pick.IsEffectivelyEnabled);
            Click(pick);

            Assert.Contains(aircraft.Rows, r => r.Callsign == "N6605D");
            Assert.DoesNotContain(aircraft.Rows, r => r.Callsign == "SWA1822");
        }
        finally
        {
            CloseFinders(window);
            CloseNow(window);
        }
    }

    [AvaloniaFact]
    public async Task TakenRows_AreGreyed_WithTheirTooltip()
    {
        ScenarioEditorWindow window = NewEditorWindow(OakStore(), new QuietPrompts(), await BuiltCacheAsync());
        try
        {
            await ShowAsync(window);
            await OpenOakAsync(window);
            ScenarioAircraftViewModel aircraft = window.Editor.Aircraft!;
            aircraft.Selected = aircraft.Rows.Single(r => r.Callsign == "SWA1822");
            Click(window.FindControl<MenuItem>("NNumberFinderMenuItem")!);
            NNumberFinderWindow finder = Assert.Single(FindersOf(window));
            NNumberFinderViewModel viewModel = Assert.IsType<NNumberFinderViewModel>(finder.DataContext);
            await WaitUntilAsync(() => viewModel.Rows.Any(r => r.NNumber == "N6605D"));
            ListBox list = finder.FindControl<ListBox>("RowList")!;
            NNumberFinderRow row = viewModel.Rows.Single(r => r.NNumber == "N6605D");
            list.SelectedItem = row;
            MainWindowHost.Pump();
            Click(finder.FindControl<Button>("PickButton")!);

            // Another aircraft selected: the callsign the pick gave SWA1822 is now taken.
            aircraft.Selected = aircraft.Rows.First(r => r.Callsign != "N6605D");
            MainWindowHost.Pump();
            list.ScrollIntoView(row);
            MainWindowHost.Pump();

            Assert.True(row.IsTaken);
            Grid cells = list.ContainerFromItem(row)!.GetVisualDescendants().OfType<Grid>().First(g => g.Name == "RowGrid");
            Assert.True(cells.Opacity < 1);
            Assert.Equal(NNumberFinderRow.TakenToolTipText, ToolTip.GetTip(cells));
            Assert.False(finder.FindControl<Button>("PickButton")!.IsEffectivelyEnabled);
        }
        finally
        {
            CloseFinders(window);
            CloseNow(window);
        }
    }

    [AvaloniaFact]
    public async Task ClosingTheFinder_DisposesItsVm()
    {
        ScenarioEditorWindow window = NewEditorWindow(OakStore(), new QuietPrompts(), await BuiltCacheAsync());
        try
        {
            await ShowAsync(window);
            await OpenOakAsync(window);
            Click(window.FindControl<MenuItem>("NNumberFinderMenuItem")!);
            NNumberFinderWindow finder = Assert.Single(FindersOf(window));
            NNumberFinderViewModel viewModel = Assert.IsType<NNumberFinderViewModel>(finder.DataContext);
            Assert.False(viewModel.IsDisposed);

            finder.Close();
            MainWindowHost.Pump();

            Assert.True(viewModel.IsDisposed);
            Assert.Empty(FindersOf(window));
        }
        finally
        {
            CloseFinders(window);
            CloseNow(window);
        }
    }

    [AvaloniaFact]
    public async Task ClosesWithTheCopy()
    {
        LocalScenarioStore store = OakStore();
        store.CreateLocalScenario(Zoa, $$"""{"id":"{{CopyId}}","name":"SMF_APP - Sacramento Arrivals","artccId":"ZOA"}""", CopyId);
        ScenarioEditorWindow window = NewEditorWindow(store, new QuietPrompts(), await BuiltCacheAsync());
        try
        {
            await ShowAsync(window);
            await OpenOakAsync(window);
            Click(window.FindControl<MenuItem>("NNumberFinderMenuItem")!);
            NNumberFinderViewModel viewModel = Assert.IsType<NNumberFinderViewModel>(Assert.Single(FindersOf(window)).DataContext);

            ScenarioBrowserViewModel browser = window.Browser;
            browser.SelectedLocalRow = browser.LocalRows.Single(row => row.Id == CopyId);
            await browser.OpenCommand.ExecuteAsync(null);
            await window.Editor.OpenTask.WaitAsync(Limit, Ct);
            MainWindowHost.Pump();

            Assert.Empty(FindersOf(window));
            Assert.True(viewModel.IsDisposed);
        }
        finally
        {
            CloseFinders(window);
            CloseNow(window);
        }
    }

    [AvaloniaFact]
    public async Task ClosingTheEditor_ClosesTheFinder()
    {
        ScenarioEditorWindow window = NewEditorWindow(OakStore(), new QuietPrompts(), await BuiltCacheAsync());
        bool closed = false;
        try
        {
            await ShowAsync(window);
            await OpenOakAsync(window);
            Click(window.FindControl<MenuItem>("NNumberFinderMenuItem")!);
            NNumberFinderWindow finder = Assert.Single(FindersOf(window));

            CloseNow(window);
            closed = true;
            MainWindowHost.Pump();

            Assert.DoesNotContain(finder, OpenWindows.All);
        }
        finally
        {
            if (!closed)
            {
                CloseFinders(window);
                CloseNow(window);
            }
        }
    }

    private static NNumberFinderWindow[] FindersOf(ScenarioEditorWindow window) =>
        [.. OpenWindows.All.OfType<NNumberFinderWindow>().Where(w => ReferenceEquals(w.Owner, window))];

    private static void CloseFinders(ScenarioEditorWindow window)
    {
        foreach (NNumberFinderWindow finder in FindersOf(window))
        {
            finder.Close();
        }

        MainWindowHost.Pump();
    }

    // Pumps the UI thread until the condition holds: the finder's store reads land through posted results.
    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        DateTime deadline = DateTime.UtcNow + Limit;
        while (true)
        {
            MainWindowHost.Pump();
            if (condition())
            {
                return;
            }

            Assert.True(DateTime.UtcNow < deadline, "Hung: the condition never held.");
            await Task.Delay(20, Ct);
        }
    }

    private async Task<NNumberStoreCache> BuiltCacheAsync()
    {
        NNumberStoreCache cache = NewCache();
        await cache.RebuildAsync(null, Ct).WaitAsync(Limit, Ct);
        return cache;
    }

    private NNumberStoreCache NewCache()
    {
        var cache = new NNumberStoreCache(StorePath, TimeProvider.System, new NNumberRegistryDownloader(new SharedHandler(_handler)));
        _caches.Add(cache);
        return cache;
    }

    private static byte[] Zip(params string[] fileNames)
    {
        string registryDir = Path.Combine(ModuleInit.FindRepoRoot(), "tests", "Yaat.Client.Tests", "TestData", "Registry");
        using var buffer = new MemoryStream();
        using (var zip = new ZipArchive(buffer, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (string name in fileNames)
            {
                zip.CreateEntryFromFile(Path.Combine(registryDir, name), name);
            }
        }

        return buffer.ToArray();
    }

    /// <summary>Serves the two zips built from the committed extract by URL; while Hold is set, each request waits on it.</summary>
    private sealed class StubRegistryHandler
    {
        public byte[] Registry { get; } = Zip("MASTER.txt", "ACFTREF.txt");

        public byte[] PostalCodes { get; } = Zip("US.txt");

        public TaskCompletionSource? Hold { get; set; }

        public async Task<HttpResponseMessage> RespondAsync(HttpRequestMessage request, CancellationToken ct)
        {
            if (Hold is { } hold)
            {
                await hold.Task.WaitAsync(ct);
            }

            byte[] body = request.RequestUri!.AbsoluteUri switch
            {
                NNumberRegistryDownloader.RegistryUrl => Registry,
                NNumberRegistryDownloader.PostalCodeUrl => PostalCodes,
                _ => throw new InvalidOperationException($"No stub body for {request.RequestUri}."),
            };
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(body) };
        }
    }

    /// <summary>One downloader's handler over the test's shared stub, which outlives each downloader.</summary>
    private sealed class SharedHandler(StubRegistryHandler stub) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            stub.RespondAsync(request, cancellationToken);
    }

    private static void Click(MenuItem item)
    {
        item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        MainWindowHost.Pump();
    }

    // A raised Click event does not run a button's command, so a bound button is pressed through its command, as a click
    // on an enabled button runs it.
    private static void Click(Button button)
    {
        Assert.True(button.IsEffectivelyEnabled);
        button.Command!.Execute(button.CommandParameter);
        MainWindowHost.Pump();
    }

    private static async Task ShowAsync(ScenarioEditorWindow window)
    {
        window.Show();
        MainWindowHost.Pump();
        await window.BrowserReady.WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);
        MainWindowHost.Pump();
    }

    private static async Task OpenOakAsync(ScenarioEditorWindow window)
    {
        ScenarioBrowserViewModel browser = window.Browser;
        browser.SelectedTab = ScenarioBrowserTab.Local;
        browser.SelectedLocalRow = browser.LocalRows.Single(row => row.Id == OakId);
        await browser.OpenCommand.ExecuteAsync(null);
        await window.Editor.OpenTask.WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);
        await window.Editor.General!.PickersLoaded.WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);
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

    private static ScenarioEditorWindow NewEditorWindow(LocalScenarioStore store, IScenarioBrowserPrompts prompts, NNumberStoreCache cache)
    {
        var preferences = new UserPreferences();
        string snapshot = File.ReadAllText(SimTestData("artcc-zoa-snapshot.json"));
        var configs = new ArtccConfigSource(
            new HttpClient(new ZoaOnlyHandler(snapshot)),
            YaatPaths.Combine("scenario-editor-tests", Guid.NewGuid().ToString("N"), "artcc"),
            () => DateTime.UtcNow
        );
        var window = new ScenarioEditorWindow(
            preferences,
            _ =>
                ScenarioBrowserServices.ForApp(preferences, prompts, new StubAccess([Zoa])) with
                {
                    Store = store,
                    Download = NeverFinishes,
                    Configs = configs,
                    DownloadVideoMaps = (_, _, _) => Task.FromResult<VideoMapData?>(null),
                },
            _ => new FakeFilePickerService(),
            new ScenarioMapSources(NoLayouts, NoGeoJson),
            Task.CompletedTask
        )
        {
            NNumberCache = cache,
        };
        return window;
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
