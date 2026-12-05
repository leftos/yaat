using System.Text.Json;
using Xunit;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Data.Airport.Precompute;
using Yaat.Sim.Phases.Ground;
using Yaat.Sim.Simulation;
using Yaat.Sim.Simulation.Snapshots;

namespace Yaat.Sim.Tests.Simulation.GroundTaxi;

/// <summary>
/// YAAT-3423 / YAAT-3424, replayed from the S2-SFO-3 bundle: T, LF and B1 at KSFO are gentle curves drawn as chains of short
/// straight chords. Each aircraft flying one keeps its nose on the chain's centreline (within
/// <see cref="MaxCentrelineOffsetFt"/> of the polyline, measured to the nearest chord rather than the current one, once
/// established on it), and where no conflict limit holds it, EJA837's navigator targets the B1 S-bend's curve speed: the
/// 0.13 g lateral limit on the chain's own radius, or the taxi speed where that is lower. A snapshot taken mid-curve restores onto the same track.
/// </summary>
public class Issue1429SfoChordChainTrackingTests(ITestOutputHelper output)
{
    private const string RecordingPath = "TestData/issue1429-sfo-taxi-curve-speed-recording.yaat-bug-report-bundle.zip";

    /// <summary>The nose stays this close (ft) to the chord chain's centreline on these curves (YAAT convention, 3-5 ft).</summary>
    private const double MaxCentrelineOffsetFt = 5.0;

    /// <summary>
    /// B1's bound (ft): the chord-chain lead leaves B1's isolated bends to plain pure pursuit, about 5.6 ft at worst (owner ruling,
    /// YAAT-3423); B1 back under <see cref="MaxCentrelineOffsetFt"/> is YAAT-3468.
    /// </summary>
    private const double B1MaxCentrelineOffsetFt = 6.0;

    /// <summary>How far (kt) below its curve-limited speed EJA837's average on B1 may fall.</summary>
    private const double CurveSpeedToleranceKts = 1.0;

    /// <summary>How long (s) both engines run on after the mid-curve snapshot.</summary>
    private const int SnapshotCompareSeconds = 10;

    /// <summary>
    /// SKW862 turning off 28R onto T (exit phase from t=1288), measured from the first T chord node after the exit's corner arc:
    /// the ramped nose wheel's unwind off that arc is YAAT-3447, not the chord chain.
    /// </summary>
    [Fact]
    public void CentrelineTracking_TurnOffOntoT_StaysOnTheChain() =>
        AssertTracksCentreline(new Pass("SKW862", "T", 1280, 1400, Joins: null, AfterExitArc: true), MaxCentrelineOffsetFt);

    /// <summary>AAL436 through the L-F connector LF (TAXI H G L LF F 28L at t=1682; recorded on LF at about t=1801-1878).</summary>
    [Fact]
    public void CentrelineTracking_LfConnector_StaysOnTheChain() =>
        AssertTracksCentreline(new Pass("AAL436", "LF", 1683, 1900, ["L", "F"], AfterExitArc: false), MaxCentrelineOffsetFt);

    /// <summary>EJA837 along B1's S-bend (TAXI C Z B1 A A1 1R, held on Z until CROSS at t=1797).</summary>
    [Fact]
    public void CentrelineTracking_B1SBend_StaysOnTheChain() =>
        AssertTracksCentreline(new Pass("EJA837", "B1", 1795, 2700, ["Z", "A"], AfterExitArc: false), B1MaxCentrelineOffsetFt);

    /// <summary>
    /// EJA837's recorded B1 pass is dominated by in-trail conflict limits, so it cannot prove an average speed (the LF and T
    /// replays carry that). On every B1 sub-tick with no conflict limit the navigator's target stays above
    /// <see cref="GroundNavigator.ReacquireSpeedKts"/> and at or above the curve-limited speed less
    /// <see cref="CurveSpeedToleranceKts"/>: the lower of the category's taxi speed and √(0.13 g × R) on the circumradius at the
    /// current node, unless a braking constraint binds below it.
    /// </summary>
    [Fact]
    public void B1SBend_TargetsCurveSpeedWhenUnconstrained()
    {
        if (Run(new Pass("EJA837", "B1", 1795, 2700, Joins: null, AfterExitArc: false)) is not { } run)
        {
            return;
        }

        output.WriteLine($"B1: {run.CheckedSubTicks} unconstrained sub-ticks checked, {run.TargetViolations.Count} below the curve speed");
        Assert.True(run.CheckedSubTicks > 0, "EJA837 had no B1 sub-tick free of a conflict limit");
        Assert.True(run.TargetViolations.Count == 0, string.Join("\n", run.TargetViolations.Take(10)));
    }

    /// <summary>
    /// The curve cap is wired into the speed plan (C#5): on every B1 sub-tick with no conflict limit, at a gentle current node whose
    /// curve cap is below the taxi speed, the navigator's required speed at the node is at most the cap plus
    /// <see cref="CurveSpeedToleranceKts"/>.
    /// </summary>
    [Fact]
    public void B1SBend_NodeSpeedNeverAboveTheCurveCap()
    {
        if (Run(new Pass("EJA837", "B1", 1795, 2700, Joins: null, AfterExitArc: false)) is not { } run)
        {
            return;
        }

        output.WriteLine($"B1: {run.CapCheckedSubTicks} capped-node sub-ticks checked, {run.CapViolations.Count} above the cap");
        Assert.True(run.CapCheckedSubTicks > 0, "EJA837 met no gentle B1 node whose curve cap is below the taxi speed");
        Assert.True(run.CapViolations.Count == 0, string.Join("\n", run.CapViolations.Take(10)));
    }

    /// <summary>
    /// AAL436 snapshotted a few seconds into LF, restored into a second engine: the restored aircraft keeps the original's
    /// position and speed for <see cref="SnapshotCompareSeconds"/> s, so nothing the curve needs is lost across the round trip.
    /// </summary>
    [Fact]
    public void ChordChainCurve_SurvivesSnapshotRoundTripMidCurve()
    {
        SessionRecording? recording = RecordingLoader.Load(RecordingPath);
        TestVnasData.EnsureInitialized();
        var groundData = RecordingGroundData.Evergreen("a chord-chain curve on today's SFO resumes after a snapshot round trip");
        if ((recording is null) || (groundData.GetLayout("SFO") is null))
        {
            return;
        }

        var engine = new SimulationEngine(groundData, PushPlanStore.CreateShipped());
        engine.Replay(recording, 1683);
        AircraftState aircraft = Assert.IsType<AircraftState>(engine.FindAircraft("AAL436"));
        int onLfSubTicks = 0;
        for (int i = 0; (i < 400 * SimulationEngine.PhysicsSubTickRate) && (onLfSubTicks < 3 * SimulationEngine.PhysicsSubTickRate); i++)
        {
            engine.ReplayOneSubTick();
            onLfSubTicks += aircraft.Ground.AssignedTaxiRoute?.CurrentSegment?.TaxiwayName == "LF" ? 1 : 0;
        }

        Assert.True(onLfSubTicks >= 3 * SimulationEngine.PhysicsSubTickRate, "AAL436 never spent 3 s on LF");
        string json = JsonSerializer.Serialize(engine.CaptureSnapshot(), RecordingJsonOptions.Default);
        var restoredEngine = new SimulationEngine(groundData, PushPlanStore.CreateShipped()) { Scenario = engine.Scenario };
        restoredEngine.RestoreFromSnapshot(
            Assert.IsType<StateSnapshotDto>(JsonSerializer.Deserialize<StateSnapshotDto>(json, RecordingJsonOptions.Default))
        );
        AircraftState restored = Assert.IsType<AircraftState>(restoredEngine.FindAircraft("AAL436"));
        for (int second = 1; second <= SnapshotCompareSeconds; second++)
        {
            engine.TickOneSecond();
            restoredEngine.TickOneSecond();
            Assert.Equal(aircraft.Position, restored.Position);
            Assert.Equal(aircraft.GroundSpeed, restored.GroundSpeed);
        }

        output.WriteLine($"after {SnapshotCompareSeconds}s: {aircraft.GroundSpeed:F1} kt at {aircraft.Position}");
    }

    private void AssertTracksCentreline(Pass pass, double maxOffsetFt)
    {
        if (Run(pass) is not { } run)
        {
            return;
        }

        output.WriteLine(
            $"{pass.Callsign} on {pass.Taxiway}: established at t={run.EstablishedAt:F2}, max {run.MaxOffsetFt:F1} ft off the chain at "
                + $"t={run.MaxOffsetAt:F2}, average {run.Ft / GeoMath.FeetPerNm / (run.Seconds / 3600.0):F1} kt"
        );
        Assert.True(
            run.MaxOffsetFt <= maxOffsetFt,
            $"{pass.Callsign} was {run.MaxOffsetFt:F1} ft off {pass.Taxiway}'s centreline at t={run.MaxOffsetAt:F2}, over {maxOffsetFt} ft"
        );
    }

    /// <summary>
    /// One aircraft's pass along one taxiway, replayed from <see cref="Pass.StartSecond"/> to at most <see cref="Pass.LastSecond"/>.
    /// </summary>
    private readonly record struct Pass(string Callsign, string Taxiway, double StartSecond, int LastSecond, string[]? Joins, bool AfterExitArc);

    private sealed class PassRun
    {
        public AircraftCategory Category { get; set; }
        public double? EstablishedAt { get; set; }
        public double MaxOffsetFt { get; set; }
        public double MaxOffsetAt { get; set; }
        public double Ft { get; set; }
        public double Seconds { get; set; }
        public double MinGs { get; set; } = double.MaxValue;
        public bool Measuring { get; set; }
        public bool ArcSeen { get; set; }
        public int? ArcNode { get; set; }
        public int CheckedSubTicks { get; set; }
        public List<string> TargetViolations { get; } = [];
        public NavTickDiag? LastDiag { get; set; }
        public int CapCheckedSubTicks { get; set; }
        public List<string> CapViolations { get; } = [];
    }

    private static PassRun? Run(Pass pass)
    {
        SessionRecording? recording = RecordingLoader.Load(RecordingPath);
        TestVnasData.EnsureInitialized();
        var groundData = RecordingGroundData.Evergreen("a gentle chord-chain curve on today's SFO is flown on its centreline");
        if ((recording is null) || (groundData.GetLayout("SFO") is not { } layout))
        {
            return null;
        }

        var engine = new SimulationEngine(groundData, PushPlanStore.CreateShipped());
        engine.Replay(recording, pass.StartSecond);
        var run = new PassRun();
        List<string> seen = [];
        bool entered = false;
        bool left = false;
        LatLon? last = null;
        double dt = 1.0 / SimulationEngine.PhysicsSubTickRate;
        int subTicks = (int)((pass.LastSecond - pass.StartSecond) * SimulationEngine.PhysicsSubTickRate);
        for (int i = 1; (i <= subTicks) && !left; i++)
        {
            engine.ReplayOneSubTick();
            double t = pass.StartSecond + (i * dt);
            AircraftState aircraft = Assert.IsType<AircraftState>(engine.FindAircraft(pass.Callsign));
            run.Category = AircraftCategorization.Categorize(aircraft.AircraftType);
            string? taxiway = aircraft.Ground.AssignedTaxiRoute?.CurrentSegment?.TaxiwayName;
            if ((taxiway is not null) && ((seen.Count == 0) || (seen[^1] != taxiway)))
            {
                seen.Add(taxiway);
            }

            bool on = taxiway == pass.Taxiway;
            if (!on)
            {
                left = entered;
                continue;
            }

            if (!entered)
            {
                entered = true;
                run.Measuring = !pass.AfterExitArc;
            }

            Sample(run, aircraft, layout, Centreline(pass), t, last, dt);
            last = aircraft.Position;
        }

        Assert.True(entered, $"{pass.Callsign} never reached {pass.Taxiway} by t={pass.LastSecond}, only {string.Join(" ", seen)}");
        Assert.True(left, $"{pass.Callsign} was still on {pass.Taxiway} at t={pass.LastSecond}");
        return run;
    }

    private static void Sample(PassRun run, AircraftState aircraft, AirportGroundLayout layout, string[] taxiways, double t, LatLon? last, double dt)
    {
        if (last is { } previous)
        {
            double stepFt = GeoMath.DistanceNm(previous, aircraft.Position) * GeoMath.FeetPerNm;
            run.Ft += stepFt;
            run.Seconds += dt;
        }

        WatchExitArc(run, aircraft.Ground.LastNavDiag);
        CheckTarget(run, aircraft, layout, t);

        run.MinGs = Math.Min(run.MinGs, aircraft.GroundSpeed);
        if (!run.Measuring || (aircraft.Ground.LastNavDiag is { OnArc: true }))
        {
            return;
        }

        double offsetFt = DistanceToTaxiwayFt(layout, taxiways, aircraft.Position);
        run.EstablishedAt ??= offsetFt <= GroundNavigator.ReacquireOffsetFt ? t : null;
        if ((run.EstablishedAt is not null) && (offsetFt > run.MaxOffsetFt))
        {
            run.MaxOffsetFt = offsetFt;
            run.MaxOffsetAt = t;
        }
    }

    /// <summary>
    /// On a sub-tick with no conflict limit, records a navigator target at or below the re-acquire speed, or below the curve
    /// speed less <see cref="CurveSpeedToleranceKts"/> (<see cref="B1SBend_TargetsCurveSpeedWhenUnconstrained"/>), where no
    /// braking constraint binds below it and the heading-error scaling (YAAT-3437, out of this item's scope) does not. A sub-tick
    /// whose nav diag is stale (the same object the previous sub-tick read: the navigator did not tick) is skipped.
    /// </summary>
    private static void CheckTarget(PassRun run, AircraftState aircraft, AirportGroundLayout layout, double t)
    {
        NavTickDiag? latest = aircraft.Ground.LastNavDiag;
        bool stale = ReferenceEquals(latest, run.LastDiag);
        run.LastDiag = latest;
        if (stale || (aircraft.Ground.SpeedLimit is not null) || (latest is not { OnArc: false } diag))
        {
            return;
        }

        run.CheckedSubTicks++;
        CheckNodeCap(run, aircraft, diag, t);
        double floorKts =
            Math.Min(
                Math.Min(CategoryPerformance.TaxiSpeed(run.Category), CurrentNodeCurveKts(aircraft.Ground.AssignedTaxiRoute, run.Category)),
                LoneBendBehindKts(
                    aircraft.Ground.AssignedTaxiRoute,
                    aircraft.Position,
                    aircraft.GroundSpeed * GeoMath.FeetPerNm / 3600.0 / SimulationEngine.PhysicsSubTickRate,
                    run.Category
                )
            ) - CurveSpeedToleranceKts;
        double headingFraction = GroundNavigator.HeadingSpeedFraction(HeadingErrorDeg(aircraft, layout, diag));
        bool braking = (diag.BrakingLimitKts < floorKts) || (CategoryPerformance.TaxiSpeed(run.Category) * headingFraction < floorKts);
        bool reacquire = (diag.TargetSpeedKts <= GroundNavigator.ReacquireSpeedKts) && (diag.BrakingLimitKts > GroundNavigator.ReacquireSpeedKts);
        if (reacquire || (!braking && (diag.TargetSpeedKts < floorKts)))
        {
            run.TargetViolations.Add(
                $"t={t:F2} node {diag.TargetNodeId}: target {diag.TargetSpeedKts:F1} kt, "
                    + $"heading error {HeadingErrorDeg(aircraft, layout, diag):F1} deg, "
                    + $"floor {floorKts:F1} kt, braking {diag.BrakingLimitKts:F1} kt"
            );
        }
    }

    /// <summary>
    /// The cap's wiring (C#5): at a gentle current node whose curve cap (√(0.13 g × R) on its circumradius) is below the taxi
    /// speed, the navigator's required speed at the node is at most that cap plus <see cref="CurveSpeedToleranceKts"/>.
    /// </summary>
    private static void CheckNodeCap(PassRun run, AircraftState aircraft, NavTickDiag diag, double t)
    {
        TaxiRoute? route = aircraft.Ground.AssignedTaxiRoute;
        double capKts = CurrentNodeCurveKts(route, run.Category);
        if ((capKts >= CategoryPerformance.TaxiSpeed(run.Category)) || (CurrentNodeTurnDeg(route) >= GroundNavigator.EntryAlignmentThresholdDeg))
        {
            return;
        }

        run.CapCheckedSubTicks++;
        if (diag.NodeRequiredSpeedKts > capKts + CurveSpeedToleranceKts)
        {
            run.CapViolations.Add($"t={t:F2} node {diag.TargetNodeId}: required {diag.NodeRequiredSpeedKts:F1} kt over the cap {capKts:F1} kt");
        }
    }

    /// <summary>The unsigned turn (deg) at the current segment's end node; zero at the route end.</summary>
    private static double CurrentNodeTurnDeg(TaxiRoute? route) =>
        (route?.CurrentSegment is { } seg) && (route.CurrentSegmentIndex + 1 < route.Segments.Count)
            ? GeoMath.AbsBearingDifference(seg.Edge.ArrivalBearing, route.Segments[route.CurrentSegmentIndex + 1].Edge.DepartureBearing)
            : 0.0;

    /// <summary>The heading error (deg) to the navigator's target node, which its heading-error speed scaling reads.</summary>
    private static double HeadingErrorDeg(AircraftState aircraft, AirportGroundLayout layout, NavTickDiag diag) =>
        layout.Nodes.TryGetValue(diag.TargetNodeId, out GroundNode? node)
            ? GeoMath.AbsBearingDifference(aircraft.TrueHeading.Degrees, GeoMath.BearingTo(aircraft.Position, node.Position))
            : 0.0;

    /// <summary>
    /// The lone bend's cap (kts) for <paramref name="category"/> while <paramref name="position"/>'s foot is still on the arc of a
    /// lone bend at the current segment's from-node (YAAT-3463: the arc's second half is flown at its cap), or left it within
    /// the sub-tick's travel <paramref name="subTickFt"/> (the navigator set the target from the pose before physics moved it);
    /// unbounded otherwise.
    /// </summary>
    private static double LoneBendBehindKts(TaxiRoute? route, LatLon position, double subTickFt, AircraftCategory category) =>
        (route is not null) && (LoneBendArc.At(route, route.CurrentSegmentIndex - 1) is { } bend) && (bend.FootFt(position) < bend.ArcFt + subTickFt)
            ? bend.CapKts(category)
            : double.MaxValue;

    /// <summary>
    /// The curve speed (kts) at the current segment's end node: on a lone 15-45 deg bend (YAAT-3463,
    /// <see cref="LoneBendArc"/>) the lone bend's cap for <paramref name="category"/>; otherwise √(0.13 g × R) on its
    /// circumradius, unbounded off a chord pair.
    /// </summary>
    private static double CurrentNodeCurveKts(TaxiRoute? route, AircraftCategory category)
    {
        if ((route?.CurrentSegment is not { Edge.Edge: GroundEdge } seg) || (route.CurrentSegmentIndex + 1 >= route.Segments.Count))
        {
            return double.MaxValue;
        }

        if (LoneBendArc.At(route, route.CurrentSegmentIndex) is { } bend)
        {
            return bend.CapKts(category);
        }

        TaxiRouteSegment next = route.Segments[route.CurrentSegmentIndex + 1];
        double radiusFt =
            next.Edge.Edge is GroundEdge
                ? ChordChainPursuit.CircumradiusFt(seg.Edge.FromNode.Position, seg.Edge.ToNode.Position, next.Edge.ToNode.Position)
                : double.PositiveInfinity;
        return double.IsPositiveInfinity(radiusFt) ? double.MaxValue : ChordChainPursuit.CurveSpeedCapKts(radiusFt);
    }

    /// <summary>
    /// For a pass measured after the exit's corner arc: once an arc has played, the node the straight after it aims at; measuring
    /// starts when the aircraft has passed that node (the diag's target moves on).
    /// </summary>
    private static void WatchExitArc(PassRun run, NavTickDiag? diag)
    {
        if (run.Measuring || (diag is null))
        {
            return;
        }

        if (diag.OnArc)
        {
            run.ArcSeen = true;
            return;
        }

        if (run.ArcSeen)
        {
            run.ArcNode ??= diag.TargetNodeId;
            run.Measuring = diag.TargetNodeId != run.ArcNode;
        }
    }

    /// <summary>The taxiways whose centreline the pass is measured to: its own, and those it joins at its ends.</summary>
    private static string[] Centreline(Pass pass) => [pass.Taxiway, .. pass.Joins ?? []];

    /// <summary>The distance (ft) from <paramref name="position"/> to the nearest straight edge of any of <paramref name="taxiways"/>.</summary>
    private static double DistanceToTaxiwayFt(AirportGroundLayout layout, string[] taxiways, LatLon position) =>
        layout
            .Edges.OfType<GroundEdge>()
            .Where(e => taxiways.Any(e.MatchesTaxiway))
            .Select(e => DistanceToChordFt(position, e.Nodes[0].Position, e.Nodes[^1].Position))
            .DefaultIfEmpty(double.PositiveInfinity)
            .Min();

    private static double DistanceToChordFt(LatLon p, LatLon a, LatLon b)
    {
        double cosLat = Math.Cos(a.Lat * Math.PI / 180.0);
        double ftPerDeg = 60.0 * GeoMath.FeetPerNm;
        double bx = (b.Lon - a.Lon) * cosLat * ftPerDeg;
        double by = (b.Lat - a.Lat) * ftPerDeg;
        double px = (p.Lon - a.Lon) * cosLat * ftPerDeg;
        double py = (p.Lat - a.Lat) * ftPerDeg;
        double lengthSq = (bx * bx) + (by * by);
        double f = lengthSq > 0.0 ? Math.Clamp(((px * bx) + (py * by)) / lengthSq, 0.0, 1.0) : 0.0;
        return Math.Sqrt(Math.Pow(px - (f * bx), 2) + Math.Pow(py - (f * by), 2));
    }
}
