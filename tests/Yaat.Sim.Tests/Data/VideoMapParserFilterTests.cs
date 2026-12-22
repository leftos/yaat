using Xunit;
using Yaat.Sim.Data;

namespace Yaat.Sim.Tests.Data;

/// <summary>
/// The ERAM filter and BCG of each parsed video-map line, against real ZOA GeoMap files as CRC caches them, plus the
/// malformed-property fallbacks no real file holds.
/// </summary>
public class VideoMapParserFilterTests
{
    private static readonly string MapDir = Path.Combine(AppContext.BaseDirectory, "TestData", "VideoMaps", "ZOA");

    private static VideoMapData ParseFixture(string id) => VideoMapParser.Parse(id, File.ReadAllText(Path.Combine(MapDir, id + ".geojson")));

    // A FeatureCollection of the given feature JSON objects.
    private static VideoMapData ParseInline(params string[] features) =>
        VideoMapParser.Parse("inline", "{\"type\":\"FeatureCollection\",\"features\":[" + string.Join(',', features) + "]}");

    private const string Line = "\"geometry\":{\"type\":\"LineString\",\"coordinates\":[[-122.0,37.0],[-122.1,37.1]]}";

    private static string LineDefaults(string filters) =>
        "{\"type\":\"Feature\",\"geometry\":{\"type\":\"Point\",\"coordinates\":[180,90]},\"properties\":{\"filters\":"
        + filters
        + ",\"bcg\":1,\"isLineDefaults\":true}}";

    private static string LineFeature(string properties) => "{\"type\":\"Feature\"," + Line + ",\"properties\":" + properties + "}";

    [Fact]
    public void ZoatrnFilter01_LinesInheritTheLineDefaults()
    {
        VideoMapData map = ParseFixture("01HJMYPSG0MRJAC6F89QWRDHEX");

        VideoMapLine first = map.Lines[0];
        Assert.Equal([(39.122733, -126.891836), (39.138372, -126.571719)], first.Points);
        Assert.Equal(1UL << 1, first.FilterMask);
        Assert.Equal(1, first.Bcg);
        Assert.DoesNotContain(map.Lines, line => line.Points.Any(p => (p.Lat == 90) && (p.Lon == 180)));
    }

    [Fact]
    public void SbsolcFilter00_OwnBcgOverridesTheDefault()
    {
        VideoMapData map = ParseFixture("01HJMYHE5Y5SH0M5Q6FMTYQF5F");

        Assert.Equal(1UL, map.Lines[0].FilterMask);
        Assert.Equal(14, map.Lines[0].Bcg);
        Assert.All(map.Lines, line => Assert.Equal(1UL, line.FilterMask));
    }

    [Fact]
    public void Filter08_PointsOnly_ParsesToNoLines()
    {
        VideoMapData map = ParseFixture("01HJMYHE5ZHZC8ZWYEGHC7E303");

        Assert.Empty(map.Lines);
    }

    [Fact]
    public void IsShownBy_FollowsTheMaskWithFilterZeroAlwaysOn()
    {
        VideoMapLine filter1 = new() { Points = [], FilterMask = 1UL << 1 };
        VideoMapLine filter0 = new() { Points = [], FilterMask = 1UL };
        VideoMapLine none = new() { Points = [], FilterMask = 0 };

        Assert.False(filter1.IsShownBy(0));
        Assert.True(filter1.IsShownBy(1UL << 1));
        Assert.True(filter0.IsShownBy(0));
        Assert.False(none.IsShownBy(0));
        Assert.False(none.IsShownBy(~0UL));
    }

    [Fact]
    public void OwnFiltersEmpty_FallsBackToTheDefault()
    {
        VideoMapData map = ParseInline(LineDefaults("[3]"), LineFeature("{\"filters\":[]}"));

        Assert.Equal(1UL << 3, Assert.Single(map.Lines).FilterMask);
    }

    [Fact]
    public void OwnFiltersNull_FallsBackToTheDefault()
    {
        VideoMapData map = ParseInline(LineDefaults("[3]"), LineFeature("{\"filters\":null}"));

        Assert.Equal(1UL << 3, Assert.Single(map.Lines).FilterMask);
    }

    [Fact]
    public void OwnFiltersNotAnArray_FallsBackToTheDefault()
    {
        VideoMapData map = ParseInline(LineDefaults("[3]"), LineFeature("{\"filters\":\"x\"}"));

        Assert.Equal(1UL << 3, Assert.Single(map.Lines).FilterMask);
    }

    [Fact]
    public void OwnFiltersOutOfRange_AreIgnored()
    {
        VideoMapData map = ParseInline(LineDefaults("[3]"), LineFeature("{\"filters\":[41,2]}"));

        Assert.Equal(1UL << 2, Assert.Single(map.Lines).FilterMask);
    }

    [Fact]
    public void LaterLineDefaults_Win()
    {
        VideoMapData map = ParseInline(LineDefaults("[3]"), LineDefaults("[5]"), LineFeature("{}"));

        Assert.Equal(1UL << 5, Assert.Single(map.Lines).FilterMask);
    }

    [Fact]
    public void NoDefaultsAndNoOwnFilters_IsInNoFilterWithBcgOne()
    {
        VideoMapData map = ParseInline(LineFeature("{}"));

        VideoMapLine line = Assert.Single(map.Lines);
        Assert.Equal(0UL, line.FilterMask);
        Assert.Equal(1, line.Bcg);
    }

    [Fact]
    public void Filter06_EveryLineIsInFilter6()
    {
        VideoMapData map = ParseFixture("01HJMYHE5ZQ600QCQEMAAYWZ0X");

        Assert.NotEmpty(map.Lines);
        Assert.All(map.Lines, line => Assert.Equal(1UL << 6, line.FilterMask));
    }

    [Fact]
    public void Filter17_EveryLineIsInFilter17()
    {
        VideoMapData map = ParseFixture("01HJMYHE5ZG3W98HAJ8V13E6DF");

        Assert.NotEmpty(map.Lines);
        Assert.All(map.Lines, line => Assert.Equal(1UL << 17, line.FilterMask));
    }

    [Fact]
    public void TextAndSymbolDefaultsWithLineGeometry_YieldNoLines()
    {
        VideoMapData map = ParseInline(
            "{\"type\":\"Feature\"," + Line + ",\"properties\":{\"filters\":[1],\"isTextDefaults\":true}}",
            "{\"type\":\"Feature\"," + Line + ",\"properties\":{\"filters\":[1],\"isSymbolDefaults\":true}}"
        );

        Assert.Empty(map.Lines);
    }

    [Fact]
    public void OwnFiltersHoldingANonInt_TakeTheDefaultMask()
    {
        VideoMapData map = ParseInline(LineDefaults("[3]"), LineFeature("{\"filters\":[2,\"x\"]}"));

        Assert.Equal(1UL << 3, Assert.Single(map.Lines).FilterMask);
    }

    [Fact]
    public void OwnBcgNotAnInt_TakesTheDefaultBcg()
    {
        VideoMapData map = ParseInline(LineDefaultsWithBcg(3), LineFeature("{\"bcg\":\"x\"}"));

        Assert.Equal(3, Assert.Single(map.Lines).Bcg);
    }

    [Fact]
    public void OwnBcg_OverridesTheDefaultBcg()
    {
        VideoMapData map = ParseInline(LineDefaultsWithBcg(3), LineFeature("{\"bcg\":7}"));

        Assert.Equal(7, Assert.Single(map.Lines).Bcg);
    }

    private static string LineDefaultsWithBcg(int bcg) =>
        "{\"type\":\"Feature\",\"geometry\":{\"type\":\"Point\",\"coordinates\":[180,90]},\"properties\":{\"filters\":[1],\"bcg\":"
        + bcg
        + ",\"isLineDefaults\":true}}";
}
