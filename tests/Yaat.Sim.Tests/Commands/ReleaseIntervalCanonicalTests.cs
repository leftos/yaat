using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.Data.Airport.Precompute;
using Yaat.Sim.Simulation;

namespace Yaat.Sim.Tests.Commands;

/// <summary>
/// <c>REL {airport} {minutes}</c> takes its interval argument in minutes and stores it in seconds, so the canonical text
/// must print minutes again — as the <c>HFROFF {airport} {minutes}</c> arm does. A canonical text that printed seconds
/// (<c>REL OAK 120</c> for a two-minute interval) re-parsed as 120 minutes, so a recorded interval release spaced the
/// field's queue two hours apart instead of two minutes. OAK 28R stands in for the field: its committed layout has a
/// taxi graph, and its held runway spawns stay in the delayed queue until released.
/// </summary>
[Collection("NavDbMutator")]
public class ReleaseIntervalCanonicalTests
{
    private const int ReleaseAtSeconds = 730;

    public ReleaseIntervalCanonicalTests()
    {
        TestVnasData.EnsureInitialized();
    }

    [Fact]
    public void Rel_WithMinutes_CanonicalTextIsMinutesAndRoundTrips()
    {
        ReleaseDepartureCommand rel = Assert.IsType<ReleaseDepartureCommand>(CommandParser.Parse("REL SJC 2").Value);
        Assert.Equal(120, rel.IntervalSeconds);

        string canonical = CommandDescriber.DescribeCommand(rel);

        Assert.Equal("REL SJC 2", canonical);
        Assert.Equal(rel, CommandParser.Parse(canonical).Value);
    }

    [Fact]
    public void Rel_WithoutInterval_CanonicalTextRoundTrips()
    {
        ReleaseDepartureCommand rel = Assert.IsType<ReleaseDepartureCommand>(CommandParser.Parse("REL SJC").Value);

        string canonical = CommandDescriber.DescribeCommand(rel);

        Assert.Equal("REL SJC", canonical);
        Assert.Equal(rel, CommandParser.Parse(canonical).Value);
    }

    [Fact]
    public void Rel_CallsignTarget_CanonicalTextRoundTrips()
    {
        ReleaseDepartureCommand rel = Assert.IsType<ReleaseDepartureCommand>(CommandParser.Parse("REL N123AB").Value);

        string canonical = CommandDescriber.DescribeCommand(rel);

        Assert.Equal("REL N123AB", canonical);
        Assert.Equal(rel, CommandParser.Parse(canonical).Value);
    }

    /// <summary>
    /// A recording can carry the canonical text of the command it issued, and a replay re-parses it: the recorded
    /// <c>REL OAK 2</c> must schedule the field's five held departures [ReleaseAtSeconds], 120 s apart, rather than the
    /// 7200 s the same text would space at a seconds-printed <c>REL OAK 120</c>.
    /// </summary>
    [Fact]
    public void Rel_WithInterval_ReplayedFromCanonicalText_KeepsTheTwoMinuteSpacing()
    {
        string recordedText = CommandDescriber.DescribeCommand(CommandParser.Parse("REL OAK 2").Value!);
        var recording = new SessionRecording
        {
            Version = 1,
            ScenarioJson = ScenarioJson,
            RngSeed = 42,
            SessionStartUtc = MagneticDeclination.EvaluationDateUtc,
            Actions = [new RecordedCommand(ReleaseAtSeconds, "", recordedText, "XX", SimulationEngine.LocalConnectionId) { Accepted = true }],
            TotalElapsedSeconds = ReleaseAtSeconds,
        };
        var engine = new SimulationEngine(new TestAirportGroundData(), PushPlanStore.CreateShipped());

        engine.ReplayWithScenarioOverride(recording, ReleaseAtSeconds, scenario => HeldReleaseService.Arm(scenario, engine.World, "OAK"));

        List<int> fireTimes = [.. engine.Scenario!.ReleaseQueue.OrderBy(r => r.FireAtSeconds).Select(r => (int)Math.Round(r.FireAtSeconds))];
        Assert.Equal([730, 850, 970, 1090, 1210], fireTimes);
    }

    private static string Ac(string cs, int delay) =>
        $$"""
            { "id": "{{cs}}", "aircraftId": "{{cs}}", "aircraftType": "B738", "transponderMode": "C",
              "startingConditions": { "type": "OnRunway", "runway": "28R" },
              "flightplan": { "rules": "IFR", "departure": "KOAK", "destination": "KLAX", "cruiseAltitude": 35000, "cruiseSpeed": 450, "route": "", "remarks": "", "aircraftType": "B738" },
              "presetCommands": [], "spawnDelay": {{delay}} }
            """;

    private static readonly string ScenarioJson = $$"""
        { "id": "yaat-2942-rel-interval", "name": "REL interval", "artccId": "ZOA", "primaryAirportId": "OAK",
          "aircraft": [ {{Ac("SWA1", 10)}}, {{Ac("SWA2", 300)}}, {{Ac("SWA3", 600)}}, {{Ac("SWA4", 900)}}, {{Ac("SWA5", 1200)}} ] }
        """;
}
