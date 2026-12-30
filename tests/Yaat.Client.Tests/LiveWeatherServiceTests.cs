using Xunit;
using Yaat.Client.Services;
using Yaat.Sim;

namespace Yaat.Client.Tests;

public class LiveWeatherServiceTests
{
    [Fact]
    public void ParseMetars_VrbWindDirection_ParsesAllStations()
    {
        const string json = """
            [
              {"icaoId":"KOAK","wdir":270,"wspd":8,"rawOb":"METAR KOAK 081953Z 27008KT 10SM FEW200 21/12 A2999"},
              {"icaoId":"KLVK","wdir":"VRB","wspd":5,"rawOb":"METAR KLVK 081953Z VRB05KT 10SM CLR 24/09 A2997"}
            ]
            """;

        List<LiveWeatherService.MetarJson>? metars = LiveWeatherService.ParseMetars(json);

        Assert.NotNull(metars);
        Assert.Equal(2, metars.Count);

        LiveWeatherService.MetarJson oak = metars[0];
        Assert.Equal(270, oak.Wdir);
        Assert.Equal(8, oak.Wspd);
        Assert.StartsWith("METAR KOAK", oak.RawOb);

        LiveWeatherService.MetarJson lvk = metars[1];
        Assert.Null(lvk.Wdir);
        Assert.Equal(5, lvk.Wspd);
        Assert.StartsWith("METAR KLVK", lvk.RawOb);
    }

    [Fact]
    public void ParseMetars_MalformedElement_SkipsOnlyThatElement()
    {
        const string json = """
            [
              {"icaoId":"KSFO","wdir":350,"wspd":10,"rawOb":"METAR KSFO 081956Z 35010KT 10SM FEW200 19/03 A3016"},
              {"icaoId":"KBAD","wdir":{"unexpected":"object"},"wspd":[1,2],"rawOb":42},
              {"icaoId":"KHWD","wdir":260,"wspd":5,"rawOb":"METAR KHWD 081953Z 26005KT 10SM CLR 22/11 A2998"}
            ]
            """;

        List<LiveWeatherService.MetarJson>? metars = LiveWeatherService.ParseMetars(json);

        Assert.NotNull(metars);
        Assert.Equal(2, metars.Count);
        Assert.StartsWith("METAR KSFO", metars[0].RawOb);
        Assert.StartsWith("METAR KHWD", metars[1].RawOb);
    }

    [Fact]
    public void ParseMetars_NumericStringWind_ParsesAsNumber()
    {
        const string json = """
            [{"icaoId":"KCCR","wdir":"320","wspd":"7","rawOb":"METAR KCCR 081953Z 32007KT 10SM CLR 23/10 A2998"}]
            """;

        List<LiveWeatherService.MetarJson>? metars = LiveWeatherService.ParseMetars(json);

        Assert.NotNull(metars);
        LiveWeatherService.MetarJson ccr = Assert.Single(metars);
        Assert.Equal(320, ccr.Wdir);
        Assert.Equal(7, ccr.Wspd);
    }

    // -------------------------------------------------------------------------
    // Surface layer assembly: VRB stations, gusts, and dddVddd spreads
    // -------------------------------------------------------------------------

    private static LiveWeatherService.MetarJson Station(string rawOb, int? wdir, int? wspd) =>
        new()
        {
            RawOb = rawOb,
            Wdir = wdir,
            Wspd = wspd,
        };

    [Fact]
    public void BuildSurfaceWindLayer_VrbStation_ContributesSpeedNotDirection()
    {
        // The VRB station's 6 kt joins the speed average; the direction average comes from
        // the directional stations alone.
        WindLayer? layer = LiveWeatherService.BuildSurfaceWindLayer([
            Station("METAR KOAK 081953Z 27010KT 10SM CLR 21/12 A2999", 270, 10),
            Station("METAR KLVK 081953Z VRB06KT 10SM CLR 24/09 A2997", null, 6),
        ]);

        Assert.NotNull(layer);
        Assert.Equal(270, layer.Direction, 1);
        Assert.Equal(8, layer.Speed, 1);
        Assert.Null(layer.Variable);
    }

    [Fact]
    public void BuildSurfaceWindLayer_AllVrb_ProducesVariableLayer()
    {
        WindLayer? layer = LiveWeatherService.BuildSurfaceWindLayer([
            Station("METAR KOAK 081953Z VRB04KT 10SM CLR 21/12 A2999", null, 4),
            Station("METAR KLVK 081953Z VRB06KT 10SM CLR 24/09 A2997", null, 6),
        ]);

        Assert.NotNull(layer);
        Assert.True(layer.Variable);
        Assert.Equal(5, layer.Speed, 1);
    }

    [Fact]
    public void BuildSurfaceWindLayer_GustsAndSpread_MinedFromRawText()
    {
        // 21015G25KT 180V240 → gusts 25, half-spread 30 on the assembled layer.
        WindLayer? layer = LiveWeatherService.BuildSurfaceWindLayer([Station("METAR KOAK 081953Z 21015G25KT 180V240 10SM CLR 21/12 A2999", 210, 15)]);

        Assert.NotNull(layer);
        Assert.Equal(210, layer.Direction, 1);
        Assert.Equal(15, layer.Speed, 1);
        Assert.NotNull(layer.Gusts);
        Assert.Equal(25, layer.Gusts!.Value, 1);
        Assert.NotNull(layer.DirectionVariabilityDeg);
        Assert.Equal(30, layer.DirectionVariabilityDeg!.Value, 1);
    }

    [Fact]
    public void BuildSurfaceWindLayer_SteadyStations_NoSpuriousVariability()
    {
        WindLayer? layer = LiveWeatherService.BuildSurfaceWindLayer([Station("METAR KOAK 081953Z 27010KT 10SM CLR 21/12 A2999", 270, 10)]);

        Assert.NotNull(layer);
        Assert.Null(layer.Gusts);
        Assert.Null(layer.DirectionVariabilityDeg);
        Assert.Null(layer.Variable);
    }

    // -------------------------------------------------------------------------
    // The profile: true directions, and the mark that says so
    // -------------------------------------------------------------------------

    [Fact]
    public void BuildProfile_SurfaceLayer_KeepsTheMetarsDirection_AndTheProfileIsMarked()
    {
        WeatherProfile profile = LiveWeatherService.BuildProfile("ZOA", [Station("METAR KSFO 081956Z 18018KT 10SM CLR 19/03 A3016", 180, 18)], null);

        WindLayer layer = Assert.Single(profile.WindLayers);
        Assert.Equal(180, layer.Direction);
        Assert.Equal(18, layer.Speed);
        Assert.True(profile.WindDirectionsAreTrue);
    }

    [Fact]
    public void BuildProfile_ForecastLayer_KeepsTheStationsMeanDirection_AndTheProfileIsMarked()
    {
        WeatherProfile profile = LiveWeatherService.BuildProfile(
            "ZOA",
            null,
            [
                new StationWinds("SFO", [new WindAtLevel(6_000, 350, 20, IsLightVariable: false)]),
                new StationWinds("SAC", [new WindAtLevel(6_000, 20, 30, IsLightVariable: false)]),
            ]
        );

        WindLayer layer = Assert.Single(profile.WindLayers);
        Assert.Equal(5, layer.Direction);
        Assert.Equal(25, layer.Speed);
        Assert.True(profile.WindDirectionsAreTrue);
    }

    [Fact]
    public void BuildProfile_IsMarkedAsFlyingItsStationsWinds()
    {
        WeatherProfile profile = LiveWeatherService.BuildProfile("ZOA", [Station("METAR KSFO 081956Z 18018KT 10SM CLR 19/03 A3016", 180, 18)], null);

        Assert.True(profile.StationSurfaceWinds);
        Assert.True(profile.FliesStationWinds);
    }

    // -------------------------------------------------------------------------
    // Which reports count
    // -------------------------------------------------------------------------

    private static string Report(string station, string timeGroup) => $"METAR {station} {timeGroup} 18018KT 10SM CLR 19/03 A3016";

    private static List<string> Current(DateTime fetchedAtUtc, params string[] reports) =>
        [.. LiveWeatherService.CurrentReports([.. reports.Select(r => Station(r, 180, 18))], fetchedAtUtc).Select(m => m.RawOb)];

    private static DateTime Utc(int year, int month, int day, int hour, int minute) => new(year, month, day, hour, minute, 0, DateTimeKind.Utc);

    [Fact]
    public void CurrentReports_KeepsTheNewestOfAStation_InWhateverOrderTheyCome()
    {
        DateTime fetched = Utc(2026, 10, 8, 20, 10);

        Assert.Equal(
            [Report("KSFO", "081956Z"), Report("KOAK", "081953Z")],
            Current(fetched, Report("KSFO", "081856Z"), Report("KOAK", "081953Z"), Report("KSFO", "081956Z"), Report("KOAK", "081853Z"))
        );
    }

    [Theory]
    [InlineData("081840Z", true)] // 90 minutes
    [InlineData("081839Z", false)] // 91 minutes
    [InlineData("082015Z", true)] // a clock ahead of this one
    [InlineData("072010Z", false)] // a day
    [InlineData("092010Z", false)] // last month's: tomorrow's is not written yet
    public void CurrentReports_LeavesOutAReportOlderThanNinetyMinutes(string timeGroup, bool kept) =>
        Assert.Equal(kept ? 1 : 0, Current(Utc(2026, 10, 8, 20, 10), Report("KSFO", timeGroup)).Count);

    [Theory]
    [InlineData(2026, 11, 1, "312356Z", true)] // October has 31 days
    [InlineData(2026, 3, 1, "282356Z", true)] // February has 28
    [InlineData(2028, 3, 1, "292356Z", true)] // and 29 in a leap year
    [InlineData(2027, 1, 1, "312356Z", true)] // the turn of the year
    [InlineData(2026, 11, 1, "302356Z", false)] // a day older
    [InlineData(2026, 3, 1, "302356Z", false)] // February has no 30: January's
    public void CurrentReports_ReadsTheDayAcrossTheTurnOfTheMonth(int year, int month, int day, string timeGroup, bool kept) =>
        Assert.Equal(kept ? 1 : 0, Current(Utc(year, month, day, 0, 10), Report("KSFO", timeGroup)).Count);

    [Fact]
    public void CurrentReports_BeforeMidnightAtTheEndOfAMonth_KeepsNextMonthsFirstReport() =>
        Assert.Single(Current(Utc(2026, 10, 31, 23, 58), Report("KSFO", "010001Z")));

    [Theory]
    [InlineData("METAR KSFO 18018KT 10SM CLR 19/03 A3016")] // no time
    [InlineData("METAR KSFO 082560Z 18018KT 10SM CLR 19/03 A3016")] // no such time
    [InlineData("")] // no text: its wind fields may still count in the averaged layer
    [InlineData(null)] // a JSON null
    public void CurrentReports_KeepsAReportWithoutAReadableTime(string? report) =>
        Assert.Equal([report!], Current(Utc(2026, 10, 8, 20, 10), report!));

    [Fact]
    public void CurrentReports_PrefersAReportWithATimeToOneWithout()
    {
        const string timeless = "METAR KSFO 18018KT 10SM CLR 19/03 A3016";

        Assert.Equal([Report("KSFO", "081956Z")], Current(Utc(2026, 10, 8, 20, 10), timeless, Report("KSFO", "081956Z")));
    }
}
