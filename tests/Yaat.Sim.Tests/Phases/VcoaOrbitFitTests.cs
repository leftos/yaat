using Xunit;
using Yaat.Sim.Phases.Tower;

namespace Yaat.Sim.Tests.Phases;

/// <summary>
/// YAAT-3918 (R-B): the VCOA orbit's fit at 30 degrees of bank — the fit speed at each published visibility, the turn radius
/// that speed gives, and the type's minimum departure speed floor.
/// </summary>
public sealed class VcoaOrbitFitTests
{
    public VcoaOrbitFitTests() => TestVnasData.EnsureInitialized();

    /// <summary>The fit TAS at each published visibility, from the design's table (0.869 NM per statute mile, 30 degrees, 1091 kt per g).</summary>
    [Theory]
    [InlineData(1.5, 160.6)]
    [InlineData(2.0, 185.5)]
    [InlineData(2.5, 207.3)]
    [InlineData(3.0, 227.1)]
    [InlineData(5.0, 293.2)]
    public void FitTasKts_AtEachVisibility_IsTheFitsSpeed(double visibilitySm, double expectedTasKts)
    {
        double fitTas = VcoaOrbitFit.FitTasKts(VcoaOrbitFit.RemainWithinNm(visibilitySm));

        Assert.Equal(expectedTasKts, fitTas, 0.2);
    }

    [Theory]
    [InlineData(1.5)]
    [InlineData(2.0)]
    [InlineData(2.5)]
    [InlineData(3.0)]
    [InlineData(5.0)]
    public void FitTasKts_TurnRadiusAtTheMaxRate_IsHalfTheDistanceLimit(double visibilitySm)
    {
        double limitNm = VcoaOrbitFit.RemainWithinNm(visibilitySm);
        double fitTas = VcoaOrbitFit.FitTasKts(limitNm);

        double radiusNm = TurnShape.RadiusNm(fitTas, VcoaOrbitFit.MaxTurnRate(fitTas));

        Assert.Equal(limitNm / 2.0, radiusNm, 1e-9);
    }

    [Theory]
    [InlineData("B738", 159)]
    [InlineData("E75L", 141)]
    public void FloorKias_IsTheTypesMinimumDepartureSpeed_RoundedUp(string type, int expectedKias) =>
        Assert.Equal(expectedKias, VcoaOrbitFit.FloorKias(type, AircraftCategory.Jet));
}
