namespace Yaat.ControllerAi.Coordination;

/// <summary>What one position says to another about a runway crossing or a borrowed taxiway stretch.</summary>
public enum CoordinationStep
{
    /// <summary>It asks for the crossing or the stretch.</summary>
    Requested,

    /// <summary>It approves the crossing or the stretch.</summary>
    Approved,

    /// <summary>It takes back its approval, which has not been used.</summary>
    Withdrawn,
}

/// <summary>
/// One line of the talk between positions, said on the interphone. An answer takes no transmission; Ground's request waits for a free
/// frequency like any other call.
/// </summary>
/// <param name="Step">What is said.</param>
/// <param name="PositionId">The position that says it.</param>
/// <param name="AircraftId">The aircraft that would cross.</param>
/// <param name="RunwayEnd">The runway end the request names.</param>
/// <param name="At">The point of crossing the request names.</param>
public sealed record CoordinationSaid(CoordinationStep Step, string PositionId, string AircraftId, string RunwayEnd, string At);
