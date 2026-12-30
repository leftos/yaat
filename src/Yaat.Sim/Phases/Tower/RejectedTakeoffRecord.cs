using Yaat.Sim.Commands;
using Yaat.Sim.Simulation.Snapshots;

namespace Yaat.Sim.Phases.Tower;

/// <summary>
/// What is known of a takeoff given up during its roll, by the pilot for traffic on the runway or by the controller's cancellation: how fast it
/// had become, where and when it came to rest, and what its clearance said. A clearance declined before the roll is a
/// <see cref="RefusedTakeoff"/> instead.
/// </summary>
public sealed record RejectedTakeoffRecord
{
    /// <summary>Scenario-elapsed seconds at which the aircraft came to rest.</summary>
    public required double StoppedAtSeconds { get; init; }

    /// <summary>The highest groundspeed from the decision to the stop, knots: the crew's reaction time still adds speed.</summary>
    public required double PeakGroundSpeedKts { get; init; }

    /// <summary>The designator of the runway end it rolled from.</summary>
    public required string Runway { get; init; }

    /// <summary>
    /// The node of the hold line it entered that runway by (<see cref="AircraftGroundOps.RunwayEntryBarNodeId"/>); null when it came by none.
    /// </summary>
    public required int? DepartureBarNodeId { get; init; }

    /// <summary>The departure its clearance instructed.</summary>
    public required DepartureInstruction Departure { get; init; }

    /// <summary>The altitude its clearance assigned, feet MSL; null for none.</summary>
    public required int? AssignedAltitude { get; init; }

    /// <summary>Whether the controller cancelled the takeoff, rather than the pilot giving it up.</summary>
    public required bool ByController { get; init; }

    public RejectedTakeoffRecordDto ToSnapshot() =>
        new()
        {
            StoppedAtSeconds = StoppedAtSeconds,
            PeakGroundSpeedKts = PeakGroundSpeedKts,
            Runway = Runway,
            DepartureBarNodeId = DepartureBarNodeId,
            Departure = Departure.ToSnapshot(),
            AssignedAltitude = AssignedAltitude,
            ByController = ByController ? true : null,
        };

    public static RejectedTakeoffRecord FromSnapshot(RejectedTakeoffRecordDto dto) =>
        new()
        {
            StoppedAtSeconds = dto.StoppedAtSeconds,
            PeakGroundSpeedKts = dto.PeakGroundSpeedKts,
            Runway = dto.Runway,
            DepartureBarNodeId = dto.DepartureBarNodeId,
            Departure = DepartureInstruction.FromSnapshot(dto.Departure),
            AssignedAltitude = dto.AssignedAltitude,
            ByController = dto.ByController ?? false,
        };
}
