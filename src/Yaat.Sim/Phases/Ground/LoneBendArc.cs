using Microsoft.Extensions.Logging;
using Yaat.Sim.Data.Airport;

namespace Yaat.Sim.Phases.Ground;

/// <summary>
/// A gentle bend flown as a tangent arc: every node between two straight segments turning
/// <see cref="MinTurnDeg"/>-<see cref="MaxTurnDeg"/>, which is never a chord-chain lead node (a lead turns less than
/// <see cref="ChordChainPursuit.MaxLeadTurnDeg"/>), is a digitised arc and gets its own, a same-way neighbour included. The arc
/// of <see cref="RadiusFt"/> is tangent to both legs, starts <see cref="TangentFt"/> before the node and ends as far past it, and
/// passes at most <see cref="ApexBudgetFt"/> inside the node at its apex. Its tangent length is capped at half the shorter
/// adjacent leg, so the arcs of two bends one leg apart join tangentially at mid-leg: two 30 deg same-way nodes 60 ft apart fly
/// one smooth ~60 deg curve. It is flown at the 0.13 g curve speed on that radius (<see cref="CapKts"/>). Everything here is
/// derived from the two legs' bearings and lengths at the node, so the arc is the same whatever the vertex spacing beyond them.
/// </summary>
internal readonly struct LoneBendArc
{
    private static readonly ILogger Log = SimLog.CreateLogger("LoneBendArc");

    /// <summary>The steepest turn (deg, unsigned, inclusive) a lone bend has: the slow-turn corner class starts above it.</summary>
    public const double MaxTurnDeg = GroundNavigator.EntryAlignmentThresholdDeg;

    /// <summary>The gentlest turn (deg, unsigned, inclusive) a lone bend has: the chord-chain lead limit, so no lead node is one.</summary>
    public const double MinTurnDeg = ChordChainPursuit.MaxLeadTurnDeg;

    /// <summary>How far (ft) inside the node the arc's apex passes: R·(sec(δ/2) − 1).</summary>
    public const double ApexBudgetFt = 8.0;

    private const double FtPerDeg = 60.0 * GeoMath.FeetPerNm;

    private readonly double _sign;
    private readonly double _centreX;
    private readonly double _centreY;

    private LoneBendArc(LatLon node, double inBearingDeg, double outBearingDeg, double radiusFt)
    {
        Node = node;
        InBearingDeg = inBearingDeg;
        OutBearingDeg = outBearingDeg;
        RadiusFt = radiusFt;
        double turnDeg = GeoMath.SignedBearingDifference(inBearingDeg, outBearingDeg);
        _sign = Math.Sign(turnDeg);
        TangentFt = radiusFt * Math.Tan(Math.Abs(turnDeg) * 0.5 * Math.PI / 180.0);
        ArcFt = radiusFt * Math.Abs(turnDeg) * Math.PI / 180.0;
        (double ux, double uy) = Unit(inBearingDeg);
        (double nx, double ny) = Unit(inBearingDeg + (_sign * 90.0));
        _centreX = (-TangentFt * ux) + (radiusFt * nx);
        _centreY = (-TangentFt * uy) + (radiusFt * ny);
    }

    /// <summary>The bend's layout node: the vertex the two legs meet at.</summary>
    public LatLon Node { get; }

    /// <summary>The in-leg's bearing (deg) arriving at the node.</summary>
    public double InBearingDeg { get; }

    /// <summary>The out-leg's bearing (deg) leaving the node.</summary>
    public double OutBearingDeg { get; }

    /// <summary>The arc's radius (ft): <see cref="ArcRadiusFt"/>.</summary>
    public double RadiusFt { get; }

    /// <summary>The tangent length (ft): how far before the node the arc starts and past it the arc ends, R·tan(δ/2).</summary>
    public double TangentFt { get; }

    /// <summary>The arc's length (ft), R·δ.</summary>
    public double ArcFt { get; }

    /// <summary>
    /// The speed (kts) the arc is flown at by an aircraft of <paramref name="category"/>: the 0.13 g curve speed on
    /// <see cref="RadiusFt"/> (<see cref="ChordChainPursuit.CurveSpeedCapKts"/>), held to the speed whose yaw rate v/R leaves
    /// the category's ground-steer ceiling (<see cref="CategoryPerformance.GroundTurnRate"/>) the same headroom the lateral
    /// cap leaves (<see cref="CategoryPerformance.GroundSteerLateralAccelHeadroom"/>), so the ramped nose wheel can still
    /// correct on the arc.
    /// </summary>
    public double CapKts(AircraftCategory category)
    {
        double yawRadPerSec = CategoryPerformance.GroundTurnRate(category) / CategoryPerformance.GroundSteerLateralAccelHeadroom * Math.PI / 180.0;
        double yawLimitedKts = yawRadPerSec * RadiusFt * 3600.0 / GeoMath.FeetPerNm;
        return Math.Min(ChordChainPursuit.CurveSpeedCapKts(RadiusFt), yawLimitedKts);
    }

    /// <summary>Whether a node turning <paramref name="turnDeg"/> (unsigned) is a lone bend's turn.</summary>
    public static bool IsLoneBendTurn(double turnDeg) => (turnDeg >= MinTurnDeg) && (turnDeg <= MaxTurnDeg);

    /// <summary>
    /// The radius (ft) of the arc at a node turning <paramref name="turnDeg"/> (unsigned) between legs <paramref name="inFt"/> and
    /// <paramref name="outFt"/> long: the radius whose apex passes <see cref="ApexBudgetFt"/> inside the node,
    /// 8 / (sec(δ/2) − 1), shortened so its tangent length is at most half the shorter leg.
    /// </summary>
    public static double ArcRadiusFt(double turnDeg, double inFt, double outFt)
    {
        double halfRad = turnDeg * 0.5 * Math.PI / 180.0;
        double apexRadiusFt = ApexBudgetFt / ((1.0 / Math.Cos(halfRad)) - 1.0);
        double legRadiusFt = 0.5 * Math.Min(inFt, outFt) / Math.Tan(halfRad);
        return Math.Min(apexRadiusFt, legRadiusFt);
    }

    /// <summary>
    /// The lone bend at the node where segment <paramref name="turnNodeSegIdx"/> of <paramref name="route"/> ends: both segments
    /// straight, the node carrying no hold-short and turning a lone bend's turn (<see cref="IsLoneBendTurn"/>). Null otherwise,
    /// and off either end of the route.
    /// </summary>
    public static LoneBendArc? At(TaxiRoute route, int turnNodeSegIdx)
    {
        if ((turnNodeSegIdx < 0) || (turnNodeSegIdx + 1 >= route.Segments.Count))
        {
            return null;
        }

        DirectionalEdge into = route.Segments[turnNodeSegIdx].Edge;
        DirectionalEdge outOf = route.Segments[turnNodeSegIdx + 1].Edge;
        if ((into.Edge is GroundArc) || (outOf.Edge is GroundArc) || (route.GetHoldShortAt(into.ToNodeId) is not null))
        {
            return null;
        }

        double turnDeg = GeoMath.AbsBearingDifference(into.ArrivalBearing, outOf.DepartureBearing);
        if (!IsLoneBendTurn(turnDeg))
        {
            return null;
        }

        double inFt = into.DistanceNm * GeoMath.FeetPerNm;
        double outFt = outOf.DistanceNm * GeoMath.FeetPerNm;
        double radiusFt = ArcRadiusFt(turnDeg, inFt, outFt);
        return new LoneBendArc(into.ToNode.Position, into.ArrivalBearing, outOf.DepartureBearing, radiusFt);
    }

    /// <summary>
    /// Where the foot of <paramref name="position"/> lies on the bend's path (ft): the in-leg, the arc, the out-leg, measured
    /// from the arc's start, so negative on the in-leg before the arc and above <see cref="ArcFt"/> on the out-leg past it.
    /// </summary>
    public double FootFt(LatLon position)
    {
        (double x, double y) = Local(position);
        (double ux, double uy) = Unit(InBearingDeg);
        double alongInFt = (x * ux) + (y * uy);
        if (alongInFt <= -TangentFt)
        {
            return alongInFt + TangentFt;
        }

        (double vx, double vy) = Unit(OutBearingDeg);
        double alongOutFt = (x * vx) + (y * vy);
        if (alongOutFt >= TangentFt)
        {
            return ArcFt + alongOutFt - TangentFt;
        }

        double tangentDeg = BearingOf(x - _centreX, y - _centreY) + (_sign * 90.0);
        double sweptDeg = Math.Clamp(_sign * GeoMath.SignedBearingDifference(InBearingDeg, tangentDeg), 0.0, ArcFt / RadiusFt * 180.0 / Math.PI);
        return RadiusFt * sweptDeg * Math.PI / 180.0;
    }

    /// <summary>
    /// The steer (deg) along the bend from <paramref name="position"/>: the path's tangent bearing <paramref name="anticipateFt"/>
    /// ahead of the foot (a share of the nose wheel's lag, <see cref="LagFt"/>), less the bearing back onto the path from the
    /// aircraft's signed offset off it over <paramref name="lookAheadFt"/> (pure pursuit's correction on a straight).
    /// </summary>
    public double SteerDeg(LatLon position, double lookAheadFt, double anticipateFt)
    {
        double footFt = FootFt(position);
        double offsetFt = SignedOffsetFt(position, footFt);
        double correctionDeg = Math.Atan2(offsetFt, Math.Max(lookAheadFt, 1.0)) * 180.0 / Math.PI;
        double steerDeg = (TangentDegAt(footFt + anticipateFt) - correctionDeg + 360.0) % 360.0;
        Log.LoneBendRFtFootFtOff(RadiusFt, footFt, offsetFt, anticipateFt, steerDeg);

        return steerDeg;
    }

    /// <summary>
    /// The nose wheel's lag on the arc (ft): the distance covered at <paramref name="speedFtPerSec"/> (held to
    /// <see cref="CapKts"/> for <paramref name="category"/>) in half the time it takes to ramp the yaw to the arc's own rate
    /// ω = v/R at the category's nose-wheel yaw acceleration α (<see cref="CategoryPerformance.GroundTurnRate"/> over
    /// <see cref="CategoryPerformance.GroundSteerRampSeconds"/>), v·ω/(2α). It is also the arc length of the heading error ω²/(2α) a ramped
    /// steer that eases out onto its target needs to hold the rate ω. Zero with no ramp.
    /// </summary>
    public double LagFt(AircraftCategory category, double speedFtPerSec)
    {
        double yawAccelDegPerSec2 = CategoryPerformance.GroundTurnRate(category) / CategoryPerformance.GroundSteerRampSeconds(category);
        if (yawAccelDegPerSec2 <= 0.0)
        {
            return 0.0;
        }

        double arcSpeedFtPerSec = Math.Min(speedFtPerSec, CapKts(category) * GeoMath.FeetPerNm / 3600.0);
        double arcYawRadPerSec = arcSpeedFtPerSec / RadiusFt;
        return arcSpeedFtPerSec * arcYawRadPerSec / (2.0 * yawAccelDegPerSec2 * Math.PI / 180.0);
    }

    /// <summary>
    /// The signed offset (ft) of <paramref name="position"/> off the path at its foot <paramref name="footFt"/>: positive to
    /// the right of the path's direction.
    /// </summary>
    private double SignedOffsetFt(LatLon position, double footFt)
    {
        (double x, double y) = Local(position);
        (double px, double py) = PointAt(footFt);
        double tangentRad = TangentDegAt(footFt) * Math.PI / 180.0;
        return ((x - px) * Math.Cos(tangentRad)) - ((y - py) * Math.Sin(tangentRad));
    }

    /// <summary>The path's tangent bearing (deg) <paramref name="alongFt"/> from the arc's start (<see cref="FootFt"/>).</summary>
    public double TangentDegAt(double alongFt)
    {
        if (alongFt <= 0.0)
        {
            return InBearingDeg;
        }

        if (alongFt >= ArcFt)
        {
            return OutBearingDeg;
        }

        return (InBearingDeg + (_sign * alongFt / RadiusFt * 180.0 / Math.PI) + 360.0) % 360.0;
    }

    /// <summary>The path's point (ft east, ft north of the node) <paramref name="alongFt"/> from the arc's start.</summary>
    private (double X, double Y) PointAt(double alongFt)
    {
        if (alongFt <= 0.0)
        {
            (double ux, double uy) = Unit(InBearingDeg);
            return ((alongFt - TangentFt) * ux, (alongFt - TangentFt) * uy);
        }

        if (alongFt >= ArcFt)
        {
            (double vx, double vy) = Unit(OutBearingDeg);
            return ((TangentFt + alongFt - ArcFt) * vx, (TangentFt + alongFt - ArcFt) * vy);
        }

        (double rx, double ry) = Unit(TangentDegAt(alongFt) + (_sign * 90.0));
        return (_centreX - (RadiusFt * rx), _centreY - (RadiusFt * ry));
    }

    private (double X, double Y) Local(LatLon p) =>
        ((p.Lon - Node.Lon) * Math.Cos(Node.Lat * Math.PI / 180.0) * FtPerDeg, (p.Lat - Node.Lat) * FtPerDeg);

    private static (double X, double Y) Unit(double bearingDeg)
    {
        double rad = bearingDeg * Math.PI / 180.0;
        return (Math.Sin(rad), Math.Cos(rad));
    }

    private static double BearingOf(double x, double y) => ((Math.Atan2(x, y) * 180.0 / Math.PI) + 360.0) % 360.0;
}

internal static partial class LoneBendArcLog
{
    [LoggerMessage(
        Level = LogLevel.Trace,
        Message = "[LoneBend] R {Radius:F0} ft foot {Foot:F0} ft off {Offset:F1} ft anticipate {Anticipate:F0} ft steer {Steer:F1}"
    )]
    internal static partial void LoneBendRFtFootFtOff(
        this ILogger logger,
        double radius,
        double foot,
        double offset,
        double anticipate,
        double steer
    );
}
