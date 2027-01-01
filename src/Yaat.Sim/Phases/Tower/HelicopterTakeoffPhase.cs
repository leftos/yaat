using Microsoft.Extensions.Logging;
using Yaat.Sim.Commands;
using Yaat.Sim.Simulation.Snapshots;

namespace Yaat.Sim.Phases.Tower;

/// <summary>
/// Helicopter vertical liftoff: climb straight up from the ground to the completion
/// altitude (default 400 ft AGL, or the hover altitude for a present-position hold) at
/// initial climb rate, with zero forward speed and no ground roll — the aircraft does not
/// drift laterally off the spot. Any departure turn and forward acceleration belong to the
/// next phase (InitialClimbPhase for a departure, VfrHoldPhase for a present-position hover).
/// </summary>
public sealed class HelicopterTakeoffPhase : Phase
{
    private static readonly ILogger Log = SimLog.CreateLogger("HelicopterTakeoffPhase");

    private const double DefaultCompletionAgl = 400.0;

    private double _fieldElevation;
    private TrueHeading _runwayHeading;
    private DepartureInstruction? _departure;
    private double _completionAgl = DefaultCompletionAgl;

    public override string Name => "Takeoff-H";

    /// <summary>
    /// The phase owns speed for the full vertical liftoff: it holds zero forward speed so the
    /// auto-speed schedule in <see cref="FlightPhysics"/> cannot accelerate the helicopter
    /// forward (and drift it off the spot) while it climbs to <see cref="CompletionAgl"/>.
    /// </summary>
    public override bool ManagesSpeed => true;

    /// <summary>
    /// AGL (ft) at which the vertical liftoff completes. Set to the hover altitude for a
    /// present-position hold; defaults to 400 ft for a normal departure liftoff.
    /// </summary>
    public double CompletionAgl
    {
        get => _completionAgl;
        set => _completionAgl = value;
    }

    public override PhaseDto ToSnapshot() =>
        new HelicopterTakeoffPhaseDto
        {
            Status = (int)Status,
            ElapsedSeconds = ElapsedSeconds,
            Requirements = Requirements.Count > 0 ? [.. Requirements.Select(r => r.ToSnapshot())] : null,
            FieldElevation = _fieldElevation,
            RunwayHeadingDeg = _runwayHeading.Degrees,
            Departure = (Status == PhaseStatus.Pending ? Departure : _departure)?.ToSnapshot(),
            CompletionAgl = _completionAgl,
        };

    public static HelicopterTakeoffPhase FromSnapshot(HelicopterTakeoffPhaseDto dto)
    {
        DepartureInstruction? departure = dto.Departure is not null ? DepartureInstruction.FromSnapshot(dto.Departure) : null;
        var phase = new HelicopterTakeoffPhase { Status = (PhaseStatus)dto.Status, ElapsedSeconds = dto.ElapsedSeconds };
        phase.RestoreRequirements(dto.Requirements);
        phase._fieldElevation = dto.FieldElevation;
        phase._runwayHeading = TrueHeading.FromSnapshot(dto.RunwayHeadingDeg);
        phase._departure = departure;
        phase.Departure = departure;
        phase._completionAgl = dto.CompletionAgl ?? DefaultCompletionAgl;
        return phase;
    }

    /// <summary>Departure instruction from CTO command.</summary>
    public DepartureInstruction? Departure { get; private set; }

    public void SetAssignedDeparture(DepartureInstruction? departure) => Departure = departure;

    public override void OnStart(PhaseContext ctx)
    {
        // The liftoff is the departure the intersection line-up was for; a later takeoff clearance names no intersection.
        ctx.Aircraft.Phases?.LineUpIntersectionTaxiway = null;

        _fieldElevation = ctx.FieldElevation;
        _runwayHeading = ctx.Runway?.TrueHeading ?? ctx.Aircraft.TrueHeading;
        _departure = Departure;

        // Immediate liftoff — no ground roll. A MON is a ground hand-off: airborne, the pilot calls as usual again.
        ctx.Aircraft.IsOnGround = false;
        ctx.Aircraft.EndGroundMonitoring();
        ctx.Aircraft.Ground.EndFollowWay();
        // A liftoff off a runway is a runway operation (7110.65 3-8-2); one off a helipad, a spot or a ramp is not.
        if (ctx.Runway is not null)
        {
            ctx.Aircraft.RunwayOperationCount++;
            RunwayInfo departureRunway = ctx.Aircraft.Phases?.DepartureRunway ?? ctx.Runway;
            double now = ctx.ScenarioElapsedSeconds;
            double? liftoffFt = GroundFrame.AlongPavementFt(ctx.Aircraft, departureRunway);
            GroundFrame.RecordRunwayUse(ctx.Aircraft, departureRunway, now, now, liftoffFt);
            ctx.Aircraft.LastRunwayUse = ctx.Aircraft.LastRunwayUse! with { AirborneAlongFt = liftoffFt };
        }

        double climbRate = AircraftPerformance.InitialClimbRate(ctx.AircraftType, ctx.Category);

        // Pure vertical climb: zero forward speed and hold present heading so the helicopter
        // rises straight up without drifting off the spot. The departure turn / forward
        // acceleration is applied by the following phase once this completes.
        ctx.Targets.TargetAltitude = _fieldElevation + _completionAgl;
        ctx.Targets.DesiredVerticalRate = climbRate;
        ctx.Targets.TargetSpeed = 0;
        ctx.Targets.TargetTrueHeading = _runwayHeading;
        ctx.Targets.PreferredTurnDirection = null;

        // The lineup is complete — any brisk "immediate"/"without delay" lineup is done.
        ctx.Aircraft.Ground.IsExpeditingLineup = false;

        Log.TakeoffHVerticalLiftoffTargetAltFt(ctx.Aircraft.Callsign, _completionAgl);
    }

    public override bool OnTick(PhaseContext ctx)
    {
        // Re-assert zero forward speed every tick. OnStart's one-time TargetSpeed=0 snaps to
        // null on the first sub-tick (IAS already 0), so without this a helicopter that was
        // air-taxiing into the liftoff would keep its forward speed instead of being driven to
        // a stationary vertical climb.
        ctx.Targets.TargetSpeed = 0;

        double agl = ctx.Aircraft.Altitude - _fieldElevation;
        bool complete = agl >= _completionAgl;
        if (complete)
        {
            Log.TakeoffHCompleteAtFtAGL(ctx.Aircraft.Callsign, agl);
        }

        return complete;
    }

    public override CommandAcceptance CanAcceptCommand(CanonicalCommandType cmd)
    {
        // Once airborne (immediately), most commands clear the phase
        return cmd switch
        {
            CanonicalCommandType.GoAround => CommandAcceptance.Rejected("helicopter is taking off; GA is not applicable for helicopter departure"),
            CanonicalCommandType.Delete => CommandAcceptance.ClearsPhase,
            _ => CommandAcceptance.ClearsPhase,
        };
    }
}

internal static partial class HelicopterTakeoffPhaseLog
{
    [LoggerMessage(Level = LogLevel.Debug, Message = "[Takeoff-H] {Callsign}: vertical liftoff, targetAlt={Alt:F0}ft AGL")]
    internal static partial void TakeoffHVerticalLiftoffTargetAltFt(this ILogger logger, string callsign, double alt);

    [LoggerMessage(Level = LogLevel.Debug, Message = "[Takeoff-H] {Callsign}: complete at {Agl:F0}ft AGL")]
    internal static partial void TakeoffHCompleteAtFtAGL(this ILogger logger, string callsign, double agl);
}
