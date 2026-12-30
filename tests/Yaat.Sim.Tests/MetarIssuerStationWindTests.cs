using Xunit;

namespace Yaat.Sim.Tests;

/// <summary>Re-issued METARs in weather that flies its stations' winds: each station reports its own.</summary>
public class MetarIssuerStationWindTests
{
    private const string Sfo = "KSFO 161456Z 18018G29KT 10SM FEW010 18/11 A2992";
    private const string Oak = "KOAK 161453Z 14017G25KT 10SM FEW010 18/11 A2990";
    private const string Sql = "KSQL 161447Z 10015KT 10SM FEW010 18/11 A2995";
    private const int ToRoutine = 13 * 60;

    private static readonly DateTime Anchor = new(2026, 6, 16, 18, 40, 0, DateTimeKind.Utc);

    public MetarIssuerStationWindTests()
    {
        TestVnasData.EnsureInitialized();
    }

    private static (double Lat, double Lon)? Locate(string station)
    {
        LatLon? position = WeatherProfile.ResolveStationAirport(station)?.Position;
        return position is { } at ? (at.Lat, at.Lon) : null;
    }

    private static WeatherProfile Live(bool marked, params string[] metars) => SurfaceWindFieldTests.LiveWeather([.. metars], null, marked);

    private static IReadOnlyList<string> ReissuedText(WeatherProfile weather)
    {
        var issuer = new MetarIssuer(weather, Anchor, 0, Locate);
        Assert.True(issuer.Tick(ToRoutine, weather, Locate));
        return issuer.Reports;
    }

    private static List<MetarParser.ParsedMetar> Reissued(WeatherProfile weather) =>
        [.. ReissuedText(weather).Select(report => MetarParser.Parse(report)!)];

    private static void AssertNear(MetarParser.ParsedMetar report, int directionDeg, int speedKts, int? gustKts)
    {
        Assert.NotNull(report.WindDirectionDeg);
        Assert.NotNull(report.WindSpeedKts);
        double off = Math.Abs(((report.WindDirectionDeg.Value - directionDeg + 540) % 360) - 180);
        Assert.True(off <= 10, $"{report.StationId} reports {report.WindDirectionDeg}, its own wind is {directionDeg}");
        Assert.InRange(report.WindSpeedKts.Value, speedKts - 2, speedKts + 2);
        Assert.Equal(gustKts, report.WindGustKts);
    }

    [Fact]
    public void Marked_EachStationReportsItsOwnWind()
    {
        List<MetarParser.ParsedMetar> reports = Reissued(Live(true, Sfo, Oak, Sql));

        AssertNear(reports[0], 180, 18, 29);
        AssertNear(reports[1], 140, 17, 25);
        AssertNear(reports[2], 100, 15, null);
    }

    [Fact]
    public void Unmarked_EveryStationReportsTheAveragedWind()
    {
        List<MetarParser.ParsedMetar> reports = Reissued(Live(false, Sfo, Oak, Sql));

        foreach (MetarParser.ParsedMetar report in reports)
        {
            AssertNear(report, 130, 16, 28);
            Assert.Equal((reports[0].WindDirectionDeg, reports[0].WindSpeedKts), (report.WindDirectionDeg, report.WindSpeedKts));
        }
    }

    [Fact]
    public void Marked_VariableArcAndCalmStationsRestateTheirOwnGroups()
    {
        WeatherProfile weather = Live(
            true,
            "KHWD 161454Z VRB05KT 10SM CLR 18/11 A2992",
            "KSJC 161453Z 21015KT 180V250 10SM CLR 18/11 A2992",
            "KCCR 161453Z 00000KT 10SM CLR 18/11 A2992",
            "KPAO 161447Z 21015KT 180V260 10SM CLR 18/11 A2992"
        );

        IReadOnlyList<string> texts = ReissuedText(weather);

        Assert.Contains(" VRB05KT ", texts[0], StringComparison.Ordinal);
        MetarParser.ParsedMetar arc = MetarParser.Parse(texts[1])!;
        Assert.Equal((180, 250), (arc.WindVarFromDeg, arc.WindVarToDeg));
        Assert.Contains(" 00000KT ", texts[2], StringComparison.Ordinal);
        MetarParser.ParsedMetar lopsided = MetarParser.Parse(texts[3])!;
        Assert.Equal((180, 260), (lopsided.WindVarFromDeg, lopsided.WindVarToDeg));
    }

    [Fact]
    public void Marked_AnUnplacedStationKeepsItsReport_AndOneWithoutAWindStaysWithoutOne()
    {
        WeatherProfile weather = Live(true, Sfo, "KZZZ 161453Z 23011KT 10SM CLR 18/11 A2992", "KPAO 161447Z 10SM CLR 18/11 A2992");

        List<MetarParser.ParsedMetar> reports = Reissued(weather);

        Assert.Equal((230, 11), (reports[1].WindDirectionDeg, reports[1].WindSpeedKts));
        Assert.Null(reports[2].WindSpeedKts);
    }

    [Fact]
    public void Marked_TicksBetweenRoutinesOnOneProfileObserveNothing()
    {
        WeatherProfile weather = Live(true, Sfo, Oak, Sql);
        var issuer = new MetarIssuer(weather, new DateTime(2026, 6, 16, 17, 54, 0, DateTimeKind.Utc), 0, Locate);
        int observed = issuer.ObservationCount;

        for (int elapsed = 1; elapsed <= 3000; elapsed++)
        {
            Assert.False(issuer.Tick(elapsed, weather, Locate));
        }

        Assert.Equal(observed, issuer.ObservationCount);
    }

    [Fact]
    public void Marked_AReplacedProfileIssuesASpeciForTheStationThatVeeredAlone()
    {
        WeatherProfile before = Live(true, Sfo, Oak, Sql);
        var issuer = new MetarIssuer(before, Anchor, 0, Locate);
        List<string> loaded = [.. issuer.Reports];

        WeatherProfile after = Live(true, "KSFO 161541Z 27018KT 10SM FEW010 18/11 A2992", Oak, Sql);
        Assert.True(issuer.Tick(60, after, Locate));

        Assert.StartsWith("SPECI KSFO", issuer.Reports[0], StringComparison.Ordinal);
        Assert.Equal(loaded.Skip(1), issuer.Reports.Skip(1));
    }
}
