using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.Data.Vnas;
using Yaat.Sim.Simulation;
using Yaat.Sim.Situation;
using Yaat.Sim.Tests.ControllerAi;

namespace Yaat.Sim.Tests.Situation;

/// <summary>A scenario loads paused, before any <c>Situation</c> step has run: placing its aircraft stores their situation.</summary>
public class PausedSituationTests
{
    private const string LinedUpAtOak = """
        {
          "id": "lined-up",
          "name": "Lined up at OAK",
          "artccId": "ZOA",
          "primaryAirportId": "OAK",
          "aircraft": [
            {
              "id": "a1",
              "aircraftId": "N152SP",
              "aircraftType": "C172",
              "transponderMode": "C",
              "startingConditions": { "type": "OnRunway", "runway": "28R" },
              "airportId": "OAK",
              "flightplan": {
                "rules": "VFR", "departure": "KOAK", "destination": "KOAK", "cruiseAltitude": 1500, "cruiseSpeed": 100,
                "route": "", "remarks": "", "aircraftType": "C172"
              }
            }
          ]
        }
        """;

    [Fact]
    public void LoadedAndNeverTicked_ALinedUpDepartureIsOfferedItsTakeoff()
    {
        TestVnasData.EnsureInitialized();
        ArtccConfigRoot zoa = Assert.IsType<ArtccConfigRoot>(TestArtccConfig.LoadZoa());
        SimulationEngine engine = AiTestFixture.Load(LinedUpAtOak, zoa, 7, []);
        AircraftState aircraft = Assert.Single(engine.World.GetSnapshot());

        engine.AfterLoadedAircraftPlaced(aircraft);

        Assert.Equal(AircraftSituation.LinedUp, aircraft.Situation.Current);
        Assert.True(aircraft.Situation.Flags.HasFlag(SituationFlags.TakesTakeoffClearance), "the takeoff clearance is not offered");
        Assert.False(aircraft.Situation.Flags.HasFlag(SituationFlags.TakesLineUp), "the line-up it has is offered again");
        Assert.Equal("28R", aircraft.Situation.DepartureClearanceRunway);
    }

    [Theory]
    [InlineData("REL N152SP")]
    [InlineData("HFROFF OAK")]
    public void ReleasedWhilePaused_IsOfferedBothClearances(string release)
    {
        SimulationEngine engine = ParkedIfr();
        Send(engine, "", "HFR OAK");
        Send(engine, AiTestFixture.Callsign, "TAXIAUTO 28R");
        Assert.Equal(SituationFlags.None, Offered(engine));

        Send(engine, "", release);

        Assert.Equal(Both, Offered(engine));
    }

    [Fact]
    public void HeldForReleaseWhilePaused_IsOfferedNeither()
    {
        SimulationEngine engine = ParkedIfr();
        Send(engine, AiTestFixture.Callsign, "TAXIAUTO 28R");
        Assert.Equal(Both, Offered(engine));

        Send(engine, "", "HFR OAK");

        Assert.Equal(SituationFlags.None, Offered(engine));
    }

    [Fact]
    public void TaxiAllWhilePaused_OffersBothClearances()
    {
        SimulationEngine engine = ParkedIfr();

        Send(engine, "", "TAXIALL 28R");

        Assert.Equal(Both, Offered(engine));
    }

    private const SituationFlags Both = SituationFlags.TakesTakeoffClearance | SituationFlags.TakesLineUp;

    private static SimulationEngine ParkedIfr()
    {
        TestVnasData.EnsureInitialized();
        ArtccConfigRoot zoa = Assert.IsType<ArtccConfigRoot>(TestArtccConfig.LoadZoa());
        return AiTestFixture.Load(AiTestFixture.ParkedAtOak.Replace("VFR", "IFR", StringComparison.Ordinal), zoa, 7, []);
    }

    private static void Send(SimulationEngine engine, string callsign, string command)
    {
        CommandResult result = engine.SendCommand(callsign, command);
        Assert.True(result.Success, $"{command}: {result.Message}");
    }

    private static SituationFlags Offered(SimulationEngine engine) => engine.FindAircraft(AiTestFixture.Callsign)!.Situation.Flags & Both;
}
