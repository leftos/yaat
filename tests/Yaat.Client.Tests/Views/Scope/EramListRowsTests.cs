using Xunit;
using Yaat.Client.ViewModels;
using Yaat.Client.Views.Scope.Dock;

namespace Yaat.Client.Tests.Views.Scope;

/// <summary>
/// The WX REPORT and ALTIM SET lines (CRC ViewWeatherStationReport, ViewAltimeterSettings): the station's display id padded to
/// five, the observation's HHmm, then the report or the altimeter setting, <c>-M-</c> where either is missing.
/// </summary>
public class EramListRowsTests
{
    private static MetarEntry Entry(string? stationId, string raw) => new(stationId, raw, false, false);

    [Fact]
    public void AMetarWithNoTimeToken_ShowsNoTime_AndKeepsItsFirstGroup()
    {
        MetarEntry[] metars = [Entry("OAK", "KOAK 29010KT 10SM A3002")];

        Assert.Equal(["OAK    29010KT 10SM A3002"], EramListRows.WeatherRows(["KOAK"], metars));
        Assert.Equal(["OAK    002"], EramListRows.AltimeterRows(["KOAK"], metars));
    }

    [Fact]
    public void AnHpaOnlyAltimeter_ShowsM()
    {
        MetarEntry[] metars = [Entry("EGLL", "EGLL 221850Z 27010KT 9999 Q1013")];

        Assert.Equal(["EGLL  1850 -M-"], EramListRows.AltimeterRows(["EGLL"], metars));
    }

    [Fact]
    public void AReport_IsCutAt240Characters()
    {
        string groups = string.Join(' ', Enumerable.Repeat("RMK", 100));
        MetarEntry[] metars = [Entry("OAK", "KOAK 221853Z " + groups)];

        string row = Assert.Single(EramListRows.WeatherRows(["KOAK"], metars));

        Assert.Equal("OAK   1853 " + groups[..240], row);
    }

    [Theory]
    [InlineData("OAK")]
    [InlineData("oak")]
    [InlineData("KOAK")]
    [InlineData("koak")]
    public void AStation_MatchesItsMetarById_InEitherCase_AndInEitherForm(string stationId)
    {
        MetarEntry[] metars = [Entry(stationId, "KOAK 221853Z 29010KT 10SM A3002")];

        Assert.Equal(["OAK   1853 002"], EramListRows.AltimeterRows(["KOAK"], metars));
        Assert.Equal("KOAK 221853Z 29010KT 10SM A3002", EramListRows.MetarOf(metars, "KOAK"));
    }

    [Fact]
    public void ANonKIcaoId_IsShownWhole()
    {
        MetarEntry[] metars = [Entry("PHNL", "PHNL 221853Z 05010KT 10SM A3001")];

        Assert.Equal(["PHNL  1853 05010KT 10SM A3001"], EramListRows.WeatherRows(["PHNL"], metars));
        Assert.Equal(["PHNL  1853 001"], EramListRows.AltimeterRows(["PHNL"], metars));
    }

    [Fact]
    public void AStationWithNoMetar_ShowsM_WithNoTime() => Assert.Equal(["SFO    -M-"], EramListRows.WeatherRows(["KSFO"], [Entry(null, "garbled")]));
}
