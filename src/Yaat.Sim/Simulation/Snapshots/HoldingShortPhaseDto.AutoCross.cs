using System.Text.Json.Serialization;

namespace Yaat.Sim.Simulation.Snapshots;

public sealed partial class HoldingShortPhaseDto
{
    /// <summary>
    /// True once auto-cross found no way across from the bar for the follower held there, and the log said so: the search then goes on
    /// once a second. Null otherwise, and in snapshots written before the field existed.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? SaidNoWayAcross { get; init; }
}
