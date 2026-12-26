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
/// The Scenario Editor's YAAT-only labels and chip: a "YAAT-only" badge beside the label of every YAAT-only field (the VFR
/// arrival and overflight generator lists in the Generators section, the arrival generator's Enabled flag, the aircraft's
/// taxi time and RPO note), and the status bar's chip, whose list goes to each setting. Real navdata; the ARTCC config is
/// never reachable, so the pickers are free text.
/// </summary>
public class ScenarioEditorYaatOnlyTests
{
    private const string Zoa = "ZOA";
    private const string CopyId = "01HE9T5V1R7MZQ3KJ8W2NXD4GB";

    private const string BadgeTip = "Needs the scenario's sidecar: a scenario that uses this is no longer ATCTrainer-compatible.";

    private const string Scenario =
        "{\"id\": \""
        + CopyId
        + "\", \"name\": \"Lima\", \"artccId\": \"ZOA\", \"aircraft\": ["
        + "{\"id\": \"01KAAL1\", \"aircraftId\": \"AAL1\", \"aircraftType\": \"B738\", "
        + "\"startingConditions\": {\"type\": \"FixOrFrd\", \"fix\": \"OAK\", \"altitude\": 5000}, \"presetCommands\": [], "
        + "\"yaatTaxiSeconds\": 300, \"yaatRpoNote\": \"Hold short\"}, "
        + "{\"id\": \"01KSECOND\", \"aircraftId\": \"UAL2\", \"aircraftType\": \"B738\", \"airportId\": \"OAK\", "
        + "\"startingConditions\": {\"type\": \"Parking\"}, \"presetCommands\": []}], "
        + "\"aircraftGenerators\": [{\"id\": \"01KG1\", \"runway\": \"30\", \"intervalTime\": 180, \"enabled\": true}], "
        + "\"vfrArrivalGenerators\": ["
        + "{\"id\": \"01KV1\", \"bearingFrom\": 0, \"bearingTo\": 90, \"initialDistance\": 10, \"maxDistance\": 20, "
        + "\"altitudeMin\": 2000, \"altitudeMax\": 4000, \"intervalTime\": 300}], "
        + "\"overflightGenerators\": []}";

    [AvaloniaFact]
    public async Task BadgesSitOnEveryYaatOnlyLabel()
    {
        ScenarioEditorWindow window = await OpenAsync();
        try
        {
            ScenarioGeneralView general = window.FindControl<ScenarioGeneralView>("GeneralView")!;
            Expander generators = general.FindControl<Expander>("GeneratorsSection")!;
            generators.IsExpanded = true;
            MainWindowHost.Pump();

            Assert.Null(general.FindControl<Expander>("YaatSection"));
            Assert.DoesNotContain(general.GetLogicalDescendants().OfType<TextBlock>(), t => t.Text == "YAAT extensions");
            foreach (string name in new[] { "VfrArrivalGeneratorsTitle", "OverflightGeneratorsTitle" })
            {
                TextBlock title = general.FindControl<TextBlock>(name)!;
                Assert.Same(generators, title.FindLogicalAncestorOfType<Expander>());
                AssertBadgeBeside(title);
            }

            Control row = general.FindControl<ItemsControl>("ArrivalGeneratorList")!.ContainerFromIndex(0)!;
            WrapPanel kindLine = row.GetVisualDescendants().OfType<WrapPanel>().Single(w => w.Name == "KindLine");
            Assert.Single(kindLine.GetVisualDescendants().OfType<CheckBox>(), c => c.Name == "GeneratorEnabledBox");
            AssertBadge(kindLine.GetVisualDescendants().OfType<ContentControl>().Single(c => c.Classes.Contains("yaat-only")));

            window.Editor.Aircraft!.Selected = window.Editor.Aircraft.Rows[0];
            window.FindControl<TabItem>("AircraftTab")!.IsSelected = true;
            MainWindowHost.Pump();
            ScenarioAircraftView aircraft = window.FindControl<ScenarioAircraftView>("AircraftView")!;
            AssertBadgeBeside(aircraft.FindControl<TextBlock>("TaxiTimeLabel")!);
            AssertBadgeBeside(aircraft.FindControl<TextBlock>("RpoNoteLabel")!);
        }
        finally
        {
            CloseNow(window);
        }
    }

    [AvaloniaFact]
    public async Task SettingsFields_LiveSessionLowestPositionAndActiveRunways_CarryTheBadge()
    {
        ScenarioEditorWindow window = await OpenAsync();
        try
        {
            ScenarioGeneralView general = window.FindControl<ScenarioGeneralView>("GeneralView")!;
            Expander settings = general.FindControl<Expander>("SettingsSection")!;
            settings.IsExpanded = true;
            MainWindowHost.Pump();

            foreach (string name in new[] { "LiveSessionLabel", "LowestPositionLabel", "ActiveRunwaysLabel" })
            {
                TextBlock label = general.FindControl<TextBlock>(name)!;
                Assert.True(label.IsEffectivelyVisible, name);
                Assert.Same(settings, label.FindLogicalAncestorOfType<Expander>());
                AssertBadgeBeside(label);
            }

            Assert.True(general.FindControl<CheckBox>("LiveSessionBox")!.IsEffectivelyVisible);
            Assert.True(general.FindControl<ComboBox>("LowestPositionPicker")!.IsEffectivelyVisible);
            Assert.True(general.FindControl<ItemsControl>("ActiveRunwaysList")!.IsEffectivelyVisible);
        }
        finally
        {
            CloseNow(window);
        }
    }

    [AvaloniaFact]
    public async Task ChipFlyout_ListsPartsAndGoesToEach()
    {
        ScenarioEditorWindow window = await OpenAsync();
        try
        {
            ScenarioGeneralView general = window.FindControl<ScenarioGeneralView>("GeneralView")!;
            Button chip = window.FindControl<Button>("YaatOnlyChip")!;
            Assert.True(chip.IsEffectivelyVisible);
            Assert.False(window.FindControl<Border>("YaatOnlyCompatible")!.IsVisible);
            Assert.Contains(chip.GetVisualDescendants().OfType<TextBlock>(), t => t.Text == "YAAT-only: 4 settings");

            ItemsControl list = OpenChip(window);
            Assert.Equal(4, list.ItemCount);
            Assert.Equal("YAAT-only: 4 settings · not ATCTrainer-compatible", ChipHeader(chip).Text);

            chip.Flyout!.Hide();
            general.FindControl<Expander>("GeneratorsSection")!.IsExpanded = false;
            MainWindowHost.Pump();
            await ClickLinkAsync(window, r => r.Setting == "VFR arrival generator");

            Assert.False(chip.Flyout!.IsOpen);
            Assert.True(window.FindControl<TabItem>("GeneralTab")!.IsSelected);
            Assert.True(general.FindControl<Expander>("GeneratorsSection")!.IsExpanded);
            Control vfrRow = general.FindControl<ItemsControl>("VfrArrivalGeneratorList")!.ContainerFromIndex(0)!;
            Visual focused = Assert.IsType<Visual>(window.FocusManager!.GetFocusedElement(), exactMatch: false);
            Assert.True(vfrRow.IsVisualAncestorOf(focused));

            await ClickLinkAsync(window, r => r.Setting == "Arrival generator Enabled");

            Control ifrRow = general.FindControl<ItemsControl>("ArrivalGeneratorList")!.ContainerFromIndex(0)!;
            CheckBox enabled = ifrRow.GetVisualDescendants().OfType<CheckBox>().Single(c => c.Name == "GeneratorEnabledBox");
            Assert.Same(enabled, window.FocusManager!.GetFocusedElement());

            window.Editor.Aircraft!.Selected = window.Editor.Aircraft.Rows[1];
            MainWindowHost.Pump();
            await ClickLinkAsync(window, r => r.Setting == "Taxi time");

            Assert.True(window.FindControl<TabItem>("AircraftTab")!.IsSelected);
            Assert.Equal("01KAAL1", window.Editor.Aircraft.Selected?.Id);
            ScenarioAircraftView aircraft = window.FindControl<ScenarioAircraftView>("AircraftView")!;
            Assert.Same(aircraft.FindControl<TextBox>("TaxiTimeBox"), window.FocusManager!.GetFocusedElement());

            await ClickLinkAsync(window, r => r.Setting == "RPO note");

            Assert.Same(aircraft.FindControl<TextBox>("RpoNoteBox"), window.FocusManager!.GetFocusedElement());
        }
        finally
        {
            CloseNow(window);
        }
    }

    [AvaloniaFact]
    public async Task Chip_AClickWhileItsHoverTooltipIsOpen_OpensTheFlyout()
    {
        ScenarioEditorWindow window = await OpenAsync();
        try
        {
            Button chip = window.FindControl<Button>("YaatOnlyChip")!;
            Assert.True(chip.IsEffectivelyVisible);
            Point at = Centre(window, chip);
            await ShowHoverTooltipAsync(window, chip, at);
            Assert.True(ToolTip.GetIsOpen(chip));
            ToolTip tooltip = window.GetVisualDescendants().OfType<ToolTip>().Single();
            HitTest.RenderUntilHit(window, Centre(window, tooltip), tooltip);
            HitTest.RenderUntilHit(window, at, chip);
            window.MouseDown(at, MouseButton.Left);
            window.MouseUp(at, MouseButton.Left);
            MainWindowHost.Pump();
            Assert.True(chip.Flyout!.IsOpen, "the YAAT-only list flyout did not open after the press");
        }
        finally
        {
            CloseNow(window);
        }
    }

    [AvaloniaFact]
    public async Task ChecksBadge_AClickWhileItsHoverTooltipIsOpen_OpensTheFlyout()
    {
        ScenarioEditorWindow window = await OpenAsync();
        try
        {
            Button badge = window.FindControl<Button>("ChecksBadge")!;
            Assert.True(badge.IsEffectivelyVisible);
            Point at = Centre(window, badge);
            await ShowHoverTooltipAsync(window, badge, at);
            Assert.True(ToolTip.GetIsOpen(badge));
            ToolTip tooltip = window.GetVisualDescendants().OfType<ToolTip>().Single();
            HitTest.RenderUntilHit(window, Centre(window, tooltip), tooltip);
            HitTest.RenderUntilHit(window, at, badge);
            window.MouseDown(at, MouseButton.Left);
            window.MouseUp(at, MouseButton.Left);
            MainWindowHost.Pump();
            Assert.True(badge.Flyout!.IsOpen, "the checks list flyout did not open after the press");
        }
        finally
        {
            CloseNow(window);
        }
    }

    // The label's own row holds a YAAT-only badge.
    private static void AssertBadgeBeside(TextBlock label)
    {
        Panel line = Assert.IsType<Panel>(label.Parent, exactMatch: false);
        AssertBadge(line.Children.OfType<ContentControl>().Single(c => c.Classes.Contains("yaat-only")));
    }

    private static void AssertBadge(ContentControl badge)
    {
        Assert.True(badge.IsEffectivelyVisible);
        Assert.Contains(badge.GetVisualDescendants().OfType<TextBlock>(), t => t.Text == "YAAT-only");
        Assert.Equal(BadgeTip, ToolTip.GetTip(badge));
    }

    // Opens the list and clicks the link of the first row that matches, once the list has realized that row's link.
    private static async Task ClickLinkAsync(ScenarioEditorWindow window, Func<ScenarioYaatOnlyRow, bool> match)
    {
        ItemsControl list = OpenChip(window);
        Button chip = window.FindControl<Button>("YaatOnlyChip")!;
        int index = window.Editor.YaatOnly!.Rows.ToList().FindIndex(r => match(r));
        Assert.True(index >= 0, "No row matches.");
        Button link = await PumpUntilAsync(
            () => list.ContainerFromIndex(index)?.GetVisualDescendants().OfType<Button>().FirstOrDefault(b => b.Name == "YaatOnlyLink"),
            () =>
            {
                string flyout = $"flyout open {chip.Flyout!.IsOpen}";
                string attached = $"list attached {list.IsAttachedToVisualTree()}";
                string container = $"container {list.ContainerFromIndex(index) is not null}";
                return $"the YAAT-only list to realize row {index}'s link ({flyout}, {attached}, " + $"items {list.ItemCount}, {container})";
            }
        );
        link.Command!.Execute(link.CommandParameter);
        MainWindowHost.Pump();
        MainWindowHost.Pump();
    }

    // Pumps the UI until the observation yields a value, sleeping between looks so other work runs. The deadline is a hang
    // guard, minutes long, that a passing run never reaches: it fails as hung, never as slow.
    private static async Task<T> PumpUntilAsync<T>(Func<T?> observe, Func<string> what)
        where T : class
    {
        DateTime guard = DateTime.UtcNow + TimeSpan.FromMinutes(5);
        while (true)
        {
            MainWindowHost.Pump();
            if (observe() is { } seen)
            {
                return seen;
            }

            if (DateTime.UtcNow > guard)
            {
                throw new TimeoutException($"Hung waiting for {what()}.");
            }

            await Task.Delay(20, TestContext.Current.CancellationToken);
        }
    }

    // Moves the pointer onto the control and waits (under the class's hang guard) for its hover tooltip to open, as a
    // pointer resting there makes it.
    private static async Task ShowHoverTooltipAsync(ScenarioEditorWindow window, Control control, Point at)
    {
        window.MouseMove(at);
        await PumpUntilAsync(
            () => ToolTip.GetIsOpen(control) ? control : null,
            () => $"the hover tooltip of {control.Name} to open (a pointer rests at {at})"
        );
    }

    // The control's centre in the window's coordinates, where a pointer on it lands.
    private static Point Centre(Window window, Control control) =>
        control.TranslatePoint(new Point(control.Bounds.Width / 2, control.Bounds.Height / 2), window)!.Value;

    // A click on the chip, as the mouse makes it; the list in its flyout.
    private static ItemsControl OpenChip(ScenarioEditorWindow window)
    {
        Button chip = window.FindControl<Button>("YaatOnlyChip")!;
        Point at = Centre(window, chip);
        HitTest.RenderUntilHit(window, at, chip);
        window.MouseDown(at, MouseButton.Left);
        window.MouseUp(at, MouseButton.Left);
        MainWindowHost.Pump();
        return ((Control)((Flyout)chip.Flyout!).Content!).GetLogicalDescendants().OfType<ItemsControl>().Single(c => c.Name == "YaatOnlyList");
    }

    private static TextBlock ChipHeader(Button chip) =>
        ((Control)((Flyout)chip.Flyout!).Content!).GetLogicalDescendants().OfType<TextBlock>().Single(t => t.Name == "YaatOnlyHeader");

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
        await HangGuard.AwaitOrHangAsync(window.BrowserReady, "the Scenario Editor's browser load");
        ScenarioBrowserViewModel browser = window.Browser;
        browser.SelectedTab = ScenarioBrowserTab.Local;
        browser.SelectedLocalRow = browser.LocalRows.Single(r => r.Id == CopyId);
        await browser.OpenCommand.ExecuteAsync(null);
        await HangGuard.AwaitOrHangAsync(window.Editor.OpenTask, "the scenario open");
        await HangGuard.AwaitOrHangAsync(window.Editor.General!.PickersLoaded, "the pickers load");
        MainWindowHost.Pump();
        Task run;
        do
        {
            run = window.Editor.Validation!.Recomputed;
            await HangGuard.AwaitOrHangAsync(run, "the scenario's validation pass");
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
