using System.Net;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.LogicalTree;
using Avalonia.Media;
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
/// The Scenario Editor's layout at its default 1100x700: the status bar keeps the YAAT-only chip and the Checks badge in the
/// window whatever the status text, a generator row's YAAT-only badge sits after its two-state Enabled box and wraps when
/// the row is narrow, and Active runways shows a named box for the airports a session needs, the rest under a collapsed
/// "Other airports" group. Real navdata; the ARTCC config is never reachable.
/// </summary>
public class ScenarioEditorLayoutTests
{
    private const string Zoa = "ZOA";
    private const string CopyId = "01HE9T5V1R7MZQ3KJ8W2NXD4GC";

    private static readonly string[] Others = ["SFO", "SJC", "HWD", "LVK", "CCR"];

    private static readonly string Scenario =
        "{\"id\": \""
        + CopyId
        + "\", \"name\": \"Lima\", \"artccId\": \"ZOA\", \"primaryAirportId\": \"OAK\", \"aircraft\": ["
        + "{\"id\": \"01KAAL1\", \"aircraftId\": \"AAL1\", \"aircraftType\": \"B738\", \"airportId\": \"OAK\", "
        + "\"startingConditions\": {\"type\": \"Parking\"}, \"presetCommands\": [], \"yaatTaxiSeconds\": 300}, "
        + string.Join(", ", Others.Select(Parked))
        + "], \"aircraftGenerators\": [{\"id\": \"01KG1\", \"runway\": \"30\", \"intervalTime\": 180}], "
        + "\"vfrArrivalGenerators\": [], \"overflightGenerators\": []}";

    [AvaloniaFact]
    public async Task StatusBar_LongMessages_TrimWithATooltip_AndTheChipAndChecksKeepTheirPlaces()
    {
        ScenarioEditorWindow window = await OpenAsync();
        try
        {
            window.Browser.StatusText = "";
            MainWindowHost.Pump();
            Control chip = window.FindControl<Control>("YaatOnlyChip")!;
            Control checks = window.FindControl<Control>("ChecksBadge")!;
            Rect chipAt = BoundsIn(chip, window);
            Rect checksAt = BoundsIn(checks, window);

            string status = "Exported Lima to " + new string('x', 283);
            string save = "Nothing was saved: the file changed on disk since it was opened (" + new string('y', 200) + ").";
            window.Browser.StatusText = status;
            window.Editor.SaveMessage = save;
            MainWindowHost.Pump();

            Assert.Equal(1100, window.ClientSize.Width);
            Assert.Equal(300, status.Length);
            foreach ((string name, string text) in new[] { ("StatusText", status), ("SaveMessageText", save) })
            {
                TextBlock block = window.FindControl<TextBlock>(name)!;
                Assert.Equal(TextTrimming.CharacterEllipsis, block.TextTrimming);
                Assert.Equal(text, ToolTip.GetTip(block));
            }

            foreach (Control control in new[] { chip, checks })
            {
                Assert.True(control.IsEffectivelyVisible, control.Name);
                Rect at = BoundsIn(control, window);
                Assert.True((at.X >= 0) && (at.Right <= window.ClientSize.Width), $"{control.Name} at {at}");
            }

            TextBlock saveText = window.FindControl<TextBlock>("SaveMessageText")!;
            var verdict = new TextBlock
            {
                Text = "Nothing was saved:",
                FontSize = saveText.FontSize,
                FontFamily = saveText.FontFamily,
            };
            verdict.Measure(Size.Infinity);
            Assert.True(saveText.Bounds.Width >= verdict.DesiredSize.Width, $"the save message is {saveText.Bounds.Width} wide");

            Assert.Equal(chipAt, BoundsIn(chip, window));
            Assert.Equal(checksAt, BoundsIn(checks, window));
        }
        finally
        {
            CloseNow(window);
        }
    }

    [AvaloniaFact]
    public async Task GeneratorBadge_SitsRightAfterTheEnabledBox_OnItsLine_At1100And1500()
    {
        ScenarioEditorWindow window = await OpenAsync();
        try
        {
            ShowGeneratorsOnly(window);
            foreach (double width in new[] { 1100.0, 1500.0 })
            {
                window.Width = width;
                MainWindowHost.Pump();
                (Control row, WrapPanel line, CheckBox box, ContentControl badge) = ArrivalRow(window);
                Rect boxAt = BoundsIn(box, line);
                Rect badgeAt = BoundsIn(badge, line);
                Assert.True(badgeAt.X >= boxAt.Right, $"at {width} the badge follows the box: badge {badgeAt}, box {boxAt}");
                Assert.Equal(boxAt.Center.Y, badgeAt.Center.Y, 0.5);
                Rect inRow = BoundsIn(badge, row);
                Assert.True((inRow.X >= 0) && (inRow.Right <= row.Bounds.Width), $"at {width} the badge is outside its row: {inRow}");
                Assert.True(badge.Bounds.Width + badge.Margin.Left + badge.Margin.Right >= badge.DesiredSize.Width - 0.5, "the badge is clipped");
            }
        }
        finally
        {
            CloseNow(window);
        }
    }

    [AvaloniaFact]
    public async Task GeneratorEnabledBox_AnExplicitTrue_ShowsCheckedWithTheOlderSettingTip_AndCountsAsYaatOnly()
    {
        ScenarioEditorWindow window = await OpenAsync(
            Scenario.Replace("\"intervalTime\": 180}", "\"intervalTime\": 180, \"enabled\": true}", StringComparison.Ordinal)
        );
        try
        {
            ShowGeneratorsOnly(window);
            CheckBox box = ArrivalRow(window).Box;
            Assert.True(box.IsChecked);
            Assert.Equal("On from the start, ignoring its start and stop times (an older setting). Untick to turn it off.", ToolTip.GetTip(box));
            Assert.Contains(window.Editor.YaatOnly!.Rows, r => r.Setting == "Arrival generator Enabled");
        }
        finally
        {
            CloseNow(window);
        }
    }

    [AvaloniaFact]
    public async Task OtherAirportsBox_ACommitKeepsItInPlace_TabMovesOn_AndTheChipLinkReopensTheGroup()
    {
        ScenarioEditorWindow window = await OpenAsync();
        try
        {
            ScenarioGeneralView general = window.FindControl<ScenarioGeneralView>("GeneralView")!;
            general.FindControl<Expander>("SettingsSection")!.IsExpanded = true;
            Expander other = general.FindControl<Expander>("OtherAirportsSection")!;
            other.IsExpanded = true;
            MainWindowHost.Pump();
            ItemsControl list = general.FindControl<ItemsControl>("OtherActiveRunwaysList")!;
            int index = window.Editor.General!.OtherActiveRunwayRows.ToList().FindIndex(r => r.Airport == "SFO");
            Assert.InRange(index, 0, window.Editor.General.OtherActiveRunwayRows.Count - 2);
            TextBox sfo = BoxAt(list, index);

            sfo.Focus();
            MainWindowHost.Pump();
            window.KeyTextInput("28R");
            window.KeyPressQwerty(PhysicalKey.Tab, RawInputModifiers.None);
            MainWindowHost.Pump();

            Assert.Equal(["28R"], window.Editor.Session!.SidecarOnly.ActiveRunwayTokens["SFO"]);
            Assert.Same(sfo, BoxAt(list, index));
            Assert.Same(BoxAt(list, index + 1), window.FocusManager!.GetFocusedElement());

            other.IsExpanded = false;
            MainWindowHost.Pump();
            await OpenChipLinkAsync(window, r => (r.Setting == "Active runways") && (r.Detail == "SFO"));

            Assert.True(other.IsExpanded);
            Assert.Same(BoxAt(list, index), window.FocusManager!.GetFocusedElement());
        }
        finally
        {
            CloseNow(window);
        }
    }

    [AvaloniaFact]
    public async Task GeneratorEnabledBox_UnsetReadsOn_OneClickTurnsItOff_TheNextRemovesTheEntry()
    {
        ScenarioEditorWindow window = await OpenAsync();
        try
        {
            ShowGeneratorsOnly(window);
            CheckBox box = ArrivalRow(window).Box;
            Assert.False(box.IsThreeState);
            Assert.True(box.IsChecked);
            int count = window.Editor.YaatOnly!.Rows.Count;

            Click(window, box);
            Assert.False(ArrivalRow(window).Box.IsChecked);
            Assert.False(window.Editor.Session!.Document.Scenario.AircraftGenerators[0].Enabled);
            Assert.Equal(count + 1, window.Editor.YaatOnly!.Rows.Count);

            Click(window, ArrivalRow(window).Box);
            Assert.True(ArrivalRow(window).Box.IsChecked);
            Assert.Null(window.Editor.Session!.Document.Scenario.AircraftGenerators[0].Enabled);
            Assert.Equal(count, window.Editor.YaatOnly!.Rows.Count);
        }
        finally
        {
            CloseNow(window);
        }
    }

    [AvaloniaFact]
    public async Task ActiveRunways_ThePrimaryGetsABox_TheRestSitUnderACollapsedOtherAirports_EachBoxNamed()
    {
        ScenarioEditorWindow window = await OpenAsync();
        try
        {
            ScenarioGeneralView general = window.FindControl<ScenarioGeneralView>("GeneralView")!;
            general.FindControl<Expander>("SettingsSection")!.IsExpanded = true;
            MainWindowHost.Pump();

            Assert.Equal(["OAK active runways"], RunwayBoxNames(general.FindControl<ItemsControl>("ActiveRunwaysList")!));
            Expander other = general.FindControl<Expander>("OtherAirportsSection")!;
            Assert.True(other.IsVisible);
            Assert.False(other.IsExpanded);
            Assert.Equal($"Other airports ({Others.Length})", other.Header);

            other.IsExpanded = true;
            MainWindowHost.Pump();
            Assert.Equal(
                [.. Others.Order(StringComparer.Ordinal).Select(a => a + " active runways")],
                RunwayBoxNames(general.FindControl<ItemsControl>("OtherActiveRunwaysList")!).Order(StringComparer.Ordinal)
            );
        }
        finally
        {
            CloseNow(window);
        }
    }

    private static string Parked(string airport) =>
        $"{{\"id\": \"01K{airport}\", \"aircraftId\": \"N{airport}\", \"aircraftType\": \"C172\", \"airportId\": \"{airport}\", "
        + "\"startingConditions\": {\"type\": \"Parking\"}, \"presetCommands\": []}";

    private static Rect BoundsIn(Control control, Visual ancestor) =>
        new(control.TranslatePoint(new Point(0, 0), ancestor)!.Value, control.Bounds.Size);

    private static string[] RunwayBoxNames(ItemsControl list) =>
        [.. list.GetVisualDescendants().OfType<TextBox>().Select(t => AutomationProperties.GetName(t) ?? "")];

    // Collapses Settings, ATC positions and Initialization triggers and opens Generators, as the drive did.
    private static void ShowGeneratorsOnly(ScenarioEditorWindow window)
    {
        ScenarioGeneralView general = window.FindControl<ScenarioGeneralView>("GeneralView")!;
        foreach (string name in new[] { "SettingsSection", "AtcSection", "TriggersSection" })
        {
            general.FindControl<Expander>(name)!.IsExpanded = false;
        }

        general.FindControl<Expander>("GeneratorsSection")!.IsExpanded = true;
        MainWindowHost.Pump();
    }

    private static TextBox BoxAt(ItemsControl list, int index) => list.ContainerFromIndex(index)!.GetVisualDescendants().OfType<TextBox>().First();

    // Opens the YAAT-only chip's list and follows the link of the first row that matches.
    private static async Task OpenChipLinkAsync(ScenarioEditorWindow window, Func<ScenarioYaatOnlyRow, bool> match)
    {
        Button chip = window.FindControl<Button>("YaatOnlyChip")!;
        Click(window, chip);
        ItemsControl list = ((Control)((Flyout)chip.Flyout!).Content!)
            .GetLogicalDescendants()
            .OfType<ItemsControl>()
            .Single(c => c.Name == "YaatOnlyList");
        int index = window.Editor.YaatOnly!.Rows.ToList().FindIndex(r => match(r));
        Assert.True(index >= 0, "No row matches.");
        Button link = await PumpUntilAsync(
            () => list.ContainerFromIndex(index)?.GetVisualDescendants().OfType<Button>().FirstOrDefault(b => b.Name == "YaatOnlyLink"),
            () => $"the YAAT-only list to realize row {index}'s link (flyout open {chip.Flyout!.IsOpen})"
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

    private static (Control Row, WrapPanel Line, CheckBox Box, ContentControl Badge) ArrivalRow(ScenarioEditorWindow window)
    {
        ScenarioGeneralView general = window.FindControl<ScenarioGeneralView>("GeneralView")!;
        Control row = general.FindControl<ItemsControl>("ArrivalGeneratorList")!.ContainerFromIndex(0)!;
        WrapPanel line = row.GetVisualDescendants().OfType<WrapPanel>().Single(w => w.Name == "KindLine");
        CheckBox box = line.GetVisualDescendants().OfType<CheckBox>().Single(c => c.Name == "GeneratorEnabledBox");
        ContentControl badge = line.GetVisualDescendants().OfType<ContentControl>().Single(c => c.Classes.Contains("yaat-only"));
        return (row, line, box, badge);
    }

    // A click on the control's centre, as the mouse makes it.
    private static void Click(ScenarioEditorWindow window, Control control)
    {
        control.BringIntoView();
        MainWindowHost.Pump();
        Point at = control.TranslatePoint(new Point(control.Bounds.Width / 2, control.Bounds.Height / 2), window)!.Value;

        // A hover tooltip opened by the pointer resting here (its delay runs on wall time, so a slow run opens it between any
        // two steps) takes the click; close it first, with no pump between that and the press.
        ToolTip.SetIsOpen(control, false);
        window.MouseDown(at, MouseButton.Left);
        window.MouseUp(at, MouseButton.Left);
        MainWindowHost.Pump();
    }

    private static async Task<ScenarioEditorWindow> OpenAsync(string? scenario = null)
    {
        TestVnasData.EnsureInitialized();
        var store = new LocalScenarioStore(YaatPaths.Combine("scenario-editor-tests", Guid.NewGuid().ToString("N")));
        store.CreateLocalScenario(Zoa, scenario ?? Scenario, CopyId);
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
