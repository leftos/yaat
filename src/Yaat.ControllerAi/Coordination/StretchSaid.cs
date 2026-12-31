namespace Yaat.ControllerAi.Coordination;

/// <summary>
/// One line of the talk between positions about a borrowed stretch, said on the interphone. An answer takes no transmission; Ground's
/// request waits for a free frequency like any other call.
/// </summary>
/// <param name="Step">What is said.</param>
/// <param name="PositionId">The position that says it.</param>
/// <param name="AircraftId">The aircraft that would taxi through.</param>
/// <param name="Stretch">The stretch's name.</param>
public sealed record StretchSaid(CoordinationStep Step, string PositionId, string AircraftId, string Stretch);
