using System.Text.Json;
using Xunit;
using Yaat.Sim.Authoring.Strips;
using Yaat.Sim.Scenarios;

namespace Yaat.Sim.Tests.Authoring.Strips;

/// <summary>
/// The strip editor's two labels that read the loader's gate. An aircraft the loader drops is never an arrival and never
/// gets a spawn target, even when its start looks like an airborne arrival by the ground gate alone: no coordinates, or a
/// fix that does not resolve.
/// </summary>
public class StripCommandTextTests
{
    private const string PrimaryAirportId = "OAK";

    private const string DropScenarioJson = """
        {
          "id": "strip-command-text-drop",
          "name": "Dropped arrivals",
          "primaryAirportId": "OAK",
          "aircraft": [
            { "id": "nocoords", "aircraftId": "DROP1", "aircraftType": "B738", "airportId": "OAK",
              "startingConditions": { "type": "Coordinates", "altitude": 35000, "speed": 250 },
              "flightplan": { "rules": "IFR", "departure": "KSEA", "destination": "KOAK", "cruiseAltitude": 35000 } },
            { "id": "badfix", "aircraftId": "DROP2", "aircraftType": "B738", "airportId": "OAK",
              "startingConditions": { "type": "FixOrFrd", "fix": "ZZZZZ", "altitude": 6000, "speed": 250 },
              "flightplan": { "rules": "IFR", "departure": "KSEA", "destination": "KOAK", "cruiseAltitude": 6000 } }
          ]
        }
        """;

    public StripCommandTextTests()
    {
        TestVnasData.EnsureInitialized();
    }

    [Fact]
    public void AnAircraftTheLoaderDrops_IsNoArrival_AndGetsNoSpawnTarget()
    {
        Scenario scenario = JsonSerializer.Deserialize<Scenario>(DropScenarioJson, ScenarioLoader.JsonOptions)!;
        var inputs = new StripCheckInputs(null, "OAK_TWR", "TWR", PrimaryAirportId);

        Assert.Equal(2, scenario.Aircraft.Count);
        foreach (ScenarioAircraft aircraft in scenario.Aircraft)
        {
            Assert.True(ScenarioLoader.IsAirborneSpawn(aircraft, PrimaryAirportId), $"{aircraft.AircraftId} is airborne by the ground gate");
            Assert.False(ScenarioLoader.WillLoad(aircraft), $"{aircraft.AircraftId} should not load");
            Assert.False(StripCommandText.IsArrival(aircraft, PrimaryAirportId));
            Assert.Null(StripCommandText.ArrivalStripId(aircraft, PrimaryAirportId));
            Assert.Same(StripSpawnTarget.None, StripSpawnDefault.Resolve(inputs, aircraft, assignment: null));
        }
    }
}
