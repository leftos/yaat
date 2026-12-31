using Xunit;
using Yaat.Sim.Data.Faa;
using Yaat.Sim.Data.Vnas;

namespace Yaat.Sim.Tests;

/// <summary>
/// What a pilot adds to the approach speed for the reported wind (<see cref="ApproachWindAdditive"/>): airliner practice, half the
/// gust in a light aircraft, nothing in a helicopter.
/// </summary>
public sealed class ApproachWindAdditiveTests
{
    private const double RunwayTrueDeg = 208;

    /// <summary>A code no table has.</summary>
    private const string UnknownType = "ZZZZ";

    private static readonly LandingWind Gusty = LandingWind.Of(180, 18, 29, false);

    public ApproachWindAdditiveTests()
    {
        TestVnasData.EnsureInitialized();
    }

    private static void AssertAdditive(string type, AircraftCategory category, LandingWind wind, double totalKts, double gustPartKts)
    {
        Assert.Equal(totalKts, ApproachWindAdditive.Total(type, category, wind, RunwayTrueDeg), 1);
        Assert.Equal(gustPartKts, ApproachWindAdditive.GustPart(type, category, wind), 1);
    }

    /// <summary>18018G29KT on a runway of 208 true: 15.9 kt of headwind and 11 kt of gust.</summary>
    [Theory]
    [InlineData("C172", AircraftCategory.Piston, 5.5, 5.5)]
    [InlineData("C208", AircraftCategory.Turboprop, 5.5, 5.5)]
    [InlineData("PC12", AircraftCategory.Turboprop, 5.5, 5.5)]
    [InlineData("BE20", AircraftCategory.Turboprop, 5.5, 5.5)]
    [InlineData("B350", AircraftCategory.Turboprop, 18.9, 11)]
    [InlineData("SW4", AircraftCategory.Turboprop, 18.9, 11)]
    [InlineData("B738", AircraftCategory.Jet, 18.9, 11)]
    [InlineData("C510", AircraftCategory.Jet, 18.9, 11)]
    [InlineData("EC35", AircraftCategory.Helicopter, 0, 0)]
    public void GustyHeadwind_ByType(string type, AircraftCategory category, double totalKts, double gustPartKts)
    {
        Assert.Equal(category, AircraftCategorization.Categorize(type));

        AssertAdditive(type, category, Gusty, totalKts, gustPartKts);
    }

    /// <summary>A turboprop without an FAA weight goes by its ICAO wake category: L is light.</summary>
    [Theory]
    [InlineData("M600")]
    [InlineData("PC7")]
    [InlineData("PC6T")]
    [InlineData("EPIC")]
    [InlineData("E500")]
    public void TurbopropWithoutAWeight_IsLightByItsWakeCategory(string type)
    {
        Assert.Equal(AircraftCategory.Turboprop, AircraftCategorization.Categorize(type));
        Assert.Null(FaaAircraftDatabase.Get(type)?.MtowLb);

        AssertAdditive(type, AircraftCategory.Turboprop, Gusty, 5.5, 5.5);
    }

    /// <summary>A known weight decides alone, whatever the wake category.</summary>
    [Fact]
    public void Weight_WinsOverTheWakeCategory()
    {
        AircraftSpecEntry[] lightB350 = [new AircraftSpecEntry { Designator = "B350", Wtc = "L" }];
        using IDisposable scope = AircraftTypeCatalog.ScopedOverride(lightB350);

        AssertAdditive("B350", AircraftCategory.Turboprop, Gusty, 18.9, 11);
    }

    /// <summary>Known to no table, a piston is still light, and a turboprop is not taken for a small one.</summary>
    [Theory]
    [InlineData(AircraftCategory.Piston, 5.5, 5.5)]
    [InlineData(AircraftCategory.Turboprop, 18.9, 11)]
    public void UnknownType_GoesByItsCategory(AircraftCategory category, double totalKts, double gustPartKts) =>
        AssertAdditive(UnknownType, category, Gusty, totalKts, gustPartKts);

    /// <summary>VRB08G20KT has no headwind part, and its gust counts as any other.</summary>
    [Theory]
    [InlineData("C172", 6)]
    [InlineData("B738", 12)]
    [InlineData("EC35", 0)]
    public void VariableWindWithAGust_AddsTheGustPart(string type, double expectedKts) =>
        AssertAdditive(type, AircraftCategorization.Categorize(type), LandingWind.Of(208, 8, 20, true), expectedKts, expectedKts);

    [Theory]
    [InlineData("C172")]
    [InlineData("B738")]
    public void VariableWindWithoutAGust_AddsNothing(string type) =>
        AssertAdditive(type, AircraftCategorization.Categorize(type), LandingWind.Of(208, 4, null, true), 0, 0);

    [Fact]
    public void Jet_HalfHeadwindPlusFullGust() => AssertAdditive("B738", AircraftCategory.Jet, LandingWind.Of(208, 10, 20, false), 15, 10);

    [Fact]
    public void Light_SteadyHeadwind_AddsNothing() => AssertAdditive("C172", AircraftCategory.Piston, LandingWind.Of(208, 20, null, false), 0, 0);

    /// <summary>The same wind on the opposite runway: the tailwind contributes nothing, the gust still counts.</summary>
    [Theory]
    [InlineData("B738", 10)]
    [InlineData("C172", 5)]
    public void Tailwind_NeverSubtracts(string type, double expectedKts) =>
        AssertAdditive(type, AircraftCategorization.Categorize(type), LandingWind.Of(28, 10, 20, false), expectedKts, expectedKts);

    [Theory]
    [InlineData("B738", 45, 80)]
    [InlineData("B738", 20, 45)]
    [InlineData("C172", 20, 80)]
    public void Total_IsCappedAtTwenty(string type, double speedKts, double gustKts) =>
        AssertAdditive(type, AircraftCategorization.Categorize(type), LandingWind.Of(208, speedKts, gustKts, false), 20, 20);

    [Fact]
    public void SteadyCrosswind_AddsNothing() => AssertAdditive("B738", AircraftCategory.Jet, LandingWind.Of(118, 15, null, false), 0, 0);

    /// <summary>A spread without a G group makes the flown wind gust, but the pilot's report has no gust to add.</summary>
    [Fact]
    public void SpreadWithoutAGustGroup_AddsNoGust()
    {
        var weather = new WeatherProfile
        {
            WindLayers =
            [
                new WindLayer
                {
                    Direction = 118,
                    Speed = 15,
                    DirectionVariabilityDeg = 30,
                },
            ],
        };

        AssertAdditive("B738", AircraftCategory.Jet, LandingWind.At(weather, "KSFO", SurfaceWindFieldTests.Airport("KSFO")), 0, 0);
    }

    [Fact]
    public void NoWeather_AddsNothing() =>
        AssertAdditive("B738", AircraftCategory.Jet, LandingWind.At(null, "KSFO", SurfaceWindFieldTests.Airport("KSFO")), 0, 0);
}
