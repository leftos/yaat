namespace Yaat.Sim.Data;

/// <summary>
/// Parsed video map geometry: a collection of polylines.
/// </summary>
public sealed class VideoMapData
{
    public required string MapId { get; init; }
    public required List<VideoMapLine> Lines { get; init; }
}

/// <summary>
/// A single polyline (sequence of lat/lon points) from a video map, with the ERAM filters and brightness control group
/// its feature resolved to.
/// </summary>
public sealed class VideoMapLine
{
    public required List<(double Lat, double Lon)> Points { get; init; }

    /// <summary>
    /// The ERAM filters the line is in, one bit per filter number: bit n set when the line is in filter n, n from 0 to 40.
    /// 0 means the line is in no filter, so an ERAM GeoMap never draws it.
    /// </summary>
    public ulong FilterMask { get; init; }

    /// <summary>The ERAM brightness control group the line draws in, 1 when its feature and the line defaults name none.</summary>
    public int Bcg { get; init; } = 1;

    /// <summary>
    /// Whether an ERAM GeoMap draws the line with <paramref name="activeFilters"/> on (one bit per filter number, as
    /// <see cref="FilterMask"/>): when the line is in any filter that is on, filter 0 always counting as on.
    /// </summary>
    public bool IsShownBy(ulong activeFilters) => (FilterMask & (activeFilters | 1UL)) != 0;
}
