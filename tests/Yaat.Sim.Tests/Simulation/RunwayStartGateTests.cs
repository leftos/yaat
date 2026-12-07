using System.Text.Json;
using Xunit;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Data.Airport.Precompute;
using Yaat.Sim.Phases.Ground;
using Yaat.Sim.Phases.Tower;
using Yaat.Sim.Simulation;
using Yaat.Sim.Simulation.Snapshots;

namespace Yaat.Sim.Tests.Simulation;

/// <summary>
/// A due runway start (an aircraft spawning lined up on its runway) waits in the delayed queue while its runway is occupied,
/// one runway start per runway per tick, and spawns once the runway is clear; its preset CTO then runs as it always did. The
/// same rule holds for a runway start at scenario load: a second one on an occupied runway is queued until the runway clears.
/// SJC 30R/30L (12L is 30R's other end) on the committed navdata and layout.
/// </summary>
[Collection("NavDbMutator")]
public class RunwayStartGateTests
{
    private const string Cto = """{ "id": "p0", "command": "CTO", "timeOffset": 0 }""";

    /// <summary>A CTO 30 s after spawn: a held departure's timed preset waits for its release.</summary>
    private const string TimedCto = """{ "id": "p0", "command": "CTO", "timeOffset": 30 }""";

    public RunwayStartGateTests()
    {
        TestVnasData.EnsureInitialized();
    }

    [Fact]
    public void SecondStartOnALinedUpRunway_WaitsUntilTheFirstIsAirborne()
    {
        SimulationEngine engine = Load(Scenario(Start("SWA1", 50), Start("SWA2", 110)));

        TickTo(engine, 115);

        Assert.Contains(engine.Scenario!.DelayedQueue, d => d.Aircraft.State.Callsign == "SWA2");
        AircraftState swa1 = engine.FindAircraft("SWA1") ?? throw new InvalidOperationException("SWA1 did not spawn");
        Assert.IsType<LinedUpAndWaitingPhase>(swa1.Phases!.CurrentPhase);
        Assert.Null(engine.FindAircraft("SWA2"));

        Assert.True(engine.SendCommand("SWA1", "CTO").Success);
        Assert.True(TickUntil(engine, () => engine.FindAircraft("SWA2") is not null, 240) > 0, "SWA2 never spawned");

        AircraftState swa2 = engine.FindAircraft("SWA2")!;
        Assert.False(swa1.IsOnGround, "SWA2 spawned while SWA1 was still on the runway");
        Assert.True(swa2.SpawnedAtSeconds > 115);
    }

    [Fact]
    public void SecondStartDueWhileTheFirstRolls_SpawnsAfterLiftoff_AndItsCtoIsNotRefused()
    {
        SimulationEngine engine = Load(
            Scenario(Start("SWA1", 50, """{ "id": "p0", "command": "CTO", "timeOffset": 55 }"""), Start("SWA2", 110, Cto)),
            autoReject: true
        );
        List<string> terminal = Terminal(engine);

        TickTo(engine, 111);
        AircraftState swa1 = engine.FindAircraft("SWA1") ?? throw new InvalidOperationException("SWA1 did not spawn");
        Assert.IsType<TakeoffPhase>(swa1.Phases!.CurrentPhase);
        Assert.True(swa1.IsOnGround, "SWA1 should still be rolling when SWA2 is due");

        Assert.True(TickUntil(engine, () => engine.FindAircraft("SWA2") is not null, 240) > 0, "SWA2 never spawned");
        Assert.False(swa1.IsOnGround, "SWA2 spawned before SWA1 lifted off");
        TickTo(engine, 400);

        AircraftState swa2 = engine.FindAircraft("SWA2")!;
        Assert.IsNotType<HoldingInPositionPhase>(swa2.Phases!.CurrentPhase);
        Assert.DoesNotContain(terminal, t => t.Contains("traffic on the runway", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void FourHeldStartsReleasedByHfroff_EachSpawnsOnItsOwnTick_AndNoneIsRefused()
    {
        string[] callsigns = ["SWA1", "SWA2", "SWA3", "SWA4"];
        SimulationEngine engine = Load(
            Scenario(Start("SWA1", 50, TimedCto), Start("SWA2", 55, TimedCto), Start("SWA3", 60, TimedCto), Start("SWA4", 65, TimedCto)),
            autoReject: true
        );
        List<string> terminal = Terminal(engine);
        engine.TickOneSecond();
        Assert.True(HeldReleaseService.Arm(engine.Scenario!, engine.World, "SJC").Success);
        var spawnedAt = new Dictionary<string, double>();

        for (int t = (int)engine.Scenario!.ElapsedSeconds; t < 1200; t++)
        {
            if (t == 675)
            {
                Assert.True(HeldReleaseService.Disarm(engine.Scenario!, engine.World, "SJC", null).Success);
            }

            engine.TickOneSecond();
            foreach (AircraftState ac in engine.World.GetSnapshot())
            {
                spawnedAt.TryAdd(ac.Callsign, ac.SpawnedAtSeconds);
            }
        }

        string world = string.Join(", ", engine.World.GetSnapshot().Select(ac => $"{ac.Callsign} {ac.Phases?.CurrentPhase?.GetType().Name}"));
        Assert.All(callsigns, cs => Assert.True(spawnedAt.ContainsKey(cs), $"{cs} never spawned; world: {world}"));
        Assert.Equal(callsigns.Length, callsigns.Select(cs => spawnedAt[cs]).Distinct().Count());
        Assert.DoesNotContain(engine.World.GetSnapshot(), ac => ac.Phases?.CurrentPhase is HoldingInPositionPhase);
        Assert.DoesNotContain(terminal, t => t.Contains("traffic on the runway", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void StartDueWithAnArrivalOnShortFinalToTheSameRunway_WaitsUntilTheArrivalIsClear()
    {
        var groundData = new TestAirportGroundData();
        SimulationEngine engine = Load(Scenario(Arrival("UAL1", "30R", 1.5), Start("SWA1", 2)), groundData: groundData);
        AirportGroundLayout? layout = groundData.GetLayout("SJC");

        TickTo(engine, 3);
        Assert.Contains(engine.Scenario!.DelayedQueue, d => d.Aircraft.State.Callsign == "SWA1");

        Assert.True(TickUntil(engine, () => engine.FindAircraft("SWA1") is not null, 600) > 0, "SWA1 never spawned");
        AircraftState swa1 = engine.FindAircraft("SWA1")!;
        AircraftState? ual1 = engine.FindAircraft("UAL1");
        Assert.True(swa1.SpawnedAtSeconds > 3);
        Assert.True(
            (ual1 is null) || (RunwayOccupancy.Classify(ual1, swa1.Phases!.AssignedRunway!, layout) is null),
            "SWA1 spawned while UAL1 still used the runway"
        );
    }

    [Fact]
    public void StartDueWithAnArrivalOnShortFinalToTheParallel_SpawnsOnTime()
    {
        SimulationEngine engine = Load(Scenario(Arrival("UAL1", "30L", 1.5), Start("SWA1", 2)));

        TickTo(engine, 3);

        AircraftState swa1 = engine.FindAircraft("SWA1") ?? throw new InvalidOperationException("SWA1 did not spawn on time");
        Assert.Equal(2, swa1.SpawnedAtSeconds);
        Assert.False(engine.FindAircraft("UAL1")!.IsOnGround, "UAL1 should still be on final");
    }

    [Fact]
    public void StartDueWhileAnArrivalRollsOutOnTheOtherEnd_Waits()
    {
        SimulationEngine engine = Load(Scenario(Arrival("UAL1", "12L", 1.0), Start("SWA1", 300)));
        Assert.True(TickUntil(engine, () => engine.FindAircraft("UAL1")!.IsOnGround, 120) > 0, "UAL1 never touched down");
        AircraftState ual1 = engine.FindAircraft("UAL1")!;
        DelayedSpawn entry = engine.Scenario!.DelayedQueue.Single(d => d.Aircraft.State.Callsign == "SWA1");
        entry.SpawnAtSeconds = (int)engine.Scenario!.ElapsedSeconds + 1;

        TickTo(engine, entry.SpawnAtSeconds + 1);

        Assert.True(ual1.IsOnGround);
        Assert.IsType<LandingPhase>(ual1.Phases!.CurrentPhase);
        Assert.Null(engine.FindAircraft("SWA1"));
        Assert.Contains(engine.Scenario!.DelayedQueue, d => d.Aircraft.State.Callsign == "SWA1");
    }

    [Fact]
    public void StartsDueOnBothParallelsTheSameTick_BothSpawn()
    {
        SimulationEngine engine = Load(Scenario(Start("SWA1", 50), Start("SWA2", 50, runway: "30L")));

        TickTo(engine, 51);

        Assert.Equal(50, (engine.FindAircraft("SWA1") ?? throw new InvalidOperationException("SWA1 did not spawn")).SpawnedAtSeconds);
        Assert.Equal(50, (engine.FindAircraft("SWA2") ?? throw new InvalidOperationException("SWA2 did not spawn")).SpawnedAtSeconds);
    }

    [Fact]
    public void StartOnAnEmptyRunway_SpawnsAtItsTime()
    {
        SimulationEngine engine = Load(Scenario(Start("SWA1", 50)));

        TickTo(engine, 51);

        Assert.Equal(50, (engine.FindAircraft("SWA1") ?? throw new InvalidOperationException("SWA1 did not spawn")).SpawnedAtSeconds);
    }

    [Fact]
    public void TwoStartsAtLoadOnOneRunway_TheSecondIsQueuedUntilTheFirstIsAirborne()
    {
        SimulationEngine engine = Load(Scenario(Start("SWA1", 0), Start("SWA2", 0)));

        AircraftState swa1 = engine.FindAircraft("SWA1") ?? throw new InvalidOperationException("SWA1 not in the world at load");
        Assert.Null(engine.FindAircraft("SWA2"));
        Assert.Contains(engine.Scenario!.DelayedQueue, d => d.Aircraft.State.Callsign == "SWA2");

        TickTo(engine, 10);
        Assert.Null(engine.FindAircraft("SWA2"));
        Assert.True(engine.SendCommand("SWA1", "CTO").Success);
        Assert.True(TickUntil(engine, () => engine.FindAircraft("SWA2") is not null, 240) > 0, "SWA2 never spawned");
        Assert.False(swa1.IsOnGround, "SWA2 spawned while SWA1 was still on the runway");
    }

    [Fact]
    public void StartListedBeforeAShortFinalArrivalAtLoad_IsQueued()
    {
        SimulationEngine engine = Load(Scenario(Start("SWA1", 0), Arrival("UAL1", "30R", 1.5)));

        Assert.NotNull(engine.FindAircraft("UAL1"));
        Assert.Null(engine.FindAircraft("SWA1"));
        Assert.Contains(engine.Scenario!.DelayedQueue, d => d.Aircraft.State.Callsign == "SWA1");
    }

    [Fact]
    public void StartListedBeforeANonStartAtLoad_NoConflict_KeepsTheScenarioOrder()
    {
        SimulationEngine engine = Load(Scenario(Start("SWA1", 0), Arrival("UAL1", "30L", 1.5)));

        Assert.Equal(["SWA1", "UAL1"], engine.World.GetSnapshot().Select(ac => ac.Callsign));
        Assert.Empty(engine.Scenario!.DelayedQueue);
    }

    [Fact]
    public void SnapshotTakenWhileAStartWaits_RestoresTheWaitingEntry_AndItSpawnsOnTheSameTick()
    {
        SimulationEngine engine = Load(Scenario(Start("SWA1", 50), Start("SWA2", 110)));
        TickTo(engine, 115);
        Assert.Contains(engine.Scenario!.DelayedQueue, d => d.Aircraft.State.Callsign == "SWA2");
        string capture = JsonSerializer.Serialize(engine.CaptureSnapshot(), RecordingJsonOptions.Default);

        double straight = RunToSecondSpawn(engine);
        engine.RestoreFromSnapshot(JsonSerializer.Deserialize<StateSnapshotDto>(capture, RecordingJsonOptions.Default)!);
        Assert.Contains(engine.Scenario!.DelayedQueue, d => d.Aircraft.State.Callsign == "SWA2");
        Assert.Null(engine.FindAircraft("SWA2"));
        double restored = RunToSecondSpawn(engine);

        Assert.Equal(straight, restored);
    }

    private static double RunToSecondSpawn(SimulationEngine engine)
    {
        TickTo(engine, 120);
        Assert.True(engine.SendCommand("SWA1", "CTO").Success);
        Assert.True(TickUntil(engine, () => engine.FindAircraft("SWA2") is not null, 240) > 0, "SWA2 never spawned");
        return engine.FindAircraft("SWA2")!.SpawnedAtSeconds;
    }

    private static SimulationEngine Load(string json, bool autoReject = false, TestAirportGroundData? groundData = null)
    {
        groundData ??= new TestAirportGroundData();
        Assert.NotNull(groundData.GetLayout("SJC"));
        var engine = new SimulationEngine(groundData, PushPlanStore.CreateShipped());
        List<string> warnings = engine.LoadScenario(json, 42, MagneticDeclination.EvaluationDateUtc);
        Assert.DoesNotContain(warnings, w => w.Contains("error", StringComparison.OrdinalIgnoreCase));
        engine.Scenario!.AutoRejectTakeoffOnOccupiedRunway = autoReject;
        return engine;
    }

    private static List<string> Terminal(SimulationEngine engine)
    {
        var lines = new List<string>();
        engine.TerminalEntryEmitted += e => lines.Add($"{e.Callsign} {e.Message}");
        return lines;
    }

    private static void TickTo(SimulationEngine engine, double seconds)
    {
        while (engine.Scenario!.ElapsedSeconds < seconds)
        {
            engine.TickOneSecond();
        }
    }

    private static int TickUntil(SimulationEngine engine, Func<bool> done, int maxSeconds)
    {
        for (int i = 1; i <= maxSeconds; i++)
        {
            engine.TickOneSecond();
            if (done())
            {
                return i;
            }
        }

        return -1;
    }

    private static string Start(string cs, int delay, string presets = "", string runway = "30R") =>
        $$"""
            { "id": "{{cs}}", "aircraftId": "{{cs}}", "aircraftType": "B738", "transponderMode": "C",
              "startingConditions": { "type": "OnRunway", "runway": "{{runway}}" },
              "flightplan": { "rules": "IFR", "departure": "KSJC", "destination": "KLAX", "cruiseAltitude": 35000, "cruiseSpeed": 450,
                              "route": "", "remarks": "", "aircraftType": "B738" },
              "presetCommands": [{{presets}}], "spawnDelay": {{delay}} }
            """;

    private static string Arrival(string cs, string runway, double distanceNm) =>
        $$"""
            { "id": "{{cs}}", "aircraftId": "{{cs}}", "aircraftType": "B738", "transponderMode": "C", "airportId": "KSJC",
              "startingConditions": { "type": "OnFinal", "runway": "{{runway}}", "distanceFromRunway": {{distanceNm.ToString(
                System.Globalization.CultureInfo.InvariantCulture
            )}} },
              "flightplan": { "rules": "IFR", "departure": "KLAX", "destination": "KSJC", "cruiseAltitude": 35000, "cruiseSpeed": 450,
                              "route": "", "remarks": "", "aircraftType": "B738" },
              "presetCommands": [{ "id": "p0", "command": "CLAND", "timeOffset": 0 }], "spawnDelay": 0 }
            """;

    private static string Scenario(params string[] aircraft) =>
        $$"""
            { "id": "runway-start-gate", "name": "Runway start gate", "artccId": "ZOA", "primaryAirportId": "SJC",
              "aircraft": [ {{string.Join(", ", aircraft)}} ] }
            """;
}
