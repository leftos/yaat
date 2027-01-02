using System.Globalization;
using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Data.Faa;
using Yaat.Sim.Phases.Ground;
using Yaat.Sim.Simulation;
using static Yaat.Sim.Tests.Simulation.SfoGiveWayPair;

namespace Yaat.Sim.Tests.Simulation;

/// <summary>
/// UAL2237 giving way to UAL926 when UAL926 passes the node UAL2237 starts its route on: it holds while it occupies that node or
/// has still to enter it, and is released once it has left it or UAL926's tail has cleared it.
/// </summary>
public class SfoGiveWayStartNodeTests(ITestOutputHelper output, SfoGiveWayPrefixFixture prefix) : IClassFixture<SfoGiveWayPrefixFixture>
{
    /// <summary>
    /// Held short of F at L, UAL2237 is told <c>GIVEWAY UAL926 TAXI F A #1144</c>: west along F into UAL926, coming east along F
    /// through node 278, the node UAL2237 starts the route on. The deferral waits until UAL926's tail has cleared that node, and
    /// UAL926 never has to brake for UAL2237.
    /// </summary>
    [Fact]
    public void DeferredGiveWayTaxi_HeldAtTheJunction_HeadOn_HoldsUntilTrafficTailPassesTheStartNode()
    {
        WithEngineInBand(
            (engine, _) =>
            {
                AircraftState held = Assert.IsType<AircraftState>(engine.FindAircraft(HeldCallsign));
                AircraftState traffic = Assert.IsType<AircraftState>(engine.FindAircraft(TrafficCallsign));
                int start = HoldShortOfFAtL(engine, held);
                Defer(engine, held, $"GIVEWAY UAL926 {HeadOnFromTheJunction}");

                AssertHeldUntilTheTailPassesTheStartNode(engine, held, traffic, start, () => HasDeferral(held));
            }
        );
    }

    /// <summary>The direct form of the same move: <c>TAXI F A #1144 GIVEWAY UAL926</c> issued held short of F at L.</summary>
    [Fact]
    public void DirectTaxiGiveWay_HeldAtTheJunction_HeadOn_HoldsUntilTrafficTailPasses()
    {
        WithEngineInBand(
            (engine, _) =>
            {
                AircraftState held = Assert.IsType<AircraftState>(engine.FindAircraft(HeldCallsign));
                AircraftState traffic = Assert.IsType<AircraftState>(engine.FindAircraft(TrafficCallsign));
                int start = HoldShortOfFAtL(engine, held);
                CommandResult result = engine.SendCommand(HeldCallsign, $"{HeadOnFromTheJunction} GIVEWAY UAL926");
                Assert.True(result.Success, result.Message);
                Assert.True(held.Ground.Hold?.IsGiveWayFor(TrafficCallsign), "test setup: UAL2237 should give way to UAL926");

                AssertHeldUntilTheTailPassesTheStartNode(engine, held, traffic, start, () => held.Ground.Hold?.IsGiveWayFor(TrafficCallsign) == true);
            }
        );
    }

    /// <summary>
    /// The queued form of the same geometry: a GiveWay block behind a TAXI that holds UAL2237 short of F at L on a route that runs on
    /// west along F into UAL926. The block passes only once UAL926's tail has cleared node 278. UAL512 is removed and 1R cleared
    /// after the TAXI: at the band second UAL2237 holds short of 1R at rest on 1L (measured HoldingShortPhase at 0.0 kt,
    /// 37.612871391, -122.378084083), and a cleared crossing goes ahead.
    /// </summary>
    [Fact]
    public void QueuedGiveWayBlock_HeldAtTheJunction_HeadOn_Holds()
    {
        WithEngineInBand(
            (engine, _) =>
            {
                AircraftState held = Assert.IsType<AircraftState>(engine.FindAircraft(HeldCallsign));
                AircraftState traffic = Assert.IsType<AircraftState>(engine.FindAircraft(TrafficCallsign));
                CommandResult result = engine.SendCommand(HeldCallsign, $"{MoveUpToTheJunction}; GIVEWAY UAL926 RWY 28L");
                Assert.True(result.Success, result.Message);
                RemoveUal512(engine);
                CrossOneRight(engine);
                CommandBlock block = Assert.Single(held.Queue.Blocks, b => b.Trigger?.Type == BlockTriggerType.GiveWay);
                double requiredTailPastFt = HalfSpanFt(held.AircraftType) + GroundOutlineSweep.WingtipBufferFt;
                double trafficHalfLengthFt = AircraftLength.ResolveFt(traffic.AircraftType) / 2.0;

                int? passedAt = null;
                bool heldMoved = false;
                for (int t = FirstBandSecond + 1; (t <= 2400) && (passedAt is null); t++)
                {
                    engine.TickOneSecond();
                    heldMoved |= held.GroundSpeed > 1;
                    if (block.TriggerMet)
                    {
                        passedAt = t;
                        double tailPastFt = CentrePastFt(traffic, StartNodeId) - trafficHalfLengthFt;
                        output.WriteLine($"t={t} queued block passed with UAL926's tail {tailPastFt:F0} ft past node {StartNodeId}");
                        Assert.True(
                            tailPastFt >= requiredTailPastFt,
                            $"t={t}: the queued block passed with UAL926's tail {tailPastFt:F0} ft past node {StartNodeId} "
                                + $"(needs {requiredTailPastFt:F0} ft)"
                        );
                    }
                }

                Assert.True(passedAt is not null, "the queued block never passed, though UAL926 cleared node 278");
                Assert.True(heldMoved, "test premise: UAL2237 never taxied above 1 kt toward F before the queued block passed");
            }
        );
    }

    /// <summary>
    /// The held route's nodes start at the node the aircraft stands on: a fresh route's first from-node. A route already begun has
    /// its current from-node behind the aircraft, and starts at that segment's to-node.
    /// </summary>
    [Fact]
    public void HeldRouteNodes_IncludeTheStartNode()
    {
        WithEngineInBand(
            (engine, layout) =>
            {
                AircraftState held = Assert.IsType<AircraftState>(engine.FindAircraft(HeldCallsign));
                AircraftState traffic = Assert.IsType<AircraftState>(engine.FindAircraft(TrafficCallsign));
                DeferredDispatch deferral = Defer(engine, held, $"GIVEWAY UAL926 {HeadOnTaxi}");
                TaxiRoute fresh = Assert.IsType<TaxiRoute>(Preview(engine, held, deferral));
                Dictionary<int, int> freshNodes = GroundConflictDetector.HeldRouteNodes(held, fresh);
                Assert.Contains(fresh.Segments[0].FromNodeId, freshNodes.Keys);
                Assert.All(fresh.Segments, s => Assert.Contains(s.ToNodeId, freshNodes.Keys));

                TaxiRoute driven = RouteOf(traffic);
                int current = driven.CurrentSegmentIndex;
                Assert.True(current > 0, "test setup: UAL926 should be past its route's first segment");
                Dictionary<int, int> drivenNodes = GroundConflictDetector.HeldRouteNodes(traffic, driven);
                Assert.DoesNotContain(driven.Segments[current].FromNodeId, drivenNodes.Keys);
                Assert.All(driven.Segments.Skip(current), s => Assert.Contains(s.ToNodeId, drivenNodes.Keys));
            }
        );
    }

    /// <summary>
    /// From the hold short of F at L, <see cref="HeadOnFromTheJunction"/> turns west onto F along a fillet arc that cuts the L/F
    /// intersection, node <see cref="StartNodeId"/>, which the route itself never runs to. The cut corner is a node of the held route.
    /// </summary>
    [Fact]
    public void HeldRouteNodes_IncludeTheCornerAnArcCuts()
    {
        WithEngineInBand(
            (engine, _) =>
            {
                AircraftState held = Assert.IsType<AircraftState>(engine.FindAircraft(HeldCallsign));
                HoldShortOfFAtL(engine, held);
                TaxiCommand taxi = TaxiOf(HeadOnFromTheJunction);
                TaxiRoute route = Assert.IsType<TaxiRoute>(engine.PreviewDeferredTaxiRoute(held, taxi, isScenarioScripted: false));
                Assert.DoesNotContain(route.Segments, s => (s.FromNodeId == StartNodeId) || (s.ToNodeId == StartNodeId));
                TaxiRouteSegment arc = Assert.Single(route.Segments, s => (s.Edge.Edge is GroundArc a) && (a.Corner()?.Node.Id == StartNodeId));

                Dictionary<int, int> nodes = GroundConflictDetector.HeldRouteNodes(held, route);

                Assert.True(nodes.TryGetValue(StartNodeId, out int enteredFrom), $"node {StartNodeId}, the corner the arc cuts, is missing");
                Assert.Equal(arc.FromNodeId, enteredFrom);
            }
        );
    }

    /// <summary>
    /// UAL2237 starts a route at node 279, where LF meets F, and runs back down LF: UAL926, coming east along F, crosses that node
    /// from the side. Once UAL2237's tail is past the node, traffic crossing it behind UAL2237 holds it no longer.
    ///
    /// <para>
    /// The route's first edge, 279→356, is 69 ft, so both rows are past it: they pin the release rule rather than reproduce the base
    /// fault (<see cref="GiveWay_TrafficCrossingTheStartNodeBehindALongFirstEdge_NeverThrows"/> does that).
    /// </para>
    /// </summary>
    [Theory]
    [InlineData(200.0)]
    [InlineData(600.0)]
    public void GiveWay_TrafficCrossingBehindPastTheStartNode_Releases(double pastFt)
    {
        WithEngineInBand(
            (engine, _) =>
            {
                (AircraftState held, AircraftState traffic, TaxiRoute backDownLf) = CrossingBehindSetup(engine);
                PlaceAlong(held, backDownLf, pastFt);

                GroundConflictDetector.GiveWayRouteVerdict? verdict = GroundConflictDetector.GiveWayRouteVerdictOf(held, traffic, backDownLf);

                output.WriteLine($"{pastFt:F0} ft past node {MergeNodeId}: segment {backDownLf.CurrentSegmentIndex}, verdict {verdict}");
                Assert.False(verdict is { Clear: false }, $"{pastFt:F0} ft past node {MergeNodeId} UAL2237 still holds: {verdict}");
            }
        );
    }

    /// <summary>
    /// The non-example of <see cref="GiveWay_TrafficCrossingBehindPastTheStartNode_Releases"/>: standing on node 279, UAL2237
    /// holds.
    /// </summary>
    [Fact]
    public void GiveWay_TrafficCrossingTheStartNodeItStandsOn_Holds()
    {
        WithEngineInBand(
            (engine, _) =>
            {
                (AircraftState held, AircraftState traffic, TaxiRoute backDownLf) = CrossingBehindSetup(engine);
                PlaceAlong(held, backDownLf, 0);

                GroundConflictDetector.GiveWayRouteVerdict? verdict = GroundConflictDetector.GiveWayRouteVerdictOf(held, traffic, backDownLf);

                Assert.True(verdict is { Clear: false }, $"standing on node {MergeNodeId} UAL2237 should hold: {verdict}");
                Assert.Equal(MergeNodeId, verdict.Value.Junction.NodeId);
            }
        );
    }

    /// <summary>
    /// UAL2237 starts a route at node 279 and runs on east along F, UAL926 behind it on F coming through that node: either continuing
    /// along behind it, or turning off down LF there. While UAL2237 still occupies node 279 it holds; once its tail is past, it does not.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void GiveWay_TrafficInTrailBehind_ReleasesOncePastItsStart(bool trafficTurnsOff)
    {
        WithEngineInBand(
            (engine, _) =>
            {
                AircraftState held = Assert.IsType<AircraftState>(engine.FindAircraft(HeldCallsign));
                AircraftState traffic = Assert.IsType<AircraftState>(engine.FindAircraft(TrafficCallsign));
                (TaxiRoute merge, int intoMerge) = MergeRoute(engine, held);
                TaxiRoute alongF = NewRoute([.. merge.Segments.Skip(intoMerge + 1)]);
                TaxiRoute trafficRoute = RouteOf(traffic);
                int trafficIntoMerge = trafficRoute.Segments.FindIndex(s => s.ToNodeId == MergeNodeId);
                Assert.True(trafficIntoMerge >= trafficRoute.CurrentSegmentIndex, "test setup: UAL926 should still be short of node 279");
                if (trafficTurnsOff)
                {
                    TaxiRoute turnsOff = NewRoute([
                        .. trafficRoute.Segments.Take(trafficIntoMerge + 1),
                        Reversed(merge.Segments[intoMerge]),
                        Reversed(merge.Segments[intoMerge - 1]),
                    ]);
                    turnsOff.CurrentSegmentIndex = trafficRoute.CurrentSegmentIndex;
                    traffic.Ground.AssignedTaxiRoute = turnsOff;
                    Assert.Same(turnsOff, FollowingPhase.DrivenRouteOf(traffic));
                }
                else
                {
                    Assert.Equal(alongF.Segments[0].ToNodeId, trafficRoute.Segments[trafficIntoMerge + 1].ToNodeId);
                }

                double halfLengthFt = AircraftLength.ResolveFt(held.AircraftType) / 2.0;
                foreach (double pastFt in new[] { 0.0, halfLengthFt - 10 })
                {
                    PlaceAlong(held, alongF, pastFt);
                    GroundConflictDetector.GiveWayRouteVerdict? occupying = GroundConflictDetector.GiveWayRouteVerdictOf(held, traffic, alongF);
                    output.WriteLine($"centre {pastFt:F0} ft past node {MergeNodeId}: verdict {occupying}");
                    Assert.True(occupying is { Clear: false }, $"centre {pastFt:F0} ft past node {MergeNodeId}, still on it, UAL2237 should hold");
                    Assert.Equal(MergeNodeId, occupying.Value.Junction.NodeId);
                }

                PlaceAlong(held, alongF, halfLengthFt + 10);
                GroundConflictDetector.GiveWayRouteVerdict? past = GroundConflictDetector.GiveWayRouteVerdictOf(held, traffic, alongF);
                output.WriteLine($"tail 10 ft past node {MergeNodeId}: verdict {past}");
                Assert.False(past is { Clear: false }, $"with its tail past node {MergeNodeId} UAL2237 still holds: {past}");
            }
        );
    }

    /// <summary>
    /// From the hold short of F at L, <see cref="HeadOnFromTheJunction"/> turns west onto F along a fillet arc that cuts node
    /// <see cref="StartNodeId"/>. UAL926, put on its own route's edges through that node the other way, westbound along F from east of
    /// it, crosses the corner. Wherever UAL2237 stands along its route, the give-way stop never throws, and short of the arc it stops
    /// for that corner no farther on than the arc's end.
    ///
    /// <para>
    /// This pins the behaviour rather than reproducing a fault: no staging on the base throws for a cut corner (340 SFO cut-corner
    /// cases swept).
    /// </para>
    /// </summary>
    [Fact]
    public void GiveWayStop_CrossingOnACutCorner_StopsAtTheArcEnd()
    {
        WithEngineInBand(
            (engine, _) =>
            {
                AircraftState held = Assert.IsType<AircraftState>(engine.FindAircraft(HeldCallsign));
                AircraftState traffic = Assert.IsType<AircraftState>(engine.FindAircraft(TrafficCallsign));
                HoldShortOfFAtL(engine, held);
                TaxiRoute route = Assert.IsType<TaxiRoute>(
                    engine.PreviewDeferredTaxiRoute(held, TaxiOf(HeadOnFromTheJunction), isScenarioScripted: false)
                );
                held.Ground.AssignedTaxiRoute = route;
                Assert.Same(route, FollowingPhase.DrivenRouteOf(held));
                int arcIndex = route.Segments.FindIndex(s => (s.Edge.Edge is GroundArc a) && (a.Corner()?.Node.Id == StartNodeId));
                double throughArcFt = route.Segments.Take(arcIndex + 1).Sum(s => ChordFt(s.Edge));
                TaxiRoute eastbound = RouteOf(traffic);
                int intoCorner = eastbound.Segments.FindIndex(s => s.ToNodeId == StartNodeId);
                Assert.True(intoCorner > 0, $"test setup: UAL926's route should pass node {StartNodeId}");
                TaxiRoute westbound = NewRoute([.. Enumerable.Range(intoCorner - 1, 4).Reverse().Select(k => Reversed(eastbound.Segments[k]))]);
                traffic.Ground.AssignedTaxiRoute = westbound;
                Assert.Same(westbound, FollowingPhase.DrivenRouteOf(traffic));
                PlaceAlong(traffic, westbound, 0);
                output.WriteLine($"UAL926 westbound {string.Join(" ", westbound.Segments.Select(s => $"{s.FromNodeId}>{s.ToNodeId}"))}");

                PlaceAlong(held, route, 0);
                (int NodeId, double ToStopFt)? atStart = GroundConflictDetector.GiveWayStop(held, traffic, out string? why);
                output.WriteLine($"at the route's start: stop {atStart} ({why}), junction {GroundConflictDetector.GiveWayJunctionOf(held, traffic)}");
                Assert.Equal(StartNodeId, atStart?.NodeId);
                Assert.True(
                    atStart?.ToStopFt <= throughArcFt,
                    $"from the route's start the stop is {atStart?.ToStopFt:F0} ft on, past the arc's end {throughArcFt:F0} ft on"
                );

                for (double pastFt = 0; pastFt <= throughArcFt + 300; pastFt += 10)
                {
                    PlaceAlong(held, route, pastFt);
                    (int NodeId, double ToStopFt)? stop = null;
                    Exception? thrown = Record.Exception(() => stop = GroundConflictDetector.GiveWayStop(held, traffic, out string? _));
                    output.WriteLine($"{pastFt:F0} ft along, segment {route.CurrentSegmentIndex}: stop {stop}");
                    Assert.True(thrown is null, $"{pastFt:F0} ft along the route: {thrown?.Message}");
                    Assert.True(
                        (stop is not { NodeId: StartNodeId } corner) || (corner.ToStopFt <= (throughArcFt - pastFt)),
                        $"{pastFt:F0} ft along the route the stop for node {StartNodeId} is {stop?.ToStopFt:F0} ft on, past the arc's end"
                    );
                }
            }
        );
    }

    /// <summary>
    /// UAL2237 on <see cref="CrossingBehindSetup"/>'s route back down LF from node 279, which UAL926, coming east along F, crosses
    /// from the side, asks for its give-way stop while it still occupies that start node: its centre on it, or half its length
    /// less 10 ft past it. The stop is node 279, where it stands: its centre is already inside the room UAL926's track needs.
    /// Standing 600 ft off F abeam the node instead, on the side away from LF and so short of the node along its route, outside
    /// that room, it still stops for the route's start node, its walk running straight to the node (the start-node branch of the
    /// give-way walk) and coming inside the room no farther on than the node. None of the three throws.
    /// </summary>
    [Fact]
    public void GiveWayStop_CrossingOnTheStartNode_StopsWithoutThrowing()
    {
        WithEngineInBand(
            (engine, _) =>
            {
                (AircraftState held, AircraftState traffic, TaxiRoute backDownLf) = CrossingBehindSetup(engine);
                held.Ground.AssignedTaxiRoute = backDownLf;
                Assert.Same(backDownLf, FollowingPhase.DrivenRouteOf(held));

                (int NodeId, double ToStopFt)? StopFrom(string where)
                {
                    (int NodeId, double ToStopFt)? stop = null;
                    Exception? thrown = Record.Exception(() => stop = GroundConflictDetector.GiveWayStop(held, traffic, out string? _));
                    output.WriteLine($"{where}: stop {stop}");
                    Assert.True(thrown is null, $"{where}: {thrown?.Message}");
                    return stop;
                }

                double halfLengthFt = AircraftLength.ResolveFt(held.AircraftType) / 2.0;
                foreach (double pastFt in new[] { 0.0, halfLengthFt - 10 })
                {
                    PlaceAlong(held, backDownLf, pastFt);
                    Assert.True(backDownLf.CurrentSegmentIndex == 0, $"test setup: {pastFt:F0} ft on should still be on the route's first edge");
                    string where = $"centre {pastFt:F0} ft past node {MergeNodeId}";
                    (int NodeId, double ToStopFt)? onIt = StopFrom(where);
                    Assert.True(onIt is { NodeId: MergeNodeId, ToStopFt: 0.0 }, $"{where}: UAL2237 should stop where it stands, stop {onIt}");
                }

                const double OffTheTrackFt = 600;
                LatLon node = backDownLf.Segments[0].Edge.FromNode.Position;
                double downLfDeg = GeoMath.BearingTo(node, backDownLf.Segments[0].Edge.ToNode.Position);
                DirectionalEdge alongF = RouteOf(traffic).Segments.First(s => s.ToNodeId == MergeNodeId).Edge;
                double sideDeg = (GeoMath.BearingTo(alongF.FromNode.Position, alongF.ToNode.Position) + 90) % 360;
                if (Math.Cos((sideDeg - downLfDeg) * Math.PI / 180) > 0)
                {
                    sideDeg = (sideDeg + 180) % 360;
                }

                held.Position = GeoMath.ProjectPoint(node, new TrueHeading(sideDeg), OffTheTrackFt / GeoMath.FeetPerNm);
                held.TrueHeading = new TrueHeading(GeoMath.BearingTo(held.Position, node));
                backDownLf.CurrentSegmentIndex = 0;
                string offF = $"centre {OffTheTrackFt:F0} ft off F abeam node {MergeNodeId}, away from LF";
                (int NodeId, double ToStopFt)? offIt = StopFrom(offF);
                Assert.True(
                    (offIt is { NodeId: MergeNodeId } stop) && (stop.ToStopFt > 0) && (stop.ToStopFt <= OffTheTrackFt),
                    $"{offF}: UAL2237 should stop on its way to the node, stop {offIt}"
                );
            }
        );
    }

    /// <summary>
    /// UAL2237, put on node 280 where N leaves F and cleared <c>TAXI N</c>, is 450 ft down N's 617 ft first edge, its tail well
    /// past node 280, when told to give way to UAL926, still about 7,000 ft back along F short of node 280. Traffic crossing that
    /// node behind it never stops the tick, and UAL2237 leaves the give-way and moves on within a few seconds.
    /// </summary>
    [Fact]
    public void GiveWay_TrafficCrossingTheStartNodeBehindALongFirstEdge_NeverThrows()
    {
        WithEngineInBand(
            (engine, layout) =>
            {
                AircraftState held = Assert.IsType<AircraftState>(engine.FindAircraft(HeldCallsign));
                AircraftState traffic = Assert.IsType<AircraftState>(engine.FindAircraft(TrafficCallsign));
                GroundNode start = layout.Nodes[NFromFNodeId];
                held.Position = start.Position;
                held.TrueHeading = new TrueHeading(GeoMath.BearingTo(start.Position, layout.Nodes[NFirstEdgeEndNodeId].Position));
                CommandResult taxi = engine.SendCommand(HeldCallsign, "TAXI N");
                Assert.True(taxi.Success, taxi.Message);
                TaxiRoute route = RouteOf(held);
                Assert.Equal((NFromFNodeId, NFirstEdgeEndNodeId), (route.Segments[0].FromNodeId, route.Segments[0].ToNodeId));
                TaxiRoute trafficRoute = RouteOf(traffic);
                Assert.True(
                    trafficRoute.Segments.FindIndex(s => s.ToNodeId == NFromFNodeId) >= trafficRoute.CurrentSegmentIndex,
                    $"test setup: UAL926 should still be short of node {NFromFNodeId}"
                );

                for (int t = 0; GeoMath.DistanceNm(start.Position, held.Position) * GeoMath.FeetPerNm < 450; t++)
                {
                    Assert.True(t < 60, "test setup: UAL2237 never got 450 ft down N");
                    engine.TickOneSecond();
                }

                Assert.Equal(0, route.CurrentSegmentIndex);
                CommandResult giveWay = engine.SendCommand(HeldCallsign, "GIVEWAY UAL926");
                Assert.True(giveWay.Success, giveWay.Message);
                Assert.True(held.Ground.Hold?.IsGiveWayFor(TrafficCallsign), "test setup: UAL2237 should give way to UAL926");

                const int ReleaseWithinSeconds = 5;
                int? releasedAt = null;
                double speedAtReleaseKt = 0;
                for (int t = 1; t <= 30; t++)
                {
                    Exception? thrown = Record.Exception(engine.TickOneSecond);
                    output.WriteLine(
                        $"t+{t}: hold {held.Ground.Hold?.Kind.ToString() ?? "-"}, gs {held.GroundSpeed:F1}, segment {route.CurrentSegmentIndex}"
                    );
                    Assert.True(thrown is null, $"t+{t}: {thrown?.Message}");
                    if ((releasedAt is null) && (held.Ground.Hold?.IsGiveWayFor(TrafficCallsign) != true))
                    {
                        releasedAt = t;
                        speedAtReleaseKt = held.GroundSpeed;
                    }
                }

                Assert.True(
                    releasedAt is <= ReleaseWithinSeconds,
                    $"UAL2237 left the give-way at t+{releasedAt?.ToString(CultureInfo.InvariantCulture) ?? "never"}"
                );
                Assert.True(speedAtReleaseKt > 0, $"UAL2237 should be moving on down N when it leaves the give-way, gs {speedAtReleaseKt:F1}");
            }
        );
    }

    /// <summary>The node where UAL2237's <c>TAXI GL L LF F 28L</c> turns off LF onto F, which UAL926 passes eastbound along F.</summary>
    private const int MergeNodeId = 279;

    /// <summary>UAL2237's previewed <c>TAXI GL L LF F 28L</c>, and the index of its segment into <see cref="MergeNodeId"/>.</summary>
    private static (TaxiRoute Route, int IntoMerge) MergeRoute(SimulationEngine engine, AircraftState held)
    {
        TaxiRoute route = Assert.IsType<TaxiRoute>(engine.PreviewDeferredTaxiRoute(held, TaxiOf("TAXI GL L LF F 28L"), isScenarioScripted: false));
        int intoMerge = route.Segments.FindIndex(s => s.ToNodeId == MergeNodeId);
        Assert.True(intoMerge > 0, $"test setup: the route should run into node {MergeNodeId} along LF");
        return (route, intoMerge);
    }

    /// <summary>
    /// UAL2237, UAL926 and a route from <see cref="MergeNodeId"/> back down the way <see cref="MergeRoute"/> comes into it, at least
    /// 900 ft of it.
    /// </summary>
    private static (AircraftState Held, AircraftState Traffic, TaxiRoute BackDownLf) CrossingBehindSetup(SimulationEngine engine)
    {
        AircraftState held = Assert.IsType<AircraftState>(engine.FindAircraft(HeldCallsign));
        AircraftState traffic = Assert.IsType<AircraftState>(engine.FindAircraft(TrafficCallsign));
        (TaxiRoute merge, int intoMerge) = MergeRoute(engine, held);
        List<TaxiRouteSegment> back = [];
        for (int k = intoMerge; (k >= 0) && (back.Sum(s => ChordFt(s.Edge)) < 900); k--)
        {
            back.Add(Reversed(merge.Segments[k]));
        }

        TaxiRoute trafficRoute = RouteOf(traffic);
        Assert.True(
            trafficRoute.Segments.FindIndex(s => s.ToNodeId == MergeNodeId) >= trafficRoute.CurrentSegmentIndex,
            "test setup: UAL926 should still be short of node 279"
        );
        return (held, traffic, NewRoute(back));
    }

    /// <summary>
    /// Ticks UAL2237 forward to F on <see cref="MoveUpToTheJunction"/> until it stands held short of F at L, short of
    /// <see cref="StartNodeId"/>; returns the second it stopped.
    ///
    /// <para>
    /// From <see cref="FirstBandSecond"/> UAL2237 holds short of 1R at rest on 1L (measured at the band second: HoldingShortPhase,
    /// 0.0 kt at 37.612871391, -122.378084083), so the setup removes UAL512 and clears 1R.
    /// </para>
    /// </summary>
    private int HoldShortOfFAtL(SimulationEngine engine, AircraftState held)
    {
        RemoveUal512(engine);
        CommandResult result = engine.SendCommand(HeldCallsign, MoveUpToTheJunction);
        Assert.True(result.Success, result.Message);
        CrossOneRight(engine);
        bool moved = false;
        for (int t = FirstBandSecond + 1; t <= 2300; t++)
        {
            engine.TickOneSecond();
            moved |= held.GroundSpeed > 1;
            if (moved && (held.GroundSpeed <= 0))
            {
                double pastFt = CentrePastFt(held, StartNodeId);
                output.WriteLine($"t={t} UAL2237 stopped {-pastFt:F0} ft short of node {StartNodeId}, heading {held.TrueHeading.Degrees:F0}");
                Assert.True(
                    pastFt is < 0 and > -500,
                    $"test setup: UAL2237 stopped {pastFt:F0} ft past node {StartNodeId}, not held short of F at L"
                );
                return t;
            }
        }

        Assert.Fail("test setup: UAL2237 never stopped short of F at L");
        return 0;
    }

    /// <summary>
    /// Ticks from <paramref name="start"/> while <paramref name="waiting"/> says UAL2237 still gives way, and asserts it stops waiting
    /// only once UAL926's tail is past <see cref="StartNodeId"/> by YAAT-1263's crossing margin (UAL2237's half-span plus the wingtip
    /// buffer), and that UAL926, once rolling at 10 kt, never slows below it before then.
    /// </summary>
    private void AssertHeldUntilTheTailPassesTheStartNode(
        SimulationEngine engine,
        AircraftState held,
        AircraftState traffic,
        int start,
        Func<bool> waiting
    )
    {
        double requiredTailPastFt = HalfSpanFt(held.AircraftType) + GroundOutlineSweep.WingtipBufferFt;
        double trafficHalfLengthFt = AircraftLength.ResolveFt(traffic.AircraftType) / 2.0;
        const double RollingKt = 10;
        bool rolling = false;
        int? releasedAt = null;
        for (int t = start + 1; t <= 2400; t++)
        {
            engine.TickOneSecond();
            double tailPastFt = CentrePastFt(traffic, StartNodeId) - trafficHalfLengthFt;
            if ((releasedAt is null) && !waiting())
            {
                releasedAt = t;
                output.WriteLine($"t={t} released with UAL926's tail {tailPastFt:F0} ft past node {StartNodeId}");
                Assert.True(
                    tailPastFt >= requiredTailPastFt,
                    $"t={t}: released with UAL926's tail {tailPastFt:F0} ft past node {StartNodeId} (needs {requiredTailPastFt:F0} ft)"
                );
            }

            rolling |= traffic.GroundSpeed >= RollingKt;
            Assert.True(
                !rolling || (tailPastFt >= requiredTailPastFt) || (traffic.GroundSpeed >= RollingKt),
                $"t={t}: UAL926 slowed to {traffic.GroundSpeed:F1} kt with its tail {tailPastFt:F0} ft past node {StartNodeId}"
            );
        }

        Assert.True(releasedAt is not null, "UAL2237 was never released, though UAL926 cleared node 278");
    }

    /// <summary>The same route, held short of F at L, where it turns west onto F at <see cref="StartNodeId"/>.</summary>
    private const string MoveUpToTheJunction = "TAXI GL L F A #1144 HS F@L";

    /// <summary>The rest of <see cref="MoveUpToTheJunction"/> from where it holds short: west along F into UAL926.</summary>
    private const string HeadOnFromTheJunction = "TAXI F A #1144";

    /// <summary>The node where L meets F, which UAL926 passes eastbound along F and UAL2237 starts the move up on.</summary>
    private const int StartNodeId = 278;

    private void WithEngineInBand(Action<SimulationEngine, AirportGroundLayout> test) => RunInBand(prefix, test);
}
