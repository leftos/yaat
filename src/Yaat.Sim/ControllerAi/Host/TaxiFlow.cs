using System.Runtime.CompilerServices;
using Microsoft.Extensions.Logging;
using Yaat.ControllerAi.Routes;
using Yaat.Sim.ControllerAi.Knowledge;
using Yaat.Sim.ControllerAi.Rules;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Data.Airport.Pathfinding;
using Yaat.Sim.Data.Faa;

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
    /// that binds the aircraft; then the cheapest route between its ends on the map with the cost of those stretches added, or
    /// <paramref name="routers"/> after all when that search finds none. A route that starts off the map, with the leg from where the
    /// aircraft stands (<see cref="TaxiApproachLeg"/>), is judged and searched again from the first map node it drives from, and an
    /// aircraft standing mid-way along a taxiway is never turned back over it: rather than that, it keeps <paramref name="routers"/>.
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

        TaxiRouteSegment start = routers.Segments.First(segment => layout.Nodes.ContainsKey(segment.FromNodeId));
        List<FlowStretch> binding = Binding(scope, layout, stretches, start.Edge.Edge);
        if (!binding.Any(stretch => Drives(routers, stretch)))
        {
            return routers;
        }

        bool startsOffTheMap = !ReferenceEquals(start, routers.Segments[0]);
        (int From, int To)? back = startsOffTheMap ? BackOverTheEdgeUnder(aircraft, layout, start.FromNodeId) : null;
        int goal = routers.Segments[^1].ToNodeId;
        if (WithTheCostsOf(binding, aircraft, layout, (start.FromNodeId, goal, back)) is not { } withTheFlow)
        {
            Log.NoRouteWithTheFlow(aircraft.Callsign, start.FromNodeId, goal);
            return routers;
        }

        return startsOffTheMap ? FromWhereItStands(aircraft, layout, withTheFlow) : withTheFlow;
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
    /// The stretches of a runway in use, less those that let an aircraft starting on <paramref name="firstEdge"/> drive them.
    /// </summary>
    private static List<FlowStretch> Binding(
        AiRuleScope scope,
        AirportGroundLayout layout,
        IReadOnlyList<FlowStretch> stretches,
        IGroundEdge firstEdge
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
                inUse.Contains(RunwayIdentifier.NormalizeDesignator(stretch.Known.Runway)) && !stretch.Known.ExceptFrom.Any(firstEdge.MatchesTaxiway)
            ),
        ];
    }

    /// <summary>
    /// The move from <paramref name="startNodeId"/> back over the taxiway edge the aircraft stands mid-way along
    /// (<see cref="AirportGroundLayout.FindMidEdgeTaxiStart"/>); null when it stands on none, or on one the node is no end of.
    /// </summary>
    private static (int From, int To)? BackOverTheEdgeUnder(AircraftState aircraft, AirportGroundLayout layout, int startNodeId) =>
        ((layout.FindMidEdgeTaxiStart(aircraft.Position) is { } under) && under.HasNode(startNodeId))
            ? (startNodeId, under.OtherNodeId(startNodeId))
            : null;

    private static bool TurnsAbout(AircraftState aircraft, TaxiRoute? route) =>
        (route?.Segments is [var first, ..])
        && RerouteBounds.TurnsAbout(
            PictureBuilder.DirectionOf(aircraft.TrueHeading),
            PictureBuilder.DirectionOf(new TrueHeading(first.Edge.DepartureBearing))
        );

    /// <summary>
    /// <paramref name="route"/> with the leg from the aircraft to its start node in front, as the router's own route had one; without it
    /// when <see cref="TaxiApproachLeg.Prepend"/> refuses the leg for the way this route leaves that node.
    /// </summary>
    private static TaxiRoute FromWhereItStands(AircraftState aircraft, AirportGroundLayout layout, TaxiRoute route) =>
        TaxiApproachLeg.Prepend(layout, aircraft.Position, aircraft.TrueHeading, route, AircraftLength.ResolveFt(aircraft.AircraftType));

    /// <summary>
    /// The cheapest route between <paramref name="ends"/> with the costs of <paramref name="binding"/>; null when there is none, or when
    /// the aircraft, with a move it may not start with, would turn about to set out on it.
    /// </summary>
    private static TaxiRoute? WithTheCostsOf(
        List<FlowStretch> binding,
        AircraftState aircraft,
        AirportGroundLayout layout,
        (int Start, int Goal, (int From, int To)? NotFirst) ends
    )
    {
        AircraftCategory category = AircraftCategorization.Categorize(aircraft.AircraftType);
        var request = new NearestGoalRequest(
            new HashSet<int> { ends.Goal },
            ends.NotFirst,
            null,
            NearestGoalRequest.NoForbiddenMoves,
            [.. binding.Select(stretch => stretch.Costed)]
        );
        WakeTurbulenceData.WakeClass wakeClass = WakeTurbulenceData.WakeClassForType(aircraft.AircraftType, category);
        TaxiRoute? route = TaxiPathfinder.FindRouteToNearestGoal(layout, ends.Start, category, wakeClass, request)?.Route;
        return ((ends.NotFirst is not null) && TurnsAbout(aircraft, route)) ? null : route;
    }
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
}
