using System.Diagnostics.CodeAnalysis;

namespace Yaat.Sim.Data.Airport.Pathfinding;

/// <summary>The goal node a goal-set search reached (<see cref="AutoRouter.RunToGoals"/>) and the route to it.</summary>
/// <param name="GoalNodeId">The goal node reached: the end of the route's last segment, or the start when it has none.</param>
/// <param name="Route">The route from the start node to <paramref name="GoalNodeId"/>; no segments when the start is that goal.</param>
/// <param name="Cost">
/// The search's own cost of the route — every <see cref="RouteCostFunction.IncrementalCost"/> term, not just its length; 0 when
/// the start is the goal.
/// </param>
public sealed record GoalRoute(int GoalNodeId, TaxiRoute Route, double Cost);

/// <summary>
/// The edges a goal-set search (<see cref="AutoRouter.RunToGoals"/>) must be able to turn onto where it stops: a goal with an
/// onward edge is reached only on an arrival from which that edge is admissible (<see cref="GeometricAdmissibility.IsAdmissible"/>),
/// and otherwise the search passes through it; a goal with no onward edge is reached on any arrival.
/// </summary>
/// <param name="ByGoal">
/// The onward edge out of each goal node that has one, by node id, pointed the way it is driven: the first edge past the goal
/// that is not a zero-length no-op (<see cref="GeometricAdmissibility.IsNoOpEdge"/>), which may start at a node co-located with
/// the goal; a no-op edge only where nothing but no-op edges follows.
/// </param>
/// <param name="StartHeadingTrue">The aircraft's heading, degrees true: the arrival a start that is itself a goal is judged from.</param>
public sealed record GoalOnwardEdges(IReadOnlyDictionary<int, DirectionalEdge> ByGoal, double StartHeadingTrue)
{
    /// <summary>
    /// Whether the search may stop at <paramref name="arrival"/>'s head: it has no onward edge, or the onward edge is admissible
    /// from the arrival — from <see cref="StartHeadingTrue"/> when the arrival is the search's start, which has no edge in.
    /// </summary>
    public bool Admits(PartialRoute arrival, AircraftCategory category)
    {
        if (!ByGoal.TryGetValue(arrival.HeadNodeId, out DirectionalEdge? onward))
        {
            return true;
        }

        double arrivalDeg = (arrival.LastEdge is not null) ? arrival.ArrivalBearing : StartHeadingTrue;
        return GeometricAdmissibility.AdmitsTurn(arrivalDeg, onward.Edge, onward.DepartureBearing, category);
    }
}

/// <summary>
/// Auto-mode A* driver. Runs a flat best-first search over the full layout from start to
/// destination, constrained by <see cref="SearchContext.AuthorizedTaxiways"/> (soft penalty)
/// and <see cref="GeometricAdmissibility"/> (hard gate). Returns a flat edge sequence for
/// <see cref="RouteMaterialiser"/> or a structured <see cref="PathfindingFailure"/>.
/// </summary>
public static class AutoRouter
{
    /// <summary>Maximum node-expansions before returning <see cref="FailureKind.SearchExhausted"/>.</summary>
    private const int MaxExpansions = 200_000;

    /// <summary>
    /// Run A* from <see cref="SearchContext.StartNodeId"/> to the destination described
    /// in <see cref="SearchContext.Destination"/>. Returns either the materialised route
    /// or a structured failure.
    /// </summary>
    /// <param name="startOverride">
    /// Optional pre-built starting <see cref="PartialRoute"/>. When provided, A* begins
    /// from this route's state — including its <c>LastEdge</c> and <c>ArrivalBearing</c> —
    /// so geometric admissibility fires on the first expanded edge. Used by
    /// <see cref="SegmentExpander"/>'s detour fallback to inherit the prior segment's
    /// heading. When null, A* starts cold from <see cref="SearchContext.StartNodeId"/>
    /// with no arrival-bearing constraint (the first edge is admitted unconditionally).
    /// </param>
    /// <param name="maxExpansions">
    /// Node-expansion ceiling before returning <see cref="FailureKind.SearchExhausted"/>. Defaults to
    /// the full-search cap; bounded callers (e.g. <c>SegmentExpander</c>'s detour) pass a smaller value.
    /// </param>
    public static (TaxiRoute? Route, PathfindingFailure? Failure) Run(
        SearchContext ctx,
        PartialRoute? startOverride = null,
        int maxExpansions = MaxExpansions
    )
    {
        (TaxiRoute? route, PathfindingFailure? failure, double _) = RunWithCost(ctx, startOverride, maxExpansions);
        return (route, failure);
    }

    /// <summary>
    /// <see cref="Run"/> plus the search's own accumulated cost of the returned route beyond
    /// <paramref name="startOverride"/> — every <see cref="RouteCostFunction.IncrementalCost"/> term
    /// (distance, turns, transitions, crossings, centerline multiplier), not just its length — so a caller
    /// scoring this route against other cost-function tails compares like with like. 0 when no route.
    /// </summary>
    public static (TaxiRoute? Route, PathfindingFailure? Failure, double Cost) RunWithCost(
        SearchContext ctx,
        PartialRoute? startOverride,
        int maxExpansions
    )
    {
        if (ctx.Destination.Kind == DestinationKind.EndOfLastTaxiway)
        {
            return (
                null,
                new PathfindingFailure(
                    FailureKind.DestinationUnreachable,
                    "AutoRouter cannot route to EndOfLastTaxiway — use SegmentExpander for explicit paths.",
                    null,
                    null,
                    null
                ),
                0.0
            );
        }

        if (!TryResolveStart(ctx, startOverride, out GroundNode? startNode, out GroundNode? searchHead, out PathfindingFailure? startFailure))
        {
            return (null, startFailure, 0.0);
        }

        // The bar pick's side and shadow, and the trivial-route check, judge from the search head: the resumed route's
        // head when one is given, else the start node.
        GroundNode? destinationNode = ResolveDestinationNode(ctx);

        // For runway destinations, find the full-length lineup hold-short.
        if (ctx.Destination.Kind == DestinationKind.Runway)
        {
            if (ctx.Destination.RunwayId is null)
            {
                return (
                    null,
                    new PathfindingFailure(FailureKind.DestinationUnreachable, "Runway destination has no RunwayId.", null, null, null),
                    0.0
                );
            }

            List<GroundNode> holdShortNodes = ctx.Layout.GetRunwayHoldShortNodes(ctx.Destination.RunwayId);
            if (holdShortNodes.Count == 0)
            {
                return (
                    null,
                    new PathfindingFailure(
                        FailureKind.DestinationUnreachable,
                        $"No hold-short nodes found for runway {RunwayIdentifier.ToDisplayDesignator(ctx.Destination.RunwayId ?? "")}.",
                        null,
                        null,
                        ctx.Destination.RunwayId
                    ),
                    0.0
                );
            }

            destinationNode = RouteMaterialiser.FindFullLengthLineupHoldShort(
                ctx.Layout,
                searchHead,
                ctx.Destination.RunwayId,
                holdShortNodes,
                new TaxiClass(ctx.Category, ctx.WakeClass)
            );
        }

        if (destinationNode is null)
        {
            return (
                null,
                new PathfindingFailure(
                    FailureKind.DestinationUnreachable,
                    $"Destination node could not be resolved (kind={ctx.Destination.Kind}).",
                    null,
                    null,
                    null
                ),
                0.0
            );
        }

        // Trivial case: start is already at the destination.
        if (searchHead.Id == destinationNode.Id)
        {
            ctx.DiagnosticLog?.Invoke($"[auto] trivial route — start == destination node {searchHead.Id}");
            TaxiRoute emptyRoute = RouteMaterialiser.Materialise([], ctx, []);
            return (emptyRoute, null, 0.0);
        }

        GoalSearch search = SearchToGoals(
            ctx,
            startNode,
            new GoalSet([destinationNode], null, NearestGoalRequest.NoForbiddenMoves),
            startOverride,
            maxExpansions
        );
        return (search.Route, search.Failure, search.Cost);
    }

    /// <summary>
    /// The aircraft's start node and the node its search starts from — its own start, or the resumed route's head when
    /// <paramref name="startOverride"/> is given: false, with <paramref name="failure"/> set, when either is not on the
    /// layout, so a resumed search never silently falls back to the aircraft's original start.
    /// </summary>
    private static bool TryResolveStart(
        SearchContext ctx,
        PartialRoute? startOverride,
        [NotNullWhen(true)] out GroundNode? startNode,
        [NotNullWhen(true)] out GroundNode? searchHead,
        out PathfindingFailure? failure
    )
    {
        searchHead = null;
        failure = null;
        if (!ctx.Layout.Nodes.TryGetValue(ctx.StartNodeId, out startNode))
        {
            failure = new PathfindingFailure(
                FailureKind.StartNodeUnreachable,
                $"Start node {ctx.StartNodeId} not found in layout.",
                null,
                null,
                null
            );
            return false;
        }

        if (startOverride is null)
        {
            searchHead = startNode;
            return true;
        }

        if (ctx.Layout.Nodes.TryGetValue(startOverride.HeadNodeId, out GroundNode? head))
        {
            searchHead = head;
            return true;
        }

        failure = new PathfindingFailure(
            FailureKind.StartNodeUnreachable,
            $"Resumed route head {startOverride.HeadNodeId} not found in layout.",
            null,
            null,
            null
        );
        return false;
    }

    /// <summary>
    /// A* from <see cref="SearchContext.StartNodeId"/> to whichever of <paramref name="goals"/> is cheapest to reach, in one
    /// pass, under the edge filters and cost model of <paramref name="ctx"/>; the route is materialised against
    /// <paramref name="ctx"/> re-targeted at the goal it reached. One pass only: the caller runs the avoidance passes
    /// (<see cref="TaxiPathfinder.FindRouteToNearestGoal"/>).
    /// </summary>
    /// <param name="ctx">The search context; a node destination, which the search re-targets at the goal it reaches.</param>
    /// <param name="goals">The goal nodes, at least one.</param>
    /// <param name="onwardEdges">
    /// The edge out of each goal the route must be able to turn onto where it stops (<see cref="GoalOnwardEdges"/>), the start
    /// included; null to stop at the first goal reached on any arrival.
    /// </param>
    /// <param name="forbiddenMoves">Directed moves <c>(fromId, toId)</c> the route never takes, anywhere along it.</param>
    /// <returns>The goal reached and the route to it — no segments when the start is a goal — or the failure.</returns>
    /// <exception cref="InvalidOperationException">The materialised route does not end at the goal the search reached.</exception>
    public static (GoalRoute? Route, PathfindingFailure? Failure) RunToGoals(
        SearchContext ctx,
        IReadOnlyList<GroundNode> goals,
        GoalOnwardEdges? onwardEdges,
        IReadOnlySet<(int From, int To)> forbiddenMoves
    )
    {
        if (!ctx.Layout.Nodes.TryGetValue(ctx.StartNodeId, out GroundNode? startNode))
        {
            return (
                null,
                new PathfindingFailure(FailureKind.StartNodeUnreachable, $"Start node {ctx.StartNodeId} not found in layout.", null, null, null)
            );
        }

        var goalSet = new GoalSet(goals, onwardEdges, forbiddenMoves);
        if (goalSet.Accepts(PartialRoute.StartAt(startNode.Id), ctx.Category))
        {
            TaxiRoute here = RouteMaterialiser.Materialise([], MaterialiseContext(ctx, startNode.Id), []);
            return (new GoalRoute(startNode.Id, here, 0.0), null);
        }

        GoalSearch search = SearchToGoals(ctx, startNode, goalSet, null, MaxExpansions);
        if (search.Route is null)
        {
            return (null, search.Failure);
        }

        int reached = search.Route.Segments.Count > 0 ? search.Route.Segments[^1].ToNodeId : startNode.Id;
        if (reached != search.GoalNodeId)
        {
            throw new InvalidOperationException(
                $"Goal-set route from node {ctx.StartNodeId} ends at node {reached}, not at goal node {search.GoalNodeId} the search reached."
            );
        }

        return (new GoalRoute(reached, search.Route, search.Cost), null);
    }

    /// <summary>
    /// One search's outcome: the materialised route and the goal its unmaterialised path reached (null with no route), or the
    /// failure; and the search cost of the route beyond the start override (0 with no route).
    /// </summary>
    private sealed record GoalSearch(TaxiRoute? Route, int? GoalNodeId, PathfindingFailure? Failure, double Cost);

    /// <summary>
    /// The context a path reaching <paramref name="goalNodeId"/> materialises against: <paramref name="ctx"/> re-targeted at
    /// that goal when its destination is a node — a goal-set search reaches one of several; a single-goal node search already
    /// targets it. Any other destination keeps its descriptor: a runway route truncates at its first lineup hold-short, which a
    /// node target would override.
    /// </summary>
    private static SearchContext MaterialiseContext(SearchContext ctx, int goalNodeId) =>
        ctx.Destination.Kind == DestinationKind.Node ? ctx with { Destination = ctx.Destination with { TargetNodeId = goalNodeId } } : ctx;

    /// <summary>
    /// A* from <paramref name="startNode"/> to the cheapest of <paramref name="goals"/>, materialised against
    /// <paramref name="ctx"/> re-targeted at the goal reached (<see cref="MaterialiseContext"/>), with its search cost beyond
    /// <paramref name="startOverride"/>. The same-side runway check runs on the materialised route, which
    /// <see cref="RouteMaterialiser.Materialise"/> may have truncated.
    /// </summary>
    private static GoalSearch SearchToGoals(SearchContext ctx, GroundNode startNode, GoalSet goalSet, PartialRoute? startOverride, int maxExpansions)
    {
        // A returned path may use an uncleared runway as a same-side shortcut (on at one exit, off
        // at the next) — not a crossing. That can only be judged on the whole path, and judging it
        // inside the A* would poison the (node, bearing-bucket) closed set with path-dependent dead
        // ends. So: run, validate, and on a violation re-run with that run's centerline edges banned
        // outright, so the next attempt finds the legal path instead of inheriting poisoned states.
        HashSet<(int, int)>? bannedMoves = (goalSet.ForbiddenMoves.Count > 0) ? [.. goalSet.ForbiddenMoves] : null;
        for (int attempt = 0; attempt < 3; attempt++)
        {
            (List<DirectionalEdge>? Edges, PathfindingFailure? Failure, double Cost) result = RunAstar(
                ctx,
                startNode,
                goalSet,
                startOverride,
                maxExpansions,
                bannedMoves
            );
            if (result.Edges is null)
            {
                return new GoalSearch(null, null, result.Failure, 0.0);
            }

            int goalNodeId = result.Edges.Count > 0 ? result.Edges[^1].ToNodeId : startNode.Id;
            TaxiRoute route = RouteMaterialiser.Materialise(result.Edges, MaterialiseContext(ctx, goalNodeId), []);
            if (!ctx.HasSameSideCenterlineRun([.. route.Segments.Select(s => s.Edge)]))
            {
                return new GoalSearch(route, goalNodeId, null, result.Cost);
            }

            bannedMoves ??= [];
            int bannedBefore = bannedMoves.Count;
            foreach (TaxiRouteSegment seg in route.Segments)
            {
                if (seg.Edge.Edge.IsRunwayCenterline)
                {
                    bannedMoves.Add((seg.FromNodeId, seg.ToNodeId));
                    bannedMoves.Add((seg.ToNodeId, seg.FromNodeId));
                }
            }

            ctx.DiagnosticLog?.Invoke(
                $"[auto] path travels along an uncleared runway same-side; retrying with {bannedMoves.Count} banned centerline moves"
            );
            if (bannedMoves.Count == bannedBefore)
            {
                // Nothing new to ban — the violation cannot be excised; fail rather than loop.
                break;
            }
        }

        return new GoalSearch(
            null,
            null,
            new PathfindingFailure(
                FailureKind.DestinationUnreachable,
                "No route to the destination without taxiing along a runway not in the clearance.",
                null,
                null,
                null
            ),
            0.0
        );
    }

    /// <summary>
    /// <see cref="RunAstar"/>'s open set, kept per thread so a search reuses the capacity the last one grew; cleared on entry
    /// to and on exit from every search. Per thread, never shared: searches run on parallel threads, and one never re-enters another on its
    /// own thread.
    /// </summary>
    [ThreadStatic]
    private static PriorityQueue<PartialRoute, double>? _openSetScratch;

    /// <summary>
    /// The best-g-score entries above which a search drops its scratch when it ends instead of keeping it on the thread, so
    /// one unusually large search does not pin its memory for the thread's life.
    /// </summary>
    private const int ScratchRetentionCap = 50_000;

    /// <summary><see cref="RunAstar"/>'s best-g-score table, kept and cleared as <see cref="_openSetScratch"/> is.</summary>
    [ThreadStatic]
    private static Dictionary<(int Node, int Bucket, string Taxiway, BridgeProgress? Bridge), double>? _bestGScoreScratch;

    private static (List<DirectionalEdge>? Edges, PathfindingFailure? Failure, double Cost) RunAstar(
        SearchContext ctx,
        GroundNode startNode,
        GoalSet goals,
        PartialRoute? startOverride,
        int maxExpansions,
        HashSet<(int From, int To)>? bannedMoves
    )
    {
        // Priority queue: (PartialRoute, fScore). .NET 6+ PriorityQueue<TElement, TPriority>.
        PriorityQueue<PartialRoute, double> openSet = _openSetScratch ??= new PriorityQueue<PartialRoute, double>();
        openSet.Clear();

        // Best-g-score per (node, arrival-bearing-bucket) state. When a state is re-encountered with
        // a g-score >= the recorded best, the duplicate is skipped. Keying by node id alone would be
        // unsound: onward-edge admissibility depends on arrival bearing, so a cheaper arrival with a
        // dead-end bearing must not suppress the only admissible (different-bearing) arrival
        // (see GeometricAdmissibility.PruningStateKey). The heuristic is bearing-independent, so
        // A* optimality is preserved within the (node, bucket) state space. A bridge search keys on its
        // carried progress too (see ClosedSetKey).
        Dictionary<(int Node, int Bucket, string Taxiway, BridgeProgress? Bridge), double> bestGScore = _bestGScoreScratch ??= [];
        bestGScore.Clear();
        try
        {
            int expansions = 0;
            PartialRoute? deepestViable = null;

            // When startOverride is provided, inherit its LastEdge + ArrivalBearing so the first
            // expansion goes through GeometricAdmissibility against the prior heading. Otherwise
            // the search starts cold (admissibility skips the first edge).
            PartialRoute seed = startOverride ?? PartialRoute.StartAt(ctx.StartNodeId);
            PartialRoute startRoute = seed with { BridgeProgress = ctx.BridgeProgressAtStart(seed) };
            double startHeuristic = goals.Heuristic(startNode);
            bestGScore[ClosedSetKey(startRoute)] = startRoute.AccumulatedCost;
            openSet.Enqueue(startRoute, startRoute.AccumulatedCost + startHeuristic);

            if (ctx.DiagnosticLog is { } startLog)
            {
                int node = startRoute.HeadNodeId;
                int dest = goals.Nodes[0].Id;
                int goalCount = goals.Nodes.Count;
                double arrival = startRoute.ArrivalBearing;
                bool hasPrior = startRoute.LastEdge is not null;
                startLog(
                    $"[auto] start node={node}  dest node={dest} (of {goalCount})  h0={startHeuristic:F3}  arrival={arrival:F1}  hasPrior={hasPrior}"
                );
            }

            while (openSet.Count > 0)
            {
                PartialRoute current = openSet.Dequeue();
                expansions++;

                if (expansions > maxExpansions)
                {
                    ctx.DiagnosticLog?.Invoke(
                        $"[auto] FAIL reason=SearchExhausted  expansions={expansions}  deepest_depth={deepestViable?.Depth ?? 0}"
                    );

                    return (
                        null,
                        new PathfindingFailure(
                            FailureKind.SearchExhausted,
                            $"Route search exceeded {maxExpansions} expansions near node {current.HeadNodeId} — possible layout data gap.",
                            null,
                            null,
                            null
                        ),
                        0.0
                    );
                }

                // Skip stale queue entries: a cheaper path to this state (see ClosedSetKey) was already expanded.
                if (bestGScore.TryGetValue(ClosedSetKey(current), out double recordedBest) && (current.AccumulatedCost > recordedBest + 1e-9))
                {
                    continue;
                }

                if (ctx.DiagnosticLog is { } popLog)
                {
                    double f = current.AccumulatedCost + goals.Heuristic(ctx.Layout.Nodes[current.HeadNodeId]);
                    popLog($"[auto] pop f={f:F3}  node={current.HeadNodeId}  depth={current.Depth}  cost={current.AccumulatedCost:F3}");
                }

                // Destination check: a goal the route cannot turn onward from is passed through.
                if (goals.Accepts(current, ctx.Category))
                {
                    int baseDepth = startOverride?.Depth ?? 0;
                    int newEdgeCount = current.Depth - baseDepth;
                    ctx.DiagnosticLog?.Invoke(
                        $"[auto] SUCCESS edges={newEdgeCount}  total_cost={current.AccumulatedCost:F3}  expansions={expansions}"
                    );

                    return (current.MaterialiseEdges(baseDepth), null, current.AccumulatedCost - startRoute.AccumulatedCost);
                }

                // Track deepest viable partial route for SearchExhausted diagnostics.
                if (deepestViable is null || (current.Depth > deepestViable.Depth))
                {
                    deepestViable = current;
                }

                if (!ctx.Layout.Nodes.TryGetValue(current.HeadNodeId, out GroundNode? headNode))
                {
                    continue;
                }

                int admitted = 0;
                int rejected = 0;

                foreach (IGroundEdge edge in headNode.Edges)
                {
                    GroundNode nextNode = edge.OtherNode(headNode);

                    // Skip already-visited nodes within this path (prevents cycles in the path).
                    if (current.VisitedNodeIds.Contains(nextNode.Id))
                    {
                        rejected++;
                        continue;
                    }

                    // Pass-1 hard exclusion of ARTCC-avoided taxiways (auto routes only — AvoidMode is
                    // Off for explicit/named-taxiway searches). When this pass finds no route,
                    // TaxiPathfinder re-runs with AvoidMode flipped to SoftPenalty so a destination only
                    // reachable through an avoided taxiway still resolves.
                    if (
                        ctx.AvoidMode == AvoidTaxiwayMode.HardExclude
                        && ctx.AvoidedTaxiways.Contains(RouteCostFunction.ResolveTaxiwayName(edge, current.HeadNodeId))
                    )
                    {
                        rejected++;
                        continue;
                    }

                    // One-way hard exclusion (auto routes only — OneWayMode is Warn for explicit paths, which
                    // are allowed the wrong way but flagged by RouteMaterialiser). When this pass finds no
                    // route, TaxiPathfinder re-runs with OneWayMode relaxed to Warn so a destination reachable
                    // only against a one-way still resolves.
                    if (ctx.IsForbiddenMove(current.HeadNodeId, nextNode.Id))
                    {
                        rejected++;
                        continue;
                    }

                    // The caller's forbidden first move (a follow re-plan's move back along the edge it came in on): hard, and
                    // kept by the relaxed pass, so a start whose only move it is has no route.
                    if (ctx.IsForbiddenFirstMove(current.HeadNodeId, nextNode.Id, current.Depth))
                    {
                        rejected++;
                        continue;
                    }

                    // Along-runway pavement is capped at a crossing's worth unless the controller named
                    // the runway in the path or the aircraft started on it — a taxi route may CROSS a
                    // runway stitched through centerline nodes, but never invents a back-taxi (OAK
                    // "TAXI C D @GA1" back-taxied all of 10L to satisfy the destination). No soft
                    // fallback: an unreachable destination fails rather than routing over a runway.
                    if (ctx.IsForbiddenCenterlineMove(current, edge))
                    {
                        rejected++;
                        continue;
                    }

                    // A connector detour's bridge rules, applied inside the search so each entry node offers its cheapest
                    // legal bridge (see SearchContext.IsForbiddenBridgeMove).
                    if (ctx.IsForbiddenBridgeMove(current, edge, nextNode))
                    {
                        rejected++;
                        continue;
                    }

                    // The goal-set caller's forbidden moves, and centerline moves banned by a prior same-side-shortcut retry (see Run).
                    if (bannedMoves is not null && bannedMoves.Contains((current.HeadNodeId, nextNode.Id)))
                    {
                        rejected++;
                        continue;
                    }

                    // Blocked-turn exclusion (hard for AUTO and explicit alike). The corner arc is a 2-node
                    // move; the sharp straight pivot through a surviving apex is a turn-triple keyed on where
                    // we arrived from, so it never over-blocks straight-through or other-arm traffic.
                    if (
                        ctx.IsBlockedArcMove(current.HeadNodeId, nextNode.Id)
                        || (current.Previous is not null && ctx.IsBlockedTurn(current.Previous.HeadNodeId, current.HeadNodeId, nextNode.Id))
                    )
                    {
                        rejected++;
                        continue;
                    }

                    // Geometric admissibility gate.
                    if (!GeometricAdmissibility.IsAdmissible(current, edge, nextNode, ctx.Category))
                    {
                        rejected++;
                        continue;
                    }

                    double incrementalCost = RouteCostFunction.IncrementalCost(current, edge, nextNode, ctx);
                    double newGScore = current.AccumulatedCost + incrementalCost;

                    // Zero-distance no-op edges carry bogus inherited bearings — propagate the
                    // current arrival bearing through them so the next admissibility check (and the
                    // closed-set key below) sees the real heading.
                    double arrivalBearing = GeometricAdmissibility.IsNoOpEdge(edge)
                        ? current.ArrivalBearing
                        : GeometricAdmissibility.GetArrivalBearing(edge, headNode, nextNode);

                    // Skip if we already have a cheaper or equal path to this (node, bearing-bucket, taxiway, bridge progress) state.
                    string taxiwayName = RouteCostFunction.ResolveTaxiwayName(edge, current.HeadNodeId);
                    BridgeProgress? bridgeProgress = ctx.BridgeProgressAfter(current, headNode, edge);
                    (int Node, int Bucket, string Taxiway, BridgeProgress? Bridge) nextKey = ClosedSetKey(
                        nextNode.Id,
                        arrivalBearing,
                        taxiwayName,
                        bridgeProgress
                    );
                    if (bestGScore.TryGetValue(nextKey, out double existingBest) && (newGScore >= existingBest - 1e-9))
                    {
                        rejected++;
                        continue;
                    }

                    admitted++;
                    bestGScore[nextKey] = newGScore;

                    PartialRoute extended = current with
                    {
                        HeadNodeId = nextNode.Id,
                        ArrivalBearing = arrivalBearing,
                        LastEdge = edge,
                        LastTaxiwayName = taxiwayName,
                        Previous = current,
                        Depth = current.Depth + 1,
                        AccumulatedCost = newGScore,
                        VisitedNodeIds = current.VisitedNodeIds.Add(nextNode.Id),
                        BridgeProgress = bridgeProgress,
                    };

                    double heuristic = goals.Heuristic(nextNode);
                    double fScore = newGScore + heuristic;

                    // Encode depth as a tiny fractional tie-breaker. Subtracting (Depth * 1e-9) lowers
                    // the priority value of deeper routes, and .NET's PriorityQueue is a min-queue, so
                    // among equal f-scores the DEEPER route dequeues first. This is the standard A*
                    // tie-break — preferring nodes closer to the goal (higher g) cuts expansions — and
                    // it keeps the queue deterministic. (Tie-break only; A* still returns an
                    // optimal-cost route, since ties are between equal-cost frontiers.)
                    double priority = fScore - (extended.Depth * 1e-9);

                    openSet.Enqueue(extended, priority);
                }

                ctx.DiagnosticLog?.Invoke($"[auto] EXPAND admitted={admitted} rejected={rejected}");
            }

            ctx.DiagnosticLog?.Invoke($"[auto] FAIL reason=DestinationUnreachable  expansions={expansions}");

            return (
                null,
                new PathfindingFailure(
                    FailureKind.DestinationUnreachable,
                    goals.Nodes.Count == 1
                        ? $"No route found from node {ctx.StartNodeId} to destination (node {goals.Nodes[0].Id}) — graph may be disconnected."
                        : $"No route found from node {ctx.StartNodeId} to any of {goals.Nodes.Count} goal nodes — graph may be disconnected.",
                    null,
                    null,
                    null
                ),
                0.0
            );
        }
        finally
        {
            // Nothing of this search may reach the next one, and a search that grew the table past the cap gives its
            // memory back rather than keep it on the thread.
            bool oversized = bestGScore.Count > ScratchRetentionCap;
            openSet.Clear();
            bestGScore.Clear();
            if (oversized)
            {
                _openSetScratch = null;
                _bestGScoreScratch = null;
            }
        }
    }

    /// <summary>
    /// The closed-set key of a search state: <see cref="GeometricAdmissibility.PruningStateKey"/>, plus, in a connector detour's
    /// bridge search, the bridge progress its next move is judged on (<see cref="PartialRoute.BridgeProgress"/>). The letter rule
    /// depends on the path: a cheaper arrival that has touched <see cref="BridgeRules.FromTaxiway"/> may not take an excluded
    /// letter a dearer one that has not still may, so the two are distinct states. Null in every other search, whose key is
    /// unchanged.
    /// </summary>
    private static (int Node, int Bucket, string Taxiway, BridgeProgress? Bridge) ClosedSetKey(
        int nodeId,
        double arrivalBearing,
        string lastTaxiwayName,
        BridgeProgress? bridge
    )
    {
        (int node, int bucket, string taxiway) = GeometricAdmissibility.PruningStateKey(nodeId, arrivalBearing, lastTaxiwayName);
        return (node, bucket, taxiway, bridge);
    }

    private static (int Node, int Bucket, string Taxiway, BridgeProgress? Bridge) ClosedSetKey(PartialRoute route) =>
        ClosedSetKey(route.HeadNodeId, route.ArrivalBearing, route.LastTaxiwayName, route.BridgeProgress);

    /// <summary>
    /// The goal nodes of one search. Every goal is a node — a runway destination is resolved to its full-length line-up
    /// hold-short before the search starts (<see cref="RouteMaterialiser.FindFullLengthLineupHoldShort"/>). With
    /// <paramref name="onwardEdges"/>, a goal is reached only on an arrival it admits (<see cref="GoalOnwardEdges.Admits"/>); a
    /// route to the set never takes one of <paramref name="forbiddenMoves"/>.
    /// </summary>
    private sealed class GoalSet(IReadOnlyList<GroundNode> nodes, GoalOnwardEdges? onwardEdges, IReadOnlySet<(int From, int To)> forbiddenMoves)
    {
        private readonly HashSet<int> _ids = [.. nodes.Select(node => node.Id)];

        /// <summary>The directed moves <c>(fromId, toId)</c> a route to the set never takes.</summary>
        public IReadOnlySet<(int From, int To)> ForbiddenMoves => forbiddenMoves;

        /// <summary>Heuristics already computed, by node id; only with more than one goal, where each costs a pass over them.</summary>
        private readonly Dictionary<int, double>? _heuristics = nodes.Count > 1 ? [] : null;

        public IReadOnlyList<GroundNode> Nodes => nodes;

        /// <summary>
        /// True when <paramref name="arrival"/> satisfies the destination: its head is a goal, by exact node id, whose onward edge
        /// (if any) it admits.
        /// </summary>
        public bool Accepts(PartialRoute arrival, AircraftCategory category) =>
            _ids.Contains(arrival.HeadNodeId) && ((onwardEdges is null) || onwardEdges.Admits(arrival, category));

        /// <summary>
        /// The A* heuristic toward the goal set: the least <see cref="RouteCostFunction.Heuristic"/> to any goal. It never
        /// exceeds the heuristic to the optimal goal, which never exceeds the cost to reach it, so it stays admissible.
        /// </summary>
        public double Heuristic(GroundNode node)
        {
            if (_heuristics is null)
            {
                return RouteCostFunction.Heuristic(node, nodes[0]);
            }

            if (!_heuristics.TryGetValue(node.Id, out double best))
            {
                best = nodes.Min(goal => RouteCostFunction.Heuristic(node, goal));
                _heuristics[node.Id] = best;
            }

            return best;
        }
    }

    /// <summary>
    /// Resolve the target <see cref="GroundNode"/> from the context.
    /// Returns null for runway destinations (handled separately via hold-short lookup)
    /// and when the target node ID is not present in the layout.
    /// </summary>
    private static GroundNode? ResolveDestinationNode(SearchContext ctx)
    {
        if (ctx.Destination.TargetNodeId is { } id && ctx.Layout.Nodes.TryGetValue(id, out GroundNode? node))
        {
            return node;
        }

        return null;
    }
}
