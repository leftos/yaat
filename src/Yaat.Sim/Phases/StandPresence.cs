using Yaat.Sim.Phases.Ground;

namespace Yaat.Sim.Phases;

/// <summary>
/// Whether an aircraft is still on its stand: parked there (<see cref="AtParkingPhase"/>), or cleared to taxi and waiting there
/// because a parked aircraft blocks its first turn (<see cref="TaxiingPhase.WaitsOnStand"/>). To everyone else the two are one
/// parked aircraft.
/// </summary>
internal static class StandPresence
{
    /// <summary>Whether the aircraft is parked at its stand or waits on it with a taxi clearance.</summary>
    public static bool IsStillOnStand(AircraftState aircraft) => (aircraft.Phases?.CurrentPhase is AtParkingPhase) || WaitsOnStand(aircraft);

    /// <summary>Whether the aircraft waits on its stand with a taxi clearance (<see cref="TaxiingPhase.WaitsOnStand"/>).</summary>
    public static bool WaitsOnStand(AircraftState aircraft) => aircraft.Phases?.CurrentPhase is TaxiingPhase { WaitsOnStand: true };

    /// <summary>The phase name other aircraft are judged by: that of a parked aircraft while it is still on its stand.</summary>
    public static string? PhaseNameSeenByOthers(AircraftState aircraft) =>
        WaitsOnStand(aircraft) ? AtParkingPhase.PhaseName : aircraft.Phases?.CurrentPhase?.Name;
}
