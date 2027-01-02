using Yaat.Sim.Commands;
using Yaat.Sim.Simulation.Snapshots;

namespace Yaat.Sim.Phases.Tower;

/// <summary>
/// A takeoff clearance the pilot refused, at its bar (<see cref="DepartureBarRefusal"/>) or lined up before the roll
/// (<see cref="RejectedTakeoff.AwaitsAnotherClearance"/>): when, and what the clearance said. It also stands for a takeoff given up during the
/// roll (<see cref="RejectedTakeoffRecord"/>) once the pilot is back at the runway's beginning by the simulated tower's order: when he came to hold
/// there, and what the clearance said.
/// </summary>
/// <param name="AtSeconds">Scenario-elapsed seconds of the refusal, or of the hold at the end of the taxi back.</param>
/// <param name="Departure">
/// The departure it instructed; a <see cref="DefaultDeparture"/> when it was for another runway than the aircraft departs from now.
/// </param>
/// <param name="AssignedAltitude">The altitude it assigned, feet MSL; null for none.</param>
public sealed record RefusedTakeoff(double AtSeconds, DepartureInstruction Departure, int? AssignedAltitude)
{
    /// <summary>The refusal once the aircraft departs from another runway: what the clearance said was for the one before.</summary>
    public RefusedTakeoff ForAnotherRunway() => new(AtSeconds, new DefaultDeparture(), AssignedAltitude: null);

    public RefusedTakeoffDto ToSnapshot() =>
        new()
        {
            AtSeconds = AtSeconds,
            Departure = Departure.ToSnapshot(),
            AssignedAltitude = AssignedAltitude,
        };

    public static RefusedTakeoff FromSnapshot(RefusedTakeoffDto dto) =>
        new(dto.AtSeconds, DepartureInstruction.FromSnapshot(dto.Departure), dto.AssignedAltitude);
}
