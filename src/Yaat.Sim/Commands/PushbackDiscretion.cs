using Yaat.Sim.Data;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Phases;

namespace Yaat.Sim.Commands;

/// <summary>
/// Whether the pushback of a parked aircraft is at the pilot's discretion: it is still on its stand
/// (<see cref="StandPresence.IsStillOnStand"/>) and the airport sidecar marks that stand
/// (<see cref="AirportSidecarCatalog.IsPushbackAtDiscretion"/>).
/// </summary>
public static class PushbackDiscretion
{
    /// <summary>
    /// <see cref="AppliesTo(AircraftState, AirportGroundLayout?, AirportSidecarCatalog)"/> against the sidecar catalog of the
    /// <see cref="NavigationDatabase"/> current in this async flow; with no database initialized, no stand is marked.
    /// </summary>
    /// <param name="aircraft">The aircraft.</param>
    /// <param name="layout">The airport layout the aircraft is on, or null when it has none.</param>
    /// <returns>True when the aircraft is on a marked stand.</returns>
    public static bool AppliesTo(AircraftState aircraft, AirportGroundLayout? layout) =>
        AppliesTo(aircraft, layout, NavigationDatabase.InstanceOrNull?.AirportSidecars ?? AirportSidecarCatalog.Empty);

    /// <summary>
    /// Whether the aircraft is on a marked stand. False once it has left the stand, when there is no layout, and when its
    /// parking spot names no parking stand of the layout.
    /// </summary>
    /// <param name="aircraft">The aircraft.</param>
    /// <param name="layout">The airport layout the aircraft is on, or null when it has none.</param>
    /// <param name="sidecars">The airport sidecars the marks are read from.</param>
    /// <returns>True when the aircraft is on a marked stand.</returns>
    public static bool AppliesTo(AircraftState aircraft, AirportGroundLayout? layout, AirportSidecarCatalog sidecars)
    {
        ArgumentNullException.ThrowIfNull(aircraft);
        ArgumentNullException.ThrowIfNull(sidecars);
        if (!StandPresence.IsStillOnStand(aircraft) || (layout is null) || (aircraft.Ground.ParkingSpot is not { Length: > 0 } name))
        {
            return false;
        }

        return (layout.FindParkingByName(name) is not null) && sidecars.IsPushbackAtDiscretion(layout.AirportId, name);
    }
}
