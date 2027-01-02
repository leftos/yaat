using Microsoft.Extensions.Logging;
using Yaat.Sim.Commands;
using Yaat.Sim.Pilot;
using Yaat.Sim.Simulation.Snapshots;

namespace Yaat.Sim.Phases;

/// <summary>
/// A VFR aircraft keeps the named traffic off one wing: it flies an offset from its course (<see cref="TrafficSidePass"/>)
/// until the traffic is behind that wing or has landed, says "clear of traffic" and goes back on its way from where it is
/// (<see cref="InterruptedCourse"/>). Once the pilot loses sight of the traffic he says so and holds his heading until told
/// otherwise, and the lateral commands queued behind the pass are dropped. Lateral only: altitude, speed and their limits stand.
/// </summary>
public sealed class TrafficSidePassPhase : Phase
{
    private static readonly ILogger Log = SimLog.CreateLogger("TrafficSidePassPhase");

    private const double JudgeIntervalSeconds = 5.0;

    private int _offsetDeg;
    private double _secondsSinceJudged;
    private bool _courseKept;

    public required string TargetCallsign { get; init; }
    public required WingSide Side { get; init; }

    /// <summary>Where the aircraft was going when it was told to keep the traffic off its wing.</summary>
    public required InterruptedCourse Interrupted { get; init; }

    /// <summary>The offset from the course flown now, right positive.</summary>
    public required int OffsetDeg
    {
        get => _offsetDeg;
        init => _offsetDeg = value;
    }

    /// <summary>The true heading held since sight of the traffic was lost, degrees; null while it was not.</summary>
    public double? HeldHeadingDeg { get; private set; }

    public override string Name => $"Keeping {TargetCallsign} off the {SideWord(Side)} wing";

    /// <summary>"left" or "right".</summary>
    public static string SideWord(WingSide side) => side == WingSide.Left ? "left" : "right";

    /// <summary>The encounter as <paramref name="aircraft"/> meets it on its way along <paramref name="course"/>.</summary>
    internal static SidePassEncounter EncounterOf(AircraftState aircraft, InterruptedCourse course, AircraftState traffic)
    {
        double turnRate = FlightPhysics.TurnRateFor(aircraft, AircraftCategorization.Categorize(aircraft.AircraftType));
        return new SidePassEncounter(GroundMotion.Of(aircraft), GroundMotion.Of(traffic), course.CourseBackDeg(aircraft), turnRate);
    }

    public override void OnStart(PhaseContext ctx)
    {
        // The navigator steers to any route standing in the targets, over the heading this phase sets.
        ctx.Targets.NavigationRoute.Clear();
        ctx.Targets.PreferredTurnDirection = null;
        Steer(ctx);
        Log.SidePassStarted(ctx.Aircraft.Callsign, TargetCallsign, Side, _offsetDeg);
    }

    public override bool OnTick(PhaseContext ctx)
    {
        var figures = SidePassFigures.For(ctx.Category);
        Interrupted.Advance(ctx.Aircraft);
        if (ctx.AircraftLookup?.Invoke(TargetCallsign) is not { } traffic)
        {
            GoBack(ctx, figures);
            return true;
        }

        if (EndsOver(ctx, traffic, figures))
        {
            return true;
        }

        _secondsSinceJudged += ctx.DeltaSeconds;
        if (_secondsSinceJudged >= JudgeIntervalSeconds)
        {
            _secondsSinceJudged = 0.0;
            JudgeAgain(ctx.Aircraft, traffic, figures);
        }

        Steer(ctx);
        return false;
    }

    /// <summary>
    /// Ends the pass when the traffic has landed, is out of sight or is past, and says which; false while it goes on. Sight comes
    /// before past: a pilot who does not see the traffic cannot know that he is clear of it.
    /// </summary>
    private bool EndsOver(PhaseContext ctx, AircraftState traffic, SidePassFigures figures)
    {
        if (!traffic.IsOnGround && !VisualAcquisition.TryMaintainTrafficContact(ctx.Aircraft, traffic, ctx.Weather).Acquired)
        {
            HoldHeadingWithoutSight(ctx);
            return true;
        }

        if (!traffic.IsOnGround && !IsPast(ctx.Aircraft, traffic, figures))
        {
            return false;
        }

        GoBack(ctx, figures);
        Say(ctx, PilotResponder.BuildClearOfTraffic(ctx.Aircraft, TargetCallsign));
        return true;
    }

    private void GoBack(PhaseContext ctx, SidePassFigures figures)
    {
        Interrupted.Resume(ctx, figures.MaxOffsetDeg);
        _courseKept = true;
        Log.SidePassEnded(ctx.Aircraft.Callsign, TargetCallsign);
    }

    /// <summary>
    /// The heading flown now is held, and the course is given up (<see cref="OnEnd"/>), an assigned heading included: the way back
    /// could lead to the traffic.
    /// </summary>
    private void HoldHeadingWithoutSight(PhaseContext ctx)
    {
        ctx.Aircraft.Approach.WithdrawTrafficReports();
        ctx.Targets.TargetTrueHeading = ctx.Aircraft.TrueHeading;
        ctx.Targets.PreferredTurnDirection = null;
        ctx.Targets.AssignedMagneticHeading = null;
        HeldHeadingDeg = ctx.Aircraft.TrueHeading.Degrees;
        CommandDispatcher.DropQueuedLateralBlocks(ctx.Aircraft, keptTransmissionId: 0, $"lost sight of {TargetCallsign}");
        Say(ctx, PilotResponder.BuildLostSightOfTraffic(ctx.Aircraft, TargetCallsign));
        Log.SidePassSightLost(ctx.Aircraft.Callsign, TargetCallsign);
    }

    private static void Say(PhaseContext ctx, PilotSpeechText text) =>
        PilotResponder.RouteByTunedPosition(ctx.Aircraft, PilotReportRouting.From(ctx), text);

    /// <summary>Another pass takes this one's place and <see cref="Interrupted"/> with it, so ending this one does not give it up.</summary>
    internal void HandOverCourse() => _courseKept = true;

    public override void OnEnd(PhaseContext ctx, PhaseStatus endStatus)
    {
        if (!_courseKept)
        {
            Interrupted.Abandon(ctx.Aircraft);
        }
    }

    /// <summary>Altitude and speed instructions stand beside the manoeuvre; any other instruction replaces it for good.</summary>
    public override CommandAcceptance CanAcceptCommand(CanonicalCommandType cmd) =>
        StandsBeside(cmd) ? CommandAcceptance.Allowed : CommandAcceptance.ClearsPhase;

    /// <summary>Whether <paramref name="cmd"/> leaves a pass under way as it is.</summary>
    internal static bool StandsBeside(CanonicalCommandType cmd) =>
        IsAdditiveAirborneAdjustment(cmd)
        || cmd
            is CanonicalCommandType.ForceAltitude
                or CanonicalCommandType.Expedite
                or CanonicalCommandType.NormalRate
                or CanonicalCommandType.CancelAltitudeRestriction;

    private bool IsPast(AircraftState aircraft, AircraftState traffic, SidePassFigures figures) =>
        TrafficSidePass.IsPast(EncounterOf(aircraft, Interrupted, traffic), Side, figures, _offsetDeg);

    /// <summary>Takes another offset only when the present one no longer holds; with none that holds, flies on as it is.</summary>
    private void JudgeAgain(AircraftState aircraft, AircraftState traffic, SidePassFigures figures)
    {
        int? judged = TrafficSidePass.Rejudge(EncounterOf(aircraft, Interrupted, traffic), Side, figures, _offsetDeg);
        if ((judged is not { } offset) || (offset == _offsetDeg))
        {
            return;
        }

        Log.SidePassOffsetChanged(aircraft.Callsign, TargetCallsign, _offsetDeg, offset);
        _offsetDeg = offset;
    }

    private void Steer(PhaseContext ctx)
    {
        AircraftState aircraft = ctx.Aircraft;
        if ((_offsetDeg == 0) && Interrupted.GoesBackToHeading)
        {
            ctx.Targets.TargetTrueHeading = Interrupted.Heading!.Value.ToTrue(aircraft.Declination);
            return;
        }

        double track = Interrupted.CourseBackDeg(aircraft) + _offsetDeg;
        double correction = FlightPhysics.WindCorrectionAngleDeg(aircraft, ctx.Weather, track, ctx.ScenarioElapsedSeconds);
        ctx.Targets.TargetTrueHeading = new TrueHeading(track + correction);
    }

    public override PhaseDto ToSnapshot() =>
        new TrafficSidePassPhaseDto
        {
            Status = (int)Status,
            ElapsedSeconds = ElapsedSeconds,
            Requirements = SnapshotRequirements(),
            TargetCallsign = TargetCallsign,
            Side = (int)Side,
            OffsetDeg = _offsetDeg,
            SecondsSinceJudged = _secondsSinceJudged,
            FromLat = Interrupted.From.Lat,
            FromLon = Interrupted.From.Lon,
            Route = [.. Interrupted.Route.Select(t => t.ToSnapshot())],
            Destination = Interrupted.Destination?.ToSnapshot(),
            CourseTrueDeg = Interrupted.CourseTrueDeg,
            HeadingDeg = Interrupted.Heading?.Degrees,
            TurnDirection = (int?)Interrupted.Turn,
            PassedFixes = Interrupted.PassedFixes,
            HeldHeadingDeg = HeldHeadingDeg,
        };

    public static TrafficSidePassPhase FromSnapshot(TrafficSidePassPhaseDto dto)
    {
        var phase = new TrafficSidePassPhase
        {
            TargetCallsign = dto.TargetCallsign,
            Side = (WingSide)dto.Side,
            OffsetDeg = dto.OffsetDeg,
            Interrupted = new InterruptedCourse
            {
                From = new LatLon(dto.FromLat, dto.FromLon),
                Route = [.. dto.Route.Select(NavigationTarget.FromSnapshot)],
                Destination = dto.Destination is { } destination ? NavigationTarget.FromSnapshot(destination) : null,
                CourseTrueDeg = dto.CourseTrueDeg,
                Heading = dto.HeadingDeg is { } headingDeg ? new MagneticHeading(headingDeg) : null,
                Turn = (TurnDirection?)dto.TurnDirection,
                PassedFixes = dto.PassedFixes,
            },
            Status = (PhaseStatus)dto.Status,
            ElapsedSeconds = dto.ElapsedSeconds,
        };
        phase.RestoreRequirements(dto.Requirements);
        phase._secondsSinceJudged = dto.SecondsSinceJudged;
        phase.HeldHeadingDeg = dto.HeldHeadingDeg;
        return phase;
    }
}

internal static partial class TrafficSidePassPhaseLog
{
    [LoggerMessage(Level = LogLevel.Debug, Message = "[SidePass] {Callsign}: keeps {Traffic} off the {Side} wing, {Offset} degrees off course")]
    internal static partial void SidePassStarted(this ILogger logger, string callsign, string traffic, WingSide side, int offset);

    [LoggerMessage(Level = LogLevel.Debug, Message = "[SidePass] {Callsign}: for {Traffic}, from {Previous} to {Offset} degrees off course")]
    internal static partial void SidePassOffsetChanged(this ILogger logger, string callsign, string traffic, int previous, int offset);

    [LoggerMessage(Level = LogLevel.Debug, Message = "[SidePass] {Callsign}: done with {Traffic}, back on its way")]
    internal static partial void SidePassEnded(this ILogger logger, string callsign, string traffic);

    [LoggerMessage(Level = LogLevel.Debug, Message = "[SidePass] {Callsign}: lost sight of {Traffic}, holds its heading")]
    internal static partial void SidePassSightLost(this ILogger logger, string callsign, string traffic);
}
