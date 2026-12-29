using System.Text.Json.Serialization;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Phases.Ground;

namespace Yaat.Sim.Simulation.Snapshots;

// --- Phase List ---

public sealed class PhaseListDto
{
    public RunwayInfoDto? AssignedRunway { get; init; }
    public TaxiRouteDto? TaxiRoute { get; init; }
    public DepartureClearanceDto? DepartureClearance { get; init; }

    // The intersection a line-up and wait at a taxiway hold short lined the aircraft up at (PhaseList.LineUpIntersectionTaxiway). Not
    // `required`: absent on older snapshots, which restore none and read a later takeoff clearance back without it; and not written while
    // null, so a snapshot with none — every snapshot 0 — serializes exactly as it did before the field existed (yaat-server pins
    // snapshot 0's hash).
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? LineUpIntersectionTaxiway { get; init; }
    public int? LandingClearance { get; init; }
    public string? ClearedRunwayId { get; init; }
    public bool ForceLanding { get; init; }
    public bool ForcedRollout { get; init; }
    public int? TrafficDirection { get; init; }
    public RunwayInfoDto? PatternRunway { get; init; }

    // The ELD/ERD downwind width of the circuit being flown (PhaseList.CircuitDownwindWidthNm). Not `required`: absent on older
    // snapshots, where none is set; and not written while null, so a snapshot with none — every snapshot 0 — serializes exactly as it
    // did before the field existed (yaat-server pins snapshot 0's hash).
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public double? CircuitDownwindWidthNm { get; init; }

    // The IFR visual approach's pattern altitude for the circuit being flown (PhaseList.CircuitPatternAltitudeFt). Not `required`:
    // absent on older snapshots, where none is set; and not written while null, so a snapshot with none — every snapshot 0 —
    // serializes exactly as it did before the field existed (yaat-server pins snapshot 0's hash).
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public double? CircuitPatternAltitudeFt { get; init; }

    // The controller's "at or above" altitude for the circuit or visual approach being flown (PhaseList.PatternAltitudeFloorFt). Not
    // `required`: absent on older snapshots, where none is set; and not written while null, so a snapshot with none — every snapshot 0
    // — serializes exactly as it did before the field existed (yaat-server pins snapshot 0's hash).
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public double? PatternAltitudeFloorFt { get; init; }

    // Whether the pilot has asked for lower under that floor (PhaseList.PatternAltitudeFloorAskedLower). Not written while false, so a
    // snapshot that never asked serializes as it did before the field existed; an older snapshot reads false.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool PatternAltitudeFloorAskedLower { get; init; }

    // The option modifier's altitude change deferred to the runway-transition circuit (PhaseList.TransitionPatternAltitude). Not
    // `required`: absent on older snapshots, where none is armed; and not written while null, so a snapshot with none armed — every
    // snapshot 0 — serializes exactly as it did before the field existed (yaat-server pins snapshot 0's hash).
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public DeferredPatternAltitudeDto? TransitionPatternAltitude { get; init; }
    public RunwayInfoDto? DepartureRunway { get; init; }
    public int? RequestedExit { get; init; }
    public string? RequestedExitTaxiway { get; init; }

    // The runway an HS given during the rollout or exit holds the exit short of (PhaseList.RequestedExit.HoldShortRunway). Not
    // `required`: absent on older snapshots, where none is held short; and not written while null, so a snapshot with none —
    // every snapshot 0 — serializes exactly as it did before the field existed (yaat-server pins snapshot 0's hash).
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? RequestedExitHoldShortRunway { get; init; }

    // The runway a CROSS on the rollout or during the runway exit pre-clears (PhaseList.PreClearedCrossing). Not `required`: absent
    // on older snapshots, where none is stored; and not written while null, so a snapshot with none stored — every snapshot 0 —
    // serializes exactly as it did before the field existed (yaat-server pins snapshot 0's hash).
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? PreClearedCrossing { get; init; }

    // True when RequestedExit is the side a rollout CROSS set (PhaseList.CrossExitPreference). Not written while null, as above.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? RequestedExitIsCrossSide { get; init; }
    public ApproachClearanceDto? ActiveApproach { get; init; }
    public LahsoTargetDto? LahsoHoldShort { get; init; }

    // Taxiways the crew has told the controller it is unable to exit at on this landing: every exit search of the landing and the
    // runway exit skips them until a new instruction names one again. Not `required`: absent on older snapshots, where none is given
    // up; and not written while null, so a snapshot with nothing given up — every snapshot 0 — serializes exactly as it did before
    // the field existed (yaat-server pins snapshot 0's hash).
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<string>? GivenUpExitTaxiways { get; init; }

    // The crew has made its one "unable to exit" call on this landing (PhaseList.ReportedNoExitAhead), shared by the landing and the
    // runway exit. Not `required`: absent on older snapshots, which restore false; and not written while false, so a snapshot of an
    // aircraft that never made the call — every snapshot 0 — serializes exactly as it did before the field existed (yaat-server pins
    // snapshot 0's hash). Settable for SnapshotSchemaMigrator, which moves a pre-V46 RunwayExitPhaseDto.LegacyReportedNoExitAhead here.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool ReportedNoExitAhead { get; set; }

    // The no-exit stop has engaged on this landing (PhaseList.NoExitReachTestActive): every exit search of the landing and the runway
    // exit judges reach while it is set. Not `required` and not written while false, like ReportedNoExitAhead, so every snapshot 0
    // serializes as before.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool NoExitReachTestActive { get; init; }

    // The destination runway the TAXI that stored TaxiRoute on the rollout named (PhaseList.StoredTaxiDestinationRunway). Not
    // `required` and not written while null, so a snapshot with no stored route — every snapshot 0 — serializes as before.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? StoredTaxiDestinationRunway { get; init; }

    // True when RequestedExit is the exit a TAXI on the rollout implied (PhaseList.TaxiImpliedExit), so the restored list shares
    // the instance again. Not `required` and not written while null, so a snapshot with none — every snapshot 0 — serializes as before.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? RequestedExitIsTaxiImplied { get; init; }

    public required int CurrentIndex { get; init; }
    public required List<PhaseDto> Phases { get; init; }
}

/// <summary>A <see cref="Yaat.Sim.Phases.DeferredPatternAltitude"/>; a null <see cref="AltitudeFt"/> is the runway change's clear.</summary>
public sealed class DeferredPatternAltitudeDto
{
    public double? AltitudeFt { get; init; }
}

public sealed class RunwayInfoDto
{
    public required string AirportId { get; init; }
    public required string End1 { get; init; }
    public required string End2 { get; init; }
    public required string Designator { get; init; }
    public required double Lat1 { get; init; }
    public required double Lon1 { get; init; }
    public required double Elevation1Ft { get; init; }
    public required double TrueHeading1Deg { get; init; }
    public required double Lat2 { get; init; }
    public required double Lon2 { get; init; }
    public required double Elevation2Ft { get; init; }
    public required double TrueHeading2Deg { get; init; }
    public required double WidthFt { get; init; }

    /// <summary>
    /// Airport (field) elevation. Nullable: snapshots written before runway ends carried their own
    /// elevations have no value, and <see cref="Yaat.Sim.Phases.RunwayInfo.AirportElevationFt"/> then
    /// falls back to the mean of the two ends — which for those snapshots is exactly what they stored.
    /// </summary>
    public double? AirportElevationFt { get; init; }
}

public sealed class DepartureClearanceDto
{
    public required int Type { get; init; }
    public required DepartureInstructionDto Departure { get; init; }
    public int? AssignedAltitude { get; init; }
    public List<NavigationTargetDto>? DepartureRoute { get; init; }
    public List<ProcedureLegDto>? DepartureProcedureLegs { get; init; }
    public string? DepartureSidId { get; init; }
    public double? SidDepartureHeadingMagnetic { get; init; }
    public bool RvSidDeferHeadingUntilMinAlt { get; init; }
    public bool RvSidHoldRunwayHeading { get; init; }
    public RunwayInfoDto? PatternRunway { get; init; }
    public List<int>? PreClearedHoldShortNodeIds { get; init; }
}

public sealed class ApproachClearanceDto
{
    public required string ApproachId { get; init; }
    public required string AirportCode { get; init; }
    public required string RunwayId { get; init; }
    public required double FinalApproachCourseDeg { get; init; }

    /// <summary>The transition the clearance selected; written only when it selected one, so older snapshots omit it.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? TransitionName { get; init; }

    /// <summary>
    /// Optional lateral anchor (lat/lon) for parallel-offset approaches whose published MAP
    /// is offset from the runway threshold. Null for ordinary approaches; pre-FAC-extractor
    /// snapshots also have these as null and round-trip cleanly.
    /// </summary>
    public double? FinalApproachAnchorLat { get; init; }

    public double? FinalApproachAnchorLon { get; init; }

    public required bool StraightIn { get; init; }
    public required bool Force { get; init; }

    /// <summary>
    /// True when only a lateral intercept is authorized (JFAC/JLOC) and the aircraft holds
    /// altitude until cleared for the approach (CAPP). Defaults false; pre-feature snapshots
    /// omit it and round-trip to legacy descend-on-intercept behavior.
    /// </summary>
    public bool LateralInterceptOnly { get; init; }

    public int? MapAltitudeFt { get; init; }
    public double? MapDistanceNm { get; init; }
    public double? InterceptCaptureDistanceNm { get; init; }
    public double? InterceptCaptureAngleDeg { get; init; }

    /// <summary>The intercept angle the capture's own rule judged; older snapshots omit it and the grade falls back to the
    /// angle against the final approach course.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public double? InterceptCaptureJudgedAngleDeg { get; init; }

    /// <summary>True for a capture made by a JFAC/JLOC join with no approach clearance in force; written only when true,
    /// so older snapshots omit it and restore as a graded capture.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? InterceptCapturedOnJoin { get; init; }

    /// <summary>True when a PTACF forced intercept captured the localizer (the glideslope-
    /// established gate is bypassed for it). Optional (defaults false) so older snapshots and
    /// relaxed JFAC/JLOC joins round-trip to the gated behavior.</summary>
    public bool ForcedInterceptCapture { get; init; }

    /// <summary>The altitude at the localizer capture; older snapshots and clearances with no capture omit it.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public double? InterceptCaptureAltitudeFt { get; init; }

    /// <summary>The altitude against the glideslope at the localizer capture (+ above); omitted with no capture.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public double? InterceptCaptureGsDeviationFt { get; init; }

    /// <summary>The chart's minimum glideslope intercept altitude read at the capture; omitted when none was read.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public double? InterceptCaptureMinGsInterceptFt { get; init; }

    /// <summary>True while a controller's altitude given outside the final approach fix is held until established; written
    /// only when true, so older snapshots omit it and restore unheld.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? AltitudeHeldUntilEstablished { get; init; }

    public MissedApproachHoldDto? MapHold { get; init; }
    public List<ApproachFixDto>? MissedApproachFixes { get; init; }

    /// <summary>The altitude the published missed approach turns at; written only when the procedure has one, so older
    /// snapshots omit it and restore with none (the go-around climbs to the missed-approach altitude before turning).</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? MissedApproachTurnTriggerFt { get; init; }

    /// <summary>The true course (CA, FA) of the missed approach's first leg, flown to the turn altitude; written only when set.
    /// A snapshot made before <see cref="MissedApproachFirstLegMagneticHeadingDeg"/> existed may hold a VA heading here, true.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public double? MissedApproachFirstLegCourseDeg { get; init; }

    /// <summary>The magnetic heading of a VA first leg, flown to the turn altitude; written only for a VA. Optional so
    /// recordings made before the field deserialize cleanly and read null.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public double? MissedApproachFirstLegMagneticHeadingDeg { get; init; }

    /// <summary>The missed approach's closing VM heading (magnetic) or FM course (true); written only when it has one.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public double? MissedApproachFinalHeadingDeg { get; init; }

    /// <summary>True when that closing leg is an FM course (flown as a track), false for a VM heading; written only with it.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? MissedApproachFinalIsCourse { get; init; }
}

public sealed class MissedApproachHoldDto
{
    public required string FixName { get; init; }
    public required double FixLat { get; init; }
    public required double FixLon { get; init; }
    public required int InboundCourse { get; init; }
    public required double LegLength { get; init; }
    public required bool IsMinuteBased { get; init; }
    public required int Direction { get; init; }
}

public sealed class ApproachFixDto
{
    public required string Name { get; init; }
    public required double Lat { get; init; }
    public required double Lon { get; init; }
    public AltitudeRestrictionDto? AltitudeRestriction { get; init; }
    public SpeedRestrictionDto? SpeedRestriction { get; init; }
    public required bool IsFlyOver { get; init; }

    // Schema 58: the transmission of the kept direct's block whose crossing was written on the fix; null in an older
    // snapshot, and for a published restriction or a crossing carried from the route.
    public int? CrossingTransmissionId { get; init; }

    // Schema 58: the maintain given in that same transmission, held from the fix once its crossing is flown at a lead-in;
    // null in an older snapshot, and when the transmission gave none.
    public int? HoldAfterAltitudeFt { get; init; }

    // Schema 60: the transmission of a controller's speed stamped on the fix; null in an older snapshot, and for a
    // published speed.
    public int? SpeedTransmissionId { get; init; }

    // The VI or CI leg flown before the fix until the course into it is intercepted: its heading (magnetic) or course (true),
    // whether it is a course, and the true course into the fix. Written only for a fix with one; null in an older snapshot.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public double? InterceptHeadingDeg { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? InterceptIsCourse { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public double? InterceptInboundCourseDeg { get; init; }

    // The turn direction (a TurnDirection) coded on the missed leg flown to the fix, and on the VI or CI leg flown before
    // it. Written only when set; null in an older snapshot, whose missed turns are made the short way.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? TurnDirection { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? InterceptTurnDirection { get; init; }

    // The true course of the CF leg flown to the fix on the missed approach. Written only when set; null in an older
    // snapshot, whose coded turns are measured on the fix-to-fix bearing.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public double? LegTrueCourseDeg { get; init; }

    public required bool IsFaf { get; init; }
    public required int LegType { get; init; }
    public double? ArcCenterLat { get; init; }
    public double? ArcCenterLon { get; init; }
    public double? ArcRadiusNm { get; init; }
    public required bool IsArc { get; init; }
}

public sealed class LahsoTargetDto
{
    public required double Lat { get; init; }
    public required double Lon { get; init; }
    public required double DistFromThresholdNm { get; init; }
    public required string CrossingRunwayId { get; init; }
}

// --- Departure instruction (polymorphic) ---

[JsonDerivedType(typeof(DefaultDepartureDto), "Default")]
[JsonDerivedType(typeof(RunwayHeadingDepartureDto), "RunwayHeading")]
[JsonDerivedType(typeof(RelativeTurnDepartureDto), "RelativeTurn")]
[JsonDerivedType(typeof(FlyHeadingDepartureDto), "FlyHeading")]
[JsonDerivedType(typeof(OnCourseDepartureDto), "OnCourse")]
[JsonDerivedType(typeof(DirectFixDepartureDto), "DirectFix")]
[JsonDerivedType(typeof(PresentPositionHoverDepartureDto), "PresentPositionHover")]
[JsonDerivedType(typeof(PatternExitDepartureDto), "PatternExit")]
[JsonDerivedType(typeof(ClosedTrafficDepartureDto), "ClosedTraffic")]
[JsonDerivedType(typeof(OdpDepartureDto), "Odp")]
[JsonDerivedType(typeof(VcoaDepartureDto), "Vcoa")]
public abstract class DepartureInstructionDto;

public sealed class DefaultDepartureDto : DepartureInstructionDto;

public sealed class RunwayHeadingDepartureDto : DepartureInstructionDto
{
    /// <summary>True for <c>MSO</c>, which reads back "straight-out departure" rather than "fly runway heading".</summary>
    public bool StraightOut { get; init; }
}

public sealed class RelativeTurnDepartureDto : DepartureInstructionDto
{
    public required int Degrees { get; init; }
    public required int Direction { get; init; }
}

public sealed class FlyHeadingDepartureDto : DepartureInstructionDto
{
    public required double MagneticHeadingDeg { get; init; }
    public int? Direction { get; init; }
}

public sealed class OnCourseDepartureDto : DepartureInstructionDto;

public sealed class DirectFixDepartureDto : DepartureInstructionDto
{
    public required string FixName { get; init; }
    public required double Lat { get; init; }
    public required double Lon { get; init; }
    public int? Direction { get; init; }
}

public sealed class PresentPositionHoverDepartureDto : DepartureInstructionDto
{
    public required int HoverAltitudeAglFt { get; init; }
}

/// <summary>The runway's textual obstacle departure procedure (<c>CTO ODP30</c>).</summary>
public sealed class OdpDepartureDto : DepartureInstructionDto
{
    /// <summary>The runway whose obstacle departure is flown.</summary>
    public required string Runway { get; init; }

    /// <summary>The controller's initial heading (degrees magnetic) for a procedure that assigns one; null otherwise.</summary>
    public double? InitialHeadingDeg { get; init; }

    /// <summary>The controller's turn direction, "L" or "R"; null (absent) for none.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Turn { get; init; }
}

/// <summary>The runway's visual climb over airport (<c>CTO VCOA30</c>).</summary>
public sealed class VcoaDepartureDto : DepartureInstructionDto
{
    /// <summary>The runway whose VCOA is flown.</summary>
    public required string Runway { get; init; }

    /// <summary>The controller's turn direction, "L" or "R"; null (absent) for none.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Turn { get; init; }
}

public sealed class PatternExitDepartureDto : DepartureInstructionDto
{
    /// <summary>0=Upwind, 1=Crosswind, 2=Downwind, 3=Base, 4=Final (matches PatternEntryLeg). Only Crosswind/Downwind are produced.</summary>
    public required int ExitLeg { get; init; }

    /// <summary>0=Left, 1=Right (matches PatternDirection).</summary>
    public required int Direction { get; init; }
}

public sealed class ClosedTrafficDepartureDto : DepartureInstructionDto
{
    /// <summary>0=Left, 1=Right (matches PatternDirection).</summary>
    public required int Direction { get; init; }

    /// <summary>Optional cross-runway pattern runway; null = pattern on the takeoff runway.</summary>
    public string? RunwayId { get; init; }

    /// <summary>Optional pattern altitude override (ft MSL).</summary>
    public int? PatternAltitude { get; init; }

    /// <summary>The pattern-altitude token as typed, so a restored clearance renders the canonical text it was issued with.</summary>
    public string? PatternAltitudeText { get; init; }
}

// --- Pattern waypoints ---

public sealed class PatternWaypointsDto
{
    public required double DepartureEndLat { get; init; }
    public required double DepartureEndLon { get; init; }
    public required double CrosswindTurnLat { get; init; }
    public required double CrosswindTurnLon { get; init; }
    public required double DownwindStartLat { get; init; }
    public required double DownwindStartLon { get; init; }
    public required double DownwindAbeamLat { get; init; }
    public required double DownwindAbeamLon { get; init; }
    public required double BaseTurnLat { get; init; }
    public required double BaseTurnLon { get; init; }
    public required double ThresholdLat { get; init; }
    public required double ThresholdLon { get; init; }
    public required double UpwindHeadingDeg { get; init; }
    public required double CrosswindHeadingDeg { get; init; }
    public required double DownwindHeadingDeg { get; init; }
    public required double BaseHeadingDeg { get; init; }
    public required double FinalHeadingDeg { get; init; }

    /// <summary>Pattern altitude MSL (feet). Optional for backward compat
    /// with snapshots predating this field — restore infers 0 on miss.</summary>
    public double? PatternAltitudeFt { get; init; }

    /// <summary>Resolved downwind offset (nm). Optional for backward compat — when null,
    /// FromSnapshot derives it from the abeam offset from the threshold.</summary>
    public double? PatternSizeNm { get; init; }

    /// <summary>Downwind speed of a compressed circuit (kt). Null marks a normal circuit.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public double? CompressedDownwindSpeedKts { get; init; }

    /// <summary>Base speed of a compressed circuit (kt); null on a normal circuit.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public double? CompressedBaseSpeedKts { get; init; }

    /// <summary>Turn rate of a compressed circuit (deg/s); null on a normal circuit.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public double? CompressedTurnRateDegPerSec { get; init; }

    /// <summary>0=Left, 1=Right. Optional for backward compat — when null,
    /// FromSnapshot infers from the abeam position relative to the threshold
    /// along the landing heading.</summary>
    public int? Direction { get; init; }
}

// --- Phase (polymorphic) ---

[JsonDerivedType(typeof(HoldingShortPhaseDto), "HoldingShort")]
[JsonDerivedType(typeof(CrossingRunwayPhaseDto), "CrossingRunway")]
[JsonDerivedType(typeof(ClearRunwayPhaseDto), "ClearRunway")]
[JsonDerivedType(typeof(AirTaxiPhaseDto), "AirTaxi")]
[JsonDerivedType(typeof(HoldingInPositionPhaseDto), "HoldingInPosition")]
[JsonDerivedType(typeof(HoldingAfterPushbackPhaseDto), "HoldingAfterPushback")]
[JsonDerivedType(typeof(HoldingAfterExitPhaseDto), "HoldingAfterExit")]
[JsonDerivedType(typeof(AtParkingPhaseDto), "AtParking")]
[JsonDerivedType(typeof(TaxiingPhaseDto), "Taxiing")]
[JsonDerivedType(typeof(FollowingPhaseDto), "Following")]
[JsonDerivedType(typeof(PushbackPhaseDto), "Pushback")]
[JsonDerivedType(typeof(PushbackToSpotPhaseDto), "PushbackToSpot")]
[JsonDerivedType(typeof(TugReleasePhaseDto), "TugRelease")]
[JsonDerivedType(typeof(RunwayExitPhaseDto), "RunwayExit")]
[JsonDerivedType(typeof(HelicopterLandingPhaseDto), "HelicopterLanding")]
[JsonDerivedType(typeof(HelicopterApproachPhaseDto), "HelicopterApproach")]
[JsonDerivedType(typeof(GoAroundPhaseDto), "GoAround")]
[JsonDerivedType(typeof(HelicopterTakeoffPhaseDto), "HelicopterTakeoff")]
[JsonDerivedType(typeof(LowApproachPhaseDto), "LowApproach")]
[JsonDerivedType(typeof(RunwayHoldingPhaseDto), "RunwayHolding")]
[JsonDerivedType(typeof(MakeTurnPhaseDto), "MakeTurn")]
[JsonDerivedType(typeof(VfrHoldPhaseDto), "VfrHold")]
[JsonDerivedType(typeof(AirspaceBoundaryHoldPhaseDto), "AirspaceBoundaryHold")]
[JsonDerivedType(typeof(MilitaryRoutePhaseDto), "MilitaryRoute")]
[JsonDerivedType(typeof(AerialRefuelingAnchorPhaseDto), "AerialRefuelingAnchor")]
[JsonDerivedType(typeof(STurnPhaseDto), "STurn")]
[JsonDerivedType(typeof(StopAndGoPhaseDto), "StopAndGo")]
[JsonDerivedType(typeof(TouchAndGoPhaseDto), "TouchAndGo")]
[JsonDerivedType(typeof(TakeoffPhaseDto), "Takeoff")]
[JsonDerivedType(typeof(RejectedTakeoffPhaseDto), "RejectedTakeoff")]
[JsonDerivedType(typeof(InitialClimbPhaseDto), "InitialClimb")]
[JsonDerivedType(typeof(LineUpPhaseDto), "LineUp")]
[JsonDerivedType(typeof(LinedUpAndWaitingPhaseDto), "LinedUpAndWaiting")]
[JsonDerivedType(typeof(FinalApproachPhaseDto), "FinalApproach")]
[JsonDerivedType(typeof(LandingPhaseDto), "Landing")]
[JsonDerivedType(typeof(MidfieldCrossingPhaseDto), "MidfieldCrossing")]
[JsonDerivedType(typeof(TeardropReentryPhaseDto), "TeardropReentry")]
[JsonDerivedType(typeof(PatternEntryPhaseDto), "PatternEntry")]
[JsonDerivedType(typeof(BasePhaseDto), "Base")]
[JsonDerivedType(typeof(CrosswindPhaseDto), "Crosswind")]
[JsonDerivedType(typeof(DownwindPhaseDto), "Downwind")]
[JsonDerivedType(typeof(UpwindPhaseDto), "Upwind")]
[JsonDerivedType(typeof(PatternExitPhaseDto), "PatternExit")]
[JsonDerivedType(typeof(VfrFollowPhaseDto), "VfrFollow")]
[JsonDerivedType(typeof(HoldingPatternPhaseDto), "HoldingPattern")]
[JsonDerivedType(typeof(ProcedureTurnPhaseDto), "ProcedureTurn")]
[JsonDerivedType(typeof(ApproachNavigationPhaseDto), "ApproachNavigation")]
[JsonDerivedType(typeof(InterceptCoursePhaseDto), "InterceptCourse")]
[JsonDerivedType(typeof(DepartureProcedurePhaseDto), "DepartureProcedure")]
public abstract class PhaseDto
{
    public required int Status { get; init; }
    public required double ElapsedSeconds { get; init; }
    public List<ClearanceRequirementDto>? Requirements { get; init; }
}

public sealed class ClearanceRequirementDto
{
    public required int Type { get; init; }
    public required bool IsSatisfied { get; init; }
}

// --- Ground phases ---

public sealed class HoldingShortPhaseDto : PhaseDto
{
    public required int HoldShortNodeId { get; init; }
    public required string RunwayId { get; init; }

    /// <summary>
    /// Why the aircraft holds short (destination runway / runway crossing / explicit HSC).
    /// Null on legacy snapshots (schema &lt; 12); restore then falls back to RunwayCrossing,
    /// the value those snapshots were reconstructed with before this field existed.
    /// </summary>
    public HoldShortReason? Reason { get; init; }

    /// <summary>
    /// Set after this phase instance fired its solo-training pilot check-in. Per-phase-instance
    /// — fresh phase instances default to false, so re-entering the phase at a different
    /// hold-short re-fires the announcement. Non-required so older snapshots default to false.
    /// </summary>
    public bool HasAnnouncedReady { get; init; }

    /// <summary>
    /// True while the ready-for-departure call is withheld under a MON's monitoring mark (made once the mark clears). Null
    /// otherwise, and in snapshots written before the field existed.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? ReadyCallWithheld { get; init; }

    /// <summary>
    /// True while the phase, cleared across, holds for the lead of the follow armed behind it to be ahead on their shared route.
    /// Null otherwise, and in snapshots written before the field existed.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? WaitingForLead { get; init; }

    /// <summary>
    /// True once the pilot has said, for the current wait for the follow's lead, that it holds short for the traffic. Null
    /// otherwise, and in snapshots written before the field existed.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? SaidWaitForLead { get; init; }

    /// <summary>
    /// The end the phase's name gives its runway (<c>1R</c>), chosen from the room's active runways as the hold started. Null
    /// when no end of the runway was active (the name carries the combined id), and in snapshots written before the field existed.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? DisplayEnd { get; init; }

    /// <summary>
    /// Where the aircraft came to rest against the bar's point as the hold was taken, which decides the report. Null for a hold
    /// taken at or short of its point, and in snapshots written before the field existed: both restore as held short.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public HoldShortArrival? Arrival { get; init; }
}

public sealed class CrossingRunwayPhaseDto : PhaseDto
{
    public required int ApproachNodeId { get; init; }
    public required int TargetNodeId { get; init; }
    public required bool Initialized { get; init; }
    public required double TimeSinceLastLog { get; init; }

    /// <summary>
    /// Runway being crossed (sourced from the preceding HoldShortPoint.TargetName).
    /// Non-required so older snapshots default to null; the client status text falls
    /// back to AssignedRunway in that case (legacy display behaviour).
    /// </summary>
    public string? CrossingRunwayId { get; init; }

    /// <summary>
    /// Navigator state for the slice between approach and target, including the primitive it was playing and its progress
    /// (<see cref="GroundNavigatorDto.Playback"/>). The first OnTick after restore rebuilds the slice from the restored
    /// source route and sets the slice segment up again on this navigator, which resumes the saved primitive where it
    /// stood. Null for a crossing that had not ticked, and in older snapshots: the restore then builds a fresh navigator.
    /// </summary>
    public GroundNavigatorDto? Navigator { get; init; }

    /// <summary>
    /// The slice segment the crossing was on; the restore's slice rebuild starts on it. Defaults to 0 for legacy
    /// snapshots.
    /// </summary>
    public int CrossingRouteSegmentIndex { get; init; }

    /// <summary>
    /// The aircraft's latitude when the navigator set up the slice segment it is on. The navigator builds that segment's
    /// primitive (an entry-alignment turn, a re-anchored line) from the pose it is set up at, so a restore sets the segment
    /// up again from this pose, not from wherever the aircraft has rolled to since. Null in snapshots written before the
    /// field existed, which rebuild from the live pose.
    /// </summary>
    public double? SegmentSetupLat { get; init; }

    /// <summary>Longitude of the pose the current slice segment was set up at. See <see cref="SegmentSetupLat"/>.</summary>
    public double? SegmentSetupLon { get; init; }

    /// <summary>True heading (degrees) of the pose the current slice segment was set up at. See <see cref="SegmentSetupLat"/>.</summary>
    public double? SegmentSetupHeadingDeg { get; init; }

    /// <summary>
    /// The crossing path the phase was handed (<c>CrossingRunwayPhase.OverOwnPath</c>) instead of slicing the
    /// aircraft's assigned taxi route — the crossing that releases a follow armed at a runway bar. Null for the
    /// ordinary crossing, and in snapshots written before the field existed.
    /// </summary>
    public TaxiRouteDto? OwnPath { get; init; }

    /// <summary>
    /// How long (s) the crossing aircraft had been at rest toward its not-clear call ("holding position, not clear of runway …,
    /// traffic ahead"). Null when it was not at rest, and in snapshots written before the field existed.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public double? NotClearRestSeconds { get; init; }

    /// <summary>True once the crossing's not-clear call was made, so a restore does not make it again. Null before that.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? SaidNotClear { get; init; }

    /// <summary>True when the crossing flies "without delay" (<c>CROSS … EXP</c>). Null otherwise and in older snapshots.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? IsExpedited { get; init; }

    /// <summary>
    /// Whether the crossing's slice build suppressed its tail clearance, so the slice ends at the exit node. The tail decision
    /// reads which holds the route had cleared when the slice was built, so a restore applies the stored decision rather than
    /// deciding again from holds cleared since. Written once the slice is built; null before that and in snapshots written
    /// before the field existed, where the restore decides afresh. See <see cref="TailFullSegmentCount"/> and
    /// <see cref="TailCutFt"/>.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? TailClearanceSuppressed { get; init; }

    /// <summary>How many onward route segments the slice's tail clearance takes whole. Written with <see cref="TailClearanceSuppressed"/>.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? TailFullSegmentCount { get; init; }

    /// <summary>
    /// The length (ft) of the straight cut the tail clearance ends on inside the next onward segment, 0 when it ends on no cut.
    /// Written with <see cref="TailClearanceSuppressed"/>.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public double? TailCutFt { get; init; }

    /// <summary>
    /// For a crossing that ends at rest, the node id of the other runway's hold-short bar that set where its slice ends, planned with
    /// the tail decision and written with it (<see cref="TailClearanceSuppressed"/>); null when no such bar set it, before the slice is
    /// built, and in older snapshots. A restore that applies the stored tail decision applies this bar with it rather than deriving it
    /// again from the route, whose holds may have been cleared since.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? HeldShortBarNodeId { get; init; }

    /// <summary>
    /// True when a HOLD that broke off the follow behind the crossing made it the last move before holding in position
    /// (<c>CrossingRunwayPhase.EndAtRest</c>): it brakes to rest past its slice end before it hands over. Null otherwise and in
    /// older snapshots.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? EndsAtRest { get; init; }
}

/// <summary>
/// Snapshot for <see cref="Yaat.Sim.Phases.Ground.ClearRunwayPhase"/> (issue #172 W5). Carries the runway
/// hold-short node and the approach (runway-side) node, from which the first OnTick after restore rebuilds the
/// clearance route, and the navigator that was driving it.
/// </summary>
public sealed class ClearRunwayPhaseDto : PhaseDto
{
    public required int RunwayNodeId { get; init; }
    public required int ApproachNodeId { get; init; }

    /// <summary>
    /// Navigator state for the clearance segment, including the primitive it was playing and its progress
    /// (<see cref="GroundNavigatorDto.Playback"/>). The first OnTick after restore rebuilds the segment and sets it up on
    /// this navigator, which resumes the saved primitive where it stood. Null for a phase that had not built its route,
    /// and in older snapshots: the restore then builds a fresh navigator. Not written while null.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public GroundNavigatorDto? Navigator { get; init; }
}

public sealed class AirTaxiPhaseDto : PhaseDto
{
    public required double TargetLat { get; init; }
    public required double TargetLon { get; init; }
    public string? DestinationName { get; init; }
    public required double TargetAltitude { get; init; }
    public required bool LiftingOff { get; init; }
    public required bool Descending { get; init; }
    public required double TimeSinceLastLog { get; init; }
}

public sealed class HoldingInPositionPhaseDto : PhaseDto
{
    /// <summary>
    /// The other runway a <c>CLRWY</c>'s cut-back stop holds the nose short of; null (the default) for any other hold, and when the
    /// nose was already past that runway's marking.
    /// </summary>
    public string? HeldShortOfRunway { get; init; }

    /// <summary>
    /// The runway a <c>CLRWY</c> was clearing whose holding position marking the tail is still inside; null (the default) otherwise.
    /// </summary>
    public string? TailInsideRunway { get; init; }

    /// <summary>
    /// True for the hold a <c>HOLD</c> that broke off a <c>FOLLOWG</c> follow ends in, where a <c>RES</c> is refused; null (false,
    /// the default) for any other hold in position.
    /// </summary>
    public bool? EndsBrokenOffFollow { get; init; }
}

public sealed class HoldingAfterPushbackPhaseDto : PhaseDto;

/// <summary>
/// A <c>TugReleasePhase</c>: a cleared tow braking to rest. The speed, the tug headings and the towbar rates it brakes
/// with are the aircraft's own and are saved with it; this carries only which way the tow was moving.
/// </summary>
public sealed class TugReleasePhaseDto : PhaseDto
{
    /// <summary>Push (tail-first) or pull (nose-first): how the cleared move was moving the aircraft.</summary>
    public PushbackLegKind Kind { get; init; }
}

public sealed class HoldingAfterExitPhaseDto : PhaseDto
{
    public string? RunwayId { get; init; }
    public string? ExitTaxiway { get; init; }
    public int? HoldShortNodeId { get; init; }
    public bool StoppedInsideHoldingDistance { get; init; }

    /// <summary>The runway whose line the nose stopped at with the tail still inside <see cref="RunwayId"/>'s; null (the default) when not.</summary>
    public string? HeldShortOfRunway { get; init; }
}

public sealed class AtParkingPhaseDto : PhaseDto;

public sealed class TaxiingPhaseDto : PhaseDto
{
    public required int TargetNodeId { get; init; }
    public required double TargetLat { get; init; }
    public required double TargetLon { get; init; }
    public required bool Initialized { get; init; }
    public required double TimeSinceLastLog { get; init; }
    public required double PrevDistToTarget { get; init; }
    public GroundNavigatorDto? Navigator { get; init; }

    /// <summary>
    /// Node of the uncleared runway hold-short the route starts on whose marking the nose was found past, which the phase is
    /// stopping for at the firm rate until it takes the hold or the bar is cleared. Null whenever no such stop is under way.
    /// </summary>
    public int? PassedStartBarNodeId { get; init; }

    /// <summary>
    /// The speed (kts) a pull-up handed off at speed from a runway exit holds its taxi to until the parallel runway's bar
    /// (<see cref="PullUpCapBarNodeId"/>) is cleared or behind it. Null when there is no such cap, and in snapshots written before
    /// the field existed.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public double? PullUpCapKts { get; init; }

    /// <summary>The parallel runway bar's node <see cref="PullUpCapKts"/> holds until; null with no cap.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? PullUpCapBarNodeId { get; init; }

    /// <summary>
    /// The aircraft waits on the stand its TAXI was given at for a parked aircraft that blocks its first turn; false, and left out,
    /// for every other taxi.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool WaitsOnStand { get; init; }

    /// <summary>The callsign of the aircraft <see cref="WaitsOnStand"/> is for; null, and left out, with no wait.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? StandWaitFor { get; init; }
}

public sealed class GroundNavigatorDto
{
    public int TargetNodeId { get; init; }
    public double TargetLat { get; init; }
    public double TargetLon { get; init; }
    public double SegmentFromLat { get; init; }
    public double SegmentFromLon { get; init; }
    public double PrevDistToTarget { get; init; }
    public double CurrentNodeRequiredSpeed { get; init; }
    public double MaxSpeedKts { get; init; }
    public double? DecelRateKts { get; init; }
    public double? NextSegmentBearing { get; init; }
    public int TicksNearTarget { get; init; }

    /// <summary>
    /// The current fillet segment is being flown as the straight line a node-aimed alignment arc rolled out on, from
    /// <see cref="SegmentFromLat"/>/<see cref="SegmentFromLon"/> to the fillet's to-node, not as its curve.
    /// </summary>
    public bool OnAimedLineOverFillet { get; init; }

    /// <summary>
    /// The from-node of the fillet <see cref="OnAimedLineOverFillet"/> is flown over; null (a snapshot without it) reads
    /// as no aimed line, so the restore plays the fillet as its curve.
    /// </summary>
    public int? AimedLineFilletFromNodeId { get; init; }

    /// <summary>
    /// The primitive the navigator was playing and how far along it it had got, so a restore resumes that primitive where
    /// it stood rather than building a new one from the aircraft's pose. Null when no primitive was active, and in
    /// snapshots written before the field existed: the restore then sets the segment up again from where the aircraft
    /// stands.
    /// </summary>
    public GroundNavigatorPlaybackDto? Playback { get; init; }

    /// <summary>
    /// Whether the establish-straight gate was armed on the current straight, decided once by that straight's set-up from how
    /// it was reached (a pivot, a sharp corner or a start from rest), so a restore resumes the same decision instead of
    /// re-deciding it from the restored speed. False in a snapshot written before the field existed (schema 59).
    /// </summary>
    public bool ReacquireGateArmed { get; init; }
}

/// <summary>
/// The navigator's active primitive with its playback progress, its arc-entry blend and the entry-alignment bookkeeping
/// that decides what follows the primitive (<see cref="GroundNavigatorDto.Playback"/>).
/// </summary>
public sealed class GroundNavigatorPlaybackDto
{
    public required PathPrimitiveDto Primitive { get; init; }

    /// <summary>
    /// The from-node of the route segment the playback was captured on; a resume needs both ends of the segment to match,
    /// this one and the to-node (<see cref="GroundNavigatorDto.TargetNodeId"/>).
    /// </summary>
    public required int FromNodeId { get; init; }

    /// <summary>The primitive is an entry-alignment turn holding the segment's own primitive back until it completes.</summary>
    public required bool HasPendingSegmentPrimitive { get; init; }

    public required double ArcBearingFromCenterDeg { get; init; }
    public required double ArcRemainingSweepDeg { get; init; }
    public required double BezierT { get; init; }
    public required double BezierTraveledFt { get; init; }
    public required double BezierLeadInRemainingFt { get; init; }
    public required double ArcEntryOffsetLatDeg { get; init; }
    public required double ArcEntryOffsetLonDeg { get; init; }
    public required double ArcEntryTravelledFt { get; init; }
    public required double ArcEntryBlendFt { get; init; }

    /// <summary>The primitive has not yet had its first tick, which captures its entry offset.</summary>
    public required bool ArcEntryPending { get; init; }

    public required double CumulativeTurnSinceAdvanceDeg { get; init; }

    /// <summary>
    /// The heading the navigator's previous tick ended on, from which its next tick adds the turn physics made between ticks
    /// to <see cref="CumulativeTurnSinceAdvanceDeg"/>. Set only where physics steers on the ground (the ramp turn model, for
    /// every category but a helicopter); null under the instant turn model, for a helicopter, before the first tick, and in
    /// snapshots written before the field existed. Not written while null, so such a snapshot — every snapshot 0 —
    /// serializes exactly as it did before the field existed (yaat-server pins snapshot 0's hash).
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public double? HeadingAfterLastTickDeg { get; init; }

    /// <summary>The active entry-alignment turn is aimed at a route node rather than at a bearing.</summary>
    public required bool AimedAtRouteNode { get; init; }

    public required int NodeAimSegmentIndex { get; init; }
    public required int AimedPastThroughSegmentIndex { get; init; }
    public required bool EntryArcAimedAtNodeOffRealLeg { get; init; }

    /// <summary>
    /// The reversal arc of a turn about on a taxiway, waiting while <see cref="Primitive"/> — the jog that centres it on the
    /// centreline — plays. Null when no jog is playing, and in snapshots written before the field existed. Not written while
    /// null, so a snapshot with no jog playing — every snapshot 0 — serializes exactly as it did before the field existed
    /// (yaat-server pins snapshot 0's hash).
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public SlowTurnPrimitiveDto? PendingTurnAboutArc { get; init; }

    /// <summary>
    /// True while the navigator is playing the reversal arc of a turn about on a taxiway (<see cref="Primitive"/>), whose
    /// end-of-arc heading nudge is limited on that arc's own tight radius rather than the comfortable main-gear one. Absent
    /// while no reversal plays and in snapshots written before the field existed, so a snapshot with no turn about
    /// serializes exactly as it did before the field existed (yaat-server pins snapshot 0's hash).
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? TurnAboutReversalPlaying { get; init; }

    /// <summary>
    /// True while the jog of a turn about on a taxiway, and then its reversal, plays toward a node where the route then
    /// turns to the side the reversal ends on, so the straight after it holds the taxiway's bearing to abeam that node
    /// rather than steering back onto the centreline first. Absent (null) when unset.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? TurnAboutRollsOutAlongEdge { get; init; }

    /// <summary>
    /// How far (ft) the straight a turn about holds on its roll-out bearing runs inside the coming turn, off the segment's
    /// centreline, kept through the node turn that straight ends in: on the straight it places the arrival point that lays
    /// the node turn tangent to the outgoing centreline, through the node turn it keeps the end-of-arc nudge off. Absent
    /// (null) when unset.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public double? TurnAboutRollOutOffsetFt { get; init; }

    /// <summary>
    /// True while the jog of a turn about on a taxiway, and then its reversal, plays a reversal rolled out on the taxiway
    /// edge's own bearing rather than re-aimed past the bend, so a straight after it that ends in a stop is laid on the
    /// centreline through the stop. Absent (null) when unset.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? TurnAboutReversalOnEdgeBearing { get; init; }

    /// <summary>
    /// True while the straight after a turn about is laid on the centreline through a stop, from abeam where the aircraft
    /// rolled out off it, and steered in its last look-ahead window along the line past the stop rather than at the stop
    /// itself, so the aircraft stops square to the bar. Absent (null) when unset.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? TurnAboutSquareStopLine { get; init; }

    /// <summary>
    /// The brake leg a rolling aircraft flies, heading held straight, down to its pivot speed before the turn about
    /// <see cref="Primitive"/> begins. Absent (null) when no brake leg is under way, so a snapshot without one serializes
    /// exactly as it did before the field existed.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public TurnAboutBrakeDto? TurnAboutBrake { get; init; }

    /// <summary>
    /// The stop a rolling aircraft with no room to turn about on its taxiway brakes to, heading held straight, and holds at.
    /// Absent (null) when the aircraft is not so held.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public TurnAboutHoldDto? TurnAboutHold { get; init; }
}

/// <summary>
/// An aircraft's stop when it has no room to turn about on its taxiway (<see cref="GroundNavigatorPlaybackDto.TurnAboutHold"/>).
/// </summary>
public sealed class TurnAboutHoldDto
{
    /// <summary>Latitude of the point the aircraft comes to rest at.</summary>
    public required double StopLat { get; init; }

    /// <summary>Longitude of that point.</summary>
    public required double StopLon { get; init; }

    /// <summary>The heading (deg true) held straight while stopping.</summary>
    public required double BearingDeg { get; init; }

    /// <summary>The brake rate (kts/s).</summary>
    public required double DecelRateKts { get; init; }

    /// <summary>The taxiway it has no room to turn about on, named in its unable; null when it stands on none.</summary>
    public required string? Taxiway { get; init; }

    /// <summary>
    /// The runway whose hold line its turn about would have carried a part past, as its unable names it; absent (null) when
    /// the stop is not at a runway bar, or its overrun holds short of no runway.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Runway { get; init; }

    /// <summary>Whether it has said its unable, on the stop's first tick.</summary>
    public required bool UnableSaid { get; init; }
}

/// <summary>A rolling aircraft's brake leg before its turn about on a taxiway (<see cref="GroundNavigatorPlaybackDto.TurnAboutBrake"/>).</summary>
public sealed class TurnAboutBrakeDto
{
    /// <summary>Latitude of the point the turn about was solved from, where the aircraft reaches its pivot speed.</summary>
    public required double EndLat { get; init; }

    /// <summary>Longitude of that point.</summary>
    public required double EndLon { get; init; }

    /// <summary>The heading (deg true) held straight while braking.</summary>
    public required double BearingDeg { get; init; }

    /// <summary>The turn about's pivot speed (kts).</summary>
    public required double PivotKts { get; init; }

    /// <summary>The brake rate (kts/s).</summary>
    public required double DecelRateKts { get; init; }
}

/// <summary>A navigator path primitive (<c>PathPrimitive</c>), by shape.</summary>
[JsonDerivedType(typeof(StraightPrimitiveDto), "Straight")]
[JsonDerivedType(typeof(BezierPrimitiveDto), "Bezier")]
[JsonDerivedType(typeof(SlowTurnPrimitiveDto), "SlowTurn")]
public abstract class PathPrimitiveDto
{
    public required double LengthFt { get; init; }
    public required int ToNodeId { get; init; }
}

public sealed class StraightPrimitiveDto : PathPrimitiveDto
{
    public required double FromLat { get; init; }
    public required double FromLon { get; init; }
    public required double ToLat { get; init; }
    public required double ToLon { get; init; }
    public required double BearingDeg { get; init; }
}

public sealed class BezierPrimitiveDto : PathPrimitiveDto
{
    public required double P0Lat { get; init; }
    public required double P0Lon { get; init; }
    public required double P1Lat { get; init; }
    public required double P1Lon { get; init; }
    public required double P2Lat { get; init; }
    public required double P2Lon { get; init; }
    public required double P3Lat { get; init; }
    public required double P3Lon { get; init; }
    public required double EntryTangentBearingDeg { get; init; }
    public required double ExitTangentBearingDeg { get; init; }
}

public sealed class SlowTurnPrimitiveDto : PathPrimitiveDto
{
    public required double CenterLat { get; init; }
    public required double CenterLon { get; init; }
    public required double RadiusFt { get; init; }
    public required double StartBearingFromCenterDeg { get; init; }
    public required double SweepDeg { get; init; }
    public required bool RightTurn { get; init; }
    public required double EntryTangentBearingDeg { get; init; }
    public required double ExitTangentBearingDeg { get; init; }
    public required double MaxSpeedKts { get; init; }
}

public sealed class FollowingPhaseDto : PhaseDto
{
    public required string TargetCallsign { get; init; }
    public required double TimeSinceLastLog { get; init; }

    /// <summary>
    /// Runways the crossing clearance that started this follow cleared (<c>FollowingPhase.CrossingClearedRunways</c>).
    /// Empty for a follow no crossing clearance started, and in snapshots written before the field existed.
    /// </summary>
    public List<string> CrossingClearedRunways { get; init; } = [];

    /// <summary>
    /// The runways of <see cref="CrossingClearedRunways"/> whose pavement the follower has been on and not yet left clear of
    /// (<c>FollowingPhase.BeenOnClearedRunways</c>): each is spent once it is clear of it. Settable for
    /// <see cref="SnapshotSchemaMigrator"/>, which fills it from a pre-V40 <see cref="LegacyHasBeenOnClearedRunway"/>; null
    /// restores none.
    /// </summary>
    public List<string>? BeenOnClearedRunways { get; set; }

    /// <summary>
    /// Pre-V40 <c>HasBeenOnClearedRunway</c>: whether the follower had been on the pavement of any cleared runway, the whole
    /// clearance spent once it was clear of all of them. Read only by <see cref="SnapshotSchemaMigrator"/>, which nulls it, so
    /// a rewritten snapshot drops it.
    /// </summary>
    [JsonPropertyName("HasBeenOnClearedRunway")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? LegacyHasBeenOnClearedRunway { get; set; }

    /// <summary>
    /// The runway hold-short node the follow is stopping at (<c>FollowingPhase</c>'s latched bar). Null with no bar ahead,
    /// and in snapshots written before the field existed.
    /// </summary>
    public int? LatchedBarNodeId { get; init; }

    /// <summary>
    /// The bearing (deg true) from the latched bar back up the taxiway edge leading into it — the axis its hold line is
    /// square to. Null with no latched bar.
    /// </summary>
    public double? LatchedBarApproachDeg { get; init; }

    /// <summary>
    /// The hold-short node of the lead's departure bar (<c>FollowingPhase.LeadDeparture</c>). Null until the follow has seen
    /// one, and in snapshots written before the field existed.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? LeadDepartureBarNodeId { get; init; }

    /// <summary>The runway end the lead departs on from that bar ("30"); null with no <see cref="LeadDepartureBarNodeId"/>.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? LeadDepartureRunwayEnd { get; init; }

    /// <summary>
    /// Whether the follow has seen its lead departing (<c>FollowingPhase.LeadSeenDeparting</c>): a lead deleted after that still
    /// counts as departed. False in snapshots written before the field existed.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool LeadSeenDeparting { get; init; }

    /// <summary>
    /// Whether the follower waits for its lead at each cleared runway bar judged in the phase's current whole second
    /// (<see cref="LeadWaitSecond"/>), by hold-short node id (<c>FollowingPhase</c>'s wait verdicts, held for the rest of that
    /// second). Null with none judged, and in snapshots written before the field existed.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Dictionary<int, bool>? LeadWaitVerdicts { get; init; }

    /// <summary>The whole second of the phase's elapsed time <see cref="LeadWaitVerdicts"/> were judged in; null with none.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? LeadWaitSecond { get; init; }

    /// <summary>
    /// The first end node id (<c>Nodes[0]</c>) of the straight taxi edge the follower was last found on, where
    /// <c>FollowingPhase</c> looks first for the taxiway it is on. Null before the first find, while off every taxiway, and in
    /// snapshots written before the field existed (the restored follow then scans the whole layout once).
    /// </summary>
    public int? TaxiEdgeNodeA { get; init; }

    /// <summary>The other end node id (<c>Nodes[1]</c>) of that taxi edge. See <see cref="TaxiEdgeNodeA"/>.</summary>
    public int? TaxiEdgeNodeB { get; init; }

    /// <summary>
    /// The follow route the follower drives (<c>FollowingPhase.FollowRoute</c>): its route to the merge node, then the lead's
    /// path from there. Null before the follow planned one, and in snapshots written before the field existed; the restored
    /// follow then plans on its next tick.
    /// </summary>
    public TaxiRouteDto? FollowRoute { get; init; }

    /// <summary>
    /// The index of <see cref="FollowRoute"/>'s first segment on the lead's path, the segment out of the merge node
    /// (<c>FollowingPhase.MergeSegmentIndex</c>); the segments before it are the follower's own route to the merge. Zero with no
    /// follow route.
    /// </summary>
    public int MergeSegmentIndex { get; init; }

    /// <summary>
    /// The lead's path edge into the merge node, in the lead's direction of travel — the edge the give-way stop keeps clear of
    /// with the one out of the merge — written as <see cref="FollowRoute"/>'s own segments are, so a restore resolves the edge
    /// the live follow held between two nodes joined by more than one. Null where the lead's path starts at the merge, with no
    /// follow route, and in older snapshots.
    /// </summary>
    public TaxiSegmentDto? LeadEdgeIntoMerge { get; init; }

    /// <summary>
    /// Runways whose pavement the follower occupied during the follow and has not yet exited clear of, whose bars it passes on
    /// the way out (<c>FollowingPhase</c>'s exiting runways). Empty in snapshots written before the field existed.
    /// </summary>
    public List<string> ExitingRunways { get; init; } = [];

    /// <summary>
    /// Whether a <c>HOLD</c> broke off the follow (<c>FollowingPhase.IsBrokenOff</c>): it only brakes to rest. False in snapshots
    /// before V40.
    /// </summary>
    public bool BrokenOff { get; init; }

    /// <summary>
    /// Whether the follower is giving way short of the merge (<c>FollowingPhase.IsGivingWay</c>), stopping short of the lead's
    /// track there until the lead's tail is past the merge and the follow gap is open. False with no follow route.
    /// </summary>
    public bool GivingWay { get; init; }

    /// <summary>
    /// Whether the follow holds in position for good, planning no more (<c>FollowingPhase.IsUnjoinable</c>): no taxi path to
    /// the lead's path, or the follower ahead of the lead. False in snapshots written before the field existed.
    /// </summary>
    public bool Unjoinable { get; init; }

    /// <summary>
    /// Whether the follower is braking to rest along a follow route it lost (<c>FollowingPhase.IsBrakingLostRoute</c>), dropped
    /// once at rest: true while braking, null otherwise. Not written while null, so a snapshot of a follow not braking along a
    /// lost route serializes exactly as it did before the field existed; null in snapshots written before it.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? BrakingLostRoute { get; init; }

    /// <summary>
    /// Whether this follow has said the clearing-route run-out call, holding short of the runway ahead and not clear of the one
    /// behind: true once said, null otherwise. Not written while null, so a snapshot of a follow that has said nothing
    /// serializes exactly as it did before the field existed; null in snapshots written before it.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? SaidHeldShortNotClear { get; init; }

    /// <summary>
    /// Whether this follow has said that it lost the traffic and is holding in position, asking for taxi instructions: true once
    /// said, null otherwise. Not written while null, so a snapshot of a follow that has said nothing serializes exactly as it did
    /// before the field existed; null in snapshots written before it.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? SaidLostTraffic { get; init; }

    /// <summary>
    /// Whether this follow has said that it cannot follow — no taxi route onto its traffic's path, a re-plan after the lead's
    /// re-route that finds it ahead of the lead, or a hold standing on the lead's route ahead of it: true once said, null
    /// otherwise. Not written while null, so a snapshot of a follow that has said nothing serializes exactly as it did
    /// before the field existed; null in snapshots written before it.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? SaidUnableNoRoute { get; init; }

    /// <summary>
    /// The clearing route the follower drives off a runway it has no follow route on (<c>FollowingPhase.ClearingRoute</c>): to
    /// the nearest hold-short bar ahead and on past it. Null when not clearing, and in older snapshots.
    /// </summary>
    public TaxiRouteDto? ClearingRoute { get; init; }

    /// <summary>The hold-short bar node the clearing route clears; null when not clearing.</summary>
    public int? ClearingBarNodeId { get; init; }

    /// <summary>
    /// The runways a clearing route has been tried for since the follow last installed a follow route
    /// (<c>FollowingPhase.ClearingAttemptedRunways</c>). Written only when one has; null in older snapshots.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<string>? ClearingAttemptedRunways { get; init; }

    /// <summary>
    /// The controller's taxiway and spot hold shorts the follow keeps (<c>FollowingPhase.ControllerHoldShorts</c>), as canonical
    /// hold-short target text. Written only when it has one; null in older snapshots, which restores none.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<string>? ControllerHoldShorts { get; init; }

    /// <summary>
    /// The follow navigator's state, including the primitive it was playing and its progress (<see cref="GroundNavigatorDto.Playback"/>),
    /// resumed at the restored follow's first segment set-up. Null with neither a follow route nor a clearing route.
    /// </summary>
    public GroundNavigatorDto? Navigator { get; init; }
}

/// <summary>
/// A <c>PushbackPhase</c>: the <see cref="TugMove"/> it flies, where the planner said it ends, its stand push-off
/// amendment, and its progress. A snapshot written before tug moves existed carries none of the move fields
/// (<see cref="Shape"/> is null) and only the <c>Legacy*</c> ones, which <c>PushbackPhase.FromSnapshot</c> turns into
/// an equivalent move.
/// </summary>
public sealed class PushbackPhaseDto : PhaseDto
{
    /// <summary>
    /// Which end the tug leads with over the move. Defaults to <see cref="PushbackLegKind.Push"/>, which is
    /// what a snapshot written before tug moves existed meant — an ordinary tail-first reverse.
    /// </summary>
    public PushbackLegKind Kind { get; init; }

    /// <summary>The move's shape; null on a snapshot written before tug moves existed.</summary>
    public TugMoveShape? Shape { get; init; }

    public double StraightDistanceFt { get; init; }
    public double PointLatitude { get; init; }
    public double PointLongitude { get; init; }
    public double LineTravelTrueDeg { get; init; }
    public double? StopAtLatitude { get; init; }
    public double? StopAtLongitude { get; init; }
    public double FacingTrueDeg { get; init; }
    public bool Tight { get; init; }
    public bool Creep { get; init; }
    public bool DwellBefore { get; init; }
    public bool StartsAtStand { get; init; }

    /// <summary>
    /// The tug goes straight on into another move when this one completes, so the move neither crawls its last 10 ft
    /// nor stops dead. Absent on a snapshot written before move boundaries were flown through, which restores false —
    /// the behaviour those snapshots were recorded with.
    /// </summary>
    public bool ContinuesIntoNextMove { get; init; }

    /// <summary>
    /// The move is flown through from the stand push-off with no reversal between, so it keeps the push's ramp priority
    /// in the conflict detector. Absent on a snapshot written before the priority was narrowed to leg 1, which restores
    /// false — only the push-off itself then keeps its priority, through <see cref="StartsAtStand"/>.
    /// </summary>
    public bool ContinuesStandPushOff { get; init; }

    /// <summary>
    /// The move is the tow's last, whose completion records <see cref="EndTaxiway"/> as the aircraft's taxiway. Absent
    /// on a snapshot written before the field existed, which restores false and leaves the taxiway as it was.
    /// </summary>
    public bool IsLastMove { get; init; }

    /// <summary>The taxiway the tow's final goal names, or null; read only on the last move.</summary>
    public string? EndTaxiway { get; init; }

    /// <summary>
    /// The kind of tow that keeps its plan against a mid-push facing change (<c>PushbackPhase.KeptPlan</c>), None when
    /// its plan may be amended. Settable for <see cref="SnapshotSchemaMigrator"/>, which fills it from a pre-V57
    /// <see cref="LegacyKeepsItsPlan"/>.
    /// </summary>
    public PushPlanKind KeptPlan { get; set; }

    /// <summary>
    /// Pre-V57 <c>KeepsItsPlan</c>: the tow had a forced leg kind, a marked-point goal or a push past a point. Read only by
    /// <see cref="SnapshotSchemaMigrator"/>, which nulls it, so a rewritten snapshot drops it.
    /// </summary>
    [JsonPropertyName("KeepsItsPlan")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? LegacyKeepsItsPlan { get; set; }
    public double PlannedEndLatitude { get; init; }
    public double PlannedEndLongitude { get; init; }

    // The stand push-off's mid-push facing amendment (TugAmendment); all null on every other move.
    public TugGoalKind? AmendmentGoalKind { get; init; }
    public int? AmendmentNodeId { get; init; }
    public string? AmendmentTaxiway { get; init; }
    public double? AmendmentStandLatitude { get; init; }
    public double? AmendmentStandLongitude { get; init; }
    public double? AmendmentStandNoseTrueDeg { get; init; }

    // The move's TugMoveProgress.
    public double ProgressStartLatitude { get; init; }
    public double ProgressStartLongitude { get; init; }
    public double ProgressStartTravelTrueDeg { get; init; }
    public double ProgressDistanceFt { get; init; }
    public bool ProgressCaptured { get; init; }
    public double ProgressMaxTravelDeviationDeg { get; init; }

    /// <summary>
    /// The direction of travel the move's path has reached, degrees true (<c>TugMoveProgress.TravelTrueDeg</c>): a pull's
    /// nose is on the chord of the step it is flying, so its tangent is kept here. Optional — null before the move begins,
    /// and a snapshot written before V64 restores it null, so the move reads its travel off the aircraft's nose until its
    /// next tick records it, as it did before.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public double? ProgressTravelTrueDeg { get; init; }

    /// <summary>
    /// The grid hand-off from the move before, which ran on into this one at speed (<c>PushbackPhase.HandOnTheGrid</c>), until
    /// this move starts. Optional — null otherwise, and a snapshot written before V64 restores it null.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public TugHandOffDto? HandOff { get; init; }

    /// <summary>
    /// The grid step the move is flying through (<c>TugMoveProgress.Step</c>). Optional — null before the move begins one,
    /// and a snapshot written before V64 restores it null, so the move begins a grid step from the live pose on its next
    /// tick.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public TugGridStepDto? ProgressGridStep { get; init; }

    public double LastLatitude { get; init; }
    public double LastLongitude { get; init; }
    public double DwellElapsedSeconds { get; init; }
    public required double TimeSinceLastLog { get; init; }

    /// <summary>
    /// A move restored from a pre-tug-move snapshot that has not ticked yet: its first tick restarts it from the live
    /// pose (and, for a straight or turn, re-simulates its planned end).
    /// </summary>
    public bool ProgressPending { get; init; }

    /// <summary>
    /// A pending simple push's recorded start: its first tick owes the simple pushback distance less how far the
    /// aircraft already is from here.
    /// </summary>
    public double? PendingPushedFromLatitude { get; init; }
    public double? PendingPushedFromLongitude { get; init; }

    /// <summary>
    /// On a stand push-off that has not moved yet: the stand the aircraft is recorded at once it moves
    /// (<see cref="PushbackPhase.ParkingSpotOnFirstMove"/>). Optional — absent when there is none, and a snapshot written
    /// before the member existed restores the change as already made.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public ParkingSpotChangeDto? ParkingSpotOnFirstMove { get; init; }

    /// <summary>
    /// Where <c>PushbackPhase.RemainingPath</c> last simulated this move alone (an empty continuation), which it reuses until the
    /// aircraft has moved 2 ft from there; a restore simulates from it again so its first path matches a fresh run's. Null when no
    /// simulation is kept, and on a snapshot written before schema 62, which simulates from the live pose on first use.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public RemainingPathAnchorDto? MovePathAnchor { get; init; }

    /// <summary>
    /// As <see cref="MovePathAnchor"/>, for the simulation of this move run on into the moves queued behind it.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public RemainingPathAnchorDto? RunPathAnchor { get; init; }

    // The pre-tug-move fields, under their original JSON names. Read only by PushbackPhase.FromSnapshot to restore
    // a snapshot written before tug moves; never written.

    /// <summary>Pre-tug-move: the final nose heading, degrees true. Read only to restore an old snapshot; never written.</summary>
    [JsonPropertyName("TargetHeading")]
    public int? LegacyTargetHeading { get; init; }

    /// <summary>Pre-tug-move: the reverse target. Read only to restore an old snapshot; never written.</summary>
    [JsonPropertyName("TargetLatitude")]
    public double? LegacyTargetLatitude { get; init; }

    /// <summary>Pre-tug-move: the reverse target. Read only to restore an old snapshot; never written.</summary>
    [JsonPropertyName("TargetLongitude")]
    public double? LegacyTargetLongitude { get; init; }

    /// <summary>Pre-tug-move: a spot push's rest point. Read only to restore an old snapshot; never written.</summary>
    [JsonPropertyName("PullForwardLatitude")]
    public double? LegacyPullForwardLatitude { get; init; }

    /// <summary>Pre-tug-move: a spot push's rest point. Read only to restore an old snapshot; never written.</summary>
    [JsonPropertyName("PullForwardLongitude")]
    public double? LegacyPullForwardLongitude { get; init; }

    /// <summary>Pre-tug-move: the spot push was on its pull forward. Read only to restore an old snapshot; never written.</summary>
    [JsonPropertyName("PullingForward")]
    public bool? LegacyPullingForward { get; init; }

    /// <summary>Pre-tug-move: where the push (or its current leg) began. Read only to restore an old snapshot; never written.</summary>
    [JsonPropertyName("StartLat")]
    public double? LegacyStartLat { get; init; }

    /// <summary>Pre-tug-move: where the push (or its current leg) began. Read only to restore an old snapshot; never written.</summary>
    [JsonPropertyName("StartLon")]
    public double? LegacyStartLon { get; init; }

    /// <summary>Pre-tug-move: the distance to the target at the start. Read only to restore an old snapshot; never written.</summary>
    [JsonPropertyName("TotalDistToTarget")]
    public double? LegacyTotalDistToTarget { get; init; }

    /// <summary>Pre-tug-move: the push had reached its target. Read only to restore an old snapshot; never written.</summary>
    [JsonPropertyName("ReachedTarget")]
    public bool? LegacyReachedTarget { get; init; }

    /// <summary>Pre-tug-move: the nose had finished its in-place alignment. Read only to restore an old snapshot; never written.</summary>
    [JsonPropertyName("IsAligned")]
    public bool? LegacyIsAligned { get; init; }
}

/// <summary>
/// The pre-#233 spot pushback: a multi-segment reverse along a taxi route, pivoting in place at the corners. Retained
/// as data only, so that snapshots written before the tug-move rework still deserialize — the phase that flew it is
/// gone, and <see cref="Yaat.Sim.Phases.PhaseList"/> converts this DTO to a <see cref="PushbackPhaseDto"/> on restore.
/// Never written by this build, and never flown.
/// </summary>
public sealed class PushbackToSpotPhaseDto : PhaseDto
{
    public required TaxiRouteDto Route { get; init; }
    public int? TargetHeading { get; init; }
    public required int TargetNodeId { get; init; }
    public required double TargetLat { get; init; }
    public required double TargetLon { get; init; }
    public required bool Initialized { get; init; }
    public required bool ReachedFinalNode { get; init; }
    public required bool Pivoting { get; init; }
    public required double PivotTargetHeadingDeg { get; init; }
    public required double TimeSinceLastLog { get; init; }
}

public sealed class RunwayExitPhaseDto : PhaseDto
{
    public int? ExitNodeId { get; init; }
    public required bool ReachedExitNode { get; init; }
    public string? ExitTaxiway { get; init; }
    public string? RunwayId { get; init; }
    public int? LastResolvedPreference { get; init; }
    public string? LastResolvedPreferenceTaxiway { get; init; }

    // The side the arrival was expected to exit on (toward its parking, else the runway's default), the tiebreak for a bare
    // EXIT <twy>. Not `required`: absent on older snapshots, which restored no side; null keeps that reading.
    public int? InferredSideValue { get; init; }

    public List<int>? ExitWaypointNodeIds { get; init; }
    public int ExitWaypointIndex { get; init; }
    public required double ExitSpeed { get; init; }
    public required double TimeSinceLastLog { get; init; }
    public required double RunwayHeadingDeg { get; init; }
    public required int ExitStateValue { get; init; }

    // Latched once the aircraft is committed AND has begun the turn-off, which is what closes the window
    // for a late EL/ER/EXIT. Not `required`: absent on older snapshots, where false is the safe reading
    // (the restore path rebuilds the exit route from segment 0 anyway).
    public bool TurnStarted { get; init; }

    // The braking rate the committed exit was chosen with, which the turn-off flies at. Not `required`: absent on older
    // snapshots, where null (the category taxi rate) is what those builds braked the turn-off at.
    public double? TurnOffDecelRate { get; init; }

    // A backtrack exit committed whose route is not yet built: the heading flips to the reciprocal when it is.
    public bool BacktrackPending { get; init; }

    // The backtrack route is built and the rollout datum has flipped to the reciprocal (V67). Not `required` and written
    // only when set (null otherwise): an older snapshot's absent value restores false.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? BacktrackStarted { get; init; }

    // A backtrack exit is committed behind the stop (RunwayExitPhase.IsBacktracking): the aircraft uses the runway as surface,
    // not as a crossing. Not `required`: absent on older snapshots, which restore false; and not written while false, so a
    // snapshot of an aircraft that is not backtracking serializes exactly as it did before the field existed.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool Backtracking { get; init; }

    // The crossing runway of a LAHSO clearance voided by the predicted-overrun call (V49): the rollout must not come to rest between
    // its pavement edges. Not `required`: absent on older snapshots, where null (no voided clearance) is what those builds knew.
    public string? VoidedLahsoCrossingRunwayId { get; init; }

    // The aircraft's tail has passed the landing runway's holding position marking and the vacate side effects have run (V50).
    // Not `required`: absent on older snapshots, where false lets the restored exit run them once more, at the latch or the stop.
    public bool Vacated { get; init; }

    // The speed (kts) the exit route's end leads on to a pull-up to the parallel runway's hold-short at, planned when the route was
    // built (V50). Not `required`: absent on older snapshots, where null (the exit's end is a stop) is what those builds flew.
    public double? PullUpReachKts { get; init; }

    /// <summary>
    /// Through V45 the "unable to exit" latch lived here (the pilot had already reported it was stopped with no exit ahead). Read only
    /// so <see cref="SnapshotSchemaMigrator"/> can move a true one onto <see cref="PhaseListDto.ReportedNoExitAhead"/>, then nulled, so
    /// a rewritten snapshot drops it.
    /// </summary>
    [JsonPropertyName("ReportedNoExitAhead")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? LegacyReportedNoExitAhead { get; set; }

    /// <summary>
    /// The exit route's stop leaves the tail inside the landing runway's holding position marking; null (an older snapshot, or no
    /// route built yet) leaves it false until the first tick's route rebuild.
    /// </summary>
    public bool? StopTailInsideLine { get; init; }

    /// <summary>The other runway's hold-short node the exit route's stop holds the nose short of; null when none.</summary>
    public int? StopHeldShortOfBarNodeId { get; init; }

    public GroundNavigatorDto? Navigator { get; init; }
}

// --- Tower phases ---

public sealed class HelicopterLandingPhaseDto : PhaseDto
{
    public required double FieldElevation { get; init; }
    public required bool TouchedDown { get; init; }
}

public sealed class HelicopterApproachPhaseDto : PhaseDto
{
    public required double TargetLat { get; init; }
    public required double TargetLon { get; init; }
    public string? DestinationName { get; init; }
    public required double FieldElevation { get; init; }
    public required double HoldAltitude { get; init; }
    public required double TimeSinceLastLog { get; init; }
}

public sealed class GoAroundPhaseDto : PhaseDto
{
    public double? AssignedMagneticHeadingDeg { get; init; }
    public int? TargetAltitude { get; init; }
    public required bool ReenterPattern { get; init; }
    public required double FieldElevation { get; init; }
    public required double RunwayTrueHeadingDeg { get; init; }
    public required bool HeadingAssigned { get; init; }

    // True when the pre-go-around terminating phase was a full-stop landing.
    // Drives the next auto-cycled circuit's terminator: false → TouchAndGoPhase, true → LandingPhase.
    // Default false on absent field keeps replays of older snapshots on the pre-fix code path.
    public bool NextLandingFullStop { get; init; }

    /// <summary>The pending pursuit a climb armed for a lead with no runway
    /// (<see cref="Phases.Tower.GoAroundPhase.PursuesRunwaylessLeadAfterClimb"/>); written only when armed, and absent reads as
    /// false, so a snapshot taken before it existed needs no migration.</summary>
    public bool? PursuesRunwaylessLeadAfterClimb { get; init; }

    /// <summary>The altitude the climb targets past the missed approach's turn altitude
    /// (<see cref="Phases.Tower.GoAroundPhase.ClimbBeyondTriggerFt"/>); written only when set, and absent reads as none.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? ClimbBeyondTriggerFt { get; init; }

    /// <summary>The go-around hands over to the missed navigation at the missed approach point
    /// (<see cref="Phases.Tower.GoAroundPhase.HandsOverAtMissedApproachPoint"/>); written only when true, and absent reads as
    /// false.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? HandsOverAtMissedApproachPoint { get; init; }

    /// <summary>The missed approach point the go-around waits to pass, a named MAP fix or the runway threshold (latitude);
    /// written only when set.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public double? MapFixLat { get; init; }

    /// <summary>The missed approach point the go-around waits to pass, a named MAP fix or the runway threshold (longitude);
    /// written only when set.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public double? MapFixLon { get; init; }

    /// <summary>The final approach course (true) the missed approach point is passed along; written only when set.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public double? MapInboundCourseDeg { get; init; }

    /// <summary>The missed approach's first-leg course (true) the go-around flies to its turn; written only when set.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public double? LegTrueCourseDeg { get; init; }

    /// <summary>The first-leg course is a course (a CA or FA leg), flown as a track corrected for the wind; written only when true,
    /// and absent reads as a heading flown as it is, as a snapshot taken before it existed flew it.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? LegIsCourse { get; init; }

    /// <summary>The side the go-around turns to its assigned heading (<see cref="Phases.Tower.GoAroundPhase.AssignedTurn"/>); written
    /// only when one was said, and absent turns the shorter way.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? AssignedTurn { get; init; }

    /// <summary>The transmission the path flown was given in (<see cref="Phases.Tower.GoAroundPhase.HeadingGivenIn"/>);
    /// written only when set, and absent reads as a published or default path.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? HeadingGivenIn { get; init; }

    /// <summary>The go-around flies an on-the-go heading or altitude (<see cref="Phases.Tower.GoAroundPhase.FliesOnTheGo"/>);
    /// written only when true, and absent reads as false.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? FliesOnTheGo { get; init; }

    /// <summary>The transmission the altitude flown was given in (<see cref="Phases.Tower.GoAroundPhase.AltitudeGivenIn"/>);
    /// written only when set, and absent reads as a published or default altitude.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? AltitudeGivenIn { get; init; }

    /// <summary>The runway gone around from; null with none, and in a snapshot taken before it existed, which then writes no
    /// last runway use for the go-around.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public RunwayInfoDto? Runway { get; init; }

    /// <summary>The go-around has written its last runway use; written only when true, and absent reads as false.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? RunwayUseWritten { get; init; }

    /// <summary>Scenario seconds of the go-around's latest tick; null before the first.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public double? TickedAtSeconds { get; init; }
}

public sealed class HelicopterTakeoffPhaseDto : PhaseDto
{
    public required double FieldElevation { get; init; }
    public required double RunwayHeadingDeg { get; init; }
    public DepartureInstructionDto? Departure { get; init; }
    public double? CompletionAgl { get; init; }
}

public sealed class LowApproachPhaseDto : PhaseDto
{
    public required double FieldElevation { get; init; }
    public required double RunwayHeadingDeg { get; init; }
    public required bool ClimbingOut { get; init; }

    /// <summary>Scenario seconds of the low approach's latest tick; absent reads as not yet ticked.</summary>
    public double? TickedAtSeconds { get; init; }

    /// <summary>The low approach has crossed the landing threshold and counted its runway operation; written only when true,
    /// and absent reads as not yet crossed.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool ThresholdCrossed { get; init; }

    /// <summary>The runway the low approach started over, whose landing threshold it counts at; written only when there is
    /// one, and absent reads as none.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public RunwayInfoDto? Runway { get; init; }

    /// <summary>The restricted low approach's at-or-above altitude, feet MSL (<c>LA 6</c>, 7110.65 3-10-10). Absent on
    /// unrestricted low approaches and older snapshots (no restriction).</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? AtOrAboveFt { get; init; }

    /// <summary>Low approach is the lead-in to a landing on a diverging runway (#292); turn onto that
    /// runway's final at the gate below instead of the straight climb-out. Absent on pre-#292 snapshots
    /// (defaults false).</summary>
    public bool RetargetToDifferentRunway { get; init; }

    /// <summary>Gate point on the diverging runway's final (last feasible turn point) — see
    /// <see cref="RetargetToDifferentRunway"/>. Zero on pre-#292 snapshots.</summary>
    public double RetargetGateLat { get; init; }
    public double RetargetGateLon { get; init; }
    public double RetargetRunwayHeadingBDeg { get; init; }
    public double RetargetGateNm { get; init; }
}

public sealed class RunwayHoldingPhaseDto : PhaseDto
{
    public required string CrossingRunwayId { get; init; }
}

public sealed class MakeTurnPhaseDto : PhaseDto
{
    public required int Direction { get; init; }
    public required double TargetDegrees { get; init; }
    public required double StartHeadingDeg { get; init; }
    public required double CumulativeTurn { get; init; }
    public required double LastHeadingDeg { get; init; }
    public required bool Exiting { get; init; }
    public double? PriorTargetSpeed { get; init; }
    public bool PriorHasExplicitSpeed { get; init; }
    public bool SpeedReduced { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool SpeedTakenOver { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public double? PriorAssignedSpeed { get; init; }
}

public sealed class VfrHoldPhaseDto : PhaseDto
{
    public string? FixName { get; init; }
    public double? FixLat { get; init; }
    public double? FixLon { get; init; }
    public int? OrbitDirection { get; init; }
    public required bool AtFix { get; init; }
    public required double CumulativeTurn { get; init; }
    public required double LastHeadingDeg { get; init; }
    public double? PriorTargetSpeed { get; init; }
    public bool PriorHasExplicitSpeed { get; init; }
    public bool SpeedReduced { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool SpeedTakenOver { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public double? PriorAssignedSpeed { get; init; }
}

public sealed class AirspaceBoundaryHoldPhaseDto : PhaseDto
{
    public required int AirspaceClass { get; init; }
    public required string Ident { get; init; }
    public required string NameText { get; init; }
    public required double ReferenceLat { get; init; }
    public required double ReferenceLon { get; init; }
    public required int OrbitDirection { get; init; }
    public int? VolumeLowerFtMsl { get; init; }
    public int? VolumeUpperFtMsl { get; init; }
    public int Mode { get; init; }
    public string? VolumeId { get; init; }
    public int? LevelOffCeilingFtMsl { get; init; }
    public List<NavigationTargetDto>? OriginalRoute { get; init; }
    public double? OriginalTargetHeadingDeg { get; init; }
    public int? OriginalTurnDirection { get; init; }
    public double? OriginalTargetSpeed { get; init; }
    public double? OriginalTargetAltitude { get; init; }
    public double? OriginalAltitudeCeiling { get; init; }
    public required double CumulativeTurn { get; init; }
    public required double LastHeadingDeg { get; init; }
    public required bool Started { get; init; }

    /// <summary>
    /// Whether the hold held through a controller vector or direct into its Class B, so it flies that vector when it ends.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool HeldThroughVector { get; init; }

    /// <summary>Whether a hold in front of a held phase stashed a direct it held through, to put back when it ends.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool StashedDirect { get; init; }

    /// <summary>
    /// The assigned magnetic heading, degrees, standing when the hold first started, which a hold in front of a held phase
    /// never reads as a new vector; null when none stood. Written only when set, so a hold with none serializes as before.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public double? HeadingStandingAtStartDeg { get; init; }

    /// <summary>
    /// The vertical rate, ft/min, standing when a hold in front of a held phase first started, put back with
    /// <see cref="OriginalTargetAltitude"/> when it ends; null when none stood or for any other hold. Written only when set.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public double? OriginalDesiredVerticalRate { get; init; }

    /// <summary>
    /// The aircraft's controller altitude command count when a hold in front of a held phase first started; null for any
    /// other hold. Written only when set.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? AltitudeCommandCountAtStart { get; init; }
}

public sealed class MilitaryRoutePhaseDto : PhaseDto
{
    public required string Designator { get; init; }
    public required int Kind { get; init; }

    /// <summary>Published direction of an aerial refueling track, or null/empty for a training route.</summary>
    public string? Direction { get; init; }

    public string? EntryPointId { get; init; }
    public string? ExitPointId { get; init; }
    public bool Marsa { get; init; }
    public bool TerrainFollowing { get; init; }
    public List<string>? PointNames { get; init; }
    public bool Started { get; init; }
}

public sealed class AerialRefuelingAnchorPhaseDto : PhaseDto
{
    public required string Designator { get; init; }
    public string? Direction { get; init; }

    /// <summary>Flown once to reach the anchor point.</summary>
    public List<string>? EntryNames { get; init; }

    /// <summary>The orbit corners, flown on repeat.</summary>
    public List<string>? PatternNames { get; init; }

    public bool Started { get; init; }
    public int Laps { get; init; }
}

public sealed class STurnPhaseDto : PhaseDto
{
    public required int InitialDirection { get; init; }
    public required int Count { get; init; }
    public required double FinalHeadingDeg { get; init; }
    public required int TurnsCompleted { get; init; }
    public required bool TurningToFinal { get; init; }
    public double? PriorTargetSpeed { get; init; }
    public bool PriorHasExplicitSpeed { get; init; }
    public bool SpeedReduced { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool SpeedTakenOver { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public double? PriorAssignedSpeed { get; init; }

    /// <summary>The S-turns keep the approach speed (given before the FAF). Optional and written only when true, so
    /// recordings made before the field deserialize cleanly and read false.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool KeepApproachSpeed { get; init; }
}

public sealed class StopAndGoPhaseDto : PhaseDto
{
    public required double FieldElevation { get; init; }
    public required double RunwayHeadingDeg { get; init; }
    public required double ThresholdLat { get; init; }
    public required double ThresholdLon { get; init; }
    public required double PauseDuration { get; init; }
    public required double PauseElapsed { get; init; }
    public required bool Stopped { get; init; }
    public required bool Reaccelerating { get; init; }
    public required bool Airborne { get; init; }
    public required bool GoTriggered { get; init; }
    public double RollElapsedSeconds { get; init; }
}

public sealed class TouchAndGoPhaseDto : PhaseDto
{
    public required double FieldElevation { get; init; }
    public required double RunwayHeadingDeg { get; init; }
    public required double ThresholdLat { get; init; }
    public required double ThresholdLon { get; init; }
    public required double RolloutDuration { get; init; }
    public required double RolloutElapsed { get; init; }
    public required bool Reaccelerating { get; init; }
    public required bool Airborne { get; init; }
    public double RollElapsedSeconds { get; init; }
}

public sealed class TakeoffPhaseDto : PhaseDto
{
    public required bool Airborne { get; init; }
    public required double FieldElevation { get; init; }
    public required double RunwayHeadingDeg { get; init; }
    public required double ThresholdLat { get; init; }
    public required double ThresholdLon { get; init; }
    public DepartureInstructionDto? Departure { get; init; }
    public double RollElapsedSeconds { get; init; }

    /// <summary>The brakes-held run-up a static-start type has still to hold before it releases the brakes
    /// (<see cref="Phases.Tower.TakeoffPhase.RunUpRemainingSeconds"/>); written only while one is pending, and absent reads as no
    /// run-up pending, so a snapshot taken before it existed needs no migration.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public double? RunUpRemainingSeconds { get; init; }

    /// <summary>The pending pursuit a climb armed for a lead with no runway
    /// (<see cref="Phases.Tower.TakeoffPhase.PursuesRunwaylessLeadAfterClimb"/>); written only when armed, and absent reads as
    /// false, so a snapshot taken before it existed needs no migration.</summary>
    public bool? PursuesRunwaylessLeadAfterClimb { get; init; }
}

public sealed class RejectedTakeoffPhaseDto : PhaseDto
{
    public required double ReactionRemainingSeconds { get; init; }
    public required double RunwayHeadingDeg { get; init; }
    public required double ThresholdLat { get; init; }
    public required double ThresholdLon { get; init; }
    public required double PavementLengthFt { get; init; }
    public required bool OverrunReported { get; init; }
    public required bool AutoTriggered { get; init; }
    public string? CannotStopShortOf { get; init; }
    public double RollElapsedSeconds { get; init; }
}

public sealed class InitialClimbPhaseDto : PhaseDto
{
    public DepartureInstructionDto? Departure { get; init; }
    public int? AssignedAltitude { get; init; }
    public List<NavigationTargetDto>? DepartureRoute { get; init; }
    public required bool IsVfr { get; init; }
    public required int CruiseAltitude { get; init; }
    public string? DepartureSidId { get; init; }
    public double? SidDepartureHeadingMagnetic { get; init; }
    public required double FieldElevation { get; init; }
    public required double TargetAltitude { get; init; }
    public double? DepartureHeadingDeg { get; init; }
    public double? PhaseCompletionAltitude { get; init; }
    public required double SelfClearAltitude { get; init; }
    public required double RunwayDerLat { get; init; }
    public required double RunwayDerLon { get; init; }
    public required double RunwayHeadingDeg { get; init; }
    public required double VfrTurnAltitude { get; init; }
    public required bool VfrTurnApplied { get; init; }
    public required bool RvSidActive { get; init; }
    public required double RvSidHandoffElapsed { get; init; }
    public bool RvSidDeferHeadingUntilMinAlt { get; init; }
    public bool RvSidHoldRunwayHeading { get; init; }
    public List<ProcedureLegDto>? DepartureProcedureLegs { get; init; }
    public bool ProceduralDeparture { get; init; }

    /// <summary>The obstacle departure speed limit held from liftoff, knots; written only while one is held.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public double? OdpSpeedLimitKts { get; init; }

    /// <summary>The speed ceiling found when the limit was first held, put back when it ends; written only when set.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public double? OdpPriorSpeedCeilingKts { get; init; }

    /// <summary>The speed ceiling the limit's hold wrote, while that ceiling is its own; written only while it is.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public double? OdpOwnedSpeedCeilingKts { get; init; }

    /// <summary>A lateral instruction took the aircraft off the obstacle departure before it started; written only when true.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? OdpSpeedLimitCancelled { get; init; }

    /// <summary>
    /// The departure turn gate altitude (MSL) the phase computed at its start for every departure with a runway: field + 400 ft
    /// IFR, field + pattern altitude - 300 ft VFR. Null with no runway, and in a snapshot taken before the field existed: the
    /// restore then reads a still-armed deferred turn's <see cref="VfrTurnAltitude"/> and otherwise has no gate, so a
    /// direct queued behind the takeoff fires at the phase's end.
    /// </summary>
    public double? TurnGateAltitude { get; init; }
}

public sealed class LineUpPhaseDto : PhaseDto
{
    /// <summary>
    /// Departure runway heading captured when the phase started. Restored by
    /// <see cref="LineUpPhase.FromSnapshot"/> so it round-trips: a restore that is snapshotted again before its
    /// rebuild has run still writes the real heading here rather than 0.
    /// </summary>
    public required double RunwayHeadingDeg { get; init; }

    /// <summary>
    /// Rolling takeoff mode at snapshot time. Non-required and defaults to
    /// false so pre-rolling snapshots round-trip without alteration. Restored by
    /// <see cref="LineUpPhase.FromSnapshot"/>: the snapshot's value outranks the phase list, which cannot
    /// show a mid-phase CTO upgrade or a CTOC revert.
    /// </summary>
    public bool RollingMode { get; init; }

    /// <summary>
    /// CTOC hold-position state at snapshot time. Non-required, defaults false so
    /// pre-feature snapshots round-trip unchanged. Restored by
    /// <see cref="LineUpPhase.FromSnapshot"/> so a held aircraft stays held on replay.
    /// </summary>
    public bool HoldPosition { get; init; }

    /// <summary>
    /// The state machine's position (<see cref="LineUpPhase.State"/>) when the maneuver was under way. With the plan's
    /// start pose (<see cref="PlanStartLat"/>, <see cref="PlanStartLon"/>, <see cref="PlanStartHeadingDeg"/>) it lets the
    /// first OnTick after restore plan the same maneuver again and resume it where it stood. Null before the phase planned
    /// a maneuver, once it faulted, while it finishes on a rollout resumed after an older restore, and in snapshots written
    /// before the field existed: the restore then re-plans from the aircraft's pose. Not written while null.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? ManeuverState { get; init; }

    /// <summary>Latitude of the pose the maneuver was planned from. See <see cref="ManeuverState"/>.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public double? PlanStartLat { get; init; }

    /// <summary>Longitude of the pose the maneuver was planned from. See <see cref="ManeuverState"/>.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public double? PlanStartLon { get; init; }

    /// <summary>True heading (degrees) of the pose the maneuver was planned from. See <see cref="ManeuverState"/>.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public double? PlanStartHeadingDeg { get; init; }

    /// <summary>
    /// The arc playback part-way round the aligned arc or a pivot slow turn; null in every other state. Not written while
    /// null.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public LineUpArcPlaybackDto? Arc { get; init; }

    /// <summary>The forward-speed cap of the arc in <see cref="Arc"/> (kts); null with it. Not written while null.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public double? ArcTargetSpeedKts { get; init; }

    /// <summary>
    /// The graph-taxi navigator, including the primitive it was playing and its progress
    /// (<see cref="GroundNavigatorDto.Playback"/>); null outside <see cref="LineUpPhase.State.GraphTaxi"/>. The restore plans
    /// the graph route again from the start pose and sets <see cref="RouteSegmentIndex"/> up on this navigator, which
    /// resumes the saved primitive. Not written while null.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public GroundNavigatorDto? Navigator { get; init; }

    /// <summary>The graph route segment the navigator was on; null with <see cref="Navigator"/>. Not written while null.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? RouteSegmentIndex { get; init; }
}

/// <summary>
/// <see cref="Yaat.Sim.Phases.Tower.LineUpArcPlayback"/>: the circle a line-up arc or pivot slow turn is flown on and how far
/// round it the aircraft has got.
/// </summary>
public sealed class LineUpArcPlaybackDto
{
    public required double CenterLat { get; init; }
    public required double CenterLon { get; init; }
    public required double RadiusFt { get; init; }
    public required double CurrentBearingFromCenterDeg { get; init; }
    public required double RemainingSweepDeg { get; init; }
    public required bool RightTurn { get; init; }
}

public sealed class LinedUpAndWaitingPhaseDto : PhaseDto
{
    public DepartureInstructionDto? Departure { get; init; }
    public int? AssignedAltitude { get; init; }
}

public sealed class FinalApproachPhaseDto : PhaseDto
{
    public required bool SkipInterceptCheck { get; init; }
    public required double ThresholdLat { get; init; }
    public required double ThresholdLon { get; init; }
    public required double ThresholdElevation { get; init; }
    public required double RunwayHeadingDeg { get; init; }
    public required double GsAngleDeg { get; init; }
    public required bool GoAroundTriggered { get; init; }
    public required bool NoClearanceWarningIssued { get; init; }

    /// <summary>
    /// True once the red <c>NoLndgClnc</c> datablock flash has armed for this aircraft on the
    /// current final approach. Arms earlier than <see cref="NoClearanceWarningIssued"/> (the pilot
    /// short-final callout) so the RPO gets more reaction time. Non-required so legacy snapshots
    /// deserialize cleanly; <c>FromSnapshot</c> seeds it from <see cref="NoClearanceWarningIssued"/>.
    /// </summary>
    public bool NoClearanceFlashIssued { get; init; }

    public required bool InterceptChecked { get; init; }
    public required bool IsPatternTraffic { get; init; }
    public required bool TooHighGoAroundChecked { get; init; }
    public required bool FasSet { get; init; }

    /// <summary>
    /// True once the aircraft has been commanded down to the configuration speed
    /// (1.3·Vref). Two-stage decel: configuration gate (this) precedes the FAS gate.
    /// Defaults to false on legacy snapshots; <c>FromSnapshot</c> seeds it from
    /// <see cref="FasSet"/> so restored aircraft past the config gate don't re-fire it.
    /// </summary>
    public bool ConfigSet { get; init; }

    /// <summary>
    /// True once the clean→approach-flap stage has fired, or the category has no such stage. Precedes <see cref="ConfigSet"/>;
    /// defaults to false on earlier snapshots and <c>FromSnapshot</c> seeds it from the later latches.
    /// </summary>
    public bool FlapSet { get; init; }

    public required double MapDistNm { get; init; }

    /// <summary>
    /// Distance from the aircraft to the threshold (nm) at the last tick, the input to the speed-family gate inside
    /// <see cref="SpeedGateNm"/>.
    /// Null — and left out of the JSON — while the phase has not measured it yet, and on snapshots written before it
    /// round-tripped; both restore the <c>double.MaxValue</c> sentinel.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public double? DistanceToThresholdNm { get; init; }

    /// <summary>
    /// The §5-7-1.b.4 speed window (nm) the phase gates speed commands at, written only when the published FAF is the closer
    /// limit (not five miles); absent reads five miles.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public double? SpeedGateNm { get; init; }

    /// <summary>
    /// True heading the aircraft tracks on final. For aligned approaches this matches the
    /// runway heading; for offset approaches it differs by the published offset. Nullable
    /// to round-trip pre-FAC-extractor snapshots which have only RunwayHeadingDeg.
    /// </summary>
    public double? FinalApproachCourseDeg { get; init; }

    /// <summary>
    /// Lateral cross-track reference latitude. Null = use the runway threshold (ordinary
    /// approaches). Non-null for parallel-offset approaches whose published MAP fix is
    /// laterally offset from the threshold (e.g. KDCA LDA-X 19).
    /// </summary>
    public double? AnchorLat { get; init; }

    public double? AnchorLon { get; init; }

    /// <summary>
    /// True once the aircraft has reached glideslope altitude from below (or started
    /// above). While false, FinalApproachPhase holds assigned/current altitude rather
    /// than commanding a climb up to the GS — aircraft must never fly UP to capture.
    /// </summary>
    public bool GsCaptured { get; init; }

    /// <summary>Remaining cooldown (seconds) before another spacing S-turn may fire (AIM 4-3-5). Defaults to 0.</summary>
    public double STurnSpacingCooldownSeconds { get; init; }

    /// <summary>Accumulated seconds off-course for the lateral-alignment go-around gate (null in pre-gate snapshots).</summary>
    public double? LateralOffCourseSeconds { get; init; }

    /// <summary>Remaining lateral-alignment-gate hold-off after a commanded retarget/join (null in pre-gate snapshots).</summary>
    public double? LateralGateGraceSeconds { get; init; }

    /// <summary>The ceiling of a follower's spacing before the FAS bleed (kt): the latest schedule speed, else the speed latched
    /// at phase entry. Null in snapshots made before the field, which re-latch at the first spacing tick.</summary>
    public double? SpacingCeilingKts { get; init; }

    /// <summary>True once the one-shot pilot-decision go-around roll has been performed or suppressed. Defaults to false.</summary>
    public bool GoAroundRolled { get; init; }

    /// <summary>The side of the course (+1 right, -1 left) an armed overshoot report's join came from; null (left out) when none
    /// is armed, and in a recording made before the field.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? OvershootReportFromSide { get; init; }

    /// <summary>True once the armed join crossed to the far side of the course; null (left out) is false.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? OvershootCrossed { get; init; }

    /// <summary>True once the pilot reported the overshoot, once per join; null (left out) is false.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? OvershootReported { get; init; }
}

public sealed class LandingPhaseDto : PhaseDto
{
    public required double FieldElevation { get; init; }
    public required double RunwayHeadingDeg { get; init; }
    public required double ThresholdLat { get; init; }
    public required double ThresholdLon { get; init; }
    public required bool TouchedDown { get; init; }
    public required bool CanGoAround { get; init; }
    public required double LahsoHoldShortDistNm { get; init; }
    public required bool HasLahso { get; init; }
    public int? CandidateExitHoldShortId { get; init; }
    public int? CandidateExitBranchPointId { get; init; }
    public string? CandidateExitTaxiway { get; init; }
    public double CandidateExitTurnOffSpeed { get; init; }
    public List<int>? CandidateExitPathNodeIds { get; init; }

    /// <summary>The braking rate that selected the candidate exit; null on snapshots written before it round-tripped.</summary>
    public double? CandidateExitSelectionDecelRate { get; init; }

    /// <summary>The side the exit search found the candidate exit on (<c>ExitSide</c>); null when none, or on older snapshots.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? CandidateExitSide { get; init; }

    /// <summary>
    /// The candidate exit's stop leaves the tail inside the runway's holding position marking; null when there is no candidate,
    /// and on older snapshots, which restore it as false.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? CandidateExitStopsTailInside { get; init; }

    public int? ActivePreferenceSide { get; init; }
    public string? ActivePreferenceTaxiway { get; init; }
    public int? OriginalPreferenceSide { get; init; }
    public string? OriginalPreferenceTaxiway { get; init; }

    // The runway an HS given during the rollout holds the exit short of (ExitPreference.HoldShortRunway). Not `required` and
    // not written while null, so a snapshot with none — every snapshot 0 — serializes as it did before the fields existed.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? ActivePreferenceHoldShortRunway { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? OriginalPreferenceHoldShortRunway { get; init; }
    public bool ExitResolutionEnabled { get; init; }

    // The crew has told the controller it is unable to make the exit the controller named, so it does not say it again
    // for that exit. Not `required`: absent on older snapshots, where false lets the call be made once more.
    public bool UnableBroadcast { get; init; }

    // The remembered original preference was the very instance the phase list's RequestedExit held, so a restore shares it
    // again; an equal but separate instruction (re-issued, not yet ticked) restores as new. Not `required`: absent on older
    // snapshots, where false makes the restored list's preference read as a new instruction.
    public bool OriginalPreferenceIsRequestedExit { get; init; }

    // True when the active (possibly relaxed) preference was the very instance the phase list's RequestedExit held, so a restore
    // shares it again: the handoff writes it back as RequestedExit, and the exit a rollout TAXI implied is told by reference.
    // Not `required` and not written while null, so a snapshot without such a preference — every snapshot 0 — serializes as before.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? ActivePreferenceIsRequestedExit { get; init; }

    public required bool StoppedForLahso { get; init; }

    // LandingPhase additions (optional for backward-compat with older snapshots)
    public int CurrentStateValue { get; init; }
    public double TouchdownLat { get; init; }
    public double TouchdownLon { get; init; }

    // Ground speed just after touchdown; null when the phase has not touched down.
    public double? TouchdownGroundSpeedKts { get; init; }

    // A forced rollout that found no usable exit does not search again until it passes this point (nm along the runway
    // from the landing threshold); null when it has not cached a miss.
    public double? ForcedNoExitUntilAlongNm { get; init; }
    public double StabilizedSinceSec { get; init; }
    public List<int>? UnableBranchPointIds { get; init; }
    public int? InferredSideValue { get; init; }

    // True while InferredSideValue points toward a taxi route stored on the rollout (LandingPhase.InferSideTowardTaxiRoute);
    // SideBeforeTaxiRouteValue is the side it replaced (ExitSide, null for none), given back when the route is dropped. Neither
    // is written while null, so a snapshot without such a route — every snapshot 0 — serializes as before.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? SideTowardTaxiRoute { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? SideBeforeTaxiRouteValue { get; init; }

    // The arrival side the no-exit availability check asks the runway exit's search with (LandingPhase.RunwayExitSide, an
    // ExitSide; null for none) and whether it has been resolved. Resolved once from the remarks the arrival had then, which may be
    // amended later, so it is kept rather than re-derived. Neither is written while unresolved, so every snapshot 0 serializes as
    // before; an older snapshot reads unresolved and resolves on its next no-candidate rollout tick.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool RunwayExitSideResolved { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public int? RunwayExitSideValue { get; init; }

    // The rest of the landing plan. Vref carries the gust additive the aircraft actually flew and the runway id
    // is the one it was assigned, so a rewind lands on the same numbers instead of recomputing them from the
    // weather and the phase list at restore time. Null on snapshots written before the plan round-tripped and on
    // a phase that has not started: those restore by rebuilding from the category table on the first tick.
    public string? RunwayId { get; init; }
    public double? FlareEntryAgl { get; init; }
    public double? FlareFpm { get; init; }
    public double? Vref { get; init; }
    public double? Vtd { get; init; }
    public double? CoastSpeed { get; init; }
    public double? DefaultDecel { get; init; }
    public double? TouchdownAgl { get; init; }
}

// --- Pattern phases ---

public sealed class MidfieldCrossingPhaseDto : PhaseDto
{
    public PatternWaypointsDto? Waypoints { get; init; }
    public required double TargetLat { get; init; }
    public required double TargetLon { get; init; }

    /// <summary>
    /// Direction the initial join turn is biased in (0=Left, 1=Right, matches TurnDirection);
    /// null for the shortest-way arrival/wrong-side join.
    /// </summary>
    public int? InitialTurn { get; init; }

    /// <summary>Crossing flown at pattern altitude for every category (in-pattern crossover).
    /// Nullable for tolerance of recordings predating this field.</summary>
    public bool? CrossAtPatternAltitude { get; init; }
}

public sealed class TeardropReentryPhaseDto : PhaseDto
{
    public required PatternWaypointsDto Waypoints { get; init; }
    public required double OutboundLat { get; init; }
    public required double OutboundLon { get; init; }
    public required double LeadInLat { get; init; }
    public required double LeadInLon { get; init; }

    /// <summary>
    /// Set when a boundary hold ended with the aircraft past the abeam point: the next tick ends the re-entry if the abeam point
    /// is the only fix left. Optional; null reads as false and is not written.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? CompleteAtAbeamOnResume { get; init; }
}

public sealed class PatternEntryPhaseDto : PhaseDto
{
    public required double EntryLat { get; init; }
    public required double EntryLon { get; init; }
    public required double PatternAltitude { get; init; }
    public required int Kind { get; init; }
    public double? LeadInLat { get; init; }
    public double? LeadInLon { get; init; }
    public bool HasAnnouncedInitialCall { get; init; }
}

public sealed class BasePhaseDto : PhaseDto
{
    public PatternWaypointsDto? Waypoints { get; init; }
    public double? FinalDistanceNm { get; init; }
    public required double ThresholdLat { get; init; }
    public required double ThresholdLon { get; init; }
    public required double FinalHeadingDeg { get; init; }
    public double? LateralOffsetTargetNm { get; init; }
    public int? LateralOffsetDirection { get; init; }
    public bool LateralOffsetAcquired { get; init; }

    /// <summary>Where the base leg began (<see cref="Phases.Pattern.BasePhase.StartPoint"/>); null for a snapshot
    /// written before it was recorded, and a follower joining this base then uses the aircraft's present position.</summary>
    public double? StartLat { get; init; }

    /// <inheritdoc cref="StartLat"/>
    public double? StartLon { get; init; }

    /// <summary>Whether the follower was widening its base for spacing (<see cref="Phases.Pattern.BasePhase.FollowWidenActive"/>);
    /// null for a snapshot written before the widen existed, restored as not widening.</summary>
    public bool? FollowWidenActive { get; init; }
}

public sealed class CrosswindPhaseDto : PhaseDto
{
    public PatternWaypointsDto? Waypoints { get; init; }
    public required bool IsExtended { get; init; }
    public required double TargetLat { get; init; }
    public required double TargetLon { get; init; }
    public required double CrosswindHeadingDeg { get; init; }

    /// <summary>Continuous-climb target (ft MSL) for a pattern-exit downwind departure; null otherwise.</summary>
    public int? DepartureClimbTargetFt { get; init; }

    public double? LateralOffsetTargetNm { get; init; }
    public int? LateralOffsetDirection { get; init; }
    public bool LateralOffsetAcquired { get; init; }

    /// <summary>One-shot: the follow-extension "unable to turn" advisory has been transmitted.
    /// Nullable for tolerance of recordings predating this field.</summary>
    public bool? FollowExtensionWarningIssued { get; init; }

    /// <summary>The assigned altitude in force when the leg started (null for none). Optional; not written while null.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public double? SeenAssignedAltitudeFt { get; init; }

    /// <summary>
    /// True once the leg has recorded <see cref="SeenAssignedAltitudeFt"/>. Optional; null, as in a snapshot written before the
    /// field existed, reads as not recorded, and a boundary-hold restart then carries no controller altitude.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? AssignedAltitudeBaselineRecorded { get; init; }
}

public sealed class PatternExitPhaseDto : PhaseDto
{
    public required double ExitHeadingDeg { get; init; }

    /// <summary>0=Left, 1=Right (matches PatternDirection).</summary>
    public required int Direction { get; init; }

    /// <summary>Fully-resolved continuous-climb target (ft MSL): assigned altitude, else filed cruise,
    /// else pattern altitude. Nullable for tolerance of recordings predating this field.</summary>
    public int? ClimbTargetFt { get; init; }
}

public sealed class DownwindPhaseDto : PhaseDto
{
    public PatternWaypointsDto? Waypoints { get; init; }
    public required bool IsExtended { get; init; }
    public required double BaseTurnAlongTrack { get; init; }
    public required double AbeamAlongTrack { get; init; }

    /// <summary>Along-track of the leg's midfield point (midway between the downwind start and the
    /// abeam point). Nullable for recordings predating this field, which recompute it from the waypoints.</summary>
    public double? MidfieldAlongTrack { get; init; }

    public required double ThresholdLat { get; init; }
    public required double ThresholdLon { get; init; }
    public required double DownwindHeadingDeg { get; init; }
    public required bool PastAbeam { get; init; }

    /// <summary>The level a hold past abeam latched (null = no hold latched).</summary>
    public double? HoldLevelFt { get; init; }

    /// <summary>The line descent's fixed altitude at the base trigger (null = no line descent being flown).</summary>
    public double? DescentTargetFt { get; init; }

    /// <summary>A controller altitude issued during the leg, which owns its altitude (null = none).</summary>
    public double? ControllerAltitudeFt { get; init; }

    /// <summary>The assigned altitude the leg last saw, recorded at its start; a change is a new controller
    /// assignment. Null for no assignment; meaningful only when <see cref="AssignedAltitudeBaselineRecorded"/>.</summary>
    public double? SeenAssignedAltitudeFt { get; init; }

    /// <summary>True once the leg has recorded <see cref="SeenAssignedAltitudeFt"/>. Null or false (a recording predating
    /// the field) makes the restored leg take the assignment in force on its next tick as the baseline.</summary>
    public bool? AssignedAltitudeBaselineRecorded { get; init; }

    public required bool MidfieldBroadcastIssued { get; init; }

    /// <summary>One-shot per leg: the controller-armed midfield-downwind report (<c>REPORT MIDFIELD</c>) has been voiced
    /// on this downwind. Written only when true; null (omitted) otherwise and in snapshots predating the field.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? MidfieldReportIssued { get; init; }

    public bool ShortApproachArmed { get; init; }

    /// <summary>Downwind re-intercepts its computed track (wrong-side / cross-runway join). Nullable
    /// for tolerance of recordings predating this field.</summary>
    public bool? RejoinTrack { get; init; }

    /// <summary>Downwind ends at midfield for an in-pattern crossover to a parallel runway. Nullable
    /// for tolerance of recordings predating this field.</summary>
    public bool? ExitAtMidfield { get; init; }
    public double? LateralOffsetTargetNm { get; init; }
    public int? LateralOffsetDirection { get; init; }
    public bool LateralOffsetAcquired { get; init; }

    /// <summary>One-shot: the follow-extension "unable to turn" advisory has been transmitted.
    /// Nullable for tolerance of recordings predating this field.</summary>
    public bool? FollowExtensionWarningIssued { get; init; }

    /// <summary>The follower's along-track (nm from the threshold) on the last tick its follow target flew an extended
    /// (<c>EXT</c>) downwind: the follow give-up limit counts from here once that lead stops being extended. Written only when
    /// set; null (omitted) otherwise and in snapshots predating the field.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public double? LastExtendedLeadAlongTrackNm { get; init; }

    /// <summary>The follow target whose extended downwind set <see cref="LastExtendedLeadAlongTrackNm"/>: the mark counts only
    /// while the follow is still on it. Written only when set; null (omitted) otherwise and in snapshots predating the field.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? LastExtendedLeadCallsign { get; init; }

    /// <summary>The altitude a CVA-built downwind holds until abeam in place of pattern altitude. Written only when set; null
    /// (omitted) otherwise and in snapshots predating the field, which target pattern altitude.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public double? HoldAltitudeUntilAbeamFt { get; init; }
}

public sealed class UpwindPhaseDto : PhaseDto
{
    public PatternWaypointsDto? Waypoints { get; init; }
    public required bool IsExtended { get; init; }

    /// <summary>Early-crosswind-turn one-shot armed by a TC during takeoff/initial climb (issue #208).
    /// Nullable for tolerance of recordings made before the field existed.</summary>
    public bool? TurnCrosswindArmed { get; init; }

    public required double TargetLat { get; init; }
    public required double TargetLon { get; init; }
    public required double UpwindHeadingDeg { get; init; }
    public required double MinTurnAltitude { get; init; }

    /// <summary>Continuous-climb target (ft MSL) for a pattern-exit departure; null otherwise.</summary>
    public int? DepartureClimbTargetFt { get; init; }

    public double? LateralOffsetTargetNm { get; init; }
    public int? LateralOffsetDirection { get; init; }
    public bool LateralOffsetAcquired { get; init; }

    /// <summary>
    /// The leg resumes after a Class B boundary hold and steers back onto the extended runway centerline. Optional: null, as
    /// in a snapshot written before the field existed, reads as false. Not written while null.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? RejoinCenterline { get; init; }

    /// <summary>The assigned altitude in force when the leg started (null for none). Optional; not written while null.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public double? SeenAssignedAltitudeFt { get; init; }

    /// <summary>
    /// True once the leg has recorded <see cref="SeenAssignedAltitudeFt"/>. Optional; null, as in a snapshot written before the
    /// field existed, reads as not recorded, and a boundary-hold restart then carries no controller altitude.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? AssignedAltitudeBaselineRecorded { get; init; }

    /// <summary>One-shot: the follow-extension "unable to turn" advisory has been transmitted.
    /// Nullable for tolerance of recordings predating this field.</summary>
    public bool? FollowExtensionWarningIssued { get; init; }
}

public sealed class VfrFollowPhaseDto : PhaseDto
{
    public required string TargetCallsign { get; init; }
    public RunwayInfoDto? LeadLandingRunway { get; init; }

    /// <summary>Free-pursuit widen excursion active flag (lateral spacing hysteresis).</summary>
    public bool WidenActive { get; init; }

    /// <summary>Free-pursuit widen excursion side: +1 right of the lead's track, -1 left.</summary>
    public int WidenSide { get; init; }

    /// <summary>
    /// The side a follower ahead of its lead turns out to while falling in behind it: +1 right of the lead's track, -1 left;
    /// null when not falling in and in older snapshots.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? FallInSide { get; init; }

    /// <summary>The fall-in call has been made this encounter; null (read as false) when not and in older snapshots.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? FallInCalled { get; init; }

    /// <summary>The fall-in is established near its offset line; null (read as false) when not and in older snapshots.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? FallInEstablished { get; init; }

    /// <summary>The circuit a pursuit started from a pattern leg returns to; null for any other pursuit and in older snapshots.</summary>
    public FollowPatternReturnDto? PatternReturn { get; init; }

    /// <summary>
    /// The lead's recorded path the follower measures its gap along, as flat [lat, lon, lat, lon, …] pairs, oldest first;
    /// null when empty and in older snapshots (the path then rebuilds from the lead's next positions).
    /// </summary>
    public double[]? LeadPath { get; init; }

    /// <summary>The lead's base the follower remembered, to extend past and join; null when none and in older snapshots.</summary>
    public FollowLeadBaseDto? LeadBase { get; init; }

    /// <summary>Seconds until the follower may call "S-turning for spacing" again; 0 in older snapshots.</summary>
    public double STurnCallCooldownSeconds { get; init; }

    /// <summary>The turn-out to the downwind heading under way; null when none and in older snapshots.</summary>
    public FollowTurnOutDto? TurnOut { get; init; }

    /// <summary>A base break-off asked the pursuit to start with a turn-out; null (read as false) in older snapshots.</summary>
    public bool? TurnOutRequested { get; init; }

    /// <summary>The turn-out flies the spacing-loss break-off bank; null (read as false) when it does not and in older snapshots.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? BreakOffBankFlown { get; init; }

    /// <summary>The turn-rate override (deg/s) the break-off bank replaced, restored when the turn-out ends; null when none.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public double? BreakOffReplacedTurnRateOverride { get; init; }

    /// <summary>The gap (nm) at the start of the parallel-hold stall window; null when no window is open and in older snapshots.</summary>
    public double? StallWindowStartGapNm { get; init; }

    /// <summary>Seconds the parallel-hold stall window has been open; null when none and in older snapshots.</summary>
    public double? StallWindowSeconds { get; init; }

    /// <summary>The departure-leg hold this pursuit flies before it may steer at its lead
    /// (<see cref="Phases.Pattern.VfrFollowPhase.ClimbOutGate"/>); written only while it holds, and absent reads as no hold.</summary>
    public FollowClimbOutGateDto? ClimbOutGate { get; init; }

    /// <summary>The restricted low approach's at-or-above altitude the pursuit carries to the join
    /// (<see cref="Phases.Pattern.VfrFollowPhase.LowApproachAtOrAboveFt"/>); absent reads as no restriction.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? LowApproachAtOrAboveFt { get; init; }
}

/// <summary>
/// A pursuit's departure-leg hold (<see cref="Phases.Pattern.FollowClimbOutGate"/>): the departure-end point it must fly past,
/// the upwind heading held until it is over that point, and the altitude at which the crosswind turn is legal.
/// </summary>
public sealed class FollowClimbOutGateDto
{
    public required double DepartureEndLat { get; init; }
    public required double DepartureEndLon { get; init; }
    public required double UpwindHeadingDeg { get; init; }
    public required double MinTurnAltitude { get; init; }

    /// <summary>Downwind speed of the compressed circuit the departure leg climbs into (kt); null for a normal one.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public double? CompressedDownwindSpeedKts { get; init; }

    /// <summary>Distance (nm) of the OFL/OFR offset the hold flies; null when it flies none, which leaves the other offset fields null.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public double? LateralOffsetTargetNm { get; init; }

    /// <summary>Side of the offset as a <see cref="TurnDirection"/> value; null when the hold flies no offset.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? LateralOffsetDirection { get; init; }

    /// <summary>True once the offset track is acquired; null when the hold flies no offset.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? LateralOffsetAcquired { get; init; }

    /// <summary>Latitude of the offset's reference point (the departure end); null when the hold flies no offset.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public double? LateralOffsetReferenceLat { get; init; }

    /// <summary>Longitude of the offset's reference point (the departure end); null when the hold flies no offset.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public double? LateralOffsetReferenceLon { get; init; }
}

/// <summary>A follower's turn-out to the downwind heading: the runway and circuit it rejoins, and where the turn began.</summary>
public sealed class FollowTurnOutDto
{
    public required RunwayInfoDto Runway { get; init; }

    /// <summary>0=Left, 1=Right (matches PatternDirection).</summary>
    public required int Direction { get; init; }

    public required double PatternAltitudeFt { get; init; }
    public required double StartLat { get; init; }
    public required double StartLon { get; init; }
}

/// <summary>
/// A follow lead's base as the follower remembered it: runway, circuit, start point, final-turn distance and the track into
/// the start point.
/// </summary>
public sealed class FollowLeadBaseDto
{
    public required RunwayInfoDto Runway { get; init; }
    public required PatternWaypointsDto Waypoints { get; init; }
    public required double StartLat { get; init; }
    public required double StartLon { get; init; }
    public double? FinalDistanceNm { get; init; }
    public required double LegTrackDeg { get; init; }
}

public sealed class FollowPatternReturnDto
{
    public required RunwayInfoDto Runway { get; init; }

    /// <summary>0=Left, 1=Right (matches PatternDirection).</summary>
    public required int Direction { get; init; }

    public required double PatternAltitudeFt { get; init; }

    /// <summary>The pursuit started from the base leg; null (read as false) in older snapshots.</summary>
    public bool? FromBase { get; init; }
}

// --- Approach phases ---

public sealed class HoldingPatternPhaseDto : PhaseDto
{
    public required string FixName { get; init; }
    public required double FixLat { get; init; }
    public required double FixLon { get; init; }
    public required int InboundCourse { get; init; }
    public required double LegLength { get; init; }
    public required bool IsMinuteBased { get; init; }
    public required int Direction { get; init; }
    public int? Entry { get; init; }
    public int? MaxCircuits { get; init; }

    /// <summary>The hold is an approach's hold-in-lieu of a procedure turn. Optional (defaults false) so recordings made
    /// before the field deserialize cleanly.</summary>
    public bool IsHoldInLieu { get; init; }

    /// <summary>The altitude a hold-in-lieu is flown at past its fix. Optional (null for every other hold) and written only
    /// when set, so recordings made before the field deserialize cleanly.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public double? HoldAltitudeFt { get; init; }

    /// <summary>The hold is the published missed-approach hold its approach's missed-approach fixes end in. Optional
    /// (defaults false) and written only when true, so recordings made before the field deserialize cleanly.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool IsMissedApproachHold { get; init; }

    /// <summary>The pilot entered the hold over its cleared destination at the clearance limit. Optional (defaults false)
    /// and written only when true, so recordings made before the field deserialize cleanly.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool IsClearanceLimitHold { get; init; }

    /// <summary>The pilot has reported holding at the clearance limit. Optional (defaults false) and written only when
    /// true, so recordings made before the field deserialize cleanly.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool ClearanceLimitReported { get; init; }

    /// <summary>The reduction to the holding speed has started (AIM 5-3-8.d): the one-time end of the Mach hold and SMAX
    /// has run, so a restore must not run it again over a Mach the controller has since issued. Optional (defaults
    /// false) and written only when true, so recordings made before the field deserialize cleanly.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool SpeedReductionStarted { get; init; }

    public required int State { get; init; }
    public required int ResolvedEntry { get; init; }
    public required double OutboundHeadingDeg { get; init; }
    public required double CorrectedOutboundHeadingDeg { get; init; }
    public required double LegTimerSeconds { get; init; }
    public required int CircuitsCompleted { get; init; }

    /// <summary>The altitude a climb in the hold leaves it at, on a crossing of the fix at or above it. Optional (null for
    /// every other hold) and written only when set, so recordings made before the field deserialize cleanly.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public double? ClimbToAltitudeFt { get; init; }

    /// <summary>A climb hold times each minute-based leg from the altitude at its start. Optional (defaults false) and written
    /// only when true, so recordings made before the field deserialize cleanly.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool LegTimeByAltitude { get; init; }

    /// <summary>The speed ceiling a climb hold found when it started, put back when it ends. Optional and written only when
    /// set, so recordings made before the field deserialize cleanly.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public double? PriorSpeedCeilingKts { get; init; }

    /// <summary>The climb hold has set its speed ceiling and puts <see cref="PriorSpeedCeilingKts"/> back when it ends.
    /// Optional (defaults false) and written only when true, so recordings made before the field deserialize cleanly.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool SpeedCeilingHeld { get; init; }
}

public sealed class ProcedureTurnPhaseDto : PhaseDto
{
    public required string FixName { get; init; }
    public required double FixLat { get; init; }
    public required double FixLon { get; init; }
    public required double InboundCourseDeg { get; init; }
    public required double PtOutboundCourseDeg { get; init; }
    public required double MaxOutboundDistanceNm { get; init; }
    public required int OneEightyTurnDirection { get; init; }
    public required int MinAltitudeFt { get; init; }

    /// <summary>The altitude flown on the leg to the turn fix. Optional (defaults null) so recordings made before the
    /// field deserialize cleanly; null reads as the turn's minimum.</summary>
    public int? EntryAltitudeFt { get; init; }

    public required int State { get; init; }
    public required double PtOutboundTimerSeconds { get; init; }

    /// <summary>Whether the phase wrote the 200 KIAS cap itself. Optional (defaults false) so recordings made before the
    /// field deserialize cleanly.</summary>
    public bool CeilingImposed { get; init; }
}

public sealed class ApproachNavigationPhaseDto : PhaseDto
{
    public required List<ApproachFixDto> Fixes { get; init; }
    public required int CurrentFixIndex { get; init; }

    /// <summary>The procedure-turn inbound line the phase joins after a PT (all three set, or none). Optional
    /// (defaults null) so recordings made before the fields deserialize cleanly.</summary>
    public double? PostTurnAnchorLat { get; init; }
    public double? PostTurnAnchorLon { get; init; }
    public double? PostTurnInboundCourseDeg { get; init; }

    /// <summary>The fixes are the published missed approach. Optional (defaults false) so recordings made before the
    /// field deserialize cleanly.</summary>
    public bool IsMissedApproach { get; init; }

    /// <summary>The fixes are a direct's lead-in that keeps a held altitude. Optional and written only when true, so
    /// recordings made before the field deserialize cleanly and read false.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool KeepsAltitudeHold { get; init; }

    /// <summary>The latched ceiling of a follower's pre-final spacing (kt); null when not latched. Optional so recordings
    /// made before the field deserialize cleanly.</summary>
    public double? SpacingCeilingKts { get; init; }

    /// <summary>The fix index a resume after S-turns starts from; null for every other navigation. Optional and written only
    /// when set, so recordings made before the field deserialize cleanly and read null.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public int? ResumeFromFixIndex { get; init; }

    /// <summary>The fix index whose VI or CI leg's intercept mode is held (with <see cref="InterceptMode"/>); null before any
    /// such leg starts. Optional and written only when set, so recordings made before the field deserialize cleanly and
    /// read null.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? InterceptFixIndex { get; init; }

    /// <summary>How that leg is flown, the mode's name (Heading, Course or Direct). Optional and written only when set, so
    /// recordings made before the field deserialize cleanly and read null: the restored leg decides it anew.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? InterceptMode { get; init; }

    /// <summary>The coded turn direction (a TurnDirection) the phase set for the leg it flies, until that leg ends. Optional and
    /// written only when set, so recordings made before the field deserialize cleanly and read null.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? CodedTurn { get; init; }

    /// <summary>The fix index a controller's direct last pointed the phase at, where no coded turn is set. Optional and
    /// written only when set, so recordings made before the field deserialize cleanly and read null.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? RejoinedFixIndex { get; init; }

    /// <summary>The latitude where the missed approach's first leg started after a climb leg, its course measured from there
    /// (with <see cref="FirstLegStartLon"/>). Optional and written only when set, so recordings made before the field
    /// deserialize cleanly and read null: the first leg is measured from the MAP.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public double? FirstLegStartLat { get; init; }

    /// <summary>The longitude of that start (with <see cref="FirstLegStartLat"/>). Optional and written only when set, so
    /// recordings made before the field deserialize cleanly and read null.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public double? FirstLegStartLon { get; init; }
}

public sealed class InterceptCoursePhaseDto : PhaseDto
{
    public required double FinalApproachCourseDeg { get; init; }
    public required double ThresholdLat { get; init; }
    public required double ThresholdLon { get; init; }
    public string? ApproachId { get; init; }

    /// <summary>Controller-assigned magnetic heading captured when the intercept was installed.
    /// Optional (defaults null) so recordings made before the field deserialize cleanly.</summary>
    public double? AssignedInterceptHeadingDeg { get; init; }
    public double? PreviousSignedCrossTrack { get; init; }
    public required bool ApproachSpeedSet { get; init; }
    public required bool ForcedIntercept { get; init; }

    /// <summary>JFAC/JLOC relaxed armed join (captures at any cut). Optional (defaults
    /// false) so recordings made before the field deserialize cleanly.</summary>
    public bool RelaxedJoin { get; init; }

    /// <summary>A visual join's predicted timeout in seconds; null (left out) is the 180 s default.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public double? TimeoutSeconds { get; init; }

    /// <summary>True for a visual approach's join onto the final; null (left out) is any other intercept.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? VisualJoin { get; init; }

    /// <summary>True for a vectored CAPP's join, whose capture arms the final's overshoot report; null (left out) is any other
    /// intercept, and a recording made before the field.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? ReportsOvershoot { get; init; }
}

public sealed class DepartureProcedurePhaseDto : PhaseDto
{
    public required List<ProcedureLegDto> Legs { get; init; }
    public required List<NavigationTargetDto> PostRoute { get; init; }
    public int? AssignedAltitude { get; init; }
    public required int CruiseAltitude { get; init; }
    public required int LegIndex { get; init; }
    public required bool Overridden { get; init; }
    public LatLon? LegEntryPosition { get; init; }
    public double? PreviousSignedCrossTrack { get; init; }
    public double LegElapsedSeconds { get; init; }

    /// <summary>A direct-to-fix leg's published turn still to fly (<see cref="Phases.Tower.DepartureProcedurePhase"/>); written only
    /// when true, and absent reads as false.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool DirectTurnPending { get; init; }

    /// <summary>A controller "maintain" interrupting the SID's vertical navigation
    /// (<see cref="Phases.Tower.DepartureProcedurePhase"/>); written only when set, and absent reads as
    /// false, so a snapshot taken before it existed needs no migration.</summary>
    public bool? ControllerAltitude { get; init; }

    /// <summary>The pilot has asked for higher below a SID heading or course leg's altitude
    /// (<see cref="Phases.Tower.DepartureProcedurePhase"/>); written only when true, and absent reads as false.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? RequestHigherMade { get; init; }

    /// <summary>The scenario second the aircraft levelled below that leg's altitude under a controller's own altitude, which starts
    /// the pilot's wait before it asks for higher; written only when set.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public double? ControllerLevelOffSeconds { get; init; }

    /// <summary>The climb in the holding pattern an HA leg flies, while it runs (<see cref="HoldingPatternPhaseDto"/>); written
    /// only then, and absent reads as none.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public HoldingPatternPhaseDto? ClimbHold { get; init; }

    /// <summary>The centre of the orbit a VCOA's climb-over-airport leg flies, once that leg is active; written only then.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public LatLon? VcoaOrbitCentre { get; init; }

    /// <summary>The climb-over-airport leg has reached its altitude and flies to cross the field; written only when true.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? VcoaCrossing { get; init; }

    /// <summary>The climb-over-airport leg has logged its drift past the distance limit; written only when true.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? VcoaExcursionLogged { get; init; }

    /// <summary>The obstacle departure speed limit held as the speed ceiling, knots; written only while one is held.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public double? SpeedLimitKts { get; init; }

    /// <summary>The speed ceiling found when the limit was first held, put back when it ends; written only when set.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public double? PriorSpeedCeilingKts { get; init; }

    /// <summary>The speed ceiling the limit's hold wrote, while that ceiling is its own; written only while it is.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public double? OwnedSpeedCeilingKts { get; init; }

    /// <summary>The leg whose "established" speed limit has ended; written only once one has.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? SpeedLimitEndedLeg { get; init; }

    /// <summary>An altitude speed limit's altitude has been reached; written only when true.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? SpeedLimitAltitudeReached { get; init; }
}

/// <summary>Where a tug move ended on its grid and how far its last sub-tick carried past it (<c>PushbackPhase.HandOnTheGrid</c>).</summary>
public sealed class TugHandOffDto
{
    /// <summary>The end: latitude.</summary>
    public required double Latitude { get; init; }

    /// <summary>The end: longitude.</summary>
    public required double Longitude { get; init; }

    /// <summary>The end: nose heading, degrees true.</summary>
    public required double NoseTrueDeg { get; init; }

    /// <summary>The sub-tick's travel past the end, feet.</summary>
    public required double CarryFt { get; init; }
}

/// <summary>A tug move's grid step part-way flown (<c>TugGridStep</c>), every member as the step holds it.</summary>
public sealed class TugGridStepDto
{
    /// <summary>The grid point the step began at: latitude.</summary>
    public required double FromLatitude { get; init; }

    /// <summary>The grid point the step began at: longitude.</summary>
    public required double FromLongitude { get; init; }

    /// <summary>The grid point the step began at: nose heading, degrees true.</summary>
    public required double FromNoseTrueDeg { get; init; }

    /// <summary>The direction of travel at the step's end, degrees true.</summary>
    public required double ToTravelTrueDeg { get; init; }

    /// <summary>The step's length, feet.</summary>
    public required double LengthFt { get; init; }

    /// <summary>How far along the step the move is, feet.</summary>
    public required double DoneFt { get; init; }

    /// <summary>The move's distance at the step's start, feet.</summary>
    public required double StartDistanceFt { get; init; }
}

/// <summary>
/// The remaining-path simulation a <c>PushbackPhase</c> keeps for one continuation shape: where it ran from and with what.
/// </summary>
public sealed class RemainingPathAnchorDto
{
    /// <summary>The pose the simulation ran from: latitude.</summary>
    public required double Latitude { get; init; }

    /// <summary>The pose the simulation ran from: longitude.</summary>
    public required double Longitude { get; init; }

    /// <summary>The pose the simulation ran from: nose heading, degrees true.</summary>
    public required double NoseTrueDeg { get; init; }

    /// <summary>How far the move had travelled when the simulation ran, feet: a straight owes its distance less this.</summary>
    public required double ProgressFt { get; init; }

    /// <summary>
    /// The continuation the cache was last asked for, in order; empty for the move alone. A restore reuses the anchor only
    /// when its first call passes moves equal to these, so a run re-planned in between simulates from the live pose.
    /// </summary>
    public required List<TugMoveDto> Continuation { get; init; }
}

/// <summary>A <see cref="TugMove"/>, every member as the move holds it.</summary>
public sealed class TugMoveDto
{
    public PushbackLegKind Kind { get; init; }
    public TugMoveShape Shape { get; init; }
    public double StraightDistanceFt { get; init; }
    public double PointLatitude { get; init; }
    public double PointLongitude { get; init; }
    public double LineTravelTrueDeg { get; init; }
    public double? StopAtLatitude { get; init; }
    public double? StopAtLongitude { get; init; }
    public double FacingTrueDeg { get; init; }
    public bool Tight { get; init; }
    public bool Creep { get; init; }
    public bool DwellBefore { get; init; }
}

/// <summary>The stand a stand push-off records the aircraft at once it moves (<see cref="ParkingSpotChange"/>).</summary>
public sealed class ParkingSpotChangeDto
{
    /// <summary>The stand's name, or null when the tow ends anywhere but a stand.</summary>
    public string? StandName { get; init; }
}
