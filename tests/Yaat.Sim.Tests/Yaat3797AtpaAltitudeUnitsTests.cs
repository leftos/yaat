using Xunit;
using Yaat.Sim.Data.Vnas;

namespace Yaat.Sim.Tests;

/// <summary>
/// ATPA volume Floor and Ceiling are feet MSL (vNAS adaptation data: FAT ceiling 5000 / floor 0,
/// RNO floor 4414 = field elevation). <see cref="AtpaVolumeGeometry.IsInside"/> must compare the
/// aircraft altitude in feet directly, not in hundreds of feet.
/// </summary>
public class Yaat3797AtpaAltitudeUnitsTests
{
    public Yaat3797AtpaAltitudeUnitsTests() => TestVnasData.EnsureInitialized();

    private static AtpaVolumeConfig Volume(int floor, int ceiling) =>
        new()
        {
            Id = "IAH8R",
            AirportId = "KIAH",
            RunwayThreshold = new TowerLocationConfig { Lat = 29.9934, Lon = -95.3550 },
            MagneticHeading = 88,
            MaximumHeadingDeviation = 90,
            Floor = floor,
            Ceiling = ceiling,
            Length = 30,
            WidthLeft = 1000,
            WidthRight = 1000,
        };

    private static AircraftState OnCenterline(AtpaVolumeConfig volume, int altitude)
    {
        var approachCourse = new TrueHeading(AtpaVolumeGeometry.VolumeTrueHeadingDeg(volume));
        var outbound = new TrueHeading((approachCourse.Degrees + 180.0) % 360.0);
        var threshold = new LatLon(volume.RunwayThreshold.Lat, volume.RunwayThreshold.Lon);
        return new AircraftState
        {
            Callsign = "AAL1",
            AircraftType = "B738",
            Position = GeoMath.ProjectPoint(threshold, outbound, 10.0),
            TrueHeading = approachCourse,
            TrueTrack = approachCourse,
            Altitude = altitude,
            IndicatedAirspeed = 180,
            VerticalSpeed = 0,
            IsOnGround = false,
        };
    }

    [Theory]
    [InlineData(0, 5000, 10000, false)]
    [InlineData(0, 5000, 3000, true)]
    [InlineData(4414, 10000, 6000, true)]
    [InlineData(4414, 10000, 4000, false)]
    public void IsInside_ComparesAltitudeFeetToFloorAndCeiling(int floor, int ceiling, int altitude, bool expected)
    {
        AtpaVolumeConfig volume = Volume(floor, ceiling);
        AircraftState ac = OnCenterline(volume, altitude);

        Assert.Equal(expected, AtpaVolumeGeometry.IsInside(volume, ac));
    }
}
