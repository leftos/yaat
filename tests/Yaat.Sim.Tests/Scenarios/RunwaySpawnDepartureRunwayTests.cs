using Xunit;
using Yaat.Sim.Data.Vnas;
using Yaat.Sim.Scenarios;

namespace Yaat.Sim.Tests.Scenarios;

/// <summary>
/// A runway spawn is lined up to depart, so it carries the runway it spawned on in
/// <see cref="AircraftProcedure.DepartureRunway"/> — the persistent field the procedure readers take (the Info column's
/// "Departing", a filed SID's runway transition, the dropped-clearance note), as the held-runway spawn already sets it.
/// </summary>
public class RunwaySpawnDepartureRunwayTests
{
    private const string Callsign = "SWA1234";

    /// <summary>One IFR departure at KOAK, lined up on 28R.</summary>
    private const string OnRunwayJson = """
        {
          "id": "runway-spawn-departure-runway",
          "name": "Runway spawn departure runway",
          "primaryAirportId": "OAK",
          "aircraft": [
            { "id": "a1", "aircraftId": "SWA1234", "aircraftType": "B738", "airportId": "OAK",
              "startingConditions": { "type": "OnRunway", "runway": "28R" },
              "flightplan": {
                "rules": "IFR", "departure": "KOAK", "destination": "KLAX", "cruiseAltitude": 35000,
                "cruiseSpeed": 450, "route": "", "remarks": "", "aircraftType": "B738"
              } }
          ]
        }
        """;

    public RunwaySpawnDepartureRunwayTests()
    {
        TestVnasData.EnsureInitialized();
    }

    [Fact]
    public void ScenarioLoad_OnRunwaySpawn_SetsProcedureDepartureRunway()
    {
        ScenarioLoadResult loaded = ScenarioLoader.Load(
            OnRunwayJson,
            new TestAirportGroundData(),
            new Random(0),
            MagneticDeclination.EvaluationDateUtc
        );

        AircraftState state = Assert.Single(loaded.AllAircraftStates);
        Assert.Equal(Callsign, state.Callsign);
        Assert.Equal("28R", state.Procedure.DepartureRunway);
    }

    [Fact]
    public void Generator_OnRunwaySpawn_SetsProcedureDepartureRunway()
    {
        var request = new SpawnRequest
        {
            Rules = FlightRulesKind.Ifr,
            Weight = WeightClass.Large,
            Engine = EngineKind.Jet,
            PositionType = SpawnPositionType.Runway,
            RunwayId = "28R",
        };

        (AircraftState? state, string? error) = AircraftGenerator.Generate(
            request,
            "OAK",
            [],
            new TestAirportGroundData().GetLayout("OAK"),
            new Random(7),
            new BeaconCodePool()
        );

        Assert.Null(error);
        Assert.NotNull(state);
        Assert.Equal("28R", state.Procedure.DepartureRunway);
    }
}
