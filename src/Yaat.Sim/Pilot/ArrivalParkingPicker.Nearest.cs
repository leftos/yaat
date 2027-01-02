using Microsoft.Extensions.Logging;
using Yaat.Sim.Commands;
using Yaat.Sim.Data;
using Yaat.Sim.Data.Airport;

namespace Yaat.Sim.Pilot;

/// <summary>A free stand and the taxi route to it, whose destination is the stand as a typed <c>TAXI @stand</c> names it.</summary>
/// <param name="Name">The stand's name.</param>
/// <param name="Route">The taxi route to the stand.</param>
public sealed record NearestStand(string Name, TaxiRoute Route);

public static partial class ArrivalParkingPicker
{
    /// <summary>
    /// The free stand with the shortest taxi route from <paramref name="start"/>; of two as long, the first name in ordinal order.
    /// The stands are those of the operator's pool (<see cref="Candidates"/>) over every parking name less the sidecar's
    /// <c>nonGateParking</c>, that no other aircraft holds (<see cref="TakenSpots"/>): a full pool gives none rather than a stand of
    /// another pool. A stand with no route is skipped. It only reads, and the same state gives the same answer.
    /// </summary>
    /// <param name="aircraft">The aircraft looking for a stand.</param>
    /// <param name="layout">The airport's ground layout.</param>
    /// <param name="start">The node the taxi starts from.</param>
    /// <param name="others">Every aircraft in the world; the aircraft itself is skipped.</param>
    /// <param name="sidecars">Supplies the airport's <c>nonGateParking</c> and <c>gaOperators</c>.</param>
    /// <returns>Null when no stand of the pool is both free and reached by a taxi route.</returns>
    public static NearestStand? Nearest(
        AircraftState aircraft,
        AirportGroundLayout layout,
        GroundNode start,
        IReadOnlyList<AircraftState> others,
        AirportSidecarCatalog sidecars
    )
    {
        NearestStand? best = null;
        int searches = 0;
        List<StandByLine> stands = FreeStandsByLine(aircraft.Callsign, layout, start, others, sidecars);
        foreach (StandByLine stand in stands)
        {
            // A route is never shorter than the straight line, so no stand from here on can beat the best one.
            if ((best is not null) && (stand.LineNm >= best.Route.TotalDistanceNm))
            {
                break;
            }

            searches++;
            if ((RouteToStand(aircraft, layout, start, stand) is { } found) && IsNearer(found, best))
            {
                best = found;
            }
        }

        Log.NearestFreeStand(aircraft.Callsign, best?.Name ?? "(none)", searches, stands.Count);
        return best;
    }

    /// <summary>The pool's free stands, the one nearest <paramref name="start"/> in a straight line first.</summary>
    private static List<StandByLine> FreeStandsByLine(
        string callsign,
        AirportGroundLayout layout,
        GroundNode start,
        IReadOnlyList<AircraftState> others,
        AirportSidecarCatalog sidecars
    )
    {
        IReadOnlySet<string> nonGate = sidecars.GetNonGateParking(layout.AirportId);
        List<string> names = [.. ParkingNames(layout).Where(n => !nonGate.Contains(n))];
        HashSet<string> taken = TakenSpots(others, callsign);
        var stands = new List<StandByLine>();
        foreach (string name in Candidates(callsign, names, sidecars.GetGaOperators(layout.AirportId)))
        {
            if (!taken.Contains(name) && (layout.FindParkingByName(name) is { } node))
            {
                stands.Add(new StandByLine(name, node, GeoMath.DistanceNm(start.Position, node.Position)));
            }
        }

        return [.. stands.OrderBy(s => s.LineNm).ThenBy(s => s.Name, StringComparer.Ordinal)];
    }

    private static NearestStand? RouteToStand(AircraftState aircraft, AirportGroundLayout layout, GroundNode start, StandByLine stand)
    {
        AircraftCategory category = AircraftCategorization.Categorize(aircraft.AircraftType);
        WakeTurbulenceData.WakeClass wake = WakeTurbulenceData.WakeClassForType(aircraft.AircraftType, category);
        if (TaxiPathfinder.FindRoute(layout, start.Id, stand.Node.Id, category, wake) is not { } route)
        {
            return null;
        }

        var toStand = new TaxiCommand(Path: [], HoldShorts: [], Expedite: false, DestinationParking: stand.Name);
        return new NearestStand(stand.Name, GroundCommandHandler.SetDestination(route, toStand));
    }

    private static bool IsNearer(NearestStand found, NearestStand? best)
    {
        if (best is null)
        {
            return true;
        }

        int byLength = found.Route.TotalDistanceNm.CompareTo(best.Route.TotalDistanceNm);
        return (byLength < 0) || ((byLength == 0) && (string.CompareOrdinal(found.Name, best.Name) < 0));
    }

    /// <summary>A stand and how far it lies from the start in a straight line.</summary>
    private sealed record StandByLine(string Name, GroundNode Node, double LineNm);
}

internal static partial class ArrivalParkingPickerLog
{
    [LoggerMessage(
        Level = LogLevel.Debug,
        Message = "[TaxiIn] {Callsign}: nearest free stand {Stand}, after {Searches} route searches of {Free} free stands"
    )]
    internal static partial void NearestFreeStand(this ILogger logger, string callsign, string stand, int searches, int free);
}
