using Xunit;
using Yaat.ControllerAi.Picture;
using Yaat.Sim.ControllerAi.Host;
using Yaat.Sim.Data;
using Yaat.Sim.Data.Airport;

namespace Yaat.Sim.Tests.ControllerAi;

/// <summary>The flat geometry Yaat.Sim fills into a route's legs, on the real OAK and SFO layouts.</summary>
public class RouteLegRowsTests
{
    private const int ArcChords = 8;

    public RouteLegRowsTests()
    {
        TestVnasData.EnsureInitialized();
    }

    [Theory]
    [InlineData("OAK")]
    [InlineData("SFO")]
    public void Frame_IsCentredOnTheAirportReferencePoint_AndKeepsDistances(string airport)
    {
        AirportGroundLayout layout = Layout(airport);
        var frame = FieldFrame.Of(layout);
        (double lat, double lon) = NavigationDatabase.Instance.GetAirportPosition(airport)!.Value;
        var reference = new LatLon(lat, lon);

        Assert.Same(frame, FieldFrame.Of(layout));
        Assert.Equal(new FieldPoint(0, 0), frame.Project(reference));
        GroundNode node = layout.Nodes.Values.OrderBy(candidate => candidate.Id).First();
        FieldPoint at = frame.Project(node.Position);
        double flatFt = Math.Sqrt((at.EastFt * at.EastFt) + (at.NorthFt * at.NorthFt));
        double trueFt = GeoMath.DistanceNm(reference, node.Position) * GeoMath.FeetPerNm;
        Assert.Equal(trueFt, flatFt, trueFt * 1e-3);
    }

    [Theory]
    [InlineData("OAK")]
    [InlineData("SFO")]
    public void ArcLeg_IsTheCurvesChords_WithItsCorner_WhicheverWayItIsDriven(string airport)
    {
        AirportGroundLayout layout = Layout(airport);
        var frame = FieldFrame.Of(layout);
        GroundArc arc = layout.Arcs.First(candidate => candidate.Corner() is not null);
        GroundNode corner = arc.Corner()!.Value.Node;

        RouteLeg forward = OnlyLeg(layout, arc.Directed(arc.Nodes[0], arc.Nodes[1]));
        RouteLeg back = OnlyLeg(layout, arc.Directed(arc.Nodes[1], arc.Nodes[0]));

        IEnumerable<FieldPoint> samples = Enumerable
            .Range(0, ArcChords + 1)
            .Select(i => arc.ToBezier().Evaluate((double)i / ArcChords))
            .Select(point => frame.Project(new LatLon(point.Lat, point.Lon)));
        Assert.Equal(samples, forward.Shape);
        Assert.Equal(forward.Shape.Reverse(), back.Shape);
        Assert.Equal(frame.Project(arc.Nodes[0].Position), forward.Shape[0]);
        Assert.Equal(frame.Project(arc.Nodes[1].Position), forward.Shape[^1]);
        Assert.Equal((arc.Nodes[0].Id, arc.Nodes[1].Id), (forward.From, forward.To));
        Assert.Equal((arc.Nodes[1].Id, arc.Nodes[0].Id), (back.From, back.To));
        Assert.Equal((corner.Id, corner.Id), (forward.CornerNode, back.CornerNode));
        Assert.Equal(GeoMath.DistanceNm(arc.Nodes[0].Position, corner.Position) * GeoMath.FeetPerNm, forward.CornerFt);
        Assert.Equal(GeoMath.DistanceNm(arc.Nodes[1].Position, corner.Position) * GeoMath.FeetPerNm, back.CornerFt);
        Assert.Equal(arc.DistanceNm * GeoMath.FeetPerNm, forward.LengthFt);
    }

    [Theory]
    [InlineData("OAK")]
    [InlineData("SFO")]
    public void BentStraightLeg_GoesThroughEachBend_WhicheverWayItIsDriven(string airport)
    {
        AirportGroundLayout layout = Layout(airport);
        var frame = FieldFrame.Of(layout);
        // No committed layout keeps a bend inside a straight edge, so this one runs between three of the airport's own nodes.
        var nodes = layout.Nodes.Values.OrderBy(node => node.Id).Take(3).ToList();
        var edge = new GroundEdge
        {
            Nodes = [nodes[0], nodes[2]],
            TaxiwayName = "A",
            DistanceNm = GeoMath.DistanceNm(nodes[0].Position, nodes[2].Position),
            IntermediatePoints = [(nodes[1].Position.Lat, nodes[1].Position.Lon)],
        };

        RouteLeg forward = OnlyLeg(layout, edge.Directed(edge.Nodes[0], edge.Nodes[1]));
        RouteLeg back = OnlyLeg(layout, edge.Directed(edge.Nodes[1], edge.Nodes[0]));

        List<FieldPoint> expected =
        [
            frame.Project(edge.Nodes[0].Position),
            .. edge.IntermediatePoints.Select(point => frame.Project(new LatLon(point.Lat, point.Lon))),
            frame.Project(edge.Nodes[1].Position),
        ];
        Assert.Equal(expected, forward.Shape);
        Assert.Equal(forward.Shape.Reverse(), back.Shape);
        Assert.Null(forward.CornerNode);
        Assert.Null(forward.CornerFt);
    }

    [Theory]
    [InlineData("OAK")]
    [InlineData("SFO")]
    public void RoutedLegs_JoinEndToEnd_AndComeBackEqualWhenRebuilt(string airport)
    {
        AirportGroundLayout layout = Layout(airport);
        TaxiRoute route = RouterRoutes.StandToRunway(layout);

        IReadOnlyList<RouteLeg> legs = RowsOf(layout, route);

        Assert.Equal(route.Segments.Select(segment => (segment.FromNodeId, segment.ToNodeId)), legs.Select(leg => (leg.From, leg.To)));
        Assert.Equal(route.Segments.Select(segment => segment.Edge.DistanceNm * GeoMath.FeetPerNm), legs.Select(leg => leg.LengthFt));
        Assert.All(legs.Zip(legs.Skip(1)), pair => Assert.Equal(pair.First.Shape[^1], pair.Second.Shape[0]));

        // The same segments on another route give equal legs.
        var copy = new TaxiRoute { Segments = [.. route.Segments], HoldShortPoints = [] };
        Assert.Equal(legs, RowsOf(layout, copy));
    }

    private static AirportGroundLayout Layout(string airport) =>
        new TestAirportGroundData().GetLayout(airport) ?? throw new InvalidOperationException($"No {airport} layout in TestData");

    private static RouteLeg OnlyLeg(AirportGroundLayout layout, DirectionalEdge edge)
    {
        var segment = new TaxiRouteSegment { Edge = edge, TaxiwayName = edge.TaxiwayName };
        return Assert.Single(RowsOf(layout, new TaxiRoute { Segments = [segment], HoldShortPoints = [] }));
    }

    private static IReadOnlyList<RouteLeg> RowsOf(AirportGroundLayout layout, TaxiRoute route)
    {
        var aircraft = new AircraftState
        {
            Callsign = "N1",
            AircraftType = "B738",
            Position = route.Segments[0].Edge.FromNode.Position,
            IsOnGround = true,
        };
        aircraft.Ground.AssignedTaxiRoute = route;
        return RouteRows.RouteOf(aircraft, layout)!.Legs;
    }
}
