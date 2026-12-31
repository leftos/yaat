using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;
using Xunit;
using Yaat.Client.Services;
using Yaat.Client.UI.Tests.Fakes;
using Yaat.Client.Views;

namespace Yaat.Client.UI.Tests.Views;

/// <summary>
/// The Local Files tab's single-file picker (Load File…) and its Recent list (YAAT-373): a picked file
/// loads at once, recents are local entries shared with File → Recent Scenarios, a missing file is
/// marked and not loadable, and Remove drops an entry.
/// </summary>
public sealed class LoadScenarioWindowTests : IDisposable
{
    private readonly List<string> _tempDirs = [];

    public void Dispose()
    {
        foreach (string dir in _tempDirs)
        {
            try
            {
                Directory.Delete(dir, recursive: true);
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    private static Window ShowOwner()
    {
        var owner = new Window { ShowActivated = false };
        owner.Show();
        Dispatcher.UIThread.RunJobs();
        return owner;
    }

    private static void Click(Window window, string buttonName)
    {
        window.FindControl<Button>(buttonName)!.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        Dispatcher.UIThread.RunJobs();
    }

    private static void SelectLocalTab(Window window)
    {
        // The Local Files tab is index 1; index 0 is ARTCC Scenarios.
        window.FindControl<TabControl>("SourceTabs")!.SelectedIndex = 1;
        Dispatcher.UIThread.RunJobs();
    }

    private static void ClearRecents(UserPreferences prefs)
    {
        foreach (RecentScenario entry in prefs.RecentScenarios.ToList())
        {
            prefs.RemoveRecentScenario(entry.Key);
        }
    }

    [AvaloniaFact]
    public async Task LoadFile_PickedFile_ClosesWithThatPath()
    {
        string scenario = CopyExampleScenario();
        var picker = new FakeFilePickerService();
        picker.QueueOpenFile(scenario);
        Window owner = ShowOwner();
        var window = new LoadScenarioWindow(new UserPreferences(), _ => picker, NotConnected);
        try
        {
            Task<ScenarioLoadResult?> pending = DialogPresenter.ShowModalAsync<ScenarioLoadResult?>(window, owner);
            Dispatcher.UIThread.RunJobs();

            Click(window, "LoadFileButton");

            ScenarioLoadResult? result = await pending;
            Assert.NotNull(result);
            Assert.Equal(scenario, result!.FilePath);
            Assert.Null(result.ApiScenarioId);

            RecordedCall call = Assert.Single(picker.Calls);
            Assert.Equal(PickerKind.OpenFile, call.Kind);
            Assert.Equal("Load Scenario File", call.Title);
            OpenFileOptions options = Assert.IsType<OpenFileOptions>(call.Options);
            Assert.Contains(options.Filters, f => (f.Name == "Scenario files") && f.Patterns.Contains("*.json"));
        }
        finally
        {
            owner.Close();
        }
    }

    [AvaloniaFact]
    public async Task LoadFile_Cancelled_KeepsTheWindowOpen()
    {
        var picker = new FakeFilePickerService();
        picker.QueueOpenFile(null);
        Window owner = ShowOwner();
        var window = new LoadScenarioWindow(new UserPreferences(), _ => picker, NotConnected);
        try
        {
            Task<ScenarioLoadResult?> pending = DialogPresenter.ShowModalAsync<ScenarioLoadResult?>(window, owner);
            Dispatcher.UIThread.RunJobs();

            Click(window, "LoadFileButton");

            Assert.True(window.IsVisible);
            Assert.False(pending.IsCompleted);

            window.Close();
            Dispatcher.UIThread.RunJobs();
            Assert.Null(await pending);
        }
        finally
        {
            owner.Close();
        }
    }

    [AvaloniaFact]
    public async Task LoadFile_DoesNotChangeTheScenarioFolder()
    {
        string indexedFolder = Path.GetDirectoryName(CopyExampleScenario())!;
        string picked = CopyExampleScenario();

        var prefs = new UserPreferences();
        prefs.SetLastScenarioFolder(indexedFolder);

        var picker = new FakeFilePickerService();
        picker.QueueOpenFile(picked);

        Window owner = ShowOwner();
        var window = new LoadScenarioWindow(prefs, _ => picker, NotConnected);
        ListBox indexedList = window.FindControl<ListBox>("LocalScenarioList")!;
        object? before = indexedList.ItemsSource;
        int countBefore = ((System.Collections.ICollection)before!).Count;
        try
        {
            Task<ScenarioLoadResult?> pending = DialogPresenter.ShowModalAsync<ScenarioLoadResult?>(window, owner);
            Dispatcher.UIThread.RunJobs();

            Click(window, "LoadFileButton");
            ScenarioLoadResult? result = await pending;

            Assert.Equal(picked, result!.FilePath);

            // A picked file never re-scans the folder: the indexed folder, its list and the picker call kind are untouched.
            Assert.Equal(indexedFolder, prefs.LastScenarioFolder);
            Assert.Same(before, indexedList.ItemsSource);
            Assert.Equal(countBefore, ((System.Collections.ICollection)indexedList.ItemsSource!).Count);
            Assert.DoesNotContain(picker.Calls, c => c.Kind == PickerKind.OpenFolder);
        }
        finally
        {
            owner.Close();
        }
    }

    [AvaloniaFact]
    public async Task RecentList_ShowsLocalRecentsOnly_AndMarksMissing()
    {
        var prefs = new UserPreferences();
        ClearRecents(prefs);
        string existing = CopyExampleScenario();
        string missing = Path.Combine(Path.GetTempPath(), $"yaat-missing-{Guid.NewGuid():N}.json");
        prefs.AddRecentScenario(existing, "Existing One");
        prefs.AddRecentScenario(missing, "Missing One");
        prefs.AddRecentScenario("", "Api One", apiId: "api-scenario-1");

        var window = new LoadScenarioWindow(prefs, _ => new FakeFilePickerService(), NotConnected);
        try
        {
            window.Show();
            Dispatcher.UIThread.RunJobs();
            await window.RecentListReady;
            SelectLocalTab(window);

            ListBox recentList = window.FindControl<ListBox>("RecentScenarioList")!;
            Button loadButton = window.FindControl<Button>("LoadButton")!;
            var items = ((IEnumerable<RecentScenarioItem>)recentList.ItemsSource!).ToList();

            // Local entries only (the API entry is File → Recent Scenarios' concern), newest first.
            Assert.Equal(2, items.Count);
            Assert.Contains(items, i => (i.DisplayName == "Existing One") && !i.IsMissing);
            Assert.Contains(items, i => (i.DisplayName == "Missing One (missing)") && i.IsMissing);

            recentList.SelectedItem = items.First(i => !i.IsMissing);
            Dispatcher.UIThread.RunJobs();
            Assert.True(loadButton.IsEnabled);

            recentList.SelectedItem = items.First(i => i.IsMissing);
            Dispatcher.UIThread.RunJobs();
            Assert.False(loadButton.IsEnabled);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task RecentEntry_SelectThenLoad_ClosesWithItsPath_AndClearsTheOtherList()
    {
        string existing = CopyExampleScenario();
        var prefs = new UserPreferences();
        ClearRecents(prefs);
        prefs.AddRecentScenario(existing, "Recent One");
        prefs.SetLastScenarioFolder(Path.GetDirectoryName(existing)!);

        Window owner = ShowOwner();
        var window = new LoadScenarioWindow(prefs, _ => new FakeFilePickerService(), NotConnected);
        try
        {
            Task<ScenarioLoadResult?> pending = DialogPresenter.ShowModalAsync<ScenarioLoadResult?>(window, owner);
            Dispatcher.UIThread.RunJobs();
            await window.RecentListReady;
            SelectLocalTab(window);

            ListBox recentList = window.FindControl<ListBox>("RecentScenarioList")!;
            ListBox indexedList = window.FindControl<ListBox>("LocalScenarioList")!;
            RecentScenarioItem recent = ((IEnumerable<RecentScenarioItem>)recentList.ItemsSource!).Single();
            LocalScenarioItem indexed = ((IEnumerable<LocalScenarioItem>)indexedList.ItemsSource!).Single();

            // The two lists are mutually exclusive: a selection in one clears the other.
            indexedList.SelectedItem = indexed;
            Dispatcher.UIThread.RunJobs();
            Assert.Null(recentList.SelectedItem);

            recentList.SelectedItem = recent;
            Dispatcher.UIThread.RunJobs();
            Assert.Null(indexedList.SelectedItem);

            Click(window, "LoadButton");

            ScenarioLoadResult? result = await pending;
            Assert.NotNull(result);
            Assert.Equal(existing, result!.FilePath);
            Assert.Null(result.ApiScenarioId);
        }
        finally
        {
            owner.Close();
        }
    }

    [AvaloniaFact]
    public async Task RecentEntry_DoubleClick_ClosesWithItsPath()
    {
        string existing = CopyExampleScenario();
        var prefs = new UserPreferences();
        ClearRecents(prefs);
        prefs.AddRecentScenario(existing, "Recent One");

        Window owner = ShowOwner();
        var window = new LoadScenarioWindow(prefs, _ => new FakeFilePickerService(), NotConnected);
        try
        {
            Task<ScenarioLoadResult?> pending = DialogPresenter.ShowModalAsync<ScenarioLoadResult?>(window, owner);
            Dispatcher.UIThread.RunJobs();
            await window.RecentListReady;
            SelectLocalTab(window);

            ListBox recentList = window.FindControl<ListBox>("RecentScenarioList")!;
            recentList.SelectedItem = ((IEnumerable<RecentScenarioItem>)recentList.ItemsSource!).Single();
            Dispatcher.UIThread.RunJobs();

            recentList.RaiseEvent(new TappedEventArgs(InputElement.DoubleTappedEvent, null!));

            ScenarioLoadResult? result = await pending;
            Assert.NotNull(result);
            Assert.Equal(existing, result!.FilePath);
            Assert.Null(result.ApiScenarioId);
        }
        finally
        {
            owner.Close();
        }
    }

    [AvaloniaFact]
    public async Task RemoveRecent_DropsTheEntry_AndPersists()
    {
        var prefs = new UserPreferences();
        ClearRecents(prefs);
        string existing = CopyExampleScenario();
        prefs.AddRecentScenario(existing, "Remove Me");

        var window = new LoadScenarioWindow(prefs, _ => new FakeFilePickerService(), NotConnected);
        try
        {
            window.Show();
            Dispatcher.UIThread.RunJobs();
            await window.RecentListReady;

            ListBox recentList = window.FindControl<ListBox>("RecentScenarioList")!;
            Button remove = window.FindControl<Button>("RemoveRecentButton")!;
            RecentScenarioItem target = ((IEnumerable<RecentScenarioItem>)recentList.ItemsSource!).Single();

            recentList.SelectedItem = target;
            Dispatcher.UIThread.RunJobs();
            Assert.True(remove.IsEnabled);

            Click(window, "RemoveRecentButton");
            await window.RecentListReady;

            Assert.Empty(((IEnumerable<RecentScenarioItem>)recentList.ItemsSource!));
            Assert.False(remove.IsEnabled);
            Assert.DoesNotContain(new UserPreferences().RecentScenarios, r => r.Key == existing);
        }
        finally
        {
            window.Close();
        }
    }

    private const string IdA = "01H06NVK7VN8BS7MCDXHKJZ7MQ";
    private const string IdB = "01H08FSWF5NCDXTQMQ3BWB0BND";

    private static readonly ArtccTabSources NotConnected = ArtccTabSources.For(null, []);

    private static ScenarioCatalogResponseDto Listing(string artccId, int hidden, params string[] ids) =>
        new([.. ids.Select(id => new ScenarioSummaryDto(id, $"Scenario {id}", artccId, null, null))], hidden);

    /// <summary>A server that permits <paramref name="permitted"/> and lists one scenario, <see cref="IdA"/>, for any of them.</summary>
    private static ArtccTabSources OneScenario(params string[] permitted) => new(permitted, artcc => Task.FromResult(Listing(artcc, 0, IdA)));

    private static List<ArtccScenarioItem> ArtccItems(Window window) =>
        [.. (IEnumerable<ArtccScenarioItem>)window.FindControl<ListBox>("ArtccScenarioList")!.ItemsSource!];

    private static string TextOf(Window window, string name) => window.FindControl<TextBlock>(name)!.Text ?? "";

    // Shows the window over the sources with ZHN as the own ARTCC and "last" as the last pick, and runs the body on it.
    private static async Task WithWindowAsync(ArtccTabSources sources, string? last, Func<LoadScenarioWindow, UserPreferences, Task> body)
    {
        var prefs = new UserPreferences();
        prefs.SetArtccId("ZHN");
        prefs.SetLoadScenarioLastArtcc(last);
        var window = new LoadScenarioWindow(prefs, _ => new FakeFilePickerService(), sources);
        try
        {
            window.Show();
            Dispatcher.UIThread.RunJobs();
            await body(window, prefs);
        }
        finally
        {
            window.Close();
            prefs.SetLoadScenarioLastArtcc(null);
        }
    }

    private static bool Shown(Window window, string name) => window.FindControl<Control>(name)!.IsVisible;

    [AvaloniaFact]
    public async Task ArtccTab_OnePermittedArtcc_ListsItsScenarios_AndOffersNoChoice()
    {
        List<string> asked = [];
        var sources = new ArtccTabSources(
            ["ZHN"],
            artcc =>
            {
                asked.Add(artcc);
                return Task.FromResult(Listing(artcc, 2, IdB, IdA));
            }
        );

        await WithWindowAsync(
            sources,
            last: null,
            async (window, _) =>
            {
                await window.ArtccListReady;

                Assert.Equal(["ZHN"], asked);
                Assert.Equal([IdA, IdB], ArtccItems(window).Select(i => i.Id));
                Assert.False(Shown(window, "ArtccSelectorPanel"));
                Assert.Contains("2", TextOf(window, "ArtccGateText"), StringComparison.Ordinal);
                Assert.Null(window.FindControl<Button>("DownloadButton"));
            }
        );
    }

    [AvaloniaTheory]
    [InlineData(null, "ZHN")]
    [InlineData("ZOA", "ZOA")]
    [InlineData("ZNY", "ZHN")]
    public async Task ArtccTab_SeveralPermitted_OpensOnTheLastPick_ElseTheOwnOne(string? last, string expected)
    {
        await WithWindowAsync(
            OneScenario("ZHN", "ZUA", "ZOA"),
            last,
            async (window, _) =>
            {
                await window.ArtccListReady;

                Assert.True(Shown(window, "ArtccSelectorPanel"));
                Assert.Equal(expected, window.FindControl<ComboBox>("ArtccSelector")!.SelectedItem);
            }
        );
    }

    // The first ARTCC answers after the second was picked: its late list must not replace the second's.
    [AvaloniaFact]
    public async Task ArtccTab_PickingAnother_ListsIt_RemembersIt_AndDropsTheLateAnswer()
    {
        var late = new TaskCompletionSource<ScenarioCatalogResponseDto>(TaskCreationOptions.RunContinuationsAsynchronously);
        var sources = new ArtccTabSources(["ZHN", "ZUA"], artcc => artcc == "ZHN" ? late.Task : Task.FromResult(Listing(artcc, 0, IdB)));

        await WithWindowAsync(
            sources,
            last: null,
            async (window, prefs) =>
            {
                Task first = window.ArtccListReady;
                window.FindControl<ComboBox>("ArtccSelector")!.SelectedItem = "ZUA";
                await window.ArtccListReady;
                late.SetResult(Listing("ZHN", 0, IdA));
                await first;

                Assert.Equal([IdB], ArtccItems(window).Select(i => i.Id));
                Assert.Equal("ZUA", prefs.LoadScenarioLastArtcc);
                Assert.Equal("ZHN", prefs.ArtccId);
            }
        );
    }

    [AvaloniaFact]
    public async Task ArtccTab_ListCannotBeRead_SaysWhy_AndRetryReadsItAgain()
    {
        int reads = 0;
        var sources = new ArtccTabSources(
            ["ZHN"],
            artcc =>
                ++reads == 1
                    ? Task.FromException<ScenarioCatalogResponseDto>(new InvalidOperationException("CAUSE-1"))
                    : Task.FromResult(Listing(artcc, 0, IdA))
        );

        await WithWindowAsync(
            sources,
            last: null,
            async (window, _) =>
            {
                await window.ArtccListReady;
                Assert.Contains("CAUSE-1", TextOf(window, "ArtccGateText"), StringComparison.Ordinal);
                Assert.True(Shown(window, "RetryListButton"));

                Click(window, "RetryListButton");
                await window.ArtccListReady;

                Assert.Equal([IdA], ArtccItems(window).Select(i => i.Id));
                Assert.False(Shown(window, "RetryListButton"));
                Assert.False(Shown(window, "ArtccGateText"));
            }
        );
    }

    [AvaloniaFact]
    public async Task ArtccTab_NotConnected_ListsNothing_AndOffersRetry()
    {
        await using var connection = new ServerConnection();

        await WithWindowAsync(
            ArtccTabSources.For(connection, ["ZHN"]),
            last: null,
            async (window, _) =>
            {
                await window.ArtccListReady;

                Assert.Empty(ArtccItems(window));
                Assert.True(Shown(window, "RetryListButton"));
            }
        );
    }

    // --- Layout overrides ---

    /// <summary>
    /// A copy of the committed OAK layout with a named edit (a marker property), under a fresh folder as
    /// <paramref name="fileName"/>; "oak.geojson" lets the picker infer OAK from the file stem.
    /// </summary>
    private string EditedOak(string fileName = "oak.geojson", string edit = "ZZ99")
    {
        string dir = Path.Combine(Path.GetTempPath(), $"yaat-layout-override-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        _tempDirs.Add(dir);
        System.Text.Json.Nodes.JsonNode map = System.Text.Json.Nodes.JsonNode.Parse(
            File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "TestData", "oak.geojson"))
        )!;
        map["yaatTestStand"] = edit;
        string path = Path.Combine(dir, fileName);
        File.WriteAllText(path, map.ToJsonString());
        return path;
    }

    // Adds the files through the Add button and waits for their checks.
    private static async Task AddOverridesAsync(LoadScenarioWindow window, FakeFilePickerService picker, params string[] paths)
    {
        picker.QueueOpenFiles(paths);
        Click(window, "AddLayoutOverrideButton");
        await window.LayoutOverridesReady;
        Dispatcher.UIThread.RunJobs();
    }

    private static bool LoadEnabled(Window window) => window.FindControl<Button>("LoadButton")!.IsEnabled;

    [AvaloniaFact]
    public async Task LayoutOverride_PickedForAnArtccScenario_ComesBackWithIt_AndIsRemembered()
    {
        var prefs = new UserPreferences();
        string oak = EditedOak();
        var picker = new FakeFilePickerService();
        Window owner = ShowOwner();
        var window = new LoadScenarioWindow(prefs, _ => picker, OneScenario("ZOA"));
        try
        {
            Task<ScenarioLoadResult?> pending = DialogPresenter.ShowModalAsync<ScenarioLoadResult?>(window, owner);
            Dispatcher.UIThread.RunJobs();
            await window.ArtccListReady;
            await AddOverridesAsync(window, picker, oak);
            Assert.Equal("OAK", Assert.Single(window.LayoutOverrideRows).AirportId);

            window.FindControl<ListBox>("ArtccScenarioList")!.SelectedItem = Assert.Single(ArtccItems(window));
            Dispatcher.UIThread.RunJobs();
            Click(window, "LoadButton");

            ScenarioLoadResult? result = await pending;
            Assert.Equal([new LayoutOverrideFile("OAK", oak)], result!.LayoutOverrides);
            Assert.Equal([new LayoutOverrideFile("OAK", oak)], new UserPreferences().LayoutOverrideFiles);
        }
        finally
        {
            owner.Close();
        }
    }

    [AvaloniaFact]
    public async Task LayoutOverride_PickedForARecentEntry_ComesBackWithIt()
    {
        string existing = CopyExampleScenario();
        string oak = EditedOak();
        var prefs = new UserPreferences();
        prefs.AddRecentScenario(existing, "Recent One");
        var picker = new FakeFilePickerService();
        Window owner = ShowOwner();
        var window = new LoadScenarioWindow(prefs, _ => picker, NotConnected);
        try
        {
            Task<ScenarioLoadResult?> pending = DialogPresenter.ShowModalAsync<ScenarioLoadResult?>(window, owner);
            Dispatcher.UIThread.RunJobs();
            await window.RecentListReady;
            SelectLocalTab(window);
            await AddOverridesAsync(window, picker, oak);
            ListBox recentList = window.FindControl<ListBox>("RecentScenarioList")!;
            recentList.SelectedItem = ((IEnumerable<RecentScenarioItem>)recentList.ItemsSource!).Single();
            Dispatcher.UIThread.RunJobs();
            Click(window, "LoadButton");

            ScenarioLoadResult? result = await pending;
            Assert.Equal(existing, result!.FilePath);
            Assert.Equal([new LayoutOverrideFile("OAK", oak)], result.LayoutOverrides);
        }
        finally
        {
            owner.Close();
        }
    }

    [AvaloniaFact]
    public async Task LayoutOverride_PickedForAFolderEntry_ComesBackWithIt_OnADoubleClick()
    {
        string existing = CopyExampleScenario();
        string oak = EditedOak();
        var prefs = new UserPreferences();
        prefs.SetLastScenarioFolder(Path.GetDirectoryName(existing)!);
        var picker = new FakeFilePickerService();
        Window owner = ShowOwner();
        var window = new LoadScenarioWindow(prefs, _ => picker, NotConnected);
        try
        {
            Task<ScenarioLoadResult?> pending = DialogPresenter.ShowModalAsync<ScenarioLoadResult?>(window, owner);
            Dispatcher.UIThread.RunJobs();
            SelectLocalTab(window);
            await AddOverridesAsync(window, picker, oak);
            ListBox indexedList = window.FindControl<ListBox>("LocalScenarioList")!;
            indexedList.SelectedItem = ((IEnumerable<LocalScenarioItem>)indexedList.ItemsSource!).Single();
            Dispatcher.UIThread.RunJobs();
            indexedList.RaiseEvent(new TappedEventArgs(InputElement.DoubleTappedEvent, null!));
            Dispatcher.UIThread.RunJobs();

            ScenarioLoadResult? result = await pending;
            Assert.Equal(existing, result!.FilePath);
            Assert.Equal([new LayoutOverrideFile("OAK", oak)], result.LayoutOverrides);
        }
        finally
        {
            owner.Close();
        }
    }

    [AvaloniaFact]
    public async Task LayoutOverride_WithAnAirportTypedIn_ComesBackFromLoadFile()
    {
        string scenario = CopyExampleScenario();
        string map = EditedOak("edited-ground.geojson");
        var picker = new FakeFilePickerService();
        Window owner = ShowOwner();
        var window = new LoadScenarioWindow(new UserPreferences(), _ => picker, NotConnected);
        try
        {
            Task<ScenarioLoadResult?> pending = DialogPresenter.ShowModalAsync<ScenarioLoadResult?>(window, owner);
            Dispatcher.UIThread.RunJobs();
            SelectLocalTab(window);
            await AddOverridesAsync(window, picker, map);
            LayoutOverrideRow row = Assert.Single(window.LayoutOverrideRows);
            Assert.Equal("", row.AirportId);
            Assert.NotNull(row.Problem);
            Assert.False(window.FindControl<Button>("LoadFileButton")!.IsEnabled);

            row.AirportId = "koak";
            Dispatcher.UIThread.RunJobs();
            Assert.Null(row.Problem);
            picker.QueueOpenFile(scenario);
            Click(window, "LoadFileButton");

            ScenarioLoadResult? result = await pending;
            Assert.Equal(scenario, result!.FilePath);
            Assert.Equal([new LayoutOverrideFile("OAK", map)], result.LayoutOverrides);
        }
        finally
        {
            owner.Close();
        }
    }

    [AvaloniaFact]
    public async Task LayoutOverride_WithACoordinateOutOfRange_IsAddedWithNoAirport()
    {
        string map = EditedOak();
        File.WriteAllText(
            map,
            """{"type":"FeatureCollection","features":[{"type":"Feature","properties":{},"geometry":{"type":"Point","coordinates":[1e999,37.7]}}]}"""
        );
        var picker = new FakeFilePickerService();
        Window owner = ShowOwner();
        var window = new LoadScenarioWindow(new UserPreferences(), _ => picker, NotConnected);
        try
        {
            _ = DialogPresenter.ShowModalAsync<ScenarioLoadResult?>(window, owner);
            Dispatcher.UIThread.RunJobs();

            await AddOverridesAsync(window, picker, map);

            LayoutOverrideRow row = Assert.Single(window.LayoutOverrideRows);
            Assert.Equal("", row.AirportId);
            Assert.Equal("Type the airport this map is of.", row.Problem);
        }
        finally
        {
            owner.Close();
        }
    }

    [AvaloniaFact]
    public async Task LayoutOverride_TwoForOneAirport_BlockLoad()
    {
        var prefs = new UserPreferences();
        var picker = new FakeFilePickerService();
        Window owner = ShowOwner();
        var window = new LoadScenarioWindow(prefs, _ => picker, OneScenario("ZOA"));
        try
        {
            Task<ScenarioLoadResult?> pending = DialogPresenter.ShowModalAsync<ScenarioLoadResult?>(window, owner);
            Dispatcher.UIThread.RunJobs();
            await window.ArtccListReady;
            await AddOverridesAsync(window, picker, EditedOak(), EditedOak(edit: "ZZ98"));
            window.FindControl<ListBox>("ArtccScenarioList")!.SelectedItem = Assert.Single(ArtccItems(window));
            Dispatcher.UIThread.RunJobs();

            Assert.All(window.LayoutOverrideRows, r => Assert.Contains("OAK", r.Problem, StringComparison.Ordinal));
            Assert.False(LoadEnabled(window));
            window.FindControl<ListBox>("ArtccScenarioList")!.RaiseEvent(new TappedEventArgs(InputElement.DoubleTappedEvent, null!));
            Dispatcher.UIThread.RunJobs();
            Assert.False(pending.IsCompleted);

            window.LayoutOverrideRows[1].RemoveCommand.Execute(null);
            Dispatcher.UIThread.RunJobs();
            Assert.True(LoadEnabled(window));
        }
        finally
        {
            owner.Close();
        }
    }

    [AvaloniaFact]
    public async Task LayoutOverride_OverTheSizeCap_BlocksLoad()
    {
        var prefs = new UserPreferences();
        string big = EditedOak();
        File.WriteAllText(big, "{\"pad\":\"" + new string('a', 900_001) + "\"}");
        var picker = new FakeFilePickerService();
        Window owner = ShowOwner();
        var window = new LoadScenarioWindow(prefs, _ => picker, OneScenario("ZOA"));
        try
        {
            _ = DialogPresenter.ShowModalAsync<ScenarioLoadResult?>(window, owner);
            Dispatcher.UIThread.RunJobs();
            await window.ArtccListReady;
            await AddOverridesAsync(window, picker, big);
            window.FindControl<ListBox>("ArtccScenarioList")!.SelectedItem = Assert.Single(ArtccItems(window));
            Dispatcher.UIThread.RunJobs();

            Assert.Contains("900,000", Assert.Single(window.LayoutOverrideRows).Problem, StringComparison.Ordinal);
            Assert.False(LoadEnabled(window));
        }
        finally
        {
            owner.Close();
        }
    }

    [AvaloniaFact]
    public async Task LayoutOverride_Remembered_PreFillsThePicker_AndClearThenLoadForgetsIt()
    {
        var prefs = new UserPreferences();
        string oak = EditedOak();
        prefs.SetLayoutOverrideFiles([new LayoutOverrideFile("OAK", oak)]);
        Window owner = ShowOwner();
        var window = new LoadScenarioWindow(prefs, _ => new FakeFilePickerService(), OneScenario("ZOA"));
        try
        {
            Task<ScenarioLoadResult?> pending = DialogPresenter.ShowModalAsync<ScenarioLoadResult?>(window, owner);
            Dispatcher.UIThread.RunJobs();
            await window.ArtccListReady;
            await window.LayoutOverridesReady;
            LayoutOverrideRow row = Assert.Single(window.LayoutOverrideRows);
            Assert.Equal(("OAK", oak), (row.AirportId, row.FilePath));
            Assert.Null(row.Problem);

            Click(window, "ClearLayoutOverridesButton");
            window.FindControl<ListBox>("ArtccScenarioList")!.SelectedItem = Assert.Single(ArtccItems(window));
            Dispatcher.UIThread.RunJobs();
            Click(window, "LoadButton");

            Assert.Empty((await pending)!.LayoutOverrides);
            Assert.Empty(new UserPreferences().LayoutOverrideFiles);
        }
        finally
        {
            owner.Close();
        }
    }

    [AvaloniaFact]
    public async Task LayoutOverride_Cancel_KeepsTheRememberedSet()
    {
        string oak = EditedOak();
        var prefs = new UserPreferences();
        prefs.SetLayoutOverrideFiles([new LayoutOverrideFile("OAK", oak)]);
        var picker = new FakeFilePickerService();
        Window owner = ShowOwner();
        var window = new LoadScenarioWindow(prefs, _ => picker, NotConnected);
        try
        {
            Task<ScenarioLoadResult?> pending = DialogPresenter.ShowModalAsync<ScenarioLoadResult?>(window, owner);
            Dispatcher.UIThread.RunJobs();
            await window.LayoutOverridesReady;
            Click(window, "ClearLayoutOverridesButton");
            await AddOverridesAsync(window, picker, EditedOak(edit: "ZZ98"));

            Click(window, "CancelButton");

            Assert.Null(await pending);
            Assert.Equal([new LayoutOverrideFile("OAK", oak)], new UserPreferences().LayoutOverrideFiles);
        }
        finally
        {
            owner.Close();
        }
    }

    [AvaloniaFact]
    public async Task LayoutOverride_RememberedFileMissing_IsShown_AndBlocksLoad()
    {
        var prefs = new UserPreferences();
        string gone = Path.Combine(Path.GetTempPath(), $"yaat-gone-{Guid.NewGuid():N}", "oak.geojson");
        prefs.SetLayoutOverrideFiles([new LayoutOverrideFile("OAK", gone)]);
        Window owner = ShowOwner();
        var window = new LoadScenarioWindow(prefs, _ => new FakeFilePickerService(), OneScenario("ZOA"));
        try
        {
            Task<ScenarioLoadResult?> pending = DialogPresenter.ShowModalAsync<ScenarioLoadResult?>(window, owner);
            Dispatcher.UIThread.RunJobs();
            await window.ArtccListReady;
            await window.LayoutOverridesReady;
            window.FindControl<ListBox>("ArtccScenarioList")!.SelectedItem = Assert.Single(ArtccItems(window));
            Dispatcher.UIThread.RunJobs();

            Assert.Contains("missing", Assert.Single(window.LayoutOverrideRows).Problem, StringComparison.Ordinal);
            Assert.False(LoadEnabled(window));
            window.FindControl<ListBox>("ArtccScenarioList")!.RaiseEvent(new TappedEventArgs(InputElement.DoubleTappedEvent, null!));
            Dispatcher.UIThread.RunJobs();
            Assert.False(pending.IsCompleted);
        }
        finally
        {
            owner.Close();
        }
    }

    /// <summary>Copies a real ATCTrainer scenario JSON into a fresh temp folder and returns the copy's path.</summary>
    private string CopyExampleScenario()
    {
        string source = Path.Combine(FindRepoRoot(), "docs", "atctrainer-scenario-examples", "01H06NVK7VN8BS7MCDXHKJZ7MQ.json");
        string dir = Path.Combine(Path.GetTempPath(), $"yaat-load-file-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        _tempDirs.Add(dir);
        string dest = Path.Combine(dir, Path.GetFileName(source));
        File.Copy(source, dest);
        return dest;
    }

    private static string FindRepoRoot()
    {
        for (DirectoryInfo? dir = new(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "yaat.slnx")))
            {
                return dir.FullName;
            }
        }

        throw new InvalidOperationException($"No yaat.slnx above {AppContext.BaseDirectory}: cannot locate the example scenarios.");
    }
}
