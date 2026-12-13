using Microsoft.Extensions.Logging;
using Yaat.Sim.Commands;
using Yaat.Sim.Data;
using Yaat.Sim.Data.Vnas;
using Yaat.Sim.Simulation.Snapshots;

namespace Yaat.Sim.Phases.Tower;

/// <summary>
/// Go-around: full power, climb on runway heading, accelerate. Completes at <see cref="TargetAltitude"/> —
/// pattern altitude less the AIM 4-3-2 handoff margin when re-entering the pattern, the published
/// missed-approach altitude on an instrument approach, or the controller's assigned altitude — and at
/// 2000ft AGL (self-clear) when none of those apply.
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

    private double _fieldElevation;
    private TrueHeading _runwayTrueHeading;
    private bool _headingAssigned;

    public override string Name => "GoAround";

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
            TargetAltitude = TargetAltitude,
            ReenterPattern = ReenterPattern,
            FieldElevation = _fieldElevation,
            RunwayTrueHeadingDeg = _runwayTrueHeading.Degrees,
            HeadingAssigned = _headingAssigned,
            NextLandingFullStop = NextLandingFullStop,
            PursuesRunwaylessLeadAfterClimb = PursuesRunwaylessLeadAfterClimb ? true : null,
            ClimbBeyondTriggerFt = ClimbBeyondTriggerFt,
            MapDistanceNm = _mapDistanceNm,
            MapFixLat = _mapFix?.Lat,
            MapFixLon = _mapFix?.Lon,
            MapInboundCourseDeg = _mapInboundCourse?.Degrees,
            LegTrueCourseDeg = _legTrueCourse?.Degrees,
        };

    public static GoAroundPhase FromSnapshot(GoAroundPhaseDto dto)
    {
        MagneticHeading? assignedHeading = dto.AssignedMagneticHeadingDeg.HasValue ? new MagneticHeading(dto.AssignedMagneticHeadingDeg.Value) : null;
        var phase = new GoAroundPhase
        {
            AssignedMagneticHeading = assignedHeading,
            TargetAltitude = dto.TargetAltitude,
            ReenterPattern = dto.ReenterPattern,
            NextLandingFullStop = dto.NextLandingFullStop,
            ClimbBeyondTriggerFt = dto.ClimbBeyondTriggerFt,
            Status = (PhaseStatus)dto.Status,
            ElapsedSeconds = dto.ElapsedSeconds,
        };
        phase.RestoreRequirements(dto.Requirements);
        phase._fieldElevation = dto.FieldElevation;
        phase._runwayTrueHeading = TrueHeading.FromSnapshot(dto.RunwayTrueHeadingDeg);
        phase._headingAssigned = dto.HeadingAssigned;
        phase.PursuesRunwaylessLeadAfterClimb = dto.PursuesRunwaylessLeadAfterClimb ?? false;
        phase._mapDistanceNm = dto.MapDistanceNm;
        phase._mapFix = ((dto.MapFixLat is { } mapLat) && (dto.MapFixLon is { } mapLon)) ? new LatLon(mapLat, mapLon) : null;
        phase._mapInboundCourse = dto.MapInboundCourseDeg is { } inbound ? TrueHeading.FromSnapshot(inbound) : null;
        phase._legTrueCourse = dto.LegTrueCourseDeg is { } leg ? TrueHeading.FromSnapshot(leg) : null;
        return phase;
    }

    /// <summary>Heading to fly in magnetic (null = runway heading).</summary>
    public MagneticHeading? AssignedMagneticHeading { get; internal set; }

    /// <summary>Altitude to climb to (null = self-clear at 2000 AGL).</summary>
    public int? TargetAltitude { get; internal set; }

    /// <summary>
    /// Set when <see cref="TargetAltitude"/> is the altitude the published missed approach turns at
    /// (<see cref="ApproachClearance.MissedApproachTurnTriggerFt"/>): the altitude the climb targets instead (the published
    /// missed-approach altitude, or the controller's altitude given with the go-around). The phase then completes only at or
    /// above <see cref="TargetAltitude"/> and at or past the missed approach point, so an early missed approach flies to the
    /// MAP before it turns (AIM 5-4-21). Null on any other go-around, which completes at <see cref="TargetAltitude"/> alone.
    /// </summary>
    public int? ClimbBeyondTriggerFt { get; internal set; }

    /// <summary>
    /// The missed approach point's distance from the threshold (nm), read from the approach clearance when a go-around with
    /// <see cref="ClimbBeyondTriggerFt"/> starts on a procedure whose MAP is a runway fix or none; null otherwise.
    /// </summary>
    private double? _mapDistanceNm;

    /// <summary>
    /// The named MAP fix a go-around with <see cref="ClimbBeyondTriggerFt"/> waits to pass along
    /// <see cref="_mapInboundCourse"/>; null when the MAP is a runway fix or none (<see cref="_mapDistanceNm"/> is used).
    /// </summary>
    private LatLon? _mapFix;

    /// <summary>
    /// The final approach course (true) a go-around with <see cref="ClimbBeyondTriggerFt"/> holds until the MAP, and along which
    /// a named MAP fix is passed; null otherwise.
    /// </summary>
    private TrueHeading? _mapInboundCourse;

    /// <summary>
    /// The missed approach's first-leg course (true) a go-around with <see cref="ClimbBeyondTriggerFt"/> flies from the MAP to
    /// its turn (<see cref="ApproachClearance.MissedApproachFirstLegCourse"/>, a VA heading turned true with the aircraft's
    /// declination as the go-around starts, as an assigned heading is); null otherwise, when the runway heading is flown.
    /// </summary>
    private TrueHeading? _legTrueCourse;

    /// <summary>The MAP distance from the threshold used when the clearance carries none, as FinalApproachPhase uses.</summary>
    private const double DefaultMapDistanceNm = 0.5;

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
        _runwayTrueHeading = ctx.Runway?.TrueHeading ?? ctx.Aircraft.TrueHeading;

        ctx.Aircraft.IsOnGround = false;

        // The missed approach is a new route: no fix the first arrival sequenced is behind the aircraft on it.
        ctx.Targets.ClearSequencedFixes();

        // TOGA power climb
        double climbRate = AircraftPerformance.InitialClimbRate(ctx.AircraftType, ctx.Category);
        double climbSpeed = AircraftPerformance.InitialClimbSpeed(ctx.AircraftType, ctx.Category);
        if (ClimbBeyondTriggerFt is not null)
        {
            ArmMissedApproachTurn(ctx.Aircraft.Phases?.ActiveApproach, ctx.Aircraft.Declination);
        }

        // Waiting for the MAP above the published missed-approach altitude, the go-around holds its altitude: it never descends
        // unless told to (a controller's altitude given with it is set after it starts).
        double targetAlt =
            (ClimbBeyondTriggerFt is { } beyond) ? Math.Max(beyond, ctx.Aircraft.Altitude) : (TargetAltitude ?? (_fieldElevation + SelfClearAgl));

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
            Log.LogDebug(
                "[GoAround] {Callsign}: Class B cap re-asserted at {Cap}ft, go-around target {Alt:F0}ft kept for its release",
                ctx.Aircraft.Callsign,
                ctx.Targets.AltitudeCeiling,
                targetAlt
            );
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
            Log.LogDebug(
                "[GoAround] {Callsign}: started, rwyHdg={Hdg:F0}, targetAlt={Alt:F0}ft, assignedHdg={AssHdg}",
                ctx.Aircraft.Callsign,
                _runwayTrueHeading.Degrees,
                targetAlt,
                AssignedMagneticHeading?.ToString() ?? "none"
            );
        }
    }

    public override bool OnTick(PhaseContext ctx)
    {
        // A go-around told to follow keeps climbing; the lifecycle ends only the follow (a lead landed, despawned or lost from
        // sight), with the pattern legs' texts. A cancel can replace the phase list mid-tick, so this tick ends.
        if (AirborneFollowHelper.CheckLeadLifecycle(ctx))
        {
            return false;
        }

        double agl = ctx.Aircraft.Altitude - _fieldElevation;

        // The first leg waits for the MAP: the course switches from the final approach course to the leg's on the tick the
        // aircraft reaches it. A heading the controller assigned keeps precedence.
        if (!_headingAssigned && (_legTrueCourse is not null))
        {
            ctx.Targets.TargetTrueHeading = GoAroundCourse(ctx);
        }

        if (!_headingAssigned && AssignedMagneticHeading is not null && agl >= NoTurnAgl)
        {
            _headingAssigned = true;
            ctx.Targets.TargetTrueHeading = AssignedMagneticHeading.Value.ToTrue(ctx.Aircraft.Declination);
            if (Log.IsEnabled(LogLevel.Debug))
            {
                Log.LogDebug(
                    "[GoAround] {Callsign}: turning to assigned heading {Hdg} at {Agl:F0}ft AGL",
                    ctx.Aircraft.Callsign,
                    AssignedMagneticHeading.Value.Degrees,
                    agl
                );
            }
        }

        double targetAgl = TargetAltitude.HasValue ? TargetAltitude.Value - _fieldElevation : SelfClearAgl;

        bool complete = ((agl >= targetAgl) && IsAtOrPastMissedApproachPoint(ctx)) || IsLevelAtCeilingBelowTarget(ctx, targetAgl + _fieldElevation);
        if (complete)
        {
            LogComplete(ctx, agl);
        }

        return complete;
    }

    /// <summary>
    /// Reads what a go-around turning at the missed approach's first-leg altitude needs from the approach clearance: the
    /// first leg's course to fly, and the missed approach point to wait for, a named MAP fix along the final approach course
    /// when the procedure has one (its procedure, or the navigation database's when it carries none), else the MAP's
    /// distance from the threshold (0.5 NM when the clearance carries none).
    /// </summary>
    private void ArmMissedApproachTurn(ApproachClearance? clearance, double declination)
    {
        _legTrueCourse = clearance?.MissedApproachFirstLegCourse?.TrueDirection(declination);
        CifpApproachProcedure? procedure =
            clearance?.Procedure
            ?? ((clearance is null) ? null : NavigationDatabase.Instance.GetApproach(clearance.AirportCode, clearance.ApproachId));
        if ((clearance is not null) && (procedure is not null) && (ApproachCommandHandler.ExtractNamedMapFixPosition(procedure) is { } mapFix))
        {
            _mapFix = mapFix;
            _mapInboundCourse = clearance.FinalApproachCourse;
            return;
        }

        _mapInboundCourse = clearance?.FinalApproachCourse;
        _mapDistanceNm = clearance?.MapDistanceNm ?? DefaultMapDistanceNm;
    }

    /// <summary>
    /// The course the go-around flies. With the missed approach's first leg to fly, the final approach course until the
    /// missed approach point (AIM 5-4-21.b: the procedure is flown to the MAP before any turn), the runway heading when the
    /// clearance gave none, and the leg's course from the MAP on; otherwise the runway heading.
    /// </summary>
    private TrueHeading GoAroundCourse(PhaseContext ctx)
    {
        if (_legTrueCourse is not { } legCourse)
        {
            return _runwayTrueHeading;
        }

        return IsAtOrPastMissedApproachPoint(ctx) ? legCourse : (_mapInboundCourse ?? _runwayTrueHeading);
    }

    /// <summary>
    /// Whether the aircraft is at or past the missed approach point: past a named MAP fix along the final approach course, else
    /// at or inside the MAP's distance from the threshold along the runway course. Always true with no MAP to wait for
    /// (<see cref="ClimbBeyondTriggerFt"/> unset), or with only a threshold distance and no runway to measure from.
    /// </summary>
    private bool IsAtOrPastMissedApproachPoint(PhaseContext ctx)
    {
        if ((_mapFix is { } mapFix) && (_mapInboundCourse is { } inbound))
        {
            return GeoMath.AlongTrackDistanceNm(ctx.Aircraft.Position, mapFix, inbound) >= 0.0;
        }

        if ((_mapDistanceNm is not { } mapNm) || (ctx.Runway is not { } runway))
        {
            return true;
        }

        // Ahead of the threshold along the runway course is positive, so the distance still to fly to it is the negation.
        var threshold = new LatLon(runway.ThresholdLatitude, runway.ThresholdLongitude);
        double toThresholdNm = -GeoMath.AlongTrackDistanceNm(ctx.Aircraft.Position, threshold, _runwayTrueHeading);
        return toThresholdNm <= mapNm;
    }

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
    private static void LogComplete(PhaseContext ctx, double agl)
    {
        if (Log.IsEnabled(LogLevel.Debug))
        {
            Log.LogDebug(
                "[GoAround] {Callsign}: complete at {Agl:F0}ft AGL, IAS={Ias:F0}kts",
                ctx.Aircraft.Callsign,
                agl,
                ctx.Aircraft.IndicatedAirspeed
            );
        }
    }

    /// <summary>
    /// Convert an in-progress climb-out into a pattern go-around, as when MLT/MRT is issued after GA.
    /// The aircraft levels at <paramref name="targetAltitude"/> — pattern altitude less the AIM 4-3-2
    /// handoff margin — and the pattern circuit is appended when the climb completes. Any heading the
    /// go-around was assigned is dropped: the pattern, not a vector, now owns the aircraft's lateral
    /// path. Amends the active phase in place (cf. <see cref="FinalApproachPhase.RetargetRunway"/>) so
    /// the climb keeps its accumulated state instead of restarting.
    /// </summary>
    internal void RetargetForPatternClimbOut(PhaseContext ctx, int targetAltitude)
    {
        TargetAltitude = targetAltitude;
        ReenterPattern = true;
        AssignedMagneticHeading = null;
        _headingAssigned = false;

        ctx.Targets.TargetAltitude = targetAltitude;
        ctx.Targets.TargetTrueHeading = _runwayTrueHeading;
        if (!ctx.Targets.HasExplicitTurnRate)
        {
            ctx.Targets.TurnRateOverride = CategoryPerformance.PatternTurnRate(ctx.Category);
        }

        if (Log.IsEnabled(LogLevel.Debug))
        {
            Log.LogDebug("[GoAround] {Callsign}: retargeted as pattern climb-out, targetAlt={Alt}ft", ctx.Aircraft.Callsign, targetAltitude);
        }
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
