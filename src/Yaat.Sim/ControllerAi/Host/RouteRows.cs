using System.Runtime.CompilerServices;
using Yaat.ControllerAi.Picture;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Phases.Ground;
using Yaat.Sim.Phases.Tower;

namespace Yaat.Sim.ControllerAi.Host;

/// <summary>Fills in where an aircraft is and the taxi route it is assigned.</summary>
internal static class RouteRows
{
    /// <summary>
    /// The legs of each route, built once. A route's segments never change, except that a crossing past its last bar is appended,
    /// so legs of the same count are still the route's.
    /// </summary>
    private static readonly ConditionalWeakTable<TaxiRoute, IReadOnlyList<RouteLeg>> LegsByRoute = [];

    /// <summary>
    /// Each segment's geometry, made once: legs built again for a longer route hand out the same shape, so they compare equal.
    /// </summary>
    private static readonly ConditionalWeakTable<TaxiRouteSegment, LegGeometry> GeometryBySegment = [];

    /// <summary>Where the aircraft is, by its phase.</summary>
    /// <param name="aircraft">The aircraft.</param>
    /// <returns>Its place, with the bar it holds short at.</returns>
    public static Place PlaceOf(AircraftState aircraft) =>
        new(KindOf(aircraft), (aircraft.Phases?.CurrentPhase is HoldingShortPhase { HoldShort: { } bar }) ? BarOf(bar) : null);

    /// <summary>
    /// The aircraft's assigned route. How much of it is driven is the end of the segment in progress less the straight distance
    /// from the aircraft to there.
    /// </summary>
    /// <param name="aircraft">The aircraft.</param>
    /// <param name="layout">The ground layout it is on; null when there is none.</param>
    /// <returns>Null without a route or a layout.</returns>
    public static FieldRoute? RouteOf(AircraftState aircraft, AirportGroundLayout? layout)
    {
        if ((aircraft.Ground.AssignedTaxiRoute is not { Segments.Count: > 0 } route) || (layout is null))
        {
            return null;
        }

        IReadOnlyList<RouteLeg> legs = LegsOf(route, layout);
        int driven = Math.Clamp(route.CurrentSegmentIndex, 0, legs.Count);
        double leftOfLegFt =
            (driven < legs.Count) ? GeoMath.DistanceNm(aircraft.Position, route.Segments[driven].Edge.ToNode.Position) * GeoMath.FeetPerNm : 0;
        return new FieldRoute(legs, BarsOf(route), driven, legs[Math.Min(driven, legs.Count - 1)].EndFt - leftOfLegFt);
    }

    private static PlaceKind KindOf(AircraftState aircraft) =>
        aircraft.Phases?.CurrentPhase switch
        {
            AtParkingPhase => PlaceKind.Stand,
            PushbackPhase or TugReleasePhase => PlaceKind.Pushing,
            HoldingAfterPushbackPhase => PlaceKind.HoldingAfterPush,
            TaxiingPhase => PlaceKind.Taxiing,
            FollowingPhase => PlaceKind.Following,
            HoldingInPositionPhase => PlaceKind.HoldingInPosition,
            HoldingShortPhase => PlaceKind.HoldingShort,
            CrossingRunwayPhase => PlaceKind.CrossingRunway,
            RunwayExitPhase or HoldingAfterExitPhase or ClearRunwayPhase => PlaceKind.OnRunwayExit,
            _ when !aircraft.IsOnGround => PlaceKind.Airborne,
            LineUpPhase
            or LinedUpAndWaitingPhase
            or TakeoffPhase
            or RejectedTakeoffPhase
            or RunwayHoldingPhase
            or LandingPhase
            or StopAndGoPhase
            or TouchAndGoPhase => PlaceKind.OnRunway,
            _ => PlaceKind.Other,
        };

    private static IReadOnlyList<RouteLeg> LegsOf(TaxiRoute route, AirportGroundLayout layout)
    {
        if (LegsByRoute.TryGetValue(route, out IReadOnlyList<RouteLeg>? built) && (built.Count == route.Segments.Count))
        {
            return built;
        }

        var frame = FieldFrame.Of(layout);
        var legs = new List<RouteLeg>(route.Segments.Count);
        double endNm = 0;
        foreach (TaxiRouteSegment segment in route.Segments)
        {
            endNm += segment.Edge.DistanceNm;
            LegGeometry geometry = GeometryBySegment.GetValue(segment, built => GeometryOf(built.Edge, frame));
            legs.Add(
                new RouteLeg(segment.ToNodeId, endNm * GeoMath.FeetPerNm)
                {
                    From = segment.FromNodeId,
                    LengthFt = segment.Edge.DistanceNm * GeoMath.FeetPerNm,
                    Shape = geometry.Shape,
                    CornerNode = geometry.CornerNode,
                    CornerFt = geometry.CornerFt,
                }
            );
        }

        LegsByRoute.AddOrUpdate(route, legs);
        return legs;
    }

    private static LegGeometry GeometryOf(DirectionalEdge edge, FieldFrame frame)
    {
        List<FieldPoint> shape = [.. PointsAlong(edge).Select(frame.Project)];
        return ((edge.Edge is GroundArc arc) && (arc.Corner() is { } corner))
            ? new LegGeometry(shape, corner.Node.Id, GeoMath.DistanceNm(edge.FromNode.Position, corner.Node.Position) * GeoMath.FeetPerNm)
            : new LegGeometry(shape, null, null);
    }

    /// <summary>
    /// The points the ground conflict detector walks the edge through, in the order they are driven: a fillet arc's chords, a
    /// straight edge's intermediate points.
    /// </summary>
    private static IEnumerable<LatLon> PointsAlong(DirectionalEdge edge) =>
        edge.Edge switch
        {
            GroundArc arc => InTravelOrder(ChordEnds(arc), edge, arc.Nodes[1]),
            GroundEdge { IntermediatePoints.Count: > 0 } bent => InTravelOrder(Bends(bent), edge, bent.Nodes[1]),
            _ => [edge.FromNode.Position, edge.ToNode.Position],
        };

    /// <summary>Points stored from the edge's first node to its second, turned round for a drive that starts at the second.</summary>
    private static IEnumerable<LatLon> InTravelOrder(IEnumerable<LatLon> stored, DirectionalEdge edge, GroundNode secondNode) =>
        (edge.FromNode.Id == secondNode.Id) ? stored.Reverse() : stored;

    private static IEnumerable<LatLon> ChordEnds(GroundArc arc)
    {
        CubicBezier curve = arc.ToBezier();
        for (int i = 0; i <= GroundConflictDetector.ArcClearanceSamples; i++)
        {
            (double lat, double lon) = curve.Evaluate((double)i / GroundConflictDetector.ArcClearanceSamples);
            yield return new LatLon(lat, lon);
        }
    }

    private static IEnumerable<LatLon> Bends(GroundEdge edge) =>
        [edge.Nodes[0].Position, .. edge.IntermediatePoints.Select(point => new LatLon(point.Lat, point.Lon)), edge.Nodes[1].Position];

    private static List<RouteBar> BarsOf(TaxiRoute route)
    {
        var bars = new List<RouteBar>(route.HoldShortPoints.Count);
        for (int leg = 0; leg < route.Segments.Count; leg++)
        {
            if (route.GetHoldShortAt(route.Segments[leg].ToNodeId) is { } bar)
            {
                bars.Add(new RouteBar(leg, BarOf(bar)));
            }
        }

        return bars;
    }

    private static HoldBar BarOf(HoldShortPoint bar) => new(bar.NodeId, KindOf(bar.Reason), bar.IsCleared);

    private static BarKind KindOf(HoldShortReason reason) =>
        reason switch
        {
            HoldShortReason.RunwayCrossing => BarKind.RunwayCrossing,
            HoldShortReason.DestinationRunway => BarKind.DepartureRunway,
            HoldShortReason.ExplicitHoldShort or HoldShortReason.RouteIncomplete => BarKind.Taxiway,
            _ => throw new ArgumentOutOfRangeException(nameof(reason), reason, "Not a defined HoldShortReason value"),
        };

    /// <summary>A leg's shape in its field's frame, and the corner it cuts.</summary>
    private sealed record LegGeometry(IReadOnlyList<FieldPoint> Shape, int? CornerNode, double? CornerFt);
}
