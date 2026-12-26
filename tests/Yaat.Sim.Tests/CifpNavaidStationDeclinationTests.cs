using Xunit;
using Yaat.Sim.Data;
using Yaat.Sim.Data.Vnas;

namespace Yaat.Sim.Tests;

/// <summary>
/// The CIFP navaid primary record carries the station declination (ARINC 424 field 5.66, columns 75-79) that
/// courses referenced to the VOR are charted against. AHC (AMEDEE) is published E017 even though the KAHC airport
/// record's variation of record is E013, which is why a VOR-referenced course must not use the airport value.
/// </summary>
public class CifpNavaidStationDeclinationTests
{
    public CifpNavaidStationDeclinationTests() => TestVnasData.EnsureInitialized();

    [Fact]
    public void CifpNavaid_ParsesStationDeclination_AhcIsEast17()
    {
        IReadOnlyDictionary<string, CifpNavaid> navaids = CifpParser.ParseNavaids(TestVnasData.GetCifpPath()!);

        Assert.Equal(17.0, navaids["AHC"].StationDeclination);
        Assert.Equal(17.0, TestVnasData.NavigationDb!.GetStationDeclination("AHC"));
        Assert.Equal(13.0, TestVnasData.NavigationDb!.GetAirportMagneticVariation("KAHC"));
    }

    [Theory]
    [InlineData("OAK", 17.0)] // OAKLAND VOR/DME, E0170
    [InlineData("ACK", -15.0)] // NANTUCKET VOR/DME, W0150: west is negative
    public void CifpNavaid_ParsesStationDeclination_SignFollowsHemisphere(string navaidId, double expected) =>
        Assert.Equal(expected, TestVnasData.NavigationDb!.GetStationDeclination(navaidId));

    [Fact]
    public void GetStationDeclination_UnknownNavaid_IsNull() => Assert.Null(TestVnasData.NavigationDb!.GetStationDeclination("ZZZZZ"));

    /// <summary>
    /// Terminal NDBs (section PN) share the NDB record layout. In the pinned 2612 TestData CIFP, BZ (BULLO, KTBR)
    /// exists only there (2612 dropped 2611's CH, ASHLY, KCHS):
    /// SUSAPNKTBRK7 BZ    K7004070HO W N32245536W081395040                       W0050           NARBULLO                         583602413
    /// ident 13-17, position N32245536/W081395040, magnetic variation (W0050) at 75-79. Pinned to that file, since
    /// the current cycle the suite resolves may not carry it.
    /// </summary>
    [Fact]
    public void CifpNavaid_ParsesTerminalNdb_BzBullo()
    {
        string testDataDir = Path.Combine(AppContext.BaseDirectory, "TestData");
        var bundled = new CifpResolveOptions(
            BundledGzPath: Path.Combine(testDataDir, "FAACIFP18.gz"),
            BundledManifestPath: Path.Combine(testDataDir, "cifp-manifest.json"),
            AllowDownload: false
        )
        {
            PinToBundled = true,
        };
        string bundledPath = Assert.IsType<string>(CifpPathResolver.ResolveSupplementaryBundledPath(bundled));
        IReadOnlyDictionary<string, CifpNavaid> navaids = CifpParser.ParseNavaids(bundledPath);

        CifpNavaid bz = navaids["BZ"];
        Assert.Equal("BULLO", bz.Name);
        Assert.Equal("NDB", bz.Type);
        Assert.InRange(bz.Lat, 32.4153, 32.4155);
        Assert.InRange(bz.Lon, -81.6641, -81.6639);
        Assert.Equal(-5.0, bz.StationDeclination);
    }

    /// <summary>
    /// The localizer record's own magnetic variation (columns 91-95) is read for every localizer, a localizer-only one
    /// (category 0) included: IDNV (KDNV 21, CAT I) is E0000 against the airport's W0010, IDBQ (KDBQ 31, LOC only) E0040
    /// against the airport's E0030.
    /// </summary>
    [Fact]
    public void ParseRunwayEnds_ReadsEachLocalizersOwnDeclination_LocalizerOnlyIncluded()
    {
        CifpParser.CifpRunwayEnds runwayEnds = CifpParser.ParseRunwayEnds(TestVnasData.GetCifpPath()!);

        Assert.Equal(0.0, runwayEnds.LocalizerDeclinations[("KDNV", "IDNV")]);
        Assert.Equal(4.0, runwayEnds.LocalizerDeclinations[("KDBQ", "IDBQ")]);
        Assert.Null(TestVnasData.NavigationDb!.LocalizerCategory("KDBQ", "31"));
        Assert.Equal(4.0, TestVnasData.NavigationDb!.GetLocalizerDeclination("DBQ", "IDBQ"));
    }

    /// <summary>
    /// MF is an NDB in region K4 (MISSI, E0040) and another in K5 (MANNS, W0060). The keyed lookup tells them apart; the
    /// identifier-only one keeps its first USA record, K4, for a typed identifier.
    /// </summary>
    [Fact]
    public void GetStationDeclination_ByRegion_TellsApartTheNavaidsThatShareAnIdent()
    {
        NavigationDatabase navDb = TestVnasData.NavigationDb!;

        Assert.Equal(-6.0, navDb.GetStationDeclination("MF", new CifpNavaidRef("K5", IsNdb: true)));
        Assert.Equal(4.0, navDb.GetStationDeclination("MF", new CifpNavaidRef("K4", IsNdb: true)));
        Assert.Null(navDb.GetStationDeclination("MF", new CifpNavaidRef("K5", IsNdb: false)));
        Assert.Equal(4.0, navDb.GetStationDeclination("MF"));
    }

    [Theory]
    [InlineData("G0000", 0.0)] // grid-oriented station: 0, as cifparse's field 5.66
    [InlineData("T0000", 0.0)]
    [InlineData("W0150", -15.0)]
    [InlineData("X0150", null)]
    public void ParseArinc424MagneticVariation_ReadsHemisphereCodes(string field, double? expected) =>
        Assert.Equal(expected, CifpParser.ParseArinc424MagneticVariation(field));

    /// <summary>
    /// Published-course declination order: station declination, then the airport's variation of record, then the
    /// modelled declination at the navaid, then at the fix. MERIT (a New York waypoint, no station declination,
    /// modelled declination about W013) against KCCR (E013) separates the second and third.
    /// </summary>
    [Fact]
    public void GetPublishedCourseDeclination_FallsBackStationThenAirportThenNavaidThenFix()
    {
        NavigationDatabase navDb = TestVnasData.NavigationDb!;
        (double Lat, double Lon) merit = Assert.IsType<(double, double)>(navDb.GetFixPosition("MERIT"));
        (double Lat, double Lon) ahc = Assert.IsType<(double, double)>(navDb.GetFixPosition("AHC"));
        var ahcPosition = new LatLon(ahc.Lat, ahc.Lon);
        Assert.Null(navDb.GetStationDeclination("MERIT"));
        Assert.Null(navDb.GetAirportMagneticVariation("ZZZZ"));

        Assert.Equal(17.0, navDb.GetPublishedCourseDeclination("AHC", null, "KMOD", ahcPosition));
        Assert.Equal(13.0, navDb.GetPublishedCourseDeclination("MERIT", null, "KCCR", ahcPosition));
        Assert.Equal(
            MagneticDeclination.GetDeclination(merit.Lat, merit.Lon),
            navDb.GetPublishedCourseDeclination("MERIT", null, "ZZZZ", ahcPosition)
        );
        Assert.Equal(MagneticDeclination.GetDeclination(ahcPosition), navDb.GetPublishedCourseDeclination(null, null, "ZZZZ", ahcPosition));
    }
}
