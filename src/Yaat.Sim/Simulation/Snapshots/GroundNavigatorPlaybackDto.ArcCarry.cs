using System.Text.Json.Serialization;

namespace Yaat.Sim.Simulation.Snapshots;

/// <summary>The travel a held arc playback owes, as <see cref="GroundNavigatorPlaybackDto"/> carries it.</summary>
public sealed partial class GroundNavigatorPlaybackDto
{
    /// <summary>
    /// Travel (ft) physics drove that arc playback has still to play, left by a pass whose speed limit held the aircraft; the
    /// next pass that plays adds it to its step. Null when nothing is owed, and in snapshots written before the field existed,
    /// both read as zero. Not written while null, so such a snapshot — every snapshot 0 — serializes exactly as it did before
    /// the field existed (yaat-server pins snapshot 0's hash).
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public double? ArcUnplayedFt { get; init; }
}
