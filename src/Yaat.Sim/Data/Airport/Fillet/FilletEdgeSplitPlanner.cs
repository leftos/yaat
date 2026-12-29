namespace Yaat.Sim.Data.Airport.Fillet;

/// <summary>
/// Order-independent connectivity planner. Splits each ORIGINAL edge exactly once by the cuts
/// that land on it, dropping only the stub incident to a removed junction and keeping every other
/// sub-segment. Replaces the per-arm chain reconstruction + reconnect/bypass/side-branch passes.
/// Pure: reads the pre-fillet layout, emits <see cref="SurvivingEdgeOp"/>s the executor materializes
/// after removing the consumed originals. A removed junction never appears as a surviving endpoint
/// because its endpoints are replaced by cut nodes before any mutation. A cut merged into another arm's cut keeps its own
/// arm joined by one added segment outward (<see cref="AddOutwardLinks"/>).
/// </summary>
internal static class FilletEdgeSplitPlanner
{
    public sealed record Result(
        IReadOnlySet<GroundEdge> ConsumedEdges,
        IReadOnlyList<SurvivingEdgeOp> SurvivingEdges,
        IReadOnlyList<PlanWarning> Warnings
    );

    /// <summary>The cuts of a plan.</summary>
    /// <param name="All">Every planned cut, those merged into another cut or node included.</param>
    /// <param name="Surviving">The cuts that merged into nothing.</param>
    /// <param name="Redirect">What each merged cut merged into.</param>
    public sealed record PlannedCuts(
        IReadOnlyDictionary<CutId, ResolvedArmCut> All,
        IReadOnlyDictionary<CutId, ResolvedArmCut> Surviving,
        IReadOnlyDictionary<CutId, FilletEndpoint> Redirect
    );

    private readonly record struct CutOnEdge(double Frac, FilletEndpoint Endpoint);

    /// <summary>The planner's inputs the cut mapping reads.</summary>
    private sealed record CutSources(
        IReadOnlyDictionary<int, JunctionPlan> JunctionById,
        IReadOnlyDictionary<CutId, ResolvedArmCut> PrunedCuts,
        IReadOnlyDictionary<CutId, FilletEndpoint> Redirect,
        IReadOnlySet<int> RemovedJunctionIds
    );

    /// <summary>The surviving cuts on each original edge, and the arms that have one.</summary>
    private sealed record CutMap(Dictionary<GroundEdge, List<CutOnEdge>> EdgeCuts, HashSet<(int Junction, int Arm)> ArmsWithCut);

    /// <summary>A merged-away cut, where it lands on its arm, and what it merged into.</summary>
    private sealed record MergedCut(ResolvedArmCut Cut, TaxiwayWalk.EdgeLocation At, FilletEndpoint Endpoint);

    /// <summary>Plans the split of every edge the cuts land on.</summary>
    /// <param name="junctions">The junctions the pass fillets.</param>
    /// <param name="cuts">The plan's cuts.</param>
    /// <param name="removedJunctionIds">The junctions whose node the pass deletes.</param>
    /// <param name="layoutEdges">Every edge of the pre-fillet layout.</param>
    /// <returns>The consumed edges, the segments that replace them and the warnings.</returns>
    public static Result Plan(
        IReadOnlyList<JunctionPlan> junctions,
        PlannedCuts cuts,
        IReadOnlySet<int> removedJunctionIds,
        IReadOnlyList<GroundEdge> layoutEdges
    )
    {
        var warnings = new List<PlanWarning>();
        var consumed = new HashSet<GroundEdge>();
        var sources = new CutSources(junctions.ToDictionary(j => j.JunctionNodeId), cuts.Surviving, cuts.Redirect, removedJunctionIds);
        CutMap map = MapSurvivingCuts(sources);

        // Determine consumed (split or dropped) edges: every walk-step edge from the root up to and
        // including the farthest cut's step. A removed junction's cutless arm consumes its root stub.
        foreach (JunctionPlan jp in junctions)
        {
            bool removed = removedJunctionIds.Contains(jp.JunctionNodeId);
            foreach (TaxiwayArm arm in jp.Arms)
            {
                var armCuts = cuts.Surviving.Values.Where(c => (c.JunctionNodeId == jp.JunctionNodeId) && (c.ArmId == arm.Id)).ToList();
                if (armCuts.Count == 0)
                {
                    if (removed)
                    {
                        consumed.Add(arm.RootEdge);
                    }

                    continue;
                }

                double farthest = armCuts.Max(c => c.DistanceAlongArmFt);
                TaxiwayWalk.EdgeLocation farLoc = TaxiwayWalk.LocateDistanceFt(arm.Walk, jp.JunctionNode, farthest);
                for (int i = 0; (i <= farLoc.StepIndex) && (i < arm.Walk.Steps.Count); i++)
                {
                    consumed.Add(arm.Walk.Steps[i].Edge);
                }
            }
        }

        // Split each consumed edge once, using both endpoints' removed status. Drop only the
        // stub incident to a removed junction; keep every other sub-segment.
        var surviving = new List<SurvivingEdgeOp>();
        foreach (GroundEdge edge in consumed)
        {
            List<CutOnEdge> sorted = map.EdgeCuts.TryGetValue(edge, out List<CutOnEdge>? cutsOnE) ? [.. cutsOnE.OrderBy(c => c.Frac)] : [];
            bool aRemoved = removedJunctionIds.Contains(edge.Nodes[0].Id);
            bool bRemoved = removedJunctionIds.Contains(edge.Nodes[1].Id);

            var seq = new List<FilletEndpoint>();
            if (!aRemoved)
            {
                seq.Add(new FilletEndpoint.Node(edge.Nodes[0].Id));
            }

            foreach (CutOnEdge c in sorted)
            {
                seq.Add(c.Endpoint);
            }

            if (!bRemoved)
            {
                seq.Add(new FilletEndpoint.Node(edge.Nodes[1].Id));
            }

            for (int i = 0; (i + 1) < seq.Count; i++)
            {
                surviving.Add(MakeEdge(seq[i], seq[i + 1], edge, "edge-split"));
            }
        }

        AddRedirectEdges(junctions, sources, map, surviving, warnings);
        AddOutwardLinks(cuts.All, sources, map, surviving, JoinedPairs(surviving, layoutEdges.Where(e => !consumed.Contains(e))));

        return new Result(consumed, surviving, warnings);
    }

    /// <summary>
    /// Cutless arms at removed junctions (distorted/demoted): redirects the root edge's far node to the junction's nearest cut
    /// so the arm never severs and never names the removed junction.
    /// </summary>
    private static void AddRedirectEdges(
        IReadOnlyList<JunctionPlan> junctions,
        CutSources sources,
        CutMap map,
        List<SurvivingEdgeOp> surviving,
        List<PlanWarning> warnings
    )
    {
        foreach (JunctionPlan jp in junctions.Where(j => sources.RemovedJunctionIds.Contains(j.JunctionNodeId)))
        {
            var junctionCuts = sources.PrunedCuts.Values.Where(c => c.JunctionNodeId == jp.JunctionNodeId).ToList();
            if (junctionCuts.Count == 0)
            {
                continue;
            }

            foreach (TaxiwayArm arm in jp.Arms.Where(a => !map.ArmsWithCut.Contains((jp.JunctionNodeId, a.Id))))
            {
                GroundNode farNode = arm.RootEdge.OtherNode(jp.JunctionNode);
                if (sources.RemovedJunctionIds.Contains(farNode.Id))
                {
                    warnings.Add(
                        new PlanWarning(
                            jp.JunctionNodeId,
                            null,
                            PlanWarning.NoOwningCut,
                            $"Cutless arm {arm.Id} ({arm.TaxiwayName}) far node {farNode.Id} is a removed junction; left to its own redirect"
                        )
                    );
                    continue;
                }

                ResolvedArmCut nearest = junctionCuts.OrderBy(c => GeoMath.DistanceNm(c.Position, farNode.Position)).First();
                surviving.Add(MakeEdge(new FilletEndpoint.Node(farNode.Id), ResolveCut(nearest.CutId, sources), arm.RootEdge, "edge-split-redirect"));
            }
        }
    }

    /// <summary>
    /// Maps every surviving cut to the original edge it lands on, with the fraction normalized to the edge's own
    /// (Nodes[0]->Nodes[1]) orientation so cuts arriving from opposite arm walks on a shared edge sort consistently.
    /// </summary>
    private static CutMap MapSurvivingCuts(CutSources sources)
    {
        var map = new CutMap([], []);
        foreach ((CutId cutId, ResolvedArmCut cut) in sources.PrunedCuts)
        {
            if (Locate(cut, sources) is not { } at)
            {
                continue;
            }

            map.ArmsWithCut.Add((cut.JunctionNodeId, cut.ArmId));
            if (!map.EdgeCuts.TryGetValue(at.Edge, out List<CutOnEdge>? list))
            {
                list = [];
                map.EdgeCuts[at.Edge] = list;
            }

            list.Add(new CutOnEdge(AlongWalk(at, at.FractionFromStepStart), ResolveCut(cutId, sources)));
        }

        return map;
    }

    /// <summary>
    /// Joins what each merged-away cut merged into to the next point outward on the merged cut's own arm, so an aircraft that
    /// turns onto the arm at that point can go on along it. Only adds segments, and none between two endpoints already joined.
    /// </summary>
    private static void AddOutwardLinks(
        IReadOnlyDictionary<CutId, ResolvedArmCut> cuts,
        CutSources sources,
        CutMap map,
        List<SurvivingEdgeOp> surviving,
        HashSet<(FilletEndpoint, FilletEndpoint)> joined
    )
    {
        foreach (IGrouping<(int, int), MergedCut> arm in MergedAwayCuts(cuts, sources, map).GroupBy(m => (m.Cut.JunctionNodeId, m.Cut.ArmId)))
        {
            foreach (MergedCut merged in arm.OrderBy(m => m.Cut.DistanceAlongArmFt))
            {
                if (
                    (NextOutward(merged, arm, sources, map) is { } next)
                    && (!joined.Contains((next, merged.Endpoint)))
                    && joined.Add((merged.Endpoint, next))
                )
                {
                    bool alongEdge = merged.At.Edge.Nodes[0].Id == merged.At.StepFromNode.Id;
                    (FilletEndpoint from, FilletEndpoint to) = alongEdge ? (merged.Endpoint, next) : (next, merged.Endpoint);
                    surviving.Add(MakeEdge(from, to, merged.At.Edge, "edge-split"));
                }
            }
        }
    }

    /// <summary>
    /// The endpoint pairs a segment of the finished layout joins before any outward link: the plan's own segments and the
    /// original edges it leaves in place, whatever their taxiway.
    /// </summary>
    private static HashSet<(FilletEndpoint, FilletEndpoint)> JoinedPairs(List<SurvivingEdgeOp> surviving, IEnumerable<GroundEdge> untouched) =>
        [
            .. surviving.Select(e => (e.From, e.To)),
            .. untouched.Select(e =>
                ((FilletEndpoint)new FilletEndpoint.Node(e.Nodes[0].Id), (FilletEndpoint)new FilletEndpoint.Node(e.Nodes[1].Id))
            ),
        ];

    /// <summary>
    /// The cuts of a removed junction's arms merged into a cut or node off their own arm and edge, each arm having a surviving
    /// cut. A kept junction still joins the arm at its own node, and an arm with no surviving cut has its redirect edge.
    /// </summary>
    private static IEnumerable<MergedCut> MergedAwayCuts(IReadOnlyDictionary<CutId, ResolvedArmCut> cuts, CutSources sources, CutMap map)
    {
        foreach (ResolvedArmCut cut in cuts.Values.Where(c => !sources.PrunedCuts.ContainsKey(c.CutId)))
        {
            if (
                (!sources.RemovedJunctionIds.Contains(cut.JunctionNodeId))
                || (!map.ArmsWithCut.Contains((cut.JunctionNodeId, cut.ArmId)))
                || (Locate(cut, sources) is not { } at)
            )
            {
                continue;
            }

            FilletEndpoint endpoint = ResolveCut(cut.CutId, sources);
            if ((!IsOnOwnArm(endpoint, cut, sources)) && (!IsOnEdge(endpoint, at.Edge, map)) && (!IsRemovedJunction(endpoint, sources)))
            {
                yield return new MergedCut(cut, at, endpoint);
            }
        }
    }

    /// <summary>
    /// The first point past <paramref name="merged"/> on its edge, away from its junction, that it does not already end at: a
    /// surviving cut, the endpoint of another merged-away cut of the arm, or the walk step's far node; null when the far node is
    /// a removed junction and nothing lies before it.
    /// </summary>
    private static FilletEndpoint? NextOutward(MergedCut merged, IEnumerable<MergedCut> arm, CutSources sources, CutMap map)
    {
        IEnumerable<CutOnEdge> survivors = map
            .EdgeCuts.GetValueOrDefault(merged.At.Edge, [])
            .Select(c => c with { Frac = AlongWalk(merged.At, c.Frac) });
        IEnumerable<CutOnEdge> others = arm.Where(m => m.At.Edge == merged.At.Edge)
            .Select(m => new CutOnEdge(m.At.FractionFromStepStart, m.Endpoint));
        FilletEndpoint? next = survivors
            .Concat(others)
            .Where(c => (c.Frac > merged.At.FractionFromStepStart) && (c.Endpoint != merged.Endpoint))
            .OrderBy(c => c.Frac)
            .FirstOrDefault()
            .Endpoint;
        if (next is not null)
        {
            return next;
        }

        int farNodeId = merged.At.StepToNode.Id;
        return sources.RemovedJunctionIds.Contains(farNodeId) ? null : new FilletEndpoint.Node(farNodeId);
    }

    /// <summary>Turns a fraction along the edge of <paramref name="at"/> between the edge's own orientation and the walk's.</summary>
    private static double AlongWalk(TaxiwayWalk.EdgeLocation at, double frac) => (at.Edge.Nodes[0].Id == at.StepFromNode.Id) ? frac : (1.0 - frac);

    /// <summary>Where on its arm's walk a cut lands; null when its junction or arm is not planned.</summary>
    private static TaxiwayWalk.EdgeLocation? Locate(ResolvedArmCut cut, CutSources sources)
    {
        if (!sources.JunctionById.TryGetValue(cut.JunctionNodeId, out JunctionPlan? jp))
        {
            return null;
        }

        TaxiwayArm? arm = jp.Arms.FirstOrDefault(a => a.Id == cut.ArmId);
        return (arm is null) ? null : TaxiwayWalk.LocateDistanceFt(arm.Walk, jp.JunctionNode, cut.DistanceAlongArmFt);
    }

    private static bool IsOnOwnArm(FilletEndpoint endpoint, ResolvedArmCut cut, CutSources sources) =>
        (endpoint is FilletEndpoint.Cut survivor)
        && sources.PrunedCuts.TryGetValue(survivor.Id, out ResolvedArmCut? into)
        && (into.JunctionNodeId == cut.JunctionNodeId)
        && (into.ArmId == cut.ArmId);

    private static bool IsOnEdge(FilletEndpoint endpoint, GroundEdge edge, CutMap map) =>
        map.EdgeCuts.GetValueOrDefault(edge, []).Any(c => c.Endpoint == endpoint)
        || ((endpoint is FilletEndpoint.Node node) && edge.Nodes.Any(n => n.Id == node.NodeId));

    private static bool IsRemovedJunction(FilletEndpoint endpoint, CutSources sources) =>
        (endpoint is FilletEndpoint.Node node) && sources.RemovedJunctionIds.Contains(node.NodeId);

    /// <summary>What a cut ends at after the merges: itself, the cut it merged into, or a stable node.</summary>
    private static FilletEndpoint ResolveCut(CutId cutId, CutSources sources)
    {
        FilletEndpoint ep = FilletPlanCutRedirect.Resolve(cutId, sources.Redirect);
        return ep switch
        {
            FilletEndpoint.Cut cut => sources.PrunedCuts.ContainsKey(cut.Id) ? new FilletEndpoint.Cut(cut.Id) : new FilletEndpoint.Node(cut.Id.Value),
            FilletEndpoint.Node node => node,
            _ => throw new InvalidOperationException($"Unknown FilletEndpoint subtype: {ep.GetType().Name}"),
        };
    }

    private static SurvivingEdgeOp MakeEdge(FilletEndpoint from, FilletEndpoint to, GroundEdge source, string kind) =>
        new(from, to, source.TaxiwayName, source.IsRunwayCenterline, $"{kind}/{source.TaxiwayName}");
}
