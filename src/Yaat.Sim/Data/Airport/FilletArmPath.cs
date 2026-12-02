namespace Yaat.Sim.Data.Airport;

/// <summary>
/// Distances along a fillet corner's arm path (<see cref="FilletCornerReport.ArmPathA"/>): the one judge of how far along a
/// bent arm a point lies, shared by the fillet report's tangent distances and the Airport Editor's tangent handle drag.
/// </summary>
public static class FilletArmPath
{
    /// <summary>
    /// How far along the path a point lies: the along-path distance of the nearest point on the polyline, each leg judged on
    /// a local flat-earth plane (the nearest leg wins; on a tie, the one nearer the apex).
    /// </summary>
    /// <param name="path">The arm path, from the apex outward, its distances rising.</param>
    /// <param name="point">The point.</param>
    /// <returns>The distance, feet, held to the path: 0 for a one-point path.</returns>
    /// <exception cref="ArgumentOutOfRangeException">The path is empty.</exception>
    public static double ProjectFeet(IReadOnlyList<FilletArmPoint> path, LatLon point)
    {
        ArgumentNullException.ThrowIfNull(path);
        ArgumentOutOfRangeException.ThrowIfZero(path.Count);
        double bestOffFt = double.MaxValue;
        double alongFt = 0.0;
        for (int i = 1; i < path.Count; i++)
        {
            FilletArmPoint from = path[i - 1];
            FilletArmPoint to = path[i];
            (double fraction, double offFt) = ProjectOntoLeg(PositionOf(from), PositionOf(to), point);
            if (offFt < bestOffFt)
            {
                bestOffFt = offFt;
                alongFt = from.DistanceFt + (fraction * (to.DistanceFt - from.DistanceFt));
            }
        }

        return (path.Count < 2) ? 0.0 : Math.Clamp(alongFt, path[0].DistanceFt, path[^1].DistanceFt);
    }

    /// <summary>The point a distance along the path, interpolated within its leg.</summary>
    /// <param name="path">The arm path, from the apex outward, its distances rising; at least one point.</param>
    /// <param name="feet">The distance along the path, feet; held to the path's first and last points.</param>
    /// <returns>The point.</returns>
    /// <exception cref="ArgumentOutOfRangeException">The path is empty.</exception>
    public static LatLon PointAt(IReadOnlyList<FilletArmPoint> path, double feet)
    {
        ArgumentNullException.ThrowIfNull(path);
        ArgumentOutOfRangeException.ThrowIfZero(path.Count);
        double held = Math.Clamp(feet, path[0].DistanceFt, path[^1].DistanceFt);
        for (int i = 1; i < path.Count; i++)
        {
            FilletArmPoint from = path[i - 1];
            FilletArmPoint to = path[i];
            if (held <= to.DistanceFt)
            {
                double legFt = to.DistanceFt - from.DistanceFt;
                double t = (legFt > 0.0) ? (held - from.DistanceFt) / legFt : 0.0;
                return new LatLon(from.Lat + (t * (to.Lat - from.Lat)), from.Lon + (t * (to.Lon - from.Lon)));
            }
        }

        return PositionOf(path[^1]);
    }

    private static LatLon PositionOf(FilletArmPoint point) => new(point.Lat, point.Lon);

    // Where at projects onto the leg from..to, as the fraction of the leg (clamped to it) and the feet off it, on a local
    // flat-earth plane: a leg is a few hundred feet at most, where the plane's error is far under a foot.
    private static (double Fraction, double OffFt) ProjectOntoLeg(LatLon from, LatLon to, LatLon at)
    {
        double ftPerDegLat = 60.0 * GeoMath.FeetPerNm;
        double ftPerDegLon = ftPerDegLat * Math.Cos(from.Lat * Math.PI / 180.0);
        double legX = (to.Lon - from.Lon) * ftPerDegLon;
        double legY = (to.Lat - from.Lat) * ftPerDegLat;
        double atX = (at.Lon - from.Lon) * ftPerDegLon;
        double atY = (at.Lat - from.Lat) * ftPerDegLat;
        double lengthSq = (legX * legX) + (legY * legY);
        double fraction = (lengthSq > 0.0) ? Math.Clamp(((atX * legX) + (atY * legY)) / lengthSq, 0.0, 1.0) : 0.0;
        double offX = atX - (fraction * legX);
        double offY = atY - (fraction * legY);
        return (fraction, Math.Sqrt((offX * offX) + (offY * offY)));
    }
}
