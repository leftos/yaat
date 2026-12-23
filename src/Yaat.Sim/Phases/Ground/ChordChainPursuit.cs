using Microsoft.Extensions.Logging;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Data.Airport.Fillet;

namespace Yaat.Sim.Phases.Ground;

/// <summary>
/// Steering and speed on a chord chain: a gentle curve drawn as short straight chords meeting at gentle nodes, each turning
/// less than <see cref="GroundNavigator.EntryAlignmentThresholdDeg"/>. Pure pursuit aimed along the chain by arc length chases
/// its look-ahead point and so settles inside the curve by about L²/2R; the lead (<see cref="LeadDeg"/>) takes that back by
/// steering less the angle, by arc length, between the chain's tangent at the aircraft's foot and the bearing along the chain to
/// the look-ahead point. The curve's speed is the 0.13 g lateral limit (<see cref="CategoryPerformance.TaxiLateralAccelMps2"/>)
/// on the chain's own radius, the circumradius of three consecutive nodes (<see cref="CircumradiusFt"/>).
/// </summary>
internal static class ChordChainPursuit
{
    private static readonly ILogger Log = SimLog.CreateLogger("ChordChainPursuit");

    /// <summary>One straight chord of a chain: its bearing and its length.</summary>
    internal readonly record struct Chord(double BearingDeg, double LengthFt);

    /// <summary>Whether a node turning <paramref name="turnDeg"/> (unsigned) is gentle: below the slow-turn corner class.</summary>
    public static bool IsGentleTurn(double turnDeg) => turnDeg < GroundNavigator.EntryAlignmentThresholdDeg;

    /// <summary>
    /// Whether a node turning <paramref name="turnDeg"/> (unsigned) counts toward a chain: gentle, and more than a collinear split
    /// (<see cref="GroundNavigator.NearCollinearAngleDeg"/>), which joins a chain's geometry without counting.
    /// </summary>
    public static bool IsChainNode(double turnDeg) => (turnDeg > GroundNavigator.NearCollinearAngleDeg) && IsGentleTurn(turnDeg);

    /// <summary>The steepest turn (deg, unsigned, exclusive) a lead node and its neighbour may have: the fillet collinearity threshold.</summary>
    public const double MaxLeadTurnDeg = FilletConstants.CollinearThresholdDeg;

    /// <summary>The largest ratio of the larger to the smaller turn of a lead node and its neighbour.</summary>
    public const double MaxNeighbourTurnRatio = 3.0;

    /// <summary>The longest merged chord (ft) between a lead node and its neighbour.</summary>
    public const double MaxNeighbourChordFt = 150.0;

    /// <summary>
    /// Which nodes of <paramref name="route"/> lead (index k: the node where segment k ends), each judged on its own over the
    /// whole route (<see cref="IsLeadNode"/>): a node turning more than a collinear split
    /// (<see cref="GroundNavigator.NearCollinearAngleDeg"/>) and less than <see cref="MaxLeadTurnDeg"/>, whose nearest chain node on
    /// either side, with only collinear splits between them (merged into the chord) and no arc, turns the same way, less than
    /// <see cref="MaxLeadTurnDeg"/>, within <see cref="MaxNeighbourTurnRatio"/> of it, over a merged chord of at most
    /// <see cref="MaxNeighbourChordFt"/>. An isolated bend, a reversal and a tightening tail do not lead; plain pure pursuit flies
    /// them. Allocates; run at segment set-up.
    /// </summary>
    public static bool[] LeadNodes(TaxiRoute route)
    {
        int count = route.Segments.Count;
        double[] turnsDeg = new double[Math.Max(0, count - 1)];
        double[] lengthsFt = new double[count];
        for (int i = 0; i < count; i++)
        {
            DirectionalEdge edge = route.Segments[i].Edge;
            lengthsFt[i] = edge.DistanceNm * GeoMath.FeetPerNm;
            if (i + 1 < count)
            {
                turnsDeg[i] = NodeTurnDeg(edge, route.Segments[i + 1].Edge);
            }
        }

        bool[] leads = new bool[turnsDeg.Length];
        for (int k = 0; k < turnsDeg.Length; k++)
        {
            leads[k] = IsLeadNode(turnsDeg, lengthsFt, k);
        }

        return leads;
    }

    /// <summary>The signed turn (deg) at the node joining two straight segments; NaN beside an arc.</summary>
    private static double NodeTurnDeg(DirectionalEdge into, DirectionalEdge outOf) =>
        (into.Edge is GroundArc) || (outOf.Edge is GroundArc)
            ? double.NaN
            : GeoMath.SignedBearingDifference(into.ArrivalBearing, outOf.DepartureBearing);

    /// <summary>
    /// Whether node <paramref name="k"/> leads (<see cref="LeadNodes"/>), from the signed node turns <paramref name="turnsDeg"/> (NaN
    /// beside an arc) and the segment lengths <paramref name="lengthsFt"/>.
    /// </summary>
    private static bool IsLeadNode(double[] turnsDeg, double[] lengthsFt, int k)
    {
        double turnDeg = Math.Abs(turnsDeg[k]);
        if (!((turnDeg > GroundNavigator.NearCollinearAngleDeg) && (turnDeg < MaxLeadTurnDeg)))
        {
            return false;
        }

        return NeighbourAgrees(turnsDeg, lengthsFt, k, -1) || NeighbourAgrees(turnsDeg, lengthsFt, k, 1);
    }

    /// <summary>
    /// Whether node <paramref name="k"/>'s nearest chain node on the <paramref name="step"/> side (-1 back, +1 ahead), past any
    /// collinear splits and short of any arc, agrees with it (<see cref="LeadNodes"/>).
    /// </summary>
    private static bool NeighbourAgrees(double[] turnsDeg, double[] lengthsFt, int k, int step)
    {
        (int j, double chordFt) = NearestChainNode(turnsDeg, lengthsFt, k, step);
        if ((j < 0) || (j >= turnsDeg.Length) || double.IsNaN(turnsDeg[j]))
        {
            return false;
        }

        double mineDeg = Math.Abs(turnsDeg[k]);
        double theirsDeg = Math.Abs(turnsDeg[j]);
        bool sameWay = Math.Sign(turnsDeg[j]) == Math.Sign(turnsDeg[k]);
        bool even = Math.Max(mineDeg, theirsDeg) / Math.Min(mineDeg, theirsDeg) <= MaxNeighbourTurnRatio;
        return sameWay && (theirsDeg < MaxLeadTurnDeg) && even && (chordFt <= MaxNeighbourChordFt);
    }

    /// <summary>
    /// Node <paramref name="k"/>'s nearest chain node on the <paramref name="step"/> side (-1 back, +1 ahead) past any collinear
    /// splits, and the chord (ft) from <paramref name="k"/> to it summed over the segments between; J lies outside the chain
    /// when the walk ran off its end.
    /// </summary>
    private static (int J, double ChordFt) NearestChainNode(double[] turnsDeg, double[] lengthsFt, int k, int step)
    {
        int j = k + step;
        double chordFt = lengthsFt[step < 0 ? k : k + 1];
        while ((j >= 0) && (j < turnsDeg.Length) && (Math.Abs(turnsDeg[j]) <= GroundNavigator.NearCollinearAngleDeg))
        {
            chordFt += lengthsFt[step < 0 ? j : j + 1];
            j += step;
        }

        return (j, chordFt);
    }

    /// <summary>
    /// A lead the chain shaped: the foot and the look-ahead point (ft from the chain's start) it was measured between, and the
    /// lead (deg) taken off the aim bearing.
    /// </summary>
    internal readonly record struct ChainSteer(double FootFt, double AimFt, double LeadDeg);

    /// <summary>The speed (kts) a curve of <paramref name="radiusFt"/> is flown at under the 0.13 g lateral limit, √(a·R).</summary>
    public static double CurveSpeedCapKts(double radiusFt) =>
        Math.Sqrt(CategoryPerformance.TaxiLateralAccelMps2 * radiusFt * CategoryPerformance.MetersPerFoot)
        / CategoryPerformance.KnotsToMetersPerSecond;

    /// <summary>
    /// The radius (ft) of the circle through three consecutive chain nodes: exact for nodes on a circle, however they are
    /// spaced. Infinite for collinear nodes.
    /// </summary>
    public static double CircumradiusFt(LatLon a, LatLon b, LatLon c)
    {
        (double bx, double by) = LocalFt(a, b);
        (double cx, double cy) = LocalFt(a, c);
        double twiceArea = Math.Abs((bx * cy) - (by * cx));
        if (twiceArea < 1e-6)
        {
            return double.PositiveInfinity;
        }

        double ab = Math.Sqrt((bx * bx) + (by * by));
        double ac = Math.Sqrt((cx * cx) + (cy * cy));
        double bc = Math.Sqrt(Math.Pow(cx - bx, 2) + Math.Pow(cy - by, 2));
        return ab * ac * bc / (2.0 * twiceArea);
    }

    /// <summary>
    /// The curve speed cap (kts) at the node joining two straight chords through <paramref name="from"/>,
    /// <paramref name="node"/> and <paramref name="to"/>, turning <paramref name="turnDeg"/>; unbounded at a node that is not
    /// gentle (the corner planner owns it).
    /// </summary>
    public static double NodeCapKts(LatLon from, LatLon node, LatLon to, double turnDeg)
    {
        if (!IsGentleTurn(turnDeg))
        {
            return double.MaxValue;
        }

        double radiusFt = CircumradiusFt(from, node, to);
        double capKts = double.IsPositiveInfinity(radiusFt) ? double.MaxValue : CurveSpeedCapKts(radiusFt);
        Log.ChordChainNodeTurnDegRFt(turnDeg, radiusFt, capKts);

        return capKts;
    }

    /// <summary>
    /// The steering lead (deg) on <paramref name="chain"/>, by arc length: the bearing along the chain from its point at
    /// <paramref name="footFt"/> to its point at <paramref name="aimFt"/> (both measured from the chain's start), less the chain's
    /// tangent at the foot (<see cref="TangentDeg"/>). The look-ahead point lies on the chain that far ahead, so its bearing runs
    /// exactly this far ahead of the tangent; steering the bearing less the lead holds the nose on the tangent, across a
    /// reversal too. Zero on a straight and where the two points coincide.
    /// </summary>
    public static double LeadDeg(IReadOnlyList<Chord> chain, double footFt, double aimFt)
    {
        (double xFt, double yFt) = ChainRunFt(chain, footFt, aimFt);
        if (((xFt * xFt) + (yFt * yFt)) < 1e-12)
        {
            return 0.0;
        }

        double chordDeg = Math.Atan2(xFt, yFt) * 180.0 / Math.PI;
        return GeoMath.SignedBearingDifference(TangentDeg(chain, footFt), chordDeg);
    }

    /// <summary>
    /// The flat east and north run (ft) along <paramref name="chain"/> from <paramref name="fromFt"/> to <paramref name="toFt"/>,
    /// both from the chain's start; the first and last chords extend straight on past the chain's ends.
    /// </summary>
    private static (double X, double Y) ChainRunFt(IReadOnlyList<Chord> chain, double fromFt, double toFt)
    {
        double xFt = 0.0;
        double yFt = 0.0;
        double startFt = 0.0;
        for (int j = 0; j < chain.Count; j++)
        {
            double loFt = (j == 0) ? double.NegativeInfinity : startFt;
            double hiFt = (j == chain.Count - 1) ? double.PositiveInfinity : startFt + chain[j].LengthFt;
            double runFt = Math.Min(toFt, hiFt) - Math.Max(fromFt, loFt);
            if (runFt > 0.0)
            {
                double rad = chain[j].BearingDeg * Math.PI / 180.0;
                xFt += runFt * Math.Sin(rad);
                yFt += runFt * Math.Cos(rad);
            }

            startFt += chain[j].LengthFt;
        }

        return (xFt, yFt);
    }

    /// <summary>
    /// The chain's tangent bearing (deg) <paramref name="alongFt"/> from its start: each chord's bearing, turned toward the
    /// bisector of each gentle node at its ends over half the shorter chord beside that node, so on equal chords the tangent
    /// turns evenly along the chain and an isolated bend over long legs only rounds near its node.
    /// </summary>
    public static double TangentDeg(IReadOnlyList<Chord> chain, double alongFt)
    {
        int j = 0;
        double startFt = 0.0;
        while ((j < chain.Count - 1) && (alongFt >= startFt + chain[j].LengthFt))
        {
            startFt += chain[j].LengthFt;
            j++;
        }

        double xFt = Math.Clamp(alongFt - startFt, 0.0, chain[j].LengthFt);
        double startTurn = (j > 0) ? NodeShare(chain[j - 1], chain[j], xFt) : 0.0;
        double endTurn = (j < chain.Count - 1) ? NodeShare(chain[j], chain[j + 1], chain[j].LengthFt - xFt) : 0.0;
        double bearingDeg = (chain[j].BearingDeg - startTurn + endTurn) % 360.0;
        return bearingDeg < 0.0 ? bearingDeg + 360.0 : bearingDeg;
    }

    /// <summary>
    /// The share (deg) of the chain node between <paramref name="into"/> and <paramref name="outOf"/> felt
    /// <paramref name="fromNodeFt"/> from it: half the node's signed turn at the node, falling to none half the shorter chord away.
    /// A collinear split (<see cref="IsChainNode"/> false) has none: inside a chain every other node leads (<see cref="LeadNodes"/>).
    /// </summary>
    private static double NodeShare(Chord into, Chord outOf, double fromNodeFt)
    {
        double turnDeg = GeoMath.SignedBearingDifference(into.BearingDeg, outOf.BearingDeg);
        double windowFt = 0.5 * Math.Min(into.LengthFt, outOf.LengthFt);
        if (!IsChainNode(Math.Abs(turnDeg)) || (windowFt <= 0.0))
        {
            return 0.0;
        }

        return 0.5 * turnDeg * Math.Max(0.0, 1.0 - (fromNodeFt / windowFt));
    }

    private static (double X, double Y) LocalFt(LatLon origin, LatLon p)
    {
        double ftPerDeg = 60.0 * GeoMath.FeetPerNm;
        return ((p.Lon - origin.Lon) * Math.Cos(origin.Lat * Math.PI / 180.0) * ftPerDeg, (p.Lat - origin.Lat) * ftPerDeg);
    }
}

internal static partial class ChordChainPursuitLog
{
    [LoggerMessage(Level = LogLevel.Trace, Message = "[ChordChain] node turn {Turn:F1} deg, R {Radius:F0} ft, cap {Cap:F1} kt")]
    internal static partial void ChordChainNodeTurnDegRFt(this ILogger logger, double turn, double radius, double cap);
}
