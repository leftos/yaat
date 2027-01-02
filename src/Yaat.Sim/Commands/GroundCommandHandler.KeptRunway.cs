using Yaat.Sim.Data.Airport;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Ground;
using Yaat.Sim.Phases.Tower;

namespace Yaat.Sim.Commands;

/// <summary>The departure runway a taxi clearance that names none leaves assigned.</summary>
public static partial class GroundCommandHandler
{
    /// <summary>
    /// The runway assigned before a TAXI that names none, which its fresh phase list keeps: the aircraft's departure runway. Null with none
    /// assigned, and for the runway an arrival landed on, which the departure of an aircraft back from the pattern may have used too.
    /// </summary>
    private static RunwayInfo? KeptDepartureRunway(AircraftState aircraft)
    {
        DepartureRunwayAssignment prior = CaptureDepartureRunwayAssignment(aircraft);
        return
            (!prior.IsArrival)
            && (aircraft.Phases is { AssignedRunway: { } assigned } phases)
            && string.Equals(assigned.Designator, prior.PriorDepartureRunway, StringComparison.OrdinalIgnoreCase)
            && !IsLandingRunway(phases, assigned)
            ? assigned
            : null;
    }

    /// <summary>
    /// Whether <paramref name="assigned"/> is the runway the landing on <paramref name="phases"/> was made on: the one its exit left, or
    /// before an exit the assigned one.
    /// </summary>
    private static bool IsLandingRunway(PhaseList phases, RunwayInfo assigned) =>
        phases.Phases.OfType<RunwayExitPhase>().LastOrDefault(static phase => phase.Status != PhaseStatus.Pending) is { RunwayId: { } exited }
            ? RunwayIdentifier.Parse(exited).Overlaps(assigned.Id)
            : phases.Phases.Any(static phase => (phase is LandingPhase or HelicopterLandingPhase) && (phase.Status != PhaseStatus.Pending));
}
