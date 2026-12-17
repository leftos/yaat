using Xunit;
using Yaat.Sim.Data;
using Yaat.Sim.Data.Odps;

namespace Yaat.Sim.Tests.Data;

/// <summary>The committed ZOA obstacle departure files (<c>Data/ARTCCs/ZOA/Odps</c>) read through <see cref="OdpLoader"/> and <see cref="OdpCatalog"/>.</summary>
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
    public void CommittedOdpFiles_LoadWithoutWarnings()
    {
        TestVnasData.EnsureInitialized();
        NavigationDatabase navDb = NavigationDatabase.Instance;
        OdpCatalog catalog = OdpLoader.LoadAll(ShippedArtccs);
        var unresolved = new List<string>();

        Assert.NotEmpty(catalog.AirportIds);
        foreach (string id in catalog.AirportIds)
        {
            OdpAirport? airport = catalog.For(id);
            Assert.NotNull(airport);
            foreach (OdpProcedure procedure in airport.Procedures.Where(p => p.Status == "parsed"))
            {
                IEnumerable<string> idents = procedure.Legs.Select(leg => leg.Fix?.Ident).OfType<string>();
                unresolved.AddRange(idents.Where(ident => !Resolves(navDb, ident)).Select(ident => $"{id} {procedure.Runway} {ident}"));
            }
        }

        Assert.Empty(catalog.Warnings);
        Assert.Empty(unresolved);
    }

    [Fact]
    public void BadFile_WarnsNotAnOdpFile()
    {
        string path = Path.Combine(FixtureArtccs, "ZZZ", "Odps", "BAD.json");
        OdpCatalog catalog = OdpLoader.LoadAll(FixtureArtccs);

        Assert.Null(catalog.For("BAD"));

        Assert.Equal([$"{path}: not an ODP file (expected schema 1 with an airport)"], catalog.Warnings);
    }

    private static bool Resolves(NavigationDatabase navDb, string ident) =>
        (navDb.GetFixPosition(ident) is not null) || (navDb.GetAirportPosition(ident) is not null);
}
