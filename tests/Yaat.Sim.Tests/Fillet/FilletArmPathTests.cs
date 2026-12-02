using Xunit;
using Yaat.Sim.Data.Airport;

namespace Yaat.Sim.Tests.Fillet;

/// <summary>
/// Distances along a fillet corner's arm path on a real bent OAK arm: the point a distance along it projects back to that
/// distance, a point beside a leg projects onto it, and a point past either end holds to that end.
/// </summary>
public class FilletArmPathTests
{
    [Fact]
    public void ProjectFeet_OfPointAt_ReturnsTheDistance_AcrossTheBend()
    {
        IReadOnlyList<FilletArmPoint> path = BentPath();
        double bendFt = path[1].DistanceFt;
        double endFt = path[2].DistanceFt;

        foreach (double feet in (double[])[0.0, bendFt / 2.0, bendFt, (bendFt + endFt) / 2.0, endFt])
        {
            Assert.Equal(feet, FilletArmPath.ProjectFeet(path, FilletArmPath.PointAt(path, feet)), 0.5);
        }
    }

    [Fact]
    public void ProjectFeet_PastTheEnd_HoldsToTheEnd()
    {
        IReadOnlyList<FilletArmPoint> path = BentPath();
        FilletArmPoint bend = path[1];
        FilletArmPoint end = path[2];
        var past = new LatLon(end.Lat + ((end.Lat - bend.Lat) * 0.5), end.Lon + ((end.Lon - bend.Lon) * 0.5));

        Assert.Equal(end.DistanceFt, FilletArmPath.ProjectFeet(path, past), 0.5);
        Assert.Equal(new LatLon(end.Lat, end.Lon), FilletArmPath.PointAt(path, end.DistanceFt + 100.0));
    }

    [Fact]
    public void ProjectFeet_BesideTheLegPastTheBend_ReturnsThatLegsDistance()
    {
        IReadOnlyList<FilletArmPoint> path = BentPath();
        FilletArmPoint apex = path[0];
        FilletArmPoint bend = path[1];
        FilletArmPoint end = path[2];
        double midFt = (bend.DistanceFt + end.DistanceFt) / 2.0;
        LatLon mid = FilletArmPath.PointAt(path, midFt);
        double ftPerDegLat = 60.0 * GeoMath.FeetPerNm;
        double ftPerDegLon = ftPerDegLat * Math.Cos(bend.Lat * Math.PI / 180.0);
        double legX = (end.Lon - bend.Lon) * ftPerDegLon;
        double legY = (end.Lat - bend.Lat) * ftPerDegLat;
        double legFt = Math.Sqrt((legX * legX) + (legY * legY));
        (double sideX, double sideY) = (-legY / legFt, legX / legFt);
        double towardApex = (sideX * (apex.Lon - bend.Lon) * ftPerDegLon) + (sideY * (apex.Lat - bend.Lat) * ftPerDegLat);
        double away = (towardApex > 0.0) ? -20.0 : 20.0;
        var beside = new LatLon(mid.Lat + ((sideY * away) / ftPerDegLat), mid.Lon + ((sideX * away) / ftPerDegLon));

        Assert.Equal(midFt, FilletArmPath.ProjectFeet(path, beside), 0.5);
    }

    [Fact]
    public void ProjectFeet_BehindTheApex_ReturnsZero()
    {
        IReadOnlyList<FilletArmPoint> path = BentPath();
        FilletArmPoint apex = path[0];
        FilletArmPoint bend = path[1];
        var behind = new LatLon(apex.Lat - ((bend.Lat - apex.Lat) * 0.2), apex.Lon - ((bend.Lon - apex.Lon) * 0.2));

        Assert.Equal(0.0, FilletArmPath.ProjectFeet(path, behind));
    }

    [Fact]
    public void ProjectFeet_OnAOnePointPath_ReturnsZero()
    {
        FilletArmPoint apex = BentPath()[0];

        Assert.Equal(0.0, FilletArmPath.ProjectFeet([apex], new LatLon(apex.Lat + 0.001, apex.Lon)));
    }

    [Fact]
    public void AnEmptyPath_Throws()
    {
        LatLon apex = FilletArmPath.PointAt(BentPath(), 0.0);

        Assert.Throws<ArgumentOutOfRangeException>(() => FilletArmPath.ProjectFeet([], apex));
        Assert.Throws<ArgumentOutOfRangeException>(() => FilletArmPath.PointAt([], 10.0));
    }

    // The apex, the bend and the next node of a real OAK corner's bent arm A.
    private static IReadOnlyList<FilletArmPoint> BentPath()
    {
        IReadOnlyList<FilletArmPoint>? path = FilletReportTests.BentArmCorner().ArmPathA;
        Assert.NotNull(path);
        Assert.True(path.Count >= 3, "arm A bends, so its path has a node past the bend");
        return [.. path.Take(3)];
    }
}
