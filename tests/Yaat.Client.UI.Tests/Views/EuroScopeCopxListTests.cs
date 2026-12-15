using Avalonia.Headless.XUnit;
using Xunit;
using Yaat.Client.ContextMenus;
using Yaat.Client.Models;
using Yaat.Client.Views.Scope.EuroScopeFlyouts;
using Yaat.Sim;
using Yaat.Sim.Data;
using Yaat.Sim.Phases;
using Yaat.Sim.Testing;

namespace Yaat.Client.UI.Tests.Views;

/// <summary>
/// The rows of the EuroScope tag's COPX list on the committed navdata: the fixes still flown, the filed route beyond them, the
/// expected approach's fixes, then the destination, each with the procedure that gives it. BDEGA4 from LEGGS is LEGGS PYLLE BGGLO
/// LOZIT BDEGA CORKK BRIXX for every runway; the KSFO ILS 28R is CEPIN AXMUL after its transitions, none of which starts on BDEGA4.
/// </summary>
public class EuroScopeCopxListTests
{
    public EuroScopeCopxListTests() => TestVnasData.EnsureInitialized();

    internal static AircraftModel Arrival(params string[] flown) =>
        new()
        {
            Callsign = "DAL1342",
            Route = "LEGGS BDEGA4",
            Departure = "KSEA",
            Destination = "KSFO",
            ExpectedApproach = "I28R",
            NavigatingTo = flown.FirstOrDefault() ?? "",
            NavigationRoute = [.. flown],
        };

    /// <summary>The point <paramref name="fraction"/> of the way between two fixes or airports.</summary>
    internal static LatLon Between(string from, string to, double fraction)
    {
        LatLon start = Assert.IsType<LatLon>(FixList.Position(from));
        LatLon end = Assert.IsType<LatLon>(FixList.Position(to));
        return Interpolate(start, end, fraction);
    }

    private static LatLon Interpolate(LatLon start, LatLon end, double fraction) =>
        new(start.Lat + ((end.Lat - start.Lat) * fraction), start.Lon + ((end.Lon - start.Lon) * fraction));

    private static LatLon RunwayThreshold(string airport, string runway)
    {
        RunwayInfo info = Assert.IsType<RunwayInfo>(NavigationDatabase.Instance.GetRunway(airport, runway));
        return new LatLon(info.ThresholdLatitude, info.ThresholdLongitude);
    }

    private static LatLon AxmulToRunway(double fraction) =>
        Interpolate(Assert.IsType<LatLon>(FixList.Position("AXMUL")), RunwayThreshold("KSFO", "28R"), fraction);

    /// <summary>
    /// A point on the CEPIN–AXMUL line <paramref name="fractionFromCepin"/> of the way from CEPIN, 0.05 NM south of it.
    /// </summary>
    private static LatLon SouthOfCepinAxmul(double fractionFromCepin)
    {
        LatLon cepin = Assert.IsType<LatLon>(FixList.Position("CEPIN"));
        LatLon axmul = Assert.IsType<LatLon>(FixList.Position("AXMUL"));
        LatLon onLine = Interpolate(cepin, axmul, fractionFromCepin);
        return GeoMath.ProjectPoint(onLine, new TrueHeading(180), 0.05);
    }

    private static List<string> Rows(AircraftModel aircraft, NavigationDatabase? navDb) =>
        [.. EuroScopeCopxList.Rows(aircraft, navDb).Select(row => $"{row.Fix} {row.Source}")];

    private static List<string> Rows(AircraftModel aircraft) => Rows(aircraft, NavigationDatabase.Instance);

    [AvaloniaFact]
    public void MidStar_ExpectingAnIls_ListsTheRestOfTheStar_TheApproach_ThenTheDestination() =>
        Assert.Equal(["BDEGA BDEGA4", "CORKK BDEGA4", "BRIXX BDEGA4", "CEPIN I28R", "AXMUL I28R", "KSFO direct"], Rows(Arrival("BDEGA")));

    /// <summary>EMZOH4 splits after SKIZM; the branch for the expected approach's runway is the STAR's, its last fix included.</summary>
    [AvaloniaTheory]
    [InlineData(null, new[] { "SKIZM EMZOH4", "KOAK direct" })]
    [InlineData(
        "I30",
        new[]
        {
            "SKIZM EMZOH4",
            "MYRIB EMZOH4",
            "MYHIP EMZOH4",
            "MYNEE EMZOH4",
            "MYSHN EMZOH4",
            "MYCAF I30",
            "FRNNY I30",
            "WUVON I30",
            "MITOE I30",
            "KOAK direct",
        }
    )]
    public void SplittingStar_FollowsTheExpectedApproachsBranch_OrStopsAtTheSplit(string? approach, string[] expected)
    {
        AircraftModel aircraft = Arrival("SKIZM");
        aircraft.Route = "RGOOD EMZOH4";
        aircraft.Destination = "KOAK";
        aircraft.ExpectedApproach = approach;

        Assert.Equal(expected, Rows(aircraft));
    }

    [AvaloniaFact]
    public void FlyingTheApproach_ListsNoApproachFixAlreadyCrossed()
    {
        Assert.Equal(["AXMUL I28R", "RW28R I28R", "KSFO direct"], Rows(Arrival("AXMUL", "RW28R")));
        Assert.Equal(["RW28R I28R", "KSFO direct"], Rows(Arrival("RW28R")));
    }

    [AvaloniaFact]
    public void NoFiledRoute_ListsTheFlownFixesAsDirect_ThenTheApproach()
    {
        AircraftModel aircraft = Arrival("SUNOL", "CEDES");
        aircraft.Route = "";

        Assert.Equal(["SUNOL direct", "CEDES direct", "CEPIN I28R", "AXMUL I28R", "KSFO direct"], Rows(aircraft));
    }

    [AvaloniaFact]
    public void FiledAirway_NamesTheAirway_ItsEntryAndExitIncluded()
    {
        var aircraft = new AircraftModel
        {
            Route = "SUNOL DCT OAK V6 SAC",
            Departure = "KSJC",
            Destination = "KSAC",
            NavigatingTo = "SUNOL",
            NavigationRoute = ["SUNOL"],
        };

        Assert.Equal(
            ["SUNOL direct", "OAK V6", "FESIK V6", "COLLI V6", "PITTS V6", "RYMAR V6", "REJOY V6", "COUPS V6", "SAC V6", "KSAC direct"],
            Rows(aircraft)
        );
    }

    [AvaloniaFact]
    public void FiledSid_NamesTheSid_ForItsBodyAndTransition()
    {
        var aircraft = new AircraftModel
        {
            Route = "CNDEL6 YYUNG",
            Departure = "KOAK",
            Destination = "KLAX",
            NavigatingTo = "PORTE",
            NavigationRoute = ["PORTE", "FFOIL"],
        };

        Assert.Equal(["PORTE CNDEL6", "FFOIL CNDEL6", "LIBBO CNDEL6", "YYUNG CNDEL6", "KLAX direct"], Rows(aircraft));
    }

    /// <summary>With no next fix the list starts where a proceed on course would rejoin: past the fixes already behind.</summary>
    [AvaloniaTheory]
    [InlineData("KSEA", "LEGGS", 0.5, 0)]
    [InlineData("LEGGS", "PYLLE", 0.5, 1)]
    [InlineData("LOZIT", "BDEGA", 0.5, 4)]
    public void OnAHeading_StartsAtTheFirstFixStillAhead(string from, string to, double fraction, int passed)
    {
        AircraftModel aircraft = Arrival();
        aircraft.Route = "KSEA LEGGS BDEGA4 KSFO";
        aircraft.AssignedHeading = new MagneticHeading(130);
        aircraft.Position = Between(from, to, fraction);
        string[] whole =
        [
            "LEGGS BDEGA4",
            "PYLLE BDEGA4",
            "BGGLO BDEGA4",
            "LOZIT BDEGA4",
            "BDEGA BDEGA4",
            "CORKK BDEGA4",
            "BRIXX BDEGA4",
            "CEPIN I28R",
            "AXMUL I28R",
            "KSFO direct",
        ];

        Assert.Equal(whole[passed..], Rows(aircraft));
    }

    [AvaloniaFact]
    public void OnAHeading_PastTheLastFix_ListsOnlyTheDestination()
    {
        AircraftModel aircraft = Arrival();
        aircraft.ExpectedApproach = null;
        aircraft.AssignedHeading = new MagneticHeading(130);
        aircraft.Position = Between("CORKK", "BRIXX", 1.5);

        Assert.Equal(["KSFO direct"], Rows(aircraft));
    }

    /// <summary>A route flown out and back on one airway names each fix once, where it comes first.</summary>
    [AvaloniaFact]
    public void FixFiledTwice_IsListedOnce_WhereItComesFirst()
    {
        var aircraft = new AircraftModel
        {
            Route = "OAK V6 SAC V6 OAK",
            Departure = "KSJC",
            Destination = "KSFO",
            AssignedHeading = new MagneticHeading(330),
            Position = Between("KSJC", "OAK", 0.5),
        };

        Assert.Equal(["OAK V6", "FESIK V6", "COLLI V6", "PITTS V6", "RYMAR V6", "REJOY V6", "COUPS V6", "SAC V6", "KSFO direct"], Rows(aircraft));
    }

    [AvaloniaFact]
    public void DirectOffTheFiledRoute_ListsThatFix_TheApproach_AndTheDestination() =>
        Assert.Equal(["SUNOL direct", "CEPIN I28R", "AXMUL I28R", "KSFO direct"], Rows(Arrival("SUNOL")));

    /// <summary>SFO alone is the VORTAC, so a destination filed that way is listed by its ICAO id.</summary>
    [AvaloniaFact]
    public void DestinationFiledByItsFaaId_IsListedAsTheAirport()
    {
        AircraftModel aircraft = Arrival("BRIXX");
        aircraft.Destination = "SFO";
        aircraft.ExpectedApproach = null;

        Assert.Equal("KSFO direct", Rows(aircraft)[^1]);
    }

    [AvaloniaFact]
    public void OnAHeading_BehindCepin_StartsAtTheDestination()
    {
        AircraftModel aircraft = Arrival();
        aircraft.Heading = new TrueHeading(298);
        aircraft.Position = AxmulToRunway(0.25);

        Assert.Equal(["KSFO direct"], Rows(aircraft));
    }

    /// <summary>The point 55% of the way from CEPIN to AXMUL, 0.05 NM south of the line, so both fixes are more than 2 NM off.</summary>
    [AvaloniaFact]
    public void OnAHeading_BehindCepin_SouthOfTheLine_StartsAtTheAlignedLegAhead()
    {
        AircraftModel aircraft = Arrival();
        aircraft.Heading = new TrueHeading(298);
        aircraft.Position = SouthOfCepinAxmul(0.55);

        Assert.Equal(["AXMUL I28R", "KSFO direct"], Rows(aircraft));
    }

    [AvaloniaFact]
    public void OnAHeading_DownwindAtSfo_KeepsTheFixesAhead()
    {
        AircraftModel aircraft = Arrival();
        aircraft.Heading = new TrueHeading(118);
        aircraft.Position = new LatLon(37.654, -122.280);

        Assert.Equal(["CEPIN I28R", "AXMUL I28R", "KSFO direct"], Rows(aircraft));
    }

    [AvaloniaFact]
    public void OnAHeading_TowardCepin_StartsAtCepin()
    {
        AircraftModel aircraft = Arrival();
        aircraft.Heading = new TrueHeading(118);
        aircraft.Position = SouthOfCepinAxmul(0.55);

        Assert.Equal(["CEPIN I28R", "AXMUL I28R", "KSFO direct"], Rows(aircraft));
    }

    [AvaloniaFact]
    public void OnAHeading_OnTheCepinAxmulLine_StartsAtAxmul()
    {
        AircraftModel aircraft = Arrival();
        aircraft.Heading = new TrueHeading(298);
        aircraft.Position = Between("CEPIN", "AXMUL", 0.55);

        Assert.Equal(["AXMUL I28R", "KSFO direct"], Rows(aircraft));
    }

    [AvaloniaFact]
    public void OnAHeading_WithNoDestinationPosition_KeepsTheSharedRulesAnswer()
    {
        AircraftModel aircraft = Arrival();
        aircraft.Destination = "";
        aircraft.Heading = new TrueHeading(140);
        aircraft.Position = Between("CORKK", "BRIXX", 0.5);

        Assert.Equal(["BRIXX BDEGA4"], Rows(aircraft));
    }

    [AvaloniaFact]
    public void ArcPointNavigatingTo_SkipsToTheFirstRouteFix()
    {
        AircraftModel aircraft = Arrival();
        aircraft.NavigatingTo = "ARC01";
        aircraft.NavigationRoute = ["AXMUL", "RW28R"];

        Assert.Equal("AXMUL", FixList.NextFix(aircraft));
        Assert.Equal(["AXMUL I28R", "RW28R I28R", "KSFO direct"], Rows(aircraft));
    }

    [AvaloniaFact]
    public void PatternPointNavigatingTo_HasNoNextFix_AndListsOnlyTheDestination()
    {
        var aircraft = new AircraftModel
        {
            Callsign = "N1",
            Destination = "KSFO",
            NavigatingTo = "PTN-LEADIN",
            NavigationRoute = ["PTN-LEADIN", "PTN-ENTRY"],
        };

        Assert.Equal("", FixList.NextFix(aircraft));
        Assert.Equal(["KSFO direct"], Rows(aircraft));
    }

    [AvaloniaFact]
    public void DirectToDeparture_IsNotListed_WithOrWithoutNavData()
    {
        AircraftModel aircraft = KoakToKlax("KLAX");

        Assert.Equal(["KLAX direct"], Rows(aircraft));
        Assert.Equal(["KLAX direct"], Rows(aircraft, null));
    }

    [AvaloniaFact]
    public void DirectToDeparture_WhenItIsTheDestination_KeepsTheDestinationRow()
    {
        AircraftModel aircraft = KoakToKlax("KOAK");

        Assert.Equal(["KOAK direct"], Rows(aircraft));
        Assert.Equal(["KOAK direct"], Rows(aircraft, null));
    }

    private static AircraftModel KoakToKlax(string destination) =>
        new()
        {
            Callsign = "N1",
            Departure = "KOAK",
            Destination = destination,
            NavigatingTo = "KOAK",
            NavigationRoute = ["KOAK"],
        };

    [AvaloniaFact]
    public void WithoutNavigationData_ListsTheFlownFixesAndTheDestination()
    {
        List<CopxRow> rows = EuroScopeCopxList.Rows(Arrival("BDEGA", "CORKK"), null);

        Assert.Equal(["BDEGA - direct", "CORKK - direct", "KSFO  - direct"], rows.Select(row => row.Text));
    }
}
