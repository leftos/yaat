using Yaat.ControllerAi.Picture;

namespace Yaat.ControllerAi.Runways;

/// <summary>Whether a departure cleared now has its same-runway separation from the departure ahead in time (7110.65 3-9-6.a).</summary>
public static class DepartureSpacing
{
    /// <summary>
    /// When the distance to the departure ahead must exist: <see cref="TakeoffTiming.PrecedingTrafficSpareSeconds"/> before the earliest
    /// start of the roll.
    /// </summary>
    /// <param name="inPosition">Whether the judged departure is on the runway already, not at the hold short.</param>
    /// <returns>Seconds from the clearance; negative for a time before it.</returns>
    public static double NeededAtSeconds(bool inPosition) =>
        TakeoffTiming.EarliestRollStartSeconds(inPosition) - TakeoffTiming.PrecedingTrafficSpareSeconds;

    /// <summary>
    /// The block the departure ahead makes, or null when a clearance now is late enough. It opens when a clearance is, and has no opening time
    /// when nothing says when the distance exists.
    /// </summary>
    /// <param name="leaderId">The departure ahead.</param>
    /// <param name="ahead">Its spacing.</param>
    /// <param name="departure">The judged departure.</param>
    /// <param name="nowSeconds">The time now, on the host's clock.</param>
    /// <returns>The block, or null.</returns>
    public static GateBlock? BlockBehind(string leaderId, LeaderSpacing ahead, DepartureRow departure, double nowSeconds)
    {
        double? waitSeconds = ahead.DistanceSeconds - NeededAtSeconds(departure.InPosition);
        return waitSeconds <= 0 ? null : new GateBlock(GateBlockKind.PrecedingDeparture, leaderId, "3-9-6.a", nowSeconds + waitSeconds);
    }
}
