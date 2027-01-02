using SkiaSharp;
using Xunit;
using Yaat.Client.ContextMenus;
using Yaat.Client.Models;
using Yaat.Client.Tests.TestHelpers;
using Yaat.Client.ViewModels;
using Yaat.Client.Views.Ground;
using Yaat.Sim;
using Yaat.Sim.Data.Airport;

namespace Yaat.Client.Tests;

/// <summary>
/// The marks of a shown taxi route: which bars have one, what it says and where it stands, and that they follow the aircraft's own
/// clearances while the pointer rests.
/// </summary>
public class GroundViewModelRouteMarksTests
{
    private static readonly (RouteMarkKind, string?) HoldShortOfE = (RouteMarkKind.Stop, "HS E");
    private static readonly (RouteMarkKind, string?) HoldShortOf28R = (RouteMarkKind.Stop, "HS 28R");
    private static readonly (RouteMarkKind, string?) HoldShortOf28L = (RouteMarkKind.Stop, "HS 28L");
    private static readonly (RouteMarkKind, string?) Approved = (RouteMarkKind.Approved, null);

    [Fact]
    public void PlannedStops_AreNamedByWhatTheyHoldShortOf() =>
        Assert.Equal([HoldShortOfE, HoldShortOf28R, HoldShortOf28L], Says(Marks(new OakMarkedTaxi(OakMarkedTaxi.Taxi).Sent())));

    [Fact]
    public void AnApprovedCrossing_HasNoText()
    {
        var taxi = new OakMarkedTaxi(OakMarkedTaxi.Taxi, "CROSS 28R");

        Assert.Equal([HoldShortOfE, Approved, HoldShortOf28L], Says(Marks(taxi.Sent())));
    }

    [Theory]
    [InlineData("LUAW", RouteMarkKind.LineUp, "LUAW 28L")]
    [InlineData("CTO", RouteMarkKind.Takeoff, "CTO 28L")]
    public void AStoredDepartureClearance_MarksTheDepartureBar(string command, RouteMarkKind kind, string text)
    {
        var taxi = new OakMarkedTaxi(OakMarkedTaxi.Taxi, command);

        Assert.Equal([HoldShortOfE, HoldShortOf28R, (kind, text)], Says(Marks(taxi.Sent())));
    }

    /// <summary>A hold short of the runway stands in for the departure bar when the TAXI names no runway.</summary>
    [Theory]
    [InlineData("LUAW 28R", RouteMarkKind.LineUp, "LUAW 28R")]
    [InlineData("CTO 28R", RouteMarkKind.Takeoff, "CTO 28R")]
    public void AStoredDepartureClearance_MarksAnExplicitHoldShortOfItsRunway(string command, RouteMarkKind kind, string text)
    {
        AircraftModel ac = new OakMarkedTaxi("TAXI D C B HS 28R", command).Sent();
        TaxiHoldShortDto bar = Assert.Single(ac.TaxiHoldShorts!);
        Assert.Equal((nameof(HoldShortReason.ExplicitHoldShort), true), (bar.Reason, bar.Cleared));

        Assert.Equal([(kind, text)], Says(Marks(ac)));

        ac.AssignedRunway = "30";
        Assert.Equal([Approved], Says(Marks(ac)));
    }

    /// <summary>The last hold short is the departure bar or none is: a runway's before a taxiway's does not take its place.</summary>
    [Fact]
    public void ATaxiwayHoldShortLast_LeavesNoDepartureBar()
    {
        AircraftModel ac = new OakMarkedTaxi("TAXI D C B HS 28R", "LUAW 28R").Sent();
        TaxiHoldShortDto runway = ac.TaxiHoldShorts![0];
        ac.TaxiHoldShorts = [runway, runway with { Target = "E" }];

        Assert.Equal([Approved, Approved], Says(Marks(ac)));
    }

    /// <summary>The clearance covers the departure bar alone: with 28R as the departure runway, 28L's bar beyond it still stops.</summary>
    [Fact]
    public void AStopPastTheDepartureRunway_StaysAStop()
    {
        AircraftModel ac = new OakMarkedTaxi(OakMarkedTaxi.Taxi, "LUAW").Sent();
        IReadOnlyList<TaxiHoldShortDto> sent = ac.TaxiHoldShorts!;
        ac.AssignedRunway = "28R";
        ac.TaxiHoldShorts =
        [
            sent[0],
            sent[1] with
            {
                Reason = nameof(HoldShortReason.DestinationRunway),
                Cleared = true,
            },
            sent[2] with
            {
                Target = "28L/10R",
                Reason = nameof(HoldShortReason.RunwayCrossing),
                Cleared = false,
            },
        ];

        Assert.Equal([HoldShortOfE, (RouteMarkKind.LineUp, "LUAW 28R"), HoldShortOf28L], Says(Marks(ac)));
    }

    [Fact]
    public void TheBarHeldAt_IsMarkedFirst()
    {
        var taxi = new OakMarkedTaxi("TAXI D C B RWY 28L");
        taxi.TickUntilHoldingShortOf("28R");

        IReadOnlyList<RouteMark> marks = Marks(taxi.Sent());

        Assert.Equal([HoldShortOf28R, HoldShortOf28L], Says(marks));
        Assert.InRange(OffAxisDeg(marks[0].RouteBearingDeg, BearingOnB(marks[0], marks[1])), 0, 20);
    }

    /// <summary>A hold at a taxiway stands where the nose stops, short of the junction; a runway's on its bar. Each is square to the route.</summary>
    [Fact]
    public void AMark_StandsWhereTheAircraftStops_SquareToTheRoute()
    {
        AircraftModel ac = new OakMarkedTaxi(OakMarkedTaxi.Taxi).Sent();

        IReadOnlyList<RouteMark> marks = Marks(ac);

        LatLon nose = Assert.NotNull(ac.TaxiHoldShorts![0].HoldsAt);
        Assert.Equal(nose, marks[0].Place);
        LatLon junction = OakMarkedTaxi.Layout.Nodes[marks[0].NodeId].Position;
        Assert.InRange(OffAxisDeg(marks[0].RouteBearingDeg, GeoMath.BearingTo(nose, junction)), 0, 15);
        Assert.Equal(OakMarkedTaxi.Layout.Nodes[marks[1].NodeId].Position, marks[1].Place);
        Assert.InRange(OffAxisDeg(marks[1].RouteBearingDeg, BearingOnB(marks[1], marks[2])), 0, 20);
    }

    [Fact]
    public void ABarOffTheLayout_IsMarkedOnlyWithAPlaceOfItsOwn()
    {
        AircraftModel ac = new OakMarkedTaxi(OakMarkedTaxi.Taxi).Sent();
        IReadOnlyList<TaxiHoldShortDto> sent = ac.TaxiHoldShorts!;
        const int unknown = 9_999_999;
        ac.TaxiHoldShorts = [sent[0] with { NodeId = unknown }, sent[1] with { NodeId = unknown }, sent[2]];

        Assert.Equal([HoldShortOfE, HoldShortOf28L], Says(Marks(ac)));
    }

    /// <summary>A previewed route has no clearance stored: a cleared bar of its own is approved, the others are stops.</summary>
    [Fact]
    public void APreviewedRoute_MarksItsOwnHoldShorts()
    {
        GroundViewModel vm = OakMarkedTaxi.ViewModel(() => null);
        TaxiRoute route = Route(new OakMarkedTaxi("TAXI D C B RWY 28L").Sent());
        vm.RoutePreview = new RoutePreview(route, [], []);
        Assert.Equal([HoldShortOf28R, HoldShortOf28L], Says(Assert.Single(vm.ShownRouteMarks!).Marks));

        vm.RoutePreview = null;
        route.HoldShortPoints[0].IsCleared = true;
        vm.RoutePreview = new RoutePreview(route, [], []);

        MarkedRoute shown = Assert.Single(vm.ShownRouteMarks!);
        Assert.True(shown.IsPointedAt);
        Assert.Equal([Approved, HoldShortOf28L], Says(shown.Marks));

        vm.RoutePreview = null;
        Assert.Null(vm.ShownRouteMarks);
    }

    /// <summary>A crossing the simulation would approve with the TAXI shows approved; the bar a route ends at never does.</summary>
    [Theory]
    [InlineData(AutoCrossRunwayMode.Off, "30", false)]
    [InlineData(AutoCrossRunwayMode.All, "28R", true)]
    [InlineData(AutoCrossRunwayMode.InactiveOnly, "28R", false)]
    [InlineData(AutoCrossRunwayMode.InactiveOnly, "30", true)]
    public void APreviewedRoute_ShowsWhatTheSessionCrossesAutomatically(AutoCrossRunwayMode mode, string activeEnd, bool approved)
    {
        GroundViewModel vm = OakMarkedTaxi.ViewModel(() => [], () => mode, [activeEnd]);
        TaxiRoute route = Route(new OakMarkedTaxi("TAXI D C B RWY 28L").Sent());

        vm.RoutePreview = new RoutePreview(route, [], []);
        Assert.Equal([approved ? Approved : HoldShortOf28R, HoldShortOf28L], Says(Assert.Single(vm.ShownRouteMarks!).Marks));

        vm.RoutePreview = new RoutePreview(route.TruncateAt(route.HoldShortPoints[0].NodeId), [], []);
        Assert.Equal([HoldShortOf28R], Says(Assert.Single(vm.ShownRouteMarks!).Marks));
        Assert.DoesNotContain(route.HoldShortPoints, hold => hold.IsCleared);
    }

    /// <summary>
    /// A row to a runway: the crossing its CROSS clears is approved and the one it holds short of a stop; the next row starts afresh.
    /// </summary>
    [Fact]
    public void ARowToARunway_ShowsTheCrossingItsCommandClears()
    {
        GroundViewModel vm = OakMarkedTaxi.ViewModel(() => null);
        TaxiRoute route = Route(new OakMarkedTaxi("TAXI D C B RWY 28L").Sent());
        List<(string Label, string Command, TaxiRoute Preview)?> rows = GroundViewModel.BuildTaxiDestVariants(route, "28L", spot: null);

        Assert.Equal(
            [
                [HoldShortOf28R],
                [Approved, HoldShortOf28L],
                [HoldShortOf28R],
                [Approved, HoldShortOf28L],
            ],
            rows.OfType<(string Label, string Command, TaxiRoute Preview)>().Select(row => Pointed(vm, row))
        );
        Assert.DoesNotContain(route.HoldShortPoints, hold => hold.IsCleared);
    }

    /// <summary>A row crossing two runways approves those its command names, and leaves nothing to the row or the closed menu after it.</summary>
    [Fact]
    public void ARowAcrossTwoRunways_ShowsEachCrossingItsCommandClears()
    {
        GroundViewModel vm = OakMarkedTaxi.ViewModel(() => null);
        TaxiRoute route = Assert.IsType<TaxiRoute>(
            TaxiPathfinder.FindRoute(
                OakMarkedTaxi.Layout,
                OakMarkedTaxi.Layout.FindParkingByName("GA7")!.Id,
                OakMarkedTaxi.Layout.FindParkingByName("25")!.Id,
                AircraftCategory.Piston,
                WakeTurbulenceData.WakeClass.Small
            )
        );
        List<(string Label, string Command, TaxiRoute Preview)> rows = GroundViewModel.BuildTaxiCrossingVariants(route, null, null);

        Assert.Equal(
            [
                [RouteMarkKind.Stop],
                [RouteMarkKind.Approved, RouteMarkKind.Stop],
                [RouteMarkKind.Approved, RouteMarkKind.Approved],
                [RouteMarkKind.Stop],
            ],
            rows.Append(rows[0]).Select(row => Pointed(vm, row).Select(mark => mark.Item1))
        );

        // The same route, sent without the crossings.
        Assert.Equal([RouteMarkKind.Stop, RouteMarkKind.Stop], Pointed(vm, ("", "TAXI D C B", route)).Select(mark => mark.Item1));
        vm.RoutePreview = null;
        Assert.Null(vm.ShownRouteMarks);
    }

    /// <summary>A Hold short of… row: the route up to its bar, the bar itself boxed and not marked, the pinned route not marked again.</summary>
    [Fact]
    public void AHoldShortRow_MarksTheStopsBeforeItsBar()
    {
        AircraftModel ac = new OakMarkedTaxi(OakMarkedTaxi.Taxi).Sent();
        GroundViewModel vm = OakMarkedTaxi.ViewModel(() => ac);
        vm.ShowAllTaxiRoutes = true;
        int bar = ac.TaxiHoldShorts![1].NodeId;

        vm.ScopePreview = new ScopePreview(null, ac.Callsign, Route(ac).TruncateAt(bar), null, OakMarkedTaxi.Layout.Nodes[bar].Position, null);

        MarkedRoute shown = Assert.Single(vm.ShownRouteMarks!);
        Assert.Equal((GroundRenderer.PreviewRouteColor.WithAlpha(255), true), (shown.Color, shown.IsPointedAt));
        Assert.Equal([HoldShortOfE], Says(shown.Marks));

        vm.ScopePreview = null;
        Assert.Equal([HoldShortOfE, HoldShortOf28R, HoldShortOf28L], Says(Assert.Single(vm.ShownRouteMarks!).Marks));
    }

    /// <summary>A Follow… row: both routes, each from its own aircraft's bars, the hovered one among them marked once.</summary>
    [Fact]
    public void AFollowRow_MarksBothRoutes_AndAHoveredOneOnce()
    {
        (GroundViewModel vm, AircraftModel own, AircraftModel other) = TwoTaxiing();
        Show(vm, hovered: true);

        vm.ScopePreview = new ScopePreview(other.Callsign, own.Callsign, Route(own), Route(other), null, null);

        Assert.Equal([GroundRenderer.PreviewRouteColor.WithAlpha(255), GroundRenderer.ScopeHighlightColor], vm.ShownRouteMarks!.Select(r => r.Color));
        Assert.All(vm.ShownRouteMarks!, route => Assert.True(route.IsPointedAt));
        Assert.Equal([HoldShortOfE, HoldShortOf28R, HoldShortOf28L], Says(vm.ShownRouteMarks![0].Marks));
        Assert.Equal([(RouteMarkKind.Takeoff, "CTO 28R")], Says(vm.ShownRouteMarks![1].Marks));
    }

    [Fact]
    public void TwoAircraft_KeepTheirRoutesColors_ThePointedOneFirst()
    {
        (GroundViewModel vm, AircraftModel own, AircraftModel other) = TwoTaxiing();
        vm.ShowAllTaxiRoutes = true;
        var drawn = vm.ShownTaxiRoutes!.ToDictionary(entry => entry.Callsign, entry => entry.Color);
        Assert.NotEqual(drawn[own.Callsign], drawn[other.Callsign]);
        Assert.Equal([(drawn[own.Callsign], false, 3), (drawn[other.Callsign], false, 1)], Shown());

        vm.ShowTaxiRouteOnHover = true;
        vm.SetHoveredAircraft(other.Callsign);

        Assert.Equal([(GroundRenderer.HoverRouteColor, true, 1), (drawn[own.Callsign], false, 3)], Shown());

        IEnumerable<(SKColor, bool, int)> Shown() => vm.ShownRouteMarks!.Select(route => (route.Color, route.IsPointedAt, route.Marks.Count));
    }

    /// <summary>A CROSS, a LUAW and a new TAXI each change the marks at the next update, with the pointer resting on the aircraft.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AnUpdate_ChangesTheMarksOfAShownRoute(bool hovered)
    {
        var taxi = new OakMarkedTaxi(OakMarkedTaxi.Taxi);
        AircraftModel sent = taxi.Sent();
        GroundViewModel vm = OakMarkedTaxi.ViewModel(() => sent);
        Show(vm, hovered);
        Assert.Equal([HoldShortOfE, HoldShortOf28R, HoldShortOf28L], ShownMarks());

        Assert.Equal([HoldShortOfE, Approved, HoldShortOf28L], After("CROSS 28R"));
        Assert.Equal([HoldShortOfE, Approved, (RouteMarkKind.LineUp, "LUAW 28L")], After("LUAW"));
        Assert.Equal([HoldShortOf28R], After("TAXI D C B RWY 28R"));

        (RouteMarkKind, string?)[] After(string command)
        {
            taxi.Send(command);
            sent = taxi.Sent();
            vm.RefreshShownTaxiRoutes();
            return ShownMarks();
        }

        (RouteMarkKind, string?)[] ShownMarks() => Says(Assert.Single(vm.ShownRouteMarks!).Marks);
    }

    [Fact]
    public void TheHoveredRoute_ComesFirst_AndIsNotMarkedTwice()
    {
        AircraftModel sent = new OakMarkedTaxi(OakMarkedTaxi.Taxi).Sent();
        GroundViewModel vm = OakMarkedTaxi.ViewModel(() => sent);
        vm.ShowAllTaxiRoutes = true;
        Assert.False(Assert.Single(vm.ShownRouteMarks!).IsPointedAt);

        Show(vm, hovered: true);

        Assert.True(Assert.Single(vm.ShownRouteMarks!).IsPointedAt);
    }

    public enum Gone
    {
        PointerLeft,
        HoverTurnedOff,
        AircraftDeleted,
        ScenarioUnloaded,
        NoRoute,
    }

    [Theory]
    [InlineData(Gone.PointerLeft)]
    [InlineData(Gone.HoverTurnedOff)]
    [InlineData(Gone.AircraftDeleted)]
    [InlineData(Gone.ScenarioUnloaded)]
    [InlineData(Gone.NoRoute)]
    public void WithNoRouteShown_ThereAreNoMarks(Gone gone)
    {
        AircraftModel? sent = new OakMarkedTaxi(OakMarkedTaxi.Taxi).Sent();
        GroundViewModel vm = OakMarkedTaxi.ViewModel(() => sent);
        Show(vm, hovered: true);
        Assert.NotNull(vm.ShownRouteMarks);

        switch (gone)
        {
            case Gone.PointerLeft:
                vm.SetHoveredAircraft(null);
                break;
            case Gone.HoverTurnedOff:
                vm.ShowTaxiRouteOnHover = false;
                break;
            case Gone.AircraftDeleted:
                sent = null;
                vm.RemoveShownTaxiRoute(OakMarkedTaxi.Callsign);
                break;
            case Gone.ScenarioUnloaded:
                vm.ClearLayout();
                break;
            default:
                sent = new AircraftModel { Callsign = OakMarkedTaxi.Callsign, AircraftType = "C172" };
                vm.RefreshShownTaxiRoutes();
                break;
        }

        Assert.Null(vm.ShownRouteMarks);
    }

    private static void Show(GroundViewModel vm, bool hovered)
    {
        if (hovered)
        {
            vm.ShowTaxiRouteOnHover = true;
            vm.SetHoveredAircraft(OakMarkedTaxi.Callsign);
        }
        else
        {
            vm.SetTaxiRouteMode(OakMarkedTaxi.Callsign, TaxiRouteDisplayMode.AlwaysShow);
        }
    }

    /// <summary>What the marks say while the menu row is pointed at.</summary>
    private static (RouteMarkKind, string?)[] Pointed(GroundViewModel vm, (string Label, string Command, TaxiRoute Preview) row)
    {
        vm.RoutePreview = RoutePreview.Of(row.Preview, row.Command);
        return Says(Assert.Single(vm.ShownRouteMarks!).Marks);
    }

    private static TaxiRoute Route(AircraftModel ac) => Assert.IsType<TaxiRoute>(OakMarkedTaxi.ViewModel(() => ac).ResolveRemainingRoute(ac));

    private static IReadOnlyList<RouteMark> Marks(AircraftModel ac)
    {
        GroundViewModel vm = OakMarkedTaxi.ViewModel(() => ac);
        Show(vm, hovered: false);
        return Assert.Single(vm.ShownRouteMarks!).Marks;
    }

    /// <summary>A view of two aircraft: one stops at E, 28R and 28L, the other is cleared for takeoff on 28R.</summary>
    private static (GroundViewModel Vm, AircraftModel Own, AircraftModel Other) TwoTaxiing()
    {
        AircraftModel own = new OakMarkedTaxi(OakMarkedTaxi.Taxi).Sent();
        AircraftModel other = new OakMarkedTaxi("TAXI D C B RWY 28R", "CTO").Sent();
        other.Callsign = "N799MK";
        return (OakMarkedTaxi.ViewModel(() => [own, other], () => AutoCrossRunwayMode.Off, []), own, other);
    }

    private static (RouteMarkKind, string?)[] Says(IReadOnlyList<RouteMark> marks) => [.. marks.Select(mark => (mark.Kind, mark.Text))];

    /// <summary>The way B runs between its 28R and 28L bars, which the route drives.</summary>
    private static double BearingOnB(RouteMark from, RouteMark to) => GeoMath.BearingTo(from.Place, to.Place);

    private static double OffAxisDeg(double a, double b) => GeoMath.AbsBearingDifference(a, b);
}
