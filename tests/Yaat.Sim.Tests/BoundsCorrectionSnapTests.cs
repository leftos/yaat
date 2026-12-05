using Xunit;

namespace Yaat.Sim.Tests;

/// <summary>
/// The speed-bound correction target uses one snap tolerance on both upper arms: a standing ceiling and the
/// regulatory limit mint only past <c>bound + SpeedSnapKts</c>, and the target they mint is the unsnapped bound.
/// The floor arm carries no tolerance and is pinned unchanged.
/// </summary>
public class BoundsCorrectionSnapTests
{
    public BoundsCorrectionSnapTests()
    {
        TestVnasData.EnsureInitialized();
    }

    [Theory]
    [InlineData(200.0, null, 250.0, 199.0, null)]
    [InlineData(200.0, null, 250.0, 201.0, null)]
    [InlineData(200.0, null, 250.0, 202.0, null)]
    [InlineData(200.0, null, 250.0, 202.5, 200.0)]
    [InlineData(250.0, null, 200.0, 201.0, null)]
    [InlineData(250.0, null, 200.0, 203.0, 200.0)]
    [InlineData(null, null, 200.0, 201.0, null)]
    [InlineData(null, null, 200.0, 202.0, null)]
    [InlineData(null, null, 200.0, 203.0, 200.0)]
    [InlineData(null, 210.0, 250.0, 209.0, 210.0)]
    public void UpperArmsTolerateTheSpeedSnapAndTheFloorArmDoesNot(
        double? speedCeiling,
        double? speedFloor,
        double speedLimit,
        double indicatedAirspeed,
        double? expected
    )
    {
        AircraftState aircraft = MakeAircraft(indicatedAirspeed);
        aircraft.Targets.SpeedCeiling = speedCeiling;
        aircraft.Targets.SpeedFloor = speedFloor;

        Assert.Equal(expected, FlightPhysics.BoundsCorrectionTarget(aircraft, speedLimit));
    }

    private static AircraftState MakeAircraft(double ias) =>
        new()
        {
            Callsign = "TST01",
            AircraftType = "B738",
            Position = new LatLon(37.7, -122.2),
            TrueHeading = new TrueHeading(090),
            TrueTrack = new TrueHeading(090),
            Altitude = 3000,
            IndicatedAirspeed = ias,
            IsOnGround = false,
        };
}
