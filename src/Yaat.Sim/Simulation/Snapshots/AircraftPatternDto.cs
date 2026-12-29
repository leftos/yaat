using System.Text.Json.Serialization;

namespace Yaat.Sim.Simulation.Snapshots;

public sealed class AircraftPatternDto
{
    public double? SizeOverrideNm { get; init; }
    public double? AltitudeOverrideFt { get; init; }

    /// <summary>The runway the altitude override was given for ("OAK 28R"); null without one, or when it is not known.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? AltitudeOverrideRunway { get; init; }

    /// <summary>Pattern runway of a crossing warning not yet voiced; null when none is owed.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? PendingCrossingPatternRunway { get; init; }

    /// <summary>Crossed runway of a crossing warning not yet voiced.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? PendingCrossingCrossedRunway { get; init; }

    /// <summary>Tightest flyable width (nm) of a crossing warning not yet voiced.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public double? PendingCrossingTightestFlyableNm { get; init; }

    /// <summary>The pattern runways and sides already warned about as crossing another runway ("28L Left"); null when none.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<string>? WarnedRunwayCrossings { get; init; }

    /// <summary>
    /// Persistent pattern direction (0=Left, 1=Right). Null when no MLT/MRT was issued
    /// or after CLAND/LAHSO. Old snapshots without this field default to null.
    /// </summary>
    public byte? TrafficDirection { get; init; }

    /// <summary>
    /// Pending EXT pre-arm: when true, PhaseRunner sets IsExtended on the first UpwindPhase
    /// of the next appended circuit and clears the flag. Null/absent in old snapshots
    /// (treated as false on load).
    /// </summary>
    public bool? ExtendNextUpwind { get; init; }

    /// <summary>
    /// Pending pattern-entry modifier (EXT leg / SA / MNA) for a queued-but-unbuilt entry.
    /// Kind (0=ExtendLeg, 1=ShortApproach, 2=NormalApproach) and target leg travel together;
    /// both null/absent in old snapshots (treated as no pending modifier on load).
    /// </summary>
    public byte? PendingEntryModifierKind { get; init; }

    /// <summary>Target pattern leg for the pending modifier (matches PatternEntryLeg). See <see cref="PendingEntryModifierKind"/>.</summary>
    public byte? PendingEntryModifierLeg { get; init; }

    /// <summary>
    /// True when the pending modifier targets the circuit the cycle terminator in progress will append,
    /// rather than a queued pattern entry. Additive and nullable: absent in old snapshots and when the
    /// modifier targets a queued entry, and restored as false.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? PendingEntryModifierForNextCircuit { get; init; }

    /// <summary>
    /// Landing/option clearance pre-issued for a queued-but-unbuilt pattern entry (matches
    /// ClearanceType). Null/absent in old snapshots (treated as no pre-issued clearance on load).
    /// </summary>
    public byte? PendingLandingClearanceType { get; init; }

    /// <summary>
    /// Runway the pre-issued clearance names. Travels with <see cref="PendingLandingClearanceType"/>;
    /// either both are present or the aircraft has no pre-issued clearance.
    /// </summary>
    public string? PendingLandingClearanceRunwayId { get; init; }

    /// <summary>
    /// Pattern runway named by the pre-issued clearance's MLT/MRT modifier (<c>COPT MLT 28L</c>), applied
    /// to the circuit the queued entry builds. Additive and independently nullable: a clearance without a
    /// modifier, and every snapshot written before the modifier existed, leaves it null and restores
    /// exactly as before.
    /// </summary>
    public string? PendingLandingClearancePatternRunwayId { get; init; }

    /// <summary>
    /// Pattern altitude (ft MSL) named by the pre-issued clearance's MLT/MRT modifier. Additive and
    /// independently nullable, like <see cref="PendingLandingClearancePatternRunwayId"/>.
    /// </summary>
    public int? PendingLandingClearancePatternAltitudeFt { get; init; }

    /// <summary>
    /// At-or-above altitude (ft MSL) of a pre-issued restricted low approach (<c>LA 6</c>). Additive and independently
    /// nullable: absent means no restriction.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? PendingLandingClearanceAtOrAboveFt { get; init; }

    /// <summary>Whether the pre-issued clearance was given with a traffic pattern; absent means it was not.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? PendingLandingClearanceHasTrafficPattern { get; init; }
}
