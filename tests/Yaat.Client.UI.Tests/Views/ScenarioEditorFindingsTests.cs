using System.Net;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.LogicalTree;
using Avalonia.VisualTree;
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
using Yaat.Sim.Data.Vnas;
using Yaat.Sim.Testing;

namespace Yaat.Client.UI.Tests.Views;

/// <summary>
/// The Scenario Editor's Checks badge in the status bar: a click opens the list of the latest run's findings, and a click on
/// a row closes it and goes to the row's field (the General tab's section expanded and its box focused, or the Aircraft tab
/// with that aircraft selected). Real navdata; the ARTCC config is never reachable, so the pickers are free text.
/// </summary>
public class ScenarioEditorFindingsTests
{
    private const string Zoa = "ZOA";
    private const string CopyId = "01HE9T5V1R7MZQ3KJ8W2NXD4GB";

    private const string Scenario =
        "{\"id\": \""
        + CopyId
        + "\", \"name\": \"Lima\", \"artccId\": \"ZOA\", \"minimumRating\": \"Z9\", \"aircraft\": ["
        + "{\"id\": \"01KAAL1\", \"aircraftId\": \"AAL1\", \"aircraftType\": \"B738\", "
        + "\"startingConditions\": {\"type\": \"FixOrFrd\", \"fix\": \"OAK\", \"altitude\": 5000}, \"presetCommands\": []}, "
        + "{\"id\": \"01KSECOND\", \"aircraftId\": \"UAL2\", \"aircraftType\": \"B738\", \"airportId\": \"OAK\", "
        + "\"startingConditions\": {\"type\": \"Parking\"}, \"presetCommands\": []}], "
        + "\"vfrArrivalGenerators\": ["
        + "{\"id\": \"01KV1\", \"bearingFrom\": 0, \"bearingTo\": 90, \"initialDistance\": 10, \"maxDistance\": 20, "
        + "\"altitudeMin\": 2000, \"altitudeMax\": 4000, \"intervalTime\": 300}, "
        + "{\"id\": \"01KV2\", \"bearingFrom\": 0, \"bearingTo\": 90, \"initialDistance\": 20, \"maxDistance\": 10, "
        + "\"altitudeMin\": 2000, \"altitudeMax\": 4000, \"intervalTime\": 300}]}";

    [AvaloniaFact]
    public async Task Badge_OpensTheListFlyout()
    {
        ScenarioEditorWindow window = await OpenAsync();
        try
        {
            Button badge = window.FindControl<Button>("ChecksBadge")!;
            Assert.True(badge.IsEffectivelyVisible);
            Assert.False(window.FindControl<Border>("ChecksNoProblems")!.IsVisible);
            Assert.Equal(
                window.Editor.ChecksErrorCount.ToString(System.Globalization.CultureInfo.InvariantCulture),
                window.FindControl<TextBlock>("ChecksErrorCount")!.Text
            );

            ItemsControl list = OpenList(window);

            Assert.True(badge.Flyout!.IsOpen);
            Assert.Equal(window.Editor.Findings.Count, list.ItemCount);
            Assert.Equal(window.Editor.ChecksHeaderText, ListHeader(badge).Text);
            Assert.StartsWith($"{window.Editor.Findings.Count} checks for Lima", ListHeader(badge).Text, StringComparison.Ordinal);
        }
        finally
        {
            CloseNow(window);
        }
    }

    [AvaloniaFact]
    public async Task ClickingARatingRow_SelectsGeneral_ExpandsSettings_FocusesTheRatingPicker()
    {
        ScenarioEditorWindow window = await OpenAsync();
        try
        {
            ScenarioGeneralView general = window.FindControl<ScenarioGeneralView>("GeneralView")!;
            general.FindControl<Expander>("SettingsSection")!.IsExpanded = false;
            window.FindControl<TabItem>("AircraftTab")!.IsSelected = true;
            MainWindowHost.Pump();

            ClickRow(window, r => r.Field == ScenarioEditFields.MinimumRating);

            Assert.False(window.FindControl<Button>("ChecksBadge")!.Flyout!.IsOpen);
            Assert.Equal(0, window.FindControl<TabControl>("EditorTabs")!.SelectedIndex);
            Assert.True(general.FindControl<Expander>("SettingsSection")!.IsExpanded);
            ComboBox picker = general.FindControl<ComboBox>("RatingPicker")!;
            Assert.Same(picker, window.FocusManager!.GetFocusedElement());
            TextBlock hint = general.FindControl<TextBlock>("MinimumRatingIssueText")!;
            Assert.True(hint.IsEffectivelyVisible);
            Assert.Contains("Z9", hint.Text, StringComparison.Ordinal);
        }
        finally
        {
            CloseNow(window);
        }
    }

    [AvaloniaFact]
    public async Task ClickingAnAircraftRow_SelectsTheAircraftTab_AndThatAircraft()
    {
        ScenarioEditorWindow window = await OpenAsync();
        try
        {
            window.Editor.Aircraft!.Selected = window.Editor.Aircraft.Rows[0];
            MainWindowHost.Pump();

            ClickRow(window, r => r.AircraftId == "01KSECOND");

            Assert.True(window.FindControl<TabItem>("AircraftTab")!.IsSelected);
            Assert.Equal("01KSECOND", window.Editor.Aircraft.Selected?.Id);
        }
        finally
        {
            CloseNow(window);
        }
    }

    [AvaloniaFact]
    public async Task ClickingAGeneratorRow_FocusesThatRow()
    {
        ScenarioEditorWindow window = await OpenAsync();
        try
        {
            ScenarioGeneralView general = window.FindControl<ScenarioGeneralView>("GeneralView")!;
            general.FindControl<Expander>("GeneratorsSection")!.IsExpanded = false;
            MainWindowHost.Pump();

            ClickRow(window, r => r.Field == ScenarioEditFields.VfrArrivalGenerator(1));

            Assert.True(general.FindControl<Expander>("GeneratorsSection")!.IsExpanded);
            Control row = general.FindControl<ItemsControl>("VfrArrivalGeneratorList")!.ContainerFromIndex(1)!;
            Visual focused = Assert.IsType<Visual>(window.FocusManager!.GetFocusedElement(), exactMatch: false);
            Assert.True(row.IsVisualAncestorOf(focused));
            TextBlock hint = row.GetVisualDescendants().OfType<TextBlock>().Single(t => t.Name == "GeneratorIssueText");
            Assert.True(hint.IsEffectivelyVisible);
            Assert.Equal("Initial distance is beyond max distance.", hint.Text);
        }
        finally
        {
            CloseNow(window);
        }
    }

    [AvaloniaFact]
    public async Task EmptyScenario_ShowsTheAircraftTabGlyphAndText()
    {
        ScenarioEditorWindow window = await OpenAsync(ScenarioWith("S1-OAK Empty", ArwyTrigger));
        try
        {
            TabItem tab = window.FindControl<TabItem>("AircraftTab")!;
            TextBlock text = tab.GetVisualDescendants().OfType<TextBlock>().Single(t => t.Name == "AircraftTabIssueText");

            Assert.True(text.IsEffectivelyVisible);
            Assert.Equal("Empty scenario", text.Text);
            Assert.Contains(
                tab.GetVisualDescendants().OfType<Viewbox>(),
                v =>
                    v.IsEffectivelyVisible
                    && (v.Child is Avalonia.Controls.Shapes.Path { Data: var data })
                    && ReferenceEquals(data, ScenarioEditorIcons.Warning)
            );
        }
        finally
        {
            CloseNow(window);
        }
    }

    [AvaloniaFact]
    public async Task CleanScenario_ShowsTheMutedNoProblemsBadge()
    {
        string aircraft =
            "\"aircraft\": [{\"id\": \"01KAAL1\", \"aircraftId\": \"AAL1\", \"aircraftType\": \"B738\", "
            + "\"startingConditions\": {\"type\": \"FixOrFrd\", \"fix\": \"OAK\", \"altitude\": 5000}, \"presetCommands\": []}]";
        ScenarioEditorWindow window = await OpenAsync(ScenarioWith("S1-OAK Clean", $"{ArwyTrigger}, {aircraft}"));
        try
        {
            Assert.Empty(window.Editor.Findings);
            Border muted = window.FindControl<Border>("ChecksNoProblems")!;
            Assert.True(muted.IsEffectivelyVisible);
            Assert.Contains(muted.GetVisualDescendants().OfType<TextBlock>(), t => t.Text == "No problems");
            Assert.False(window.FindControl<Button>("ChecksBadge")!.IsVisible);
        }
        finally
        {
            CloseNow(window);
        }
    }

    private const string ArwyTrigger = "\"initializationTriggers\": [{\"id\": \"01KT1\", \"command\": \"ARWY 30\", \"timeOffset\": 0}]";

    private static string ScenarioWith(string name, string extra) =>
        "{\"id\": \"" + CopyId + "\", \"name\": \"" + name + "\", \"artccId\": \"ZOA\", " + extra + "}";

    // Opens the list and clicks the row of the first finding that matches.
    private static void ClickRow(ScenarioEditorWindow window, Func<ScenarioFindingRow, bool> match)
    {
        ItemsControl list = OpenList(window);
        int index = window.Editor.Findings.ToList().FindIndex(r => match(r));
        Assert.True(index >= 0, "No finding matches.");
        Button row = list.ContainerFromIndex(index)!.GetVisualDescendants().OfType<Button>().First(b => b.Name == "FindingRow");
        row.Command!.Execute(row.CommandParameter);
        MainWindowHost.Pump();
        MainWindowHost.Pump();
    }

    // A click on the badge, as the mouse makes it; the list in its flyout.
    private static ItemsControl OpenList(ScenarioEditorWindow window)
    {
        Button badge = window.FindControl<Button>("ChecksBadge")!;
        Point at = badge.TranslatePoint(new Point(badge.Bounds.Width / 2, badge.Bounds.Height / 2), window)!.Value;
        window.MouseDown(at, MouseButton.Left);
        window.MouseUp(at, MouseButton.Left);
        MainWindowHost.Pump();
        return ((Control)((Flyout)badge.Flyout!).Content!).GetLogicalDescendants().OfType<ItemsControl>().Single(c => c.Name == "ChecksList");
    }

    private static TextBlock ListHeader(Button badge) =>
        ((Control)((Flyout)badge.Flyout!).Content!).GetLogicalDescendants().OfType<TextBlock>().Single(t => t.Name == "ChecksHeader");

    private static async Task<ScenarioEditorWindow> OpenAsync(string scenario = Scenario)
    {
        TestVnasData.EnsureInitialized();
        var store = new LocalScenarioStore(YaatPaths.Combine("scenario-editor-tests", Guid.NewGuid().ToString("N")));
        store.CreateLocalScenario(Zoa, scenario, CopyId);
        var preferences = new UserPreferences();
        var configs = new ArtccConfigSource(
            new HttpClient(new OfflineHandler()),
            YaatPaths.Combine("scenario-editor-tests", Guid.NewGuid().ToString("N"), "artcc"),
            () => DateTime.UtcNow
        );
        var window = new ScenarioEditorWindow(
            preferences,
            prompts =>
                ScenarioBrowserServices.ForApp(preferences, prompts, new StubAccess()) with
                {
                    Store = store,
                    Download = NeverFinishes,
                    Configs = configs,
                    DownloadVideoMaps = (_, _, _) => Task.FromResult<VideoMapData?>(null),
                },
            _ => new FakeFilePickerService(),
            NoMaps(),
            Task.CompletedTask
        );
        window.Show();
        MainWindowHost.Pump();
        await window.BrowserReady.WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);
        ScenarioBrowserViewModel browser = window.Browser;
        browser.SelectedTab = ScenarioBrowserTab.Local;
        browser.SelectedLocalRow = browser.LocalRows.Single(r => r.Id == CopyId);
        await browser.OpenCommand.ExecuteAsync(null);
        await window.Editor.OpenTask.WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);
        await window.Editor.General!.PickersLoaded.WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);
        MainWindowHost.Pump();
        Task run;
        do
        {
            run = window.Editor.Validation!.Recomputed;
            await run.WaitAsync(TimeSpan.FromSeconds(60), TestContext.Current.CancellationToken);
            MainWindowHost.Pump();
        } while (!ReferenceEquals(run, window.Editor.Validation!.Recomputed));

        return window;
    }

    // Closes without the unsaved-changes question.
    private static void CloseNow(ScenarioEditorWindow window)
    {
        window.CanCloseNow = () => Task.FromResult(true);
        window.Close();
    }

    private static Task<AirportGroundLayout?> NoLayouts(string airportId, CancellationToken ct) => Task.FromResult<AirportGroundLayout?>(null);

    private static Task<HttpCacheResult?> NoGeoJson(string airportId, CancellationToken ct) => Task.FromResult<HttpCacheResult?>(null);

    private static ScenarioMapSources NoMaps() => new(NoLayouts, NoGeoJson);

    private static async Task<DownloadReport> NeverFinishes(string artccId, IProgress<DownloadProgress> progress, CancellationToken ct)
    {
        await Task.Delay(Timeout.Infinite, ct);
        throw new OperationCanceledException(ct);
    }

    private sealed class OfflineHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromException<HttpResponseMessage>(new HttpRequestException("the network is down", null, HttpStatusCode.ServiceUnavailable));
    }

    private sealed class StubAccess : IArtccAccessSource
    {
        public Task<IReadOnlyList<string>> GetEditableArtccsAsync(CancellationToken ct) => Task.FromResult<IReadOnlyList<string>>([Zoa]);
    }
}
