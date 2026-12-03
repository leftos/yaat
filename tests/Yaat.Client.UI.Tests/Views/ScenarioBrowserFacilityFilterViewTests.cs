using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.LogicalTree;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.Input;
using Xunit;
using Yaat.Client.Services;
using Yaat.Client.UI.Tests.Fakes;
using Yaat.Client.UI.Tests.Helpers;
using Yaat.Client.ViewModels.Authoring;
using Yaat.Client.Views.Authoring;
using Yaat.Sim;
using Yaat.Sim.Authoring;
using Yaat.Sim.Data;
using Yaat.Sim.Data.Airport;

namespace Yaat.Client.UI.Tests.Views;

/// <summary>
/// The Scenario Editor's browser lays a facility filter over each tab's list: both combo boxes exist by name and start on
/// "All", picking a facility narrows that tab's list while its header keeps the full count, and the list keeps its
/// selection through a refresh, a New and an Open that the filter hides; a refresh that removes the chosen facility shows
/// "All".
/// </summary>
public class ScenarioBrowserFacilityFilterViewTests
{
    private const string Zoa = "ZOA";

    [AvaloniaFact]
    public async Task BothTabs_HaveAFacilityFilter_AndPickingOneNarrowsTheLocalListOnly()
    {
        LocalScenarioStore store = SeededStore();
        ScenarioEditorWindow window = NewWindow(store, Zoa);
        try
        {
            await ShowAsync(window);
            ScenarioBrowserView view = window.FindControl<ScenarioBrowserView>("BrowserView")!;

            ComboBox localFilter = view.FindControl<ComboBox>("LocalFacilityFilter")!;
            ComboBox serverFilter = view.FindControl<ComboBox>("ServerFacilityFilter")!;
            Assert.NotNull(serverFilter);
            Assert.Equal([ScenarioBrowserViewModel.AllFacilities, "OAK", "SFO"], localFilter.Items.Cast<string>());

            localFilter.SelectedItem = "OAK";
            MainWindowHost.Pump();

            ListBox local = LocalList(window);
            Assert.Equal(["C1-OAK A", "C1-OAK B"], local.Items.Cast<ScenarioBrowserRowViewModel>().Select(r => r.Name));
            Assert.Equal("Local 3", HeaderText(view.FindControl<TabItem>("LocalTab")!));
        }
        finally
        {
            CloseNow(window);
        }
    }

    [AvaloniaFact]
    public async Task AtOpen_BothFacilityFiltersShowAll()
    {
        LocalScenarioStore store = SeededStore();
        ScenarioEditorWindow window = NewWindow(store, NothingDownloaded, Zoa);
        try
        {
            await ShowAsync(window);
            ScenarioBrowserView view = window.FindControl<ScenarioBrowserView>("BrowserView")!;
            ComboBox localFilter = view.FindControl<ComboBox>("LocalFacilityFilter")!;
            ComboBox serverFilter = view.FindControl<ComboBox>("ServerFacilityFilter")!;

            Assert.Equal(ScenarioBrowserViewModel.AllFacilities, localFilter.SelectedItem as string);

            view.FindControl<TabControl>("BrowserTabs")!.SelectedIndex = 1;
            MainWindowHost.Pump();

            Assert.Equal(ScenarioBrowserViewModel.AllFacilities, localFilter.SelectedItem as string);
            Assert.Equal(ScenarioBrowserViewModel.AllFacilities, serverFilter.SelectedItem as string);
        }
        finally
        {
            CloseNow(window);
        }
    }

    [AvaloniaFact]
    public async Task Refresh_KeepsTheSelectedRowSelectedInTheList()
    {
        LocalScenarioStore store = SeededStore();
        ScenarioEditorWindow window = NewWindow(store, NothingDownloaded, Zoa);
        try
        {
            await ShowAsync(window);
            await SettleStartupResyncAsync(window);
            ListBox local = LocalList(window);
            local.SelectedItem = window.Browser.LocalRows.Single(r => r.Id == "A1");
            MainWindowHost.Pump();
            Assert.Equal("A1", window.Browser.SelectedLocalRow?.Id);

            await RunAsync(window.Browser.RefreshCommand);

            Assert.Equal("A1", (local.SelectedItem as ScenarioBrowserRowViewModel)?.Id);
            Assert.Equal("A1", window.Browser.SelectedLocalRow?.Id);
            Assert.Same(local.SelectedItem, window.Browser.SelectedLocalRow);
        }
        finally
        {
            CloseNow(window);
        }
    }

    [AvaloniaFact]
    public async Task New_WithNothingSelected_ShowsTheNewRowSelectedInTheList()
    {
        LocalScenarioStore store = SeededStore();
        ScenarioEditorWindow window = NewWindow(store, NothingDownloaded, Zoa);
        try
        {
            await ShowAsync(window);
            Assert.Null(window.Browser.SelectedLocalRow);

            await RunAsync(window.Browser.NewCommand);

            ListBox local = LocalList(window);
            ScenarioBrowserRowViewModel created = window.Browser.SelectedLocalRow!;
            Assert.NotNull(created);
            Assert.Same(created, local.SelectedItem);
        }
        finally
        {
            CloseNow(window);
        }
    }

    [AvaloniaFact]
    public async Task Refresh_ThatAddsAFacility_KeepsTheChosenFacility()
    {
        LocalScenarioStore store = SeededStore();
        ScenarioEditorWindow window = NewWindow(store, (artccId, _, _) => BringsSfoCopy(store, artccId), Zoa);
        try
        {
            await ShowAsync(window);
            await SettleStartupResyncAsync(window);
            ComboBox localFilter = LocalFilter(window);
            localFilter.SelectedItem = "OAK";
            MainWindowHost.Pump();

            await RunAsync(window.Browser.RefreshCommand);

            Assert.Equal("OAK", localFilter.SelectedItem as string);
            Assert.Equal([ScenarioBrowserViewModel.AllFacilities, "OAK", "SFO"], localFilter.Items.Cast<string>());
            Assert.Equal(["C1-OAK A", "C1-OAK B"], LocalList(window).Items.Cast<ScenarioBrowserRowViewModel>().Select(r => r.Name));
        }
        finally
        {
            CloseNow(window);
        }
    }

    [AvaloniaFact]
    public async Task Refresh_ThatRemovesTheChosenFacility_ShowsAll()
    {
        LocalScenarioStore store = SeededStore();
        ScenarioEditorWindow window = NewWindow(store, NothingDownloaded, Zoa);
        try
        {
            await ShowAsync(window);
            await SettleStartupResyncAsync(window);
            ComboBox localFilter = LocalFilter(window);
            localFilter.SelectedItem = "SFO";
            MainWindowHost.Pump();
            Assert.Equal("SFO", localFilter.SelectedItem as string);

            Assert.True(store.DeleteWorkingCopy(Zoa, "C1"));
            await RunAsync(window.Browser.RefreshCommand);

            Assert.Equal(ScenarioBrowserViewModel.AllFacilities, localFilter.SelectedItem as string);
            Assert.Equal([ScenarioBrowserViewModel.AllFacilities, "OAK"], localFilter.Items.Cast<string>());
            Assert.Equal(["C1-OAK A", "C1-OAK B"], LocalList(window).Items.Cast<ScenarioBrowserRowViewModel>().Select(r => r.Name));
        }
        finally
        {
            CloseNow(window);
        }
    }

    [AvaloniaFact]
    public async Task Refresh_ThatRemovesTheChosenFacility_ShowsAll_AfterTheStartupResyncReadTheStore()
    {
        LocalScenarioStore store = SeededStore();
        var startup = new TaskCompletionSource<DownloadReport>(TaskCreationOptions.RunContinuationsAsynchronously);
        int downloads = 0;
        Task<DownloadReport> Download(string artccId, IProgress<DownloadProgress> progress, CancellationToken ct) =>
            (Interlocked.Increment(ref downloads) == 1) ? startup.Task : NothingDownloaded(artccId, progress, ct);
        var held = new HeldPost();
        ScenarioEditorWindow window = NewWindow(store, Download, held.Post, Zoa);
        try
        {
            await ShowAsync(window);
            ComboBox localFilter = LocalFilter(window);
            localFilter.SelectedItem = "SFO";
            MainWindowHost.Pump();
            Assert.Equal("SFO", localFilter.SelectedItem as string);

            // The startup resync reads the store off the UI thread and posts the rows it read. Held, that post lands
            // after the delete below, so the rows it applies are the ones read before it, as a slow startup resync does.
            held.Holding = true;
            startup.SetResult(new DownloadReport(Zoa, null, [], [], [], [], [], [], []));
            await held.WaitForAsync(1, "the startup resync's rows");
            held.Release();
            await SettleStartupResyncAsync(window);

            Assert.True(store.DeleteWorkingCopy(Zoa, "C1"));
            await RunAsync(window.Browser.RefreshCommand);

            Assert.Equal(ScenarioBrowserViewModel.AllFacilities, localFilter.SelectedItem as string);
            Assert.Equal([ScenarioBrowserViewModel.AllFacilities, "OAK"], localFilter.Items.Cast<string>());
            Assert.Equal(["C1-OAK A", "C1-OAK B"], LocalList(window).Items.Cast<ScenarioBrowserRowViewModel>().Select(r => r.Name));
        }
        finally
        {
            CloseNow(window);
        }
    }

    [AvaloniaFact]
    public async Task OpeningAHiddenCopy_ResetsThatTabsFilterToAll_AndSelectsIt()
    {
        LocalScenarioStore store = SeededStore();
        store.ApplyServerBody(Zoa, "M1", """{"id":"M1","name":"C1-OAK Mirror","artccId":"ZOA"}""");
        store.CreateLocalScenario(Zoa, """{"id":"M1","name":"S2-SFO Copy","artccId":"ZOA"}""", "M1");
        ScenarioEditorWindow window = NewWindow(store, NothingDownloaded, Zoa);
        try
        {
            await ShowAsync(window);
            ComboBox localFilter = LocalFilter(window);
            localFilter.SelectedItem = "OAK";
            MainWindowHost.Pump();
            Assert.Equal("OAK", localFilter.SelectedItem as string);

            window.Browser.SelectedTab = ScenarioBrowserTab.Server;
            window.Browser.SelectedServerRow = window.Browser.ServerRows.Single(r => r.Id == "M1");
            MainWindowHost.Pump();
            await RunAsync(window.Browser.OpenCommand);
            await HangGuard.AwaitOrHangAsync(window.Editor.OpenTask, "the opened working copy");
            if (window.Editor.General is { } general)
            {
                await HangGuard.AwaitOrHangAsync(general.PickersLoaded, "the General tab's pickers");
            }

            MainWindowHost.Pump();

            Assert.Equal(ScenarioBrowserViewModel.AllFacilities, localFilter.SelectedItem as string);
            Assert.Equal("S2-SFO Copy", window.Browser.SelectedLocalRow?.Name);
            Assert.Same(window.Browser.SelectedLocalRow, LocalList(window).SelectedItem);
        }
        finally
        {
            CloseNow(window);
        }
    }

    // A store with two OAK copies and one SFO copy, so the Local tab offers both facilities.
    private static LocalScenarioStore SeededStore()
    {
        var store = new LocalScenarioStore(YaatPaths.Combine("scenario-facility-filter-tests", Guid.NewGuid().ToString("N")));
        store.CreateLocalScenario(Zoa, """{"id":"A1","name":"C1-OAK A","artccId":"ZOA"}""", "A1");
        store.CreateLocalScenario(Zoa, """{"id":"B1","name":"C1-OAK B","artccId":"ZOA"}""", "B1");
        store.CreateLocalScenario(Zoa, """{"id":"C1","name":"S2-SFO C","artccId":"ZOA"}""", "C1");
        return store;
    }

    private static ScenarioEditorWindow NewWindow(LocalScenarioStore store, params string[] artccs) => NewWindow(store, NeverFinishes, artccs);

    private static ScenarioEditorWindow NewWindow(
        LocalScenarioStore store,
        Func<string, IProgress<DownloadProgress>, CancellationToken, Task<DownloadReport>> download,
        params string[] artccs
    ) => NewWindow(store, download, action => Dispatcher.UIThread.Post(action), artccs);

    private static ScenarioEditorWindow NewWindow(
        LocalScenarioStore store,
        Func<string, IProgress<DownloadProgress>, CancellationToken, Task<DownloadReport>> download,
        Action<Action> post,
        params string[] artccs
    )
    {
        var preferences = new UserPreferences();
        return new ScenarioEditorWindow(
            preferences,
            prompts =>
                ScenarioBrowserServices.ForApp(preferences, prompts, new StubAccess(artccs)) with
                {
                    Store = store,
                    Download = download,
                    Post = post,
                },
            _ => new FakeFilePickerService(),
            NoMaps(),
            Task.CompletedTask
        );
    }

    // The editor's layout source: no map for any airport, so no test reaches the network for one.
    private static Task<AirportGroundLayout?> NoLayouts(string airportId, CancellationToken ct) => Task.FromResult<AirportGroundLayout?>(null);

    private static Task<HttpCacheResult?> NoGeoJson(string airportId, CancellationToken ct) => Task.FromResult<HttpCacheResult?>(null);

    private static ScenarioMapSources NoMaps() => new(NoLayouts, NoGeoJson);

    // A download that changes nothing, so a Refresh only re-reads the store.
    private static Task<DownloadReport> NothingDownloaded(string artccId, IProgress<DownloadProgress> progress, CancellationToken ct) =>
        Task.FromResult(new DownloadReport(artccId, null, [], [], [], [], [], [], []));

    // A download that brings a new SFO working copy, so a Refresh adds that facility to the Local tab.
    private static Task<DownloadReport> BringsSfoCopy(LocalScenarioStore store, string artccId)
    {
        store.CreateLocalScenario(Zoa, """{"id":"D1","name":"S2-SFO D","artccId":"ZOA"}""", "D1");
        return Task.FromResult(new DownloadReport(artccId, null, [], [], [], [], [], [], []));
    }

    private static ListBox LocalList(ScenarioEditorWindow window) =>
        window.FindControl<ScenarioBrowserView>("BrowserView")!.FindControl<ListBox>("LocalList")!;

    private static ComboBox LocalFilter(ScenarioEditorWindow window) =>
        window.FindControl<ScenarioBrowserView>("BrowserView")!.FindControl<ComboBox>("LocalFacilityFilter")!;

    // A tab header's texts, in order, joined by spaces: its label and its count.
    private static string HeaderText(TabItem tab) =>
        string.Join(" ", ((Control)tab.Header!).GetLogicalDescendants().OfType<TextBlock>().Select(t => t.Text));

    private static async Task<DownloadReport> NeverFinishes(string artccId, IProgress<DownloadProgress> progress, CancellationToken ct)
    {
        await Task.Delay(Timeout.Infinite, ct);
        throw new OperationCanceledException(ct);
    }

    // Runs a browser command the UI would run and waits for it, pumping the view's updates around it.
    private static async Task RunAsync(IAsyncRelayCommand command)
    {
        Assert.True(command.CanExecute(null), "the command is disabled now; the UI would not run it");
        command.Execute(null);
        MainWindowHost.Pump();
        await HangGuard.AwaitOrHangAsync(command.ExecutionTask ?? Task.CompletedTask, "the browser command");
        MainWindowHost.Pump();
    }

    private static async Task ShowAsync(ScenarioEditorWindow window)
    {
        window.Show();
        MainWindowHost.Pump();
        await HangGuard.AwaitOrHangAsync(window.BrowserReady, "the Scenario Editor's first load");
        MainWindowHost.Pump();
    }

    // Waits for the startup resync to finish applying its rows, so a command the test runs next starts its own resync
    // instead of joining one whose store read predates the test's act.
    private static async Task SettleStartupResyncAsync(ScenarioEditorWindow window)
    {
        await HangGuard.AwaitOrHangAsync(window.Browser.ResyncTask, "the Scenario Editor's startup resync");
        MainWindowHost.Pump();
    }

    // Closes without the unsaved-changes question, which would show a real dialog and hold the window open.
    private static void CloseNow(ScenarioEditorWindow window)
    {
        window.CanCloseNow = () => Task.FromResult(true);
        window.Close();
    }

    // The UI-thread post seam the test holds: while Holding is set, actions queue here, and Release re-posts them in
    // order, so the test chooses when a background step's UI update lands.
    private sealed class HeldPost
    {
        private readonly Lock _gate = new();
        private readonly Queue<Action> _queued = new();
        private volatile bool _holding;

        public bool Holding
        {
            get => _holding;
            set => _holding = value;
        }

        public int QueuedCount
        {
            get
            {
                lock (_gate)
                {
                    return _queued.Count;
                }
            }
        }

        public void Post(Action action)
        {
            lock (_gate)
            {
                if (_holding)
                {
                    _queued.Enqueue(action);
                    return;
                }
            }

            Dispatcher.UIThread.Post(action);
        }

        public void Release()
        {
            Action[] queued;
            lock (_gate)
            {
                _holding = false;
                queued = [.. _queued];
                _queued.Clear();
            }

            foreach (Action action in queued)
            {
                Dispatcher.UIThread.Post(action);
            }
        }

        public Task WaitForAsync(int count, string what) => HangGuard.AwaitOrHangAsync(WaitForQueuedAsync(count), what);

        private async Task WaitForQueuedAsync(int count)
        {
            while (QueuedCount < count)
            {
                await Task.Delay(10);
                MainWindowHost.Pump();
            }
        }
    }

    private sealed class StubAccess(string[] artccs) : IArtccAccessSource
    {
        public Task<IReadOnlyList<string>> GetEditableArtccsAsync(CancellationToken ct) => Task.FromResult<IReadOnlyList<string>>(artccs);
    }
}
