using Xunit;

namespace Yaat.Sim.Tests;

/// <summary>
/// The minimum departure speed an obstacle departure's speed limit is judged against: the V2+10 departure floor,
/// min(initial climb speed, Vref + 15), with Vref the FAA ACD approach speed.
/// </summary>
public sealed class MinimumDepartureSpeedTests
{
    public MinimumDepartureSpeedTests() => TestVnasData.EnsureInitialized();

    [Theory]
    [InlineData("B738", 159)]
    [InlineData("A320", 151)]
    [InlineData("CRJ9", 156)]
    [InlineData("B77W", 164)]
    [InlineData("E75L", 141)]
    [InlineData("DH8D", 140)]
    [InlineData("C172", 77)]
    public void MinimumDepartureSpeedKts_IsTheRulingsV2PlusTen(string type, double expected)
    {
        double floor = AircraftPerformance.MinimumDepartureSpeedKts(type, AircraftCategorization.Categorize(type));

        Assert.InRange(floor, expected - 0.5, expected + 0.5);
    }
}
