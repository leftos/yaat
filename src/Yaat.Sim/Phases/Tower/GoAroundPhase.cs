using Microsoft.Extensions.Logging;
using Yaat.Sim.Commands;
using Yaat.Sim.Data;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Data.Vnas;
using Yaat.Sim.Phases.Approach;
using Yaat.Sim.Simulation.Snapshots;

namespace Yaat.Sim.Phases.Tower;

/// <summary>
/// Go-around: full power, climb on runway heading, accelerate. Completes at <see cref="TargetAltitude"/> —
/// pattern altitude less the AIM 4-3-2 handoff margin when re-entering the pattern, the published
/// missed-approach altitude on an instrument approach, or the controller's assigned altitude — and at
/// 2000ft AGL (self-clear) when none of those apply.
/// On a published missed approach it flies the final approach course, wind-corrected, to the missed approach point before
/// any turn (AIM 5-4-21.b, AIM 5-5-5.a.4): one whose first leg turns at a coded altitude (<see cref="ClimbBeyondTriggerFt"/>) completes at
/// that altitude once past the MAP; any other (<see cref="HandsOverAtMissedApproachPoint"/>) hands over to the missed
/// navigation at the MAP, once <see cref="NoTurnAgl"/> above the field.
/// Flying an on-the-go heading (<see cref="TurnsPastMissedApproachPoint"/>) it holds the same course to the same point, and turns
/// to that heading there.
/// RPO commands clear the phase, allowing immediate re-vectoring.
/// </summary>
public sealed class GoAroundPhase : Phase, IPendingPursuitClimb
{
    private static readonly ILogger Log = SimLog.CreateLogger("GoAroundPhase");

    /// <summary>
    /// The height above the field below which a pilot makes no turn of its own: a go-around holds runway heading beneath it,
    /// and a Class B boundary orbit in front of a running phase is not flown beneath it (<see cref="Pilot.PilotProactive"/>).
    /// </summary>
    internal const double NoTurnAgl = 400.0;
    private const double SelfClearAgl = 2000.0;

    /// <summary>The largest cut onto the final approach course a go-around joining it before the MAP takes, in degrees.</summary>
    private const double MaxJoinCutDeg = 30.0;

    private double _fieldElevation;
    private TrueHeading _runwayTrueHeading;
    private bool _headingAssigned;

    /// <summary>The largest angle between the track and the runway heading at which a go-around still flies along its runway, in degrees.</summary>
    private const double AlongRunwayMaxDeg = 30.0;

    /// <summary>The runway gone around from, kept from the start so that a clearance for another one does not move its threshold.</summary>
    private RunwayInfo? _runway;

    /// <summary>This go-around has written its <see cref="AircraftState.LastRunwayUse"/>.</summary>
    private bool _runwayUseWritten;

    /// <summary>Scenario seconds of the latest tick; null before the first. A command ends the phase with a context that has no clock.</summary>
    private double? _tickedAtSeconds;

    public override string Name => "GoAround";

    /// <summary>The runway gone around from, whatever runway the aircraft has been cleared to since; null before the phase starts.</summary>
    public RunwayInfo? OverRunway => _runway;

    /// <inheritdoc/>
    public override bool CanSuspendForBoundaryHold(PhaseContext ctx) => true;

    /// <summary>In place: the hold puts the runway heading back and the climb target stands through the orbit.</summary>
    public override HoldResume ResumeAfterBoundaryHold(PhaseContext ctx) => HoldResume.InPlace;

    public override PhaseDto ToSnapshot() =>
        new GoAroundPhaseDto
        {
            Status = (int)Status,
            ElapsedSeconds = ElapsedSeconds,
            Requirements = Requirements.Count > 0 ? [.. Requirements.Select(r => r.ToSnapshot())] : null,
            AssignedMagneticHeadingDeg = AssignedMagneticHeading?.Degrees,
            AssignedTurn = (int?)AssignedTurn,
            HeadingGivenIn = HeadingGivenIn,
            FliesOnTheGo = FliesOnTheGo ? true : null,
            TargetAltitude = TargetAltitude,
            AltitudeGivenIn = AltitudeGivenIn,
            ReenterPattern = ReenterPattern,
            FieldElevation = _fieldElevation,
            RunwayTrueHeadingDeg = _runwayTrueHeading.Degrees,
            HeadingAssigned = _headingAssigned,
            NextLandingFullStop = NextLandingFullStop,
            PursuesRunwaylessLeadAfterClimb = PursuesRunwaylessLeadAfterClimb ? true : null,
            ClimbBeyondTriggerFt = ClimbBeyondTriggerFt,
            HandsOverAtMissedApproachPoint = HandsOverAtMissedApproachPoint ? true : null,
            MapFixLat = _mapFix?.Lat,
            MapFixLon = _mapFix?.Lon,
            MapInboundCourseDeg = _mapInboundCourse?.Degrees,
            LegTrueCourseDeg = _legTrueCourse?.Degrees,
            LegIsCourse = _legIsCourse ? true : null,
            Runway = _runway?.ToSnapshot(),
            RunwayUseWritten = _runwayUseWritten ? true : null,
            TickedAtSeconds = _tickedAtSeconds,
        };

    public static GoAroundPhase FromSnapshot(GoAroundPhaseDto dto)
    {
        MagneticHeading? assignedHeading = dto.AssignedMagneticHeadingDeg.HasValue ? new MagneticHeading(dto.AssignedMagneticHeadingDeg.Value) : null;
        var phase = new GoAroundPhase
        {
            AssignedMagneticHeading = assignedHeading,
            AssignedTurn = (TurnDirection?)dto.AssignedTurn,
            HeadingGivenIn = dto.HeadingGivenIn,
            FliesOnTheGo = dto.FliesOnTheGo ?? false,
            TurnsPastMissedApproachPoint = (dto.FliesOnTheGo == true) && (assignedHeading is not null) && (dto.MapInboundCourseDeg is not null),
            TargetAltitude = dto.TargetAltitude,
            AltitudeGivenIn = dto.AltitudeGivenIn,
            ReenterPattern = dto.ReenterPattern,
            NextLandingFullStop = dto.NextLandingFullStop,
            ClimbBeyondTriggerFt = dto.ClimbBeyondTriggerFt,
            HandsOverAtMissedApproachPoint = dto.HandsOverAtMissedApproachPoint ?? false,
            Status = (PhaseStatus)dto.Status,
            ElapsedSeconds = dto.ElapsedSeconds,
        };
        phase.RestoreRequirements(dto.Requirements);
        phase._fieldElevation = dto.FieldElevation;
        phase._runwayTrueHeading = TrueHeading.FromSnapshot(dto.RunwayTrueHeadingDeg);
        phase._headingAssigned = dto.HeadingAssigned;
        phase.PursuesRunwaylessLeadAfterClimb = dto.PursuesRunwaylessLeadAfterClimb ?? false;
        phase._mapFix = ((dto.MapFixLat is { } mapLat) && (dto.MapFixLon is { } mapLon)) ? new LatLon(mapLat, mapLon) : null;
        phase._mapInboundCourse = dto.MapInboundCourseDeg is { } inbound ? TrueHeading.FromSnapshot(inbound) : null;
        phase._mapFromThreshold = (phase._mapInboundCourse is not null) && (phase._mapFix is null);
        phase._legTrueCourse = dto.LegTrueCourseDeg is { } leg ? TrueHeading.FromSnapshot(leg) : null;
        phase._legIsCourse = dto.LegIsCourse == true;
        phase._runway = dto.Runway is null ? null : RunwayInfo.FromSnapshot(dto.Runway);
        phase._runwayUseWritten = dto.RunwayUseWritten == true;
        phase._tickedAtSeconds = dto.TickedAtSeconds;
        return phase;
    }

    /// <summary>Heading to fly in magnetic (null = runway heading).</summary>
    public MagneticHeading? AssignedMagneticHeading { get; internal set; }

    /// <summary>The side to turn to <see cref="AssignedMagneticHeading"/>, however far round; null turns the shorter way.</summary>
    public TurnDirection? AssignedTurn { get; internal set; }

    /// <summary>
    /// The transmission the controller gave the path this go-around flies in, a heading, the runway heading or a traffic pattern;
    /// null for a published or default path, which any instructed one replaces.
    /// </summary>
    public int? HeadingGivenIn { get; internal set; }

    /// <summary>
    /// Set when the go-around flies an on-the-go heading or altitude, or has amended one that did: it never descends for a later
    /// instruction.
    /// </summary>
    public bool FliesOnTheGo { get; internal set; }

    /// <summary>
    /// The go-around flies an on-the-go heading: with no published missed approach behind it, it still tracks the final approach
    /// course to the missed approach point (the runway threshold on a visual approach, which has none), and turns to
    /// <see cref="AssignedMagneticHeading"/> only past it, once <see cref="NoTurnAgl"/> above the field. False for a heading given
    /// with the go-around, which turns at that height wherever it is, whatever altitude it climbs to.
    /// </summary>
    public bool TurnsPastMissedApproachPoint { get; internal set; }

    /// <summary>Altitude to climb to (null = self-clear at 2000 AGL).</summary>
    public int? TargetAltitude { get; internal set; }

    /// <summary>
    /// The transmission the controller gave the altitude this go-around flies in; null for a published or default altitude, which
    /// any instructed one replaces.
    /// </summary>
    public int? AltitudeGivenIn { get; internal set; }

    /// <summary>
    /// Set when <see cref="TargetAltitude"/> is the altitude the published missed approach turns at
    /// (<see cref="ApproachClearance.MissedApproachTurnTriggerFt"/>): the altitude the climb targets instead (the published
    /// missed-approach altitude, or the controller's altitude given with the go-around). The phase then completes only at or
    /// above <see cref="TargetAltitude"/> and at or past the missed approach point, so an early missed approach flies to the
    /// MAP before it turns (AIM 5-4-21). Null on any other go-around: one flying a published missed approach then hands over at
    /// the MAP (<see cref="HandsOverAtMissedApproachPoint"/>), any other completes at <see cref="TargetAltitude"/> alone.
    /// </summary>
    public int? ClimbBeyondTriggerFt { get; internal set; }

    /// <summary>
    /// Set when the go-around flies a published missed approach whose first leg has no coded turn altitude (a fix or intercept
    /// leg): it tracks the final approach course to the missed approach point and hands over to the missed navigation there,
    /// once <see cref="NoTurnAgl"/> above the field (at once past both). False on any other go-around.
    /// </summary>
    public bool HandsOverAtMissedApproachPoint { get; internal set; }

    /// <summary>
    /// The missed approach point a go-around flying a published missed approach waits to pass, on the perpendicular to
    /// <see cref="_mapInboundCourse"/> through it: the procedure's named MAP fix, else the runway threshold (a runway-fix MAP);
    /// null when the go-around waits for no MAP, or when there is no MAP position at all (the gate is open).
    /// </summary>
    private LatLon? _mapFix;

    /// <summary>
    /// The final approach course (true) a go-around flying a published missed approach holds, wind-corrected, until the MAP,
    /// and along which the MAP is passed; null on any other go-around.
    /// </summary>
    private TrueHeading? _mapInboundCourse;

    /// <summary>
    /// Set on a go-around restored from a snapshot that carried the MAP as a distance from the threshold: the threshold is
    /// taken as the MAP on the first tick after the restore, from the context's runway.
    /// </summary>
    private bool _mapFromThreshold;

    /// <summary>
    /// The missed approach's first-leg course (true) a go-around with <see cref="ClimbBeyondTriggerFt"/> flies from the MAP to
    /// its turn (<see cref="ApproachClearance.MissedApproachFirstLegCourse"/>, a VA heading turned true with the aircraft's
    /// declination as the go-around starts, as an assigned heading is); null otherwise, when the runway heading is flown.
    /// </summary>
    private TrueHeading? _legTrueCourse;

    /// <summary>
    /// Whether <see cref="_legTrueCourse"/> is a course (a CA or FA leg), flown past the MAP as a track corrected for the wind:
    /// ARINC 424 codes a CA or FA leg as a course, tracked, and a VA leg as a heading, flown uncorrected, and the missed
    /// approach's obstacle protection lies only along its segment (AIM 5-4-21.h). False for a VA heading, and on a go-around
    /// restored from a snapshot without the flag.
    /// </summary>
    private bool _legIsCourse;

    /// <summary>
    /// When true, the aircraft re-enters the traffic pattern after the go-around climb.
    /// Set for pattern traffic and visual approaches; false for instrument approaches.
    /// </summary>
    public bool ReenterPattern { get; internal set; }

    /// <summary>
    /// True when the aircraft was on track for a full-stop landing before the go-around
    /// (pre-GA terminating phase was <see cref="LandingPhase"/> or <see cref="HelicopterLandingPhase"/>).
    /// When ReenterPattern is also true, the next auto-cycled circuit ends in a landing phase
    /// instead of a touch-and-go phase, preserving the aircraft's pre-go-around landing intent.
    /// </summary>
    public bool NextLandingFullStop { get; init; }

    /// <summary>
    /// Armed when FOLLOW accepts a lead with no runway on this go-around: the climb is kept and only the lead is set, and the
    /// free pursuit with a pattern return starts when the climb hands over to its circuit's upwind
    /// (<see cref="PhaseRunner.Tick"/>). Cleared wherever the follow ends (<see cref="AirborneFollowHelper.ClearFollowState"/>)
    /// or is retargeted to a lead with a runway, so a stranded flag never starts a pursuit.
    /// </summary>
    public bool PursuesRunwaylessLeadAfterClimb { get; set; }

    public override void OnStart(PhaseContext ctx)
    {
        _fieldElevation = ctx.FieldElevation;
        _runway = ctx.Runway;
        _runwayTrueHeading = ctx.Runway?.TrueHeading ?? ctx.Aircraft.TrueHeading;

        ctx.Aircraft.IsOnGround = false;
        // Off the ground, a MON's ground monitoring ends.
        ctx.Aircraft.EndGroundMonitoring();

        // The missed approach is a new route: no fix the first arrival sequenced is behind the aircraft on it.
        ctx.Targets.ClearSequencedFixes();

        // TOGA power climb
        double climbRate = AircraftPerformance.InitialClimbRate(ctx.AircraftType, ctx.Category);
        double climbSpeed = AircraftPerformance.InitialClimbSpeed(ctx.AircraftType, ctx.Category);
        double targetAlt = StartClimbTargetFt(ctx);

        ctx.Targets.TargetAltitude = targetAlt;
        ctx.Targets.DesiredVerticalRate = climbRate;
        ctx.Targets.TargetSpeed = climbSpeed;
        // Drop any speed floor/ceiling from the approach — including the ceiling
        // AutoCancelSpeedAtFinal leaves at the 5nm gate — so the missed-approach climb
        // is not capped at the approach speed. Altitude restrictions (AOA/AOB) go too:
        // OnTick's completion check reads the aircraft's own altitude, so a stale floor or
        // ceiling would silently level the climb somewhere the phase never notices.
        FlightCommandHandler.EndBoundWithTheAssignment(ctx.Targets, ctx.Targets.SpeedFloor);
        FlightCommandHandler.EndBoundWithTheAssignment(ctx.Targets, ctx.Targets.SpeedCeiling);
        ctx.Targets.SpeedFloor = null;
        ctx.Targets.SpeedCeiling = null;
        ctx.Targets.AltitudeFloor = null;
        ctx.Targets.AltitudeCeiling = null;
        // An uncleared VFR pilot under a Class B shelf still may not climb into it: the cap goes back. A cap stands only in
        // solo training, and a controller's GA builds a context without the solo flag, so the record alone gates this.
        if (ctx.Aircraft.ReassertBravoCap(targetAlt) && Log.IsEnabled(LogLevel.Debug))
        {
            Log.GoAroundClassBCapReAsserted(ctx.Aircraft.Callsign, ctx.Targets.AltitudeCeiling, targetAlt);
        }

        // A go-around off the rollout inherits the ground braking rate LandingPhase writes each tick, which only its
        // handoff path clears. Left set, every deceleration on the re-flown circuit runs at braking rate instead of
        // the airborne rate.
        ctx.Targets.DesiredDecelRate = null;
        ctx.Targets.TargetTrueHeading = GoAroundCourse(ctx);
        ctx.Targets.PreferredTurnDirection = null;
        ctx.Targets.NavigationRoute.Clear();

        if (ctx.Aircraft.Phases?.TrafficDirection is not null)
        {
            if (!ctx.Targets.HasExplicitTurnRate)
            {
                ctx.Targets.TurnRateOverride = CategoryPerformance.PatternTurnRate(ctx.Category);
            }
        }

        if (Log.IsEnabled(LogLevel.Debug))
        {
            Log.GoAroundStartedRwyHdgTargetAltFtAssignedHdg(
                ctx.Aircraft.Callsign,
                _runwayTrueHeading.Degrees,
                targetAlt,
                AssignedMagneticHeading?.ToString() ?? "none"
            );
        }
    }

    public override bool OnTick(PhaseContext ctx)
    {
        _tickedAtSeconds = ctx.ScenarioElapsedSeconds;
        if (PastThresholdNm(ctx) > 0)
        {
            WriteRunwayUse(ctx, ctx.ScenarioElapsedSeconds);
        }

        // A go-around told to follow keeps climbing; the lifecycle ends only the follow (a lead landed, despawned or lost from
        // sight), with the pattern legs' texts. A cancel can replace the phase list mid-tick, so this tick ends.
        if (AirborneFollowHelper.CheckLeadLifecycle(ctx))
        {
            return false;
        }

        double agl = ctx.Aircraft.Altitude - _fieldElevation;
        TrackToTheMissedApproachPoint(ctx);

        TurnToAssignedHeading(ctx, agl);

        double targetAgl = TargetAltitude.HasValue ? TargetAltitude.Value - _fieldElevation : SelfClearAgl;

        bool turnAhead = TurnsPastMissedApproachPoint && !_headingAssigned;
        bool complete = !turnAhead && IsClimbOutComplete(ctx, agl, targetAgl);
        if (complete)
        {
            LogComplete(ctx, agl);
        }

        return complete;
    }

    /// <summary>
    /// A go-around ended short of its landing threshold and still flying along the runway writes its use as still to come, for
    /// when it gets there at its present ground speed; one that turned away never uses the runway.
    /// </summary>
    public override void OnEnd(PhaseContext ctx, PhaseStatus endStatus)
    {
        if ((PastThresholdNm(ctx) is not { } pastNm) || (_tickedAtSeconds is not { } now) || (ctx.Aircraft.GroundSpeed <= 0))
        {
            return;
        }

        if (pastNm >= 0)
        {
            WriteRunwayUse(ctx, now);
        }
        else if (!_runwayUseWritten && (_runway is { } runway))
        {
            _runwayUseWritten = true;
            LatLon threshold = LandingThreshold.Resolve(runway, ctx.GroundLayout);
            GroundFrame.RecordExpectedRunwayUse(ctx.Aircraft, runway, threshold, now - (pastNm / ctx.Aircraft.GroundSpeed * 3600.0));
        }
    }

    /// <summary>
    /// How far (nm) past its runway's landing threshold the aircraft is, negative before it; null with no runway or with the track
    /// more than <see cref="AlongRunwayMaxDeg"/> off the runway heading.
    /// </summary>
    private double? PastThresholdNm(PhaseContext ctx) =>
        ((_runway is { } runway) && (ctx.Aircraft.TrueTrack.AbsAngleTo(runway.TrueHeading) <= AlongRunwayMaxDeg))
            ? GeoMath.AlongTrackDistanceNm(ctx.Aircraft.Position, LandingThreshold.Resolve(runway, ctx.GroundLayout), runway.TrueHeading)
            : null;

    /// <summary>
    /// Writes the go-around as the aircraft's last runway use, once: a departure from the landing threshold on (7110.65 3-8-2),
    /// with no takeoff roll. It is not counted as a runway operation.
    /// </summary>
    private void WriteRunwayUse(PhaseContext ctx, double airborneAtSeconds)
    {
        if (!_runwayUseWritten)
        {
            _runwayUseWritten = true;
            GroundFrame.RecordRunwayUse(ctx.Aircraft, _runway, null, airborneAtSeconds, null);
        }
    }

    /// <summary>
    /// Turns to the assigned heading, once: <see cref="NoTurnAgl"/> above the field and past the missed approach point when one is
    /// waited for. Out of the pattern the heading is then the assigned one, as after a heading command; a circuit's next leg has
    /// none.
    /// </summary>
    private void TurnToAssignedHeading(PhaseContext ctx, double agl)
    {
        if (_headingAssigned || (AssignedMagneticHeading is not { } heading) || (agl < NoTurnAgl) || !IsAtOrPastMissedApproachPoint(ctx))
        {
            return;
        }

        _headingAssigned = true;
        ctx.Targets.TargetTrueHeading = heading.ToTrue(ctx.Aircraft.Declination);
        ctx.Targets.PreferredTurnDirection = AssignedTurn;
        if (!ReenterPattern)
        {
            ctx.Targets.AssignedMagneticHeading = heading;
        }

        if (Log.IsEnabled(LogLevel.Debug))
        {
            Log.GoAroundTurningToAssignedHeadingAt(ctx.Aircraft.Callsign, heading.Degrees, agl);
        }
    }

    /// <summary>
    /// The altitude the go-around climbs to as it starts, arming the missed approach point first when it flies a published
    /// missed approach. Waiting for the MAP above its climb-out target, the go-around holds its altitude: it never descends
    /// unless told to (a controller's altitude given with it is set after it starts).
    /// </summary>
    private double StartClimbTargetFt(PhaseContext ctx)
    {
        if ((ClimbBeyondTriggerFt is not null) || HandsOverAtMissedApproachPoint || TurnsPastMissedApproachPoint)
        {
            ArmMissedApproachTurn(ctx);
        }

        if (ClimbBeyondTriggerFt is { } beyond)
        {
            return Math.Max(beyond, ctx.Aircraft.Altitude);
        }

        double target = TargetAltitude ?? (_fieldElevation + SelfClearAgl);
        return HandsOverAtMissedApproachPoint ? Math.Max(target, ctx.Aircraft.Altitude) : target;
    }

    /// <summary>
    /// Reads what a go-around flying a published missed approach needs from the approach clearance: the first leg's course to
    /// fly past the MAP when it turns at a coded altitude, the final approach course to hold until the MAP (the runway heading
    /// with no clearance), and the MAP itself: the procedure's named MAP fix (its procedure's, or the navigation database's
    /// when it carries none), else the runway threshold. With neither the gate is open, logged once. An assigned heading takes the
    /// first leg's place, so that leg's course is not read for one.
    /// </summary>
    private void ArmMissedApproachTurn(PhaseContext ctx)
    {
        ApproachClearance? clearance = ctx.Aircraft.Phases?.ActiveApproach;
        MissedApproachHeadingLeg? firstLeg = TurnsPastMissedApproachPoint ? null : clearance?.MissedApproachFirstLegCourse;
        _legTrueCourse = firstLeg?.TrueDirection(ctx.Aircraft.Declination);
        _legIsCourse = firstLeg?.IsCourse == true;
        _mapInboundCourse = clearance?.FinalApproachCourse ?? _runwayTrueHeading;
        CifpApproachProcedure? procedure =
            clearance?.Procedure
            ?? ((clearance is null) ? null : NavigationDatabase.Instance.GetApproach(clearance.AirportCode, clearance.ApproachId));
        _mapFix = ((procedure is not null) ? ApproachCommandHandler.ExtractNamedMapFixPosition(procedure) : null) ?? ThresholdOf(ctx);
        if (_mapFix is null)
        {
            LogNoMapPosition(ctx, clearance);
        }
    }

    /// <summary>The context runway's threshold; null with no runway.</summary>
    private static LatLon? ThresholdOf(PhaseContext ctx) =>
        (ctx.Runway is { } runway) ? new LatLon(runway.ThresholdLatitude, runway.ThresholdLongitude) : null;

    /// <summary>Logs at Warning that the go-around has no missed approach point to wait for, so it turns without the gate.</summary>
    private static void LogNoMapPosition(PhaseContext ctx, ApproachClearance? clearance) =>
        Log.GoAroundNoMissedApproachPointPosition(ctx.Aircraft.Callsign, clearance?.AirportCode, clearance?.ApproachId);

    /// <summary>
    /// Each tick, steers the course to and past the missed approach point (<see cref="GoAroundCourse"/>) while one is armed
    /// and no assigned heading has taken over. A go-around restored from a snapshot that carried the MAP as a distance from
    /// the threshold takes the threshold as its MAP here first; with no runway the gate stays open (the warning was logged when
    /// the go-around first armed).
    /// </summary>
    private void TrackToTheMissedApproachPoint(PhaseContext ctx)
    {
        if (_mapFromThreshold)
        {
            _mapFromThreshold = false;
            _mapFix = ThresholdOf(ctx);
        }

        if (!_headingAssigned && (_mapInboundCourse is not null))
        {
            ctx.Targets.TargetTrueHeading = GoAroundCourse(ctx);
        }
    }

    /// <summary>
    /// The course the go-around flies. Waiting for the missed approach point, the final approach course joined
    /// (<see cref="JoiningTrackDeg"/>) and held as a track in the wind until the MAP (AIM 5-4-21.b, AIM 5-5-5.a.4: the
    /// procedure is flown to the MAP before any turn), then the first leg's course when it turns at a coded altitude (a CA or
    /// FA course held as a track in the wind, a VA heading as it is),
    /// else the runway heading (on the hand-over path, flown past the MAP only while below <see cref="NoTurnAgl"/>); with no MAP
    /// to wait for, the runway heading.
    /// </summary>
    private TrueHeading GoAroundCourse(PhaseContext ctx)
    {
        if (_mapInboundCourse is not { } inbound)
        {
            return _runwayTrueHeading;
        }

        if (!IsAtOrPastMissedApproachPoint(ctx))
        {
            double track = JoiningTrackDeg(ctx, inbound);
            double correction = FlightPhysics.WindCorrectionAngleDeg(ctx.Aircraft, ctx.Weather, track, ctx.ScenarioElapsedSeconds);
            return new TrueHeading(track + correction);
        }

        return (_legTrueCourse is { } leg) ? ApproachNavigationPhase.HeadingFlown(ctx, leg, _legIsCourse) : _runwayTrueHeading;
    }

    /// <summary>
    /// The track (true degrees) that joins the final approach course through the missed approach point and holds it: the
    /// course, cut toward it in proportion to the cross-track error
    /// (<see cref="CourseLineSteering.HeadingToward(LatLon, LatLon, TrueHeading, double)"/>),
    /// the cut never more than <see cref="MaxJoinCutDeg"/>, so a go-around begun off the course while intercepting completes the intercept and
    /// flies the procedure to the MAP (AIM 5-4-21.b) rather than a parallel track. The course itself with no MAP position.
    /// </summary>
    private double JoiningTrackDeg(PhaseContext ctx, TrueHeading inbound)
    {
        if (_mapFix is not { } mapFix)
        {
            return inbound.Degrees;
        }

        return CourseLineSteering.HeadingToward(ctx.Aircraft.Position, mapFix, inbound, MaxJoinCutDeg).Degrees;
    }

    /// <summary>
    /// Whether the aircraft is at or past the missed approach point: across the perpendicular to the final approach course
    /// through it. Always true with no MAP to wait for, or with no MAP position at all (the gate is open).
    /// </summary>
    private bool IsAtOrPastMissedApproachPoint(PhaseContext ctx) =>
        (_mapFix is not { } mapFix)
        || (_mapInboundCourse is not { } inbound)
        || (GeoMath.AlongTrackDistanceNm(ctx.Aircraft.Position, mapFix, inbound) >= 0.0);

    /// <summary>
    /// Whether the climb-out is done. One that hands over at the missed approach point
    /// (<see cref="HandsOverAtMissedApproachPoint"/>) is done at or past the MAP once <see cref="NoTurnAgl"/> above the field,
    /// whatever its altitude target. Any other is done at its target and at or past the MAP (always past with no MAP to wait
    /// for), or level at a standing ceiling below its target.
    /// </summary>
    private bool IsClimbOutComplete(PhaseContext ctx, double agl, double targetAgl) =>
        HandsOverAtMissedApproachPoint
            ? (IsAtOrPastMissedApproachPoint(ctx) && (agl >= NoTurnAgl))
            : (((agl >= targetAgl) && IsAtOrPastMissedApproachPoint(ctx)) || IsLevelAtCeilingBelowTarget(ctx, targetAgl + _fieldElevation));

    /// <summary>
    /// The climb ends at the lower of its target and a standing ceiling below it (a pilot's Class B cap, a controller's
    /// at-or-below), as the upwind's does: the pilot flies the go-around and the circuit as high as the rules allow
    /// (AIM 4-4-1.b), never holding runway heading for a target it may not reach. The low approach's climb-out uses it too.
    /// </summary>
    internal static bool IsLevelAtCeilingBelowTarget(PhaseContext ctx, double targetAltitudeFtMsl) =>
        (ctx.Targets.AltitudeCeiling is { } ceiling)
        && (ceiling < targetAltitudeFtMsl)
        && (ctx.Aircraft.Altitude >= (ceiling - FlightPhysics.AltitudeSnapFt));

    /// <summary>Logs at Debug that the go-around reached its target altitude.</summary>
    private static void LogComplete(PhaseContext ctx, double agl) =>
        Log.GoAroundCompleteAtFtAGLIAS(ctx.Aircraft.Callsign, agl, ctx.Aircraft.IndicatedAirspeed);

    /// <summary>
    /// Convert an in-progress climb-out into a pattern go-around, as when MLT/MRT is issued after GA.
    /// The aircraft levels at <paramref name="targetAltitude"/> — pattern altitude less the AIM 4-3-2
    /// handoff margin — and the pattern circuit is appended when the climb completes. Any heading the
    /// go-around was assigned is dropped: the pattern, not a vector, now owns the aircraft's lateral
    /// path. The missed approach point gate and any coded turn altitude go with the missed approach (no MAP wait, runway
    /// heading flown). Amends the active phase in place (cf. <see cref="FinalApproachPhase.RetargetRunway"/>) so
    /// the climb keeps its accumulated state instead of restarting.
    /// </summary>
    internal void RetargetForPatternClimbOut(PhaseContext ctx, int targetAltitude)
    {
        TargetAltitude = targetAltitude;
        AltitudeGivenIn = null;
        ReenterPattern = true;
        HandsOverAtMissedApproachPoint = false;
        ClimbBeyondTriggerFt = null;
        _mapFix = null;
        _mapInboundCourse = null;
        _legTrueCourse = null;
        _legIsCourse = false;
        _mapFromThreshold = false;
        AssignedMagneticHeading = null;
        AssignedTurn = null;
        HeadingGivenIn = null;
        FliesOnTheGo = false;
        TurnsPastMissedApproachPoint = false;
        _headingAssigned = false;
        ctx.Targets.AssignedMagneticHeading = null;
        ctx.Targets.PreferredTurnDirection = null;

        ctx.Targets.TargetAltitude = targetAltitude;
        ctx.Targets.TargetTrueHeading = _runwayTrueHeading;
        if (!ctx.Targets.HasExplicitTurnRate)
        {
            ctx.Targets.TurnRateOverride = CategoryPerformance.PatternTurnRate(ctx.Category);
        }

        Log.GoAroundRetargetedAsPatternClimbOut(ctx.Aircraft.Callsign, targetAltitude);
    }

    /// <summary>
    /// Takes an on-the-go heading given during the climb: it replaces the published missed approach or the heading flown so far, and
    /// is turned to as if it had been waiting when the go-around started (<see cref="TurnsPastMissedApproachPoint"/>), at once when
    /// the aircraft has already turned to another. The climb goes to <paramref name="climbToFt"/>.
    /// </summary>
    internal void TakeOnTheGoHeading(PhaseContext ctx, GivenValue<ClimbOutPath> path, int climbToFt)
    {
        TurnsPastMissedApproachPoint = true;
        AssignedMagneticHeading = path.Value.Heading;
        AssignedTurn = path.Value.Turn;
        HeadingGivenIn = path.GivenIn;
        HandsOverAtMissedApproachPoint = false;
        ClimbBeyondTriggerFt = null;
        _legTrueCourse = null;
        _legIsCourse = false;
        if ((_mapInboundCourse is null) && !_headingAssigned)
        {
            ArmMissedApproachTurn(ctx);
        }

        _headingAssigned = false;
        TargetAltitude = climbToFt;
        ctx.Targets.TargetAltitude = climbToFt;
    }

    /// <summary>
    /// Takes an altitude given on the go during the climb, or with another go-around command: it is the assigned one, and the climb
    /// levels there. On the published missed approach the turn altitude and the hand-over stay as they are.
    /// </summary>
    internal void TakeOnTheGoAltitude(PhaseContext ctx, int altitudeFt, int? givenIn)
    {
        AltitudeGivenIn = givenIn;
        if (ClimbBeyondTriggerFt is not null)
        {
            ClimbBeyondTriggerFt = altitudeFt;
        }
        else if (!HandsOverAtMissedApproachPoint)
        {
            TargetAltitude = altitudeFt;
        }

        ctx.Targets.AssignedAltitude = altitudeFt;
        ctx.Targets.TargetAltitude = altitudeFt;
    }

    public override CommandAcceptance CanAcceptCommand(CanonicalCommandType cmd)
    {
        // Tower commands that set state for the next approach are accepted
        // without interrupting the go-around climb. Altitude/speed adjustments
        // are additive — controllers routinely amend the missed-approach
        // altitude ("climb maintain 3000") after issuing GA.
        if (IsAdditiveAirborneAdjustment(cmd))
        {
            return CommandAcceptance.Allowed;
        }

        return cmd switch
        {
            CanonicalCommandType.ClearedToLand
            or CanonicalCommandType.ForceLanding
            or CanonicalCommandType.CancelLandingClearance
            or CanonicalCommandType.ClearedForOption
            or CanonicalCommandType.TouchAndGo
            or CanonicalCommandType.StopAndGo
            or CanonicalCommandType.LowApproach
            or CanonicalCommandType.MakeLeftTraffic
            or CanonicalCommandType.MakeRightTraffic
            or CanonicalCommandType.ExitLeft
            or CanonicalCommandType.ExitRight
            or CanonicalCommandType.ExitTaxiway => CommandAcceptance.Allowed,
            // FOLLOW keeps the climb: re-entering the pattern, it is the circuit's upwind and only the lead is set; on the
            // missed approach the dispatcher refuses an IFR follower and re-sequences a VFR one in place, or clears the chain
            // itself for the installs that replace it. Either way a refusal leaves the chain untouched.
            CanonicalCommandType.Follow => CommandAcceptance.Allowed,
            _ => CommandAcceptance.ClearsPhase,
        };
    }
}

internal static partial class GoAroundPhaseLog
{
    [LoggerMessage(
        Level = LogLevel.Debug,
        Message = "[GoAround] {Callsign}: Class B cap re-asserted at {Cap}ft, go-around target {Alt:F0}ft kept for its release"
    )]
    internal static partial void GoAroundClassBCapReAsserted(this ILogger logger, string callsign, double? cap, double alt);

    [LoggerMessage(Level = LogLevel.Debug, Message = "[GoAround] {Callsign}: started, rwyHdg={Hdg:F0}, targetAlt={Alt:F0}ft, assignedHdg={AssHdg}")]
    internal static partial void GoAroundStartedRwyHdgTargetAltFtAssignedHdg(
        this ILogger logger,
        string callsign,
        double hdg,
        double alt,
        string assHdg
    );

    [LoggerMessage(Level = LogLevel.Debug, Message = "[GoAround] {Callsign}: turning to assigned heading {Hdg} at {Agl:F0}ft AGL")]
    internal static partial void GoAroundTurningToAssignedHeadingAt(this ILogger logger, string callsign, double hdg, double agl);

    [LoggerMessage(
        Level = LogLevel.Warning,
        Message = "[GoAround] {Callsign}: no missed approach point position for {Airport} {Approach}; turning without the MAP gate"
    )]
    internal static partial void GoAroundNoMissedApproachPointPosition(this ILogger logger, string callsign, string? airport, string? approach);

    [LoggerMessage(Level = LogLevel.Debug, Message = "[GoAround] {Callsign}: complete at {Agl:F0}ft AGL, IAS={Ias:F0}kts")]
    internal static partial void GoAroundCompleteAtFtAGLIAS(this ILogger logger, string callsign, double agl, double ias);

    [LoggerMessage(Level = LogLevel.Debug, Message = "[GoAround] {Callsign}: retargeted as pattern climb-out, targetAlt={Alt}ft")]
    internal static partial void GoAroundRetargetedAsPatternClimbOut(this ILogger logger, string callsign, int alt);
}
