using Yaat.ControllerAi.Coordination;
using Yaat.Sim.ControllerAi.Gates;
using Yaat.Sim.ControllerAi.Knowledge;
using Yaat.Sim.Data;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Phases;

namespace Yaat.Sim.ControllerAi.Host;

/// <summary>
/// One tick's traffic, as the core's rules for borrowed stretches ask about it: a departure off one of the stretch's runways is in the way
/// from its takeoff clearance until its tail is past the stretch (<see cref="StretchDepartures"/>), whether or not the runway still departs.
/// </summary>
/// <param name="tick">The tick.</param>
internal sealed class TickStretchChecks(AiTickContext tick) : IStretchChecks
{
    public bool IsThere(string aircraftId) => tick.Snapshot.Any(aircraft => string.Equals(aircraft.Callsign, aircraftId, StringComparison.Ordinal));

    public bool IsFreeToGo(string aircraftId) =>
        tick.Snapshot.FirstOrDefault(aircraft => string.Equals(aircraft.Callsign, aircraftId, StringComparison.Ordinal)) is { } found
        && StretchRows.IsFreeToGo(found);

    public StretchCheck CheckOf(string fieldId, string stretch)
    {
        AirportGroundLayout layout = LayoutOf(fieldId);
        BorrowedStretch known = StretchRows.KnownAt(layout).First(other => string.Equals(other.Name, stretch, StringComparison.Ordinal));
        StretchOnMap onMap =
            StretchRows.OnMap(layout, known) ?? throw new InvalidOperationException($"{stretch} was asked for and is not on the map of {fieldId}");
        List<AircraftState> traffic = [.. tick.Snapshot.OrderBy(aircraft => aircraft.Callsign, StringComparer.Ordinal)];
        foreach (string end in known.WhileDeparting)
        {
            RunwayInfo runway = RunwayOf(fieldId, end);
            double pastFt = onMap.Nodes.Max(node => GateTraffic.AlongFt(layout.Nodes[node].Position, runway));
            var departures = new StretchDepartures(runway, pastFt, layout, tick.ElapsedSeconds);
            foreach (AircraftState aircraft in traffic)
            {
                if (departures.CauseOf(aircraft) is { } cause && !HoldsShortOf(aircraft, layout, known))
                {
                    return StretchCheck.BlockedBy(new StretchBlock(cause, aircraft.Callsign));
                }
            }
        }

        return StretchCheck.Safe;
    }

    /// <summary>The map of the field, which an aircraft on its ground has.</summary>
    private AirportGroundLayout LayoutOf(string fieldId) =>
        tick.Snapshot.Where(aircraft => aircraft.IsOnGround)
            .Select(tick.LayoutFor)
            .OfType<AirportGroundLayout>()
            .FirstOrDefault(layout => NavigationDatabase.AirportIdsMatch(layout.AirportId, fieldId))
        ?? throw new InvalidOperationException($"No aircraft is on the ground at {fieldId}, and a stretch was asked for there");

    private RunwayInfo RunwayOf(string fieldId, string end) =>
        tick.RunwaysFor(fieldId).FirstOrDefault(pavement => pavement.Id.Contains(end))?.ForApproach(end)
        ?? throw new InvalidOperationException($"{fieldId} has no runway {end}, which its borrowed stretch is kept clear for");

    /// <summary>
    /// Whether the aircraft is itself held short of the stretch. Its takeoff clearance waits until it is let through, so it is in nobody's
    /// way, and least of all in its own.
    /// </summary>
    private static bool HoldsShortOf(AircraftState aircraft, AirportGroundLayout layout, BorrowedStretch stretch) =>
        aircraft.IsOnGround
        && (aircraft.Ground.AssignedTaxiRoute is { } route)
        && StretchRows.EntriesOf(layout, route, [stretch]).Any(entry => AiCoordinationBus.UnclearedTaxiwayHold(aircraft, entry.HoldNode) is not null);
}
