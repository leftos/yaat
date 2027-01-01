using System.Text.Json;
using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.Data.Airport.Precompute;
using Yaat.Sim.Data.Vnas;
using Yaat.Sim.LiveTraffic;
using Yaat.Sim.Simulation;
using Yaat.Sim.Simulation.Snapshots;

namespace Yaat.Sim.Tests.Simulation;

/// <summary>
/// The codes a session's pool holds as used. A random draw picks among the free ones, so the list has to be the same live, after a
/// restore from a snapshot and in a replay from zero, or the codes given from there on differ.
/// </summary>
public sealed class BeaconCodesInUseTests
{
    private const int Seed = 4748;
    private const int SecondsAfterTheEvent = 3;
    private const int HangGuardSeconds = 900;
    private const string Filed = "AAL100";
    private const string Other = "UAL200";
    private const string ColdCall = "N655EX";
    private const string Late = "DAL300";
    private const string Lander = "SWA400";
    private static readonly DateTime SessionStartUtc = new(2026, 9, 30, 0, 0, 0, DateTimeKind.Utc);
    private static readonly BeaconFlight ToLax = new(false, "KLAX");

    public BeaconCodesInUseTests()
    {
        TestVnasData.EnsureInitialized();
    }

    /// <summary>One event of a session: the scenario, what is done at the end of second 5, and whether it has happened.</summary>
    private sealed record Event(string ScenarioJson, Action<SimulationEngine> DoAtSecondFive, Func<SimulationEngine, bool> HasHappened);

    private static readonly Dictionary<string, Event> Events = new()
    {
        ["delayed spawn"] = new(Traffic(), Nothing, e => e.FindAircraft(Late) is not null),
        ["ADD accepted"] = new(Traffic(), e => Assert.True(Add(e, "ADD I L J 30 8")), AtSecondFive),
        ["ADD refused"] = new(Traffic(), e => Assert.False(Add(e, "ADD I L J @ZZ99")), AtSecondFive),
        ["filing"] = new(
            Traffic(),
            e => Amend(e, ColdCall, new FlightPlanAmendment(false, "B738", FlightRules: "IFR", Destination: "KLAX")),
            AtSecondFive
        ),
        ["recycle"] = new(Traffic(), e => Recycle(e, Filed), AtSecondFive),
        ["typed code"] = new(Traffic(), e => Amend(e, Filed, Typed(FreeCode(e))), AtSecondFive),
        ["typed code another aircraft has"] = new(Traffic(), e => Amend(e, Filed, Typed(Code(e, Other))), AtSecondFive),
        ["deletion"] = new(Traffic(), e => Delete(e, Filed), AtSecondFive),
        ["deletion of a waiting spawn"] = new(Traffic(), e => Delete(e, Late), AtSecondFive),
        ["arrival removal"] = new(Arrival(), Nothing, e => e.World.GetCompletedAircraft().Any(c => c.Callsign == Lander)),
        ["generator spawn"] = new(Generators(), Nothing, e => SpawnsRecorded(e) == 2),
    };

    public static TheoryData<string> EventNames() => [.. Events.Keys];

    [Theory]
    [MemberData(nameof(EventNames))]
    public void AfterAnEvent_TheUsedCodesAndTheNextDrawsAreTheSameInEveryRun(string name)
    {
        Event testCase = Events[name];
        SimulationEngine live = Load(testCase.ScenarioJson, BeaconAllocation.Banked);
        (string before, int end) = RunLive(live, testCase);
        List<RecordedAction> actions = [.. live.Scenario!.ActionLog];

        SimulationEngine restored = Load(testCase.ScenarioJson, BeaconAllocation.Banked);
        restored.RestoreFromSnapshot(Parse(before));
        restored.FastForwardTo(end, actions);
        SimulationEngine fromZero = NewEngine();
        fromZero.Replay(Recording(testCase.ScenarioJson, actions, end), end);

        List<uint> used = live.BeaconCodePool.UsedCodes;
        Assert.Equal(used, restored.BeaconCodePool.UsedCodes);
        Assert.Equal(used, fromZero.BeaconCodePool.UsedCodes);
        uint[] next = Draw(live, 3);
        Assert.Equal(next, Draw(restored, 3));
        Assert.Equal(next, Draw(fromZero, 3));
    }

    [Fact]
    public void CodeOfAFlightThatHasNotSpawned_StaysUsedAfterARewind()
    {
        string scenario = Scenario("OAK", "", Aircraft(Filed, "KLAX", 0), Aircraft(Late, "KLAX", 600));
        SimulationEngine live = Load(scenario, BeaconAllocation.Banked);
        uint held = live.Scenario!.DelayedQueue.Single().Aircraft.State.Transponder.AssignedCode;
        Assert.InRange(held, 3201u, 3277u);
        Tick(live, 120);
        string snapshot = SnapshotJson(live);
        uint[] next = Draw(live, 5);
        SimulationEngine rewound = Load(scenario, BeaconAllocation.Banked);

        rewound.RestoreFromSnapshot(Parse(snapshot));

        Assert.True(rewound.BeaconCodePool.IsAssigned(held));
        Assert.Equal(next, Draw(rewound, 5));
    }

    [Fact]
    public void TypedCode_IsNeverDrawn_AndTheOneItReplacedIsFreeAgain()
    {
        SimulationEngine engine = Load(Scenario("OAK", "", Aircraft(Filed, "KLAX", 0)), BeaconAllocation.Banked);
        uint replaced = Code(engine, Filed);
        Assert.NotEqual(3215u, replaced);

        Amend(engine, Filed, Typed(3215));

        // The bank 3201-3277 holds 63 codes, so 62 draws take every one that is free.
        uint[] drawn = Draw(engine, 62);
        Assert.All(drawn, code => Assert.InRange(code, 3201u, 3277u));
        Assert.DoesNotContain(3215u, drawn);
        Assert.Contains(replaced, drawn);
    }

    [Fact]
    public void CodeTwoAircraftHave_StaysUsedUntilBothAreGone()
    {
        SimulationEngine engine = Load(Traffic(), BeaconAllocation.Banked);
        uint shared = Code(engine, Other);
        Amend(engine, Filed, Typed(shared));

        Delete(engine, Other);
        Assert.True(engine.BeaconCodePool.IsAssigned(shared));

        Recycle(engine, Filed);
        Delete(engine, Filed);
        Assert.Equal(CodesHeld(engine), engine.BeaconCodePool.UsedCodes);
    }

    [Fact]
    public void SpawnThatReplacesAnAircraftOfItsCallsign_GivesUpTheReplacedOnesCode()
    {
        SimulationEngine engine = Load(Scenario("OAK", "", Aircraft(Filed, "KLAX", 0), Aircraft(Filed, "KLAX", 8)), BeaconAllocation.Banked);
        Assert.Equal(2, engine.BeaconCodePool.UsedCodes.Count);

        Tick(engine, 9);

        Assert.Equal([Code(engine, Filed)], engine.BeaconCodePool.UsedCodes);
    }

    [Fact]
    public void RecycleAfterTwoGeneratorSpawns_GivesTheSameCodeInEveryRun()
    {
        string scenario = Generators();
        SimulationEngine live = Load(scenario, BeaconAllocation.Banked);
        Tick(live, 5);
        Assert.Equal(1, SpawnsRecorded(live));
        string between = SnapshotJson(live);
        Tick(live, 7);
        Assert.Equal(2, SpawnsRecorded(live));
        Recycle(live, Filed);
        List<RecordedAction> actions = [.. live.Scenario!.ActionLog];

        SimulationEngine fromZero = NewEngine();
        fromZero.Replay(Recording(scenario, actions, 12), 12);
        SimulationEngine rewound = Load(scenario, BeaconAllocation.Banked);
        rewound.RestoreFromSnapshot(Parse(between));
        rewound.FastForwardTo(12, actions);

        Assert.InRange(Code(live, Filed), 4201u, 4277u);
        Assert.Equal(Code(live, Filed), Code(fromZero, Filed));
        Assert.Equal(Code(live, Filed), Code(rewound, Filed));
    }

    [Fact]
    public void RecordedSpawnWithAnotherCodeThanTheDraw_KeepsTheRecordedOne()
    {
        string scenario = Generators();
        SimulationEngine live = Load(scenario, BeaconAllocation.Banked);
        Tick(live, 5);
        RecordedAircraftSpawn spawn = live.Scenario!.ActionLog.OfType<RecordedAircraftSpawn>().Single();
        uint drawn = spawn.Aircraft.Transponder.AssignedCode;
        var state = AircraftState.FromSnapshot(spawn.Aircraft, null);
        state.Transponder.AssignedCode = 7777;
        SimulationEngine replay = NewEngine();

        replay.Replay(Recording(scenario, [spawn with { Aircraft = state.ToSnapshot() }], 5), 5);

        Assert.Equal(7777u, Code(replay, spawn.Aircraft.Callsign));
        Assert.True(replay.BeaconCodePool.IsAssigned(7777));
        Assert.False(replay.BeaconCodePool.IsAssigned(drawn));
        Assert.Equal(Draw(live, 3), Draw(replay, 3));
    }

    /// <summary>How a live-traffic shadow gives up the code it squawks.</summary>
    public enum ShadowExit
    {
        Removal,
        SquawkChange,
        RecordedRemoval,
    }

    [Theory]
    [InlineData(BeaconAllocation.Banked, ShadowExit.Removal)]
    [InlineData(BeaconAllocation.Banked, ShadowExit.SquawkChange)]
    [InlineData(BeaconAllocation.Banked, ShadowExit.RecordedRemoval)]
    [InlineData(BeaconAllocation.Sequential, ShadowExit.Removal)]
    [InlineData(BeaconAllocation.Sequential, ShadowExit.SquawkChange)]
    [InlineData(BeaconAllocation.Sequential, ShadowExit.RecordedRemoval)]
    public void CodeASimulatedAircraftHas_GivenUpByAShadow_StaysUsedOnlyAtRandom(BeaconAllocation allocation, ShadowExit exit)
    {
        const string shadow = "N1SHDW";
        SimulationEngine engine = Load(Scenario("OAK", "", Aircraft(Filed, "KLAX", 0)), allocation);
        Amend(engine, Filed, Typed(3210));
        AircraftSnapshotDto spawnState = LiveTrafficKinematics
            .CreateShadow(shadow, "B738", Squawking(0, 3210), new AircraftFlightPlan())
            .ToSnapshot();
        Assert.True(engine.ApplyLiveTrafficSample(shadow, Squawking(0, 3210), spawnState));

        GiveUp(engine, shadow, exit);

        Assert.Equal(allocation == BeaconAllocation.Banked, engine.BeaconCodePool.IsAssigned(3210));
    }

    private static LiveTrafficSample Squawking(double observedAt, uint code) =>
        new(observedAt, 37.0, -122.0, 8_000, 240, 90, 0, LiveTrafficSource.Stars, code);

    private static void GiveUp(SimulationEngine engine, string shadow, ShadowExit exit)
    {
        switch (exit)
        {
            case ShadowExit.Removal:
                Assert.True(engine.RemoveLiveTraffic(shadow, LiveTrafficRemovalReason.Deleted));
                break;
            case ShadowExit.SquawkChange:
                Assert.True(engine.ApplyLiveTrafficSample(shadow, Squawking(5, 3211), null));
                break;
            default:
                engine.ApplyRecordedLiveTrafficRemoval(new RecordedLiveTrafficRemoval(0, shadow, LiveTrafficRemovalReason.Deleted));
                break;
        }
    }

    /// <summary>A session in order keeps its codes only while it forgets typed codes and keeps those of aircraft that left.</summary>
    [Fact]
    public void SequentialSession_KeepsItsListAsItWas_AndOutOfTheSnapshot()
    {
        SimulationEngine engine = Load(Scenario("OAK", "", Aircraft(Filed, "KLAX", 0), Aircraft(Other, "KSFO", 0)), BeaconAllocation.Sequential);

        Amend(engine, Filed, Typed(3));
        Delete(engine, Other);

        Assert.Equal([1u, 2u], engine.BeaconCodePool.UsedCodes);
        Assert.Equal([3u, 4u], Draw(engine, 2));
        Assert.DoesNotContain("\"UsedCodes\"", SnapshotJson(engine), StringComparison.Ordinal);
    }

    private static string Aircraft(string callsign, string destination, int spawnDelay) =>
        Aircraft(
            callsign,
            """{ "type": "Coordinates", "coordinates": { "lat": 37.8, "lon": -122.3 }, "altitude": 5000, "heading": 270, "speed": 250 }""",
            $$"""
            "flightplan": {
              "rules": "IFR", "departure": "KSEA", "destination": "{{destination}}", "cruiseAltitude": 5000, "cruiseSpeed": 250,
              "route": "", "remarks": "", "aircraftType": "B738"
            }, "spawnDelay": {{spawnDelay}}, "presetCommands": []
            """
        );

    private static string Aircraft(string callsign, string startingConditions, string rest) =>
        $$"""
            {
              "id": "{{callsign}}{{rest.Length}}", "aircraftId": "{{callsign}}", "aircraftType": "B738", "transponderMode": "C",
              "startingConditions": {{startingConditions}}, {{rest}}
            }
            """;

    private static string Scenario(string airport, string members, params string[] aircraft) =>
        $$"""
            {
              "name": "Beacon codes in use", "artccId": "ZOA", "primaryAirportId": "{{airport}}", {{members}}
              "aircraft": [ {{string.Join(',', aircraft)}} ]
            }
            """;

    /// <summary>Two filed aircraft, one without a plan, and one that spawns at second 8.</summary>
    private static string Traffic() =>
        Scenario(
            "OAK",
            "",
            Aircraft(Filed, "KLAX", 0),
            Aircraft(Other, "KLAX", 0),
            Aircraft(
                ColdCall,
                """{ "type": "Coordinates", "coordinates": { "lat": 37.5, "lon": -122.0 }, "altitude": 3000, "heading": 90, "speed": 200 }""",
                "\"presetCommands\": [], \"spawnDelay\": 0"
            ),
            Aircraft(Late, "KLAX", 8)
        );

    /// <summary>An arrival on final to OAK's runway 30, cleared to land and removed once it is off the runway.</summary>
    private static string Arrival() =>
        Scenario(
            "OAK",
            "\"autoDeleteMode\": \"OnLanding\",",
            Aircraft(Filed, "KLAX", 0),
            Aircraft(
                Lander,
                """{ "type": "OnFinal", "runway": "30", "distanceFromRunway": 3 }""",
                """
                "flightplan": {
                  "rules": "IFR", "departure": "KSEA", "destination": "KOAK", "cruiseAltitude": 5000, "cruiseSpeed": 250,
                  "route": "", "remarks": "", "aircraftType": "B738"
                }, "airportId": "OAK", "spawnDelay": 0, "presetCommands": [ { "id": "p1", "command": "CLAND", "timeOffset": 0 } ]
                """
            )
        );

    /// <summary>Two arrival generators at SFO, one spawning by second 5 and the other after it, beside a flight bound for SFO.</summary>
    private static string Generators() =>
        Scenario("SFO", $"\"aircraftGenerators\": [ {Generator("g1", "28R", 3)}, {Generator("g2", "28L", 8)} ],", Aircraft(Filed, "KSFO", 0));

    private static string Generator(string id, string runway, int startTimeOffset) =>
        $$"""
            {
              "id": "{{id}}", "runway": "{{runway}}", "engineType": "Jet", "weightCategory": "Large", "initialDistance": 10,
              "maxDistance": 50, "intervalDistance": 5, "startTimeOffset": {{startTimeOffset}}, "maxTime": 3600, "intervalTime": 300,
              "randomizeInterval": false, "randomizeWeightCategory": false
            }
            """;

    private static SimulationEngine NewEngine() => new(new TestAirportGroundData(), PushPlanStore.CreateShipped());

    private static TrackOwner Student() => new("ZOA_STU", "ZOA", null, null, TrackOwnerType.Other);

    private static SimulationEngine Load(string scenarioJson, BeaconAllocation allocation)
    {
        SimulationEngine engine = NewEngine();
        engine.LoadScenario(
            scenarioJson,
            Seed,
            SessionStartUtc,
            scenario =>
            {
                scenario.ArtccConfig = TestArtccConfig.LoadZoa()!;
                scenario.StudentPosition = Student();
                scenario.BeaconAllocation = allocation;
            }
        );
        return engine;
    }

    private static SessionRecording Recording(string scenarioJson, List<RecordedAction> actions, int seconds) =>
        new()
        {
            ScenarioJson = scenarioJson,
            RngSeed = Seed,
            SessionStartUtc = SessionStartUtc,
            ArtccConfigJson = JsonSerializer.Serialize(TestArtccConfig.LoadZoa(), RecordingJsonOptions.Default),
            StudentPositionState = new ReplayStudentPosition(Student(), null, null, false),
            BeaconAllocation = BeaconAllocation.Banked,
            Actions = actions,
            TotalElapsedSeconds = seconds,
        };

    /// <summary>Runs until a few seconds after the event; gives the last snapshot before it and the second the run ended on.</summary>
    private static (string Before, int End) RunLive(SimulationEngine live, Event testCase)
    {
        string before = SnapshotJson(live);
        for (int second = 1; second <= HangGuardSeconds; second++)
        {
            live.TickOneSecond();
            if (second == 5)
            {
                testCase.DoAtSecondFive(live);
            }

            if (testCase.HasHappened(live))
            {
                Tick(live, SecondsAfterTheEvent);
                return (before, second + SecondsAfterTheEvent);
            }

            before = SnapshotJson(live);
        }

        Assert.Fail($"The event did not happen in {HangGuardSeconds} simulated seconds");
        return default;
    }

    private static void Tick(SimulationEngine engine, int seconds)
    {
        for (int i = 0; i < seconds; i++)
        {
            engine.TickOneSecond();
        }
    }

    private static void Nothing(SimulationEngine engine) { }

    private static bool AtSecondFive(SimulationEngine engine) => engine.Scenario!.ElapsedSeconds >= 5;

    private static int SpawnsRecorded(SimulationEngine engine) => engine.Scenario!.ActionLog.Count(a => a is RecordedAircraftSpawn);

    private static bool Add(SimulationEngine engine, string command) => engine.SendCommand("", command).Success;

    private static void Delete(SimulationEngine engine, string callsign)
    {
        CommandResult deleted = engine.SendCommand(callsign, "DEL");
        Assert.True(deleted.Success, deleted.Message);
    }

    private static FlightPlanAmendment Typed(uint code) => new(false, BeaconCode: code);

    private static void Amend(SimulationEngine engine, string callsign, FlightPlanAmendment amendment)
    {
        CommandResult amended = engine.AmendFlightPlan(callsign, amendment);
        Assert.True(amended.Success, amended.Message);
        engine.RecordAction(new RecordedAmendFlightPlan(engine.Scenario!.ElapsedSeconds, callsign, amendment, null, null));
    }

    private static void Recycle(SimulationEngine engine, string callsign)
    {
        engine.RequestNewBeaconCode(callsign, null, null);
        engine.RecordAction(new RecordedRequestNewBeaconCode(engine.Scenario!.ElapsedSeconds, callsign, null, null, null));
    }

    private static uint Code(SimulationEngine engine, string callsign) => engine.FindAircraft(callsign)!.Transponder.AssignedCode;

    private static uint FreeCode(SimulationEngine engine) =>
        Enumerable.Range(3211, 7).Select(c => (uint)c).First(c => !engine.BeaconCodePool.IsAssigned(c));

    private static List<uint> CodesHeld(SimulationEngine engine) =>
        [
            .. engine
                .World.GetSnapshot()
                .Concat(engine.Scenario!.DelayedQueue.Select(d => d.Aircraft.State))
                .Select(a => a.Transponder.AssignedCode)
                .Where(c => c != 0)
                .Distinct()
                .Order(),
        ];

    private static uint[] Draw(SimulationEngine engine, int count) =>
        [.. Enumerable.Range(0, count).Select(_ => engine.BeaconCodePool.AssignCode(ToLax))];

    private static string SnapshotJson(SimulationEngine engine) => JsonSerializer.Serialize(engine.CaptureSnapshot(), RecordingJsonOptions.Default);

    private static StateSnapshotDto Parse(string json) => JsonSerializer.Deserialize<StateSnapshotDto>(json, RecordingJsonOptions.Default)!;
}
