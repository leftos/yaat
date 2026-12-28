using Yaat.Sim.Data;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Ground;

namespace Yaat.Sim.Tests.Soak;

/// <summary>Hand-placed ground aircraft at the real OAK 28R bar, for the throughput classifier and sampler tests.</summary>
internal static class GroundStagings
{
    public static (AirportGroundLayout Layout, RunwayInfo Runway, GroundNode Bar) Oak28R() =>
        RunwayBarFixture.RunwayBar("OAK", "28R") ?? throw new InvalidOperationException("no OAK 28R bar");

    public static RunwayInfo Oak28L() => NavigationDatabase.Instance.GetRunway("OAK", "28L") ?? throw new InvalidOperationException("no OAK 28L");

    public static LatLon BesideBar => GeoMath.ProjectPoint(Oak28R().Bar.Position, new TrueHeading(90), 0.2);

    public static AircraftState OnGround(string callsign, LatLon position, Phase phase)
    {
        var aircraft = new AircraftState
        {
            Callsign = callsign,
            AircraftType = "B738",
            Position = position,
            IsOnGround = true,
            AirportId = "OAK",
            FlightPlan = new AircraftFlightPlan
            {
                FlightRules = "IFR",
                Departure = "KOAK",
                Destination = "KLAX",
            },
        };
        Enter(aircraft, phase);
        return aircraft;
    }

    /// <summary>Puts the aircraft in <paramref name="phase"/>, keeping its assigned runway.</summary>
    public static void Enter(AircraftState aircraft, Phase phase)
    {
        RunwayInfo? runway = aircraft.Phases?.AssignedRunway;
        aircraft.Phases = new PhaseList { AssignedRunway = runway };
        aircraft.Phases.Add(phase);
    }

    public static AircraftState HoldingShort(string callsign, HoldShortReason reason, string? target = null)
    {
        (_, RunwayInfo runway, GroundNode bar) = Oak28R();
        var point = new HoldShortPoint
        {
            NodeId = bar.Id,
            Reason = reason,
            TargetName = target ?? runway.Designator,
        };
        AircraftState holding = OnGround(callsign, bar.Position, new HoldingShortPhase(point, HoldShortArrival.HeldShort));
        holding.Phases!.AssignedRunway = runway;
        return holding;
    }

    public static AircraftState Taxier(string callsign, string? yieldTo)
    {
        AircraftState taxier = OnGround(callsign, BesideBar, new TaxiingPhase());
        taxier.Ground.AutoYieldTarget = yieldTo;
        return taxier;
    }
}
