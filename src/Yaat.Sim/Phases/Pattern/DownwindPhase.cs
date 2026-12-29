using Microsoft.Extensions.Logging;
using Yaat.Sim.Commands;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Pilot;
using Yaat.Sim.Simulation.Snapshots;

namespace Yaat.Sim.Phases.Pattern;

/// <summary>
/// Downwind leg: fly opposite runway heading at pattern altitude.
/// Maintains downwind speed, level flight.
/// Completes when reaching the base turn waypoint.
/// </summary>
public sealed class DownwindPhase : Phase
{
    private static readonly ILogger Log = SimLog.CreateLogger("DownwindPhase");

    /// <summary>Along-track slop (nm) the abeam and base-turn triggers are armed with; shared with the
    /// callers that have to decide the same thresholds from outside the phase.</summary>
    public const double AlongTrackToleranceNm = 0.3;

    /// <summary>
    /// Along-track lead (nm) for the midfield point — the crossover exit, the midfield-downwind report,
    /// and the caller that decides whether there is any downwind left to fly before the crossover.
    /// Much tighter than <see cref="AlongTrackToleranceNm"/>: along-track grows monotonically along the
    /// leg, so a small lead cannot miss the trigger, while the turn-anticipation slop the abeam and
    /// base-turn triggers need starts the crossover 0.15 nm into a 0.9 nm runway's downwind (OAK 28R) —
    /// short of the midfield the aircraft was told to cross at.
    /// </summary>
    public const double MidfieldLeadNm = 0.05;

    /// <summary>
    /// How far past midfield (nm) the armed <c>REPORT MIDFIELD</c> report still says "midfield {side} downwind"; beyond
    /// it the pilot reports "past midfield", and from abeam the threshold on "abeam the numbers".
    /// </summary>
    public const double MidfieldReportBandNm = 0.1;

    // Downwind-track re-intercept. After a wrong-side / cross-runway MidfieldCrossing join the aircraft
    // can be left off the computed downwind line (e.g. dropped inside its own pattern); steer back onto
    // it rather than holding the wrong offset — which would make the base/final geometry (built for the
    // computed pattern width) turn early and overshoot onto the far side / a parallel runway. No-op once
    // established on the line (cross-track ≈ 0), so a normally-established downwind is unaffected. The steering law is
    // PatternTrackRejoin's.

    // Past-abeam descent planning: the shortest remaining downwind the line descent is spread over (a release right at
    // the base trigger), and the ground speed floor that keeps the planned rate finite for a slow or stationary aircraft.
    private const double MinDescentLegNm = 0.05;
    private const double MinDescentPlanningGroundSpeedKt = 60.0;

    private double _baseTurnAlongTrack;
    private double _abeamAlongTrack;
    private double _midfieldAlongTrack;
    private double _thresholdLat;
    private double _thresholdLon;
    private TrueHeading _downwindHeading;
    private bool _pastAbeam;

    // Held level past abeam (null = no hold latched).
    private double? _holdLevelFt;

    // The line descent's fixed altitude at the base trigger, re-planned toward every unheld tick (null = no line descent).
    private double? _descentTargetFt;

    // A controller altitude (CM/DM) issued during this leg; once set it owns the leg's altitude (AIM 4-4-10.a).
    private double? _controllerAltitudeFt;

    // The assigned altitude last seen, recorded at the leg's start; a change is a new controller assignment.
    private double? _seenAssignedAltitudeFt;

    // Restored from a recording without the baseline above: the next tick takes the assignment in force as the baseline.
    private bool _assignedAltitudeBaselinePending;
    private bool _midfieldBroadcastIssued;
    private bool _followExtensionWarningIssued;

    /// <summary>
    /// Set on the copy that resumes this leg after a boundary hold: its start reads past abeam and past midfield from the
    /// aircraft's position on the downwind line. Read in <see cref="OnStart"/> only, so it needs no snapshot field.
    /// </summary>
    private bool _resumeFromPosition;

    // This aircraft's along-track on the last tick its follow target flew an extended (EXT) downwind (null = never), and
    // that target's callsign: the mark counts only while the follow is still on that lead.
    private double? _lastExtendedLeadAlongTrack;
    private string? _lastExtendedLeadCallsign;

    public PatternWaypoints? Waypoints { get; set; }

    /// <summary>
    /// The aircraft has passed abeam the landing threshold on this leg, or started it with a short approach armed; false until the leg's
    /// tick has seen it.
    /// </summary>
    internal bool IsPastAbeam => _pastAbeam;

    /// <summary>
    /// The altitude this leg climbs or descends to when it starts: a controller altitude it carries, else pattern altitude;
    /// null without waypoints.
    /// </summary>
    internal double? PlannedLegAltitudeFt => _controllerAltitudeFt ?? HoldAltitudeUntilAbeamFt ?? Waypoints?.PatternAltitude;

    /// <summary>
    /// The altitude a CVA-built downwind (case C, or a wrong-side rejoin) holds until abeam the threshold in place of pattern
    /// altitude: the aircraft's own when cleared, so it neither climbs back to pattern altitude nor descends early. Null for
    /// every other pattern user, which targets pattern altitude.
    /// </summary>
    public double? HoldAltitudeUntilAbeamFt { get; set; }

    /// <summary>
    /// The controller-armed <c>REPORT MIDFIELD</c> report has been voiced on this lap's downwind (once per circuit). A
    /// downwind that re-creates this lap's on the same runway and side is built with it copied, so the lap is not reported
    /// twice: a 360's resumed copy, an <c>MLT</c>/<c>MRT</c> rebuild that keeps the runway and side, an <c>ELD</c>/<c>ERD</c>
    /// re-entry of the downwind being flown, and an <c>EXT DOWNWIND</c> issued on base. A leg that starts with it set also
    /// stands its midfield reminder down, which the report took the place of.
    /// </summary>
    public bool MidfieldReportIssued { get; set; }

    /// <summary>
    /// If true, the downwind leg is extended beyond the normal base turn point.
    /// Aircraft continues on downwind heading until told to turn base (TB command).
    /// </summary>
    public bool IsExtended { get; set; }

    /// <summary>
    /// If true, an SA (short approach) was armed before this leg activated.
    /// On the first tick after activation, the phase completes immediately so the
    /// PhaseList advances to BasePhase — mirroring the on-Downwind semantics of
    /// <see cref="PatternCommandHandler.TryMakeShortApproach"/>.
    /// </summary>
    public bool ShortApproachArmed { get; set; }

    /// <summary>
    /// If true, the leg re-intercepts the computed downwind track when the aircraft is off it. Set only
    /// for a downwind entered from a wrong-side / cross-runway <see cref="MidfieldCrossingPhase"/> join,
    /// which can drop the aircraft inside its own pattern; a normally-established downwind is already on
    /// the track, so this stays false there to leave that flow untouched.
    /// </summary>
    public bool RejoinTrack { get; set; }

    /// <summary>
    /// If true, the leg ends at midfield (<see cref="PatternGeometry.MidfieldAlongTrackNm"/> — the same
    /// point the midfield broadcast uses) instead of at the base turn, and never starts the past-abeam
    /// descent. Set for the first leg of an in-pattern crossover to a parallel runway: the aircraft
    /// flies its current downwind up to midfield, then turns across the field at pattern altitude.
    /// </summary>
    public bool ExitAtMidfield { get; set; }

    /// <summary>
    /// Active lateral offset state set by OFL/OFR. While non-null, OnTick overrides
    /// <c>TargetTrueHeading</c> via <see cref="PatternLateralOffsetHelper"/> to
    /// dogleg perpendicular to the leg, then hold a parallel track once acquired.
    /// Discarded when the phase completes — no carry-over into BasePhase.
    /// </summary>
    public PatternLateralOffsetState? LateralOffset { get; set; }

    public override string Name => "Downwind";
    public override bool ManagesSpeed => true;

    public override void OnStart(PhaseContext ctx)
    {
        if (Waypoints is null)
        {
            return;
        }

        _thresholdLat = Waypoints.ThresholdLat;
        _thresholdLon = Waypoints.ThresholdLon;
        _downwindHeading = Waypoints.DownwindHeading;

        _pastAbeam = false;
        _holdLevelFt = null;
        _descentTargetFt = null;
        ResetLegLatches(ctx);

        _abeamAlongTrack = GeoMath.AlongTrackDistanceNm(
            Waypoints.DownwindAbeamLat,
            Waypoints.DownwindAbeamLon,
            _thresholdLat,
            _thresholdLon,
            _downwindHeading
        );

        _baseTurnAlongTrack = GeoMath.AlongTrackDistanceNm(
            Waypoints.BaseTurnLat,
            Waypoints.BaseTurnLon,
            _thresholdLat,
            _thresholdLon,
            _downwindHeading
        );

        _midfieldAlongTrack = PatternGeometry.MidfieldAlongTrackNm(Waypoints);

        double startAlongTrack = GeoMath.AlongTrackDistanceNm(ctx.Aircraft.Position, new LatLon(_thresholdLat, _thresholdLon), _downwindHeading);
        ApplyResumeLatches(startAlongTrack);
        ReportDownwindStart(ctx, Waypoints.Direction, startAlongTrack);

        // Short approach armed before activation — compress the past-abeam extension
        // so the base turn fires near abeam-the-threshold instead of after the normal
        // category extension. AIM 4-3-3 lets pilots vary pattern size; the shrunk
        // extension keeps geometry sane (no teleport, base turn is still discrete).
        if (ShortApproachArmed)
        {
            _baseTurnAlongTrack = _abeamAlongTrack + CategoryPerformance.ShortApproachBaseExtensionNm(ctx.Category);
        }

        ctx.Targets.TargetTrueHeading = Waypoints.DownwindHeading;
        ctx.Targets.PreferredTurnDirection = null;
        if (!ctx.Targets.HasExplicitTurnRate)
        {
            ctx.Targets.TurnRateOverride = PatternCompression.TurnRate(Waypoints, ctx.Category);
        }
        ctx.Targets.NavigationRoute.Clear();

        ApplyStartAltitudeTargets(ctx, Waypoints, startAlongTrack);
        StartLegSpeed(ctx, Waypoints);

        Log.DownwindStartedHdgPatternAltFtExtended(ctx.Aircraft.Callsign, Waypoints.DownwindHeading.Degrees, Waypoints.PatternAltitude, IsExtended);
    }

    /// <summary>
    /// The controller altitude and the midfield reminder start clear on a new leg. A leg resumed after a boundary hold keeps
    /// the ones the leg it replaces carried over, so a CM/DM issued on that leg still stands and its reminder is not repeated.
    /// </summary>
    private void ResetLegLatches(PhaseContext ctx)
    {
        if (_resumeFromPosition)
        {
            return;
        }

        _controllerAltitudeFt = null;
        _seenAssignedAltitudeFt = ctx.Targets.AssignedAltitude;
        _assignedAltitudeBaselinePending = false;
        _midfieldBroadcastIssued = false;
    }

    /// <summary>
    /// A leg resumed after a boundary hold at or past midfield owes no midfield reminder: the aircraft has flown past that
    /// point. Past abeam is not latched here: the first tick's abeam check latches it and starts the descent.
    /// </summary>
    private void ApplyResumeLatches(double startAlongTrack)
    {
        if (_resumeFromPosition && (startAlongTrack >= _midfieldAlongTrack - MidfieldLeadNm))
        {
            _midfieldBroadcastIssued = true;
        }
    }

    /// <summary>
    /// Downwind speed (per-type if available). A controller speed assignment outranks the leg baseline — per 7110.65 §5-7-4
    /// only the controller terminates a speed adjustment, so reaching the next leg must not revert it.
    /// </summary>
    private static void StartLegSpeed(PhaseContext ctx, PatternWaypoints waypoints)
    {
        if (!ctx.Targets.HasExplicitSpeedCommand)
        {
            ctx.Targets.TargetSpeed = PatternCompression.DownwindSpeed(waypoints, ctx.AircraftType, ctx.Category);
        }
    }

    /// <summary>
    /// The leg's opening altitude targets. A short approach armed before the leg descends at once; a leg resumed after a
    /// boundary hold with a controller altitude from the leg it replaces holds that altitude (AIM 4-4-10.a); otherwise the leg
    /// targets pattern altitude, or the CVA hold (<see cref="HoldAltitudeUntilAbeamFt"/>) when one is set.
    /// </summary>
    private void ApplyStartAltitudeTargets(PhaseContext ctx, PatternWaypoints waypoints, double startAlongTrack)
    {
        if (_resumeFromPosition && (_controllerAltitudeFt is { } controllerAltitudeFt))
        {
            ctx.Targets.TargetAltitude = controllerAltitudeFt;
            ctx.Targets.DesiredVerticalRate = null;
            return;
        }

        if (ShortApproachArmed)
        {
            // Pilot aware of upcoming short approach — start descending immediately
            // rather than waiting for abeam. Real pilots issued an SA earlier than
            // the leg begin descent on crosswind/early-downwind so the GS-intercept
            // altitude is reached by the (compressed) base-turn point. Mark _pastAbeam
            // so OnTick's normal abeam-trigger doesn't re-overwrite the targets.
            _pastAbeam = true;
            ApplyPastAbeamDescentTargets(ctx, startAlongTrack);
            return;
        }

        // Target pattern altitude, or the altitude a CVA-built leg holds to abeam. If still above it (e.g., from a high
        // pattern entry), continue descending at the pattern rate instead of using the slower default.
        double legAltitudeFt = PatternAltitudeFloor.Clamp(ctx.Aircraft.Phases, HoldAltitudeUntilAbeamFt ?? waypoints.PatternAltitude);
        ctx.Targets.TargetAltitude = legAltitudeFt;
        ctx.Targets.DesiredVerticalRate =
            (ctx.Aircraft.Altitude > legAltitudeFt + 100) ? -CategoryPerformance.PatternDescentRate(ctx.Category) : null;
    }

    public override bool OnTick(PhaseContext ctx)
    {
        // Lead-not-found / lead-on-ground / runaway-distance watchdog. Clears
        // FollowingCallsign + emits the appropriate pilot transmission so a
        // pattern-phase follower doesn't keep a stale follow target after the
        // lead despawns or lands. A cancel can now also end a visual approach
        // outright (VisualApproachHelper), replacing or clearing this phase list
        // mid-tick — bail out of the tick when it fires.
        if (AirborneFollowHelper.CheckLeadLifecycle(ctx))
        {
            return false;
        }

        ApplyLateralSteering(ctx);

        double aircraftAlongTrack = GeoMath.AlongTrackDistanceNm(ctx.Aircraft.Position, new LatLon(_thresholdLat, _thresholdLon), _downwindHeading);

        // Crossover exit: hand off at midfield, before any descent or base-turn logic. The aircraft
        // is leaving this downwind for the parallel runway's, so it holds pattern altitude and never
        // starts the past-abeam descent toward a base turn it will not fly.
        if (ExitAtMidfield && (aircraftAlongTrack >= _midfieldAlongTrack - MidfieldLeadNm))
        {
            Log.DownwindMidfieldReachedExitingDownwindFor(ctx.Aircraft.Callsign);
            return true;
        }

        ReportMidfieldIfDue(ctx, aircraftAlongTrack);
        BroadcastMidfieldOnce(ctx, aircraftAlongTrack);

        // The descent itself starts below, once the hold decision for this tick is known.
        bool reachedAbeamThisTick = HandleAbeam(ctx, aircraftAlongTrack);
        AdjustSpeedForFollow(ctx);
        TrackControllerAltitude(ctx);

        if (HoldDownwind(ctx, aircraftAlongTrack))
        {
            return false;
        }

        bool baseTriggerReached = aircraftAlongTrack >= BaseTriggerAlongTrackNm(ctx);
        UpdatePastAbeamDescent(ctx, aircraftAlongTrack, reachedAbeamThisTick, baseTriggerReached);

        if (baseTriggerReached)
        {
            Log.DownwindBaseTurnPointReachedAlt(ctx.Aircraft.Callsign, ctx.Aircraft.Altitude);
        }

        return baseTriggerReached;
    }

    /// <summary>
    /// Steers the leg laterally: the OFL/OFR dogleg and parallel hold, else the re-intercept of the computed
    /// downwind line after a wrong-side / cross-runway join.
    /// </summary>
    private void ApplyLateralSteering(PhaseContext ctx)
    {
        // OFL/OFR lateral dogleg + parallel hold. Reference point must be ON the
        // downwind track (not the runway centerline) — abeam-the-threshold is the
        // canonical on-track waypoint. Runs every tick while active so the heading
        // target tracks acquisition; downstream completion logic (abeam, base-turn)
        // uses along-track distance and is unaffected by the perpendicular offset.
        if (LateralOffset is not null && Waypoints is not null)
        {
            ctx.Targets.TargetTrueHeading = PatternLateralOffsetHelper.ComputeTargetHeading(
                ctx,
                _downwindHeading,
                new LatLon(Waypoints.DownwindAbeamLat, Waypoints.DownwindAbeamLon),
                LateralOffset
            );
        }
        else if ((RejoinTrack || (Waypoints?.CompressedTurnRateDegPerSec is not null)) && (Waypoints is { } waypoints))
        {
            RejoinDownwindTrack(ctx, waypoints);
        }
    }

    /// <summary>
    /// Re-intercept the computed downwind line (through the abeam point, on the downwind heading) when the aircraft
    /// is off it — turn toward the line with a bounded intercept angle, decreasing to zero as it re-establishes.
    /// See <see cref="PatternTrackRejoin.TrackToleranceNm"/>.
    /// </summary>
    private void RejoinDownwindTrack(PhaseContext ctx, PatternWaypoints waypoints) =>
        ctx.Targets.TargetTrueHeading = PatternTrackRejoin.HeadingToRejoin(
            ctx.Aircraft.Position,
            new LatLon(waypoints.DownwindAbeamLat, waypoints.DownwindAbeamLon),
            _downwindHeading
        );

    /// <summary>The controller-armed midfield report fires whatever the landing clearance, and replaces this leg's reminder.</summary>
    private void ReportMidfieldIfDue(PhaseContext ctx, double aircraftAlongTrack)
    {
        if ((Waypoints is { } waypoints) && IsMidfieldReportDue(ctx, aircraftAlongTrack))
        {
            ReportMidfield(ctx, waypoints.Direction, aircraftAlongTrack);
        }
    }

    /// <summary>
    /// Midfield downwind broadcast: remind controller if no landing clearance.
    /// Solo-training VFR pattern aircraft voice the reminder as delayed pilot speech.
    /// RPO mode keeps the controller-facing warning (PendingWarnings).
    /// An extended downwind (EXT) is itself a controller sequencing instruction —
    /// the aircraft is being actively managed, so the "uncleared" nag is suppressed.
    /// The armed report, voiced on this lap (here or on the leg this one re-creates), stands for the reminder.
    /// </summary>
    private void BroadcastMidfieldOnce(PhaseContext ctx, double aircraftAlongTrack)
    {
        if (_midfieldBroadcastIssued || MidfieldReportIssued || ctx.AutoClearedToLand)
        {
            return;
        }

        if (!(aircraftAlongTrack >= _midfieldAlongTrack - MidfieldLeadNm))
        {
            return;
        }

        _midfieldBroadcastIssued = true;
        if (HasLandingClearance(ctx) || IsExtended)
        {
            return;
        }

        VoiceMidfieldReminder(ctx);
    }

    /// <summary>Voices the midfield reminder the way this leg is being flown: solo-training pilot speech, else the RPO warning.</summary>
    private static void VoiceMidfieldReminder(PhaseContext ctx)
    {
        string runwayId = RunwayIdentifier.ToDisplayDesignator(ctx.Runway?.Designator ?? "unknown");
        if (ctx.SoloTrainingMode && ctx.Aircraft.FlightPlan.IsVfr)
        {
            PilotResponder.QueueSoloPilotTransmission(
                ctx.Aircraft,
                PilotResponder.BuildMidfieldDownwindReminder(ctx.Aircraft, runwayId),
                PilotTransmissionKind.Proactive,
                initialContact: false
            );
            return;
        }

        PilotResponder.RouteRpoTransmission(
            ctx.Aircraft,
            ctx.SoloTrainingMode,
            ctx.RpoShowPilotSpeech,
            PilotResponder.BuildMidfieldDownwindReminder(ctx.Aircraft, runwayId),
            $"{ctx.Aircraft.Callsign} midfield downwind runway {runwayId}"
        );
    }

    /// <summary>
    /// Abeam the approach end: pattern altitude (or a CVA-built leg's <see cref="HoldAltitudeUntilAbeamFt"/>) is held to
    /// here (AC 90-66C §11.4), so the test has no along-track slop. Returns true on the tick the threshold is first reached.
    /// </summary>
    private bool HandleAbeam(PhaseContext ctx, double aircraftAlongTrack)
    {
        if (_pastAbeam || (Waypoints is not { } waypoints) || !(aircraftAlongTrack >= _abeamAlongTrack))
        {
            return false;
        }

        _pastAbeam = true;
        Log.DownwindAbeamThreshold(ctx.Aircraft.Callsign);

        // Begin decelerating toward base speed, unless the controller assigned a speed
        // (7110.65 §5-7-4).
        if (!ctx.Targets.HasExplicitSpeedCommand)
        {
            ctx.Targets.TargetSpeed = PatternCompression.BaseSpeed(waypoints, ctx.AircraftType, ctx.Category);
        }

        return true;
    }

    /// <summary>
    /// Follow speed adjustment: modulate speed based on distance to leader.
    /// Feed the phase baseline (not the previous tick's adjusted target) into the
    /// helper — otherwise the +MaxSpeedAdjustKts clamp compounds each tick and
    /// lets IAS escape the stabilized-approach gate downstream. Gate on the follow
    /// target, NOT on TargetSpeed: physics snaps TargetSpeed to null once the leg
    /// speed is reached, so gating on it silently stops spacing for a settled follower.
    /// </summary>
    private void AdjustSpeedForFollow(PhaseContext ctx)
    {
        if (ctx.Aircraft.Approach.FollowingCallsign is null)
        {
            return;
        }

        double baseline = _pastAbeam
            ? PatternCompression.BaseSpeed(Waypoints, ctx.AircraftType, ctx.Category)
            : PatternCompression.DownwindSpeed(Waypoints, ctx.AircraftType, ctx.Category);
        double minSpeed = AircraftPerformance.ApproachSpeed(ctx.AircraftType, ctx.Category);
        double? adjusted = AirborneFollowHelper.GetAdjustedSpeed(ctx, baseline, minSpeed, AirborneFollowHelper.MaxSpeedAdjustKts);
        if (adjusted is not null)
        {
            // Spacing only ever SLOWS the follower below the leg baseline; a too-far
            // lead is handled laterally (extend/hold base turn), not by accelerating.
            ctx.Targets.TargetSpeed = Math.Min(adjusted.Value, baseline);
        }
    }

    /// <summary>
    /// An extended downwind (EXT; 7110.65 §3-8-1 "EXTEND DOWNWIND", with "tower will call your base" in the
    /// examples at §3-9-4 and §3-10-5) waits for the TB command. Otherwise hold the base turn if
    /// following traffic and either (a) too close to a same-leg leader [proximity], (b) a pattern-flow-ahead leader is still forward of
    /// the 3-9 line — never bypassed, a base turn now would cut in front of it (14 CFR
    /// §91.113(g)) — or (c) turning base now would put the follower over the threshold
    /// before the leader is clear of the runway / too tightly behind it on final
    /// [sequencing, judged by projected ETAs]. A deliberate short approach waives (c)
    /// only: the controller has taken the spacing, not the prohibition on cutting in.
    ///
    /// A follower does NOT turn base on its own to escape the hold: it keeps flying
    /// the downwind until it is genuinely sequenced behind (the hold clears) or the
    /// controller issues a turn. Past MaxFollowExtensionNm it advises once ("extending
    /// downwind … unable to turn") so the controller can re-sequence, then keeps going.
    /// Returns true when the leg is held this tick.
    /// </summary>
    private bool HoldDownwind(PhaseContext ctx, double aircraftAlongTrack)
    {
        MarkExtendedLead(ctx, aircraftAlongTrack);
        bool followHold = !IsExtended && IsFollowHoldInForce(ctx, aircraftAlongTrack);
        if (!IsExtended && !followHold)
        {
            return false;
        }

        if (followHold && !TryGiveUpFollowAtExtensionLimit(ctx, aircraftAlongTrack))
        {
            AdviseFollowExtensionOnce(ctx, aircraftAlongTrack);
        }

        HoldLevelPastAbeam(ctx);
        return true;
    }

    /// <summary>
    /// Start the descent at abeam, or on the release of a hold that kept the aircraft level past abeam; re-plan
    /// its rate every other unheld tick. A release at or past the base trigger leaves the descent to BasePhase,
    /// which plans it from there, and a controller altitude issued during the leg is never descended away from.
    /// </summary>
    private void UpdatePastAbeamDescent(PhaseContext ctx, double aircraftAlongTrack, bool reachedAbeamThisTick, bool baseTriggerReached)
    {
        if (_pastAbeam && (reachedAbeamThisTick || (_holdLevelFt is not null)))
        {
            _holdLevelFt = null;
            if (!baseTriggerReached && (_controllerAltitudeFt is null))
            {
                Log.DownwindBeginningDescentAltFt(ctx.Aircraft.Callsign, ctx.Aircraft.Altitude);
                ApplyPastAbeamDescentTargets(ctx, aircraftAlongTrack);
            }
        }
        else if (!baseTriggerReached)
        {
            ReplanLineDescent(ctx, aircraftAlongTrack);
        }
    }

    /// <summary>
    /// The call owed as the leg starts. With <c>REPORT MIDFIELD</c> owed, a downwind started at or past the midfield
    /// trigger, or a join that hands over within <see cref="MidfieldCrossingPhase.ArrivalNm"/> short of it, voices the
    /// midfield report now, worded by position, in place of the "turning downwind" call: one transmission answers both
    /// armed reports for that lap. Otherwise the armed "turning downwind" report, if any.
    /// </summary>
    private void ReportDownwindStart(PhaseContext ctx, PatternDirection side, double startAlongTrack)
    {
        double joinReachNm = IsJoin(ctx) ? MidfieldCrossingPhase.ArrivalNm : 0.0;
        if (IsMidfieldReportDue(ctx, startAlongTrack + joinReachNm))
        {
            ReportMidfield(ctx, side, startAlongTrack);
            return;
        }

        // A leg resumed after a boundary hold is not a turn onto the downwind: it makes no "turning downwind" call.
        if (!_resumeFromPosition)
        {
            PatternReportHelper.EmitTurningLeg(ctx, ReportTrigger.Downwind);
        }
    }

    /// <summary>
    /// A join: the phase before the current downwind is a pattern entry, a midfield crossing or a teardrop re-entry. A
    /// downwind after a crosswind, a 360's resumed copy, an <c>MLT</c>/<c>MRT</c> rebuild and a downwind first in the list
    /// are not joins.
    /// </summary>
    private static bool IsJoin(PhaseContext ctx) =>
        (ctx.Aircraft.Phases is { } phases)
        && (phases.Phases.ElementAtOrDefault(phases.CurrentIndex - 1) is PatternEntryPhase or MidfieldCrossingPhase or TeardropReentryPhase);

    /// <summary>
    /// True when the controller-armed <c>REPORT MIDFIELD</c> report is owed on this leg: armed, not yet voiced on it, the
    /// aircraft at or past the midfield trigger, and this is the downwind that leads to the landing (a crossover's exit
    /// leg leaves at midfield for the parallel, whose downwind voices it instead).
    /// </summary>
    private bool IsMidfieldReportDue(PhaseContext ctx, double aircraftAlongTrack) =>
        !MidfieldReportIssued
        && !ExitAtMidfield
        && PatternReportHelper.IsLegArmed(ctx.Aircraft.Approach, ReportTrigger.Midfield)
        && (aircraftAlongTrack >= _midfieldAlongTrack - MidfieldLeadNm);

    /// <summary>Voices the armed midfield report once for this leg; it also stands for the leg's midfield reminder.</summary>
    private void ReportMidfield(PhaseContext ctx, PatternDirection side, double aircraftAlongTrack)
    {
        MidfieldReportIssued = true;
        _midfieldBroadcastIssued = true;
        MidfieldReportPosition position =
            aircraftAlongTrack < _midfieldAlongTrack + MidfieldReportBandNm ? MidfieldReportPosition.Midfield
            : aircraftAlongTrack < _abeamAlongTrack ? MidfieldReportPosition.PastMidfield
            : MidfieldReportPosition.AbeamNumbers;
        Log.DownwindMidfieldReport(ctx.Aircraft.Callsign, position);
        PatternReportHelper.EmitMidfieldDownwind(ctx, side, position);
    }

    private bool IsFollowHoldInForce(PhaseContext ctx, double aircraftAlongTrack)
    {
        bool holdForProximity = AirborneFollowHelper.ShouldExtendDownwind(ctx);
        bool holdForSameDownwind = IsSameDownwindHoldInForce(ctx, aircraftAlongTrack);
        bool leadStillForward = AirborneFollowHelper.IsFlowAheadLeadForwardOfWingline(ctx);
        bool wantsSequenceHold =
            leadStillForward || (!ShortApproachArmed && Waypoints is not null && AirborneFollowHelper.ShouldHoldForLeadSequencing(ctx, Waypoints));
        return holdForProximity || holdForSameDownwind || wantsSequenceHold;
    }

    /// <summary>
    /// At the base trigger or past it, behind a lead still on this downwind that a base turned now would roll out short of
    /// the pattern spacing behind (<see cref="AirborneFollowHelper.ShouldHoldForSameDownwindSpacing"/>): the base turn waits.
    /// </summary>
    private bool IsSameDownwindHoldInForce(PhaseContext ctx, double aircraftAlongTrack) =>
        (aircraftAlongTrack >= _baseTurnAlongTrack - AlongTrackToleranceNm) && AirborneFollowHelper.ShouldHoldForSameDownwindSpacing(ctx);

    /// <summary>
    /// <see cref="VfrFollowPhase.BaseExtensionLimitNm"/> past the base point, or past where the follower was when its lead
    /// stopped flying an extended downwind if that is farther, held behind a lead the give-up applies to
    /// (<see cref="AirborneFollowHelper.IsExtensionLimitLead"/>), the follower gives up the follow and keeps the extended
    /// downwind (<see cref="AirborneFollowHelper.EndFollowAtExtensionLimit"/>). Behind an extended (<c>EXT</c>) lead the
    /// follower keeps the follow and advises at <see cref="AirborneFollowHelper.MaxFollowExtensionNm"/>.
    /// </summary>
    /// <returns>True when the follow was ended this tick.</returns>
    private bool TryGiveUpFollowAtExtensionLimit(PhaseContext ctx, double aircraftAlongTrack) =>
        (aircraftAlongTrack >= GiveUpCountStartAlongTrack(ctx) + VfrFollowPhase.BaseExtensionLimitNm)
        && AirborneFollowHelper.IsExtensionLimitLead(ctx)
        && AirborneFollowHelper.EndFollowAtExtensionLimit(ctx);

    /// <summary>
    /// Where the follow give-up's count starts: the base point, or the last point behind an extended lead if farther and the
    /// follow is still on that lead (a re-FOLLOW of another lead counts from the base point).
    /// </summary>
    private double GiveUpCountStartAlongTrack(PhaseContext ctx) =>
        (_lastExtendedLeadAlongTrack is { } mark)
        && string.Equals(_lastExtendedLeadCallsign, ctx.Aircraft.Approach.FollowingCallsign, StringComparison.Ordinal)
            ? Math.Max(_baseTurnAlongTrack, mark)
            : _baseTurnAlongTrack;

    /// <summary>
    /// While the follow target flies an extended (<c>EXT</c>) downwind, records where this aircraft is: once that lead is
    /// turned or released, the follow give-up counts from the last such point (<see cref="TryGiveUpFollowAtExtensionLimit"/>).
    /// </summary>
    private void MarkExtendedLead(PhaseContext ctx, double aircraftAlongTrack)
    {
        if (AirborneFollowHelper.IsFollowingExtendedDownwindLead(ctx))
        {
            _lastExtendedLeadAlongTrack = aircraftAlongTrack;
            _lastExtendedLeadCallsign = ctx.Aircraft.Approach.FollowingCallsign;
        }
    }

    /// <summary>
    /// A fresh copy of this downwind for the aircraft to resume after a 360: same waypoints and extension, and this lap's
    /// latches (<see cref="MidfieldReportIssued"/>, the follow-extension advisory, the follow give-up's restart mark).
    /// </summary>
    internal DownwindPhase CloneForResume()
    {
        var resume = new DownwindPhase
        {
            Waypoints = Waypoints,
            IsExtended = IsExtended,
            HoldAltitudeUntilAbeamFt = HoldAltitudeUntilAbeamFt,
            MidfieldReportIssued = MidfieldReportIssued,
            _followExtensionWarningIssued = _followExtensionWarningIssued,
        };
        resume.CarryExtendedLeadMark(this);
        return resume;
    }

    /// <inheritdoc/>
    public override bool CanSuspendForBoundaryHold(PhaseContext ctx) => true;

    /// <summary>
    /// A restart copy built on <see cref="CloneForResume"/>, carrying the leg's offset (re-acquired from the new position),
    /// short-approach and crossover settings, this lap's midfield reminder and a CM/DM issued on the leg, that re-intercepts
    /// the downwind line (<see cref="RejoinTrack"/>) after the orbit and makes no "turning downwind" call. Past midfield is
    /// re-derived from where the aircraft is on the downwind line when it starts, and past abeam on its first tick, never
    /// reset: a copy that forgot it was past abeam would re-level at pattern altitude.
    /// </summary>
    public override HoldResume ResumeAfterBoundaryHold(PhaseContext ctx)
    {
        DownwindPhase resume = CloneForResume();
        resume.RejoinTrack = true;
        resume.LateralOffset = PatternLateralOffsetState.Reacquire(LateralOffset);
        resume.ShortApproachArmed = ShortApproachArmed;
        resume.ExitAtMidfield = ExitAtMidfield;
        resume._midfieldBroadcastIssued = _midfieldBroadcastIssued;
        // A CM issued during the hold, which the held leg never ticked to see, is newer than one it saw on the leg.
        resume._controllerAltitudeFt =
            ResumedLegAltitude.IssuedOnLeg(ctx.Targets, !_assignedAltitudeBaselinePending, _seenAssignedAltitudeFt) ?? _controllerAltitudeFt;
        resume._seenAssignedAltitudeFt = _seenAssignedAltitudeFt;
        resume._assignedAltitudeBaselinePending = _assignedAltitudeBaselinePending;
        resume._resumeFromPosition = true;
        return HoldResume.RestartWith(resume);
    }

    /// <summary>Takes <paramref name="replaced"/>'s follow give-up restart mark, for a downwind that re-creates this lap's.</summary>
    internal void CarryExtendedLeadMark(DownwindPhase replaced)
    {
        _lastExtendedLeadAlongTrack = replaced._lastExtendedLeadAlongTrack;
        _lastExtendedLeadCallsign = replaced._lastExtendedLeadCallsign;
    }

    private void AdviseFollowExtensionOnce(PhaseContext ctx, double aircraftAlongTrack)
    {
        bool pastExtensionCap = aircraftAlongTrack >= _baseTurnAlongTrack + AirborneFollowHelper.MaxFollowExtensionNm;
        if (pastExtensionCap && !_followExtensionWarningIssued && (ctx.Aircraft.Approach.FollowingCallsign is { } followTarget))
        {
            PilotResponder.RouteByTunedPosition(
                ctx.Aircraft,
                PilotReportRouting.From(ctx),
                PilotResponder.BuildFollowExtendingUnableToTurn(ctx.Aircraft, followTarget, "downwind")
            );
            _followExtensionWarningIssued = true;
        }
    }

    /// <summary>
    /// A controller altitude wins over the pattern profile (AIM 4-4-10.a). A change of <see cref="ControlTargets.AssignedAltitude"/>
    /// since the leg started is a CM/DM issued on this downwind: it becomes the leg's altitude, a latched hold re-latches at
    /// it, and the line descent stops re-planning so the controller's target stands. An assignment already in force when the
    /// leg started is not one: the leg targets pattern altitude from its start, as before any hold.
    /// </summary>
    private void TrackControllerAltitude(PhaseContext ctx)
    {
        double? assigned = ctx.Targets.AssignedAltitude;
        if (_assignedAltitudeBaselinePending)
        {
            _seenAssignedAltitudeFt = assigned;
            _assignedAltitudeBaselinePending = false;
            return;
        }

        if (assigned == _seenAssignedAltitudeFt)
        {
            return;
        }

        _seenAssignedAltitudeFt = assigned;
        if (assigned is not { } controllerAltitudeFt)
        {
            return;
        }

        _controllerAltitudeFt = controllerAltitudeFt;
        _descentTargetFt = null;
        ctx.Targets.DesiredVerticalRate = null;
        if (_holdLevelFt is not null)
        {
            _holdLevelFt = controllerAltitudeFt;
        }

        Log.DownwindControllerAltitudeFtOwnsThe(ctx.Aircraft.Callsign, controllerAltitudeFt);
    }

    /// <summary>
    /// A held downwind past abeam flies level at the lower of its present altitude and pattern altitude: a hold in force at
    /// abeam keeps pattern altitude (a CVA-built leg held above it descends to it, below it stays where it is), and one that
    /// begins mid-descent levels off where it is; a controller altitude issued on this leg is the level instead. The level is
    /// latched on the first held tick and only a new controller altitude moves it, so the pattern never ratchets it and
    /// never commands a climb back up the pattern. Before abeam the leg targets pattern altitude, or the CVA hold
    /// (<see cref="HoldAltitudeUntilAbeamFt"/>) when one is set.
    /// </summary>
    private void HoldLevelPastAbeam(PhaseContext ctx)
    {
        if (!_pastAbeam || (Waypoints is null))
        {
            return;
        }

        if (_holdLevelFt is null)
        {
            _holdLevelFt = PatternAltitudeFloor.Clamp(
                ctx.Aircraft.Phases,
                _controllerAltitudeFt ?? Math.Min(ctx.Aircraft.Altitude, Waypoints.PatternAltitude)
            );
            Log.DownwindDownwindHeldLevelAtFt(ctx.Aircraft.Callsign, _holdLevelFt);
        }

        _descentTargetFt = null;
        ctx.Targets.TargetAltitude = _holdLevelFt;
        ctx.Targets.DesiredVerticalRate = null;
    }

    /// <summary>
    /// Re-plans the line descent's rate toward its fixed altitude at the base trigger from where the aircraft is now, so
    /// the flown profile stays on the line as the aircraft slows to base speed. Stops once the aircraft is at that altitude.
    /// </summary>
    private void ReplanLineDescent(PhaseContext ctx, double aircraftAlongTrack)
    {
        if (_descentTargetFt is not { } plannedFt)
        {
            return;
        }

        double targetFt = PatternAltitudeFloor.Clamp(ctx.Aircraft.Phases, plannedFt);
        double deltaFt = ctx.Aircraft.Altitude - targetFt;
        if (deltaFt <= 0)
        {
            _descentTargetFt = null;
            return;
        }

        ctx.Targets.TargetAltitude = targetFt;
        ctx.Targets.DesiredVerticalRate = -LineDescentRateFpm(ctx, aircraftAlongTrack, deltaFt);
    }

    /// <summary>The rate that loses <paramref name="deltaFt"/> over the downwind left to the base trigger at the present
    /// ground speed, capped at the descent ceiling <see cref="BasePhase"/> plans the base with.</summary>
    private double LineDescentRateFpm(PhaseContext ctx, double aircraftAlongTrack, double deltaFt)
    {
        double remainingDwNm = Math.Max(_baseTurnAlongTrack - AlongTrackToleranceNm - aircraftAlongTrack, MinDescentLegNm);
        double groundSpeedKt = Math.Max(ctx.Aircraft.GroundSpeed, MinDescentPlanningGroundSpeedKt);
        double timeMinToBaseTrigger = remainingDwNm / (groundSpeedKt / 60.0);
        return Math.Min(deltaFt / timeMinToBaseTrigger, BasePhase.MaxDescentRateFpm(groundSpeedKt, ctx.Category));
    }

    /// <summary>
    /// Compress the base-turn target so the aircraft turns base from its current
    /// position rather than continuing to the normal category extension. Called by
    /// <see cref="PatternCommandHandler.TryMakeShortApproach"/> when SA is issued
    /// while this leg is already active. The aircraft rolls into base via the normal
    /// turn-rate / bank logic on the next tick — no teleport (AIM 4-3-5 forbids
    /// abrupt unexpected maneuvers). Also lowers the descent target / steepens the
    /// rate so the altitude profile lines up with the compressed final-approach
    /// length (Jet 1.5 nm, Piston 0.5 nm — see <see cref="CategoryPerformance.MinShortApproachFinalNm"/>).
    /// </summary>
    public void ApplyShortApproach(PhaseContext ctx)
    {
        ShortApproachArmed = true;

        if (Waypoints is null)
        {
            return;
        }

        double currentAlongTrack = GeoMath.AlongTrackDistanceNm(ctx.Aircraft.Position, new LatLon(_thresholdLat, _thresholdLon), _downwindHeading);

        double compressedExtension = _abeamAlongTrack + CategoryPerformance.ShortApproachBaseExtensionNm(ctx.Category);

        // Take the further of the two so the aircraft never reverses backward to a
        // base turn point it has already passed: clamp to current along-track.
        double newBaseTurn = Math.Max(compressedExtension, currentAlongTrack);
        if (newBaseTurn < _baseTurnAlongTrack)
        {
            _baseTurnAlongTrack = newBaseTurn;
        }

        // If past abeam (descent already started), recompute targets so the
        // altitude profile reflects the compressed geometry. Mid-leg SA implies
        // a steeper descent to make the new base-turn altitude. A held leg stays
        // level; its release plans the descent.
        if (_pastAbeam && (_holdLevelFt is null))
        {
            ApplyPastAbeamDescentTargets(ctx, currentAlongTrack);
        }
    }

    /// <summary>
    /// Reverse <see cref="ApplyShortApproach"/> by restoring the original base-turn
    /// along-track from <see cref="Waypoints"/>. Called by MNA. If the aircraft has
    /// already passed the original base-turn point under SA, the restored value sits
    /// behind the aircraft — OnTick still reports completion on the next tick, which
    /// is the right behavior (you can't un-shorten an already-flown pattern).
    /// </summary>
    public void RemoveShortApproach(PhaseContext ctx)
    {
        ShortApproachArmed = false;

        if (Waypoints is null)
        {
            return;
        }

        _baseTurnAlongTrack = GeoMath.AlongTrackDistanceNm(
            Waypoints.BaseTurnLat,
            Waypoints.BaseTurnLon,
            _thresholdLat,
            _thresholdLon,
            _downwindHeading
        );

        // A held leg stays level and a controller altitude stands; neither plans the line descent here.
        if (_pastAbeam && (_holdLevelFt is null) && (_controllerAltitudeFt is null))
        {
            double currentAlongTrack = GeoMath.AlongTrackDistanceNm(
                ctx.Aircraft.Position,
                new LatLon(_thresholdLat, _thresholdLon),
                _downwindHeading
            );
            ApplyPastAbeamDescentTargets(ctx, currentAlongTrack);
        }
    }

    /// <summary>
    /// True once <paramref name="position"/> has reached or passed this leg's base-turn
    /// point along the downwind axis — the same threshold <see cref="OnTick"/> uses to
    /// complete the leg. An aircraft still on the downwind past this point is holding the
    /// leg out (a controller EXT, its own follow-hold, or a proximity/sequence hold) rather
    /// than progressing, so it has deferred its base turn and stays ahead in the landing
    /// sequence. Used to sequence a same-leg follower behind such a lead. Returns false when
    /// the leg's geometry is not yet initialized (<see cref="Waypoints"/> unset), so an
    /// uninitialized phase never reads as "past base turn". This overload has no turn model, so it measures to the unled
    /// threshold (<see cref="TurnModel.Instant"/>); a caller without a per-tick context uses it.
    /// </summary>
    public bool HasReachedBaseTurnPoint(LatLon position) =>
        Waypoints is not null
        && GeoMath.AlongTrackDistanceNm(position, new LatLon(_thresholdLat, _thresholdLon), _downwindHeading)
            >= _baseTurnAlongTrack - AlongTrackToleranceNm;

    /// <summary>
    /// <see cref="HasReachedBaseTurnPoint(LatLon)"/> for <paramref name="aircraft"/> (this leg's own aircraft) under
    /// <paramref name="turnModel"/>, the session's model from a per-tick context: the same led threshold
    /// <see cref="OnTick"/> uses (<see cref="BaseTriggerAlongTrackNm(double, AircraftCategory, TurnModel)"/>), which is the
    /// unled one under <see cref="TurnModel.Instant"/>.
    /// </summary>
    public bool HasReachedBaseTurnPoint(AircraftState aircraft, TurnModel turnModel) =>
        Waypoints is not null
        && GeoMath.AlongTrackDistanceNm(aircraft.Position, new LatLon(_thresholdLat, _thresholdLon), _downwindHeading)
            >= BaseTriggerAlongTrackNm(aircraft.GroundSpeed, AircraftCategorization.Categorize(aircraft.AircraftType), turnModel);

    /// <summary>
    /// The along-track distance at which the base turn starts: <see cref="AlongTrackToleranceNm"/> short of the planned
    /// base turn and, under the ramp turn model, the roll-in lead earlier still
    /// (<see cref="BasePhase.TurnLeadNm(double, AircraftCategory, PatternWaypoints?, TurnModel)"/>), so the base leg lies
    /// where it was planned.
    /// </summary>
    private double BaseTriggerAlongTrackNm(double groundSpeedKt, AircraftCategory category, TurnModel turnModel) =>
        _baseTurnAlongTrack - AlongTrackToleranceNm - BasePhase.TurnLeadNm(groundSpeedKt, category, Waypoints, turnModel);

    /// <summary>The base trigger (<see cref="BaseTriggerAlongTrackNm(double, AircraftCategory, TurnModel)"/>) of the per-tick context.</summary>
    private double BaseTriggerAlongTrackNm(PhaseContext ctx) => BaseTriggerAlongTrackNm(ctx.Aircraft.GroundSpeed, ctx.Category, ctx.TurnModel);

    /// <summary>
    /// Computes the descent target and vertical rate for the past-abeam descent and writes them
    /// onto <paramref name="ctx"/>. Branches on <see cref="ShortApproachArmed"/>: a normal pattern
    /// plans the line descent (<see cref="StartLineDescent"/>); SA uses the GS-intercept altitude
    /// implied by <see cref="CategoryPerformance.MinShortApproachFinalNm"/> with a steeper rate
    /// derived from the remaining downwind distance and current ground speed. Called at abeam and on
    /// a hold's release (OnTick) and on a live SA/MNA (Apply/RemoveShortApproach).
    /// </summary>
    private void ApplyPastAbeamDescentTargets(PhaseContext ctx, double aircraftAlongTrack)
    {
        if (Waypoints is null)
        {
            return;
        }

        if (!ShortApproachArmed)
        {
            StartLineDescent(ctx, Waypoints, aircraftAlongTrack);
            return;
        }

        _descentTargetFt = null;
        double thresholdElev = ctx.Runway?.ElevationFt ?? ctx.FieldElevation;
        double patternSize = Waypoints.PatternSizeNm;
        double gsAngle = GlideSlopeGeometry.AngleForCategory(ctx.Category);
        double baseDescentRate = CategoryPerformance.PatternDescentRate(ctx.Category);

        // Compressed final length → base-turn altitude is the GS intercept
        // altitude implied by sqrt(patternSize² + finalLen²).
        double finalLen = CategoryPerformance.MinShortApproachFinalNm(ctx.Category);
        double diagonalNm = Math.Sqrt(patternSize * patternSize + finalLen * finalLen);
        double profileMidAlt = thresholdElev + (diagonalNm * GlideSlopeGeometry.FeetPerNm(gsAngle));
        PatternAltitudeFloor.CheckRequestLower(ctx, profileMidAlt);
        double midAlt = PatternAltitudeFloor.Clamp(ctx.Aircraft.Phases, profileMidAlt);

        // Required rate to lose the altitude delta over the remaining distance
        // to the base-turn point. Clamped at the category default (won't be slower
        // than normal) and at 1500 fpm (descent limit before "unable, too high").
        double deltaAlt = Math.Max(ctx.Aircraft.Altitude - midAlt, 0);
        double distToBaseTurnNm = Math.Max(_baseTurnAlongTrack - aircraftAlongTrack, MinDescentLegNm);
        double groundSpeedKt = Math.Max(ctx.Aircraft.GroundSpeed, MinDescentPlanningGroundSpeedKt);
        double timeMinToBaseTurn = distToBaseTurnNm / (groundSpeedKt / 60.0);
        double computedRate = timeMinToBaseTurn > 0 ? deltaAlt / timeMinToBaseTurn : baseDescentRate;
        double descentRate = Math.Clamp(computedRate, baseDescentRate, 1500);

        ctx.Targets.TargetAltitude = midAlt;
        ctx.Targets.DesiredVerticalRate = -descentRate;
    }

    /// <summary>
    /// Plans the downwind's share of the descent to the base-to-final rollout. Pattern altitude is held to abeam the
    /// approach end (AIM FIG 4-3-2 key 2; AC 90-66C §11.4), and AC 90-66C Appendix A key 2 begins the descent there and
    /// turns base at approximately 45 degrees from the intended landing point; AIM FIG 4-3-2 key 3 and AC 90-66C
    /// Appendix A key 3 only require the turn to final to be complete at least 1/4 mile out. Two simulation modelling
    /// choices, not FAA text, fill the rest. The downwind and the base descend at one ground gradient, along one straight
    /// line from the aircraft's present altitude and position to the 3° glidepath altitude at the rollout point
    /// <see cref="BasePhase"/> plans its own descent to (one turn radius beyond the base trigger's distance out, floored
    /// at one turn radius). And the turn to final is flown level at that rollout altitude: <see cref="BasePhase"/> reaches
    /// it where its leg ends, at the start of the turn to final. So the base's share of the line is the distance it
    /// descends over: the downwind-to-base arc plus the straight base to one turn radius from the final centerline. The
    /// downwind targets the line's altitude at the base trigger. Never above the current altitude: an aircraft already at
    /// or below the rollout altitude holds rather than climbs.
    /// </summary>
    private void StartLineDescent(PhaseContext ctx, PatternWaypoints waypoints, double aircraftAlongTrack)
    {
        double thresholdElev = ctx.Runway?.ElevationFt ?? ctx.FieldElevation;
        double turnRadiusNm = BasePhase.TurnRadiusNm(BasePhase.PlannedSpeedKt(ctx.Aircraft, ctx.Category, Waypoints), ctx.Category, Waypoints);
        double rolloutDistNm = Math.Max(_baseTurnAlongTrack - AlongTrackToleranceNm, turnRadiusNm) + turnRadiusNm;
        double rolloutAlt = GlideSlopeGeometry.AltitudeAtDistance(rolloutDistNm, thresholdElev, ctx.Category);
        double currentAlt = ctx.Aircraft.Altitude;
        if (currentAlt <= rolloutAlt)
        {
            _descentTargetFt = null;
            ctx.Targets.TargetAltitude = PatternAltitudeFloor.Clamp(ctx.Aircraft.Phases, currentAlt);
            ctx.Targets.DesiredVerticalRate = -CategoryPerformance.PatternDescentRate(ctx.Category);
            return;
        }

        double baseLenNm = BaseDescentLengthNm(ctx.Aircraft.Position, waypoints.FinalHeading, turnRadiusNm);
        double remainingDwNm = Math.Max(BaseTriggerAlongTrackNm(ctx) - aircraftAlongTrack, MinDescentLegNm);
        double lineFt = rolloutAlt + ((currentAlt - rolloutAlt) * baseLenNm / (remainingDwNm + baseLenNm));
        PatternAltitudeFloor.CheckRequestLower(ctx, lineFt);
        double targetFt = PatternAltitudeFloor.Clamp(ctx.Aircraft.Phases, lineFt);
        if (targetFt >= currentAlt)
        {
            // The controller's "at or above" altitude stops the descent: the leg holds it (climbing to it when below).
            _descentTargetFt = null;
            ctx.Targets.TargetAltitude = targetFt;
            ctx.Targets.DesiredVerticalRate = null;
            return;
        }

        _descentTargetFt = targetFt;
        ctx.Targets.TargetAltitude = targetFt;
        ctx.Targets.DesiredVerticalRate = -LineDescentRateFpm(ctx, aircraftAlongTrack, currentAlt - targetFt);
    }

    /// <summary>
    /// The distance <see cref="BasePhase"/> descends over from a base turned at <paramref name="position"/>'s distance from
    /// the final centerline: a 90° downwind-to-base arc of one turn radius, which closes the centerline by that radius,
    /// then the straight base until the leg ends one turn radius from the centerline, where the turn to final starts.
    /// </summary>
    private double BaseDescentLengthNm(LatLon position, TrueHeading finalHeading, double turnRadiusNm)
    {
        double crossTrackNm = Math.Abs(GeoMath.SignedCrossTrackDistanceNm(position, new LatLon(_thresholdLat, _thresholdLon), finalHeading));
        return (Math.PI / 2.0 * turnRadiusNm) + Math.Max(crossTrackNm - (2.0 * turnRadiusNm), 0);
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
            CanonicalCommandType.Follow => CommandAcceptance.Allowed,
            CanonicalCommandType.MakeShortApproach => CommandAcceptance.Allowed,
            CanonicalCommandType.MakeNormalApproach => CommandAcceptance.Allowed,
            CanonicalCommandType.Delete => CommandAcceptance.ClearsPhase,
            _ => CommandAcceptance.ClearsPhase,
        };
    }

    public override PhaseDto ToSnapshot() =>
        new DownwindPhaseDto
        {
            Status = (int)Status,
            ElapsedSeconds = ElapsedSeconds,
            Requirements = Requirements.Count > 0 ? [.. Requirements.Select(r => r.ToSnapshot())] : null,
            Waypoints = Waypoints?.ToSnapshot(),
            IsExtended = IsExtended,
            BaseTurnAlongTrack = _baseTurnAlongTrack,
            AbeamAlongTrack = _abeamAlongTrack,
            MidfieldAlongTrack = _midfieldAlongTrack,
            ThresholdLat = _thresholdLat,
            ThresholdLon = _thresholdLon,
            DownwindHeadingDeg = _downwindHeading.Degrees,
            PastAbeam = _pastAbeam,
            HoldLevelFt = _holdLevelFt,
            DescentTargetFt = _descentTargetFt,
            ControllerAltitudeFt = _controllerAltitudeFt,
            SeenAssignedAltitudeFt = _seenAssignedAltitudeFt,
            AssignedAltitudeBaselineRecorded = !_assignedAltitudeBaselinePending,
            MidfieldBroadcastIssued = _midfieldBroadcastIssued,
            MidfieldReportIssued = MidfieldReportIssued ? true : null,
            ShortApproachArmed = ShortApproachArmed,
            RejoinTrack = RejoinTrack,
            ExitAtMidfield = ExitAtMidfield,
            LateralOffsetTargetNm = LateralOffset?.TargetNm,
            LateralOffsetDirection = LateralOffset is not null ? (int)LateralOffset.Direction : null,
            LateralOffsetAcquired = LateralOffset?.Acquired ?? false,
            FollowExtensionWarningIssued = _followExtensionWarningIssued,
            LastExtendedLeadAlongTrackNm = _lastExtendedLeadAlongTrack,
            LastExtendedLeadCallsign = _lastExtendedLeadCallsign,
            HoldAltitudeUntilAbeamFt = HoldAltitudeUntilAbeamFt,
        };

    public static DownwindPhase FromSnapshot(DownwindPhaseDto dto)
    {
        var phase = new DownwindPhase
        {
            Waypoints = dto.Waypoints is not null ? PatternWaypoints.FromSnapshot(dto.Waypoints) : null,
            IsExtended = dto.IsExtended,
            ShortApproachArmed = dto.ShortApproachArmed,
            RejoinTrack = dto.RejoinTrack ?? false,
            ExitAtMidfield = dto.ExitAtMidfield ?? false,
            HoldAltitudeUntilAbeamFt = dto.HoldAltitudeUntilAbeamFt,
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
            _baseTurnAlongTrack = dto.BaseTurnAlongTrack,
            _abeamAlongTrack = dto.AbeamAlongTrack,
        };
        // Recordings predating the field carry no midfield along-track; recompute it from the
        // waypoints, which is where OnStart derives it from anyway.
        phase._midfieldAlongTrack =
            dto.MidfieldAlongTrack ?? (phase.Waypoints is not null ? PatternGeometry.MidfieldAlongTrackNm(phase.Waypoints) : 0.0);
        phase._thresholdLat = dto.ThresholdLat;
        phase._thresholdLon = dto.ThresholdLon;
        phase._downwindHeading = TrueHeading.FromSnapshot(dto.DownwindHeadingDeg);
        phase._pastAbeam = dto.PastAbeam;
        phase._holdLevelFt = dto.HoldLevelFt;
        phase._descentTargetFt = dto.DescentTargetFt;
        phase._controllerAltitudeFt = dto.ControllerAltitudeFt;
        phase._seenAssignedAltitudeFt = dto.SeenAssignedAltitudeFt;
        phase._assignedAltitudeBaselinePending = dto.AssignedAltitudeBaselineRecorded != true;
        phase._midfieldBroadcastIssued = dto.MidfieldBroadcastIssued;
        phase.MidfieldReportIssued = dto.MidfieldReportIssued ?? false;
        phase._followExtensionWarningIssued = dto.FollowExtensionWarningIssued ?? false;
        phase._lastExtendedLeadAlongTrack = dto.LastExtendedLeadAlongTrackNm;
        phase._lastExtendedLeadCallsign = dto.LastExtendedLeadCallsign;
        return phase;
    }

    private static bool HasLandingClearance(PhaseContext ctx)
    {
        PhaseList? phases = ctx.Aircraft.Phases;
        if (phases is null)
        {
            return false;
        }

        return phases.LandingClearance
            is ClearanceType.ClearedToLand
                or ClearanceType.ClearedForOption
                or ClearanceType.ClearedTouchAndGo
                or ClearanceType.ClearedStopAndGo
                or ClearanceType.ClearedLowApproach;
    }

    protected override List<ClearanceRequirement> CreateRequirements() => [];
}

internal static partial class DownwindPhaseLog
{
    [LoggerMessage(Level = LogLevel.Debug, Message = "[Downwind] {Callsign}: started, hdg={Hdg:F0}, patternAlt={Alt:F0}ft, extended={Ext}")]
    internal static partial void DownwindStartedHdgPatternAltFtExtended(this ILogger logger, string callsign, double hdg, double alt, bool ext);

    [LoggerMessage(Level = LogLevel.Debug, Message = "[Downwind] {Callsign}: midfield reached, exiting downwind for the crossover")]
    internal static partial void DownwindMidfieldReachedExitingDownwindFor(this ILogger logger, string callsign);

    [LoggerMessage(Level = LogLevel.Debug, Message = "[Downwind] {Callsign}: base turn point reached, alt={Alt:F0}ft")]
    internal static partial void DownwindBaseTurnPointReachedAlt(this ILogger logger, string callsign, double alt);

    [LoggerMessage(Level = LogLevel.Debug, Message = "[Downwind] {Callsign}: abeam threshold")]
    internal static partial void DownwindAbeamThreshold(this ILogger logger, string callsign);

    [LoggerMessage(Level = LogLevel.Debug, Message = "[Downwind] {Callsign}: beginning descent, alt={Alt:F0}ft")]
    internal static partial void DownwindBeginningDescentAltFt(this ILogger logger, string callsign, double alt);

    [LoggerMessage(Level = LogLevel.Debug, Message = "[Downwind] {Callsign}: midfield report ({Position})")]
    internal static partial void DownwindMidfieldReport(this ILogger logger, string callsign, MidfieldReportPosition position);

    [LoggerMessage(Level = LogLevel.Debug, Message = "[Downwind] {Callsign}: controller altitude {Alt:F0}ft owns the leg")]
    internal static partial void DownwindControllerAltitudeFtOwnsThe(this ILogger logger, string callsign, double alt);

    [LoggerMessage(Level = LogLevel.Debug, Message = "[Downwind] {Callsign}: downwind held, level at {Alt:F0}ft")]
    internal static partial void DownwindDownwindHeldLevelAtFt(this ILogger logger, string callsign, double? alt);
}
