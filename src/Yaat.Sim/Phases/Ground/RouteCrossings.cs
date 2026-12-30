using Yaat.Sim.Data.Airport;
using Yaat.Sim.Data.Faa;
using Yaat.Sim.Simulation;

namespace Yaat.Sim.Phases.Ground;

/// <summary>
/// Where a taxiing aircraft is against the runway bars of its route: the cleared crossing ahead of it, and the runway it is partway
/// across or getting clear of. Which side of which crossing a bar is comes from <see cref="RouteRunwayBars"/>, read once per instance.
/// </summary>
internal sealed class RouteCrossings
{
    private readonly AircraftState _aircraft;
    private readonly TaxiRoute _route;
    private readonly AirportGroundLayout _layout;
    private readonly IReadOnlyList<RouteRunwayBar> _bars;

    private RouteCrossings(AircraftState aircraft, TaxiRoute route, AirportGroundLayout layout)
    {
        _aircraft = aircraft;
        _route = route;
        _layout = layout;
        _bars = RouteRunwayBars.Of(layout, route.Segments);
    }

    /// <summary>The crossings of <paramref name="route"/> as <paramref name="aircraft"/> stands on it now.</summary>
    public static RouteCrossings Of(AircraftState aircraft, TaxiRoute route, AirportGroundLayout layout) => new(aircraft, route, layout);

    /// <summary>
    /// The far bar of the crossing <paramref name="entryHoldShort"/> enters, met at or after the segment the route is on
    /// (<see cref="RouteRunwayBar.PartnerRow"/>), without touching it. Null when the route enters no crossing there: the bar is one
    /// the aircraft leaves a runway by, whatever later bar of that runway the route meets, or the route ends on the runway.
    /// </summary>
    internal static RouteRunwayBar? FarBarFrom(TaxiRoute route, HoldShortPoint entryHoldShort, AirportGroundLayout? layout)
    {
        if (layout is null)
        {
            return null;
        }

        // The cursor is on the segment that ends at the bar, or on the one after it once a hold there has been taken.
        IReadOnlyList<RouteRunwayBar> bars = RouteRunwayBars.Of(layout, route.Segments);
        RouteRunwayBar? entry = bars.FirstOrDefault(bar =>
            (bar.NodeId == entryHoldShort.NodeId) && (bar.SegmentIndex >= route.CurrentSegmentIndex - 1) && !route.IsExitPass(bar.SegmentIndex)
        );
        return (entry is null) ? null : RouteRunwayBars.FarBarOf(bars, entry.SegmentIndex);
    }

    private double LengthFt => AircraftLength.ResolveFt(_aircraft.AircraftType);

    private LatLon Nose => GeoMath.ProjectPoint(_aircraft.Position, _aircraft.TrueHeading, LengthFt / 2.0 / GeoMath.FeetPerNm);

    private LatLon Tail =>
        GeoMath.ProjectPoint(
            _aircraft.Position,
            new TrueHeading((_aircraft.TrueHeading.Degrees + 180.0) % 360.0),
            LengthFt / 2.0 / GeoMath.FeetPerNm
        );

    /// <summary>
    /// The runway the aircraft is partway across, which a re-route keeps cleared: the cleared crossing ahead (<see cref="Ahead"/>) it
    /// has reached (<see cref="HasReached"/>), in the stretch before the taxi hands the crossing over, so stopping now would leave part
    /// of it past the near marking; the crossing whose cleared near bar it has passed (<see cref="PastNearBar"/>); else the runway it
    /// is getting clear of (<see cref="JustLeft"/>, <see cref="BeingLeft"/>). Null when none holds.
    /// </summary>
    public RunwayUnderway? Underway()
    {
        if ((Ahead() is { Bar.TargetName: { Length: > 0 } runwayId } crossing) && HasReached(crossing))
        {
            return new RunwayUnderway(runwayId, crossing.Bar.NodeId, null);
        }

        return PastNearBar() ?? JustLeft() ?? BeingLeft();
    }

    /// <summary>
    /// The cleared runway crossing ahead: the first cleared bar the route enters a crossing by (<see cref="RouteRunwayBars.FarBarOf"/>).
    /// While the route is on its first segment, a cleared near bar on its start node comes first, until the aircraft's tail is past the
    /// far bar's marking. A bar the route leaves a runway by and comes back over later is passed over on the way out. Null when an
    /// uncleared bar comes first, or there is none.
    /// </summary>
    public CrossingStart? Ahead()
    {
        if (CrossingFromStart() is { } fromStart)
        {
            return fromStart;
        }

        for (int i = Math.Max(0, _route.CurrentSegmentIndex); i < _route.Segments.Count; i++)
        {
            if (_route.HoldAtSegmentEnd(i) is not { } bar)
            {
                continue;
            }

            if (!bar.IsCleared)
            {
                return null;
            }

            if (
                TaxiingPhase.NeedsRunwayCrossing(bar, _layout)
                && (RouteRunwayBars.FarBarOf(_bars, i) is not null)
                && _layout.Nodes.TryGetValue(bar.NodeId, out GroundNode? near)
            )
            {
                return new CrossingStart(bar, near.Position, _route.Segments[i + 1].Edge.DepartureBearing, AtStart: false);
            }
        }

        return null;
    }

    private CrossingStart? CrossingFromStart()
    {
        if (
            (_route.CurrentSegmentIndex > 0)
            || (RouteRunwayBars.FarBarOf(_bars, RouteRunwayBar.StartSegmentIndex) is not { } far)
            || (ClearedCrossingBarAt(_bars[0]) is not { } startBar)
        )
        {
            return null;
        }

        double acrossDeg = _route.Segments[0].Edge.DepartureBearing;
        double tailPastFarFt = CrossingRunwayPhase.NosePastMarkingFt(_aircraft, _layout.Nodes[far.NodeId].Position, acrossDeg) - LengthFt;
        return (tailPastFarFt <= 0.0) ? new CrossingStart(startBar, _layout.Nodes[startBar.NodeId].Position, acrossDeg, AtStart: true) : null;
    }

    /// <summary>
    /// Whether the aircraft's nose is past <paramref name="crossing"/>'s near holding-position marking
    /// (<see cref="CrossingRunwayPhase.NosePastMarkingFt"/>) at the crossing itself, not merely past the marking's line drawn on
    /// across the airport: the crossing starts on the route's start node, or the aircraft's centre is within half its length of the
    /// painted stop along the route (<see cref="TaxiingPhase.AlongRouteDistanceToHoldShortFt"/>). The painted stop already sits half a
    /// length before the bar node, so the window opens about a full length before the bar node along the route (half a length on a bar
    /// whose stop was moved up to the node).
    /// </summary>
    private bool HasReached(CrossingStart crossing) =>
        (CrossingRunwayPhase.NosePastMarkingFt(_aircraft, crossing.NearBar, crossing.AcrossDeg) > 0.0)
        && (crossing.AtStart || (TaxiingPhase.AlongRouteDistanceToHoldShortFt(_layout, _route, _aircraft.Position, crossing.Bar) < LengthFt / 2.0));

    /// <summary>
    /// The crossing the aircraft is between the bars of: its cleared near bar is behind the route's cursor and its far bar still ahead.
    /// </summary>
    private RunwayUnderway? PastNearBar()
    {
        int cursor = _route.CurrentSegmentIndex;
        RouteRunwayBar? near = _bars.LastOrDefault(row => row.SegmentIndex < cursor);
        if ((near is null) || (RouteRunwayBars.FarBarOf(_bars, near.SegmentIndex) is not { } far) || (far.SegmentIndex < cursor))
        {
            return null;
        }

        return (ClearedCrossingBarAt(near) is { TargetName: { Length: > 0 } runwayId }) ? new RunwayUnderway(runwayId, near.NodeId, null) : null;
    }

    /// <summary>
    /// The runway the aircraft has just passed the exit bar of and is not yet clear of (AIM 2-3-5.a.1.a): the nearest bar behind the
    /// route's cursor (<see cref="PassedBar"/>) is one the route leaves the runway by, cleared or the far bar of a cleared crossing, and
    /// the tail is on the runway's pavement (<see cref="RunwayOccupancy.IsWithinPavement"/>) or still inside that bar's holding position
    /// marking (<see cref="RunwayHoldBars.DepthPastMarkingFt"/> above zero, no tolerance). Null otherwise, or when the bar names no
    /// runway the airport has.
    /// </summary>
    private RunwayUnderway? JustLeft()
    {
        if (PassedBar() is not { IsExit: true } exit)
        {
            return null;
        }

        RouteRunwayBar? nearBar = NearBarOf(exit);
        if ((ClearedCrossingBarAt(nearBar ?? exit) is not { TargetName: { Length: > 0 } runwayId }) || (RunwayNamed(runwayId) is not { } runway))
        {
            return null;
        }

        LatLon tail = Tail;
        bool tailInside =
            RunwayOccupancy.IsWithinPavement(tail, runway)
            || (RunwayHoldBars.DepthPastMarkingFt(_layout, runway, _layout.Nodes[exit.NodeId], tail, _aircraft.Position) > 0.0);
        return tailInside ? new RunwayUnderway(runwayId, nearBar?.NodeId, FarSideExit(exit)) : null;
    }

    /// <summary>
    /// The runway the aircraft is between the bars of, leaving it: the first runway bar ahead (<see cref="FirstBarAhead"/>) is one the
    /// route leaves the runway by and does not hold at (<see cref="IsReleased"/>), and the aircraft is not yet clear of the runway:
    /// the route's start node, its nose or its tail on the runway's pavement (<see cref="RunwayOccupancy.IsWithinPavement"/>), or its
    /// centre off it with its tail short of that bar's marking (<see cref="IsBetweenBars"/>). Null otherwise, or when
    /// the bar's runway is none the airport has.
    /// </summary>
    private RunwayUnderway? BeingLeft()
    {
        if ((FirstBarAhead() is not { IsExit: true } exit) || !IsReleased(exit) || (RunwayNamed(exit.RunwayId.ToString()) is not { } runway))
        {
            return null;
        }

        bool notClear =
            RunwayOccupancy.IsWithinPavement(_route.Segments[0].Edge.FromNode.Position, runway)
            || RunwayOccupancy.IsWithinPavement(Nose, runway)
            || RunwayOccupancy.IsWithinPavement(Tail, runway)
            || IsBetweenBars(_layout.Nodes[exit.NodeId], runway);
        return notClear ? new RunwayUnderway(exit.RunwayId.ToString(), null, FarSideExit(exit)) : null;
    }

    /// <summary>
    /// The first runway bar the route meets from its cursor on. The bar it starts on is one while it is on its first segment, unless
    /// that is an entry with no hold short: the aircraft is past it.
    /// </summary>
    private RouteRunwayBar? FirstBarAhead()
    {
        int cursor = _route.CurrentSegmentIndex;
        return _bars.FirstOrDefault(row =>
            (row.SegmentIndex == RouteRunwayBar.StartSegmentIndex)
                ? (cursor <= 0) && (row.IsExit || (_route.HoldOfNode(row.NodeId) is not null))
                : (row.SegmentIndex >= cursor)
        );
    }

    /// <summary>
    /// Whether the route passes <paramref name="row"/> without holding: no hold short there, a cleared one, or one exempt on this pass.
    /// </summary>
    private bool IsReleased(RouteRunwayBar row) =>
        (_route.HoldOfNode(row.NodeId) is not { } hold) || hold.IsCleared || _route.IsExitPass(row.SegmentIndex);

    /// <summary>The near bar of the crossing <paramref name="exit"/> only ends, or null when the route started on the runway.</summary>
    private RouteRunwayBar? NearBarOf(RouteRunwayBar exit) =>
        ((exit.Role == RunwayBarRole.Exit) && (exit.PartnerRow is { } entry)) ? _bars[entry] : null;

    /// <summary>The node of <paramref name="exit"/> when the route starts on the other side of the runway from it, else null.</summary>
    private int? FarSideExit(RouteRunwayBar exit) =>
        RouteRunwayBars.IsAcrossRunwayFrom(_layout, _layout.Nodes[exit.NodeId], _route.Segments[0].Edge.FromNode.Position) ? exit.NodeId : null;

    /// <summary>The hold-short point at <paramref name="row"/> that is a runway crossing's, cleared or exempt on this pass, or null.</summary>
    private HoldShortPoint? ClearedCrossingBarAt(RouteRunwayBar row) =>
        (
            (_route.HoldOfNode(row.NodeId) is { } bar)
            && (bar.IsCleared || _route.IsExitPass(row.SegmentIndex))
            && TaxiingPhase.NeedsRunwayCrossing(bar, _layout)
        )
            ? bar
            : null;

    /// <summary>The runway <paramref name="runwayId"/> names on the layout's airport, or null when it has none that id overlaps.</summary>
    private RunwayInfo? RunwayNamed(string runwayId)
    {
        var barRunway = RunwayIdentifier.Parse(runwayId);
        return RunwayOccupancy.AirportRunways(_layout.AirportId).FirstOrDefault(r => r.Id.Overlaps(barRunway));
    }

    /// <summary>
    /// The nearest runway bar behind the route's cursor, walking the passed segments back from the one before it. The bar counts while
    /// every end node back to it lies within one aircraft length of the aircraft, so a short segment after the bar (a fillet tangent)
    /// does not hide it. The cursor passes a bar's segment before the aircraft reaches the bar, so one farther than that counts too
    /// while the aircraft is still between the runway's bars at it (<see cref="IsBetweenBars"/>). Null otherwise.
    /// </summary>
    private RouteRunwayBar? PassedBar()
    {
        bool outOfReach = false;
        for (int i = Math.Min(_route.CurrentSegmentIndex, _route.Segments.Count) - 1; i >= 0; i--)
        {
            if (!_layout.Nodes.TryGetValue(_route.Segments[i].ToNodeId, out GroundNode? node))
            {
                return null;
            }

            outOfReach |= (GeoMath.DistanceNm(_aircraft.Position, node.Position) * GeoMath.FeetPerNm) > LengthFt;
            if (_bars.FirstOrDefault(row => row.SegmentIndex == i) is { } bar)
            {
                return (!outOfReach || IsStillShortOf(node, bar)) ? bar : null;
            }
        }

        return null;
    }

    private bool IsStillShortOf(GroundNode barNode, RouteRunwayBar bar) =>
        (RunwayNamed(bar.RunwayId.ToString()) is { } runway) && IsBetweenBars(barNode, runway);

    /// <summary>
    /// Whether the aircraft, on its way to leave <paramref name="runway"/> by <paramref name="exitBar"/>, is between the runway's bars
    /// (AIM 2-3-5.a.1.a), measured across the runway from its centreline: on the bar's side with its tail short of the bar's
    /// marking, or on the other side with its centre inside the runway's bars there (<see cref="BarDistanceOnSideFt"/>). Its centre is
    /// over the runway's own length, with half a width of slack past each threshold for an exit at the very end: an aircraft crossing
    /// the extended centreline beyond that is off the runway.
    /// </summary>
    private bool IsBetweenBars(GroundNode exitBar, RunwayInfo runway)
    {
        var end1 = new LatLon(runway.Lat1, runway.Lon1);
        var along = new TrueHeading(GeoMath.BearingTo(end1, new LatLon(runway.Lat2, runway.Lon2)));
        double AcrossFt(LatLon point) => GeoMath.SignedCrossTrackDistanceNm(point, end1, along) * GeoMath.FeetPerNm;

        double slackFt = runway.WidthFt / 2.0;
        double centreAlongFt = GeoMath.AlongTrackDistanceNm(_aircraft.Position, end1, along) * GeoMath.FeetPerNm;
        if ((centreAlongFt <= -slackFt) || (centreAlongFt >= runway.PavementLengthFt + slackFt))
        {
            return false;
        }

        double barFt = AcrossFt(exitBar.Position);
        double side = Math.Sign(barFt);
        double centreFt = AcrossFt(_aircraft.Position) * side;
        return (centreFt >= 0.0) ? (AcrossFt(Tail) * side < Math.Abs(barFt)) : (-centreFt < BarDistanceOnSideFt(exitBar, -side, AcrossFt));
    }

    /// <summary>
    /// How far (ft) from the centreline the bar nearest the aircraft lies on the side of the runway across from
    /// <paramref name="exitBar"/>; that bar's own distance when the runway has no bar there.
    /// </summary>
    private double BarDistanceOnSideFt(GroundNode exitBar, double side, Func<LatLon, double> acrossFt)
    {
        GroundNode? opposite = _layout
            .Nodes.Values.Where(node =>
                (node.Type == GroundNodeType.RunwayHoldShort)
                && (node.RunwayId is { } id)
                && id.Equals(exitBar.RunwayId)
                && (acrossFt(node.Position) * side > 0.0)
            )
            .MinBy(node => GeoMath.DistanceNm(node.Position, _aircraft.Position));
        return Math.Abs(acrossFt((opposite ?? exitBar).Position));
    }
}

/// <summary>A cleared runway crossing ahead on a route (<see cref="RouteCrossings.Ahead"/>).</summary>
/// <param name="Bar">Its near bar.</param>
/// <param name="NearBar">That bar node's position.</param>
/// <param name="AcrossDeg">The way across, degrees true: the bearing of the segment after the bar.</param>
/// <param name="AtStart">Whether the near bar is the route's start node, where no painted stop lies ahead to measure to.</param>
internal readonly record struct CrossingStart(HoldShortPoint Bar, LatLon NearBar, double AcrossDeg, bool AtStart);

/// <summary>The runway a taxiing aircraft is partway over on its route (<see cref="RouteCrossings.Underway"/>).</summary>
/// <param name="RunwayId">The runway, as the route's bar names it.</param>
/// <param name="CrossingBarNodeId">
/// The near bar of the cleared crossing the aircraft has reached or is on; null for a runway it is only getting clear of.
/// </param>
/// <param name="FarSideExitNodeId">
/// The bar the aircraft leaves the runway by, when its route started on the other side of the runway; null otherwise.
/// </param>
internal readonly record struct RunwayUnderway(string RunwayId, int? CrossingBarNodeId, int? FarSideExitNodeId);
