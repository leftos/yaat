using Microsoft.Extensions.Logging;
using Yaat.Sim.Data;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Phases;
using Yaat.Sim.Simulation;

namespace Yaat.Sim.Commands;

/// <summary>Resolves airports, runways, field elevations and taxiway intersections, and builds the minimal phase context.</summary>
public static partial class CommandDispatcher
{
    internal static string ResolveAirport(AircraftState aircraft) => ResolveAirport(aircraft.FlightPlan.Destination, aircraft.Phases?.AssignedRunway);

    /// <summary>
    /// <see cref="ResolveAirport(AircraftState)"/> from its two inputs, for a reader that tracks its own destination and
    /// assigned runway (a scenario load reading its presets in order) instead of writing the aircraft.
    /// </summary>
    internal static string ResolveAirport(string? destination, RunwayInfo? assignedRunway)
    {
        // Try destination airport from flight plan
        if (!string.IsNullOrWhiteSpace(destination))
        {
            string dest = destination;
            return dest.StartsWith('K') && dest.Length == 4 ? dest[1..] : dest;
        }

        // Try assigned runway's airport
        if (assignedRunway is { } rwy)
        {
            string apt = rwy.AirportId;
            return apt.StartsWith('K') && apt.Length == 4 ? apt[1..] : apt;
        }

        return "";
    }

    internal static PhaseContext BuildMinimalContext(AircraftState aircraft, ActiveRunways activeRunways, AirportGroundLayout? groundLayout = null)
    {
        AircraftCategory cat = AircraftCategorization.Categorize(aircraft.AircraftType);
        RunwayInfo? runway = aircraft.Phases?.AssignedRunway;
        return new PhaseContext
        {
            Aircraft = aircraft,
            ActiveRunways = activeRunways,
            Targets = aircraft.Targets,
            Category = cat,
            DeltaSeconds = 0,
            Runway = runway,
            FieldElevation = runway?.ElevationFt ?? ResolveFieldElevation(aircraft, groundLayout),
            GroundLayout = groundLayout,
            Logger = Log,
        };
    }

    /// <summary>
    /// Field elevation (ft MSL) for an aircraft without an assigned runway — parked, taxiing, or a
    /// helicopter air-taxi / relocation with no runway. Resolves the operating airport's elevation
    /// rather than defaulting to 0 MSL, so a heli air-taxiing to a helipad descends to field level
    /// (at a non-sea-level airport, nowhere near 0). Prefers <see cref="AircraftState.AirportId"/>
    /// (the aircraft's field: its spawn airport, then the field it last touched down on), then the ground-layout airport, then the
    /// flight-plan departure/destination.
    /// </summary>
    internal static double ResolveFieldElevation(AircraftState aircraft, AirportGroundLayout? groundLayout)
    {
        NavigationDatabase navDb = NavigationDatabase.Instance;
        if (aircraft.AirportId is { Length: > 0 } operatingAirport && navDb.GetAirportElevation(operatingAirport) is { } opElev)
        {
            return opElev;
        }
        if (groundLayout?.AirportId is { Length: > 0 } layoutAirport && navDb.GetAirportElevation(layoutAirport) is { } layoutElev)
        {
            return layoutElev;
        }
        if (aircraft.FlightPlan.Departure is { Length: > 0 } departure && navDb.GetAirportElevation(departure) is { } depElev)
        {
            return depElev;
        }
        if (aircraft.FlightPlan.Destination is { Length: > 0 } destination && navDb.GetAirportElevation(destination) is { } destElev)
        {
            return destElev;
        }
        return 0;
    }

    internal static RunwayInfo? ResolveRunway(AircraftState aircraft, string runwayId)
    {
        RunwayInfo? result = FindRunway(aircraft, runwayId);
        if (result is null)
        {
            LogRunwayLookupMiss(aircraft, runwayId);
        }

        return result;
    }

    /// <summary>
    /// <see cref="ResolveRunway"/>'s miss warning, for a caller that ran <see cref="FindRunway"/> itself and knows the miss is a
    /// real error rather than the expected answer.
    /// </summary>
    internal static void LogRunwayLookupMiss(AircraftState aircraft, string runwayId)
    {
        if (RunwayAirportId(aircraft) is { } airportId)
        {
            var parsed = RunwayIdentifier.Parse(runwayId);
            Log.RunwayLookupFailedForRunwayNot(aircraft.Callsign, runwayId, airportId, parsed.End1, parsed.End2);
        }
    }

    /// <summary>
    /// The runway <paramref name="runwayId"/> names at the airport <see cref="ResolveRunway"/> reads it at, or <c>null</c>:
    /// the same lookup without its warning on a miss, for a reader that only asks (a scenario load reading its presets).
    /// A combined hold-short id ("28R/10L") resolves on whichever end the airport has.
    /// </summary>
    internal static RunwayInfo? FindRunway(AircraftState aircraft, string runwayId)
    {
        if (RunwayAirportId(aircraft) is not { } airportId)
        {
            return null;
        }

        NavigationDatabase navDb = NavigationDatabase.Instance;
        var parsed = RunwayIdentifier.Parse(runwayId);
        return navDb.GetRunway(airportId, parsed.End1) ?? navDb.GetRunway(airportId, parsed.End2);
    }

    /// <summary>
    /// The airport a runway id resolves at. An aircraft physically on the ground departs/taxis on the airport its wheels are
    /// on — never on a filed destination. Prefer the physical/operational airport (mirrors SimulationEngine.ResolveGroundLayout)
    /// before the flight-plan fields, so a VFR plan filed with only a destination (e.g. KAPC while parked at OAK) does not send
    /// the runway lookup to the wrong airport and reject CTO/RWY/TAXI-to-runway. Empty strings are treated as null.
    /// </summary>
    private static string? RunwayAirportId(AircraftState aircraft) =>
        aircraft.Phases?.AssignedRunway?.AirportId is { Length: > 0 } assignedApt ? assignedApt
        : aircraft.AirportId is { Length: > 0 } operatingApt ? operatingApt
        : aircraft.Ground.Layout?.AirportId is { Length: > 0 } layoutApt ? layoutApt
        : aircraft.FlightPlan.Departure is { Length: > 0 } dep ? dep
        : aircraft.FlightPlan.Destination is { Length: > 0 } dest ? dest
        : null;

    /// <summary>
    /// The airport a pattern entry's runway is at because the transmission named it (<see cref="DispatchContext.DestinationNamed"/>): the
    /// destination the aircraft has now, a later <c>APT</c>'s included. Null when none was named.
    /// </summary>
    private static string? NamedAirport(AircraftState aircraft, DispatchContext ctx) =>
        (ctx.DestinationNamed && (aircraft.FlightPlan.Destination is { Length: > 0 } destination)) ? destination : null;

    internal static string RunwayLabel(AircraftState aircraft) => RunwayLabel(aircraft.Phases?.AssignedRunway);

    /// <summary>The <c>, Runway 28L</c> suffix a readback carries for <paramref name="runway"/>; empty for none.</summary>
    internal static string RunwayLabel(RunwayInfo? runway) =>
        runway is not null ? $", Runway {RunwayIdentifier.ToDisplayDesignator(runway.Designator)}" : "";

    internal static GroundNode? FindTaxiwayIntersection(AirportGroundLayout layout, string taxiway1, string taxiway2)
    {
        foreach (GroundNode node in layout.Nodes.Values)
        {
            bool hasTwy1 = false;
            bool hasTwy2 = false;
            foreach (IGroundEdge edge in node.Edges)
            {
                if (edge.MatchesTaxiway(taxiway1))
                {
                    hasTwy1 = true;
                }

                if (edge.MatchesTaxiway(taxiway2))
                {
                    hasTwy2 = true;
                }

                if (hasTwy1 && hasTwy2)
                {
                    return node;
                }
            }
        }

        return null;
    }
}

internal static partial class CommandDispatcherResolversLog
{
    [LoggerMessage(
        Level = LogLevel.Warning,
        Message = "Runway lookup failed for {Aircraft}: runway '{RunwayId}' not found at {Airport} (tried '{End1}' and '{End2}')"
    )]
    internal static partial void RunwayLookupFailedForRunwayNot(
        this ILogger logger,
        string aircraft,
        string runwayId,
        string airport,
        string end1,
        string end2
    );
}
