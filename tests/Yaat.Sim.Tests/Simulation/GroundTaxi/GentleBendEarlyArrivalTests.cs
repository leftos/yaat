using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Data.Airport.Precompute;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Ground;
using Yaat.Sim.Simulation;

namespace Yaat.Sim.Tests.Simulation.GroundTaxi;

/// <summary>
/// YAAT-485: a taxiing aircraft declares arrival at a pass-through node up to the loose straight-arrival threshold (~91 ft)
/// short of it. At a gentle, unrounded bend that early arrival leaves it d·sin(δ) off the next segment's line, which is not a
/// pivot or a start from rest: it keeps its taxi speed through the bend and steers back onto the line at speed, as a crew does
/// (AC 150/5300-13B ch.1 def. 91-92), rather than being held to <see cref="GroundNavigator.ReacquireSpeedKts"/>.
/// </summary>
public class GentleBendEarlyArrivalTests(ITestOutputHelper output)
{
    /// <summary>The bend's turn range (deg): a real gentle bend, well clear of collinear and of the slow-turn corner class.</summary>
    private const double MinBendDeg = 10.0;

    /// <summary>The steepest bend (deg) the selection takes: the top of the lone-bend band, where the slow-turn corner class starts.</summary>
    private const double MaxBendDeg = 45.0;

    /// <summary>The steepest bend (deg) the taxi-speed case takes: well under the bends whose arc cap slows the aircraft.</summary>
    private const double KeptSpeedMaxBendDeg = 30.0;

    /// <summary>The farthest the aircraft may pass inside the layout vertex within the arc span (ft).</summary>
    private const double MaxArcOffsetFt = 8.0;

    /// <summary>The farthest the aircraft may stray off the centreline on the legs outside the tangent points (ft).</summary>
    private const double MaxLegOffsetFt = 5.0;

    /// <summary>How far past the exit tangent point (ft) the out-leg is watched.</summary>
    private const double WatchPastExitFt = 100.0;

    /// <summary>The bend's in-edge is at least this long (ft): 1.5 × the loose arrival threshold, so the aircraft arrives early.</summary>
    private const double MinInEdgeFt = 1.5 * GroundNavigator.NodeArrivalThresholdNm * GeoMath.FeetPerNm;

    /// <summary>The bend's out-edge is at least this long (ft).</summary>
    private const double MinOutEdgeFt = 100.0;

    /// <summary>The straight run-in to the bend is at least this long (ft), so the aircraft is at taxi speed by the bend.</summary>
    private const double MinRunInFt = 250.0;

    /// <summary>The run-in's edges are this collinear (deg) or better.</summary>
    private const double MaxCollinearDeg = 2.0;

    /// <summary>How far (ft) past the start node the aircraft starts, clear of that node.</summary>
    private const double StartStandoffFt = 30.0;

    /// <summary>How far past the bend (ft) the speed is watched: the early arrival's offset is steered out by then.</summary>
    private const double WatchPastNodeFt = 100.0;

    /// <summary>The window (ft) before the bend the speed is watched from: the loose arrival threshold and a margin.</summary>
    private const double WatchBeforeNodeFt = 150.0;

    private const int MaxTickSeconds = 120;

    [Theory]
    [InlineData("C172")]
    [InlineData("B738")]
    public void GentleBend_EarlyArrival_KeepsTaxiSpeed(string type)
    {
        TestVnasData.EnsureInitialized();
        SimLogBuilder.CreateForTest(output).InitializeSimLog();
        var groundData = new TestAirportGroundData();
        if (groundData.GetLayout("SFO") is not { } layout)
        {
            return;
        }

        (GroundNode start, GroundNode bend, GroundNode next, string taxiway) = FirstGentleBend(layout, MinBendDeg, KeptSpeedMaxBendDeg);
        var inHeading = new TrueHeading(GeoMath.BearingTo(start.Position, bend.Position));
        double outBearing = GeoMath.BearingTo(bend.Position, next.Position);
        output.WriteLine(
            $"{taxiway} {start.Id} -> {bend.Id} -> {next.Id}: bend {GeoMath.AbsBearingDifference(inHeading.Degrees, outBearing):F1} deg"
        );

        var engine = new SimulationEngine(groundData, PushPlanStore.CreateShipped())
        {
            Scenario = new SimScenarioState
            {
                ScenarioId = "test-sfo-gentle-bend",
                ScenarioName = "SFO Gentle Bend",
                RngSeed = 42,
                OriginalScenarioJson = "{}",
                PrimaryAirportId = "SFO",
                AutoCrossRunwayMode = AutoCrossRunwayMode.Off,
            },
        };
        LatLon spawn = GeoMath.ProjectPoint(start.Position, inHeading, StartStandoffFt / GeoMath.FeetPerNm);
        AircraftState aircraft = SpawnAt(layout, spawn, inHeading, type, taxiway);
        engine.World.AddAircraft(aircraft);
        GroundNode end = TaxiStartsOnOccupiedTaxiwayTests.NodesAhead(bend, outBearing, taxiway).Last();
        string command = $"TAXI {taxiway} #{end.Id}";
        output.WriteLine(command);
        CommandResult taxi = engine.SendCommand(aircraft.Callsign, command);
        Assert.True(taxi.Success, $"'{command}' was refused: {taxi.Message}");
        TaxiRoute route = Assert.IsType<TaxiRoute>(aircraft.Ground.AssignedTaxiRoute);
        Assert.Contains(route.Segments, s => (s.FromNodeId == bend.Id) && (s.ToNodeId == next.Id));

        double minSpeedKts = double.MaxValue;
        double alongFt = double.NegativeInfinity;
        for (int second = 1; (second <= MaxTickSeconds) && (alongFt < WatchPastNodeFt); second++)
        {
            engine.TickOneSecond();
            double distFt = GeoMath.DistanceNm(aircraft.Position, bend.Position) * GeoMath.FeetPerNm;
            alongFt = GeoMath.AlongTrackDistanceNm(aircraft.Position, bend.Position, new TrueHeading(outBearing)) * GeoMath.FeetPerNm;
            if ((alongFt >= 0.0) || (distFt <= WatchBeforeNodeFt))
            {
                minSpeedKts = Math.Min(minSpeedKts, aircraft.GroundSpeed);
            }

            output.WriteLine($"t={second}s dist={distFt:F0} ft along={alongFt:F0} ft GS={aircraft.GroundSpeed:F2} kt");
        }

        Assert.True(alongFt >= WatchPastNodeFt, $"the {type} got only {alongFt:F0} ft past node {bend.Id} in {MaxTickSeconds}s");
        double floorKts = GroundNavigator.ReacquireSpeedKts + 5.0;
        Assert.True(
            minSpeedKts > floorKts,
            $"the {type} slowed to {minSpeedKts:F2} kt through the gentle bend at node {bend.Id}, not above {floorKts:F1} kt"
        );
    }

    /// <summary>
    /// YAAT-3463: a lone gentle bend (one node turning 15-45 deg, never a chord-chain lead node) is a digitised arc. A B738
    /// taxiing at planned speed flies the tangent arc of radius R = 8 / (sec(δ/2) − 1), shortened so its tangent length is at
    /// most half the shorter leg: within 8 ft of the layout centreline between the tangent points (the apex passes 8 ft inside
    /// the vertex), within 5 ft on the legs outside them, and at the apex at min(planned, the 0.13 g cap on R, the speed whose
    /// yaw rate v/R leaves the jet's ground-steer ceiling its 25 % headroom).
    /// </summary>
    [Theory]
    [InlineData("HNL", 15.0, 20.0, 237)]
    [InlineData("OKC", 25.0, 30.0, 29)]
    [InlineData("ACT", 40.0, 45.0, 8)]
    public void LoneBend_FliesTheTangentArcAtTheCurveSpeed(string airport, double minDeg, double maxDeg, int bendNodeId)
    {
        TestVnasData.EnsureInitialized();
        SimLogBuilder.CreateForTest(output).InitializeSimLog();
        var groundData = new TestAirportGroundData();
        AirportGroundLayout layout = Assert.IsType<AirportGroundLayout>(groundData.GetLayout(airport));
        (GroundNode start, GroundNode bend, GroundNode next, string taxiway) = FirstGentleBend(layout, minDeg, maxDeg);
        var geometry = BendGeometry.Of(start, bend, next);
        output.WriteLine(geometry.Describe(airport, taxiway));
        Assert.Equal(bendNodeId, bend.Id);

        (SimulationEngine engine, AircraftState aircraft) = StartTaxi(groundData, layout, (start, bend, next, taxiway), airport);
        TaxiRoute route = Assert.IsType<TaxiRoute>(aircraft.Ground.AssignedTaxiRoute);
        int bendSegIdx = Enumerable.Range(0, route.Segments.Count - 1).FirstOrDefault(i => route.Segments[i].ToNodeId == bend.Id, -1);
        foreach (TaxiRouteSegment s in route.Segments)
        {
            output.WriteLine(
                $"route {s.FromNodeId} -> {s.ToNodeId} {s.Edge.Edge.GetType().Name} {s.Edge.DistanceNm * GeoMath.FeetPerNm:F0} ft "
                    + $"dep {s.Edge.DepartureBearing:F1} arr {s.Edge.ArrivalBearing:F1}"
            );
        }

        Assert.True(bendSegIdx >= 0, $"the route does not pass node {bend.Id}");
        Assert.False(ChordChainPursuit.LeadNodes(route)[bendSegIdx], $"node {bend.Id} is a chord-chain lead node, not a lone bend");

        BendTrack track = FlyThroughBend(engine, aircraft, [geometry]);
        double planned = CategoryPerformance.TaxiSpeed(AircraftCategory.Jet);
        output.WriteLine(
            $"max arc offset {track.MaxArcOffsetFt:F1} ft, max leg offset {track.MaxLegOffsetFt:F1} ft, apex GS {track.ApexSpeedKts:F1} kt "
                + $"(cap {geometry.CapKts:F1} kt, planned {planned:F0} kt)"
        );
        Assert.True(track.ArcSamples > 0, $"no sample fell between the tangent points of node {bend.Id}");
        Assert.True(track.MaxArcOffsetFt <= MaxArcOffsetFt, $"cut {track.MaxArcOffsetFt:F1} ft off the centreline within the arc span");
        Assert.True(track.MaxLegOffsetFt <= MaxLegOffsetFt, $"strayed {track.MaxLegOffsetFt:F1} ft off the centreline on the legs");
        Assert.True(
            track.ApexDistFt <= MaxArcOffsetFt,
            $"{airport} node {bend.Id}: the closest pass was {track.ApexDistFt:F1} ft from the vertex, over {MaxArcOffsetFt:F0} ft"
        );
        Assert.True(track.ApexSpeedKts <= geometry.CapKts + 0.5, $"apex GS {track.ApexSpeedKts:F1} kt over the cap {geometry.CapKts:F1} kt");
        double floorKts = Math.Min(planned, geometry.CapKts) - 2.0;
        Assert.True(track.ApexSpeedKts >= floorKts, $"apex GS {track.ApexSpeedKts:F1} kt under {floorKts:F1} kt");
    }

    /// <summary>
    /// YAAT-3463 owner ruling: every 15-45 deg node between two straight legs gets its own tangent arc, a same-way neighbour
    /// included, each tangent capped at half the shorter adjacent leg so adjacent arcs join at mid-leg. Two SFO runs turn the
    /// same way at both nodes: A 93 -> 94 (20 deg) -> 95 (16 deg) -> 96, whose 35 ft middle leg makes the arcs meet at mid-leg,
    /// and T 855 -> 245 (37 deg) -> 244 (15 deg) -> 854, joined by one 101 ft straight. On each a B738 flies both arcs,
    /// passing within 8 ft of each vertex, within 5 ft of the centreline outside the tangent points, and leaves neither node's
    /// in-segment early (more than the apex budget short of the vertex).
    /// </summary>
    [Theory]
    [InlineData("A", 93, 94, 95, 96)]
    [InlineData("T", 855, 245, 244, 854)]
    public void TwoSameWayLoneBends_EachFliesItsOwnTangentArc(string taxiway, int startId, int firstId, int secondId, int nextId)
    {
        TestVnasData.EnsureInitialized();
        SimLogBuilder.CreateForTest(output).InitializeSimLog();
        var groundData = new TestAirportGroundData();
        AirportGroundLayout layout = Assert.IsType<AirportGroundLayout>(groundData.GetLayout("SFO"));
        (GroundNode start, GroundNode first, GroundNode second, GroundNode next) = (
            layout.Nodes[startId],
            layout.Nodes[firstId],
            layout.Nodes[secondId],
            layout.Nodes[nextId]
        );
        BendGeometry[] bends = [BendGeometry.Of(start, first, second), BendGeometry.Of(first, second, next)];
        foreach (BendGeometry bend in bends)
        {
            output.WriteLine(bend.Describe("SFO", taxiway));
        }

        Assert.All(bends, b => Assert.True(LoneBendArc.IsLoneBendTurn(b.TurnDeg), $"node {b.Bend.Id} turns {b.TurnDeg:F1} deg"));
        (SimulationEngine engine, AircraftState aircraft) = StartTaxi(groundData, layout, (start, first, second, taxiway), "SFO");
        TaxiRoute route = Assert.IsType<TaxiRoute>(aircraft.Ground.AssignedTaxiRoute);
        if (route.GetHoldShortAt(next.Id) is { Reason: HoldShortReason.RunwayCrossing } bar)
        {
            Send(engine, aircraft, $"CROSS {bar.TargetName}");
        }
        Assert.Contains(route.Segments, s => (s.FromNodeId == first.Id) && (s.ToNodeId == second.Id));
        Assert.Contains(route.Segments, s => (s.FromNodeId == second.Id) && (s.ToNodeId == next.Id));

        BendTrack track = FlyThroughBend(engine, aircraft, bends);
        output.WriteLine(
            $"max arc offset {track.MaxArcOffsetFt:F1} ft, max leg offset {track.MaxLegOffsetFt:F1} ft, closest pass {track.ApexDistFt:F1} ft, "
                + $"early arrival {track.EarlyArrivalFt:F1} ft"
        );
        Assert.True(track.ArcSamples > 0, $"no sample fell between the tangent points of nodes {firstId} and {secondId}");
        Assert.True(
            track.MaxArcOffsetFt <= MaxArcOffsetFt,
            $"SFO {firstId}/{secondId}: cut {track.MaxArcOffsetFt:F1} ft off the centreline within the arcs"
        );
        Assert.True(
            track.ApexDistFt <= MaxArcOffsetFt,
            $"SFO {firstId}/{secondId}: a closest pass was {track.ApexDistFt:F1} ft from its vertex, over {MaxArcOffsetFt:F0} ft"
        );
        Assert.True(
            track.MaxLegOffsetFt <= MaxLegOffsetFt,
            $"SFO {firstId}/{secondId}: strayed {track.MaxLegOffsetFt:F1} ft off the centreline on the legs"
        );
        Assert.True(
            track.EarlyArrivalFt <= MaxArcOffsetFt,
            $"SFO {firstId}/{secondId}: a node's in-segment was left {track.EarlyArrivalFt:F1} ft short of its vertex"
        );
    }

    /// <summary>
    /// A bend's legs and its arc as the ruling sizes it: the turn (deg), the in- and out-leg lengths (ft), the radius (ft)
    /// 8 / (sec(δ/2) − 1) shortened so the tangent length is at most half the shorter leg, the tangent length (ft), and the
    /// 0.13 g cap (kts) on that radius.
    /// </summary>
    private readonly record struct BendGeometry(
        GroundNode Before,
        GroundNode Bend,
        GroundNode Next,
        double TurnDeg,
        (double InFt, double OutFt) Legs,
        (double RadiusFt, double TangentFt, double CapKts, bool LegLimited) Arc
    )
    {
        public double CapKts => Arc.CapKts;

        public static BendGeometry Of(GroundNode start, GroundNode bend, GroundNode next)
        {
            GroundNode before = StraightEdges(bend)
                .Select(e => e.OtherNode(bend))
                .Where(n => n.Id != next.Id)
                .OrderBy(n =>
                    GeoMath.AbsBearingDifference(GeoMath.BearingTo(n.Position, bend.Position), GeoMath.BearingTo(start.Position, bend.Position))
                )
                .First();
            double inFt = GeoMath.DistanceNm(before.Position, bend.Position) * GeoMath.FeetPerNm;
            double outFt = GeoMath.DistanceNm(bend.Position, next.Position) * GeoMath.FeetPerNm;
            double turnDeg = GeoMath.AbsBearingDifference(
                GeoMath.BearingTo(before.Position, bend.Position),
                GeoMath.BearingTo(bend.Position, next.Position)
            );
            double halfRad = turnDeg * 0.5 * Math.PI / 180.0;
            double apexRadiusFt = 8.0 / ((1.0 / Math.Cos(halfRad)) - 1.0);
            double legRadiusFt = 0.5 * Math.Min(inFt, outFt) / Math.Tan(halfRad);
            double radiusFt = Math.Min(apexRadiusFt, legRadiusFt);
            double lateralCapKts = Math.Sqrt(0.13 * 9.80665 * radiusFt * 0.3048) / 0.514444;
            double yawRadPerSec =
                CategoryPerformance.GroundTurnRate(AircraftCategory.Jet) / CategoryPerformance.GroundSteerLateralAccelHeadroom * Math.PI / 180.0;
            double capKts = Math.Min(lateralCapKts, yawRadPerSec * radiusFt * 3600.0 / GeoMath.FeetPerNm);
            return new BendGeometry(
                before,
                bend,
                next,
                turnDeg,
                (inFt, outFt),
                (radiusFt, radiusFt * Math.Tan(halfRad), capKts, legRadiusFt < apexRadiusFt)
            );
        }

        public string Describe(string airport, string taxiway) =>
            $"{airport} {taxiway} {Before.Id} -> {Bend.Id} -> {Next.Id}: bend {TurnDeg:F1} deg, legs {Legs.InFt:F0}/{Legs.OutFt:F0} ft, "
            + $"R {Arc.RadiusFt:F0} ft{(Arc.LegLimited ? " (leg-limited)" : "")}, T {Arc.TangentFt:F0} ft, cap {Arc.CapKts:F1} kt";

        /// <summary>The distance (ft) from <paramref name="p"/> to the layout centreline: the nearer of the two clamped legs.</summary>
        public double CentrelineOffsetFt(LatLon p)
        {
            (LatLon inFoot, _, _) = GeoMath.FootOfPerpendicular(p, Before.Position, Bend.Position);
            (LatLon outFoot, _, _) = GeoMath.FootOfPerpendicular(p, Bend.Position, Next.Position);
            return Math.Min(GeoMath.DistanceNm(p, inFoot), GeoMath.DistanceNm(p, outFoot)) * GeoMath.FeetPerNm;
        }

        /// <summary>Whether <paramref name="p"/> lies between the arc's tangent points.</summary>
        public bool InArcSpan(LatLon p) => (AlongInFt(p) >= -Arc.TangentFt) && (AlongOutFt(p) <= Arc.TangentFt);

        public double AlongInFt(LatLon p) =>
            GeoMath.AlongTrackDistanceNm(p, Bend.Position, new TrueHeading(GeoMath.BearingTo(Before.Position, Bend.Position))) * GeoMath.FeetPerNm;

        public double AlongOutFt(LatLon p) =>
            GeoMath.AlongTrackDistanceNm(p, Bend.Position, new TrueHeading(GeoMath.BearingTo(Bend.Position, Next.Position))) * GeoMath.FeetPerNm;
    }

    /// <summary>
    /// What the aircraft did through one or more bends: the largest offsets within the arc spans and on the legs, the apex (its
    /// fastest speed at, and its farthest distance from, a vertex at the closest pass), and the farthest short of a vertex
    /// (ft) the route left that node's in-segment.
    /// </summary>
    private readonly record struct BendTrack(
        double MaxArcOffsetFt,
        double MaxLegOffsetFt,
        (double SpeedKts, double DistFt) Apex,
        int ArcSamples,
        double EarlyArrivalFt
    )
    {
        public double ApexSpeedKts => Apex.SpeedKts;

        public double ApexDistFt => Apex.DistFt;
    }

    /// <summary>
    /// Flies the aircraft through the bend a physics sub-tick at a time (<see cref="SimulationEngine.PhysicsSubTickRate"/> a
    /// second, the spine <see cref="SimulationEngine.RunSecond"/> runs), sampling after each, so the largest offset on a short
    /// arc is not missed between whole seconds.
    /// </summary>
    private BendTrack FlyThroughBend(SimulationEngine engine, AircraftState aircraft, BendGeometry[] bends)
    {
        BendGeometry last = bends[^1];
        double watchToFt = Math.Min(last.Legs.OutFt, last.Arc.TangentFt + WatchPastExitFt);
        var track = new BendSampler(bends);
        for (int second = 1; (second <= MaxTickSeconds) && (track.AlongOutFt < watchToFt); second++)
        {
            engine.BeginSecond();
            engine.OpenSecond(engine.BareHost);
            engine.RunPrePhysics(engine.BareHost);
            for (int sub = 0; sub < SimulationEngine.PhysicsSubTickRate; sub++)
            {
                engine.RunPhysicsSubTick(1.0 / SimulationEngine.PhysicsSubTickRate, sub);
                track.Sample(aircraft);
            }

            engine.RunPostPhysics(engine.BareHost);
            engine.RunEndOfSecond(engine.BareHost);
            output.WriteLine($"t={second}s {track.Last}");
        }

        Assert.True(track.AlongOutFt >= watchToFt, $"the aircraft got only {track.AlongOutFt:F0} ft past node {last.Bend.Id} in {MaxTickSeconds}s");
        return track.Result;
    }

    /// <summary>The running maxima of a flight through one or more bends (<see cref="BendTrack"/>), one sample at a time.</summary>
    private sealed class BendSampler(BendGeometry[] bends)
    {
        private readonly double[] _apexDistFt = [.. bends.Select(_ => double.MaxValue)];
        private readonly double[] _apexSpeedKts = new double[bends.Length];
        private readonly bool[] _arrived = new bool[bends.Length];
        private double _arcMax;
        private double _legMax;
        private double _earlyArrivalFt;
        private int _arcSamples;

        public double AlongOutFt { get; private set; } = double.NegativeInfinity;

        public string Last { get; private set; } = "";

        public BendTrack Result => new(_arcMax, _legMax, (_apexSpeedKts.Max(), _apexDistFt.Max()), _arcSamples, _earlyArrivalFt);

        public void Sample(AircraftState aircraft)
        {
            LatLon p = aircraft.Position;
            BendGeometry first = bends[0];
            double alongInFt = first.AlongInFt(p);
            AlongOutFt = bends[^1].AlongOutFt(p);
            double offsetFt = bends.Min(b => b.CentrelineOffsetFt(p));
            bool inArc = bends.Any(b => b.InArcSpan(p));
            bool onLegs = !inArc && (alongInFt >= -first.Legs.InFt) && (AlongOutFt <= bends[^1].Legs.OutFt);
            TrackOffsets(offsetFt, inArc, onLegs);
            for (int i = 0; i < bends.Length; i++)
            {
                SampleBend(i, aircraft);
            }

            double distFt = bends.Min(b => GeoMath.DistanceNm(p, b.Bend.Position)) * GeoMath.FeetPerNm;
            string where = inArc ? " arc" : (onLegs ? " leg" : "");
            Last =
                $"alongIn={alongInFt:F0} alongOut={AlongOutFt:F0} vertex={distFt:F1} hdg={aircraft.TrueHeading.Degrees:F1} "
                + $"off={offsetFt:F1} ft{where} GS={aircraft.GroundSpeed:F2} kt";
        }

        /// <summary>The running offset maxima within the arc spans and on the legs, and the count of samples within the arcs.</summary>
        private void TrackOffsets(double offsetFt, bool inArc, bool onLegs)
        {
            _arcMax = inArc ? Math.Max(_arcMax, offsetFt) : _arcMax;
            _arcSamples += inArc ? 1 : 0;
            _legMax = onLegs ? Math.Max(_legMax, offsetFt) : _legMax;
        }

        /// <summary>
        /// Tracks bend <paramref name="i"/>'s closest pass and, on the first sample after the route leaves the bend's in-segment,
        /// how far short of the vertex along the in-leg the aircraft was.
        /// </summary>
        private void SampleBend(int i, AircraftState aircraft)
        {
            BendGeometry bend = bends[i];
            double distFt = GeoMath.DistanceNm(aircraft.Position, bend.Bend.Position) * GeoMath.FeetPerNm;
            (_apexSpeedKts[i], _apexDistFt[i]) = (distFt < _apexDistFt[i]) ? (aircraft.GroundSpeed, distFt) : (_apexSpeedKts[i], _apexDistFt[i]);
            if (!_arrived[i] && (aircraft.Ground.AssignedTaxiRoute is { } route) && PassedSegmentTo(route, bend.Bend.Id))
            {
                _arrived[i] = true;
                _earlyArrivalFt = Math.Max(_earlyArrivalFt, -bend.AlongInFt(aircraft.Position));
            }
        }

        private static bool PassedSegmentTo(TaxiRoute route, int nodeId)
        {
            for (int i = 0; (i < route.CurrentSegmentIndex) && (i < route.Segments.Count); i++)
            {
                if (route.Segments[i].ToNodeId == nodeId)
                {
                    return true;
                }
            }

            return false;
        }
    }

    private static (SimulationEngine Engine, AircraftState Aircraft) StartTaxi(
        TestAirportGroundData groundData,
        AirportGroundLayout layout,
        (GroundNode Start, GroundNode Bend, GroundNode Next, string Taxiway) at,
        string airport
    )
    {
        (SimulationEngine engine, AircraftState aircraft) = Spawn(groundData, layout, at, airport);
        double outBearing = GeoMath.BearingTo(at.Bend.Position, at.Next.Position);
        GroundNode end = TaxiStartsOnOccupiedTaxiwayTests.NodesAhead(at.Bend, outBearing, at.Taxiway).Last();
        Send(engine, aircraft, $"TAXI {at.Taxiway} #{end.Id}");
        return (engine, aircraft);
    }

    /// <summary>A B738 at rest <see cref="StartStandoffFt"/> past the run-in's first node, heading for the bend.</summary>
    private static (SimulationEngine Engine, AircraftState Aircraft) Spawn(
        TestAirportGroundData groundData,
        AirportGroundLayout layout,
        (GroundNode Start, GroundNode Bend, GroundNode Next, string Taxiway) at,
        string airport
    )
    {
        var inHeading = new TrueHeading(GeoMath.BearingTo(at.Start.Position, at.Bend.Position));
        var engine = new SimulationEngine(groundData, PushPlanStore.CreateShipped())
        {
            Scenario = new SimScenarioState
            {
                ScenarioId = $"test-{airport}-lone-bend",
                ScenarioName = $"{airport} Lone Bend",
                RngSeed = 42,
                OriginalScenarioJson = "{}",
                PrimaryAirportId = airport,
                AutoCrossRunwayMode = AutoCrossRunwayMode.Off,
                TurnModel = TurnModel.Ramp,
            },
        };
        LatLon spawn = GeoMath.ProjectPoint(at.Start.Position, inHeading, StartStandoffFt / GeoMath.FeetPerNm);
        AircraftState aircraft = SpawnAt(layout, spawn, inHeading, "B738", at.Taxiway);
        engine.World.AddAircraft(aircraft);
        return (engine, aircraft);
    }

    private static void Send(SimulationEngine engine, AircraftState aircraft, string command)
    {
        CommandResult taxi = engine.SendCommand(aircraft.Callsign, command);
        Assert.True(taxi.Success, $"'{command}' was refused: {taxi.Message}");
    }

    /// <summary>
    /// The gentle bend with the longest straight run-in: a node joining two straight edges of one taxiway (neither a ramp
    /// nor a runway centreline) at a bend of <paramref name="minDeg"/>-<paramref name="maxDeg"/> (within
    /// <see cref="MinBendDeg"/>-<see cref="MaxBendDeg"/>), its in-edge long enough for the
    /// loose arrival threshold (<see cref="MinInEdgeFt"/>), reached along collinear edges of the same taxiway at least
    /// <see cref="MinRunInFt"/> long. Returns the run-in's first node, the bend and the node after it.
    /// </summary>
    private static (GroundNode Start, GroundNode Bend, GroundNode Next, string Taxiway) FirstGentleBend(
        AirportGroundLayout layout,
        double minDeg,
        double maxDeg
    )
    {
        Assert.InRange(minDeg, MinBendDeg, MaxBendDeg);
        Assert.InRange(maxDeg, minDeg, MaxBendDeg);
        (GroundNode? Start, GroundNode? Bend, GroundNode? Next, string? Taxiway, double RunInFt) best = default;
        foreach (GroundNode node in layout.Nodes.Values.OrderBy(n => n.Id))
        {
            List<GroundEdge> edges = [.. StraightEdges(node)];
            foreach (
                (GroundEdge into, GroundEdge outOf) in edges.SelectMany(i =>
                    edges.Where(o => (o != i) && (o.TaxiwayName == i.TaxiwayName)).Select(o => (i, o))
                )
            )
            {
                GroundNode before = into.OtherNode(node);
                GroundNode next = outOf.OtherNode(node);
                if (!IsGentleBend(before, node, next, (minDeg, maxDeg)))
                {
                    continue;
                }

                (GroundNode start, double runInFt) = RunIn(before, node, into.TaxiwayName);
                if (runInFt > best.RunInFt)
                {
                    best = (start, node, next, into.TaxiwayName, runInFt);
                }
            }
        }

        Assert.True(best.RunInFt >= MinRunInFt, $"the longest run-in to a {minDeg:F0}-{maxDeg:F0} deg bend is only {best.RunInFt:F0} ft");
        return (best.Start!, best.Bend!, best.Next!, best.Taxiway!);
    }

    private static IEnumerable<GroundEdge> StraightEdges(GroundNode node) =>
        node.Edges.OfType<GroundEdge>().Where(e => !e.IsRamp && !e.IsRunwayCenterline);

    private static bool IsGentleBend(GroundNode before, GroundNode node, GroundNode next, (double MinDeg, double MaxDeg) band)
    {
        double inFt = GeoMath.DistanceNm(before.Position, node.Position) * GeoMath.FeetPerNm;
        double outFt = GeoMath.DistanceNm(node.Position, next.Position) * GeoMath.FeetPerNm;
        double bendDeg = GeoMath.AbsBearingDifference(
            GeoMath.BearingTo(before.Position, node.Position),
            GeoMath.BearingTo(node.Position, next.Position)
        );
        return (bendDeg >= band.MinDeg) && (bendDeg <= band.MaxDeg) && (inFt >= MinInEdgeFt) && (outFt >= MinOutEdgeFt);
    }

    /// <summary>
    /// The first node of the collinear straight run of <paramref name="taxiway"/> ending at <paramref name="node"/> through
    /// <paramref name="before"/>, and its length (ft).
    /// </summary>
    private static (GroundNode Start, double RunInFt) RunIn(GroundNode before, GroundNode node, string taxiway)
    {
        double bearing = GeoMath.BearingTo(before.Position, node.Position);
        double runFt = GeoMath.DistanceNm(before.Position, node.Position) * GeoMath.FeetPerNm;
        GroundNode current = before;
        HashSet<int> seen = [node.Id, before.Id];
        while (
            StraightEdges(current)
                .Where(e => e.TaxiwayName == taxiway)
                .Select(e => e.OtherNode(current))
                .FirstOrDefault(n =>
                    !seen.Contains(n.Id)
                    && (GeoMath.AbsBearingDifference(GeoMath.BearingTo(n.Position, current.Position), bearing) <= MaxCollinearDeg)
                )
                is { } previous
        )
        {
            runFt += GeoMath.DistanceNm(previous.Position, current.Position) * GeoMath.FeetPerNm;
            seen.Add(previous.Id);
            current = previous;
        }

        return (current, runFt);
    }

    private static AircraftState SpawnAt(AirportGroundLayout layout, LatLon position, TrueHeading heading, string type, string taxiway)
    {
        var aircraft = new AircraftState
        {
            Callsign = $"N{type}",
            AircraftType = type,
            Position = position,
            TrueHeading = heading,
            TrueTrack = heading,
            Altitude = 13,
            IndicatedAirspeed = 0,
            IsOnGround = true,
            FlightPlan = new AircraftFlightPlan { Departure = "SFO", Destination = "LAX" },
            Phases = new PhaseList(),
        };
        aircraft.Phases.Add(new HoldingInPositionPhase());
        aircraft.Phases.Start(CommandDispatcher.BuildMinimalContext(aircraft, ActiveRunways.Empty, layout));
        aircraft.Ground.Layout = layout;
        aircraft.Ground.CurrentTaxiway = taxiway;
        return aircraft;
    }
}
