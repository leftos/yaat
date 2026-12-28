using Microsoft.Extensions.Logging;
using Yaat.Sim.Commands;
using Yaat.Sim.Simulation.Snapshots;

namespace Yaat.Sim.Phases.Tower;

/// <summary>
/// Touch-and-go: brief rollout after touchdown, then reaccelerate and take off.
/// Rollout duration is category-dependent (Jet 10s, Turboprop 8s, Piston 6s).
/// After rollout, reaccelerates along the <see cref="GroundRollProfile"/> spool ramp to Vr — idle-thrust
/// acceleration as the power comes up, rising to the type's steady rate — then lifts off.
/// The roll clock starts at zero from the rollout speed rather than being seeded from it: the engines
/// were at idle at touchdown, so the whole spool still lies ahead however fast the aircraft is rolling.
/// Completes at 400ft AGL (same as TakeoffPhase).
/// </summary>
public sealed class TouchAndGoPhase : Phase, IGroundRollClock
{
    private static readonly ILogger Log = SimLog.CreateLogger("TouchAndGoPhase");

    private const double LiftoffAgl = 400.0;
    private const double CenterlineGainDegPerNm = 150.0;
    private const double MaxCenterlineCorrectionDeg = 10.0;

    private double _fieldElevation;
    private TrueHeading _runwayHeading;
    private double _thresholdLat;
    private double _thresholdLon;
    private double _rolloutDuration;
    private double _rolloutElapsed;
    private bool _reaccelerating;
    private bool _airborne;
    private double _rollElapsedSeconds;

    public override string Name => "TouchAndGo";

    /// <summary>
    /// Rotated off the runway. 7110.65 3-8-2 makes a touch-and-go a departure from touchdown; YAAT classifies it at liftoff as a
    /// simplification, and judges the ground interval before it by §3-10-3.a.2, blocking an arrival behind while a.2 is not met.
    /// </summary>
    public bool HasLiftedOff => _airborne;

    /// <summary>Past the rollout dwell and on the re-acceleration ramp to Vr (or already lifted off).</summary>
    public bool IsReaccelerating => _reaccelerating;

    /// <summary>Seconds of the rollout dwell still to run before the re-acceleration begins; 0 once it has begun.</summary>
    public double RolloutRemainingSeconds => _reaccelerating ? 0 : Math.Max(0, _rolloutDuration - _rolloutElapsed);

    /// <inheritdoc />
    public double RollElapsedSeconds => _rollElapsedSeconds;

    /// <summary>
    /// The speed the rollout dwell slows toward: the type's touchdown speed less the category's touch-and-go bleed over the
    /// dwell, floored at 40 kt. The flight physics close on it at the ground speed-change rate.
    /// </summary>
    public double RolloutTargetSpeedKts(string aircraftType, AircraftCategory category) =>
        Math.Max(
            AircraftPerformance.TouchdownSpeed(aircraftType, category) - (CategoryPerformance.TouchAndGoDecelRate(category) * _rolloutDuration),
            40
        );

    public override PhaseDto ToSnapshot() =>
        new TouchAndGoPhaseDto
        {
            Status = (int)Status,
            ElapsedSeconds = ElapsedSeconds,
            Requirements = Requirements.Count > 0 ? [.. Requirements.Select(r => r.ToSnapshot())] : null,
            FieldElevation = _fieldElevation,
            RunwayHeadingDeg = _runwayHeading.Degrees,
            ThresholdLat = _thresholdLat,
            ThresholdLon = _thresholdLon,
            RolloutDuration = _rolloutDuration,
            RolloutElapsed = _rolloutElapsed,
            Reaccelerating = _reaccelerating,
            Airborne = _airborne,
            RollElapsedSeconds = _rollElapsedSeconds,
        };

    public static TouchAndGoPhase FromSnapshot(TouchAndGoPhaseDto dto)
    {
        var phase = new TouchAndGoPhase { Status = (PhaseStatus)dto.Status, ElapsedSeconds = dto.ElapsedSeconds };
        phase.RestoreRequirements(dto.Requirements);
        phase._fieldElevation = dto.FieldElevation;
        phase._runwayHeading = TrueHeading.FromSnapshot(dto.RunwayHeadingDeg);
        phase._thresholdLat = dto.ThresholdLat;
        phase._thresholdLon = dto.ThresholdLon;
        phase._rolloutDuration = dto.RolloutDuration;
        phase._rolloutElapsed = dto.RolloutElapsed;
        phase._reaccelerating = dto.Reaccelerating;
        phase._airborne = dto.Airborne;
        phase._rollElapsedSeconds = dto.RollElapsedSeconds;
        return phase;
    }

    public override void OnStart(PhaseContext ctx)
    {
        _fieldElevation = ctx.FieldElevation;
        _runwayHeading = ctx.Runway?.TrueHeading ?? ctx.Aircraft.TrueHeading;
        _thresholdLat = ctx.Runway?.ThresholdLatitude ?? ctx.Aircraft.Position.Lat;
        _thresholdLon = ctx.Runway?.ThresholdLongitude ?? ctx.Aircraft.Position.Lon;
        _rolloutDuration = CategoryPerformance.TouchAndGoRolloutSeconds(ctx.Category);

        // Start decelerating on the runway (air → ground frame flip: the field becomes wheel speed)
        GroundFrame.EnterGround(ctx.Aircraft, ctx.Aircraft.IndicatedAirspeed);
        LandingPhase.SetTouchdownField(ctx.Aircraft, ctx.Runway);
        // A touch-and-go's touchdown is its runway operation (7110.65 3-8-2): it departs from here on.
        ctx.Aircraft.RunwayOperationCount++;
        GroundFrame.RecordRunwayUse(ctx.Aircraft, ctx.Runway, null, null, null);

        // Touchdown ends the arrival's ATC speed assignment (§5-7-1.b.4; AIM 4-4-12.g): the climb-out is a departure
        // from the touchdown on and flies the type's own pattern speeds (§5-7-3.d).
        FlightCommandHandler.CancelAssignedSpeedAtTouchdown(ctx.Aircraft);

        ctx.Targets.TargetTrueHeading = _runwayHeading;
        ctx.Targets.PreferredTurnDirection = null;
        if (!ctx.Targets.HasExplicitTurnRate)
        {
            ctx.Targets.TurnRateOverride = CategoryPerformance.PatternTurnRate(ctx.Category);
        }
        ctx.Targets.NavigationRoute.Clear();
        ctx.Targets.TargetAltitude = _fieldElevation;
        ctx.Targets.DesiredVerticalRate = null;

        // Decelerate briefly — the approach speed floor/ceiling and the 5nm-final gate ceiling went with the assignment.
        ctx.Targets.TargetSpeed = RolloutTargetSpeedKts(ctx.AircraftType, ctx.Category);

        LogStarted(ctx.Aircraft.Callsign, _rolloutDuration, _runwayHeading);
    }

    /// <summary>Logs at Debug that the touch-and-go started, with its rollout time and runway heading.</summary>
    private static void LogStarted(string callsign, double rolloutSeconds, TrueHeading runwayHeading) =>
        Log.TouchAndGoStartedRolloutSRwyHdg(callsign, rolloutSeconds, runwayHeading.Degrees);

    public override bool OnTick(PhaseContext ctx)
    {
        // Steer toward runway centerline while on the ground
        if (!_airborne)
        {
            double signedXte = GeoMath.SignedCrossTrackDistanceNm(ctx.Aircraft.Position, new LatLon(_thresholdLat, _thresholdLon), _runwayHeading);
            double correction = Math.Clamp(signedXte * CenterlineGainDegPerNm, -MaxCenterlineCorrectionDeg, MaxCenterlineCorrectionDeg);
            ctx.Targets.TargetTrueHeading = new TrueHeading(_runwayHeading.Degrees - correction);
        }

        _rolloutElapsed += ctx.DeltaSeconds;

        if (!_reaccelerating && _rolloutElapsed >= _rolloutDuration)
        {
            _reaccelerating = true;
            LogReaccelerating(ctx.Aircraft.Callsign);
        }

        if (_reaccelerating && !_airborne)
        {
            double vr = AircraftPerformance.RotationSpeed(ctx.AircraftType, ctx.Category);
            var profile = GroundRollProfile.For(ctx.AircraftType, ctx.Category);

            // Ground-frame roll: integrate groundspeed, gate rotation on the indicated
            // airspeed it implies (headwind + density corrected). The increment is the spool
            // ramp's own gain over this sub-tick, clocked from the moment the power came up —
            // its own counter, not the rollout's.
            double rollStartSeconds = _rollElapsedSeconds;
            _rollElapsedSeconds += ctx.DeltaSeconds;
            double increment = profile.SpeedAt(_rollElapsedSeconds) - profile.SpeedAt(rollStartSeconds);
            double groundSpeed = ctx.Aircraft.IndicatedAirspeed + increment;
            ctx.Targets.TargetSpeed = null;

            if (GroundFrame.IasForGroundSpeed(ctx.Aircraft, groundSpeed) >= vr)
            {
                _airborne = true;
                GroundFrame.LiftOff(ctx.Aircraft, vr, ctx.Runway, ctx.ScenarioElapsedSeconds);
                LogAirborne(ctx.Aircraft.Callsign, vr);

                double climbRate = AircraftPerformance.InitialClimbRate(ctx.AircraftType, ctx.Category);
                double climbSpeed = AircraftPerformance.InitialClimbSpeed(ctx.AircraftType, ctx.Category);
                double targetAlt = _fieldElevation + LiftoffAgl;

                ctx.Targets.TargetAltitude = targetAlt;
                ctx.Targets.DesiredVerticalRate = climbRate;
                ctx.Targets.TargetSpeed = climbSpeed;
            }
            else
            {
                ctx.Aircraft.IndicatedAirspeed = groundSpeed;
            }
        }

        if (_airborne)
        {
            // The next circuit is built when this phase completes, so the cap is the circuit just flown.
            PatternCompression.HoldClimbCap(ctx, PatternCompression.FlownCircuit(ctx.Aircraft.Phases));
            double agl = ctx.Aircraft.Altitude - _fieldElevation;
            return agl >= LiftoffAgl;
        }

        return false;
    }

    /// <summary>Logs at Debug that the rollout is complete and the aircraft is reaccelerating.</summary>
    private static void LogReaccelerating(string callsign) => Log.TouchAndGoRolloutCompleteReaccelerating(callsign);

    /// <summary>Logs at Debug that the aircraft lifted off at <paramref name="vr"/>.</summary>
    private static void LogAirborne(string callsign, double vr) => Log.TouchAndGoAirborneAtVrKts(callsign, vr);

    /// <summary>A touch-and-go that ends without a liftoff has not departed: it leaves no last runway use.</summary>
    public override void OnEnd(PhaseContext ctx, PhaseStatus endStatus)
    {
        if (!_airborne)
        {
            ctx.Aircraft.LastRunwayUse = null;
        }
    }

    public override CommandAcceptance CanAcceptCommand(CanonicalCommandType cmd)
    {
        return cmd switch
        {
            CanonicalCommandType.GoAround => CommandAcceptance.Allowed,
            CanonicalCommandType.Delete => CommandAcceptance.ClearsPhase,
            _ => CommandAcceptance.Rejected("aircraft is in a touch-and-go; only GA or DEL apply until the aircraft is established in climb"),
        };
    }

    protected override List<ClearanceRequirement> CreateRequirements() => [];
}

internal static partial class TouchAndGoPhaseLog
{
    [LoggerMessage(Level = LogLevel.Debug, Message = "[TouchAndGo] {Callsign}: started, rollout={Roll:F1}s, rwyHdg={Hdg:F0}")]
    internal static partial void TouchAndGoStartedRolloutSRwyHdg(this ILogger logger, string callsign, double roll, double hdg);

    [LoggerMessage(Level = LogLevel.Debug, Message = "[TouchAndGo] {Callsign}: rollout complete, reaccelerating")]
    internal static partial void TouchAndGoRolloutCompleteReaccelerating(this ILogger logger, string callsign);

    [LoggerMessage(Level = LogLevel.Debug, Message = "[TouchAndGo] {Callsign}: airborne at Vr={Vr:F0}kts")]
    internal static partial void TouchAndGoAirborneAtVrKts(this ILogger logger, string callsign, double vr);
}
