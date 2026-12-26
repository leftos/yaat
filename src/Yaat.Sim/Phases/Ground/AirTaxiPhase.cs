using Microsoft.Extensions.Logging;
using Yaat.Sim.Commands;
using Yaat.Sim.Simulation.Snapshots;

namespace Yaat.Sim.Phases.Ground;

/// <summary>
/// Helicopter air taxi: lifts to AirTaxiAltitudeAgl (100ft AGL), flies direct
/// to destination at AirTaxiSpeed, then hovers over destination.
/// Per FAA 7110.65 §3-11-1.c: below 100ft AGL, above 20 KIAS.
/// </summary>
public sealed class AirTaxiPhase(double targetLat, double targetLon, string? destinationName) : Phase
{
    private static readonly ILogger Log = SimLog.CreateLogger("AirTaxiPhase");

    private const double ArrivalThresholdNm = 0.01;
    private const double BrakeStartNm = 0.10;
    private const double LogIntervalSeconds = 3.0;

    private readonly double _targetLat = targetLat;
    private readonly double _targetLon = targetLon;
    private readonly string? _destinationName = destinationName;

    private double _targetAltitude;
    private bool _liftingOff;
    private bool _descending;
    private double _timeSinceLastLog;

    public override string Name => "AirTaxi";

    public override void OnStart(PhaseContext ctx)
    {
        // Drop stale steering targets left by whatever the heli was doing before the air-taxi
        // (a prior FH/CM leaves TargetTrueHeading + AssignedMagneticHeading/AssignedAltitude set;
        // HelicopterTakeoff leaves a runway-heading target). Without this, FlightPhysics.UpdateHeading
        // keeps snapping the heli back to the old heading every tick, so it flies a frozen heading
        // straight past the spot instead of homing on it.
        ctx.Targets.TargetTrueHeading = null;
        ctx.Targets.AssignedMagneticHeading = null;
        ctx.Targets.AssignedAltitude = null;
        ctx.Targets.PreferredTurnDirection = null;
        ctx.Targets.NavigationRoute.Clear();

        // Field elevation comes from the airport (resolved in PhaseContext), not the current
        // altitude. An airborne heli given ATXI/LAND must descend to the pad at field level, not
        // hold an air-taxi altitude 100 ft above wherever it happened to be.
        double aglTarget = CategoryPerformance.AirTaxiAltitudeAgl(ctx.Category);
        _targetAltitude = ctx.FieldElevation + aglTarget;

        double maxSpeed = CategoryPerformance.AirTaxiSpeed(ctx.Category);
        ctx.Targets.TargetSpeed = maxSpeed;

        if (ctx.Aircraft.IsOnGround)
        {
            _liftingOff = true;
            // Ground → air: the ground-frame taxi speed becomes the equivalent indicated airspeed.
            GroundFrame.LiftIntoAirTaxi(ctx.Aircraft, GroundFrame.IasForGroundSpeed(ctx.Aircraft, ctx.Aircraft.IndicatedAirspeed));
            ctx.Targets.TargetAltitude = _targetAltitude;
            ctx.Targets.DesiredVerticalRate = AircraftPerformance.InitialClimbRate(ctx.AircraftType, ctx.Category);
        }
        else
        {
            ctx.Targets.TargetAltitude = _targetAltitude;
        }

        if (Log.IsEnabled(LogLevel.Debug))
        {
            Log.AirTaxiStartedAtTargetAltSpeed(
                ctx.Aircraft.Callsign,
                _destinationName ?? "direct",
                _targetLat,
                _targetLon,
                _targetAltitude,
                maxSpeed
            );
        }
    }

    public override bool OnTick(PhaseContext ctx)
    {
        if (ctx.Aircraft.Ground.IsImmobile)
        {
            ctx.Targets.TargetSpeed = 0;
            return false;
        }

        double dist = GeoMath.DistanceNm(ctx.Aircraft.Position, new LatLon(_targetLat, _targetLon));
        var target = new LatLon(_targetLat, _targetLon);
        double maxSpeed = CategoryPerformance.AirTaxiSpeed(ctx.Category);

        // Phase 1: lifting off — climb in place toward AirTaxiAltitudeAgl. Don't
        // start cruise navigation or brake ramp until we're at ~80% of target alt.
        if (_liftingOff)
        {
            double agl = ctx.Aircraft.Altitude - (_targetAltitude - CategoryPerformance.AirTaxiAltitudeAgl(ctx.Category));
            if (agl >= CategoryPerformance.AirTaxiAltitudeAgl(ctx.Category) * 0.8)
            {
                _liftingOff = false;
            }
            else
            {
                ctx.Targets.TargetTrueHeading = new TrueHeading(GeoMath.BearingTo(ctx.Aircraft.Position, target));
                ApplySteerTurnRate(ctx);
                return false;
            }
        }

        // Distance-aware brake ramp: cruise at AirTaxiSpeed while far from the
        // target, then linearly scale TargetSpeed to 0 across the brake zone so
        // the heli arrives at the destination with near-zero ground speed instead
        // of overshooting and coasting to a stop past the spot.
        ctx.Targets.TargetSpeed = (dist >= BrakeStartNm) ? maxSpeed : maxSpeed * (dist / BrakeStartNm);
        ctx.Targets.TargetAltitude = _targetAltitude;

        // Always steer toward the target via the standard heading target (FlightPhysics.UpdateHeading
        // turns the heli) so any overshoot self-corrects. Setting ctx.Aircraft.TrueHeading directly
        // here is fragile: a stale ControlTargets.TargetTrueHeading would override it every tick.
        double brg = GeoMath.BearingTo(ctx.Aircraft.Position, target);
        ctx.Targets.TargetTrueHeading = new TrueHeading(brg);
        ApplySteerTurnRate(ctx);

        _timeSinceLastLog += ctx.DeltaSeconds;
        if (_timeSinceLastLog >= LogIntervalSeconds)
        {
            _timeSinceLastLog = 0;
            if (Log.IsEnabled(LogLevel.Trace))
            {
                Log.AirTaxiDistNmHdgBrgAlt(
                    ctx.Aircraft.Callsign,
                    dist,
                    ctx.Aircraft.TrueHeading.Degrees,
                    brg,
                    ctx.Aircraft.Altitude,
                    ctx.Aircraft.GroundSpeed,
                    ctx.Targets.TargetSpeed ?? 0
                );
            }
        }

        // Complete when at the spot AND stopped.
        if (dist <= ArrivalThresholdNm && ctx.Aircraft.GroundSpeed <= 2.0)
        {
            if (!_descending)
            {
                _descending = true;
                if (Log.IsEnabled(LogLevel.Debug))
                {
                    Log.AirTaxiArrivedOverHovering(ctx.Aircraft.Callsign, _destinationName ?? "destination");
                }
            }
            return true;
        }

        return false;
    }

    public override void OnEnd(PhaseContext ctx, PhaseStatus endStatus)
    {
        // Release the groundspeed-scaled steering turn rate so the next phase / the command queue
        // reverts to the category default. Leave a user-issued explicit turn rate (TRATE) intact.
        if (!ctx.Targets.HasExplicitTurnRate)
        {
            ctx.Targets.TurnRateOverride = null;
        }

        Log.AirTaxiEnded(ctx.Aircraft.Callsign, endStatus);
    }

    /// <summary>
    /// Drive the steering turn rate from groundspeed: a helicopter pivots far faster at low speed
    /// than the coordinated airborne rate, so scale from the air-taxi cruise rate up to the hover
    /// pedal-turn rate as the heli slows, letting it swing onto the spot. A user-issued explicit
    /// turn rate (TRATE) is respected and left untouched.
    /// </summary>
    private static void ApplySteerTurnRate(PhaseContext ctx)
    {
        if (ctx.Targets.HasExplicitTurnRate)
        {
            return;
        }

        ctx.Targets.TurnRateOverride = SteerTurnRate(ctx.Category, ctx.Aircraft.GroundSpeed);
    }

    /// <summary>
    /// Linear interpolation of turn rate (deg/s) by groundspeed: the category hover (ground)
    /// pedal-turn rate at 0 kt, the standard airborne rate at air-taxi cruise speed and above.
    /// </summary>
    internal static double SteerTurnRate(AircraftCategory category, double groundSpeedKts)
    {
        double cruiseRate = CategoryPerformance.TurnRate(category);
        double hoverRate = CategoryPerformance.GroundTurnRate(category);
        double cruiseSpeed = CategoryPerformance.AirTaxiSpeed(category);
        double t = cruiseSpeed > 0 ? Math.Clamp(groundSpeedKts / cruiseSpeed, 0.0, 1.0) : 1.0;
        return hoverRate + (cruiseRate - hoverRate) * t;
    }

    public override CommandAcceptance CanAcceptCommand(CanonicalCommandType cmd) =>
        // Any airborne maneuvering command (FH, turns, CM/DM, SPD, DCT, a new ATXI/LAND, DEL) pulls
        // the heli out of the air-taxi and hands control to the command queue. HPP (hover present
        // position) and a re-issued ATXI/LAND are routed by the dispatcher's tower-command path
        // before this gate; the ground HOLD/RES verbs don't apply to an airborne heli. The
        // dispatcher dry-runs the command before clearing the phase, so ground commands that can't
        // apply airborne (TAXI/PUSH) are rejected without orphaning the phase.
        CommandAcceptance.ClearsPhase;

    public override PhaseDto ToSnapshot() =>
        new AirTaxiPhaseDto
        {
            Status = (int)Status,
            ElapsedSeconds = ElapsedSeconds,
            Requirements = SnapshotRequirements(),
            TargetLat = _targetLat,
            TargetLon = _targetLon,
            DestinationName = _destinationName,
            TargetAltitude = _targetAltitude,
            LiftingOff = _liftingOff,
            Descending = _descending,
            TimeSinceLastLog = _timeSinceLastLog,
        };

    public static AirTaxiPhase FromSnapshot(AirTaxiPhaseDto dto)
    {
        var phase = new AirTaxiPhase(dto.TargetLat, dto.TargetLon, dto.DestinationName)
        {
            _targetAltitude = dto.TargetAltitude,
            _liftingOff = dto.LiftingOff,
            _descending = dto.Descending,
            _timeSinceLastLog = dto.TimeSinceLastLog,
            Status = (PhaseStatus)dto.Status,
            ElapsedSeconds = dto.ElapsedSeconds,
        };
        phase.RestoreRequirements(dto.Requirements);
        return phase;
    }
}

internal static partial class AirTaxiPhaseLog
{
    [LoggerMessage(
        Level = LogLevel.Debug,
        Message = "[AirTaxi] {Callsign}: started → {Dest} at ({Lat:F6},{Lon:F6}), targetAlt={Alt:F0}, speed={Spd:F0}"
    )]
    internal static partial void AirTaxiStartedAtTargetAltSpeed(
        this ILogger logger,
        string callsign,
        string dest,
        double lat,
        double lon,
        double alt,
        double spd
    );

    [LoggerMessage(
        Level = LogLevel.Trace,
        Message = "[AirTaxi] {Callsign}: dist={Dist:F3}nm, hdg={Hdg:F0}, brg={Brg:F0}, alt={Alt:F0}, gs={Gs:F0}, tgtSpd={Tgt:F0}"
    )]
    internal static partial void AirTaxiDistNmHdgBrgAlt(
        this ILogger logger,
        string callsign,
        double dist,
        double hdg,
        double brg,
        double alt,
        double gs,
        double tgt
    );

    [LoggerMessage(Level = LogLevel.Debug, Message = "[AirTaxi] {Callsign}: arrived over {Dest}, hovering")]
    internal static partial void AirTaxiArrivedOverHovering(this ILogger logger, string callsign, string dest);

    [LoggerMessage(Level = LogLevel.Debug, Message = "[AirTaxi] {Callsign}: ended ({Status})")]
    internal static partial void AirTaxiEnded(this ILogger logger, string callsign, PhaseStatus status);
}
