using Microsoft.Extensions.Logging;
using Yaat.Sim.Commands;
using Yaat.Sim.Pilot;
using Yaat.Sim.Simulation.Snapshots;

namespace Yaat.Sim.Phases.Pattern;

/// <summary>
/// Upwind leg: climb from runway heading toward pattern altitude. Per AIM 4-3-2 the crosswind turn is
/// commenced beyond the departure end of the runway (DER) and within 300 ft of pattern altitude — so the
/// phase completes once the aircraft has flown over the DER (the crosswind-turn waypoint) AND is within
/// 300 ft of pattern altitude, whichever is later. The upwind length is therefore governed by runway
/// geometry + TPA, not pattern size.
/// </summary>
public sealed class UpwindPhase : Phase
{
    private static readonly ILogger Log = SimLog.CreateLogger("UpwindPhase");

    /// <summary>
    /// Handoff margin below pattern altitude (AIM 4-3-2): the crosswind turn is commenced within this of pattern altitude, so the
    /// turn is legal at pattern altitude less it. A climb hands off to this leg at that same altitude
    /// (<see cref="Tower.GoAroundHelper"/>), and a pursuit that starts on the leg holds it until the turn is legal
    /// (<see cref="VfrFollowPhase.ClimbOutGate"/>).
    /// </summary>
    internal const double PatternHandoffMarginFt = 300.0;

    private double _targetLat;
    private double _targetLon;
    private TrueHeading _upwindHeading;
    private double _minTurnAltitude;
    private bool _followExtensionWarningIssued;

    /// <summary>
    /// Set on the copy that resumes this leg after a boundary hold: the orbit left the aircraft off the extended centerline,
    /// so the leg steers back onto it instead of holding the upwind heading parallel to it.
    /// </summary>
    private bool _rejoinCenterline;

    /// <summary>The assigned altitude in force when the leg started, recorded so a CM/DM issued on the leg can be told apart.</summary>
    private double? _seenAssignedAltitudeFt;

    private bool _assignedAltitudeBaselineRecorded;

    /// <summary>A CM/DM issued on the leg a boundary hold suspended, which this restart copy keeps.</summary>
    private double? _resumeControllerAltitudeFt;

    public PatternWaypoints? Waypoints { get; set; }

    /// <summary>
    /// When true, the aircraft continues on the current heading past the turn point
    /// until a turn command (TC) or another EXT-clearing command is issued.
    /// </summary>
    public bool IsExtended { get; set; }

    /// <summary>
    /// One-shot armed by a <c>TC</c> (turn crosswind) issued before the aircraft reached the
    /// upwind leg — i.e. during the takeoff roll / initial climb, while still in
    /// <see cref="Tower.TakeoffPhase"/>. Honored on the first tick once this leg is active, so the
    /// crosswind turn occurs no earlier than the leg's start (≈400 ft AGL — TakeoffPhase's
    /// completion floor), making <c>TC</c> behave the same whether issued at 350 ft AGL (Takeoff)
    /// or 450 ft AGL (Upwind). Takes precedence over <see cref="IsExtended"/>. See issue #208.
    /// </summary>
    public bool TurnCrosswindArmed { get; set; }

    /// <summary>
    /// Active lateral offset state set by OFL/OFR. See <see cref="DownwindPhase.LateralOffset"/>.
    /// </summary>
    public PatternLateralOffsetState? LateralOffset { get; set; }

    /// <summary>
    /// Continuous-climb target (feet MSL) for a pattern-exit departure (CTO MRC/MRD/MLC/MLD).
    /// When set, the upwind climbs toward this altitude instead of leveling at pattern altitude —
    /// a departing aircraft never levels at TPA (AIM 4-3-3 level-off discipline is for arrivals).
    /// The crosswind-turn altitude gate (pattern altitude − 300) is unaffected. Null for normal
    /// closed-traffic / arrival upwinds.
    /// </summary>
    public int? DepartureClimbTargetFt { get; set; }

    /// <summary>
    /// The altitude this leg climbs or descends to when it starts: a controller altitude it carries, else its departure climb
    /// target, else pattern altitude; null without waypoints.
    /// </summary>
    internal double? PlannedLegAltitudeFt => _resumeControllerAltitudeFt ?? DepartureClimbTargetFt ?? Waypoints?.PatternAltitude;

    public override string Name => "Upwind";
    public override bool ManagesSpeed => true;

    public override void OnStart(PhaseContext ctx)
    {
        if (Waypoints is null)
        {
            return;
        }

        _targetLat = Waypoints.CrosswindTurnLat;
        _targetLon = Waypoints.CrosswindTurnLon;
        _upwindHeading = Waypoints.UpwindHeading;
        _minTurnAltitude = Waypoints.PatternAltitude - PatternHandoffMarginFt;

        ctx.Targets.TargetTrueHeading = Waypoints.UpwindHeading;
        ctx.Targets.PreferredTurnDirection = null;
        if (!ctx.Targets.HasExplicitTurnRate)
        {
            ctx.Targets.TurnRateOverride = PatternCompression.TurnRate(Waypoints, ctx.Category);
        }
        ctx.Targets.NavigationRoute.Clear();

        // Climb to pattern altitude — or, for a pattern-exit departure, continue the takeoff-rate
        // climb toward the assigned/cruise altitude without leveling off.
        ctx.Targets.TargetAltitude = PatternAltitudeFloor.Clamp(ctx.Aircraft.Phases, DepartureClimbTargetFt ?? Waypoints.PatternAltitude);
        ctx.Targets.DesiredVerticalRate = AircraftPerformance.InitialClimbRate(ctx.AircraftType, ctx.Category);
        RecordOrKeepAltitudeBaseline(ctx);

        // Accelerate toward downwind speed
        // A controller speed assignment outranks the leg baseline (7110.65 §5-7-4).
        if (!ctx.Targets.HasExplicitSpeedCommand)
        {
            ctx.Targets.TargetSpeed = PatternCompression.DownwindSpeed(Waypoints, ctx.AircraftType, ctx.Category);
        }

        Log.UpwindStartedHdgPatternAltFtExtended(ctx.Aircraft.Callsign, Waypoints.UpwindHeading.Degrees, Waypoints.PatternAltitude, IsExtended);
    }

    public override bool OnTick(PhaseContext ctx)
    {
        // Early crosswind turn armed by a TC issued during takeoff/initial climb (issue #208).
        // This leg only activates at ≈400 ft AGL (TakeoffPhase's completion floor), so completing
        // on the first tick turns the aircraft crosswind at the earliest safe altitude. Checked
        // before IsExtended so a TC overrides a prior EXT (matches the IsExtended doc above).
        if (TurnCrosswindArmed)
        {
            TurnCrosswindArmed = false; // one-shot; clear so a snapshot restore / re-entry won't re-fire
            Log.UpwindEarlyCrosswindTurnArmedBy(ctx.Aircraft.Callsign);
            return true;
        }

        // Lead-not-found / lead-on-ground / runaway-distance watchdog. Mirrors
        // DownwindPhase so a pattern-phase follower doesn't keep a stale follow
        // target after the lead despawns or lands during the climb-out. A cancel
        // can replace/clear this phase list mid-tick — bail out when it fires.
        if (AirborneFollowHelper.CheckLeadLifecycle(ctx))
        {
            return false;
        }

        // OFL/OFR lateral dogleg. Reference point: departure end of runway.
        if (LateralOffset is not null && Waypoints is not null)
        {
            ctx.Targets.TargetTrueHeading = PatternLateralOffsetHelper.ComputeTargetHeading(
                ctx,
                _upwindHeading,
                new LatLon(Waypoints.DepartureEndLat, Waypoints.DepartureEndLon),
                LateralOffset
            );
        }
        else if (_rejoinCenterline && (Waypoints is { } centerlineWaypoints))
        {
            ctx.Targets.TargetTrueHeading = PatternTrackRejoin.HeadingToRejoin(
                ctx.Aircraft.Position,
                new LatLon(centerlineWaypoints.DepartureEndLat, centerlineWaypoints.DepartureEndLon),
                _upwindHeading
            );
        }

        if (IsExtended)
        {
            return false;
        }

        // AIM 4-3-3, FIG 4-3-2 key 5: the crosswind turn is commenced beyond the departure end of the runway, within 300 ft of
        // pattern altitude, or at a lower altitude the controller assigned (AIM 4-3-2.b). The altitude half is the rule shared with a
        // pursuit that starts on this leg (VfrFollowPhase.ClimbOutGate), so neither turns crosswind over the runway.
        bool complete =
            PastDepartureEnd(ctx.Aircraft.Position, new LatLon(_targetLat, _targetLon), _upwindHeading) && AtLegalTurnAltitude(ctx, _minTurnAltitude);
        if (complete)
        {
            Log.UpwindCrosswindTurnAtDepartureEnd(ctx.Aircraft.Callsign, ctx.Aircraft.Altitude);
        }

        // Follow-aware spacing: slow the climbing-out follower when it's bearing
        // down on a lead too closely from behind. Feed the phase baseline
        // (DownwindSpeed) into the helper, not the previous tick's target, so the
        // ±MaxSpeedAdjustKts clamp doesn't compound across ticks. Gate on the follow
        // target, NOT on TargetSpeed: physics snaps TargetSpeed to null once the leg
        // speed is reached, which would silently stop spacing for a settled follower.
        if (ctx.Aircraft.Approach.FollowingCallsign is not null)
        {
            double baseline = PatternCompression.DownwindSpeed(Waypoints, ctx.AircraftType, ctx.Category);
            double minSpeed = AircraftPerformance.ApproachSpeed(ctx.AircraftType, ctx.Category);
            double? adjusted = AirborneFollowHelper.GetAdjustedSpeed(ctx, baseline, minSpeed, AirborneFollowHelper.MaxSpeedAdjustKts);
            if (adjusted is not null)
            {
                // Spacing only ever SLOWS the follower below the leg baseline; never speeds
                // it up to chase a far lead.
                ctx.Targets.TargetSpeed = Math.Min(adjusted.Value, baseline);
            }
        }

        // Follow-aware leg hold: a follower must not turn crosswind until it is a full desired
        // spacing behind the lead it is following in remaining pattern path — turning off the leg
        // early rolls it onto the downwind ahead of the traffic it was told to follow. Extending
        // the upwind lengthens the follower's path, so the hold drives it toward trail. A follower
        // does NOT turn on its own: it keeps flying the upwind until it is sequenced behind (the
        // hold clears) or the controller turns it. Past MaxFollowExtensionNm it advises once so the
        // controller can re-sequence, then keeps going straight.
        if (
            complete
            && (Waypoints is { } upwindWaypoints)
            && (ctx.Aircraft.Approach.FollowingCallsign is { } followTarget)
            && AirborneFollowHelper.ShouldHoldLegForRemainingPathSequencing(ctx, upwindWaypoints)
        )
        {
            double alongPastTurn = GeoMath.AlongTrackDistanceNm(ctx.Aircraft.Position, new LatLon(_targetLat, _targetLon), _upwindHeading);
            if ((alongPastTurn >= AirborneFollowHelper.MaxFollowExtensionNm) && !_followExtensionWarningIssued)
            {
                PilotResponder.RouteByTunedPosition(
                    ctx.Aircraft,
                    PilotReportRouting.From(ctx),
                    PilotResponder.BuildFollowExtendingUnableToTurn(ctx.Aircraft, followTarget, "upwind")
                );
                _followExtensionWarningIssued = true;
            }

            return false;
        }

        return complete;
    }

    /// <summary>
    /// The altitude half of the crosswind-turn condition (AIM 4-3-3, FIG 4-3-2 key 5): the leg's own minimum turn altitude, or —
    /// when the controller has cleared the aircraft below it — that cleared altitude reached within the physics' capture
    /// tolerance (<see cref="FlightPhysics.AltitudeSnapFt"/>). A CM or DM below pattern altitude less the margin is the aircraft's
    /// clearance and outranks it (AIM 4-3-2.b), so the aircraft turns when it gets there instead of holding the upwind for an
    /// altitude it was told not to climb to. The assigned altitude stands in for the target once the physics has captured it,
    /// which is what clears the target.
    /// </summary>
    /// <remarks>
    /// Paired with <see cref="PastDepartureEnd"/> by this leg's crosswind turn and by the pursuit that starts on the upwind,
    /// which holds the departure leg until the turn is legal (<see cref="VfrFollowPhase.ClimbOutGate"/>).
    /// </remarks>
    /// <param name="ctx">The phase context, for the aircraft's altitude and its altitude target and assignment.</param>
    /// <param name="minTurnAltitude">Pattern altitude less <see cref="PatternHandoffMarginFt"/>, feet MSL.</param>
    /// <returns>True when the aircraft is at an altitude from which the crosswind turn is legal.</returns>
    internal static bool AtLegalTurnAltitude(PhaseContext ctx, double minTurnAltitude)
    {
        if (ctx.Aircraft.Altitude >= minTurnAltitude)
        {
            return true;
        }

        double? cleared = ctx.Targets.TargetAltitude ?? ctx.Targets.AssignedAltitude;
        return cleared is { } target && (target < minTurnAltitude) && (ctx.Aircraft.Altitude >= (target - FlightPhysics.AltitudeSnapFt));
    }

    /// <summary>
    /// True when <paramref name="position"/> is beyond the departure end: the bearing to <paramref name="departureEnd"/> more
    /// than 90° off <paramref name="upwindHeading"/>, so the point is abeam or behind (AIM §4-3-2.c.1, "beyond the departure
    /// end"). The position half of the crosswind-turn condition, paired with <see cref="AtLegalTurnAltitude"/>.
    /// </summary>
    internal static bool PastDepartureEnd(LatLon position, LatLon departureEnd, TrueHeading upwindHeading) =>
        Math.Abs(GeoMath.SignedBearingDifference(GeoMath.BearingTo(position, departureEnd), upwindHeading.Degrees)) > 90.0;

    /// <summary>
    /// A fresh copy of this upwind to fly again after a 360: same waypoints, extension, armed crosswind turn, lateral offset
    /// (re-acquired from the new position), departure climb target and follow-extension advisory.
    /// </summary>
    internal UpwindPhase CloneForResume() =>
        new()
        {
            Waypoints = Waypoints,
            IsExtended = IsExtended,
            TurnCrosswindArmed = TurnCrosswindArmed,
            LateralOffset = PatternLateralOffsetState.Reacquire(LateralOffset),
            DepartureClimbTargetFt = DepartureClimbTargetFt,
            _followExtensionWarningIssued = _followExtensionWarningIssued,
        };

    /// <inheritdoc/>
    public override bool CanSuspendForBoundaryHold(PhaseContext ctx) => true;

    /// <summary>
    /// A restart copy built on <see cref="CloneForResume"/>: the leg flies a fixed heading, and the orbit leaves the aircraft off
    /// the extended centerline, so the copy steers back onto the centerline (AIM 4-3-2, the upwind
    /// "continues straight ahead along the extended runway centerline").
    /// It carries the leg's extension, the armed crosswind turn, the lateral offset (re-acquired from the new
    /// position), the departure climb target, a CM/DM issued on the leg and the follow-extension advisory.
    /// </summary>
    public override HoldResume ResumeAfterBoundaryHold(PhaseContext ctx)
    {
        UpwindPhase resume = CloneForResume();
        resume._rejoinCenterline = true;
        resume._seenAssignedAltitudeFt = _seenAssignedAltitudeFt;
        resume._assignedAltitudeBaselineRecorded = _assignedAltitudeBaselineRecorded;
        resume._resumeControllerAltitudeFt = ResumedLegAltitude.IssuedOnLeg(ctx.Targets, _assignedAltitudeBaselineRecorded, _seenAssignedAltitudeFt);
        return HoldResume.RestartWith(resume);
    }

    /// <summary>
    /// A new leg records the assigned altitude in force as it starts; the restart copy keeps the baseline of the leg it
    /// replaces and holds the CM/DM issued on that leg.
    /// </summary>
    private void RecordOrKeepAltitudeBaseline(PhaseContext ctx)
    {
        if (_rejoinCenterline)
        {
            ResumedLegAltitude.Apply(ctx, _resumeControllerAltitudeFt);
            return;
        }

        _seenAssignedAltitudeFt = ctx.Targets.AssignedAltitude;
        _assignedAltitudeBaselineRecorded = true;
    }

    public override CommandAcceptance CanAcceptCommand(CanonicalCommandType cmd)
    {
        // Speed and altitude adjustments are additive — they retarget without
        // breaking the pattern leg.
        if (IsAdditiveAirborneAdjustment(cmd))
        {
            return CommandAcceptance.Allowed;
        }

        return cmd switch
        {
            CanonicalCommandType.ClearedToLand => CommandAcceptance.Allowed,
            CanonicalCommandType.ForceLanding => CommandAcceptance.Allowed,
            CanonicalCommandType.LandAndHoldShort => CommandAcceptance.Allowed,
            CanonicalCommandType.ClearedForOption => CommandAcceptance.Allowed,
            CanonicalCommandType.GoAround => CommandAcceptance.Allowed,
            CanonicalCommandType.MakeShortApproach => CommandAcceptance.Allowed,
            CanonicalCommandType.MakeNormalApproach => CommandAcceptance.Allowed,
            CanonicalCommandType.Follow => CommandAcceptance.Allowed,
            CanonicalCommandType.Delete => CommandAcceptance.ClearsPhase,
            _ => CommandAcceptance.ClearsPhase,
        };
    }

    public override PhaseDto ToSnapshot() =>
        new UpwindPhaseDto
        {
            Status = (int)Status,
            ElapsedSeconds = ElapsedSeconds,
            Requirements = Requirements.Count > 0 ? [.. Requirements.Select(r => r.ToSnapshot())] : null,
            Waypoints = Waypoints?.ToSnapshot(),
            IsExtended = IsExtended,
            TurnCrosswindArmed = TurnCrosswindArmed,
            TargetLat = _targetLat,
            TargetLon = _targetLon,
            UpwindHeadingDeg = _upwindHeading.Degrees,
            MinTurnAltitude = _minTurnAltitude,
            DepartureClimbTargetFt = DepartureClimbTargetFt,
            LateralOffsetTargetNm = LateralOffset?.TargetNm,
            LateralOffsetDirection = LateralOffset is not null ? (int)LateralOffset.Direction : null,
            LateralOffsetAcquired = LateralOffset?.Acquired ?? false,
            FollowExtensionWarningIssued = _followExtensionWarningIssued,
            RejoinCenterline = _rejoinCenterline ? true : null,
            SeenAssignedAltitudeFt = _seenAssignedAltitudeFt,
            AssignedAltitudeBaselineRecorded = _assignedAltitudeBaselineRecorded ? true : null,
        };

    public static UpwindPhase FromSnapshot(UpwindPhaseDto dto)
    {
        var phase = new UpwindPhase
        {
            Waypoints = dto.Waypoints is not null ? PatternWaypoints.FromSnapshot(dto.Waypoints) : null,
            IsExtended = dto.IsExtended,
            TurnCrosswindArmed = dto.TurnCrosswindArmed ?? false,
            DepartureClimbTargetFt = dto.DepartureClimbTargetFt,
            LateralOffset = dto.LateralOffsetTargetNm is { } target
                ? new PatternLateralOffsetState
                {
                    TargetNm = target,
                    Direction = (TurnDirection)(dto.LateralOffsetDirection ?? 0),
                    Acquired = dto.LateralOffsetAcquired,
                }
                : null,
            Status = (PhaseStatus)dto.Status,
            ElapsedSeconds = dto.ElapsedSeconds,
            _targetLat = dto.TargetLat,
            _targetLon = dto.TargetLon,
            _upwindHeading = TrueHeading.FromSnapshot(dto.UpwindHeadingDeg),
            _minTurnAltitude = dto.MinTurnAltitude,
            _followExtensionWarningIssued = dto.FollowExtensionWarningIssued ?? false,
            _rejoinCenterline = dto.RejoinCenterline ?? false,
            _seenAssignedAltitudeFt = dto.SeenAssignedAltitudeFt,
            _assignedAltitudeBaselineRecorded = dto.AssignedAltitudeBaselineRecorded ?? false,
        };
        return phase;
    }

    protected override List<ClearanceRequirement> CreateRequirements() => [];
}

internal static partial class UpwindPhaseLog
{
    [LoggerMessage(Level = LogLevel.Debug, Message = "[Upwind] {Callsign}: started, hdg={Hdg:F0}, patternAlt={Alt:F0}ft, extended={Ext}")]
    internal static partial void UpwindStartedHdgPatternAltFtExtended(this ILogger logger, string callsign, double hdg, double alt, bool ext);

    [LoggerMessage(Level = LogLevel.Debug, Message = "[Upwind] {Callsign}: early crosswind turn (armed by TC during takeoff/climb)")]
    internal static partial void UpwindEarlyCrosswindTurnArmedBy(this ILogger logger, string callsign);

    [LoggerMessage(Level = LogLevel.Debug, Message = "[Upwind] {Callsign}: crosswind turn at departure end, alt={Alt:F0}ft")]
    internal static partial void UpwindCrosswindTurnAtDepartureEnd(this ILogger logger, string callsign, double alt);
}
