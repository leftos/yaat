using System.Globalization;
using Xunit;
using Yaat.ControllerAi.Runways;
using Yaat.Sim.Commands;
using Yaat.Sim.ControllerAi.Gates;
using Yaat.Sim.ControllerAi.Host;
using Yaat.Sim.Data;
using Yaat.Sim.Data.Airport.Precompute;
using Yaat.Sim.Phases.Ground;
using Yaat.Sim.Phases.Tower;
using Yaat.Sim.Simulation;
using LandingGate = Yaat.Sim.ControllerAi.Gates.LandingGate;

namespace Yaat.Sim.Tests.ControllerAi.Gates;

/// <summary>The landing gate over running scenes on the real layouts: an arrival on final and one other aircraft that uses its runway.</summary>
[Collection("NavDbMutator")]
public partial class LandingGateTests
{
    private const string Follower = "SWA2";
    private const string Leader = "UAL1";
    private const double LagSeconds = 5;

    private readonly ITestOutputHelper _output;

    public LandingGateTests(ITestOutputHelper output)
    {
        TestVnasData.EnsureInitialized();
        _output = output;
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void InPositionAndNotRolling_IsALineUpOperation_ClearedOrNot(bool cleared)
    {
        SimulationEngine engine = Load("SFO", OnFinal(Follower, "B738", "28R", 5), OnRunway(Leader, "B738", "28R"));
        if (cleared)
        {
            Send(engine, Leader, "CTO");
        }

        Assert.IsType<LinedUpAndWaitingPhase>(Find(engine, Leader).Phases!.CurrentPhase);
        AssertOnly(Evaluate(engine, "28R"), LineUp());
    }

    /// <summary>The engines run up on the centreline in the takeoff phase, before the roll.</summary>
    [Fact]
    public void RunningUpOnTheCentreline_IsALineUpOperation()
    {
        SimulationEngine engine = Load("SFO", OnFinal(Follower, "B738", "28R", 5), OnRunway(Leader, "F16", "28R"));
        Send(engine, Leader, "CTO");
        AiTestFixture.TickUntil(engine, Leader, leader => leader.Phases?.CurrentPhase is TakeoffPhase { RunUpRemainingSeconds: > 0 }, 10);
        AssertOnly(Evaluate(engine, "28R"), LineUp());
    }

    /// <summary>
    /// Off the runway a clearance to take off or to line up counts from anywhere on the way: "holding in position or taxiing to LUAW"
    /// (7110.65 3-10-5.e.1).
    /// </summary>
    [Theory]
    [InlineData("taxiing", "CTO", true)]
    [InlineData("taxiing", "LUAW", true)]
    [InlineData("taxiing", null, false)]
    [InlineData("at the bar", "CTO", true)]
    [InlineData("at the bar", "LUAW", true)]
    [InlineData("at the bar", null, false)]
    public void ShortOfTheRunway_IsALineUpOperationOnceItGoesOn(string place, string? clearance, bool closes)
    {
        SimulationEngine engine = Load("SFO", OnFinal(Follower, "B738", "28R", 8), TaxiingTo28R(Leader, "B738"));
        TickToPlace(engine, place);
        if (clearance is not null)
        {
            Send(engine, Leader, clearance);
        }

        AssertClosesOnly(closes, Evaluate(engine, "28R"), LineUp());
    }

    [Theory]
    [InlineData("taxiing", "CTO")]
    [InlineData("taxiing", "LUAW")]
    [InlineData("at the bar", "CTO")]
    [InlineData("at the bar", "LUAW")]
    public void ClearanceInItsReactionDelay_IsALineUpOperation(string place, string clearance)
    {
        SimulationEngine engine = Load("SFO", OnFinal(Follower, "B738", "28R", 8), TaxiingTo28R(Leader, "B738"));
        TickToPlace(engine, place);
        engine.Scenario!.CommandRunDelayMinSeconds = 5;
        engine.Scenario.CommandRunDelayMaxSeconds = 5;
        Send(engine, Leader, clearance);
        AircraftState leader = Find(engine, Leader);
        Assert.Contains(leader.DeferredDispatches, deferred => deferred.IsReactionDelay);
        AssertOnly(Evaluate(engine, "28R"), LineUp());
    }

    [Fact]
    public void ArrivalToTheParallel_HasNoTimeToThisRunway()
    {
        SimulationEngine engine = Load("SFO", OnFinal(Follower, "B738", "28R", 5));
        Assert.Empty(Evaluate(engine, "28R").Blocks);
        AssertOnly(Evaluate(engine, "28L"), new GateBlock(GateBlockKind.Arrival, null, "3-10-3.a.1", null));
    }

    private static void TickToPlace(SimulationEngine engine, string place)
    {
        bool atTheBar = place == "at the bar";
        AiTestFixture.TickUntil(
            engine,
            Leader,
            leader => atTheBar ? leader.Phases?.CurrentPhase is HoldingShortPhase : leader.Phases?.CurrentPhase is TaxiingPhase,
            60
        );
    }

    private static GateBlock LineUp() => new(GateBlockKind.LineUpOperation, Leader, "3-10-5.e.1", null);

    private static void AssertOnly(GateResult result, GateBlock expected) => Assert.Equal([expected], result.Blocks);

    private static void AssertClosesOnly(bool closes, GateResult result, GateBlock expected) => Assert.Equal(closes ? [expected] : [], result.Blocks);

    private static AircraftState Find(SimulationEngine engine, string callsign) =>
        engine.FindAircraft(callsign) ?? throw new InvalidOperationException($"{callsign} is not in the world");

    private void Send(SimulationEngine engine, string callsign, string command)
    {
        CommandResult result = engine.SendCommand(callsign, command);
        _output.WriteLine($"[{engine.Scenario!.ElapsedSeconds:F0} s] {callsign} {command}: {result.Success} {result.Message}");
        Assert.True(result.Success, $"{command} refused: {result.Message}");
    }

    private static GateInputs Inputs(SimulationEngine engine, string designator)
    {
        string airport = engine.Scenario!.PrimaryAirportId!;
        return new GateInputs
        {
            Runway = NavigationDatabase.Instance.GetRunway(airport, designator) ?? throw new InvalidOperationException($"no runway {designator}"),
            Layout = new TestAirportGroundData().GetLayout(airport),
            Aircraft = engine.World.GetSnapshot(),
            AirportRunways = RunwayOccupancy.AirportRunways(airport),
            NowSeconds = engine.Scenario.ElapsedSeconds,
            LagSeconds = LagSeconds,
            Wind = null,
        };
    }

    /// <summary>The question about the follower, which the core judges, so that its check finds the lists sound.</summary>
    private LandingQuestion Question(SimulationEngine engine, string designator)
    {
        LandingQuestion question = LandingRows.QuestionOf(Find(engine, Follower), Inputs(engine, designator));
        _ = Yaat.ControllerAi.Runways.LandingGate.Judge(question);
        _output.WriteLine(
            $"[{question.NowSeconds:F0} s] {question.Follower} ahead [{string.Join("; ", question.Ahead)}]"
                + $" surface [{string.Join("; ", question.Surface)}] opposite [{string.Join("; ", question.Opposite)}]"
        );
        return question;
    }

    private GateResult Evaluate(SimulationEngine engine, string designator)
    {
        _ = Question(engine, designator);
        GateResult result = LandingGate.Evaluate(Find(engine, Follower), Inputs(engine, designator));
        _output.WriteLine($"    blocks [{string.Join("; ", result.Blocks)}] told [{string.Join(", ", result.TrafficToTell)}]");
        return result;
    }

    /// <summary>A running scene at <paramref name="airport"/>, a second in.</summary>
    private static SimulationEngine Load(string airport, params string[] aircraft)
    {
        string json = $$"""
            {
              "id": "landing-gate", "name": "Landing gate", "artccId": "ZOA", "primaryAirportId": "{{airport}}",
              "aircraft": [ {{string.Join(",", aircraft).Replace("FIELD", airport, StringComparison.Ordinal)}} ]
            }
            """;
        var engine = new SimulationEngine(new TestAirportGroundData(), PushPlanStore.CreateShipped());
        engine.LoadScenario(json, 7, MagneticDeclination.EvaluationDateUtc);
        AiTestFixture.Tick(engine, 1);
        return engine;
    }

    private static string OnFinal(string callsign, string type, string runway, double distanceNm) =>
        Spawn(
            callsign,
            type,
            $$"""{ "type": "OnFinal", "runway": "{{runway}}", "distanceFromRunway": {{distanceNm.ToString(CultureInfo.InvariantCulture)}} }""",
            ""
        );

    private static string OnRunway(string callsign, string type, string runway) =>
        Spawn(callsign, type, $$"""{ "type": "OnRunway", "runway": "{{runway}}" }""", "");

    /// <summary>On SFO's taxiway E, short of the 28R bar and taxiing to it.</summary>
    private static string TaxiingTo28R(string callsign, string type) =>
        Spawn(
            callsign,
            type,
            """{ "type": "Coordinates", "coordinates": { "lat": 37.622442, "lon": -122.375395 }, "heading": 212 }""",
            """{ "id": "p1", "command": "TAXI E RWY 28R", "timeOffset": 0 }"""
        );

    private static string Spawn(string callsign, string type, string start, string preset) =>
        $$"""
            {
              "id": "{{callsign}}", "aircraftId": "{{callsign}}", "aircraftType": "{{type}}", "transponderMode": "C", "airportId": "FIELD",
              "startingConditions": {{start}},
              "flightplan": {
                "rules": "IFR", "departure": "KFIELD", "destination": "KFIELD", "cruiseAltitude": 8000, "cruiseSpeed": 170,
                "route": "", "remarks": "", "aircraftType": "{{type}}"
              },
              "presetCommands": [ {{preset}} ]
            }
            """;
}
