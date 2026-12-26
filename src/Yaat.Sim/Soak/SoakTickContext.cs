using Yaat.Sim.ControllerAi;

namespace Yaat.Sim.Soak;

/// <summary>The exception that ended an episode, as the tick-exception detector records it.</summary>
public sealed record SoakTickException(string Type, string Message, string StackTrace, double SimTime);

/// <summary>
/// Read-only view of one sim second handed to every detector: elapsed sim seconds, the world snapshot, the drained AI
/// anomaly batch for that second, the STARS conflict-alert and ERAM conflict pairs active that second, the log records
/// the host drained from its <see cref="CapturingSimLogProvider"/> for that second, and the tick exception if one was
/// caught. The host builds it; it never drains anything.
/// </summary>
public sealed class SoakTickContext
{
    public required double ElapsedSeconds { get; init; }

    public required IReadOnlyList<AircraftState> Snapshot { get; init; }

    public required IReadOnlyList<AiAnomalyEvent> Anomalies { get; init; }

    /// <summary>The STARS conflict-alert pairs active this second (the values of the engine's ConflictAlerts set).</summary>
    public required IReadOnlyList<ActiveConflict> Conflicts { get; init; }

    /// <summary>The ERAM conflict pairs active this second (the values of the engine's EramConflicts set).</summary>
    public required IReadOnlyList<EramActiveConflict> EramConflicts { get; init; }

    /// <summary>The log records the host drained from its <see cref="CapturingSimLogProvider"/> for this second.</summary>
    public required IReadOnlyList<CapturedLogRecord> LogRecords { get; init; }

    public SoakTickException? TickException { get; init; }
}
