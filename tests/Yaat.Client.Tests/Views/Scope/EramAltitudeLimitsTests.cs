using Xunit;
using Yaat.Client.Views.Scope;

namespace Yaat.Client.Tests.Views.Scope;

/// <summary>
/// Pins <see cref="EramAltitudeLimits"/> (YAAT-4058): inclusive bounds, CRC's print form, the ALT LIM menu and QD parse rules,
/// and <see cref="EramAltitudeFilter"/>'s case table of what a track keeps under the limits.
/// </summary>
public class EramAltitudeLimitsTests
{
    private static readonly EramAltitudeLimits Limits = new(100, 230);

    [Theory]
    [InlineData(99, false)]
    [InlineData(100, true)]
    [InlineData(180, true)]
    [InlineData(230, true)]
    [InlineData(231, false)]
    public void Contains_IncludesBothEnds(int altitude, bool inside) => Assert.Equal(inside, Limits.Contains(altitude));

    [Fact]
    public void Default_IsEveryAltitude_PrintedAsCrcDoes()
    {
        Assert.Equal(new EramAltitudeLimits(0, 999), EramAltitudeLimits.Default);
        Assert.Equal("000B999", EramAltitudeLimits.Default.ToString());
        Assert.Equal("005B050", new EramAltitudeLimits(5, 50).ToString());
    }

    [Theory]
    [InlineData("100B230", 100, 230)]
    [InlineData("1B99", 1, 99)]
    [InlineData("0B999", 0, 999)]
    [InlineData("230B230", 230, 230)]
    public void ParseMenu_ReadsOneToThreeDigits_HighNotBelowLow(string text, int low, int high) =>
        Assert.Equal(new EramAltitudeLimits(low, high), EramAltitudeLimits.ParseMenu(text));

    [Theory]
    [InlineData("230B100")]
    [InlineData("1000B2")]
    [InlineData("100B2300")]
    [InlineData("B230")]
    [InlineData("100B")]
    [InlineData("100-230")]
    [InlineData("100b230")]
    [InlineData("")]
    public void ParseMenu_RefusesAnythingElse(string text) => Assert.Null(EramAltitudeLimits.ParseMenu(text));

    [Theory]
    [InlineData("\u0661\u0660\u0660B\u0662\u0663\u0660")]
    [InlineData("\uFF11\uFF10\uFF10B\uFF12\uFF13\uFF10")]
    public void BothRules_RefuseNonAsciiDigits(string text)
    {
        Assert.Null(EramAltitudeLimits.ParseMenu(text));
        Assert.False(EramAltitudeLimits.IsQdShape(text));
        Assert.Null(EramAltitudeLimits.ParseQd(text));
    }

    [Fact]
    public void ParseQd_ReadsThreeDigitsEachSide_LowBelowHigh() =>
        Assert.Equal(new EramAltitudeLimits(100, 230), EramAltitudeLimits.ParseQd("100B230"));

    [Theory]
    [InlineData("230B230", true)]
    [InlineData("230B100", true)]
    [InlineData("10B230", false)]
    [InlineData("1B99", false)]
    [InlineData("KOAK", false)]
    public void ParseQd_RefusesEqualOrReversedOrOtherShapes(string text, bool shaped)
    {
        Assert.Null(EramAltitudeLimits.ParseQd(text));
        Assert.Equal(shaped, EramAltitudeLimits.IsQdShape(text));
    }

    /// <summary>
    /// The case table: altitude inside (180), outside (300) or none, by a full data block, a conflict or neither, and what the
    /// target, the history and the limited data block each do under <see cref="Limits"/> for both blocks with no RADAR FILTER
    /// set. A target with no Mode C is hidden with its history, as CRC's, unless a full data block or (the target alone) a
    /// conflict keeps it; its LDB stays (YAAT-4059).
    /// </summary>
    [Theory]
    [InlineData(180, "fdb", true, true, true)]
    [InlineData(180, "conflict", true, true, true)]
    [InlineData(180, "neither", true, true, true)]
    [InlineData(300, "fdb", true, true, false)]
    [InlineData(300, "conflict", true, false, false)]
    [InlineData(300, "neither", false, false, false)]
    [InlineData(null, "fdb", true, true, true)]
    [InlineData(null, "conflict", true, false, true)]
    [InlineData(null, "neither", false, false, true)]
    public void Filter_CaseTable(int? altitude, string keep, bool target, bool history, bool ldb)
    {
        EramFilterSubject subject = new(
            altitude,
            HasFdb: keep == "fdb",
            InConflict: keep == "conflict",
            IsPrimary: false,
            IsPaired: false,
            BeaconSelected: false
        );

        Assert.Equal(target, EramAltitudeFilter.ShowsTarget(subject, Limits, EramRadarFilters.None));
        Assert.Equal(history, EramAltitudeFilter.ShowsHistory(subject, Limits, EramRadarFilters.None));
        Assert.Equal(ldb, EramAltitudeFilter.ShowsLdb(subject, Limits, EramRadarFilters.None));
    }
}
