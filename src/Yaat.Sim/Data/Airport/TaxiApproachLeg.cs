using Microsoft.Extensions.Logging;

namespace Yaat.Sim.Data.Airport;

/// <summary>
/// Bridges the gap between where an aircraft actually stands and where its resolved taxi route starts.
/// The pathfinder only walks graph edges, so a route begins at the node nearest the aircraft — which can be
/// a hundred feet away: a plain <c>PUSH</c> leaves an aircraft out on the apron ahead of the ramp node its
/// route picks up from, and the first segment is then a fillet arc the aircraft is not on. Nothing drove it
/// there, so the navigator's arc playback writes it onto the arc start in one tick.
///
/// <para>The leg is the drive the pilot would actually make: apron transit is the pilot's discretion in
/// coordination with ramp control (7110.65 §3-7-2 NOTE 2 — ATC approval is required only to enter the
/// movement area, AIM 4-3-18.a.1) and the apron is aircraft-usable pavement (AIM 2-3-4.c.2). It is a
/// <see cref="VirtualNode"/> segment named RAMP, exactly as <see cref="RampLaneReposition"/> builds its cut, so
/// the navigator, hold-short annotation, snapshots and the client overlay need nothing special and the
/// clearance readback is unchanged.</para>
///
/// <para>A free-space leg is bounded by <see cref="RampLaneReposition.MaxCrossingFt"/>, except where it runs along the
/// straight taxi edge or the taxi fillet arc the aircraft is on, ending at the bar that edge or arc ends at: an aircraft
/// stopped mid-way along a long taxiway edge, or rounding the fillet onto a runway bar's taxiway, follows the painted
/// centreline it is on, so the leg there carries no length bound.</para>
/// </summary>
public static class TaxiApproachLeg
{
    private static readonly ILogger Log = SimLog.CreateLogger("TaxiApproachLeg");

    /// <summary>Beyond this the node is not "on the way" — a node abeam or behind is left to pure pursuit.</summary>
    private const double MaxOffRouteBearingDeg = 90.0;

    /// <summary>
    /// Cross-track over remaining along-track: up to this ratio the line is intercepted at atan(0.5) ≈ 27°, so
    /// pure pursuit closes onto it before the segment ends.
    /// </summary>
    private const double MaxOffLineRatio = 0.5;

    /// <summary>
    /// How close (deg) the aircraft's own heading must be to the runway centerline it is standing on — in
    /// either direction of that edge — for the drive to count as a roll along the runway rather than a move
    /// across the pavement beside it.
    /// </summary>
    private const double AlongRunwayToleranceDeg = 15.0;

    /// <summary>
    /// Runway width (ft) used when the layout's runway record carries none — the same 150 ft default
    /// <see cref="GeoJsonParser"/> falls back to when nav data supplies no width for the runway.
    /// </summary>
    private const double DefaultRunwayWidthFt = 150.0;

    /// <summary>
    /// The route with a free-space leg from <paramref name="position"/> to its start node prepended, or
    /// <paramref name="route"/> unchanged when any guard refuses:
    /// <list type="number">
    /// <item>the route has segments to start from at all;</item>
    /// <item>the aircraft is more than <see cref="AirportGroundLayout.AtNodeToleranceFt"/> from that node — closer
    /// than that it is standing on it and there is nothing to drive;</item>
    /// <item>the node is not a holding position the aircraft is waiting at or already over. The route must not hold
    /// short at a taxiway holding position on the node, and a runway bar on the node is refused unless the aircraft
    /// stands on the straight taxi edge or taxi fillet arc leading to it (<see cref="OccupiedTaxiEdgeLeadingTo"/>), behind the node along the
    /// route's first leg, and behind its painted stop along that edge: its centre more than half
    /// <paramref name="aircraftLengthFt"/> plus <see cref="Phases.Ground.GroundNavigator.SetBackStopMarginFt"/> behind the
    /// node along the edge. A TAXI starts the route on a bar's node from anywhere on a bar-ended edge, so an aircraft hundreds
    /// of feet out is driven to it, and the bar, now the leg's far end, gets its usual half-fuselage setback (AIM
    /// 2-3-5.a.1). Nearer than that the aircraft is waiting at the bar or has its nose over the marking, and
    /// <see cref="Phases.Ground.TaxiingPhase"/> holds it at the bar by the real node id;</item>
    /// <item>the node lies within <see cref="MaxOffRouteBearingDeg"/> of the route's own departure bearing, or the
    /// aircraft sits close enough to the first segment's own line for pure pursuit to converge onto it —
    /// <see cref="MaxOffLineRatio"/> of the segment's length still ahead of the aircraft. A node behind the aircraft
    /// with the route continuing ahead means it has already driven past the start, and pure pursuit converges onto
    /// the line from where it is — but only while the line is within reach: an aircraft stopped well abeam a short
    /// lane's start cannot close the cross-track inside that segment, so the leg is prepended and driven instead;</item>
    /// <item>the drive is short enough (<see cref="RampLaneReposition.MaxCrossingFt"/>) and crosses no runway
    /// centerline — a free-space leg follows no painted line and is not obstacle-aware. A roll ALONG the
    /// runway the aircraft is ON (<see cref="AlongRunwayBoundFt"/>) is the exception: it is bounded by that
    /// runway's own length instead, and the centerline rule does not apply because the aircraft is not crossing
    /// a runway, it is on one, with the centerline as its guide. A leg along the taxiway the aircraft is ON
    /// (<see cref="OccupiedTaxiEdgeLeadingTo"/>) is the other: it follows that taxiway's painted centreline to the
    /// start node, so the length bound is waived, while the runway-centerline rule still applies.</item>
    /// </list>
    /// </summary>
    /// <param name="layout">The airport's ground layout.</param>
    /// <param name="position">Where the aircraft stands.</param>
    /// <param name="heading">The aircraft's true heading.</param>
    /// <param name="route">The resolved graph route.</param>
    /// <param name="aircraftLengthFt">The aircraft's fuselage length (ft), which places it against a runway bar on the start node.</param>
    public static TaxiRoute Prepend(AirportGroundLayout layout, LatLon position, TrueHeading heading, TaxiRoute route, double aircraftLengthFt)
    {
        if (route.Segments.Count == 0)
        {
            Log.ApproachLegNoLegTheRouteHas();
            return route;
        }

        GroundNode from = route.Segments[0].Edge.FromNode;
        double distFt = GeoMath.DistanceNm(position, from.Position) * GeoMath.FeetPerNm;

        var pose = new Pose(position, heading, aircraftLengthFt);
        string? refusal = Refusal(layout, pose, route, from, distFt);
        if (refusal is not null)
        {
            Log.ApproachLegNoLegToNodeFt(from.Id, distFt, refusal);
            return route;
        }

        TaxiRouteSegment leg = VirtualNode.CreateSegment(VirtualNode.Create(position.Lat, position.Lon), from, "RAMP");
        Log.ApproachLegPrependedFtFreeSpaceLeg(distFt, from.Id);

        var led = new TaxiRoute
        {
            Segments = [leg, .. route.Segments],
            HoldShortPoints = route.HoldShortPoints,
            Warnings = route.Warnings,
            ImpliedLanes = route.ImpliedLanes,
            ClearanceTaxiways = route.ClearanceTaxiways,
            MandatoryConnectorCount = route.MandatoryConnectorCount,
            DestinationParking = route.DestinationParking,
            DestinationSpot = route.DestinationSpot,
            DestinationParkingArea = route.DestinationParkingArea,
            // The leg is one more segment ahead of the spot line-up's pull.
            SpotLineUpPullFromSegment = route.SpotLineUpPullFromSegment + 1,
        };

        // A bar the route started on is now reached by the leg, so a stamp made for a start on it matches no pass any more.
        led.StampExitPasses(layout);
        return led;
    }

    /// <summary>Where the aircraft stands, which way it points, and its fuselage length (ft).</summary>
    private readonly record struct Pose(LatLon Position, TrueHeading Heading, double LengthFt);

    /// <summary>The guard that refuses the leg, or null when the drive to the route's start node is a legitimate one.</summary>
    private static string? Refusal(AirportGroundLayout layout, Pose pose, TaxiRoute route, GroundNode from, double distFt)
    {
        if (distFt <= AirportGroundLayout.AtNodeToleranceFt)
        {
            return "the aircraft is already at the node";
        }

        LatLon position = pose.Position;
        IGroundEdge? occupied = OccupiedTaxiEdgeLeadingTo(layout, position, from);
        if (HoldingPositionRefusal(pose, route, from, EdgeLeadingToBar(layout, pose, from, occupied), distFt) is { } atHoldingPosition)
        {
            return atHoldingPosition;
        }

        // An aircraft mid-way along a straight taxi edge has passed neither end of it, so a route leaving an end of that edge
        // by another edge is driven to, however sharply it turns there. A route running along the edge itself is the
        // past-the-start case: the aircraft is already on its first segment, and pure pursuit closes onto it.
        bool leavesOccupiedEdgeEnd = (occupied is not null) && !ReferenceEquals(route.Segments[0].Edge.Edge, occupied);
        if (!leavesOccupiedEdgeEnd && (PastStartRefusal(position, route, from) is { } pastStart))
        {
            return pastStart;
        }

        if (AlongRunwayBoundFt(layout, position, pose.Heading, from) is { } runwayLengthFt)
        {
            return distFt > runwayLengthFt ? $"the roll along the runway is {distFt:F0} ft, beyond the runway's own {runwayLengthFt:F0} ft" : null;
        }

        if (FreeSpaceBoundRefusal(occupied, from, distFt) is { } beyondBound)
        {
            return beyondBound;
        }

        return layout.RunwayCenterlineBetween(position, from.Position) ? "a runway centerline lies between" : null;
    }

    /// <summary>
    /// The refusal for a start node that is a holding position the aircraft is waiting at or already over, or null. A
    /// taxiway hold-short on the node always refuses. A runway bar on the node refuses unless the aircraft is on
    /// <paramref name="occupied"/>, the straight taxi edge or taxi fillet arc leading to it, or the runway centreline edge leading to a
    /// runway-edge bar ahead on the runway it stands on (<see cref="EdgeLeadingToBar"/>), behind the node along the route's
    /// first leg's departure bearing, and behind its painted stop along that edge or arc: its centre more than half its length
    /// plus <see cref="Phases.Ground.GroundNavigator.SetBackStopMarginFt"/> behind the node along it
    /// (<see cref="BehindBarAlongEdgeFt"/>), where the leg ends at the bar and the bar's stop is set back half a fuselage. The
    /// distance is taken along the edge or arc, not the first leg, so a bar at a bend does not shorten it by the bend's cosine.
    /// An aircraft ahead of the node along the first leg's bearing has already passed the bar the route leaves by.
    /// </summary>
    private static string? HoldingPositionRefusal(Pose pose, TaxiRoute route, GroundNode from, IGroundEdge? occupied, double distFt)
    {
        HoldShortPoint? hold = route.GetHoldShortAt(from.Id);
        bool runwayBar = (from.Type == GroundNodeType.RunwayHoldShort) && ((hold is null) || !TaxiRoute.IsTaxiwayClassHoldShort(hold));
        if (!runwayBar)
        {
            return hold is not null ? "the route starts at a holding position" : null;
        }

        if (occupied is null)
        {
            return "the route starts at a runway holding position the aircraft is not on the taxi edge to";
        }

        double paintedStopFt = (pose.LengthFt / 2.0) + Phases.Ground.GroundNavigator.SetBackStopMarginFt;
        var firstLeg = new TrueHeading(route.Segments[0].Edge.DepartureBearing);
        double alongFt = GeoMath.AlongTrackDistanceNm(pose.Position, from.Position, firstLeg) * GeoMath.FeetPerNm;
        double behindFt = BehindBarAlongEdgeFt(pose.Position, from, occupied);
        if ((alongFt < 0.0) && (behindFt > paintedStopFt))
        {
            LogBarBehind(from.Id, distFt, occupied.TaxiwayName, behindFt, paintedStopFt);
            return null;
        }

        return $"the route starts at a runway holding position {distFt:F0} ft away, {alongFt:F0} ft along the first leg from it and "
            + $"{behindFt:F0} ft behind it along the edge or arc, not behind its {paintedStopFt:F0} ft painted stop";
    }

    /// <summary>
    /// The edge a runway bar on <paramref name="from"/> is judged along (<see cref="HoldingPositionRefusal"/>): <paramref name="occupied"/>,
    /// the taxi edge or fillet arc leading to it, else the runway centreline edge leading to a runway-edge bar ahead on the runway the
    /// aircraft stands on (<see cref="OccupiedRunwayEdgeLeadingTo"/>).
    /// </summary>
    private static IGroundEdge? EdgeLeadingToBar(AirportGroundLayout layout, Pose pose, GroundNode from, IGroundEdge? occupied) =>
        occupied ?? OccupiedRunwayEdgeLeadingTo(layout, pose, from);

    /// <summary>
    /// The runway centreline edge the aircraft stands on (<see cref="AirportGroundLayout.FindOccupiedRunwayCenterlineEdge"/>) when
    /// <paramref name="from"/> is a runway-edge bar painted on that runway (<see cref="GroundNode.EdgeOfRunway"/>), is one end of that
    /// edge, and lies within <see cref="MaxOffRouteBearingDeg"/> of the aircraft's heading: the route starts at the bar ahead on the
    /// runway the aircraft stands on, and the leg rolls along the centreline to it. Null otherwise, and for a bar behind the aircraft.
    /// </summary>
    private static GroundEdge? OccupiedRunwayEdgeLeadingTo(AirportGroundLayout layout, Pose pose, GroundNode from)
    {
        if (from.EdgeOfRunway is not { } paintedOn)
        {
            return null;
        }

        GroundEdge? edge = layout.FindOccupiedRunwayCenterlineEdge(pose.Position, paintedOn.End1);
        bool onPaintedRunway = (edge is not null) && EndsAt(edge, from) && (edge.MatchesRunway(paintedOn.End1) || edge.MatchesRunway(paintedOn.End2));
        double offHeadingDeg = GeoMath.AbsBearingDifference(pose.Heading.Degrees, GeoMath.BearingTo(pose.Position, from.Position));
        return (onPaintedRunway && (offHeadingDeg <= MaxOffRouteBearingDeg)) ? edge : null;
    }

    private static void LogBarBehind(int nodeId, double distFt, string taxiway, double behindFt, double stopFt) =>
        Log.ApproachLegRunwayBarIsFtAway(nodeId, distFt, taxiway, behindFt, stopFt);

    /// <summary>
    /// How far (ft) <paramref name="position"/> lies behind <paramref name="bar"/> along <paramref name="occupied"/>. Along a
    /// straight edge it is the along-track distance from the position to the bar on the bearing from the edge's other node to
    /// the bar, positive when the position is before the bar; along a fillet arc it is the distance along the curve from the
    /// bar to the position's nearest point on it (<see cref="GroundArc.Locate"/>).
    /// </summary>
    internal static double BehindBarAlongEdgeFt(LatLon position, GroundNode bar, IGroundEdge occupied)
    {
        if (occupied is GroundArc arc)
        {
            return arc.Locate(bar, position).AlongFt;
        }

        var towardTheBar = new TrueHeading(GeoMath.BearingTo(occupied.OtherNode(bar).Position, bar.Position));
        return -GeoMath.AlongTrackDistanceNm(position, bar.Position, towardTheBar) * GeoMath.FeetPerNm;
    }

    /// <summary>
    /// The refusal for a drive beyond <see cref="RampLaneReposition.MaxCrossingFt"/>, or null when the drive is inside
    /// that bound or runs along <paramref name="occupied"/>, the taxiway edge or arc the aircraft is on that leads to
    /// <paramref name="from"/> (<see cref="OccupiedTaxiEdgeLeadingTo"/>), which waives it.
    /// </summary>
    private static string? FreeSpaceBoundRefusal(IGroundEdge? occupied, GroundNode from, double distFt)
    {
        if (distFt <= RampLaneReposition.MaxCrossingFt)
        {
            return null;
        }

        if (occupied is null)
        {
            return $"the drive is {distFt:F0} ft, beyond the {RampLaneReposition.MaxCrossingFt:F0} ft free-space bound";
        }

        if (Log.IsEnabled(LogLevel.Debug))
        {
            Log.ApproachLegFtLegPastTheFt(
                distFt,
                RampLaneReposition.MaxCrossingFt,
                occupied.TaxiwayName,
                occupied.Nodes[0].Id,
                occupied.Nodes[1].Id,
                from.Id
            );
        }
        return null;
    }

    /// <summary>
    /// The straight taxi edge the aircraft is on (<see cref="AirportGroundLayout.FindOccupiedTaxiEdge"/>) when
    /// <paramref name="from"/> is one of that edge's endpoints, else null. The leg to <paramref name="from"/> then follows
    /// the painted centreline the aircraft is already on, however long the edge (issue #880: an aircraft mid-B at SFO,
    /// 600 ft from the next node). The endpoint is usually the one ahead; it is the one behind when the route from the
    /// node ahead would reverse back over this edge, and the aircraft turns about on the taxiway instead.
    /// <para>
    /// Off every straight edge, a <paramref name="from"/> that is a runway bar is led to by the taxi fillet arc the aircraft is
    /// on (<see cref="AirportGroundLayout.FindOccupiedFilletArc"/>) when that arc ends at the bar, so an aircraft rounding the
    /// corner onto the bar's taxiway is driven to the bar's painted stop like one on a straight approach edge. An arc ending
    /// at another node short of the bar is not followed.
    /// </para>
    /// </summary>
    public static IGroundEdge? OccupiedTaxiEdgeLeadingTo(AirportGroundLayout layout, LatLon position, GroundNode from)
    {
        if (layout.FindOccupiedTaxiEdge(position) is { } occupied)
        {
            return EndsAt(occupied, from) ? occupied : null;
        }

        bool toARunwayBar = from.Type == GroundNodeType.RunwayHoldShort;
        return (toARunwayBar && (layout.FindOccupiedFilletArc(position) is { } arc) && EndsAt(arc, from)) ? arc : null;
    }

    private static bool EndsAt(IGroundEdge edge, GroundNode node) => (edge.Nodes[0] == node) || (edge.Nodes[1] == node);

    /// <summary>
    /// The refusal for an aircraft that has already driven past the route's start node, or null when it has not.
    /// A node more than <see cref="MaxOffRouteBearingDeg"/> off the route's departure bearing is behind the
    /// aircraft; it is refused as "past it" while the aircraft is beyond the first segment's end, or close enough
    /// to the segment's line — within <see cref="MaxOffLineRatio"/> of the length still ahead of it — for pure
    /// pursuit to converge onto it. Further abeam than that, the leg is driven instead.
    /// </summary>
    /// <param name="position">Where the aircraft stands.</param>
    /// <param name="route">The resolved graph route.</param>
    /// <param name="from">The route's start node.</param>
    /// <returns>The refusal, or null.</returns>
    private static string? PastStartRefusal(LatLon position, TaxiRoute route, GroundNode from)
    {
        double departureBearingDeg = route.Segments[0].Edge.DepartureBearing;
        double offRouteDeg = GeoMath.AbsBearingDifference(GeoMath.BearingTo(position, from.Position), departureBearingDeg);
        if (offRouteDeg <= MaxOffRouteBearingDeg)
        {
            return null;
        }

        var departureHeading = new TrueHeading(departureBearingDeg);
        double crossTrackFt = Math.Abs(GeoMath.SignedCrossTrackDistanceNm(position, from.Position, departureHeading)) * GeoMath.FeetPerNm;
        double alongTrackFt = GeoMath.AlongTrackDistanceNm(position, from.Position, departureHeading) * GeoMath.FeetPerNm;
        double remainingAlongFt = (route.Segments[0].Edge.DistanceNm * GeoMath.FeetPerNm) - alongTrackFt;
        if (remainingAlongFt <= 0.0)
        {
            return $"the node is {offRouteDeg:F0}° off the route's departure bearing — the aircraft is past it, "
                + $"{-remainingAlongFt:F0} ft beyond the first segment's end";
        }

        if (crossTrackFt <= (MaxOffLineRatio * remainingAlongFt))
        {
            return $"the node is {offRouteDeg:F0}° off the route's departure bearing — the aircraft is past it, "
                + $"{crossTrackFt:F0} ft abeam the line with {remainingAlongFt:F0} ft of the first segment left";
        }

        return null;
    }

    /// <summary>
    /// The length bound (ft) for a roll along the runway the aircraft is ON, or null when the drive to
    /// <paramref name="from"/> is not one. Three tests, all of which must hold: the node carries a
    /// runway-centerline edge whose runway the layout knows, the aircraft lies within half that runway's width
    /// of the centerline's own line, and its <paramref name="heading"/> is within
    /// <see cref="AlongRunwayToleranceDeg"/> of that centerline in either direction.
    ///
    /// <para>This is the landing rollout — the route starts at the runway-exit fillet ahead and the aircraft is
    /// still on the runway behind it, rolling out to exit it (7110.65 §3-10-9 RUNWAY EXITING a and NOTE 1;
    /// AIM 4-3-21.a and b) — so the apron-length bound and the no-crossing rule, both written for a drive across
    /// open pavement, would refuse the one leg the aircraft is certain to be able to make. Bearing to the node is
    /// not enough on its own: a 15° cone is 800 ft wide 3,000 ft out, which is a parallel taxiway, and the leg
    /// from there would run across that taxiway's holding position marking and onto the runway (AIM 4-3-18.a.5,
    /// AIM 2-3-5.a.1).</para>
    ///
    /// <para>The bound is the runway's own length, read from the layout's runway record: a rollout can only be
    /// short of the far end. That record's width is what places the aircraft on the pavement, falling back to
    /// <see cref="DefaultRunwayWidthFt"/> when it carries none.</para>
    /// </summary>
    private static double? AlongRunwayBoundFt(AirportGroundLayout layout, LatLon position, TrueHeading heading, GroundNode from)
    {
        if (!AirportGroundLayout.HasRunwayCenterlineEdge(from))
        {
            return null;
        }

        foreach (IGroundEdge edge in from.Edges)
        {
            if (!edge.IsRunwayCenterline || (RunwayForEdge(layout, edge) is not { } runway))
            {
                continue;
            }

            double edgeDeg = GeoMath.BearingTo(from.Position, edge.OtherNode(from).Position);
            double offHeadingDeg = Math.Min(
                GeoMath.AbsBearingDifference(heading.Degrees, edgeDeg),
                GeoMath.AbsBearingDifference(heading.Degrees, (edgeDeg + 180.0) % 360.0)
            );
            if (offHeadingDeg > AlongRunwayToleranceDeg)
            {
                continue;
            }

            double widthFt = runway.WidthFt > 0.0 ? runway.WidthFt : DefaultRunwayWidthFt;
            double crossTrackFt = Math.Abs(GeoMath.SignedCrossTrackDistanceNm(position, from.Position, new TrueHeading(edgeDeg))) * GeoMath.FeetPerNm;
            if (crossTrackFt > (widthFt / 2.0))
            {
                continue;
            }

            return RunwayLengthFt(runway);
        }

        return null;
    }

    /// <summary>
    /// The layout's record for the runway <paramref name="edge"/> is a centerline of, or null when no runway
    /// claims the edge's designators — without the record there is neither a width to place the aircraft on the
    /// pavement with nor a length to bound the roll, so the ordinary apron rules decide.
    /// </summary>
    private static GroundRunway? RunwayForEdge(AirportGroundLayout layout, IGroundEdge edge)
    {
        foreach (GroundRunway runway in layout.Runways)
        {
            if (edge.MatchesRunway(runway.Id.End1) || edge.MatchesRunway(runway.Id.End2))
            {
                return runway;
            }
        }

        return null;
    }

    /// <summary>Length (ft) of the runway's painted centerline, walked as the polyline the layout stores for it.</summary>
    private static double RunwayLengthFt(GroundRunway runway)
    {
        double lengthFt = 0.0;
        for (int i = 1; i < runway.Coordinates.Count; i++)
        {
            var a = new LatLon(runway.Coordinates[i - 1].Lat, runway.Coordinates[i - 1].Lon);
            var b = new LatLon(runway.Coordinates[i].Lat, runway.Coordinates[i].Lon);
            lengthFt += GeoMath.DistanceNm(a, b) * GeoMath.FeetPerNm;
        }

        return lengthFt;
    }
}

internal static partial class TaxiApproachLegLog
{
    [LoggerMessage(Level = LogLevel.Debug, Message = "[ApproachLeg] no leg: the route has no segments")]
    internal static partial void ApproachLegNoLegTheRouteHas(this ILogger logger);

    [LoggerMessage(Level = LogLevel.Debug, Message = "[ApproachLeg] no leg to node {NodeId} ({DistFt:F0} ft): {Refusal}")]
    internal static partial void ApproachLegNoLegToNodeFt(this ILogger logger, int nodeId, double distFt, string refusal);

    [LoggerMessage(Level = LogLevel.Debug, Message = "[ApproachLeg] prepended {DistFt:F0} ft free-space leg to node {NodeId}")]
    internal static partial void ApproachLegPrependedFtFreeSpaceLeg(this ILogger logger, double distFt, int nodeId);

    [LoggerMessage(
        Level = LogLevel.Debug,
        Message = "[ApproachLeg] runway bar {NodeId} is {DistFt:F0} ft away on {Taxiway}, {BehindFt:F0} ft behind it along the edge, "
            + "beyond its {StopFt:F0} ft painted stop"
    )]
    internal static partial void ApproachLegRunwayBarIsFtAway(
        this ILogger logger,
        int nodeId,
        double distFt,
        string taxiway,
        double behindFt,
        double stopFt
    );

    [LoggerMessage(
        Level = LogLevel.Debug,
        Message = "[ApproachLeg] {DistFt:F0} ft leg past the {BoundFt:F0} ft bound runs"
            + " along {Taxiway} edge or arc {First}-{Second} to its node {NodeId}"
    )]
    internal static partial void ApproachLegFtLegPastTheFt(
        this ILogger logger,
        double distFt,
        double boundFt,
        string taxiway,
        int first,
        int second,
        int nodeId
    );
}
