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

    /// <summary>A taxiway stretch was asked of its owner so long ago that an approval is overdue.</summary>
    /// <param name="PositionId">The position that asked.</param>
    /// <param name="AircraftId">The aircraft that would taxi through.</param>
    /// <param name="AskedAtSeconds">When it was last asked for.</param>
    /// <param name="Detail">Which stretch, and since when.</param>
    public sealed record StretchTimeout(string PositionId, string AircraftId, double AskedAtSeconds, string Detail) : Finding;

    /// <summary>A taxi request waits, and nothing the controller does ends the wait.</summary>
    /// <param name="PositionId">The position asked.</param>
    /// <param name="AircraftId">The aircraft that asks.</param>
    /// <param name="FirstAskedAtSeconds">When the request was first made, in the picture's time.</param>
    /// <param name="Detail">Why the wait never ends.</param>
    public sealed record EndlessTaxiWait(string PositionId, string AircraftId, double FirstAskedAtSeconds, string Detail) : Finding;
}
