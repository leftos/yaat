using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Data.Vnas;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Ground;
using Yaat.Sim.Simulation;
using Yaat.Sim.Situation;
using Yaat.Sim.Tests.ControllerAi;

namespace Yaat.Sim.Tests.Commands;

/// <summary>
/// Held short of a taxiway whose bars for the assigned runway sit on its numbered connectors (OAK's W, which reaches 30 by W1 to W7):
/// the verdict takes a bare <c>CTO</c> and <c>LUAW</c> there as the dispatch does, and both are offered.
/// </summary>
public class DepartureClearanceConnectorTests(ITestOutputHelper output)
{
    private const int TaxiLimitSeconds = 900;

    private const string ParkedAtS1 = """
        {
          "id": "connector",
          "name": "Parked at S1",
          "artccId": "ZOA",
          "primaryAirportId": "OAK",
          "aircraft": [
            {
              "id": "a1",
              "aircraftId": "N152SP",
              "aircraftType": "C172",
              "transponderMode": "C",
              "startingConditions": { "type": "Parking", "parking": "S1" },
              "flightplan": {
                "rules": "VFR", "departure": "KOAK", "destination": "KOAK", "cruiseAltitude": 1500, "cruiseSpeed": 100,
                "route": "", "remarks": "", "aircraftType": "C172"
              }
            }
          ]
        }
        """;

    [Theory]
    [InlineData("CTO", ClearanceType.ClearedForTakeoff)]
    [InlineData("LUAW", ClearanceType.LineUpAndWait)]
    public void HeldShortOfW_TakesAClearanceFor30(string command, ClearanceType type)
    {
        SimulationEngine engine = HeldShortOfW();
        AircraftState aircraft = engine.FindAircraft(AiTestFixture.Callsign)!;
        const SituationFlags Both = SituationFlags.TakesTakeoffClearance | SituationFlags.TakesLineUp;
        SituationFlags offered = aircraft.Situation.Flags & Both;
        string? runway = aircraft.Situation.DepartureClearanceRunway;

        DepartureClearanceVerdict verdict = DepartureClearanceHandler.JudgeBareClearance(aircraft, type);
        CommandResult result = engine.SendCommand(AiTestFixture.Callsign, command);

        output.WriteLine($"{command}: verdict={verdict.Refusal} {verdict.Runway?.Designator} dispatch={result.Success} {result.Message}");
        Assert.True(result.Success, result.Message);
        Assert.True(verdict.IsTaken, $"the verdict on {command} is {verdict.Refusal}");
        Assert.Equal("30", verdict.Runway?.Designator);
        Assert.Equal("30", aircraft.Phases?.AssignedRunway?.Designator);
        Assert.Equal(Both, offered);
        Assert.Equal("30", runway);
    }

    /// <summary>
    /// Across 28R to a stand with <c>HS 28R</c>, as an arrival taxies in, no runway is assigned: a bare clearance is refused there, and
    /// neither is offered.
    /// </summary>
    [Theory]
    [InlineData("CTO")]
    [InlineData("LUAW")]
    public void HeldShortOf28ROnTheWayToAStand_IsOfferedNeither(string command)
    {
        SimulationEngine engine = HeldShort("JSX1", "TAXI C B @S1 HS 28R", hold => hold.Reason == HoldShortReason.ExplicitHoldShort);
        AircraftState aircraft = engine.FindAircraft(AiTestFixture.Callsign)!;
        Assert.Null(aircraft.Phases?.AssignedRunway);
        SituationFlags offered = aircraft.Situation.Flags & (SituationFlags.TakesTakeoffClearance | SituationFlags.TakesLineUp);

        CommandResult result = engine.SendCommand(AiTestFixture.Callsign, command);

        Assert.False(result.Success, result.Message);
        Assert.Null(aircraft.Phases?.AssignedRunway);
        Assert.Equal(SituationFlags.None, offered);
    }

    private static SimulationEngine HeldShortOfW() => HeldShort("S1", "TAXI S B HS W RWY 30", hold => hold.TargetName == "W");

    /// <summary>The aircraft parked at <paramref name="stand"/>, given <paramref name="taxi"/> and ticked to the hold short wanted.</summary>
    private static SimulationEngine HeldShort(string stand, string taxi, Predicate<HoldShortPoint> wanted)
    {
        TestVnasData.EnsureInitialized();
        ArtccConfigRoot zoa = Assert.IsType<ArtccConfigRoot>(TestArtccConfig.LoadZoa());
        SimulationEngine engine = AiTestFixture.Load(ParkedAtS1.Replace("\"S1\"", $"\"{stand}\"", StringComparison.Ordinal), zoa, 7, []);
        CommandResult result = engine.SendCommand(AiTestFixture.Callsign, taxi);
        Assert.True(result.Success, result.Message);
        for (int t = 0; t < TaxiLimitSeconds; t++)
        {
            if ((engine.FindAircraft(AiTestFixture.Callsign)!.Phases?.CurrentPhase is HoldingShortPhase holding) && wanted(holding.HoldShort))
            {
                return engine;
            }

            engine.TickOneSecond();
        }

        throw new InvalidOperationException($"hung: never held as wanted: {engine.FindAircraft(AiTestFixture.Callsign)!.Phases?.CurrentPhase?.Name}");
    }
}
