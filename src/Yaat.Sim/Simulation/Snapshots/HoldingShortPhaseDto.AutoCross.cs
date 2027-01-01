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

    /// <summary>
    /// True once the controller told the aircraft, held here, to hold short of this runway, which a later RES does not release. Null
    /// otherwise, and in snapshots written before the field existed.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? ToldToHoldShort { get; init; }
}
