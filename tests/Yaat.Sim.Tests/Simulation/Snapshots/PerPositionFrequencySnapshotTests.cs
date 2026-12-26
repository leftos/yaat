using System.Text.Json;
using System.Text.Json.Nodes;
using Xunit;
using Yaat.Sim.Data.Airport.Precompute;
using Yaat.Sim.Pilot;
using Yaat.Sim.Simulation;
using Yaat.Sim.Simulation.Snapshots;

namespace Yaat.Sim.Tests.Simulation.Snapshots;

/// <summary>
/// The snapshot carries one frequency per key: a round trip restores every key's queue, gates and meter as they were.
/// </summary>
public sealed class PerPositionFrequencySnapshotTests
{
    private const string ScenarioPath = "TestData/issue153-s2-oak-5-2-scenario.json";
    private const string Tower = "OAK_TWR";

    [Fact]
    public void RoundTrip_TwoFrequencyKeys_RestoresBothQueuesByteIdentically()
    {
        Assert.True(File.Exists(ScenarioPath), $"{ScenarioPath} is missing");
        SimulationEngine engine = LoadedEngine();
        double now = engine.Scenario!.ElapsedSeconds;
        FrequencyState student = engine.World.DefaultFrequency;
        FrequencyState tower = engine.World.Frequency(Tower);
        PilotTransmission studentReadback = Transmission("AAL100", PilotTransmissionKind.Readback);
        student.Enqueue(Transmission("AAL200", PilotTransmissionKind.Proactive));
        student.Enqueue(studentReadback);
        student.ExpectReadback([studentReadback], now);
        tower.Enqueue(Transmission("AAL300", PilotTransmissionKind.Report));
        Assert.Equal(PilotTransmissionKind.Report, tower.TryDequeueReady(now, 1)!.Kind);
        tower.Enqueue(Transmission("AAL400", PilotTransmissionKind.Proactive));
        tower.ActivityMeter.Record(now - 20, 5);

        string json = JsonSerializer.Serialize(engine.CaptureSnapshot(), RecordingJsonOptions.Default);
        SimulationEngine fresh = LoadedEngine();
        fresh.RestoreFromSnapshot(JsonSerializer.Deserialize<StateSnapshotDto>(json, RecordingJsonOptions.Default)!);
        string restored = JsonSerializer.Serialize(fresh.CaptureSnapshot(), RecordingJsonOptions.Default);

        JsonArray frequencies = JsonNode.Parse(json)![nameof(StateSnapshotDto.Frequencies)]!.AsArray();
        Assert.Equal([SimulationWorld.DefaultFrequencyKey, Tower], frequencies.Select(f => f![nameof(FrequencySnapshotDto.Key)]!.GetValue<string>()));
        Assert.Equal(frequencies.ToJsonString(), JsonNode.Parse(restored)![nameof(StateSnapshotDto.Frequencies)]!.ToJsonString());
        Assert.Equal("AAL100", fresh.World.DefaultFrequency.AwaitingReadbackFrom);
        Assert.Equal("AAL300", fresh.World.Frequency(Tower).AwaitingControllerResponseTo);
    }

    private static SimulationEngine LoadedEngine()
    {
        var engine = new SimulationEngine(new TestAirportGroundData(), PushPlanStore.CreateShipped());
        engine.LoadScenario(File.ReadAllText(ScenarioPath), rngSeed: 1, sessionStartUtc: MagneticDeclination.EvaluationDateUtc);
        return engine;
    }

    private static PilotTransmission Transmission(string callsign, PilotTransmissionKind kind)
    {
        string text = $"{callsign} with you at two thousand.";
        return new(callsign, text, text, PilotResponder.SourceResponse, kind, FrequencyState.EstimateAirtimeSeconds(text));
    }
}
