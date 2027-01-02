using System.Text.Json.Serialization;
using Yaat.Sim.Phases.Tower;

namespace Yaat.Sim.Simulation.Snapshots;

public sealed class AircraftApproachStateDto
{
    public string? Expected { get; init; }
    public PendingApproachDto? PendingClearance { get; init; }
    public required bool HasReportedFieldInSight { get; init; }
    public required bool HasReportedTrafficInSight { get; init; }

    /// <summary>
    /// The reason a committed loss of visual reference was kept from going around (<c>AircraftApproachState.SuppressedVisualLoss</c>).
    /// Written only when set, so an aircraft with none serializes as before; an older snapshot reads None.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public AutoGoAroundReasons SuppressedVisualLoss { get; init; }
    public string? LastReportedTrafficCallsign { get; init; }

    /// <summary>
    /// Every traffic reported in sight, sorted. Written only when there is any; a snapshot without it remembers
    /// <see cref="LastReportedTrafficCallsign"/> alone.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<string>? ReportedTraffic { get; init; }

    public string? FollowingCallsign { get; init; }

    /// <summary>
    /// Per-aircraft final-approach-speed settle distance (NM). Nullable / non-required so older
    /// snapshots default to <see langword="null"/> → the phase's 2.0 NM competent floor.
    /// </summary>
    public double? FinalApproachFasReachGateNm { get; init; }

    /// <summary>
    /// In-trail auto-spacing released latch. Non-required so older snapshots default to
    /// <see langword="false"/>.
    /// </summary>
    public bool AutoSpacingReleased { get; init; }

    /// <summary>
    /// Same-runway arrival-protection ceiling ownership: the ceiling the pass stamped, and the one it displaced.
    /// Both nullable / non-required so older snapshots default to <see langword="null"/> — no ceiling is attributed
    /// to the pass, and it re-engages on the next tick if the conflict is still predicted.
    /// </summary>
    public double? SameRunwayProtectionCeilingKts { get; init; }
    public double? SameRunwayProtectionDisplacedCeilingKts { get; init; }

    /// <summary>
    /// The pass's "tower has instructed final approach speed" latch. Non-required so older snapshots default to
    /// <see langword="false"/> — the instruction is re-issued on the next tick if the conflict is still predicted and
    /// the follower is still outside the §5-7-1.b.4 window.
    /// </summary>
    public bool SameRunwayProtectionFasInstructed { get; init; }

    /// <summary>
    /// The pass's drop-out debounce clock (simulated seconds). Non-required so older snapshots default to 0 — a
    /// restore taken while the pass was holding a reduction across a momentary drop-out starts the debounce over,
    /// which at worst holds that reduction for the full hysteresis again rather than releasing it early.
    /// </summary>
    public double SameRunwayProtectionDropoutSeconds { get; init; }

    /// <summary>
    /// Deferred REPORT command armed state. All non-required so older snapshots default to
    /// unarmed (<see langword="false"/> / <see langword="null"/>).
    /// </summary>
    public bool ReportArmedCrosswind { get; init; }
    public bool ReportArmedDownwind { get; init; }
    public bool ReportArmedBase { get; init; }
    public bool ReportArmedFinal { get; init; }
    public bool ReportArmedMidfield { get; init; }
    public int? ReportFinalMileTarget { get; init; }
    public string? ReportAtFixName { get; init; }
    public double? ReportAtFixLat { get; init; }
    public double? ReportAtFixLon { get; init; }

    /// <summary>
    /// The REPORT REACHING / LEAVING altitudes and the previous report sample's altitude. Written only when set, so a
    /// snapshot with neither armed serializes as before; absent, they restore unarmed.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? ReportReachingAltitudeFt { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? ReportLeavingAltitudeFt { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public double? ReportLastSampleAltitudeFt { get; init; }

    /// <summary>Whether the REPORT LEAVING aircraft has been near the altitude since arming; written only when true.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool ReportLeavingNearSideSeen { get; init; }
}
