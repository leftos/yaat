using System.Text.Json.Serialization;
using Yaat.Sim.Pilot;

namespace Yaat.Sim.Simulation.Snapshots;

/// <summary>
/// Top-level snapshot of the entire simulation state at a point in time.
/// </summary>
public sealed class StateSnapshotDto
{
    /// <summary>
    /// Schema version of the snapshot DTO structure. Incremented when fields are
    /// added, renamed, or change type. On deserialization, <see cref="SnapshotSchemaMigrator"/>
    /// upgrades older schemas to <see cref="SnapshotSchemaMigrator.CurrentSchemaVersion"/>.
    /// If migration is not possible, it throws <see cref="SnapshotSchemaException"/>.
    /// </summary>
    public int SchemaVersion { get; set; } = SnapshotSchemaMigrator.CurrentSchemaVersion;

    public required double ElapsedSeconds { get; init; }
    public required RngState Rng { get; init; }
    public string? WeatherJson { get; init; }

    /// <summary>
    /// One entry per frequency key that has anything to restore (<see cref="SimulationWorld.Frequencies"/>), in key
    /// order: its meter's transmissions and its queue and gates. Written only when some frequency has either, so a quiet
    /// run is left out of the JSON and restores every frequency empty. Settable for <see cref="SnapshotSchemaMigrator"/>,
    /// which moves a pre-V65 <see cref="LegacyFrequency"/> and <see cref="LegacyFrequencyTransmissions"/> under
    /// <see cref="SimulationWorld.DefaultFrequencyKey"/>.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<FrequencySnapshotDto>? Frequencies { get; set; }

    /// <summary>
    /// The pre-V65 single frequency's meter transmissions. Read only so <see cref="SnapshotSchemaMigrator"/> can move them
    /// into <see cref="Frequencies"/> (filled first from a pre-V39 <see cref="LegacyFrequencyTransmissionTimes"/>); nulled
    /// there, so a rewritten snapshot drops it.
    /// </summary>
    [JsonPropertyName("FrequencyTransmissions")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<FrequencyTransmissionDto>? LegacyFrequencyTransmissions { get; set; }

    /// <summary>
    /// The pre-V65 single frequency's queue and gates. Read only so <see cref="SnapshotSchemaMigrator"/> can move them into
    /// <see cref="Frequencies"/>; nulled there, so a rewritten snapshot drops it.
    /// </summary>
    [JsonPropertyName("Frequency")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public FrequencyStateDto? LegacyFrequency { get; set; }

    /// <summary>
    /// The pre-V39 meter: the second each transmission started, with no duration. Read only so
    /// <see cref="SnapshotSchemaMigrator"/> can turn it into <see cref="LegacyFrequencyTransmissions"/>; nulled there, so a
    /// rewritten snapshot drops it.
    /// </summary>
    [JsonPropertyName("FrequencyTransmissionTimes")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<double>? LegacyFrequencyTransmissionTimes { get; set; }

    public required List<AircraftSnapshotDto> Aircraft { get; init; }
    public required ScenarioSnapshotDto Scenario { get; init; }
    public ServerSnapshotDto? Server { get; init; }
}

/// <summary>
/// One frequency of the snapshot: its key (<see cref="SimulationWorld.FrequencyKeyFor"/>), the transmissions its meter
/// recorded in recording order, and its queue and gates; each part is left out when empty.
/// </summary>
public sealed class FrequencySnapshotDto
{
    public required string Key { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<FrequencyTransmissionDto>? Transmissions { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public FrequencyStateDto? State { get; init; }
}

/// <summary>
/// One transmission on a frequency's meter: keyed at <see cref="Start"/> (sim seconds) for
/// <see cref="Duration"/> seconds.
/// </summary>
public sealed record FrequencyTransmissionDto
{
    public required double Start { get; init; }
    public required double Duration { get; init; }
}

/// <summary>
/// A frequency's queue and gates: the lines waiting to speak in queue order, the read-backs it is holding for,
/// the second it is next free, and the controller-response gate.
/// </summary>
public sealed class FrequencyStateDto
{
    public List<PilotTransmissionDto> Pending { get; init; } = [];
    public List<AwaitedReadbackDto> AwaitingReadbacks { get; init; } = [];
    public double NextAvailableAtSeconds { get; init; }
    public string? AwaitingControllerResponseTo { get; init; }
    public bool AwaitingControllerResponseIsCheckIn { get; init; }
    public double AwaitingControllerResponseSinceSeconds { get; init; }

    /// <summary>The second a garble's hold on the other pilots' calls ends; left out while no garble is held.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public double? GarbleHoldUntilSeconds { get; init; }

    /// <summary>
    /// Whether the other pilots' calls wait until every re-call has aired, the controller having answered the garble; left
    /// out while false.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool HoldUntilRecallsAired { get; init; }

    /// <summary>The pilot an unaddressed stand by holds; left out while none is held.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? StandByCallsign { get; init; }

    /// <summary>The second the stood-by pilot's hold ends; left out while none is held.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public double? StandByUntilSeconds { get; init; }
}

/// <summary>
/// One queued pilot line. <see cref="PilotTransmission.LoadBand"/> is not carried: it is stamped only when the line is
/// dequeued, so every queued entry holds its default.
/// </summary>
public sealed record PilotTransmissionDto
{
    public required string Callsign { get; init; }
    public required string Text { get; init; }
    public required string SpeechText { get; init; }
    public required string SourceKind { get; init; }
    public required PilotTransmissionKind Kind { get; init; }
    public required double CanonicalAirtimeSeconds { get; init; }
    public bool IsInitialContact { get; init; }
    public bool IsRepeat { get; init; }

    /// <summary>A departure read-back's clearance (<see cref="PilotTransmission.TakeoffClearanceTransmission"/>); left out while null.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? TakeoffClearanceTransmission { get; init; }

    /// <summary>A re-call's earliest key second (<see cref="PilotTransmission.EarliestKeySeconds"/>); left out while null.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public double? EarliestKeySeconds { get; init; }

    public static PilotTransmissionDto From(PilotTransmission transmission) =>
        new()
        {
            Callsign = transmission.Callsign,
            Text = transmission.Text,
            SpeechText = transmission.SpeechText,
            SourceKind = transmission.SourceKind,
            Kind = transmission.Kind,
            CanonicalAirtimeSeconds = transmission.CanonicalAirtimeSeconds,
            IsInitialContact = transmission.IsInitialContact,
            IsRepeat = transmission.IsRepeat,
            TakeoffClearanceTransmission = transmission.TakeoffClearanceTransmission,
            EarliestKeySeconds = transmission.EarliestKeySeconds,
        };

    public PilotTransmission ToTransmission() =>
        new(Callsign, Text, SpeechText, SourceKind, Kind, CanonicalAirtimeSeconds)
        {
            IsInitialContact = IsInitialContact,
            IsRepeat = IsRepeat,
            TakeoffClearanceTransmission = TakeoffClearanceTransmission,
            EarliestKeySeconds = EarliestKeySeconds,
        };
}

/// <summary>
/// One read-back the frequency is holding for, from the second its instruction was dispatched.
/// <see cref="PendingIndex"/> is its transmission's index in the restored pending queue — the same object, so the
/// reference match that gives it airtime priority survives the round-trip. Only an entry whose transmission is still
/// queued is written: one that has left the queue could never be reference-equal to a restored object.
/// </summary>
public sealed record AwaitedReadbackDto
{
    public required int PendingIndex { get; init; }
    public required double SinceSeconds { get; init; }
}

/// <summary>
/// Timestamped snapshot within a recording. Pairs a snapshot with its position
/// in the action log so hybrid replay can start from the correct action index.
/// </summary>
public sealed class TimedSnapshot
{
    public required double ElapsedSeconds { get; init; }
    public required int ActionIndex { get; init; }
    public required StateSnapshotDto State { get; init; }
}
