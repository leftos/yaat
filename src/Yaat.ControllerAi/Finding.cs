namespace Yaat.ControllerAi;

/// <summary>
/// Something wrong that a controller sees, for the developer. It is found again on every tick it lasts, so the host opens and closes
/// the episode, and words it.
/// </summary>
public abstract record Finding
{
    private Finding() { }

    /// <summary>A crossing was asked of another position so long ago that an approval is overdue.</summary>
    /// <param name="PositionId">The position that asked.</param>
    /// <param name="AircraftId">The aircraft that would cross.</param>
    /// <param name="RunwayEnd">The runway end the request names.</param>
    /// <param name="AskedAtSeconds">When it was last asked for.</param>
    public sealed record CoordinationTimeout(string PositionId, string AircraftId, string RunwayEnd, double AskedAtSeconds) : Finding;
}
