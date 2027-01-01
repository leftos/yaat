using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Xunit;
using Yaat.Client.ContextMenus;
using Yaat.Client.Models;
using Yaat.Client.Services;
using Yaat.Client.UI.Tests.Fakes;
using Yaat.Client.UI.Tests.Helpers;
using Yaat.Client.ViewModels;
using Yaat.Client.Views;
using Yaat.Sim;
using Yaat.Sim.Commands;
using Yaat.Sim.Data.Airport;

namespace Yaat.Client.UI.Tests.Views;

/// <summary>
/// The client menu host's points to push a stopped aircraft back past, on the real KOAK layout as the client rebuilds it
/// from the server's: the simulation's own answer for the same pose, rounded for show.
/// </summary>
public class ClientMenuHostPushPastTests
{
    private const string Callsign = "UAL100";

    [AvaloniaTheory]
    [InlineData("Holding In Position", true)]
    [InlineData("Holding Short B5", true)]
    [InlineData("Taxiing", false)]
    public async Task GetPushPast_ForAStoppedTaxier_NamesTaxiwayFacingAndCommands(string phase, bool holds)
    {
        AircraftModel target = OnB(phase);
        ClientMenuHost host = HostFor(target);
        PushPastOffers? expected = GroundCommandHandler.FindPushPastOffers(
            MenuGoldenFixtures.OakLayoutForSim,
            new PushPastStance(target.Position, target.Heading, target.AircraftType, holds)
        );
        Assert.NotNull(expected);

        PushPastMenu menu = await PointsOf(host, Callsign);

        Assert.True(host.StandsOnPushTaxiway(Callsign));
        Assert.Equal(("B", "southwest"), (menu.Taxiway, menu.FacingWord));
        Assert.NotEmpty(menu.Rows);
        Assert.Equal(expected.Offers.Select(o => (o.Label, o.Command)), menu.Rows.Select(row => (row.Name, row.Command)));
        Assert.Equal(expected.Offers.Select(o => (int)(Math.Round(o.DistanceFt / 10.0) * 10.0)), menu.Rows.Select(row => row.DistanceFt));
        Assert.Equal(expected.Offers.Select(o => o.Goal.StopAt), menu.Rows.Select(row => row.Goal.StopAt));
        Assert.All(menu.Rows, row => Assert.Equal("B", row.Goal.TaxiwayName));
        Assert.Equal(expected.Offers.Select(o => o.EndFacingWord), menu.Rows.Select(row => row.EndFacingWord));
        Assert.Equal(expected.Offers.Select(o => string.Join(' ', o.InClearanceOf)), menu.Rows.Select(row => string.Join(' ', row.InClearanceOf)));
    }

    /// <summary>Where one holding in position is offered rows, clear of any runway, a phase <c>PUSHP</c> is refused in has none.</summary>
    [AvaloniaTheory]
    [InlineData("Holding Short 28R")]
    [InlineData("Holding Short 28R/10L")]
    [InlineData("Crossing Runway")]
    [InlineData("Following SWA602")]
    [InlineData("LiningUp")]
    [InlineData("LinedUpAndWaiting")]
    [InlineData("Runway Exit")]
    [InlineData("Holding After Exit")]
    [InlineData("Pushback")]
    public async Task GetPushPast_InAPhasePushpIsRefusedIn_IsEmpty(string phase)
    {
        AircraftModel target = OnB(phase);
        ClientMenuHost host = HostFor(target);
        GroundNode junction = MenuGoldenFixtures.OakLayoutForSim.FindStraightIntersectionNodes("B", "B5")[0];
        GroundNodeDto node = MenuGoldenFixtures.OakLayoutForClient.Nodes.Single(n => n.Id == junction.Id);

        Assert.False(host.StandsOnPushTaxiway(Callsign));
        Assert.Same(PushPastMenu.Empty, await PointsOf(host, Callsign));
        Assert.Same(PushPastMenu.Empty, host.GetPushPastAt(Callsign, node));

        target.CurrentPhase = "Holding In Position";
        Assert.True(host.StandsOnPushTaxiway(Callsign));
    }

    /// <summary>The search takes too long for the UI thread, which asks for it: it runs on another one.</summary>
    [AvaloniaFact]
    public async Task GetPushPast_SearchesOffTheUiThread()
    {
        AircraftModel target = OnB("Holding In Position");
        MainViewModel main = MainWith(target);
        main.Ground.SetLayoutForTesting(MenuGoldenFixtures.OakLayoutForClient);
        List<bool> onUiThread = [];
        main.Ground.PushPastSearch = (layout, stance) =>
        {
            onUiThread.Add(Dispatcher.UIThread.CheckAccess());
            return GroundCommandHandler.FindPushPastOffers(layout, stance);
        };
        Assert.True(Dispatcher.UIThread.CheckAccess());

        PushPastMenu menu = await PointsOf(new ClientMenuHost(main, target, new Border()), Callsign);

        Assert.NotEmpty(menu.Rows);
        Assert.Equal([false], onUiThread);
    }

    [AvaloniaFact]
    public async Task GetPushPastAt_ANodeWithARow_AnswersThatRow()
    {
        ClientMenuHost host = HostFor(OnB("Holding In Position"));
        GroundNode junction = MenuGoldenFixtures.OakLayoutForSim.FindStraightIntersectionNodes("B", "B5")[0];
        GroundNodeDto node = MenuGoldenFixtures.OakLayoutForClient.Nodes.Single(n => n.Id == junction.Id);

        PushPastRow row = Assert.Single(host.GetPushPastAt(Callsign, node).Rows);

        Assert.Equal("PUSHP B B5 SW", row.Command);
        Assert.Equal((await PointsOf(host, Callsign)).Rows.Single(r => r.Name == "B5").DistanceFt, row.DistanceFt);
    }

    /// <summary>Over runway 28R on taxiway B: one holding there is offered nothing, one taxiing and at rest there is.</summary>
    [AvaloniaTheory]
    [InlineData("Holding In Position", true)]
    [InlineData("Holding Short 28R", true)]
    [InlineData("Taxiing", false)]
    public async Task GetPushPast_OverARunway_IsEmptyForAHoldOnly(string phase, bool empty)
    {
        AirportGroundLayout layout = MenuGoldenFixtures.OakLayoutForSim;
        List<GroundNode> bars =
        [
            .. layout.Nodes.Values.Where(n =>
                (n.Type == GroundNodeType.RunwayHoldShort) && (n.RunwayId is { } id) && id.Contains("28R") && n.Edges.Any(e => e.TaxiwayName == "B")
            ),
        ];
        Assert.Equal(2, bars.Count);
        var heading = new TrueHeading(GeoMath.BearingTo(bars[0].Position, bars[1].Position));
        double halfNm = GeoMath.DistanceNm(bars[0].Position, bars[1].Position) / 2.0;
        AircraftModel target = Aircraft(phase, GeoMath.ProjectPoint(bars[0].Position, heading, halfNm), heading);

        ClientMenuHost host = HostFor(target);
        PushPastMenu menu = await PointsOf(host, Callsign);

        Assert.Equal(empty, ReferenceEquals(menu, PushPastMenu.Empty));
        Assert.Equal(!empty, host.StandsOnPushTaxiway(Callsign));
    }

    [AvaloniaFact]
    public async Task GetPushPast_OnNoTaxiway_OrForAnUnknownCallsign_OrWithNoLayout_IsEmpty()
    {
        AircraftModel target = OnB("Holding In Position");
        GroundNodeDto node = MenuGoldenFixtures.OakLayoutForClient.Nodes[0];
        ClientMenuHost host = HostFor(target);
        Assert.False(host.StandsOnPushTaxiway("NOBODY"));
        Assert.Same(PushPastMenu.Empty, await PointsOf(host, "NOBODY"));
        Assert.Same(PushPastMenu.Empty, host.GetPushPastAt("NOBODY", node));

        var noLayout = new ClientMenuHost(MainWith(target), target, new Border());
        Assert.False(noLayout.StandsOnPushTaxiway(Callsign));
        Assert.Same(PushPastMenu.Empty, await PointsOf(noLayout, Callsign));
        Assert.Same(PushPastMenu.Empty, noLayout.GetPushPastAt(Callsign, node));

        target.Position = new LatLon(37.80, -122.30);
        Assert.False(host.StandsOnPushTaxiway(Callsign));
        Assert.Same(PushPastMenu.Empty, await PointsOf(host, Callsign));
        Assert.Same(PushPastMenu.Empty, host.GetPushPastAt(Callsign, node));
    }

    [AvaloniaFact]
    public async Task ThePointMenusCache_AsksEachPushPastQuestionOnce()
    {
        GroundNodeDto first = MenuGoldenFixtures.OakLayoutForClient.Nodes[0];
        GroundNodeDto second = MenuGoldenFixtures.OakLayoutForClient.Nodes[1];
        var inner = new RecordingMenuHost("") { PushPast = new PushPastMenu("B", "southwest", []) };
        inner.PushPastAt[first.Id] = new PushPastMenu("B", "south", []);
        var cache = new PointMenuHostCache(inner, null);

        for (int i = 0; i < 2; i++)
        {
            Assert.Same(inner.PushPast, await PointsOf(cache, Callsign));
            Assert.Same(inner.PushPastAt[first.Id], cache.GetPushPastAt(Callsign, first));
            Assert.Same(PushPastMenu.Empty, cache.GetPushPastAt(Callsign, second));
        }

        Assert.Equal([(Callsign, null), (Callsign, first.Id), (Callsign, second.Id)], inner.PushPastRequests);
    }

    /// <summary>
    /// A pointed row's tow, as the simulation would plan it, is drawn on the docked and the extra ground view until the menu closes.
    /// </summary>
    [AvaloniaFact]
    public async Task HoveringARow_SetsThePlannedTowOnEveryGroundView_AndCloseClearsIt()
    {
        TowStage stage = StageTow();
        PushPastRow row = (await PointsOf(stage.Host, Callsign)).Rows[0];
        ContextMenu menu = AircraftMenuBuilder.Build(stage.Target, new MenuClick(Callsign, null, null, []), stage.Host, _ => []);
        Window window = Opened(menu);
        MenuItem item = await RowItem(menu, row);

        Raise(item, InputElement.PointerEnteredEvent);
        await Landed(stage);

        Assert.Equal(2, stage.Grounds.Count);
        Assert.All(stage.Grounds, ground => AssertTow(ExpectedTow(stage, row), ground.TowPreview));
        menu.Close();
        Assert.All(stage.Grounds, ground => Assert.Null(ground.TowPreview));
        window.Close();
    }

    [AvaloniaFact]
    public async Task HoveringPushBackPastHere_SetsItsTowOnEveryGroundView_AndLeavingOrClosingClearsIt()
    {
        TowStage stage = StageTow();
        GroundNodeDto node = B5Node();
        PushPastRow row = Assert.Single(stage.Host.GetPushPastAt(Callsign, node).Rows);
        var point = new MenuPoint(new LatLon(node.Latitude, node.Longitude), node, null, [], null);
        ContextMenu menu = AircraftMenuBuilder.Build(stage.Target, new MenuClick(Callsign, null, point, []), stage.Host, _ => []);
        Window window = Opened(menu);
        MenuItem item = menu.Items.OfType<MenuItem>().Single(i => MenuCommandText.GetCommand(i) == row.Command);

        Raise(item, InputElement.PointerEnteredEvent);
        await Landed(stage);
        Assert.All(stage.Grounds, ground => AssertTow(ExpectedTow(stage, row), ground.TowPreview));
        Raise(item, InputElement.PointerExitedEvent);
        Assert.All(stage.Grounds, ground => Assert.Null(ground.TowPreview));

        item.RaiseEvent(new FocusChangedEventArgs(InputElement.GotFocusEvent));
        await Landed(stage);
        Assert.All(stage.Grounds, ground => Assert.NotNull(ground.TowPreview));
        menu.Close();
        Assert.All(stage.Grounds, ground => Assert.Null(ground.TowPreview));
        window.Close();
    }

    /// <summary>The plan lands after the pointer has gone, or has gone on to another row: only the latest request's tow is ever drawn.</summary>
    [AvaloniaFact]
    public async Task ATowPlannedAfterThePointerLeft_IsDropped()
    {
        TowStage stage = StageTow();
        IReadOnlyList<PushPastRow> rows = (await PointsOf(stage.Host, Callsign)).Rows;
        GroundViewModel ground = stage.Grounds[0];
        List<TowPreview?> shown = [];
        ground.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(GroundViewModel.TowPreview))
            {
                shown.Add(ground.TowPreview);
            }
        };

        stage.Host.SetTowPreview(Callsign, rows[0]);
        stage.Host.SetTowPreview(Callsign, null);
        await Landed(stage);
        Assert.Empty(shown);

        stage.Host.SetTowPreview(Callsign, rows[0]);
        Task first = ground.TowPreviewSettled;
        stage.Host.SetTowPreview(Callsign, rows[1]);
        await HangGuard.AwaitOrHangAsync(first, "the first row's tow");
        await Landed(stage);
        AssertTow(ExpectedTow(stage, rows[1]), Assert.Single(shown));
    }

    [AvaloniaFact]
    public async Task ADrawnPushRoute_SurvivesAMenuThatShowsATowAndCloses()
    {
        TowStage stage = StageTow();
        PushPastRow row = (await PointsOf(stage.Host, Callsign)).Rows[0];
        TugPlan drawn = ExpectedTow(stage, row);
        stage.Grounds[0].PushRoutePreview = drawn;
        ContextMenu menu = AircraftMenuBuilder.Build(stage.Target, new MenuClick(Callsign, null, null, []), stage.Host, _ => []);
        Window window = Opened(menu);

        Raise(await RowItem(menu, row), InputElement.PointerEnteredEvent);
        await Landed(stage);
        Assert.NotNull(stage.Grounds[0].TowPreview);
        Assert.Same(drawn, stage.Grounds[0].PushRoutePreview);
        menu.Close();

        Assert.Null(stage.Grounds[0].TowPreview);
        Assert.Same(drawn, stage.Grounds[0].PushRoutePreview);
        window.Close();
    }

    /// <summary>An aircraft parked on top of the towed one has the planner refuse every tow, which draws nothing.</summary>
    [AvaloniaFact]
    public async Task ARefusedTow_DrawsNothing()
    {
        TowStage stage = StageTow();
        PushPastRow row = (await PointsOf(stage.Host, Callsign)).Rows[0];
        AircraftModel parked = Aircraft("At Parking", stage.Target.Position, stage.Target.Heading);
        parked.Callsign = "SWA1";
        stage.Main.Aircraft.Add(parked);

        stage.Host.SetTowPreview(Callsign, row);
        await Landed(stage);

        Assert.All(stage.Grounds, ground => Assert.Null(ground.TowPreview));
    }

    /// <summary>The aircraft on taxiway B with the docked ground view and an extra one, both on OAK.</summary>
    private sealed record TowStage(MainViewModel Main, AircraftModel Target, ClientMenuHost Host)
    {
        internal IReadOnlyList<GroundViewModel> Grounds => [.. Main.AllGroundViews];
    }

    private static TowStage StageTow()
    {
        AircraftModel target = OnB("Holding In Position");
        MainViewModel main = MainWith(target);
        main.OpenExtraGroundView("OAK");
        foreach (GroundViewModel ground in main.AllGroundViews)
        {
            ground.SetLayoutForTesting(MenuGoldenFixtures.OakLayoutForClient);
        }

        return new TowStage(main, target, new ClientMenuHost(main, target, new Border()));
    }

    private static async Task Landed(TowStage stage)
    {
        foreach (GroundViewModel ground in stage.Grounds)
        {
            await HangGuard.AwaitOrHangAsync(ground.TowPreviewSettled, "the tow preview");
        }
    }

    private static Window Opened(ContextMenu menu)
    {
        var window = new Window { Width = 600, Height = 900 };
        window.Show();
        menu.Open(window);
        return window;
    }

    /// <summary>The item of <paramref name="row"/> under All commands, its submenu opened and filled.</summary>
    private static async Task<MenuItem> RowItem(ContextMenu menu, PushPastRow row)
    {
        MenuItem entry = AllCommandsPath
            .FindGroup(menu, MenuCategory.Taxi)!
            .Items.OfType<MenuItem>()
            .Single(item => item.Header?.ToString() == "Push back past…");
        entry.IsSubMenuOpen = true;
        await HangGuard.UntilAsync(() => entry.Items.Count > 1, "the list of points");
        return entry.Items.OfType<MenuItem>().Single(item => MenuCommandText.GetCommand(item) == row.Command);
    }

    /// <summary>What the simulation plans for <paramref name="row"/> with no other aircraft about.</summary>
    private static TugPlan ExpectedTow(TowStage stage, PushPastRow row)
    {
        AirportGroundLayout layout = stage.Grounds[0].DomainLayout!;
        var request = new TugRequest
        {
            Start = new PushbackPose(stage.Target.Position, stage.Target.Heading.Degrees),
            StartsAtStand = false,
            StandName = null,
            Footprint = AircraftFootprint.FromType(stage.Target.AircraftType),
            MovementArea = MovementAreaClassification.For(layout),
            Goals = [row.Goal],
            ParkedNeighbours = [],
            DistantNeighbours = [],
            FinalFacingTrueDeg = null,
            PreviousKind = null,
            Forced = false,
        };
        TugPlan? plan = TugMovePlanner.Plan(layout, request, out string refusal);
        Assert.True(plan is not null, refusal);
        return plan;
    }

    private static void AssertTow(TugPlan expected, TowPreview? shown)
    {
        Assert.NotNull(shown);
        Assert.Equal("B738", shown.AircraftType);
        Assert.Equal(expected.Moves.Select(m => m.Move), shown.Plan.Moves.Select(m => m.Move));
        Assert.Equal(expected.End, shown.Plan.End);
    }

    private static GroundNodeDto B5Node()
    {
        GroundNode junction = MenuGoldenFixtures.OakLayoutForSim.FindStraightIntersectionNodes("B", "B5")[0];
        return MenuGoldenFixtures.OakLayoutForClient.Nodes.Single(n => n.Id == junction.Id);
    }

    private static void Raise(Control target, RoutedEvent routedEvent) =>
        target.RaiseEvent(
            new PointerEventArgs(
                routedEvent,
                target,
                new Pointer(0, PointerType.Mouse, isPrimary: true),
                rootVisual: null,
                rootVisualPosition: default,
                timestamp: 0,
                properties: default,
                modifiers: KeyModifiers.None
            )
        );

    private static Task<PushPastMenu> PointsOf(IMenuHost host, string callsign) =>
        HangGuard.AwaitOrHangAsync(host.GetPushPastAsync(callsign), "the search for the points to push back past");

    /// <summary>A B738 on OAK's taxiway B, nose southwest, with spot 2, B5 and S behind it.</summary>
    private static AircraftModel OnB(string phase)
    {
        AirportGroundLayout layout = MenuGoldenFixtures.OakLayoutForSim;
        (LatLon behind, LatLon ahead) = (layout.Nodes[10].Position, layout.Nodes[160].Position);
        var heading = new TrueHeading(GeoMath.BearingTo(behind, ahead));
        return Aircraft(phase, GeoMath.ProjectPoint(behind, heading, GeoMath.DistanceNm(behind, ahead) / 2.0), heading);
    }

    private static AircraftModel Aircraft(string phase, LatLon position, TrueHeading heading) =>
        new()
        {
            Callsign = Callsign,
            AircraftType = "B738",
            FlightRules = "IFR",
            IsOnGround = true,
            CurrentPhase = phase,
            Position = position,
            Heading = heading,
        };

    private static ClientMenuHost HostFor(AircraftModel target)
    {
        MainViewModel main = MainWith(target);
        main.Ground.SetLayoutForTesting(MenuGoldenFixtures.OakLayoutForClient);
        return new ClientMenuHost(main, target, new Border());
    }

    private static MainViewModel MainWith(AircraftModel target)
    {
        var main = new MainViewModel(new FakeFilePickerService());
        main.Aircraft.Clear();
        main.Aircraft.Add(target);
        return main;
    }
}
