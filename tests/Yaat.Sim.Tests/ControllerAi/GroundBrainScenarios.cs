namespace Yaat.Sim.Tests.ControllerAi;

/// <summary>
/// The scenarios the Ground brain tests run.
/// </summary>
internal static class GroundBrainScenarios
{
    /// <summary>OAK's ground scenario of thirty parked departures, with arrival generators.</summary>
    internal static readonly string DeparturesScenarioPath = Path.Combine(
        TickRecorder.FindRepoRoot(),
        "docs",
        "atctrainer-scenario-examples",
        "01H08FSWF5NCDXTQMQ3BWB0BND.json"
    );
}
