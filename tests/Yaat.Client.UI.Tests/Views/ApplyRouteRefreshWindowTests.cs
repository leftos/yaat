using System.Net;
using System.Reflection;
using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using Xunit;
using Yaat.Client.Services;
using Yaat.Client.UI.Tests.Fakes;
using Yaat.Client.UI.Tests.Helpers;
using Yaat.Client.ViewModels.Authoring;
using Yaat.Client.Views;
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
/// Update callsigns and routes in the Apply Route window over the Scenario Editor's OAK copy: the Aircraft tab's grid takes a
/// Ctrl-click and a Shift-click selection with the detail panel on the primary row; the window's switch turns to "Refresh the
/// selection ({n})", whose tick list greys an aircraft the refresh cannot change with its reason, and whose Refresh writes the
/// ticked ones as one undo step and shows "{n} updated, {m} left unchanged.".
/// </summary>
public sealed class ApplyRouteRefreshWindowTests : IDisposable
{
    private const string Zoa = "ZOA";
    private const string OakId = "01HHWYG5C2DCFR09A7S5A0Q0KP";

    private const string FoundRouteText = "OAK SAC FMG";

    private readonly string _root = YaatPaths.Combine("apply-route-refresh-window-tests", Guid.NewGuid().ToString("N"));
    private readonly StampProfileStore _profiles;
    private readonly RouteLibrary _library;
    private readonly GatedSource _source = new();

    public ApplyRouteRefreshWindowTests()
    {
        _profiles = new StampProfileStore(Path.Combine(_root, "stamp-profiles"));
        _library = new RouteLibrary(Path.Combine(_root, "routes"));
    }

    public void Dispose()
    {
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }

    [AvaloniaFact]
    public async Task AircraftGrid_CtrlClickAddsARow_ShiftClickARange_TheDetailFollowsThePrimaryRow()
    {
        ScenarioEditorWindow editor = NewEditorWindow(OakStore());
        try
        {
            await OpenWithSelectedAsync(editor, 0);
            ScenarioAircraftViewModel aircraft = editor.Editor.Aircraft!;
            ScenarioAircraftView view = editor.FindControl<ScenarioAircraftView>("AircraftView")!;
            ScenarioAircraftRowViewModel[] visual = VisualOrder(view);
            ClickRow(editor, view, visual[1], RawInputModifiers.None);

            ClickRow(editor, view, visual[3], RawInputModifiers.Shift);

            Assert.Equal(new[] { visual[1].Id, visual[2].Id, visual[3].Id }.Order(), aircraft.SelectedIds.Order());
            Assert.Same(visual[3], aircraft.Selected);

            // Ctrl-click on Windows and Linux; the platform's command key (Cmd on macOS) is what the grid reads.
            ClickRow(editor, view, visual[0], CommandModifier());

            Assert.Equal(new[] { visual[0].Id, visual[1].Id, visual[2].Id, visual[3].Id }.Order(), aircraft.SelectedIds.Order());
            Assert.Same(visual[0], aircraft.Selected);
            Assert.Equal(visual[0].Callsign, aircraft.Callsign);
        }
        finally
        {
            CloseAll(editor);
        }
    }

    [AvaloniaFact]
    public async Task RefreshMode_TickList_GreysTheSkipped_RefreshWritesTheTickedAndShowsTheStatus()
    {
        StampProfile profile = SaveProfile(RouteAndRemarks("Heavies") with { HeavyOnly = true });
        SavedRoute route = SaveRoute(Zoa, RoutePoint.AtFix("SFO"), RoutePoint.AtFix("MOD"));
        ScenarioEditorWindow editor = NewEditorWindow(OakStore());
        try
        {
            await OpenWithSelectedAsync(editor, 2);
            ScenarioAircraftViewModel aircraft = editor.Editor.Aircraft!;
            aircraft.SetSelectedIds([aircraft.Rows[2].Id, aircraft.Rows[3].Id, aircraft.Rows[4].Id]);
            MainWindowHost.Pump();
            ScenarioEditSession session = editor.Editor.Session!;
            string light = session.Document.Write();
            ApplyRouteWindow window = OpenFromTools(editor);
            ApplyRouteViewModel vm = Assert.IsType<ApplyRouteViewModel>(window.DataContext);
            ToggleButton refreshMode = window.FindControl<ToggleButton>("RefreshModeButton")!;
            Assert.EndsWith("(3)", Assert.IsType<string>(refreshMode.Content), StringComparison.Ordinal);

            refreshMode.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            MainWindowHost.Pump();

            Assert.True(vm.IsRefreshMode);
            Assert.True(refreshMode.IsChecked);
            Assert.False(window.FindControl<ToggleButton>("ApplyModeButton")!.IsChecked);
            Assert.Contains(" 3 ", window.FindControl<TextBlock>("HeaderText")!.Text, StringComparison.Ordinal);
            Button main = window.FindControl<Button>("ApplyButton")!;
            Assert.NotEqual("Apply", main.Content);
            Assert.False(window.FindControl<ItemsControl>("PreviewList")!.IsEffectivelyVisible);
            Assert.True(window.FindControl<CheckBox>("RefreshCallsignsBox")!.IsEffectivelyVisible);
            Assert.True(window.FindControl<CheckBox>("RefreshRoutesBox")!.IsEffectivelyVisible);
            Pick(window, vm, profile, route);

            Press(window, "PreviewButton");

            ItemsControl list = window.FindControl<ItemsControl>("RefreshList")!;
            Grid[] rows = RowGrids(list);
            Assert.Equal(3, rows.Length);
            Grid skipped = rows[0];
            Assert.Contains("skipped", skipped.Classes);
            Assert.True(skipped.Opacity < 1);
            CheckBox skippedTick = skipped.GetVisualDescendants().OfType<CheckBox>().Single();
            Assert.False(skippedTick.IsEnabled);
            Assert.False(skippedTick.IsChecked);
            Assert.StartsWith(
                "Left unchanged: C208 is wake class",
                TextsIn(skipped).Single(t => t?.StartsWith("Left", StringComparison.Ordinal) == true)
            );
            Assert.All(rows.Skip(1), r => Assert.True(r.GetVisualDescendants().OfType<CheckBox>().Single().IsChecked));
            Assert.True(main.IsEnabled);
            Assert.Equal(light, session.Document.Write());

            main.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            MainWindowHost.Pump();

            Assert.Single(WindowsOf(editor));
            TextBlock status = window.FindControl<TextBlock>("RefreshStatusText")!;
            Assert.True(status.IsVisible);
            Assert.Equal("2 updated, 1 left unchanged.", status.Text);
            Assert.Equal(ScenarioAircraftViewModel.RefreshStep, editor.Editor.UndoDescription);
            Assert.Equal("STAMPED", session.Document.Scenario.Aircraft[3].FlightPlan!.Remarks);
            Assert.NotEqual("STAMPED", session.Document.Scenario.Aircraft[2].FlightPlan!.Remarks);
            Assert.True(session.Undo());
            Assert.Equal(light, session.Document.Write());
        }
        finally
        {
            CloseAll(editor);
        }
    }

    [AvaloniaFact]
    public async Task TheCheckBoxes_ReachTheViewModel_AndUntickingARow_LeavesItOut()
    {
        StampProfile profile = SaveProfile(RouteAndRemarks("Everyone"));
        SavedRoute route = SaveRoute(Zoa, RoutePoint.AtFix("SFO"), RoutePoint.AtFix("MOD"));
        ScenarioEditorWindow editor = NewEditorWindow(OakStore());
        try
        {
            await OpenWithSelectedAsync(editor, 5);
            ScenarioAircraftViewModel aircraft = editor.Editor.Aircraft!;
            aircraft.SetSelectedIds([aircraft.Rows[5].Id, aircraft.Rows[6].Id]);
            ScenarioEditSession session = editor.Editor.Session!;
            ApplyRouteWindow window = OpenFromTools(editor);
            ApplyRouteViewModel vm = Assert.IsType<ApplyRouteViewModel>(window.DataContext);
            vm.IsRefreshMode = true;
            MainWindowHost.Pump();
            Pick(window, vm, profile, route);
            window.FindControl<CheckBox>("RefreshCallsignsBox")!.IsChecked = false;
            MainWindowHost.Pump();
            Assert.False(vm.RefreshCallsigns);
            Press(window, "PreviewButton");
            Assert.Equal(2, vm.RefreshRows.Count);
            string untouched = session.Document.Write();
            CheckBox second = window.FindControl<ItemsControl>("RefreshList")!.GetVisualDescendants().OfType<CheckBox>().Last();

            second.IsChecked = false;
            MainWindowHost.Pump();
            Press(window, "ApplyButton");

            Assert.Equal("1 updated, 1 left unchanged.", vm.RefreshStatus);
            Assert.Equal("STAMPED", session.Document.Scenario.Aircraft[5].FlightPlan!.Remarks);
            Assert.NotEqual("STAMPED", session.Document.Scenario.Aircraft[6].FlightPlan!.Remarks);
            Assert.NotEqual(untouched, session.Document.Write());

            window.FindControl<ToggleButton>("ApplyModeButton")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            MainWindowHost.Pump();

            Assert.False(vm.IsRefreshMode);
            Assert.Equal("Apply", window.FindControl<Button>("ApplyButton")!.Content);
            Assert.True(window.FindControl<ItemsControl>("PreviewList")!.IsEffectivelyVisible);
        }
        finally
        {
            CloseAll(editor);
        }
    }

    [AvaloniaFact]
    public async Task RefreshRow_ShowsEachWarningUnderItsLines()
    {
        StampProfile profile = SaveProfile(Queues());
        SavedRoute route = SaveRoute(Zoa, RoutePoint.AtFix("MOD"), RoutePoint.AtFix("SFO"));
        ScenarioEditorWindow editor = NewEditorWindow(OakStore());
        try
        {
            await OpenWithSelectedAsync(editor, 3);
            ScenarioAircraftViewModel aircraft = editor.Editor.Aircraft!;
            aircraft.SetSelectedIds([aircraft.Rows[3].Id, aircraft.Rows[4].Id]);
            MainWindowHost.Pump();
            ApplyRouteWindow window = OpenFromTools(editor);
            ApplyRouteViewModel vm = Assert.IsType<ApplyRouteViewModel>(window.DataContext);
            vm.IsRefreshMode = true;
            MainWindowHost.Pump();
            Pick(window, vm, profile, route);

            Press(window, "PreviewButton");

            Grid[] rows = RowGrids(window.FindControl<ItemsControl>("RefreshList")!);
            Assert.Equal(2, rows.Length);
            foreach (Grid row in rows)
            {
                ApplyRouteRefreshRow model = Assert.IsType<ApplyRouteRefreshRow>(row.DataContext);
                Assert.NotEmpty(model.Warnings);
                TextBlock[] lines = WarningLines(row);
                Assert.Equal(model.Warnings, lines.Select(t => t.Text ?? ""));
                TextBlock routeLine = row.GetVisualDescendants().OfType<TextBlock>().Single(t => t.Text == model.RouteText);
                double routeBottom = routeLine.TranslatePoint(new Point(0, routeLine.Bounds.Height), row)!.Value.Y;
                Assert.All(lines, line => Assert.True(line.TranslatePoint(default, row)!.Value.Y >= routeBottom));
                Assert.Equal(
                    model.Warnings.Count,
                    row.GetVisualDescendants().OfType<Avalonia.Controls.Shapes.Path>().Count(p => (p.DataContext is string) && p.IsEffectivelyVisible)
                );
            }
        }
        finally
        {
            CloseAll(editor);
        }
    }

    [AvaloniaFact]
    public async Task RefreshRow_WithoutWarnings_ShowsNoWarningLines()
    {
        StampProfile profile = SaveProfile(RouteAndRemarks("Everyone"));
        SavedRoute route = SaveRoute(Zoa, RoutePoint.AtFix("SFO"), RoutePoint.AtFix("MOD"));
        ScenarioEditorWindow editor = NewEditorWindow(OakStore());
        try
        {
            await OpenWithSelectedAsync(editor, 7);
            ScenarioAircraftViewModel aircraft = editor.Editor.Aircraft!;
            aircraft.SetSelectedIds([aircraft.Rows[7].Id, aircraft.Rows[8].Id]);
            MainWindowHost.Pump();
            ApplyRouteWindow window = OpenFromTools(editor);
            ApplyRouteViewModel vm = Assert.IsType<ApplyRouteViewModel>(window.DataContext);
            vm.IsRefreshMode = true;
            MainWindowHost.Pump();
            vm.RefreshCallsigns = false;
            MainWindowHost.Pump();
            Pick(window, vm, profile, route);

            Press(window, "PreviewButton");

            Grid[] rows = RowGrids(window.FindControl<ItemsControl>("RefreshList")!);
            Assert.Equal(2, rows.Length);
            Assert.All(rows, row => Assert.Empty(Assert.IsType<ApplyRouteRefreshRow>(row.DataContext).Warnings));
            Assert.All(rows, row => Assert.Empty(WarningLines(row)));
            Assert.All(
                rows,
                row => Assert.DoesNotContain(row.GetVisualDescendants().OfType<Avalonia.Controls.Shapes.Path>(), p => p.DataContext is string)
            );
        }
        finally
        {
            CloseAll(editor);
        }
    }

    [AvaloniaFact]
    public async Task RefreshMode_TitleNamesTheAircraftCount()
    {
        ScenarioEditorWindow editor = NewEditorWindow(OakStore());
        try
        {
            await OpenWithSelectedAsync(editor, 2);
            ScenarioAircraftViewModel aircraft = editor.Editor.Aircraft!;
            aircraft.SetSelectedIds([aircraft.Rows[2].Id, aircraft.Rows[3].Id]);
            MainWindowHost.Pump();
            ApplyRouteWindow window = OpenFromTools(editor);
            ApplyRouteViewModel vm = Assert.IsType<ApplyRouteViewModel>(window.DataContext);

            vm.IsRefreshMode = true;
            MainWindowHost.Pump();

            Assert.Contains(" 2 ", window.Title, StringComparison.Ordinal);
        }
        finally
        {
            CloseAll(editor);
        }
    }

    [AvaloniaFact]
    public async Task LeavingRefreshMode_RestoresTheApplyRouteTitle()
    {
        ScenarioEditorWindow editor = NewEditorWindow(OakStore());
        try
        {
            ScenarioAircraftRowViewModel row = await OpenWithSelectedAsync(editor, 2);
            ScenarioAircraftViewModel aircraft = editor.Editor.Aircraft!;
            aircraft.SetSelectedIds([aircraft.Rows[2].Id, aircraft.Rows[3].Id]);
            MainWindowHost.Pump();
            ApplyRouteWindow window = OpenFromTools(editor);
            ApplyRouteViewModel vm = Assert.IsType<ApplyRouteViewModel>(window.DataContext);

            vm.IsRefreshMode = true;
            MainWindowHost.Pump();
            Assert.Contains(" 2 ", window.Title, StringComparison.Ordinal);

            vm.IsRefreshMode = false;
            MainWindowHost.Pump();

            Assert.Equal($"Apply Route — {row.Callsign}", window.Title);
        }
        finally
        {
            CloseAll(editor);
        }
    }

    // The modifier the platform adds a row to a selection with: Ctrl, or Cmd on macOS.
    private static RawInputModifiers CommandModifier() =>
        (RawInputModifiers)(int)(Application.Current?.PlatformSettings?.HotkeyConfiguration.CommandModifiers ?? KeyModifiers.Control);

    // The grid's realized rows, top to bottom as it shows them.
    private static ScenarioAircraftRowViewModel[] VisualOrder(ScenarioAircraftView view) =>
        [
            .. view.FindControl<DataGrid>("AircraftGrid")!
                .GetVisualDescendants()
                .OfType<DataGridRow>()
                .Where(r => r.IsEffectivelyVisible && (r.DataContext is ScenarioAircraftRowViewModel))
                .OrderBy(r => r.TranslatePoint(default, view)!.Value.Y)
                .Select(r => (ScenarioAircraftRowViewModel)r.DataContext!),
        ];

    // Clicks a row of the aircraft grid near its left edge with the modifier keys held, as a mouse does.
    private static void ClickRow(
        ScenarioEditorWindow window,
        ScenarioAircraftView view,
        ScenarioAircraftRowViewModel target,
        RawInputModifiers modifiers
    )
    {
        DataGridRow row = view.FindControl<DataGrid>("AircraftGrid")!
            .GetVisualDescendants()
            .OfType<DataGridRow>()
            .Single(r => ReferenceEquals(r.DataContext, target));
        Point at = row.TranslatePoint(new Point(20, row.Bounds.Height / 2), window)!.Value;
        window.MouseDown(at, MouseButton.Left, modifiers);
        window.MouseUp(at, MouseButton.Left, modifiers);
        MainWindowHost.Pump();
    }

    // A profile re-rolling the type to the real DH8D (a sibling of the Dash 8-300, ceiling 25000 ft) and a callsign, so
    // each aircraft carries the ceiling warning at the scenario's cruises, and one of the two also breaks the direction rule.
    private static StampProfile Queues() =>
        RouteAndRemarks("Queues") with
        {
            Pools = new StampPools { AircraftTypes = ["DH8D"], CallsignPrefixes = ["QXE"] },
        };

    // The tick list's realized rows, top to bottom.
    private static Grid[] RowGrids(ItemsControl list) =>
        [
            .. list.GetVisualDescendants()
                .OfType<Grid>()
                .Where(g => (g.DataContext is ApplyRouteRefreshRow) && (g.ColumnDefinitions.Count == 3))
                .OrderBy(g => g.TranslatePoint(default, list)!.Value.Y),
        ];

    // A row's visible warning lines: the TextBlocks bound to one warning string each.
    private static TextBlock[] WarningLines(Grid row) =>
        [.. row.GetVisualDescendants().OfType<TextBlock>().Where(t => (t.DataContext is string) && t.IsEffectivelyVisible)];

    // The route written to the plan, and remarks the OAK aircraft do not have, so a stamp always changes something.
    private static StampProfile RouteAndRemarks(string name) =>
        new()
        {
            Id = Guid.NewGuid().ToString("N"),
            Name = name,
            FlightPlan = new StampFlightPlan
            {
                Apply = true,
                Remarks = "STAMPED",
                ApplyRoute = true,
            },
        };

    private StampProfile SaveProfile(StampProfile profile)
    {
        _profiles.Save(profile);
        return profile;
    }

    private SavedRoute SaveRoute(string artccId, params RoutePoint[] points)
    {
        var route = new SavedRoute(SavedRoute.NewId(), "Window test " + artccId, null, artccId, points);
        _library.Save(route);
        return route;
    }

    // Picks the profile and the library route in the window's lists, as a click on each does.
    private static void Pick(ApplyRouteWindow window, ApplyRouteViewModel vm, StampProfile profile, SavedRoute route)
    {
        window.FindControl<ListBox>("ProfileList")!.SelectedItem = vm.Profiles.Single(p => p.Id == profile.Id);
        window.FindControl<ListBox>("RouteList")!.SelectedItem = vm.Routes.Single(r => r.Id == route.Id);
        MainWindowHost.Pump();
        Assert.Equal(profile.Id, vm.SelectedProfile?.Id);
        Assert.Equal(route.Id, vm.SelectedRoute?.Id);
    }

    private static List<string?> TextsIn(Control control) => [.. control.GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text)];

    private static ApplyRouteWindow OpenFromTools(ScenarioEditorWindow editor)
    {
        Click(editor.FindControl<MenuItem>("ApplyRouteMenuItem")!);
        return Assert.Single(WindowsOf(editor));
    }

    private static ApplyRouteWindow[] WindowsOf(ScenarioEditorWindow editor) =>
        [.. OpenWindows.All.OfType<ApplyRouteWindow>().Where(w => ReferenceEquals(w.Owner, editor) && w.IsVisible)];

    // Whether the window was shown with ShowDialog: Avalonia keeps it in a private field (Window._showingAsDialog) only.
    private static bool ShownAsDialog(Window window) =>
        (bool)typeof(Window).GetField("_showingAsDialog", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(window)!;

    // Clicks a button that has no bound command, by its name.
    private static void Press(Window window, string name)
    {
        Button button = window.FindControl<Button>(name)!;
        if (button.Command is { } command)
        {
            command.Execute(button.CommandParameter);
        }
        else
        {
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        }

        MainWindowHost.Pump();
    }

    private static void Click(MenuItem item)
    {
        item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        MainWindowHost.Pump();
    }

    private static async Task<ScenarioAircraftRowViewModel> OpenWithSelectedAsync(ScenarioEditorWindow editor, int row)
    {
        await ShowAsync(editor);
        await OpenOakAsync(editor);
        editor.FindControl<TabItem>("AircraftTab")!.IsSelected = true;
        MainWindowHost.Pump();
        ScenarioAircraftViewModel aircraft = editor.Editor.Aircraft!;
        aircraft.Selected = aircraft.Rows[row];
        MainWindowHost.Pump();
        return aircraft.Rows[row];
    }

    private static void CloseAll(ScenarioEditorWindow editor)
    {
        foreach (ApplyRouteWindow window in WindowsOf(editor))
        {
            window.Close();
        }

        MainWindowHost.Pump();
        CloseNow(editor);
    }

    // Closes without the unsaved-changes question, which would show a real dialog and hold the window open.
    private static void CloseNow(ScenarioEditorWindow window)
    {
        window.CanCloseNow = () => Task.FromResult(true);
        window.Close();
    }

    private static async Task ShowAsync(ScenarioEditorWindow window)
    {
        window.Show();
        MainWindowHost.Pump();
        await window.BrowserReady.WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);
        MainWindowHost.Pump();
    }

    // Opens the OAK copy through the browser's Open, as a double-click does, and waits for its pickers.
    private static async Task OpenOakAsync(ScenarioEditorWindow window)
    {
        ScenarioBrowserViewModel browser = window.Browser;
        browser.SelectedTab = ScenarioBrowserTab.Local;
        browser.SelectedLocalRow = browser.LocalRows.Single(r => r.Id == OakId);
        await browser.OpenCommand.ExecuteAsync(null);
        await window.Editor.OpenTask.WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);
        await window.Editor.General!.PickersLoaded.WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);
        MainWindowHost.Pump();
    }

    // A store holding the committed OAK scenario of the Sim tests' test data as a local working copy.
    private LocalScenarioStore OakStore()
    {
        var store = new LocalScenarioStore(Path.Combine(_root, "store"));
        store.CreateLocalScenario(Zoa, File.ReadAllText(SimTestData("issue153-s2-oak-5-2-scenario.json")), OakId);
        return store;
    }

    // A window over the store whose data-api answers ZOA's config from the committed snapshot and nothing else, whose
    // profiles and routes are this test's own and whose Find Route searches only the gated stub; the prompts replace the
    // window's dialogs, so no test shows a real one.
    private ScenarioEditorWindow NewEditorWindow(LocalScenarioStore store)
    {
        TestVnasData.EnsureAircraftDataInitialized();
        var preferences = new UserPreferences();
        string snapshot = File.ReadAllText(SimTestData("artcc-zoa-snapshot.json"));
        var configs = new ArtccConfigSource(new HttpClient(new ZoaOnlyHandler(snapshot)), Path.Combine(_root, "artcc"), () => DateTime.UtcNow);
        var routeFinding = new RouteFindingServices(new HttpClient(new ZoaOnlyHandler(snapshot)), RouteFindingServices.NoEndpoint, () => [_source]);
        return new ScenarioEditorWindow(
            preferences,
            _ =>
                ScenarioBrowserServices.ForApp(preferences, new DiscardingPrompts(), new StubAccess([Zoa])) with
                {
                    Store = store,
                    Download = NeverFinishes,
                    Configs = configs,
                    DownloadVideoMaps = (_, _, _) => Task.FromResult<VideoMapData?>(null),
                    RouteFinding = routeFinding,
                    StampProfiles = _profiles,
                    Routes = _library,
                },
            _ => new FakeFilePickerService(),
            NoMaps(),
            Task.CompletedTask
        );
    }

    private static Task<AirportGroundLayout?> NoLayouts(string airportId, CancellationToken ct) => Task.FromResult<AirportGroundLayout?>(null);

    private static Task<HttpCacheResult?> NoGeoJson(string airportId, CancellationToken ct) => Task.FromResult<HttpCacheResult?>(null);

    private static ScenarioMapSources NoMaps() => new(NoLayouts, NoGeoJson);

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

    // The first search finds one csko route over real fixes; every later one waits until it is cancelled.
    private sealed class GatedSource : IRouteSource
    {
        private int _calls;

        public string Name => "csko";

        public async Task<RouteSourceResult> FindAsync(RouteQuery query, CancellationToken ct)
        {
            if (Interlocked.Increment(ref _calls) == 1)
            {
                return new RouteSourceResult([new FoundRoute(FoundRouteText, 5, ["csko"], null, null, null)], null);
            }

            await Task.Delay(Timeout.Infinite, ct);
            throw new OperationCanceledException(ct);
        }
    }

    private sealed class StubAccess(string[] artccs) : IArtccAccessSource
    {
        public Task<IReadOnlyList<string>> GetEditableArtccsAsync(CancellationToken ct) => Task.FromResult<IReadOnlyList<string>>(artccs);
    }

    // The window's dialogs: every question answered so nothing is kept or written, and no real dialog shows.
    private sealed class DiscardingPrompts : IScenarioBrowserPrompts
    {
        public Task<bool> ConfirmDeleteAsync(ScenarioBrowserRowViewModel row) => Task.FromResult(false);

        public Task<bool> ConfirmRemoveAircraftAsync(int count) => Task.FromResult(false);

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

    // data-api answers ZOA with the snapshot and every other ARTCC (a neighbour) as the network being down.
    private sealed class ZoaOnlyHandler(string zoa) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            (request.RequestUri?.AbsolutePath.EndsWith("/" + Zoa, StringComparison.Ordinal) == true)
                ? Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(zoa, Encoding.UTF8, "application/json") })
                : Task.FromException<HttpResponseMessage>(new HttpRequestException("the network is down"));
    }
}
