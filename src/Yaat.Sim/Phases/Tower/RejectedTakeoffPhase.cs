using Microsoft.Extensions.Logging;
using Yaat.Sim.Commands;
using Yaat.Sim.Simulation.Snapshots;

namespace Yaat.Sim.Phases.Tower;

/// <summary>
/// Rejected takeoff: keep accelerating for the crew's reaction window
/// (<see cref="RejectedTakeoff.ReactionSeconds"/> — sized from 14 CFR 25.109(a)(2)(iii)'s
/// 2-second distance element, modeled here as continued acceleration, which is slightly more
/// distance and therefore conservative), then brake on the centerline at
/// <see cref="CategoryPerformance.RejectedTakeoffDecelRate"/> to a stop. Completes into
/// <see cref="Ground.HoldingInPositionPhase"/> (installed alongside it by
/// <see cref="RejectedTakeoff.Install"/>) with a "stopped on the runway, standing by" call —
/// the aircraft holds where it stopped and awaits an exit or taxi instruction
/// (AIM 4-3-18.a: movement on the movement area needs ATC approval). If the stop cannot be
/// made on the remaining pavement the roll honestly continues past the departure end — the
/// case arresting systems exist for (P/CG ARRESTING SYSTEM: "aircraft cannot be stopped …
/// during aborted takeoff"; AIM 4-3-6.d declared distances) — and the overrun is surfaced to
/// the instructor and the solo evaluator.
///
/// A clearance declined on a rolling line-up (<see cref="Declining"/>) brakes here too, but at once: no roll had begun, so there is no
/// takeoff thrust to take off first.
/// </summary>
/// <param name="rollElapsedSeconds">
/// The roll clock of the takeoff being interrupted, so the reaction window keeps accelerating on
/// the same point of the spool ramp the roll had reached.
/// </param>
public sealed class RejectedTakeoffPhase(double rollElapsedSeconds) : Phase
{
    private static readonly ILogger Log = SimLog.CreateLogger("RejectedTakeoffPhase");

    private const double CenterlineGainDegPerNm = 150.0;
    private const double MaxCenterlineCorrectionDeg = 10.0;

    private double _reactionRemainingSeconds = RejectedTakeoff.ReactionSeconds;
    private double _rollElapsedSeconds = rollElapsedSeconds;
    private TrueHeading _runwayHeading;
    private double _thresholdLat;
    private double _thresholdLon;
    private double _pavementLengthFt;

    public override string Name => "Rejected Takeoff";

    /// <summary>
    /// True for the pilot's own refusal or reject (blocked runway), false for a CTOC-commanded abort — the solo evaluator scores only the
    /// former as a §3-9-6.a event. <see cref="DeclinedBeforeTheRoll"/> tells the refusal from the reject.
    /// </summary>
    public bool AutoTriggered { get; set; }

    /// <summary>True when the pilot declined the clearance before the roll began, false for a roll given up.</summary>
    public bool DeclinedBeforeTheRoll { get; private init; }

    /// <summary>The braking of a pilot who declines the takeoff clearance while still rolling out of the line-up.</summary>
    /// <param name="rollElapsedSeconds">The roll clock of the takeoff phase that ends.</param>
    /// <returns>A phase that brakes from its first tick.</returns>
    public static RejectedTakeoffPhase Declining(double rollElapsedSeconds) =>
        new(rollElapsedSeconds) { DeclinedBeforeTheRoll = true, _reactionRemainingSeconds = 0 };

    /// <summary>Callsign of the blocking occupant the predicted stop point runs past, or null when the stop fits — drives the evaluator's no-separation Safety finding.</summary>
    public string? CannotStopShortOf { get; set; }

    /// <summary>True once the still-moving aircraft has passed the departure end of the pavement.</summary>
    public bool OverrunReported { get; private set; }

    public override PhaseDto ToSnapshot() =>
        new RejectedTakeoffPhaseDto
        {
            Status = (int)Status,
            ElapsedSeconds = ElapsedSeconds,
            Requirements = SnapshotRequirements(),
            ReactionRemainingSeconds = _reactionRemainingSeconds,
            RunwayHeadingDeg = _runwayHeading.Degrees,
            ThresholdLat = _thresholdLat,
            ThresholdLon = _thresholdLon,
            PavementLengthFt = _pavementLengthFt,
            OverrunReported = OverrunReported,
            AutoTriggered = AutoTriggered,
            CannotStopShortOf = CannotStopShortOf,
            RollElapsedSeconds = _rollElapsedSeconds,
            DeclinedBeforeTheRoll = DeclinedBeforeTheRoll ? true : null,
        };

    public static RejectedTakeoffPhase FromSnapshot(RejectedTakeoffPhaseDto dto)
    {
        var phase = new RejectedTakeoffPhase(dto.RollElapsedSeconds)
        {
            Status = (PhaseStatus)dto.Status,
            ElapsedSeconds = dto.ElapsedSeconds,
            DeclinedBeforeTheRoll = dto.DeclinedBeforeTheRoll ?? false,
        };
        phase.RestoreRequirements(dto.Requirements);
        phase._reactionRemainingSeconds = dto.ReactionRemainingSeconds;
        phase._runwayHeading = TrueHeading.FromSnapshot(dto.RunwayHeadingDeg);
        phase._thresholdLat = dto.ThresholdLat;
        phase._thresholdLon = dto.ThresholdLon;
        phase._pavementLengthFt = dto.PavementLengthFt;
        phase.OverrunReported = dto.OverrunReported;
        phase.AutoTriggered = dto.AutoTriggered;
        phase.CannotStopShortOf = dto.CannotStopShortOf;
        return phase;
    }

    public override void OnStart(PhaseContext ctx)
    {
        RunwayInfo? rwy = ctx.Aircraft.Phases?.DepartureRunway ?? ctx.Runway;
        _runwayHeading = rwy?.TrueHeading ?? ctx.Aircraft.TrueHeading;
        _thresholdLat = rwy?.ThresholdLatitude ?? ctx.Aircraft.Position.Lat;
        _thresholdLon = rwy?.ThresholdLongitude ?? ctx.Aircraft.Position.Lon;
        _pavementLengthFt = rwy?.PavementLengthFt ?? double.MaxValue;

        ctx.Aircraft.IsOnGround = true;
        ctx.Targets.TargetTrueHeading = _runwayHeading;
        ctx.Targets.TargetSpeed = null;
        ctx.Targets.PreferredTurnDirection = null;

        if (Log.IsEnabled(LogLevel.Debug))
        {
            Log.RejectedTakeoffAbortingAtKtGroundspeedS(ctx.Aircraft.Callsign, ctx.Aircraft.GroundSpeed, _reactionRemainingSeconds);
        }
    }

    public override bool OnTick(PhaseContext ctx)
    {
        // Steer toward the centerline exactly as the takeoff roll does — a reject at speed must
        // not wander off the pavement laterally.
        double signedXte = GeoMath.SignedCrossTrackDistanceNm(ctx.Aircraft.Position, new LatLon(_thresholdLat, _thresholdLon), _runwayHeading);
        double correction = Math.Clamp(signedXte * CenterlineGainDegPerNm, -MaxCenterlineCorrectionDeg, MaxCenterlineCorrectionDeg);
        ctx.Targets.TargetTrueHeading = new TrueHeading(_runwayHeading.Degrees - correction);
        ctx.Targets.TargetSpeed = null;

        // The IAS field carries groundspeed on the ground; both the reaction-window
        // acceleration and the braking integrate that frame, like TakeoffPhase's roll.
        if (_reactionRemainingSeconds > 0)
        {
            _reactionRemainingSeconds -= ctx.DeltaSeconds;

            // The spool ramp the interrupted roll was already on, advanced by this sub-tick: the roll
            // clock carried over from TakeoffPhase places the reaction window at the acceleration the
            // aircraft actually has, so RejectedTakeoff.CanStopShort predicts the run the sim flies.
            var profile = GroundRollProfile.For(ctx.AircraftType, ctx.Category);
            double reactionStartSeconds = _rollElapsedSeconds;
            _rollElapsedSeconds += ctx.DeltaSeconds;
            ctx.Aircraft.IndicatedAirspeed += profile.SpeedAt(_rollElapsedSeconds) - profile.SpeedAt(reactionStartSeconds);
            return false;
        }

        // Floored defensively: the category rate is 0 for Helicopter (which never enters this
        // phase), and a mis-mapped rotorcraft type must brake rather than roll forever.
        double decelRate = Math.Max(CategoryPerformance.RejectedTakeoffDecelRate(ctx.Category), 1.0);
        double speed = ctx.Aircraft.IndicatedAirspeed - (decelRate * ctx.DeltaSeconds);

        ReportOverrunOnce(ctx, speed);

        if (speed <= 0)
        {
            ctx.Aircraft.IndicatedAirspeed = 0;
            Log.RejectedTakeoffStoppedOnTheRunway(ctx.Aircraft.Callsign);
            Pilot.PilotResponder.RouteByTunedPosition(
                ctx.Aircraft,
                Pilot.PilotReportRouting.From(ctx),
                Pilot.PilotResponder.BuildStoppedOnRunway(ctx.Aircraft)
            );
            return true;
        }

        ctx.Aircraft.IndicatedAirspeed = speed;
        return false;
    }

    /// <summary>
    /// Surfaces the overrun the moment the still-moving aircraft passes the departure end of the
    /// pavement. The physics is left honest — no teleport-stop at the end; the braking continues
    /// and the aircraft stops where v² says it stops.
    /// </summary>
    private void ReportOverrunOnce(PhaseContext ctx, double speedKts)
    {
        if (OverrunReported || (speedKts <= 0) || (_pavementLengthFt >= double.MaxValue))
        {
            return;
        }

        double alongFt =
            GeoMath.AlongTrackDistanceNm(ctx.Aircraft.Position, new LatLon(_thresholdLat, _thresholdLon), _runwayHeading) * GeoMath.FeetPerNm;
        if (alongFt <= _pavementLengthFt)
        {
            return;
        }

        OverrunReported = true;
        ctx.Aircraft.PendingWarnings.Add(
            $"{ctx.Aircraft.Callsign} overran the departure end during the rejected takeoff ({ctx.Aircraft.GroundSpeed:F0} kt at the end of the pavement)"
        );
        if (Log.IsEnabled(LogLevel.Debug))
        {
            Log.RejectedTakeoffOverranTheDepartureEndAt(ctx.Aircraft.Callsign, ctx.Aircraft.GroundSpeed);
        }
    }

    /// <summary>At rest, the rejected roll is no departure: it leaves no last runway use.</summary>
    public override void OnEnd(PhaseContext ctx, PhaseStatus endStatus) => ctx.Aircraft.LastRunwayUse = null;

    public override CommandAcceptance CanAcceptCommand(CanonicalCommandType cmd)
    {
        return cmd switch
        {
            CanonicalCommandType.Delete => CommandAcceptance.ClearsPhase,
            _ => CommandAcceptance.Rejected("aircraft is rejecting the takeoff — braking to a stop on the runway; only DEL applies"),
        };
    }
}

internal static partial class RejectedTakeoffPhaseLog
{
    [LoggerMessage(Level = LogLevel.Debug, Message = "[RejectedTakeoff] {Callsign}: aborting at {Gs:F0} kt groundspeed, {Reaction:F1}s reaction")]
    internal static partial void RejectedTakeoffAbortingAtKtGroundspeedS(this ILogger logger, string callsign, double gs, double reaction);

    [LoggerMessage(Level = LogLevel.Debug, Message = "[RejectedTakeoff] {Callsign}: stopped on the runway")]
    internal static partial void RejectedTakeoffStoppedOnTheRunway(this ILogger logger, string callsign);

    [LoggerMessage(Level = LogLevel.Debug, Message = "[RejectedTakeoff] {Callsign}: overran the departure end at {Gs:F0} kt")]
    internal static partial void RejectedTakeoffOverranTheDepartureEndAt(this ILogger logger, string callsign, double gs);
}
