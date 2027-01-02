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
/// UAL2237 giving way to UAL926 when UAL926 comes the other way along the route UAL2237 is given, drives or stands on: it holds
/// until UAL926 is past, whatever the geometry of the pair says.
/// </summary>
public class SfoGiveWayHeadOnTests(ITestOutputHelper output, SfoGiveWayPrefixFixture prefix) : IClassFixture<SfoGiveWayPrefixFixture>
{
    /// <summary>
    /// A route that turns onto UAL926's taxiway and runs back along it toward it: F then A west to node 1144, which UAL926 passes
    /// seconds after t=2082, with no side entry ahead of it. Past that node nothing decides by a junction, and in the band the geometry
    /// would release at once with UAL926 still coming the other way along the route. The hold lasts until it has left the route.
    /// </summary>
    [Fact]
    public void DeferredGiveWayTaxi_TrafficHeadOnAlongTheRoute_Holds()
    {
        WithEngineInBand(
            (engine, layout) =>
            {
                AircraftState held = Assert.IsType<AircraftState>(engine.FindAircraft(HeldCallsign));
                AircraftState traffic = Assert.IsType<AircraftState>(engine.FindAircraft(TrafficCallsign));
                DeferredDispatch deferral = Defer(engine, held, $"GIVEWAY UAL926 {HeadOnTaxi}");
                TaxiRoute route = Assert.IsType<TaxiRoute>(Preview(engine, held, deferral));
                Assert.True(HeldByTheHeadOnRule(held, traffic, route), "test setup: UAL926 should run head-on along the route");

                int secondsDecidedByHeadOn = 0;
                int? firedAt = null;
                for (int t = FirstBandSecond + 1; (t <= 2400) && (firedAt is null); t++)
                {
                    bool nothingElseHolds = LeftToTheHeadOnRule(held, traffic, route);
                    bool inBand = InCrossingBand(held, traffic);
                    engine.TickOneSecond();
                    bool headOn = HeldByTheHeadOnRule(held, traffic, route);
                    if (!HasDeferral(held))
                    {
                        firedAt = t;
                        Assert.False(headOn, $"t={t}: the deferral fired with UAL926 still running head-on along the route");
                    }
                    else if (nothingElseHolds && inBand)
                    {
                        secondsDecidedByHeadOn++;
                    }
                }

                output.WriteLine($"deferral fired at t={firedAt}, {secondsDecidedByHeadOn} s held in the band by the head-on rule alone");
                Assert.True(secondsDecidedByHeadOn > 0, "test setup: the head-on rule alone should hold it in the band");
                Assert.True(firedAt is not null, "the deferral never fired once UAL926 was past");
            }
        );
    }

    /// <summary>
    /// The queued form of the head-on rule: the block waits on the route being driven while UAL926 comes the other way along it.
    /// UAL512 is removed and 1R cleared after the TAXI: at the band second UAL2237 holds short of 1R at rest on 1L (measured
    /// HoldingShortPhase at 0.0 kt, 37.612871391, -122.378084083), and a cleared crossing goes ahead.
    /// </summary>
    [Fact]
    public void QueuedGiveWayBlock_HeadOnAlongItsRoute_Holds()
    {
        WithEngineInBand(
            (engine, _) =>
            {
                AircraftState held = Assert.IsType<AircraftState>(engine.FindAircraft(HeldCallsign));
                AircraftState traffic = Assert.IsType<AircraftState>(engine.FindAircraft(TrafficCallsign));
                CommandResult result = engine.SendCommand(HeldCallsign, $"{HeadOnTaxi}; GIVEWAY UAL926 RWY 28L");
                Assert.True(result.Success, result.Message);
                RemoveUal512(engine);
                CrossOneRight(engine);
                CommandBlock block = Assert.Single(held.Queue.Blocks, b => b.Trigger?.Type == BlockTriggerType.GiveWay);
                TaxiRoute route = RouteOf(held);

                int secondsDecidedByHeadOn = 0;
                bool heldMoved = false;
                for (int t = FirstBandSecond + 1; t <= FirstBandSecond + 60; t++)
                {
                    bool nothingElseHolds = LeftToTheHeadOnRule(held, traffic, route) && InCrossingBand(held, traffic);
                    engine.TickOneSecond();
                    heldMoved |= held.GroundSpeed > 1;
                    if (nothingElseHolds && HeldByTheHeadOnRule(held, traffic, route))
                    {
                        secondsDecidedByHeadOn++;
                        Assert.False(block.TriggerMet, $"t={t}: the queued block passed with UAL926 running head-on along its route");
                    }
                }

                Assert.True(heldMoved, "test premise: UAL2237 never taxied above 1 kt on the route it is driving");
                Assert.True(secondsDecidedByHeadOn > 0, "test setup: the head-on rule alone should hold the block in the band");
            }
        );
    }

    /// <summary>
    /// UAL2237, put on node 280 where N leaves F with <c>TAXI N</c> previewed from there, stands midway along one of that route's
    /// segments, no longer occupying the segment's from-node: the first edge, 280 to 715, its tail past node 280, or the edge after
    /// it. UAL926 is put on a route that comes back along N the other way, down that segment toward UAL2237, and on east along F.
    /// The head-on is decided at the segment's from-node: UAL2237 holds for UAL926 there until UAL926's tail has cleared that node
    /// by UAL2237's half-span plus the wingtip buffer, and is released once it has.
    /// </summary>
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public void GiveWay_HeadOnTrafficComingDownTheHeldAircraftsEdge_HoldsUntilItsTailClearsTheEdgesFromNode(int heldSegment)
    {
        WithEngineInBand(
            (engine, layout) =>
            {
                AircraftState held = Assert.IsType<AircraftState>(engine.FindAircraft(HeldCallsign));
                AircraftState traffic = Assert.IsType<AircraftState>(engine.FindAircraft(TrafficCallsign));
                GroundNode start = layout.Nodes[NFromFNodeId];
                held.Position = start.Position;
                held.TrueHeading = new TrueHeading(GeoMath.BearingTo(start.Position, layout.Nodes[NFirstEdgeEndNodeId].Position));
                TaxiRoute route = Assert.IsType<TaxiRoute>(engine.PreviewDeferredTaxiRoute(held, TaxiOf("TAXI N"), isScenarioScripted: false));
                Assert.Equal((NFromFNodeId, NFirstEdgeEndNodeId), (route.Segments[0].FromNodeId, route.Segments[0].ToNodeId));
                Assert.True(route.Segments.Count > heldSegment + 1, $"test setup: TAXI N should run on past its segment {heldSegment}");
                TaxiRouteSegment edge = route.Segments[heldSegment];
                PlaceAlong(held, route, route.Segments.Take(heldSegment).Sum(s => ChordFt(s.Edge)) + (ChordFt(edge.Edge) / 2));
                Assert.Equal(heldSegment, route.CurrentSegmentIndex);
                Assert.DoesNotContain(edge.FromNodeId, GroundConflictDetector.HeldRouteNodes(held, route).Keys);

                List<TaxiRouteSegment> alongF = [.. RouteOf(traffic).Segments.SkipWhile(s => s.FromNodeId != NFromFNodeId).Take(2)];
                Assert.True(alongF.Count > 0, $"test setup: UAL926's route should run on along F from node {NFromFNodeId}");
                TaxiRoute downTheEdge = NewRoute([.. route.Segments.Take(heldSegment + 2).Reverse().Select(Reversed), .. alongF]);
                traffic.Ground.AssignedTaxiRoute = downTheEdge;
                Assert.Same(downTheEdge, FollowingPhase.DrivenRouteOf(traffic));
                string trafficNodes = string.Join(" ", downTheEdge.Segments.Select(s => $"{s.FromNodeId}>{s.ToNodeId}"));
                output.WriteLine($"UAL2237 on {edge.FromNodeId}>{edge.ToNodeId}; UAL926 {trafficNodes}");

                double toFromNodeFt = downTheEdge.Segments.Take(2).Sum(s => ChordFt(s.Edge));
                double trafficHalfLengthFt = AircraftLength.ResolveFt(traffic.AircraftType) / 2.0;
                double requiredTailPastFt = HalfSpanFt(held.AircraftType) + GroundOutlineSweep.WingtipBufferFt;
                double clearsAtFt = toFromNodeFt + trafficHalfLengthFt + requiredTailPastFt;
                for (double alongFt = 0; alongFt <= clearsAtFt - 10; alongFt += 10)
                {
                    PlaceAlong(traffic, downTheEdge, alongFt);
                    GroundConflictDetector.GiveWayRouteVerdict? verdict = GroundConflictDetector.GiveWayRouteVerdictOf(held, traffic, route);
                    double tailPastFt = alongFt - toFromNodeFt - trafficHalfLengthFt;
                    Assert.True(
                        (verdict is { Clear: false } holding) && (holding.Junction.NodeId == edge.FromNodeId),
                        $"UAL926's tail {tailPastFt:F0} ft past node {edge.FromNodeId}: UAL2237 should hold for it there, verdict {verdict}"
                    );
                }

                PlaceAlong(traffic, downTheEdge, clearsAtFt + 10);
                GroundConflictDetector.GiveWayRouteVerdict? cleared = GroundConflictDetector.GiveWayRouteVerdictOf(held, traffic, route);
                string where = $"UAL926's tail {requiredTailPastFt + 10:F0} ft past node {edge.FromNodeId}";
                output.WriteLine($"{where}: verdict {cleared}");
                Assert.True(cleared is { Clear: true }, $"{where}: UAL2237 should be released, verdict {cleared}");
            }
        );
    }

    /// <summary>
    /// Head-on along F, each told to give way to the other, with no crossing from the higher callsign's side: UAL2237, put on node 283
    /// on F east of UAL926 and cleared <c>TAXI F A #1144</c> back along UAL926's route, and UAL926 eastbound. One of them goes within
    /// 120 s; the pair never deadlocks.
    /// </summary>
    [Fact]
    public void GiveWay_HeadOnMutualGiveWay_NoCrossingFromTheHigherCallsign_OneGoes()
    {
        WithEngineInBand(
            (engine, layout) =>
            {
                AircraftState held = Assert.IsType<AircraftState>(engine.FindAircraft(HeldCallsign));
                AircraftState traffic = Assert.IsType<AircraftState>(engine.FindAircraft(TrafficCallsign));
                GroundNode start = layout.Nodes[HeadOnStartNodeId];
                held.Position = start.Position;
                held.TrueHeading = new TrueHeading(GeoMath.BearingTo(start.Position, layout.Nodes[HeadOnStartNodeId - 1].Position));
                CommandResult taxi = engine.SendCommand(HeldCallsign, "TAXI F A #1144");
                Assert.True(taxi.Success, taxi.Message);
                Assert.Equal(HeadOnStartNodeId, RouteOf(held).Segments[0].FromNodeId);
                CommandResult heldGiveWay = engine.SendCommand(HeldCallsign, "GIVEWAY UAL926");
                Assert.True(heldGiveWay.Success, heldGiveWay.Message);
                CommandResult trafficGiveWay = engine.SendCommand(TrafficCallsign, "GIVEWAY UAL2237");
                Assert.True(trafficGiveWay.Success, trafficGiveWay.Message);
                Assert.True(
                    GroundConflictDetector.GiveWayJunctionOf(traffic, held) is null,
                    "test setup: UAL926's route should meet UAL2237's across it nowhere"
                );

                int? firstReleaseAt = null;
                for (int t = 1; (t <= 120) && (firstReleaseAt is null); t++)
                {
                    engine.TickOneSecond();
                    if ((held.Ground.Hold is null) || (traffic.Ground.Hold is null))
                    {
                        firstReleaseAt = t;
                    }
                }

                output.WriteLine(
                    $"first release at t+{firstReleaseAt?.ToString(CultureInfo.InvariantCulture) ?? "none"}: UAL2237 hold "
                        + $"{held.Ground.Hold?.Kind.ToString() ?? "-"}, "
                        + $"UAL926 hold {traffic.Ground.Hold?.Kind.ToString() ?? "-"}"
                );
                Assert.True(firstReleaseAt is not null, "both still give way to each other after 120 s");
                Assert.True(held.Ground.Hold is null, "UAL2237, sorting first, should go");
                Assert.True(traffic.Ground.Hold?.IsGiveWayFor(HeldCallsign), "UAL926 should keep holding for UAL2237");
            }
        );
    }

    /// <summary>A node on F east of UAL926, its route running on west to node 282.</summary>
    private const int HeadOnStartNodeId = 283;

    /// <summary>
    /// Whether no crossing the traffic has still to clear decides the pair on <paramref name="route"/>, so only the head-on rule
    /// can hold it.
    /// </summary>
    private static bool LeftToTheHeadOnRule(AircraftState held, AircraftState traffic, TaxiRoute route) =>
        GroundConflictDetector.GiveWayJunctionOf(held, traffic, route) is null or { TrafficPast: true };

    /// <summary>Whether the routes hold the pair on <paramref name="route"/>: their verdict is not clear.</summary>
    private static bool HeldByTheHeadOnRule(AircraftState held, AircraftState traffic, TaxiRoute route) =>
        GroundConflictDetector.GiveWayRouteVerdictOf(held, traffic, route) is { Clear: false };

    private void WithEngineInBand(Action<SimulationEngine, AirportGroundLayout> test) => RunInBand(prefix, test);
}
