using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Media;
using Avalonia.Threading;
using SkiaSharp;
using Xunit;
using Yaat.Client.Automation;
using Yaat.Client.Automation.Protocol;
using Yaat.Client.Automation.Tools;
using Yaat.Client.Models;
using Yaat.Client.Services;
using Yaat.Client.UI.Tests.Fakes;
using Yaat.Client.UI.Tests.Helpers;
using Yaat.Client.UI.Tests.Views;
using Yaat.Client.ViewModels;
using Yaat.Client.Views;
using Yaat.Client.Views.Ground;
using Yaat.Client.Views.Scope;
using Yaat.Client.Views.Scope.Profiles;
using Yaat.Sim;
using Yaat.Sim.Data;

namespace Yaat.Client.UI.Tests.Automation;

/// <summary>
/// <c>locate_aircraft</c> over the automation pipe: the point and data block it reports are the ones the drawn Scope and Ground
/// views hit-test, in the window's client coordinates, and every case with no point or block says why.
/// </summary>
public sealed class LocateAircraftToolTests : AutomationHostFixture
{
    private const string WindowName = "LocateWindow";

    private const string WindowTitle = "Locate Window";

    private static readonly Thickness ViewMargin = new(20, 40, 0, 0);

    private readonly Func<IReadOnlyList<Window>> _previousWindows = AutomationTools.OpenWindows;

    private readonly IDisposable _navScope = NavigationDatabase.ScopedOverride(MenuGoldenFixtures.EnsureNavData());

    public LocateAircraftToolTests() => AutomationTools.OpenWindows = () => Windows;

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        if (disposing)
        {
            AutomationTools.OpenWindows = _previousWindows;
            _navScope.Dispose();
        }
    }

    [AvaloniaFact]
    public async Task LocateAircraft_Scope_ClickAtTargetSelectsTheAircraft()
    {
        (MainViewModel main, ScopeView view, _) = ShowScope();
        AircraftModel ac = AddScopeAircraft(main, view.Canvas, "UAL238", new Point(300, 300));

        await ClickReportedTarget(main, "UAL238", "scope");

        Assert.Same(ac, main.SelectedAircraft);
    }

    [AvaloniaFact]
    public async Task LocateAircraft_Scope_BlockMatchesTheFrameBlockInWindowCoordinates()
    {
        (MainViewModel main, ScopeView view, Window window) = ShowScope();
        AddScopeAircraft(main, view.Canvas, "UAL238", new Point(300, 300));

        JsonElement answer = await Locate(main, "UAL238", "scope");

        Point origin = Origin(view.Canvas, window);
        Assert.NotEqual(default, origin);
        ScopeTrack track = Assert.Single(view.Canvas.CurrentFrame.Tracks);
        AssertBox(track.Block.Bounds, origin, answer.GetProperty("block"));
        AssertPoint(new Point(300, 300) + origin, answer.GetProperty("target"));
        Assert.Equal(WindowTitle, answer.GetProperty("window").GetString());
        Assert.Equal(window.RenderScaling, answer.GetProperty("renderScaling").GetDouble());
        Assert.Equal((int)Math.Round(origin.X), answer.GetProperty("canvas").GetProperty("x").GetInt32());
        Assert.Equal((int)Math.Round(view.Canvas.Bounds.Width), answer.GetProperty("canvas").GetProperty("width").GetInt32());
        Assert.Equal("UAL238", answer.GetProperty("clickSelects").GetString());
        Assert.Equal(JsonValueKind.Null, answer.GetProperty("targetReason").ValueKind);
        Assert.Equal(JsonValueKind.Null, answer.GetProperty("blockReason").ValueKind);
        Assert.False(answer.GetProperty("coasting").GetBoolean());
        Assert.False(answer.GetProperty("stale").GetBoolean());
    }

    [AvaloniaFact]
    public async Task LocateAircraft_Ground_ClickAtTargetSelectsTheAircraft()
    {
        (MainViewModel main, GroundCanvas canvas, _) = ShowGround();
        AircraftModel ac = AddGroundAircraft(main, canvas, "UAL238", new Point(300, 250));

        await ClickReportedTarget(main, "UAL238", "ground");

        Assert.Same(ac, main.SelectedAircraft);
    }

    [AvaloniaFact]
    public async Task LocateAircraft_Ground_BlockFollowsAManualDragOffset()
    {
        (MainViewModel main, GroundCanvas canvas, Window window) = ShowGround();
        AircraftModel ac = AddGroundAircraft(main, canvas, "UAL238", new Point(300, 250));
        JsonElement before = await Locate(main, "UAL238", "ground");

        main.Ground.DataBlockState.SetManualOffset("UAL238", new SKPoint(90, 60));
        MainWindowHost.Pump();
        JsonElement after = await Locate(main, "UAL238", "ground");

        AssertBox(canvas.DataBlockRect(ac), Origin(canvas, window), after.GetProperty("block"));
        Assert.NotEqual(before.GetProperty("block").GetRawText(), after.GetProperty("block").GetRawText());
    }

    [AvaloniaFact]
    public async Task LocateAircraft_AfterPanAndZoom_ReportsTheNewPoint()
    {
        (MainViewModel main, ScopeView view, Window window) = ShowScope();
        AircraftModel ac = AddScopeAircraft(main, view.Canvas, "UAL238", new Point(300, 300));
        JsonElement before = await Locate(main, "UAL238", "scope");

        main.PrimaryScope.CenterLat += 0.05;
        main.PrimaryScope.RangeNm /= 2;
        MainWindowHost.Pump();
        JsonElement after = await Locate(main, "UAL238", "scope");

        (float x, float y) = view.Canvas.Viewport.LatLonToScreen(ac.Position.Lat, ac.Position.Lon);
        AssertPoint(new Point(x, y) + Origin(view.Canvas, window), after.GetProperty("target"));
        Assert.NotEqual(before.GetProperty("target").GetRawText(), after.GetProperty("target").GetRawText());
    }

    [AvaloniaFact]
    public async Task LocateAircraft_OffView_AnswersNullTargetWithOffView()
    {
        (MainViewModel main, ScopeView view, _) = ShowScope();
        AddScopeAircraft(main, view.Canvas, "UAL238", new Point(-400, 300));

        JsonElement answer = await Locate(main, "UAL238", "scope");

        AssertNull(answer, "target", "offView");
        AssertNull(answer, "block", "offView");
        Assert.Equal(JsonValueKind.Null, answer.GetProperty("clickSelects").ValueKind);
    }

    [AvaloniaFact]
    public async Task LocateAircraft_FilteredFromScope_AnswersNotDrawn()
    {
        (MainViewModel main, ScopeView view, _) = ShowScope();
        AircraftModel ac = AddScopeAircraft(main, view.Canvas, "UAL238", new Point(300, 300));
        view.Canvas.ShowTopDown = false;
        ac.IsOnGround = true;
        main.Aircraft.Remove(ac);
        main.Aircraft.Add(ac);
        MainWindowHost.Pump();

        JsonElement answer = await Locate(main, "UAL238", "scope");

        AssertNull(answer, "target", "notDrawn");
        AssertNull(answer, "block", "notDrawn");
    }

    [AvaloniaFact]
    public async Task LocateAircraft_GroundWithNoLayout_AnswersNotDrawn()
    {
        (MainViewModel main, GroundCanvas canvas, _) = ShowGround();
        AddGroundAircraft(main, canvas, "UAL238", new Point(300, 250));
        canvas.Layout = null;
        MainWindowHost.Pump();

        JsonElement answer = await Locate(main, "UAL238", "ground");

        AssertNull(answer, "target", "notDrawn");
        AssertNull(answer, "block", "notDrawn");
    }

    [AvaloniaFact]
    public async Task LocateAircraft_OutsideEramAltitudeLimits_AnswersAltitudeFiltered()
    {
        (MainViewModel main, ScopeView view, _) = ShowScope();
        var sector = new ActivePositionDto("OAK_44_CTR", "Oakland Center", null, "133.200", "ZOA", null, "CTR", "44", null, "44");
        main.SetActivePositionFromServer(new PositionDisplayConfigDto([], [], [], "C44", sector, 3, NoStarsDisplay: true));
        main.PrimaryScope.ProfileKind = ScopeProfileKind.Eram;
        AddScopeAircraft(main, view.Canvas, "UAL238", new Point(300, 300));
        main.PrimaryScope.EramTargetAltitudeLimits = new EramAltitudeLimits(100, 230);
        MainWindowHost.Pump();

        JsonElement answer = await Locate(main, "UAL238", "scope");

        AssertNull(answer, "target", "altitudeFiltered");
    }

    [AvaloniaFact]
    public async Task LocateAircraft_HiddenDataBlock_AnswersTargetAndNullBlock()
    {
        (MainViewModel main, ScopeView view, _) = ShowScope();
        AddScopeAircraft(main, view.Canvas, "UAL238", new Point(300, 300));
        main.PrimaryScope.ToggleDataBlockHidden("UAL238");
        view.Canvas.MarkDirty();
        MainWindowHost.Pump();

        JsonElement answer = await Locate(main, "UAL238", "scope");

        AssertNull(answer, "block", "hidden");
        Assert.Equal(JsonValueKind.Object, answer.GetProperty("target").ValueKind);
    }

    [AvaloniaFact]
    public async Task LocateAircraft_GroundHiddenDataBlock_AnswersTargetAndNullBlock()
    {
        (MainViewModel main, GroundCanvas canvas, _) = ShowGround();
        AddGroundAircraft(main, canvas, "UAL238", new Point(300, 250));
        canvas.ToggleHiddenDataBlock("UAL238");
        MainWindowHost.Pump();

        JsonElement answer = await Locate(main, "UAL238", "ground");

        AssertNull(answer, "block", "hidden");
        Assert.Equal(JsonValueKind.Object, answer.GetProperty("target").ValueKind);
    }

    [AvaloniaFact]
    public async Task LocateAircraft_TargetUnderAnotherBlock_NamesWhatAClickSelects()
    {
        (MainViewModel main, ScopeView view, _) = ShowScope();
        AddScopeAircraft(main, view.Canvas, "UAL238", new Point(300, 300));
        AddScopeAircraft(main, view.Canvas, "AAL1", new Point(200, 300));
        main.PrimaryScope.SetDataBlockOffset("AAL1", new SKPoint(85, -10));
        view.Canvas.MarkDirty();
        MainWindowHost.Pump();

        JsonElement answer = await Locate(main, "UAL238", "scope");

        Assert.Equal("AAL1", answer.GetProperty("clickSelects").GetString());
    }

    [AvaloniaFact]
    public async Task LocateAircraft_PointUnderAnotherControl_AnswersCovered()
    {
        (MainViewModel main, ScopeView view, Window window) = ShowScope();
        AddScopeAircraft(main, view.Canvas, "UAL238", new Point(300, 300));
        var panel = (Panel)window.Content!;
        panel.Children.Add(new Border { Background = Brushes.Black });
        MainWindowHost.Pump();
        window.UpdateLayout();

        JsonElement answer = await Locate(main, "UAL238", "scope");

        AssertNull(answer, "target", "covered");
        Assert.Equal(JsonValueKind.Null, answer.GetProperty("clickSelects").ValueKind);
    }

    [AvaloniaFact]
    public async Task LocateAircraft_PoppedOutGround_NamesThePopOutWindow()
    {
        MainViewModel main = InScenario();
        var window = new GroundViewWindow(main.Preferences, "GroundView", "Ground View") { DataContext = main };
        window.SetViewModel(main.Ground);
        Show(window, main);
        GroundCanvas canvas = window.FindControl<GroundView>("Host")!.FindControl<GroundCanvas>("Canvas")!;
        AddGroundAircraft(main, canvas, "UAL238", new Point(300, 250));

        JsonElement answer = await Locate(main, "UAL238", "ground");

        Assert.StartsWith("Ground View", answer.GetProperty("window").GetString(), StringComparison.Ordinal);
        Assert.Equal(window.Title, answer.GetProperty("window").GetString());
    }

    [AvaloniaFact]
    public async Task LocateAircraft_ViewTabNotSelected_IsUnavailable()
    {
        (MainWindow window, MainViewModel main) = await MainWindowHost.BootDockedScopeAsync();
        try
        {
            AutomationTools.OpenWindows = () => [window];
            EnterScenario(main);
            main.Aircraft.Add(Aircraft("UAL238", new LatLon(37.62, -122.39)));

            JsonElement result = await Call(main, "UAL238", "ground");

            Assert.False(result.GetProperty("available").GetBoolean(), result.GetRawText());
            Assert.Contains("Ground", result.GetProperty("reason").GetString(), StringComparison.Ordinal);
        }
        finally
        {
            // The main window refuses to close while a scenario session is active.
            main.ActiveScenarioId = null;
            main.ActiveRoomId = null;
            main.IsConnected = false;
            MainWindowHost.CloseAll(window);
        }
    }

    [AvaloniaFact]
    public async Task LocateAircraft_UnknownViewOrCallsign_Refuses()
    {
        (MainViewModel main, ScopeView view, _) = ShowScope();
        AddScopeAircraft(main, view.Canvas, "UAL238", new Point(300, 300));

        using (AutomationHost host = StartHost(() => Windows, () => null, ToolsOf(main)))
        {
            await using AutomationPipeTestClient client = await Connect();
            JsonElement error = Error(await Send(client, ProtocolMethods.CallAppTool, Request("UAL238", "tower")), AutomationErrorCodes.InvalidParam);
            Assert.Equal("view", error.GetProperty("details").GetProperty("param").GetString());
        }

        JsonElement unknown = await Call(main, "NOBODY", "scope");
        Assert.False(unknown.GetProperty("available").GetBoolean(), unknown.GetRawText());
        Assert.Contains("NOBODY", unknown.GetProperty("reason").GetString(), StringComparison.Ordinal);
    }

    [AvaloniaFact]
    public async Task LocateAircraft_CoastingTrack_ReturnsThePointFlagged()
    {
        (MainViewModel main, ScopeView view, _) = ShowScope();
        AircraftModel ac = AddScopeAircraft(main, view.Canvas, "UAL238", new Point(300, 300));
        ac.EramIsCoastTrack = true;
        view.Canvas.MarkDirty();
        MainWindowHost.Pump();

        JsonElement answer = await Locate(main, "UAL238", "scope");

        Assert.True(answer.GetProperty("coasting").GetBoolean(), answer.GetRawText());
        Assert.Equal(JsonValueKind.Object, answer.GetProperty("target").ValueKind);
    }

    [AvaloniaFact]
    public async Task LocateAircraft_UnderTheRundownList_AnswersCoveredAndAClickSelectsNothing()
    {
        (MainViewModel main, ScopeView view, Window window) = ShowScope();
        main.ApplyCoordinationLists([Rundown()]);
        MainWindowHost.Pump();
        SKRect row = view.Canvas.CurrentFrame.Rundown.Lines[1].Rect;
        var at = new Point(row.MidX, row.MidY);
        AddScopeAircraft(main, view.Canvas, "UAL238", at);

        JsonElement answer = await Locate(main, "UAL238", "scope");
        await ClickAt(main, at + Origin(view.Canvas, window));

        AssertNull(answer, "target", "covered");
        Assert.Equal(JsonValueKind.Null, answer.GetProperty("clickSelects").ValueKind);
        Assert.Null(main.SelectedAircraft);
    }

    [AvaloniaFact]
    public async Task LocateAircraft_ScopeMeasuring_AnswersTargetAndNoClickSelection()
    {
        (MainViewModel main, ScopeView view, _) = ShowScope();
        AddScopeAircraft(main, view.Canvas, "UAL238", new Point(300, 300));
        view.Canvas.IsMeasuring = true;

        JsonElement answer = await Locate(main, "UAL238", "scope");

        Assert.Equal(JsonValueKind.Object, answer.GetProperty("target").ValueKind);
        Assert.Equal(JsonValueKind.Null, answer.GetProperty("clickSelects").ValueKind);
    }

    [AvaloniaFact]
    public async Task LocateAircraft_GroundMeasuring_AnswersTargetAndNoClickSelection()
    {
        (MainViewModel main, GroundCanvas canvas, _) = ShowGround();
        AddGroundAircraft(main, canvas, "UAL238", new Point(300, 250));
        canvas.IsMeasuring = true;

        JsonElement answer = await Locate(main, "UAL238", "ground");

        Assert.Equal(JsonValueKind.Object, answer.GetProperty("target").ValueKind);
        Assert.Equal(JsonValueKind.Null, answer.GetProperty("clickSelects").ValueKind);
    }

    [AvaloniaFact]
    public async Task LocateAircraft_ExtraScopeWindowListedFirst_AnswersForThePrimary()
    {
        (MainViewModel main, ScopeView view, Window window) = ShowScope();
        ShowFirst(main, new ScopeView { DataContext = main.OpenExtraScopeView().Vm });
        AddScopeAircraft(main, view.Canvas, "UAL238", new Point(300, 300));

        JsonElement answer = await Locate(main, "UAL238", "scope");

        Assert.Equal(WindowTitle, answer.GetProperty("window").GetString());
        AssertPoint(new Point(300, 300) + Origin(view.Canvas, window), answer.GetProperty("target"));
    }

    [AvaloniaFact]
    public async Task LocateAircraft_ExtraGroundWindowListedFirst_AnswersForThePrimary()
    {
        (MainViewModel main, GroundCanvas canvas, Window window) = ShowGround();
        GroundViewModel extra = main.OpenExtraGroundView("OAK").Vm;
        ShowFirst(main, new GroundView { DataContext = extra });
        extra.SetLayoutForTesting(MenuGoldenFixtures.OakLayoutForClient);
        AddGroundAircraft(main, canvas, "UAL238", new Point(300, 250));

        JsonElement answer = await Locate(main, "UAL238", "ground");

        Assert.Equal(WindowTitle, answer.GetProperty("window").GetString());
        AssertPoint(new Point(300, 250) + Origin(canvas, window), answer.GetProperty("target"));
    }

    [AvaloniaFact]
    public async Task LocateAircraft_EramTargetWithAnEmptyPreview_NamesTheAircraftTheClickSelects()
    {
        (MainViewModel main, ScopeView view, _) = ShowScope();
        main.PrimaryScope.ProfileKind = ScopeProfileKind.Eram;
        AircraftModel ac = AddScopeAircraft(main, view.Canvas, "UAL238", new Point(300, 300));

        JsonElement answer = await Locate(main, "UAL238", "scope");
        await ClickReportedTarget(main, "UAL238", "scope");

        Assert.Equal("UAL238", answer.GetProperty("clickSelects").GetString());
        Assert.Same(ac, main.SelectedAircraft);
    }

    [AvaloniaFact]
    public async Task LocateAircraft_TypedEntryThePressFills_NamesTheAircraftTheClickSelects()
    {
        (MainViewModel main, ScopeView view, _) = ShowScope();
        AircraftModel ac = AddScopeAircraft(main, view.Canvas, "UAL238", new Point(300, 300));
        ac.OwnerSectorCode = "1A";
        main.PrimaryScope.TypeEntryText("$QQ 250");
        MainWindowHost.Pump();
        Assert.True(main.PrimaryScope.FillsOnLeftClick("UAL238"));

        JsonElement answer = await Locate(main, "UAL238", "scope");
        await ClickReportedTarget(main, "UAL238", "scope");

        Assert.Equal("UAL238", answer.GetProperty("clickSelects").GetString());
        Assert.Same(ac, main.SelectedAircraft);
    }

    [AvaloniaFact]
    public async Task LocateAircraft_JRingToolArmed_AnswersNoClickSelectionAndAClickSelectsNothing()
    {
        (MainViewModel main, ScopeView view, _) = ShowScope();
        AddScopeAircraft(main, view.Canvas, "UAL238", new Point(300, 300));
        main.PrimaryScope.ArmedRingTool = ScopeRingTool.JRing;
        MainWindowHost.Pump();

        JsonElement answer = await Locate(main, "UAL238", "scope");
        await ClickReportedTarget(main, "UAL238", "scope");

        Assert.Equal(JsonValueKind.Null, answer.GetProperty("clickSelects").ValueKind);
        Assert.Null(main.SelectedAircraft);
    }

    // Another view of the same kind, in a window the tool meets before the primary's and whose canvas sits elsewhere in it.
    private void ShowFirst(MainViewModel main, Control view)
    {
        var window = new Window
        {
            Title = "Extra Window",
            DataContext = main,
            Content = view,
        };
        Show(window, main);
        Windows.Remove(window);
        Windows.Insert(0, window);
    }

    private static CoordinationListHubDto Rundown() =>
        new(
            ListId: "PFAT",
            Title: "Oakland departure releases",
            AutoAcknowledge: false,
            SenderTcps: ["3O"],
            ReceiverTcps: ["4O"],
            Items: [new CoordinationItemHubDto("POAK-1", "SWA123", "Unsent", 7, "B738", "0425", "F", "SJC", "RWY 30", "3O", null)]
        );

    private async Task ClickAt(MainViewModel main, Point at)
    {
        var click = new
        {
            windowSelector = "#" + WindowName,
            x = (int)Math.Round(at.X),
            y = (int)Math.Round(at.Y),
        };
        using AutomationHost host = StartHost(() => Windows, () => null, ToolsOf(main));
        await using AutomationPipeTestClient client = await Connect();
        Result(await Send(client, ProtocolMethods.ClickPoint, click));
        Dispatcher.UIThread.RunJobs();
    }

    private static MainViewModel InScenario()
    {
        var main = new MainViewModel(new FakeFilePickerService());
        EnterScenario(main);
        return main;
    }

    private static void EnterScenario(MainViewModel main)
    {
        main.IsConnected = true;
        main.ActiveRoomId = "room-1";
        main.ActiveScenarioId = "scenario-1";
    }

    private void Show(Window window, MainViewModel main)
    {
        Windows.Add(window);
        window.Width = 900;
        window.Height = 700;
        window.Show();
        for (int i = 0; i < 5; i++)
        {
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
        }

        MainWindowHost.Pump();
        Assert.True(main.HasScenario);
    }

    private (MainViewModel Main, ScopeView View, Window Window) ShowScope()
    {
        MainViewModel main = InScenario();
        var view = new ScopeView { DataContext = main.PrimaryScope, Margin = ViewMargin };
        var panel = new Panel();
        panel.Children.Add(view);
        var window = new Window
        {
            Name = WindowName,
            Title = WindowTitle,
            Content = panel,
        };
        Show(window, main);
        return (main, view, window);
    }

    private (MainViewModel Main, GroundCanvas Canvas, Window Window) ShowGround()
    {
        MainViewModel main = InScenario();
        var view = new GroundView { DataContext = main.Ground, Margin = ViewMargin };
        var window = new Window
        {
            Name = WindowName,
            Title = WindowTitle,
            DataContext = main,
            Content = view,
        };
        Show(window, main);
        main.Ground.SetLayoutForTesting(MenuGoldenFixtures.OakLayoutForClient);
        MainWindowHost.Pump();
        return (main, view.FindControl<GroundCanvas>("Canvas")!, window);
    }

    private static AircraftModel Aircraft(string callsign, LatLon position) =>
        new()
        {
            Callsign = callsign,
            AircraftType = "B738",
            FiledAircraftType = "B738",
            FlightRules = "IFR",
            TransponderMode = "C",
            Altitude = 5000,
            GroundSpeed = 250,
            Position = position,
        };

    private static AircraftModel AddScopeAircraft(MainViewModel main, ScopeCanvas canvas, string callsign, Point at)
    {
        (double lat, double lon) = canvas.Viewport.ScreenToLatLon((float)at.X, (float)at.Y);
        AircraftModel ac = Aircraft(callsign, new LatLon(lat, lon));
        main.Aircraft.Add(ac);
        MainWindowHost.Pump();
        return ac;
    }

    private static AircraftModel AddGroundAircraft(MainViewModel main, GroundCanvas canvas, string callsign, Point at)
    {
        (double lat, double lon) = canvas.Viewport.ScreenToLatLon((float)at.X, (float)at.Y);
        AircraftModel ac = Aircraft(callsign, new LatLon(lat, lon));
        ac.IsOnGround = true;
        ac.Altitude = 0;
        ac.GroundSpeed = 0;
        main.Aircraft.Add(ac);
        MainWindowHost.Pump();
        return ac;
    }

    private static Func<AutomationTools?> ToolsOf(MainViewModel main) => () => new AutomationTools(main, new MainViewModelAutomationState(main));

    private static object Request(string callsign, string view) => new { tool = "locate_aircraft", arguments = new { callsign, view } };

    private async Task<JsonElement> Call(MainViewModel main, string callsign, string view)
    {
        using AutomationHost host = StartHost(() => Windows, () => null, ToolsOf(main));
        await using AutomationPipeTestClient client = await Connect();
        return Result(await Send(client, ProtocolMethods.CallAppTool, Request(callsign, view)));
    }

    private async Task<JsonElement> Locate(MainViewModel main, string callsign, string view)
    {
        JsonElement result = await Call(main, callsign, view);
        Assert.True(result.GetProperty("available").GetBoolean(), result.GetRawText());
        using var answer = JsonDocument.Parse(result.GetProperty("message").GetString() ?? "");
        return answer.RootElement.Clone();
    }

    private async Task ClickReportedTarget(MainViewModel main, string callsign, string view)
    {
        JsonElement target = (await Locate(main, callsign, view)).GetProperty("target");
        await ClickAt(main, new Point(target.GetProperty("x").GetInt32(), target.GetProperty("y").GetInt32()));
    }

    private static Point Origin(Visual canvas, Window window) => canvas.TranslatePoint(default, window)!.Value;

    private static void AssertPoint(Point expected, JsonElement actual)
    {
        Assert.Equal((int)Math.Round(expected.X), actual.GetProperty("x").GetInt32());
        Assert.Equal((int)Math.Round(expected.Y), actual.GetProperty("y").GetInt32());
    }

    private static void AssertBox(SKRect local, Point origin, JsonElement actual)
    {
        int left = (int)Math.Floor(local.Left + origin.X);
        int top = (int)Math.Floor(local.Top + origin.Y);
        Assert.Equal(left, actual.GetProperty("x").GetInt32());
        Assert.Equal(top, actual.GetProperty("y").GetInt32());
        Assert.Equal((int)Math.Ceiling(local.Right + origin.X) - left, actual.GetProperty("width").GetInt32());
        Assert.Equal((int)Math.Ceiling(local.Bottom + origin.Y) - top, actual.GetProperty("height").GetInt32());
    }

    private static void AssertNull(JsonElement answer, string field, string reason)
    {
        Assert.Equal(JsonValueKind.Null, answer.GetProperty(field).ValueKind);
        Assert.Equal(reason, answer.GetProperty(field + "Reason").GetString());
    }
}
