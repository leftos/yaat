using System.Net;
using System.Text;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Xunit;
using Yaat.Client.Services;
using Yaat.Client.UI.Tests.Fakes;
using Yaat.Client.UI.Tests.Helpers;
using Yaat.Client.ViewModels.Authoring;
using Yaat.Client.Views.Authoring;
using Yaat.Sim;
using Yaat.Sim.Authoring;
using Yaat.Sim.Authoring.Routes;
using Yaat.Sim.Authoring.Stamping;
using Yaat.Sim.Data;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Data.Vnas;
using Yaat.Sim.Testing;

namespace Yaat.Client.UI.Tests.Views;

/// <summary>
/// The scenario windows' grayed controls say what they need while they are grayed, and drop that text once they can be used:
/// the Tools menu, Test in Room in the toolbar and in the browser's menu, Merge server changes, the two parking buttons, and
/// Apply and Delete in the Apply Route window. Stores go to a folder of the test's own, removed after it.
/// </summary>
public sealed class ScenarioAuthoringDisabledTipTests : IDisposable
{
    private const string Zoa = "ZOA";
    private const string OakId = "01HHWYG5C2DCFR09A7S5A0Q0KP";

    private static readonly TimeSpan HangGuard = TimeSpan.FromMinutes(5);

    private readonly string _root = YaatPaths.Combine("disabled-tip-tests", Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }

    [AvaloniaFact]
    public async Task ToolsMenu_SaysWhatEachGrayedItemNeeds_UntilItCanRun()
    {
        ScenarioEditorWindow window = NewWindow();
        try
        {
            await ShowAsync(window);
            MenuItem tools = window.FindControl<MenuItem>("ToolsMenu")!;
            string[] onAScenario = ["SpawnPlannerMenuItem", "RouteComposerMenuItem", "MetricsMenuItem", "NNumberFinderMenuItem"];
            MenuItem[] items = [.. onAScenario.Select(name => window.FindControl<MenuItem>(name)!)];
            MenuItem applyRoute = window.FindControl<MenuItem>("ApplyRouteMenuItem")!;
            tools.Open();
            MainWindowHost.Pump();

            string needsAScenario = Assert.Single(items.Select(GrayedTips.AssertShown).Distinct(StringComparer.Ordinal));
            Assert.NotEqual(needsAScenario, GrayedTips.AssertShown(applyRoute));
            Assert.StartsWith(ScenarioAircraftViewModel.ApplyRouteStep, applyRoute.Header as string, StringComparison.Ordinal);

            tools.Close();
            await OpenOakAsync(window);
            window.Editor.Aircraft!.Selected = window.Editor.Aircraft.Rows[0];
            tools.Open();
            MainWindowHost.Pump();

            Assert.All([.. items, applyRoute], item => Assert.True(item.IsEffectivelyEnabled));
            Assert.All([.. items, applyRoute], item => Assert.Null(ToolTip.GetTip(item)));
            tools.Close();
        }
        finally
        {
            CloseNow(window);
        }
    }

    [AvaloniaFact]
    public async Task BrowserMenu_TestInRoomGivesTheToolbarsReason_AndMergeItsOwn()
    {
        ScenarioEditorWindow window = NewWindow();
        try
        {
            await ShowAsync(window);
            ScenarioBrowserView view = window.FindControl<ScenarioBrowserView>("BrowserView")!;
            TabControl tabs = view.FindControl<TabControl>("BrowserTabs")!;
            tabs.ContextMenu!.Open(tabs);
            MainWindowHost.Pump();

            string testInRoom = GrayedTips.AssertShown(view.FindControl<MenuItem>("TestInRoomMenuItem")!);
            string merge = GrayedTips.AssertShown(view.FindControl<MenuItem>("ResolveServerChangesMenuItem")!);

            Assert.Equal(GrayedTips.AssertShown(window.FindControl<Button>("TestInRoomButton")!), testInRoom);
            Assert.NotEqual(testInRoom, merge);
            tabs.ContextMenu.Close();
        }
        finally
        {
            CloseNow(window);
        }
    }

    [AvaloniaFact]
    public async Task ParkingButtons_SayTheyNeedAnAirport_UntilTheAircraftHasOne()
    {
        ScenarioEditorWindow window = NewWindow();
        try
        {
            await ShowAsync(window);
            await OpenOakAsync(window);
            window.FindControl<TabItem>("AircraftTab")!.IsSelected = true;
            ScenarioAircraftViewModel aircraft = window.Editor.Aircraft!;
            aircraft.PrimaryAirportId = null;
            aircraft.Selected = aircraft.Rows[0];
            aircraft.StartKindSelection = aircraft.StartKindOptions.Single(o => o.Value == StartingConditionKinds.Parking);
            aircraft.HasFlightPlan = false;
            aircraft.Airport = "";
            aircraft.CommitAirportCommand.Execute(null);
            MainWindowHost.Pump();
            ScenarioAircraftView view = window.FindControl<ScenarioAircraftView>("AircraftView")!;
            Button[] buttons = [view.FindControl<Button>("PickParkingButton")!, view.FindControl<Button>("AssignGateButton")!];
            Assert.All(buttons, button => GrayedTips.AssertShown(button));

            aircraft.Airport = "OAK";
            aircraft.CommitAirportCommand.Execute(null);
            MainWindowHost.Pump();

            Assert.All(buttons, button => Assert.True(button.IsEffectivelyEnabled));
            Assert.All(buttons, button => Assert.Null(ToolTip.GetTip(button)));
        }
        finally
        {
            CloseNow(window);
        }
    }

    [AvaloniaFact]
    public async Task ApplyRouteWindow_ApplyAndDeleteSayWhatTheyNeed_ApplyByItsMode()
    {
        ScenarioEditorWindow editor = NewWindow();
        try
        {
            await ShowAsync(editor);
            await OpenOakAsync(editor);
            editor.Editor.Aircraft!.Selected = editor.Editor.Aircraft.Rows[0];
            MainWindowHost.Pump();
            editor.FindControl<MenuItem>("ApplyRouteMenuItem")!.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            MainWindowHost.Pump();
            ApplyRouteWindow window = Assert.Single(editor.OwnedWindows.OfType<ApplyRouteWindow>());
            window.FindControl<Expander>("ProfilesExpander")!.IsExpanded = true;
            MainWindowHost.Pump();
            Button apply = window.FindControl<Button>("ApplyButton")!;
            Button delete = window.FindControl<Button>("DeleteProfileButton")!;

            string toApply = GrayedTips.AssertShown(apply);
            string toDelete = GrayedTips.AssertShown(delete);
            Assert.NotEqual(toApply, toDelete);

            window.FindControl<ToggleButton>("RefreshModeButton")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            MainWindowHost.Pump();
            Assert.NotEqual(toApply, GrayedTips.AssertShown(apply));

            window.FindControl<TextBox>("ProfileNameBox")!.Text = "Kept";
            window.FindControl<Button>("SaveProfileButton")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            MainWindowHost.Pump();
            Assert.True(delete.IsEffectivelyEnabled);
            Assert.Null(ToolTip.GetTip(delete));
            window.Close();
            MainWindowHost.Pump();
        }
        finally
        {
            CloseNow(editor);
        }
    }

    // Closes without the unsaved-changes question, which would show a real dialog and hold the window open.
    private static void CloseNow(ScenarioEditorWindow window)
    {
        window.CanCloseNow = () => Task.FromResult(true);
        window.Close();
    }

    private static async Task ShowAsync(ScenarioEditorWindow window)
    {
        window.Width = 1400;
        window.Height = 900;
        window.Show();
        MainWindowHost.Pump();
        await window.BrowserReady.WaitAsync(HangGuard, TestContext.Current.CancellationToken);
        MainWindowHost.Pump();
    }

    // Opens the OAK copy through the browser's Open, as a double-click does, and waits for its pickers.
    private static async Task OpenOakAsync(ScenarioEditorWindow window)
    {
        ScenarioBrowserViewModel browser = window.Browser;
        browser.SelectedTab = ScenarioBrowserTab.Local;
        browser.SelectedLocalRow = browser.LocalRows.Single(r => r.Id == OakId);
        await browser.OpenCommand.ExecuteAsync(null);
        await window.Editor.OpenTask.WaitAsync(HangGuard, TestContext.Current.CancellationToken);
        await window.Editor.General!.PickersLoaded.WaitAsync(HangGuard, TestContext.Current.CancellationToken);
        MainWindowHost.Pump();
    }

    // A window over the committed OAK scenario whose network is down and whose stores are this test's own.
    private ScenarioEditorWindow NewWindow()
    {
        TestVnasData.EnsureAircraftDataInitialized();
        var store = new LocalScenarioStore(Path.Combine(_root, "store"));
        store.CreateLocalScenario(Zoa, File.ReadAllText(SimTestData("issue153-s2-oak-5-2-scenario.json")), OakId);
        var preferences = new UserPreferences();
        string snapshot = File.ReadAllText(SimTestData("artcc-zoa-snapshot.json"));
        return new ScenarioEditorWindow(
            preferences,
            prompts =>
                ScenarioBrowserServices.ForApp(preferences, prompts, new StubAccess()) with
                {
                    Store = store,
                    Download = NeverFinishes,
                    Configs = new ArtccConfigSource(
                        new HttpClient(new ZoaOnlyHandler(snapshot)),
                        Path.Combine(_root, "artcc"),
                        () => DateTime.UtcNow
                    ),
                    DownloadVideoMaps = (_, _, _) => Task.FromResult<VideoMapData?>(null),
                    StampProfiles = new StampProfileStore(Path.Combine(_root, "stamp-profiles")),
                    Routes = new RouteLibrary(Path.Combine(_root, "routes")),
                },
            _ => new FakeFilePickerService(),
            new ScenarioMapSources((_, _) => Task.FromResult<AirportGroundLayout?>(null), (_, _) => Task.FromResult<HttpCacheResult?>(null)),
            Task.CompletedTask
        );
    }

    private static async Task<DownloadReport> NeverFinishes(string artccId, IProgress<DownloadProgress> progress, CancellationToken ct)
    {
        await Task.Delay(Timeout.Infinite, ct);
        throw new OperationCanceledException(ct);
    }

    // A file of the Sim tests' committed test data, found from the test's output folder up.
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

        throw new FileNotFoundException($"{name} is not in tests/Yaat.Sim.Tests/TestData above {AppContext.BaseDirectory}");
    }

    private sealed class StubAccess : IArtccAccessSource
    {
        public Task<IReadOnlyList<string>> GetEditableArtccsAsync(CancellationToken ct) => Task.FromResult<IReadOnlyList<string>>([Zoa]);
    }

    // data-api answers ZOA with the snapshot and every other request as the network being down.
    private sealed class ZoaOnlyHandler(string zoa) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            (request.RequestUri?.AbsolutePath.EndsWith("/" + Zoa, StringComparison.Ordinal) == true)
                ? Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(zoa, Encoding.UTF8, "application/json") })
                : Task.FromException<HttpResponseMessage>(new HttpRequestException("the network is down"));
    }
}
