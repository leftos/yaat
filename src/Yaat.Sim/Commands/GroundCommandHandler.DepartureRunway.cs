using Yaat.Sim.Phases;

namespace Yaat.Sim.Commands;

/// <summary>The runway an aircraft on the ground is given to depart from.</summary>
public static partial class GroundCommandHandler
{
    /// <summary>
    /// Gives the aircraft <paramref name="runway"/> to depart from. The intersection remembered for the takeoff readback and what a
    /// refused clearance said are for <paramref name="previous"/>, so another end drops them.
    /// </summary>
    private static void AssignDepartureRunway(AircraftState aircraft, RunwayInfo runway, RunwayInfo? previous)
    {
        aircraft.Procedure.DepartureRunway = runway.Designator;
        if (!string.Equals(previous?.Designator, runway.Designator, StringComparison.OrdinalIgnoreCase))
        {
            aircraft.Phases!.LineUpIntersectionTaxiway = null;
            aircraft.Ground.RefusedTakeoff = aircraft.Ground.RefusedTakeoff?.ForAnotherRunway();
        }
    }
}
