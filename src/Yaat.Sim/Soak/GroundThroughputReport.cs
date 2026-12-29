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

/// <summary>An aircraft that has stood still for <see cref="GroundStandstill.StuckAtEndSeconds"/> or longer at the last sample.</summary>
public sealed record StuckAircraftRecord
{
    /// <summary>Gets the callsign.</summary>
    public required string Callsign { get; init; }

    /// <summary>Gets how long it has stood still, in seconds.</summary>
    public required int StoppedSeconds { get; init; }

    /// <summary>Gets the name of its phase, or null when it has none.</summary>
    public required string? Phase { get; init; }

    /// <summary>Gets the taxiway it was on as the stop started, or null when it was on none.</summary>
    public required string? Taxiway { get; init; }

    /// <summary>Gets the cause with the most seconds of the stop, ties by enum order.</summary>
    public required GroundStopCause Cause { get; init; }

    /// <summary>Gets the callsigns it waits for, in ordinal order; empty when it waits for no aircraft.</summary>
    public required IReadOnlyList<string> WaitsFor { get; init; }

    /// <summary>Gets the members of the circle of waits it is in; empty when it is in none.</summary>
    public required IReadOnlyList<string> CircleMembers { get; init; }
}

/// <summary>What a circle of waits is about; the first that fits.</summary>
public enum WaitCircleKind
{
    /// <summary>A member stands where its push ended.</summary>
    Alley,

    /// <summary>A member's push waits on its stand for an aircraft in its path.</summary>
    Stand,

    /// <summary>Neither.</summary>
    Other,
}

/// <summary>Aircraft standing at the last sample that wait for each other in a circle, each long enough to be gridlocked.</summary>
public sealed record WaitCircle
{
    /// <summary>Gets the callsigns, each waiting for the next and the last for the first, from the ordinal-first one.</summary>
    public required IReadOnlyList<string> Members { get; init; }

    /// <summary>Gets what the circle is about.</summary>
    public required WaitCircleKind Kind { get; init; }
}

/// <summary>One unbroken wait at an explicit hold short the aircraft was not cleared past.</summary>
/// <param name="Callsign">The callsign.</param>
/// <param name="Target">What it held short of, or null when the bar names nothing.</param>
/// <param name="StartSeconds">The scenario elapsed second the wait started.</param>
/// <param name="LengthSeconds">The length of the wait in seconds.</param>
public sealed record BarHoldRecord(string Callsign, string? Target, double StartSeconds, int LengthSeconds);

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

    /// <summary>Gets the aircraft stuck at the last sample, in ordinal callsign order.</summary>
    public required IReadOnlyList<StuckAircraftRecord> StuckAtEnd { get; init; }

    /// <summary>Gets the circles of waits standing at the last sample, in ordinal order of their members.</summary>
    public required IReadOnlyList<WaitCircle> Circles { get; init; }

    /// <summary>Gets every wait at an explicit hold short, in ordinal callsign order, then by start.</summary>
    public required IReadOnlyList<BarHoldRecord> BarHolds { get; init; }

    /// <summary>Gets the gate delay of the departures the AI drives.</summary>
    public required GateDelayStats AiDrivenGateDelay { get; init; }

    /// <summary>Gets the gate delay of the departures a preset drives.</summary>
    public required GateDelayStats PresetGateDelay { get; init; }

    /// <summary>Gets the number of aircraft still on their stand at the end.</summary>
    public required int StillAtGate { get; init; }
}
