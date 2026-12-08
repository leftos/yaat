using System.Text.Json;
using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.Data.Airport.Precompute;
using Yaat.Sim.LiveTraffic;
using Yaat.Sim.Simulation;
using Yaat.Sim.Simulation.Snapshots;

namespace Yaat.Sim.Tests.LiveTraffic;

/// <summary>
/// A live shadow's flight rules follow the feed's latest word (<see cref="LiveTrafficSample.FlightRules"/>): VFR, IFR or
/// Unknown, the filed altitude re-kinded with them (only the VFR kind draws a VFR marker), until a controller amends
/// them in the room; that amendment sticks, across a snapshot too. A recorded sample replays to the same rules.
/// </summary>
public class LiveTrafficFlightRulesTests(ITestOutputHelper output)
{
    private const string BundlePath = "TestData/66fd6538542e.zip";
    private const string Callsign = "N123AB";
    private static readonly LatLon Origin = new(37.0, -122.0);

    private static LiveTrafficSample Sample(double observedAt, string? flightRules) =>
        new(observedAt, Origin.Lat, Origin.Lon, 4_500, 110, 90, 0, LiveTrafficSource.Stars, 4521) { FlightRules = flightRules };

    private static SimulationEngine BareEngine()
    {
        TestVnasData.EnsureInitialized();
        return new SimulationEngine(new TestAirportGroundData(), PushPlanStore.CreateShipped())
        {
            Scenario = new SimScenarioState
            {
                ScenarioId = "test",
                ScenarioName = "Test",
                RngSeed = 1,
                OriginalScenarioJson = "{}",
                LiveTrafficEnabled = true,
            },
        };
    }

    private static AircraftSnapshotDto SpawnState(string rules, PlannedAltitude altitude) =>
        LiveTrafficKinematics
            .CreateShadow(
                Callsign,
                "C172",
                Sample(1, rules),
                new AircraftFlightPlan
                {
                    HasFlightPlan = true,
                    FlightRules = rules,
                    Altitude = altitude,
                }
            )
            .ToSnapshot();

    private static AircraftState SpawnAtOne(SimulationEngine engine, string rules, PlannedAltitude altitude)
    {
        engine.Scenario!.ElapsedSeconds = 1;
        Assert.True(engine.ApplyLiveTrafficSample(Callsign, Sample(1, rules), SpawnState(rules, altitude)));
        return engine.World.FindAircraft(Callsign)!;
    }

    private static AircraftState ApplyAt(SimulationEngine engine, int second, string? rules)
    {
        engine.Scenario!.ElapsedSeconds = second;
        Assert.True(engine.ApplyLiveTrafficSample(Callsign, Sample(second, rules), null));
        return engine.World.FindAircraft(Callsign)!;
    }

    private static void AmendToIfr(SimulationEngine engine)
    {
        CommandResult amended = engine.AmendFlightPlan(Callsign, new FlightPlanAmendment(ClearBeaconCode: false, FlightRules: "IFR"));
        Assert.True(amended.Success, amended.Message);
    }

    [Fact]
    public void VfrSample_OnAnUnknownShadow_MakesItVfr_WithAVfrFiledAltitude()
    {
        SimulationEngine engine = BareEngine();
        SpawnAtOne(engine, AircraftFlightPlan.UnknownRules, PlannedAltitude.Ifr(4_500));

        AircraftState shadow = ApplyAt(engine, 2, "VFR");

        Assert.Equal("VFR", shadow.FlightPlan.FlightRules);
        Assert.Equal(PlannedAltitude.Vfr(4_500), shadow.FlightPlan.Altitude);
    }

    [Fact]
    public void VfrSample_OnAnUnknownShadow_KeepsTheEramAssignedAltitude()
    {
        SimulationEngine engine = BareEngine();
        SpawnAtOne(engine, AircraftFlightPlan.UnknownRules, PlannedAltitude.Ifr(4_500)).FlightPlan.AssignEramAltitude(9_000);

        AircraftState shadow = ApplyAt(engine, 2, "VFR");

        Assert.Equal(PlannedAltitude.Vfr(4_500), shadow.FlightPlan.Altitude);
        Assert.Equal(9_000, shadow.FlightPlan.EramAssignedAltitudeFeet);
    }

    [Fact]
    public void UnknownSample_OnAVfrShadow_MakesItUnknown_WithAPlainFiledAltitude()
    {
        SimulationEngine engine = BareEngine();
        SpawnAtOne(engine, "VFR", PlannedAltitude.Vfr(4_500));

        AircraftState shadow = ApplyAt(engine, 2, AircraftFlightPlan.UnknownRules);

        Assert.Equal(AircraftFlightPlan.UnknownRules, shadow.FlightPlan.FlightRules);
        Assert.Equal(PlannedAltitude.Ifr(4_500), shadow.FlightPlan.Altitude);
    }

    [Fact]
    public void SampleWithoutRules_LeavesTheRulesAndAltitude()
    {
        SimulationEngine engine = BareEngine();
        SpawnAtOne(engine, "VFR", PlannedAltitude.Vfr(4_500));

        AircraftState shadow = ApplyAt(engine, 2, null);

        Assert.Equal("VFR", shadow.FlightPlan.FlightRules);
        Assert.Equal(PlannedAltitude.Vfr(4_500), shadow.FlightPlan.Altitude);
    }

    [Fact]
    public void AmendedRules_StickAgainstTheFeed()
    {
        SimulationEngine engine = BareEngine();
        SpawnAtOne(engine, AircraftFlightPlan.UnknownRules, PlannedAltitude.Ifr(4_500));
        AmendToIfr(engine);

        AircraftState shadow = ApplyAt(engine, 2, "VFR");

        Assert.True(shadow.LiveTraffic!.FlightRulesAmended);
        Assert.Equal("IFR", shadow.FlightPlan.FlightRules);
    }

    [Fact]
    public void AmendedRules_StickAcrossASnapshotRestore()
    {
        SimulationEngine engine = BareEngine();
        SpawnAtOne(engine, AircraftFlightPlan.UnknownRules, PlannedAltitude.Ifr(4_500));
        AmendToIfr(engine);

        StateSnapshotDto snapshot = engine.CaptureSnapshot();
        StateSnapshotDto reread = JsonSerializer.Deserialize<StateSnapshotDto>(JsonSerializer.Serialize(snapshot))!;
        SimulationEngine restored = BareEngine();
        restored.RestoreFromSnapshot(reread);
        Assert.True(restored.World.FindAircraft(Callsign)!.LiveTraffic!.FlightRulesAmended);

        AircraftState shadow = ApplyAt(restored, 2, "VFR");

        Assert.Equal("IFR", shadow.FlightPlan.FlightRules);
    }

    [Fact]
    public void RecordedRulesSample_ReplaysToTheLiveRules()
    {
        SessionRecording? baseline = RecordingLoader.Load(BundlePath);
        if (baseline is null)
        {
            output.WriteLine($"Skipped: {BundlePath} not present");
            return;
        }

        TestVnasData.EnsureInitialized();
        var live = new SimulationEngine(new TestAirportGroundData(), PushPlanStore.CreateShipped());
        live.Replay(WithActions(baseline, [], 0), 0);
        LiveSecond(
            live,
            1,
            () =>
                live.ApplyLiveTrafficSample(
                    Callsign,
                    Sample(1, AircraftFlightPlan.UnknownRules),
                    SpawnState(AircraftFlightPlan.UnknownRules, PlannedAltitude.Ifr(4_500))
                )
        );
        LiveSecond(live, 2, null);
        LiveSecond(live, 3, () => live.ApplyLiveTrafficSample(Callsign, Sample(3, "VFR"), null));
        AircraftFlightPlan livePlan = live.World.FindAircraft(Callsign)!.FlightPlan;
        Assert.Equal("VFR", livePlan.FlightRules);

        var replay = new SimulationEngine(new TestAirportGroundData(), PushPlanStore.CreateShipped());
        replay.Replay(WithActions(baseline, [.. live.Scenario!.ActionLog], 6), 4);

        AircraftFlightPlan replayed = replay.World.FindAircraft(Callsign)!.FlightPlan;
        Assert.Equal(livePlan.FlightRules, replayed.FlightRules);
        Assert.Equal(livePlan.Altitude, replayed.Altitude);
    }

    [Fact]
    public void IfrSample_OnAnUnknownShadow_MakesItIfr_WithAPlainFiledAltitude()
    {
        SimulationEngine engine = BareEngine();
        SpawnAtOne(engine, AircraftFlightPlan.UnknownRules, PlannedAltitude.Ifr(4_500));

        AircraftState shadow = ApplyAt(engine, 2, "IFR");

        Assert.Equal("IFR", shadow.FlightPlan.FlightRules);
        Assert.Equal(PlannedAltitude.Ifr(4_500), shadow.FlightPlan.Altitude);
    }

    private static PlannedAltitude AltitudeOfKind(string kind) =>
        kind switch
        {
            "otp" => PlannedAltitude.Otp(9_000),
            "block" => PlannedAltitude.Block(4_000, 6_000),
            _ => PlannedAltitude.None,
        };

    [Theory]
    [InlineData("otp")]
    [InlineData("block")]
    [InlineData("none")]
    public void VfrSample_LeavesAVfrOnTopBlockOrAbsentAltitudeAlone(string kind)
    {
        SimulationEngine engine = BareEngine();
        SpawnAtOne(engine, AircraftFlightPlan.UnknownRules, AltitudeOfKind(kind));

        AircraftState shadow = ApplyAt(engine, 2, "VFR");

        Assert.Equal("VFR", shadow.FlightPlan.FlightRules);
        Assert.Equal(AltitudeOfKind(kind), shadow.FlightPlan.Altitude);
    }

    [Fact]
    public void AnAmendmentCarryingTheCurrentRules_DoesNotStick()
    {
        SimulationEngine engine = BareEngine();
        SpawnAtOne(engine, "VFR", PlannedAltitude.Vfr(4_500));
        CommandResult amended = engine.AmendFlightPlan(Callsign, new FlightPlanAmendment(ClearBeaconCode: false, FlightRules: "VFR"));
        Assert.True(amended.Success, amended.Message);
        Assert.False(engine.World.FindAircraft(Callsign)!.LiveTraffic!.FlightRulesAmended);

        AircraftState shadow = ApplyAt(engine, 2, "IFR");

        Assert.Equal("IFR", shadow.FlightPlan.FlightRules);
        Assert.Equal(PlannedAltitude.Ifr(4_500), shadow.FlightPlan.Altitude);
    }

    [Fact]
    public void RecordedAmendment_ReplaysAsSticky()
    {
        SessionRecording? baseline = RecordingLoader.Load(BundlePath);
        if (baseline is null)
        {
            output.WriteLine($"Skipped: {BundlePath} not present");
            return;
        }

        TestVnasData.EnsureInitialized();
        var live = new SimulationEngine(new TestAirportGroundData(), PushPlanStore.CreateShipped());
        live.Replay(WithActions(baseline, [], 0), 0);
        string unknown = AircraftFlightPlan.UnknownRules;
        LiveSecond(live, 1, () => live.ApplyLiveTrafficSample(Callsign, Sample(1, unknown), SpawnState(unknown, PlannedAltitude.Ifr(4_500))));
        LiveSecond(
            live,
            2,
            () =>
            {
                var amendment = new FlightPlanAmendment(ClearBeaconCode: false, FlightRules: "IFR");
                Assert.True(live.AmendFlightPlan(Callsign, amendment).Success);
                live.RecordAction(new RecordedAmendFlightPlan(2, Callsign, amendment, null, null));
            }
        );
        LiveSecond(live, 3, () => live.ApplyLiveTrafficSample(Callsign, Sample(3, "VFR"), null));
        Assert.Equal("IFR", live.World.FindAircraft(Callsign)!.FlightPlan.FlightRules);

        var replay = new SimulationEngine(new TestAirportGroundData(), PushPlanStore.CreateShipped());
        replay.Replay(WithActions(baseline, [.. live.Scenario!.ActionLog], 6), 4);

        AircraftState replayed = replay.World.FindAircraft(Callsign)!;
        Assert.Equal("IFR", replayed.FlightPlan.FlightRules);
        Assert.True(replayed.LiveTraffic!.FlightRulesAmended);
    }

    private static SessionRecording WithActions(SessionRecording baseline, List<RecordedAction> actions, double total) =>
        new()
        {
            Version = baseline.Version,
            ScenarioJson = baseline.ScenarioJson,
            RngSeed = baseline.RngSeed,
            WeatherJson = baseline.WeatherJson,
            Actions = actions,
            TotalElapsedSeconds = total,
            ScenarioName = baseline.ScenarioName,
            ScenarioId = baseline.ScenarioId,
            ArtccId = baseline.ArtccId,
        };

    /// <summary>Runs one sim-second the way the server does: samples land in pre-physics of second <paramref name="t"/>.</summary>
    private static void LiveSecond(SimulationEngine engine, int t, Action? prePhysics)
    {
        engine.Scenario!.ElapsedSeconds = t;
        prePhysics?.Invoke();
        engine.TickPrePhysics();
        for (int sub = 0; sub < SimulationEngine.PhysicsSubTickRate; sub++)
        {
            engine.TickPhysics(1.0 / SimulationEngine.PhysicsSubTickRate);
        }

        engine.TickPostPhysics();
    }
}
