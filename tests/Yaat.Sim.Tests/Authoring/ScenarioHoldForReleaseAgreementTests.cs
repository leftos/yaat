using Xunit;
using Yaat.Sim.Authoring;
using Yaat.Sim.Data;
using Yaat.Sim.Data.Airport.Precompute;
using Yaat.Sim.Scenarios;
using Yaat.Sim.Simulation;

namespace Yaat.Sim.Tests.Authoring;

/// <summary>
/// The live check's hold-for-release note against the engine's hold: each case loads one aircraft of the FAT example into a
/// real <see cref="SimulationEngine"/>, arms HFR for FAT, and asks the engine's spawn gate
/// (<see cref="HeldReleaseService.IsSpawnHeld"/>, what <c>ProcessDelayedSpawns</c> consults) whether the spawn is held; the
/// note fires exactly when it is.
/// </summary>
public sealed class ScenarioHoldForReleaseAgreementTests
{
    private const string Fat7 = "01HM8ARK79GCPJZG7RW6A0EEKW";

    private const string NotePrefix = "While HFR ";

    private static readonly string ExamplesDir = Path.Combine(TickRecorder.FindRepoRoot(), "docs", "atctrainer-scenario-examples");

    [Theory]
    [InlineData("DelayedIfrNoPreset", "AAL1828", true)]
    [InlineData("DelayedIfrCtoFirstBlock", "AAL1828", true)]
    [InlineData("NoSpawnDelay", "SKW5336", false)]
    [InlineData("BlankFlightPlanDeparture", "AAL1828", false)]
    [InlineData("Vfr", "N5873", false)]
    public void TheNoteFires_ExactlyWhenTheEngineHoldsTheSpawn(string variant, string callsign, bool held)
    {
        TestVnasData.EnsureInitialized();
        Scenario scenario = Alone(callsign);
        ScenarioAircraft aircraft = scenario.Aircraft[0];
        Shape(variant, aircraft);

        // One ground data for both judges, so each places the aircraft on the same layouts.
        var layouts = new TestAirportGroundData();
        bool engineHolds = EngineHolds(scenario, callsign, layouts);
        bool noted = ScenarioEditChecks
            .Run(scenario, new ScenarioEditInputs(() => NavigationDatabase.InstanceOrNull is not null, null, layouts, null, null, null))
            .Any(i => (i.AircraftId == aircraft.Id) && i.Message.StartsWith(NotePrefix, StringComparison.Ordinal));

        Assert.Equal((held, held), (engineHolds, noted));
    }

    // The case's edit of the example aircraft: the CTO case keeps the example's CTO preset, every other case drops them.
    private static void Shape(string variant, ScenarioAircraft aircraft)
    {
        if (variant != "DelayedIfrCtoFirstBlock")
        {
            aircraft.PresetCommands = [];
        }
        else
        {
            Assert.Equal("CTO", Assert.Single(aircraft.PresetCommands).Command);
        }

        if (variant == "BlankFlightPlanDeparture")
        {
            aircraft.FlightPlan!.Departure = "";
        }
    }

    // The engine's answer: the aircraft queued as a delayed spawn, and the spawn gate holding it with HFR armed for FAT.
    private static bool EngineHolds(Scenario scenario, string callsign, TestAirportGroundData layouts)
    {
        var engine = new SimulationEngine(layouts, PushPlanStore.CreateShipped());
        engine.LoadScenario(ScenarioDocument.FromScenario(scenario).Write(), 7, MagneticDeclination.EvaluationDateUtc);
        SimScenarioState state = engine.Scenario!;
        Assert.True(HeldReleaseService.Arm(state, engine.World, "FAT").Success);
        DelayedSpawn? entry = state.DelayedQueue.SingleOrDefault(e => string.Equals(e.Aircraft.State.Callsign, callsign, StringComparison.Ordinal));
        return (entry is not null) && (HeldReleaseService.IsSpawnHeld(state, entry));
    }

    // The FAT example with only the named aircraft.
    private static Scenario Alone(string callsign)
    {
        Scenario scenario = ScenarioDocument.Read(File.ReadAllText(Path.Combine(ExamplesDir, Fat7 + ".json"))).Scenario;
        scenario.Aircraft = [scenario.Aircraft.Single(a => string.Equals(a.AircraftId, callsign, StringComparison.Ordinal))];
        return scenario;
    }
}
