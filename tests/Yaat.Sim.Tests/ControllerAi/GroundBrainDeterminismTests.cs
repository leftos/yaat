using System.Text.Json;
using Xunit;
using Yaat.Sim.ControllerAi;
using Yaat.Sim.ControllerAi.Brains;
using Yaat.Sim.Data.Vnas;
using Yaat.Sim.Simulation;
using static Yaat.Sim.Tests.ControllerAi.GroundBrainScenarios;

namespace Yaat.Sim.Tests.ControllerAi;

/// <summary>
/// The determinism gate with a command-issuing brain: the same seed gives the same actions, anomalies and snapshot, and another
/// seed does not.
/// </summary>
public partial class GroundBrainDeterminismTests
{
    private readonly ArtccConfigRoot? _zoa = TestArtccConfig.LoadZoa();

    public GroundBrainDeterminismTests()
    {
        TestVnasData.EnsureInitialized();
    }

    [Fact]
    public void SameSeed_SameActionsAnomaliesAndSnapshot_WithTheGroundBrain()
    {
        if (_zoa is null || !File.Exists(DeparturesScenarioPath))
        {
            return;
        }

        string json = File.ReadAllText(DeparturesScenarioPath);
        (string Actions, string Anomalies, string Snapshot) first = Run(json, 42);
        (string Actions, string Anomalies, string Snapshot) second = Run(json, 42);
        (string Actions, string Anomalies, string Snapshot) other = Run(json, 43);

        Assert.Equal(first.Actions, second.Actions);
        Assert.Equal(first.Anomalies, second.Anomalies);
        Assert.Equal(first.Snapshot, second.Snapshot);
        Assert.NotEqual(first.Snapshot, other.Snapshot);
        Assert.Contains("TAXIAUTO", first.Actions);
    }

    private (string Actions, string Anomalies, string Snapshot) Run(string scenarioJson, int seed)
    {
        AiPositionConfig ground = TestAiPositions.OakGround(_zoa!);
        SimulationEngine engine = AiTestFixture.LoadWith(scenarioJson, _zoa!, seed, [ground], "30", p => new GroundBrain(p));
        engine.Scenario!.AutoClearedToLand = true;
        var anomalies = new List<AiAnomalyEvent>();
        for (int t = 0; t < 1200; t++)
        {
            AiTestFixture.Tick(engine, 1);
            anomalies.AddRange(engine.Scenario.AiAnomalies.Drain());
        }

        SimScenarioState scenario = engine.Scenario;
        return (
            JsonSerializer.Serialize(scenario.ActionLog, RecordingJsonOptions.Default),
            JsonSerializer.Serialize(anomalies, RecordingJsonOptions.Default),
            WithoutVirtualNodeIds(JsonSerializer.Serialize(engine.CaptureSnapshot(), RecordingJsonOptions.Default))
        );
    }

    /// <summary>
    /// Virtual ground nodes (hold-short setbacks, ramp-lane legs) take their negative ids from a process-wide counter,
    /// so two runs in one process label the same nodes differently while the geometry is identical. The label is not
    /// behavior; the comparison masks it.
    /// </summary>
    private static string WithoutVirtualNodeIds(string snapshotJson)
    {
        string scalar = NodeIdNumberRegex().Replace(snapshotJson, "$1-V");
        return NodeIdListRegex().Replace(scalar, m => m.Groups[1].Value + NegativeIdSuffixRegex().Replace(m.Groups[2].Value, "-V"));
    }

    [System.Text.RegularExpressions.GeneratedRegex(@"(""[A-Za-z]*NodeId"":)-\d+")]
    private static partial System.Text.RegularExpressions.Regex NodeIdNumberRegex();

    [System.Text.RegularExpressions.GeneratedRegex(@"(""[A-Za-z]*NodeIds"":\[)([^\]]*)")]
    private static partial System.Text.RegularExpressions.Regex NodeIdListRegex();

    [System.Text.RegularExpressions.GeneratedRegex(@"-\d+")]
    private static partial System.Text.RegularExpressions.Regex NegativeIdSuffixRegex();
}
