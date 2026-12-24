using Microsoft.Extensions.Logging;

namespace Yaat.Sim.Commands;

/// <summary>
/// Whether a direct that skips fixes of the cleared approach stays on the published path: every skipped leg's course lies
/// within <see cref="MaxLegOffsetDeg"/> of the direct track and every skipped fix within <see cref="MaxCrossTrackNm"/> of it.
/// On it, the aircraft may descend by the published altitudes (AIM 5-4-6.h.1); off it, it holds the last assigned altitude
/// to the fix (AIM 5-4-7.f).
/// </summary>
internal static class ApproachOnPath
{
    private static readonly ILogger Log = SimLog.CreateLogger("ApproachOnPath");

    /// <summary>The most a skipped leg's course may differ from the direct track: a YAAT convention, not an FAA figure.</summary>
    private const double MaxLegOffsetDeg = 5.0;

    /// <summary>The most a skipped fix may lie off the direct track: a YAAT convention, not an FAA figure.</summary>
    private const double MaxCrossTrackNm = 1.0;

    /// <summary>Floating-point slack, so a value at a limit counts as within it.</summary>
    private const double Slack = 1e-9;

    /// <summary>
    /// Whether the direct from <paramref name="from"/> to <paramref name="toFix"/> stays on the published path past
    /// <paramref name="skippedFixes"/>, in order. The direct track is the initial great-circle bearing from
    /// <paramref name="from"/> to <paramref name="toFix"/>; the skipped legs run between consecutive fixes of the skipped ones
    /// followed by <paramref name="toFix"/>. With no fix skipped, true.
    /// </summary>
    internal static bool OnPublishedPath(LatLon from, IReadOnlyList<LatLon> skippedFixes, LatLon toFix)
    {
        if (skippedFixes.Count == 0)
        {
            return true;
        }

        double track = GeoMath.BearingTo(from, toFix);
        double worstLegDeg = 0;
        double worstCrossNm = 0;
        for (int i = 0; i < skippedFixes.Count; i++)
        {
            LatLon end = (i + 1 < skippedFixes.Count) ? skippedFixes[i + 1] : toFix;
            worstLegDeg = Math.Max(worstLegDeg, LegOffsetDeg(track, skippedFixes[i], end));
            worstCrossNm = Math.Max(worstCrossNm, CrossTrackNm(from, toFix, skippedFixes[i]));
        }

        bool onPath = (worstLegDeg <= MaxLegOffsetDeg + Slack) && (worstCrossNm <= MaxCrossTrackNm + Slack);
        Log.ApproachOnPathTrackWorstLegDegWorst(track, worstLegDeg, worstCrossNm, onPath ? "on the published path" : "off it");

        return onPath;
    }

    /// <summary>
    /// How far, in degrees (0-180), the course from <paramref name="start"/> to <paramref name="end"/> differs from
    /// <paramref name="track"/>.
    /// </summary>
    internal static double LegOffsetDeg(double track, LatLon start, LatLon end)
    {
        double diff = Math.Abs(GeoMath.BearingTo(start, end) - track) % 360.0;
        return (diff > 180.0) ? 360.0 - diff : diff;
    }

    /// <summary>
    /// How far, in nm, <paramref name="point"/> lies off the great circle from <paramref name="from"/> to <paramref name="to"/>.
    /// </summary>
    internal static double CrossTrackNm(LatLon from, LatLon to, LatLon point)
    {
        double angular = GeoMath.DistanceNm(from.Lat, from.Lon, point.Lat, point.Lon) / GeoMath.EarthRadiusNm;
        double offset = (GeoMath.BearingTo(from, point) - GeoMath.BearingTo(from, to)) * Math.PI / 180.0;
        return Math.Abs(Math.Asin(Math.Sin(angular) * Math.Sin(offset)) * GeoMath.EarthRadiusNm);
    }
}

internal static partial class ApproachOnPathLog
{
    [LoggerMessage(
        Level = LogLevel.Debug,
        Message = "[ApproachOnPath] track {Track:F1}: worst leg {Leg:F2} deg, worst fix {Cross:F3} nm off: {Verdict}"
    )]
    internal static partial void ApproachOnPathTrackWorstLegDegWorst(this ILogger logger, double track, double leg, double cross, string verdict);
}
