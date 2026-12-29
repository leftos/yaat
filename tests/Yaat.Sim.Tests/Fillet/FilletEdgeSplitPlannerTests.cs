using Xunit;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Data.Airport.Fillet;

namespace Yaat.Sim.Tests.Fillet;

/// <summary>
/// The pieces <see cref="FilletEdgeSplitPlanner"/> keeps of an arm whose inner cut merged into a cut or node off the arm. Two
/// taxiways, T and K, leave junction 1 four degrees apart: T runs through node 10 (200 ft) to node 11 (400 ft), K to node 20.
/// </summary>
public class FilletEdgeSplitPlannerTests
{
    private const int JunctionId = 1;
    private const int ArmT = 0;
    private const int ArmK = 1;
    private const int StableNodeId = 30;

    private static readonly CutId TInner = new(1001);
    private static readonly CutId TSecond = new(1002);
    private static readonly CutId TOuter = new(1003);
    private static readonly CutId KInner = new(1004);
    private static readonly CutId KSecond = new(1005);
    private static readonly CutId KMiddle = new(1006);

    private JunctionPlan _junction;
    private List<GroundEdge> _layoutEdges;

    public FilletEdgeSplitPlannerTests() => (_junction, _layoutEdges) = BuildJunction(null);

    [Fact]
    public void MergedInnerCut_OuterCutOnTheSameEdge_JoinsTheSurvivorToTheOuterCut()
    {
        List<SurvivingEdgeOp> edges = PlanT([Cut(TInner, ArmT, 16), Cut(TOuter, ArmT, 140), Cut(KInner, ArmK, 16)], Into(TInner, KInner));

        Assert.Equal([(At(TOuter), Node(10)), (At(KInner), At(TOuter))], Ends(edges));
        Assert.All(edges, e => Assert.Equal("T", e.TaxiwayName));
    }

    [Fact]
    public void MergedInnerCut_OuterCutOnALaterStep_JoinsTheSurvivorToTheFirstStepsFarNode()
    {
        List<SurvivingEdgeOp> edges = PlanT([Cut(TInner, ArmT, 16), Cut(TOuter, ArmT, 300), Cut(KInner, ArmK, 16)], Into(TInner, KInner));

        Assert.Equal([(Node(10), At(TOuter)), (At(TOuter), Node(11)), (At(KInner), Node(10))], Ends(edges));
    }

    [Fact]
    public void MergedInnerCut_JunctionKept_AddsNoEdge()
    {
        List<SurvivingEdgeOp> edges = PlanWith(
            [Cut(TInner, ArmT, 16), Cut(TOuter, ArmT, 140), Cut(KInner, ArmK, 16)],
            Into(TInner, KInner),
            new HashSet<int>()
        );

        Assert.Equal([(Node(JunctionId), At(TOuter)), (At(TOuter), Node(10))], Ends(edges));
    }

    [Fact]
    public void EveryCutOfTheArmMergedAway_KeepsOnlyTheRedirectEdge()
    {
        List<SurvivingEdgeOp> edges = PlanT([Cut(TInner, ArmT, 16), Cut(KInner, ArmK, 16)], Into(TInner, KInner));

        SurvivingEdgeOp only = Assert.Single(edges);
        Assert.Equal((Node(10), At(KInner)), (only.From, only.To));
        Assert.Equal("edge-split-redirect/T", only.Origin);
    }

    [Fact]
    public void MergedIntoACutOfTheSameArm_AddsNoEdge()
    {
        List<SurvivingEdgeOp> edges = PlanT(
            [Cut(TInner, ArmT, 198), Cut(TSecond, ArmT, 202), Cut(TOuter, ArmT, 300), Cut(KInner, ArmK, 16)],
            Into(TSecond, TInner)
        );

        Assert.Equal([(At(TInner), Node(10)), (Node(10), At(TOuter)), (At(TOuter), Node(11))], Ends(edges));
    }

    [Fact]
    public void TwoMergedCuts_DifferentSurvivors_ChainInOrderOfDistance()
    {
        List<ResolvedArmCut> cuts =
        [
            Cut(TSecond, ArmT, 40),
            Cut(TInner, ArmT, 16),
            Cut(TOuter, ArmT, 140),
            Cut(KInner, ArmK, 16),
            Cut(KMiddle, ArmK, 28),
            Cut(KSecond, ArmK, 40),
        ];

        List<SurvivingEdgeOp> edges = PlanT(cuts, Into(TInner, KInner), Into(TSecond, KSecond));

        Assert.Equal([(At(TOuter), Node(10)), (At(KInner), At(KSecond)), (At(KSecond), At(TOuter))], Ends(edges));
    }

    [Fact]
    public void TwoMergedCuts_SurvivorsTheirOwnArmAlreadyJoins_AddOnlyTheOuterEdge()
    {
        List<SurvivingEdgeOp> edges = PlanT(
            [Cut(TSecond, ArmT, 40), Cut(TInner, ArmT, 16), Cut(TOuter, ArmT, 140), Cut(KInner, ArmK, 16), Cut(KSecond, ArmK, 40)],
            Into(TInner, KInner),
            Into(TSecond, KSecond)
        );

        Assert.Equal([(At(TOuter), Node(10)), (At(KSecond), At(TOuter))], Ends(edges));
    }

    [Fact]
    public void TwoMergedCuts_SameSurvivor_AddOneEdge()
    {
        List<SurvivingEdgeOp> edges = PlanT(
            [Cut(TInner, ArmT, 16), Cut(TSecond, ArmT, 19), Cut(TOuter, ArmT, 140), Cut(KInner, ArmK, 16)],
            Into(TInner, KInner),
            Into(TSecond, KInner)
        );

        Assert.Equal([(At(TOuter), Node(10)), (At(KInner), At(TOuter))], Ends(edges));
    }

    [Fact]
    public void MergedCutBeyondTheNearestSurvivingCut_JoinsTheSurvivorToTheNextPointOutward()
    {
        List<SurvivingEdgeOp> edges = PlanT([Cut(TInner, ArmT, 16), Cut(TOuter, ArmT, 140), Cut(KInner, ArmK, 140)], Into(TOuter, KInner));

        Assert.Equal([(At(TInner), Node(10)), (At(KInner), Node(10))], Ends(edges));
    }

    [Fact]
    public void MergedCutBetweenTwoSurvivingCuts_JoinsTheOuterOne_AndKeepsTheEdgeBetweenThem()
    {
        List<SurvivingEdgeOp> edges = PlanT(
            [Cut(TInner, ArmT, 20), Cut(TSecond, ArmT, 42), Cut(TOuter, ArmT, 150), Cut(KInner, ArmK, 42)],
            Into(TSecond, KInner)
        );

        Assert.Equal([(At(TInner), At(TOuter)), (At(TOuter), Node(10)), (At(KInner), At(TOuter))], Ends(edges));
    }

    [Fact]
    public void MergedCutOnAStepPastTheLastSurvivingCut_JoinsThatStepsFarNode()
    {
        List<SurvivingEdgeOp> edges = PlanT([Cut(TInner, ArmT, 16), Cut(TOuter, ArmT, 300), Cut(KInner, ArmK, 140)], Into(TOuter, KInner));

        Assert.Equal([(At(TInner), Node(10)), (At(KInner), Node(11))], Ends(edges));
    }

    [Fact]
    public void MergedIntoANodeAnotherEdgeAlreadyJoinsToTheNextPoint_AddsNoEdge()
    {
        List<SurvivingEdgeOp> edges = PlanT([Cut(TInner, ArmT, 16), Cut(TOuter, ArmT, 140)], (TInner, Node(20)));

        Assert.Equal([(At(TOuter), Node(10))], Ends(edges));
    }

    [Fact]
    public void MergedIntoAnExistingNode_JoinsThatNodeToTheOuterCut()
    {
        List<SurvivingEdgeOp> edges = PlanT([Cut(TInner, ArmT, 16), Cut(TOuter, ArmT, 140), Cut(KInner, ArmK, 60)], (TInner, Node(StableNodeId)));

        Assert.Equal([(At(TOuter), Node(10)), (Node(StableNodeId), At(TOuter))], Ends(edges));
    }

    /// <summary>An edge the plan leaves in place joins T's next node to what T's cut merged into, on any taxiway, either way round.</summary>
    [Theory]
    [InlineData("K", false)]
    [InlineData("K", true)]
    [InlineData("T", false)]
    [InlineData("X", false)]
    public void MergedIntoANodeAnUntouchedEdgeJoinsToTheNextPoint_AddsNoEdge(string taxiway, bool reversed)
    {
        (_junction, _layoutEdges) = BuildJunction((taxiway, reversed));

        List<SurvivingEdgeOp> edges = PlanT([Cut(TInner, ArmT, 16), Cut(TOuter, ArmT, 140), Cut(KInner, ArmK, 60)], (TOuter, Node(20)));

        Assert.Equal([(At(TInner), Node(10))], Ends(edges));
    }

    /// <summary>The edge that joined them is split by a cut of its own, so it no longer does.</summary>
    [Fact]
    public void MergedIntoANodeASplitEdgeJoinedToTheNextPoint_AddsTheEdge()
    {
        (_junction, _layoutEdges) = BuildJunction(("K", false));

        List<SurvivingEdgeOp> edges = PlanT([Cut(TInner, ArmT, 16), Cut(TOuter, ArmT, 140), Cut(KInner, ArmK, 207)], (TOuter, Node(20)));

        Assert.Equal([(At(TInner), Node(10)), (Node(20), Node(10))], Ends(edges));
    }

    private static FilletEndpoint.Cut At(CutId id) => new(id);

    private static FilletEndpoint.Node Node(int id) => new(id);

    private static (CutId Merged, FilletEndpoint Into) Into(CutId merged, CutId survivor) => (merged, At(survivor));

    private static List<(FilletEndpoint, FilletEndpoint)> Ends(List<SurvivingEdgeOp> edges) => [.. edges.Select(e => (e.From, e.To))];

    /// <summary>The surviving edges of taxiway T with the junction removed.</summary>
    private List<SurvivingEdgeOp> PlanT(List<ResolvedArmCut> cuts, params (CutId Merged, FilletEndpoint Into)[] merges) =>
        PlanWith(cuts, merges, new HashSet<int> { JunctionId });

    private List<SurvivingEdgeOp> PlanWith(
        List<ResolvedArmCut> cuts,
        (CutId Merged, FilletEndpoint Into) merge,
        IReadOnlySet<int> removedJunctionIds
    ) => PlanWith(cuts, [merge], removedJunctionIds);

    private List<SurvivingEdgeOp> PlanWith(
        List<ResolvedArmCut> cuts,
        (CutId Merged, FilletEndpoint Into)[] merges,
        IReadOnlySet<int> removedJunctionIds
    )
    {
        var all = cuts.ToDictionary(c => c.CutId);
        Dictionary<CutId, FilletEndpoint> redirect = merges.ToDictionary(m => m.Merged, m => m.Into);
        Dictionary<CutId, ResolvedArmCut> pruned = FilletPlanCutRedirect.PruneCuts(all, redirect);
        FilletEdgeSplitPlanner.Result result = FilletEdgeSplitPlanner.Plan(
            [_junction],
            new FilletEdgeSplitPlanner.PlannedCuts(all, pruned, redirect),
            removedJunctionIds,
            _layoutEdges
        );
        return [.. result.SurvivingEdges.Where(e => e.TaxiwayName == "T")];
    }

    private ResolvedArmCut Cut(CutId id, int armId, double distanceFt)
    {
        TaxiwayArm arm = _junction.Arms.Single(a => a.Id == armId);
        (LatLon position, double bearing) = TaxiwayWalk.InterpolateAtDistanceFt(arm.Walk, _junction.JunctionNode, distanceFt);
        return new ResolvedArmCut(id, JunctionId, armId, distanceFt, position, bearing, [], ForcedOnly: false, Pinned: false);
    }

    /// <summary>The junction and the layout's edges, one of <paramref name="across"/>'s taxiway joining node 20 to node 10 when given.</summary>
    private static (JunctionPlan Junction, List<GroundEdge> LayoutEdges) BuildJunction((string Taxiway, bool Reversed)? across)
    {
        var layout = new AirportGroundLayout { AirportId = "TEST" };
        GroundNode junction = AddNode(layout, JunctionId, 0.0, 0.0);
        GroundNode bend = AddNode(layout, 10, 90.0, 200.0);
        GroundNode standT = AddNode(layout, 11, 90.0, 400.0);
        GroundNode standK = AddNode(layout, 20, 94.0, 200.0);
        GroundEdge rootT = AddEdge(layout, junction, bend, "T");
        AddEdge(layout, bend, standT, "T");
        GroundEdge rootK = AddEdge(layout, junction, standK, "K");
        if (across is { } edge)
        {
            AddEdge(layout, edge.Reversed ? bend : standK, edge.Reversed ? standK : bend, edge.Taxiway);
        }

        layout.RebuildAdjacencyLists();
        var plan = new JunctionPlan(
            JunctionId,
            junction,
            default,
            PreserveNode: false,
            [Arm(ArmT, junction, rootT, 90.0), Arm(ArmK, junction, rootK, 94.0)],
            [],
            [],
            []
        );
        return (plan, layout.Edges);
    }

    private static TaxiwayArm Arm(int id, GroundNode junction, GroundEdge root, double bearingDeg)
    {
        TaxiwayWalk.WalkResult walk = TaxiwayWalk.Walk(root, junction, []);
        return new TaxiwayArm(
            id,
            junction.Id,
            root,
            root.TaxiwayName,
            bearingDeg,
            walk.AvailableLengthFt,
            double.MaxValue,
            TaxiwayArmTerminus.DeadEnd,
            walk.TerminalNode,
            IsRunwayCenterline: false,
            walk
        );
    }

    private static GroundNode AddNode(AirportGroundLayout layout, int id, double bearingDeg, double distanceFt)
    {
        var node = new GroundNode
        {
            Id = id,
            Position = GeoMath.ProjectPoint(LatLon.Zero, new TrueHeading(bearingDeg), distanceFt / GeoMath.FeetPerNm),
            Type = GroundNodeType.TaxiwayIntersection,
        };
        layout.Nodes[id] = node;
        return node;
    }

    private static GroundEdge AddEdge(AirportGroundLayout layout, GroundNode a, GroundNode b, string taxiway)
    {
        var edge = new GroundEdge
        {
            Nodes = [a, b],
            TaxiwayName = taxiway,
            DistanceNm = GeoMath.DistanceNm(a.Position, b.Position),
        };
        layout.Edges.Add(edge);
        return edge;
    }
}
