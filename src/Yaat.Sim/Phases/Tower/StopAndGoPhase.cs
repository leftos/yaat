using Microsoft.Extensions.Logging;
using Yaat.Sim.Commands;
using Yaat.Sim.Simulation.Snapshots;

namespace Yaat.Sim.Phases.Tower;

/// <summary>
/// Stop-and-go: full stop on runway, brief pause, then takeoff from zero.
/// Pause duration is category-dependent (Jet 10s, Turboprop 7s, Piston 5s).
/// After pause, same takeoff profile as normal (the <see cref="GroundRollProfile"/> spool ramp to
/// Vr — idle-thrust acceleration at brake release rising to the type's steady rate — then liftoff).
/// Completes at 400ft AGL.
/// </summary>
public sealed class StopAndGoPhase : Phase, IGroundRollClock
{
    private static readonly ILogger Log = SimLog.CreateLogger("StopAndGoPhase");

    private const double LiftoffAgl = 400.0;
    private const double CenterlineGainDegPerNm = 150.0;
    private const double MaxCenterlineCorrectionDeg = 10.0;

    private double _fieldElevation;
    private TrueHeading _runwayHeading;
    private double _thresholdLat;
    private double _thresholdLon;
    private double _pauseDuration;
    private double _pauseElapsed;
    private bool _stopped;
    private bool _reaccelerating;
    private bool _airborne;
    private bool _goTriggered;
    private double _rollElapsedSeconds;

    public override string Name => "StopAndGo";

    /// <summary>
    /// Rotated off the runway after the second roll. 7110.65 3-8-2 makes a stop-and-go an arrival until its complete stop and a
    /// departure from it; YAAT classifies it at liftoff as a simplification. While braking toward the stop it is a landed
    /// aircraft under §3-10-3.a.1; from the complete stop §3-10-3.a.2 applies, blocking an arrival behind while a.2 is not met.
    /// </summary>
    public bool HasLiftedOff => _airborne;

    /// <summary>
    /// Has made its complete stop on the runway. 7110.65 3-8-2: a stop-and-go is an arrival until it makes a complete stop and
    /// a departing aircraft thereafter, so before this it is a landed aircraft still braking.
    /// </summary>
    public bool HasStopped => _stopped;

    /// <summary>
    /// Past the complete stop and the pause, on the re-acceleration roll (or already lifted off): a departure under 7110.65
    /// 3-8-2.
    /// </summary>
    public bool IsReaccelerating => _reaccelerating;

    /// <summary>On its second takeoff roll: re-accelerating after the full stop, not yet airborne.</summary>
    public bool IsTakeoffRoll => _reaccelerating && !_airborne;

    /// <inheritdoc />
    public double RollElapsedSeconds => _rollElapsedSeconds;

    public override PhaseDto ToSnapshot() =>
        new StopAndGoPhaseDto
        {
            Status = (int)Status,
            ElapsedSeconds = ElapsedSeconds,
            Requirements = Requirements.Count > 0 ? [.. Requirements.Select(r => r.ToSnapshot())] : null,
            FieldElevation = _fieldElevation,
            RunwayHeadingDeg = _runwayHeading.Degrees,
            ThresholdLat = _thresholdLat,
            ThresholdLon = _thresholdLon,
            PauseDuration = _pauseDuration,
            PauseElapsed = _pauseElapsed,
            Stopped = _stopped,
            Reaccelerating = _reaccelerating,
            Airborne = _airborne,
            GoTriggered = _goTriggered,
            RollElapsedSeconds = _rollElapsedSeconds,
        };

    public static StopAndGoPhase FromSnapshot(StopAndGoPhaseDto dto)
    {
        var phase = new StopAndGoPhase { Status = (PhaseStatus)dto.Status, ElapsedSeconds = dto.ElapsedSeconds };
        phase.RestoreRequirements(dto.Requirements);
        phase._fieldElevation = dto.FieldElevation;
        phase._runwayHeading = TrueHeading.FromSnapshot(dto.RunwayHeadingDeg);
        phase._thresholdLat = dto.ThresholdLat;
        phase._thresholdLon = dto.ThresholdLon;
        phase._pauseDuration = dto.PauseDuration;
        phase._pauseElapsed = dto.PauseElapsed;
        phase._stopped = dto.Stopped;
        phase._reaccelerating = dto.Reaccelerating;
        phase._airborne = dto.Airborne;
        phase._goTriggered = dto.GoTriggered;
        phase._rollElapsedSeconds = dto.RollElapsedSeconds;
        return phase;
    }

    public override void OnStart(PhaseContext ctx)
    {
        _fieldElevation = ctx.FieldElevation;
        _runwayHeading = ctx.Runway?.TrueHeading ?? ctx.Aircraft.TrueHeading;
        _thresholdLat = ctx.Runway?.ThresholdLatitude ?? ctx.Aircraft.Position.Lat;
        _thresholdLon = ctx.Runway?.ThresholdLongitude ?? ctx.Aircraft.Position.Lon;
        _pauseDuration = CategoryPerformance.StopAndGoPauseSeconds(ctx.Category);

        // Air → ground frame flip: the field becomes wheel speed.
        GroundFrame.EnterGround(ctx.Aircraft, ctx.Aircraft.IndicatedAirspeed);
        LandingPhase.SetTouchdownField(ctx.Aircraft, ctx.Runway);
        GroundFrame.RecordRunwayUse(ctx.Aircraft, ctx.Runway, null, null, null);

        // Touchdown ends the arrival's ATC speed assignment (§5-7-1.b.4; AIM 4-4-12.g); the second takeoff flies the
        // type's own speeds from a stop (§5-7-3.d).
        FlightCommandHandler.CancelAssignedSpeedAtTouchdown(ctx.Aircraft);

        ctx.Targets.TargetTrueHeading = _runwayHeading;
        ctx.Targets.PreferredTurnDirection = null;
        ctx.Targets.NavigationRoute.Clear();
        ctx.Targets.TargetAltitude = _fieldElevation;
        ctx.Targets.DesiredVerticalRate = null;

        // Decelerate to zero — the approach speed floor/ceiling and the 5nm-final gate ceiling went with the assignment.
        ctx.Targets.TargetSpeed = 0;

        Log.StopAndGoStartedPauseSRwyHdg(ctx.Aircraft.Callsign, _pauseDuration, _runwayHeading.Degrees);
    }

    public override bool OnTick(PhaseContext ctx)
    {
        // Steer toward runway centerline while on the ground
        if (!_airborne)
        {
            double signedXte = GeoMath.SignedCrossTrackDistanceNm(ctx.Aircraft.Position, new LatLon(_thresholdLat, _thresholdLon), _runwayHeading);
            double correction = Math.Clamp(signedXte * CenterlineGainDegPerNm, -MaxCenterlineCorrectionDeg, MaxCenterlineCorrectionDeg);
            ctx.Targets.TargetTrueHeading = new TrueHeading(_runwayHeading.Degrees - correction);
        }

        if (!_stopped)
        {
            if (ctx.Aircraft.IndicatedAirspeed < 3)
            {
                _stopped = true;
                // A stop-and-go's runway operation is its complete stop, not its touchdown (7110.65 3-8-2).
                ctx.Aircraft.RunwayOperationCount++;
                ctx.Aircraft.IndicatedAirspeed = 0;
                ctx.Targets.TargetSpeed = 0;
                Log.StopAndGoFullStopPausingS(ctx.Aircraft.Callsign, _pauseDuration);
            }
            return false;
        }

        if (!_reaccelerating)
        {
            _pauseElapsed += ctx.DeltaSeconds;
            if (_pauseElapsed >= _pauseDuration || _goTriggered)
            {
                _reaccelerating = true;
                Log.StopAndGoPauseCompleteReaccelerating(ctx.Aircraft.Callsign);
            }
            return false;
        }

        if (!_airborne)
        {
            double vr = AircraftPerformance.RotationSpeed(ctx.AircraftType, ctx.Category);
            var profile = GroundRollProfile.For(ctx.AircraftType, ctx.Category);

            // Ground-frame roll: integrate groundspeed, gate rotation on the indicated
            // airspeed it implies (headwind + density corrected). The increment is the spool
            // ramp's own gain over this sub-tick, clocked from the start of the reacceleration
            // (the pause spooled the engines down, so this roll spools up like any other).
            double rollStartSeconds = _rollElapsedSeconds;
            _rollElapsedSeconds += ctx.DeltaSeconds;
            double increment = profile.SpeedAt(_rollElapsedSeconds) - profile.SpeedAt(rollStartSeconds);
            double groundSpeed = ctx.Aircraft.IndicatedAirspeed + increment;
            ctx.Targets.TargetSpeed = null;

            if (GroundFrame.IasForGroundSpeed(ctx.Aircraft, groundSpeed) >= vr)
            {
                _airborne = true;
                GroundFrame.LiftOff(ctx.Aircraft, vr, ctx.Runway, ctx.ScenarioElapsedSeconds);
                Log.StopAndGoAirborneAtVrKts(ctx.Aircraft.Callsign, vr);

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

            return false;
        }

        // The next circuit is built when this phase completes, so the cap is the circuit just flown.
        PatternCompression.HoldClimbCap(ctx, PatternCompression.FlownCircuit(ctx.Aircraft.Phases));
        double agl = ctx.Aircraft.Altitude - _fieldElevation;
        return agl >= LiftoffAgl;
    }

    /// <summary>A stop-and-go that ends without a liftoff has not departed: it leaves no last runway use.</summary>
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
            CanonicalCommandType.Go => CommandAcceptance.Allowed,
            CanonicalCommandType.Delete => CommandAcceptance.ClearsPhase,
            _ => CommandAcceptance.Rejected("aircraft is in a stop-and-go on the runway; only GA, GO (once stopped), or DEL apply"),
        };
    }

    internal void TriggerGo() => _goTriggered = true;

    protected override List<ClearanceRequirement> CreateRequirements() => [];
}

internal static partial class StopAndGoPhaseLog
{
    [LoggerMessage(Level = LogLevel.Debug, Message = "[StopAndGo] {Callsign}: started, pause={Pause:F1}s, rwyHdg={Hdg:F0}")]
    internal static partial void StopAndGoStartedPauseSRwyHdg(this ILogger logger, string callsign, double pause, double hdg);

    [LoggerMessage(Level = LogLevel.Debug, Message = "[StopAndGo] {Callsign}: full stop, pausing {Pause:F1}s")]
    internal static partial void StopAndGoFullStopPausingS(this ILogger logger, string callsign, double pause);

    [LoggerMessage(Level = LogLevel.Debug, Message = "[StopAndGo] {Callsign}: pause complete, reaccelerating")]
    internal static partial void StopAndGoPauseCompleteReaccelerating(this ILogger logger, string callsign);

    [LoggerMessage(Level = LogLevel.Debug, Message = "[StopAndGo] {Callsign}: airborne at Vr={Vr:F0}kts")]
    internal static partial void StopAndGoAirborneAtVrKts(this ILogger logger, string callsign, double vr);
}
