using System.Text.Json.Serialization;

namespace Yaat.Sim.Simulation.Snapshots;

public sealed class ControlTargetsDto
{
    public double? TargetTrueHeadingDeg { get; init; }
    public int? PreferredTurnDirection { get; init; }
    public double? TurnRateOverride { get; init; }
    public double? TargetAltitude { get; init; }
    public double? AltitudeFloor { get; init; }
    public double? AltitudeCeiling { get; init; }
    public double? DesiredVerticalRate { get; init; }
    public double? TargetSpeed { get; init; }
    public double? DesiredDecelRate { get; init; }
    public double? DesiredAccelRate { get; init; }
    public double? SpeedFloor { get; init; }
    public double? SpeedCeiling { get; init; }
    public double? AssignedMagneticHeadingDeg { get; init; }
    public double? AssignedAltitude { get; init; }
    public double? AssignedSpeed { get; init; }
    public required bool HasExplicitSpeedCommand { get; init; }
    public bool SpeedCommandIsControllerIssued { get; init; }
    public bool SpeedOverridesFinalGate { get; init; }

    // Additive, no schema bump: written only when true, so older snapshots (and their hashes) are unchanged and restore false.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool SpeedLimitsLifted { get; init; }

    // Schema 38: written only when true; a schema-37 snapshot has none and restores false (no SMAX in force).
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool SpeedMaxHeld { get; init; }

    // Schema 47: the transmission that accepted the speed in force, written only when set; an older snapshot has none and
    // restores null (no speed accepted in any known transmission).
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? AssignedSpeedTransmissionId { get; init; }

    // Additive, no schema bump: written only when true, so older snapshots (and their hashes) are unchanged and restore false
    // (the assigned speed is not a handed-over Mach).
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool AssignedSpeedFromMach { get; init; }

    public bool HasExplicitTurnRate { get; init; }
    public double? TargetMach { get; init; }
    public List<NavigationTargetDto>? NavigationRoute { get; init; }

    // Additive, no schema bump: the fixes sequenced on the current route, written only when there are any, so a snapshot
    // with none (and its hash) is unchanged. An older snapshot has none and restores null (unknown), which refuses nothing.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<string>? SequencedFixes { get; init; }

    // Additive, no schema bump, written the same way: the fixes a direct dropped from the route without flying them.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<string>? DroppedFixes { get; init; }
}

public sealed class NavigationTargetDto
{
    public required string Name { get; init; }
    public required LatLon Position { get; init; }
    public AltitudeRestrictionDto? AltitudeRestriction { get; init; }
    public SpeedRestrictionDto? SpeedRestriction { get; init; }
    public required bool IsFlyOver { get; init; }

    // V53: written only when true; an older snapshot has none and restores false.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool IsClearanceLimitDirect { get; init; }

    // V53: written only when set; an older snapshot has none and restores null.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public double? ArrivalTrueCourse { get; init; }

    // Additive, no schema bump: written only when true; an older snapshot has none and restores false.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool ForceFlyBy { get; init; }

    // Additive, no schema bump: the true course of a course-to-fix leg (a hold's inbound leg), written only when set; an older
    // snapshot has none and restores null, a direct to the fix.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public double? InboundCourseTrueDeg { get; init; }

    public double? RevertAltitude { get; init; }
    public double? RevertAssignedAltitude { get; init; }
    public double? RevertSpeed { get; init; }
    public double? RevertAssignedSpeed { get; init; }

    // Additive, no schema bump: written only when true, so older snapshots (and their hashes) are unchanged and restore false
    // (the revert's assigned speed is not a handed-over Mach).
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool RevertAssignedSpeedFromMach { get; init; }

    // Schema 38: written only when true; a schema-37 snapshot has none and restores false.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool RevertSpeedMax { get; init; }

    // Additive, no schema bump: absent in older snapshots, which restore as "no bound to restore".
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public double? RevertSpeedFloor { get; init; }

    // Additive, no schema bump: absent in older snapshots, which restore as "no bound to restore".
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public double? RevertSpeedCeiling { get; init; }

    // Additive, no schema bump: a SpeedResumeKind code, absent in older snapshots, which restore as "no resume".
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? RevertResume { get; init; }

    // Additive, no schema bump: absent in older snapshots, which restore as "no Mach revert".
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public double? RevertMach { get; init; }

    // Additive, no schema bump: absent in older snapshots, which restore as an explicit Mach hold.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? RevertMachExplicit { get; init; }

    public double? TerminalCourseMagnetic { get; init; }

    // Additive, no schema bump: absent in older snapshots, which restore as "no CFIX stamp".
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? CrossingTransmissionId { get; init; }

    // Schema 37: a schema-36 snapshot has none; the migrator copies CrossingTransmissionId onto each fix that carries a speed.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? SpeedTransmissionId { get; set; }
}

public sealed class AltitudeRestrictionDto
{
    public required int Type { get; init; }
    public required int Altitude1 { get; init; }
    public int? Altitude2 { get; init; }

    // Schema 44: who wrote the restriction, a CifpAltitudeRestrictionSource code; written only when not Procedure. Settable
    // for SnapshotSchemaMigrator, which stamps a pre-V44 fix's crossing restriction Atc from its CrossingTransmissionId.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public int Source { get; set; }
}

public sealed class SpeedRestrictionDto
{
    public required int Type { get; init; }
    public required int Speed { get; init; }

    // Legacy snapshots only ever wrote Type=1 (the old IsMaximum=true), so 0 and 1 both map back to
    // AtOrBelow; new restriction types use distinct codes. Kept in one place so every snapshot
    // round-trip that carries a speed restriction shares the same wire mapping.
    public static int ToTypeCode(Data.Vnas.CifpSpeedRestrictionType type) =>
        type switch
        {
            Data.Vnas.CifpSpeedRestrictionType.AtOrAbove => 2,
            Data.Vnas.CifpSpeedRestrictionType.Mandatory => 3,
            _ => 1,
        };

    public static Data.Vnas.CifpSpeedRestrictionType FromTypeCode(int type) =>
        type switch
        {
            2 => Data.Vnas.CifpSpeedRestrictionType.AtOrAbove,
            3 => Data.Vnas.CifpSpeedRestrictionType.Mandatory,
            _ => Data.Vnas.CifpSpeedRestrictionType.AtOrBelow,
        };
}

public sealed class ProcedureLegDto
{
    public required int Type { get; init; }
    public string? FixName { get; init; }
    public LatLon? FixPosition { get; init; }
    public double? CourseMagnetic { get; init; }
    public double? TargetAltitudeFt { get; init; }
    public bool TerminatesOnNextLegIntercept { get; init; }
    public string? Turn { get; init; }
    public AltitudeRestrictionDto? AltitudeRestriction { get; init; }
    public SpeedRestrictionDto? SpeedRestriction { get; init; }
    public required bool IsFlyOver { get; init; }
    public LatLon? TerminationReferencePosition { get; init; }
    public double? TerminationDistanceNm { get; init; }
    public double? TerminationRadialMagnetic { get; init; }
    public double? RadialDeclinationDeg { get; init; }

    /// <summary>The turn onto course after an obstacle departure's last leg, "L" or "R"; written only when set.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? OnCourseTurn { get; init; }

    /// <summary>The obstacle departure's last leg joins the route ahead; written only when true, and absent reads as false.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? JoinsRouteAhead { get; init; }

    /// <summary>A climb-in-hold leg's inbound course in true whole degrees; written only when set.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? HoldInboundTrueDeg { get; init; }

    /// <summary>A climb-in-hold leg's published leg time in minutes; written only when set, and absent reads as the standard.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public double? HoldLegMinutes { get; init; }

    /// <summary>A climb-over-airport leg's orbit radius in nautical miles; written only when set.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public double? OrbitRadiusNm { get; init; }

    /// <summary>A climb-over-airport leg's distance limit from the airport in nautical miles; written only when set.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public double? RemainWithinNm { get; init; }

    /// <summary>
    /// A climb-over-airport leg's published crossing course, or a VCOA crossing leg's (a direct-to-fix leg) course after its fix,
    /// magnetic degrees; written only when set.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public double? CrossingCourseMagnetic { get; init; }

    /// <summary>A climb-over-airport leg's airport ident; written only when set.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? AirportId { get; init; }

    /// <summary>An obstacle departure leg's speed limit and its end; written only when set, and absent reads as none.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public ProcedureSpeedLimitDto? SpeedLimit { get; init; }

    /// <summary>An obstacle departure crossing floor at the leg's fix, in feet; written only when set, and absent reads as none.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? CrossingAtOrAboveFt { get; init; }

    /// <summary>A climb hold inserted in flight at a crossing fix reached low; written only when true, and absent reads as false.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? UnplannedCrossingHold { get; init; }

    /// <summary>
    /// A SID's joined direct-to-fix leg that ends once its published turn is complete; written only when true, and absent reads
    /// as false.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? EndsAfterTurn { get; init; }
}

/// <summary>
/// A procedure leg's speed limit (<see cref="ProcedureSpeedLimit"/>): the highest indicated airspeed in knots, what ends it by its
/// <see cref="ProcedureSpeedLimitEnd"/> name, and the altitude an <c>Altitude</c> end reads.
/// </summary>
public sealed class ProcedureSpeedLimitDto
{
    public required int MaxKias { get; init; }
    public required string End { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? AltitudeFt { get; init; }
}
