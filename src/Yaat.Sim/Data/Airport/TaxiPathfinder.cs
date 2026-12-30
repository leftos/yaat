using System.Collections.Frozen;
using Microsoft.Extensions.Logging;
using Yaat.Sim.Data.Airport.Pathfinding;

namespace Yaat.Sim.Data.Airport;

/// <summary>
/// What <see cref="TaxiPathfinder.FindRouteToNearestGoal"/> searches for: the goal nodes, and the moves and arrivals the route is
/// held to.
/// </summary>
/// <param name="GoalNodeIds">The goal nodes; ids not in the layout are ignored.</param>
/// <param name="ForbiddenFirstMove">
/// A directed move <c>(fromId, toId)</c> the route never starts with (<see cref="SearchContext.ForbiddenFirstMove"/>); null for none.
/// </param>
/// <param name="OnwardEdges">
/// The edge out of each goal the route must be able to turn onto where it stops (<see cref="GoalOnwardEdges"/>); null to stop at
/// the first goal reached on any arrival.
/// </param>
/// <param name="ForbiddenMoves">Directed moves <c>(fromId, toId)</c> the route never takes, anywhere along it.</param>
/// <param name="CostedStretches">The stretches the route pays extra for each time it enters them.</param>
public sealed record NearestGoalRequest(
    IReadOnlySet<int> GoalNodeIds,
    (int From, int To)? ForbiddenFirstMove,
    GoalOnwardEdges? OnwardEdges,
    IReadOnlySet<(int From, int To)> ForbiddenMoves,
    IReadOnlyList<CostedStretch> CostedStretches
)
{
    /// <summary>No move forbidden: one shared empty set, read-only.</summary>
    public static readonly IReadOnlySet<(int From, int To)> NoForbiddenMoves = FrozenSet<(int From, int To)>.Empty;

    /// <summary>No stretch costs extra: one shared empty list.</summary>
    public static readonly IReadOnlyList<CostedStretch> NoCostedStretches = [];

    /// <summary>The cheapest of <paramref name="goalNodeIds"/>, reached on any arrival, no move forbidden and no stretch costed.</summary>
    public static NearestGoalRequest To(IReadOnlySet<int> goalNodeIds) => new(goalNodeIds, null, null, NoForbiddenMoves, NoCostedStretches);
}

/// <summary>
/// Taxi pathfinder. Auto-route methods (<see cref="FindRoute"/>, <see cref="FindRoutes"/>) are
/// implemented with the A* <see cref="AutoRouter"/>. <see cref="ResolveExplicitPath"/> is implemented
/// with <see cref="SegmentExpander"/>. All methods are stateless; production code calls them directly.
/// </summary>
public static class TaxiPathfinder
{
    private static readonly ILogger Log = SimLog.CreateLogger("TaxiPathfinder");

    /// <summary>
    /// How far ahead a bare <c>TAXI &lt;rwy&gt;</c> (no taxiways named) may carry an aircraft to reach that
    /// runway's hold-short bar: a straight run along the taxiway it already occupies. Anything farther, or
    /// anything needing a turn onto another taxiway, is a route the controller has to give.
    /// </summary>
    public const double AdjacentRunwayHoldShortMaxFt = 600.0;

    /// <summary>
    /// Within this distance of a bar the aircraft is treated as standing at it — a scenario spawn or a
    /// creep-to-stop lands a few dozen feet short of, or just past, the painted line, and a bare
    /// <c>TAXI &lt;rwy&gt;</c> there means "hold where you are", not "back up to the bar".
    /// </summary>
    public const double AtRunwayHoldShortRadiusFt = 100.0;

    /// <summary>Slack beyond the runway's paved half-width before a position counts as on the runway.</summary>
    private const double RunwayPavementMarginFt = 25.0;

    /// <summary>
    /// Resolve a controller-specified taxi route from a sequence of taxiway names.
    /// Handles runway crossings, explicit hold-shorts, and variant resolution
    /// (e.g., W → W1 auto-extension when the destination runway is set).
    /// Returns null when the path cannot be resolved; <paramref name="failure"/> then carries the
    /// structured reason (kind, offending taxiway, human message) so a command handler can react to
    /// <em>why</em> — e.g. drop a gate-adjacent lead-out lane the graph cannot reach — instead of
    /// pattern-matching the message.
    /// </summary>
    public static TaxiRoute? ResolveExplicitPathDetailed(
        AirportGroundLayout layout,
        int fromNodeId,
        List<string> taxiwayNames,
        out PathfindingFailure? failure,
        ExplicitPathOptions options,
        AircraftCategory category,
        WakeTurbulenceData.WakeClass wakeClass
    )
    {
        // Route the resolved destination hint node through the channel that matches its node
        // TYPE. A spot ($) must resolve via FindSpotNodeByName (the destinationSpot channel), not
        // FindParkingByName (the destinationParking channel) — passing a spot's name as parking
        // resolves to null, leaving ctx.Destination.TargetNodeId null and defeating the
        // destination-aware terminus routing in SegmentExpander (the route then walks to the
        // taxiway terminus and U-turns back to the spot).
        GroundNode? hint = options.DestinationHintNode;
        string? destParking = null;
        string? destSpot = null;
        int? destNodeId = null;
        switch (hint?.Type)
        {
            case GroundNodeType.Spot:
                destSpot = hint.Name;
                break;
            case GroundNodeType.Parking or GroundNodeType.Helipad:
                destParking = hint.Name;
                break;
            case not null:
                destNodeId = hint.Id;
                break;
        }

        SearchContext ctx = SearchContext.Compile(
            layout,
            fromNodeId,
            waypointSequence: taxiwayNames,
            destinationRunway: options.DestinationRunway,
            destinationParking: destParking,
            destinationSpot: destSpot,
            destinationNodeId: destNodeId,
            explicitHoldShorts: options.ExplicitHoldShorts,
            category: category,
            wakeClass: wakeClass,
            preference: null,
            diagnosticLog: options.DiagnosticLog,
            waypointTurnHints: options.PathTurnHints,
            startHeadingTrue: options.StartHeadingTrue,
            startPose: options.StartPose,
            aircraftLengthFt: options.AircraftLengthFt
        ) with
        {
            OccupiedTaxiway = options.OccupiedTaxiway,
            ImpliedLeadTaxiway = options.ImpliedLeadTaxiway,
        };

        (TaxiRoute? route, failure) = SegmentExpander.Run(ctx);
        return failure is null ? HoldShortOfNoDestinationTerminus(layout, route, ctx) : null;
    }

    /// <summary>
    /// A clearance with no destination whose route stops where it meets its last taxiway (OAK <c>TAXI B</c> given on C,
    /// <c>TAXI C B</c>) ends held short of that taxiway, never on the junction node: an aircraft never stops inside an
    /// intersection. The route is cut before the first node on that taxiway and ends with a
    /// <see cref="HoldShortReason.RouteIncomplete"/> hold of it (<see cref="Commands.GroundCommandHandler.HoldShortBeforeTaxiway"/>),
    /// placed on the taxiway setback once the aircraft's length is known. Every consumer of the explicit resolve sees the
    /// cut: the issued TAXI and the client's route previews alike. Any other route is returned as it stands.
    /// </summary>
    private static TaxiRoute? HoldShortOfNoDestinationTerminus(AirportGroundLayout layout, TaxiRoute? route, SearchContext ctx)
    {
        if ((route is null) || (SegmentExpander.NoDestinationTerminusTaxiway(route, ctx) is not { } terminus))
        {
            return route;
        }

        string advisory = SegmentExpander.NoDestinationTerminusAdvisory(terminus);
        int fromIndex = TerminusJunctionRunStart(route, terminus);
        var cut = new Commands.GroundCommandHandler.TaxiwayCut(terminus, _ => advisory, EndsNoDestinationRoute: true);
        if (Commands.GroundCommandHandler.HoldShortBeforeTaxiway(route, layout, fromIndex, cut) is { } held)
        {
            if (Commands.GroundCommandHandler.CutLandsOnStartBar(route, layout, held.Segments.Count))
            {
                MarkStartBarEndsRoute(held);
            }

            return held;
        }

        // Nothing is left to taxi before the junction: the route stands as resolved, with no hold to carry the advisory.
        if (Log.IsEnabled(LogLevel.Debug))
        {
            Log.TaxiPathfinderNoDestinationCutBeforeFrom(terminus, route.Segments.FirstOrDefault()?.FromNodeId);
        }
        route.Warnings.Remove(advisory);
        if (Commands.GroundCommandHandler.CutLandsOnStartBar(route, layout, route.Segments.Count))
        {
            MarkStartBarEndsRoute(route);
        }

        return route;
    }

    /// <summary>
    /// Marks the hold on <paramref name="route"/>'s start node, a runway crossing bar ending the destination-less route, so
    /// auto-cross leaves it held.
    /// </summary>
    private static void MarkStartBarEndsRoute(TaxiRoute route)
    {
        if ((route.Segments.Count == 0) || (route.GetHoldShortAt(route.Segments[0].FromNodeId) is not { } startBar))
        {
            return;
        }

        if (startBar.Reason == HoldShortReason.RunwayCrossing)
        {
            startBar.EndsNoDestinationRoute = true;
        }
    }

    /// <summary>
    /// The index of the segment that reaches the junction <paramref name="route"/> ends at: the end node and the run of route
    /// nodes before it that touch <paramref name="terminus"/> (its fillet tangents) make that junction, and the segment
    /// leaving the last node before them reaches it. The cut goes before this junction, never before an earlier one with the
    /// same taxiway that the route runs past.
    /// </summary>
    public static int TerminusJunctionRunStart(TaxiRoute route, string terminus)
    {
        int index = route.Segments.Count - 1;
        while ((index > 0) && route.Segments[index].Edge.FromNode.Edges.Any(e => e.MatchesTaxiway(terminus)))
        {
            index--;
        }

        return index;
    }

    /// <summary>
    /// Message-only form of <see cref="ResolveExplicitPathDetailed"/> for callers that just echo the
    /// failure; <paramref name="failReason"/> is the failure's human-readable message, or null on success.
    /// </summary>
    public static TaxiRoute? ResolveExplicitPath(
        AirportGroundLayout layout,
        int fromNodeId,
        List<string> taxiwayNames,
        out string? failReason,
        ExplicitPathOptions options,
        TaxiClass taxiClass
    )
    {
        TaxiRoute? route = ResolveExplicitPathDetailed(
            layout,
            fromNodeId,
            taxiwayNames,
            out PathfindingFailure? failure,
            options,
            taxiClass.Category,
            taxiClass.Wake
        );
        failReason = failure?.HumanMessage;
        return route;
    }

    /// <summary>
    /// Find the single best route between two nodes using the FewestTurns strategy.
    /// Returns null when no route exists in the graph.
    /// </summary>
    public static TaxiRoute? FindRoute(
        AirportGroundLayout layout,
        int fromNodeId,
        int toNodeId,
        AircraftCategory category,
        WakeTurbulenceData.WakeClass wakeClass
    )
    {
        SearchContext ctx = BuildNodeContext(layout, fromNodeId, toNodeId, RoutePreference.FewestTurns, null, category, wakeClass);
        (TaxiRoute? route, PathfindingFailure? _) = RunWithAvoidance(ctx, c => AutoRouter.Run(c));
        return route;
    }

    /// <summary>
    /// The route from <paramref name="fromNodeId"/> to whichever of <paramref name="goalNodeIds"/> is cheapest to reach, found
    /// in one A* pass (<see cref="AutoRouter.RunToGoals"/>) under the context, cost model and two avoidance passes of
    /// <see cref="FindRoute"/>, and materialised as <see cref="FindRoute"/> would materialise a route to the goal it reached.
    /// </summary>
    /// <param name="layout">The airport ground layout.</param>
    /// <param name="fromNodeId">The node the route starts at.</param>
    /// <param name="category">The aircraft's performance category, for geometric admissibility and costs.</param>
    /// <param name="wakeClass">The aircraft's wake-turbulence class.</param>
    /// <param name="request">The goal nodes, and the moves and arrivals the route is held to.</param>
    /// <returns>
    /// The goal reached and the route to it — no segments when the start is itself a goal — or null when the goal set is
    /// empty, the start is not in the layout, or no goal is reachable.
    /// </returns>
    public static GoalRoute? FindRouteToNearestGoal(
        AirportGroundLayout layout,
        int fromNodeId,
        AircraftCategory category,
        WakeTurbulenceData.WakeClass wakeClass,
        NearestGoalRequest request
    )
    {
        List<GroundNode> goals = [.. request.GoalNodeIds.Order().Where(layout.Nodes.ContainsKey).Select(id => layout.Nodes[id])];
        if (goals.Count == 0)
        {
            return null;
        }

        // Compiled against goals[0] only because a node context names one destination: the goal-set search reads the goal
        // list, and re-targets the context at the goal it reached before materialising the route.
        SearchContext ctx = BuildNodeContext(layout, fromNodeId, goals[0].Id, RoutePreference.FewestTurns, null, category, wakeClass) with
        {
            ForbiddenFirstMove = request.ForbiddenFirstMove,
            CostedStretches = request.CostedStretches,
        };
        (GoalRoute? route, PathfindingFailure? _) = RunWithAvoidance(
            ctx,
            c => AutoRouter.RunToGoals(c, goals, request.OnwardEdges, request.ForbiddenMoves)
        );
        return route;
    }

    /// <summary>
    /// The graph route between two nodes that stays inside the ramp: ramp taxilanes, RAMP and unnamed pavement, with at
    /// most one of the airport's one-way lanes implied, never a runway holding position
    /// (<see cref="SegmentExpander.FindRampConfinedRoute"/>). Null when there is none.
    /// </summary>
    public static TaxiRoute? FindRampConfinedRoute(
        AirportGroundLayout layout,
        int fromNodeId,
        int toNodeId,
        AircraftCategory category,
        WakeTurbulenceData.WakeClass wakeClass
    ) =>
        SegmentExpander.FindRampConfinedRoute(BuildNodeContext(layout, fromNodeId, toNodeId, RoutePreference.FewestTurns, null, category, wakeClass));

    /// <summary>
    /// Find an auto-route from <paramref name="startNode"/> toward <paramref name="runwayId"/>,
    /// materialized as a runway destination so the route ends at the first destination hold-short
    /// encountered rather than crossing the runway to a far-side target node.
    /// </summary>
    public static TaxiRoute? FindRunwayRoute(
        AirportGroundLayout layout,
        GroundNode startNode,
        string runwayId,
        AircraftCategory category,
        WakeTurbulenceData.WakeClass wakeClass
    )
    {
        List<GroundNode> holdShortNodes = layout.GetRunwayHoldShortNodes(runwayId);
        if (holdShortNodes.Count == 0)
        {
            return null;
        }

        SearchContext runwayContext = CompileRunwayDestinationContext(layout, startNode, runwayId, category, wakeClass, startPose: null);

        // The shadow test's route to each bar it searched, kept for this call only, so the candidate loop never searches a
        // bar twice.
        var shadowRoutes = new Dictionary<int, TaxiRoute?>();
        Func<GroundNode, bool>? ShadowTest() =>
            LineupBarShadowTest(layout, startNode.Id, runwayId, new TaxiClass(category, wakeClass), unreachableIsShadowed: true, shadowRoutes);
        List<GroundNode> candidates =
            RouteMaterialiser.OrderFullLengthLineupBars(layout.AirportId, runwayId, startNode.Position, holdShortNodes, ShadowTest)
            ?? [.. holdShortNodes.OrderBy(n => GeoMath.DistanceNm(startNode.Position, n.Position))];

        // Already at the full-length bar on its own side: hold there, as a bare TAXI <rwy> from a bar does.
        if ((candidates.Count > 0) && (candidates[0].Id == startNode.Id))
        {
            return HoldAtBarRoute(startNode, runwayId);
        }

        TaxiRoute? fallbackRoute = null;

        // Every candidate search goes through SearchCandidateRoute, so the shadow store's search counter sees it.
        foreach (GroundNode? targetHs in candidates)
        {
            TaxiRoute? routeToTarget = shadowRoutes.TryGetValue(targetHs.Id, out TaxiRoute? searched)
                ? searched
                : SearchCandidateRoute(layout, startNode.Id, targetHs.Id, category, wakeClass);
            if (routeToTarget is null)
            {
                continue;
            }

            TaxiRoute route = RouteMaterialiser.Materialise([.. routeToTarget.Segments.Select(static s => s.Edge)], runwayContext, []);
            fallbackRoute ??= route;
            if ((EndsAtDestinationRunwayHoldShort(route, layout, runwayId)) && (!TraversesDestinationRunwaySurface(route, runwayId)))
            {
                return route;
            }
        }

        return fallbackRoute;
    }

    /// <summary>The taxi route from a start to a candidate bar the shadow test did not search, counted as a route search.</summary>
    private static TaxiRoute? SearchCandidateRoute(
        AirportGroundLayout layout,
        int startNodeId,
        int barId,
        AircraftCategory category,
        WakeTurbulenceData.WakeClass wakeClass
    )
    {
        LineupBarShadowCache.CountRouteSearch();
        return FindRoute(layout, startNodeId, barId, category, wakeClass);
    }

    /// <summary>
    /// The shadow test <see cref="RouteMaterialiser.OrderFullLengthLineupBars"/> takes for a start on the ground graph: a
    /// bar is shadowed when the shortest taxi route from <paramref name="fromNodeId"/> to it (<see cref="FindRoute"/>)
    /// passes through another of <paramref name="runwayId"/>'s hold-short nodes first, the start node included. A bar
    /// with no route counts as shadowed when <paramref name="unreachableIsShadowed"/> (a ground taxi cannot reach it,
    /// so it ranks last) and as clear otherwise (an air taxi needs no ground route). Each bar's result is cached per
    /// layout (<see cref="LineupBarShadowCache"/>). Null when the start node is not in <paramref name="layout"/>.
    /// </summary>
    /// <param name="routes">
    /// When given, receives the route each searched bar's result came from (null for a bar with no route), keyed by bar
    /// node id; a result read from the cache adds nothing. The cache keeps only the results.
    /// </param>
    public static Func<GroundNode, bool>? LineupBarShadowTest(
        AirportGroundLayout layout,
        int fromNodeId,
        string runwayId,
        TaxiClass taxiClass,
        bool unreachableIsShadowed,
        Dictionary<int, TaxiRoute?>? routes
    )
    {
        if (!layout.Nodes.ContainsKey(fromNodeId))
        {
            return null;
        }

        var key = new LineupBarShadowCache.Key(fromNodeId, runwayId, taxiClass.Category, taxiClass.Wake);
        return bar => RanksAsShadowed(LineupBarShadowCache.Reach(layout, key, bar.Id, routes), unreachableIsShadowed);
    }

    /// <summary>
    /// Whether a bar whose route from the start finds <paramref name="reach"/> ranks with the shadowed bars: a shadowed
    /// bar always does, an unreachable one when <paramref name="unreachableIsShadowed"/> (<see cref="LineupBarShadowTest"/>).
    /// </summary>
    public static bool RanksAsShadowed(LineupBarReach reach, bool unreachableIsShadowed) =>
        reach switch
        {
            LineupBarReach.Shadowed => true,
            LineupBarReach.Unreachable => unreachableIsShadowed,
            _ => false,
        };

    /// <summary>What the shortest taxi route from a start to a runway bar finds on the way (<see cref="LineupBarShadowTest"/>).</summary>
    public enum LineupBarReach
    {
        /// <summary>The route meets none of the runway's other bars, or the bar is the start.</summary>
        Clear,

        /// <summary>The route meets another of the runway's bars first.</summary>
        Shadowed,

        /// <summary>There is no taxi route to the bar.</summary>
        Unreachable,
    }

    private static LineupBarReach SearchLineupBarReach(
        AirportGroundLayout layout,
        LineupBarShadowCache.Key key,
        int barId,
        Dictionary<int, TaxiRoute?>? routes
    )
    {
        if (barId == key.StartNodeId)
        {
            return LineupBarReach.Clear;
        }

        LineupBarShadowCache.CountRouteSearch();
        TaxiRoute? route = FindRoute(layout, key.StartNodeId, barId, key.Category, key.WakeClass);
        routes?[barId] = route;
        if (route is null)
        {
            return LineupBarReach.Unreachable;
        }

        return route.Segments.Any(s => (s.FromNodeId != barId) && IsRunwayBar(layout, s.FromNodeId, key.RunwayId))
            ? LineupBarReach.Shadowed
            : LineupBarReach.Clear;
    }

    /// <summary>
    /// The results of <see cref="LineupBarShadowTest"/>, per layout instance, keyed by start node, runway, category and wake
    /// class, each holding every bar's result searched so far. A layout's graph never changes, so a result is a pure
    /// function of its key; the most recent <see cref="Capacity"/> keys per layout are kept, the least recently used
    /// evicted first. Safe to use from the client's UI thread and the sim at once.
    /// </summary>
    public static class LineupBarShadowCache
    {
        /// <summary>How many keys each layout keeps.</summary>
        public const int Capacity = 256;

        private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<AirportGroundLayout, Store> Stores = [];

        [ThreadStatic]
        private static int _routeSearchesOnThread;

        /// <summary>
        /// How many taxi route searches the shadow test and <see cref="FindRunwayRoute"/>'s candidate loop have run on the
        /// calling thread: a cached result runs none.
        /// </summary>
        public static int RouteSearchesOnThisThread => _routeSearchesOnThread;

        internal readonly record struct Key(int StartNodeId, string RunwayId, AircraftCategory Category, WakeTurbulenceData.WakeClass WakeClass);

        internal static void CountRouteSearch() => _routeSearchesOnThread++;

        internal static LineupBarReach Reach(AirportGroundLayout layout, Key key, int barId, Dictionary<int, TaxiRoute?>? routes)
        {
            Store store = Stores.GetValue(layout, static _ => new Store());
            if (store.TryGet(key, barId, out LineupBarReach cached))
            {
                return cached;
            }

            LineupBarReach reach = SearchLineupBarReach(layout, key, barId, routes);
            store.Set(key, barId, reach);
            return reach;
        }

        private sealed record Entry(Key Key, Dictionary<int, LineupBarReach> Bars);

        private sealed class Store
        {
            private readonly Lock _gate = new();
            private readonly Dictionary<Key, LinkedListNode<Entry>> _entries = [];
            private readonly LinkedList<Entry> _recency = new();

            public bool TryGet(Key key, int barId, out LineupBarReach reach)
            {
                lock (_gate)
                {
                    if (_entries.TryGetValue(key, out LinkedListNode<Entry>? node))
                    {
                        _recency.Remove(node);
                        _recency.AddFirst(node);
                        return node.Value.Bars.TryGetValue(barId, out reach);
                    }

                    reach = LineupBarReach.Clear;
                    return false;
                }
            }

            public void Set(Key key, int barId, LineupBarReach reach)
            {
                lock (_gate)
                {
                    if (!_entries.TryGetValue(key, out LinkedListNode<Entry>? node))
                    {
                        node = _recency.AddFirst(new Entry(key, []));
                        _entries[key] = node;
                        if ((_recency.Count > Capacity) && (_recency.Last is { } oldest))
                        {
                            _recency.RemoveLast();
                            _entries.Remove(oldest.Value.Key);
                        }
                    }

                    node.Value.Bars[barId] = reach;
                }
            }
        }
    }

    /// <summary>
    /// The zero-segment route of an aircraft already at <paramref name="bar"/>: it holds short of
    /// <paramref name="runwayId"/> there.
    /// </summary>
    private static TaxiRoute HoldAtBarRoute(GroundNode bar, string runwayId) =>
        new()
        {
            Segments = [],
            HoldShortPoints =
            [
                new HoldShortPoint
                {
                    NodeId = bar.Id,
                    Reason = HoldShortReason.DestinationRunway,
                    TargetName = runwayId,
                },
            ],
            CurrentSegmentIndex = 0,
        };

    /// <summary>
    /// Whether node <paramref name="nodeId"/> is a bar of <paramref name="runwayId"/> a runway route can end at: never a
    /// runway-edge bar, which a runway route names no runway to use, so it never shadows the full-length bar.
    /// </summary>
    private static bool IsRunwayBar(AirportGroundLayout layout, int nodeId, string runwayId) =>
        (layout.Nodes.TryGetValue(nodeId, out GroundNode? node))
        && (node.Type == GroundNodeType.RunwayHoldShort)
        && (node.RunwayId is { } nodeRunwayId)
        && (nodeRunwayId.Contains(runwayId))
        && AirportGroundLayout.IsUsableEdgeBar(node, []);

    private static bool EndsAtDestinationRunwayHoldShort(TaxiRoute route, AirportGroundLayout layout, string runwayId)
    {
        if (route.Segments.Count == 0)
        {
            return false;
        }

        int finalNodeId = route.Segments[^1].ToNodeId;
        return IsRunwayBar(layout, finalNodeId, runwayId)
            && (route.HoldShortPoints.Any(hs => (hs.NodeId == finalNodeId) && (hs.Reason == HoldShortReason.DestinationRunway)));
    }

    private static bool TraversesDestinationRunwaySurface(TaxiRoute route, string runwayId) =>
        route.Segments.Any(segment => (segment.Edge.Edge.IsRunwayCenterline) && (segment.Edge.Edge.MatchesRunway(runwayId)));

    /// <summary>
    /// Route for a bare <c>TAXI &lt;rwy&gt;</c>: the aircraft is expected to already be at that runway, so the only
    /// acceptable destination is the runway's hold-short bar it is standing at (within
    /// <see cref="AtRunwayHoldShortRadiusFt"/> — a bar behind the aircraft counts only while it is still clear of
    /// the runway pavement), or one a short, turn-free run ahead on the taxiway it occupies — at most
    /// <see cref="AdjacentRunwayHoldShortMaxFt"/>, a single taxiway name, never across any runway, never behind
    /// the aircraft. Candidates are ordered by distance from the <em>aircraft</em>, unlike
    /// <see cref="FindRunwayRoute"/> (TAXIAUTO), which orders by the full-length lineup order:
    /// here the clearance names no route, so the bar in front of the aircraft is the only one it can mean.
    /// Returns null when no bar qualifies; the caller rejects the command instead of guessing a route across the
    /// airport. When the aircraft is already at the bar the route has no segments and a single
    /// <see cref="HoldShortReason.DestinationRunway"/> point on that bar.
    /// </summary>
    public static TaxiRoute? FindAdjacentRunwayRoute(
        AirportGroundLayout layout,
        GroundNode startNode,
        StartPose startPose,
        string runwayId,
        AircraftCategory category,
        WakeTurbulenceData.WakeClass wakeClass
    )
    {
        LatLon position = startPose.MainGear;
        var heading = new TrueHeading(startPose.HeadingTrueDeg);
        List<GroundNode> holdShortNodes = layout.GetRunwayHoldShortNodes(runwayId);
        double atBarNm = AtRunwayHoldShortRadiusFt / GeoMath.FeetPerNm;
        GroundNode? atBar = holdShortNodes
            .Where(n => GeoMath.DistanceNm(position, n.Position) <= atBarNm)
            .Where(n => IsAhead(position, heading, n) || !IsOnRunwayPavement(layout, position, runwayId))
            .MinBy(n => GeoMath.DistanceNm(position, n.Position));
        if (atBar is not null)
        {
            TaxiRoute route = HoldAtBarRoute(atBar, runwayId);
            if (!IsAhead(position, heading, atBar))
            {
                route.Warnings.Add(RouteMaterialiser.AlreadyPastHoldLineWarning(runwayId));
            }

            return route;
        }

        SearchContext runwayContext = CompileRunwayDestinationContext(layout, startNode, runwayId, category, wakeClass, startPose);

        // The start node is the bar itself (the heading-aligned endpoint of the edge the aircraft is on)
        // while the aircraft is still short of it: route from the node behind the aircraft so the
        // navigator drives it up to the bar instead of a degenerate bar-to-bar route.
        if (holdShortNodes.Any(n => n.Id == startNode.Id))
        {
            GroundNode? behind = startNode
                .Edges.Where(e => !e.IsRunwayCenterline)
                .Select(e => e.OtherNode(startNode))
                .Where(n => !IsAhead(position, heading, n))
                .MinBy(n => GeoMath.DistanceNm(position, n.Position));
            return behind is null ? null : TryAdjacentRoute(layout, runwayContext, behind.Id, startNode, runwayId, category, wakeClass);
        }

        double maxNm = AdjacentRunwayHoldShortMaxFt / GeoMath.FeetPerNm;
        IOrderedEnumerable<GroundNode> candidates = holdShortNodes
            .Where(n => GeoMath.DistanceNm(startNode.Position, n.Position) <= maxNm)
            .Where(n => IsAhead(startNode.Position, heading, n))
            .OrderBy(n => GeoMath.DistanceNm(startNode.Position, n.Position));

        foreach (GroundNode? bar in candidates)
        {
            TaxiRoute? route = TryAdjacentRoute(layout, runwayContext, startNode.Id, bar, runwayId, category, wakeClass);
            if (route is not null)
            {
                return route;
            }
        }

        return null;
    }

    private static TaxiRoute? TryAdjacentRoute(
        AirportGroundLayout layout,
        SearchContext runwayContext,
        int fromNodeId,
        GroundNode bar,
        string runwayId,
        AircraftCategory category,
        WakeTurbulenceData.WakeClass wakeClass
    )
    {
        TaxiRoute? routeToBar = FindRoute(layout, fromNodeId, bar.Id, category, wakeClass);
        if (routeToBar is null)
        {
            return null;
        }

        TaxiRoute route = RouteMaterialiser.Materialise([.. routeToBar.Segments.Select(static s => s.Edge)], runwayContext, []);
        return IsAdjacentRunwayApproach(route, layout, runwayId) ? route : null;
    }

    private static bool IsAhead(LatLon from, TrueHeading heading, GroundNode node) =>
        GeoMath.AbsBearingDifference(GeoMath.BearingTo(from, node.Position), heading.Degrees) < 90.0;

    /// <summary>
    /// True when <paramref name="position"/> lies on the runway's paved surface (half its width plus a small
    /// margin from the centerline). A hold-short bar sits well outside this band, so an aircraft that crept
    /// past the painted line is still "at the bar" only while this is false.
    /// </summary>
    internal static bool IsOnRunwayPavement(AirportGroundLayout layout, LatLon position, string runwayId)
    {
        GroundRunway? runway = layout.FindRunway(runwayId);
        if (runway is null || runway.Coordinates.Count < 2)
        {
            return false;
        }

        (double Lat, double Lon) start = runway.Coordinates[0];
        (double Lat, double Lon) end = runway.Coordinates[^1];
        var centerline = new TrueHeading(GeoMath.BearingTo(start.Lat, start.Lon, end.Lat, end.Lon));
        double crossTrackFt =
            Math.Abs(GeoMath.SignedCrossTrackDistanceNm(position.Lat, position.Lon, start.Lat, start.Lon, centerline)) * GeoMath.FeetPerNm;
        return crossTrackFt <= (runway.WidthFt / 2.0) + RunwayPavementMarginFt;
    }

    /// <summary>
    /// Whether <paramref name="segments"/> run along one taxiway to <paramref name="finalBar"/>: every straight segment carries
    /// the first one's name, a fillet arc segment (whose joined name, "C - G", names no taxiway) after a straight one takes that
    /// straight one's name, and the bar sits on that taxiway (<see cref="RunwayHoldBars.BarTaxiwayName"/>), so an arc onto
    /// another taxiway's bar ends the run on a second taxiway.
    /// </summary>
    private static bool OnOneTaxiway(List<TaxiRouteSegment> segments, GroundNode finalBar)
    {
        string? taxiway = null;
        foreach (TaxiRouteSegment segment in segments)
        {
            if ((segment.Edge.Edge is GroundArc) && (taxiway is not null))
            {
                continue;
            }

            taxiway ??= segment.TaxiwayName;
            if (!string.Equals(segment.TaxiwayName, taxiway, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }
        }

        return string.Equals(RunwayHoldBars.BarTaxiwayName(finalBar), taxiway, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// A short run to the bar is only "already at the runway" when it stays on one taxiway, is short, ends at the
    /// destination bar, and crosses nothing — a route carrying any other hold-short reaches the bar from the far
    /// side of another runway, which needs a crossing clearance the bare command cannot carry.
    /// </summary>
    private static bool IsAdjacentRunwayApproach(TaxiRoute route, AirportGroundLayout layout, string runwayId)
    {
        if (
            (route.Segments.Count == 0)
            || !EndsAtDestinationRunwayHoldShort(route, layout, runwayId)
            || TraversesDestinationRunwaySurface(route, runwayId)
        )
        {
            return false;
        }

        return OnOneTaxiway(route.Segments, layout.Nodes[route.Segments[^1].ToNodeId])
            && route.HoldShortPoints.All(h => h.Reason == HoldShortReason.DestinationRunway)
            && (route.TotalDistanceNm * GeoMath.FeetPerNm <= AdjacentRunwayHoldShortMaxFt);
    }

    private static SearchContext CompileRunwayDestinationContext(
        AirportGroundLayout layout,
        GroundNode startNode,
        string runwayId,
        AircraftCategory category,
        WakeTurbulenceData.WakeClass wakeClass,
        StartPose? startPose
    )
    {
        return SearchContext.Compile(
            layout,
            startNode.Id,
            waypointSequence: [],
            destinationRunway: runwayId,
            destinationParking: null,
            destinationSpot: null,
            destinationNodeId: null,
            explicitHoldShorts: null,
            category: category,
            wakeClass: wakeClass,
            preference: RoutePreference.FewestTurns,
            diagnosticLog: null,
            waypointTurnHints: null,
            startHeadingTrue: null,
            startPose: startPose,
            aircraftLengthFt: null
        );
    }

    /// <summary>
    /// Find up to <paramref name="maxRoutes"/> distinct routes between two nodes.
    /// When <paramref name="preference"/> is null, all three strategies
    /// (FewestTurns, Shortest, Fastest) are evaluated and results merged.
    /// Pass null for <paramref name="authorizedTaxiways"/> to allow all taxiways.
    /// </summary>
    /// <remarks>
    /// The pathfinder is intentionally <b>per-preference</b>, not a Yen-style k-shortest generator. With no
    /// preference it runs one search for each of <see cref="RoutePreference.FewestTurns"/>
    /// / <see cref="RoutePreference.Shortest"/> / <see cref="RoutePreference.Fastest"/> and returns the
    /// deduplicated results — at most 3 routes, regardless of <paramref name="maxRoutes"/>. Three distinct
    /// strategies are more useful to a controller than a set of near-identical Yen detours, so callers
    /// should request ≤3 (see <c>GroundViewModel.FindRoutesToNode</c>).
    /// </remarks>
    public static List<TaxiRoute> FindRoutes(
        AirportGroundLayout layout,
        int fromNodeId,
        int toNodeId,
        RoutePreference? preference,
        int maxRoutes,
        IReadOnlySet<string>? authorizedTaxiways,
        AircraftCategory category,
        WakeTurbulenceData.WakeClass wakeClass
    )
    {
        if (preference is not null)
        {
            SearchContext ctx = BuildNodeContext(layout, fromNodeId, toNodeId, preference.Value, authorizedTaxiways, category, wakeClass);
            (TaxiRoute? route, PathfindingFailure? _) = RunWithAvoidance(ctx, c => AutoRouter.Run(c));
            return route is not null ? [route] : [];
        }

        // No preference — run all three strategies and return unique routes capped at maxRoutes.
        RoutePreference[] preferences = [RoutePreference.FewestTurns, RoutePreference.Shortest, RoutePreference.Fastest];
        var results = new List<TaxiRoute>(preferences.Length);

        foreach (RoutePreference pref in preferences)
        {
            if (results.Count >= maxRoutes)
            {
                break;
            }

            SearchContext ctx = BuildNodeContext(layout, fromNodeId, toNodeId, pref, authorizedTaxiways, category, wakeClass);
            (TaxiRoute? route, PathfindingFailure? _) = RunWithAvoidance(ctx, c => AutoRouter.Run(c));

            if (route is null)
            {
                continue;
            }

            if (!IsDuplicateRoute(route, results))
            {
                results.Add(route);
            }
        }

        return results;
    }

    /// <summary>
    /// Pick the canonical full-length lineup hold-short for a runway designator on
    /// <paramref name="startNode"/>'s side of the runway (<see cref="RouteMaterialiser.OrderFullLengthLineupBars"/>).
    /// <paramref name="taxiClass"/> is the aircraft's class, for the taxi routes the order
    /// searches. Falls back to the hold-short nearest <paramref name="startNode"/> when
    /// the runway is unknown to <see cref="NavigationDatabase"/>.
    /// </summary>
    public static GroundNode FindFullLengthLineupHoldShort(
        AirportGroundLayout layout,
        GroundNode startNode,
        string runwayId,
        List<GroundNode> holdShortNodes,
        TaxiClass taxiClass
    ) => RouteMaterialiser.FindFullLengthLineupHoldShort(layout, startNode, runwayId, holdShortNodes, taxiClass);

    /// <summary>
    /// Runs the A* auto-router with two-pass hard-gate semantics. Pass 1 hard-excludes avoided taxiways
    /// (<see cref="AvoidTaxiwayMode.HardExclude"/>) and one-way wrong-way moves
    /// (<see cref="OneWayMode.HardExclude"/>). Only if pass 1 finds no route does pass 2 relax those hard
    /// gates — avoided taxiways become a heavy soft penalty, one-way wrong-way moves become permitted but
    /// warned — so a destination reachable only through an avoided taxiway or against a one-way still
    /// resolves while deviating minimally. With neither hard gate active this is a single, unchanged search.
    /// </summary>
    /// <param name="ctx">The search context; its hard gates (<see cref="SearchContext.HasHardGates"/>) are pass 1's.</param>
    /// <param name="run">The search to run once per pass: a single-goal or a goal-set A*.</param>
    private static (T? Value, PathfindingFailure? Failure) RunWithAvoidance<T>(
        SearchContext ctx,
        Func<SearchContext, (T? Value, PathfindingFailure? Failure)> run
    )
        where T : class
    {
        (T? Value, PathfindingFailure? Failure) pass1 = run(ctx);
        if ((pass1.Value is not null) || !ctx.HasHardGates)
        {
            return pass1;
        }

        ctx.DiagnosticLog?.Invoke("[avoid/one-way] pass 1 (hard-exclude) found no route; retrying with gates relaxed");
        return run(ctx.RelaxHardGates());
    }

    private static SearchContext BuildNodeContext(
        AirportGroundLayout layout,
        int fromNodeId,
        int toNodeId,
        RoutePreference preference,
        IReadOnlySet<string>? authorizedTaxiways,
        AircraftCategory category,
        WakeTurbulenceData.WakeClass wakeClass
    )
    {
        var ctx = SearchContext.Compile(
            layout,
            fromNodeId,
            waypointSequence: [],
            destinationRunway: null,
            destinationParking: null,
            destinationSpot: null,
            destinationNodeId: toNodeId,
            explicitHoldShorts: null,
            category: category,
            wakeClass: wakeClass,
            preference: preference,
            diagnosticLog: null,
            waypointTurnHints: null,
            startHeadingTrue: null,
            startPose: null,
            aircraftLengthFt: null
        );

        // authorizedTaxiways is not part of SearchContext.Compile's signature; use with-expression
        // to override the null from Compile (which returns null for auto-route anyway, but honour
        // the caller's explicit set when provided).
        if (authorizedTaxiways is not null)
        {
            return ctx with { AuthorizedTaxiways = authorizedTaxiways };
        }

        return ctx;
    }

    /// <summary>
    /// Returns true when <paramref name="candidate"/> has the same segment node sequence
    /// as any route already in <paramref name="existing"/>.
    /// </summary>
    private static bool IsDuplicateRoute(TaxiRoute candidate, List<TaxiRoute> existing)
    {
        foreach (TaxiRoute other in existing)
        {
            if (SegmentsIdentical(candidate, other))
            {
                return true;
            }
        }

        return false;
    }

    private static bool SegmentsIdentical(TaxiRoute a, TaxiRoute b)
    {
        if (a.Segments.Count != b.Segments.Count)
        {
            return false;
        }

        for (int i = 0; i < a.Segments.Count; i++)
        {
            if ((a.Segments[i].FromNodeId != b.Segments[i].FromNodeId) || (a.Segments[i].ToNodeId != b.Segments[i].ToNodeId))
            {
                return false;
            }
        }

        return true;
    }
}

internal static partial class TaxiPathfinderLog
{
    [LoggerMessage(
        Level = LogLevel.Debug,
        Message = "[TaxiPathfinder] no-destination cut before {Taxiway} from node {StartNode} leaves nothing to taxi; keeping the route uncut"
    )]
    internal static partial void TaxiPathfinderNoDestinationCutBeforeFrom(this ILogger logger, string taxiway, int? startNode);
}
