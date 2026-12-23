using Microsoft.Extensions.Logging;

namespace Yaat.Sim.Data.Airport.Precompute;

/// <summary>
/// The aircraft a push menu opens for and every aircraft about it: every stored target of its stand is checked against
/// them.
/// </summary>
public sealed record PushTargetLiveCheckRequest
{
    /// <summary>The airport's ground layout, which a push blocked by an aircraft at its stand is planned on again.</summary>
    public required AirportGroundLayout Layout { get; init; }

    /// <summary>
    /// The aircraft where it stands: the stored moves are flown again from its pose, and its callsign tells it apart from
    /// <see cref="Others"/>.
    /// </summary>
    public required NeighbourCandidate Subject { get; init; }

    /// <summary>
    /// The aircraft's own dimensions: they set the outline the start overlap is read with, the turn radius the stored
    /// moves are flown again with, and the outline swept along the path, so one outline decides the whole verdict.
    /// </summary>
    public required AircraftFootprint Actual { get; init; }

    /// <summary>
    /// Every aircraft the caller can see; may include the subject. Only the parked or held ones count
    /// (<see cref="TugParkedNeighbours"/>).
    /// </summary>
    public required IReadOnlyList<NeighbourCandidate> Others { get; init; }

    /// <summary>
    /// What earlier checks of this aircraft's targets planned again: a target is planned again only when its inputs have
    /// changed since. A caller that checks once passes a fresh one.
    /// </summary>
    public required PushReplanMemo Replans { get; init; }
}

/// <summary>What the live check found for one stored target.</summary>
public enum PushTargetLiveOutcome
{
    /// <summary>The aircraft flies the stored plan, or the one planned round an aircraft at its stand, and passes every parked neighbour.</summary>
    Clear,

    /// <summary>A parked or held neighbour blocks it: the aircraft already touches it, or no path keeps its floor.</summary>
    Blocked,

    /// <summary>
    /// The aircraft cannot fly the stored plan: it does not complete it, or, for a plan whose last move is not a
    /// floating-stop line, ends more than half its length from the stored end
    /// (<see cref="PushTargetLiveCheck.EndDriftLimitFt"/>). For a plan whose last move is a floating-stop line — a line
    /// with no stop, or one whose stored end lies past its stop, so the move ended where it captured the line
    /// (<see cref="PushTargetLiveCheck.EndsOnAFloatingLine"/>) — completion is the whole test: completing a final floating
    /// line already puts the aircraft on the line, and only the slide along it remains, which is not part of the plan.
    /// </summary>
    Unflyable,

    /// <summary>
    /// The push is planned past the neighbour in its way, but the plan passes an aircraft that may move off inside its floor,
    /// so the simulation accepts the push and waits on the stand for that aircraft
    /// (<see cref="PushTargetLiveVerdict.WaitsForCallsign"/>).
    /// </summary>
    WaitsFor,
}

/// <summary>
/// The live check's verdict on one stored target, built only through <see cref="Clear"/>, <see cref="Blocked"/>,
/// <see cref="Unflyable"/> and <see cref="WaitsFor"/>, so a blocker callsign comes with a blocked outcome and a waited-for
/// callsign with a waits-for outcome, each with nothing else.
/// </summary>
public sealed record PushTargetLiveVerdict
{
    private PushTargetLiveVerdict() { }

    /// <summary>The target is clear.</summary>
    public static PushTargetLiveVerdict Clear { get; } = new() { Outcome = PushTargetLiveOutcome.Clear };

    /// <summary>The aircraft cannot fly the target's stored plan (<see cref="PushTargetLiveOutcome.Unflyable"/>).</summary>
    public static PushTargetLiveVerdict Unflyable { get; } = new() { Outcome = PushTargetLiveOutcome.Unflyable };

    /// <summary>Clear, blocked, unflyable or waits for an aircraft.</summary>
    public PushTargetLiveOutcome Outcome { get; private init; }

    /// <summary>The neighbour that blocks the target; null unless <see cref="Outcome"/> is blocked.</summary>
    public string? BlockerCallsign { get; private init; }

    /// <summary>The target is blocked by <paramref name="callsign"/>.</summary>
    /// <param name="callsign">The blocking neighbour's callsign.</param>
    /// <returns>The verdict.</returns>
    public static PushTargetLiveVerdict Blocked(string callsign)
    {
        ArgumentException.ThrowIfNullOrEmpty(callsign);
        return new PushTargetLiveVerdict { Outcome = PushTargetLiveOutcome.Blocked, BlockerCallsign = callsign };
    }

    /// <summary>The aircraft the push would wait on its stand for; null unless <see cref="Outcome"/> is waits-for.</summary>
    public string? WaitsForCallsign { get; private init; }

    /// <summary>The push is accepted and waits on its stand for <paramref name="callsign"/>.</summary>
    /// <param name="callsign">The callsign of the aircraft it waits for.</param>
    /// <returns>The verdict.</returns>
    public static PushTargetLiveVerdict WaitsFor(string callsign)
    {
        ArgumentException.ThrowIfNullOrEmpty(callsign);
        return new PushTargetLiveVerdict { Outcome = PushTargetLiveOutcome.WaitsFor, WaitsForCallsign = callsign };
    }
}

/// <summary>
/// Whether a stored push target can be flown right now: the target's stored moves — the design group's plan — are flown
/// again from the aircraft's pose with the aircraft's own turn radius, and swept with its own outline against every
/// parked neighbour by the same rule the tug planner holds a candidate to and <see cref="GroundConflictDetector"/> holds a
/// tow under way to — every target, whatever its goal. Only when a neighbour blocks the stored moves is the target planned
/// again, as the simulation then plans another way past it.
/// </summary>
public static class PushTargetLiveCheck
{
    private static readonly ILogger Log = SimLog.CreateLogger("PushTargetLiveCheck");

    /// <summary>
    /// The verdict on <paramref name="target"/> now. Blocked by a neighbour the aircraft's outline
    /// (<see cref="PushTargetLiveCheckRequest.Actual"/>) already touches where it stands, read with a tug and towbar ahead
    /// of the nose when the target opens with a pull
    /// (<see cref="TugParkedNeighbours.FindStartOverlap(NeighbourCandidate, AircraftFootprint, bool, IEnumerable{NeighbourCandidate})"/>);
    /// else unflyable when the aircraft does not fly the stored moves to completion, or, for a plan whose last move is not a
    /// floating-stop line (<see cref="EndsOnAFloatingLine"/>: a line with no stop, or a stop the stored end lies past, so the
    /// move ended at the line's capture), ends more than <see cref="EndDriftLimitFt"/> from the stored
    /// end (<see cref="EndDriftFt"/>); else blocked by the parked neighbour within reach of the re-flown path whose sweep
    /// floor the path falls through first along it, unless the push can be planned another way past it
    /// (<see cref="VerdictPast"/>), which is clear, or waits for an aircraft the plan passes that may move off; else clear.
    /// </summary>
    /// <param name="target">The stored target.</param>
    /// <param name="request">The aircraft and every aircraft about it.</param>
    /// <returns>The verdict.</returns>
    public static PushTargetLiveVerdict Check(PrecomputedPushTarget target, PushTargetLiveCheckRequest request)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(request);
        bool towedNoseFirst = (target.Moves.Count > 0) && (target.Moves[0].Kind == PushbackLegKind.Pull);
        if (TugParkedNeighbours.FindStartOverlap(request.Subject, request.Actual, towedNoseFirst, request.Others) is { } overlap)
        {
            if (Log.IsEnabled(LogLevel.Debug))
            {
                Log.AlreadyTouchesTheAircraft(StandOf(request), target.Command, overlap.NeighbourCallsign);
            }
            return PushTargetLiveVerdict.Blocked(overlap.NeighbourCallsign);
        }

        if (target.Moves.Count == 0)
        {
            return PushTargetLiveVerdict.Clear;
        }

        if (FlyStored(target, request) is not { } flown)
        {
            return PushTargetLiveVerdict.Unflyable;
        }

        return FirstBlocker(target, request, flown) is { } blocker ? VerdictPast(blocker, target, request) : PushTargetLiveVerdict.Clear;
    }

    /// <summary>
    /// Whether the aircraft flies <paramref name="target"/>'s stored moves, whatever stands about it: they complete, and end
    /// no more than <see cref="EndDriftLimitFt"/> from the stored end unless the last move is a floating-stop line
    /// (<see cref="EndsOnAFloatingLine"/>). It sweeps no neighbour and plans nothing, so it is cheap; a target it fails is
    /// the one <see cref="Check"/> calls unflyable, unless a neighbour already touches the aircraft, which
    /// <see cref="Check"/> answers first.
    /// </summary>
    /// <param name="target">The stored target.</param>
    /// <param name="request">The aircraft and every aircraft about it.</param>
    /// <returns>Whether the aircraft flies it.</returns>
    public static bool IsFlyable(PrecomputedPushTarget target, PushTargetLiveCheckRequest request)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(request);
        return (target.Moves.Count == 0) || (FlyStored(target, request) is not null);
    }

    /// <summary>The target's stored moves as the aircraft flies them from where it stands, or null when it cannot.</summary>
    private static TugSimulation? FlyStored(PrecomputedPushTarget target, PushTargetLiveCheckRequest request)
    {
        List<TugMove> moves = [.. target.Moves.Select(m => m.ToMove())];
        TugSimulation flown = TugKinematics.Simulate(StartOf(request), moves, request.Actual, TugMovePlanner.StepFt);
        if (!flown.Completed)
        {
            if (Log.IsEnabled(LogLevel.Debug))
            {
                Log.DoesNotFlyTheStoredMoves(StandOf(request), target.Command, request.Actual.TypeCode);
            }
            return null;
        }

        if (EndsOnAFloatingLine(target))
        {
            return flown;
        }

        double driftFt = EndDriftFt(target, flown);
        if (driftFt <= EndDriftLimitFt(request.Actual))
        {
            return flown;
        }

        if (Log.IsEnabled(LogLevel.Debug))
        {
            Log.EndsFtFromTheStoredEnd(StandOf(request), target.Command, request.Actual.TypeCode, driftFt);
        }
        return null;
    }

    /// <summary>
    /// The verdict on a target whose stored path <paramref name="blocker"/> blocks, at its stand or held or holding after a
    /// push: the target is planned as the simulation would plan it, blocked by the blocker when that plan is refused, waiting
    /// for the aircraft the plan passes inside its floor (one that may move off, which the simulation's push waits on the
    /// stand for), and clear otherwise. Blocked too when the layout no longer has the target's goal. The plan is made once
    /// for the same inputs (<see cref="PushTargetLiveCheckRequest.Replans"/>).
    /// </summary>
    private static PushTargetLiveVerdict VerdictPast(TugParkedNeighbour blocker, PrecomputedPushTarget target, PushTargetLiveCheckRequest request)
    {
        if (GoalOf(target, request) is not { } goal)
        {
            return PushTargetLiveVerdict.Blocked(blocker.Callsign);
        }

        bool atStand = TugParkedNeighbours.IsAtStand(request.Subject);
        TugRequest live = PushTargetPlanner.RequestFor(
            StartOf(request),
            request.Actual,
            MovementAreaClassification.For(request.Layout),
            goal,
            startsAtStand: atStand
        ) with
        {
            StandName = atStand ? request.Subject.StandName : null,
            ParkedNeighbours = TugParkedNeighbours.Build(request.Subject, request.Others),
            DistantNeighbours = TugParkedNeighbours.BuildDistant(request.Subject, request.Others),
        };
        return request.Replans.VerdictFor(target.Command, live, () => PlanPast(blocker, target, request, live));
    }

    /// <summary>
    /// Plans the target past <paramref name="blocker"/> with <paramref name="live"/>: the verdict that plan, or its refusal,
    /// gives.
    /// </summary>
    private static PushTargetLiveVerdict PlanPast(
        TugParkedNeighbour blocker,
        PrecomputedPushTarget target,
        PushTargetLiveCheckRequest request,
        TugRequest live
    )
    {
        TugPlan? plan = TugMovePlanner.Plan(request.Layout, live, out string refusal);
        if (Log.IsEnabled(LogLevel.Debug))
        {
            Log.PlannedPast(StandOf(request), target.Command, blocker.Describe(), refusal);
        }

        if (plan is null)
        {
            return PushTargetLiveVerdict.Blocked(blocker.Callsign);
        }

        return plan.Warnings.OfType<TugPassesNeighbourWarning>().FirstOrDefault() is { } waitsFor
            ? PushTargetLiveVerdict.WaitsFor(waitsFor.Callsign)
            : PushTargetLiveVerdict.Clear;
    }

    /// <summary>The goal the target's command resolves to from where the aircraft stands, or null when the layout no longer has it.</summary>
    private static TugGoal? GoalOf(PrecomputedPushTarget target, PushTargetLiveCheckRequest request)
    {
        if (target.Kind == PushTargetKind.Spot)
        {
            return request.Layout.FindSpotNodeByName(target.Name) is { } spot ? TugGoal.Spot(spot) : null;
        }

        return request.Layout.FindExitByTaxiway(request.Subject.Position, target.Name) is { } exit ? TugGoal.StraightBackTo(exit, target.Name) : null;
    }

    /// <summary>
    /// The farthest a re-flown plan may drift from the stored one and still be this aircraft's push, feet: half its length.
    /// </summary>
    /// <param name="actual">The aircraft's dimensions.</param>
    /// <returns>The limit, feet.</returns>
    public static double EndDriftLimitFt(AircraftFootprint actual) => actual.LengthFt / 2.0;

    /// <summary>
    /// The target's last move captures a line whose stop does not decide where it ends: the line has no stop on it
    /// (<c>PUSH TE</c>), or its stored planned end lies more than <see cref="TugKinematics.StopToleranceFt"/> plus one
    /// simulation step (<see cref="TugMovePlanner.StepFt"/>, the most a move that stopped there can overrun) past the stop
    /// along the line, so the stop lay behind the point where the move captured the line and the move ended at capture.
    /// Either way, where along the line it ends is not part of the plan.
    /// </summary>
    /// <param name="target">The stored target.</param>
    /// <returns>Whether it ends on a floating line.</returns>
    public static bool EndsOnAFloatingLine(PrecomputedPushTarget target)
    {
        ArgumentNullException.ThrowIfNull(target);
        if ((target.Moves.Count == 0) || (target.Moves[^1].Shape != TugMoveShape.ViaLine))
        {
            return false;
        }

        PushMoveEntry last = target.Moves[^1];
        if ((last.StopAtLatitude is not { } stopLatitude) || (last.StopAtLongitude is not { } stopLongitude))
        {
            return true;
        }

        var plannedEnd = new LatLon(last.PlannedEndLatitude, last.PlannedEndLongitude);
        var stop = new LatLon(stopLatitude, stopLongitude);
        double pastStopFt = GeoMath.AlongTrackDistanceNm(plannedEnd, stop, new TrueHeading(last.LineTravelTrueDeg)) * GeoMath.FeetPerNm;
        return pastStopFt > TugKinematics.StopToleranceFt + TugMovePlanner.StepFt;
    }

    /// <summary>
    /// How far the re-flown plan drifted from the stored one, feet: how far the flown end lies from the stored planned
    /// end. <see cref="Check"/> holds it to <see cref="EndDriftLimitFt"/> only for a plan whose last move is not a
    /// floating-stop line (<see cref="EndsOnAFloatingLine"/>): completing a final floating line already puts the aircraft
    /// on the line, and only the slide along it remains, which is not part of the plan.
    /// </summary>
    /// <param name="target">The stored target; at least one move.</param>
    /// <param name="flown">Its moves as the aircraft flew them.</param>
    /// <returns>The drift, feet.</returns>
    public static double EndDriftFt(PrecomputedPushTarget target, TugSimulation flown)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(flown);
        PushMoveEntry last = target.Moves[^1];
        return GeoMath.DistanceNm(new LatLon(last.PlannedEndLatitude, last.PlannedEndLongitude), flown.End.Position) * GeoMath.FeetPerNm;
    }

    /// <summary>
    /// Of the parked neighbours within reach of the re-flown path (<see cref="TugParkedNeighbours.WithinReachOfPath"/>),
    /// the one whose sweep floor the path falls through first along it, or null when it keeps every floor.
    /// </summary>
    private static TugParkedNeighbour? FirstBlocker(PrecomputedPushTarget target, PushTargetLiveCheckRequest request, TugSimulation flown)
    {
        PushbackPose start = StartOf(request);
        var anchor = new TugRowAnchor(start, target.Moves[0].Kind);
        var rowClearances = new TugRowClearances();
        TugParkedNeighbour? first = null;
        double firstAlongFt = double.MaxValue;
        foreach (TugParkedNeighbour neighbour in TugParkedNeighbours.WithinReachOfPath(request.Subject, request.Actual, flown.Moves, request.Others))
        {
            double? rowClearanceFt = TugNeighbourSweep.RowClearanceFt(rowClearances, anchor, request.Actual, neighbour);
            if (
                (TugNeighbourSweep.FirstFoulAlongFt(flown.Moves, neighbour, start.Position, request.Actual, rowClearanceFt) is { } alongFt)
                && (alongFt < firstAlongFt)
            )
            {
                first = neighbour;
                firstAlongFt = alongFt;
            }
        }

        if ((first is not null) && Log.IsEnabled(LogLevel.Debug))
        {
            Log.BlockedByFtAlongThePath(
                StandOf(request),
                target.Command,
                first.Describe(),
                firstAlongFt,
                TugNeighbourSweep.ClosestFt(flown.Moves, first, start.Position, request.Actual)
            );
        }

        return first;
    }

    private static PushbackPose StartOf(PushTargetLiveCheckRequest request) => new(request.Subject.Position, request.Subject.TrueHeadingDeg);

    private static string StandOf(PushTargetLiveCheckRequest request) => request.Subject.StandName ?? "(no stand)";
}

internal static partial class PushTargetLiveCheckLog
{
    [LoggerMessage(Level = LogLevel.Debug, Message = "{Stand} {Command}: {Neighbour} already touches the aircraft")]
    internal static partial void AlreadyTouchesTheAircraft(this ILogger logger, string stand, string command, string neighbour);

    [LoggerMessage(Level = LogLevel.Debug, Message = "{Stand} {Command}: {Type} does not fly the stored moves to completion; unflyable")]
    internal static partial void DoesNotFlyTheStoredMoves(this ILogger logger, string stand, string command, string type);

    [LoggerMessage(
        Level = LogLevel.Debug,
        Message = "{Stand} {Command}: {Type} ends {DriftFt:F1} ft from the stored end, over half its length; unflyable"
    )]
    internal static partial void EndsFtFromTheStoredEnd(this ILogger logger, string stand, string command, string type, double driftFt);

    [LoggerMessage(Level = LogLevel.Debug, Message = "{Stand} {Command}: planned past {Neighbour}: {Answer}")]
    internal static partial void PlannedPast(this ILogger logger, string stand, string command, string neighbour, string answer);

    [LoggerMessage(
        Level = LogLevel.Debug,
        Message = "{Stand} {Command}: blocked by {Neighbour} {AlongFt:F1} ft along the path; closest {ClosestFt:F1} ft"
    )]
    internal static partial void BlockedByFtAlongThePath(
        this ILogger logger,
        string stand,
        string command,
        string neighbour,
        double alongFt,
        double closestFt
    );
}
