using Yaat.Sim.Data;
using Yaat.Sim.Data.Vnas;
using Yaat.Sim.Phases.Approach;
using Yaat.Sim.Simulation.Snapshots;

namespace Yaat.Sim.Phases;

/// <summary>
/// Active approach clearance stored on PhaseList. Set when the controller
/// clears the aircraft for an approach (JFAC, CAPP, JAPP, PTAC).
/// </summary>
public sealed class ApproachClearance
{
    public required string ApproachId { get; init; }
    public required string AirportCode { get; init; }
    public required string RunwayId { get; init; }
    public required TrueHeading FinalApproachCourse { get; init; }

    /// <summary>
    /// The name of the procedure transition the clearance selected (<see cref="Procedure"/>'s
    /// <see cref="CifpApproachProcedure.Transitions"/> key), recorded when the clearance is issued; null when it selected
    /// none, as for a clearance flown from the common legs, a lateral intercept or a visual approach. Settable so a direct
    /// to a fix on another transition, which keeps the approach, switches it to that transition.
    /// </summary>
    public required string? TransitionName { get; set; }

    /// <summary>
    /// Optional lateral anchor (latitude) for parallel-offset approaches whose published
    /// MAP is laterally offset from the runway threshold (e.g. KDCA LDA-X 19). When set,
    /// FinalApproachPhase uses this point as the cross-track reference instead of the
    /// runway threshold. Null for ordinary approaches that terminate at the threshold.
    /// </summary>
    public double? FinalApproachAnchorLat { get; init; }

    /// <summary>Lateral anchor longitude; see <see cref="FinalApproachAnchorLat"/>.</summary>
    public double? FinalApproachAnchorLon { get; init; }

    /// <summary>True when the aircraft is on a straight-in approach (no hold-in-lieu).</summary>
    public bool StraightIn { get; init; }

    /// <summary>True when the controller forced the clearance (skip intercept validation).</summary>
    public bool Force { get; init; }

    /// <summary>
    /// True when the clearance authorizes only a LATERAL intercept of the final approach
    /// course / localizer (JFAC/JLOC) — the aircraft turns to intercept and tracks the course
    /// but HOLDS its assigned altitude and is NOT cleared to descend on the glideslope. An
    /// approach clearance (CAPP) sets this false, which authorizes the glideslope descent.
    /// Mutable so CAPP can upgrade an established lateral intercept in place. See
    /// <see cref="Approach.FinalApproachPhase"/>. Defaults false (fully cleared approach), so
    /// pre-feature snapshots round-trip to legacy descend-on-intercept behavior.
    /// 7110.65 §5-9-3 NOTE / §5-9-4.c.2; AIM §5-4-7.a.6.
    /// </summary>
    public bool LateralInterceptOnly { get; set; }

    /// <summary>
    /// Resolved CIFP procedure data, if available. Deliberately not serialized — it is bulk nav data that would bloat every
    /// snapshot — so <see cref="FromSnapshot"/> re-resolves it from <see cref="NavigationDatabase"/> by airport and approach id
    /// (null for a visual approach or one nav data does not have). The instance is immutable nav data, so sharing the reference
    /// across copies is safe.
    /// </summary>
    public CifpApproachProcedure? Procedure { get; init; }

    /// <summary>Pre-built missed approach fix sequence from CIFP data. Empty if no MAP data.</summary>
    public IReadOnlyList<ApproachFix> MissedApproachFixes { get; init; } = [];

    /// <summary>
    /// The altitude (MSL) at which the published missed approach's turn begins, when its first leg is a fix-less
    /// altitude-terminated leg (CA, VA) whose altitude is below the missed-approach altitude
    /// (<see cref="Commands.ApproachCommandHandler.GetMissedApproachTurnTriggerFt"/>): the go-around flies to the missed approach
    /// point, then on the leg's course to it, then turns onto the missed approach and keeps climbing. Null otherwise, and on a
    /// snapshot taken before it existed.
    /// </summary>
    public int? MissedApproachTurnTriggerFt { get; init; }

    /// <summary>
    /// The course (CA, FA; true) or heading (VA; magnetic) of the missed approach's first leg when it carries
    /// <see cref="MissedApproachTurnTriggerFt"/> (<see cref="Commands.ApproachCommandHandler.GetMissedApproachFirstLegCourse"/>):
    /// the go-around flies it, not the runway heading, until the turn. Null with no trigger, and on an older snapshot.
    /// </summary>
    public MissedApproachHeadingLeg? MissedApproachFirstLegCourse { get; init; }

    /// <summary>
    /// The missed approach's closing VM heading or FM course
    /// (<see cref="Commands.ApproachCommandHandler.GetMissedApproachFinalHeading"/>): flown after the last missed fix, or from
    /// the go-around's climb when there is none, until the controller vectors; no hold is flown after it. Null otherwise, and
    /// on an older snapshot.
    /// </summary>
    public MissedApproachHeadingLeg? MissedApproachFinalHeading { get; init; }

    /// <summary>Hold parameters for the final MAP fix (from HA/HF/HM leg), or null if no hold.</summary>
    public MissedApproachHold? MapHold { get; init; }

    /// <summary>
    /// Altitude (MSL) at the missed approach point, extracted from the MAP leg's altitude restriction when the MAP is a
    /// named fix (an MDA-style altitude). Null for a runway-fix MAP (its leg altitude is the threshold crossing height),
    /// for visual approaches and for non-CIFP cases; FinalApproachPhase then uses threshold elevation + 200 ft as the
    /// minimums for an instrument approach.
    /// </summary>
    public int? MapAltitudeFt { get; init; }

    /// <summary>
    /// Distance (nm) from the MAP fix to the runway threshold. Derived from the MAP
    /// fix position in CIFP data. Null when CIFP data is unavailable or the MAP fix
    /// can't be resolved; FinalApproachPhase falls back to 0.5nm.
    /// </summary>
    public double? MapDistanceNm { get; init; }

    /// <summary>
    /// Distance from threshold (nm) at which InterceptCoursePhase captured the localizer.
    /// Set by InterceptCoursePhase.Capture(); used by FinalApproachPhase to record the
    /// true intercept distance instead of the stricter establishment distance.
    /// </summary>
    public double? InterceptCaptureDistanceNm { get; set; }

    /// <summary>
    /// Intercept angle (degrees) at the moment InterceptCoursePhase captured the localizer.
    /// At establishment time the aircraft is already aligned (< 15°), making the heading diff
    /// meaningless for scoring. This records the true intercept angle.
    /// </summary>
    public double? InterceptCaptureAngleDeg { get; set; }

    /// <summary>
    /// The intercept angle (degrees) the pilot's capture rule judged at the capture: the smallest of the heading against the
    /// final approach course and, on an aligned straight-in, the magnetic heading and the assigned intercept heading against
    /// the runway number. The approach grade judges the angle on this; null on a clearance with no recorded capture.
    /// </summary>
    public double? InterceptCaptureJudgedAngleDeg { get; set; }

    /// <summary>
    /// True for a capture made by a JFAC/JLOC join with no approach clearance in force, which has no legal limits: the approach
    /// grade judges neither its intercept angle nor its distance, even after a plain CAPP upgrades the clearance in place.
    /// Set by InterceptCoursePhase.Capture(). Defaults false.
    /// </summary>
    public bool InterceptCapturedOnJoin { get; set; }

    /// <summary>
    /// True when the localizer was captured by a PTACF FORCED intercept (which intentionally
    /// overshoots and S-turns back). FinalApproachPhase bypasses the glideslope-established gate
    /// for these so they are not stranded high. A relaxed JFAC/JLOC join captures at any angle too
    /// but sets this false — it holds the assigned altitude until established before descending.
    /// Set by InterceptCoursePhase.Capture(). Defaults false.
    /// </summary>
    public bool ForcedInterceptCapture { get; set; }

    /// <summary>
    /// The aircraft's altitude (ft MSL) when InterceptCoursePhase captured the localizer; null on a clearance with no recorded
    /// capture. The approach grade judges it against <see cref="InterceptCaptureMinGsInterceptFt"/>.
    /// </summary>
    public double? InterceptCaptureAltitudeFt { get; set; }

    /// <summary>
    /// The altitude at the capture minus the glideslope's there (ft, + above), on the category's glidepath
    /// (<see cref="GlideSlopeGeometry"/>); null on a clearance with no recorded capture.
    /// </summary>
    public double? InterceptCaptureGsDeviationFt { get; set; }

    /// <summary>
    /// The chart's minimum glideslope intercept altitude (ft MSL): the second altitude of the first common leg whose restriction is
    /// a glideslope intercept, read at the capture from <see cref="Procedure"/>, or from <see cref="Data.NavigationDatabase"/> when
    /// a restore dropped it, so a snapshot taken after the capture keeps the value; null when neither has the approach or it has
    /// no such leg, and the below side is not graded.
    /// </summary>
    public double? InterceptCaptureMinGsInterceptFt { get; set; }

    /// <summary>
    /// True when the controller assigned an altitude (CM, DM or a forced altitude) outside the final approach fix while the
    /// approach was being flown: the approach is kept and the assigned altitude is held — "maintain until established"
    /// (AIM 5-4-7.f) — in place of the published altitudes, climb or descent included, even below a published floor or the
    /// procedure turn's minimum. Released (with the assigned altitude) at glideslope capture on the final or when approach
    /// navigation sequences its next fix, after which the published altitudes resume. Defaults false.
    /// </summary>
    public bool AltitudeHeldUntilEstablished { get; set; }

    public ApproachClearanceDto ToSnapshot() =>
        new()
        {
            ApproachId = ApproachId,
            AirportCode = AirportCode,
            RunwayId = RunwayId,
            FinalApproachCourseDeg = FinalApproachCourse.Degrees,
            TransitionName = TransitionName,
            FinalApproachAnchorLat = FinalApproachAnchorLat,
            FinalApproachAnchorLon = FinalApproachAnchorLon,
            StraightIn = StraightIn,
            Force = Force,
            LateralInterceptOnly = LateralInterceptOnly,
            MapAltitudeFt = MapAltitudeFt,
            MapDistanceNm = MapDistanceNm,
            InterceptCaptureDistanceNm = InterceptCaptureDistanceNm,
            InterceptCaptureAngleDeg = InterceptCaptureAngleDeg,
            InterceptCaptureJudgedAngleDeg = InterceptCaptureJudgedAngleDeg,
            InterceptCapturedOnJoin = InterceptCapturedOnJoin ? true : null,
            ForcedInterceptCapture = ForcedInterceptCapture,
            InterceptCaptureAltitudeFt = InterceptCaptureAltitudeFt,
            InterceptCaptureGsDeviationFt = InterceptCaptureGsDeviationFt,
            InterceptCaptureMinGsInterceptFt = InterceptCaptureMinGsInterceptFt,
            AltitudeHeldUntilEstablished = AltitudeHeldUntilEstablished ? true : null,
            MapHold = MapHold?.ToSnapshot(),
            MissedApproachFixes = MissedApproachFixes.Count > 0 ? [.. MissedApproachFixes.Select(f => f.ToSnapshot())] : null,
            MissedApproachTurnTriggerFt = MissedApproachTurnTriggerFt,
            MissedApproachFirstLegCourseDeg = (MissedApproachFirstLegCourse is { IsCourse: true } course) ? course.Degrees : null,
            MissedApproachFirstLegMagneticHeadingDeg = (MissedApproachFirstLegCourse is { IsCourse: false } heading) ? heading.Degrees : null,
            MissedApproachFinalHeadingDeg = MissedApproachFinalHeading?.Degrees,
            MissedApproachFinalIsCourse = MissedApproachFinalHeading?.IsCourse,
        };

    public static ApproachClearance FromSnapshot(ApproachClearanceDto dto) =>
        new()
        {
            ApproachId = dto.ApproachId,
            AirportCode = dto.AirportCode,
            RunwayId = dto.RunwayId,
            FinalApproachCourse = TrueHeading.FromSnapshot(dto.FinalApproachCourseDeg),
            TransitionName = dto.TransitionName,
            FinalApproachAnchorLat = dto.FinalApproachAnchorLat,
            FinalApproachAnchorLon = dto.FinalApproachAnchorLon,
            StraightIn = dto.StraightIn,
            Force = dto.Force,
            LateralInterceptOnly = dto.LateralInterceptOnly,
            Procedure = NavigationDatabase.Instance.GetApproach(dto.AirportCode, dto.ApproachId),
            MapAltitudeFt = dto.MapAltitudeFt,
            MapDistanceNm = dto.MapDistanceNm,
            InterceptCaptureDistanceNm = dto.InterceptCaptureDistanceNm,
            InterceptCaptureAngleDeg = dto.InterceptCaptureAngleDeg,
            InterceptCaptureJudgedAngleDeg = dto.InterceptCaptureJudgedAngleDeg,
            InterceptCapturedOnJoin = dto.InterceptCapturedOnJoin == true,
            ForcedInterceptCapture = dto.ForcedInterceptCapture,
            InterceptCaptureAltitudeFt = dto.InterceptCaptureAltitudeFt,
            InterceptCaptureGsDeviationFt = dto.InterceptCaptureGsDeviationFt,
            InterceptCaptureMinGsInterceptFt = dto.InterceptCaptureMinGsInterceptFt,
            AltitudeHeldUntilEstablished = dto.AltitudeHeldUntilEstablished == true,
            MapHold = dto.MapHold is not null ? MissedApproachHold.FromSnapshot(dto.MapHold) : null,
            MissedApproachFixes = dto.MissedApproachFixes?.Select(ApproachFix.FromSnapshot).ToList() ?? [],
            MissedApproachTurnTriggerFt = dto.MissedApproachTurnTriggerFt,
            MissedApproachFirstLegCourse = FirstLegFromSnapshot(dto),
            MissedApproachFinalHeading = dto.MissedApproachFinalHeadingDeg is { } finalDeg
                ? new MissedApproachHeadingLeg(finalDeg, dto.MissedApproachFinalIsCourse == true)
                : null,
        };

    /// <summary>
    /// The first leg's VA magnetic heading, else its true course; null with neither. An older snapshot's VA value, written as
    /// a true course, reads as one.
    /// </summary>
    private static MissedApproachHeadingLeg? FirstLegFromSnapshot(ApproachClearanceDto dto) =>
        (dto.MissedApproachFirstLegMagneticHeadingDeg is { } heading) ? new MissedApproachHeadingLeg(heading, false)
        : (dto.MissedApproachFirstLegCourseDeg is { } course) ? new MissedApproachHeadingLeg(course, true)
        : null;
}

/// <summary>
/// Approach clearance issued while the aircraft is still on a STAR en route to the
/// approach connecting fix. Activated when the aircraft reaches the connecting fix via
/// normal navigation. Analogous to DepartureClearanceInfo for pre-issued departure clearances.
/// </summary>
public sealed class PendingApproachInfo
{
    public required ApproachClearance Clearance { get; init; }
    public required RunwayInfo AssignedRunway { get; init; }

    /// <summary>
    /// The fix the approach's altitudes wait for: the STAR fix the approach joins, or the fix a later direct goes to. The
    /// approach's altitudes take effect once it is no longer on the route. Null on a clearance restored from a pre-V45
    /// snapshot, whose approach altitudes are in force while the clearance is pending.
    /// </summary>
    public required string? ConnectingFix { get; init; }

    /// <summary>
    /// The landing clearance issued while the approach is still held (a <c>CLAND</c> before the STAR route
    /// empties). It rides the pending clearance: <see cref="Commands.ApproachCommandHandler.ActivatePendingApproach"/>
    /// stamps it on the phase sequence when the approach activates, and whatever clears the pending approach drops it
    /// with it — a new CAPP, an intercept that takes over the approach (<c>JLOC</c> and friends), an airport change.
    /// A direct that only moves the connecting fix keeps it (<c>TryPreserveProcedure</c>'s rewrite of that fix carries
    /// it forward). Null when the controller issued none.
    /// </summary>
    public ClearanceType? LandingClearance { get; init; }

    public PendingApproachDto ToSnapshot() =>
        new()
        {
            Clearance = Clearance.ToSnapshot(),
            AssignedRunway = AssignedRunway.ToSnapshot(),
            ConnectingFix = ConnectingFix,
            LandingClearance = LandingClearance is { } landing ? (int)landing : null,
        };

    public static PendingApproachInfo FromSnapshot(PendingApproachDto dto) =>
        new()
        {
            Clearance = ApproachClearance.FromSnapshot(dto.Clearance),
            AssignedRunway = RunwayInfo.FromSnapshot(dto.AssignedRunway),
            ConnectingFix = dto.ConnectingFix,
            LandingClearance = dto.LandingClearance is { } landing ? (ClearanceType)landing : null,
        };
}

/// <summary>Holding pattern parameters extracted from a missed approach HA/HF/HM leg.</summary>
public sealed record MissedApproachHold(
    string FixName,
    double FixLat,
    double FixLon,
    int InboundCourse,
    double LegLength,
    bool IsMinuteBased,
    TurnDirection Direction
)
{
    public MissedApproachHoldDto ToSnapshot() =>
        new()
        {
            FixName = FixName,
            FixLat = FixLat,
            FixLon = FixLon,
            InboundCourse = InboundCourse,
            LegLength = LegLength,
            IsMinuteBased = IsMinuteBased,
            Direction = (int)Direction,
        };

    public static MissedApproachHold FromSnapshot(MissedApproachHoldDto dto) =>
        new(dto.FixName, dto.FixLat, dto.FixLon, dto.InboundCourse, dto.LegLength, dto.IsMinuteBased, (TurnDirection)dto.Direction);
}
