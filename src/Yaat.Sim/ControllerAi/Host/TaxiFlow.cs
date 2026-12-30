using System.Runtime.CompilerServices;
using Microsoft.Extensions.Logging;
using Yaat.Sim.ControllerAi.Knowledge;
using Yaat.Sim.ControllerAi.Rules;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Data.Airport.Pathfinding;
using Yaat.Sim.Phases.Ground;

namespace Yaat.Sim.ControllerAi.Host;

/// <summary>
/// The one-way flow of an airport's taxi traffic for the runways in use (<see cref="FacilityOps.AgainstTheFlow"/>), as AI Ground's
/// first route choice keeps to it: a strong cost on driving a stretch against the flow, never a ban.
/// </summary>
internal static class TaxiFlow
{
    private static readonly ILogger Log = SimLog.CreateLogger("TaxiFlow");

    /// <summary>
    /// The resolved stretches per layout instance: a re-downloaded map is a new layout and resolves again against its own node ids.
    /// Lazy, so a stretch that does not resolve is warned about once per layout.
    /// </summary>
    private static readonly ConditionalWeakTable<AirportGroundLayout, Lazy<IReadOnlyList<FlowStretch>>> Cache = [];

    /// <summary>
    /// The first route choice for <paramref name="aircraft"/>: <paramref name="routers"/>, unless it drives a stretch against the flow
    /// that binds the aircraft; then the cheapest route between its ends on the map with the cost of those stretches added, from where
    /// <see cref="SearchStart"/> puts it. <paramref name="routers"/> is kept when that search finds none, and when the route it finds would
    /// turn an aircraft about that the router's does not (a stand's tug turns it, so an aircraft on one is exempt).
    /// </summary>
    /// <param name="scope">The rule evaluation, whose runway in use sets the flow.</param>
    /// <param name="aircraft">The aircraft that is to taxi.</param>
    /// <param name="layout">The ground it stands on.</param>
    /// <param name="routers">The router's own route for it; null when there is none.</param>
    /// <returns>The route; null when the router has none.</returns>
    public static TaxiRoute? FirstChoice(AiRuleScope scope, AircraftState aircraft, AirportGroundLayout layout, TaxiRoute? routers)
    {
        if (routers is not { Segments.Count: > 0 })
        {
            return routers;
        }

        IReadOnlyList<FlowStretch> stretches = StretchesOf(layout);
        if (!stretches.Any(stretch => Drives(routers, stretch)))
        {
            return routers;
        }

        TaxiRouteSegment first = SearchStart.FirstOnTheMap(layout, routers)!;
        int goal = routers.Segments[^1].ToNodeId;
        List<FlowStretch> binding = Binding(scope, layout, stretches, first.Edge.Edge, layout.Nodes[goal]);
        if (!binding.Any(stretch => Drives(routers, stretch)))
        {
            return routers;
        }

        var start = SearchStart.From(aircraft, layout, routers, first);
        if (start.Search(aircraft, layout, WithTheCostsOf(binding, goal)) is not { } withTheFlow)
        {
            Log.NoRouteWithTheFlow(aircraft.Callsign, start.NodeId, goal);
            return routers;
        }

        if (TurnsAboutForTheFlowAlone(aircraft, layout, routers, withTheFlow))
        {
            Log.FlowRouteTurnsAbout(aircraft.Callsign, start.NodeId, goal);
            return routers;
        }

        return withTheFlow;
    }

    /// <summary>The airport's stretches that resolve on <paramref name="layout"/>, cached; empty when it has no facility knowledge.</summary>
    /// <param name="layout">The airport ground layout.</param>
    /// <returns>The stretches, in the order of the facility's file.</returns>
    public static IReadOnlyList<FlowStretch> StretchesOf(AirportGroundLayout layout) =>
        (FacilityOpsDatabase.For(layout.AirportId) is { AgainstTheFlow.Count: > 0 } ops) ? StretchesOf(layout, ops.AgainstTheFlow) : [];

    /// <summary>
    /// Those of <paramref name="known"/> that resolve on <paramref name="layout"/>. The first call for a layout decides: a later one gets
    /// the same stretches, whatever it names.
    /// </summary>
    /// <param name="layout">The airport ground layout.</param>
    /// <param name="known">The airport's stretches, as its facility knows them.</param>
    /// <returns>The stretches, in the order of <paramref name="known"/>.</returns>
    internal static IReadOnlyList<FlowStretch> StretchesOf(AirportGroundLayout layout, List<AgainstFlowStretch> known) =>
        Cache.GetValue(layout, l => new Lazy<IReadOnlyList<FlowStretch>>(() => Resolve(l, known))).Value;

    private static List<FlowStretch> Resolve(AirportGroundLayout layout, List<AgainstFlowStretch> known)
    {
        var resolved = new List<FlowStretch>();
        foreach (AgainstFlowStretch stretch in known)
        {
            if (MovesOf(layout, stretch) is { Count: > 0 } moves)
            {
                resolved.Add(new FlowStretch(stretch, new CostedStretch(moves.ToHashSet(), stretch.CostNm)));
            }
            else
            {
                Log.StretchDoesNotResolve(layout.AirportId, stretch.Taxiway, stretch.From, stretch.To);
            }
        }

        return resolved;
    }

    /// <summary>
    /// The moves along the taxiway's centreline between its two junctions; null when a junction is not on the map or no run of the
    /// taxiway's own straight edges joins them.
    /// </summary>
    private static List<(int From, int To)>? MovesOf(AirportGroundLayout layout, AgainstFlowStretch stretch) =>
        (
            (layout.FindIntersectionNode(stretch.Taxiway, stretch.From) is { } from)
            && (layout.FindIntersectionNode(stretch.Taxiway, stretch.To) is { } to)
        )
            ? AlongTheCentreline(from, to, stretch.Taxiway)
            : null;

    private static List<(int From, int To)>? AlongTheCentreline(GroundNode from, GroundNode to, string taxiway)
    {
        var cameFrom = new Dictionary<int, int>();
        var reached = new HashSet<int> { from.Id };
        var queue = new Queue<GroundNode>([from]);
        while (queue.TryDequeue(out GroundNode? node) && (node.Id != to.Id))
        {
            foreach (GroundEdge edge in node.Edges.OfType<GroundEdge>().Where(edge => edge.MatchesTaxiway(taxiway)))
            {
                GroundNode next = edge.OtherNode(node);
                if (reached.Add(next.Id))
                {
                    cameFrom.Add(next.Id, node.Id);
                    queue.Enqueue(next);
                }
            }
        }

        if (!reached.Contains(to.Id))
        {
            return null;
        }

        var moves = new List<(int From, int To)>();
        for (int at = to.Id; cameFrom.TryGetValue(at, out int before); at = before)
        {
            moves.Add((before, at));
        }

        moves.Reverse();
        return moves;
    }

    private static bool Drives(TaxiRoute route, FlowStretch stretch) =>
        route.Segments.Exists(segment => stretch.Costed.Moves.Contains((segment.FromNodeId, segment.ToNodeId)));

    /// <summary>
    /// The stretches of a runway in use whose scope covers a route to <paramref name="goal"/>, less those that let an aircraft starting on
    /// <paramref name="firstEdge"/> drive them.
    /// </summary>
    private static List<FlowStretch> Binding(
        AiRuleScope scope,
        AirportGroundLayout layout,
        IReadOnlyList<FlowStretch> stretches,
        IGroundEdge firstEdge,
        GroundNode goal
    )
    {
        if (scope.Tick.RunwayInUse.For(layout.AirportId, scope.Tick, scope.Position.PositionId) is not { } decision)
        {
            return [];
        }

        HashSet<string> inUse = [.. decision.DepartureRunways.Concat(decision.ArrivalRunways).Select(RunwayIdentifier.NormalizeDesignator)];
        return
        [
            .. stretches.Where(stretch =>
                inUse.Contains(RunwayIdentifier.NormalizeDesignator(stretch.Known.Runway))
                && stretch.Known.ScopeCovers(goal)
                && !stretch.Known.ExceptFrom.Any(firstEdge.MatchesTaxiway)
            ),
        ];
    }

    private static bool TurnsAboutForTheFlowAlone(AircraftState aircraft, AirportGroundLayout layout, TaxiRoute routers, TaxiRoute withTheFlow) =>
        (aircraft.Phases?.CurrentPhase is not AtParkingPhase)
        && SearchStart.TurnsAbout(aircraft, layout, withTheFlow)
        && !SearchStart.TurnsAbout(aircraft, layout, routers);

    private static NearestGoalRequest WithTheCostsOf(List<FlowStretch> binding, int goal) =>
        new(new HashSet<int> { goal }, null, null, NearestGoalRequest.NoForbiddenMoves, [.. binding.Select(stretch => stretch.Costed)]);
}

/// <summary>A stretch the facility keeps for one direction, and its moves against the flow on one layout.</summary>
/// <param name="Known">The stretch as the facility's file gives it.</param>
/// <param name="Costed">Its moves in the costly direction, and their cost.</param>
internal sealed record FlowStretch(AgainstFlowStretch Known, CostedStretch Costed);

internal static partial class TaxiFlowLog
{
    [LoggerMessage(
        Level = LogLevel.Warning,
        Message = "One-way flow at {Airport}: {Taxiway} from {From} to {To} is not on the airport map; the stretch binds nobody"
    )]
    internal static partial void StretchDoesNotResolve(this ILogger logger, string airport, string taxiway, string from, string to);

    [LoggerMessage(
        Level = LogLevel.Debug,
        Message = "{Callsign}: the router's route drives against the one-way flow, and no other route from node {Start} to node {Goal} "
            + "sets out ahead; it is kept"
    )]
    internal static partial void NoRouteWithTheFlow(this ILogger logger, string callsign, int start, int goal);

    [LoggerMessage(
        Level = LogLevel.Debug,
        Message = "{Callsign}: the route with the one-way flow from node {Start} to node {Goal} would turn it about, the router's does not; "
            + "the router's is kept"
    )]
    internal static partial void FlowRouteTurnsAbout(this ILogger logger, string callsign, int start, int goal);
}
