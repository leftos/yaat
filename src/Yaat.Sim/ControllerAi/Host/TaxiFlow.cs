using System.Runtime.CompilerServices;
using Microsoft.Extensions.Logging;
using Yaat.Sim.ControllerAi.Knowledge;
using Yaat.Sim.ControllerAi.Rules;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Data.Airport.Pathfinding;
using Yaat.Sim.Phases;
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
    /// The first route choice for <paramref name="aircraft"/>: the way ahead (<see cref="AheadOffTheRunway"/>) where the facility keeps an
    /// arrival off its runway to one (<see cref="FacilityOps.SetOutAheadOff"/>), else the way with the flow (<see cref="WithTheFlow"/>).
    /// Where the facility crosses no runway off a side (<see cref="FacilityOps.CrossesNoRunwayOff"/>), that route ends across that runway
    /// and it drives onto a runway's bar, the way round (<see cref="RoundTheRunways"/>) replaces it.
    /// </summary>
    /// <param name="scope">The rule evaluation, whose runway in use sets the flow.</param>
    /// <param name="aircraft">The aircraft that is to taxi.</param>
    /// <param name="layout">The ground it stands on.</param>
    /// <param name="routers">The router's own route for it; null when there is none.</param>
    /// <returns>The route; null when the router has none.</returns>
    public static TaxiRoute? FirstChoice(AiRuleScope scope, AircraftState aircraft, AirportGroundLayout layout, TaxiRoute? routers) =>
        FirstChoice(scope, aircraft, layout, routers, ArrivalSides.Of(FacilityOpsDatabase.For(layout.AirportId)));

    /// <summary>The first route choice with the runway sides of <paramref name="sides"/> for those of the facility's file.</summary>
    /// <param name="scope">The rule evaluation, whose runway in use sets the flow.</param>
    /// <param name="aircraft">The aircraft that is to taxi.</param>
    /// <param name="layout">The ground it stands on.</param>
    /// <param name="routers">The router's own route for it; null when there is none.</param>
    /// <param name="sides">The runway sides an arrival just off them is handled differently from.</param>
    /// <returns>The route; null when the router has none.</returns>
    internal static TaxiRoute? FirstChoice(
        AiRuleScope scope,
        AircraftState aircraft,
        AirportGroundLayout layout,
        TaxiRoute? routers,
        ArrivalSides sides
    )
    {
        if (routers is not { Segments.Count: > 0 })
        {
            return routers;
        }

        bool keptAhead = sides.SetOutAheadOff.Any(off => StandsOff(scope, aircraft, layout, off));
        TaxiRoute usual = (keptAhead ? AheadOffTheRunway(scope, aircraft, layout, routers) : null) ?? WithTheFlow(scope, aircraft, layout, routers);
        bool crossesNone = CrossesNoRunwayTo(scope, aircraft, layout, usual, sides);
        return (crossesNone ? RoundTheRunways(scope, aircraft, layout, routers, usual) : null) ?? usual;
    }

    /// <summary>
    /// Whether a reroute in place of <paramref name="earlier"/> may drive onto no runway's hold-short bar: the aircraft stands off a side
    /// the facility crosses no runway from, <paramref name="earlier"/> ends across that runway, and it drives onto none itself. One that
    /// had to cross, no way round having been found, leaves its reroute free.
    /// </summary>
    /// <param name="scope">The rule evaluation it is asked in.</param>
    /// <param name="aircraft">The aircraft that is to taxi.</param>
    /// <param name="layout">The ground it stands on.</param>
    /// <param name="earlier">The route the reroute replaces.</param>
    /// <returns>Whether the reroute is held to the rule.</returns>
    internal static bool KeepsOffTheRunways(AiRuleScope scope, AircraftState aircraft, AirportGroundLayout layout, TaxiRoute earlier) =>
        (earlier.Segments.Count > 0)
        && CrossesNoRunwayTo(scope, aircraft, layout, earlier, ArrivalSides.Of(FacilityOpsDatabase.For(layout.AirportId)))
        && !DrivesOntoABar(layout, earlier);

    /// <summary>Whether <paramref name="route"/> drives onto a runway's hold-short bar.</summary>
    /// <param name="layout">The ground it runs over.</param>
    /// <param name="route">The route.</param>
    /// <returns>Whether it does.</returns>
    internal static bool DrivesOntoABar(AirportGroundLayout layout, TaxiRoute route) =>
        route.Segments.Exists(segment => IsBar(layout, segment.ToNodeId));

    /// <summary>Whether <paramref name="route"/> ends across a runway the aircraft stands off and crosses no runway from.</summary>
    private static bool CrossesNoRunwayTo(
        AiRuleScope scope,
        AircraftState aircraft,
        AirportGroundLayout layout,
        TaxiRoute route,
        ArrivalSides sides
    ) => sides.CrossesNoRunwayOff.Any(off => StandsOff(scope, aircraft, layout, off) && EndsAcross(scope, layout, off, route));

    /// <summary>
    /// Whether <paramref name="aircraft"/> has just left the runway of <paramref name="off"/> as an arrival and stands on its side of the
    /// centreline: one that left to the other side may have its stand back across the runway, and every way ahead leads round the field.
    /// </summary>
    private static bool StandsOff(AiRuleScope scope, AircraftState aircraft, AirportGroundLayout layout, RunwaySide off) =>
        AgainstFlowStretch.IsSameEnd(off.Runway, RunwayLeft(aircraft)) && (LiesOnSide(scope, layout, off, aircraft.Position) == true);

    /// <summary>
    /// Whether <paramref name="route"/> ends across the runway of <paramref name="off"/> from its side: a stand on that side is reached by
    /// the usual way even where it crosses another runway.
    /// </summary>
    private static bool EndsAcross(AiRuleScope scope, AirportGroundLayout layout, RunwaySide off, TaxiRoute route) =>
        layout.Nodes.TryGetValue(route.Segments[^1].ToNodeId, out GroundNode? goal) && (LiesOnSide(scope, layout, off, goal.Position) == false);

    /// <summary>
    /// Whether <paramref name="point"/> is on the side of <paramref name="off"/> of its runway's centreline; null for a runway the airport
    /// does not have.
    /// </summary>
    private static bool? LiesOnSide(AiRuleScope scope, AirportGroundLayout layout, RunwaySide off, LatLon point)
    {
        if (scope.Tick.NavDb.GetRunway(layout.AirportId, off.Runway) is not { } runway)
        {
            return null;
        }

        var end = new LatLon(runway.ThresholdLatitude, runway.ThresholdLongitude);
        double rightNm = GeoMath.SignedCrossTrackDistanceNm(point, end, runway.TrueHeading);
        return (off.Side == ExitSide.Right) == (rightNm > 0.0);
    }

    /// <summary>
    /// The runway end <paramref name="aircraft"/> has just left as an arrival, while it still stands where it stopped off it; null once it
    /// has been taxied on, and for any other aircraft.
    /// </summary>
    private static string? RunwayLeft(AircraftState aircraft) => (aircraft.Phases?.CurrentPhase as HoldingAfterExitPhase)?.RunwayId;

    /// <summary>
    /// The cheapest route to the stand, spot or helipad <paramref name="routers"/> ends at that does not make its first move, with the cost
    /// of the stretches that bind the aircraft; null when <paramref name="routers"/> does not turn the aircraft about, and when every other
    /// route does too.
    /// </summary>
    private static TaxiRoute? AheadOffTheRunway(AiRuleScope scope, AircraftState aircraft, AirportGroundLayout layout, TaxiRoute routers)
    {
        int goal = routers.Segments[^1].ToNodeId;
        if (
            !SearchStart.TurnsAbout(aircraft, layout, routers)
            || !layout.Nodes.TryGetValue(goal, out GroundNode? end)
            || !AgainstFlowStretch.EndsAnArrival(end)
        )
        {
            return null;
        }

        TaxiRouteSegment first = SearchStart.FirstOnTheMap(layout, routers)!;
        SearchStart ahead = AheadStart(aircraft, layout, routers, first);
        List<FlowStretch> binding = Binding(scope, layout, first.Edge.Edge, end);
        TaxiRoute? route = ahead.Search(aircraft, layout, WithTheCostsOf(binding, goal));
        if (route is null)
        {
            Log.NoRouteAhead(aircraft.Callsign, ahead.NodeId, goal);
        }
        else
        {
            Log.SetsOutAhead(aircraft.Callsign, ahead.NodeId, goal);
        }

        return route;
    }

    /// <summary>
    /// Where a search for a way ahead sets out. An arrival stops beside a map node, not in mid-edge, and then nothing holds the start to
    /// one way: where <paramref name="routers"/> turns it about, its first move is the one not to make.
    /// </summary>
    private static SearchStart AheadStart(AircraftState aircraft, AirportGroundLayout layout, TaxiRoute routers, TaxiRouteSegment first)
    {
        var start = SearchStart.From(aircraft, layout, routers, first);
        if (!SearchStart.TurnsAbout(aircraft, layout, routers))
        {
            return start;
        }

        return start with
        {
            NotFirst = start.NotFirst ?? (first.FromNodeId, first.ToNodeId),
        };
    }

    /// <summary>
    /// The cheapest route to the stand, spot or helipad <paramref name="usual"/> ends at that drives onto no runway's hold-short bar, from
    /// the start and with the costs of <see cref="AheadOffTheRunway"/>; null when <paramref name="usual"/> drives onto none or does not end
    /// an arrival's taxi, and when there is no such way.
    /// </summary>
    private static TaxiRoute? RoundTheRunways(
        AiRuleScope scope,
        AircraftState aircraft,
        AirportGroundLayout layout,
        TaxiRoute routers,
        TaxiRoute usual
    )
    {
        int goal = usual.Segments[^1].ToNodeId;
        if (!DrivesOntoABar(layout, usual) || !layout.Nodes.TryGetValue(goal, out GroundNode? end) || !AgainstFlowStretch.EndsAnArrival(end))
        {
            return null;
        }

        TaxiRouteSegment first = SearchStart.FirstOnTheMap(layout, routers)!;
        SearchStart start = AheadStart(aircraft, layout, routers, first);
        List<FlowStretch> binding = Binding(scope, layout, first.Edge.Edge, end);
        NearestGoalRequest request = WithTheCostsOf(binding, goal) with { ForbiddenMoves = MovesOntoABar(layout) };
        TaxiRoute? round = start.Search(aircraft, layout, request);
        if (round is null)
        {
            Log.NoWayRoundTheRunways(aircraft.Callsign, start.NodeId, goal);
        }
        else
        {
            Log.GoesRoundTheRunways(aircraft.Callsign, start.NodeId, goal);
        }

        return round;
    }

    private static bool IsBar(AirportGroundLayout layout, int nodeId) =>
        layout.Nodes.TryGetValue(nodeId, out GroundNode? node) && (node.Type == GroundNodeType.RunwayHoldShort);

    /// <summary>Every move on <paramref name="layout"/> that ends on a runway's hold-short bar.</summary>
    /// <param name="layout">The ground.</param>
    /// <returns>The moves.</returns>
    internal static HashSet<(int From, int To)> MovesOntoABar(AirportGroundLayout layout) =>
        [
            .. layout
                .Nodes.Values.Where(node => node.Type == GroundNodeType.RunwayHoldShort)
                .SelectMany(bar => bar.Edges.Select(edge => (From: edge.OtherNode(bar).Id, To: bar.Id))),
        ];

    /// <summary>
    /// <paramref name="routers"/>, unless it drives a stretch against the flow that binds the aircraft; then the cheapest route between
    /// its ends on the map with the cost of those stretches added, from where <see cref="SearchStart"/> puts it. <paramref name="routers"/>
    /// is kept when that search finds none, and when the route it finds would turn an aircraft about that the router's does not (a stand's
    /// tug turns it, so an aircraft on one is exempt).
    /// </summary>
    /// <param name="scope">The rule evaluation, whose runway in use sets the flow.</param>
    /// <param name="aircraft">The aircraft that is to taxi.</param>
    /// <param name="layout">The ground it stands on.</param>
    /// <param name="routers">The router's own route for it.</param>
    /// <returns>The route.</returns>
    private static TaxiRoute WithTheFlow(AiRuleScope scope, AircraftState aircraft, AirportGroundLayout layout, TaxiRoute routers)
    {
        IReadOnlyList<FlowStretch> stretches = StretchesOf(layout);
        if (!stretches.Any(stretch => Drives(routers, stretch)))
        {
            return routers;
        }

        TaxiRouteSegment first = SearchStart.FirstOnTheMap(layout, routers)!;
        int goal = routers.Segments[^1].ToNodeId;
        List<FlowStretch> binding = Binding(scope, layout, first.Edge.Edge, layout.Nodes[goal]);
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
            if (MovesBetween(layout, stretch.Taxiway, stretch.From, stretch.To) is { Count: > 0 } moves)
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
    /// <param name="layout">The ground it is on.</param>
    /// <param name="taxiway">The taxiway.</param>
    /// <param name="from">The taxiway that bounds the moves where they start.</param>
    /// <param name="to">The taxiway that bounds them where they end.</param>
    /// <returns>The moves, in the order driven from the one to the other.</returns>
    internal static List<(int From, int To)>? MovesBetween(AirportGroundLayout layout, string taxiway, string from, string to) =>
        ((layout.FindIntersectionNode(taxiway, from) is { } start) && (layout.FindIntersectionNode(taxiway, to) is { } end))
            ? AlongTheCentreline(start, end, taxiway)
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
    /// The stretches of a runway in use whose scope covers the aircraft's route to <paramref name="goal"/>, less those that let an aircraft
    /// starting on <paramref name="firstEdge"/> drive them.
    /// </summary>
    private static List<FlowStretch> Binding(AiRuleScope scope, AirportGroundLayout layout, IGroundEdge firstEdge, GroundNode goal)
    {
        if (scope.Tick.RunwayInUse.For(layout.AirportId, scope.Tick, scope.Position.PositionId) is not { } decision)
        {
            return [];
        }

        HashSet<string> inUse = [.. decision.DepartureRunways.Concat(decision.ArrivalRunways).Select(RunwayIdentifier.NormalizeDesignator)];
        return
        [
            .. StretchesOf(layout)
                .Where(stretch =>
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

/// <summary>The runway sides of a facility's file that change the first route choice of an arrival just off them.</summary>
/// <param name="SetOutAheadOff">The sides it is not turned about from (<see cref="FacilityOps.SetOutAheadOff"/>).</param>
/// <param name="CrossesNoRunwayOff">The sides it crosses no runway from to a stand across it (<see cref="FacilityOps.CrossesNoRunwayOff"/>).</param>
internal sealed record ArrivalSides(IReadOnlyList<RunwaySide> SetOutAheadOff, IReadOnlyList<SourcedRunwaySide> CrossesNoRunwayOff)
{
    /// <summary>The sides of <paramref name="ops"/>; none for an airport with no facility knowledge.</summary>
    /// <param name="ops">The facility's knowledge, or null.</param>
    /// <returns>The sides.</returns>
    public static ArrivalSides Of(FacilityOps? ops) => new(ops?.SetOutAheadOff ?? [], ops?.CrossesNoRunwayOff ?? []);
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
        Message = "{Callsign}: the router's route turns it about off its runway; it sets out ahead from node {Start} to node {Goal}"
    )]
    internal static partial void SetsOutAhead(this ILogger logger, string callsign, int start, int goal);

    [LoggerMessage(
        Level = LogLevel.Debug,
        Message = "{Callsign}: the router's route turns it about off its runway, and no other route from node {Start} to node {Goal} "
            + "sets out ahead"
    )]
    internal static partial void NoRouteAhead(this ILogger logger, string callsign, int start, int goal);

    [LoggerMessage(Level = LogLevel.Debug, Message = "{Callsign}: it crosses no runway; it goes round from node {Start} to node {Goal}")]
    internal static partial void GoesRoundTheRunways(this ILogger logger, string callsign, int start, int goal);

    [LoggerMessage(
        Level = LogLevel.Debug,
        Message = "{Callsign}: no route from node {Start} to node {Goal} keeps off every runway's bar; the one that drives onto one is kept"
    )]
    internal static partial void NoWayRoundTheRunways(this ILogger logger, string callsign, int start, int goal);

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
