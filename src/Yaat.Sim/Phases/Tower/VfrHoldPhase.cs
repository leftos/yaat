using Microsoft.Extensions.Logging;
using Yaat.Sim.Commands;
using Yaat.Sim.Simulation.Snapshots;

namespace Yaat.Sim.Phases.Tower;

/// <summary>
/// VFR hold: orbit via continuous 360° turns at current position (HPP) or at a fix (HFIX).
/// Helicopters hover (zero speed, no turn). Standard turn rate per category.
/// Never self-completes — waits for RPO to issue a new command.
/// </summary>
public sealed class VfrHoldPhase : Phase
{
    private static readonly ILogger Log = SimLog.CreateLogger("VfrHoldPhase");

    private const double ArrivalNm = 0.5;

    private bool _atFix;
    private double _cumulativeTurn;
    private TrueHeading _lastHeading;
    private readonly ManeuverSpeedController _speed = new();

    /// <summary>Fix name (for display). Null = hold present position.</summary>
    public string? FixName { get; init; }

    /// <summary>Fix latitude. Required when FixName is set.</summary>
    public double? FixLat { get; init; }

    /// <summary>Fix longitude. Required when FixName is set.</summary>
    public double? FixLon { get; init; }

    /// <summary>Turn direction for winged aircraft. Null = helicopter hover.</summary>
    public TurnDirection? OrbitDirection { get; init; }

    public override string Name
    {
        get
        {
            if (FixName is not null)
            {
                return _atFix ? "HoldingAtFix" : "ProceedToFix";
            }

            return OrbitDirection switch
            {
                TurnDirection.Left => "HPP-L",
                TurnDirection.Right => "HPP-R",
                _ => "HPP",
            };
        }
    }

    public override bool ManagesSpeed => true;

    public override PhaseDto ToSnapshot() =>
        new VfrHoldPhaseDto
        {
            Status = (int)Status,
            ElapsedSeconds = ElapsedSeconds,
            Requirements = Requirements.Count > 0 ? [.. Requirements.Select(r => r.ToSnapshot())] : null,
            FixName = FixName,
            FixLat = FixLat,
            FixLon = FixLon,
            OrbitDirection = OrbitDirection.HasValue ? (int)OrbitDirection.Value : null,
            AtFix = _atFix,
            CumulativeTurn = _cumulativeTurn,
            LastHeadingDeg = _lastHeading.Degrees,
            PriorTargetSpeed = _speed.PriorTargetSpeed,
            PriorHasExplicitSpeed = _speed.PriorHasExplicitSpeed,
            SpeedReduced = _speed.SpeedReduced,
            SpeedTakenOver = _speed.SpeedTakenOver,
            PriorAssignedSpeed = _speed.PriorAssignedSpeed,
        };

    public static VfrHoldPhase FromSnapshot(VfrHoldPhaseDto dto)
    {
        TurnDirection? orbitDirection = dto.OrbitDirection.HasValue ? (TurnDirection)dto.OrbitDirection.Value : null;
        var phase = new VfrHoldPhase
        {
            FixName = dto.FixName,
            FixLat = dto.FixLat,
            FixLon = dto.FixLon,
            OrbitDirection = orbitDirection,
            Status = (PhaseStatus)dto.Status,
            ElapsedSeconds = dto.ElapsedSeconds,
        };
        phase.RestoreRequirements(dto.Requirements);
        phase._atFix = dto.AtFix;
        phase._cumulativeTurn = dto.CumulativeTurn;
        phase._lastHeading = TrueHeading.FromSnapshot(dto.LastHeadingDeg);
        phase._speed.PriorTargetSpeed = dto.PriorTargetSpeed;
        phase._speed.PriorHasExplicitSpeed = dto.PriorHasExplicitSpeed;
        phase._speed.SpeedReduced = dto.SpeedReduced;
        phase._speed.SpeedTakenOver = dto.SpeedTakenOver;
        phase._speed.PriorAssignedSpeed = dto.PriorAssignedSpeed;
        return phase;
    }

    public override void OnStart(PhaseContext ctx)
    {
        _lastHeading = ctx.Aircraft.TrueHeading;
        _speed.Capture(ctx);

        // Either branch — navigate to the fix, or hold here — takes the aircraft off its vector:
        // a holding clearance ends the vector (7110.65 §4-6-1 / §5-6-2).
        ctx.Targets.AssignedMagneticHeading = null;

        if (FixName is not null)
        {
            // Navigate to the fix first
            ctx.Targets.NavigationRoute.Clear();
            ctx.Targets.NavigationRoute.Add(new NavigationTarget { Name = FixName, Position = new LatLon(FixLat!.Value, FixLon!.Value) });

            LogStartedAtFix(ctx.Aircraft.Callsign, FixName, OrbitDirection);
        }
        else
        {
            // Hold present position — start orbiting immediately
            ctx.Targets.NavigationRoute.Clear();

            if (OrbitDirection is null)
            {
                ctx.Targets.TargetSpeed = 0;
                ctx.Targets.TargetTrueHeading = ctx.Aircraft.TrueHeading;
                ctx.Targets.PreferredTurnDirection = null;
            }
            else
            {
                _speed.Reduce(ctx);
                SetOrbitTarget(ctx);
            }

            LogStartedInPlace(ctx.Aircraft.Callsign, OrbitDirection, ctx.Aircraft.Altitude);
        }
    }

    /// <summary>Logs at Debug that the hold started toward its fix, with the orbit direction or hover.</summary>
    private static void LogStartedAtFix(string callsign, string fix, TurnDirection? orbit)
    {
        if (Log.IsEnabled(LogLevel.Debug))
        {
            Log.VfrHoldStartedFixOrbit(callsign, fix, orbit?.ToString() ?? "hover");
        }
    }

    /// <summary>Logs at Debug that the hold started at present position, with the orbit direction or hover and the altitude.</summary>
    private static void LogStartedInPlace(string callsign, TurnDirection? orbit, double altitude)
    {
        if (Log.IsEnabled(LogLevel.Debug))
        {
            Log.VfrHoldStartedOrbitAltFt(callsign, orbit?.ToString() ?? "hover", altitude);
        }
    }

    public override bool OnTick(PhaseContext ctx)
    {
        // Navigate-to-fix phase: wait until arrival
        if (FixName is not null && !_atFix)
        {
            double dist = GeoMath.DistanceNm(ctx.Aircraft.Position, new LatLon(FixLat!.Value, FixLon!.Value));

            if (dist < ArrivalNm)
            {
                _atFix = true;
                ctx.Targets.NavigationRoute.Clear();
                Log.VfrHoldArrivedAtHolding(ctx.Aircraft.Callsign, FixName);

                if (OrbitDirection is null)
                {
                    ctx.Targets.TargetSpeed = 0;
                    ctx.Targets.TargetTrueHeading = ctx.Aircraft.TrueHeading;
                    ctx.Targets.PreferredTurnDirection = null;
                }
                else
                {
                    _speed.Reduce(ctx);
                    SetOrbitTarget(ctx);
                }
            }

            return false;
        }

        if (OrbitDirection is null)
        {
            return false;
        }

        // Keep the target 180° ahead every tick
        SetOrbitTarget(ctx);

        // Track cumulative turn for orbit counting
        TrueHeading current = ctx.Aircraft.TrueHeading;
        double delta = _lastHeading.SignedAngleTo(current);
        _cumulativeTurn += Math.Abs(delta);
        _lastHeading = current;

        if (_cumulativeTurn >= 350)
        {
            _cumulativeTurn -= 360;
        }

        return false;
    }

    private void SetOrbitTarget(PhaseContext ctx)
    {
        double offset = OrbitDirection == TurnDirection.Left ? -180 : 180;
        ctx.Targets.TargetTrueHeading = ctx.Aircraft.TrueHeading + offset;
        ctx.Targets.PreferredTurnDirection = OrbitDirection;
    }

    public override CommandAcceptance CanAcceptCommand(CanonicalCommandType cmd)
    {
        // The VFR hold manages only the lateral hold. Altitude and speed
        // adjustments are additive — they retarget without breaking the hold.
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

    public override void OnEnd(PhaseContext ctx, PhaseStatus endStatus) => _speed.Resume(ctx);

    protected override List<ClearanceRequirement> CreateRequirements() => [];
}

internal static partial class VfrHoldPhaseLog
{
    [LoggerMessage(Level = LogLevel.Debug, Message = "[VfrHold] {Callsign}: started, fix={Fix}, orbit={Dir}")]
    internal static partial void VfrHoldStartedFixOrbit(this ILogger logger, string callsign, string fix, string dir);

    [LoggerMessage(Level = LogLevel.Debug, Message = "[VfrHold] {Callsign}: started, orbit={Dir}, alt={Alt:F0}ft")]
    internal static partial void VfrHoldStartedOrbitAltFt(this ILogger logger, string callsign, string dir, double alt);

    [LoggerMessage(Level = LogLevel.Debug, Message = "[VfrHold] {Callsign}: arrived at {Fix}, holding")]
    internal static partial void VfrHoldArrivedAtHolding(this ILogger logger, string callsign, string fix);
}
