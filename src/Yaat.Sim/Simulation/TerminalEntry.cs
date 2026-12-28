namespace Yaat.Sim.Simulation;

/// <summary>
/// Terminal message emitted during tick processing (presets, spawns, triggers, generators)
/// or during command dispatch (pilot transmissions from SAY-class verbs). Drained by the
/// server for broadcasting; discarded by client's convenience wrapper.
/// </summary>
public record TerminalEntry(string Kind, string Callsign, string Message)
{
    /// <summary>
    /// The frequency key (<see cref="SimulationWorld.FrequencyKeyFor"/>; "" is the student's side) of a SAY-verb answer: the
    /// frequency the answering pilot was tuned to the moment it answered. Null on every other line (timers, warnings, echoes).
    /// </summary>
    public string? FrequencyKey { get; init; }
}
