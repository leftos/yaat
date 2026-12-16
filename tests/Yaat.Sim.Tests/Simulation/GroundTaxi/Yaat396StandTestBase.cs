using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.Data.Airport.Precompute;
using Yaat.Sim.Pilot;
using Yaat.Sim.Simulation;
using Yaat.Sim.Tests.Authoring;

namespace Yaat.Sim.Tests.Simulation.GroundTaxi;

/// <summary>The real KOAK scenarios S1-OAK-1 and S1-OAK-2/3/4 with every aircraft at its stand, for the taxis off a nose-in stand.</summary>
public abstract class Yaat396StandTestBase(ITestOutputHelper output)
{
    protected ITestOutputHelper Output { get; } = output;

    protected const string TaxiOut = "TAXI U W RWY 30";
    protected const string AutoTaxiOut = "TAXIAUTO 30";

    /// <summary>Longer than any taxi off these stands takes to leave the stand.</summary>
    protected const int TaxiBudgetSeconds = 240;

    /// <summary>Further than any turn on a stand: the aircraft has left its stand.</summary>
    protected const double LeftAnyStandFt = 100.0;

    protected SimulationEngine? Build(string scenario)
    {
        TestVnasData.EnsureInitialized();
        var groundData = new TestAirportGroundData();
        if (groundData.GetLayout("OAK") is null)
        {
            return null;
        }

        SimLogBuilder.CreateForTest(Output).InitializeSimLog();
        var engine = new SimulationEngine(groundData, PushPlanStore.CreateShipped());
        engine.LoadScenario(TrainingFixtures.Read(scenario), 42, new DateTime(2026, 10, 5, 18, 0, 0, DateTimeKind.Utc));
        return engine;
    }

    protected CommandResult Send(SimulationEngine engine, string callsign, string command)
    {
        CommandResult result = engine.SendCommand(callsign, command);
        Output.WriteLine($"{callsign} {command}: {result.Success} \"{result.Message}\"");
        Assert.True(result.Success, $"{callsign} {command} was refused: {result.Message}");
        return result;
    }

    protected static AircraftState Aircraft(SimulationEngine engine, string callsign) => Assert.IsType<AircraftState>(engine.FindAircraft(callsign));

    /// <summary>Sends <paramref name="command"/> and returns the result with the whole readback the pilot transmits.</summary>
    protected (CommandResult Result, PilotTransmission Readback) SendAndHear(SimulationEngine engine, string callsign, string command)
    {
        Assert.IsType<SimScenarioState>(engine.Scenario).SoloTrainingMode = true;
        AircraftState aircraft = Aircraft(engine, callsign);
        aircraft.PendingPilotTransmissions.Clear();
        CommandResult result = Send(engine, callsign, command);
        PilotTransmission readback = Assert.Single(aircraft.PendingPilotTransmissions, t => t.Kind == PilotTransmissionKind.Readback);
        Output.WriteLine($"{command}: \"{readback.Text}\" / \"{readback.SpeechText}\"");
        return (result, readback);
    }

    protected static double MovedFt(LatLon from, AircraftState aircraft) => GeoMath.DistanceNm(from, aircraft.Position) * GeoMath.FeetPerNm;

    /// <summary>Ticks until the aircraft is more than <paramref name="leftFt"/> from its stand; false when the budget passes first.</summary>
    protected static bool TaxisOut(SimulationEngine engine, AircraftState aircraft, LatLon stand, double leftFt)
    {
        for (int second = 0; (second < TaxiBudgetSeconds) && (MovedFt(stand, aircraft) <= leftFt); second++)
        {
            engine.TickOneSecond();
        }

        return MovedFt(stand, aircraft) > leftFt;
    }
}
