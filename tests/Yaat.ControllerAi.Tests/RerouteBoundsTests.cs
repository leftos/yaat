using Xunit;
using Yaat.ControllerAi.Picture;
using Yaat.ControllerAi.Routes;

namespace Yaat.ControllerAi.Tests;

/// <summary>The bounds on how much worse than the shortest route another may be, on both sides of each.</summary>
public class RerouteBoundsTests
{
    /// <summary>Up to 120 s the extra minute is the wider bound; past it, one and a half times is.</summary>
    [Theory]
    [InlineData(100, 160, false)]
    [InlineData(100, 160.1, true)]
    [InlineData(200, 300, false)]
    [InlineData(200, 300.1, true)]
    public void CostsTooMuchLonger_PastTheWiderBound(double shortestSeconds, double seconds, bool expected) =>
        Assert.Equal(expected, RerouteBounds.CostsTooMuchLonger(shortestSeconds, seconds));

    /// <summary>A nose to the north, and a route that sets out 99.9 or 100.1 degrees off it, to either side.</summary>
    [Theory]
    [InlineData(0.9851093261547739, -0.1719291002794096, false)]
    [InlineData(-0.9851093261547739, -0.1719291002794096, false)]
    [InlineData(0.9845031799744367, -0.17536672609198697, true)]
    [InlineData(-0.9845031799744367, -0.17536672609198697, true)]
    public void TurnsAbout_PastAHundredDegreesOffTheNose(double east, double north, bool expected) =>
        Assert.Equal(expected, RerouteBounds.TurnsAbout(new FieldDirection(0, 1), new FieldDirection(east, north)));
}
