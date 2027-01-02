using System.Text.Json;
using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Data.Airport.Precompute;
using Yaat.Sim.Data.Faa;
using Yaat.Sim.Phases.Ground;
using Yaat.Sim.Simulation;
using static Yaat.Sim.Tests.Simulation.SfoGiveWayPair;

namespace Yaat.Sim.Tests.Simulation;

/// <summary>
/// YAAT-1263: at SFO (S1-SFO-3 Ground Control 28RT) UAL2237 was cleared <c>TAXI GL L LF F 28L</c> at t=2081 and told
/// <c>GIVEWAY UAL926</c> at t=2098, with UAL926 (<c>TAXI A F 28L</c>, <c>CROSS 1L 1R</c>) about 5,000 ft away crossing at
/// 90 degrees toward F. The hold released at once, UAL2237 entered F first, and UAL926 ended stopped behind it. The give-way
/// must hold UAL2237 short of the node where the routes meet until UAL926's tail has cleared it (7110.65 3-7-2.a).
///
/// <para>
/// Until then UAL2237's nose keeps UAL926's half-span plus the wingtip buffer off UAL926's inbound path only, and UAL2237 never
/// passes the node ahead of UAL926's tail. Both leave the node along F, so it is a merge: a merge hands over to in-trail
/// spacing on the shared taxiway, and the edge out of the node is UAL2237's own route, which an aircraft falling in behind
/// must approach before the leader's tail has cleared the node.
/// </para>
/// </summary>
public partial class SfoGiveWayCrossingTests(ITestOutputHelper output, SfoGiveWayPrefixFixture prefix) : IClassFixture<SfoGiveWayPrefixFixture>
{
    private const string BundlePath = SfoGiveWayPrefixFixture.BundlePath;

    /// <summary>Points sampled along a fillet arc for the traffic's path.</summary>
    private const int ArcSamples = 32;

    /// <summary>
    /// The recording's own clearances replayed to t=2098, then UAL512 is removed from the scene. With the t=1915 RES releasing it,
    /// UAL512 has left the 1R queue, so at t=2098 UAL2237 is already past 1R and taxiing on 1L under the GIVEWAY to UAL926: measured
    /// <c>TaxiingPhase</c> at 17.0 kt, heading 117.891, 37.6125538, -122.3773267. No <c>CROSS 1R</c> is issued — it is refused there
    /// ("CROSS 1R: not holding short of runway 1R"), and UAL2237 never holds short of 1R again through t=2200.
    /// </summary>
    [Fact]
    public void UAL2237_GiveWayToUAL926OnF_WaitsUntilUAL926HasPassed()
    {
        var groundData = RecordingGroundData.VersionPinned(BundlePath, "UAL2237's GIVEWAY to UAL926 crossing toward F");
        if (groundData.GetLayout("SFO") is null)
        {
            return;
        }

        TestVnasData.EnsureInitialized();
        RecordingArchive? archive = RecordingLoader.OpenArchive(BundlePath);
        Assert.NotNull(archive);

        using (archive)
        {
            var engine = new SimulationEngine(groundData, PushPlanStore.CreateShipped());
            engine.Replay(archive.ToBaseSessionRecording(), 2098);
            RemoveUal512(engine);

            AircraftState held = Assert.IsType<AircraftState>(engine.FindAircraft(HeldCallsign));
            AircraftState traffic = Assert.IsType<AircraftState>(engine.FindAircraft(TrafficCallsign));
            Assert.True(held.Ground.Hold?.IsGiveWayFor(TrafficCallsign), "test setup: UAL2237 gives way to UAL926 at t=2098");

            GroundConflictDetector.GiveWayJunction? junction = GroundConflictDetector.GiveWayJunctionOf(held, traffic);
            Assert.True(junction is { TrafficPast: false }, "test setup: the routes should meet at a node UAL926 has still to clear");
            int nodeId = junction.Value.NodeId;
            double requiredTailPastFt = junction.Value.RequiredPastFt;
            double trafficHalfLengthFt = AircraftLength.ResolveFt(traffic.AircraftType) / 2.0;
            double heldHalfLengthFt = AircraftLength.ResolveFt(held.AircraftType) / 2.0;
            double noseRequiredFt = HalfSpanFt(traffic.AircraftType) + GroundOutlineSweep.WingtipBufferFt;
            List<LatLon> trafficPath = InboundPathToNode(RouteOf(traffic), nodeId);
            output.WriteLine(
                $"shared node {nodeId}, UAL926's tail must be {requiredTailPastFt:F0} ft past it, "
                    + $"UAL2237's nose {noseRequiredFt:F0} ft off its inbound path"
            );

            double heldPastFt = double.NaN;
            double trafficPastFt = double.NaN;
            bool heldMoved = false;
            for (int t = 2099; t <= 2400; t++)
            {
                engine.TickOneSecond();
                heldMoved |= held.GroundSpeed > 1;
                heldPastFt = CentrePastFt(held, nodeId);
                trafficPastFt = CentrePastFt(traffic, nodeId);
                double trafficTailPastFt = trafficPastFt - trafficHalfLengthFt;
                LatLon heldNose = GeoMath.ProjectPoint(held.Position, held.TrueHeading, heldHalfLengthFt / GeoMath.FeetPerNm);
                double noseOffPathFt = DistanceToPathFt(trafficPath, heldNose);
                if (t % 10 == 0)
                {
                    output.WriteLine(
                        $"t={t} UAL2237 hold={held.Ground.Hold?.Kind.ToString() ?? "-"} gs={held.GroundSpeed:F1} past={heldPastFt:F0}ft "
                            + $"nose off path={noseOffPathFt:F0}ft | UAL926 gs={traffic.GroundSpeed:F1} tail past={trafficTailPastFt:F0}ft"
                    );
                }

                Assert.True(
                    (heldPastFt < 0) || (trafficTailPastFt >= requiredTailPastFt),
                    $"t={t}: UAL2237 is {heldPastFt:F0} ft past node {nodeId} while UAL926's tail is only {trafficTailPastFt:F0} ft past it "
                        + $"(needs {requiredTailPastFt:F0} ft)"
                );
                Assert.True(
                    (trafficTailPastFt >= requiredTailPastFt) || (noseOffPathFt >= noseRequiredFt),
                    $"t={t}: UAL2237's nose is {noseOffPathFt:F0} ft off UAL926's inbound path to node {nodeId} (needs {noseRequiredFt:F0} ft) "
                        + $"while UAL926's tail is only {trafficTailPastFt:F0} ft past it"
                );
                Assert.True(
                    (trafficTailPastFt >= requiredTailPastFt) || (heldPastFt < 0) || (heldPastFt < trafficTailPastFt),
                    $"t={t}: UAL2237 is {heldPastFt:F0} ft past node {nodeId}, ahead of UAL926's tail at {trafficTailPastFt:F0} ft"
                );
            }

            Assert.True(heldMoved, "test premise: UAL2237 never taxied above 1 kt between t=2099 and t=2400, so the give-way was never exercised");
            Assert.True(
                trafficPastFt > heldPastFt,
                $"at t=2400 UAL926 is {trafficPastFt:F0} ft past node {nodeId}, behind UAL2237 at {heldPastFt:F0} ft"
            );
        }
    }

    /// <summary>
    /// YAAT-1266: the same clearance as one deferred <c>GIVEWAY UAL926 TAXI GL L LF F 28L</c> issued at t=2082. UAL2237 is held short with
    /// no route to it yet and its heading is 60-120 degrees off UAL926's, where the geometry alone would release it at once.
    /// The 1R queue ahead of it (UAL512, UAL2344) is removed so UAL2237 holds short of 1R, as it did before a cleared crossing could
    /// go ahead with the far side blocked.
    /// </summary>
    [Fact]
    public void DeferredGiveWayTaxi_CrossingTraffic_WaitsForTheTailPastTheSharedNode()
    {
        WithEngineInBand(
            (engine, layout) =>
            {
                AircraftState held = Assert.IsType<AircraftState>(engine.FindAircraft(HeldCallsign));
                AircraftState traffic = Assert.IsType<AircraftState>(engine.FindAircraft(TrafficCallsign));
                output.WriteLine(
                    $"t={FirstBandSecond} UAL2237 heading {held.TrueHeading.Degrees:F1}, UAL926 heading {traffic.TrueHeading.Degrees:F1}, "
                        + $"phase {held.Phases?.CurrentPhase?.GetType().Name}"
                );
                Assert.True(InCrossingBand(held, traffic), "test setup: the pair must be in the 60-120 degree band");

                RemoveUal512(engine);
                Assert.NotNull(engine.FindAircraft("UAL2344"));
                engine.DeleteAircraft("UAL2344", "test setup");
                int deferredAt = FirstBandSecond;
                while ((held.Phases?.CurrentPhase is not HoldingShortPhase) && (deferredAt < FirstBandSecond + 120))
                {
                    engine.TickOneSecond();
                    deferredAt++;
                }

                Assert.True(
                    held.Phases?.CurrentPhase is HoldingShortPhase,
                    $"test premise: UAL2237 should hold short of 1R within 120 s, phase {held.Phases?.CurrentPhase?.GetType().Name}"
                );
                output.WriteLine($"t={deferredAt} UAL2237 holding short of 1R");
                Assert.True(InCrossingBand(held, traffic), $"test setup: the pair must still be in the 60-120 degree band at t={deferredAt}");
                DeferredDispatch deferral = Defer(engine, held, DeferredTaxi);
                TaxiRoute preview = Assert.IsType<TaxiRoute>(Preview(engine, held, deferral));
                GroundConflictDetector.GiveWayJunction? junction = GroundConflictDetector.GiveWayJunctionOf(held, traffic, preview);
                Assert.True(junction is { TrafficPast: false }, "test setup: the previewed route should meet UAL926 at a node it has still to clear");
                int nodeId = junction.Value.NodeId;
                double requiredTailPastFt = junction.Value.RequiredPastFt;
                double trafficHalfLengthFt = AircraftLength.ResolveFt(traffic.AircraftType) / 2.0;

                var trigger = new BlockTrigger { Type = BlockTriggerType.GiveWay, TargetCallsign = TrafficCallsign };
                int secondsGeometryAloneWouldRelease = 0;
                int? firedAt = null;
                bool movedAfterFiring = false;
                for (int t = deferredAt + 1; t <= 2400; t++)
                {
                    engine.TickOneSecond();
                    if (
                        (firedAt is null)
                        && HasDeferral(held)
                        && FlightPhysics.IsGiveWayMet(held, trigger, engine.FindAircraft)
                        && (Preview(engine, held, deferral) is { } route)
                        && (GroundConflictDetector.GiveWayRouteVerdictOf(held, traffic, route) is { Clear: false })
                    )
                    {
                        secondsGeometryAloneWouldRelease++;
                    }

                    double trafficTailPastFt = CentrePastFt(traffic, nodeId) - trafficHalfLengthFt;
                    if ((firedAt is null) && !HasDeferral(held))
                    {
                        firedAt = t;
                        output.WriteLine($"t={t} deferral fired with UAL926's tail {trafficTailPastFt:F0} ft past node {nodeId}");
                        Assert.True(
                            trafficTailPastFt >= requiredTailPastFt,
                            $"t={t}: the deferral fired with UAL926's tail {trafficTailPastFt:F0} ft past node {nodeId} "
                                + $"(needs {requiredTailPastFt:F0} ft)"
                        );
                    }

                    if (firedAt is not null)
                    {
                        movedAfterFiring |= held.GroundSpeed > 1;
                        double heldPastFt = CentrePastFt(held, nodeId);
                        Assert.True(
                            (heldPastFt < 0) || (heldPastFt < trafficTailPastFt),
                            $"t={t}: UAL2237 is {heldPastFt:F0} ft past node {nodeId}, ahead of UAL926's tail at {trafficTailPastFt:F0} ft"
                        );
                    }
                }

                Assert.True(firedAt is not null, $"the deferral never fired, so UAL2237 never taxied (UAL926 gs {traffic.GroundSpeed:F1})");
                Assert.True(movedAfterFiring, "test premise: UAL2237 never taxied above 1 kt once the deferral fired");
                Assert.True(
                    secondsGeometryAloneWouldRelease > 0,
                    "test setup: the geometry alone should have released the deferral while the shared node held it"
                );
            }
        );
    }

    /// <summary>
    /// A TAXI that resolves to no route leaves nothing to judge: the geometry still releases it, and the TAXI refuses when it fires.
    /// </summary>
    [Fact]
    public void DeferredGiveWay_PreviewFails_KeepsTheGeometry()
    {
        WithEngineInBand(
            (engine, layout) =>
            {
                AircraftState held = Assert.IsType<AircraftState>(engine.FindAircraft(HeldCallsign));
                AircraftState traffic = Assert.IsType<AircraftState>(engine.FindAircraft(TrafficCallsign));
                Assert.True(InCrossingBand(held, traffic), "test setup: the pair must be in the 60-120 degree band");

                DeferredDispatch deferral = Defer(engine, held, "GIVEWAY UAL926 TAXI GL #999999 28L");
                Assert.Null(Preview(engine, held, deferral));

                engine.TickOneSecond();

                Assert.False(HasDeferral(held), "the geometry releases a deferral whose route fails to build");
            }
        );
    }

    [Fact]
    public void DeferredGiveWay_NonTaxiPayload_KeepsTheGeometry()
    {
        WithEngineInBand(
            (engine, _) =>
            {
                AircraftState held = Assert.IsType<AircraftState>(engine.FindAircraft(HeldCallsign));
                AircraftState traffic = Assert.IsType<AircraftState>(engine.FindAircraft(TrafficCallsign));
                Assert.True(InCrossingBand(held, traffic), "test setup: the pair must be in the 60-120 degree band");

                Defer(engine, held, "GIVEWAY UAL926 RWY 28L");

                engine.TickOneSecond();

                Assert.False(HasDeferral(held), "a payload with no TAXI has no route to judge, so the geometry releases it");
            }
        );
    }

    /// <summary>The preview the deferred form judges changes nothing on the aircraft.</summary>
    [Fact]
    public void DeferredGiveWay_Preview_LeavesTheAircraftSnapshotUnchanged()
    {
        WithEngineInBand(
            (engine, layout) =>
            {
                AircraftState held = Assert.IsType<AircraftState>(engine.FindAircraft(HeldCallsign));
                DeferredDispatch deferral = Defer(engine, held, DeferredTaxi);
                string before = JsonSerializer.Serialize(held.ToSnapshot());

                Assert.IsType<TaxiRoute>(Preview(engine, held, deferral));

                Assert.Equal(before, JsonSerializer.Serialize(held.ToSnapshot()));
            }
        );
    }

    /// <summary>
    /// A GiveWay block queued behind a TAXI has no TAXI of its own to preview, so the route UAL2237 is driving decides: in the band the
    /// routes still meet at a node UAL926 has to clear, so the block waits. The TAXI holds short of F, so UAL2237 is still short of the
    /// node when UAL926 clears it and the block passes: a queued block stops nothing, and run on it would enter F first. UAL512 is
    /// removed and 1R cleared after the TAXI: at the band second UAL2237 holds short of 1R at rest on 1L (measured HoldingShortPhase
    /// at 0.0 kt, 37.612871391, -122.378084083), and a cleared crossing goes ahead.
    /// </summary>
    [Fact]
    public void QueuedGiveWayBlock_DrivingARoute_WaitsForTheTail()
    {
        WithEngineInBand(
            (engine, _) =>
            {
                AircraftState held = Assert.IsType<AircraftState>(engine.FindAircraft(HeldCallsign));
                AircraftState traffic = Assert.IsType<AircraftState>(engine.FindAircraft(TrafficCallsign));
                CommandResult result = engine.SendCommand(HeldCallsign, "TAXI GL L LF F 28L HS F@LF; GIVEWAY UAL926 RWY 28L");
                Assert.True(result.Success, result.Message);
                RemoveUal512(engine);
                CrossOneRight(engine);
                CommandBlock block = Assert.Single(held.Queue.Blocks, b => b.Trigger?.Type == BlockTriggerType.GiveWay);

                int secondsWaited = 0;
                bool heldMoved = false;
                for (int t = FirstBandSecond + 1; t <= 2400; t++)
                {
                    bool mustWait = GroundConflictDetector.GiveWayJunctionOf(held, traffic) is { TrafficPast: false };
                    engine.TickOneSecond();
                    heldMoved |= held.GroundSpeed > 1;
                    if (mustWait && (GroundConflictDetector.GiveWayJunctionOf(held, traffic) is { TrafficPast: false }))
                    {
                        secondsWaited++;
                        Assert.False(block.TriggerMet, $"t={t}: the queued block passed with UAL926 still short of clearing the shared node");
                    }
                }

                Assert.True(heldMoved, "test premise: UAL2237 never taxied above 1 kt on the route it is driving");
                Assert.True(secondsWaited > 0, "test setup: the pair should spend time with UAL926 short of the node");
                Assert.True(block.TriggerMet, "the queued block never passed, though UAL926 cleared the shared node");
            }
        );
    }

    /// <summary>
    /// A cleared junction is final whatever the geometry says. <c>TAXI GL L A F 28L</c> meets UAL926 at a node on F; it is held there,
    /// stopped just past it, where UAL2237's heading puts it behind the abeam line of a same-direction pair, which the geometry holds.
    /// </summary>
    [Fact]
    public void DeferredGiveWay_JunctionCleared_FiresWhateverTheGeometry()
    {
        WithEngineInBand(
            (engine, layout) =>
            {
                AircraftState held = Assert.IsType<AircraftState>(engine.FindAircraft(HeldCallsign));
                AircraftState traffic = Assert.IsType<AircraftState>(engine.FindAircraft(TrafficCallsign));
                StopTrafficPastTheSharedNode(engine, held, traffic);

                Defer(engine, held, "GIVEWAY UAL926 TAXI GL L A F 28L");
                engine.TickOneSecond();

                Assert.False(HasDeferral(held), "the cleared junction should fire the deferral whatever the geometry says");
            }
        );
    }

    /// <summary>
    /// The TAXI need not lead its block: <c>RWY 28L, TAXI ...</c> is judged on the route, not released by the geometry in the band.
    /// </summary>
    [Fact]
    public void DeferredGiveWay_RwyFirstPayload_IsJudgedOnItsTaxiRoute()
    {
        WithEngineInBand(
            (engine, layout) =>
            {
                AircraftState held = Assert.IsType<AircraftState>(engine.FindAircraft(HeldCallsign));
                AircraftState traffic = Assert.IsType<AircraftState>(engine.FindAircraft(TrafficCallsign));
                Assert.True(InCrossingBand(held, traffic), "test setup: the pair must be in the 60-120 degree band");

                DeferredDispatch deferral = Defer(engine, held, "GIVEWAY UAL926 RWY 28L, TAXI GL L LF F 28L");
                Assert.Single(deferral.Payload.Blocks);
                TaxiRoute route = Assert.IsType<TaxiRoute>(Preview(engine, held, deferral));
                Assert.True(
                    GroundConflictDetector.GiveWayJunctionOf(held, traffic, route) is { TrafficPast: false },
                    "test setup: the route should meet UAL926 at a node it has still to clear"
                );

                engine.TickOneSecond();

                Assert.True(HasDeferral(held), "the TAXI behind the RWY should hold the deferral for the shared node");
            }
        );
    }

    /// <summary>
    /// The queued form of <see cref="DeferredGiveWay_JunctionCleared_FiresWhateverTheGeometry"/>: UAL926 stopped just past the node
    /// where <c>TAXI GL L A F 28L</c> meets it, the geometry holding, a GiveWay block queued behind that TAXI passes on the cleared node.
    /// </summary>
    [Fact]
    public void QueuedGiveWayBlock_JunctionCleared_PassesWhateverTheGeometry()
    {
        WithEngineInBand(
            (engine, _) =>
            {
                AircraftState held = Assert.IsType<AircraftState>(engine.FindAircraft(HeldCallsign));
                AircraftState traffic = Assert.IsType<AircraftState>(engine.FindAircraft(TrafficCallsign));
                BlockTrigger trigger = StopTrafficPastTheSharedNode(engine, held, traffic);

                CommandResult result = engine.SendCommand(HeldCallsign, "TAXI GL L A F 28L; GIVEWAY UAL926 RWY 28L");
                Assert.True(result.Success, result.Message);
                CommandBlock block = Assert.Single(held.Queue.Blocks, b => b.Trigger?.Type == BlockTriggerType.GiveWay);
                engine.TickOneSecond();

                Assert.False(FlightPhysics.IsGiveWayMet(held, trigger, engine.FindAircraft), "test setup: the geometry should still say hold");
                Assert.True(block.TriggerMet, "the cleared junction should pass the queued block whatever the geometry says");
            }
        );
    }

    private const string DeferredTaxi = "GIVEWAY UAL926 TAXI GL L LF F 28L";

    /// <summary>
    /// The pavement of <paramref name="route"/>'s edges from its current segment up to and into <paramref name="nodeId"/>, as one
    /// polyline: the traffic's inbound path, without the edge out of the node.
    /// </summary>
    private static List<LatLon> InboundPathToNode(TaxiRoute route, int nodeId)
    {
        int intoNode = route.Segments.FindIndex(s => s.ToNodeId == nodeId);
        Assert.True(intoNode >= 0, $"the traffic's route never passes node {nodeId}");
        int first = Math.Clamp(route.CurrentSegmentIndex, 0, intoNode);
        List<LatLon> path = [.. PavementPoints(route.Segments[first].Edge)];
        for (int i = first + 1; i <= intoNode; i++)
        {
            path.AddRange(PavementPoints(route.Segments[i].Edge).Skip(1));
        }

        return path;
    }

    /// <summary>
    /// An edge's pavement from its from-node to its to-node: a fillet arc sampled off its Bézier, a straight edge through its
    /// intermediate points.
    /// </summary>
    private static List<LatLon> PavementPoints(DirectionalEdge edge)
    {
        if (edge.Edge is GroundArc arc)
        {
            CubicBezier curve = arc.ToBezier();
            bool forward = arc.Nodes[0].Id == edge.FromNodeId;
            return
            [
                .. Enumerable
                    .Range(0, ArcSamples + 1)
                    .Select(i => curve.Evaluate(forward ? (double)i / ArcSamples : 1.0 - ((double)i / ArcSamples)))
                    .Select(p => new LatLon(p.Lat, p.Lon)),
            ];
        }

        if (edge.Edge is GroundEdge { IntermediatePoints.Count: > 0 } straight)
        {
            List<LatLon> points =
            [
                straight.Nodes[0].Position,
                .. straight.IntermediatePoints.Select(p => new LatLon(p.Lat, p.Lon)),
                straight.Nodes[1].Position,
            ];
            if (straight.Nodes[0].Id != edge.FromNodeId)
            {
                points.Reverse();
            }

            return points;
        }

        return [edge.FromNode.Position, edge.ToNode.Position];
    }

    /// <summary>The closest (ft) <paramref name="point"/> comes to the polyline <paramref name="path"/>.</summary>
    private static double DistanceToPathFt(List<LatLon> path, LatLon point)
    {
        double best = double.MaxValue;
        for (int i = 1; i < path.Count; i++)
        {
            best = Math.Min(best, GeoMath.DistanceToSegmentFt(point, path[i - 1], path[i]));
        }

        return best;
    }

    private void WithEngineInBand(Action<SimulationEngine, AirportGroundLayout> test) => RunInBand(prefix, test);
}
