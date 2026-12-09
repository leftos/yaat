using System.Globalization;
using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Data.Airport.Precompute;
using Yaat.Sim.Data.Faa;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Ground;
using Yaat.Sim.Simulation;
using Yaat.Sim.Simulation.Snapshots;

namespace Yaat.Sim.Tests.Simulation;

/// <summary>
/// A standalone <c>HS &lt;taxiway&gt;</c> issued to an aircraft already rolling down the segment the bar sits
/// on must take effect on that live segment — the taxi phase re-aims at the painted bar and re-plans its
/// speed there and then. Field case (S1-SFO-2 Ground Control 28/01): SKW5416 westbound on B at 28 kt was
/// given <c>HS T</c> while already at the bar; the taxi kept the junction node as its target, braked to
/// 5 kt and crept there for 15 s before stopping with its nose in the T intersection.
///
/// <para>The second half of the contract is honesty: a bar closer than the aircraft's braking distance
/// cannot be made, so the pilot answers "unable … stopping" and the aircraft brakes at the full taxi rate
/// onto the best stop it has, instead of pretending the clearance was flown.</para>
/// </summary>
public class SfoHoldShortLiveSegmentTests(ITestOutputHelper output)
{
    /// <summary>S1-SFO-2 Ground Control 28/01 — the session the field case came from.</summary>
    private const string RecordingPath = "TestData/sfo-gc-28-01-spot-lanes-recording.zip";

    private const string Callsign = "SKW9001";
    private const string Type = "B738";
    internal const string TaxiClearance = "TAXI B K A T7 @E2";

    /// <summary>Speed band (kts) a braking aircraft must pass straight through rather than settle in.</summary>
    private const double CreepLowKts = 3.0;
    private const double CreepHighKts = 7.0;

    /// <summary>Longest run of seconds inside the creep band that still counts as braking rather than creeping.</summary>
    private const int MaxCreepSeconds = 3;

    /// <summary>Ground speed (kts) the aircraft must have reached before a hold-short is issued to it.</summary>
    private const double IssueSpeedKts = 24.0;

    /// <summary>
    /// Ground speed (kts) SKW5416 must still be doing when the replayed case issues its hold-short: above a
    /// crawl, so the bar really is inside the braking distance and the case is the field one.
    /// </summary>
    private const double MinIssueSpeedKts = 15.0;

    /// <summary>Session second the replayed window starts at — SKW5416 rolling west on B toward the T bar.</summary>
    private const int WindowStartSeconds = 1265;

    /// <summary>
    /// Recorded snapshot the window is restored from: after SKW5416's <c>TAXI B</c> (t=1221) and <c>TAXI B T</c>
    /// (t=1233), so the taxi the field controller saw is the recorded one, not a re-resolution by today's router.
    /// </summary>
    private const int RestoreSeconds = 1260;

    /// <summary>The last SKW5416 command before the window the restore must follow (<c>TAXI B T</c>).</summary>
    private const int LastPreWindowTaxiSeconds = 1233;

    /// <summary>How many seconds of the window are watched for the detector's cap to engage.</summary>
    private const int WindowSeconds = 25;

    /// <summary>Buffer (ft) the taxiway bar sits back from the junction node, on top of the fuselage length.</summary>
    private const double BarBufferFt = 30.0;

    private static double DistanceFt(LatLon a, LatLon b) => GeoMath.DistanceNm(a, b) * GeoMath.FeetPerNm;

    /// <summary>
    /// Distance (ft) a jet needs to brake from <paramref name="speedKts"/> to a stop at the taxi
    /// deceleration rate — v² / 2a, computed here from the published rate so the test measures the
    /// kinematics rather than whatever the phase happens to compute.
    /// </summary>
    private static double BrakingDistanceFt(double speedKts)
    {
        double vFtPerSec = speedKts * GeoMath.FeetPerNm / 3600.0;
        double decelFtPerSec2 = CategoryPerformance.TaxiDecelRate(AircraftCategory.Jet) * GeoMath.FeetPerNm / 3600.0;
        return (vFtPerSec * vFtPerSec) / (2.0 * decelFtPerSec2);
    }

    /// <summary>One scripted "roll down B, then hold short of T" run and everything asserted about it.</summary>
    private sealed record HsRun(AircraftState Aircraft, GroundNode Spawn, GroundNode Junction, CommandResult Result, RunTrace Trace);

    /// <summary>
    /// What the run measured: where, facing which way and how fast the clearance was issued, where the annotator placed
    /// the T bar's stop as the clearance was answered (before any tick moved it), and every speed after it.
    /// </summary>
    private sealed record RunTrace(
        double IssueDistFt,
        double IssueSpeedKts,
        LatLon IssuePosition,
        TrueHeading IssueHeading,
        LatLon? PlacedStop,
        List<double> SpeedsAfterIssue
    );

    /// <summary>How far behind the aircraft (ft, along its heading) a placed stop may sit and still count as where it stands.</summary>
    private const double StopBehindToleranceFt = 1.0;

    /// <summary>
    /// How close to the B/T junction (ft) the B738 is when told <c>HS T</c> in the stop-behind case: inside the T bar's
    /// setback stop (a fuselage plus 30 ft back from the bar's node, which sits about 110 ft short of the junction), so the
    /// walk back from the bar ends behind the aircraft, yet far enough from the bar's node that the firm-rate stop from
    /// taxi speed lies short of it.
    /// </summary>
    private const double PastTheSetbackStopIssueWithinFt = 260.0;

    /// <summary>
    /// How much more (kt/s) a one-second speed drop may be than the firm rate: the second the firm curve starts is
    /// partly spent at the taxi rate, so a steady second reads the rate to within this.
    /// </summary>
    private const double DecelToleranceKtsPerSec = 0.2;

    /// <summary>
    /// <c>HS T</c> issued to a B738 rolling west on B that is already past where the T bar's setback stop would be:
    /// the walk back from the bar ends at the aircraft, so the stop is never placed behind it. A stop where it stands
    /// cannot be made at taxi speed, so the answer is unable; the aircraft brakes no harder than its firm rate onto the
    /// stop it can make and holds there, short of the junction.
    /// </summary>
    [Fact]
    public void HsT_IssuedPastTheSetbackStop_IsNotPlacedBehindTheAircraftAndBrakesAtTheFirmRate()
    {
        SfoGround? built = SfoGroundHarness.Build(output, autoCrossMode: AutoCrossRunwayMode.All);
        if (built is null)
        {
            return;
        }

        HsRun? run = RunHoldShortOfT(built.Value, issueWithinFt: PastTheSetbackStopIssueWithinFt, Type);
        if (run is null)
        {
            return;
        }

        Assert.True(run.Result.Success, $"HS T refused: {run.Result.Message}");
        Assert.Contains("Unable to hold short", run.Result.Message, StringComparison.OrdinalIgnoreCase);
        TaxiRoute route = Assert.IsType<TaxiRoute>(run.Aircraft.Ground.AssignedTaxiRoute);
        HoldShortPoint bar = Assert.Single(route.HoldShortPoints, h => h.TargetName == "T");
        double issueToBarNodeFt = DistanceFt(run.Trace.IssuePosition, built.Value.Layout.Nodes[bar.NodeId].Position);
        double lengthSetbackFt = (FaaAircraftDatabase.Get(Type)?.LengthFt ?? 0) + BarBufferFt;
        output.WriteLine($"issued {issueToBarNodeFt:F0} ft from the T bar's node {bar.NodeId}; length setback {lengthSetbackFt:F0} ft");
        Assert.True(
            issueToBarNodeFt < lengthSetbackFt,
            $"issued {issueToBarNodeFt:F0} ft from the bar's node, not past its {lengthSetbackFt:F0} ft setback stop"
        );

        LatLon stop = Assert.NotNull(run.Trace.PlacedStop);
        double stopAheadFt = AlongHeadingFt(run.Trace.IssuePosition, run.Trace.IssueHeading, stop);
        output.WriteLine($"issued at {run.Trace.IssueDistFt:F0} ft / {run.Trace.IssueSpeedKts:F1} kt; placed stop {stopAheadFt:F1} ft ahead");
        Assert.True(stopAheadFt >= -StopBehindToleranceFt, $"HS T's stop was placed {-stopAheadFt:F1} ft behind the aircraft");

        AssertHoldingShortOfT(run);
        double firmRate = CategoryPerformance.ExpediteExitDecelRate(AircraftCategory.Jet);
        double peakDecel = PeakDecelBeforeTheHold(run.Trace);
        output.WriteLine($"peak one-second speed drop before the hold {peakDecel:F2} kt; firm rate {firmRate:F1} kt/s");
        Assert.True(
            peakDecel <= firmRate + DecelToleranceKtsPerSec,
            $"{Callsign} slowed by {peakDecel:F2} kt in one second, above the firm rate {firmRate:F1} kt/s"
        );
        double speedBeforeHoldKts = SpeedBeforeTheHoldKts(run.Trace);
        double holdArmBoundKts = firmRate + TaxiingPhase.StartNodeHoldArmSpeedKts + (firmRate / SimulationEngine.PhysicsSubTickRate);
        Assert.True(
            speedBeforeHoldKts <= holdArmBoundKts,
            $"{Callsign} was still at {speedBeforeHoldKts:F2} kt on the second before it held (bound {holdArmBoundKts:F2}): stopped dead from speed"
        );

        double rolledFt = AlongHeadingFt(run.Trace.IssuePosition, run.Trace.IssueHeading, run.Aircraft.Position);
        output.WriteLine(
            $"held {rolledFt:F1} ft on from the issue, {DistanceFt(run.Aircraft.Position, run.Junction.Position):F0} ft from the junction"
        );
        Assert.True(rolledFt >= -StopBehindToleranceFt, $"{Callsign} backed up {-rolledFt:F1} ft to hold");
        Assert.True(
            DistanceFt(run.Spawn.Position, run.Aircraft.Position) < DistanceFt(run.Spawn.Position, run.Junction.Position),
            $"{Callsign} held past the B/T junction"
        );
    }

    /// <summary>
    /// How far <paramref name="point"/> lies ahead of <paramref name="from"/> along <paramref name="heading"/> (ft; negative behind).
    /// </summary>
    internal static double AlongHeadingFt(LatLon from, TrueHeading heading, LatLon point) =>
        DistanceFt(from, point) * Math.Cos(GeoMath.AbsBearingDifference(heading.Degrees, GeoMath.BearingTo(from, point)) * Math.PI / 180.0);

    /// <summary>
    /// The largest one-second speed drop from the issue to the hold, leaving out the second that takes the hold: that
    /// second's arrival snap zeroes the speed left on the curve and is bounded on its own.
    /// </summary>
    private static double PeakDecelBeforeTheHold(RunTrace trace)
    {
        double previousKts = trace.IssueSpeedKts;
        double peak = 0.0;
        for (int i = 0; i < trace.SpeedsAfterIssue.Count - 1; i++)
        {
            peak = Math.Max(peak, previousKts - trace.SpeedsAfterIssue[i]);
            previousKts = trace.SpeedsAfterIssue[i];
        }

        return peak;
    }

    /// <summary>
    /// The speed (kt) on the whole second before the one that takes the hold: the issue speed when the hold is taken on
    /// the first second after the issue. The arrival snap zeroes at most this.
    /// </summary>
    private static double SpeedBeforeTheHoldKts(RunTrace trace) =>
        trace.SpeedsAfterIssue.Count < 2 ? trace.IssueSpeedKts : trace.SpeedsAfterIssue[^2];

    /// <summary>Where the annotator placed the uncleared T bar's stop on the aircraft's route, or null when it has none.</summary>
    private static LatLon? PlacedStopOfT(AircraftState aircraft) =>
        aircraft.Ground.AssignedTaxiRoute?.HoldShortPoints.FirstOrDefault(h => (h.TargetName == "T") && !h.IsCleared)
            is { Latitude: { } lat, Longitude: { } lon }
            ? new LatLon(lat, lon)
            : null;

    [Fact]
    public void HsT_IssuedFarOut_HoldsAtTheBar()
    {
        SfoGround? built = SfoGroundHarness.Build(output, autoCrossMode: AutoCrossRunwayMode.All);
        if (built is null)
        {
            return;
        }

        HsRun? run = RunHoldShortOfT(built.Value, issueWithinFt: 600.0, Type);
        if (run is null)
        {
            return;
        }

        Assert.True(run.Result.Success, $"HS T refused: {run.Result.Message}");
        Assert.StartsWith("Hold short of", run.Result.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("Unable", run.Result.Message, StringComparison.OrdinalIgnoreCase);

        AssertHoldingShortOfT(run);
        AssertNoCreep(run);

        double stopFromJunctionFt = DistanceFt(run.Aircraft.Position, run.Junction.Position);
        double barBackFt = (FaaAircraftDatabase.Get(Type)?.LengthFt ?? 0) + BarBufferFt;
        output.WriteLine($"stopped {stopFromJunctionFt:F0} ft from the B/T junction; bar sits {barBackFt:F0} ft back");
        Assert.True(
            stopFromJunctionFt >= barBackFt - 5.0,
            $"stopped {stopFromJunctionFt:F0} ft from the junction — the bar is {barBackFt:F0} ft back from it"
        );
    }

    [Fact]
    public void HsT_IssuedAtTheBar_BrakesAndReportsUnable()
    {
        SfoGround? built = SfoGroundHarness.Build(output, autoCrossMode: AutoCrossRunwayMode.All);
        if (built is null)
        {
            return;
        }

        HsRun? run = RunHoldShortOfT(built.Value, issueWithinFt: 220.0, Type);
        if (run is null)
        {
            return;
        }

        Assert.True(run.Result.Success, $"HS T refused: {run.Result.Message}");
        Assert.Contains("Unable", run.Result.Message, StringComparison.OrdinalIgnoreCase);

        AssertHoldingShortOfT(run);
        AssertNoCreep(run);

        double brakingFt = BrakingDistanceFt(run.Trace.IssueSpeedKts);
        double rolledFt = DistanceFt(run.Trace.IssuePosition, run.Aircraft.Position);
        double fromSpawnFt = DistanceFt(run.Spawn.Position, run.Aircraft.Position);
        double junctionFromSpawnFt = DistanceFt(run.Spawn.Position, run.Junction.Position);
        output.WriteLine(
            $"issued at {run.Trace.IssueDistFt:F0} ft / {run.Trace.IssueSpeedKts:F1} kt; rolled {rolledFt:F0} ft "
                + $"(braking distance {brakingFt:F0} ft); stopped {DistanceFt(run.Aircraft.Position, run.Junction.Position):F0} ft short of the junction"
        );

        Assert.True(rolledFt <= brakingFt * 1.1, $"rolled {rolledFt:F0} ft to stop; braking distance was {brakingFt:F0} ft");
        Assert.True(
            fromSpawnFt < junctionFromSpawnFt,
            $"stopped {fromSpawnFt:F0} ft from the spawn, past the junction at {junctionFromSpawnFt:F0} ft — unable must not mean carry on"
        );
    }

    /// <summary>
    /// The field case itself: SKW5416 at ~28 kt approaching the B/T bar is given <c>HS T</c>, is told the bar
    /// cannot be made, and stops.
    ///
    /// <para>The 5 kt crawl the session recorded is <em>not</em> the hold-short's doing: re-simulating this
    /// window with no <c>HS</c> issued at all, SKW5416 still drops from 28.4 kt to exactly 5.0 kt at ~230 ft
    /// from the junction and crawls in — <c>Ground.SpeedLimit</c>, the ground conflict detector's cap for
    /// SWA2644 on T, which no phase may override. So the creep check here only covers the seconds the
    /// detector left the aircraft alone; the uncapped crawl is pinned by the two scripted cases above.</para>
    /// </summary>
    [Fact]
    public void Replay_Skw5416_HsT_NearTheBar_ReportsUnableAndStops()
    {
        SessionRecording? recording = RecordingLoader.Load(RecordingPath);
        if (recording is null)
        {
            return;
        }

        TestVnasData.EnsureInitialized();
        if (TestVnasData.NavigationDb is null)
        {
            return;
        }

        var groundData = RecordingGroundData.Evergreen("a standalone HS on the live segment");
        if (groundData.GetLayout("SFO") is null)
        {
            return;
        }

        SimLogBuilder.CreateForTest(output).InitializeSimLog();

        // Pinned to the traffic, not to a distance: the window starts from the recorded snapshot at RestoreSeconds,
        // but the seconds from there to the window are still re-simulated, so a sim change can move a "within 300 ft
        // at 24 kt" trigger and the case quietly stops being the one the field controller saw. So pass one measures
        // the second SWA2644's cap engages on SKW5416, and pass two re-simulates the same window — the replay is deterministic — to issue on the second
        // before it: the last second SKW5416 is still rolling at taxi speed, which is the moment reproduced.
        // (The cap lands inside the tick that reports it, at 5 kt, so that tick is already too late.)
        int secondsToCap = SecondsUntilDetectorCap(recording, groundData);
        Assert.True(
            secondsToCap > 1,
            $"the detector capped SKW5416 {secondsToCap}s after t={WindowStartSeconds} (0 = never in {WindowSeconds}s), leaving no rolling second to issue on"
        );

        (SimulationEngine engine, AircraftState aircraft, GroundNode junction) = ReplayToWindow(recording, groundData);
        for (int second = 1; second < secondsToCap; second++)
        {
            engine.TickOneSecond();
        }

        // Ticked, not replayed: the session's own HS T lands at t=1272 and this test issues its own.
        double issueDistFt = DistanceFt(aircraft.Position, junction.Position);
        double issueSpeedKts = aircraft.GroundSpeed;
        CommandResult issued = engine.SendCommand("SKW5416", "HS T");
        output.WriteLine(
            $"HS T at t={WindowStartSeconds + secondsToCap - 1}s, {issueDistFt:F0} ft / {issueSpeedKts:F1} kt: {issued.Success} — {issued.Message}"
        );

        Assert.True(issued.Success, $"HS T refused: {issued.Message}");
        Assert.True(issueSpeedKts > MinIssueSpeedKts, $"SKW5416 was only doing {issueSpeedKts:F1} kt the second before the cap engaged");

        Assert.Contains("Unable", issued.Message, StringComparison.OrdinalIgnoreCase);

        var speeds = new List<double>();
        var capped = new List<string>();
        for (int second = 1; second <= 40; second++)
        {
            engine.TickOneSecond();
            // A detector-capped second is recorded as "not the taxi's speed" so the creep check skips it.
            speeds.Add(aircraft.Ground.SpeedLimit is null ? aircraft.GroundSpeed : double.NaN);
            capped.Add($"{aircraft.GroundSpeed:F1}{(aircraft.Ground.SpeedLimit is { } limit ? $"[cap {limit:F0}]" : "")}");
        }

        output.WriteLine($"phase after 40s: {PhaseName(aircraft)}; speeds: {string.Join(" ", capped)}");
        Assert.True(aircraft.Phases?.CurrentPhase is HoldingShortPhase, $"SKW5416 never took the hold; phase {PhaseName(aircraft)}");
        AssertNoCreep(speeds, "SKW5416");
    }

    /// <summary>
    /// The recorded session restored from its snapshot at <see cref="RestoreSeconds"/> and replayed to the start of
    /// the window, with the aircraft and the B/T junction the case turns on. Restoring keeps SKW5416's recorded taxi
    /// (re-simulating from t=0 re-resolves its earlier TAXI clearances with today's router). Two passes need the same
    /// starting point, and the restore plus replay gives a deterministic one.
    /// </summary>
    /// <param name="recording">The session recording.</param>
    /// <param name="groundData">Ground data the engine resolves SFO from.</param>
    /// <returns>The engine, SKW5416, and the B/T junction node.</returns>
    private static (SimulationEngine Engine, AircraftState Aircraft, GroundNode Junction) ReplayToWindow(
        SessionRecording recording,
        RecordingGroundData groundData
    )
    {
        var engine = new SimulationEngine(groundData, PushPlanStore.CreateShipped());
        engine.Replay(recording, 0);
        RecordingArchive? archive = RecordingLoader.OpenArchive(RecordingPath);
        Assert.NotNull(archive);
        using (archive)
        {
            TimedSnapshot snapshot = Assert.IsType<TimedSnapshot>(archive.ReadSnapshotAt(RestoreSeconds));
            Assert.InRange(snapshot.ElapsedSeconds, LastPreWindowTaxiSeconds + 1, WindowStartSeconds - 1);
            engine.RestoreFromSnapshot(snapshot.State);
        }

        engine.FastForwardTo(WindowStartSeconds, recording.Actions);

        AircraftState? aircraft = engine.FindAircraft("SKW5416");
        Assert.NotNull(aircraft);
        AirportGroundLayout? layout = engine.World.GroundLayout;
        Assert.NotNull(layout);
        GroundNode? junction = layout!.FindIntersectionNode("B", "T");
        Assert.True(junction is not null, "SFO layout has no B/T junction");
        return (engine, aircraft!, junction!);
    }

    /// <summary>
    /// Seconds after <see cref="WindowStartSeconds"/> that the ground conflict detector first caps SKW5416,
    /// or 0 if it never does inside the window.
    /// </summary>
    /// <param name="recording">The session recording.</param>
    /// <param name="groundData">Ground data the engine resolves SFO from.</param>
    /// <returns>The offset in seconds, or 0.</returns>
    private int SecondsUntilDetectorCap(SessionRecording recording, RecordingGroundData groundData)
    {
        (SimulationEngine engine, AircraftState aircraft, GroundNode junction) = ReplayToWindow(recording, groundData);
        for (int second = 1; second <= WindowSeconds; second++)
        {
            engine.TickOneSecond();
            output.WriteLine(
                $"t={WindowStartSeconds + second}s dist={DistanceFt(aircraft.Position, junction.Position):F0} ft gs={aircraft.GroundSpeed:F1} kt "
                    + $"cap={(aircraft.Ground.SpeedLimit is { } cap ? cap.ToString("F0", CultureInfo.InvariantCulture) : "none")} "
                    + $"phase={PhaseName(aircraft)}"
            );
            if (aircraft.Ground.SpeedLimit is not null)
            {
                return second;
            }
        }

        return 0;
    }

    /// <summary>
    /// The widebody the window cases fly: its 66 ft between the T bar's setback stop and T's wingtip envelope holds a whole second
    /// at taxi speed.
    /// </summary>
    private const string Widebody = "B744";

    /// <summary>
    /// <c>HS T</c> to a B744 at taxi speed on B whose firm-rate stop lies past the T bar's setback stop (a fuselage plus 30 ft back from
    /// the bar's node) but short of T's wingtip envelope (its nose still the wingtip floor from T's centreline): the aircraft can stop
    /// before entering T, so the hold is accepted, never answered unable (YAAT-1409, owner ruling). The stop moves forward to where the
    /// firm rate stops the aircraft, so the aircraft rests on the hold-short point.
    /// </summary>
    [Fact]
    public void HsT_FirmStopPastTheSetbackButShortOfTheEnvelope_IsNotUnable()
    {
        SfoGround? built = SfoGroundHarness.Build(output, autoCrossMode: AutoCrossRunwayMode.All);
        if (built is null)
        {
            return;
        }

        HsRun? run = RunHoldShortOfT(built.Value, issueWithinFt: 450.0, Widebody);
        if (run is null)
        {
            return;
        }

        AirportGroundLayout layout = built.Value.Layout;
        double floorFt = HoldShortAnnotator.WingtipClearanceFloorFt(layout.Runways.Max(r => r.WidthFt));
        double firmStopFt = FirmStopFt(run.Trace.IssueSpeedKts);
        double noseAtFirmStopFt = NoseToTFt(layout, run.Trace.IssuePosition, run.Trace.IssueHeading, Widebody, firmStopFt);
        LatLon placed = Assert.NotNull(run.Trace.PlacedStop);
        double placedAheadFt = AlongHeadingFt(run.Trace.IssuePosition, run.Trace.IssueHeading, placed);
        output.WriteLine(
            $"issued {run.Trace.IssueDistFt:F1} ft / {run.Trace.IssueSpeedKts:F1} kt: setback stop {placedAheadFt:F1} ft ahead, firm stop "
                + $"{firmStopFt:F1} ft, nose at the firm stop {noseAtFirmStopFt:F1} ft from T (floor {floorFt:F0}): '{run.Result.Message}'"
        );
        Assert.True(
            placedAheadFt < firmStopFt,
            $"staging moved: the setback stop {placedAheadFt:F1} ft ahead is makeable at the firm rate ({firmStopFt:F1} ft)"
        );
        Assert.True(
            noseAtFirmStopFt >= floorFt,
            $"staging moved: the firm stop puts the nose {noseAtFirmStopFt:F1} ft from T, inside the {floorFt:F0} ft floor"
        );

        Assert.True(run.Result.Success, $"HS T refused: {run.Result.Message}");
        Assert.Equal("Hold short of T", run.Result.Message);
        TaxiRoute route = Assert.IsType<TaxiRoute>(run.Aircraft.Ground.AssignedTaxiRoute);
        HoldShortPoint bar = Assert.Single(route.HoldShortPoints, h => h.TargetName == "T");
        Assert.False(bar.Unable, "a hold the aircraft stops short of T for was flagged unable");
        AssertHoldingShortOfT(run);
        double noseAtRestFt = NoseToTFt(layout, run.Aircraft.Position, run.Aircraft.TrueHeading, Widebody, 0.0);
        Assert.True(noseAtRestFt >= floorFt - 1.0, $"held with the nose {noseAtRestFt:F1} ft from T, inside the {floorFt:F0} ft wingtip floor");

        Assert.True(bar.StopMoved, "the window stop was not moved to where the firm rate stops the aircraft");
        var movedPoint = new LatLon(Assert.NotNull(bar.Latitude), Assert.NotNull(bar.Longitude));
        double restToPointFt = AlongHeadingFt(run.Aircraft.Position, run.Aircraft.TrueHeading, movedPoint);
        output.WriteLine($"rest {restToPointFt:F1} ft short of the moved hold-short point (negative: past it)");
        Assert.True(
            Math.Abs(restToPointFt) <= TaxiingPhase.SetBackStopTakeFt,
            $"rested {restToPointFt:F1} ft from the moved hold-short point, beyond the {TaxiingPhase.SetBackStopTakeFt:F0} ft take tolerance"
        );
    }

    /// <summary>
    /// The control: <c>HS T</c> one second later, when even the firm rate leaves the B744's nose inside T's wingtip envelope, stays unable.
    /// </summary>
    [Fact]
    public void HsT_FirmStopInsideTheEnvelope_StaysUnable()
    {
        SfoGround? built = SfoGroundHarness.Build(output, autoCrossMode: AutoCrossRunwayMode.All);
        if (built is null)
        {
            return;
        }

        HsRun? run = RunHoldShortOfT(built.Value, issueWithinFt: 400.0, Widebody);
        if (run is null)
        {
            return;
        }

        AirportGroundLayout layout = built.Value.Layout;
        double floorFt = HoldShortAnnotator.WingtipClearanceFloorFt(layout.Runways.Max(r => r.WidthFt));
        double noseAtFirmStopFt = NoseToTFt(layout, run.Trace.IssuePosition, run.Trace.IssueHeading, Widebody, FirmStopFt(run.Trace.IssueSpeedKts));
        output.WriteLine(
            $"issued {run.Trace.IssueDistFt:F1} ft / {run.Trace.IssueSpeedKts:F1} kt: nose at the firm stop {noseAtFirmStopFt:F1} ft from T"
        );
        Assert.True(noseAtFirmStopFt < floorFt, $"staging moved: the firm stop keeps the nose {noseAtFirmStopFt:F1} ft from T, outside the floor");
        Assert.Contains("Unable to hold short of T", run.Result.Message, StringComparison.Ordinal);
        AssertHoldingShortOfT(run);
    }

    /// <summary>
    /// The firm-rate stop (ft) the unable judgement uses: v²/2a + v·dt/2 + the 2 ft set-back margin (hold-short-placement.md,
    /// Feasibility).
    /// </summary>
    private static double FirmStopFt(double speedKts)
    {
        double v = speedKts * GeoMath.FeetPerNm / 3600.0;
        double a = CategoryPerformance.ExpediteExitDecelRate(AircraftCategory.Jet) * GeoMath.FeetPerNm / 3600.0;
        return ((v * v) / (2.0 * a)) + (v / SimulationEngine.PhysicsSubTickRate / 2.0) + GroundNavigator.SetBackStopMarginFt;
    }

    /// <summary>
    /// How far (ft) from T's straight centreline the nose is with the centre <paramref name="aheadFt"/> on along
    /// <paramref name="heading"/> (B is straight here).
    /// </summary>
    internal static double NoseToTFt(AirportGroundLayout layout, LatLon centre, TrueHeading heading, string type, double aheadFt)
    {
        LatLon nose = GeoMath.ProjectPoint(centre, heading, (aheadFt + (AircraftLength.ResolveFt(type) / 2.0)) / GeoMath.FeetPerNm);
        return HoldShortAnnotator.DistanceToCentrelineFt(nose, layout.Edges.Where(e => e.MatchesTaxiway("T")), nose);
    }

    private static string PhaseName(AircraftState aircraft) => aircraft.Phases?.CurrentPhase?.GetType().Name ?? "(none)";

    /// <summary>
    /// Spawns a jet far enough east on B to be at taxi speed by the bar, clears it west past T, and issues
    /// <c>HS T</c> the first second it is within <paramref name="issueWithinFt"/> of the B/T junction at taxi
    /// speed. Returns null when the layout cannot host the case (missing junction or run-up room).
    /// </summary>
    private HsRun? RunHoldShortOfT(SfoGround ground, double issueWithinFt, string type)
    {
        GroundNode? junction = ground.Layout.FindIntersectionNode("B", "T");
        Assert.True(junction is not null, "SFO layout has no B/T junction");

        GroundNode spawn = WalkEastAlongB(ground.Layout, junction, wantFt: 1800.0);
        double runUpFt = DistanceFt(spawn.Position, junction.Position);
        output.WriteLine($"spawn node {spawn.Id} is {runUpFt:F0} ft east of the B/T junction {junction.Id}");
        Assert.True(runUpFt > issueWithinFt + 200.0, $"only {runUpFt:F0} ft of B east of the B/T junction to roll in");

        var heading = new TrueHeading(GeoMath.BearingTo(spawn.Position, junction.Position));
        AircraftState aircraft = SfoGroundHarness.SpawnAt(ground, Callsign, type, (spawn, heading), new HoldingInPositionPhase());

        CommandResult taxi = ground.Engine.SendCommand(Callsign, TaxiClearance);
        output.WriteLine($"{TaxiClearance}: {taxi.Success} — {taxi.Message}");
        Assert.True(taxi.Success, $"{TaxiClearance} refused: {taxi.Message}");

        RunTrace? trace = null;
        CommandResult? issued = null;
        for (int second = 1; (second <= 240) && (issued is null); second++)
        {
            ground.Engine.TickOneSecond();
            double distFt = DistanceFt(aircraft.Position, junction.Position);
            if ((distFt > issueWithinFt) || (aircraft.GroundSpeed < IssueSpeedKts))
            {
                continue;
            }

            double issueSpeedKts = aircraft.GroundSpeed;
            issued = ground.Engine.SendCommand(Callsign, "HS T");
            trace = new RunTrace(distFt, issueSpeedKts, aircraft.Position, aircraft.TrueHeading, PlacedStopOfT(aircraft), []);
            output.WriteLine($"HS T at {distFt:F0} ft / {aircraft.GroundSpeed:F1} kt: {issued.Success} — {issued.Message}");
        }

        Assert.True((issued is not null) && (trace is not null), $"{Callsign} never reached the B/T bar at taxi speed");

        for (int second = 1; second <= 60; second++)
        {
            ground.Engine.TickOneSecond();
            trace.SpeedsAfterIssue.Add(aircraft.GroundSpeed);
            if (aircraft.Phases?.CurrentPhase is HoldingShortPhase)
            {
                break;
            }
        }

        output.WriteLine(
            $"phase {PhaseName(aircraft)}; speeds: "
                + $"{string.Join(" ", trace.SpeedsAfterIssue.Select(s => s.ToString("F1", CultureInfo.InvariantCulture)))}"
        );
        return new HsRun(aircraft, spawn, junction, issued, trace);
    }

    /// <summary>
    /// The node on taxiway B closest to <paramref name="wantFt"/> east of <paramref name="junction"/>,
    /// picked by along-track projection on B's east bearing rather than by walking edges — the fillet arcs
    /// at each junction carry joined names, so an edge walk stops at the first corner.
    /// </summary>
    internal static GroundNode WalkEastAlongB(AirportGroundLayout layout, GroundNode junction, double wantFt)
    {
        const double MaxCrossTrackFt = 200.0;

        double eastBearing = EastBearingAlongB(junction);
        GroundNode best = junction;
        double bestScore = double.MaxValue;
        double bestAlongFt = 0;

        foreach (GroundNode node in layout.GetNodesOnTaxiway("B"))
        {
            double distFt = DistanceFt(junction.Position, node.Position);
            double deltaDeg = GeoMath.AbsBearingDifference(eastBearing, GeoMath.BearingTo(junction.Position, node.Position));
            double alongFt = distFt * Math.Cos(deltaDeg * Math.PI / 180.0);
            double crossFt = Math.Abs(distFt * Math.Sin(deltaDeg * Math.PI / 180.0));
            if ((alongFt <= 0) || (crossFt > MaxCrossTrackFt))
            {
                continue;
            }

            double score = Math.Abs(alongFt - wantFt);
            if (score < bestScore)
            {
                best = node;
                bestScore = score;
                bestAlongFt = alongFt;
            }
        }

        Assert.True(bestAlongFt > 0, "SFO layout has no taxiway-B node east of the B/T junction");
        return best;
    }

    /// <summary>Bearing from <paramref name="junction"/> along B toward the rising longitude (east).</summary>
    private static double EastBearingAlongB(GroundNode junction)
    {
        foreach (IGroundEdge edge in junction.Edges)
        {
            if (!edge.MatchesTaxiway("B"))
            {
                continue;
            }

            GroundNode other = edge.OtherNode(junction);
            if (other.Position.Lon > junction.Position.Lon)
            {
                return GeoMath.BearingTo(junction.Position, other.Position);
            }
        }

        throw new InvalidOperationException("SFO layout has no eastbound taxiway-B edge at the B/T junction");
    }

    private static void AssertHoldingShortOfT(HsRun run)
    {
        Phase? phase = run.Aircraft.Phases?.CurrentPhase;
        Assert.True(phase is HoldingShortPhase, $"{Callsign} never took the hold; phase {PhaseName(run.Aircraft)}");
        var hold = (HoldingShortPhase)phase!;
        Assert.Equal("T", hold.HoldShort.TargetName, ignoreCase: true);
    }

    private static void AssertNoCreep(HsRun run) => AssertNoCreep(run.Trace.SpeedsAfterIssue, Callsign);

    /// <summary>
    /// Fails when the aircraft sat in the creep band for longer than a brake-through takes — the 5 kt crawl
    /// the field case recorded, which is what a bar the navigator never aimed at looks like from outside.
    /// A <see cref="double.NaN"/> sample is a second the taxi did not own (the conflict detector capped it)
    /// and breaks the run rather than extending it.
    /// </summary>
    private static void AssertNoCreep(IReadOnlyList<double> speeds, string callsign)
    {
        int run = 0;
        int longest = 0;
        foreach (double speed in speeds)
        {
            run = (speed >= CreepLowKts) && (speed <= CreepHighKts) ? run + 1 : 0;
            longest = Math.Max(longest, run);
        }

        Assert.True(longest <= MaxCreepSeconds, $"{callsign} crept between {CreepLowKts:F0} and {CreepHighKts:F0} kt for {longest}s");
    }
}
