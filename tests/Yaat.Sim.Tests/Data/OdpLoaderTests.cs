using System.Text.Json.Nodes;
using Xunit;
using Yaat.Sim.Data;
using Yaat.Sim.Data.Odps;

namespace Yaat.Sim.Tests.Data;

/// <summary>
/// The committed obstacle departure files of every ARTCC (<c>Data/ARTCCs/{ARTCC}/Odps</c>) and the warning fixtures (<c>TestData/Odps</c>), read
/// through <see cref="OdpLoader"/> and <see cref="OdpCatalog"/>.
/// </summary>
public sealed class OdpLoaderTests
{
    private static readonly string ShippedArtccs = Path.Combine(AppContext.BaseDirectory, "Data", "ARTCCs");

    private static readonly string FixtureArtccs = Path.Combine(AppContext.BaseDirectory, "TestData", "Odps");

    [Fact]
    public void Mer31_IsHeadingToAltitudeThenOnCourseRight()
    {
        TestVnasData.EnsureInitialized();
        OdpCatalog catalog = NavigationDatabase.Instance.Odps;

        OdpAirport? mer = catalog.For("KMER");

        Assert.NotNull(mer);
        Assert.Same(mer, catalog.For("MER"));
        OdpProcedure clause = Assert.Single(mer.ClausesFor("31"));
        OdpLegEntry leg = Assert.Single(clause.Legs);
        Assert.Equal("VA", leg.Type);
        Assert.Equal(306, leg.Heading);
        Assert.Equal(new OdpAltitudeValue(1100, null), leg.Altitude?.AtOrAbove);
        Assert.Null(leg.Altitude?.AtOrBelow);
        Assert.True(clause.OnCourse);
        Assert.Equal("R", clause.OnCourseTurn);
    }

    [Fact]
    public void O41ByFaaIdent_Rwy36()
    {
        TestVnasData.EnsureInitialized();

        OdpAirport? o41 = NavigationDatabase.Instance.Odps.For("O41");

        Assert.NotNull(o41);
        Assert.Null(o41.Icao);
        OdpProcedure clause = Assert.Single(o41.ClausesFor("36"));
        Assert.Equal(2, clause.Legs.Count);
        Assert.Equal(("VI", "L", 320), (clause.Legs[0].Type, clause.Legs[0].Turn, clause.Legs[0].Heading));
        Assert.Equal(("CF", "ILA", 325.0), (clause.Legs[1].Type, clause.Legs[1].Fix?.Ident, clause.Legs[1].Course));
    }

    [Fact]
    public void AllRunwaysClauseServesRunway07AtKaun()
    {
        TestVnasData.EnsureInitialized();

        OdpAirport? aun = NavigationDatabase.Instance.Odps.For("KAUN");

        Assert.NotNull(aun);
        OdpProcedure clause = Assert.Single(aun.ClausesFor("07"));
        Assert.Equal(OdpProcedure.AllRunways, clause.Runway);
        Assert.Equal("YUBBA", clause.Referral?.Name);
        Assert.Equal("YUBBA1", clause.Referral?.SidId);
    }

    [Fact]
    public void Mer13_VcoaMinimumsAre2200FeetAnd3Miles()
    {
        TestVnasData.EnsureInitialized();

        OdpAirport? mer = NavigationDatabase.Instance.Odps.For("KMER");

        Assert.NotNull(mer);
        OdpProcedure clause = Assert.Single(mer.ClausesFor("13"));
        Assert.Equal(new OdpVcoaMinimumsEntry(2200, 3), clause.Vcoa?.Minimums);
    }

    [Fact]
    public void Vcb20_VcoaCrossesEastbound()
    {
        TestVnasData.EnsureInitialized();

        OdpAirport? vcb = NavigationDatabase.Instance.Odps.For("KVCB");

        Assert.NotNull(vcb);
        OdpProcedure clause = Assert.Single(vcb.ClausesFor("20"));
        Assert.Equal("eastbound", clause.Vcoa?.CrossDirection);
    }

    [Fact]
    public void Mhv22_VcoaCrossesWavor_OnLhsR023_Course203()
    {
        OdpVcoaOverEntry over = Assert.IsType<OdpVcoaOverEntry>(VcoaOf("KMHV", "22").Over);

        Assert.Equal(("WAVOR", "LHS", 23.0, 29.0, 203.0), (over.Ident, over.Navaid, over.Radial, over.Dme, over.Course));
    }

    [Fact]
    public void Btm15_VcoaCrossesMarrg_Course277()
    {
        OdpVcoaOverEntry over = Assert.IsType<OdpVcoaOverEntry>(VcoaOf("KBTM", "15").Over);

        Assert.Equal(("MARRG", null, null, null, 277.0), (over.Ident, over.Navaid, over.Radial, over.Dme, over.Course));
    }

    [Fact]
    public void Bke8_VcoaOverBke_HasNoCourse()
    {
        OdpVcoaOverEntry over = Assert.IsType<OdpVcoaOverEntry>(VcoaOf("KBKE", "8").Over);

        Assert.Equal("BKE", over.Ident);
        Assert.Null(over.Course);
    }

    [Fact]
    public void Vbg30_VcoaRemainsWithin4Nm()
    {
        OdpVcoaEntry vcoa = VcoaOf("KVBG", "30");

        Assert.Equal(4.0, vcoa.RemainWithinNm);
        Assert.Null(vcoa.Over);
    }

    [Fact]
    public void Mer13_VcoaHasNoOverAndNoRemainWithin()
    {
        OdpVcoaEntry vcoa = VcoaOf("KMER", "13");

        Assert.Null(vcoa.Over);
        Assert.Null(vcoa.RemainWithinNm);
    }

    [Fact]
    public void Fat_EveryRunwayVcoaIsCoded()
    {
        TestVnasData.EnsureInitialized();

        OdpAirport? fat = NavigationDatabase.Instance.Odps.For("KFAT");

        Assert.NotNull(fat);
        Assert.NotEmpty(fat.Procedures);
        Assert.All(fat.Procedures, clause => Assert.True(clause.VcoaIsCoded, $"runway {clause.Runway}"));
    }

    [Theory]
    [InlineData("1L")]
    [InlineData("1R")]
    [InlineData("32L")]
    [InlineData("32R")]
    public void Ccr_ConcordRunways_ReferToCcr1(string runway)
    {
        TestVnasData.EnsureInitialized();

        OdpAirport? ccr = NavigationDatabase.Instance.Odps.For("KCCR");

        Assert.NotNull(ccr);
        OdpProcedure clause = Assert.Single(ccr.ClausesFor(runway));
        Assert.Equal(("CONCORD", "CCR1"), (clause.Referral?.Name, clause.Referral?.SidId));
    }

    [Fact]
    public void Mer31_HasNoVcoa_VcoaIsNotCoded()
    {
        TestVnasData.EnsureInitialized();

        OdpAirport? mer = NavigationDatabase.Instance.Odps.For("KMER");

        Assert.NotNull(mer);
        OdpProcedure clause = Assert.Single(mer.ClausesFor("31"));
        Assert.True(clause.IsCoded);
        Assert.Null(clause.Vcoa);
        Assert.False(clause.VcoaIsCoded);
    }

    /// <summary>Elko's VCOA (the cycle 2612 ZLC export of EKO) leaves "proceed to BQU VOR/DME" unread while its clause is fully coded.</summary>
    [Fact]
    public void Eko6_VcoaWithUnparsedText_IsNotCodedWhileItsClauseIs()
    {
        string path = FixturePath("ZZI", "EKO");
        OdpCatalog catalog = LoadFixtures();

        OdpAirport? eko = catalog.For("EKO");

        Assert.NotNull(eko);
        OdpProcedure clause = Assert.Single(eko.ClausesFor("6"));
        Assert.True(clause.IsCoded);
        Assert.Equal("proceed to BQU VOR/DME", clause.Vcoa?.Unparsed);
        Assert.False(clause.VcoaIsCoded);
        Assert.Empty(WarningsFor(catalog, path));
    }

    [Fact]
    public void CommittedOdpFiles_LoadWithoutWarnings()
    {
        TestVnasData.EnsureInitialized();
        NavigationDatabase navDb = NavigationDatabase.Instance;
        OdpCatalog catalog = OdpLoader.LoadAll(ShippedArtccs, NavigationDatabase.NormalizeAirport);
        var unresolved = new List<string>();

        Assert.NotEmpty(catalog.AirportIds);
        foreach (string id in catalog.AirportIds)
        {
            OdpAirport? airport = catalog.For(id);
            Assert.NotNull(airport);
            foreach (OdpProcedure procedure in airport.Procedures.Where(p => p.Status == "parsed"))
            {
                IEnumerable<string> idents = procedure.Legs.SelectMany(leg => new[] { leg.Fix?.Ident, leg.Navaid, leg.Fix?.Navaid }).OfType<string>();
                unresolved.AddRange(idents.Where(ident => !Resolves(navDb, ident)).Select(ident => $"{id} {procedure.Runway} {ident}"));
            }
        }

        int odpsFolders = Directory.EnumerateDirectories(ShippedArtccs).Count(artccDir => Directory.Exists(Path.Combine(artccDir, "Odps")));
        Assert.True(odpsFolders > 10, $"only {odpsFolders} ARTCC folders under {ShippedArtccs} have an Odps folder");
        Assert.Empty(catalog.Warnings);
        Assert.Empty(unresolved);
    }

    [Fact]
    public void Nulato_ReservedDeviceNameFile_LoadsUnderItsIdent()
    {
        // NUL is a reserved Windows device name, so Nulato's sidecar ships as ZAN/Odps/NUL_.json.
        OdpAirport? nul = NavigationDatabase.Instance.Odps.For("NUL");

        Assert.NotNull(nul);
        Assert.Equal("NUL", nul.Airport);
    }

    [Fact]
    public void BadFile_WarnsNotAnOdpFile()
    {
        string path = FixturePath("ZZZ", "BAD");
        OdpCatalog catalog = LoadFixtures();

        Assert.Null(catalog.For("BAD"));

        Assert.Equal([$"{path}: not an ODP file (expected schema 1 with an airport)"], WarningsFor(catalog, path));
    }

    [Fact]
    public void BadRunway_WarnsAndSkipsTheClause()
    {
        string path = FixturePath("ZZA", "RWY");
        OdpCatalog catalog = LoadFixtures();

        OdpAirport? airport = catalog.For("RWY");

        Assert.NotNull(airport);
        Assert.Equal(["10"], airport.Procedures.Select(p => p.Runway));
        Assert.Equal([$"{path}: procedure 0 runway '37' is not a runway designator or ALL, skipped"], WarningsFor(catalog, path));
    }

    [Fact]
    public void UnknownLegType_WarnsAndMarksUncoded()
    {
        string path = FixturePath("ZZB", "TYP");
        AssertSingleUncodedClause("TYP", path, $"{path}: procedure 0 leg 0 has unknown type 'XX', procedure marked uncoded");
    }

    [Fact]
    public void HeadingOutsideRange_WarnsAndMarksUncoded()
    {
        string path = FixturePath("ZZC", "HDG");
        AssertSingleUncodedClause("HDG", path, $"{path}: procedure 0 leg 0 heading 400 is outside 1-360, procedure marked uncoded");
    }

    [Fact]
    public void UnknownAltitudeSymbol_WarnsAndMarksUncoded()
    {
        string path = FixturePath("ZZD", "ALT");
        AssertSingleUncodedClause(
            "ALT",
            path,
            $"{path}: procedure 0 leg 0 altitude 'MEB' is neither feet nor a known symbol, procedure marked uncoded"
        );
    }

    [Fact]
    public void DuplicateAirport_WarnsAndKeepsTheFirstFile()
    {
        string first = FixturePath("ZZE", "DUP");
        string second = FixturePath("ZZF", "DUP");
        OdpCatalog catalog = LoadFixtures();

        Assert.Equal(first, catalog.For("DUP")?.SourceFile);
        Assert.Equal([$"{second}: airport DUP is already loaded from {first}, skipped"], WarningsFor(catalog, second));
    }

    [Fact]
    public void UnreadableJson_WarnsFailedToParse()
    {
        string path = FixturePath("ZZG", "BRK");
        OdpCatalog catalog = LoadFixtures();

        Assert.Null(catalog.For("BRK"));

        string warning = Assert.Single(WarningsFor(catalog, path));
        Assert.StartsWith($"Failed to parse {path}: ", warning, StringComparison.Ordinal);
    }

    [Fact]
    public void ClauseWithGuards_IsNotCodedAndWarnsNothing()
    {
        string path = FixturePath("ZZH", "GRD");
        OdpCatalog catalog = LoadFixtures();

        OdpAirport? airport = catalog.For("GRD");

        Assert.NotNull(airport);
        OdpProcedure clause = Assert.Single(airport.Procedures);
        Assert.False(clause.IsCoded);
        Assert.Empty(WarningsFor(catalog, path));
    }

    /// <summary>
    /// The committed KHAF file with one field taken off its runway 12 HA leg (the climb in the OSI holding pattern), read from a
    /// copy in a temporary directory: the clause is marked uncoded and the one warning names the field the HA needs.
    /// </summary>
    [Theory]
    [InlineData("hold", "inboundCourse", "hold.inboundCourse")]
    [InlineData("hold", "turn", "hold.turn")]
    [InlineData("altitude", "atOrAbove", "an at-or-above altitude")]
    [InlineData(null, "fix", "a fix")]
    public void HoldToAltitudeLegWithoutAField_WarnsAndMarksUncoded(string? parent, string field, string missing)
    {
        JsonObject file = Assert.IsType<JsonObject>(JsonNode.Parse(File.ReadAllText(Path.Combine(ShippedArtccs, "ZOA", "Odps", "HAF.json"))));
        JsonArray procedures = Assert.IsType<JsonArray>(file["procedures"]);
        int i = procedures.ToList().FindIndex(p => ((string?)p?["runway"] == "12") && HaLegIndex(p) >= 0);
        Assert.True(i >= 0, "setup: KHAF has no runway 12 clause with an HA leg");
        JsonNode procedure = procedures[i]!;
        int k = HaLegIndex(procedure);
        JsonObject leg = Assert.IsType<JsonObject>(procedure["legs"]![k]);
        JsonObject owner = (parent is null) ? leg : Assert.IsType<JsonObject>(leg[parent]);
        Assert.True(owner.Remove(field), $"setup: the HA leg has no {field}");
        string dir = Path.Combine(Path.GetTempPath(), $"yaat-odp-{Guid.NewGuid():N}");
        try
        {
            Directory.CreateDirectory(dir);
            string path = Path.Combine(dir, "HAF.json");
            File.WriteAllText(path, file.ToJsonString());
            var warnings = new List<string>();

            OdpAirport airport = Assert.IsType<OdpAirport>(OdpLoader.LoadFile(path, warnings));

            Assert.Equal([$"{path}: procedure {i} leg {k} HA needs {missing}, procedure marked uncoded"], warnings);
            Assert.False(airport.Procedures[i].IsCoded);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    private static int HaLegIndex(JsonNode? procedure) =>
        (procedure?["legs"] as JsonArray)?.ToList().FindIndex(l => (string?)l?["type"] == "HA") ?? -1;

    private static OdpVcoaEntry VcoaOf(string airport, string runway)
    {
        TestVnasData.EnsureInitialized();
        OdpAirport? odps = NavigationDatabase.Instance.Odps.For(airport);
        Assert.NotNull(odps);
        return Assert.IsType<OdpVcoaEntry>(odps.ClausesFor(runway).First(c => c.Vcoa is not null).Vcoa);
    }

    private static OdpCatalog LoadFixtures() => OdpLoader.LoadAll(FixtureArtccs, NavigationDatabase.NormalizeAirport);

    private static string FixturePath(string artcc, string airport) => Path.Combine(FixtureArtccs, artcc, "Odps", $"{airport}.json");

    private static string[] WarningsFor(OdpCatalog catalog, string path) =>
        [.. catalog.Warnings.Where(w => w.Contains(path, StringComparison.Ordinal))];

    /// <summary>The fixture airport has one clause, marked uncoded, and its file gave exactly <paramref name="expected"/>.</summary>
    private static void AssertSingleUncodedClause(string airportId, string path, string expected)
    {
        OdpCatalog catalog = LoadFixtures();

        OdpAirport? airport = catalog.For(airportId);

        Assert.NotNull(airport);
        Assert.False(Assert.Single(airport.Procedures).IsCoded);
        Assert.Equal([expected], WarningsFor(catalog, path));
    }

    private static bool Resolves(NavigationDatabase navDb, string ident) =>
        (navDb.GetFixPosition(ident) is not null) || (navDb.GetNavaidName(ident) is not null) || (navDb.GetAirportPosition(ident) is not null);
}
