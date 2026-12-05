using Microsoft.Extensions.Logging.Abstractions;
using Xunit;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Data.Airport.Precompute;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Ground;
using Yaat.Sim.Simulation;

namespace Yaat.Sim.Tests;

/// <summary>
/// The chord-chain curve speed (YAAT-3423 / YAAT-3424): √(0.13 g × R) on the chain's radius, estimated as the circumradius of
/// three consecutive nodes, and the planned taxi speed where that is lower. And the chain's lead on KSFO's L-F connector (LF):
/// cut before a bar not cleared, with the hold-short stop unmoved, none in a stop target's final window, and always the
/// arc-length lead: the bearing along the chain from the foot to the look-ahead point less the tangent at the foot.
/// </summary>
public class ChordChainPursuitTests(ITestOutputHelper output)
{
    private const double Dt = 0.25;
    private const string Type = "B738";
    private const double SpeedKts = 15.0;

    /// <summary>The nose stays this close (ft) to a chord chain's centreline (YAAT convention, 3-5 ft).</summary>
    private const double MaxCentrelineOffsetFt = 5.0;

    /// <summary>How far (deg) the lead flown may differ from the arc-length lead the test recomputes: rounding only.</summary>
    private const double ArcLeadToleranceDeg = 1e-6;

    [Theory]
    [InlineData(190.0, 16.7)]
    [InlineData(400.0, 24.2)]
    public void CurveSpeedCap_IsLateralLimitOnRadius(double radiusFt, double expectedKts) =>
        Assert.Equal(expectedKts, ChordChainPursuit.CurveSpeedCapKts(radiusFt), 0.1);

    [Theory]
    [InlineData(1100.0)]
    [InlineData(1600.0)]
    public void CurveSpeedCap_WideRadius_PlannedTaxiSpeedBinds(double radiusFt)
    {
        double planned = CategoryPerformance.TaxiSpeed(AircraftCategory.Jet);
        Assert.Equal(planned, Math.Min(planned, ChordChainPursuit.CurveSpeedCapKts(radiusFt)));
    }

    /// <summary>The same 500 ft arc drawn with 3°, 8° and 15° chords, and with unequal 4°/11° chords, gives R within 5 %.</summary>
    [Theory]
    [InlineData(3.0, 3.0)]
    [InlineData(8.0, 8.0)]
    [InlineData(15.0, 15.0)]
    [InlineData(4.0, 11.0)]
    public void Circumradius_SameArcAnyChordSpacing_WithinFivePercent(double firstStepDeg, double secondStepDeg)
    {
        const double radiusFt = 500.0;
        var centre = new LatLon(37.62, -122.38);
        LatLon a = OnArc(centre, radiusFt, 10.0);
        LatLon b = OnArc(centre, radiusFt, 10.0 + firstStepDeg);
        LatLon c = OnArc(centre, radiusFt, 10.0 + firstStepDeg + secondStepDeg);
        Assert.Equal(radiusFt, ChordChainPursuit.CircumradiusFt(a, b, c), radiusFt * 0.05);
    }

    [Fact]
    public void Circumradius_CollinearNodes_IsUnbounded()
    {
        var a = new LatLon(37.62, -122.38);
        LatLon b = GeoMath.ProjectPoint(a, new TrueHeading(90.0), 100.0 / GeoMath.FeetPerNm);
        LatLon c = GeoMath.ProjectPoint(b, new TrueHeading(90.0), 100.0 / GeoMath.FeetPerNm);
        Assert.True(ChordChainPursuit.CircumradiusFt(a, b, c) > 1e6);
    }

    /// <summary>The S2-SFO-3 bundle the LF replays come from (<see cref="Simulation.GroundTaxi.Issue1429SfoLfConnectorSpeedTests"/>).</summary>
    private const string RecordingPath = "TestData/issue1429-sfo-taxi-curve-speed-recording.yaat-bug-report-bundle.zip";

    /// <summary>
    /// How far (ft) past the painted stop, and short of it, the aircraft may come to rest: the hold-short stop tolerances of
    /// <see cref="Simulation.GroundTaxi.FirmRateHoldShortTests"/> (RestsAtTheStopFt 3 ft past, StopsShortOfTheStopFt 8 ft short).
    /// </summary>
    private const double RestsPastTheStopFt = 3.0;

    private const double RestsShortOfTheStopFt = 8.0;

    /// <summary>
    /// AAL436 replayed from its TAXI H G L LF F 28L (t=1682) with a bar not cleared added at the far node of LF's last chord but
    /// one: the lead flies the chain before the bar, no chain the navigator builds reaches into the bar's segment, and the
    /// taxiing phase brings the aircraft to rest at the painted stop.
    /// </summary>
    [Fact]
    public void LfConnector_UnclearedBarInsideTheChain_LeadCutAtTheBar_RestsAtThePaintedStop()
    {
        SessionRecording? recording = RecordingLoader.Load(RecordingPath);
        TestVnasData.EnsureInitialized();
        var groundData = RecordingGroundData.Evergreen("a bar inside the L-F connector's chord chain on today's SFO");
        if ((recording is null) || (groundData.GetLayout("SFO") is null))
        {
            return;
        }

        var engine = new SimulationEngine(groundData, PushPlanStore.CreateShipped());
        engine.Replay(recording, 1683);
        AircraftState aircraft = Assert.IsType<AircraftState>(engine.FindAircraft("AAL436"));
        TaxiRoute route = Assert.IsType<TaxiRoute>(aircraft.Ground.AssignedTaxiRoute);
        int firstLf = route.Segments.FindIndex(s => s.TaxiwayName == "LF");
        int barSegmentIndex = route.Segments.FindLastIndex(s => s.TaxiwayName == "LF") - 1;
        Assert.True(barSegmentIndex >= firstLf + 3, $"LF runs over segments {firstLf}-{barSegmentIndex + 1}, too few for a chain before the bar");
        HoldShortPoint bar = BarAtEndOf(route, barSegmentIndex, paintedBeforeFt: 10.0);
        var painted = new LatLon(Assert.NotNull(bar.Latitude), Assert.NotNull(bar.Longitude));
        var barLine = new TrueHeading(route.Segments[barSegmentIndex].Edge.DepartureBearing);
        int leadSubTicks = 0;
        string? chainPastBar = null;
        for (int i = 0; i < 400 * SimulationEngine.PhysicsSubTickRate; i++)
        {
            engine.ReplayOneSubTick();
            if ((route.CurrentSegmentIndex >= barSegmentIndex) && (aircraft.GroundSpeed < 0.01))
            {
                break;
            }

            if (aircraft.Phases?.CurrentPhase is not TaxiingPhase taxiing)
            {
                continue;
            }

            GroundNavigator nav = taxiing.Navigator;
            int index = route.CurrentSegmentIndex;
            leadSubTicks += (nav.LastChordChainSteer is not null) && (index >= firstLf) && (index < barSegmentIndex) ? 1 : 0;
            if ((nav.ChordChain is { } chain) && (index + (chain.Count - 1 - nav.ChordChainCurrent) >= barSegmentIndex))
            {
                chainPastBar ??= $"segment {index}: {chain.Count} chords from index {nav.ChordChainCurrent}";
            }
        }

        double pastFt = GeoMath.AlongTrackDistanceNm(aircraft.Position, painted, barLine) * GeoMath.FeetPerNm;
        output.WriteLine(
            $"LF segments {firstLf}-{barSegmentIndex + 1}, bar at node {bar.NodeId}; "
                + $"{leadSubTicks / (double)SimulationEngine.PhysicsSubTickRate:F1} s "
                + $"of lead before it; at rest {pastFt:F2} ft past the painted stop (negative = short of it), gs {aircraft.GroundSpeed:F2} kt"
        );
        Assert.True(leadSubTicks > 0, "the lead never flew LF before the bar");
        Assert.True(chainPastBar is null, $"a chain reached the bar's segment: {chainPastBar}");
        // Arrival at the bar's node advances the route past the bar's segment, and no further.
        Assert.True(
            (route.CurrentSegmentIndex >= barSegmentIndex) && (route.CurrentSegmentIndex <= barSegmentIndex + 1),
            $"AAL436 is on segment {route.CurrentSegmentIndex}, not at the bar ending segment {barSegmentIndex}"
        );
        Assert.True(aircraft.GroundSpeed < 0.01, $"AAL436 never came to rest; {aircraft.GroundSpeed:F2} kt");
        Assert.True(
            (pastFt <= RestsPastTheStopFt) && (pastFt >= -RestsShortOfTheStopFt),
            $"AAL436 came to rest {pastFt:F2} ft past the painted stop; allowed {RestsShortOfTheStopFt} ft short to {RestsPastTheStopFt} ft past"
        );
    }

    /// <summary>
    /// LF's bar segment, reached through a gentle node: in the stop target's final window the published steer is the segment
    /// bearing, no lead left in it.
    /// </summary>
    [Fact]
    public void LfConnector_StopTargetThroughAGentleNode_FinalWindowSteerIsTheSegmentBearing()
    {
        TaxiRoute route = LfConnectorRoute();
        HoldShortPoint bar = BarAtEndOf(route, route.Segments.Count - 2, paintedBeforeFt: 10.0);
        ChainRun run = Fly(route, bar);

        output.WriteLine($"{run.WindowTicks} final-window ticks, worst {run.WorstWindowDeg:E2} deg off the segment bearing");
        Assert.True(run.WindowTicks > 0, "no tick in the stop target's final window");
        Assert.True(run.WorstWindowDeg <= 1e-9, $"the final-window steer was {run.WorstWindowDeg:E2} deg off the segment bearing");
    }

    /// <summary>
    /// C#6: LF with a bar whose painted stop lies 5 ft short of the node before the bar's segment, so the plan zeroes that node's
    /// required speed while the chain stands (the node itself is cleared and leads): no lead is flown inside the final window.
    /// </summary>
    [Fact]
    public void LfConnector_PlanZeroesTheCurrentNode_NoLeadInTheFinalWindow()
    {
        TaxiRoute route = LfConnectorRoute();
        int barIndex = route.Segments.Count - 2;
        DirectionalEdge barEdge = route.Segments[barIndex].Edge;
        double setBackFt = (GeoMath.DistanceNm(barEdge.FromNode.Position, barEdge.ToNode.Position) * GeoMath.FeetPerNm) + 5.0;
        LatLon stop = GeoMath.ProjectPointRaw(barEdge.ToNode.Position, barEdge.DepartureBearing + 180.0, setBackFt / GeoMath.FeetPerNm);
        var bar = new HoldShortPoint
        {
            NodeId = barEdge.ToNodeId,
            Reason = HoldShortReason.ExplicitHoldShort,
            Latitude = stop.Lat,
            Longitude = stop.Lon,
        };
        route.HoldShortPoints.Add(bar);
        ChainRun run = Fly(route, bar);

        output.WriteLine(
            $"{run.ZeroNodeWindowTicks} final-window ticks on a chain with the node zeroed, worst lead {run.WorstZeroNodeLeadDeg:E2} deg"
        );
        Assert.True(run.ZeroNodeWindowTicks > 0, "the plan never zeroed the current node's speed inside the final window on a chain");
        Assert.True(run.WorstZeroNodeLeadDeg <= 1e-9, $"a lead of {run.WorstZeroNodeLeadDeg:E2} deg flew the final window");
    }

    /// <summary>
    /// LF cleared end to end: on every tick the lead flies, it is the arc-length lead, the bearing from the chain's point at the
    /// foot to its point at the foot plus the aim distance less the chain's tangent at the foot, within
    /// <see cref="ArcLeadToleranceDeg"/>.
    /// </summary>
    [Fact]
    public void LfConnector_Cleared_LeadIsTheArcLengthBearingLessTheFootTangent()
    {
        TaxiRoute route = LfConnectorRoute();
        ChainRun run = Fly(route, bar: null);

        output.WriteLine($"{run.LeadTicks} lead ticks, largest lead {run.MaxLeadDeg:F2} deg, {run.OffArcLead.Count} off the arc-length lead");
        Assert.True(run.LeadTicks > 0, "the lead never flew LF");
        Assert.True(run.OffArcLead.Count == 0, string.Join("\n", run.OffArcLead.Take(10)));
    }

    /// <summary>
    /// YAAT-3423: a B738 at 25 kt along SFO's T exit chain, 1565 then 230 to 242 (nodes turning -1.2 to -4.0
    /// deg over 38-148 ft chords, a +2.36 deg reversal at 241): the lead on the chain holds it within 5 ft of the route's chords
    /// (about 3.4 ft with YAAT-3468's arc-length lead and timed pre-turn blend, owner ruling).
    /// </summary>
    [Fact]
    public void TurnOffOntoT_ExitChain_StaysWithinFiveFeet()
    {
        TaxiRoute route = EvergreenRoute("SFO's T exit chain", [1565, 230, 231, 232, 233, 234, 235, 236, 237, 238, 239, 240, 241, 242]);
        double maxOffFt = 0.0;
        bool completed = FlyCleared(route, 25.0, (_, aircraft, _) => maxOffFt = Math.Max(maxOffFt, OffRouteFt(route, aircraft.Position)));

        output.WriteLine($"T exit chain at 25 kt: max {maxOffFt:F2} ft off the route's chords");
        Assert.True(completed, "the route never completed");
        Assert.True(maxOffFt <= MaxCentrelineOffsetFt, $"{maxOffFt:F2} ft off the T exit chain, over {MaxCentrelineOffsetFt} ft");
    }

    /// <summary>
    /// Past 243 (-4.07 deg) the T exit tightens, 244 at -15.31 deg and 245 at -37.17 deg; no chain lead is flown
    /// while the aircraft is on the segment into 244 or into 245.
    /// </summary>
    [Fact]
    public void TurnOffOntoT_TighteningTail_NoLeadAt244Or245()
    {
        TaxiRoute route = EvergreenRoute("SFO's T exit tightening tail", [241, 242, 243, 854, 244, 245, 1576]);
        double maxLeadDeg = 0.0;
        bool completed = FlyCleared(
            route,
            25.0,
            (nav, _, toNodeId) =>
                maxLeadDeg = (toNodeId is 244 or 245) ? Math.Max(maxLeadDeg, Math.Abs(nav.LastChordChainSteer?.LeadDeg ?? 0.0)) : maxLeadDeg
        );

        output.WriteLine($"T tail: largest lead into 244 or 245 {maxLeadDeg:F4} deg");
        Assert.True(completed, "the route never completed");
        Assert.True(maxLeadDeg < 1e-9, $"a chord-chain lead of {maxLeadDeg:F4} deg flew into 244 or 245");
    }

    /// <summary>
    /// B1's node 196 turns 15.24 deg between neighbours turning 2.83 (197, past the collinear split 1180) and 1.20 deg
    /// (195): no node of EJA837's path through them leads, so no lead is flown while the to-node is 197, 196 or 195.
    /// </summary>
    [Fact]
    public void B1Node196_NoChainLead()
    {
        TaxiRoute route = EvergreenRoute("B1 node 196 and its neighbours", [1373, 197, 1180, 196, 195, 41]);
        double maxLeadDeg = 0.0;
        bool completed = FlyCleared(
            route,
            SpeedKts,
            (nav, _, toNodeId) =>
                maxLeadDeg = (toNodeId is 197 or 196 or 195) ? Math.Max(maxLeadDeg, Math.Abs(nav.LastChordChainSteer?.LeadDeg ?? 0.0)) : maxLeadDeg
        );

        output.WriteLine($"B1 196: largest lead into 197, 196 or 195 {maxLeadDeg:F4} deg");
        Assert.True(completed, "the route never completed");
        Assert.True(maxLeadDeg < 1e-9, $"a chord-chain lead of {maxLeadDeg:F4} deg flew B1 around node 196");
    }

    /// <summary>
    /// YAAT-3468: a B738 under the ramp along B1's S-bend at 8, 12 and 16 kt, from Z (node 2113) and from B1's first curve node
    /// (205, cold on the curve), through to A: on every B1 chord it stays within 5 ft of the route's chords.
    /// </summary>
    [Theory]
    [InlineData(2113, 8.0)]
    [InlineData(2113, 12.0)]
    [InlineData(2113, 16.0)]
    [InlineData(205, 8.0)]
    [InlineData(205, 12.0)]
    [InlineData(205, 16.0)]
    public void B1SBend_StaysWithinFiveFeet(int firstNodeId, double speedKts)
    {
        int[] path = [2113, 205, 204, 203, 202, 201, 200, 1375, 199, 198, 1374, 131, 1372, 1534, 1373, 197, 1180, 196, 195, 41, 1179, 42];
        TaxiRoute route = EvergreenRoute("B1's S-bend", path[Array.IndexOf(path, firstNodeId)..]);
        double maxOffFt = 0.0;
        int b1Ticks = 0;
        bool completed = FlyCleared(
            route,
            speedKts,
            (_, aircraft, _) =>
            {
                if (route.CurrentSegment is { TaxiwayName: "B1" })
                {
                    b1Ticks++;
                    maxOffFt = Math.Max(maxOffFt, OffRouteFt(route, aircraft.Position));
                }
            }
        );

        output.WriteLine($"B1 from {firstNodeId} at {speedKts} kt: max {maxOffFt:F2} ft off the route's chords");
        Assert.True(completed, "the route never completed");
        Assert.True(b1Ticks > 0, "no tick sampled on B1");
        Assert.True(
            maxOffFt <= MaxCentrelineOffsetFt,
            $"{maxOffFt:F2} ft off B1 from {firstNodeId} at {speedKts} kt, over {MaxCentrelineOffsetFt} ft"
        );
    }

    /// <summary>
    /// YAAT-3468: B1's collinear split 1375 lies just before node 199, a real corner (-10.68 deg). Approaching 1375 on the chain, the
    /// pre-turn blend walks past the split to 199 and leans toward the turn there, unless 199 carries a bar not cleared: the aircraft
    /// stops at 199 and never turns that corner, so the walk stops at the bar and the steer is the pure-pursuit steer, unblended.
    /// The bar is the test's own, added to the route on real navdata.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void B1SplitBeforeABar_PreTurnBlendWalksPastTheSplitOnlyWhenTheBarIsCleared(bool barCleared)
    {
        TaxiRoute route = EvergreenRoute("B1's split 1375 before node 199", [205, 204, 203, 202, 201, 200, 1375, 199, 198, 1374]);
        int barSegmentIndex = route.Segments.FindIndex(s => s.ToNodeId == 199);
        // 1375-199 is 8.4 ft: the bar is painted 4 ft before 199 so its stop lies past the split and 1375 is not a stop target.
        HoldShortPoint bar = BarAtEndOf(route, barSegmentIndex, paintedBeforeFt: 4.0);
        int chainTicks = 0;
        double maxBlendDeg = 0.0;
        Fly(
            route,
            12.0,
            id => barCleared || (id != bar.NodeId),
            (nav, _, toNodeId) =>
            {
                if ((toNodeId != 1375) || (nav.LastChordChainSteer is null))
                {
                    return;
                }

                chainTicks++;
                maxBlendDeg = Math.Max(maxBlendDeg, Math.Abs(nav.LastPreTurnBlendDeg));
            }
        );

        output.WriteLine(
            $"bar at 199 {(barCleared ? "cleared" : "not cleared")}: {chainTicks} chain ticks into 1375, largest blend {maxBlendDeg:F4} deg"
        );
        Assert.True(chainTicks > 0, "no tick sampled on the chain into 1375");
        if (barCleared)
        {
            Assert.True(maxBlendDeg > 0.01, $"the pre-turn blend never leaned toward 199's turn ({maxBlendDeg:F4} deg) with the bar cleared");
        }
        else
        {
            Assert.True(maxBlendDeg == 0.0, $"the pre-turn blend leaned {maxBlendDeg:F4} deg toward 199's turn past a bar not cleared");
        }
    }

    /// <summary>The straight edges through <paramref name="ids"/> on today's SFO, in order, as a route.</summary>
    private static TaxiRoute EvergreenRoute(string why, int[] ids)
    {
        TestVnasData.EnsureInitialized();
        AirportGroundLayout layout = Assert.IsType<AirportGroundLayout>(RecordingGroundData.Evergreen(why).GetLayout("SFO"));
        List<TaxiRouteSegment> segments = [];
        for (int i = 0; i + 1 < ids.Length; i++)
        {
            GroundNode from = layout.Nodes[ids[i]];
            GroundEdge? edge = from.Edges.OfType<GroundEdge>().FirstOrDefault(e => e.OtherNode(from).Id == ids[i + 1]);
            string joins = string.Join(", ", from.Edges.Select(e => $"{e.OtherNode(from).Id} ({e.GetType().Name})"));
            Assert.True(edge is not null, $"no straight edge {ids[i]}-{ids[i + 1]}; {ids[i]} joins {joins}");
            segments.Add(new TaxiRouteSegment { Edge = edge.Directed(from, edge.OtherNode(from)), TaxiwayName = edge.TaxiwayName });
        }

        return new TaxiRoute { Segments = segments, HoldShortPoints = [] };
    }

    /// <summary>
    /// A B738 under the ramp from <paramref name="route"/>'s first node at <paramref name="speedKts"/>, cleared throughout,
    /// navigator then physics each tick, set up at each node; <paramref name="sample"/> sees each tick after the navigator's,
    /// with the to-node of the segment it ticked. Whether the route completed.
    /// </summary>
    private static bool FlyCleared(TaxiRoute route, double speedKts, Action<GroundNavigator, AircraftState, int> sample) =>
        Fly(route, speedKts, _ => true, sample);

    /// <summary>
    /// As <see cref="FlyCleared"/>, with each node's bar read through <paramref name="isHoldShortCleared"/>. Whether the route
    /// completed.
    /// </summary>
    private static bool Fly(TaxiRoute route, double speedKts, Func<int, bool> isHoldShortCleared, Action<GroundNavigator, AircraftState, int> sample)
    {
        DirectionalEdge first = route.Segments[0].Edge;
        var aircraft = new AircraftState
        {
            Callsign = "NAVLEAD",
            AircraftType = Type,
            Position = first.FromNode.Position,
            TrueHeading = new TrueHeading(first.DepartureBearing),
            TrueTrack = new TrueHeading(first.DepartureBearing),
            IndicatedAirspeed = speedKts,
            Altitude = 13,
            IsOnGround = true,
        };
        var ctx = new PhaseContext
        {
            ActiveRunways = ActiveRunways.Empty,
            Aircraft = aircraft,
            Targets = aircraft.Targets,
            Category = AircraftCategory.Jet,
            DeltaSeconds = Dt,
            Runway = null,
            FieldElevation = 0,
            GroundLayout = null,
            Logger = NullLogger.Instance,
            TurnModel = TurnModel.Ramp,
        };
        var nav = new GroundNavigator { MaxSpeedKts = speedKts };
        PhysicsTickOptions options = PhysicsTickOptions.Default with { TurnModel = TurnModel.Ramp };
        nav.SetupSegment(route, ctx, isHoldShortCleared);
        for (int i = 0; (i < 8000) && (route.CurrentSegmentIndex < route.Segments.Count); i++)
        {
            int toNodeId = route.Segments[route.CurrentSegmentIndex].ToNodeId;
            bool last = route.CurrentSegmentIndex == route.Segments.Count - 1;
            NavigatorResult result = nav.Tick(ctx, isLastSegment: last, isHoldShortCleared);
            sample(nav, aircraft, toNodeId);
            if (result == NavigatorResult.ArrivedAtNode)
            {
                route.CurrentSegmentIndex++;
                if (route.CurrentSegmentIndex < route.Segments.Count)
                {
                    nav.SetupSegment(route, ctx, isHoldShortCleared);
                }
            }

            FlightPhysics.Update(aircraft, Dt, aircraftLookup: null, weather: null, simTimeSeconds: 0, options);
        }

        return route.CurrentSegmentIndex >= route.Segments.Count;
    }

    /// <summary>The distance (ft) from <paramref name="position"/> to the nearest chord of <paramref name="route"/>.</summary>
    private static double OffRouteFt(TaxiRoute route, LatLon position)
    {
        double bestFt = double.PositiveInfinity;
        foreach (TaxiRouteSegment segment in route.Segments)
        {
            (LatLon foot, double _, bool _) = GeoMath.FootOfPerpendicular(position, segment.Edge.FromNode.Position, segment.Edge.ToNode.Position);
            bestFt = Math.Min(bestFt, GeoMath.DistanceNm(position, foot) * GeoMath.FeetPerNm);
        }

        return bestFt;
    }

    /// <summary>LF's straight chords in order, from its lowest-numbered end, as a route.</summary>
    private static TaxiRoute LfConnectorRoute()
    {
        TestVnasData.EnsureInitialized();
        AirportGroundLayout layout = Assert.IsType<AirportGroundLayout>(
            RecordingGroundData.Evergreen("the L-F connector's chord chain on today's SFO").GetLayout("SFO")
        );
        List<GroundEdge> lf = [.. layout.Edges.OfType<GroundEdge>().Where(e => e.MatchesTaxiway("LF"))];
        ILookup<int, GroundEdge> byNode = lf.SelectMany(e => e.Nodes.Select(n => (n.Id, e))).ToLookup(p => p.Id, p => p.e);
        GroundNode node = lf.SelectMany(e => e.Nodes).Where(n => byNode[n.Id].Count() == 1).OrderBy(n => n.Id).First();
        var segments = new List<TaxiRouteSegment>();
        GroundEdge? edge = byNode[node.Id].First();
        while (edge is not null)
        {
            GroundNode to = edge.OtherNode(node);
            segments.Add(new TaxiRouteSegment { Edge = edge.Directed(node, to), TaxiwayName = edge.TaxiwayName });
            GroundEdge previous = edge;
            node = to;
            edge = byNode[node.Id].FirstOrDefault(e => e != previous);
        }

        Assert.True(segments.Count >= 5, $"LF has {segments.Count} straight chords in a row");
        return new TaxiRoute { Segments = segments, HoldShortPoints = [] };
    }

    /// <summary>
    /// A bar at the far node of segment <paramref name="index"/>, painted <paramref name="paintedBeforeFt"/> before it, added to the
    /// route.
    /// </summary>
    private static HoldShortPoint BarAtEndOf(TaxiRoute route, int index, double paintedBeforeFt)
    {
        DirectionalEdge edge = route.Segments[index].Edge;
        double lengthFt = GeoMath.DistanceNm(edge.FromNode.Position, edge.ToNode.Position) * GeoMath.FeetPerNm;
        LatLon stop = GeoMath.ProjectPointRaw(edge.FromNode.Position, edge.DepartureBearing, (lengthFt - paintedBeforeFt) / GeoMath.FeetPerNm);
        var bar = new HoldShortPoint
        {
            NodeId = edge.ToNodeId,
            Reason = HoldShortReason.ExplicitHoldShort,
            Latitude = stop.Lat,
            Longitude = stop.Lon,
        };
        route.HoldShortPoints.Add(bar);
        return bar;
    }

    /// <summary>
    /// A B738 under the ramp from LF's first node at <see cref="SpeedKts"/>, navigator then physics each tick, set up at each
    /// node with the bar's segment aimed at its painted stop (as the taxiing phase aims it), to the bar or the route end.
    /// </summary>
    private static ChainRun Fly(TaxiRoute route, HoldShortPoint? bar)
    {
        DirectionalEdge first = route.Segments[0].Edge;
        var aircraft = new AircraftState
        {
            Callsign = "NAVCCP",
            AircraftType = Type,
            Position = first.FromNode.Position,
            TrueHeading = new TrueHeading(first.DepartureBearing),
            TrueTrack = new TrueHeading(first.DepartureBearing),
            IndicatedAirspeed = SpeedKts,
            Altitude = 9,
            IsOnGround = true,
        };
        var ctx = new PhaseContext
        {
            ActiveRunways = ActiveRunways.Empty,
            Aircraft = aircraft,
            Targets = aircraft.Targets,
            Category = AircraftCategory.Jet,
            DeltaSeconds = Dt,
            Runway = null,
            FieldElevation = 0,
            GroundLayout = null,
            Logger = NullLogger.Instance,
            TurnModel = TurnModel.Ramp,
        };
        bool Cleared(int id) => (bar is null) || (id != bar.NodeId);
        var nav = new GroundNavigator { MaxSpeedKts = SpeedKts };
        var run = new ChainRun();
        SetUp(nav, route, ctx, bar);
        PhysicsTickOptions options = PhysicsTickOptions.Default with { TurnModel = TurnModel.Ramp };
        for (int i = 0; (i < 8000) && (route.CurrentSegmentIndex < route.Segments.Count); i++)
        {
            int seg = route.CurrentSegmentIndex;
            NavigatorResult result = nav.Tick(ctx, isLastSegment: seg == route.Segments.Count - 1, Cleared);
            Sample(run, nav, ctx, route, bar);
            if (result == NavigatorResult.ArrivedAtNode)
            {
                if ((bar is not null) && (route.Segments[seg].ToNodeId == bar.NodeId))
                {
                    break;
                }

                route.CurrentSegmentIndex++;
                if (route.CurrentSegmentIndex < route.Segments.Count)
                {
                    SetUp(nav, route, ctx, bar);
                }
            }

            FlightPhysics.Update(aircraft, Dt, aircraftLookup: null, weather: null, simTimeSeconds: 0, options);
        }

        return run;
    }

    private static void SetUp(GroundNavigator nav, TaxiRoute route, PhaseContext ctx, HoldShortPoint? bar)
    {
        nav.SetupSegment(route, ctx, id => (bar is null) || (id != bar.NodeId));
        if ((bar is { Latitude: { } lat, Longitude: { } lon }) && (route.CurrentSegment?.ToNodeId == bar.NodeId))
        {
            nav.OverrideTargetPosition(ctx, lat, lon);
        }
    }

    /// <summary>
    /// One tick's checks: the lead within its bound, on a chain whose current node's speed the plan zeroed the lead inside the
    /// final window, and on the bar's segment the final window's steer.
    /// </summary>
    private static void Sample(ChainRun run, GroundNavigator nav, PhaseContext ctx, TaxiRoute route, HoldShortPoint? bar)
    {
        SampleZeroNodeWindow(run, nav, ctx, route);
        if ((nav.LastChordChainSteer is { } s) && (nav.ChordChain is { } chain))
        {
            run.LeadTicks++;
            run.MaxLeadDeg = Math.Max(run.MaxLeadDeg, Math.Abs(s.LeadDeg));
            double expectedDeg = ArcLengthLeadDeg(chain, s.FootFt, s.FootFt + s.AimFt);
            if (Math.Abs(GeoMath.SignedBearingDifference(expectedDeg, s.LeadDeg)) > ArcLeadToleranceDeg)
            {
                run.OffArcLead.Add($"segment {route.CurrentSegmentIndex}: lead {s.LeadDeg:F6} deg, arc-length lead {expectedDeg:F6} deg");
            }
        }

        if ((bar is not { Latitude: { } lat, Longitude: { } lon }) || (route.CurrentSegment?.ToNodeId != bar.NodeId))
        {
            return;
        }

        LatLon stop = new(lat, lon);
        LatLon from = route.Segments[route.CurrentSegmentIndex].Edge.FromNode.Position;
        double windowFt = CategoryPerformance.MainGearTurnRadiusFt(AircraftCategory.Jet, Type);
        if ((GeoMath.DistanceNm(ctx.Aircraft.Position, stop) * GeoMath.FeetPerNm) <= windowFt)
        {
            run.WindowTicks++;
            double offDeg = GeoMath.AbsBearingDifference(GeoMath.BearingTo(from, stop), Assert.NotNull(ctx.Targets.TargetTrueHeading).Degrees);
            run.WorstWindowDeg = Math.Max(run.WorstWindowDeg, offDeg);
        }
    }

    /// <summary>
    /// A tick on a chain (<see cref="GroundNavigator.ChordChain"/>) whose current node's required speed the plan set to zero, inside
    /// the final window (the main-gear turn radius short of the node): records the lead flown there.
    /// </summary>
    private static void SampleZeroNodeWindow(ChainRun run, GroundNavigator nav, PhaseContext ctx, TaxiRoute route)
    {
        if ((nav.ChordChain is null) || (nav.LastTickDiag is not { NodeRequiredSpeedKts: <= 0.0 }) || (route.CurrentSegment is not { } segment))
        {
            return;
        }

        double toNodeFt = GeoMath.DistanceNm(ctx.Aircraft.Position, segment.Edge.ToNode.Position) * GeoMath.FeetPerNm;
        if (toNodeFt <= CategoryPerformance.MainGearTurnRadiusFt(AircraftCategory.Jet, Type))
        {
            run.ZeroNodeWindowTicks++;
            run.WorstZeroNodeLeadDeg = Math.Max(run.WorstZeroNodeLeadDeg, Math.Abs(nav.LastChordChainSteer?.LeadDeg ?? 0.0));
        }
    }

    /// <summary>
    /// The arc-length lead (deg) on <paramref name="chain"/>: the bearing from its point at <paramref name="footFt"/> to its point at
    /// <paramref name="aimFt"/> (both from the chain's start, the end chords extended straight on), less the chain's tangent at
    /// the foot (<see cref="ChordChainPursuit.TangentDeg"/>); zero where the points coincide.
    /// </summary>
    private static double ArcLengthLeadDeg(IReadOnlyList<ChordChainPursuit.Chord> chain, double footFt, double aimFt)
    {
        (double fx, double fy) = ChainPointFt(chain, footFt);
        (double ax, double ay) = ChainPointFt(chain, aimFt);
        if (Math.Abs(ax - fx) + Math.Abs(ay - fy) < 1e-9)
        {
            return 0.0;
        }

        double bearingDeg = Math.Atan2(ax - fx, ay - fy) * 180.0 / Math.PI;
        return GeoMath.SignedBearingDifference(ChordChainPursuit.TangentDeg(chain, footFt), bearingDeg);
    }

    /// <summary>The flat east and north position (ft) of <paramref name="chain"/>'s point <paramref name="alongFt"/> from its start.</summary>
    private static (double X, double Y) ChainPointFt(IReadOnlyList<ChordChainPursuit.Chord> chain, double alongFt)
    {
        double x = 0.0;
        double y = 0.0;
        double leftFt = alongFt;
        for (int j = 0; j < chain.Count; j++)
        {
            bool last = j == chain.Count - 1;
            double stepFt = last ? leftFt : Math.Min(leftFt, chain[j].LengthFt);
            if ((j == 0) && (leftFt < 0.0))
            {
                stepFt = leftFt;
            }

            double rad = chain[j].BearingDeg * Math.PI / 180.0;
            x += stepFt * Math.Sin(rad);
            y += stepFt * Math.Cos(rad);
            leftFt -= stepFt;
            if (leftFt <= 0.0)
            {
                break;
            }
        }

        return (x, y);
    }

    private sealed class ChainRun
    {
        public int LeadTicks { get; set; }
        public double MaxLeadDeg { get; set; }
        public List<string> OffArcLead { get; } = [];
        public int WindowTicks { get; set; }
        public double WorstWindowDeg { get; set; }
        public int ZeroNodeWindowTicks { get; set; }
        public double WorstZeroNodeLeadDeg { get; set; }
    }

    private static LatLon OnArc(LatLon centre, double radiusFt, double bearingDeg) =>
        GeoMath.ProjectPoint(centre, new TrueHeading(bearingDeg), radiusFt / GeoMath.FeetPerNm);
}
