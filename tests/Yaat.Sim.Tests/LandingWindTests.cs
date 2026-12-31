using Xunit;

namespace Yaat.Sim.Tests;

/// <summary>
/// The wind a landing pilot has (<see cref="WeatherProfile.LandingWindFor"/>): in weather that flies its stations' winds the report of
/// the airport he lands at, else the nearest report whole, else the averaged surface layer.
/// </summary>
public sealed class LandingWindTests
{
    /// <summary>The averaged layer of <see cref="SurfaceWindFieldTests.LiveWeather"/>, which differs from each of the three reports.</summary>
    private static readonly LandingWind AveragedLayer = new(132, 16, 12, false);

    private static readonly LandingWind KsqlWind = new(100, 15, 0, false);

    public LandingWindTests()
    {
        TestVnasData.EnsureInitialized();
    }

    private static WeatherProfile Weather(bool marked, params string[] metars) => SurfaceWindFieldTests.LiveWeather([.. metars], null, marked);

    private static WeatherProfile BayWeather(bool marked) =>
        Weather(marked, SurfaceWindFieldTests.Ksfo, SurfaceWindFieldTests.Koak, SurfaceWindFieldTests.Ksql);

    private static LandingWind At(WeatherProfile weather, string airport) => weather.LandingWindFor(airport, SurfaceWindFieldTests.Airport(airport));

    /// <summary>The airport's own report, by either form of its id.</summary>
    [Theory]
    [InlineData("KSFO", 180, 18, 11)]
    [InlineData("SFO", 180, 18, 11)]
    [InlineData("KOAK", 140, 17, 8)]
    [InlineData("OAK", 140, 17, 8)]
    [InlineData("KSQL", 100, 15, 0)]
    [InlineData("SQL", 100, 15, 0)]
    public void ReportingAirport_IsItsOwnReport(string airport, double directionDeg, double speedKts, double gustExcessKts) =>
        Assert.Equal(new LandingWind(directionDeg, speedKts, gustExcessKts, false), At(BayWeather(marked: true), airport));

    /// <summary>The airport decides, not the position: a threshold nearer another station still reads its own field's report.</summary>
    [Fact]
    public void ReportingAirport_CountsOverANearerStation() =>
        Assert.Equal(KsqlWind, BayWeather(marked: true).LandingWindFor("KSQL", SurfaceWindFieldTests.Airport("KOAK")));

    /// <summary>Palo Alto, a few miles from San Carlos, has no report here: it reads San Carlos's whole, not a blend.</summary>
    [Fact]
    public void AirportWithoutAReport_IsTheNearestReportWhole() => Assert.Equal(KsqlWind, At(BayWeather(marked: true), "KPAO"));

    [Fact]
    public void AirportWhoseReportHasNoWind_IsTheNearestReportWhole()
    {
        WeatherProfile weather = Weather(true, "KPAO 161447Z 10SM FEW010 18/11 A2995", SurfaceWindFieldTests.Ksfo, SurfaceWindFieldTests.Ksql);

        Assert.Equal(KsqlWind, At(weather, "KPAO"));
    }

    [Fact]
    public void NoAirport_IsTheReportNearestThePosition() =>
        Assert.Equal(KsqlWind, BayWeather(marked: true).LandingWindFor(null, SurfaceWindFieldTests.Airport("KPAO")));

    /// <summary>Fresno is over 50 NM from all three stations.</summary>
    [Fact]
    public void NoStationWithin50Nm_IsTheAveragedLayer()
    {
        LatLon fresno = SurfaceWindFieldTests.Airport("KFAT");
        Assert.All(["KSFO", "KOAK", "KSQL"], station => Assert.True(GeoMath.DistanceNm(fresno, SurfaceWindFieldTests.Airport(station)) > 50));

        Assert.Equal(AveragedLayer, At(BayWeather(marked: true), "KFAT"));
    }

    [Fact]
    public void VariableReport_KeepsItsSpeedAndGust()
    {
        LandingWind wind = At(Weather(true, "KSFO 161456Z VRB08G20KT 10SM FEW010 18/11 A3000"), "KSFO");

        Assert.Equal((true, 8.0, 12.0), (wind.Variable, wind.SpeedKts, wind.GustExcessKts));
    }

    /// <summary>A direction spread makes the flown wind gust; the report the pilot has still names none.</summary>
    [Fact]
    public void ReportWithASpreadAndNoGustGroup_HasNoGust()
    {
        LandingWind wind = At(Weather(true, "KSFO 161456Z 18018KT 150V210 10SM FEW010 18/11 A3000"), "KSFO");

        Assert.Equal(new LandingWind(180, 18, 0, false), wind);
    }

    [Theory]
    [InlineData("KSFO")]
    [InlineData("KOAK")]
    [InlineData("KPAO")]
    public void UnmarkedWeather_IsTheAveragedLayerWhateverTheReportsSay(string airport) =>
        Assert.Equal(AveragedLayer, At(BayWeather(marked: false), airport));

    [Fact]
    public void MarkedWeatherWithoutAUsableStation_IsTheAveragedLayer() => Assert.Equal(AveragedLayer, At(Weather(true), "KSFO"));

    [Fact]
    public void WeatherWithoutLayersOrReports_IsCalm() => Assert.Equal(LandingWind.Calm, At(new WeatherProfile(), "KSFO"));
}
