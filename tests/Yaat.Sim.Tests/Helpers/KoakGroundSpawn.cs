using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Ground;
using Yaat.Sim.Simulation;

namespace Yaat.Sim.Tests.Helpers;

/// <summary>
/// The C700 parked at KOAK's JSX1 spot that the north-field ground tests start from: on the ground, on the airport's
/// layout, in <see cref="AtParkingPhase"/>, and already in the engine's world — so a <c>RWY 30 TAXI C B W</c> crosses
/// 28R and then 28L on taxiway B.
/// </summary>
public static class KoakGroundSpawn
{
    /// <summary>Spawns and registers <paramref name="callsign"/>'s C700 at JSX1.</summary>
    public static AircraftState C700AtJsx1(SimulationEngine engine, AirportGroundLayout layout, string callsign)
    {
        GroundNode? parking = layout.Nodes.Values.FirstOrDefault(n =>
            (n.Type == GroundNodeType.Parking || n.Type == GroundNodeType.Spot) && string.Equals(n.Name, "JSX1", StringComparison.OrdinalIgnoreCase)
        );
        Assert.NotNull(parking);

        var aircraft = new AircraftState
        {
            Callsign = callsign,
            AircraftType = "C700",
            Position = parking.Position,
            TrueHeading = parking.TrueHeading ?? new TrueHeading(0),
            Altitude = 0,
            IndicatedAirspeed = 0,
            IsOnGround = true,
            FlightPlan = new AircraftFlightPlan
            {
                Departure = "OAK",
                Destination = "OAK",
                FlightRules = "VFR",
                Altitude = PlannedAltitude.Vfr(1500),
            },
            Phases = new PhaseList(),
        };
        aircraft.Phases.Add(new AtParkingPhase());
        aircraft.Phases.Start(CommandDispatcher.BuildMinimalContext(aircraft, ActiveRunways.Empty, layout));
        aircraft.Ground.Layout = layout;
        engine.World.AddAircraft(aircraft);
        return aircraft;
    }
}
