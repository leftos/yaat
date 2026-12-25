using System.Globalization;
using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Data.Faa;
using Yaat.Sim.LiveTraffic;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Ground;
using Yaat.Sim.Simulation;

namespace Yaat.Sim.Tests.Simulation.GroundConflict;

/// <summary>
/// The one ground priority order (YAAT-3940): every handler that picks who holds between two ground aircraft reads the same
/// order. Runway rank reaches the converging and same-edge head-on handlers too, and the same-edge head-on holder no longer
/// comes from the route each has left. Staged on the route an SFO arrival is given up T and A from the 28L bar, real layout.
/// </summary>
[Collection("GroundConflictDebugSink")]
public class GroundPriorityOrderTests
{
    private const double TaxiKts = 10.0;

    /// <summary>The least length of the line edge a same-edge head-on pair is staged on, feet.</summary>
    private const double HeadOnEdgeMinFt = 100.0;

    /// <summary>How far in from each end of that edge the two aircraft stand, feet.</summary>
    private const double HeadOnInsetFt = 10.0;

    /// <summary>The farthest apart the head-on pair stands, feet: inside the same-edge head-on stop distance.</summary>
    private const double HeadOnApartFt = 240.0;

    private const string HeadOnType = "C172";

    private const double SideTurnDeg = 45.0;
    private const double SideEdgeMinFt = 60.0;

    private static readonly DateTime PinnedSessionStartUtc = new(2026, 12, 18, 0, 0, 0, DateTimeKind.Utc);

    private readonly ITestOutputHelper _output;

    public GroundPriorityOrderTests(ITestOutputHelper output)
    {
        TestVnasData.EnsureInitialized();
        _output = output;
    }

    /// <summary>
    /// A runway crosser of SFO 28L taxiing back down the arrival's line toward the runway, its route running on through its
    /// bars across 28L, 200 ft short of a junction it reaches before its far bar, and a plain taxier joining from the side at a
    /// point 200 ft along the side approach, over 121.1 ft straight from the junction so at 10 kt it can stop before it, outside
    /// the crosser's path corridor: the crosser is the farther from the shared node, yet the node lies within its way off the
    /// runway, so runway rank puts it first, the taxier yields to it and the crosser is not held.
    /// The crosser's callsign is the higher, so the callsign order would hold it: the rank decides.
    /// </summary>
    [Fact]
    public void Converging_RunwayCrosserFartherFromTheNode_TheTaxierYields()
    {
        if (ArrivalLine() is not { } line)
        {
            return;
        }

        (int k, GroundEdge side) = SideJunction(line);
        GroundNode junction = line.Segments[k].Edge.FromNode;
        GroundNode far = side.OtherNode(junction);
        AircraftState crosser = TowardTheRunway(line, "ZZZ1", LineFt(line, k) + CrosserNodeFt);
        MakeCrosser(line, crosser);
        (LatLon from, _) = SideApproach(junction, side, TaxierNodeFt);
        double taxierToJunctionFt = FeetBetween(from, junction.Position);
        _output.WriteLine($"taxier {taxierToJunctionFt:F1} ft straight from the junction (needs more than 121.1 ft at 10 kt)");
        Assert.True(
            taxierToJunctionFt > 121.1,
            $"staging: the taxier is {taxierToJunctionFt:F1} ft straight from the junction, inside the 121.1 ft it needs to stop at 10 kt"
        );
        AircraftState taxier = Taxier("AAA2", from, GeoMath.BearingTo(from, junction.Position), Route([AlongEdge(side, far, junction)]), HeadOnType);
        AssertOutsideThePathCorridor(crosser, taxier);

        List<string> log = OnePass(line.Layout, crosser, taxier);

        Assert.True(taxier.Ground.AutoYieldTarget == "ZZZ1", $"the taxier yields to {taxier.Ground.AutoYieldTarget ?? "nobody"}");
        Assert.Contains(log, l => l.Contains("→ AAA2 yields to ZZZ1", StringComparison.Ordinal));
        Assert.True((crosser.Ground.SpeedLimit is null) || (crosser.Ground.SpeedLimit > 0), $"the crosser is held at {crosser.Ground.SpeedLimit}");
    }

    /// <summary>Sim-seconds the crosser of the many-tick convergence test has to pass the junction (hang guard).</summary>
    private const int CrosserPassBudgetSeconds = 120;

    /// <summary>
    /// The same crosser and taxier ticked through the real engine: the taxier creeps toward the junction at its taxi speed and
    /// yields while the crosser is short of the junction, and the crosser is never held by the detector before it passes.
    /// </summary>
    [Fact]
    public void Converging_RunwayCrosserFartherFromTheNode_OverManyTicks_TheCrosserIsNeverLimitedBeforeTheJunction()
    {
        if (PinnedSfoGround() is not { } ground)
        {
            return;
        }

        Line line = ArrivalLineIn(ground);
        ground.Engine.RemoveFromWorld("ARR1");
        (int k, GroundEdge side) = SideJunction(line);
        GroundNode junction = line.Segments[k].Edge.FromNode;
        GroundNode far = side.OtherNode(junction);
        AircraftState crosser = TowardTheRunway(line, "ZZZ1", LineFt(line, k) + CrosserNodeFt);
        CrossingRunwayPhase crosserPhase = MakeCrosser(line, crosser);
        (LatLon from, _) = SideApproach(junction, side, TaxierNodeFt);
        AircraftState taxier = Taxier("AAA2", from, GeoMath.BearingTo(from, junction.Position), Route([AlongEdge(side, far, junction)]), HeadOnType);
        AddToEngine(ground, crosser, crosserPhase);
        AddToEngine(ground, taxier, new TaxiingPhase());

        double junctionFt = LineFt(line, k);
        int passedAt = -1;
        bool taxierYielded = false;
        var crosserLimits = new List<string>();
        GroundConflictDetector.DebugSink = line =>
        {
            if (line.Contains("[ApplyMinLimit] ZZZ1:", StringComparison.Ordinal))
            {
                crosserLimits.Add(line);
            }
        };
        try
        {
            for (int second = 1; second <= CrosserPassBudgetSeconds; second++)
            {
                int limitsBefore = crosserLimits.Count;
                ground.Engine.TickOneSecond();
                double alongFt = AlongLineFt(line, crosser.Position);
                bool passed = alongFt <= junctionFt;
                taxierYielded |= string.Equals(taxier.Ground.AutoYieldTarget, crosser.Callsign, StringComparison.OrdinalIgnoreCase);
                _output.WriteLine(
                    $"t={second} crosser gs={crosser.GroundSpeed:F1} limit={FormatLimit(crosser)} yield={crosser.Ground.AutoYieldTarget ?? "-"} "
                        + $"along={alongFt:F0}ft | taxier gs={taxier.GroundSpeed:F1} limit={FormatLimit(taxier)} "
                        + $"yield={taxier.Ground.AutoYieldTarget ?? "-"} dist={FeetBetween(crosser.Position, taxier.Position):F0}ft"
                );
                if (passed)
                {
                    passedAt = second;
                    break;
                }

                Assert.True(
                    (crosser.Ground.SpeedLimit is null) || (crosser.Ground.SpeedLimit > 0.0),
                    $"t={second}: the crosser was stopped before it passed the junction (limit {FormatLimit(crosser)})"
                );
                Assert.False(
                    string.Equals(crosser.Ground.AutoYieldTarget, taxier.Callsign, StringComparison.OrdinalIgnoreCase),
                    $"t={second}: the crosser yielded to the taxier before it passed the junction"
                );
                string? convergenceCurve = crosserLimits
                    .Skip(limitsBefore)
                    .FirstOrDefault(line =>
                        line.Contains($"reason={GroundConflictDetector.ConvergenceCrossingStopCurveReason} ", StringComparison.Ordinal)
                    );
                Assert.True(
                    convergenceCurve is null,
                    $"t={second}: the crosser's speed limit is the convergence crossing stop curve before it passed the junction: {convergenceCurve}"
                );
            }
        }
        finally
        {
            GroundConflictDetector.DebugSink = null;
        }

        Assert.True(passedAt > 0, $"the crosser never passed the junction within {CrosserPassBudgetSeconds} sim-seconds");
        Assert.True(taxierYielded, "the taxier never yielded to the crosser");
    }

    /// <summary>How far (ft) the converging crosser stands from the shared junction.</summary>
    private const double CrosserNodeFt = 200.0;

    /// <summary>How far (ft) along the side approach the converging taxier stands from the shared junction.</summary>
    private const double TaxierNodeFt = 200.0;

    /// <summary>
    /// A C172 <paramref name="alongFt"/> along the line facing back toward its start, routed back along the line to its start
    /// and on across SFO 28L to the far bar of <see cref="MakeCrosser"/>'s crossing.
    /// </summary>
    private static AircraftState TowardTheRunway(Line line, string callsign, double alongFt)
    {
        (LatLon at, int j) = AlongLine(line, alongFt);
        GroundNode start = line.Segments[0].Edge.FromNode;
        (_, int targetNodeId) = Sfo28LCrossingBars(line.Layout, start.Position);
        List<TaxiRouteSegment> back = [.. Enumerable.Range(0, j + 1).Reverse().Select(i => Reversed(line.Segments[i]))];
        List<TaxiRouteSegment> across = PathBetween(start, line.Layout.Nodes[targetNodeId]);
        return Taxier(callsign, at, SegmentBearing(back[0]), Route([.. back, .. across]), HeadOnType);
    }

    /// <summary>The fewest straight edges from <paramref name="from"/> to <paramref name="to"/>, as route segments.</summary>
    private static List<TaxiRouteSegment> PathBetween(GroundNode from, GroundNode to)
    {
        var cameBy = new Dictionary<GroundNode, (GroundNode From, GroundEdge Edge)>();
        var queue = new Queue<GroundNode>([from]);
        while (queue.TryDequeue(out GroundNode? node) && !ReferenceEquals(node, to))
        {
            foreach (GroundEdge edge in node.Edges.OfType<GroundEdge>())
            {
                GroundNode next = edge.OtherNode(node);
                if (!ReferenceEquals(next, from) && cameBy.TryAdd(next, (node, edge)))
                {
                    queue.Enqueue(next);
                }
            }
        }

        var path = new List<TaxiRouteSegment>();
        for (GroundNode at = to; !ReferenceEquals(at, from); at = cameBy[at].From)
        {
            (GroundNode prev, GroundEdge edge) = cameBy[at];
            var directed = new DirectionalEdge
            {
                Edge = edge,
                FromNode = prev,
                ToNode = at,
            };
            path.Insert(0, new TaxiRouteSegment { Edge = directed, TaxiwayName = edge.TaxiwayName });
        }

        return path;
    }

    /// <summary>
    /// The way into <paramref name="junction"/> along <paramref name="side"/> from <paramref name="distFt"/> out: the side edge, and
    /// past its far end the straightest straight taxiway edge on, as route segments into the junction, and the point that far
    /// out along them.
    /// </summary>
    private static (LatLon From, List<TaxiRouteSegment> Approach) SideApproach(GroundNode junction, GroundEdge side, double distFt)
    {
        var approach = new List<TaxiRouteSegment>();
        (GroundNode near, GroundEdge edge, double leftFt) = (junction, side, distFt);
        while (true)
        {
            GroundNode outer = edge.OtherNode(near);
            approach.Insert(
                0,
                new TaxiRouteSegment
                {
                    Edge = new DirectionalEdge
                    {
                        Edge = edge,
                        FromNode = outer,
                        ToNode = near,
                    },
                    TaxiwayName = edge.TaxiwayName,
                }
            );
            double edgeFt = FeetBetween(near.Position, outer.Position);
            if (leftFt <= edgeFt)
            {
                return (FollowCornerGeometry.Between(near.Position, outer.Position, leftFt / edgeFt), approach);
            }

            double outDeg = Bearing(near, outer);
            GroundNode from = near;
            edge =
                outer
                    .Edges.OfType<GroundEdge>()
                    .Where(e => !ReferenceEquals(e, edge) && !e.IsRunwayCenterline && !e.IsRamp && !ReferenceEquals(e.OtherNode(outer), from))
                    .MinBy(e => TurnDeg(outDeg, Bearing(outer, e.OtherNode(outer))))
                ?? throw new InvalidOperationException($"no taxiway edge leads on from node {outer.Id}, {distFt - leftFt:F0} ft out");
            (near, leftFt) = (outer, leftFt - edgeFt);
        }
    }

    /// <summary>
    /// The staging puts <paramref name="taxier"/> farther off <paramref name="crosser"/>'s track than the two half-spans and the
    /// wingtip margin, so the crosser's own closing check does not see it in its path.
    /// </summary>
    private static void AssertOutsideThePathCorridor(AircraftState crosser, AircraftState taxier)
    {
        double distFt = FeetBetween(crosser.Position, taxier.Position);
        double offDeg = TurnDeg(crosser.TrueHeading.Degrees, GeoMath.BearingTo(crosser.Position, taxier.Position));
        double lateralFt = distFt * Math.Sin(Math.Min(offDeg, 90.0) * Math.PI / 180.0);
        double spanFt = Assert.IsType<double>(FaaAircraftDatabase.Get(HeadOnType)?.WingspanFt);
        double corridorFt = spanFt + GroundOutlineSweep.WingtipBufferFt;
        Assert.True(
            lateralFt > corridorFt,
            $"staging: the taxier is {lateralFt:F0} ft off the crosser's track, inside its {corridorFt:F0} ft corridor"
        );
    }

    /// <summary>
    /// A runway crosser with three segments of route left nose to nose on one T edge with a plain taxier with one: the route
    /// count would hold the crosser, and so would the callsign order (the crosser's is the higher), but runway rank holds the
    /// taxier.
    /// </summary>
    [Fact]
    public void SameEdgeHeadOn_RunwayCrosserWithMoreRouteLeft_TheTaxierHolds()
    {
        if (ArrivalLine() is not { } line)
        {
            return;
        }

        (AircraftState crosser, AircraftState taxier) = HeadOnPair(line, "ZZZ1", "AAA1");
        MakeCrosser(line, crosser);

        List<string> log = OnePass(line.Layout, crosser, taxier);

        Assert.True(taxier.Ground.SpeedLimit == 0.0, $"the taxier's limit is {taxier.Ground.SpeedLimit}: " + string.Join(" | ", log));
        Assert.True((crosser.Ground.SpeedLimit is null) || (crosser.Ground.SpeedLimit > 0), $"the crosser is held at {crosser.Ground.SpeedLimit}");
    }

    /// <summary>
    /// Two plain taxiers nose to nose on one T edge, the lower callsign with three segments of route left and the higher with
    /// one: the route count is no longer a key, so the callsign order holds the higher callsign.
    /// </summary>
    [Fact]
    public void SameEdgeHeadOn_UnequalRoutes_TheHigherCallsignHolds()
    {
        if (ArrivalLine() is not { } line)
        {
            return;
        }

        (AircraftState longer, AircraftState shorter) = HeadOnPair(line, "AAA1", "ZZZ1");

        List<string> log = OnePass(line.Layout, longer, shorter);

        Assert.True(shorter.Ground.SpeedLimit == 0.0, $"ZZZ1's limit is {shorter.Ground.SpeedLimit}: " + string.Join(" | ", log));
        Assert.True((longer.Ground.SpeedLimit is null) || (longer.Ground.SpeedLimit > 0), $"AAA1 is held at {longer.Ground.SpeedLimit}");
    }

    /// <summary>The most apart (ft) the moving vacater and its taxier are staged: within the same-edge head-on stop distance.</summary>
    private const double VacaterApartFt = 220.0;

    /// <summary>Clearance (ft) kept from the end node of the exit edge when a taxier is placed on it.</summary>
    private const double ExitEdgeEndInsetFt = 20.0;

    /// <summary>How much nearer (ft) the converging taxier is placed to the shared node than the vacater, so the ETA key decides.</summary>
    private const double ConvergingNearerFt = 50.0;

    /// <summary>Least distance (ft) the shared node stands from the vacater along the exit's continuation, so both can stop.</summary>
    private const double ConvergingMinNodeFt = 180.0;

    /// <summary>Farthest (ft) the shared node stands from the vacater, so the pair stays close on the taxiway.</summary>
    private const double ConvergingMaxSharedFt = 600.0;

    /// <summary>Least distance (ft) the converging taxier stands from the shared node, so it can stop before it too.</summary>
    private const double ConvergingMinTaxiFt = 120.0;

    /// <summary>Half a B77W's length (ft): the vacater's closing-direction look-ahead.</summary>
    private const double VacaterLookAheadFt = 125.0;

    /// <summary>Most lateral offset (ft) the converging taxier may have off the vacater's look-ahead and still lie in its path.</summary>
    private const double ConvergingCorridorFt = 150.0;

    /// <summary>The convergence look-ahead (ft) <see cref="GroundConflictDetector.FindSharedUpcomingNode"/> reads routes over.</summary>
    private const double ConvergingLookaheadFt = 1500.0;

    /// <summary>
    /// A moving B77W vacater — its runway exit phase active, its tail over SFO 28R's strict pavement — nose to nose on the exit
    /// edge with a taxier in its path: the vacater does not keep runway rank against traffic in its path, the remaining keys
    /// decide, and its higher callsign makes the callsign key hold it.
    /// </summary>
    [Fact]
    public void SameEdgeHeadOn_MovingVacaterNoseToNoseWithATaxier_LosesRunwayRank()
    {
        if (VacaterPose() is not { } pose)
        {
            return;
        }

        (GroundEdge edge, GroundNode behind, GroundNode ahead, double aheadFt) = PoseExit(pose);
        TaxiRouteSegment toBar = AlongEdge(edge, behind, ahead);
        AircraftState vacater = MovingVacater(pose, "ZZZ1", Route([toBar]));
        double apartFt = Math.Min(VacaterApartFt, aheadFt * 0.6);
        Assert.True(apartFt > 10.0, $"staging: only {aheadFt:F0} ft of the exit edge lies ahead of the vacater");
        var exitHeading = new TrueHeading(GeoMath.BearingTo(pose.Position, ahead.Position));
        LatLon taxierAt = GeoMath.ProjectPoint(pose.Position, exitHeading, apartFt / GeoMath.FeetPerNm);
        AircraftState taxier = Taxier("AAA1", taxierAt, (exitHeading.Degrees + 180.0) % 360.0, Route([Reversed(toBar)]), HeadOnType);

        List<string> log = OnePass(pose.Layout, vacater, taxier);

        Assert.Contains(log, l => l.Contains("→ SameEdgeHeadOn", StringComparison.Ordinal));
        Assert.True(vacater.Ground.SpeedLimit == 0.0, $"the moving vacater holds by the callsign key: " + string.Join(" | ", log));
        Assert.Contains(
            log,
            l => l.Contains("[SameEdgeHeadOn]", StringComparison.Ordinal) && l.Contains("by=lower callsign, holder=ZZZ1", StringComparison.Ordinal)
        );
        Assert.True((taxier.Ground.SpeedLimit is null) || (taxier.Ground.SpeedLimit > 0), $"the taxier is held at {taxier.Ground.SpeedLimit}");
    }

    /// <summary>
    /// The same moving vacater in a convergence with a taxier along the taxiway past its exit bar, ahead in its path and nearer
    /// the shared node: the vacater does not keep runway rank against traffic in its path, and the remaining keys hold the
    /// farther vacater.
    /// </summary>
    [Fact]
    public void Converging_MovingVacaterWithTheTaxierInItsPath_LosesRunwayRank()
    {
        if (VacaterPose() is not { } pose)
        {
            return;
        }

        (GroundEdge edge, GroundNode behind, GroundNode ahead, _) = PoseExit(pose);
        (TaxiRoute vacaterRoute, GroundNode shared, GroundEdge taxiEdge, GroundNode taxiOuter, double sharedFt, double taxiFt) = ConvergingStaging(
            pose,
            edge,
            behind,
            ahead
        );
        _output.WriteLine($"shared node {shared.Id}: vacater {sharedFt:F0} ft, taxier {taxiFt:F0} ft");
        AircraftState vacater = MovingVacater(pose, "ZZZ1", vacaterRoute);
        double taxiEdgeFt = FeetBetween(shared.Position, taxiOuter.Position);
        LatLon taxierAt = FollowCornerGeometry.Between(shared.Position, taxiOuter.Position, taxiFt / taxiEdgeFt);
        double headingToNode = GeoMath.BearingTo(taxierAt, shared.Position);
        AircraftState taxier = Taxier("AAA1", taxierAt, headingToNode, Route([AlongEdge(taxiEdge, taxiOuter, shared)]), HeadOnType);

        List<string> log = OnePass(pose.Layout, vacater, taxier);

        Assert.Contains(log, l => l.Contains("→ Converging", StringComparison.Ordinal));
        Assert.True(
            vacater.Ground.AutoYieldTarget == "AAA1",
            $"the vacater yields to {vacater.Ground.AutoYieldTarget ?? "nobody"}: " + string.Join(" | ", log)
        );
        Assert.Contains(
            log,
            l => l.Contains("[Convergence]", StringComparison.Ordinal) && l.Contains("→ ZZZ1 yields to AAA1", StringComparison.Ordinal)
        );
        Assert.True((taxier.Ground.SpeedLimit is null) || (taxier.Ground.SpeedLimit > 0), $"the taxier is held at {taxier.Ground.SpeedLimit}");
        (AircraftState holder, string reason) = GroundConflictDetector.ConvergenceHolder(vacater, sharedFt, taxier, taxiFt, shared.Id);
        Assert.Same(vacater, holder);
        Assert.NotEqual("runway rank", reason);
    }

    /// <summary>
    /// A plain taxier 40 ft from the shared junction at 15 kt and a runway crosser 600 ft from it, the node within the crosser's
    /// way off the runway: the taxier's firm-braking stop distance no longer fits before the zone, so the physics relation sends
    /// the taxier first and holds the crosser, ahead of the crosser's runway rank.
    /// </summary>
    [Fact]
    public void Converging_TaxierThatCannotStopBeforeTheNode_GoesFirst_AgainstARunwayCrosser()
    {
        if (ArrivalLine() is not { } line)
        {
            return;
        }

        (int k, GroundEdge side) = SideJunction(line);
        GroundNode junction = line.Segments[k].Edge.FromNode;
        AircraftState crosser = TowardTheRunway(line, "ZZZ1", LineFt(line, k) + CrosserNodeFt);
        MakeCrosser(line, crosser);
        (LatLon from, List<TaxiRouteSegment> approach) = SideApproach(junction, side, 40.0);
        AircraftState taxier = Taxier("AAA2", from, SegmentBearing(approach[0]), Route([.. approach, Reversed(line.Segments[k - 1])]), HeadOnType);
        taxier.IndicatedAirspeed = 15.0;

        (AircraftState holder, string reason) = GroundConflictDetector.ConvergenceHolder(crosser, 600.0, taxier, 40.0, junction.Id);

        Assert.Same(crosser, holder);
        Assert.Equal("cannot stop before the zone", reason);
    }

    /// <summary>
    /// A plain taxier 40 ft from the shared junction at 5 kt and a runway crosser 600 ft from it, the node within the crosser's
    /// way off the runway: the taxier's firm-braking stop distance fits short of the node, so the physics relation does not send
    /// it first and the crosser's runway rank holds the taxier.
    /// </summary>
    [Fact]
    public void Converging_TaxierThatCanStopShortOfTheNode_TheCrossersRankDecides()
    {
        if (ArrivalLine() is not { } line)
        {
            return;
        }

        (int k, GroundEdge side) = SideJunction(line);
        GroundNode junction = line.Segments[k].Edge.FromNode;
        AircraftState crosser = TowardTheRunway(line, "ZZZ1", LineFt(line, k) + CrosserNodeFt);
        MakeCrosser(line, crosser);
        (LatLon from, List<TaxiRouteSegment> approach) = SideApproach(junction, side, 40.0);
        AircraftState taxier = Taxier("AAA2", from, SegmentBearing(approach[0]), Route([.. approach, Reversed(line.Segments[k - 1])]), HeadOnType);
        taxier.IndicatedAirspeed = 5.0;

        (AircraftState holder, string reason) = GroundConflictDetector.ConvergenceHolder(crosser, 600.0, taxier, 40.0, junction.Id);

        Assert.Same(taxier, holder);
        Assert.Equal("runway rank", reason);
    }

    /// <summary>
    /// The same converging pair with the taxier stopped 40 ft from the shared junction: a stopped aircraft can always hold, so the
    /// physics relation does not send it first and the crosser's runway rank holds the taxier.
    /// </summary>
    [Fact]
    public void Converging_StoppedTaxierNearTheNode_DoesNotWinByPhysics_TheCrossersRankDecides()
    {
        if (ArrivalLine() is not { } line)
        {
            return;
        }

        (int k, GroundEdge side) = SideJunction(line);
        GroundNode junction = line.Segments[k].Edge.FromNode;
        AircraftState crosser = TowardTheRunway(line, "ZZZ1", LineFt(line, k) + CrosserNodeFt);
        MakeCrosser(line, crosser);
        (LatLon from, List<TaxiRouteSegment> approach) = SideApproach(junction, side, 40.0);
        AircraftState taxier = Taxier("AAA2", from, SegmentBearing(approach[0]), Route([.. approach, Reversed(line.Segments[k - 1])]), HeadOnType);
        taxier.IndicatedAirspeed = 0.0;

        (AircraftState holder, string reason) = GroundConflictDetector.ConvergenceHolder(crosser, 600.0, taxier, 40.0, junction.Id);

        Assert.Same(taxier, holder);
        Assert.Equal("runway rank", reason);
    }

    /// <summary>
    /// A FOLLOWG follower at 15 kt 40 ft from a node its own slow lead also converges on: the follower holds by the lead-chain
    /// relation, ahead of the physics relation that would otherwise send a follower that cannot stop first.
    /// </summary>
    [Fact]
    public void Converging_FollowerThatCannotStop_StillYieldsToItsOwnLead()
    {
        if (ArrivalLine() is not { } line)
        {
            return;
        }

        (int k, GroundEdge side) = SideJunction(line);
        GroundNode junction = line.Segments[k].Edge.FromNode;
        AircraftState lead = TowardTheRunway(line, "LEAD1", LineFt(line, k) + CrosserNodeFt);
        lead.IndicatedAirspeed = 5.0;
        (LatLon from, List<TaxiRouteSegment> approach) = SideApproach(junction, side, 40.0);
        AircraftState follower = Taxier("ZZZ1", from, SegmentBearing(approach[0]), Route([.. approach, Reversed(line.Segments[k - 1])]), HeadOnType);
        follower.IndicatedAirspeed = 15.0;
        follower.Phases = new PhaseList();
        follower.Phases.Add(new FollowingPhase(lead.Callsign));

        (AircraftState holder, string reason) = GroundConflictDetector.ConvergenceHolder(follower, 40.0, lead, CrosserNodeFt, junction.Id);

        Assert.Same(follower, holder);
        Assert.Equal("lead chain", reason);
    }

    /// <summary>
    /// The comparator: over aircraft staged on SFO's real layout — two plain taxiers on the arrival's line, a 28L crosser, a
    /// live-traffic shadow and two pushes off D2 and F6 — every handler names the same holder for the same pair, the order is
    /// antisymmetric (swap the two and the same aircraft holds), and no three aircraft go round in a cycle. The mutual stop is
    /// asked with the pair closing nose to nose (no relation, no meeting point, no right-hand rule) and the convergence with the
    /// pair equally far from the node, so a pair-local key can decide only where the global keys tie; the pusher tie-break is
    /// asked of the two pushes only, once its relations have not decided.
    /// </summary>
    [Fact]
    public void Comparator_EveryHandlerNamesTheSameHolder_Antisymmetric_Acyclic()
    {
        if (ArrivalLine() is not { } line)
        {
            return;
        }

        AircraftState[] staged = StagedParty(line);
        var reasons = new HashSet<string>(StringComparer.Ordinal);
        foreach (AircraftState x in staged)
        {
            foreach (AircraftState y in staged.Where(y => !ReferenceEquals(x, y)))
            {
                reasons.Add(AssertHandlersAgree(x, y));
            }
        }

        _output.WriteLine($"keys that decided: {string.Join(", ", reasons)}");
        Assert.Subset(reasons, new HashSet<string>(["shadow", "runway rank", "lower callsign"], StringComparer.Ordinal));
        Assert.True(reasons.Overlaps(["committed push", "push off a stand", "moved further"]), "no push key decided a pair");

        foreach (AircraftState x in staged)
        {
            foreach (AircraftState y in staged.Where(y => !ReferenceEquals(x, y) && Goes(x, y)))
            {
                foreach (AircraftState z in staged.Where(z => !ReferenceEquals(z, x) && !ReferenceEquals(z, y) && Goes(y, z)))
                {
                    Assert.False(
                        Goes(z, x),
                        $"{x.Callsign} goes before {y.Callsign}, {y.Callsign} before {z.Callsign} and {z.Callsign} before {x.Callsign}"
                    );
                }
            }
        }
    }

    private static readonly string[] GlobalReasons =
    [
        "shadow",
        "runway rank",
        "committed push",
        "push off a stand",
        "follower keeps its place",
        "moved further",
    ];

    private string AssertHandlersAgree(AircraftState x, AircraftState y)
    {
        (AircraftState holder, string reason) = GroundConflictDetector.SameEdgeHeadOnHolder(x, y);
        _output.WriteLine($"{x.Callsign} / {y.Callsign}: {holder.Callsign} holds by {reason}");
        Assert.Same(holder, GroundConflictDetector.SameEdgeHeadOnHolder(y, x).Holder);

        double xToY = GeoMath.BearingTo(x.Position, y.Position);
        double yToX = GeoMath.BearingTo(y.Position, x.Position);
        Assert.Same(holder, GroundConflictDetector.ChooseMutualStopHolder(x, xToY, y, yToX));
        Assert.Same(holder, GroundConflictDetector.ChooseMutualStopHolder(y, yToX, x, xToY));

        (AircraftState convergence, string convergenceReason) = GroundConflictDetector.ConvergenceHolder(x, NodeFt, y, NodeFt, sharedNodeId: null);
        Assert.Same(convergence, GroundConflictDetector.ConvergenceHolder(y, NodeFt, x, NodeFt, sharedNodeId: null).Holder);
        if (GlobalReasons.Contains(reason, StringComparer.Ordinal))
        {
            Assert.Same(holder, convergence);
            Assert.Equal(reason, convergenceReason);
        }

        if (IsPush(x) && IsPush(y))
        {
            (AircraftState winner, string pushReason) = GroundConflictDetector.ChoosePushbackPairWinner(x, y);
            Assert.Same(winner, GroundConflictDetector.ChoosePushbackPairWinner(y, x).Winner);
            if (!PushRelations.Contains(pushReason, StringComparer.Ordinal))
            {
                Assert.NotSame(holder, winner);
                Assert.Equal(reason, pushReason);
            }
        }

        if (GroundConflictDetector.PusherOutranksMover(x, y))
        {
            Assert.Same(y, holder);
        }

        return reason;
    }

    private static readonly string[] PushRelations = ["shadow", "push leg clears"];

    /// <summary>How far from the shared node both aircraft of a convergence pair are placed, feet.</summary>
    private const double NodeFt = 200.0;

    /// <summary>Whether <paramref name="x"/> goes and <paramref name="y"/> holds when the two meet nose to nose.</summary>
    private static bool Goes(AircraftState x, AircraftState y) => ReferenceEquals(GroundConflictDetector.SameEdgeHeadOnHolder(x, y).Holder, y);

    private static bool IsPush(AircraftState ac) => ac.Phases?.CurrentPhase is PushbackPhase;

    /// <summary>
    /// The staged aircraft: plain taxiers on the line 300 ft and 500 ft along it, a 28L crosser 100 ft along it, a live-traffic
    /// shadow 700 ft along it and two pushes, off D2 40 ft and off F6 60 ft.
    /// </summary>
    private static AircraftState[] StagedParty(Line line)
    {
        AircraftState plainLow = OnTheLine(line, "BBB1", 300.0, segmentCount: 3, "B738");
        AircraftState plainHigh = OnTheLine(line, "MMM1", 500.0, segmentCount: 3, "B738");
        AircraftState crosser = OnTheLine(line, "XXX1", 100.0, segmentCount: 3, "B738");
        MakeCrosser(line, crosser);
        AircraftState shadow = OnTheLine(line, "SSS1", 700.0, segmentCount: 3, "B738");
        shadow.LiveTraffic = new AircraftLiveTraffic();
        return [plainLow, plainHigh, crosser, shadow, PushOff(line.Layout, "PSH2", "D2", 40.0), PushOff(line.Layout, "PSH6", "F6", 60.0)];
    }

    /// <summary>A B738 straight push off <paramref name="standName"/>, placed <paramref name="pushedFt"/> along it.</summary>
    private static AircraftState PushOff(AirportGroundLayout layout, string callsign, string standName, double pushedFt)
    {
        GroundNode stand = layout.FindParkingByName(standName) ?? throw new InvalidOperationException($"SFO has no stand {standName}");
        var push = new TrueHeading(new TrueHeading(stand.TrueHeading?.Degrees ?? 0.0).ToReciprocal().Degrees);
        AircraftState pusher = Taxier(callsign, stand.Position, (push.Degrees + 180.0) % 360.0, Route([]), "B738");
        pusher.IndicatedAirspeed = 3.0;
        pusher.Ground.AssignedTaxiRoute = null;
        pusher.Phases = new PhaseList();
        pusher.Phases.Add(
            new PushbackPhase
            {
                Move = TugMove.Straight(PushbackLegKind.Push, TugMovePlanner.SimplePushbackFt(AircraftFootprint.FromType(pusher.AircraftType))),
                PlannedEnd = GeoMath.ProjectPoint(stand.Position, push, CategoryPerformance.SimplePushbackDistanceNm(pusher.AircraftType)),
                StartsAtStand = true,
                ContinuesIntoNextMove = false,
                ContinuesStandPushOff = false,
            }
        );
        pusher.Phases.Start(CommandDispatcher.BuildMinimalContext(pusher, ActiveRunways.Empty));
        pusher.Position = GeoMath.ProjectPoint(stand.Position, push, pushedFt / GeoMath.FeetPerNm);
        pusher.Ground.PushbackTrueHeading = push;
        return pusher;
    }

    // --- Staging ---------------------------------------------------------------------------------

    /// <summary>
    /// Two C172s (short enough to stand nose to nose on SFO's short T and A edges) on the first line edge at least
    /// <see cref="HeadOnEdgeMinFt"/> long, nose to nose: <paramref name="up"/> near its start facing along the line, routed three
    /// segments on, and <paramref name="down"/> up to <see cref="HeadOnApartFt"/> ahead of it facing back, routed back along that
    /// edge alone.
    /// </summary>
    private (AircraftState Up, AircraftState Down) HeadOnPair(Line line, string up, string down)
    {
        int k = Enumerable.Range(0, line.Segments.Count - 2).First(i => SegmentFt(line.Segments[i]) >= HeadOnEdgeMinFt);
        double startFt = LineFt(line, k) + HeadOnInsetFt;
        double apartFt = Math.Min(SegmentFt(line.Segments[k]) - (2.0 * HeadOnInsetFt), HeadOnApartFt);
        _output.WriteLine($"head-on edge #{k} {line.Segments[k].TaxiwayName}, {SegmentFt(line.Segments[k]):F0} ft, {apartFt:F0} ft apart");
        AircraftState first = OnTheLine(line, up, startFt, segmentCount: 3, HeadOnType);
        (LatLon at, _) = AlongLine(line, startFt + apartFt);
        TaxiRouteSegment back = Reversed(line.Segments[k]);
        AircraftState second = Taxier(down, at, SegmentBearing(back), Route([back]), HeadOnType);
        return (first, second);
    }

    /// <summary>Puts <paramref name="aircraft"/> in a crossing of SFO 28L between the bars nearest the start of the line.</summary>
    private static CrossingRunwayPhase MakeCrosser(Line line, AircraftState aircraft)
    {
        (int approachNodeId, int targetNodeId) = Sfo28LCrossingBars(line.Layout, line.Segments[0].Edge.FromNode.Position);
        var phase = new CrossingRunwayPhase(approachNodeId, targetNodeId, "28L");
        aircraft.Phases = new PhaseList();
        aircraft.Phases.Add(phase);
        aircraft.Phases.CurrentPhase!.Status = PhaseStatus.Active;
        return phase;
    }

    /// <summary>Adds <paramref name="aircraft"/> to <paramref name="ground"/>'s world, started in <paramref name="phase"/>.</summary>
    private static void AddToEngine(SfoGround ground, AircraftState aircraft, Phase phase)
    {
        aircraft.Altitude = 0;
        aircraft.IsOnGround = true;
        aircraft.AirportId = ground.Layout.AirportId;
        aircraft.Ground.Layout = ground.Layout;
        aircraft.TrueTrack = aircraft.TrueHeading;
        aircraft.Phases = new PhaseList();
        aircraft.Phases.Add(phase);
        aircraft.Phases.Start(CommandDispatcher.BuildMinimalContext(aircraft, ActiveRunways.Empty, ground.Layout));
        ground.Engine.World.AddAircraft(aircraft);
    }

    /// <summary>The along-line coordinate (ft from the line's start) of the point on the line nearest <paramref name="position"/>.</summary>
    private static double AlongLineFt(Line line, LatLon position)
    {
        double bestDistFt = double.PositiveInfinity;
        double bestFt = 0.0;
        double prefixFt = 0.0;
        foreach (TaxiRouteSegment segment in line.Segments)
        {
            (LatLon foot, double alongNm, _) = GeoMath.FootOfPerpendicular(position, segment.Edge.FromNode.Position, segment.Edge.ToNode.Position);
            double segFt = SegmentFt(segment);
            double distFt = FeetBetween(position, foot);
            if (distFt < bestDistFt)
            {
                bestDistFt = distFt;
                bestFt = prefixFt + Math.Clamp(alongNm * GeoMath.FeetPerNm, 0.0, segFt);
            }

            prefixFt += segFt;
        }

        return bestFt;
    }

    private static string FormatLimit(AircraftState aircraft) => aircraft.Ground.SpeedLimit?.ToString("F1", CultureInfo.InvariantCulture) ?? "-";

    /// <summary>
    /// The SFO 28R high-speed-exit vacater pose (a B77W with its tail over the strict pavement just off the runway); null only
    /// when the SFO data is missing.
    /// </summary>
    private static ExitPose? VacaterPose()
    {
        if (RunwayBarFixture.RunwayBar("KSFO", "28R") is null)
        {
            return null;
        }

        return Assert.IsType<ExitPose>(HighSpeedExitFixture.TailOverThePavementOnAHighSpeedExit("KSFO", "28R", "B77W"));
    }

    /// <summary>
    /// The straight taxi edge the vacater pose stands on and its two ends: <paramref name="ahead"/> is the end the pose faces along
    /// its heading, and <paramref name="aheadFt"/> the distance from the pose to it.
    /// </summary>
    private static (GroundEdge Edge, GroundNode Behind, GroundNode Ahead, double AheadFt) PoseExit(ExitPose pose)
    {
        GroundEdge edge =
            pose.Layout.FindOccupiedTaxiEdge(pose.Position)
            ?? throw new InvalidOperationException($"the vacater pose at {pose.Position.Lat:F6},{pose.Position.Lon:F6} is on no taxi edge");
        GroundNode first = edge.Nodes[0];
        GroundNode second = edge.Nodes[1];
        double firstDiff = TurnDeg(pose.Heading.Degrees, GeoMath.BearingTo(pose.Position, first.Position));
        double secondDiff = TurnDeg(pose.Heading.Degrees, GeoMath.BearingTo(pose.Position, second.Position));
        (GroundNode ahead, GroundNode behind) = (firstDiff <= secondDiff) ? (first, second) : (second, first);
        return (edge, behind, ahead, FeetBetween(pose.Position, ahead.Position));
    }

    /// <summary>A moving vacater at <paramref name="pose"/>, driving <paramref name="route"/> off the runway.</summary>
    private static AircraftState MovingVacater(ExitPose pose, string callsign, TaxiRoute route)
    {
        AircraftState ac = pose.Stopped();
        ac.Callsign = callsign;
        ac.IndicatedAirspeed = TaxiKts;
        ac.Ground.AssignedTaxiRoute = route;
        return ac;
    }

    /// <summary>A route segment along <paramref name="edge"/> from <paramref name="from"/> to <paramref name="to"/>.</summary>
    private static TaxiRouteSegment AlongEdge(GroundEdge edge, GroundNode from, GroundNode to) =>
        new()
        {
            Edge = new DirectionalEdge
            {
                Edge = edge,
                FromNode = from,
                ToNode = to,
            },
            TaxiwayName = edge.TaxiwayName,
        };

    /// <summary>
    /// The converging staging: the vacater's route along the exit edge and the taxiway short of <see cref="ConvergingLookaheadFt"/>
    /// that reaches a shared node <see cref="ConvergingMinNodeFt"/> to <see cref="ConvergingMaxSharedFt"/> ft from the pose with a
    /// leaving edge holding a taxier ahead of its look-ahead and nearer the node by <see cref="ConvergingNearerFt"/>. Returns the
    /// vacater's route, the shared node, and the taxiway edge beyond it the taxier stands on.
    /// </summary>
    private static (
        TaxiRoute VacaterRoute,
        GroundNode Shared,
        GroundEdge TaxiEdge,
        GroundNode TaxiOuter,
        double SharedFt,
        double TaxiFt
    ) ConvergingStaging(ExitPose pose, GroundEdge exit, GroundNode behind, GroundNode ahead)
    {
        var path = new List<TaxiRouteSegment> { AlongEdge(exit, behind, ahead) };
        var seen = new HashSet<int> { ahead.Id };
        var notes = new List<string>();
        var queue = new Queue<(GroundNode At, GroundEdge Incoming, List<TaxiRouteSegment> Path, double LengthFt)>();
        queue.Enqueue((ahead, exit, path, FeetBetween(behind.Position, ahead.Position)));
        while (queue.TryDequeue(out (GroundNode At, GroundEdge Incoming, List<TaxiRouteSegment> Path, double LengthFt) current))
        {
            double sharedFt = FeetBetween(pose.Position, current.At.Position);
            if (LinkAt(pose, current.At, current.Incoming, current.Path, sharedFt, notes) is { } link)
            {
                return (Route(current.Path), current.At, link.TaxiEdge, link.TaxiOuter, sharedFt, link.TaxiFt);
            }

            foreach (GroundEdge edge in TaxiwayEdgesAt(current.At, current.Incoming))
            {
                GroundNode next = edge.OtherNode(current.At);
                double lengthFt = current.LengthFt + FeetBetween(current.At.Position, next.Position);
                if (seen.Add(next.Id) && (lengthFt <= ConvergingLookaheadFt))
                {
                    queue.Enqueue((next, edge, [.. current.Path, AlongEdge(edge, current.At, next)], lengthFt));
                }
            }
        }

        throw new InvalidOperationException("no converging staging on the taxiway: " + string.Join("; ", notes.Take(12)));
    }

    /// <summary>
    /// One converging pairing at <paramref name="at"/> on the vacater's route <paramref name="path"/>: a taxiway edge leaving it
    /// whose taxier stands nearer the node by <see cref="ConvergingNearerFt"/> and lies ahead in the vacater's closing path, or
    /// null when none does.
    /// </summary>
    private static (GroundEdge TaxiEdge, GroundNode TaxiOuter, double TaxiFt)? LinkAt(
        ExitPose pose,
        GroundNode at,
        GroundEdge incoming,
        List<TaxiRouteSegment> path,
        double sharedFt,
        List<string> notes
    )
    {
        if ((sharedFt < ConvergingMinNodeFt) || (sharedFt > ConvergingMaxSharedFt))
        {
            return null;
        }

        double vacaterDirDeg = RouteDirectionDeg(pose.Position, path, VacaterLookAheadFt);
        GroundNode previous = incoming.OtherNode(at);
        foreach (GroundEdge edge in TaxiwayEdgesAt(at, incoming))
        {
            GroundNode outer = edge.OtherNode(at);
            double edgeFt = FeetBetween(at.Position, outer.Position);
            double taxiFt = Math.Min(sharedFt - ConvergingNearerFt, edgeFt - ExitEdgeEndInsetFt);
            if ((outer.Id == previous.Id) || (taxiFt < ConvergingMinTaxiFt))
            {
                notes.Add($"node {at.Id} {sharedFt:F0}ft edge->{outer.Id} {edgeFt:F0}ft taxi {taxiFt:F0}ft rejected");
                continue;
            }

            LatLon taxierAt = FollowCornerGeometry.Between(at.Position, outer.Position, taxiFt / edgeFt);
            double distFt = FeetBetween(pose.Position, taxierAt);
            double offDeg = TurnDeg(vacaterDirDeg, GeoMath.BearingTo(pose.Position, taxierAt));
            double lateralFt = distFt * Math.Sin(Math.Min(offDeg, 90.0) * Math.PI / 180.0);
            notes.Add(
                $"node {at.Id} {sharedFt:F0}ft edge->{outer.Id} {edgeFt:F0}ft taxi {taxiFt:F0}ft "
                    + $"off {offDeg:F0} lat {lateralFt:F0} dir {vacaterDirDeg:F0}"
            );
            if ((offDeg < 90.0) && (lateralFt <= ConvergingCorridorFt))
            {
                return (edge, outer, taxiFt);
            }
        }

        return null;
    }

    /// <summary>
    /// The taxiway edges at <paramref name="at"/>, the route's <paramref name="excluded"/> edge aside: no runway centerline or
    /// ramp.
    /// </summary>
    private static IEnumerable<GroundEdge> TaxiwayEdgesAt(GroundNode at, GroundEdge? excluded)
    {
        foreach (GroundEdge edge in at.Edges.OfType<GroundEdge>())
        {
            if (!ReferenceEquals(edge, excluded) && !edge.IsRunwayCenterline && !edge.IsRamp)
            {
                yield return edge;
            }
        }
    }

    /// <summary>
    /// The bearing from <paramref name="from"/> to the point <paramref name="lookaheadFt"/> along the route polyline, or its last
    /// node.
    /// </summary>
    private static double RouteDirectionDeg(LatLon from, List<TaxiRouteSegment> path, double lookaheadFt)
    {
        double remainingFt = lookaheadFt;
        LatLon at = from;
        foreach (TaxiRouteSegment segment in path)
        {
            LatLon to = segment.Edge.ToNode.Position;
            double legFt = FeetBetween(at, to);
            if (legFt >= remainingFt)
            {
                LatLon point = GeoMath.ProjectPoint(at, new TrueHeading(GeoMath.BearingTo(at, to)), remainingFt / GeoMath.FeetPerNm);
                return GeoMath.BearingTo(from, point);
            }

            remainingFt -= legFt;
            at = to;
        }

        return GeoMath.BearingTo(from, path[^1].Edge.ToNode.Position);
    }

    private List<string> OnePass(AirportGroundLayout layout, params AircraftState[] aircraft)
    {
        var log = new List<string>();
        GroundConflictDetector.ApplySpeedLimits([.. aircraft], layout, 0, log.Add);
        log.ForEach(_output.WriteLine);
        return log;
    }

    private SfoGround? PinnedSfoGround()
    {
        if (SfoGroundHarness.Build(_output, AutoCrossRunwayMode.Off) is not { } ground)
        {
            return null;
        }

        ground.Engine.Scenario!.SessionStartUtc = PinnedSessionStartUtc;
        return ground;
    }

    /// <summary>The route an E75L at SFO's 28L bar on T is given for TAXI T A T6A @E9, as a line to stage pairs on.</summary>
    private Line? ArrivalLine()
    {
        if (PinnedSfoGround() is not { } ground)
        {
            return null;
        }

        return ArrivalLineIn(ground);
    }

    /// <summary>
    /// The arrival line in <paramref name="ground"/> (see <see cref="ArrivalLine"/>), leaving the arrival ARR1 in the engine's
    /// world.
    /// </summary>
    private Line ArrivalLineIn(SfoGround ground)
    {
        AircraftState arrival = SfoGroundHarness.SpawnAtHoldShort(ground, "ARR1", "E75L", ("28L", "T", "B"));
        CommandResult result = ground.Engine.SendCommand("ARR1", "TAXI T A T6A @E9");
        Assert.True(result.Success, result.Message);
        TaxiRoute route = arrival.Ground.AssignedTaxiRoute ?? throw new InvalidOperationException("the arrival was given no route");
        string edges = string.Join(", ", route.Segments.Select(s => SegmentFt(s).ToString("F0", CultureInfo.InvariantCulture)));
        _output.WriteLine($"line: {route.ToSummary()}, edges {edges} ft");
        return new Line(ground.Layout, [.. route.Segments]);
    }

    private sealed record Line(AirportGroundLayout Layout, List<TaxiRouteSegment> Segments);

    /// <summary>
    /// A B738 <paramref name="alongFt"/> along the line, facing along it at 10 kt, routed <paramref name="segmentCount"/>
    /// segments on from the one it stands on.
    /// </summary>
    private static AircraftState OnTheLine(Line line, string callsign, double alongFt, int segmentCount, string type)
    {
        (LatLon at, int k) = AlongLine(line, alongFt);
        List<TaxiRouteSegment> segments = line.Segments.GetRange(k, Math.Min(segmentCount, line.Segments.Count - k));
        return Taxier(callsign, at, SegmentBearing(line.Segments[k]), Route(segments), type);
    }

    private static AircraftState Taxier(string callsign, LatLon position, double headingDeg, TaxiRoute route, string type) =>
        new()
        {
            Callsign = callsign,
            AircraftType = type,
            Position = position,
            TrueHeading = new TrueHeading(headingDeg),
            IsOnGround = true,
            IndicatedAirspeed = TaxiKts,
            Ground = new AircraftGroundOps { AssignedTaxiRoute = route },
        };

    private static TaxiRouteSegment Reversed(TaxiRouteSegment segment) =>
        new()
        {
            Edge = new DirectionalEdge
            {
                Edge = segment.Edge.Edge,
                FromNode = segment.Edge.ToNode,
                ToNode = segment.Edge.FromNode,
            },
            TaxiwayName = segment.TaxiwayName,
        };

    private static TaxiRoute Route(List<TaxiRouteSegment> segments) => new() { Segments = segments, HoldShortPoints = [] };

    private static (LatLon Position, int Segment) AlongLine(Line line, double alongFt)
    {
        double left = alongFt;
        for (int k = 0; k < line.Segments.Count; k++)
        {
            DirectionalEdge edge = line.Segments[k].Edge;
            double segmentFt = SegmentFt(line.Segments[k]);
            if (left <= segmentFt)
            {
                return (FollowCornerGeometry.Between(edge.FromNode.Position, edge.ToNode.Position, left / segmentFt), k);
            }

            left -= segmentFt;
        }

        throw new InvalidOperationException($"the arrival's line is shorter than {alongFt:F0} ft");
    }

    private static double LineFt(Line line, int k) => line.Segments.Take(k).Sum(SegmentFt);

    private static double SegmentFt(TaxiRouteSegment segment) => FeetBetween(segment.Edge.FromNode.Position, segment.Edge.ToNode.Position);

    /// <summary>The first segment start at least 400 ft along the line with a side taxiway edge, and that edge.</summary>
    private static (int Segment, GroundEdge Side) SideJunction(Line line)
    {
        for (int k = 1; k < line.Segments.Count; k++)
        {
            GroundNode node = line.Segments[k].Edge.FromNode;
            GroundEdge? side = node.Edges.OfType<GroundEdge>().FirstOrDefault(e => IsSideEdge(line, k, e));
            if ((side is not null) && (LineFt(line, k) >= 400.0))
            {
                return (k, side);
            }
        }

        throw new InvalidOperationException("the arrival's line has no junction with a side taxiway edge");
    }

    private static bool IsSideEdge(Line line, int k, GroundEdge edge)
    {
        DirectionalEdge inbound = line.Segments[k - 1].Edge;
        DirectionalEdge outbound = line.Segments[k].Edge;
        GroundNode other = edge.OtherNode(outbound.FromNode);
        bool turnsOff = TurnDeg(Bearing(inbound.FromNode, inbound.ToNode), Bearing(outbound.FromNode, other)) >= SideTurnDeg;
        bool offTheLine = turnsOff && !ReferenceEquals(other, inbound.FromNode) && !ReferenceEquals(other, outbound.ToNode);
        return offTheLine && !edge.IsRunwayCenterline && !edge.IsRamp && ((edge.DistanceNm * GeoMath.FeetPerNm) >= SideEdgeMinFt);
    }

    /// <summary>The 28L bar nearest <paramref name="near"/> and the far-side 28L bar on the same taxiway.</summary>
    private static (int ApproachNodeId, int TargetNodeId) Sfo28LCrossingBars(AirportGroundLayout layout, LatLon near)
    {
        RunwayInfo runway = SfoGroundHarness.Runway("28L");
        GroundNode[] bars = RunwayHoldBars.RunwayBars(layout, runway);
        GroundNode approach =
            bars.MinBy(bar => GeoMath.DistanceNm(bar.Position, near)) ?? throw new InvalidOperationException("SFO has no 28L hold-short bars");
        bool approachRight = RunwayHoldBars.IsRightOfCentreline(runway, approach.Position);
        string[] taxiways = [.. approach.Edges.Where(e => !e.IsRunwayCenterline).Select(e => e.TaxiwayName).Distinct()];
        GroundNode? target = bars.Where(bar =>
                !ReferenceEquals(bar, approach) && (RunwayHoldBars.IsRightOfCentreline(runway, bar.Position) != approachRight)
            )
            .Where(bar => bar.Edges.Any(e => !e.IsRunwayCenterline && taxiways.Contains(e.TaxiwayName, StringComparer.OrdinalIgnoreCase)))
            .MinBy(bar => GeoMath.DistanceNm(bar.Position, approach.Position));
        return target is null
            ? throw new InvalidOperationException("SFO has no far-side 28L hold-short bar paired with the near-side one")
            : (approach.Id, target.Id);
    }

    private static double TurnDeg(double fromDeg, double toDeg) => Math.Abs(((toDeg - fromDeg + 540.0) % 360.0) - 180.0);

    private static double SegmentBearing(TaxiRouteSegment segment) => Bearing(segment.Edge.FromNode, segment.Edge.ToNode);

    private static double Bearing(GroundNode from, GroundNode to) => GeoMath.BearingTo(from.Position, to.Position);

    private static double FeetBetween(LatLon a, LatLon b) => GeoMath.DistanceNm(a, b) * GeoMath.FeetPerNm;
}
