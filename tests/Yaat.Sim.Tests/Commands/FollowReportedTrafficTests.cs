using System.Text.Json;
using System.Text.Json.Nodes;
using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.Phases.Tower;
using Yaat.Sim.Simulation;
using Yaat.Sim.Simulation.Snapshots;
using static Yaat.Sim.Tests.Helpers.FollowTestHelpers;
using static Yaat.Sim.Tests.Phases.TrafficSidePassE2ETests;

namespace Yaat.Sim.Tests.Commands;

/// <summary>
/// <c>FOLLOW</c> and <c>KEEP</c> take only traffic the pilot has reported in sight, and every traffic reported counts, not the last
/// one alone. Typed in the engine on real navdata, on the converging pair of <see cref="Phases.TrafficSidePassE2ETests"/> with a
/// third aircraft close to the traffic.
/// </summary>
public class FollowReportedTrafficTests
{
    private const string Other = "N111AA";

    private static (SimulationEngine Engine, AircraftState Own) Staged(params string[] reports)
    {
        (SimulationEngine engine, AircraftState own) = ConvergingOnRoute(true, null);
        AircraftState traffic = engine.FindAircraft(Traffic)!;
        LatLon behind = GeoMath.ProjectPoint(traffic.Position, traffic.TrueTrack.ToReciprocal(), 0.3);
        engine.World.AddAircraft(MakeVfr(Other, behind, traffic.TrueTrack, traffic.Altitude, traffic.IndicatedAirspeed));
        foreach (string callsign in reports)
        {
            Send(engine, $"RTISF {callsign}");
        }

        return (engine, own);
    }

    private static void Send(SimulationEngine engine, string text)
    {
        CommandResult result = engine.SendCommand(Own, text);
        Assert.True(result.Success, $"{text}: {result.Message}");
    }

    private static string NotReported(string named, string reported) => $"Traffic in sight was reported for {reported} — issue RTIS {named} first";

    private static void AssertRefusedUnchanged(SimulationEngine engine, AircraftState own, string text, string expected)
    {
        string before = JsonSerializer.Serialize(own.ToSnapshot(), RecordingJsonOptions.Default);

        CommandResult result = engine.SendCommand(Own, text);

        Assert.Equal((false, expected), (result.Success, result.Message));
        Assert.Equal(before, JsonSerializer.Serialize(own.ToSnapshot(), RecordingJsonOptions.Default));
    }

    [Theory]
    [InlineData("FOLLOW " + Traffic)]
    [InlineData("KEEP L " + Traffic)]
    public void OtherTrafficReported_IsRefused(string text)
    {
        (SimulationEngine engine, AircraftState own) = Staged(Other);

        AssertRefusedUnchanged(engine, own, text, NotReported(Traffic, Other));
    }

    [Theory]
    [InlineData("FOLLOW " + Traffic)]
    [InlineData("KEEP L " + Traffic)]
    public void NoTrafficReported_IsRefused(string text)
    {
        (SimulationEngine engine, AircraftState own) = Staged();

        AssertRefusedUnchanged(engine, own, text, "Traffic not in sight — issue RTIS first");
    }

    [Theory]
    [InlineData(Traffic, Other, "FOLLOW " + Traffic, "Follow " + Traffic)]
    [InlineData(Other, Traffic, "FOLLOW " + Traffic, "Follow " + Traffic)]
    [InlineData(Traffic, Other, "KEEP L " + Traffic, "Keep " + Traffic + " off the left wing")]
    [InlineData(Other, Traffic, "KEEP L " + Traffic, "Keep " + Traffic + " off the left wing")]
    [InlineData(Traffic, Other, "FOLLOW", "Follow " + Other)]
    [InlineData(Other, Traffic, "KEEP L", "Keep " + Traffic + " off the left wing")]
    public void BothReported_EitherIsTaken_AndABareCommandTakesTheLast(string first, string second, string text, string expected)
    {
        (SimulationEngine engine, _) = Staged(first, second);

        CommandResult result = engine.SendCommand(Own, text);

        Assert.Equal((true, expected), (result.Success, result.Message));
    }

    [Fact]
    public void ForcedFollow_ReportsTheTrafficItself()
    {
        (SimulationEngine engine, _) = Staged(Other);

        Send(engine, $"FOLLOWF {Traffic}");
        Send(engine, "FH 060");
        Send(engine, $"FOLLOW {Other}");
        Send(engine, $"FOLLOW {Traffic}");
    }

    [Theory]
    [InlineData("FOLLOW ")]
    [InlineData("KEEP L ")]
    public void ReportsWithdrawn_AreForgotten(string verb)
    {
        (SimulationEngine engine, AircraftState own) = Staged(Traffic);

        VisualApproachHelper.VoidVisualApproach(own);

        AssertRefusedUnchanged(engine, own, verb + Traffic, "Traffic not in sight — issue RTIS first");
        Send(engine, $"RTISF {Other}");
        AssertRefusedUnchanged(engine, own, verb + Traffic, NotReported(Traffic, Other));
    }

    /// <summary>A state from before callsigns were kept with a report: there is nothing to check the named traffic against.</summary>
    [Theory]
    [InlineData("FOLLOW ")]
    [InlineData("KEEP L ")]
    public void ReportWithNoCallsign_TakesAnyTraffic(string verb)
    {
        (SimulationEngine engine, AircraftState own) = Staged();
        own.Approach.HasReportedTrafficInSight = true;

        Send(engine, verb + Traffic);
    }

    private static (SimulationEngine Engine, AircraftState Own) Restored(SimulationEngine live, Action<JsonObject> changeApproach)
    {
        JsonNode snapshot = JsonNode.Parse(JsonSerializer.Serialize(live.CaptureSnapshot(), RecordingJsonOptions.Default))!;
        AircraftState liveOwn = live.FindAircraft(Own)!;
        string approach = JsonSerializer.Serialize(liveOwn.Approach.ToSnapshot(), RecordingJsonOptions.Default);
        JsonObject written = ObjectsIn(snapshot).Single(o => o.ToJsonString() == JsonNode.Parse(approach)!.ToJsonString());
        changeApproach(written);
        SimulationEngine engine = Engine(null);
        engine.RestoreFromSnapshot(snapshot.Deserialize<StateSnapshotDto>(RecordingJsonOptions.Default)!);
        return (engine, engine.FindAircraft(Own)!);
    }

    private static IEnumerable<JsonObject> ObjectsIn(JsonNode? node) =>
        node switch
        {
            JsonObject o => o.SelectMany(p => ObjectsIn(p.Value)).Prepend(o),
            JsonArray a => a.SelectMany(ObjectsIn),
            _ => [],
        };

    [Fact]
    public void Snapshot_KeepsEveryReportedTraffic_Sorted()
    {
        (SimulationEngine live, _) = Staged(Traffic, Other);
        JsonNode? written = null;

        (SimulationEngine engine, AircraftState own) = Restored(live, approach => written = approach["ReportedTraffic"]?.DeepClone());

        Assert.Equal($"[\"{Other}\",\"{Traffic}\"]", written?.ToJsonString());
        Assert.Equal(Other, own.Approach.LastReportedTrafficCallsign);
        Send(engine, $"FOLLOW {Traffic}");
    }

    [Fact]
    public void SnapshotWithTheLastReportAlone_RemembersThatOne()
    {
        (SimulationEngine live, _) = Staged(Other);

        (SimulationEngine engine, AircraftState own) = Restored(live, approach => approach.Remove("ReportedTraffic"));

        AssertRefusedUnchanged(engine, own, $"FOLLOW {Traffic}", NotReported(Traffic, Other));
        Send(engine, $"RTISF {Traffic}");
        Send(engine, $"FOLLOW {Other}");
    }
}
