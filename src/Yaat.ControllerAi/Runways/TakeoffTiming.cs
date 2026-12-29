namespace Yaat.ControllerAi.Runways;

/// <summary>
/// When a departure's takeoff roll starts, in seconds from the moment its clearance is issued, and what the tower keeps to spare before
/// and behind it.
/// </summary>
public static class TakeoffTiming
{
    /// <summary>Earliest start of the roll for an aircraft in position on the runway.</summary>
    public const double EarliestRollInPositionSeconds = 0;

    /// <summary>Earliest start of the roll for an aircraft at the hold short.</summary>
    public const double EarliestRollFromHoldShortSeconds = 10;

    /// <summary>What taxiing into position adds, at the latest, to the roll start of an aircraft at the hold short.</summary>
    public const double LatestLineUpSeconds = 26;

    /// <summary>
    /// How long before the follower's earliest roll start the preceding traffic must already meet its separation, and before an arrival
    /// reaches the landing threshold a lander ahead of it must be clear of the runway.
    /// </summary>
    public const double PrecedingTrafficSpareSeconds = 5;

    /// <summary>How long before the next arrival reaches the landing threshold the departure must already have its separation from it.</summary>
    public const double NextArrivalSpareSeconds = 10;

    /// <summary>The earliest the takeoff roll starts: what must be gone when it does is judged at this time.</summary>
    /// <param name="inPosition">Whether the aircraft is on the runway already, not at the hold short.</param>
    /// <returns>Seconds from the clearance.</returns>
    public static double EarliestRollStartSeconds(bool inPosition) => inPosition ? EarliestRollInPositionSeconds : EarliestRollFromHoldShortSeconds;

    /// <summary>The latest the takeoff roll starts: what arrives behind the departure is judged from this time.</summary>
    /// <param name="inPosition">Whether the aircraft is on the runway already, not at the hold short.</param>
    /// <param name="lagSeconds">The readback and reaction lag.</param>
    /// <returns>Seconds from the clearance.</returns>
    public static double LatestRollStartSeconds(bool inPosition, double lagSeconds) => inPosition ? lagSeconds : lagSeconds + LatestLineUpSeconds;
}
