using Xunit;
using Yaat.Client.Views.Map;

namespace Yaat.Client.Tests.Views.Map;

/// <summary>
/// Tests for <see cref="MapCanvasBase.WheelZoomFactor"/>, the wheel arithmetic behind the base
/// canvas's scroll zoom. A horizontal scroll on a trackpad and a horizontal wheel tilt both report
/// <c>Delta.Y == 0</c>, which must not zoom; a vertical notch zooms by its sign only, scaled by the
/// user's scroll sensitivity, and the coarse or fine step fixes the multiplier.
/// </summary>
public class MapCanvasWheelZoomTests
{
    private const double Tolerance = 1e-12;

    [Fact]
    public void HorizontalScroll_DoesNotZoom() => Assert.Null(MapCanvasBase.WheelZoomFactor(deltaY: 0.0, fine: false, scrollSensitivity: 1.0));

    [Fact]
    public void NotchUp_ZoomsInByTheCoarseStep() =>
        AssertFactor(1.2, MapCanvasBase.WheelZoomFactor(deltaY: 1.0, fine: false, scrollSensitivity: 1.0));

    [Fact]
    public void NotchDown_ZoomsOutByTheCoarseStep() =>
        AssertFactor(1.0 / 1.2, MapCanvasBase.WheelZoomFactor(deltaY: -1.0, fine: false, scrollSensitivity: 1.0));

    [Fact]
    public void FastNotch_UsesTheSignOnly() => AssertFactor(1.2, MapCanvasBase.WheelZoomFactor(deltaY: 3.0, fine: false, scrollSensitivity: 1.0));

    [Fact]
    public void FineNotch_ScalesWithSensitivity() =>
        AssertFactor(Math.Pow(1.05, 2.0), MapCanvasBase.WheelZoomFactor(deltaY: 1.0, fine: true, scrollSensitivity: 2.0));

    private static void AssertFactor(double expected, double? actual)
    {
        Assert.NotNull(actual);
        Assert.Equal(expected, actual.Value, Tolerance);
    }
}
