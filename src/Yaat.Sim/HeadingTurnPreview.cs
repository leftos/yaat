using Microsoft.Extensions.Logging;

namespace Yaat.Sim;

/// <summary>
/// The turn an aircraft makes onto its assigned heading, as the sim will fly it, for the clients' preview of it: the side
/// it turns now (the same <see cref="FlightPhysics"/> rule that steers it, so no client re-derives it) and its turn rate.
/// </summary>
public static class HeadingTurnPreview
{
    private static readonly ILogger Log = SimLog.CreateLogger("HeadingTurnPreview");

    /// <summary>
    /// The side the aircraft turns now toward its assigned heading: +1 right, -1 left, by the preferred turn direction when
    /// it has one (a commanded long-way turn), else the short way, and the sim's own pick for a change of exactly 180.
    /// Null when no heading is assigned or the aircraft is already within the sim's snap of it.
    /// </summary>
    public static int? TurnSide(AircraftState ac)
    {
        if ((ac.Targets.AssignedMagneticHeading is null) || (ac.Targets.TargetTrueHeading is not { } target))
        {
            return null;
        }

        double diff = FlightPhysics.NormalizeAngle(target.Degrees - ac.TrueHeading.Degrees);
        if (Math.Abs(diff) < FlightPhysics.HeadingSnapDeg)
        {
            return null;
        }

        int side = (int)FlightPhysics.ResolveDirection(diff, ac.Targets.PreferredTurnDirection);
        Log.HeadingTurnPreviewTurnsByDegTowardIts(ac.Callsign, side, diff);

        return side;
    }

    /// <summary>
    /// The rate in degrees per second the sim turns the aircraft at now (<see cref="FlightPhysics.TurnRateFor"/>): a turn-rate
    /// override (TRATE, a phase's pattern rate) when one is set, else its type's standard rate.
    /// </summary>
    public static double TurnRateDegPerSec(AircraftState ac) => FlightPhysics.TurnRateFor(ac, AircraftCategorization.Categorize(ac.AircraftType));
}

internal static partial class HeadingTurnPreviewLog
{
    [LoggerMessage(Level = LogLevel.Trace, Message = "[HeadingTurnPreview] {Callsign} turns {Side} by {Diff:F1} deg toward its assigned heading")]
    internal static partial void HeadingTurnPreviewTurnsByDegTowardIts(this ILogger logger, string callsign, int side, double diff);
}
