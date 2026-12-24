using Xunit;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Data.Airport.Pathfinding;
using Yaat.Sim.Data.Faa;

namespace Yaat.Sim.Tests.Data.Airport;

/// <summary>
/// A runway-edge bar (<see cref="GroundNode.EdgeOfRunway"/>) is used only where the route names the runway it is painted on:
/// the destination, lineup and exit-ahead pickers skip it, a crossing along the held-on runway holds at it, and an HS on a
/// route along that runway binds it. KOAK, with no crossing runways, is the unchanged control.
/// </summary>
public class RunwayEdgeHoldPickerTests(ITestOutputHelper output)
{
    /// <summary>
    /// The 28R full-length lineup bar main 840c1cdfa picks with no start side (<see cref="RouteMaterialiser.OrderFullLengthLineupBars"/>),
    /// measured on that base layout.
    /// </summary>
    private const int MainFullLengthLineupBar28R = 838;

    private static AirportGroundLayout Layout(string airportId)
    {
        TestVnasData.EnsureInitialized();
        return Assert.IsType<AirportGroundLayout>(new TestAirportGroundData().GetLayout(airportId));
    }

    private static GroundRunway Runway(AirportGroundLayout layout, string end) => layout.Runways.First(r => r.Id.Contains(end));

    private static RunwayRectangle Rect(GroundRunway runway) => RunwayCrossingDetector.BuildRunwayRectangle(runway);

    private static double AlongFt(GroundRunway runway, LatLon point)
    {
        RunwayRectangle rect = Rect(runway);
        return GeoMath.AlongTrackDistanceNm(point, new LatLon(rect.RefLat, rect.RefLon), rect.TrueHeading) * GeoMath.FeetPerNm;
    }

    private static bool OnCentreline(GroundNode node, GroundRunway runway) =>
        node.Edges.Any(e => e.IsRunwayCenterline && string.Equals(e.TaxiwayName, $"RWY{runway.Id}", StringComparison.Ordinal));

    /// <summary>The bars on <paramref name="held"/> protecting <paramref name="protectedRunway"/>, in order along <paramref name="held"/>.</summary>
    private static GroundNode[] EdgeBars(AirportGroundLayout layout, GroundRunway held, GroundRunway protectedRunway) =>
        [
            .. layout
                .Nodes.Values.Where(n =>
                    (n.Type == GroundNodeType.RunwayHoldShort)
                    && (n.EdgeOfRunway is { } on)
                    && on.Equals(held.Id)
                    && (n.RunwayId is { } protects)
                    && protects.Equals(protectedRunway.Id)
                )
                .OrderBy(n => AlongFt(held, n.Position)),
        ];

    /// <summary>
    /// A route along 1L across 28R: from the 1L centreline node just short of 28R's first bar on 1L, along 1L and off it onto
    /// the first taxiway past 28R's second bar.
    /// </summary>
    private static (GroundNode Start, string OffTaxiway, GroundNode NearBar, GroundNode FarBar) Along1LAcross28R(AirportGroundLayout layout)
    {
        GroundRunway held = Runway(layout, "1L");
        GroundRunway crossed = Runway(layout, "28R");
        GroundNode[] bars = EdgeBars(layout, held, crossed);
        Assert.Equal(2, bars.Length);
        double nearFt = AlongFt(held, bars[0].Position);
        double farFt = AlongFt(held, bars[1].Position);
        GroundNode[] centreline = [.. layout.Nodes.Values.Where(n => OnCentreline(n, held)).OrderBy(n => AlongFt(held, n.Position))];
        GroundNode start = centreline.Last(n => (n.Type != GroundNodeType.RunwayHoldShort) && (AlongFt(held, n.Position) < nearFt - 1.0));
        (GroundNode node, string taxiway) off = centreline
            .Where(n => AlongFt(held, n.Position) > farFt + 1.0)
            .SelectMany(n =>
                n.Edges.OfType<GroundEdge>()
                    .Where(e => !e.IsRunwayCenterline && !e.TaxiwayName.StartsWith("RWY", StringComparison.Ordinal))
                    .Select(e => (n, e.TaxiwayName))
            )
            .First();
        return (start, off.taxiway, bars[0], bars[1]);
    }

    private static TaxiRoute Taxi(AirportGroundLayout layout, GroundNode start, List<string> path, List<HoldShortTarget>? holdShorts)
    {
        TaxiRoute? route = TaxiPathfinder.ResolveExplicitPath(
            layout,
            fromNodeId: start.Id,
            taxiwayNames: path,
            out string? failReason,
            new ExplicitPathOptions
            {
                StartPose = null,
                OccupiedTaxiway = null,
                ImpliedLeadTaxiway = null,
                AircraftLengthFt = AircraftLength.ResolveFt("B738"),
                ExplicitHoldShorts = holdShorts,
            },
            new TaxiClass(AircraftCategory.Jet, WakeTurbulenceData.WakeClass.Large)
        );
        Assert.True(route is not null, failReason);
        return route;
    }

    private void Dump(TaxiRoute route)
    {
        output?.WriteLine($"summary={route.ToSummary()}");
        foreach (HoldShortPoint hs in route.HoldShortPoints)
        {
            output?.WriteLine($"  hold-short #{hs.NodeId} {hs.TargetName} {hs.Reason}");
        }
    }

    [Fact]
    public void Ksfo_GetRunwayHoldShortNodes_SkipsEdgeBarsByDefault()
    {
        AirportGroundLayout layout = Layout("SFO");
        Assert.Contains(layout.Nodes.Values, n => n.EdgeOfRunway is not null);
        foreach (GroundRunway runway in layout.Runways)
        {
            foreach (string end in new[] { runway.Id.End1, runway.Id.End2 })
            {
                List<GroundNode> bars = layout.GetRunwayHoldShortNodes(end);
                Assert.NotEmpty(bars);
                Assert.DoesNotContain(bars, n => n.EdgeOfRunway is not null);
            }
        }
    }

    [Fact]
    public void Ksfo_GetRunwayHoldShortNodes_NamedRunway_IncludesItsEdgeBars()
    {
        AirportGroundLayout layout = Layout("SFO");
        GroundRunway held = Runway(layout, "1L");
        GroundRunway crossed = Runway(layout, "28R");
        List<GroundNode> bars = layout.GetRunwayHoldShortNodes("28R", [held.Id]);
        GroundNode[] edgeBars = [.. bars.Where(n => n.EdgeOfRunway is not null)];
        Assert.Equal(2, edgeBars.Length);
        Assert.All(edgeBars, n => Assert.Equal(held.Id, n.EdgeOfRunway));
        Assert.Equal(EdgeBars(layout, held, crossed).Select(n => n.Id).Order(), edgeBars.Select(n => n.Id).Order());
        Assert.Equal(layout.GetRunwayHoldShortNodes("28R").Count, bars.Count - 2);
    }

    [Fact]
    public void Ksfo_TaxiAutoTo28R_NeverEndsAtAnEdgeBar()
    {
        AirportGroundLayout layout = Layout("SFO");
        GroundNode[] edgeBars28R = [.. layout.Nodes.Values.Where(n => (n.EdgeOfRunway is not null) && (n.RunwayId is { } id) && id.Contains("28R"))];
        Assert.NotEmpty(edgeBars28R);

        // Starts on the taxiways nearest each of 28R's edge bars: the aircraft the edge bars would tempt.
        GroundNode[] starts =
        [
            .. edgeBars28R
                .Select(bar =>
                    layout
                        .Nodes.Values.Where(n =>
                            (n.Type != GroundNodeType.RunwayHoldShort)
                            && n.Edges.Any(e => !e.IsRunwayCenterline)
                            && !n.Edges.Any(e => e.IsRunwayCenterline)
                        )
                        .MinBy(n => GeoMath.DistanceNm(n.Position, bar.Position))!
                )
                .DistinctBy(n => n.Id),
        ];
        int routed = 0;
        foreach (GroundNode start in starts)
        {
            TaxiRoute? route = TaxiPathfinder.FindRunwayRoute(layout, start, "28R", AircraftCategory.Jet, WakeTurbulenceData.WakeClass.Large);
            if (route is null)
            {
                output?.WriteLine($"start #{start.Id}: no route");
                continue;
            }

            Dump(route);
            routed++;
            GroundNode last = layout.Nodes[route.Segments[^1].ToNodeId];
            Assert.Null(last.EdgeOfRunway);
            Assert.DoesNotContain(
                route.HoldShortPoints,
                hs => (hs.Reason == HoldShortReason.DestinationRunway) && (layout.Nodes[hs.NodeId].EdgeOfRunway is not null)
            );
        }

        Assert.True(routed > 0, "no start routed to 28R");
        List<GroundNode>? ordered = RouteMaterialiser.OrderFullLengthLineupBars(
            layout.AirportId,
            "28R",
            null,
            layout.GetRunwayHoldShortNodes("28R"),
            null
        );
        Assert.NotNull(ordered);
        Assert.Equal(MainFullLengthLineupBar28R, ordered[0].Id);
    }

    [Fact]
    public void Ksfo_TaxiAlong1LAcross28R_HoldsShortOf28RAtTheEdgeBar()
    {
        AirportGroundLayout layout = Layout("SFO");
        (GroundNode start, string offTaxiway, GroundNode nearBar, GroundNode farBar) = Along1LAcross28R(layout);
        TaxiRoute route = Taxi(layout, start, ["1L", offTaxiway], null);
        Dump(route);
        HoldShortPoint hold = Assert.Single(route.HoldShortPoints, hs => (hs.NodeId == nearBar.Id) || (hs.NodeId == farBar.Id));
        Assert.Equal(nearBar.Id, hold.NodeId);
        Assert.Equal(HoldShortReason.RunwayCrossing, hold.Reason);
    }

    [Fact]
    public void Ksfo_HsOnARouteAlong1L_BindsTheEdgeBar()
    {
        AirportGroundLayout layout = Layout("SFO");
        (GroundNode start, string offTaxiway, GroundNode nearBar, GroundNode _) = Along1LAcross28R(layout);
        TaxiRoute route = Taxi(layout, start, ["1L", offTaxiway], [HoldShortTarget.Parse("28R")]);
        Dump(route);
        HoldShortPoint hold = Assert.Single(route.HoldShortPoints, hs => hs.Reason == HoldShortReason.ExplicitHoldShort);
        Assert.Equal(nearBar.Id, hold.NodeId);
    }

    [Fact]
    public void Koak_Pickers_Unchanged()
    {
        AirportGroundLayout layout = Layout("OAK");
        Assert.DoesNotContain(layout.Nodes.Values, n => n.EdgeOfRunway is not null);
        RunwayIdentifier[] all = [.. layout.Runways.Select(r => r.Id)];
        foreach (GroundRunway runway in layout.Runways)
        {
            List<GroundNode> bars = layout.GetRunwayHoldShortNodes(runway.Id.End1);
            Assert.Equal(bars.Select(n => n.Id), layout.GetRunwayHoldShortNodes(runway.Id.End1, all).Select(n => n.Id));
            Assert.Equal(
                [
                    .. layout
                        .Nodes.Values.Where(n => (n.Type == GroundNodeType.RunwayHoldShort) && (n.RunwayId is { } id) && id.Contains(runway.Id.End1))
                        .Select(n => n.Id),
                ],
                bars.Select(n => n.Id)
            );
        }
    }
}
