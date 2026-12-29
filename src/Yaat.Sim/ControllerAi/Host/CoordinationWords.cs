using Yaat.ControllerAi.Coordination;

namespace Yaat.Sim.ControllerAi.Host;

/// <summary>Words what the positions say to each other about a crossing, as it is shown on the crosser's terminal.</summary>
internal static class CoordinationWords
{
    /// <summary>The line.</summary>
    /// <param name="positionCallsign">The callsign of the position that says it.</param>
    /// <param name="said">What it says.</param>
    /// <returns>The terminal's text.</returns>
    public static string For(string positionCallsign, CoordinationSaid said) =>
        $"[AI-COORD] {positionCallsign} {DoesWhat(said.Step)} runway {said.RunwayEnd} at {said.At} for {said.AircraftId}";

    private static string DoesWhat(CoordinationStep step) =>
        step switch
        {
            CoordinationStep.Requested => "requests cross",
            CoordinationStep.Approved => "approves crossing",
            CoordinationStep.Withdrawn => "withdraws the crossing of",
            _ => throw new ArgumentOutOfRangeException(nameof(step), step, "Not a defined CoordinationStep value"),
        };
}
