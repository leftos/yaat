using Microsoft.Extensions.Logging;
using Yaat.Sim.Commands;
using Yaat.Sim.Data;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Data.Vnas;
using Yaat.Sim.Pilot;
using Yaat.Sim.Simulation.Snapshots;

namespace Yaat.Sim.Phases.Approach;

/// <summary>
/// Flies the aircraft on its assigned intercept heading until it intercepts the
/// final approach course, then hands off to the phase after it: FinalApproachPhase, or, for a CAPP on a vector with a
/// crossing still ahead, the approach navigation to those fixes.
///
/// The phase anticipates the turn: it computes the aircraft's turn radius and
/// begins turning onto the FAC when the cross-track distance is within that
/// lead distance, provided the intercept angle is legal (≤ 30°, or ≤ 45° for a
/// helicopter — 7110.65 §5-9-2 TBL 5-9-1). This avoids lateral overshoot and lets
/// FinalApproachPhase begin glideslope descent immediately.
///
/// If the aircraft is still turning toward its assigned heading (intercept angle
/// not yet legal), the phase keeps checking each tick until either the angle
/// becomes legal or the aircraft crosses the centerline.
///
/// Legality is judged against the vector the controller assigned
/// (<see cref="AssignedInterceptHeading"/>, captured at install), not against the live
/// assigned heading: the clearance that installs this phase clears that heading.
///
/// The cut is measured against the final approach course and — only on a straight-in whose
/// course lies within <see cref="AlignedFinalToleranceDeg"/> of the runway number — against the
/// runway number as well, magnetic against magnetic, which forgives the magnetic variation baked
/// into the controller's vector. An offset final (LDA/SDF/localizer back-course) or an id with no
/// runway number is judged on the final approach course alone.
///
/// Bust-through: if the aircraft crosses the centerline with heading beyond that
/// category gate, the approach is cleared and the pilot reports passing through the
/// localizer on the frequency (solo) or to the instructor (RPO).
///
/// When <see cref="ForcedIntercept"/> is true (PTACF / CAPPF implied-PTAC), the
/// capture-angle gate is bypassed: the aircraft will capture the FAC at any
/// angle, overshoot laterally, and S-turn back under FinalApproachPhase control.
/// The approach clearance is preserved regardless of intercept geometry.
///
/// <see cref="RelaxedJoin"/> (JFAC / JLOC, and a CAPP on a usable vector) also bypasses the capture-angle gate, but it
/// is a relaxed armed join, not a forced/steered intercept: the aircraft keeps flying its
/// assigned vector (e.g. "FH 220, JLOC") and turns to join the localizer when it reaches it,
/// at whatever cut the vector produces — it never busts through. The 7110.65 §5-9-2
/// intercept-angle limits constrain the controller's vector ("judged by the controller"),
/// not this join, so a steeper cut is flown rather than refused. It is kept distinct from
/// <see cref="ForcedIntercept"/> so the glideslope-established gate stays scoped to PTACF.
///
/// Times out after <see cref="TimeoutSeconds"/> (<see cref="DefaultTimeoutSeconds"/> unless the install site predicts longer)
/// if the aircraft never reaches the centerline
/// (e.g., flying parallel). The approach is cleared the same way, but the pilot reports being
/// unable to intercept and asks for vectors — it never reached the course, so it cannot report
/// having passed through it.
/// </summary>
public sealed class InterceptCoursePhase : Phase
{
    private static readonly ILogger Log = SimLog.CreateLogger("InterceptCoursePhase");

    private const double AlreadyOnCourseThresholdNm = 0.15;
    private const double SpeedAnticipationThresholdNm = 2.0;

    /// <summary>
    /// The cut a vectored CAPP's join times its turn for (7110.65 TBL 5-9-1's 30-degree row): a steeper cut starts the turn late and
    /// overshoots. A YAAT judgement anchored to that row, not an FAA figure.
    /// </summary>
    internal const double CappedLeadCutDeg = 30.0;
    internal const double InterceptSpeedFasMultiplier = 1.3;

    /// <summary>How long an intercept is flown before the pilot gives up, unless the install site sets a longer one.</summary>
    public const double DefaultTimeoutSeconds = 180.0;

    /// <summary>
    /// How far the published final approach course may sit from the runway number before the runway
    /// number stops standing in for it. Within this, the approach is an aligned straight-in and a
    /// vector judged against the runway number is judged against the course; beyond it the final is
    /// offset (LDA/SDF/back-course) and only the course counts.
    /// </summary>
    private const double AlignedFinalToleranceDeg = 10.0;

    private double? _previousSignedCrossTrack;
    private bool _approachSpeedSet;

    /// <summary>Final approach course heading (true).</summary>
    public required TrueHeading FinalApproachCourse { get; init; }

    /// <summary>Runway threshold latitude (course target point).</summary>
    public required double ThresholdLat { get; init; }

    /// <summary>Runway threshold longitude (course target point).</summary>
    public required double ThresholdLon { get; init; }

    /// <summary>Approach procedure ID for notification messages.</summary>
    public string? ApproachId { get; init; }

    /// <summary>
    /// The controller's assigned magnetic heading at the moment the intercept was installed, or null
    /// when the aircraft was not on a vector. The install site captures it because an approach clearance
    /// nulls the aircraft's assigned heading when the approach takes over steering — the vector is gone
    /// from <c>Targets</c> by the first tick, and the runway-number leniency needs the angle the
    /// controller actually assigned.
    /// </summary>
    public required MagneticHeading? AssignedInterceptHeading { get; init; }

    /// <summary>
    /// When true, bypass the capture-angle gate: the aircraft captures the FAC at
    /// any intercept angle instead of busting through the localizer. Set by PTACF and
    /// by the implied-PTAC branch of CAPPF.
    /// </summary>
    public bool ForcedIntercept { get; init; }

    /// <summary>
    /// When true (JFAC / JLOC, and a CAPP on a usable vector, one meeting the final at 90 degrees or less), bypass the
    /// capture-angle gate the same way
    /// <see cref="ForcedIntercept"/> does — a relaxed armed join: the aircraft flies its
    /// assigned vector and joins the localizer/FAC when it intercepts, at any cut, never
    /// reporting passing through it. Kept separate from <see cref="ForcedIntercept"/>
    /// because this join does NOT authorize the glideslope-established bypass: it holds the
    /// assigned altitude until CAPP and must be laterally established before descending.
    /// </summary>
    public bool RelaxedJoin { get; init; }

    /// <summary>
    /// When true (a CAPP's relaxed join on a usable vector only, never a JFAC/JLOC or a visual join), the capture arms the final
    /// approach's overshoot report (<see cref="Tower.FinalApproachPhase.ArmOvershootReport"/>): the pilot says once that the join went
    /// through the localizer when the overshoot passes full-scale deflection.
    /// </summary>
    public bool ReportsOvershoot { get; init; }

    /// <summary>
    /// Seconds after which the pilot, never having reached the centerline, asks for vectors. A visual join, a CAPP on a vector,
    /// a PTAC and a JLOC/JFAC set the predicted time to the centerline plus a margin, never under
    /// <see cref="DefaultTimeoutSeconds"/>; every other intercept keeps the default.
    /// </summary>
    public double TimeoutSeconds { get; init; } = DefaultTimeoutSeconds;

    /// <summary>
    /// A visual approach's join onto the runway's final: on a timeout the pilot asks to join the final, not the localizer.
    /// </summary>
    public bool VisualJoin { get; init; }

    public override string Name => "InterceptCourse";

    /// <inheritdoc/>
    public override bool CanSuspendForBoundaryHold(PhaseContext ctx) => true;

    /// <summary>
    /// A restart copy with the same course, threshold and intercept clearance: a fresh intercept from the new position, with no
    /// cross-track history and the approach speed not yet set.
    /// </summary>
    public override HoldResume ResumeAfterBoundaryHold(PhaseContext ctx) =>
        HoldResume.RestartWith(
            new InterceptCoursePhase
            {
                FinalApproachCourse = FinalApproachCourse,
                ThresholdLat = ThresholdLat,
                ThresholdLon = ThresholdLon,
                ApproachId = ApproachId,
                AssignedInterceptHeading = AssignedInterceptHeading,
                ForcedIntercept = ForcedIntercept,
                RelaxedJoin = RelaxedJoin,
                ReportsOvershoot = ReportsOvershoot,
                TimeoutSeconds = TimeoutSeconds,
                VisualJoin = VisualJoin,
            }
        );

    // Aircraft continues on its current heading — no target change.
    // Approach speed set by the phase that follows: FinalApproachPhase, or, for a CAPP on a vector with a crossing still
    // ahead, the approach navigation to those fixes.
    public override void OnStart(PhaseContext ctx) =>
        Log.InterceptCourseStartedHdgCourse(ctx.Aircraft.Callsign, ctx.Aircraft.TrueHeading.Degrees, FinalApproachCourse.Degrees);

    public override bool OnTick(PhaseContext ctx)
    {
        // Lead lifecycle watchdog — see ApproachNavigationPhase.OnTick. Normally a new
        // approach clearance clears any follow, but restored or hand-authored state can
        // carry one onto an intercept; the same lost-lead event must behave the same
        // here as on any other approach segment. Bails out when a cancel replaced or
        // cleared the phase list mid-tick. A lead that landed ends the spacing on it too.
        if (
            AirborneFollowHelper.CheckLeadLifecycleRestoringSpacing(
                ctx,
                _approachSpeedSet ? Math.Min(SpacingCeilingKts(ctx), ctx.Targets.TargetSpeed ?? ctx.Aircraft.IndicatedAirspeed) : null,
                DistanceToThresholdNm(ctx)
            )
        )
        {
            return false;
        }

        // When ForcedIntercept (PTACF) or RelaxedJoin (JFAC/JLOC) is set, the capture-angle
        // gate is effectively unbounded (180° is the theoretical maximum between two headings).
        // The bust-through branch at the centerline-crossing check becomes unreachable, so the
        // aircraft always joins the localizer regardless of how steep the cut is.
        double maxAlignmentDeg = (ForcedIntercept || RelaxedJoin) ? 180.0 : InterceptAngleLimits.BeyondGateAngleForCategory(ctx.Category);

        // For parallel-offset approaches the FAC line does not pass through the runway
        // threshold, so we measure cross-track against the published anchor (e.g. the LDA's
        // displaced MAP fix) when the active clearance carries one. For ordinary approaches
        // the anchor is null and we fall back to the threshold, matching pre-anchor behaviour.
        ApproachClearance? clearance = ctx.Aircraft.Phases?.ActiveApproach;
        double anchorLat = clearance?.FinalApproachAnchorLat ?? ThresholdLat;
        double anchorLon = clearance?.FinalApproachAnchorLon ?? ThresholdLon;

        double signedCrossTrack = GeoMath.SignedCrossTrackDistanceNm(ctx.Aircraft.Position, new LatLon(anchorLat, anchorLon), FinalApproachCourse);

        double crossTrack = Math.Abs(signedCrossTrack);
        TrueHeading aircraftHeading = ctx.Aircraft.TrueHeading;

        // Speed anticipation: decelerate to intercept speed as the aircraft nears the
        // localizer. At 250kts the turn radius is large, causing overshoot. Target 1.3× FAS
        // (not FAS itself — that's too slow this far from the threshold). FAS is set later
        // by FinalApproachPhase when the aircraft is closer in.
        // A lateral-only clearance (JFAC/JLOC) authorizes joining the course and nothing else: the aircraft keeps its
        // assigned speed and any STAR crossing-speed ceiling until CAPP upgrades it. Anticipating the approach speed
        // here would slow it ~70 kt below what it was told to fly, and FinalApproachPhase's lateral-only branch never
        // re-targets speed, so it would then hold that speed indefinitely awaiting the clearance.
        if (
            (crossTrack < SpeedAnticipationThresholdNm)
            && !_approachSpeedSet
            && !ctx.Targets.HasExplicitSpeedCommand
            && clearance is not { LateralInterceptOnly: true }
        )
        {
            // Only ever a slowdown: once an approach clearance has released an assigned speed (7110.65 5-7-1.d), the
            // pilot makes their own adjustments to complete the approach (AIM 4-4-12.g), which never means speeding a
            // slowed aircraft back up to 1.3 x FAS; an aircraft faster than 1.3 x FAS still slows to it. The spacing
            // restore a lead's landing can trigger (AirborneFollowHelper.CheckLeadLifecycleRestoringSpacing) is capped at
            // the speed the follower already flies, so it never raises it either.
            double fas = AircraftPerformance.ApproachSpeed(ctx.AircraftType, ctx.Category);
            double anticipationSpeed = fas * InterceptSpeedFasMultiplier;
            double interceptSpeed = Math.Min(ctx.Targets.TargetSpeed ?? ctx.Aircraft.IndicatedAirspeed, anticipationSpeed);
            ctx.Targets.TargetSpeed = interceptSpeed;
            _approachSpeedSet = true;
            if (Log.IsEnabled(LogLevel.Debug))
            {
                Log.InterceptCourseKts13FASIAS(
                    ctx.Aircraft.Callsign,
                    interceptSpeed < ctx.Aircraft.IndicatedAirspeed ? "slowing to" : "holding",
                    interceptSpeed,
                    anticipationSpeed,
                    ctx.Aircraft.IndicatedAirspeed,
                    crossTrack
                );
            }
        }

        ApplyPreFinalSpacing(ctx, crossTrack);

        // Already on the centerline with heading roughly aligned — complete immediately. Not for a vectored CAPP cutting steeper
        // than CappedLeadCutDeg: it turns at its capped lead, which for a slow aircraft lies inside this band, so capturing here
        // would start the turn early and fly out the overshoot the join is meant to show.
        bool cappedJoin = IsCappedJoin(ReportsOvershoot, aircraftHeading.SignedAngleTo(FinalApproachCourse));
        if (
            !cappedJoin
            && (crossTrack < AlreadyOnCourseThresholdNm)
            && (ComputeEffectiveHeadingDiff(ctx, ctx.Aircraft.TrueHeading) <= maxAlignmentDeg)
        )
        {
            return Capture(ctx, aircraftHeading, signedCrossTrack, "already on course");
        }

        // Anticipation: compute the turn radius and begin turning before crossing the
        // centerline. This prevents overshoot and lets FinalApproachPhase start GS descent
        // immediately. Lead = turn radius GS / (turnRate × 20π) in nm, plus under the ramp turn
        // model the roll-in lead's cross-track component L × sin(theta) (TurnShape.InterceptLeadNm).
        // Check current heading diff first. If that's > 30° (can happen due to magnetic
        // variation), also check the assigned heading vs the runway number — but only once the
        // aircraft has settled onto its assigned heading (within 5°), and only on an aligned final.
        // This handles cases like 150° mag for rwy 12: true heading ~163° vs FAC 130° = 33° (fails),
        // but assigned 150° vs rwy 120° = 30° (passes, and the aircraft is on the heading the
        // controller gave).
        double turnRate = ctx.Aircraft.Targets.TurnRateOverride ?? AircraftPerformance.TurnRate(ctx.AircraftType, ctx.Category);
        double leadDistNm = CaptureLeadNm(
            TurnLeadInput.Of(ctx.Aircraft, aircraftHeading.SignedAngleTo(FinalApproachCourse), turnRate, ctx.Category, ctx.TurnModel),
            ReportsOvershoot
        );

        if (crossTrack <= leadDistNm)
        {
            double currentDiff = ComputeCurrentHeadingDiff(ctx);
            bool legalIntercept = currentDiff <= maxAlignmentDeg;

            // If current true heading diff fails, check assigned magnetic heading against the
            // runway number — but only when the aircraft has actually reached it (not mid-turn).
            if (!legalIntercept && (AssignedInterceptHeading is { } assignedHdg) && (AlignedRunwayNumberHeading(ctx) is { } rwyMag))
            {
                TrueHeading assignedTrue = assignedHdg.ToTrue(ctx.Aircraft.Declination);
                bool onAssignedHeading = aircraftHeading.AbsAngleTo(assignedTrue) < 5.0;
                if (onAssignedHeading)
                {
                    legalIntercept = assignedHdg.AbsAngleTo(rwyMag) <= maxAlignmentDeg;
                }
            }

            if (legalIntercept)
            {
                return Capture(ctx, aircraftHeading, signedCrossTrack, $"anticipated (lead={leadDistNm:F2}nm)");
            }
        }

        // Check for actual centerline crossing (sign flip).
        if (_previousSignedCrossTrack is { } prev)
        {
            bool signFlipped = ((prev > 0) && (signedCrossTrack <= 0)) || ((prev < 0) && (signedCrossTrack >= 0));
            if (signFlipped)
            {
                double effectiveDiff = ComputeEffectiveHeadingDiff(ctx, ctx.Aircraft.TrueHeading);
                if (effectiveDiff <= maxAlignmentDeg)
                {
                    return Capture(ctx, aircraftHeading, signedCrossTrack, "centerline crossing");
                }

                // Bust-through: heading too far off to capture
                double headingDiff = aircraftHeading.AbsAngleTo(FinalApproachCourse);
                string runwayDiffText = AlignedRunwayNumberHeading(ctx) is { } rwyMag
                    ? $"{ctx.Aircraft.MagneticHeading.AbsAngleTo(rwyMag):F1}°"
                    : "n/a";
                Log.InterceptCourseBustThroughDetectedHdgDiffFac(
                    ctx.Aircraft.Callsign,
                    effectiveDiff,
                    headingDiff,
                    runwayDiffText,
                    prev,
                    signedCrossTrack
                );
                HandleBustThrough(ctx);
                return true;
            }
        }

        _previousSignedCrossTrack = signedCrossTrack;

        // Safety timeout
        if (ElapsedSeconds >= TimeoutSeconds)
        {
            Log.InterceptCourseTimeoutAfterSNeverCaptured(ctx.Aircraft.Callsign, ElapsedSeconds);
            HandleInterceptTimeout(ctx);
            return true;
        }

        return false;
    }

    /// <summary>
    /// The cross-track distance at which the turn onto the course starts: a vectored CAPP's join (<paramref name="reportsOvershoot"/>)
    /// cutting the course at more than <see cref="CappedLeadCutDeg"/> times its turn for that cut
    /// (<see cref="TurnShape.CappedInterceptLeadNm"/>), so it goes through the course and corrects back; every other turn rolls out
    /// on the course (<see cref="TurnShape.InterceptLeadNm"/>).
    /// </summary>
    private static double CaptureLeadNm(TurnLeadInput turn, bool reportsOvershoot) =>
        IsCappedJoin(reportsOvershoot, turn.TurnDeg) ? TurnShape.CappedInterceptLeadNm(turn, CappedLeadCutDeg) : TurnShape.InterceptLeadNm(turn);

    /// <summary>
    /// A vectored CAPP's join (<paramref name="reportsOvershoot"/>) whose turn onto the course (<paramref name="turnDeg"/>, signed)
    /// is steeper than <see cref="CappedLeadCutDeg"/>: it turns at the capped lead, and the "already on course" band never captures it.
    /// </summary>
    private static bool IsCappedJoin(bool reportsOvershoot, double turnDeg) => reportsOvershoot && (Math.Abs(turnDeg) > CappedLeadCutDeg);

    /// <summary>
    /// A follower joining the course (inside <see cref="SpeedAnticipationThresholdNm"/>, once the intercept speed is set)
    /// spaces on its lead by slowing from the intercept speed toward its approach speed.
    /// </summary>
    private void ApplyPreFinalSpacing(PhaseContext ctx, double crossTrackNm)
    {
        if (_approachSpeedSet && (crossTrackNm < SpeedAnticipationThresholdNm) && AirborneFollowHelper.MaySpaceBeforeFinal(ctx))
        {
            double floorKts = AirborneFollowHelper.PreFinalSpacingFloorKts(ctx);
            AirborneFollowHelper.ApplyPreFinalSpacing(ctx, SpacingCeilingKts(ctx), floorKts, DistanceToThresholdNm(ctx));
        }
    }

    /// <summary>The intercept speed, 1.3 × the bare approach speed: the most a follower's spacing lets it fly here.</summary>
    private static double SpacingCeilingKts(PhaseContext ctx) =>
        AircraftPerformance.ApproachSpeed(ctx.AircraftType, ctx.Category) * InterceptSpeedFasMultiplier;

    private double DistanceToThresholdNm(PhaseContext ctx) => GeoMath.DistanceNm(ctx.Aircraft.Position, new LatLon(ThresholdLat, ThresholdLon));

    /// <summary>
    /// Heading diff using current aircraft heading only — for anticipation decisions
    /// where the aircraft must actually be on a legal intercept heading. The true heading
    /// is measured against the final approach course; the magnetic heading against the
    /// runway number, when that is an aligned straight-in.
    /// </summary>
    private double ComputeCurrentHeadingDiff(PhaseContext ctx)
    {
        double headingDiff = ctx.Aircraft.TrueHeading.AbsAngleTo(FinalApproachCourse);
        if (AlignedRunwayNumberHeading(ctx) is not { } rwyMag)
        {
            return headingDiff;
        }

        return Math.Min(headingDiff, ctx.Aircraft.MagneticHeading.AbsAngleTo(rwyMag));
    }

    /// <summary>
    /// Computes the effective heading diff for capture/bust-through decisions at crossing, for
    /// <paramref name="trueHeading"/>. Takes the minimum of: that heading vs the final approach course,
    /// that heading in magnetic vs the runway number, and the controller's assigned magnetic heading vs
    /// the runway number. The two runway-number terms apply only on an aligned straight-in (see
    /// <see cref="AlignedRunwayNumberHeading(PhaseContext)"/>); on an offset final the course is the only measure.
    /// The approach grade judges the capture's angle by the same rule (see <see cref="Capture"/>).
    /// </summary>
    private double ComputeEffectiveHeadingDiff(PhaseContext ctx, TrueHeading trueHeading)
    {
        double effectiveDiff = trueHeading.AbsAngleTo(FinalApproachCourse);
        if (AlignedRunwayNumberHeading(ctx) is not { } rwyMag)
        {
            return effectiveDiff;
        }

        effectiveDiff = Math.Min(effectiveDiff, trueHeading.ToMagnetic(ctx.Aircraft.Declination).AbsAngleTo(rwyMag));

        // Also check controller's intended intercept angle: assigned magnetic heading
        // vs runway-number heading (both magnetic). Accounts for magnetic variation.
        if (AssignedInterceptHeading is { } assignedHdg)
        {
            effectiveDiff = Math.Min(effectiveDiff, assignedHdg.AbsAngleTo(rwyMag));
        }

        return effectiveDiff;
    }

    private bool Capture(PhaseContext ctx, TrueHeading aircraftHeading, double signedCrossTrack, string reason)
    {
        double crossTrack = Math.Abs(signedCrossTrack);
        ctx.Targets.TargetTrueHeading = FinalApproachCourse;
        ctx.Targets.AssignedMagneticHeading = null;
        ctx.Targets.PreferredTurnDirection = null;
        ctx.Targets.NavigationRoute.Clear();

        // Record the capture distance for approach scoring and check intercept legality
        // at the actual capture point (not at FinalApproachPhase's stricter establishment).
        if (ctx.Aircraft.Phases?.ActiveApproach is { } clearance)
        {
            double captureDistNm = GeoMath.DistanceNm(ctx.Aircraft.Position, new LatLon(ThresholdLat, ThresholdLon));
            clearance.InterceptCaptureDistanceNm = captureDistNm;
            clearance.InterceptCaptureAngleDeg = aircraftHeading.AbsAngleTo(FinalApproachCourse);
            // The grade judges the angle by the capture's own rule, and a JFAC/JLOC join captured with no approach clearance in
            // force (a CAPP clears LateralInterceptOnly) not at all.
            bool joinWithoutClearance = RelaxedJoin && clearance.LateralInterceptOnly;
            clearance.InterceptCaptureJudgedAngleDeg = ComputeEffectiveHeadingDiff(ctx, aircraftHeading);
            clearance.InterceptCapturedOnJoin = joinWithoutClearance;
            // Only a PTACF forced intercept bypasses the glideslope-established gate. A relaxed
            // JFAC/JLOC join captures at any angle too, but must hold altitude until established.
            clearance.ForcedInterceptCapture = ForcedIntercept;
            RecordInterceptAltitude(ctx, clearance, captureDistNm);

            // A JFAC/JLOC join with no approach clearance in force has no legal limits to warn about.
            if (!joinWithoutClearance)
            {
                CheckInterceptLegality(ctx, clearance, captureDistNm);
            }
        }

        if (ReportsOvershoot)
        {
            ArmFinalOvershootReport(ctx, signedCrossTrack);
        }

        double headingDiff = aircraftHeading.AbsAngleTo(FinalApproachCourse);
        double gateDeg = InterceptAngleLimits.BeyondGateAngleForCategory(ctx.Category);
        if ((ForcedIntercept || RelaxedJoin) && headingDiff > gateDeg)
        {
            Log.InterceptCourseForcedCaptureHdgDiffExpectLateral(ctx.Aircraft.Callsign, reason, headingDiff, gateDeg);
        }
        else
        {
            Log.InterceptCourseCapturedHdgDiffCrossTrackNm(ctx.Aircraft.Callsign, reason, headingDiff, crossTrack);
        }
        return true;
    }

    /// <summary>
    /// Arms the final approach's overshoot report with the side of the course the join came from: the side of the last tick
    /// before the capture (a capture at the centerline crossing has already flipped sides), else of this one.
    /// </summary>
    private void ArmFinalOvershootReport(PhaseContext ctx, double signedCrossTrack)
    {
        int fromSide = Math.Sign(_previousSignedCrossTrack ?? signedCrossTrack);
        ctx.Aircraft.Phases?.Phases.OfType<Tower.FinalApproachPhase>().FirstOrDefault()?.ArmOvershootReport(fromSide);
    }

    /// <summary>
    /// Records the altitude at the capture against the category's glideslope <paramref name="captureDistNm"/> from the threshold,
    /// and the chart's minimum glideslope intercept altitude, for the approach grade (7110.65 5-9-1: not above the glideslope,
    /// not below the minimum glideslope intercept altitude). Recorded on every capture; the grade decides what it judges.
    /// </summary>
    private static void RecordInterceptAltitude(PhaseContext ctx, ApproachClearance clearance, double captureDistNm)
    {
        if (ctx.Runway is not { } runway)
        {
            clearance.InterceptCaptureAltitudeFt = null;
            clearance.InterceptCaptureGsDeviationFt = null;
            clearance.InterceptCaptureMinGsInterceptFt = null;
            return;
        }

        double gsAltitude = GlideSlopeGeometry.AltitudeAtDistance(captureDistNm, runway.ElevationFt, ctx.Category);
        clearance.InterceptCaptureAltitudeFt = ctx.Aircraft.Altitude;
        clearance.InterceptCaptureGsDeviationFt = ctx.Aircraft.Altitude - gsAltitude;
        // A clearance with no procedure of its own (an approach nav data does not have) reads it from the database.
        CifpApproachProcedure? procedure =
            clearance.Procedure ?? NavigationDatabase.Instance.GetApproach(clearance.AirportCode, clearance.ApproachId);
        clearance.InterceptCaptureMinGsInterceptFt = MinGlideSlopeInterceptAltitudeFt(procedure);
        if (
            Tower.FinalApproachPhase.HasGlideslope(clearance.ApproachId)
            && (clearance.InterceptCaptureMinGsInterceptFt is null)
            && Log.IsEnabled(LogLevel.Debug)
        )
        {
            Log.InterceptCourseNoGlideslopeInterceptAltitudeFor(ctx.Aircraft.Callsign, clearance.ApproachId);
        }
    }

    /// <summary>
    /// The chart's minimum glideslope intercept altitude: the second altitude (ARINC 424 codes I and J carry the glideslope
    /// intercept altitude there) of the first common leg whose restriction is a glideslope intercept; null with none.
    /// </summary>
    private static double? MinGlideSlopeInterceptAltitudeFt(CifpApproachProcedure? procedure) =>
        procedure
            ?.CommonLegs.FirstOrDefault(l => l.Altitude is { Type: CifpAltitudeRestrictionType.GlideSlopeIntercept, Altitude2Ft: not null })
            ?.Altitude?.Altitude2Ft;

    private static void CheckInterceptLegality(PhaseContext ctx, ApproachClearance clearance, double captureDistNm)
    {
        // VFR and visual approaches are not subject to 7110.65 §5-9-1
        if (ctx.Aircraft.FlightPlan.IsVfr)
        {
            return;
        }

        bool isVisualApproach = clearance.ApproachId.StartsWith("VIS", StringComparison.Ordinal);
        if (isVisualApproach)
        {
            return;
        }

        // Pattern traffic is not vectored — skip intercept legality
        bool isPatternTraffic = ctx.Aircraft.Phases?.TrafficDirection is not null;
        if (isPatternTraffic)
        {
            return;
        }

        RunwayInfo? runway = ctx.Aircraft.Phases?.AssignedRunway;
        if (runway is null)
        {
            return;
        }

        double minIntercept = ApproachGateDatabase.GetMinInterceptDistanceNm(
            runway.AirportId,
            runway.Designator,
            LandingThreshold.DisplacementFt(runway, ctx.GroundLayout) / GeoMath.FeetPerNm
        );

        if (captureDistNm < minIntercept)
        {
            ctx.Aircraft.PendingWarnings.Add(
                $"Illegal intercept: turned on final {captureDistNm:F1}nm " + $"from threshold (min {minIntercept:F1}nm) " + "[7110.65 §5-9-1]"
            );
        }
    }

    /// <summary>
    /// Derives the runway-number heading from the <see cref="ApproachId"/>. Runway numbers are
    /// magnetic by definition: "I12" → 120° magnetic, "ILS28R" → 280°, "L04L" → 40°, "I29RY" → 290°.
    /// Null when the id carries no parseable runway number (a circling approach such as "VDM-A", or
    /// an unprefixed id).
    /// </summary>
    private static MagneticHeading? RunwayNumberHeading(string? approachId)
    {
        if (approachId is null || RunwayIdentifier.FromApproachId(approachId) is not { } designator)
        {
            return null;
        }

        string digits = designator.TrimEnd('L', 'R', 'C');
        if (int.TryParse(digits, out int rwyNum) && (rwyNum >= 1) && (rwyNum <= 36))
        {
            return new MagneticHeading(rwyNum * 10.0);
        }

        return null;
    }

    /// <summary>
    /// The runway-number heading when it stands in for the final approach course — i.e. the course is
    /// within <see cref="AlignedFinalToleranceDeg"/> of it, so the approach is an aligned straight-in.
    /// Null on an offset final (LDA/SDF/localizer back-course), where the runway number says nothing
    /// about the course the aircraft must intercept, and null when the id carries no runway number.
    /// </summary>
    private MagneticHeading? AlignedRunwayNumberHeading(PhaseContext ctx) =>
        AlignedRunwayNumberHeading(ApproachId, FinalApproachCourse, ctx.Aircraft.Declination);

    /// <summary>
    /// <see cref="AlignedRunwayNumberHeading(PhaseContext)"/> for <paramref name="approachId"/> onto <paramref name="finalCourse"/>
    /// at <paramref name="declination"/>: the runway-number heading when the course is an aligned straight-in, else null.
    /// </summary>
    internal static MagneticHeading? AlignedRunwayNumberHeading(string? approachId, TrueHeading finalCourse, double declination)
    {
        if (RunwayNumberHeading(approachId) is not { } rwyMag)
        {
            return null;
        }

        MagneticHeading facMag = finalCourse.ToMagnetic(declination);
        return facMag.AbsAngleTo(rwyMag) <= AlignedFinalToleranceDeg ? rwyMag : null;
    }

    private void HandleBustThrough(PhaseContext ctx)
    {
        string label = ApproachId ?? "approach";
        PilotSpeechText text = Pilot.PilotResponder.BuildUnable(ctx.Aircraft, "passing through the localizer") with
        {
            RpoTerminal = $"unable, passing through the localizer — {label}.",
        };
        RefuseIntercept(ctx, text);
    }

    /// <summary>
    /// The assigned vector never brought the aircraft to the course (it flew parallel or diverging),
    /// so the pilot asks for a new one instead of reporting a position it never reached.
    /// </summary>
    private void HandleInterceptTimeout(PhaseContext ctx)
    {
        string label = ApproachId ?? "approach";
        PilotSpeechText text;
        if (VisualJoin && (ctx.Aircraft.Phases?.AssignedRunway?.Designator is { } runway))
        {
            PilotSpeechText join = Pilot.PilotResponder.BuildUnableToJoinFinalRequestVectors(ctx.Aircraft, runway);
            text = join with { RpoTerminal = $"{join.Terminal.TrimEnd('.')} — {label}." };
        }
        else
        {
            text = Pilot.PilotResponder.BuildUnableToInterceptRequestVectors(ctx.Aircraft) with
            {
                RpoTerminal = $"unable to intercept the localizer, request vectors — {label}.",
            };
        }

        RefuseIntercept(ctx, text);
    }

    /// <summary>
    /// Transmits the pilot's refusal of the intercept and ends the approach: the remaining approach
    /// phases and the clearance are dropped, so the aircraft holds its last heading and altitude
    /// until the controller vectors it again.
    /// </summary>
    private static void RefuseIntercept(PhaseContext ctx, Pilot.PilotSpeechText text)
    {
        // A refusal to fly the intercept is a pilot transmission like any other: the student hears it
        // in solo mode when the pilot is on their frequency, and in RPO the instructor sees the green pilot-speech line (callsign, no
        // procedure id) when RpoShowPilotSpeech is on, or the amber line when it is off — that one
        // carries the procedure id as an RPO-only diagnostic (a real crew would not read the procedure
        // id back on an unable call).
        Pilot.PilotResponder.RouteByTunedPosition(ctx.Aircraft, Pilot.PilotReportRouting.From(ctx), text);

        // Clear remaining approach phases and approach clearance
        ctx.Aircraft.Phases?.Clear(ctx);
        ctx.Aircraft.Phases?.ActiveApproach = null;
    }

    public override CommandAcceptance CanAcceptCommand(CanonicalCommandType cmd)
    {
        // Speed/altitude adjust targets without leaving the approach; landing and option
        // clearances and runway exits only set what happens at the runway.
        if (IsAdditiveAirborneAdjustment(cmd) || IsLandingClearanceOrExitCommand(cmd))
        {
            return CommandAcceptance.Allowed;
        }

        return cmd switch
        {
            CanonicalCommandType.GoAround => CommandAcceptance.Allowed,
            // FOLLOW is routed by the dispatcher: it keeps the approach and only records the lead, or replaces
            // the phase list itself for a re-sequence; clearing the phase first would drop the approach.
            CanonicalCommandType.Follow => CommandAcceptance.Allowed,
            CanonicalCommandType.OnCourse => OnCourseOnApproach,
            // Everything else (heading, direct-to, etc.) takes the aircraft off the approach
            _ => CommandAcceptance.ClearsPhase,
        };
    }

    public override PhaseDto ToSnapshot() =>
        new InterceptCoursePhaseDto
        {
            Status = (int)Status,
            ElapsedSeconds = ElapsedSeconds,
            Requirements = Requirements.Count > 0 ? [.. Requirements.Select(r => r.ToSnapshot())] : null,
            FinalApproachCourseDeg = FinalApproachCourse.Degrees,
            ThresholdLat = ThresholdLat,
            ThresholdLon = ThresholdLon,
            ApproachId = ApproachId,
            AssignedInterceptHeadingDeg = AssignedInterceptHeading?.Degrees,
            PreviousSignedCrossTrack = _previousSignedCrossTrack,
            ApproachSpeedSet = _approachSpeedSet,
            ForcedIntercept = ForcedIntercept,
            RelaxedJoin = RelaxedJoin,
            ReportsOvershoot = ReportsOvershoot ? true : null,
            TimeoutSeconds = TimeoutSeconds == DefaultTimeoutSeconds ? null : TimeoutSeconds,
            VisualJoin = VisualJoin ? true : null,
        };

    public static InterceptCoursePhase FromSnapshot(InterceptCoursePhaseDto dto)
    {
        var phase = new InterceptCoursePhase
        {
            FinalApproachCourse = TrueHeading.FromSnapshot(dto.FinalApproachCourseDeg),
            ThresholdLat = dto.ThresholdLat,
            ThresholdLon = dto.ThresholdLon,
            ApproachId = dto.ApproachId,
            AssignedInterceptHeading = dto.AssignedInterceptHeadingDeg is { } hdg ? new MagneticHeading(hdg) : null,
            ForcedIntercept = dto.ForcedIntercept,
            RelaxedJoin = dto.RelaxedJoin,
            ReportsOvershoot = dto.ReportsOvershoot ?? false,
            TimeoutSeconds = dto.TimeoutSeconds ?? DefaultTimeoutSeconds,
            VisualJoin = dto.VisualJoin ?? false,
            Status = (PhaseStatus)dto.Status,
            ElapsedSeconds = dto.ElapsedSeconds,
            _previousSignedCrossTrack = dto.PreviousSignedCrossTrack,
            _approachSpeedSet = dto.ApproachSpeedSet,
        };
        return phase;
    }

    protected override List<ClearanceRequirement> CreateRequirements() => [];
}

internal static partial class InterceptCoursePhaseLog
{
    [LoggerMessage(Level = LogLevel.Debug, Message = "[InterceptCourse] {Callsign}: started, hdg={Hdg:F0}, course={Crs:F0}")]
    internal static partial void InterceptCourseStartedHdgCourse(this ILogger logger, string callsign, double hdg, double crs);

    [LoggerMessage(
        Level = LogLevel.Debug,
        Message = "[InterceptCourse] {Callsign}: {Action} {Spd:F0}kts (1.3×FAS {Anticipation:F0}, IAS {Ias:F0}, crossTrack={XT:F1}nm)"
    )]
    internal static partial void InterceptCourseKts13FASIAS(
        this ILogger logger,
        string callsign,
        string action,
        double spd,
        double anticipation,
        double ias,
        double xT
    );

    [LoggerMessage(
        Level = LogLevel.Information,
        Message = "[InterceptCourse] {Callsign}: bust-through detected — hdgDiff={HD:F1}° (fac={FacDiff:F1}°, rwy={RwyDiff}), "
            + "crossTrack flipped {Prev:F3}→{Now:F3}"
    )]
    internal static partial void InterceptCourseBustThroughDetectedHdgDiffFac(
        this ILogger logger,
        string callsign,
        double hD,
        double facDiff,
        string rwyDiff,
        double prev,
        double now
    );

    [LoggerMessage(Level = LogLevel.Information, Message = "[InterceptCourse] {Callsign}: timeout after {Elapsed:F0}s — never captured course")]
    internal static partial void InterceptCourseTimeoutAfterSNeverCaptured(this ILogger logger, string callsign, double elapsed);

    [LoggerMessage(
        Level = LogLevel.Information,
        Message = "[InterceptCourse] {Callsign}: forced capture ({Reason}) — hdgDiff={HD:F1}° > {Gate:F0}°, expect lateral overshoot "
            + "and S-turn recovery"
    )]
    internal static partial void InterceptCourseForcedCaptureHdgDiffExpectLateral(
        this ILogger logger,
        string callsign,
        string reason,
        double hD,
        double gate
    );

    [LoggerMessage(Level = LogLevel.Debug, Message = "[InterceptCourse] {Callsign}: captured ({Reason}) — hdgDiff={HD:F1}°, crossTrack={XT:F3}nm")]
    internal static partial void InterceptCourseCapturedHdgDiffCrossTrackNm(
        this ILogger logger,
        string callsign,
        string reason,
        double hD,
        double xT
    );

    [LoggerMessage(
        Level = LogLevel.Debug,
        Message = "[InterceptCourse] {Callsign}: no glideslope intercept altitude for {Approach}; the intercept's below side is not graded"
    )]
    internal static partial void InterceptCourseNoGlideslopeInterceptAltitudeFor(this ILogger logger, string callsign, string approach);
}
