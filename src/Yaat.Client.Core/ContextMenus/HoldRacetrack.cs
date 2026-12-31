using Avalonia;
using Yaat.Sim;

namespace Yaat.Client.ContextMenus;

/// <summary>
/// The corners of a holding pattern drawn north up, its middle on the middle of the drawing: the inbound leg runs from
/// <paramref name="InboundStart"/> to <paramref name="Fix"/>, the outbound one from <paramref name="OutboundStart"/> to
/// <paramref name="OutboundEnd"/>, and a half circle joins each pair of ends.
/// </summary>
/// <param name="Fix">The holding fix, the end of the inbound leg.</param>
/// <param name="InboundStart">Where the turn inbound ends.</param>
/// <param name="OutboundStart">Where the turn outbound, begun over the fix, ends.</param>
/// <param name="OutboundEnd">Where the turn inbound begins.</param>
public readonly record struct HoldRacetrack(Point Fix, Point InboundStart, Point OutboundStart, Point OutboundEnd)
{
    /// <summary>Pixels to a nautical mile, at which the longest leg fits the drawing at every course.</summary>
    public const double PixelsPerNm = 8.4;

    /// <summary>The true airspeed, in knots, of the jet whose pattern is drawn.</summary>
    private const double TrueAirspeedKt = 270;

    /// <summary>The distance between the legs in nm: the diameter of that jet's turn at the rate the sim turns it.</summary>
    public static readonly double TurnWidthNm = 2 * (TrueAirspeedKt / 3600) / (CategoryPerformance.TurnRate(AircraftCategory.Jet) * Math.PI / 180);

    /// <summary>The unit vector along the inbound course, y down.</summary>
    public Vector Inbound => Vector.Normalize(Fix - InboundStart);

    /// <summary>The unit vector from the inbound leg to the outbound one, y down.</summary>
    public Vector HoldingSide => Vector.Normalize(OutboundStart - Fix);

    /// <summary>
    /// The pattern on the true inbound course <paramref name="trueCourse"/> in a drawing of <paramref name="size"/>: right turns
    /// put the outbound leg on the right of the inbound one, left turns on its left.
    /// </summary>
    public static HoldRacetrack Create(double trueCourse, HoldLeg leg, HoldTurns turns, Size size)
    {
        double radians = trueCourse * Math.PI / 180;
        var inbound = new Vector(Math.Sin(radians), -Math.Cos(radians));
        var right = new Vector(-inbound.Y, inbound.X);
        Vector across = ((turns == HoldTurns.Right) ? right : -right) * (TurnWidthNm * PixelsPerNm);
        Vector along = inbound * (StraightNm(leg) * PixelsPerNm);
        Point fix = new Point(size.Width / 2, size.Height / 2) + (along / 2) - (across / 2);
        return new HoldRacetrack(fix, fix - along, fix + across, fix + across - along);
    }

    /// <summary>
    /// The straight of a distance leg in nm. The sim ends one when the aircraft is <paramref name="legNm"/> from the fix, which it
    /// reaches a turn's width to the side of; a leg no longer than that width has no straight.
    /// </summary>
    public static double DistanceStraightNm(double legNm) => Math.Sqrt(Math.Max(0, (legNm * legNm) - (TurnWidthNm * TurnWidthNm)));

    private static double StraightNm(HoldLeg leg) =>
        leg switch
        {
            HoldLeg.OneMinute => TrueAirspeedKt / 60,
            HoldLeg.OneAndHalfMinutes => 1.5 * TrueAirspeedKt / 60,
            HoldLeg.FiveMiles => DistanceStraightNm(5),
            HoldLeg.TenMiles => DistanceStraightNm(10),
            _ => throw new ArgumentOutOfRangeException(nameof(leg), leg, "Unknown hold leg."),
        };
}
