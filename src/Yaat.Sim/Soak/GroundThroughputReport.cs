namespace Yaat.Sim.Soak;

/// <summary>A count of movements and the same count per hour of sampled time.</summary>
/// <param name="Count">How many.</param>
/// <param name="PerHour">How many per hour sampled; 0 when nothing was sampled.</param>
public sealed record ThroughputCount(int Count, double PerHour);

/// <summary>The gate delays of one group of departures.</summary>
/// <param name="Aircraft">How many left their stand.</param>
/// <param name="MedianSeconds">The median delay; 0 when none left.</param>
/// <param name="LongestSeconds">The longest delay; 0 when none left.</param>
public sealed record GateDelayStats(int Aircraft, double MedianSeconds, double LongestSeconds);

/// <summary>One aircraft's longest stop.</summary>
public sealed record GroundStopRecord
{
    /// <summary>Gets the callsign.</summary>
    public required string Callsign { get; init; }

    /// <summary>Gets the scenario elapsed second the stop started.</summary>
    public required double StartSeconds { get; init; }

    /// <summary>Gets the length of the stop in seconds.</summary>
    public required int LengthSeconds { get; init; }

    /// <summary>Gets the cause with the most seconds, ties by enum order.</summary>
    public required GroundStopCause Cause { get; init; }

    /// <summary>Gets the taxiway the aircraft was on as the stop started, or null when it was on none.</summary>
    public required string? Taxiway { get; init; }

    /// <summary>Gets the seconds of the stop by cause, every cause present.</summary>
    public required IReadOnlyDictionary<GroundStopCause, int> SecondsByCause { get; init; }
}

/// <summary>The ground throughput report of one run. Times are seconds.</summary>
public sealed record GroundThroughputReport
{
    /// <summary>Gets the number of seconds sampled.</summary>
    public required int SampledSeconds { get; init; }

    /// <summary>Gets the departures that reached their departure bar.</summary>
    public required ThroughputCount Departures { get; init; }

    /// <summary>Gets the arrivals that touched down.</summary>
    public required ThroughputCount Touchdowns { get; init; }

    /// <summary>Gets the arrivals that reached a stand.</summary>
    public required ThroughputCount GateIns { get; init; }

    /// <summary>Gets the median of each aircraft's longest stop.</summary>
    public required double MedianLongestStopSeconds { get; init; }

    /// <summary>Gets the longest stop of any aircraft.</summary>
    public required int LongestStopSeconds { get; init; }

    /// <summary>Gets the stopped seconds of all aircraft by cause, every cause present.</summary>
    public required IReadOnlyDictionary<GroundStopCause, int> StoppedSecondsByCause { get; init; }

    /// <summary>Gets the ten longest stops, one per aircraft, longest first.</summary>
    public required IReadOnlyList<GroundStopRecord> LongestStops { get; init; }

    /// <summary>Gets the gate delay of the departures the AI drives.</summary>
    public required GateDelayStats AiDrivenGateDelay { get; init; }

    /// <summary>Gets the gate delay of the departures a preset drives.</summary>
    public required GateDelayStats PresetGateDelay { get; init; }

    /// <summary>Gets the number of aircraft still on their stand at the end.</summary>
    public required int StillAtGate { get; init; }
}
