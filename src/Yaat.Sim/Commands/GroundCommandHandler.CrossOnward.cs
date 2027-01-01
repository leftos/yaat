using Microsoft.Extensions.Logging;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Ground;

namespace Yaat.Sim.Commands;

/// <summary>
/// A <c>CROSS</c> or <c>RES CROSS</c> at a runway bar to an aircraft whose follow a <c>HOLD</c> ended, which has no way of its own: it
/// goes on past that runway to the bar of the next parallel one, or across it, as the pull-up after a landing does.
/// </summary>
public static partial class GroundCommandHandler
{
    /// <summary>
    /// The way on across the runway held at: <paramref name="Route"/> from the held bar over that runway's far bar and the parallel
    /// runway's near bar to its far bar, its hold shorts as the clearance leaves them.
    /// </summary>
    /// <param name="Hold">The hold the aircraft is in.</param>
    /// <param name="Route">The route, its cursor at the held bar.</param>
    /// <param name="ExitNodeId">The far bar of the runway held at.</param>
    /// <param name="CrossesParallel">Whether the clearance crosses the parallel runway too, rather than stopping at its bar.</param>
    private sealed record WayOnward(HoldingShortPhase Hold, TaxiRoute Route, int ExitNodeId, bool CrossesParallel);

    /// <summary>
    /// The next parallel runway past the one held at: the walk from the held bar across both, all along <paramref name="Taxiway"/>.
    /// </summary>
    private sealed record ParallelAhead(List<GroundNode> Path, string Taxiway, string RunwayId, int ExitNodeId);

    /// <summary>
    /// Takes <paramref name="cross"/> at the held bar on to the next parallel runway: <paramref name="crossHeldRunway"/> applies the
    /// clearance of the runway held at, and the way on (<see cref="PlanWayOnward"/>) then takes the place of the crossing it left. Null,
    /// with nothing changed, when the clearance goes no farther than the runway held at, or the next runway is not reached; the caller
    /// then applies it as it stands.
    /// </summary>
    internal static CommandResult? TryCrossOnward(
        AircraftState aircraft,
        CrossRunwayCommand cross,
        AirportGroundLayout? layout,
        DispatchContext ctx,
        Func<CrossRunwayCommand, CommandResult> crossHeldRunway
    )
    {
        if (PlanWayOnward(aircraft, cross, layout, ctx) is not { } onward)
        {
            return null;
        }

        List<string> beyond = RunwaysBeyondTheBar(aircraft, cross.RunwayIds);
        CommandResult crossed = crossHeldRunway(cross with { RunwayIds = [.. cross.RunwayIds.Except(beyond)] });
        if (!crossed.Success || !onward.Hold.IsCrossingCleared)
        {
            return crossed;
        }

        StartWayOnward(aircraft, onward);
        return onward.CrossesParallel
            ? CommandDispatcher.Ok(CommandDescriber.DescribeNatural(cross)) with
            {
                PilotReadback = ReadbackAs(cross),
            }
            : crossed;
    }

    /// <summary>
    /// The way on that <paramref name="cross"/> gives past the runway held at (<see cref="CrossesParallel"/>). Changes nothing. Null when
    /// it gives none, or <see cref="FindParallelAhead"/> finds no such runway.
    /// </summary>
    private static WayOnward? PlanWayOnward(AircraftState aircraft, CrossRunwayCommand cross, AirportGroundLayout? layout, DispatchContext ctx)
    {
        if (
            (BarOfEndedFollow(aircraft) is not { } hold)
            || !CrossReleasesHold(hold, cross)
            || (ResolvedLayout(aircraft, layout) is not { } resolved)
            || (FindParallelAhead(aircraft, resolved, hold) is not { } ahead)
            || (CrossesParallel(aircraft, cross, ahead, ctx.AutoPullUpToParallel) is not { } crosses)
            || (RouteAlong(resolved, ahead.Path, ahead.Taxiway, aircraft, ctx.ActiveRunways) is not { } route)
        )
        {
            return null;
        }

        ClearBarsOnward(route, ahead.RunwayId, crosses, cross.Expedite);
        if (cross.HoldShorts.Any(target => IsOfParallel(target, ahead)))
        {
            MarkToldToHoldShort(route);
        }

        return new WayOnward(hold, route, ahead.ExitNodeId, crosses);
    }

    /// <summary>
    /// Whether <paramref name="cross"/> goes on across the parallel runway <paramref name="ahead"/>, which it names with no other and no
    /// hold short, or (false) up to its bar, told to hold short there or under <paramref name="pullsUp"/>. Null when it does neither.
    /// </summary>
    private static bool? CrossesParallel(AircraftState aircraft, CrossRunwayCommand cross, ParallelAhead ahead, bool pullsUp)
    {
        List<string> beyond = RunwaysBeyondTheBar(aircraft, cross.RunwayIds);
        if (beyond.Count > 0)
        {
            return (cross.HoldShorts.Count == 0) && beyond.TrueForAll(name => Names([name], ahead.RunwayId)) ? true : null;
        }

        return pullsUp || cross.HoldShorts.Any(target => IsOfParallel(target, ahead)) ? false : null;
    }

    /// <summary>
    /// Clears the bars of <paramref name="route"/>, those of <paramref name="parallel"/> only when it <paramref name="crosses"/> that
    /// runway: else they wait for a clearance of their own, which auto-cross does not give, as at an arrival's pull-up bar.
    /// </summary>
    private static void ClearBarsOnward(TaxiRoute route, string parallel, bool crosses, bool expedite)
    {
        foreach (HoldShortPoint bar in route.HoldShortPoints)
        {
            bool ofParallel = bar.TargetName == parallel;
            bar.IsCleared = crosses || !ofParallel;
            bar.AwaitsTaxiClearance = !bar.IsCleared;
            bar.IsExpedited = ofParallel && crosses && expedite;
        }
    }

    /// <summary>
    /// Makes the bar <paramref name="route"/> still stops at the controller's own hold short, so that an AI ground controller does not
    /// clear the crossing against it while the aircraft rolls up.
    /// </summary>
    private static void MarkToldToHoldShort(TaxiRoute route)
    {
        foreach (HoldShortPoint bar in route.HoldShortPoints.Where(static bar => !bar.IsCleared))
        {
            bar.Reason = HoldShortReason.ExplicitHoldShort;
        }
    }

    /// <summary>The runway bar an aircraft whose follow a <c>HOLD</c> ended is held at; null for any other aircraft.</summary>
    private static HoldingShortPhase? BarOfEndedFollow(AircraftState aircraft) =>
        HasEndedFollow(aircraft) && (aircraft.Phases?.CurrentPhase is HoldingShortPhase { ProtectsARunway: true } hold) ? hold : null;

    private static bool IsOfParallel(HoldShortTarget target, ParallelAhead ahead) =>
        IsRunwayTarget(target)
        && HoldShortAnnotator.TargetMatches(ahead.RunwayId, target.MatchKey)
        && ((target.OnTaxiway is null) || string.Equals(target.OnTaxiway, ahead.Taxiway, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// The parallel runway next along the taxiway past the runway of <paramref name="hold"/>, by the pull-up's own walk from that
    /// runway's far bar (<see cref="AirportGroundLayout.FindParallelRunwayCrossing"/>). Null when there is none, or the crossing of the
    /// runway held at leaves the one taxiway.
    /// </summary>
    private static ParallelAhead? FindParallelAhead(AircraftState aircraft, AirportGroundLayout layout, HoldingShortPhase hold)
    {
        if (
            !IsRunwayHoldShort(layout, hold.HoldShort, out RunwayIdentifier runwayId)
            || (FindCrossingFromBar(aircraft, layout, hold, runwayId) is not { Route.Segments: { Count: > 0 } segments } crossing)
        )
        {
            return null;
        }

        string taxiway = segments[^1].TaxiwayName;
        DirectionalEdge last = segments[^1].Edge;
        if (
            segments.Exists(segment => !string.Equals(segment.TaxiwayName, taxiway, StringComparison.OrdinalIgnoreCase))
            || (AirportGroundLayout.FindParallelRunwayCrossing(last.ToNode, last.FromNode, taxiway, runwayId.End1) is not { } parallel)
        )
        {
            return null;
        }

        List<GroundNode> path =
        [
            segments[0].Edge.FromNode,
            .. segments.Select(static segment => segment.Edge.ToNode),
            .. parallel.PullUpPath.Skip(1),
            .. parallel.CrossingPath.Skip(1),
        ];
        return new ParallelAhead(path, taxiway, parallel.ParallelRunwayId, crossing.ExitNodeId);
    }

    /// <summary>
    /// Puts <paramref name="onward"/> in place of the crossing the clearance of the held runway left queued, which ends at rest past that
    /// runway: the same crossing, its expedite kept, on a taxi route that goes on.
    /// </summary>
    private static void StartWayOnward(AircraftState aircraft, WayOnward onward)
    {
        PhaseList phases = aircraft.Phases!;
        HoldShortPoint held = onward.Hold.HoldShort;
        bool expedited = CrossingNotUsed(aircraft)?.IsExpedited ?? held.IsExpedited;
        if (onward.Route.HoldOfNode(held.NodeId) is { } bar)
        {
            bar.IsExpedited = expedited;
        }

        aircraft.Ground.AssignedTaxiRoute = onward.Route;
        phases.ReplaceUpcoming([
            new CrossingRunwayPhase(held.NodeId, onward.ExitNodeId, held.TargetName) { IsExpedited = expedited },
            new TaxiingPhase(),
        ]);
        Log.CrossingGoesOnToParallel(aircraft.Callsign, held.TargetName, onward.CrossesParallel, onward.Route.Segments[^1].ToNodeId);
    }

    /// <summary>
    /// Whether <paramref name="resume"/> has nothing to resume (<see cref="HasNothingToResume(AircraftState)"/>): one that clears the
    /// aircraft across the runway it is held at does.
    /// </summary>
    internal static bool HasNothingToResume(AircraftState aircraft, ResumeCommand resume) =>
        HasNothingToResume(aircraft) && !CrossesBarOfEndedFollow(aircraft, resume);

    private static bool CrossesBarOfEndedFollow(AircraftState aircraft, ResumeCommand resume) =>
        (BarOfEndedFollow(aircraft) is { HoldShort.TargetName: { } held })
        && resume.CrossRunways.All(IsRunwayName)
        && Names(resume.CrossRunways, held);

    /// <summary>
    /// A <c>RES CROSS</c> of the runway an aircraft whose follow a <c>HOLD</c> ended is held at: taken as the <c>CROSS</c> of the same
    /// runways and hold shorts. Null for any other.
    /// </summary>
    private static CommandResult? TryResumeAsCross(AircraftState aircraft, ResumeCommand resume, AirportGroundLayout? layout, DispatchContext ctx)
    {
        if (!CrossesBarOfEndedFollow(aircraft, resume))
        {
            return null;
        }

        CommandResult Cross(CrossRunwayCommand given) => TryCrossRunway(aircraft, given, layout, ctx.FindAircraft, ctx.ActiveRunways);
        var cross = new CrossRunwayCommand(resume.CrossRunways, resume.HoldShorts, Expedite: false);
        CommandResult crossed = TryCrossOnward(aircraft, cross, layout, ctx, Cross) ?? Cross(cross);
        return crossed.Success ? CommandDispatcher.Ok(CommandDescriber.DescribeNatural(resume)) with { PilotReadback = ReadbackAs(resume) } : crossed;
    }
}

internal static partial class GroundCommandHandlerCrossOnwardLog
{
    [LoggerMessage(
        Level = LogLevel.Debug,
        Message = "{Callsign}: crossing {Rwy} goes on to the next parallel (across it: {Crosses}), route to #{End}"
    )]
    internal static partial void CrossingGoesOnToParallel(this ILogger logger, string callsign, string? rwy, bool crosses, int end);
}
