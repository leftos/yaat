using Xunit;
using Yaat.Sim.ControllerAi.Brains;
using Yaat.Sim.Data;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Data.Vnas;
using Yaat.Sim.Pilot;
using Yaat.Sim.Simulation;
using Yaat.Sim.Tests.ControllerAi;

namespace Yaat.Sim.Tests.Pilot;

/// <summary>
/// Two airline arrivals clear of 28L at SFO, on E and on D, with an AI ground answering, so the stand one of them asks for can be
/// read against what the other would ask for. Both draw the same stand while neither holds one. Real layout, sidecar and navdata.
/// </summary>
internal sealed class SfoTwoArrivals
{
    private const string OneParkedAtSfo = """
        {
          "id": "stand-holding", "name": "Stand holding", "artccId": "ZOA", "primaryAirportId": "SFO",
          "aircraft": [
            {
              "id": "a1", "aircraftId": "UAL9", "aircraftType": "B738", "transponderMode": "C",
              "startingConditions": { "type": "Parking", "parking": "B12" },
              "flightplan": {
                "rules": "IFR", "departure": "KSFO", "destination": "KLAX", "cruiseAltitude": 30000, "cruiseSpeed": 400,
                "route": "", "remarks": "", "aircraftType": "B738"
              }
            }
          ]
        }
        """;

    private SfoTwoArrivals(SfoGround ground, AircraftState first, AircraftState second)
    {
        Ground = ground;
        First = first;
        Second = second;
    }

    public SfoGround Ground { get; }

    public SimulationEngine Engine => Ground.Engine;

    public AircraftState First { get; }

    public AircraftState Second { get; }

    /// <summary>The pair, every command to them waiting <paramref name="reactionDelay"/> seconds; none waits at 0.</summary>
    public static SfoTwoArrivals Load(ArtccConfigRoot zoa, int reactionDelay)
    {
        SimulationEngine engine = AiTestFixture.LoadWith(OneParkedAtSfo, zoa, 7, [TestAiPositions.SfoGround(zoa)], null, p => new ObserverBrain(p));
        engine.Scenario!.CommandRunDelayMinSeconds = reactionDelay;
        engine.Scenario!.CommandRunDelayMaxSeconds = reactionDelay;
        AirportGroundLayout layout = Assert.IsType<AirportGroundLayout>(new TestAirportGroundData().GetLayout("SFO"));
        var ground = new SfoGround(engine, layout);
        // Held by neither arrival, so the first draw of both is a stand a taxi route reaches.
        SfoGroundHarness.SpawnParked(ground, "UAL10", "B738", "E3T").Ground.ParkingSpot = "E3T";
        // One second fills the roster of positions answering pilots.
        AiTestFixture.Tick(engine, 1);
        return new SfoTwoArrivals(ground, ClearOf28L(ground, "FFT2483", "E"), ClearOf28L(ground, "FFT2083", "D"));
    }

    /// <summary>Makes <paramref name="aircraft"/>'s taxi-in call and returns the stand it asks for.</summary>
    public string AskForTaxi(AircraftState aircraft)
    {
        aircraft.Ground.AwaitingTaxiInCall = true;
        AiTestFixture.TickUntil(Engine, aircraft.Callsign, ac => ac.PendingPilotRequest is { IsOpen: true, TaxiIn: true }, 6);
        return Assert.IsType<string>(aircraft.PendingPilotRequest!.ParkingName);
    }

    /// <summary>The stand <see cref="Second"/> would ask for with <see cref="First"/> out of the world.</summary>
    public string? SecondsPickWithoutTheFirst() =>
        ArrivalParkingPicker.Pick(
            Second,
            Ground.Layout,
            [.. Engine.World.GetSnapshot().Where(a => a.Callsign != First.Callsign)],
            0,
            NavigationDatabase.Instance.AirportSidecars
        );

    /// <summary>The stands taken as <see cref="Second"/> sees them.</summary>
    public HashSet<string> TakenForTheSecond() => ArrivalParkingPicker.TakenSpots(Engine.World.GetSnapshot(), Second.Callsign);

    private static AircraftState ClearOf28L(SfoGround ground, string callsign, string taxiway)
    {
        AircraftState aircraft = SfoGroundHarness.SpawnAtHoldShort(ground, callsign, "A320", ("28L", taxiway, "B"));
        aircraft.FlightPlan.Destination = "KSFO";
        return aircraft;
    }
}
