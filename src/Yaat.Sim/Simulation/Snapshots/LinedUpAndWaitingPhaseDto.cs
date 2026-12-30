using System.Text.Json.Serialization;

namespace Yaat.Sim.Simulation.Snapshots;

public sealed class LinedUpAndWaitingPhaseDto : PhaseDto
{
    public DepartureInstructionDto? Departure { get; init; }
    public int? AssignedAltitude { get; init; }

    /// <summary>The wait a takeoff clearance put in. Left out while false; earlier snapshots restore false.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool BuiltForTakeoff { get; init; }
}
