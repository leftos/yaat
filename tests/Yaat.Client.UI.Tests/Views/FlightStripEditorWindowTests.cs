using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using Xunit;
using Yaat.Client.Services;
using Yaat.Client.UI.Tests.Fakes;
using Yaat.Client.UI.Tests.Helpers;
using Yaat.Client.ViewModels;
using Yaat.Client.ViewModels.Authoring;
using Yaat.Client.Views;
using Yaat.Client.Views.Authoring;
using Yaat.Client.Views.VStrips;
using Yaat.Sim;
using Yaat.Sim.Authoring;
using Yaat.Sim.Data;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Data.Vnas;
using Yaat.Sim.Scenarios;
using Yaat.Sim.Testing;

namespace Yaat.Client.UI.Tests.Views;

/// <summary>
/// The Flight Strip Editor window from the Aircraft tab's button, over the committed Oakland scenario and ZOA
/// configuration: the button needs a selection, one window opens and a second click brings it forward, it closes with
/// the copy and the editor, Enter and Tab in a box commit and Escape cancels, the strip control in editor mode commits a
/// half-strip's line cells but never its callsign cell or a separator label, and the Half-strip tab writes an HSC, an HSA
/// and an HSS as its cells and buttons are used.
/// </summary>
public sealed class FlightStripEditorWindowTests
{
    private const string Zoa = "ZOA";
    private const string CopyId = "01HE9T5V1R7MZQ3KJ8W2NXD4GB";
    private const string OakId = "01HHWYG5C2DCFR09A7S5A0Q0KP";
    private const string Target = "SWA1822";

    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(30);

    public FlightStripEditorWindowTests() => TestVnasData.EnsureAircraftDataInitialized();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [AvaloniaFact]
    public async Task Button_IsEnabledOnlyWithASelection()
    {
        LocalScenarioStore store = OakStore(s => s);
        store.CreateLocalScenario(Zoa, $$"""{"id":"{{CopyId}}","name":"Empty","artccId":"ZOA"}""", CopyId);
        ScenarioEditorWindow window = NewEditorWindow(store, new QuietPrompts());
        try
        {
            await ShowAsync(window);
            await OpenAsync(window, CopyId);
            // The Aircraft tab shown, as the button is only there, so its bindings are live.
            window.FindControl<TabControl>("EditorTabs")!.SelectedItem = window.FindControl<TabItem>("AircraftTab");
            MainWindowHost.Pump();
            Button button = EditorButton(window);
            Assert.Equal("Flight Strip Editor\u2026", button.Content);
            Assert.Null(window.Editor.Aircraft!.Selected);
            Assert.False(button.IsEnabled);

            await OpenAsync(window, OakId);
            Select(window, Target);

            Assert.True(button.IsEnabled);
        }
        finally
        {
            CloseNow(window);
        }
    }

    [AvaloniaFact]
    public async Task OpensOnce_SecondClickActivatesTheSameWindow()
    {
        ScenarioEditorWindow window = NewEditorWindow(OakStore(s => s), new QuietPrompts());
        try
        {
            await ShowAsync(window);
            await OpenOakAsync(window);
            Select(window, Target);

            Click(EditorButton(window));
            FlightStripEditorWindow strips = Assert.Single(EditorsOf(window));
            Assert.True(strips.IsVisible);
            Assert.Equal($"Flight Strip Editor: {Target}", strips.Title);

            Click(EditorButton(window));

            Assert.Same(strips, Assert.Single(EditorsOf(window)));
        }
        finally
        {
            CloseEditors(window);
            CloseNow(window);
        }
    }

    [AvaloniaFact]
    public async Task ClosesWithTheCopy_AndDisposesItsViewModel()
    {
        LocalScenarioStore store = OakStore(s => s);
        store.CreateLocalScenario(Zoa, $$"""{"id":"{{CopyId}}","name":"SMF_APP - Sacramento Arrivals","artccId":"ZOA"}""", CopyId);
        ScenarioEditorWindow window = NewEditorWindow(store, new QuietPrompts());
        try
        {
            await ShowAsync(window);
            await OpenOakAsync(window);
            Select(window, Target);
            Click(EditorButton(window));
            FlightStripEditorViewModel viewModel = Assert.IsType<FlightStripEditorViewModel>(Assert.Single(EditorsOf(window)).DataContext);

            ScenarioBrowserViewModel browser = window.Browser;
            browser.SelectedLocalRow = browser.LocalRows.Single(row => row.Id == CopyId);
            await browser.OpenCommand.ExecuteAsync(null);
            await window.Editor.OpenTask.WaitAsync(Limit, Ct);
            MainWindowHost.Pump();

            Assert.Empty(EditorsOf(window));
            Assert.True(viewModel.IsDisposed);
        }
        finally
        {
            CloseEditors(window);
            CloseNow(window);
        }
    }

    [AvaloniaFact]
    public async Task ClosingTheEditor_ClosesTheStripEditor()
    {
        ScenarioEditorWindow window = NewEditorWindow(OakStore(s => s), new QuietPrompts());
        await ShowAsync(window);
        await OpenOakAsync(window);
        Select(window, Target);
        Click(EditorButton(window));
        FlightStripEditorWindow strips = Assert.Single(EditorsOf(window));

        CloseNow(window);
        MainWindowHost.Pump();

        Assert.DoesNotContain(strips, OpenWindows.All);
    }

    [AvaloniaFact]
    public async Task EnterAndTab_CommitABox_AndEscapeCancels()
    {
        ScenarioEditorWindow window = NewEditorWindow(OakStore(s => s), new QuietPrompts());
        try
        {
            await ShowAsync(window);
            await OpenOakAsync(window);
            Select(window, Target);
            Click(EditorButton(window));
            FlightStripEditorWindow strips = Assert.Single(EditorsOf(window));
            FlightStripEditorViewModel viewModel = Assert.IsType<FlightStripEditorViewModel>(strips.DataContext);

            Type(strips, "1", "RW30", Key.Enter);
            Assert.Equal("RW30", viewModel.Strip.Annotation10);

            Type(strips, "2", "H", Key.Tab);
            Assert.Equal("H", viewModel.Strip.Annotation11);

            Type(strips, "3", "X", Key.Escape);
            Assert.Equal("", viewModel.Strip.Annotation12);
            Assert.Equal("", Box(strips, "3").Text);

            List<PresetCommand> presets = window.Editor.Session!.Document.Scenario.Aircraft.Single(a => a.AircraftId == Target).PresetCommands;
            Assert.Contains(presets, p => p.Command == "AN 10 RW30");
            Assert.Contains(presets, p => p.Command == "AN 11 H");
            Assert.DoesNotContain(presets, p => p.Command.StartsWith("AN 12", StringComparison.Ordinal));
        }
        finally
        {
            CloseEditors(window);
            CloseNow(window);
        }
    }

    [AvaloniaFact]
    public async Task TextTheWriteWouldDrop_PutsTheBoxBack()
    {
        ScenarioEditorWindow window = NewEditorWindow(OakStore(s => s), new QuietPrompts());
        try
        {
            await ShowAsync(window);
            await OpenOakAsync(window);
            Select(window, Target);
            Click(EditorButton(window));
            FlightStripEditorWindow strips = Assert.Single(EditorsOf(window));

            Type(strips, "1", "RW30", Key.Enter);
            Type(strips, "1", "RW30,", Key.Enter);

            Assert.Equal("RW30", Box(strips, "1").Text);
        }
        finally
        {
            CloseEditors(window);
            CloseNow(window);
        }
    }

    [AvaloniaFact]
    public void InEditorMode_HalfStripLinesCommit_WhileTheCallsignCellAndSeparatorsDoNot()
    {
        var host = new RecordingHost();
        var half = new StripItemViewModel(new StripItemDto("HSTRIP_1", null, false, StripItemType.HalfStripLeft, false, ["A", "", "", "", "", ""]));
        var separator = new StripItemViewModel(new StripItemDto("SEP_1", null, false, StripItemType.HandwrittenSeparator, false, ["L"]));
        var full = new StripItemViewModel(new StripItemDto("STRIP_X", "X", false, StripItemType.DepartureStrip, false, new string[21]));
        var halfControl = new FlightStripControl { DataContext = half, IsAuthoring = true };
        var separatorControl = new FlightStripControl { DataContext = separator, IsAuthoring = true };
        var fullControl = new FlightStripControl { DataContext = full, IsAuthoring = true };
        host.Content = new StackPanel { Children = { halfControl, separatorControl, fullControl } };
        host.Show();
        try
        {
            MainWindowHost.Pump();
            TextBox callsign = Field(halfControl, "h0");
            Assert.True(callsign.IsReadOnly);
            Assert.Equal(FlightStripControl.HalfCallsignTip, ToolTip.GetTip(callsign));
            callsign.Text = "Z";
            callsign.RaiseEvent(new RoutedEventArgs(InputElement.LostFocusEvent));

            TextBox cell = Field(halfControl, "h1");
            Assert.False(cell.IsReadOnly);
            Assert.Contains("editable", cell.Classes);
            cell.Text = "B";
            cell.RaiseEvent(new RoutedEventArgs(InputElement.LostFocusEvent));

            TextBox label = Field(separatorControl, "sep");
            Assert.True(label.IsReadOnly);
            label.Text = "NEW";
            label.RaiseEvent(new RoutedEventArgs(InputElement.LostFocusEvent));

            TextBox box = Field(fullControl, "1");
            box.Text = "RW30";
            box.RaiseEvent(new RoutedEventArgs(InputElement.LostFocusEvent));

            string[] committed = Assert.Single(host.HalfStripCells);
            Assert.Equal(["A", "B", "", "", "", ""], committed);
            Assert.Equal(0, host.SeparatorCommits);
            Assert.Equal([("1", "RW30")], host.Annotations);

            fullControl.IsAuthoring = false;
            halfControl.IsAuthoring = false;
            Assert.False(Field(halfControl, "h0").IsReadOnly);
            Assert.Null(ToolTip.GetTip(Field(halfControl, "h0")));
            Assert.Null(ToolTip.GetTip(Field(fullControl, "1")));
        }
        finally
        {
            host.Close();
        }
    }

    [AvaloniaFact]
    public async Task OnTheHalfStripTab_ADraftLineAndCreate_WriteAnHsc_AndTheButtonsFollowTheHalfStrip()
    {
        ScenarioEditorWindow window = NewEditorWindow(OakStore(s => s), new QuietPrompts());
        try
        {
            await ShowAsync(window);
            await OpenOakAsync(window);
            Select(window, Target);
            Click(EditorButton(window));
            FlightStripEditorWindow strips = Assert.Single(EditorsOf(window));
            FlightStripEditorViewModel viewModel = Assert.IsType<FlightStripEditorViewModel>(strips.DataContext);
            TabControl tabs = strips.FindControl<TabControl>("StripTabs")!;
            Assert.Equal(0, tabs.SelectedIndex);

            tabs.SelectedIndex = 1;
            MainWindowHost.Pump();
            FlightStripControl half = strips.FindControl<FlightStripControl>("HalfStripControl")!;
            Border panel = strips.FindControl<Border>("HalfPanel")!;
            Assert.Equal(1, viewModel.SelectedTabIndex);
            Assert.Equal(0.55, panel.Opacity, 2);
            Assert.True(strips.FindControl<Button>("CreateHalfButton")!.IsEffectivelyVisible);
            Assert.False(strips.FindControl<Button>("SlideHalfButton")!.IsEffectivelyVisible);
            Assert.Equal(FlightStripEditorViewModel.NoHalfStripText, strips.FindControl<TextBlock>("HalfStatusText")!.Text);

            TypeIn(Field(half, "h1"), "RWY 30", Key.Enter);
            Assert.Equal("RWY 30", viewModel.HalfStrip.HalfCell1);
            viewModel.SelectedHalfBay = viewModel.MoveOptions.Single(o => o.BayName == "Local 1");
            Press(strips.FindControl<Button>("CreateHalfButton")!);

            List<PresetCommand> presets = window.Editor.Session!.Document.Scenario.Aircraft.Single(a => a.AircraftId == Target).PresetCommands;
            Assert.Contains(presets, p => p.Command == "HSC OAK/Local 1/1 RWY 30");
            Assert.Equal(1.0, panel.Opacity, 2);
            Assert.False(strips.FindControl<Button>("CreateHalfButton")!.IsEffectivelyVisible);
            Assert.True(strips.FindControl<Button>("SlideHalfButton")!.IsEffectivelyVisible);
            Assert.False(strips.FindControl<TabItem>("FullStripTab")!.IsEnabled);
            Assert.True(Field(half, "h0").IsReadOnly);
            Assert.Equal(Target, Field(half, "h0").Text);

            Assert.True(viewModel.CommitViewTime("1:00"));
            TypeIn(Field(half, "h2"), "IFR", Key.Tab);
            presets = window.Editor.Session!.Document.Scenario.Aircraft.Single(a => a.AircraftId == Target).PresetCommands;
            Assert.Contains(presets, p => (p.Command == "HSA RWY 30\\IFR") && (p.TimeOffset == 60));

            Press(strips.FindControl<Button>("SlideHalfButton")!);

            Assert.True(viewModel.HalfStrip.IsHalfStripRight);
            Assert.Equal("In OAK / Local 1, rack 1 \u00b7 slid right", strips.FindControl<TextBlock>("HalfStatusText")!.Text);
        }
        finally
        {
            CloseEditors(window);
            CloseNow(window);
        }
    }

    [AvaloniaFact]
    public void UnderVStripsView_ABoxAHalfStripCellAndASeparatorSendAnHsaAndSepe()
    {
        (VStripsViewModel vm, List<(string Callsign, string Command)> captured) = VStripsViewInteractionTests.MakeVm();
        VStripsViewInteractionTests.SeedBays(vm, VStripsViewInteractionTests.SimpleConfig());
        (Window window, VStripsView view) = VStripsViewInteractionTests.BootView(vm);
        try
        {
            vm.ReconcileItems([
                new StripItemDto("STRIP_UAL1", "UAL1", false, StripItemType.DepartureStrip, false, new string[21]),
                new StripItemDto("HSTRIP_1", null, false, StripItemType.HalfStripLeft, false, ["A", "", "", "", "", ""]),
                new StripItemDto("SEP_1", null, false, StripItemType.HandwrittenSeparator, false, ["L"]),
            ]);
            vm.ReconcileFullState(
                new FlightStripsStateDto(
                    PrinterItems: [],
                    BayItems:
                    [
                        new StripBayContentsDto(
                            "bay-gnd",
                            [
                                ["STRIP_UAL1", "HSTRIP_1", "SEP_1"],
                                [],
                            ]
                        ),
                    ],
                    NewItemInPrinter: false,
                    NewItemInArrivalPrinter: false,
                    NewItemInBayId: null,
                    ItemMovedOrCreatedBySessionId: null,
                    AutoSortedRacks: []
                )
            );
            VStripsViewInteractionTests.RealizeContainers(view);

            Commit(StripField(view, "STRIP_UAL1", "1"), "RW30");
            Commit(StripField(view, "HSTRIP_1", "h1"), "B");
            Commit(StripField(view, "SEP_1", "sep"), "NEW");

            Assert.Contains(("", "AN STRIP_UAL1 1 RW30"), captured);
            Assert.Contains(("", @"HSA HSTRIP_1 A\B\\\\"), captured);
            Assert.Contains(("", "SEPE SEP_1 NEW"), captured);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task WhenTheStripIsNotInABay_TheBoxesAreReadOnlyWithTheReason()
    {
        ScenarioEditorWindow window = NewEditorWindow(OakStore(s => s), new QuietPrompts());
        try
        {
            await ShowAsync(window);
            await OpenOakAsync(window);
            Select(window, Target);
            Click(EditorButton(window));
            FlightStripEditorWindow strips = Assert.Single(EditorsOf(window));
            FlightStripEditorViewModel viewModel = Assert.IsType<FlightStripEditorViewModel>(strips.DataContext);
            Assert.False(Box(strips, "1").IsReadOnly);

            viewModel.AddDeleteCommand.Execute(null);
            MainWindowHost.Pump();

            Assert.True(Box(strips, "1").IsReadOnly);
            Assert.Equal(FlightStripEditorViewModel.NotInBayText, ToolTip.GetTip(Box(strips, "1")));
        }
        finally
        {
            CloseEditors(window);
            CloseNow(window);
        }
    }

    private static TextBox Field(FlightStripControl control, string tag) =>
        control.GetVisualDescendants().OfType<TextBox>().First(t => (t.Tag as string) == tag);

    private static TextBox StripField(VStripsView view, string stripId, string tag) =>
        Field(view.GetVisualDescendants().OfType<FlightStripControl>().Single(c => (c.DataContext as StripItemViewModel)?.Id == stripId), tag);

    private static void Commit(TextBox box, string text)
    {
        box.Text = text;
        box.RaiseEvent(new RoutedEventArgs(InputElement.LostFocusEvent));
        MainWindowHost.Pump();
    }

    private static void Type(FlightStripEditorWindow strips, string tag, string text, Key key) => TypeIn(Box(strips, tag), text, key);

    private static void TypeIn(TextBox box, string text, Key key)
    {
        box.Focus();
        MainWindowHost.Pump();
        box.Text = text;
        box.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = key });
        MainWindowHost.Pump();
    }

    private static TextBox Box(FlightStripEditorWindow strips, string tag) =>
        strips
            .GetVisualDescendants()
            .OfType<FlightStripControl>()
            .Single()
            .GetVisualDescendants()
            .OfType<TextBox>()
            .First(t => (t.Tag as string) == tag);

    [AvaloniaFact]
    public async Task ALockedRow_ReadsItsTimeAsText_HasNoDelete_AndItsLinkShowsThePresetOnTheAircraftTab()
    {
        ScenarioEditorWindow window = NewEditorWindow(OakStore(WithTargetPresets(("P-OTHER", "HSD OTHER1", 60))), new QuietPrompts());
        try
        {
            await ShowAsync(window);
            await OpenOakAsync(window);
            Select(window, Target);
            Click(EditorButton(window));
            FlightStripEditorWindow strips = Assert.Single(EditorsOf(window));
            ItemsControl list = strips.FindControl<ItemsControl>("StepList")!;
            MainWindowHost.Pump();

            TextBlock time = Named<TextBlock>(list, "LockedTimeText");
            Assert.True(time.IsEffectivelyVisible);
            Assert.Equal("1:00", time.Text);
            Assert.DoesNotContain(list.GetVisualDescendants().OfType<TextBox>(), t => t.IsEffectivelyVisible);
            Assert.False(Named<Button>(list, "DeleteStepButton").IsEffectivelyVisible);
            Assert.Equal("Locked \u00b7 Half delete", Named<TextBlock>(list, "StepKindText").Text);
            Assert.Equal("not this strip (OTHER1)", Named<TextBlock>(list, "StepConditionText").Text);
            Assert.Equal("Printed from the flight plan", strips.FindControl<TextBlock>("PrintSourceLine")!.Text);
            TextBlock hint = strips.FindControl<TextBlock>("LockedRowsHint")!;
            Assert.True(hint.IsEffectivelyVisible);
            Assert.Equal("Locked rows come from other presets on this aircraft (edit them in Preset commands).", hint.Text);
            Assert.Equal(
                "Blue boxes are the controller annotation boxes (8A, 8B, 10-18): type and press Enter or Tab, Escape cancels. A '?' shows "
                    + "as a check mark, and commas or semicolons are removed because they split commands. The beacon, CID and times are "
                    + "filled in by YAAT.",
                strips.FindControl<TextBlock>("FullStripHint")!.Text
            );
            Button link = Named<Button>(list, "EditPresetLink");
            Assert.Equal("Edit in Preset Commands", link.Content);
            window.FindControl<TabControl>("EditorTabs")!.SelectedItem = window.FindControl<TabItem>("GeneralTab");
            MainWindowHost.Pump();

            Press(link);

            Assert.True(window.FindControl<TabItem>("AircraftTab")!.IsSelected);
            Assert.Equal("P-OTHER", Assert.Single(window.Editor.Aircraft!.Presets, p => p.IsSelected).Id);
        }
        finally
        {
            CloseEditors(window);
            CloseNow(window);
        }
    }

    [AvaloniaFact]
    public async Task NoFlightPlanAndNoDaPreset_TheFullStripTabDrawsOnlyTheDashedBox()
    {
        ScenarioEditorWindow window = NewEditorWindow(OakStore(WithoutTargetFlightPlan), new QuietPrompts());
        try
        {
            await ShowAsync(window);
            await OpenOakAsync(window);
            Select(window, Target);
            Click(EditorButton(window));
            FlightStripEditorWindow strips = Assert.Single(EditorsOf(window));
            MainWindowHost.Pump();

            Assert.False(strips.FindControl<Border>("StripHost")!.IsEffectivelyVisible);
            TextBlock text = strips.FindControl<TextBlock>("NoStripText")!;
            Assert.True(text.IsEffectivelyVisible);
            Assert.Equal("No flight plan and no DA, FP or VP preset: YAAT prints no strip for this aircraft", text.Text);
            Assert.False(strips.FindControl<TextBlock>("PrintSourceLine")!.IsEffectivelyVisible);
        }
        finally
        {
            CloseEditors(window);
            CloseNow(window);
        }
    }

    [AvaloniaFact]
    public async Task TheLinkToTheLastOfManyPresets_FromTheGeneralTab_ShowsItsRowInTheAircraftTabsView()
    {
        (string Id, string Command, int Time)[] presets =
        [
            .. Enumerable.Range(0, 29).Select(i => ($"P-{i:00}", "FH 270", i * 10)),
            ("P-LAST", "HSD OTHER1", 300),
        ];
        ScenarioEditorWindow window = NewEditorWindow(OakStore(WithTargetPresets(presets)), new QuietPrompts());
        try
        {
            await ShowAsync(window);
            await OpenOakAsync(window);
            Select(window, Target);
            Click(EditorButton(window));
            FlightStripEditorWindow strips = Assert.Single(EditorsOf(window));
            MainWindowHost.Pump();
            Button link = Named<Button>(strips.FindControl<ItemsControl>("StepList")!, "EditPresetLink");
            window.FindControl<TabControl>("EditorTabs")!.SelectedItem = window.FindControl<TabItem>("GeneralTab");
            MainWindowHost.Pump();

            Press(link);
            MainWindowHost.Pump();

            Assert.True(window.FindControl<TabItem>("AircraftTab")!.IsSelected);
            ScenarioPresetRowViewModel row = Assert.Single(window.Editor.Aircraft!.Presets, p => p.IsSelected);
            Assert.Equal("P-LAST", row.Id);
            ScrollViewer scroller = window.AircraftView.FindControl<ScrollViewer>("DetailPanel")!;
            Control container = window.AircraftView.FindControl<ItemsControl>("PresetList")!.ContainerFromItem(row)!;
            Point top = container.TranslatePoint(default, scroller)!.Value;
            Assert.True(scroller.Extent.Height > scroller.Viewport.Height, "The preset list does not overflow its view.");
            Assert.InRange(top.Y, 0, scroller.Viewport.Height - container.Bounds.Height);
        }
        finally
        {
            CloseEditors(window);
            CloseNow(window);
        }
    }

    // The one control of a name in a list's item templates, whose names are in each item's own scope.
    private static T Named<T>(Control list, string name)
        where T : Control => list.GetVisualDescendants().OfType<T>().Single(c => c.Name == name);

    // The committed scenario with the target aircraft's presets replaced by these.
    private static Func<string, string> WithTargetPresets(params (string Id, string Command, int Time)[] presets) =>
        json =>
        {
            JsonNode root = JsonNode.Parse(json)!;
            JsonObject target = TargetOf(root);
            target["presetCommands"] = new JsonArray([
                .. presets.Select(p =>
                    (JsonNode)
                        new JsonObject
                        {
                            ["id"] = p.Id,
                            ["command"] = p.Command,
                            ["timeOffset"] = p.Time,
                        }
                ),
            ]);
            return root.ToJsonString();
        };

    // The committed scenario with the target aircraft's flight plan removed.
    private static string WithoutTargetFlightPlan(string json)
    {
        JsonNode root = JsonNode.Parse(json)!;
        JsonObject target = TargetOf(root);
        target.Remove("flightplan");
        return root.ToJsonString();
    }

    private static JsonObject TargetOf(JsonNode root) => root["aircraft"]!.AsArray().Single(a => (string?)a?["aircraftId"] == Target)!.AsObject();

    private static Button EditorButton(ScenarioEditorWindow window) => window.AircraftView.FindControl<Button>("FlightStripEditorButton")!;

    private static void Select(ScenarioEditorWindow window, string callsign)
    {
        ScenarioAircraftViewModel aircraft = window.Editor.Aircraft!;
        aircraft.Selected = aircraft.Rows.Single(r => r.Callsign == callsign);
        MainWindowHost.Pump();
    }

    private static void Click(Button button)
    {
        Assert.True(button.IsEffectivelyEnabled);
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        MainWindowHost.Pump();
    }

    // A command button pressed as a click would: shown and enabled, its command run.
    private static void Press(Button button)
    {
        Assert.True(button.IsEffectivelyVisible && button.IsEffectivelyEnabled);
        button.Command!.Execute(button.CommandParameter);
        MainWindowHost.Pump();
    }

    private static FlightStripEditorWindow[] EditorsOf(ScenarioEditorWindow window) =>
        [.. OpenWindows.All.OfType<FlightStripEditorWindow>().Where(w => ReferenceEquals(w.Owner, window))];

    private static void CloseEditors(ScenarioEditorWindow window)
    {
        foreach (FlightStripEditorWindow strips in EditorsOf(window))
        {
            strips.Close();
        }

        MainWindowHost.Pump();
    }

    // A window hosting strip controls, recording what they commit to it.
    private sealed class RecordingHost : Window, IFlightStripHost
    {
        public List<(string Box, string? Text)> Annotations { get; } = [];

        public List<string[]> HalfStripCells { get; } = [];

        public int SeparatorCommits { get; private set; }

        public void CommitAnnotation(StripItemViewModel strip, string box, string? text) => Annotations.Add((box, text));

        public void CommitHalfStripCells(StripItemViewModel strip, IReadOnlyList<string> cells) => HalfStripCells.Add([.. cells]);

        public void CommitSeparatorLabel(StripItemViewModel strip, string label) => SeparatorCommits++;
    }

    private static async Task ShowAsync(ScenarioEditorWindow window)
    {
        window.Show();
        MainWindowHost.Pump();
        await window.BrowserReady.WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);
        MainWindowHost.Pump();
    }

    private static Task OpenOakAsync(ScenarioEditorWindow window) => OpenAsync(window, OakId);

    private static async Task OpenAsync(ScenarioEditorWindow window, string id)
    {
        ScenarioBrowserViewModel browser = window.Browser;
        browser.SelectedTab = ScenarioBrowserTab.Local;
        browser.SelectedLocalRow = browser.LocalRows.Single(row => row.Id == id);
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

    private static LocalScenarioStore OakStore(Func<string, string> change)
    {
        var store = new LocalScenarioStore(YaatPaths.Combine("scenario-editor-tests", Guid.NewGuid().ToString("N")));
        string json = File.ReadAllText(SimTestData("issue153-s2-oak-5-2-scenario.json"));
        store.CreateLocalScenario(Zoa, change(json), OakId);
        return store;
    }

    private static ScenarioEditorWindow NewEditorWindow(LocalScenarioStore store, IScenarioBrowserPrompts prompts)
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
        );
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
