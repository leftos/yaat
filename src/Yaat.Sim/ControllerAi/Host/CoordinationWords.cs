using Yaat.ControllerAi.Coordination;

namespace Yaat.Sim.ControllerAi.Host;

/// <summary>
/// Words what the positions say to each other about a crossing or a borrowed taxiway stretch, as it is shown on the aircraft's terminal.
/// </summary>
internal static class CoordinationWords
{
    /// <summary>The line.</summary>
    /// <param name="positionCallsign">The callsign of the position that says it.</param>
    /// <param name="said">What it says.</param>
    /// <returns>The terminal's text.</returns>
    public static string For(string positionCallsign, CoordinationSaid said) =>
        $"[AI-COORD] {positionCallsign} {DoesWhat(said.Step)} runway {said.RunwayEnd} at {said.At} for {said.AircraftId}";

    /// <summary>The line about a borrowed stretch.</summary>
    /// <param name="positionCallsign">The callsign of the position that says it.</param>
    /// <param name="said">What it says.</param>
    /// <returns>The terminal's text.</returns>
    public static string For(string positionCallsign, StretchSaid said) =>
        $"[AI-COORD] {positionCallsign} {DoesWhatWithStretch(said.Step)} the {InASentence(said.Stretch)} for {said.AircraftId}";

    /// <summary>The line about an aircraft left standing at a stretch that is free again, for a person to release.</summary>
    /// <param name="aircraftId">The aircraft.</param>
    /// <param name="entry">Where it stands.</param>
    /// <returns>The terminal's text.</returns>
    public static string StillHolds(string aircraftId, StretchEntry entry) =>
        $"{aircraftId} still holds short of {entry.HoldShortOf}; the {InASentence(entry.Stretch.Name)} is free: RES releases it";

    private static string InASentence(string stretch) => char.ToLowerInvariant(stretch[0]) + stretch[1..];

    private static string DoesWhatWithStretch(CoordinationStep step) =>
        step switch
        {
            CoordinationStep.Requested => "requests",
            CoordinationStep.Approved => "approves",
            CoordinationStep.Withdrawn => "takes back",
            _ => throw new ArgumentOutOfRangeException(nameof(step), step, "Not a defined CoordinationStep value"),
        };

    private static string DoesWhat(CoordinationStep step) =>
        step switch
        {
            CoordinationStep.Requested => "requests cross",
            CoordinationStep.Approved => "approves crossing",
            CoordinationStep.Withdrawn => "withdraws the crossing of",
            _ => throw new ArgumentOutOfRangeException(nameof(step), step, "Not a defined CoordinationStep value"),
        };
}
