namespace Yaat.Sim.Commands;

/// <summary>
/// Whether an altitude assignment is a climb or a descent, judged against the aircraft's actual altitude rather than the command
/// the controller typed: a CM below the present altitude is a descent, a DM above it a climb. The RSP
/// (<see cref="FlightCommandHandler"/>) and the pilot's readback (<see cref="Pilot.PilotResponder"/>) both ask here, so the two
/// texts can never pick different verbs.
/// </summary>
internal static class AltitudeDirection
{
    /// <summary>True when <paramref name="targetAltitude"/> is below the aircraft's altitude; an equal altitude is a climb.</summary>
    internal static bool Descends(AircraftState aircraft, int targetAltitude) => aircraft.Altitude > targetAltitude;

    /// <summary>"Descend and maintain" or "Climb and maintain", by <see cref="Descends"/>.</summary>
    internal static string MaintainVerb(AircraftState aircraft, int targetAltitude) =>
        Descends(aircraft, targetAltitude) ? "Descend and maintain" : "Climb and maintain";
}
