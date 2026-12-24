using Yaat.Sim.ControllerAi;

namespace Yaat.Sim.Soak;

/// <summary>The exception that ended an episode, as the tick-exception detector records it.</summary>
public sealed record SoakTickException(string Type, string Message, string StackTrace, double SimTime);

/// <summary>
/// Read-only view of one sim second handed to every detector: elapsed sim seconds, the world snapshot, the drained AI
/// anomaly batch for that second, and the tick exception if one was caught. The host builds it; it never drains anything.
/// </summary>
public sealed class SoakTickContext
{
    public required double ElapsedSeconds { get; init; }

    public required IReadOnlyList<AircraftState> Snapshot { get; init; }

    public required IReadOnlyList<AiAnomalyEvent> Anomalies { get; init; }

    public SoakTickException? TickException { get; init; }
}
