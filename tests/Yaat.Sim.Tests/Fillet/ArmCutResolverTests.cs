using Xunit;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Data.Airport.Fillet;

namespace Yaat.Sim.Tests.Fillet;

/// <summary>Pass-5 step 3d gates for <see cref="ArmCutResolver"/> and plan-time shared-arm scaling.</summary>
public class ArmCutResolverTests
{
    [Fact]
    public void Simple90Degree_SingleCutPerArm()
    {
        JunctionPlan junction = BuildJunction(arms: [(0, 0.0, 800), (1, 90.0, 800)], corners: [(0, 1, 75.0)]);

        ArmCutResolver.JunctionCutResult result = Resolve(junction);

        Assert.Equal(2, result.Cuts.Count);
        Assert.All(result.Cuts.Values, c => Assert.Single(c.OwningCornerIds));
        Assert.Single(result.CornerArcs);
        Assert.DoesNotContain(result.Warnings, w => w.Code == PlanWarning.SingleCutRejected);
    }

    [Fact]
    public void SymmetricFourWay_SingleCutPerArm()
    {
        JunctionPlan junction = BuildJunction(
            arms: [(0, 0.0, 800), (1, 90.0, 800), (2, 180.0, 800), (3, 270.0, 800)],
            corners: [(0, 1, 75.0), (1, 2, 75.0), (2, 3, 75.0), (3, 0, 75.0)]
        );

        ArmCutResolver.JunctionCutResult result = Resolve(junction);

        Assert.Equal(4, result.Cuts.Count);
        Assert.Equal(4, result.CornerArcs.Count);
        Assert.DoesNotContain(result.Warnings, w => w.Code == PlanWarning.SingleCutRejected);
    }

    [Fact]
    public void ThreeWay0_100_200_MultiCutOnWideAngleArms()
    {
        JunctionPlan junction = BuildJunction(
            arms: [(0, 0.0, 800), (1, 100.0, 800), (2, 200.0, 800)],
            corners: [(0, 1, 75.0), (0, 2, 75.0), (1, 2, 75.0)]
        );

        ArmCutResolver.JunctionCutResult result = Resolve(junction);

        var arm0Cuts = CutsOnArm(result, 0).OrderBy(c => c.DistanceAlongArmFt).Select(c => c.DistanceAlongArmFt).ToList();
        var arm2Cuts = CutsOnArm(result, 2).OrderBy(c => c.DistanceAlongArmFt).Select(c => c.DistanceAlongArmFt).ToList();
        var arm1Cuts = CutsOnArm(result, 1).Select(c => c.DistanceAlongArmFt).ToList();

        Assert.Equal(2, arm0Cuts.Count);
        Assert.Equal(2, arm2Cuts.Count);
        Assert.Single(arm1Cuts);

        Assert.Contains(result.Warnings, w => w.Code == PlanWarning.SingleCutRejected);

        Assert.True(arm0Cuts[0] < 20.0);
        Assert.True(arm0Cuts[1] > 50.0);
        Assert.True(arm2Cuts[0] < 20.0);
        Assert.True(arm2Cuts[1] > 50.0);
        Assert.InRange(arm1Cuts[0], 55.0, 70.0);

        Assert.Equal(3, result.CornerArcs.Count);
        Assert.DoesNotContain(result.Warnings, w => w.Code == PlanWarning.DegenerateRadius);

        CornerSpec acute = junction.Corners.First(c => c.ArmIdA == 0 && c.ArmIdB == 2);
        CornerArcOp arc = result.CornerArcs.First(a => a.CornerId == acute.CornerId);
        FilletEndpoint.Cut cutA = Assert.IsType<FilletEndpoint.Cut>(arc.EndpointAtArmA);
        FilletEndpoint.Cut cutB = Assert.IsType<FilletEndpoint.Cut>(arc.EndpointAtArmB);
        double ta = result.Cuts[cutA.Id].DistanceAlongArmFt;
        double tb = result.Cuts[cutB.Id].DistanceAlongArmFt;
        Assert.InRange(ta, 10.0, 20.0);
        Assert.InRange(tb, 10.0, 20.0);
        Assert.NotEqual(cutA.Id, cutB.Id);
    }

    [Fact]
    public void EffectiveMinRadiusFt_13And63FtOn20DegreeTurn_AboveRadiusFloor()
    {
        double dist13 = 13.0 / GeoMath.FeetPerNm;
        double dist63 = 63.0 / GeoMath.FeetPerNm;
        LatLon posA = GeoMath.ProjectPoint(LatLon.Zero, new TrueHeading(0), dist13);
        LatLon posB = GeoMath.ProjectPoint(LatLon.Zero, new TrueHeading(200), dist63);

        double r = FilletGeometry.EffectiveMinRadiusFt(13, 63, 0, 200, posA, posB);

        Assert.InRange(r, 70.0, 80.0);
        Assert.True(r >= FilletConstants.RadiusFloorFt);
    }

    [Fact]
    public void IdealsWithinCoincidentThreshold_CoalescedSingleCut()
    {
        JunctionPlan junction = BuildJunction(
            arms: [(0, 0.0, 800), (1, 90.0, 800), (2, 45.0, 800)],
            corners: [(0, 1, 75.0), (0, 2, 50.0), (1, 2, 52.0)]
        );

        ArmCutResolver.JunctionCutResult result = Resolve(junction);

        Assert.Single(CutsOnArm(result, 0));
        Assert.Single(CutsOnArm(result, 1));
    }

    [Fact]
    public void SharedShortArm_ScalesAndMergesAcrossJunctions()
    {
        AirportGroundLayout layout = BuildSharedArmLayout(sharedLengthFt: 80);
        JunctionPlan jp1 = PlanAt(layout, 1, new FilletReportCollector());
        JunctionPlan jp2 = PlanAt(layout, 2, new FilletReportCollector());

        var cutIds = new ArmCutResolver.CutIds(new CutId(1), new CutId(1_000_000));
        ArmCutResolver.JunctionCutResult r1 = ArmCutResolver.Resolve(jp1, cutIds, new FilletReportCollector());
        ArmCutResolver.JunctionCutResult r2 = ArmCutResolver.Resolve(jp2, cutIds, new FilletReportCollector());
        FilletPlan plan = FilletPlanBuilder.Build(layout, [jp1, jp2], [r1, r2], new FilletReportCollector());

        Assert.Contains(plan.Warnings, w => w.Code == PlanWarning.SharedArmScaled);
        Assert.NotEmpty(plan.TangentMerges);
    }

    [Fact]
    public void SharedArm_InTheDeadZone_ScalesToKeepAStraight()
    {
        // Each junction's 90° corner takes DefaultRadiusFt (75 ft) of tangent on the shared arm, so a 175 ft arm
        // leaves a 25 ft straight: above CoincidentNodeThresholdFt (5) and under MinSharedArmClearGapFt (50).
        double sharedLengthFt = (2.0 * FilletConstants.DefaultRadiusFt) + 25.0;
        AirportGroundLayout layout = BuildSharedArmLayout(sharedLengthFt);
        JunctionPlan jp1 = PlanAt(layout, 1, new FilletReportCollector());
        JunctionPlan jp2 = PlanAt(layout, 2, new FilletReportCollector());

        var cutIds = new ArmCutResolver.CutIds(new CutId(1), new CutId(1_000_000));
        ArmCutResolver.JunctionCutResult r1 = ArmCutResolver.Resolve(jp1, cutIds, new FilletReportCollector());
        ArmCutResolver.JunctionCutResult r2 = ArmCutResolver.Resolve(jp2, cutIds, new FilletReportCollector());
        FilletPlan plan = FilletPlanBuilder.Build(layout, [jp1, jp2], [r1, r2], new FilletReportCollector());

        PlanWarning scaled = Assert.Single([.. plan.Warnings.Where(w => w.Code == PlanWarning.SharedArmScaled)]);
        Assert.Contains("navigable straight", scaled.Message, StringComparison.Ordinal);
        Assert.Empty(plan.TangentMerges);
    }

    [Fact]
    public void ForcedCorner_ThatUnpreservesItsNode_WarnsForcedCornerUnpreserves()
    {
        // The helper builds an unpreserved junction, and the forced 5° pair is the only corner it has, so
        // filleting it drops the node the junction preserved without the force.
        JunctionPlan junction = BuildJunction(arms: [(0, 0.0, 800), (1, 175.0, 800), (2, 90.0, 800)], corners: [(0, 1, 75.0), (0, 2, 75.0)]);
        CornerSpec forced = junction.Corners.First(c => (c.ArmIdA == 0) && (c.ArmIdB == 1));
        Assert.InRange(forced.TurnAngleDeg, 0.0, FilletConstants.CollinearThresholdDeg);
        junction = junction with
        {
            Corners = [.. junction.Corners.Select(c => (c.CornerId == forced.CornerId) ? (c with { Force = CornerForce.Added }) : c)],
        };

        ArmCutResolver.JunctionCutResult result = Resolve(junction);

        PlanWarning warning = Assert.Single([.. result.Warnings.Where(w => w.Code == PlanWarning.ForcedCornerUnpreserves)]);
        Assert.Contains("A0/A1", warning.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ForcedCutInTheSharedArmGap_IsRefusedSharedArmClearGap()
    {
        // The same 175 ft shared arm, with the first junction's corner planned only by a force: its forced-only cut
        // reaches the neighbour's cut, leaving 25 ft of straight, so the force's arc is dropped.
        double sharedLengthFt = (2.0 * FilletConstants.DefaultRadiusFt) + 25.0;
        AirportGroundLayout layout = BuildSharedArmLayout(sharedLengthFt);
        var report = new FilletReportCollector();
        JunctionPlan jp1 = PlanAt(layout, 1, report);
        JunctionPlan jp2 = PlanAt(layout, 2, report);
        CornerSpec corner = Assert.Single(jp1.Corners);
        jp1 = jp1 with { Corners = [corner with { Force = CornerForce.Added }] };

        var cutIds = new ArmCutResolver.CutIds(new CutId(1), new CutId(1_000_000));
        ArmCutResolver.JunctionCutResult r1 = ArmCutResolver.Resolve(jp1, cutIds, report);
        ArmCutResolver.JunctionCutResult r2 = ArmCutResolver.Resolve(jp2, cutIds, report);
        FilletPlan plan = FilletPlanBuilder.Build(layout, [jp1, jp2], [r1, r2], report);

        ResolvedCorner resolved = new(jp1.JunctionNodeId, Math.Min(corner.ArmIdA, corner.ArmIdB), Math.Max(corner.ArmIdA, corner.ArmIdB));
        Assert.Equal(FilletSkipReason.SharedArmClearGap, report.SkipOf(resolved));
        Assert.DoesNotContain(plan.CornerArcs, a => (a.JunctionNodeId == jp1.JunctionNodeId) && (a.CornerId == corner.CornerId));
    }

    [Fact]
    public void ForcedCornerOnADistortedArm_AttachesToTheNearestCut()
    {
        // Arm 0 is multi-cut through its collinear corner (0, 2), and its 18 ft cut is the one nearest the forced
        // corner's 15.01 ft ideal tangent, ahead of the 10 ft cut.
        JunctionPlan junction = BuildJunctionWithExplicitIdeals(
            arms: [(0, 0.0, 800), (1, 90.0, 800), (2, 180.0, 800), (3, 270.0, 800)],
            corners: [(0, 1, 15.01), (0, 2, 10.0), (0, 3, 18.0)]
        );
        CornerSpec forced = junction.Corners.First(c => (c.ArmIdA == 0) && (c.ArmIdB == 1));
        junction = junction with
        {
            Corners = [.. junction.Corners.Select(c => (c.CornerId == forced.CornerId) ? (c with { Force = CornerForce.Added }) : c)],
        };

        ArmCutResolver.JunctionCutResult result = Resolve(junction);

        CornerArcOp arc = Assert.Single([.. result.CornerArcs.Where(a => a.CornerId == forced.CornerId)]);
        FilletEndpoint.Cut endA = Assert.IsType<FilletEndpoint.Cut>(arc.EndpointAtArmA);
        List<ResolvedArmCut> placed = [.. result.Cuts.Values.Where(c => c.ArmId == 0)];
        Assert.Equal(2, placed.Count);
        ResolvedArmCut nearest =
            placed.MinBy(c => Math.Abs(c.DistanceAlongArmFt - forced.IdealTangentFt)) ?? throw new InvalidOperationException("no cut on arm 0");
        Assert.Equal(nearest.CutId, endA.Id);
        Assert.True(
            Math.Abs(nearest.DistanceAlongArmFt - forced.IdealTangentFt) > 2.0,
            $"the forced corner's ideal {forced.IdealTangentFt:F2} ft met a cut at {nearest.DistanceAlongArmFt:F2} ft"
        );
    }

    [Fact]
    public void FourWay_OneCornerArcPerArmPair()
    {
        JunctionPlan junction = BuildJunction(
            arms: [(0, 0.0, 800), (1, 90.0, 800), (2, 180.0, 800), (3, 270.0, 800)],
            corners: [(0, 1, 75.0), (1, 2, 75.0), (2, 3, 75.0), (3, 0, 75.0)]
        );

        ArmCutResolver.JunctionCutResult result = Resolve(junction);

        Assert.Equal(result.SurvivingCorners.Count, result.CornerArcs.Count);
        Assert.Equal(result.SurvivingCorners.Count, result.CornerArcs.Select(a => a.CornerId).Distinct().Count());
        Assert.DoesNotContain(result.CornerArcs, a => a.EndpointAtArmA == a.EndpointAtArmB);
    }

    [Fact]
    public void MultiCut_EnforceGap_DemotesWithCornerDemotedWarning()
    {
        JunctionPlan junction = BuildJunctionWithExplicitIdeals(
            arms: [(0, 0.0, 800), (1, 90.0, 800), (2, 180.0, 800), (3, 270.0, 800)],
            corners: [(0, 1, 15.01), (0, 2, 10.0), (0, 3, 18.0)]
        );

        ArmCutResolver.JunctionCutResult result = Resolve(junction);

        Assert.Contains(result.Warnings, w => w.Code == PlanWarning.CornerDemoted);
        var arm0Cuts = CutsOnArm(result, 0).OrderBy(c => c.DistanceAlongArmFt).Select(c => c.DistanceAlongArmFt).ToList();
        if (arm0Cuts.Count >= 2)
        {
            Assert.True(arm0Cuts[1] - arm0Cuts[0] >= FilletConstants.MinArmSegmentGapFt - 0.01);
        }
    }

    [Fact]
    public void Apply_RepairCountersRemainZero_OnSimple90()
    {
        FilletStatistics stats = new FilletArcGenerator().Apply(BuildSimpleIntersectionLayout(), CornerFilletOverrides.None);
        AssertRepairCountersZero(stats);
    }

    [Fact]
    public void Apply_RepairCountersRemainZero_OnThreeWayMultiCut()
    {
        FilletStatistics stats = new FilletArcGenerator().Apply(BuildThreeWayLayout(), CornerFilletOverrides.None);
        AssertRepairCountersZero(stats);
        Assert.True(stats.ArcsCreated >= 3);
    }

    [Fact]
    public void Apply_YPattern_CollinearThroughConnectsStraightArmTangents()
    {
        AirportGroundLayout layout = BuildYPatternLayout();
        new FilletArcGenerator().Apply(layout, CornerFilletOverrides.None);

        // The collinear straight-through arms stay connected end-to-end after filleting.
        int straightNorth = 10;
        int straightSouth = 12;
        Assert.True(HasPath(layout, straightNorth, straightSouth, allowedTaxiways: ["STRAIGHT"]));
    }

    private static void AssertRepairCountersZero(FilletStatistics stats)
    {
        Assert.Equal(0, stats.OrphansRescued);
        Assert.Equal(0, stats.RedundantPreserveEdgesRemoved);
        Assert.Equal(0, stats.DuplicateCornerArcsRemoved);
        Assert.Equal(0, stats.ParallelBypassEdgesRemoved);
        Assert.Equal(0, stats.DirectShortensAdded);
    }

    private static bool HasPath(AirportGroundLayout layout, int startId, int goalId, IReadOnlyList<string> allowedTaxiways)
    {
        var allowed = allowedTaxiways.ToHashSet(StringComparer.Ordinal);
        var visited = new HashSet<int>();
        var queue = new Queue<int>();
        queue.Enqueue(startId);
        visited.Add(startId);

        while (queue.Count > 0)
        {
            int id = queue.Dequeue();
            if (id == goalId)
            {
                return true;
            }

            if (!layout.Nodes.TryGetValue(id, out GroundNode? node))
            {
                continue;
            }

            foreach (IGroundEdge e in node.Edges)
            {
                if (e is not GroundEdge ge || !allowed.Contains(ge.TaxiwayName))
                {
                    continue;
                }

                int next = ge.OtherNode(node).Id;
                if (visited.Add(next))
                {
                    queue.Enqueue(next);
                }
            }
        }

        return false;
    }

    private static ArmCutResolver.JunctionCutResult Resolve(JunctionPlan junction) =>
        ArmCutResolver.Resolve(junction, new ArmCutResolver.CutIds(new CutId(1), new CutId(1_000_000)), new FilletReportCollector());

    private static IEnumerable<ResolvedArmCut> CutsOnArm(ArmCutResolver.JunctionCutResult result, int armId) =>
        result.Cuts.Values.Where(c => c.ArmId == armId);

    private static JunctionPlan PlanAt(AirportGroundLayout layout, int nodeId, FilletReportCollector report)
    {
        GroundNode node = layout.Nodes[nodeId];
        IReadOnlyList<TaxiwayArm> arms = TaxiwayArmBuilder.BuildArms(node, []);
        (IReadOnlyList<CornerSpec> corners, IReadOnlyList<(int, int)> collinear, IReadOnlyList<(int, int)> suppressed) = CornerPlanner.PlanCorners(
            node,
            arms,
            FilletCornerEdits.From([]),
            report
        );
        return new JunctionPlan(nodeId, node, JunctionKind.MultiCorner, collinear.Count > 0, arms, corners, collinear, suppressed);
    }

    private static JunctionPlan BuildJunction(
        (int Id, double BearingDeg, double LengthFt)[] arms,
        (int ArmA, int ArmB, double RequestedRadiusFt)[] corners
    )
    {
        var layout = new AirportGroundLayout { AirportId = "TEST" };
        var junction = new GroundNode
        {
            Id = 0,
            Position = LatLon.Zero,
            Type = GroundNodeType.TaxiwayIntersection,
        };
        layout.Nodes[0] = junction;

        var builtArms = new List<TaxiwayArm>();
        foreach ((int id, double bearing, double lengthFt) in arms)
        {
            double distNm = lengthFt / GeoMath.FeetPerNm;
            var terminal = new GroundNode
            {
                Id = id + 10,
                Position = GeoMath.ProjectPoint(LatLon.Zero, new TrueHeading(bearing), distNm),
                Type = GroundNodeType.TaxiwayIntersection,
            };
            layout.Nodes[terminal.Id] = terminal;
            var edge = new GroundEdge
            {
                Nodes = [junction, terminal],
                TaxiwayName = $"A{id}",
                DistanceNm = distNm,
            };
            layout.Edges.Add(edge);

            TaxiwayWalk.WalkResult walk = TaxiwayWalk.Walk(edge, junction, []);
            builtArms.Add(
                new TaxiwayArm(
                    id,
                    0,
                    edge,
                    edge.TaxiwayName,
                    bearing,
                    walk.AvailableLengthFt,
                    FilletConstants.MaxTangentDistFt,
                    TaxiwayArmTerminus.OtherIntersection,
                    terminal,
                    false,
                    walk
                )
            );
        }

        layout.RebuildAdjacencyLists();

        var cornerSpecs = new List<CornerSpec>();
        int cornerId = 0;
        foreach ((int armA, int armB, double radius) in corners)
        {
            TaxiwayArm a = builtArms.First(x => x.Id == armA);
            TaxiwayArm b = builtArms.First(x => x.Id == armB);
            double turn = FilletGeometry.ComputeTurnAngle(a.BearingFromJunctionDeg, b.BearingFromJunctionDeg);
            double ideal = FilletGeometry.ComputeIdealTangentFt(
                turn,
                radius,
                a.LengthFt,
                b.LengthFt,
                capA: false,
                capB: false,
                a.IntersectionCapFt,
                b.IntersectionCapFt
            );
            cornerSpecs.Add(
                new CornerSpec(
                    cornerId++,
                    0,
                    armA,
                    armB,
                    a.RootEdge,
                    b.RootEdge,
                    turn,
                    radius,
                    ideal,
                    a.BearingFromJunctionDeg,
                    b.BearingFromJunctionDeg,
                    CornerForce.None
                )
            );
        }

        return new JunctionPlan(0, junction, JunctionKind.MultiCorner, false, builtArms, cornerSpecs, [], []);
    }

    private static JunctionPlan BuildJunctionWithExplicitIdeals(
        (int Id, double BearingDeg, double LengthFt)[] arms,
        (int ArmA, int ArmB, double IdealTangentFt)[] corners
    )
    {
        var layout = new AirportGroundLayout { AirportId = "TEST" };
        var junction = new GroundNode
        {
            Id = 0,
            Position = LatLon.Zero,
            Type = GroundNodeType.TaxiwayIntersection,
        };
        layout.Nodes[0] = junction;

        var builtArms = new List<TaxiwayArm>();
        foreach ((int id, double bearing, double lengthFt) in arms)
        {
            double distNm = lengthFt / GeoMath.FeetPerNm;
            var terminal = new GroundNode
            {
                Id = id + 10,
                Position = GeoMath.ProjectPoint(LatLon.Zero, new TrueHeading(bearing), distNm),
                Type = GroundNodeType.TaxiwayIntersection,
            };
            layout.Nodes[terminal.Id] = terminal;
            var edge = new GroundEdge
            {
                Nodes = [junction, terminal],
                TaxiwayName = $"A{id}",
                DistanceNm = distNm,
            };
            layout.Edges.Add(edge);

            TaxiwayWalk.WalkResult walk = TaxiwayWalk.Walk(edge, junction, []);
            builtArms.Add(
                new TaxiwayArm(
                    id,
                    0,
                    edge,
                    edge.TaxiwayName,
                    bearing,
                    walk.AvailableLengthFt,
                    FilletConstants.MaxTangentDistFt,
                    TaxiwayArmTerminus.OtherIntersection,
                    terminal,
                    false,
                    walk
                )
            );
        }

        layout.RebuildAdjacencyLists();

        var cornerSpecs = new List<CornerSpec>();
        int cornerId = 0;
        foreach ((int armA, int armB, double ideal) in corners)
        {
            TaxiwayArm a = builtArms.First(x => x.Id == armA);
            TaxiwayArm b = builtArms.First(x => x.Id == armB);
            double turn = FilletGeometry.ComputeTurnAngle(a.BearingFromJunctionDeg, b.BearingFromJunctionDeg);
            cornerSpecs.Add(
                new CornerSpec(
                    cornerId++,
                    0,
                    armA,
                    armB,
                    a.RootEdge,
                    b.RootEdge,
                    turn,
                    75.0,
                    ideal,
                    a.BearingFromJunctionDeg,
                    b.BearingFromJunctionDeg,
                    CornerForce.None
                )
            );
        }

        return new JunctionPlan(0, junction, JunctionKind.MultiCorner, false, builtArms, cornerSpecs, [], []);
    }

    private static AirportGroundLayout BuildSharedArmLayout(double sharedLengthFt)
    {
        var layout = new AirportGroundLayout { AirportId = "TEST" };
        double sharedNm = sharedLengthFt / GeoMath.FeetPerNm;
        double legNm = 400.0 / GeoMath.FeetPerNm;

        var j1 = new GroundNode
        {
            Id = 1,
            Position = LatLon.Zero,
            Type = GroundNodeType.TaxiwayIntersection,
        };
        var j2 = new GroundNode
        {
            Id = 2,
            Position = GeoMath.ProjectPoint(LatLon.Zero, new TrueHeading(0), sharedNm),
            Type = GroundNodeType.TaxiwayIntersection,
        };
        var north = new GroundNode
        {
            Id = 11,
            Position = GeoMath.ProjectPoint(j1.Position, new TrueHeading(90), legNm),
            Type = GroundNodeType.TaxiwayIntersection,
        };
        var south = new GroundNode
        {
            Id = 12,
            Position = GeoMath.ProjectPoint(j2.Position, new TrueHeading(270), legNm),
            Type = GroundNodeType.TaxiwayIntersection,
        };

        foreach (GroundNode? n in new[] { j1, j2, north, south })
        {
            layout.Nodes[n.Id] = n;
        }

        void Add(GroundNode a, GroundNode b, string twy)
        {
            layout.Edges.Add(
                new GroundEdge
                {
                    Nodes = [a, b],
                    TaxiwayName = twy,
                    DistanceNm = GeoMath.DistanceNm(a.Position, b.Position),
                }
            );
        }

        Add(j1, j2, "SHARED");
        Add(j1, north, "N");
        Add(j2, south, "S");

        layout.RebuildAdjacencyLists();
        return layout;
    }

    private static AirportGroundLayout BuildThreeWayLayout()
    {
        var layout = new AirportGroundLayout { AirportId = "TEST" };
        var junction = new GroundNode
        {
            Id = 0,
            Position = LatLon.Zero,
            Type = GroundNodeType.TaxiwayIntersection,
        };
        layout.Nodes[0] = junction;

        double distNm = 800.0 / GeoMath.FeetPerNm;
        foreach ((int id, double bearing) in new[] { (1, 0.0), (2, 100.0), (3, 200.0) })
        {
            LatLon pos = GeoMath.ProjectPoint(LatLon.Zero, new TrueHeading(bearing), distNm);
            var node = new GroundNode
            {
                Id = id,
                Position = pos,
                Type = GroundNodeType.TaxiwayIntersection,
            };
            layout.Nodes[id] = node;
            layout.Edges.Add(
                new GroundEdge
                {
                    Nodes = [junction, node],
                    TaxiwayName = $"T{id}",
                    DistanceNm = distNm,
                }
            );
        }

        layout.RebuildAdjacencyLists();
        return layout;
    }

    private static AirportGroundLayout BuildYPatternLayout()
    {
        var layout = new AirportGroundLayout { AirportId = "TEST" };
        var junction = new GroundNode
        {
            Id = 0,
            Position = LatLon.Zero,
            Type = GroundNodeType.TaxiwayIntersection,
        };
        layout.Nodes[0] = junction;

        double distNm = 800.0 / GeoMath.FeetPerNm;
        void AddArm(int nodeId, double bearingDeg, string taxiway)
        {
            LatLon pos = GeoMath.ProjectPoint(LatLon.Zero, new TrueHeading(bearingDeg), distNm);
            var node = new GroundNode
            {
                Id = nodeId,
                Position = pos,
                Type = GroundNodeType.TaxiwayIntersection,
            };
            layout.Nodes[nodeId] = node;
            layout.Edges.Add(
                new GroundEdge
                {
                    Nodes = [junction, node],
                    TaxiwayName = taxiway,
                    DistanceNm = distNm,
                }
            );
        }

        AddArm(10, 0.0, "STRAIGHT");
        AddArm(11, 89.0, "BRANCH");
        AddArm(12, 179.0, "STRAIGHT");

        layout.RebuildAdjacencyLists();
        return layout;
    }

    private static AirportGroundLayout BuildSimpleIntersectionLayout()
    {
        var layout = new AirportGroundLayout { AirportId = "TEST" };
        var intersection = new GroundNode
        {
            Id = 0,
            Position = LatLon.Zero,
            Type = GroundNodeType.TaxiwayIntersection,
        };
        layout.Nodes[0] = intersection;

        for (int i = 0; i < 2; i++)
        {
            int id = i + 1;
            var node = new GroundNode
            {
                Id = id,
                Position = new LatLon(i == 0 ? 0.01 : 0, i == 0 ? 0 : 0.01),
                Type = GroundNodeType.TaxiwayIntersection,
            };
            layout.Nodes[id] = node;
            layout.Edges.Add(
                new GroundEdge
                {
                    Nodes = [intersection, node],
                    TaxiwayName = $"T{id}",
                    DistanceNm = GeoMath.DistanceNm(LatLon.Zero, node.Position),
                }
            );
        }

        layout.RebuildAdjacencyLists();
        return layout;
    }
}
