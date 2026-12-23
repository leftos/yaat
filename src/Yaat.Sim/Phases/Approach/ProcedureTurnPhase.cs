using Microsoft.Extensions.Logging;
using Yaat.Sim.Commands;
using Yaat.Sim.Simulation.Snapshots;

namespace Yaat.Sim.Phases.Approach;

/// <summary>
/// AIM 5-4-9 procedure turn course reversal anchored at a published fix.
///
/// Six-state machine:
///   1. NavigateToFix    — fly direct to anchor fix.
///   2. Outbound         — after crossing fix, fly outbound radial (FAC + 180°).
///   3. TurnToPtOutbound — turn to the published 45°-offset PT heading.
///   4. PtOutbound       — fly the 45° leg until distance / time / altitude gate met.
///   5. TurnToInbound    — turn onto the reciprocal of the PT heading: 180° in OneEightyTurnDirection from the 45° leg or
///                         the timer, or about 225° toward the barb side when the distance cap is reached on the
///                         outbound radial (AIM 5-4-9.a.1 keeps the reversal on the manoeuvring side).
///   6. InterceptInbound — steer onto the inbound course line through the fix (≤45° cut, <see cref="CourseLineSteering"/>);
///                         complete when established on it.
///
/// Constructed from a CIFP PI leg in <see cref="ApproachCommandHandler"/>.
/// </summary>
public sealed class ProcedureTurnPhase : Phase
{
    private static readonly ILogger Log = SimLog.CreateLogger("ProcedureTurnPhase");

    private const double ArrivalNm = 0.5;
    private const double HeadingToleranceDeg = 5.0;
    private const double InterceptToleranceDeg = 5.0;
    private const double DefaultPtOutboundSeconds = 60.0;
    private const double MinOutboundSeparationNm = 1.0;

    // AIM 5-4-9 max PT IAS (200 KIAS — protects PT-area airspace).
    internal const double MaxPtIasKts = 200.0;

    // Reserve nm to start the turn back inbound before the published distance cap so the
    // turn radius itself stays inside protected airspace.
    internal const double TurnRadiusReserveNm = 2.0;

    // Established inbound: within this angular deviation of the inbound course as seen from the fix,
    // or within this cross-track distance of it (the angular band collapses close to the fix).
    private const double InterceptAngularToleranceDeg = 5.0;
    private const double InterceptLateralToleranceNm = 0.3;

    public required string FixName { get; init; }
    public required double FixLat { get; init; }
    public required double FixLon { get; init; }

    /// <summary>Course of the leg inbound to the fix (true degrees). Aircraft re-establishes here at end.</summary>
    public required double InboundCourseDeg { get; init; }

    /// <summary>Published 45°-offset PT outbound heading (true degrees) — the heading flown on the 45° leg.</summary>
    public required double PtOutboundCourseDeg { get; init; }

    /// <summary>Maximum distance from fix at which to begin the turn back inbound (CIFP LegDistanceNm; typically 10 nm).</summary>
    public required double MaxOutboundDistanceNm { get; init; }

    /// <summary>Direction of the 180° turn back to inbound (CIFP TurnDirection on the PI leg).</summary>
    public required TurnDirection OneEightyTurnDirection { get; init; }

    /// <summary>Minimum altitude during the PT (typically the AtOrAbove constraint on the PI leg).</summary>
    public required int MinAltitudeFt { get; init; }

    /// <summary>
    /// The altitude flown on the leg to the turn fix when a published leg leads into it: the floor of the altitude restriction
    /// on that leg, or the turn's minimum when it publishes none. Zero when no published leg leads into the turn (the phase
    /// comes first in its list): the target then stands as it is, held to the fix. A controller's altitude still held wins in
    /// either case (<see cref="ApproachAltitudeHold"/>).
    /// </summary>
    public required int EntryAltitudeFt { get; init; }

    /// <summary>The inbound course line this procedure turn leaves the aircraft established on.</summary>
    public ProcedureTurnInbound InboundJoin => new(new LatLon(FixLat, FixLon), new TrueHeading(InboundCourseDeg));

    private PtState _state = PtState.NavigateToFix;
    private double _ptOutboundTimerSeconds;

    /// <summary>Whether this phase wrote the 200 KIAS cap itself, rather than finding the controller's ceiling already there.</summary>
    private bool _ceilingImposed;

    public override string Name => "ProcedureTurn";

    /// <inheritdoc/>
    public override bool CanSuspendForBoundaryHold(PhaseContext ctx) => true;

    /// <summary>
    /// A restart copy that starts over by navigating to the fix: an outbound timer or a half-flown 180 means nothing after a
    /// circle.
    /// </summary>
    public override HoldResume ResumeAfterBoundaryHold(PhaseContext ctx) =>
        HoldResume.RestartWith(
            new ProcedureTurnPhase
            {
                FixName = FixName,
                FixLat = FixLat,
                FixLon = FixLon,
                InboundCourseDeg = InboundCourseDeg,
                PtOutboundCourseDeg = PtOutboundCourseDeg,
                MaxOutboundDistanceNm = MaxOutboundDistanceNm,
                OneEightyTurnDirection = OneEightyTurnDirection,
                MinAltitudeFt = MinAltitudeFt,
                EntryAltitudeFt = EntryAltitudeFt,
            }
        );

    public override void OnStart(PhaseContext ctx)
    {
        ctx.Targets.NavigationRoute.Clear();
        ctx.Targets.NavigationRoute.Add(new NavigationTarget { Name = FixName, Position = new LatLon(FixLat, FixLon) });
        ClampPtSpeed(ctx);
        Log.ProcedureTurnNavigatingToInboundTPtOut(
            ctx.Aircraft.Callsign,
            FixName,
            InboundCourseDeg,
            PtOutboundCourseDeg,
            OneEightyTurnDirection,
            MinAltitudeFt
        );
    }

    public override bool OnTick(PhaseContext ctx)
    {
        // Lead lifecycle watchdog for a follow kept on the approach — see ApproachNavigationPhase.OnTick.
        if (AirborneFollowHelper.CheckLeadLifecycle(ctx))
        {
            return false;
        }

        switch (_state)
        {
            case PtState.NavigateToFix:
                TickNavigateToFix(ctx);
                break;
            case PtState.Outbound:
                TickOutbound(ctx);
                break;
            case PtState.TurnToPtOutbound:
                TickTurnToPtOutbound(ctx);
                break;
            case PtState.PtOutbound:
                TickPtOutbound(ctx);
                break;
            case PtState.TurnToInbound:
                TickTurnToInbound(ctx);
                break;
            case PtState.InterceptInbound:
                if (TickInterceptInbound(ctx))
                {
                    return true;
                }
                break;
        }

        return false;
    }

    private void TickNavigateToFix(PhaseContext ctx)
    {
        // The leg to the fix flies at the published turn-fix altitude, climbing or descending to it, unless a controller's
        // altitude is still held (AIM 5-4-7.f). With no published leg into the fix the target stands as it is, held to the fix.
        if (!ApproachAltitudeHold.IsHeld(ctx.Aircraft) && (EntryAltitudeFt > 0))
        {
            ctx.Targets.TargetAltitude = EntryAltitudeFt;
        }

        if (GeoMath.DistanceNm(ctx.Aircraft.Position, new LatLon(FixLat, FixLon)) > ArrivalNm)
        {
            return;
        }

        // Reached the fix: a controller's altitude held until established ends here (7110.65 4-8-1.b.5, AIM 5-4-7.f); the
        // maneuver itself then flies at the turn's minimum.
        ApproachAltitudeHold.Release(ctx.Aircraft, "reached PT fix");
        ApplyMinimumAltitudeTarget(ctx);
        ctx.Targets.NavigationRoute.Clear();

        var outboundHeading = new TrueHeading(InboundCourseDeg + 180.0);
        ctx.Targets.TargetTrueHeading = outboundHeading;
        ctx.Targets.PreferredTurnDirection = null;
        _state = PtState.Outbound;

        Log.ProcedureTurnAtFlyingOutboundHeadingT(ctx.Aircraft.Callsign, FixName, outboundHeading.Degrees);
    }

    private void TickOutbound(PhaseContext ctx)
    {
        ApplyMinimumAltitudeTarget(ctx);
        ClampPtSpeed(ctx);

        double distFromFix = GeoMath.DistanceNm(ctx.Aircraft.Position, new LatLon(FixLat, FixLon));

        // Distance cap during the radial outbound leg too — if a slow turn or wide arc
        // would push us past the published PT distance before we ever reach the 45° leg,
        // start the inbound turn now so the entire maneuver stays within protected airspace.
        if (distFromFix >= MaxOutboundDistanceNm - TurnRadiusReserveNm)
        {
            BeginTurnToInbound(ctx, distFromFix, "distance cap on outbound radial", BarbTurnDirection);
            return;
        }

        var outboundHeading = new TrueHeading(InboundCourseDeg + 180.0);
        bool established = ctx.Aircraft.TrueHeading.IsCloseTo(outboundHeading, HeadingToleranceDeg);
        bool clearOfFix = distFromFix >= MinOutboundSeparationNm;
        if (!established || !clearOfFix)
        {
            return;
        }

        ctx.Targets.TargetTrueHeading = new TrueHeading(PtOutboundCourseDeg);
        ctx.Targets.PreferredTurnDirection = BarbTurnDirection;
        _state = PtState.TurnToPtOutbound;

        Log.ProcedureTurnOutboundEstablishedTurningToPT(ctx.Aircraft.Callsign, PtOutboundCourseDeg);
    }

    private void TickTurnToPtOutbound(PhaseContext ctx)
    {
        ApplyMinimumAltitudeTarget(ctx);
        ClampPtSpeed(ctx);

        if (!ctx.Aircraft.TrueHeading.IsCloseTo(new TrueHeading(PtOutboundCourseDeg), HeadingToleranceDeg))
        {
            return;
        }

        ctx.Targets.PreferredTurnDirection = null;
        _ptOutboundTimerSeconds = DefaultPtOutboundSeconds;
        _state = PtState.PtOutbound;

        Log.ProcedureTurnPTOutboundEstablishedHoldingFor(ctx.Aircraft.Callsign, _ptOutboundTimerSeconds);
    }

    private void TickPtOutbound(PhaseContext ctx)
    {
        ApplyMinimumAltitudeTarget(ctx);
        ClampPtSpeed(ctx);

        _ptOutboundTimerSeconds -= ctx.DeltaSeconds;
        double distFromFix = GeoMath.DistanceNm(ctx.Aircraft.Position, new LatLon(FixLat, FixLon));
        bool altitudeMet = ApproachAltitudeHold.IsHeld(ctx.Aircraft) || (ctx.Aircraft.Altitude >= MinAltitudeFt - 100);
        bool timerDone = _ptOutboundTimerSeconds <= 0;

        // Distance cap is the hard limit per AIM 5-4-9.a.3 — turn back early enough that
        // the 180° turn radius still finishes inside MaxOutboundDistanceNm of the fix.
        bool distanceCap = distFromFix >= MaxOutboundDistanceNm - TurnRadiusReserveNm;

        if (distanceCap)
        {
            BeginTurnToInbound(ctx, distFromFix, "distance cap on PT outbound", OneEightyTurnDirection);
            return;
        }

        // Continue outbound if altitude still being chased.
        if (!altitudeMet)
        {
            return;
        }

        if (!timerDone)
        {
            return;
        }

        BeginTurnToInbound(ctx, distFromFix, "PT outbound timer expired", OneEightyTurnDirection);
    }

    /// <summary>The heading the turn rolls out on: the reciprocal of the PT heading, 45° off the inbound course.</summary>
    private TrueHeading TurnBackHeading => new(PtOutboundCourseDeg + 180.0);

    /// <summary>
    /// The direction of the turn onto the 45° PT leg — away from the 180° turn back to inbound, so the leg lies on the barb
    /// (manoeuvring) side of the outbound course.
    /// </summary>
    private TurnDirection BarbTurnDirection => OneEightyTurnDirection == TurnDirection.Left ? TurnDirection.Right : TurnDirection.Left;

    /// <summary>
    /// Starts the turn that ends on <see cref="TurnBackHeading"/>, latching <paramref name="direction"/> for the whole of it.
    /// From the 45° leg or the timer that is the 180° in <see cref="OneEightyTurnDirection"/>; from the outbound radial's
    /// distance cap it is the barb side instead, about 225° in one continuous turn (AIM 5-4-9.a.1 keeps the reversal on the
    /// manoeuvring side).
    /// </summary>
    private void BeginTurnToInbound(PhaseContext ctx, double distFromFix, string reason, TurnDirection direction)
    {
        ctx.Targets.TargetTrueHeading = TurnBackHeading;
        ctx.Targets.PreferredTurnDirection = direction;
        _state = PtState.TurnToInbound;

        if (Log.IsEnabled(LogLevel.Debug))
        {
            Log.ProcedureTurnStartingTurnToTDist(
                ctx.Aircraft.Callsign,
                direction,
                TurnBackHeading.Degrees,
                reason,
                distFromFix,
                ctx.Aircraft.Altitude
            );
        }
    }

    private void TickTurnToInbound(PhaseContext ctx)
    {
        ApplyMinimumAltitudeTarget(ctx);
        ClampPtSpeed(ctx);

        if (!ctx.Aircraft.TrueHeading.IsCloseTo(TurnBackHeading, HeadingToleranceDeg))
        {
            return;
        }

        ctx.Targets.PreferredTurnDirection = null;
        _state = PtState.InterceptInbound;

        Log.ProcedureTurnTurnCompleteInterceptingInbound(ctx.Aircraft.Callsign);
    }

    private bool TickInterceptInbound(PhaseContext ctx)
    {
        ApplyMinimumAltitudeTarget(ctx);
        ClampPtSpeed(ctx);

        // Steer onto the inbound course line through the fix, not merely onto its heading: an aircraft that
        // finishes the 180° turn offset from the course would otherwise fly parallel to it indefinitely.
        var inboundCourse = new TrueHeading(InboundCourseDeg);
        ctx.Targets.TargetTrueHeading = CourseLineSteering.HeadingToward(ctx.Aircraft.Position, new LatLon(FixLat, FixLon), inboundCourse);

        bool onCourse = ctx.Aircraft.TrueHeading.IsCloseTo(inboundCourse, InterceptToleranceDeg + 10);
        if (!onCourse)
        {
            return false;
        }

        // Lateral intercept gate: don't hand off until the aircraft is also laterally on the inbound
        // course — within a few degrees of it as seen from the fix, or within a few tenths of a mile
        // of it. Heading-only would pass an aircraft flying parallel to the course, off it.
        var fix = new LatLon(FixLat, FixLon);
        double crossTrackNm = Math.Abs(GeoMath.SignedCrossTrackDistanceNm(ctx.Aircraft.Position, fix, inboundCourse));
        double angularDeviationDeg = new TrueHeading(GeoMath.BearingTo(fix, ctx.Aircraft.Position)).AbsAngleTo(inboundCourse.ToReciprocal());
        if ((angularDeviationDeg > InterceptAngularToleranceDeg) && (crossTrackNm > InterceptLateralToleranceNm))
        {
            return false;
        }

        // Hand off to the next phase (ApproachNavigation / FinalApproach) — clear our nav.
        ctx.Targets.NavigationRoute.Clear();
        Log.ProcedureTurnEstablishedInboundXtrackNmDeviation(ctx.Aircraft.Callsign, crossTrackNm, angularDeviationDeg);
        return true;
    }

    /// <summary>
    /// The maneuver itself flies at the turn's minimum in both directions: down to it from the turn-fix altitude, and back
    /// up to it from below (AIM 5-4-9.a). A controller's altitude held until established wins, even below the minimum
    /// (AIM 5-4-7.f).
    /// </summary>
    private void ApplyMinimumAltitudeTarget(PhaseContext ctx)
    {
        if (!ApproachAltitudeHold.IsHeld(ctx.Aircraft) && (MinAltitudeFt > 0))
        {
            ctx.Targets.TargetAltitude = MinAltitudeFt;
        }
    }

    /// <summary>
    /// AIM 5-4-9.a.3 caps PT IAS at 200 KIAS to keep the maneuver inside protected airspace.
    /// Clamp <see cref="ControlTargets.SpeedCeiling"/> for the duration of the phase, except while a forced speed stands that
    /// needs more than the cap (<see cref="ForcedSpeedOverridesCap"/>): that is flown, and the cap returns on the first tick
    /// after a later speed instruction replaces it.
    /// </summary>
    private void ClampPtSpeed(PhaseContext ctx)
    {
        // A forced speed above the cap is flown. Who imposed a ceiling still standing is left as it was, so OnEnd releases
        // the right one.
        if (ForcedSpeedOverridesCap(ctx.Targets, MaxPtIasKts))
        {
            return;
        }

        _ceilingImposed = ctx.Targets.SpeedCeiling is null || ctx.Targets.SpeedCeiling > MaxPtIasKts;
        if (_ceilingImposed)
        {
            ctx.Targets.SpeedCeiling = MaxPtIasKts;
        }
    }

    /// <summary>
    /// A forced speed the cap would override: SPDN (<see cref="ControlTargets.SpeedLimitsLifted"/>), or SPEEDF
    /// (<see cref="ControlTargets.SpeedOverridesFinalGate"/>) whose floor, or whose exact assignment, is above
    /// <paramref name="cap"/> (<see cref="MaxPtIasKts"/> in a procedure turn). The assignment is read, not
    /// <see cref="ControlTargets.TargetSpeed"/>, which physics retires on arrival; an assignment that is a ceiling (the ceiling still
    /// equal to it) needs no more than the cap.
    /// </summary>
    internal static bool ForcedSpeedOverridesCap(ControlTargets targets, double cap) =>
        targets.SpeedLimitsLifted
        || (
            targets.SpeedOverridesFinalGate
            && ((targets.SpeedFloor > cap) || ((targets.AssignedSpeed > cap) && (targets.SpeedCeiling != targets.AssignedSpeed)))
        );

    /// <summary>
    /// Releases the procedure-turn speed cap. <see cref="ControlTargets.SpeedCeiling"/> has no UI representation, and
    /// neither <c>PhaseList.Clear</c> nor the dispatcher's phase-clear block releases it, so one left behind is a
    /// silent permanent cap — a jet vectored off the turn would climb away still limited to 200 KIAS.
    ///
    /// Only released when it is still the value this phase imposed: <see cref="ClampPtSpeed"/> never overwrites a
    /// ceiling already tighter than the cap, so that one belongs to the controller and has to survive the phase. The cap
    /// this phase imposed is not the controller's bound, so it never ends a speed assignment: an exact <c>SPD 200</c>
    /// keeps flying 200 past the turn. A controller ceiling of exactly 200 is theirs, and goes with its assignment
    /// (<see cref="FlightCommandHandler.EndBoundWithTheAssignment"/>).
    /// </summary>
    public override void OnEnd(PhaseContext ctx, PhaseStatus endStatus)
    {
        if (ctx.Targets.SpeedCeiling == MaxPtIasKts)
        {
            if (!_ceilingImposed)
            {
                FlightCommandHandler.EndBoundWithTheAssignment(ctx.Targets, ctx.Targets.SpeedCeiling);
            }

            ctx.Targets.SpeedCeiling = null;
        }
    }

    public override CommandAcceptance CanAcceptCommand(CanonicalCommandType cmd)
    {
        // The procedure turn manages only the lateral course reversal. Altitude and
        // speed adjustments are additive — they retarget without cancelling the turn.
        // FOLLOW is routed by the dispatcher, which keeps the approach (this turn included)
        // and only records the lead. Landing and option clearances and runway exits only set
        // what happens at the runway, so the turn is kept.
        if (IsAdditiveAirborneAdjustment(cmd) || IsLandingClearanceOrExitCommand(cmd) || (cmd == CanonicalCommandType.Follow))
        {
            return CommandAcceptance.Allowed;
        }

        return (cmd == CanonicalCommandType.OnCourse) ? OnCourseOnApproach : CommandAcceptance.ClearsPhase;
    }

    public override PhaseDto ToSnapshot() =>
        new ProcedureTurnPhaseDto
        {
            Status = (int)Status,
            ElapsedSeconds = ElapsedSeconds,
            Requirements = Requirements.Count > 0 ? [.. Requirements.Select(r => r.ToSnapshot())] : null,
            FixName = FixName,
            FixLat = FixLat,
            FixLon = FixLon,
            InboundCourseDeg = InboundCourseDeg,
            PtOutboundCourseDeg = PtOutboundCourseDeg,
            MaxOutboundDistanceNm = MaxOutboundDistanceNm,
            OneEightyTurnDirection = (int)OneEightyTurnDirection,
            MinAltitudeFt = MinAltitudeFt,
            EntryAltitudeFt = EntryAltitudeFt,
            State = (int)_state,
            PtOutboundTimerSeconds = _ptOutboundTimerSeconds,
            CeilingImposed = _ceilingImposed,
        };

    public static ProcedureTurnPhase FromSnapshot(ProcedureTurnPhaseDto dto)
    {
        var phase = new ProcedureTurnPhase
        {
            FixName = dto.FixName,
            FixLat = dto.FixLat,
            FixLon = dto.FixLon,
            InboundCourseDeg = dto.InboundCourseDeg,
            PtOutboundCourseDeg = dto.PtOutboundCourseDeg,
            MaxOutboundDistanceNm = dto.MaxOutboundDistanceNm,
            OneEightyTurnDirection = (TurnDirection)dto.OneEightyTurnDirection,
            MinAltitudeFt = dto.MinAltitudeFt,
            EntryAltitudeFt = dto.EntryAltitudeFt ?? dto.MinAltitudeFt,
            Status = (PhaseStatus)dto.Status,
            ElapsedSeconds = dto.ElapsedSeconds,
            _state = (PtState)dto.State,
            _ptOutboundTimerSeconds = dto.PtOutboundTimerSeconds,
            _ceilingImposed = dto.CeilingImposed,
        };
        return phase;
    }

    /// <summary>The stage of the procedure turn being flown (snapshot field <c>State</c>).</summary>
    public enum PtState
    {
        NavigateToFix,
        Outbound,
        TurnToPtOutbound,
        PtOutbound,
        TurnToInbound,
        InterceptInbound,
    }
}

internal static partial class ProcedureTurnPhaseLog
{
    [LoggerMessage(
        Level = LogLevel.Debug,
        Message = "[ProcedureTurn] {Callsign}: navigating to {Fix} (inbound={Crs:000}T, ptOut={Pt:000}T, 180°{Dir}, ≥{Alt}ft)"
    )]
    internal static partial void ProcedureTurnNavigatingToInboundTPtOut(
        this ILogger logger,
        string callsign,
        string fix,
        double crs,
        double pt,
        TurnDirection dir,
        int alt
    );

    [LoggerMessage(Level = LogLevel.Debug, Message = "[ProcedureTurn] {Callsign}: at {Fix}, flying outbound heading {Hdg:000}T")]
    internal static partial void ProcedureTurnAtFlyingOutboundHeadingT(this ILogger logger, string callsign, string fix, double hdg);

    [LoggerMessage(Level = LogLevel.Debug, Message = "[ProcedureTurn] {Callsign}: outbound established, turning to PT heading {Hdg:000}T")]
    internal static partial void ProcedureTurnOutboundEstablishedTurningToPT(this ILogger logger, string callsign, double hdg);

    [LoggerMessage(Level = LogLevel.Debug, Message = "[ProcedureTurn] {Callsign}: PT outbound established, holding for {Sec}s")]
    internal static partial void ProcedureTurnPTOutboundEstablishedHoldingFor(this ILogger logger, string callsign, double sec);

    [LoggerMessage(
        Level = LogLevel.Debug,
        Message = "[ProcedureTurn] {Callsign}: starting {Dir} turn to {Hdg:000}T ({Reason}, dist={Dist:F1}nm, alt={Alt:F0})"
    )]
    internal static partial void ProcedureTurnStartingTurnToTDist(
        this ILogger logger,
        string callsign,
        TurnDirection dir,
        double hdg,
        string reason,
        double dist,
        double alt
    );

    [LoggerMessage(Level = LogLevel.Debug, Message = "[ProcedureTurn] {Callsign}: turn complete, intercepting inbound")]
    internal static partial void ProcedureTurnTurnCompleteInterceptingInbound(this ILogger logger, string callsign);

    [LoggerMessage(
        Level = LogLevel.Debug,
        Message = "[ProcedureTurn] {Callsign}: established inbound (xtrack={XT:F2}nm, deviation={Dev:F1}°), exiting"
    )]
    internal static partial void ProcedureTurnEstablishedInboundXtrackNmDeviation(this ILogger logger, string callsign, double xT, double dev);
}
