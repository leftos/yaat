using Yaat.Sim.ControllerAi;
using Yaat.Sim.Data;
using Yaat.Sim.Data.Vnas;
using Yaat.Sim.Phases.Tower;
using Yaat.Sim.Pilot;

namespace Yaat.Sim.Commands;

/// <summary>Which side of its flight an aircraft is on, for the position a transfer names.</summary>
internal enum ContactLeg
{
    Departure,
    Arrival,
    Overflight,
}

/// <summary>
/// The airport whose positions a facility word (<c>CT TWR</c>) means for an aircraft, and the side of the flight it is on there.
/// The airport is null for an overflight and when none is known.
/// </summary>
internal readonly record struct ContactAirport(string? AirportId, ContactLeg Leg)
{
    /// <summary>
    /// On the ground the airport the aircraft is on, never the destination. Airborne the surest sign decides: an approach or a
    /// landing clearance, then a takeoff, then a STAR, then a SID, then the runways it holds, then the filed airport this ARTCC
    /// has a tower cab for, the nearer one when it has both. An approach comes first because a departure that turns back keeps its
    /// SID, its filed departure and its filed destination, a takeoff before the filed departure because an aircraft that lands
    /// elsewhere and leaves again keeps the old one, and a STAR before a SID because a flight on its arrival can still hold its SID.
    /// </summary>
    /// <param name="aircraft">The aircraft.</param>
    /// <param name="config">The ARTCC configuration.</param>
    /// <returns>The airport and the leg.</returns>
    public static ContactAirport Of(AircraftState aircraft, ArtccConfigRoot config) =>
        aircraft.IsOnGround
            ? OnTheGround(aircraft)
            : ClearedToArrive(aircraft)
                ?? TakingOff(aircraft)
                ?? OnStar(aircraft)
                ?? OnSid(aircraft)
                ?? OnAssignedRunway(aircraft)
                ?? ToDestinationRunway(aircraft, config)
                ?? OfFiledAirports(aircraft, config);

    private static ContactAirport? ClearedToArrive(AircraftState aircraft)
    {
        if ((aircraft.Phases is not { } phases) || ((phases.ActiveApproach is null) && (phases.LandingClearance is null)))
        {
            return null;
        }

        return At(FirstKnown(phases.ActiveApproach?.AirportCode, phases.AssignedRunway?.AirportId), ContactLeg.Arrival);
    }

    private static ContactAirport? TakingOff(AircraftState aircraft) =>
        aircraft.Phases?.EffectivePhase is TakeoffPhase or HelicopterTakeoffPhase or InitialClimbPhase
            ? At(FirstKnown(aircraft.Phases.AssignedRunway?.AirportId, aircraft.FlightPlan.Departure), ContactLeg.Departure)
            : null;

    private static ContactAirport? OnStar(AircraftState aircraft) =>
        string.IsNullOrEmpty(aircraft.Procedure.ActiveStarId) ? null : At(aircraft.FlightPlan.Destination, ContactLeg.Arrival);

    private static ContactAirport? OnSid(AircraftState aircraft) =>
        string.IsNullOrEmpty(aircraft.Procedure.ActiveSidId)
            ? null
            : At(FirstKnown(aircraft.FlightPlan.Departure, aircraft.Phases?.AssignedRunway?.AirportId), ContactLeg.Departure);

    private static ContactAirport? OnAssignedRunway(AircraftState aircraft)
    {
        if (aircraft.Phases?.AssignedRunway is not { } runway)
        {
            return null;
        }

        string departure = aircraft.FlightPlan.Departure;
        if (string.IsNullOrWhiteSpace(departure))
        {
            return At(runway.AirportId, string.IsNullOrEmpty(aircraft.Procedure.DepartureRunway) ? ContactLeg.Arrival : ContactLeg.Departure);
        }

        return Same(departure, runway.AirportId) ? null : At(runway.AirportId, ContactLeg.Arrival);
    }

    private static ContactAirport? ToDestinationRunway(AircraftState aircraft, ArtccConfigRoot config) =>
        (!string.IsNullOrEmpty(aircraft.Procedure.DestinationRunway) && HasCab(config, aircraft.FlightPlan.Destination))
            ? At(aircraft.FlightPlan.Destination, ContactLeg.Arrival)
            : null;

    /// <summary>Null for an unknown airport, so that a sign that names none leaves the answer to the next one.</summary>
    private static ContactAirport? At(string? airportId, ContactLeg leg) =>
        string.IsNullOrWhiteSpace(airportId) ? null : new ContactAirport(airportId, leg);

    private static string? FirstKnown(string? first, string? second) => string.IsNullOrWhiteSpace(first) ? second : first;

    private static ContactAirport OnTheGround(AircraftState aircraft)
    {
        string? surface = PilotContactRoster.SurfaceAirportOf(aircraft);
        bool landed = Same(aircraft.FlightPlan.Destination, surface) && !Same(aircraft.FlightPlan.Departure, surface);
        return new ContactAirport(surface, landed ? ContactLeg.Arrival : ContactLeg.Departure);
    }

    private static ContactAirport OfFiledAirports(AircraftState aircraft, ArtccConfigRoot config)
    {
        AircraftFlightPlan plan = aircraft.FlightPlan;
        if (string.IsNullOrWhiteSpace(plan.Departure) && string.IsNullOrWhiteSpace(plan.Destination))
        {
            return string.IsNullOrWhiteSpace(aircraft.AirportId)
                ? new ContactAirport(null, ContactLeg.Overflight)
                : new ContactAirport(aircraft.AirportId, ContactLeg.Departure);
        }

        return (HasCab(config, plan.Departure), HasCab(config, plan.Destination)) switch
        {
            (false, false) => new ContactAirport(null, ContactLeg.Overflight),
            (true, false) => new ContactAirport(plan.Departure, ContactLeg.Departure),
            (false, true) => new ContactAirport(plan.Destination, ContactLeg.Arrival),
            _ => IsNearerDestination(aircraft)
                ? new ContactAirport(plan.Destination, ContactLeg.Arrival)
                : new ContactAirport(plan.Departure, ContactLeg.Departure),
        };
    }

    private static bool IsNearerDestination(AircraftState aircraft) =>
        (DistanceNm(aircraft, aircraft.FlightPlan.Departure) is { } fromDeparture)
        && (DistanceNm(aircraft, aircraft.FlightPlan.Destination) is { } toDestination)
        && (toDestination < fromDeparture);

    private static double? DistanceNm(AircraftState aircraft, string airportId) =>
        NavigationDatabase.InstanceOrNull?.GetAirportPosition(airportId) is { } airport
            ? GeoMath.DistanceNm(aircraft.Position, new LatLon(airport.Lat, airport.Lon))
            : null;

    private static bool HasCab(ArtccConfigRoot config, string airportId) =>
        !string.IsNullOrWhiteSpace(airportId) && AiPositionResolver.IsTowered(config, airportId);

    private static bool Same(string? a, string? b) => NavigationDatabase.AirportIdsMatch(a, b);
}
