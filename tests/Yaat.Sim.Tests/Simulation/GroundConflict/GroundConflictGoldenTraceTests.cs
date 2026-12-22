using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Data.Airport.Precompute;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Ground;
using Yaat.Sim.Simulation;

namespace Yaat.Sim.Tests.Simulation.GroundConflict;

/// <summary>
/// Golden per-second traces of the ground conflict detector over the ramp scenarios it is hardest on: for each watched
/// aircraft, every second, its phase, its speed limit to 0.01 kt, who it is shown yielding to and the warnings it got. A change
/// to any rule that touches these runs shows as a diff of the committed file under <c>TestData/GroundTraces/</c>; once it is
/// intended, <c>YAAT_GROUND_GOLDEN_REGENERATE=1</c> rewrites them.
/// </summary>
public class GroundConflictGoldenTraceTests
{
    private const int ChoreographyBudgetSeconds = 400;
    private const int PushBudgetSeconds = 300;
    private const string S1Recording = "TestData/s1-oak-taxi-deadlock-recording.yaat-bug-report-bundle.zip";
    private const string OakPusher = "N123AB";
    private const string OakBlocker = "UAL2";

    /// <summary>The fixed session start every world in this class is anchored to, so nothing in a golden reads the process day.</summary>
    private static readonly DateTime PinnedSessionStartUtc = new(2026, 12, 18, 0, 0, 0, DateTimeKind.Utc);

    private readonly ITestOutputHelper _output;

    public GroundConflictGoldenTraceTests(ITestOutputHelper output)
    {
        TestVnasData.EnsureInitialized();
        _output = output;
    }

    /// <summary>
    /// SFO's six alley: a B738 off D15 pushed to spot 6B, and 30 s later an E75L at the 28L bar on T cleared up T6A to E9,
    /// passing the push a lane over, until both are at rest.
    /// </summary>
    [Fact]
    public void SfoSixAlley_PushOnTheOtherLane_MatchesGolden()
    {
        if (PinnedSfoGround() is not { } ground)
        {
            return;
        }

        AircraftState pusher = SfoGroundHarness.SpawnParked(ground, "PSH1", "B738", "D15");
        AircraftState arrival = SfoGroundHarness.SpawnAtHoldShort(ground, "ARR1", "E75L", ("28L", "T", "B"));
        var trace = new GroundTrace(ground.Engine, "PSH1", "ARR1");
        Send(ground.Engine, "PSH1", "PUSH $6B");
        trace.Tick(30, null);
        Send(ground.Engine, "ARR1", "TAXI T A T6A @E9");
        trace.Tick(ChoreographyBudgetSeconds, () => BothAtRest(pusher, arrival));
        GroundTraceGolden.AssertMatches("sfo-six-alley-push-on-the-other-lane", trace.Text, _output);
    }

    /// <summary>
    /// SFO's six alley: a B738 off E6 pushed to spot 6B across the lane an E75L cleared from the 28L bar up T6A to E9 in the same
    /// second taxis through, until both are at rest.
    /// </summary>
    [Fact]
    public void SfoSixAlley_ArrivalAheadOfThePush_MatchesGolden()
    {
        if (PinnedSfoGround() is not { } ground)
        {
            return;
        }

        AircraftState pusher = SfoGroundHarness.SpawnParked(ground, "PSH1", "B738", "E6");
        AircraftState arrival = SfoGroundHarness.SpawnAtHoldShort(ground, "ARR1", "E75L", ("28L", "T", "B"));
        var trace = new GroundTrace(ground.Engine, "PSH1", "ARR1");
        Send(ground.Engine, "PSH1", "PUSH $6B");
        Send(ground.Engine, "ARR1", "TAXI T A T6A @E9");
        trace.Tick(ChoreographyBudgetSeconds, () => BothAtRest(pusher, arrival));
        GroundTraceGolden.AssertMatches("sfo-six-alley-arrival-ahead-of-push", trace.Text, _output);
    }

    /// <summary>SFO's five alley: a B738 off D3 pushed to spot 5A and an E75L off C9 to 5B in the same second, until both hold after.</summary>
    [Fact]
    public void SfoFiveAlley_SimultaneousPushes_MatchesGolden()
    {
        if (PinnedSfoGround() is not { } ground)
        {
            return;
        }

        AircraftState north = SfoGroundHarness.SpawnParked(ground, "PSH5A", "B738", "D3");
        AircraftState south = SfoGroundHarness.SpawnParked(ground, "PSH5B", "E75L", "C9");
        var trace = new GroundTrace(ground.Engine, "PSH5A", "PSH5B");
        Send(ground.Engine, "PSH5A", "PUSH $5A");
        Send(ground.Engine, "PSH5B", "PUSH $5B");
        trace.Tick(
            PushBudgetSeconds,
            () => (north.Phases?.CurrentPhase is HoldingAfterPushbackPhase) && (south.Phases?.CurrentPhase is HoldingAfterPushbackPhase)
        );
        GroundTraceGolden.AssertMatches("sfo-five-alley-simultaneous-pushes", trace.Text, _output);
    }

    /// <summary>
    /// Bare PUSHes off SFO's F6 and F7 in the same second, each its stand's usual type, until F7 holds after its push and F6 rests
    /// held in its own; then F7 is cleared TAXI A for 60 s, then F6 too, until both have gone 100 ft.
    /// </summary>
    [Fact]
    public void SfoF6F7_SimultaneousPushesThenTaxis_MatchesGolden()
    {
        if (PinnedSfoGround() is not { } ground)
        {
            return;
        }

        AircraftState first = AtStand(ground, "UAL301", "F6");
        AircraftState second = AtStand(ground, "UAL302", "F7");
        var trace = new GroundTrace(ground.Engine, "UAL301", "UAL302");
        Send(ground.Engine, "UAL301", "PUSH");
        Send(ground.Engine, "UAL302", "PUSH");
        bool held = trace.Tick(
            PushBudgetSeconds,
            () =>
                (second.Phases?.CurrentPhase is HoldingAfterPushbackPhase)
                && (first.Phases?.CurrentPhase is PushbackPhase)
                && (first.GroundSpeed <= TugReleasePhase.AtRestKts)
                && (first.Ground.SpeedLimit is <= 0.0)
                && (first.Ground.TowPushHold is { Announced: true })
        );
        Assert.True(held, "F6 never came to rest held in its push while F7 holds after its own");
        Send(ground.Engine, "UAL302", "TAXI A");
        trace.Tick(60, null);
        Send(ground.Engine, "UAL301", "TAXI A");
        LatLon firstFrom = first.Position;
        LatLon secondFrom = second.Position;
        trace.Tick(120, () => (FeetBetween(firstFrom, first.Position) >= 100.0) && (FeetBetween(secondFrom, second.Position) >= 100.0));
        GroundTraceGolden.AssertMatches("sfo-f6-f7-simultaneous-pushes-then-taxis", trace.Text, _output);
    }

    /// <summary>
    /// A B738 bare PUSH off KOAK gate 25; once it is 30 ft off its stand a B738 holding after its own push is placed tail to tail
    /// with where the push ends unblocked, its outline 10 ft inside the pair's floor of that end, and the push runs until it is over.
    /// </summary>
    [Fact]
    public void OakGate25_PushHeldNearItsEndByAFinishedPush_MatchesGolden()
    {
        if (OakPushEnd() is not { } end)
        {
            return;
        }

        if (OakWithPusher() is not (SfoGround ground, AircraftState pusher))
        {
            return;
        }

        var trace = new GroundTrace(ground.Engine, OakPusher, OakBlocker);
        LatLon start = pusher.Position;
        Send(ground.Engine, OakPusher, "PUSH");
        Assert.True(trace.Tick(PushBudgetSeconds, () => FeetBetween(start, pusher.Position) >= 30.0), "the push never came 30 ft off gate 25");
        SpawnRestingAfterPush(ground, OakBlocker, BlockerPoseInsideTheFloor(pusher, end));
        trace.Tick(PushBudgetSeconds, () => pusher.Phases?.CurrentPhase is not PushbackPhase);
        GroundTraceGolden.AssertMatches("oak-gate-25-push-held-near-its-end", trace.Text, _output);
    }

    /// <summary>The KOAK S1 practical-exam recording replayed to 95 s, then second by second to 130 s over the U/W merge.</summary>
    [Fact]
    public void OakS1_ConvergingOnU_MatchesGolden()
    {
        SessionRecording? recording = RecordingLoader.Load(S1Recording);
        if ((recording is null) || (TestVnasData.NavigationDb is null))
        {
            return;
        }

        SimLogBuilder.CreateForTest(_output).InitializeSimLog();
        var engine = new SimulationEngine(new TestAirportGroundData(), PushPlanStore.CreateShipped());
        engine.Replay(recording, 95);
        var trace = new GroundTrace(engine, "SWA863", "NKS743");
        for (int t = 96; t <= 130; t++)
        {
            engine.ReplayOneSecond();
            trace.Record();
        }

        GroundTraceGolden.AssertMatches("oak-s1-converging-on-u", trace.Text, _output);
    }

    /// <summary>The SFO ground harness with its scenario anchored to <see cref="PinnedSessionStartUtc"/>; null when SFO is missing.</summary>
    private SfoGround? PinnedSfoGround()
    {
        if (SfoGroundHarness.Build(_output, AutoCrossRunwayMode.Off) is not { } ground)
        {
            return null;
        }

        ground.Engine.Scenario!.SessionStartUtc = PinnedSessionStartUtc;
        return ground;
    }

    private void Send(SimulationEngine engine, string callsign, string command)
    {
        CommandResult result = engine.SendCommand(callsign, command);
        _output.WriteLine($"{callsign} {command}: {result.Success} \"{result.Message}\"");
        Assert.True(result.Success, result.Message);
    }

    private static bool BothAtRest(AircraftState pusher, AircraftState arrival) =>
        (pusher.Phases?.CurrentPhase is HoldingAfterPushbackPhase) && (arrival.Phases?.CurrentPhase is AtParkingPhase);

    private static AircraftState AtStand(SfoGround ground, string callsign, string stand)
    {
        string type = RealStandTypes.MostCommon("KSFO", stand) ?? throw new InvalidOperationException($"no stand type for {stand}");
        AircraftState aircraft = SfoGroundHarness.SpawnParked(ground, callsign, type, stand);
        aircraft.Ground.ParkingSpot = stand;
        return aircraft;
    }

    /// <summary>Where a bare PUSH off KOAK gate 25 ends with nothing about, and its nose there; null when the layout is missing.</summary>
    private PushbackPose? OakPushEnd()
    {
        if (OakWithPusher() is not (SfoGround ground, AircraftState pusher))
        {
            return null;
        }

        Send(ground.Engine, OakPusher, "PUSH");
        int done = SfoGroundHarness.TickUntil(ground.Engine, () => pusher.Phases?.CurrentPhase is HoldingAfterPushbackPhase, PushBudgetSeconds, null);
        Assert.True(done > 0, "the unblocked push off gate 25 never finished");
        return new PushbackPose(pusher.Position, pusher.TrueHeading.Degrees);
    }

    /// <summary>A fresh KOAK world with a B738 parked on gate 25; null when the layout is missing.</summary>
    private (SfoGround Ground, AircraftState Pusher)? OakWithPusher()
    {
        var groundData = new TestAirportGroundData();
        if ((TestVnasData.NavigationDb is null) || (groundData.GetLayout("OAK") is not { } layout))
        {
            return null;
        }

        SimLogBuilder.CreateForTest(_output).InitializeSimLog();
        var engine = new SimulationEngine(groundData, PushPlanStore.CreateShipped())
        {
            Scenario = new SimScenarioState
            {
                ScenarioId = "test-oak-ground-trace",
                ScenarioName = "OAK ground trace",
                RngSeed = 42,
                SessionStartUtc = PinnedSessionStartUtc,
                OriginalScenarioJson = "{}",
                PrimaryAirportId = "OAK",
                AutoCrossRunwayMode = AutoCrossRunwayMode.Off,
            },
        };
        var ground = new SfoGround(engine, layout);
        AircraftState pusher = SfoGroundHarness.SpawnParked(ground, OakPusher, "B738", "25");
        pusher.Ground.ParkingSpot = "25";
        return (ground, pusher);
    }

    /// <summary>A B738 pose tail to tail with <paramref name="end"/>, its outline 10 ft inside the pair's floor of the push there.</summary>
    private static PushbackPose BlockerPoseInsideTheFloor(AircraftState pusher, PushbackPose end)
    {
        var footprint = AircraftFootprint.FromType("B738");
        TugRowAnchor anchor = pusher.Ground.TowRowAnchor ?? throw new InvalidOperationException("the tow has no row anchor");
        var tail = new TrueHeading(end.NoseTrueDeg + 180.0);
        PushbackPose At(double d) => new(GeoMath.ProjectPoint(end.Position, tail, d / GeoMath.FeetPerNm), tail.Degrees);
        double d = 100.0;
        for (int i = 0; i < 10; i++)
        {
            double floorFt = GroundOutlineSweep.TowStartFloorFt(anchor, footprint, At(d), footprint);
            d += (floorFt - 10.0) - GroundOutline.ClearanceBetween(end, footprint, false, At(d), footprint);
        }

        return At(d);
    }

    private static void SpawnRestingAfterPush(SfoGround ground, string callsign, PushbackPose pose)
    {
        var aircraft = new AircraftState
        {
            Callsign = callsign,
            AircraftType = "B738",
            Position = pose.Position,
            TrueHeading = new TrueHeading(pose.NoseTrueDeg),
            Altitude = 0,
            IndicatedAirspeed = 0,
            IsOnGround = true,
            FlightPlan = new AircraftFlightPlan
            {
                Departure = ground.Layout.AirportId,
                Destination = "KLAX",
                FlightRules = "IFR",
                Altitude = PlannedAltitude.Ifr(30000),
            },
            Phases = new PhaseList(),
        };
        aircraft.Phases.Add(new HoldingAfterPushbackPhase());
        aircraft.Phases.Start(CommandDispatcher.BuildMinimalContext(aircraft, ActiveRunways.Empty, ground.Layout));
        aircraft.Ground.Layout = ground.Layout;
        ground.Engine.World.AddAircraft(aircraft);
    }

    private static double FeetBetween(LatLon a, LatLon b) => GeoMath.DistanceNm(a, b) * GeoMath.FeetPerNm;
}
