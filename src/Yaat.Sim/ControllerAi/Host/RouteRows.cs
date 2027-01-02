using System.Runtime.CompilerServices;
using Yaat.ControllerAi.Picture;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Phases.Ground;
using Yaat.Sim.Phases.Tower;

namespace Yaat.Sim.ControllerAi.Host;

/// <summary>Fills in where an aircraft is and the taxi route it drives.</summary>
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

    /// <summary>The number each assigned route was given when it was first seen.</summary>
    private static readonly ConditionalWeakTable<TaxiRoute, RouteNumber> Numbers = [];

    private static int _lastNumber;

    /// <summary>Where the aircraft is, by its phase.</summary>
    /// <param name="aircraft">The aircraft.</param>
    /// <returns>Its place, with the bar it holds short at.</returns>
    public static Place PlaceOf(AircraftState aircraft) =>
        new(
            KindOf(aircraft),
            (aircraft.Phases?.CurrentPhase is HoldingShortPhase { HoldShort: { } bar })
                ? BarOf(bar, aircraft.Ground.Layout?.Nodes.GetValueOrDefault(bar.NodeId))
                : null
        );

    /// <summary>
    /// The number of the route the aircraft is assigned: the same for as long as it keeps that route, however far it drives it or
    /// a crossing extends it. Numbers differ between runs, so they are only ever compared for equality.
    /// </summary>
    /// <param name="aircraft">The aircraft.</param>
    /// <returns>0 without a route.</returns>
    public static int NumberOf(AircraftState aircraft) => NumberOf(aircraft.Ground.AssignedTaxiRoute);

    /// <summary>The number of an assigned route, as <see cref="NumberOf(AircraftState)"/> gives it.</summary>
    /// <param name="assigned">The route; null for none.</param>
    /// <returns>0 for none.</returns>
    public static int NumberOf(TaxiRoute? assigned) =>
        (assigned is null) ? 0 : Numbers.GetValue(assigned, _ => new RouteNumber(Interlocked.Increment(ref _lastNumber))).Value;

    /// <summary>
    /// Whether the aircraft is on a runway to land, roll out, line up or take off, by its phase. One that has left the runway and
    /// stands on its exit is not.
    /// </summary>
    /// <param name="aircraft">The aircraft.</param>
    /// <returns>True while it uses a runway.</returns>
    public static bool UsesARunway(AircraftState aircraft) =>
        aircraft.Phases?.CurrentPhase
            is LandingPhase
                or HelicopterLandingPhase
                or TouchAndGoPhase
                or StopAndGoPhase
                or LowApproachPhase
                or LineUpPhase
                or LinedUpAndWaitingPhase
                or TakeoffPhase
                or RejectedTakeoffPhase
                or RunwayExitPhase { IsOnCenterline: true };

    /// <summary>The route the aircraft drives (<see cref="FollowingPhase.DrivenRouteOf"/>), from where it is.</summary>
    /// <param name="aircraft">The aircraft.</param>
    /// <param name="layout">The ground layout it is on; null when there is none.</param>
    /// <returns>Null without a route or a layout.</returns>
    public static FieldRoute? RouteOf(AircraftState aircraft, AirportGroundLayout? layout)
    {
        if ((FollowingPhase.DrivenRouteOf(aircraft) is not { Segments.Count: > 0 } route) || (layout is null))
        {
            return null;
        }

        return RowOf(route, route.CurrentSegmentIndex, aircraft.Position, layout) with
        {
            StartsInSeconds = IsStopped(aircraft) ? null : 0.0,
            StartBarAhead = IsStartBarAhead(aircraft, route, layout),
        };
    }

    /// <summary>
    /// Whether the bar at the route's start node is uncleared, or is a crossing's near bar with the aircraft's tail not yet past the far
    /// one (<see cref="RunwayTailClearance.CrossingFromStart"/>).
    /// </summary>
    private static bool IsStartBarAhead(AircraftState aircraft, TaxiRoute route, AirportGroundLayout layout) =>
        (route.HoldAtStart() is { } bar)
        && (bar.IsCleared ? (RunwayTailClearance.CrossingFromStart(aircraft, route, layout) is not null) : (route.CurrentSegmentIndex <= 0));

    /// <summary>A route to keep, none of it driven, with nothing said of where its aircraft is.</summary>
    /// <param name="route">The route.</param>
    /// <param name="layout">The ground layout the route is on.</param>
    /// <returns>The route.</returns>
    public static FieldRoute NotDriven(TaxiRoute route, AirportGroundLayout layout) => new(LegsOf(route, layout), BarsOf(route), 0, 0);

    /// <summary>
    /// A route the aircraft would drive from where it is, none of it driven and nothing said of when it starts. One with no segments,
    /// for an aircraft that already stands where it goes, has no legs.
    /// </summary>
    /// <param name="route">The route.</param>
    /// <param name="position">Where the aircraft is.</param>
    /// <param name="layout">The ground layout the route is on.</param>
    /// <returns>The route.</returns>
    public static FieldRoute CandidateOf(TaxiRoute route, LatLon position, AirportGroundLayout layout) => RowOf(route, 0, position, layout);

    /// <summary>
    /// A route as seen from a position, with nothing said of when it is driven. How much of it is driven is the end of the segment in
    /// progress less the straight distance from the position to there.
    /// </summary>
    /// <param name="route">The route.</param>
    /// <param name="segment">The index of the segment in progress; the segment count or more on a finished route.</param>
    /// <param name="position">Where the aircraft is.</param>
    /// <param name="layout">The ground layout the route is on.</param>
    /// <returns>The route.</returns>
    private static FieldRoute RowOf(TaxiRoute route, int segment, LatLon position, AirportGroundLayout layout)
    {
        IReadOnlyList<RouteLeg> legs = LegsOf(route, layout);
        int driven = Math.Clamp(segment, 0, legs.Count);
        if (driven == legs.Count)
        {
            return new FieldRoute(legs, BarsOf(route), driven, (legs.Count == 0) ? 0 : legs[^1].EndFt);
        }

        DirectionalEdge edge = route.Segments[driven].Edge;
        double leftOfLegFt = FeetBetween(position, edge.ToNode.Position);
        return new FieldRoute(legs, BarsOf(route), driven, legs[driven].EndFt - leftOfLegFt)
        {
            LegLeftFt = leftOfLegFt,
            CornerLeftFt = (CornerOf(edge) is { } corner) ? FeetBetween(position, corner.Position) : null,
        };
    }

    /// <summary>
    /// Whether the aircraft yields by itself only to keep its distance from the one ahead in its line, and rolls on.
    /// </summary>
    /// <param name="aircraft">The aircraft.</param>
    /// <returns>False for one that yields to nobody, and for one stopped in the line.</returns>
    public static bool RollsInTrail(AircraftState aircraft) =>
        !string.IsNullOrEmpty(aircraft.Ground.AutoYieldTarget) && aircraft.Ground.AutoYieldIsFollowing && PictureBuilder.IsRolling(aircraft);

    /// <summary>Whether something holds the aircraft where it is, so that nothing says when it drives on.</summary>
    private static bool IsStopped(AircraftState aircraft) =>
        (aircraft.Ground.Hold is not null)
        || (!string.IsNullOrEmpty(aircraft.Ground.AutoYieldTarget) && !RollsInTrail(aircraft))
        || (PictureBuilder.UnlabelledWaitsOf(aircraft).Count > 0)
        || (aircraft.Phases?.CurrentPhase is HoldingShortPhase);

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
        var area = MovementAreaClassification.For(layout);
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
                    EndsOffMovementArea = IsOffMovementArea(segment.Edge.ToNode, area),
                    CornerOffMovementArea = (CornerOf(segment.Edge) is { } corner) && IsOffMovementArea(corner, area),
                }
            );
        }

        LegsByRoute.AddOrUpdate(route, legs);
        return legs;
    }

    /// <summary>
    /// Whether no movement-area taxiway or runway passes the node. A curve is no evidence: one into a ramp lane carries both names as far
    /// as its end inside the ramp.
    /// </summary>
    private static bool IsOffMovementArea(GroundNode node, MovementAreaClassification area) =>
        !node.Edges.OfType<GroundEdge>().Any(edge => area.IsMovementArea(edge.TaxiwayName));

    private static LegGeometry GeometryOf(DirectionalEdge edge, FieldFrame frame)
    {
        List<FieldPoint> shape = [.. PointsAlong(edge).Select(frame.Project)];
        return (CornerOf(edge) is { } corner)
            ? new LegGeometry(shape, corner.Id, FeetBetween(edge.FromNode.Position, corner.Position))
            : new LegGeometry(shape, null, null);
    }

    /// <summary>The corner a fillet arc cuts; null for a straight edge, and for an arc that cuts none.</summary>
    private static GroundNode? CornerOf(DirectionalEdge edge) => ((edge.Edge is GroundArc arc) && (arc.Corner() is { } corner)) ? corner.Node : null;

    private static double FeetBetween(LatLon from, LatLon to) => GeoMath.DistanceNm(from, to) * GeoMath.FeetPerNm;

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
            GroundNode node = route.Segments[leg].Edge.ToNode;
            if (route.HoldAtSegmentEnd(leg) is { } bar)
            {
                bars.Add(new RouteBar(leg, BarOf(bar, node)));
            }
        }

        return bars;
    }

    private static HoldBar BarOf(HoldShortPoint bar, GroundNode? node) => new(bar.NodeId, KindOf(bar, node), bar.IsCleared);

    /// <summary>
    /// What the bar protects. An explicit hold short at a runway's bar is told as any other until it is cleared; from then on it is a
    /// crossing the aircraft has yet to make.
    /// </summary>
    private static BarKind KindOf(HoldShortPoint bar, GroundNode? node) =>
        bar.Reason switch
        {
            HoldShortReason.ExplicitHoldShort when bar.IsCleared && (node?.RunwayId is not null) => BarKind.RunwayCrossing,
            HoldShortReason.RunwayCrossing => BarKind.RunwayCrossing,
            HoldShortReason.DestinationRunway => BarKind.DepartureRunway,
            HoldShortReason.ExplicitHoldShort or HoldShortReason.RouteIncomplete => BarKind.Taxiway,
            _ => throw new ArgumentOutOfRangeException(nameof(bar), bar.Reason, "Not a defined HoldShortReason value"),
        };

    private sealed record RouteNumber(int Value);

    /// <summary>A leg's shape in its field's frame, and the corner it cuts.</summary>
    private sealed record LegGeometry(IReadOnlyList<FieldPoint> Shape, int? CornerNode, double? CornerFt);
}
