using Yaat.Sim.Data.Airport;
using Yaat.Sim.Data.Faa;
using Yaat.Sim.Phases.Ground;

namespace Yaat.Sim;

/// <summary>Where an aircraft would give way on a route it does not drive yet, and whether the traffic can pass it there.</summary>
public static partial class GroundConflictDetector
{
    /// <summary>
    /// <see cref="GiveWayStop(AircraftState, AircraftState, out string?)"/> with <paramref name="heldRoute"/> as the held aircraft's
    /// route, driven or not.
    /// </summary>
    internal static (int NodeId, double ToStopFt)? GiveWayStop(
        AircraftState held,
        TaxiRoute heldRoute,
        AircraftState target,
        out string? noStopReason
    )
    {
        if (FollowingPhase.DrivenRouteOf(target) is not { } targetRoute)
        {
            noStopReason = "the traffic has no route";
            return null;
        }

        (int NodeId, double ToStopFt)? first = null;
        foreach (GiveWayJunction junction in UnclearedCrossings(held, target, heldRoute))
        {
            List<DirectionalEdge> track = TrackThroughRouteNode(targetRoute, junction.TrafficNodeIndex);
            if (StopShortOfTrackFt(held, heldRoute, junction.NodeId, track, target, double.PositiveInfinity) is not { } toStopFt)
            {
                throw new InvalidOperationException(
                    $"{held.Callsign}: shared node {junction.NodeId} with {target.Callsign} is not on what is left of its route"
                );
            }

            if ((first is not { } nearest) || (toStopFt < nearest.ToStopFt))
            {
                first = (junction.NodeId, toStopFt);
            }
        }

        noStopReason = (first is null) ? "no node shared with the traffic's route that the traffic has still to clear" : null;
        return first;
    }

    /// <summary>
    /// Whether <paramref name="held"/>, stopped <paramref name="alongFt"/> along <paramref name="heldRoute"/> (0 for where it stands, as
    /// it faces now), leaves <paramref name="traffic"/> the room of <see cref="GiveWayClearance"/> along all that is left of the traffic's
    /// route, not only through the junction. False when the traffic drives nothing more.
    /// </summary>
    internal static bool LeavesRoomStoppedAt(AircraftState held, TaxiRoute heldRoute, double alongFt, AircraftState traffic)
    {
        if (FollowingPhase.DrivenRouteOf(traffic) is not { } route)
        {
            return false;
        }

        List<DirectionalEdge> path = [.. route.Segments.Skip(Math.Max(route.CurrentSegmentIndex, 0)).Select(segment => segment.Edge)];
        if (path.Count == 0)
        {
            return false;
        }

        (LatLon centre, double headingDeg) = PoseAlong(held, heldRoute, alongFt);
        return !RoomLeftFor(held, traffic, path).IsInside(centre, headingDeg);
    }

    /// <summary>
    /// Whether <paramref name="traffic"/>, where it next stops by itself (<see cref="ToNextStopFt"/>), has cleared every node the give-way of
    /// <paramref name="held"/> on <paramref name="heldRoute"/> could still be judged by (<see cref="GiveWayJunction.TrafficPast"/>): each
    /// crossing it has yet to clear, and the node that decides a head-on, which comes up only once the crossings are clear. False when it
    /// drives nothing more: one that stops short of that, on a stand close to its lane or at a bar, releases the wait never or nobody knows when.
    /// </summary>
    internal static bool ClearsGiveWayWhereItStops(AircraftState held, TaxiRoute heldRoute, AircraftState traffic)
    {
        if (GiveWayRoutes.Of(held, traffic, heldRoute) is not { } routes)
        {
            return false;
        }

        double leftFt = ToNextStopFt(traffic, routes.TrafficRoute);
        List<GiveWayJunction> judgedBy = UnclearedCrossings(held, traffic, heldRoute);
        if (routes.HeadOnJunction() is { } headOn)
        {
            judgedBy.Add(headOn);
        }

        return judgedBy.TrueForAll(node => (node with { TailPastFt = node.TailPastFt + leftFt }).TrafficPast);
    }

    /// <summary>
    /// How far (ft) the centre of <paramref name="aircraft"/> drives along <paramref name="route"/> before it stops with nothing more said to
    /// it: to the stop of the first uncleared bar ahead, set back from the bar's node
    /// (<see cref="TaxiRoute.HoldShortSetbackNm(int, HoldShortPoint)"/>), else to the route's end. Zero at the stop or past it.
    /// </summary>
    private static double ToNextStopFt(AircraftState aircraft, TaxiRoute route)
    {
        int count = route.Segments.Count;
        for (int i = Math.Max(route.CurrentSegmentIndex, 0); i < count; i++)
        {
            if (route.HoldAtSegmentEnd(i) is { IsCleared: false } bar)
            {
                return Math.Max(0, -CentrePastRouteNodeFt(aircraft, route, i + 1) - (route.HoldShortSetbackNm(i, bar) * FtPerNm));
            }
        }

        return Math.Max(0, -CentrePastRouteNodeFt(aircraft, route, count));
    }

    /// <summary>The room <paramref name="held"/> leaves <paramref name="target"/> on <paramref name="track"/>, sized from both aircraft.</summary>
    private static GiveWayClearance RoomLeftFor(AircraftState held, AircraftState target, IReadOnlyList<DirectionalEdge> track)
    {
        bool faaSpans = RequiredLateralClearanceFt(held, target) is not null;
        double heldHalfSpanFt = HalfSpanFt(held.AircraftType, faaSpans);
        double targetHalfSpanFt = HalfSpanFt(target.AircraftType, faaSpans);
        return new GiveWayClearance(
            track,
            heldHalfSpanFt + targetHalfSpanFt + GroundOutlineSweep.WingtipBufferFt,
            targetHalfSpanFt + GroundOutlineSweep.WingtipBufferFt,
            AircraftLength.ResolveFt(held.AircraftType) / 2.0
        );
    }

    /// <summary>
    /// Where <paramref name="aircraft"/> is and which way it faces after <paramref name="alongFt"/> of <paramref name="route"/>, walked as
    /// <see cref="DistanceToTrackClearanceFt"/> walks it; the route's end for a distance past it.
    /// </summary>
    private static (LatLon Centre, double HeadingDeg) PoseAlong(AircraftState aircraft, TaxiRoute route, double alongFt)
    {
        (LatLon Centre, double HeadingDeg) pose = (aircraft.Position, aircraft.TrueHeading.Degrees);
        if (alongFt <= 0)
        {
            return pose;
        }

        int start = Math.Max(route.CurrentSegmentIndex, 0);
        IEnumerable<LatLon> points = route
            .Segments.Skip(start)
            .SelectMany((segment, i) => (i == 0) ? [segment.Edge.ToNode.Position] : PavementPoints(segment.Edge));
        double leftFt = alongFt;
        foreach (LatLon next in points)
        {
            double pieceFt = GeoMath.DistanceNm(pose.Centre, next) * FtPerNm;
            if (pieceFt <= 0)
            {
                continue;
            }

            double headingDeg = GeoMath.BearingTo(pose.Centre, next);
            if (leftFt <= pieceFt)
            {
                return (LatLon.Lerp(pose.Centre, next, leftFt / pieceFt), headingDeg);
            }

            leftFt -= pieceFt;
            pose = (next, headingDeg);
        }

        return pose;
    }
}
