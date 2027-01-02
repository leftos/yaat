using System.Text.Json.Serialization;

namespace Yaat.Sim.Simulation.Snapshots;

/// <summary>How the climb left the departure it was cleared for.</summary>
public sealed partial class InitialClimbPhaseDto
{
    /// <summary>A vector or a direct turned the aircraft off the departure; written only when true, and absent it reads false.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? VectoredOffDeparture { get; init; }
}
