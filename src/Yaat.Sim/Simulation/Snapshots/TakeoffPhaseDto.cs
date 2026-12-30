using System.Text.Json.Serialization;

namespace Yaat.Sim.Simulation.Snapshots;

public sealed class TakeoffPhaseDto : PhaseDto
{
    public required bool Airborne { get; init; }
    public required double FieldElevation { get; init; }
    public required double RunwayHeadingDeg { get; init; }
    public required double ThresholdLat { get; init; }
    public required double ThresholdLon { get; init; }
    public DepartureInstructionDto? Departure { get; init; }
    public double RollElapsedSeconds { get; init; }

    /// <summary>The brakes-held run-up a static-start type has still to hold before it releases the brakes
    /// (<see cref="Phases.Tower.TakeoffPhase.RunUpRemainingSeconds"/>); written only while one is pending, and absent reads as no
    /// run-up pending, so a snapshot taken before it existed needs no migration.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public double? RunUpRemainingSeconds { get; init; }

    /// <summary>The pending pursuit a climb armed for a lead with no runway
    /// (<see cref="Phases.Tower.TakeoffPhase.PursuesRunwaylessLeadAfterClimb"/>); written only when armed, and absent reads as
    /// false, so a snapshot taken before it existed needs no migration.</summary>
    public bool? PursuesRunwaylessLeadAfterClimb { get; init; }

    /// <summary>Whether the first ground-roll tick has still to pass. Written as true while the phase is active and it has, and as false for a
    /// phase not started yet that takes over a roll under way (<see cref="Phases.Tower.TakeoffPhase.TakingOverARoll"/>). Absent reads as
    /// a roll already begun once the phase is active, so the roll of a snapshot taken before it existed is not judged again as one that
    /// begins.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? RollYetToBegin { get; init; }
}
