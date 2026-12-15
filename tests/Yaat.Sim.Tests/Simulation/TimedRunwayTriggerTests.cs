using System.Text.Json;
using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.Data.Airport.Precompute;
using Yaat.Sim.Simulation;
using Yaat.Sim.Simulation.Actions;
using Yaat.Sim.Simulation.Snapshots;

namespace Yaat.Sim.Tests.Simulation;

/// <summary>
/// <c>ARWY</c> in a scenario's initialization triggers: a timed one runs its arm when its time arrives, the time-0 one
/// leaves the load's seed alone, a refusal changes nothing and warns, and the trigger survives replay and snapshots. The
/// runways without the triggers (<see cref="SimScenarioState.ActiveRunwaysWithoutTriggers"/>) follow the start and the
/// typed commands only.
/// </summary>
public sealed class TimedRunwayTriggerTests
{
    public TimedRunwayTriggerTests() => TestVnasData.EnsureInitialized();

    private static string ScenarioJson(params (string Command, int TimeOffset)[] triggers)
    {
        string triggersJson = string.Join(", ", triggers.Select(t => $$"""{"command": "{{t.Command}}", "timeOffset": {{t.TimeOffset}}}"""));
        return $$"""
            {
              "id": "01TEST00000000000000000000",
              "name": "TimedRunwayTriggerTests",
              "artccId": "ZOA",
              "primaryAirportId": "OAK",
              "aircraft": [],
              "initializationTriggers": [{{triggersJson}}]
            }
            """;
    }

    private static SimulationEngine LoadEngine(string json)
    {
        var engine = new SimulationEngine(new TestAirportGroundData(), PushPlanStore.CreateShipped());
        engine.LoadScenario(json, rngSeed: 42, sessionStartUtc: MagneticDeclination.EvaluationDateUtc);
        return engine;
    }

    private static void TickAt(SimulationEngine engine, double seconds)
    {
        engine.Scenario!.ElapsedSeconds = seconds;
        engine.TickPrePhysics();
    }

    private static string[] Tokens(SimulationEngine engine, string airport) =>
        [.. engine.Scenario!.ActiveRunways.For(airport).Select(runway => runway.ToToken())];

    [Fact]
    public void TimedArwyTrigger_SetsRunwaysAtFireTime_AndRecordsNothing()
    {
        SimulationEngine engine = LoadEngine(ScenarioJson(("ARWY OAK 28L 28R", 30)));
        ActiveRunways before = engine.Scenario!.ActiveRunways;
        engine.DrainTerminalEntries();

        TickAt(engine, 29);
        Assert.Same(before, engine.Scenario.ActiveRunways);
        Assert.Single(engine.Scenario.TriggerQueue);
        engine.DrainTerminalEntries();

        TickAt(engine, 31);
        Assert.Equal(["28L", "28R"], Tokens(engine, "OAK"));
        Assert.Empty(engine.Scenario.TriggerQueue);
        TerminalEntry entry = Assert.Single(engine.DrainTerminalEntries(), e => e.Message.StartsWith("[Trigger]", StringComparison.Ordinal));
        Assert.Equal("System", entry.Kind);
        Assert.Equal("", entry.Callsign);
        Assert.Equal("[Trigger] Active runways at OAK: 28L 28R", entry.Message);
        Assert.Empty(engine.Scenario.ActionLog);
    }

    [Fact]
    public void ArwyTriggerAtZero_LeavesRunwaysSetBeforeTheFirstTick()
    {
        SimulationEngine engine = LoadEngine(ScenarioJson(("ARWY OAK 28L 28R", 0)));
        ActiveRunways seeded = ActiveRunways.Empty.With("OAK", [new ActiveRunway("30", ActiveRunwayUse.Both)]);
        engine.Scenario!.ActiveRunways = seeded;
        engine.DrainTerminalEntries();

        TickAt(engine, 0);

        Assert.Same(seeded, engine.Scenario.ActiveRunways);
        Assert.Equal(["30"], Tokens(engine, "OAK"));
        Assert.Empty(engine.Scenario.TriggerQueue);
        Assert.Empty(engine.DrainTerminalEntries());
        Assert.Empty(engine.Scenario.ActionLog);
    }

    [Fact]
    public void ArwyTriggerWithUnknownRunway_LeavesRunwaysUnchangedAndWarns()
    {
        SimulationEngine engine = LoadEngine(ScenarioJson(("ARWY OAK 01", 30)));
        ActiveRunways before = engine.Scenario!.ActiveRunways;
        engine.DrainTerminalEntries();

        TickAt(engine, 31);

        Assert.Same(before, engine.Scenario.ActiveRunways);
        Assert.Empty(Tokens(engine, "OAK"));
        TerminalEntry warning = Assert.Single(engine.DrainTerminalEntries(), e => e.Message.StartsWith("[Trigger]", StringComparison.Ordinal));
        Assert.Equal("Warning", warning.Kind);
        Assert.Equal("[Trigger] ARWY OAK 01: Unknown runway 01 at OAK", warning.Message);
        Assert.Empty(engine.Scenario.ActionLog);
    }

    [Fact]
    public void ReplayingTimedArwyScenario_FiresTheSameRunways()
    {
        string json = ScenarioJson(("ARWY OAK 28L 28R", 30));
        SimulationEngine live = LoadEngine(json);
        TickAt(live, 31);
        SimulationEngine replay = LoadEngine(json);
        TickAt(replay, 31);

        Assert.Equal(["28L", "28R"], Tokens(live, "OAK"));
        Assert.Equal(Tokens(live, "OAK"), Tokens(replay, "OAK"));
        Assert.Empty(replay.Scenario!.ActionLog);
    }

    [Fact]
    public void SnapshotAt20Seconds_RestoredStillFiresTimedArwyTrigger()
    {
        SimulationEngine engine = LoadEngine(ScenarioJson(("ARWY OAK 28L 28R", 30)));
        TickAt(engine, 20);
        StateSnapshotDto snapshot = engine.CaptureSnapshot();
        engine.DrainTerminalEntries();

        TickAt(engine, 31);
        Assert.Equal(["28L", "28R"], Tokens(engine, "OAK"));

        engine.RestoreFromSnapshot(snapshot);
        engine.DrainTerminalEntries();
        TickAt(engine, 30);

        Assert.Equal(["28L", "28R"], Tokens(engine, "OAK"));
        TerminalEntry entry = Assert.Single(engine.DrainTerminalEntries(), e => e.Message.StartsWith("[Trigger]", StringComparison.Ordinal));
        Assert.Equal("System", entry.Kind);
        Assert.Equal("[Trigger] Active runways at OAK: 28L 28R", entry.Message);
    }

    [Fact]
    public void TimedArwyTriggersInTheSameSecond_RunInQueueOrder()
    {
        SimulationEngine engine = LoadEngine(ScenarioJson(("ARWY OAK 30", 30), ("ARWY OAK 28L 28R", 30)));
        engine.DrainTerminalEntries();

        TickAt(engine, 31);

        Assert.Equal(["28L", "28R"], Tokens(engine, "OAK"));
        string[] lines = [.. TriggerLines(engine)];
        Assert.Equal(["[Trigger] Active runways at OAK: 30", "[Trigger] Active runways at OAK: 28L 28R"], lines);
    }

    [Fact]
    public void TimedArwyTriggersAtDifferentSecondsReachedInOneTick_RunInTimeOrder()
    {
        SimulationEngine engine = LoadEngine(ScenarioJson(("ARWY OAK 30", 30), ("ARWY OAK 28L 28R", 31)));
        engine.DrainTerminalEntries();

        TickAt(engine, 31);

        Assert.Equal(["28L", "28R"], Tokens(engine, "OAK"));
        string[] lines = [.. TriggerLines(engine)];
        Assert.Equal(["[Trigger] Active runways at OAK: 30", "[Trigger] Active runways at OAK: 28L 28R"], lines);
    }

    [Fact]
    public void TimedArwyTrigger_LeavesTheStartingRunwaysInTheListWithoutTriggers()
    {
        var engine = new SimulationEngine(new TestAirportGroundData(), PushPlanStore.CreateShipped());
        var recording = new SessionRecording
        {
            ScenarioJson = ScenarioJson(("ARWY OAK 28R", 60)),
            RngSeed = 42,
            SessionStartUtc = MagneticDeclination.EvaluationDateUtc,
            InitialActiveRunways = new Dictionary<string, List<string>?> { ["OAK"] = ["30"] },
            Actions = [],
            TotalElapsedSeconds = 120,
        };

        engine.Replay(recording, 61);

        Assert.Equal(["28R"], Tokens(engine, "OAK"));
        Assert.Equal(["30"], TokensWithoutTriggers(engine, "OAK"));
    }

    [Fact]
    public void TypedArwy_SetsTheListWithoutTriggers_BeforeAndAfterATrigger()
    {
        SimulationEngine engine = LoadEngine(ScenarioJson(("ARWY OAK 28R", 60)));
        TypeArwy(engine, "ARWY OAK 10R");

        TickAt(engine, 61);

        Assert.Equal(["28R"], Tokens(engine, "OAK"));
        Assert.Equal(["10R"], TokensWithoutTriggers(engine, "OAK"));

        TypeArwy(engine, "ARWY OAK 12");

        Assert.Equal(["12"], Tokens(engine, "OAK"));
        Assert.Equal(["12"], TokensWithoutTriggers(engine, "OAK"));
    }

    [Fact]
    public void Snapshot_AfterATriggerOverNoRunways_RestoresBothLists()
    {
        SimulationEngine engine = LoadEngine(ScenarioJson(("ARWY OAK 28R", 60)));
        TickAt(engine, 61);
        StateSnapshotDto snapshot = ThroughJson(engine.CaptureSnapshot());
        Assert.Empty(Assert.IsType<Dictionary<string, List<string>?>>(snapshot.Scenario!.ActiveRunwaysWithoutTriggers));
        TypeArwy(engine, "ARWY OAK 12");

        engine.RestoreFromSnapshot(snapshot);

        Assert.Equal(["28R"], Tokens(engine, "OAK"));
        Assert.Equal(ActiveRunways.Empty, engine.Scenario!.ActiveRunwaysWithoutTriggers);
    }

    [Fact]
    public void Snapshot_WithTheTwoListsEqual_WritesOne_AndRestoresBothEqual()
    {
        SimulationEngine engine = LoadEngine(ScenarioJson(("ARWY OAK 28R", 60)));
        TypeArwy(engine, "ARWY OAK 10R");
        StateSnapshotDto captured = engine.CaptureSnapshot();
        Assert.DoesNotContain(
            "\"ActiveRunwaysWithoutTriggers\"",
            JsonSerializer.Serialize(captured, RecordingJsonOptions.Default),
            StringComparison.Ordinal
        );
        StateSnapshotDto snapshot = ThroughJson(captured);
        TypeArwy(engine, "ARWY OAK 12");

        engine.RestoreFromSnapshot(snapshot);

        Assert.Equal(["10R"], Tokens(engine, "OAK"));
        Assert.Equal(["10R"], TokensWithoutTriggers(engine, "OAK"));
    }

    private static void TypeArwy(SimulationEngine engine, string command)
    {
        CommandResult result = engine.Actions.Issue(new ActionInput("", command, "conn-1", "XX", Baked: null)).Result;
        Assert.True(result.Success, result.Message);
    }

    private static string[] TokensWithoutTriggers(SimulationEngine engine, string airport) =>
        [.. engine.Scenario!.ActiveRunwaysWithoutTriggers.For(airport).Select(runway => runway.ToToken())];

    private static StateSnapshotDto ThroughJson(StateSnapshotDto snapshot) =>
        JsonSerializer.Deserialize<StateSnapshotDto>(JsonSerializer.Serialize(snapshot, RecordingJsonOptions.Default), RecordingJsonOptions.Default)!;

    private static IEnumerable<string> TriggerLines(SimulationEngine engine) =>
        engine.DrainTerminalEntries().Where(e => e.Message.StartsWith("[Trigger]", StringComparison.Ordinal)).Select(e => e.Message);
}
