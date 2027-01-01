using System.Text.Json.Serialization;
using Yaat.Sim.Simulation.Eram;

namespace Yaat.Sim.Simulation.Snapshots;

/// <summary>
/// Engine-level state outside the aircraft list and the scenario: consolidation overrides, conflict alerts, the
/// beacon code pool, the per-connection position selections, the attended CRC positions, the flight strips
/// and vTDLS session, the tower lists' dwell entries, the ERAM CRR groups and the ERAM conflict-alert settings.
/// </summary>
public sealed class ServerSnapshotDto
{
    public Dictionary<string, ConsolidationOverrideDto>? ConsolidationOverrides { get; init; }
    public List<ActiveConflictDto>? ActiveConflicts { get; init; }

    /// <summary>Latched <c>CASUP</c> suppressions (<c>ConflictAlertState.LatchedSuppressions</c>); null when none.</summary>
    public List<LatchedConflictSuppressionDto>? LatchedConflictSuppressions { get; init; }
    public List<EramActiveConflictDto>? EramConflicts { get; init; }
    public BeaconCodePoolDto? BeaconCodePool { get; init; }

    /// <summary>Connection id → the position it selected with a bare <c>AS</c>. Absent in pre-feature snapshots (restores empty).</summary>
    public Dictionary<string, TrackOwnerDto>? PositionSelections { get; init; }

    /// <summary>The vNAS position ids a CRC client was working. Absent in pre-feature snapshots (restores empty).</summary>
    public List<string>? AttendedPositionIds { get; init; }

    /// <summary>The flight strips, their bays and the printer queues. Absent in pre-feature snapshots (restores empty).</summary>
    public FlightStripSnapshotDto? Strips { get; init; }

    /// <summary>The vTDLS session: items, dumped lockout, active ops configs, pending auto-WILCOs. Absent in pre-feature snapshots (restores empty).</summary>
    public TdlsSnapshotDto? Tdls { get; init; }

    /// <summary>Each STARS P-list's aircraft with the second they came into range at. Absent in pre-feature snapshots (restores empty).</summary>
    public TowerListSnapshotDto? TowerLists { get; init; }

    /// <summary>
    /// The ERAM Continuous Range Readout groups, in label order so two passes of the same run capture the same bytes.
    /// Absent when the session holds none, which is also what a pre-feature snapshot looks like (restores empty).
    /// </summary>
    public List<EramCrrGroupSnapshotDto>? CrrGroups { get; init; }

    /// <summary>
    /// The ERAM conflict-alert settings of every facility that holds a non-default one, in facility order so two passes
    /// of the same run capture the same bytes. Absent when every facility is at the defaults, which is also what a
    /// pre-feature snapshot looks like (restores the defaults).
    /// </summary>
    public List<EramConflictSettingsSnapshotDto>? EramConflictSettings { get; init; }

    /// <summary>
    /// The ERAM sector messages (the <c>SM</c> entry), in facility then sector order so two passes of the same run
    /// capture the same bytes. Absent when no sector holds one, which is also what a pre-feature snapshot looks like
    /// (restores none).
    /// </summary>
    public List<EramSectorMessageSnapshotDto>? EramSectorMessages { get; init; }

    /// <summary>
    /// The entered ERAM weather reports (the <c>WX</c> entry), in station order so two passes of the same run capture the
    /// same bytes. Absent when no station holds one, which is also what a pre-feature snapshot looks like (restores none).
    /// </summary>
    public List<EramWeatherReportSnapshotDto>? EramWeatherReports { get; init; }
}

/// <summary>One station's entered ERAM weather report: the station, the typed HHMM, the text and the instant it was entered.</summary>
public sealed class EramWeatherReportSnapshotDto
{
    public required string StationId { get; init; }
    public required string ObservationTime { get; init; }
    public required string Text { get; init; }
    public required DateTime EnteredAtUtc { get; init; }
}

/// <summary>One sector's ERAM sector message: the facility and sector it was left for, and its text.</summary>
public sealed class EramSectorMessageSnapshotDto
{
    public required string FacilityId { get; init; }
    public required string SectorId { get; init; }
    public required string Text { get; init; }
}

/// <summary>One facility's ERAM conflict-alert settings; the sector lists are in ordinal order.</summary>
public sealed class EramConflictSettingsSnapshotDto
{
    public required string FacilityId { get; init; }
    public required bool CaFunctionOn { get; init; }
    public required bool MciFunctionOn { get; init; }
    public required List<string> CaDisplayOffSectors { get; init; }
    public required List<string> MciDisplayOffSectors { get; init; }
}

/// <summary>One CRR group: its label, colour and location. Membership is the aircraft's, so none of it is here.</summary>
public sealed class EramCrrGroupSnapshotDto
{
    public required string Label { get; init; }
    public required EramCrrColor Color { get; init; }
    public required double Latitude { get; init; }
    public required double Longitude { get; init; }
}

public sealed class ConsolidationOverrideDto
{
    public required string ReceivingTcpId { get; init; }
    public required bool IsBasic { get; init; }
}

public sealed class ActiveConflictDto
{
    public required string Id { get; init; }
    public required string CallsignA { get; init; }
    public required string CallsignB { get; init; }
    public required bool IsAcknowledged { get; init; }

    /// <summary>Whether a <c>CASUP</c> suppressed the alert. False on a snapshot written before the field existed.</summary>
    public bool Suppressed { get; init; }

    /// <summary>The suppression the last conflict-alert pass reported to the host. False on a snapshot written before the field existed.</summary>
    public bool PublishedSuppressed { get; init; }
}

public sealed class LatchedConflictSuppressionDto
{
    public required string Id { get; init; }
    public required string CallsignA { get; init; }
    public required string CallsignB { get; init; }
}

public sealed class EramActiveConflictDto
{
    public required string Id { get; init; }
    public required string CallsignA { get; init; }
    public required string CallsignB { get; init; }
    public string? OwnerFacilityA { get; init; }
    public string? OwnerFacilityB { get; init; }

    /// <summary>The Mode-C intruder side of a controlled-vs-uncontrolled alert. Null on a snapshot written before the field existed.</summary>
    public string? IntruderCallsign { get; init; }

    /// <summary>Whether a <c>CO</c> entry suppressed the alert. False on a snapshot written before the field existed.</summary>
    public bool Suppressed { get; init; }

    /// <summary>The suppression the last conflict-alert pass reported to the host. False on a snapshot written before the field existed.</summary>
    public bool PublishedSuppressed { get; init; }
}

public sealed class BeaconCodePoolDto
{
    public Dictionary<uint, string>? AssignedCodes { get; init; }

    /// <summary>Sequential-fallback cursor (used when no banks are configured). 0 ⇒ restore to default 0001.</summary>
    public uint NextCandidate { get; init; }

    /// <summary>Per-bank draw cursors, keyed by the deterministic bank key (Start*10000+End).</summary>
    public Dictionary<int, uint>? BankCursors { get; init; }

    /// <summary>The random stream of a pool that draws at random; absent while codes are handed out in order.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public RngState? Rng { get; init; }

    /// <summary>
    /// Every code the pool holds as used, ascending, those of flights that have not spawned included; a restore puts this list back
    /// in place of <see cref="AssignedCodes"/>, which names only the aircraft present. Absent in a session that gives codes in order.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<uint>? UsedCodes { get; init; }
}
