using Xunit;
using Yaat.ControllerAi.Runways;
using Yaat.Sim.ControllerAi.Gates;

namespace Yaat.Sim.Tests.ControllerAi.Gates;

/// <summary>The tower gates' timing model: roll start windows, and the seconds of a takeoff roll by type.</summary>
public class GateTimingTests
{
    private const double ToleranceSeconds = 0.5;

    public GateTimingTests()
    {
        TestVnasData.EnsureInitialized();
    }

    [Theory]
    [InlineData("B738", 31.0)]
    [InlineData("C172", 23.4)]
    public void SecondsToAirborne_MatchesTheTimingTable(string type, double expected)
    {
        double actual = GateTiming.SecondsToAirborne(type, headwindKts: 0);
        Assert.True(Math.Abs(actual - expected) <= ToleranceSeconds, $"{type} airborne at {actual:F2} s, table {expected} s");
    }

    [Theory]
    [InlineData("B738", 6300, 41.5)]
    [InlineData("C172", 3000, 39.3)]
    [InlineData("C172", 4500, 52.0)]
    public void SecondsToDistance_MatchesTheTimingTable(string type, double distanceFt, double expected)
    {
        double actual = GateTiming.SecondsToDistance(type, distanceFt, headwindKts: 0);
        Assert.True(Math.Abs(actual - expected) <= ToleranceSeconds, $"{type} at {distanceFt} ft after {actual:F2} s, table {expected} s");
    }

    [Theory]
    [InlineData("B738")]
    [InlineData("C172")]
    public void SecondsToDistance_OnTheGroundRun_MeetsTheAirborneTimeAtLiftoff(string type)
    {
        double groundRunFt = GateTiming.GroundRunFt(type, headwindKts: 0);
        Assert.Equal(0, GateTiming.SecondsToDistance(type, 0, headwindKts: 0));
        Assert.True(GateTiming.SecondsToDistance(type, groundRunFt / 2, headwindKts: 0) < GateTiming.SecondsToAirborne(type, headwindKts: 0));
        Assert.Equal(GateTiming.SecondsToAirborne(type, headwindKts: 0), GateTiming.SecondsToDistance(type, groundRunFt, headwindKts: 0), 3);
    }

    /// <summary>A headwind lifts it off sooner and slows the climb-out over the ground by the same knots.</summary>
    [Fact]
    public void Headwind_ShortensTheRunAndSlowsTheClimbOut()
    {
        Assert.True(GateTiming.SecondsToAirborne("C172", headwindKts: 20) < GateTiming.SecondsToAirborne("C172", headwindKts: 0));
        double perThousandFt =
            GateTiming.SecondsToDistance("C172", 5000, headwindKts: 20) - GateTiming.SecondsToDistance("C172", 4000, headwindKts: 20);
        double climbOutKts = 1000 / perThousandFt / GateTiming.KtSecondsToFt;
        double vr = AircraftPerformance.RotationSpeed("C172", AircraftCategorization.Categorize("C172"));
        Assert.Equal(vr + GateTiming.ClimbOutOverRotationKts - 20, climbOutKts, 3);
        Assert.Equal(double.PositiveInfinity, GateTiming.SecondsToDistance("C172", 5000, headwindKts: 100));
    }

    [Fact]
    public void RollStart_InPositionAndAtTheHoldShort()
    {
        Assert.Equal(0, TakeoffTiming.EarliestRollStartSeconds(inPosition: true));
        Assert.Equal(10, TakeoffTiming.EarliestRollStartSeconds(inPosition: false));
        Assert.Equal(8, TakeoffTiming.LatestRollStartSeconds(inPosition: true, lagSeconds: 8));
        Assert.Equal(34, TakeoffTiming.LatestRollStartSeconds(inPosition: false, lagSeconds: 8));
    }
}
