using Microsoft.Extensions.Logging;
using Yaat.Sim.Commands;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Phases.Pattern;
using Yaat.Sim.Simulation.Snapshots;

namespace Yaat.Sim.Phases.Tower;

/// <summary>
/// Low approach (AIM 4-3-12.a): the aircraft flies the glidepath but does not land. It levels off at a
/// category height before the threshold (<see cref="CategoryPerformance.LowApproachLevelOffAgl"/>;
/// <see cref="FinalApproachPhase"/> clamps its glidepath at <see cref="FloorMslFt"/> while this phase is
/// pending), crosses the threshold level and holds level for <see cref="LevelHoldSeconds"/> past it, then
/// climbs straight ahead on runway heading at the initial climb rate and speed, completing at 1500 ft AGL
/// (self-clear).
/// </summary>
public sealed class LowApproachPhase : Phase
{
    private static readonly ILogger Log = SimLog.CreateLogger("LowApproachPhase");

    private const double SelfClearAgl = 1500.0;

    /// <summary>Seconds the low approach holds level past the threshold before it climbs.</summary>
    public const double LevelHoldSeconds = 10.0;

    /// <summary>Vertical rate (fpm) at which an aircraft above the floor settles down to it.</summary>
    private const double SettleToFloorFpm = -500.0;

    private double _fieldElevation;
    private TrueHeading _runwayHeading;
    private bool _climbingOut;

    /// <summary>
    /// The aircraft has crossed the landing threshold on this low approach, its runway operation (7110.65 3-8-2), counted once
    /// in <see cref="AircraftState.RunwayOperationCount"/>.
    /// </summary>
    private bool _thresholdCrossed;

    /// <summary>The largest angle between track and runway heading at which a low approach still flies along its runway, in degrees.</summary>
    private const double AlongRunwayMaxDeg = 30.0;

    /// <summary>Scenario seconds of the latest tick; null before the first. A command ends the phase with a context that has no clock.</summary>
    private double? _tickedAtSeconds;

    /// <summary>
    /// The runway this low approach is flown over, taken from the context at <see cref="OnStart"/> and kept, so a runway change
    /// to a diverging runway (<see cref="EnableRetargetToDifferentRunway"/>) never moves the threshold it counts at.
    /// </summary>
    private RunwayInfo? _runway;

    // Retarget-to-diverging-runway state (#292). When _retargetToDifferentRunway is set, the low
    // approach is the lead-in to a landing on a different runway B; instead of the straight climb-out
    // to 1500 ft AGL it completes so the appended PatternEntryPhase(B) can turn onto B's final. The
    // turn must begin while the aircraft can still reach B's final on the approach side, so the phase
    // completes when the aircraft's projection onto B's final reaches the gate distance (last feasible
    // turn point) or the end of the level hold — whichever comes first.
    private bool _retargetToDifferentRunway;
    private double _retargetGateLat;
    private double _retargetGateLon;
    private TrueHeading _retargetRunwayHeadingB;
    private double _retargetGateNm;

    public override string Name => "LowApproach";

    /// <summary>The runway this low approach is flown over, whatever runway the aircraft has been cleared to since; null before it starts.</summary>
    public RunwayInfo? OverRunway => _runway;

    /// <summary>
    /// Marks this low approach as the lead-in to a landing on a DIFFERENT, diverging runway
    /// (7110.65 §3-10-5 "change to runway", issue #292). Instead of the straight climb-out to
    /// 1500 ft AGL, the phase completes at the last point from which runway B's final is still
    /// reachable (its gate, <paramref name="gateNm"/> out on B's final) or at the end of the level hold,
    /// so the appended <see cref="PatternEntryPhase"/> for runway B can turn onto its final and land.
    /// Set by <see cref="Commands.PatternCommandHandler.TryClearedToLand"/>.
    /// </summary>
    public void EnableRetargetToDifferentRunway(double gateLat, double gateLon, TrueHeading runwayHeadingB, double gateNm)
    {
        _retargetToDifferentRunway = true;
        _retargetGateLat = gateLat;
        _retargetGateLon = gateLon;
        _retargetRunwayHeadingB = runwayHeadingB;
        _retargetGateNm = gateNm;
    }

    /// <summary>
    /// True when this low approach is the lead-in to a landing on a different, diverging runway (7110.65 §3-10-5 "change to
    /// runway"), rather than a straight climb-out.
    /// </summary>
    public bool RetargetsToDifferentRunway => _retargetToDifferentRunway;

    /// <summary>
    /// The altitude (feet MSL) a low approach levels off at before the threshold and holds across it. Static, because
    /// <see cref="FinalApproachPhase"/> reads it while this phase is still pending.
    /// </summary>
    public static double FloorMslFt(double runwayElevationFt, AircraftCategory category) =>
        runwayElevationFt + CategoryPerformance.LowApproachLevelOffAgl(category);

    /// <summary>
    /// The altitude (feet MSL) a restricted low approach (<c>LA 6</c>, 7110.65 3-10-10) is flown at or above, or null for
    /// an unrestricted one. "At or above" is a clearance limit: an aircraft below it climbs to it, where the category floor
    /// alone never climbs an aircraft up to it.
    /// </summary>
    public int? AtOrAboveFt { get; init; }

    /// <summary>
    /// This low approach's floor (feet MSL): the category floor (<see cref="FloorMslFt"/>), raised to
    /// <see cref="AtOrAboveFt"/> when restricted. The one floor <see cref="FinalApproachPhase"/>, this phase and the landing
    /// gate (<see cref="Commands.PatternCommandHandler.IsTooHighToLandFromLowApproach"/>) read.
    /// </summary>
    public double FloorMsl(double runwayElevationFt, AircraftCategory category) =>
        Math.Max(FloorMslFt(runwayElevationFt, category), AtOrAboveFt ?? double.MinValue);

    /// <summary>
    /// The altitude (feet MSL) to fly while this low approach holds the aircraft level, the one rule
    /// <see cref="FinalApproachPhase"/>'s glidepath clamp and this phase's level hold share. A
    /// <paramref name="pathAltitudeFt"/> (the glidepath height on final; null in the level hold) at or above the floor
    /// (<see cref="FloorMsl"/>) is followed; below it the aircraft levels at the floor, and one already below the category
    /// floor holds its own <paramref name="aircraftAltitudeFt"/> and never climbs back up to it. A restriction
    /// (<see cref="AtOrAboveFt"/>) is a clearance limit, so the result is never below it: an aircraft under it climbs to it.
    /// </summary>
    public double HoldAltitudeMsl(double runwayElevationFt, AircraftCategory category, double? pathAltitudeFt, double aircraftAltitudeFt)
    {
        double floor = FloorMsl(runwayElevationFt, category);
        double level = ((pathAltitudeFt is { } path) && (path >= floor)) ? path : Math.Min(floor, aircraftAltitudeFt);
        return Math.Max(level, AtOrAboveFt ?? double.MinValue);
    }

    public override PhaseDto ToSnapshot() =>
        new LowApproachPhaseDto
        {
            Status = (int)Status,
            ElapsedSeconds = ElapsedSeconds,
            Requirements = Requirements.Count > 0 ? [.. Requirements.Select(r => r.ToSnapshot())] : null,
            FieldElevation = _fieldElevation,
            RunwayHeadingDeg = _runwayHeading.Degrees,
            ClimbingOut = _climbingOut,
            ThresholdCrossed = _thresholdCrossed,
            TickedAtSeconds = _tickedAtSeconds,
            Runway = _runway?.ToSnapshot(),
            AtOrAboveFt = AtOrAboveFt,
            RetargetToDifferentRunway = _retargetToDifferentRunway,
            RetargetGateLat = _retargetGateLat,
            RetargetGateLon = _retargetGateLon,
            RetargetRunwayHeadingBDeg = _retargetRunwayHeadingB.Degrees,
            RetargetGateNm = _retargetGateNm,
        };

    public static LowApproachPhase FromSnapshot(LowApproachPhaseDto dto)
    {
        var phase = new LowApproachPhase
        {
            Status = (PhaseStatus)dto.Status,
            ElapsedSeconds = dto.ElapsedSeconds,
            AtOrAboveFt = dto.AtOrAboveFt,
        };
        phase.RestoreRequirements(dto.Requirements);
        phase._fieldElevation = dto.FieldElevation;
        phase._runwayHeading = TrueHeading.FromSnapshot(dto.RunwayHeadingDeg);
        phase._climbingOut = dto.ClimbingOut;
        phase._thresholdCrossed = dto.ThresholdCrossed;
        phase._tickedAtSeconds = dto.TickedAtSeconds;
        phase._runway = dto.Runway is null ? null : RunwayInfo.FromSnapshot(dto.Runway);
        phase._retargetToDifferentRunway = dto.RetargetToDifferentRunway;
        phase._retargetGateLat = dto.RetargetGateLat;
        phase._retargetGateLon = dto.RetargetGateLon;
        phase._retargetRunwayHeadingB = TrueHeading.FromSnapshot(dto.RetargetRunwayHeadingBDeg);
        phase._retargetGateNm = dto.RetargetGateNm;
        return phase;
    }

    public override void OnStart(PhaseContext ctx)
    {
        _fieldElevation = ctx.FieldElevation;
        _runway = ctx.Runway;
        _runwayHeading = ctx.Runway?.TrueHeading ?? ctx.Aircraft.TrueHeading;

        // Fly runway heading; OnTick holds the level-off floor.
        ctx.Targets.TargetTrueHeading = _runwayHeading;
        ctx.Targets.PreferredTurnDirection = null;
        ctx.Targets.NavigationRoute.Clear();

        double approachSpeed = AircraftPerformance.ApproachSpeed(ctx.AircraftType, ctx.Category);
        ctx.Targets.TargetSpeed = approachSpeed;

        // Drop any approach speed floor/ceiling (including the 5nm-final gate ceiling) so
        // the climb-out at the end of the low pass is not capped at the approach speed.
        FlightCommandHandler.EndBoundWithTheAssignment(ctx.Targets, ctx.Targets.SpeedFloor);
        FlightCommandHandler.EndBoundWithTheAssignment(ctx.Targets, ctx.Targets.SpeedCeiling);
        ctx.Targets.SpeedFloor = null;
        ctx.Targets.SpeedCeiling = null;

        if (Log.IsEnabled(LogLevel.Debug))
        {
            Log.LowApproachStartedLevelOffAglFtRwyHdg(
                ctx.Aircraft.Callsign,
                CategoryPerformance.LowApproachLevelOffAgl(ctx.Category),
                _runwayHeading.Degrees
            );
        }
    }

    public override bool OnTick(PhaseContext ctx)
    {
        _tickedAtSeconds = ctx.ScenarioElapsedSeconds;
        CountThresholdCrossing(ctx);
        double agl = ctx.Aircraft.Altitude - _fieldElevation;

        if (!_climbingOut)
        {
            // Level at the floor: a high aircraft settles down to it without diving; one at or below it
            // holds its own altitude and never climbs up to the category floor during the hold. A restriction
            // (AtOrAboveFt) is a clearance limit, so an aircraft below it climbs to it at its normal rate. The controller's
            // "at or above" altitude (PatternAltitudeFloor) raises both the same way.
            double floor = PatternAltitudeFloor.Clamp(ctx.Aircraft.Phases, FloorMsl(_fieldElevation, ctx.Category));
            if (ctx.Aircraft.Altitude > floor + FlightPhysics.AltitudeSnapFt)
            {
                ctx.Targets.TargetAltitude = floor;
                ctx.Targets.DesiredVerticalRate = SettleToFloorFpm;
            }
            else
            {
                ctx.Targets.TargetAltitude = PatternAltitudeFloor.Clamp(
                    ctx.Aircraft.Phases,
                    HoldAltitudeMsl(_fieldElevation, ctx.Category, pathAltitudeFt: null, ctx.Aircraft.Altitude)
                );
                ctx.Targets.DesiredVerticalRate = null;
            }

            // Retarget to a diverging runway (#292): fly the low pass level at the floor, but hand off
            // to the runway-change turn once the aircraft reaches the last point from which runway B's
            // final is still reachable on the approach side (its gate). Turning any later would put B's
            // final behind the aircraft. The end of the level hold is the backstop for well-separated
            // pairs where the gate lies further on: the pass ends where a plain low approach would climb.
            if (_retargetToDifferentRunway)
            {
                // The aircraft is landing on B, not going around — configure and slow to final approach
                // speed well ahead of the turn, which also tightens the turn radius for the short-final
                // intercept onto B. No speed ceiling: the appended PatternEntryPhase for B is a Final
                // entry and commands approach speed itself, and a ceiling set here outlives the phase.
                ctx.Targets.TargetSpeed = AircraftPerformance.ApproachSpeed(ctx.AircraftType, ctx.Category);

                double alongPastGate = GeoMath.AlongTrackDistanceNm(
                    ctx.Aircraft.Position,
                    new LatLon(_retargetGateLat, _retargetGateLon),
                    _retargetRunwayHeadingB.ToReciprocal()
                );
                if ((alongPastGate <= 0) || (ElapsedSeconds >= LevelHoldSeconds))
                {
                    Log.LowApproachHandingOffToRunwayChange(ctx.Aircraft.Callsign, agl, alongPastGate);
                    return true;
                }

                return false;
            }

            if (ElapsedSeconds >= LevelHoldSeconds)
            {
                _climbingOut = true;
                Log.LowApproachClimbingOutAtFtAGL(ctx.Aircraft.Callsign, agl);

                double climbRate = AircraftPerformance.InitialClimbRate(ctx.AircraftType, ctx.Category);
                double climbSpeed = AircraftPerformance.InitialClimbSpeed(ctx.AircraftType, ctx.Category);
                double targetAlt = _fieldElevation + SelfClearAgl;

                ctx.Targets.TargetAltitude = targetAlt;
                ctx.Targets.DesiredVerticalRate = climbRate;
                ctx.Targets.TargetSpeed = climbSpeed;
                ctx.Targets.TargetTrueHeading = _runwayHeading;
            }

            return false;
        }

        // Retarget issued after the aircraft already began its straight climb-out (a late
        // CLAND <divergingRunway>): the low pass is done, so complete now and let the appended
        // PatternEntryPhase(B) take over the turn to the new runway.
        if (_retargetToDifferentRunway)
        {
            Log.LowApproachRetargetAfterClimbOutBegan(ctx.Aircraft.Callsign);
            return true;
        }

        // The next circuit is built when this phase completes, so the cap is the circuit just flown.
        PatternCompression.HoldClimbCap(ctx, PatternCompression.FlownCircuit(ctx.Aircraft.Phases));
        // A standing ceiling below the self-clear altitude (a pilot's Class B cap under a low shelf) ends the climb-out there.
        bool complete = (agl >= SelfClearAgl) || GoAroundPhase.IsLevelAtCeilingBelowTarget(ctx, _fieldElevation + SelfClearAgl);
        if (complete && Log.IsEnabled(LogLevel.Debug))
        {
            Log.LowApproachCompleteAtFtAGL(ctx.Aircraft.Callsign, agl);
        }

        return complete;
    }

    /// <summary>
    /// A low approach ended short of its landing threshold and still flying along the runway writes its use as still to come, for when
    /// it gets there at its present ground speed; one that turned away never uses the runway. It is not counted as a runway operation.
    /// </summary>
    public override void OnEnd(PhaseContext ctx, PhaseStatus endStatus)
    {
        if (
            _thresholdCrossed
            || (_runway is not { } runway)
            || (_tickedAtSeconds is not { } now)
            || (ctx.Aircraft.GroundSpeed <= 0)
            || (ctx.Aircraft.TrueTrack.AbsAngleTo(runway.TrueHeading) > AlongRunwayMaxDeg)
        )
        {
            return;
        }

        LatLon threshold = LandingThreshold.Resolve(runway, ctx.GroundLayout);
        double pastNm = GeoMath.AlongTrackDistanceNm(ctx.Aircraft.Position, threshold, runway.TrueHeading);
        if (pastNm >= 0)
        {
            GroundFrame.RecordRunwayUse(ctx.Aircraft, runway, null, now, null);
            return;
        }

        GroundFrame.RecordExpectedRunwayUse(ctx.Aircraft, runway, threshold, now - (pastNm / ctx.Aircraft.GroundSpeed * 3600.0));
    }

    /// <summary>
    /// Counts the low approach's runway operation (7110.65 3-8-2) once: on the first tick past the landing threshold of the
    /// runway it started over (the point <see cref="FinalApproachPhase"/> flies to), so a low approach made current already past
    /// it (a late one) counts on its first tick. One started with no runway has no threshold to cross and counts on its first
    /// tick.
    /// </summary>
    private void CountThresholdCrossing(PhaseContext ctx)
    {
        if (_thresholdCrossed)
        {
            return;
        }

        double? pastThresholdNm = null;
        if (_runway is { } runway)
        {
            LatLon threshold = LandingThreshold.Resolve(runway, ctx.GroundLayout);
            pastThresholdNm = GeoMath.AlongTrackDistanceNm(ctx.Aircraft.Position, threshold, runway.TrueHeading);
            if (pastThresholdNm <= 0)
            {
                return;
            }
        }

        _thresholdCrossed = true;
        ctx.Aircraft.RunwayOperationCount++;
        GroundFrame.RecordRunwayUse(ctx.Aircraft, _runway, null, ctx.ScenarioElapsedSeconds, null);
        Log.LowApproachCrossedThreshold(ctx.Aircraft.Callsign, pastThresholdNm ?? 0);
    }

    public override CommandAcceptance CanAcceptCommand(CanonicalCommandType cmd) => CommandAcceptance.ClearsPhase;

    protected override List<ClearanceRequirement> CreateRequirements() => [];
}

internal static partial class LowApproachPhaseLog
{
    [LoggerMessage(Level = LogLevel.Debug, Message = "[LowApproach] {Callsign}: started, levelOffAgl={Agl:F0}ft, rwyHdg={Hdg:F0}")]
    internal static partial void LowApproachStartedLevelOffAglFtRwyHdg(this ILogger logger, string callsign, double agl, double hdg);

    [LoggerMessage(
        Level = LogLevel.Debug,
        Message = "[LowApproach] {Callsign}: handing off to runway-change turn at {Agl:F0}ft AGL (pastGate={Past:F2}nm)"
    )]
    internal static partial void LowApproachHandingOffToRunwayChange(this ILogger logger, string callsign, double agl, double past);

    [LoggerMessage(Level = LogLevel.Debug, Message = "[LowApproach] {Callsign}: climbing out at {Agl:F0}ft AGL")]
    internal static partial void LowApproachClimbingOutAtFtAGL(this ILogger logger, string callsign, double agl);

    [LoggerMessage(Level = LogLevel.Debug, Message = "[LowApproach] {Callsign}: retarget after climb-out began, handing off to runway-change turn")]
    internal static partial void LowApproachRetargetAfterClimbOutBegan(this ILogger logger, string callsign);

    [LoggerMessage(
        Level = LogLevel.Debug,
        Message = "[LowApproach] {Callsign}: crossed the landing threshold ({Past:F2}nm past), runway operation counted"
    )]
    internal static partial void LowApproachCrossedThreshold(this ILogger logger, string callsign, double past);

    [LoggerMessage(Level = LogLevel.Debug, Message = "[LowApproach] {Callsign}: complete at {Agl:F0}ft AGL")]
    internal static partial void LowApproachCompleteAtFtAGL(this ILogger logger, string callsign, double agl);
}
