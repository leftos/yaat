namespace Yaat.Client.Services;

/// <summary>
/// A live-session pick: the ARTCC, the position in it to stand at, its display label, the airport to show, the ceiling and the
/// traffic filter.
/// </summary>
public sealed class LiveSessionChoice
{
    /// <summary>The ARTCC the position is of; blank in a choice remembered before it was kept, which stands for the person's own.</summary>
    public string ArtccId { get; set; } = "";

    public string PositionId { get; set; } = "";
    public string PositionLabel { get; set; } = "";
    public string AirportId { get; set; } = "";
    public int CeilingFt { get; set; }

    /// <summary>Traffic filter in <see cref="Yaat.Sim.LiveTraffic.LiveTrafficFilter"/> canonical form; empty = everything in scope.</summary>
    public string Filter { get; set; } = "";

    /// <summary>A past feed instant to open the session at (DVR); never remembered — a fresh session starts at now.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public DateTimeOffset? StartUtc { get; set; }
}
