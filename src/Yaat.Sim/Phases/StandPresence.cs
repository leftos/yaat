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

    /// <summary>
    /// Whether the aircraft's push off its stand has not moved it yet: its current phase is the stand push-off
    /// (<see cref="PushbackPhase.StartsAtStand"/>), the move has not moved it (<see cref="PushbackPhase.HasMoved"/>), and it is at
    /// rest by ground speed. The speed the push commands from its start does not count. To everyone else it is a parked aircraft.
    /// </summary>
    public static bool PushWaitsOnStand(AircraftState aircraft) =>
        (aircraft.Phases?.CurrentPhase is PushbackPhase { StartsAtStand: true, HasMoved: false })
        && (aircraft.GroundSpeed < GroundConflictDetector.HeldStationarySpeedKts);

    /// <summary>
    /// Whether the aircraft's push off its stand has not moved it (<see cref="PushWaitsOnStand"/>) and waits there for an aircraft in
    /// its path (<see cref="AircraftGroundOps.TowWaitsFor"/> is not empty).
    /// </summary>
    internal static bool PushWaitsOnStandForAircraft(AircraftState aircraft) => PushWaitsOnStand(aircraft) && (aircraft.Ground.TowWaitsFor.Count > 0);

    /// <summary>
    /// Whether the aircraft has a clearance to leave its stand but has not left it, and so is a parked aircraft to everyone
    /// else: a taxi waiting on its stand (<see cref="WaitsOnStand"/>) or a push that has not moved it (<see cref="PushWaitsOnStand"/>).
    /// </summary>
    public static bool IsParkedOnStandForOthers(AircraftState aircraft) => WaitsOnStand(aircraft) || PushWaitsOnStand(aircraft);

    /// <summary>The phase name other aircraft are judged by: that of a parked aircraft while it is still on its stand.</summary>
    public static string? PhaseNameSeenByOthers(AircraftState aircraft) =>
        IsParkedOnStandForOthers(aircraft) ? AtParkingPhase.PhaseName : aircraft.Phases?.CurrentPhase?.Name;

    /// <summary>
    /// The commanded speed other aircraft are judged by, knots: none while a push has not moved the aircraft off its stand
    /// (<see cref="PushWaitsOnStand"/>), which is parked to them; the commanded speed otherwise.
    /// </summary>
    public static double? TargetSpeedSeenByOthers(AircraftState aircraft) => PushWaitsOnStand(aircraft) ? null : aircraft.Targets.TargetSpeed;
}
