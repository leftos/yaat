using Microsoft.Extensions.Logging;
using Yaat.Sim.Commands;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Phases.Approach;
using Yaat.Sim.Simulation.Snapshots;

namespace Yaat.Sim.Phases.Tower;

/// <summary>
/// S-turn phase: aircraft performs alternating left/right turns on final for spacing.
/// Each S-turn is a ~30° deviation from the final approach heading, alternating sides.
/// Used by controllers to absorb extra distance on final approach (7110.65 §3-8-1).
/// </summary>
public sealed class STurnPhase : Phase
{
    private static readonly ILogger Log = SimLog.CreateLogger("STurnPhase");

    private const double TurnDeviationDeg = 30.0;
    private const double HeadingToleranceDeg = 5.0;

    private TrueHeading _finalHeading;
    private int _turnsCompleted;
    private bool _turningToFinal;
    private readonly ManeuverSpeedController _speed = new();

    public required TurnDirection InitialDirection { get; init; }
    public int Count { get; init; } = 2;

    /// <summary>
    /// True for S-turns given on the approach navigation before the final approach fix: the approach speed (or an ATC speed)
    /// the aircraft is flying stays, with no slowing to holding speed.
    /// </summary>
    public bool KeepApproachSpeed { get; init; }

    public override string Name => "S-Turns";

    public override bool ManagesSpeed => true;

    public override PhaseDto ToSnapshot() =>
        new STurnPhaseDto
        {
            Status = (int)Status,
            ElapsedSeconds = ElapsedSeconds,
            Requirements = Requirements.Count > 0 ? [.. Requirements.Select(r => r.ToSnapshot())] : null,
            InitialDirection = (int)InitialDirection,
            Count = Count,
            FinalHeadingDeg = _finalHeading.Degrees,
            TurnsCompleted = _turnsCompleted,
            TurningToFinal = _turningToFinal,
            PriorTargetSpeed = _speed.PriorTargetSpeed,
            PriorHasExplicitSpeed = _speed.PriorHasExplicitSpeed,
            SpeedReduced = _speed.SpeedReduced,
            SpeedTakenOver = _speed.SpeedTakenOver,
            PriorAssignedSpeed = _speed.PriorAssignedSpeed,
            KeepApproachSpeed = KeepApproachSpeed,
        };

    public static STurnPhase FromSnapshot(STurnPhaseDto dto)
    {
        var phase = new STurnPhase
        {
            InitialDirection = (TurnDirection)dto.InitialDirection,
            Count = dto.Count,
            KeepApproachSpeed = dto.KeepApproachSpeed,
            Status = (PhaseStatus)dto.Status,
            ElapsedSeconds = dto.ElapsedSeconds,
        };
        phase.RestoreRequirements(dto.Requirements);
        phase._finalHeading = TrueHeading.FromSnapshot(dto.FinalHeadingDeg);
        phase._turnsCompleted = dto.TurnsCompleted;
        phase._turningToFinal = dto.TurningToFinal;
        phase._speed.PriorTargetSpeed = dto.PriorTargetSpeed;
        phase._speed.PriorHasExplicitSpeed = dto.PriorHasExplicitSpeed;
        phase._speed.SpeedReduced = dto.SpeedReduced;
        phase._speed.SpeedTakenOver = dto.SpeedTakenOver;
        phase._speed.PriorAssignedSpeed = dto.PriorAssignedSpeed;
        return phase;
    }

    public override void OnStart(PhaseContext ctx)
    {
        _finalHeading = ctx.Aircraft.TrueHeading;
        _turnsCompleted = 0;
        _turningToFinal = false;

        // Start the first turn
        SetNextTurnTarget(ctx);

        _speed.Capture(ctx);

        // 7110.65 §5-7-1.b.4: do not assign a speed adjustment inside the FAF / 5 nm final.
        // S-turns are a lateral spacing tool; only slow to holding speed when issued outside that
        // boundary (downwind/base or early vectors), never on an established short final. On the approach navigation before
        // the FAF the approach speed stays.
        if (!KeepApproachSpeed && !IsInsideFinalApproach(ctx))
        {
            _speed.Reduce(ctx);
        }

        if (Log.IsEnabled(LogLevel.Debug))
        {
            Log.STurnStartedSTurnsInitial(ctx.Aircraft.Callsign, Count, InitialDirection == TurnDirection.Left ? "left" : "right");
        }
    }

    public override void OnEnd(PhaseContext ctx, PhaseStatus endStatus) => _speed.Resume(ctx);

    public override bool OnTick(PhaseContext ctx)
    {
        if (ctx.Targets.TargetTrueHeading is not { } targetHdgStruct)
        {
            return true;
        }

        double hdgDiff = ctx.Aircraft.TrueHeading.AbsAngleTo(targetHdgStruct);

        if (hdgDiff > HeadingToleranceDeg)
        {
            return false;
        }

        if (_turningToFinal)
        {
            _turnsCompleted++;
            _turningToFinal = false;

            if (_turnsCompleted >= Count)
            {
                // Restore final heading
                ctx.Targets.TargetTrueHeading = _finalHeading;
                ctx.Targets.PreferredTurnDirection = null;
                if (!ctx.Targets.HasExplicitTurnRate)
                {
                    ctx.Targets.TurnRateOverride = null;
                }
                Log.STurnCompleteAfterSTurns(ctx.Aircraft.Callsign, _turnsCompleted);
                return true;
            }

            // Start next S-turn
            SetNextTurnTarget(ctx);
        }
        else
        {
            // Reached the deviation target, now turn back through final to the other side
            _turningToFinal = true;
            ctx.Targets.TargetTrueHeading = _finalHeading;
            // Turn direction to return to final: opposite of current deviation
            TurnDirection currentDir = GetCurrentTurnDirection();
            ctx.Targets.PreferredTurnDirection = currentDir == TurnDirection.Left ? TurnDirection.Right : TurnDirection.Left;
        }

        return false;
    }

    private void SetNextTurnTarget(PhaseContext ctx)
    {
        TurnDirection dir = GetCurrentTurnDirection();
        double offset = dir == TurnDirection.Left ? -TurnDeviationDeg : TurnDeviationDeg;
        ctx.Targets.TargetTrueHeading = new TrueHeading(_finalHeading.Degrees + offset);
        ctx.Targets.PreferredTurnDirection = dir;
        if (!ctx.Targets.HasExplicitTurnRate)
        {
            ctx.Targets.TurnRateOverride = CategoryPerformance.PatternTurnRate(ctx.Category);
        }
    }

    /// <summary>
    /// Whether the aircraft is inside the §5-7-1.b.4 speed window of its runway (<see cref="FinalApproachFix.SpeedAdjustLimitNm"/>,
    /// the published FAF or five miles, whichever is closer), measured to the landing threshold; S-turns slow only outside it.
    /// </summary>
    private static bool IsInsideFinalApproach(PhaseContext ctx)
    {
        if (ctx.Aircraft.Phases?.AssignedRunway is { } rwy)
        {
            AirportGroundLayout? layout = ctx.GroundLayout;
            double dist = GeoMath.DistanceNm(ctx.Aircraft.Position, LandingThreshold.Resolve(rwy, layout));
            return dist <= FinalApproachFix.SpeedAdjustLimitNm(rwy, layout);
        }

        return false;
    }

    private TurnDirection GetCurrentTurnDirection()
    {
        // Alternate: even turns go initial direction, odd turns go opposite
        bool isEven = _turnsCompleted % 2 == 0;
        return isEven ? InitialDirection : (InitialDirection == TurnDirection.Left ? TurnDirection.Right : TurnDirection.Left);
    }

    public override CommandAcceptance CanAcceptCommand(CanonicalCommandType cmd)
    {
        // S-turns manage only heading (lateral dimension). Altitude and speed
        // adjustments are additive — let them pass through to normal dispatch
        // without cancelling the spacing maneuver.
        if (IsAdditiveAirborneAdjustment(cmd))
        {
            return CommandAcceptance.Allowed;
        }

        return CommandAcceptance.ClearsPhase;
    }

    public override void OnCommandAccepted(CanonicalCommandType cmd, PhaseContext ctx)
    {
        if (IsSpeedFamilyCommand(cmd))
        {
            _speed.CancelAutoResume();
        }
    }

    protected override List<ClearanceRequirement> CreateRequirements() => [];
}

internal static partial class STurnPhaseLog
{
    [LoggerMessage(Level = LogLevel.Debug, Message = "[STurn] {Callsign}: started, {Count} S-turns, initial {Dir}")]
    internal static partial void STurnStartedSTurnsInitial(this ILogger logger, string callsign, int count, string dir);

    [LoggerMessage(Level = LogLevel.Debug, Message = "[STurn] {Callsign}: complete after {Count} S-turns")]
    internal static partial void STurnCompleteAfterSTurns(this ILogger logger, string callsign, int count);
}
