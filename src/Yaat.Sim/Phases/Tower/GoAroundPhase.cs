using Microsoft.Extensions.Logging;
using Yaat.Sim.Commands;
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
            Status = (PhaseStatus)dto.Status,
            ElapsedSeconds = dto.ElapsedSeconds,
        };
        phase.RestoreRequirements(dto.Requirements);
        phase._fieldElevation = dto.FieldElevation;
        phase._runwayTrueHeading = TrueHeading.FromSnapshot(dto.RunwayTrueHeadingDeg);
        phase._headingAssigned = dto.HeadingAssigned;
        phase.PursuesRunwaylessLeadAfterClimb = dto.PursuesRunwaylessLeadAfterClimb ?? false;
        return phase;
    }

    /// <summary>Heading to fly in magnetic (null = runway heading).</summary>
    public MagneticHeading? AssignedMagneticHeading { get; internal set; }

    /// <summary>Altitude to climb to (null = self-clear at 2000 AGL).</summary>
    public int? TargetAltitude { get; internal set; }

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
        double targetAlt = TargetAltitude ?? (_fieldElevation + SelfClearAgl);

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
        ctx.Targets.TargetTrueHeading = _runwayTrueHeading;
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

        bool complete = (agl >= targetAgl) || IsLevelAtCeilingBelowTarget(ctx, targetAgl + _fieldElevation);
        if (complete)
        {
            LogComplete(ctx, agl);
        }

        return complete;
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
