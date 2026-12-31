using Microsoft.Extensions.Logging;
using Yaat.Sim.Data.Airport;

namespace Yaat.Sim.Phases.Ground;

/// <summary>What a <see cref="TailWalk"/> past a runway's far hold-short bar walks from and for.</summary>
/// <param name="Layout">The airport's ground layout.</param>
/// <param name="ArrivedOn">The edge the walk starts at the end of, directed from the node the bar is approached from.</param>
/// <param name="ReachNm">How far past the start the walk ends when nothing stops it.</param>
/// <param name="LengthFt">The aircraft's length.</param>
/// <param name="Crossed">The runway being cleared.</param>
/// <param name="ExitTaxiway">The taxiway of the exit the pilot was asked to take, if any.</param>
/// <param name="LandingRunwayDesignator">The runway being vacated, which <paramref name="ExitTaxiway"/> is read against, if any.</param>
/// <param name="Callsign">The callsign a stopped walk is logged under.</param>
/// <param name="Log">The caller's logger.</param>
internal sealed record TailWalkInput(
    AirportGroundLayout Layout,
    DirectionalEdge ArrivedOn,
    double ReachNm,
    double LengthFt,
    RunwayIdentifier Crossed,
    string? ExitTaxiway,
    string? LandingRunwayDesignator,
    string Callsign,
    ILogger Log
);

/// <summary>The walk along the layout past a runway's far hold-short bar that carries an aircraft's tail clear of the runway.</summary>
internal static class TailWalk
{
    /// <summary>The largest turn (degrees) the layout tail-clearance walk takes from the segment it came along.</summary>
    private const double MaxTailWalkTurnDeg = 45.0;

    /// <summary>
    /// Extend <paramref name="slice"/> from the end of <see cref="TailWalkInput.ArrivedOn"/> along the layout straight ahead for
    /// <see cref="TailWalkInput.ReachNm"/>, so the tail ends <see cref="RunwayTailClearance.MarginFt"/> past the far bar
    /// (the YAAT-905 bare-crossing end's distance). Each step takes the edge whose whole heading change (to its start and
    /// to its end bearing) from the one arrived along is least, up to <see cref="MaxTailWalkTurnDeg"/>, never a runway edge
    /// except, for a crossing along the runway an exit put the aircraft onto, that runway's centreline
    /// (<see cref="ExitRunwayCentrelineWalked"/>).
    /// A straight the remaining distance falls inside is cut at it: a plain straight at the exact distance, a straight
    /// with shape points along its shape points (measured along them); an arc is taken whole. The walk stops short, leaving
    /// the aircraft where it is, rather than drive to a runway centerline node, or where no edge qualifies. It never ends with
    /// the nose, ½ the aircraft's length on along the walked path, past another runway's hold-short bar: it is cut that far and
    /// <see cref="GroundNavigator.SetBackStopMarginFt"/> more short of the bar, to nothing when that falls before its start, and an
    /// arc that would carry the nose past that point is not
    /// taken. The extra segments live only in the crossing's slice, never in the aircraft's route, so the slice is still
    /// recomputable from route, layout and length. Returns the other runway's bar the end was cut short of, null when none was.
    /// </summary>
    internal static GroundNode? Append(TailWalkInput input, List<TaxiRouteSegment> slice)
    {
        double remainingNm = input.ReachNm;
        double halfLengthNm = (input.LengthFt / 2.0) / GeoMath.FeetPerNm;
        WalkedPath walk = WalkAhead(input, halfLengthNm);
        double endNm = walk.EndNm;
        double noseLimitNm = double.PositiveInfinity;
        GroundNode? cutAtBar = null;
        if ((walk.Bar is { } bar) && (walk.BarNm is { } barNm))
        {
            noseLimitNm = barNm - halfLengthNm - (GroundNavigator.SetBackStopMarginFt / GeoMath.FeetPerNm);
            if (noseLimitNm < endNm)
            {
                LogTailWalkBarStop(input, bar, remainingNm - Math.Max(0.0, noseLimitNm));
                endNm = noseLimitNm;
                cutAtBar = bar;
            }
        }

        AppendWalkedPath(walk.Path, endNm, noseLimitNm, slice);
        return cutAtBar;
    }

    /// <summary>
    /// A layout walk past the far bar (<see cref="WalkAhead"/>): the edges walked, how far along them the walk ends (its reach,
    /// or a stop node short of it), and the first hold-short bar of another runway it met, if any, with its distance along them
    /// (null when it met none).
    /// </summary>
    private sealed record WalkedPath(List<DirectionalEdge> Path, double EndNm, GroundNode? Bar, double? BarNm);

    /// <summary>
    /// Walks the layout straight ahead from the end of <see cref="TailWalkInput.ArrivedOn"/> (<see cref="StraightestContinuation"/>) as far
    /// as the walk's reach, <see cref="TailWalkInput.ReachNm"/>, and the nose <paramref name="halfLengthNm"/> beyond it, stopping at the
    /// first hold-short bar of a runway other than <see cref="TailWalkInput.Crossed"/> (<see cref="IsOtherRunwaysBar"/>), before an edge to a
    /// runway centerline node, and where no edge qualifies. A stop short of the reach ends the walk there, with a warning.
    /// </summary>
    private static WalkedPath WalkAhead(TailWalkInput input, double halfLengthNm)
    {
        DirectionalEdge arrivedOn = input.ArrivedOn;
        double remainingNm = input.ReachNm;
        List<DirectionalEdge> path = [];
        double alongNm = 0.0;
        string? exitRunway = ExitRunwayCentrelineWalked(input);
        while (alongNm < (remainingNm + halfLengthNm))
        {
            GroundNode node = arrivedOn.ToNode;
            DirectionalEdge? next = StraightestContinuation(node, arrivedOn, exitRunway);
            if ((next is null) || StopsAtRunwayCentreline(next, exitRunway))
            {
                if (alongNm < remainingNm)
                {
                    LogTailWalkStop(input, node, remainingNm - alongNm, WalkStopReason(node, next));
                }

                return new WalkedPath(path, Math.Min(alongNm, remainingNm), null, null);
            }

            path.Add(next);
            alongNm += WalkLengthNm(next);
            if (IsOtherRunwaysBar(next.ToNode, input.Crossed))
            {
                return new WalkedPath(path, remainingNm, next.ToNode, alongNm);
            }

            arrivedOn = next;
        }

        return new WalkedPath(path, remainingNm, null, null);
    }

    /// <summary>
    /// Why the layout walk stops at <paramref name="node"/>: no edge qualifies there, or <paramref name="next"/> leads onto a runway.
    /// </summary>
    private static string WalkStopReason(GroundNode node, DirectionalEdge? next) =>
        next is not null ? $"the next node #{next.ToNodeId} is on a runway centerline"
        : VirtualNode.IsVirtualNode(node) ? "the route ends off the graph"
        : $"no edge within {MaxTailWalkTurnDeg:F0}° of straight ahead";

    /// <summary>
    /// Appends <paramref name="path"/> to <paramref name="slice"/> up to <paramref name="endNm"/> along it, cutting the edge the end
    /// falls inside (<see cref="AppendWalkCut"/>), except an arc, taken whole, whose end lies past <paramref name="noseLimitNm"/>.
    /// Appends nothing when <paramref name="endNm"/> is not past the start.
    /// </summary>
    private static void AppendWalkedPath(List<DirectionalEdge> path, double endNm, double noseLimitNm, List<TaxiRouteSegment> slice)
    {
        double doneNm = 0.0;
        foreach (DirectionalEdge edge in path)
        {
            if (doneNm >= endNm)
            {
                return;
            }

            double lengthNm = WalkLengthNm(edge);
            if (lengthNm > (endNm - doneNm))
            {
                if ((edge.Edge is GroundEdge) || ((doneNm + lengthNm) <= noseLimitNm))
                {
                    AppendWalkCut(edge, endNm - doneNm, slice);
                }

                return;
            }

            slice.Add(new TaxiRouteSegment { TaxiwayName = edge.TaxiwayName, Edge = edge });
            doneNm += lengthNm;
        }
    }

    /// <summary>
    /// The edge out of <paramref name="node"/> whose whole heading change from <paramref name="arrivedOn"/>'s arrival bearing is
    /// least, if that change is at most <see cref="MaxTailWalkTurnDeg"/>; never the edge arrived along, never a runway edge
    /// except <paramref name="exitRunway"/>'s centreline (<see cref="ExitRunwayCentrelineWalked"/>). An
    /// edge's change is the larger of the turns to its departure and to its arrival bearing: a fillet starts tangent to its
    /// taxiway, so its initial bearing alone ties it with the straight edge it leaves and hides the turn it ends in. An exact
    /// tie goes to the edge whose far node has the lower id, so the choice never depends on edge order between different end
    /// nodes.
    /// </summary>
    private static DirectionalEdge? StraightestContinuation(GroundNode node, DirectionalEdge arrivedOn, string? exitRunway)
    {
        DirectionalEdge? best = null;
        double bestTurnDeg = MaxTailWalkTurnDeg;
        foreach (IGroundEdge edge in node.Edges)
        {
            if (ReferenceEquals(edge, arrivedOn.Edge) || !MayFollow(edge, exitRunway))
            {
                continue;
            }

            DirectionalEdge candidate = edge.Directed(node, edge.OtherNode(node));
            double turnDeg = Math.Max(
                GeoMath.AbsBearingDifference(arrivedOn.ArrivalBearing, candidate.DepartureBearing),
                GeoMath.AbsBearingDifference(arrivedOn.ArrivalBearing, candidate.ArrivalBearing)
            );
            bool better = (best is null) || (turnDeg < bestTurnDeg) || ((turnDeg == bestTurnDeg) && (candidate.ToNodeId < best.ToNodeId));
            if ((turnDeg <= MaxTailWalkTurnDeg) && better)
            {
                best = candidate;
                bestTurnDeg = turnDeg;
            }
        }

        return best;
    }

    /// <summary>
    /// The centreline of the runway an exit put the aircraft onto (<c>EXIT 1L</c>: <c>RWY01L/19R</c>, from
    /// <see cref="PhaseList.RequestedExit"/>), when the crossing reached its far bar along that centreline: a crossing from a hold
    /// on that runway after the exit, whose tail walk goes on along it. Null for every other crossing, whose tail walk never takes
    /// a runway edge.
    /// </summary>
    private static string? ExitRunwayCentrelineWalked(TailWalkInput input) =>
        (input.ArrivedOn.Edge is GroundEdge { IsRunwayCenterline: true } arrived)
        && input.Layout.TryGetExitRunwayCenterline(input.ExitTaxiway, input.LandingRunwayDesignator, out string? centreline)
        && arrived.MatchesTaxiway(centreline)
            ? centreline
            : null;

    /// <summary>
    /// Whether the tail walk may take <paramref name="edge"/>: any non-runway edge, and a centreline edge of
    /// <paramref name="exitRunway"/> (<see cref="ExitRunwayCentrelineWalked"/>).
    /// </summary>
    private static bool MayFollow(IGroundEdge edge, string? exitRunway) => !IsRunwayEdge(edge) || OnCentrelineOf(edge, exitRunway);

    /// <summary>
    /// Whether the walk stops at <paramref name="next"/>: a node on a runway centreline, unless it walks along
    /// <paramref name="exitRunway"/>.
    /// </summary>
    private static bool StopsAtRunwayCentreline(DirectionalEdge next, string? exitRunway) =>
        IsOnRunwayCenterline(next.ToNode) && !OnCentrelineOf(next.Edge, exitRunway);

    /// <summary>Whether <paramref name="edge"/> is a centreline edge of <paramref name="centreline"/>; false with none.</summary>
    private static bool OnCentrelineOf(IGroundEdge edge, string? centreline) =>
        (centreline is not null) && (edge is GroundEdge { IsRunwayCenterline: true } runwayEdge) && runwayEdge.MatchesTaxiway(centreline);

    /// <summary>An edge on a runway: a centerline segment, a <c>RWY…:link</c> crossing connector, or an arc onto either.</summary>
    private static bool IsRunwayEdge(IGroundEdge edge) =>
        edge switch
        {
            GroundArc arc => arc.TaxiwayNames.Any(static n => n.StartsWith("RWY", StringComparison.OrdinalIgnoreCase)),
            _ => edge.TaxiwayName.StartsWith("RWY", StringComparison.OrdinalIgnoreCase),
        };

    /// <summary>Whether <paramref name="node"/> is a hold-short bar of a runway other than <paramref name="crossed"/>.</summary>
    internal static bool IsOtherRunwaysBar(GroundNode node, RunwayIdentifier crossed) =>
        (node.Type == GroundNodeType.RunwayHoldShort) && !((node.RunwayId is { } runway) && runway.Equals(crossed));

    /// <summary>Whether <paramref name="node"/> lies on a runway centerline, so the layout walk must never drive to it.</summary>
    private static bool IsOnRunwayCenterline(GroundNode node) => node.Edges.Exists(static e => e.IsRunwayCenterline);

    /// <summary>
    /// How far the layout walk travels along <paramref name="edge"/>: a straight with shape points along its polyline, which is
    /// longer than its node-to-node <see cref="DirectionalEdge.DistanceNm"/>; any other edge its <c>DistanceNm</c>.
    /// </summary>
    private static double WalkLengthNm(DirectionalEdge edge) =>
        edge.Edge is GroundEdge { IntermediatePoints.Count: > 0 } shaped
            ? PolylineNm(EdgeGeometry.PointsFrom(shaped, edge.FromNode))
            : edge.DistanceNm;

    private static double PolylineNm(List<LatLon> points)
    {
        double totalNm = 0;
        for (int i = 1; i < points.Count; i++)
        {
            totalNm += GeoMath.DistanceNm(points[i - 1], points[i]);
        }

        return totalNm;
    }

    /// <summary>
    /// Append the part of <paramref name="edge"/> the remaining distance covers: a plain straight cut at it, a straight with
    /// shape points cut along its shape points, an arc whole.
    /// </summary>
    private static void AppendWalkCut(DirectionalEdge edge, double remainingNm, List<TaxiRouteSegment> slice)
    {
        switch (edge.Edge)
        {
            case GroundEdge { IntermediatePoints.Count: 0 }:
                slice.Add(CutStraight(edge, remainingNm, edge.TaxiwayName));
                return;
            case GroundEdge shaped:
                AppendShapedCut(shaped, edge, remainingNm, slice);
                return;
            default:
                slice.Add(new TaxiRouteSegment { TaxiwayName = edge.TaxiwayName, Edge = edge });
                return;
        }
    }

    /// <summary>
    /// Append <paramref name="edge"/> (a straight with shape points) cut <paramref name="remainingNm"/> along its shape points:
    /// one virtual segment per shape-point leg up to the leg the distance ends in, then a virtual segment to the cut point on
    /// that leg. The caller cuts only an edge whose polyline (<see cref="WalkLengthNm"/>) is longer than the distance, so the
    /// last leg always holds the cut; a zero-length leg (a duplicated shape point) is skipped.
    /// </summary>
    private static void AppendShapedCut(GroundEdge shaped, DirectionalEdge edge, double remainingNm, List<TaxiRouteSegment> slice)
    {
        List<LatLon> points = EdgeGeometry.PointsFrom(shaped, edge.FromNode);
        GroundNode from = edge.FromNode;
        double leftNm = remainingNm;
        for (int i = 1; i < points.Count; i++)
        {
            LatLon a = points[i - 1];
            LatLon b = points[i];
            double legNm = GeoMath.DistanceNm(a, b);
            if (legNm <= 0)
            {
                continue;
            }

            if ((legNm >= leftNm) || (i == points.Count - 1))
            {
                (double lat, double lon) = GeoMath.ProjectPointRaw(a.Lat, a.Lon, GeoMath.BearingTo(a, b), Math.Min(leftNm, legNm));
                slice.Add(VirtualNode.CreateSegment(from, VirtualNode.Create(lat, lon), edge.TaxiwayName));
                return;
            }

            GroundNode shapePoint = VirtualNode.Create(b.Lat, b.Lon);
            slice.Add(VirtualNode.CreateSegment(from, shapePoint, edge.TaxiwayName));
            from = shapePoint;
            leftNm -= legNm;
        }
    }

    /// <summary>A virtual segment along the plain straight <paramref name="edge"/> from its start, <paramref name="remainingNm"/> long.</summary>
    internal static TaxiRouteSegment CutStraight(DirectionalEdge edge, double remainingNm, string taxiwayName)
    {
        GroundNode from = edge.FromNode;
        (double lat, double lon) = GeoMath.ProjectPointRaw(from.Position.Lat, from.Position.Lon, edge.DepartureBearing, remainingNm);
        return VirtualNode.CreateSegment(from, VirtualNode.Create(lat, lon), taxiwayName);
    }

    private static void LogTailWalkStop(TailWalkInput input, GroundNode node, double remainingNm, string reason) =>
        input.Log.CrossingTailClearanceWalkPastThe(input.Callsign, remainingNm * GeoMath.FeetPerNm, node.Id, reason);

    private static void LogTailWalkBarStop(TailWalkInput input, GroundNode bar, double remainingNm) =>
        input.Log.CrossingTailClearanceWalkPastThe2(input.Callsign, remainingNm * GeoMath.FeetPerNm, bar.Id);
}

internal static partial class TailWalkLog
{
    [LoggerMessage(
        Level = LogLevel.Warning,
        Message = "[Crossing] {Callsign}: tail-clearance walk past the far bar stopped {Short:F0} ft short at node #{Node}: {Reason}"
    )]
    internal static partial void CrossingTailClearanceWalkPastThe(this ILogger logger, string callsign, double @short, int node, string reason);

    [LoggerMessage(
        Level = LogLevel.Warning,
        Message = "[Crossing] {Callsign}: tail-clearance walk past the far bar stopped {Short:F0} ft short of another runway's bar #{BarId}"
    )]
    internal static partial void CrossingTailClearanceWalkPastThe2(this ILogger logger, string callsign, double @short, int barId);
}
