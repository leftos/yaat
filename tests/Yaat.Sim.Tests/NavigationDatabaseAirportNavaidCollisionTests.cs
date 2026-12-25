using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.Data;
using Yaat.Sim.Data.Vnas;

namespace Yaat.Sim.Tests;

/// <summary>
/// A bare identifier shared by an airport's FAA id and a CIFP navaid (SAC: Sacramento Executive and the
/// SACRAMENTO VORTAC) resolves to the navaid through <see cref="NavigationDatabase.GetFixPosition(string)"/>, while
/// <see cref="NavigationDatabase.GetAirportPosition"/> returns the airport for either the FAA or the ICAO id. A pure-letter FAA id
/// of an airport with an ICAO id that no domestic CIFP navaid carries names no fix, unless a NavData fix of that id lies within 1 nm
/// of the airport (IAD); the ICAO id names the airport.
/// </summary>
[Collection("NavDbMutator")]
public class NavigationDatabaseAirportNavaidCollisionTests
{
    // Sacramento Executive (KSAC) airport reference point in the pinned NavData.
    private const double KsacLat = 38.51286;
    private const double KsacLon = -121.49330;

    private static readonly Lazy<IReadOnlyDictionary<string, CifpNavaid>> CifpNavaids = new(() =>
        CifpParser.ParseNavaids(TestVnasData.GetCifpPath()!)
    );

    public NavigationDatabaseAirportNavaidCollisionTests()
    {
        TestVnasData.EnsureInitialized();
    }

    private static NavigationDatabase NavDb => TestVnasData.NavigationDb!;

    [Fact]
    public void GetFixPosition_BareSac_IsTheSacramentoVortac()
    {
        CifpNavaid vortac = CifpNavaids.Value["SAC"];

        (double Lat, double Lon)? pos = NavDb.GetFixPosition("SAC");

        Assert.NotNull(pos);
        AssertWithin(pos.Value, (vortac.Lat, vortac.Lon), 0.1, "GetFixPosition(SAC) vs SACRAMENTO VORTAC");
    }

    [Fact]
    public void GetFixPosition_IcaoKsac_IsTheAirport()
    {
        (double Lat, double Lon)? pos = NavDb.GetFixPosition("KSAC");

        Assert.NotNull(pos);
        AssertWithin(pos.Value, (KsacLat, KsacLon), 0.01, "GetFixPosition(KSAC) vs Sacramento Executive");
    }

    [Theory]
    [InlineData("SAC")]
    [InlineData("KSAC")]
    [InlineData("sac")]
    public void GetAirportPosition_FaaOrIcaoSac_IsTheAirport(string id)
    {
        (double Lat, double Lon)? pos = NavDb.GetAirportPosition(id);

        Assert.NotNull(pos);
        AssertWithin(pos.Value, (KsacLat, KsacLon), 0.01, $"GetAirportPosition({id}) vs Sacramento Executive");
    }

    [Fact]
    public void GetAirportPosition_Sac_IsFarFromTheVortac()
    {
        CifpNavaid vortac = CifpNavaids.Value["SAC"];

        (double Lat, double Lon)? pos = NavDb.GetAirportPosition("SAC");

        Assert.NotNull(pos);
        double apartNm = GeoMath.DistanceNm(pos.Value.Lat, pos.Value.Lon, vortac.Lat, vortac.Lon);
        Assert.True(apartNm > 4.5, $"Sacramento Executive is {apartNm:F2} nm from the SACRAMENTO VORTAC, expected ~4.97");
    }

    [Fact]
    public void GetFixPosition_BareOak_IsTheOaklandVor()
    {
        CifpNavaid vor = CifpNavaids.Value["OAK"];

        (double Lat, double Lon)? pos = NavDb.GetFixPosition("OAK");

        Assert.NotNull(pos);
        AssertWithin(pos.Value, (vor.Lat, vor.Lon), 0.01, "GetFixPosition(OAK) vs OAKLAND VOR");
    }

    [Fact]
    public void GetAirportPosition_OakAndKoak_AreTheSameAirportPoint()
    {
        (double Lat, double Lon)? faa = NavDb.GetAirportPosition("OAK");
        (double Lat, double Lon)? icao = NavDb.GetAirportPosition("KOAK");

        Assert.NotNull(faa);
        Assert.Equal(faa, icao);
        Assert.Equal(icao, NavDb.GetFixPosition("KOAK"));
    }

    [Theory]
    [InlineData("ZZZZ")]
    [InlineData("SUNOL")]
    [InlineData("")]
    public void GetAirportPosition_UnknownAirport_ReturnsNull(string id) => Assert.Null(NavDb.GetAirportPosition(id));

    /// <summary>
    /// The pure-letter FAA id of an airport that has an ICAO id names no fix: PAO (Palo Alto, no CIFP navaid) resolves to nothing
    /// as a route token and is gone from the fix names, while KPAO names the airport and the airport lookups keep PAO.
    /// </summary>
    [Fact]
    public void GetFixPosition_LetterFaaIdOfAnIcaoAirport_IsNoFix()
    {
        Assert.False(CifpNavaids.Value.ContainsKey("PAO"));
        (double Lat, double Lon)? airport = NavDb.GetAirportPosition("PAO");

        Assert.NotNull(airport);
        Assert.Null(NavDb.GetFixPosition("PAO"));
        Assert.Null(NavDb.ResolveFixOrFrd("PAO"));
        Assert.Null(FrdResolver.Resolve("PAO090005", NavDb));
        Assert.Equal(airport, NavDb.GetFixPosition("KPAO"));
        Assert.Equal(airport, NavDb.GetAirportPosition("KPAO"));
        Assert.DoesNotContain("PAO", NavDb.AllFixNames);
        Assert.Contains("KPAO", NavDb.AllFixNames);
        Assert.DoesNotContain(NavDb.GetFixTuples(), fix => fix.Name == "PAO");
    }

    /// <summary>An FAA id with a digit stays a fix, whether the airport has no ICAO id (O27, 1O3) or has one (4A2 is PAAB).</summary>
    [Theory]
    [InlineData("O27")]
    [InlineData("1O3")]
    [InlineData("4A2")]
    public void GetFixPosition_DigitLid_IsTheAirport(string lid)
    {
        (double Lat, double Lon)? airport = NavDb.GetAirportPosition(lid);

        Assert.NotNull(airport);
        Assert.Equal(airport, NavDb.GetFixPosition(lid));
    }

    /// <summary>
    /// A NavData fix named like an ICAO airport's pure-letter FAA id is never used for that id unless it lies within 1 nm of the
    /// airport (IAD): AND and BEA lie thousands of nm away, CCR 3 nm from Buchanan Field after the CONCORD VOR/DME left the CIFP.
    /// The bare id is refused, the ICAO id is the airport.
    /// </summary>
    [Theory]
    [InlineData("AND")]
    [InlineData("BEA")]
    [InlineData("CCR")]
    public void GetFixPosition_NavDataFixNamedLikeAnIcaoAirportsFaaId_IsNoFix(string id)
    {
        Assert.False(CifpNavaids.Value.ContainsKey(id));

        Assert.Null(NavDb.GetFixPosition(id));
        Assert.Equal(NavDb.GetAirportPosition(id), NavDb.GetFixPosition("K" + id));
    }

    /// <summary>
    /// A CIFP navaid of a foreign region never takes an ICAO airport's pure-letter FAA id: TRI is Tri-Cities, not Piarco, and PNA
    /// Pinedale. The bare id is refused, the ICAO id is the airport.
    /// </summary>
    [Theory]
    [InlineData("TRI")]
    [InlineData("PNA")]
    public void GetFixPosition_ForeignNavaidNamedLikeAnIcaoAirportsFaaId_IsNoFix(string id)
    {
        Assert.False(CifpNavaids.Value[id].IsDomesticRegion);

        Assert.Null(NavDb.GetFixPosition(id));
        Assert.Equal(NavDb.GetAirportPosition(id), NavDb.GetFixPosition("K" + id));
    }

    [Fact]
    public void ExpandRouteForNavigation_BareFirstTokenNamingTheDeparture_IsTheNavaidAndKept()
    {
        // SAC names both Sacramento Executive (KSAC) and the SACRAMENTO VORTAC, ~5 nm from it. A bare route token is
        // always the navaid, so leading a route from KSAC it lies outside the departure vicinity and stays.
        (double Lat, double Lon) vor = NavDb.GetFixPosition("SAC")!.Value;
        (double Lat, double Lon) airport = NavDb.GetAirportPosition("KSAC")!.Value;
        Assert.True(GeoMath.DistanceNm(vor.Lat, vor.Lon, airport.Lat, airport.Lon) > 3.0);

        IReadOnlyList<string> expanded = NavDb.ExpandRouteForNavigation("SAC LIN", "KSAC");

        Assert.Equal(["SAC", "LIN"], expanded);
    }

    [Fact]
    public void ExpandRouteForNavigation_SameNameAfterTheAirportToken_IsTheNavaid()
    {
        IReadOnlyList<string> expanded = NavDb.ExpandRouteForNavigation("KSAC SAC LIN", "KSAC");

        Assert.Equal(["SAC", "LIN"], expanded);
    }

    [Fact]
    public void ResolveDepartureRoute_KsacSacLin_FirstTargetIsTheSacramentoVortac()
    {
        CifpNavaid vor = CifpNavaids.Value["SAC"];
        using IDisposable _ = NavigationDatabase.ScopedOverride(NavDb);
        var aircraft = new AircraftState
        {
            Callsign = "UAL123",
            AircraftType = "B738",
            Position = new LatLon(KsacLat, KsacLon),
            FlightPlan = new AircraftFlightPlan
            {
                FlightRules = "IFR",
                Route = "KSAC SAC LIN",
                Departure = "KSAC",
                Destination = "KSMF",
            },
        };

        DepartureRouteResult? result = DepartureClearanceHandler.ResolveDepartureRoute(new DefaultDeparture(), aircraft, null);

        Assert.NotNull(result);
        Assert.Equal(["SAC", "LIN"], result.Targets.Select(t => t.Name));
        AssertWithin((result.Targets[0].Position.Lat, result.Targets[0].Position.Lon), (vor.Lat, vor.Lon), 0.1, "SAC target vs SACRAMENTO VORTAC");
    }

    [Fact]
    public void ResolveDepartureRoute_FrdToken_IsFlownAtItsFixRadialDistance()
    {
        LatLon expected = FrdResolver.Resolve("LIN090020", NavDb)!.Value;
        using IDisposable _ = NavigationDatabase.ScopedOverride(NavDb);
        var aircraft = new AircraftState
        {
            Callsign = "UAL123",
            AircraftType = "B738",
            Position = new LatLon(KsacLat, KsacLon),
            FlightPlan = new AircraftFlightPlan
            {
                FlightRules = "IFR",
                Route = "KSAC SAC LIN LIN090020",
                Departure = "KSAC",
                Destination = "KRNO",
            },
        };

        DepartureRouteResult? result = DepartureClearanceHandler.ResolveDepartureRoute(new DefaultDeparture(), aircraft, null);

        Assert.NotNull(result);
        Assert.Equal(["SAC", "LIN", "LIN090020"], result.Targets.Select(t => t.Name));
        AssertWithin((result.Targets[2].Position.Lat, result.Targets[2].Position.Lon), (expected.Lat, expected.Lon), 0.1, "LIN090020 target");
    }

    // Airports published with only their FAA id, which a CIFP navaid also carries.
    [Theory]
    [InlineData("AZN")]
    [InlineData("HEY")]
    [InlineData("HGT")]
    [InlineData("TNV")]
    public void GetFixPosition_FaaOnlyAirportIdSharedWithANavaid_IsTheNavaid(string id)
    {
        CifpNavaid navaid = CifpNavaids.Value[id];

        (double Lat, double Lon)? pos = NavDb.GetFixPosition(id);

        Assert.NotNull(pos);
        Assert.Equal((navaid.Lat, navaid.Lon), pos.Value);
    }

    [Theory]
    [InlineData("AZN")]
    [InlineData("HEY")]
    [InlineData("HGT")]
    [InlineData("TNV")]
    public void GetFixPosition_KFormOfFaaOnlyAirport_IsTheAirport(string id)
    {
        (double Lat, double Lon)? airport = NavDb.GetAirportPosition(id);

        Assert.NotNull(airport);
        Assert.Equal(airport, NavDb.GetFixPosition("K" + id));
        Assert.Equal(airport, NavDb.GetAirportPosition("K" + id));
        Assert.True(NavDb.TryResolveAirport("K" + id, out string canonical));
        Assert.Equal(id, canonical);
    }

    /// <summary>The airports sharing a bare FAA id with a standalone TACAN or DME (US regions), with the navaid's distance from the airport.</summary>
    private static IEnumerable<(string Ident, double ApartNm)> TacanOrDmeAirportCollisions()
    {
        foreach ((string ident, CifpNavaid navaid) in CifpNavaids.Value)
        {
            if ((navaid.Type is "TACAN" or "DME") && navaid.IsDomesticRegion && (NavDb.GetAirportPosition(ident) is { } airport))
            {
                yield return (ident, GeoMath.DistanceNm(airport.Lat, airport.Lon, navaid.Lat, navaid.Lon));
            }
        }
    }

    /// <summary>
    /// A standalone TACAN or DME takes a bare FAA airport id it shares, as a VOR does. These are the ones over 5 nm from their
    /// airport, where a bare id moves the most: each bare id is the navaid, and the airport keeps its ICAO id.
    /// </summary>
    [Fact]
    public void TacanOrDmeSharingAnAirportId_OverFiveNmAway_IsTheNavaid_AndTheIcaoIdIsTheAirport()
    {
        string[] expected =
        [
            "BGD",
            "CNU",
            "CSG",
            "DNV",
            "EEN",
            "ERI",
            "FLP",
            "FOD",
            "GSH",
            "HUL",
            "LNR",
            "LVL",
            "MKG",
            "MSL",
            "MSS",
            "OTM",
            "PNN",
            "PNT",
            "UIN",
            "VLA",
        ];
        string[] far = [.. TacanOrDmeAirportCollisions().Where(c => c.ApartNm > 5).Select(c => c.Ident).Order(StringComparer.Ordinal)];

        Assert.Equal(expected, far);
        foreach (string ident in far)
        {
            CifpNavaid navaid = CifpNavaids.Value[ident];
            (double Lat, double Lon) airport = NavDb.GetAirportPosition(ident)!.Value;
            AssertWithin(NavDb.GetFixPosition(ident)!.Value, (navaid.Lat, navaid.Lon), 0.01, $"GetFixPosition({ident}) vs the navaid");
            Assert.True(NavDb.TryResolveAirport(ident, out string icao));
            Assert.Equal(airport, NavDb.GetAirportPosition(icao));
            Assert.Equal(airport, NavDb.GetFixPosition(icao));
        }
    }

    /// <summary>
    /// Every airport sharing its FAA id with a standalone TACAN or DME stays nameable: by its ICAO id, or, published with only its
    /// FAA id, by the K-prefixed id the database gives it.
    /// </summary>
    [Fact]
    public void TacanOrDmeSharingAnAirportId_TheAirportResolvesByItsIcaoOrKPrefixedId()
    {
        string[] unnamed =
        [
            .. TacanOrDmeAirportCollisions()
                .Select(c => c.Ident)
                .Where(ident =>
                {
                    (double Lat, double Lon) airport = NavDb.GetAirportPosition(ident)!.Value;
                    string id = (NavDb.TryResolveAirport(ident, out string canonical) && (canonical != ident)) ? canonical : "K" + ident;
                    return (NavDb.GetAirportPosition(id) != airport) || (NavDb.GetFixPosition(id) != airport);
                }),
        ];

        Assert.Empty(unnamed);
    }

    /// <summary>
    /// Dobbins (DOB) is published with only its FAA id, which the DOBBINS TACAN also carries: the bare id is the TACAN and the
    /// airport is named KDOB, as for a VOR (HEY, AZN).
    /// </summary>
    [Fact]
    public void FaaOnlyAirportSharingATacanId_Dob_IsTheTacan_AndKdobIsTheAirport()
    {
        CifpNavaid tacan = CifpNavaids.Value["DOB"];
        (double Lat, double Lon)? airport = NavDb.GetAirportPosition("DOB");

        Assert.Equal("TACAN", tacan.Type);
        Assert.NotNull(airport);
        Assert.True(NavDb.TryResolveAirport("DOB", out string canonical));
        Assert.Equal("DOB", canonical);
        AssertWithin(NavDb.GetFixPosition("DOB")!.Value, (tacan.Lat, tacan.Lon), 0.01, "GetFixPosition(DOB) vs DOBBINS TACAN");
        Assert.Equal(airport, NavDb.GetAirportPosition("KDOB"));
        Assert.Equal(airport, NavDb.GetFixPosition("KDOB"));
    }

    private static void AssertWithin((double Lat, double Lon) actual, (double Lat, double Lon) expected, double maxNm, string what)
    {
        double offNm = GeoMath.DistanceNm(actual.Lat, actual.Lon, expected.Lat, expected.Lon);
        Assert.True(offNm < maxNm, $"{what}: {offNm:F2} nm apart ({actual.Lat:F5},{actual.Lon:F5})");
    }
}
