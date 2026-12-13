using System.Globalization;
using Xunit;
using Yaat.Sim.Data;
using Yaat.Sim.Pilot;

namespace Yaat.Sim.Tests.Pilot;

/// <summary>
/// Unit tests for <see cref="PilotSayBuilder"/> plain-text formatters. SAY-class verbs
/// emit plain numeric values; downstream consumers (RPO readback, TTS) own radio
/// phraseology like digit-by-digit speech, "thousand"/"hundred" forms, and "Mach point X".
/// </summary>
public class PilotSayBuilderTests
{
    [Theory]
    [InlineData(360, "360")]
    [InlineData(1, "001")]
    [InlineData(90, "090")]
    [InlineData(270, "270")]
    public void PlainHeading_AlwaysThreeDigitsZeroPadded(int hdg, string expected) => Assert.Equal(expected, PilotSayBuilder.PlainHeading(hdg));

    [Theory]
    [InlineData(0, "0")]
    [InlineData(500, "500")]
    [InlineData(5000, "5,000")]
    [InlineData(5300, "5,300")]
    [InlineData(8000, "8,000")]
    [InlineData(17900, "17,900")]
    [InlineData(18000, "FL180")]
    [InlineData(25000, "FL250")]
    [InlineData(35000, "FL350")]
    public void PlainAltitude_CommaThousandsBelowFL180_FlightLevelAbove(int alt, string expected) =>
        Assert.Equal(expected, PilotSayBuilder.PlainAltitude(alt));

    [Theory]
    [InlineData(0.78, "0.78")]
    [InlineData(0.65, "0.65")]
    [InlineData(0.8, "0.80")]
    public void PlainMach_TwoDecimals(double mach, string expected) => Assert.Equal(expected, PilotSayBuilder.PlainMach(mach));

    /// <summary>
    /// The expected approach is named as a readback names it (ApproachReadbackName), its type from the destination's CIFP
    /// procedure: an RNP approach is RNAV, a circling GPS-A a GPS approach, an LBC-B a localizer back course.
    /// </summary>
    [Theory]
    [InlineData("KOAK", "I30", "ILS runway 30")]
    [InlineData("KOTH", "H05-Z", "RNAV Z runway 5")]
    [InlineData("S59", "GPS-A", "GPS A")]
    [InlineData("KMFR", "LBC-B", "LOC BC B")]
    [InlineData("KOAK", "RNAV28L", "RNAV Y runway 28L")]
    [InlineData("KOAK", "28L", "RNAV Y runway 28L")]
    public void PlainApproach_NamesTheApproachAsItsReadbackDoes(string airport, string id, string expected)
    {
        TestVnasData.EnsureInitialized();

        Assert.Equal(expected, PilotSayBuilder.PlainApproach(airport, id));
    }

    // ── BuildPosition ────────────────────────────────────────────────────────
    // Position reports anchor on fixes the working controller is likely to recognize:
    // departure/destination airport, filed-route fixes (expanded SIDs/STARs/airways),
    // and active DCT-queue fixes. When the chosen anchor is a fix (not an airport),
    // the readback appends a parenthetical airport reference for an unfamiliar reader.
    // If no candidate is within 50 nm, falls back to the nearest sizeable airport
    // (max runway ≥ 6,500 ft) within 100 nm.

    private static AircraftState MakeAircraftAt(double lat, double lon)
    {
        return new AircraftState
        {
            Callsign = "TST01",
            AircraftType = "B738",
            Position = new LatLon(lat, lon),
            TrueHeading = new TrueHeading(0),
            TrueTrack = new TrueHeading(0),
            Altitude = 5000,
            IndicatedAirspeed = 250,
            IsOnGround = false,
        };
    }

    [Fact]
    public void BuildPosition_DepartureAirportAnchor_ShowsCodeAndFriendlyName()
    {
        TestVnasData.EnsureInitialized();
        NavigationDatabase? navDb = TestVnasData.NavigationDb;
        if (navDb is null)
        {
            return;
        }
        using IDisposable _ = NavigationDatabase.ScopedOverride(navDb);

        (double Lat, double Lon)? oakPos = navDb.GetFixPosition("KOAK");
        if (oakPos is null)
        {
            return;
        }

        // Aircraft 5 nm north of KOAK on departure roll.
        AircraftState ac = MakeAircraftAt(oakPos.Value.Lat + 5.0 / 60.0, oakPos.Value.Lon);
        ac.FlightPlan.Departure = "KOAK";
        ac.FlightPlan.Destination = "KSAN";

        string result = PilotSayBuilder.BuildPosition(ac);

        Assert.Contains("KOAK", result);
        Assert.Contains("Oakland", result);
        Assert.Contains("Airport", result);
    }

    [Fact]
    public void BuildPosition_DestinationAirportAnchor_ShowsCodeAndFriendlyName()
    {
        TestVnasData.EnsureInitialized();
        NavigationDatabase? navDb = TestVnasData.NavigationDb;
        if (navDb is null)
        {
            return;
        }
        using IDisposable _ = NavigationDatabase.ScopedOverride(navDb);

        (double Lat, double Lon)? sfoPos = navDb.GetFixPosition("KSFO");
        if (sfoPos is null)
        {
            return;
        }

        // Aircraft 8 nm east of KSFO on final.
        AircraftState ac = MakeAircraftAt(sfoPos.Value.Lat, sfoPos.Value.Lon + 8.0 / 60.0);
        ac.FlightPlan.Departure = "KLAX";
        ac.FlightPlan.Destination = "KSFO";

        string result = PilotSayBuilder.BuildPosition(ac);

        Assert.Contains("KSFO", result);
        Assert.Contains("San Francisco", result);
    }

    [Fact]
    public void BuildPosition_RouteSacWithBareSacDestination_NamesAndMeasuresTheVortac()
    {
        // SAC is both the SACRAMENTO VORTAC and Sacramento Executive's FAA id, 4.97 nm apart. A destination filed as
        // bare "SAC" means the airport; the route's SAC token is the VORTAC, and each anchor is named and measured
        // from its own position.
        TestVnasData.EnsureInitialized();
        NavigationDatabase navDb = TestVnasData.NavigationDb!;
        using IDisposable _ = NavigationDatabase.ScopedOverride(navDb);

        var vortac = new LatLon(navDb.GetFixPosition("SAC")!.Value.Lat, navDb.GetFixPosition("SAC")!.Value.Lon);
        var airport = new LatLon(navDb.GetAirportPosition("SAC")!.Value.Lat, navDb.GetAirportPosition("SAC")!.Value.Lon);
        // 2 nm past the VORTAC on the far side from the airport, so the VORTAC is the nearest anchor.
        LatLon here = GeoMath.ProjectPoint(vortac, new TrueHeading(GeoMath.BearingTo(airport, vortac)), 2.0);
        AircraftState ac = MakeAircraftAt(here.Lat, here.Lon);
        ac.FlightPlan.Departure = "KOAK";
        ac.FlightPlan.Destination = "SAC";
        ac.FlightPlan.Route = "SAC";

        string result = PilotSayBuilder.BuildPosition(ac);

        Assert.StartsWith("2 miles ", result);
        Assert.Contains("of SAC - Sacramento VORTAC", result);
    }

    [Fact]
    public void BuildPosition_BareSacDestination_NamesTheAirportNotTheVortac()
    {
        TestVnasData.EnsureInitialized();
        NavigationDatabase navDb = TestVnasData.NavigationDb!;
        using IDisposable _ = NavigationDatabase.ScopedOverride(navDb);

        (double Lat, double Lon) airport = navDb.GetAirportPosition("SAC")!.Value;
        AircraftState ac = MakeAircraftAt(airport.Lat, airport.Lon);
        ac.FlightPlan.Departure = "KOAK";
        ac.FlightPlan.Destination = "SAC";

        string result = PilotSayBuilder.BuildPosition(ac);

        Assert.Equal("Over KSAC - Sacramento Airport", result);
    }

    [Fact]
    public void BuildPosition_NoFlightPlan_FallsBackToSizeableAirport()
    {
        TestVnasData.EnsureInitialized();
        NavigationDatabase? navDb = TestVnasData.NavigationDb;
        if (navDb is null)
        {
            return;
        }
        using IDisposable _ = NavigationDatabase.ScopedOverride(navDb);

        (double Lat, double Lon)? oakPos = navDb.GetFixPosition("KOAK");
        if (oakPos is null)
        {
            return;
        }

        // VFR aircraft, no flight plan, ~3 nm south of KOAK.
        AircraftState ac = MakeAircraftAt(oakPos.Value.Lat - 3.0 / 60.0, oakPos.Value.Lon);

        string result = PilotSayBuilder.BuildPosition(ac);

        Assert.NotEqual("Unable to determine position", result);
        // Sizeable-airport fallback should land on a nearby airport — KOAK or another major
        // ZOA field. Either way the friendly "Airport" suffix must be present.
        Assert.Contains("Airport", result);
    }

    [Fact]
    public void BuildPosition_FarFromEverything_Unable()
    {
        TestVnasData.EnsureInitialized();
        NavigationDatabase? navDb = TestVnasData.NavigationDb;
        if (navDb is null)
        {
            return;
        }
        using IDisposable _ = NavigationDatabase.ScopedOverride(navDb);

        // Mid-Pacific — no fixes or airports within 100 nm.
        AircraftState ac = MakeAircraftAt(20.0, -160.0);

        string result = PilotSayBuilder.BuildPosition(ac);

        Assert.Equal("Unable to determine position", result);
    }

    /// <summary>
    /// Picks a ZOA-area fix that is not an airport and not a VHF navaid — i.e. a named
    /// RNAV intersection like WAITZ or MENLO. Returns null if none of the candidates are
    /// present in the test navdata.
    /// </summary>
    private static (string Name, double Lat, double Lon)? FindNamedIntersection(NavigationDatabase navDb)
    {
        foreach (string? name in new[] { "WAITZ", "MENLO", "ARCHI", "STINS", "BRIXX", "GROAN", "CEDES", "WOODY", "LIDAT", "SUNOL" })
        {
            (double Lat, double Lon)? pos = navDb.GetFixPosition(name);
            if (pos is null)
            {
                continue;
            }
            if (navDb.GetAirportElevation(name) is not null)
            {
                continue;
            }
            if (navDb.GetNavaidName(name) is not null)
            {
                continue;
            }
            return (name, pos.Value.Lat, pos.Value.Lon);
        }
        return null;
    }

    [Fact]
    public void BuildPosition_VorAnchor_RendersAsCodeDashNameVor()
    {
        TestVnasData.EnsureInitialized();
        NavigationDatabase? navDb = TestVnasData.NavigationDb;
        if (navDb is null)
        {
            return;
        }
        using IDisposable _ = NavigationDatabase.ScopedOverride(navDb);

        // Pick the first VHF navaid we can find from a small candidate set.
        (string Name, double Lat, double Lon, string FriendlyName)? vor = null;
        foreach (string? code in new[] { "OSI", "SAC", "SNS", "MOD", "PYE", "OAK" })
        {
            (double Lat, double Lon)? pos = navDb.GetFixPosition(code);
            string? navaidName = navDb.GetNavaidName(code);
            if (pos is not null && !string.IsNullOrEmpty(navaidName))
            {
                vor = (code, pos.Value.Lat, pos.Value.Lon, navaidName);
                break;
            }
        }
        if (vor is null)
        {
            return;
        }

        AircraftState ac = MakeAircraftAt(vor.Value.Lat, vor.Value.Lon);
        ac.Targets.NavigationRoute.Add(new NavigationTarget { Name = vor.Value.Name, Position = new LatLon(vor.Value.Lat, vor.Value.Lon) });

        string result = PilotSayBuilder.BuildPosition(ac);

        Assert.Contains($"{vor.Value.Name} - ", result);
        Assert.Contains(" VOR", result);
    }

    /// <summary>
    /// A pilot's SAY POSITION measures from the nearest reporting point of any kind, a plain VOR included (VCV, no DME): it is
    /// spoken, never typed back. A Copy FRD string, which is typed back, anchors only on a navaid that gives a radial and a
    /// distance, here the Hector VORTAC.
    /// </summary>
    [Fact]
    public void BuildPosition_NearAPlainVor_ReportsFromIt_WhileCopyFrdAnchorsOnAnFrdCapableNavaid()
    {
        TestVnasData.EnsureInitialized();
        NavigationDatabase navDb = NavigationDatabase.Instance;
        (double Lat, double Lon) vcv = navDb.GetFixPosition("VCV")!.Value;
        (double Lat, double Lon) hec = navDb.GetFixPosition("HEC")!.Value;
        (double lat, double lon) = GeoMath.ProjectPointRaw(vcv.Lat, vcv.Lon, 90, 5);
        AircraftState ac = MakeAircraftAt(lat, lon);
        ac.Targets.NavigationRoute.Add(new NavigationTarget { Name = "VCV", Position = new LatLon(vcv.Lat, vcv.Lon) });

        string spoken = PilotSayBuilder.BuildPosition(ac);
        string? copied = FrdResolver.ToFrd(lat, lon, [("VCV", vcv.Lat, vcv.Lon), ("HEC", hec.Lat, hec.Lon)], navDb, maxNm: 100);

        Assert.StartsWith("5 miles east of VCV - ", spoken, StringComparison.Ordinal);
        Assert.NotNull(copied);
        Assert.StartsWith("HEC", copied, StringComparison.Ordinal);
    }

    [Fact]
    public void BuildPosition_IntersectionAnchor_RendersWithIntersectionSuffixAndAirportContext()
    {
        TestVnasData.EnsureInitialized();
        NavigationDatabase? navDb = TestVnasData.NavigationDb;
        if (navDb is null)
        {
            return;
        }
        using IDisposable _ = NavigationDatabase.ScopedOverride(navDb);

        (string Name, double Lat, double Lon)? fix = FindNamedIntersection(navDb);
        if (fix is null)
        {
            return;
        }

        AircraftState ac = MakeAircraftAt(fix.Value.Lat, fix.Value.Lon);
        ac.Targets.NavigationRoute.Add(new NavigationTarget { Name = fix.Value.Name, Position = new LatLon(fix.Value.Lat, fix.Value.Lon) });

        string result = PilotSayBuilder.BuildPosition(ac);

        Assert.Contains($"{fix.Value.Name} intersection", result);
        // Intersections don't self-place — the report must append a comma-separated airport context.
        Assert.Contains(", ", result);
        Assert.Contains("Airport", result);
    }

    [Fact]
    public void BuildPosition_PrefersRouteFixOverArbitraryNearbyFix()
    {
        TestVnasData.EnsureInitialized();
        NavigationDatabase? navDb = TestVnasData.NavigationDb;
        if (navDb is null)
        {
            return;
        }
        using IDisposable _ = NavigationDatabase.ScopedOverride(navDb);

        (double Lat, double Lon)? oakPos = navDb.GetFixPosition("KOAK");
        if (oakPos is null)
        {
            return;
        }

        // Aircraft 1 nm from KOAK with KOAK both as departure and on the route. The old
        // implementation picked the unrestricted nearest fix from the entire navdata
        // (often an obscure RNAV waypoint a few hundred feet away). The new
        // implementation must restrict to route candidates and pick KOAK.
        AircraftState ac = MakeAircraftAt(oakPos.Value.Lat + 1.0 / 60.0, oakPos.Value.Lon);
        ac.FlightPlan.Departure = "KOAK";
        ac.FlightPlan.Destination = "KSAN";

        string result = PilotSayBuilder.BuildPosition(ac);

        Assert.Contains("KOAK", result);
    }

    [Theory]
    // Real ZOA navdata: KOAK has "OAKLAND SAN FRANCISCO BAY" (no slash, no INTL); the metro
    // qualifier "SAN FRANCISCO" must be detected and trimmed.
    [InlineData("OAKLAND SAN FRANCISCO BAY", "Oakland Airport")]
    [InlineData("SAN FRANCISCO INTL", "San Francisco Airport")]
    [InlineData("JOHN F KENNEDY INTL", "John F Kennedy Airport")]
    [InlineData("DENVER INTL", "Denver Airport")]
    [InlineData("CHICAGO O'HARE INTL", "Chicago O'hare Airport")] // TextInfo.ToTitleCase quirk: doesn't recapitalize after an apostrophe
    [InlineData("LIVERMORE MUNI", "Livermore Airport")]
    [InlineData("STOCKTON METRO", "Stockton Airport")]
    [InlineData("SACRAMENTO EXEC", "Sacramento Airport")]
    [InlineData("MONTEREY RGNL", "Monterey Airport")]
    [InlineData("NORMAN Y MINETA SAN JOSE INTL", "Norman Y Mineta Airport")]
    [InlineData("PALO ALTO", "Palo Alto Airport")]
    [InlineData("SEATTLE-TACOMA INTL", "Seattle-Tacoma Airport")]
    public void FriendlyAirportName_StripsSuffixesAndAppendsAirport(string raw, string expected) =>
        Assert.Equal(expected, PilotSayBuilder.FriendlyAirportName(raw));

    // ── BuildHeading ─────────────────────────────────────────────────────────
    // A pilot reports MAGNETIC heading, not the aircraft's true heading. The current
    // heading (and any turn target) is converted true→magnetic at the aircraft's
    // position before being read back, then rounded to the nearest 5°.

    private static string ExpectedMagneticReadback(double trueDeg, LatLon pos)
    {
        double mag = MagneticDeclination.TrueToMagnetic(trueDeg, pos.Lat, pos.Lon);
        int rounded = (int)(Math.Round(mag / 5.0) * 5) % 360;
        return (rounded <= 0 ? 360 : rounded).ToString("D3", CultureInfo.InvariantCulture);
    }

    [Fact]
    public void BuildHeading_StraightAndLevel_ReportsMagneticNotTrue()
    {
        // SFO area carries ~13°E declination, so magnetic is well clear of the 270 true heading.
        var pos = new LatLon(37.62, -122.38);
        AircraftState ac = MakeAircraftAt(pos.Lat, pos.Lon);
        ac.TrueHeading = new TrueHeading(270);

        string result = PilotSayBuilder.BuildHeading(ac);

        Assert.Equal($"Heading {ExpectedMagneticReadback(270, pos)}", result);
        Assert.NotEqual("Heading 270", result); // the old true-heading bug
    }

    [Fact]
    public void BuildHeading_Turning_ReportsMagneticCurrentAndTarget()
    {
        var pos = new LatLon(37.62, -122.38);
        AircraftState ac = MakeAircraftAt(pos.Lat, pos.Lon);
        ac.TrueHeading = new TrueHeading(130);
        ac.BankAngle = -10; // negative bank = turning left
        ac.Targets.TargetTrueHeading = new TrueHeading(90);

        string result = PilotSayBuilder.BuildHeading(ac);

        Assert.Equal($"Heading {ExpectedMagneticReadback(130, pos)}, turning left {ExpectedMagneticReadback(90, pos)}", result);
    }

    [Fact]
    public void FindNearestSizeableAirport_FiltersByRunwayLength()
    {
        TestVnasData.EnsureInitialized();
        NavigationDatabase? navDb = TestVnasData.NavigationDb;
        if (navDb is null)
        {
            return;
        }

        (double Lat, double Lon)? oakPos = navDb.GetFixPosition("KOAK");
        if (oakPos is null)
        {
            return;
        }

        // KOAK has a 10,500 ft runway — qualifies at any sane threshold.
        (string Id, double Lat, double Lon)? atOak = navDb.FindNearestSizeableAirport(new LatLon(oakPos.Value.Lat, oakPos.Value.Lon), 6500, 50);
        Assert.NotNull(atOak);

        // 50,000 ft threshold — no real airport qualifies.
        (string Id, double Lat, double Lon)? noneQualify = navDb.FindNearestSizeableAirport(
            new LatLon(oakPos.Value.Lat, oakPos.Value.Lon),
            50_000,
            100
        );
        Assert.Null(noneQualify);
    }
}
