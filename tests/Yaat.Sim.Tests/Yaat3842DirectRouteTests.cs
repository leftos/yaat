using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.Data;
using Yaat.Sim.Data.Vnas;
using Yaat.Sim.Scenarios;

namespace Yaat.Sim.Tests;

/// <summary>
/// A direct keeps the whole filed route beyond its fix: the STAR transition or airway the fix enters, the filed STAR's
/// published speeds (never a descend via), and the same remainder when the direct carries a crossing. Real navdata:
/// IVINS2 into KVNY, whose HIHWY transition holds the fixes, and DYAMD5 into KSFO, whose common route publishes speeds.
/// </summary>
public sealed class Yaat3842DirectRouteTests
{
    private const string VnyRoute = "BULL3 NTELL FRAME TTE HIHWY IVINS2";
    private const string SfoRoute = "LINDZ1 LINDZ JNC BEVRR KATTS INYOE DYAMD5";
    private const int LaanePublishedKts = 280;

    private static readonly string[] HihwyChain = ["HIHWY", "MAIDD", "PEPRZ", "HEVVY", "ROKKR", "ZEPPE", "IVINS"];
    private static readonly string[] Runway01Fixes = ["LETZZ", "RLLLL", "VCTRY", "HEROO"];
    private static readonly string[] MaiddChain = ["MAIDD", "PEPRZ", "HEVVY", "ROKKR", "ZEPPE", "IVINS"];

    private readonly ITestOutputHelper _output;

    public Yaat3842DirectRouteTests(ITestOutputHelper output)
    {
        _output = output;
        TestVnasData.EnsureInitialized();
    }

    // --- The whole filed route beyond the fix ---

    [Theory]
    [InlineData("DCT")]
    [InlineData("DCTF")]
    [InlineData("TLDCT")]
    [InlineData("TRDCT")]
    [InlineData("ADCT")]
    [InlineData("ADCTF")]
    public void Route_DirectToTheStarEntryFix_FliesTheWholeTransition(string verb)
    {
        AircraftState ac = ToVny();

        SendOk(ac, $"{verb} HIHWY");

        Assert.Equal(HihwyChain, RouteNames(ac));
    }

    // --- The filed STAR's published speeds ---

    [Theory]
    [InlineData("DCT")]
    [InlineData("DCTF")]
    [InlineData("TLDCT")]
    [InlineData("TRDCT")]
    [InlineData("ADCT")]
    [InlineData("ADCTF")]
    public void Star_NeverActive_DirectToAMidStarFix_PublishedSpeedsWithoutTheVia(string verb)
    {
        AircraftState ac = ToSfo();

        SendOk(ac, $"{verb} LAANE");

        Assert.Equal("LAANE", ac.Targets.NavigationRoute[0].Name);
        AssertStarActiveWithSpeedsOnly(ac);
    }

    [Fact]
    public void Star_DirectToTheEntryFix_PublishedSpeedsWithoutTheVia()
    {
        AircraftState ac = ToSfo();

        SendOk(ac, "DCT INYOE");

        Assert.Equal(["INYOE", "DYAMD", "LAANE"], RouteNames(ac).Take(3));
        AssertStarActiveWithSpeedsOnly(ac);
    }

    [Fact]
    public void Star_DirectToAnEnrouteFixBeforeIt_PublishedSpeedsWithoutTheVia()
    {
        AircraftState ac = ToSfo();

        SendOk(ac, "DCT KATTS");

        Assert.Equal(["KATTS", "INYOE", "DYAMD", "LAANE"], RouteNames(ac).Take(4));
        AssertStarActiveWithSpeedsOnly(ac);
    }

    /// <summary>A direct off the route reaches no STAR, so the active one ends with the runway its transition set.</summary>
    [Fact]
    public void Star_ActiveThenDirectOffTheRoute_StarAndItsRunwayEnd()
    {
        AircraftState ac = OnDyamd5UnderDescendVia();

        SendOk(ac, "DCTF SUNOL");

        Assert.Equal(["SUNOL"], RouteNames(ac));
        Assert.Null(ac.Procedure.ActiveStarId);
        Assert.Null(ac.Procedure.DestinationRunway);
        Assert.False(ac.Procedure.DestinationRunwayFromStar);
    }

    [Fact]
    public void Star_VfrAircraft_NotActivated()
    {
        AircraftState ac = ToSfo();
        ac.FlightPlan.FlightRules = "VFR";

        SendOk(ac, "DCT LAANE");

        Assert.Null(ac.Procedure.ActiveStarId);
        Assert.All(ac.Targets.NavigationRoute, fix => Assert.Null(fix.SpeedRestriction));
    }

    /// <summary>The parser chains the route onto the entry fix, so the direct ends the STAR and its route reaches it again.</summary>
    [Fact]
    public void Star_ActiveUnderDescendVia_DirectToTheEntryFix_ActiveAgainRunwayKept()
    {
        AircraftState ac = OnDyamd5UnderDescendVia();

        SendOk(ac, "DCT INYOE");

        Assert.Equal("28L", ac.Procedure.DestinationRunway);
        Assert.True(ac.Procedure.DestinationRunwayFromStar);
        AssertStarActiveWithSpeedsOnly(ac);
    }

    [Fact]
    public void Star_NoneFiled_NoneActive()
    {
        AircraftState ac = Airborne("KOAK", "KRDD", "OAK SAC RBL");

        SendOk(ac, "DCT SAC");

        Assert.Equal(["SAC", "RBL"], RouteNames(ac));
        Assert.Null(ac.Procedure.ActiveStarId);
    }

    [Fact]
    public void Star_SpeedAssignedBeforeTheDirect_StaysAssigned()
    {
        AircraftState ac = ToSfo();
        SendOk(ac, "SPD 210");

        SendOk(ac, "DCT LAANE");

        Assert.Equal(210, ac.Targets.AssignedSpeed);
        AssertStarActiveWithSpeedsOnly(ac);
    }

    [Fact]
    public void Star_ActiveSid_DirectPastTheSid_EndsTheSidAndActivatesTheStar()
    {
        AircraftState ac = ToSfo();
        ac.Procedure.ActiveSidId = "LINDZ1";

        SendOk(ac, "DCT KATTS");

        Assert.Null(ac.Procedure.ActiveSidId);
        AssertStarActiveWithSpeedsOnly(ac);
    }

    [Fact]
    public void Star_ActiveSid_AppendedDirect_KeepsTheSidAndActivatesTheStar()
    {
        AircraftState ac = ToSfo();
        ac.Procedure.ActiveSidId = "LINDZ1";
        AddRoute(ac, "LINDZ");

        SendOk(ac, "ADCT KATTS");

        Assert.Equal("LINDZ1", ac.Procedure.ActiveSidId);
        AssertStarActiveWithSpeedsOnly(ac);
    }

    /// <summary>An appended direct leaves the route before it, so a crossing speed a controller put there stands.</summary>
    [Fact]
    public void Star_AppendedDirect_KeepsAnEarlierCrossingSpeed()
    {
        AircraftState ac = ToSfo();
        SendOk(ac, "CFIX LAANE 240 250");

        SendOk(ac, "ADCT ALWYS");

        Assert.Equal("DYAMD5", ac.Procedure.ActiveStarId);
        Assert.Equal(250, RouteFix(ac, "LAANE").SpeedRestriction?.SpeedKts);
    }

    // --- Restrictions the flown enroute transition publishes ---

    [Fact]
    public void Transition_LevelSpawnOnAStarWithNoCommonLegs_CarriesItsSpeeds()
    {
        AircraftState ac = SpawnLevelOnFrdmm7("BUCKO");

        Assert.Equal(280, RouteFix(ac, "HONNR").SpeedRestriction?.SpeedKts);
        Assert.Equal(280, RouteFix(ac, "COURG").SpeedRestriction?.SpeedKts);
        Assert.All(ac.Targets.NavigationRoute, fix => Assert.Null(fix.AltitudeRestriction));
    }

    /// <summary>A spawn joining at a transition fix starts at the speed published there.</summary>
    [Fact]
    public void Transition_LevelSpawnAtATransitionFix_StartsAtItsPublishedSpeed() => Assert.Equal(250, SpawnLevelOnFrdmm7("FORGT").IndicatedAirspeed);

    [Fact]
    public void Transition_DirectToItsEntryFix_CarriesItsSpeeds()
    {
        AircraftState ac = ToVny();

        SendOk(ac, "DCT HIHWY");

        AssertIvins2ActiveWithTransitionSpeeds(ac);
    }

    [Fact]
    public void Transition_OnCourseToItsEntryFix_CarriesItsSpeeds()
    {
        AircraftState ac = ToVny();
        (LatLon from, LatLon to) = (Fix("TTE"), Fix("HIHWY"));
        var track = new TrueHeading(GeoMath.BearingTo(from, to));
        ac.Position = GeoMath.ProjectPoint(from, track, GeoMath.DistanceNm(from, to) / 2);
        ac.TrueHeading = track;
        ac.TrueTrack = track;

        SendOk(ac, "OC");

        Assert.Equal(HihwyChain, RouteNames(ac));
        AssertIvins2ActiveWithTransitionSpeeds(ac);
    }

    /// <summary>PRPLE is on other IVINS2 transitions, at 280, but the route joins at HIHWY, so PRPLE takes no speed.</summary>
    [Fact]
    public void Transition_FixOfAnotherTransitionAheadOfTheFlownOne_TakesNoSpeed()
    {
        AircraftState ac = Airborne("KFAT", "KVNY", "PRPLE HIHWY IVINS2");

        SendOk(ac, "DCT PRPLE");

        Assert.Equal(["PRPLE", .. HihwyChain], RouteNames(ac));
        Assert.Null(RouteFix(ac, "PRPLE").SpeedRestriction);
        AssertIvins2ActiveWithTransitionSpeeds(ac);
    }

    // --- The kept runway's transition ---

    /// <summary>
    /// FRDMM7 runs through its runway transition, which the filed route does not name, so a direct that keeps the runway the
    /// STAR set keeps that transition's fixes too.
    /// </summary>
    [Fact]
    public void Runway_SetByTheStar_DirectKeepsItsTransitionWithSpeedsOnlyUntilADescendVia()
    {
        AircraftState ac = OnFrdmm7Runway01();

        SendOk(ac, "DCT LUISE");

        Assert.Equal("FRDMM7", ac.Procedure.ActiveStarId);
        Assert.Equal("01", ac.Procedure.DestinationRunway);
        Assert.Equal("LUISE", ac.Targets.NavigationRoute[0].Name);
        Assert.Equal(Runway01Fixes, RouteNames(ac).TakeLast(Runway01Fixes.Length));
        AssertRunway01Speeds(ac);
        Assert.All(ac.Targets.NavigationRoute, fix => Assert.Null(fix.AltitudeRestriction));

        SendOk(ac, "DVIA");

        Assert.Equal(Runway01Fixes, RouteNames(ac).TakeLast(Runway01Fixes.Length));
        AssertRunway01Speeds(ac);
        foreach (NavigationTarget published in Runway01Published().Where(fix => fix.AltitudeRestriction is not null))
        {
            Assert.Equal(published.AltitudeRestriction, RouteFix(ac, published.Name).AltitudeRestriction);
        }
    }

    [Fact]
    public void Runway_SetByTheStar_TypedCrossingWinsOnItsTransitionFix()
    {
        AircraftState ac = OnFrdmm7Runway01();

        // Out of the route's order, so the direct replaces the route rather than keeping the STAR from its first fix.
        SendOk(ac, "DCTF LUISE LETZZ/110");

        AssertAtcCrossing(ac, "LETZZ", 11_000);
        Assert.Equal(Runway01Fixes, RouteNames(ac).TakeLast(Runway01Fixes.Length));
        AssertRunway01Speeds(ac);
        Assert.All(ac.Targets.NavigationRoute.Where(fix => fix.Name != "LETZZ"), fix => Assert.Null(fix.AltitudeRestriction));
    }

    /// <summary>A direct to a fix only another runway's transition holds keeps the cleared fix.</summary>
    [Fact]
    public void Runway_DirectToAnotherRunwaysTransitionFix_KeepsTheClearedFix()
    {
        CifpStarProcedure star = Frdmm7();
        CifpTransition runway01 = Assert.IsType<CifpTransition>(NavigationCommandHandler.LookupRunwayTransition(star.RunwayTransitions, "01"));
        string other = NavigationCommandHandler.CollectExclusiveRunwayTransitionFixes(star, runway01).Order(StringComparer.Ordinal).First();
        AircraftState ac = OnFrdmm7Runway01();

        SendOk(ac, $"DCTF LUISE {other}");

        Assert.Equal(["LUISE", other], RouteNames(ac).Take(2));
    }

    /// <summary>SUNOL is off DYAMD5, so the route ends there and the runway 28L transition does not follow it.</summary>
    [Fact]
    public void Runway_DirectEndingOnAFixOffTheStar_AddsNoTransition()
    {
        AircraftState ac = OnDyamd5UnderDescendVia();

        SendOk(ac, "DCTF ALWYS SUNOL");

        Assert.Equal(["ALWYS", "SUNOL"], RouteNames(ac));
        Assert.Equal("DYAMD5", ac.Procedure.ActiveStarId);
        Assert.Equal("28L", ac.Procedure.DestinationRunway);
    }

    /// <summary>A runway an expected approach set, not the STAR, gets its transition back too and stays the approach's.</summary>
    [Fact]
    public void Runway_SetByAnExpectedApproach_DirectKeepsItsTransitionWithSpeedsOnly()
    {
        AircraftState ac = Airborne("KATL", "KDCA", "LUISE FRDMM7");
        AddRoute(ac, "BUCKO", "HONNR", "COURG", "ALWYZ");
        ac.Procedure.ActiveStarId = "FRDMM7";
        SendOk(ac, "EAPP I01");

        SendOk(ac, "DCT LUISE");

        Assert.Equal("FRDMM7", ac.Procedure.ActiveStarId);
        Assert.Equal("01", ac.Procedure.DestinationRunway);
        Assert.False(ac.Procedure.DestinationRunwayFromStar);
        Assert.Equal("LUISE", ac.Targets.NavigationRoute[0].Name);
        Assert.Equal(Runway01Fixes, RouteNames(ac).TakeLast(Runway01Fixes.Length));
        AssertRunway01Speeds(ac);
        Assert.All(ac.Targets.NavigationRoute, fix => Assert.Null(fix.AltitudeRestriction));
    }

    // --- The fix where the enroute transition meets the common route ---

    [Fact]
    public void Junction_DirectToIt_CarriesTheFiledTransitionsSpeedOnly()
    {
        AircraftState ac = Airborne("KASE", "KSFO", "INYOE DYAMD5");

        SendOk(ac, "DCT DYAMD");

        Assert.Equal("DYAMD", ac.Targets.NavigationRoute[0].Name);
        Assert.Equal(290, RouteFix(ac, "DYAMD").SpeedRestriction?.SpeedKts);
        AssertStarActiveWithSpeedsOnly(ac);
    }

    [Fact]
    public void Junction_DescendViaAfterADirectToIt_KeepsTheSpeedAndAddsTheAltitude()
    {
        AircraftState ac = Airborne("KASE", "KSFO", "INYOE DYAMD5");
        SendOk(ac, "DCT DYAMD");

        SendOk(ac, "DVIA");

        AssertDyamdSpeedAndPublishedAltitude(ac);
    }

    [Fact]
    public void Junction_DescendViaAfterALevelSpawnAtIt_KeepsTheSpeedAndAddsTheAltitude()
    {
        AircraftState ac = SpawnLevelAtDyamd();
        Assert.Equal(290, RouteFix(ac, "DYAMD").SpeedRestriction?.SpeedKts);

        SendOk(ac, "DVIA");

        AssertDyamdSpeedAndPublishedAltitude(ac);
    }

    [Fact]
    public void Junction_LevelSpawnAtIt_StartsAtItsPublishedSpeed() => Assert.Equal(290, SpawnLevelAtDyamd().IndicatedAirspeed);

    // --- A speed the SID published ---

    [Theory]
    [InlineData("ADCT")]
    [InlineData("ADCTF")]
    public void SidSpeed_AppendedDirectActivatesTheStar_IsNotHeldAsTheStars(string verb)
    {
        AircraftState ac = ToSfo();
        ac.Procedure.ActiveSidId = "LINDZ1";
        ac.Procedure.LastCrossedPublishedSpeedKts = 230;
        AddRoute(ac, "LINDZ");

        SendOk(ac, $"{verb} KATTS");

        Assert.Equal("DYAMD5", ac.Procedure.ActiveStarId);
        Assert.Null(ac.Procedure.LastCrossedPublishedSpeedKts);

        SendOk(ac, "RNS");

        Assert.Null(ac.Targets.SpeedCeiling);
    }

    /// <summary>KRUGR, at or below 250 on JOHKR5, is crossed after the appended direct has made DYAMD5 active beside the SID.</summary>
    [Fact]
    public void SidSpeed_CrossedAfterTheAppendedDirect_IsNotHeldAsTheStars()
    {
        AircraftState ac = OnJohkr5ShortOfKrugr();
        SendOk(ac, "ADCT INYOE");
        Assert.Equal(("JOHKR5", "DYAMD5"), (ac.Procedure.ActiveSidId, ac.Procedure.ActiveStarId));

        for (int t = 0; ac.Targets.NavigationRoute[0].Name == "KRUGR"; t++)
        {
            Assert.True(t < 120, "The aircraft did not pass KRUGR within 120 s");
            FlightPhysics.Update(ac, 1.0);
        }

        Assert.Equal("DYAMD5", ac.Procedure.ActiveStarId);
        Assert.Null(ac.Procedure.LastCrossedPublishedSpeedKts);

        SendOk(ac, "RNS");

        Assert.Null(ac.Targets.SpeedCeiling);
    }

    // --- The altitude a descend-via spawn starts at ---

    /// <summary>LUISE publishes no crossing and BUCKO, the next fix, publishes FL310, so the spawn starts no lower.</summary>
    [Fact]
    public void Spawn_DescendViaBelowAHighCrossing_StartsAtOrAboveIt()
    {
        AircraftState ac = SpawnOnFrdmm7("LUISE", descendVia: true, altitudeFt: null);

        Assert.Equal(31_000, RouteFix(ac, "BUCKO").AltitudeRestriction?.Altitude1Ft);
        Assert.True(ac.Altitude >= 31_000, $"spawned at {ac.Altitude}");
    }

    // --- A direct with a crossing ---

    [Fact]
    public void Crossing_NoStarActive_KeepsTheFiledRouteWithTheCrossingOnItsFixOnly()
    {
        AircraftState ac = ToVny();

        CommandResult result = SendOk(ac, "DCTF MAIDD/190");

        Assert.Equal(MaiddChain, RouteNames(ac));
        Assert.Equal("Proceed direct to MAIDD (then filed route)", result.Message);
        AssertAtcCrossing(ac, "MAIDD", 19_000);
        Assert.All(ac.Targets.NavigationRoute.Skip(1), fix => Assert.Null(fix.AltitudeRestriction));
        Assert.Equal("IVINS2", ac.Procedure.ActiveStarId);
        Assert.False(ac.Procedure.StarViaMode);
    }

    [Fact]
    public void Crossing_ThenDescendViaInTheSameTransmission_KeepsTheCrossingAndConstrainsTheRest()
    {
        AircraftState ac = ToVny();

        SendOk(ac, "DCTF MAIDD/190, DVIA");

        Assert.Equal(MaiddChain, RouteNames(ac));
        Assert.True(ac.Procedure.StarViaMode);
        AssertAtcCrossing(ac, "MAIDD", 19_000);
        Assert.NotNull(RouteFix(ac, "PEPRZ").AltitudeRestriction);
        Assert.NotNull(RouteFix(ac, "ROKKR").AltitudeRestriction);
    }

    [Fact]
    public void Crossing_ThenDescendViaInALaterTransmission_SupersedesTheCrossingAndConstrainsTheRest()
    {
        AircraftState ac = ToVny();
        SendOk(ac, "DCTF MAIDD/190");

        SendOk(ac, "DVIA");

        Assert.Equal(MaiddChain, RouteNames(ac));
        Assert.True(ac.Procedure.StarViaMode);
        CifpAltitudeRestriction maidd = Assert.IsType<CifpAltitudeRestriction>(RouteFix(ac, "MAIDD").AltitudeRestriction);
        Assert.NotEqual(CifpAltitudeRestrictionSource.Atc, maidd.Source);
        Assert.Equal(CifpAltitudeRestrictionType.Between, maidd.Type);
        Assert.NotNull(RouteFix(ac, "PEPRZ").AltitudeRestriction);
    }

    [Fact]
    public void Crossing_OnAFixOffTheRoute_LeavesOnlyTheTypedFixes()
    {
        AircraftState ac = ToVny();

        CommandResult result = SendOk(ac, "DCTF SUNOL/190");

        Assert.Equal(["SUNOL"], RouteNames(ac));
        Assert.Equal("Proceed direct to SUNOL", result.Message);
        Assert.Null(ac.Procedure.ActiveStarId);
    }

    [Fact]
    public void Crossing_OnTheFirstOfTwoTypedFixes_KeepsTheRouteBeyondTheSecond()
    {
        AircraftState ac = ToVny();

        SendOk(ac, "DCTF HIHWY/220 MAIDD");

        Assert.Equal(HihwyChain, RouteNames(ac));
        AssertAtcCrossing(ac, "HIHWY", 22_000);
        Assert.All(ac.Targets.NavigationRoute.Skip(1), fix => Assert.Null(fix.AltitudeRestriction));
    }

    /// <summary>The altitude cleared before comes back past the last altitude-constrained typed fix, not at the route's end.</summary>
    [Fact]
    public void Crossing_AltitudeRevert_SitsOnTheLastAltitudeConstrainedTypedFix()
    {
        AircraftState ac = ToVny();
        SendOk(ac, "DM 110");

        SendOk(ac, "DCTF HIHWY/220 MAIDD/190 PEPRZ");

        NavigationTarget holder = Assert.Single(ac.Targets.NavigationRoute, fix => fix.RevertAltitude is not null);
        Assert.Equal("MAIDD", holder.Name);
        Assert.Equal(11_000, holder.RevertAssignedAltitude);
    }

    /// <summary>
    /// The one speed revert (a plain speed, SMAX's re-arm, or a resume taken from a dropped crossing) sits on the command's
    /// last speed fix, ahead of the published speeds the rest of the route carries.
    /// </summary>
    [Theory]
    [InlineData("SPD 300")]
    [InlineData("SMAX")]
    [InlineData("CFIX KATTS 280 260, RNS")]
    public void Crossing_SpeedRevert_SitsOnTheLastSpeedConstrainedTypedFix(string before)
    {
        AircraftState ac = ToSfo();
        SendOk(ac, before);
        LatLon inyoe = Fix("INYOE");
        var direct = new ConstrainedForceDirectToCommand(
            [new ResolvedFix("INYOE", inyoe.Lat, inyoe.Lon)],
            [],
            new Dictionary<int, int> { [0] = 250 },
            null
        );

        DispatchOk(ac, new CompoundCommand([new ParsedBlock(null, [direct])]));

        Assert.Equal(["INYOE", "DYAMD", "LAANE"], RouteNames(ac).Take(3));
        Assert.Equal(250, RouteFix(ac, "INYOE").SpeedRestriction?.SpeedKts);
        Assert.Equal(LaanePublishedKts, RouteFix(ac, "LAANE").SpeedRestriction?.SpeedKts);
        NavigationTarget holder = Assert.Single(ac.Targets.NavigationRoute, HoldsSpeedRevert);
        Assert.Equal("INYOE", holder.Name);
    }

    private static bool HoldsSpeedRevert(NavigationTarget fix) =>
        (fix.RevertSpeed is not null)
        || (fix.RevertAssignedSpeed is not null)
        || (fix.RevertMach is not null)
        || fix.RevertSpeedMax
        || (fix.RevertResume is not null);

    private static void AssertAtcCrossing(AircraftState ac, string fixName, int altitudeFt) =>
        Assert.Equal(
            new CifpAltitudeRestriction(CifpAltitudeRestrictionType.At, altitudeFt) { Source = CifpAltitudeRestrictionSource.Atc },
            RouteFix(ac, fixName).AltitudeRestriction
        );

    /// <summary>DYAMD5 is active laterally: LAANE carries its published speed, no fix an altitude, and no via is on.</summary>
    private static void AssertStarActiveWithSpeedsOnly(AircraftState ac)
    {
        Assert.Equal("DYAMD5", ac.Procedure.ActiveStarId);
        Assert.False(ac.Procedure.StarViaMode);
        Assert.Equal(LaanePublishedKts, RouteFix(ac, "LAANE").SpeedRestriction?.SpeedKts);
        Assert.All(ac.Targets.NavigationRoute, fix => Assert.Null(fix.AltitudeRestriction));
    }

    private static void AssertIvins2ActiveWithTransitionSpeeds(AircraftState ac)
    {
        Assert.Equal("IVINS2", ac.Procedure.ActiveStarId);
        Assert.False(ac.Procedure.StarViaMode);
        Assert.Equal(280, RouteFix(ac, "HIHWY").SpeedRestriction?.SpeedKts);
        Assert.Equal(270, RouteFix(ac, "PEPRZ").SpeedRestriction?.SpeedKts);
        Assert.Equal(250, RouteFix(ac, "ROKKR").SpeedRestriction?.SpeedKts);
        Assert.All(ac.Targets.NavigationRoute, fix => Assert.Null(fix.AltitudeRestriction));
    }

    /// <summary>DYAMD has the 290 its enroute transitions publish and the "at or above FL270" the common route does.</summary>
    private static void AssertDyamdSpeedAndPublishedAltitude(AircraftState ac)
    {
        NavigationTarget dyamd = RouteFix(ac, "DYAMD");
        Assert.Equal(290, dyamd.SpeedRestriction?.SpeedKts);
        Assert.Equal(CifpAltitudeRestrictionType.AtOrAbove, dyamd.AltitudeRestriction?.Type);
        Assert.Equal(27_000, dyamd.AltitudeRestriction?.Altitude1Ft);
    }

    private static void AssertRunway01Speeds(AircraftState ac)
    {
        List<NavigationTarget> published = Runway01Published();
        Assert.Contains(published, fix => fix.SpeedRestriction is not null);
        Assert.All(published, fix => Assert.Equal(fix.SpeedRestriction, RouteFix(ac, fix.Name).SpeedRestriction));
    }

    private static CifpStarProcedure Frdmm7() => Assert.IsType<CifpStarProcedure>(NavigationDatabase.Instance.GetStar("KDCA", "FRDMM7"));

    /// <summary>LETZZ, RLLLL, VCTRY and HEROO with the restrictions FRDMM7's runway 01 transition publishes.</summary>
    private static List<NavigationTarget> Runway01Published()
    {
        CifpTransition transition = Assert.IsType<CifpTransition>(NavigationCommandHandler.LookupRunwayTransition(Frdmm7().RunwayTransitions, "01"));
        return DepartureClearanceHandler.ResolveLegsToTargets(transition.Legs).FindAll(fix => Runway01Fixes.Contains(fix.Name));
    }

    /// <summary>On FRDMM7 beyond LUISE, under a descend via, with the runway its transition set.</summary>
    private static AircraftState OnFrdmm7Runway01()
    {
        AircraftState ac = Airborne("KATL", "KDCA", "LUISE FRDMM7");
        AddRoute(ac, ["BUCKO", "HONNR", "COURG", .. Runway01Fixes]);
        ac.Procedure.ActiveStarId = "FRDMM7";
        ac.Procedure.StarViaMode = true;
        ac.Procedure.SetDestinationRunway("01", fromStar: true);
        return ac;
    }

    private static AircraftState SpawnLevelOnFrdmm7(string entryFix) => SpawnOnFrdmm7(entryFix, descendVia: false, altitudeFt: 31_000);

    private static AircraftState SpawnOnFrdmm7(string entryFix, bool descendVia, int? altitudeFt) =>
        Spawn(
            new SpawnRequest
            {
                Rules = FlightRulesKind.Ifr,
                Weight = WeightClass.Large,
                Engine = EngineKind.Jet,
                PositionType = SpawnPositionType.OnStar,
                StarEntryFix = entryFix,
                StarId = "FRDMM7",
                StarRunway = "01",
                DescendVia = descendVia,
                StarAltitude = altitudeFt,
                DestinationAirportId = "KDCA",
            }
        );

    private static AircraftState SpawnLevelAtDyamd() =>
        Spawn(
            new SpawnRequest
            {
                Rules = FlightRulesKind.Ifr,
                Weight = WeightClass.Heavy,
                Engine = EngineKind.Jet,
                PositionType = SpawnPositionType.OnStar,
                StarEntryFix = "DYAMD",
                StarId = "DYAMD5",
                DescendVia = false,
                StarAltitude = 31_000,
                DestinationAirportId = "KSFO",
                ExplicitType = "MD11",
            }
        );

    private static AircraftState Spawn(SpawnRequest request)
    {
        (AircraftState? aircraft, string? error) = AircraftGenerator.Generate(
            request,
            request.DestinationAirportId,
            [],
            groundLayout: null,
            new Random(1),
            new BeaconCodePool()
        );
        Assert.Null(error);
        return Assert.IsType<AircraftState>(aircraft);
    }

    private static AircraftState ToVny() => Airborne("KFAT", "KVNY", VnyRoute);

    private static AircraftState ToSfo() => Airborne("KASE", "KSFO", SfoRoute);

    private static AircraftState OnDyamd5UnderDescendVia()
    {
        AircraftState ac = ToSfo();
        AddRoute(ac, "INYOE", "DYAMD", "LAANE", "ALWYS");
        ac.Procedure.ActiveStarId = "DYAMD5";
        ac.Procedure.StarViaMode = true;
        ac.Procedure.SetDestinationRunway("28L", fromStar: true);
        return ac;
    }

    /// <summary>Climbing on JOHKR5 from runway 19L, 2 nm short of KRUGR with its published restrictions on the route.</summary>
    private static AircraftState OnJohkr5ShortOfKrugr()
    {
        CifpSidProcedure sid = Assert.IsType<CifpSidProcedure>(NavigationDatabase.Instance.GetSid("KLAS", "JOHKR5"));
        CifpTransition transition = Assert.IsType<CifpTransition>(NavigationCommandHandler.LookupRunwayTransition(sid.RunwayTransitions, "19L"));
        AircraftState ac = Airborne("KLAS", "KSFO", "JOHKR5 KENNO INYOE DYAMD5");
        ac.Targets.NavigationRoute.AddRange(DepartureClearanceHandler.ResolveLegsToTargets(transition.Legs).SkipWhile(fix => fix.Name != "KRUGR"));
        Assert.Equal(["KRUGR", "JOHKR"], RouteNames(ac));
        Assert.Equal(250, RouteFix(ac, "KRUGR").SpeedRestriction?.SpeedKts);

        var track = new TrueHeading(GeoMath.BearingTo(Fix("MGNTO"), Fix("KRUGR")));
        ac.Position = GeoMath.ProjectPoint(Fix("KRUGR"), track.ToReciprocal(), 2);
        ac.TrueHeading = track;
        ac.TrueTrack = track;
        ac.Altitude = 10_500;
        ac.IndicatedAirspeed = 250;
        ac.Procedure.ActiveSidId = "JOHKR5";
        ac.Procedure.DepartureRunway = "19L";
        return ac;
    }

    private static AircraftState Airborne(string departure, string destination, string route)
    {
        var ac = new AircraftState
        {
            Callsign = "UAL123",
            AircraftType = "B738",
            Position = new LatLon(37.9, -118.0),
            TrueHeading = new TrueHeading(250),
            TrueTrack = new TrueHeading(250),
            Altitude = 30_000,
            IndicatedAirspeed = 280,
            FlightPlan = new AircraftFlightPlan
            {
                HasFlightPlan = true,
                Departure = departure,
                Destination = destination,
                Route = route,
            },
        };
        ac.Targets.TargetAltitude = 30_000;
        ac.Targets.AssignedAltitude = 30_000;
        return ac;
    }

    private static void AddRoute(AircraftState ac, params string[] names)
    {
        foreach (string name in names)
        {
            ac.Targets.NavigationRoute.Add(new NavigationTarget { Name = name, Position = Fix(name) });
        }
    }

    private static LatLon Fix(string name)
    {
        (double lat, double lon) = Assert.NotNull(NavigationDatabase.Instance.ResolveFixOrFrd(name));
        return new LatLon(lat, lon);
    }

    private static List<string> RouteNames(AircraftState ac) => [.. ac.Targets.NavigationRoute.Select(fix => fix.Name)];

    private static NavigationTarget RouteFix(AircraftState ac, string name) => Assert.Single(ac.Targets.NavigationRoute, fix => fix.Name == name);

    /// <summary>Parses with the filed route, as a command addressed to the aircraft is, and dispatches it.</summary>
    private CommandResult SendOk(AircraftState ac, string input)
    {
        ParseResult<CompoundCommand> parsed = CommandParser.ParseCompound(input, ac.FlightPlan.Route);
        Assert.True(parsed.IsSuccess, parsed.Reason);
        return DispatchOk(ac, parsed.Value!);
    }

    private CommandResult DispatchOk(AircraftState ac, CompoundCommand command)
    {
        CommandResult result = CommandDispatcher.DispatchCompound(command, ac, TestDispatch.Context(new Random(1)));
        string route = string.Join(
            " ",
            ac.Targets.NavigationRoute.Select(f => $"{f.Name}[{f.AltitudeRestriction?.Altitude1Ft}/{f.SpeedRestriction?.SpeedKts}]")
        );
        _output.WriteLine($"{result.Message}; star {ac.Procedure.ActiveStarId ?? "none"}; route {route}");
        Assert.True(result.Success, result.Message);
        return result;
    }
}
