using Xunit;
using Yaat.Sim.Authoring.Routes;
using Yaat.Sim.Commands;
using Yaat.Sim.Data;
using Yaat.Sim.Scenarios;

namespace Yaat.Sim.Tests.Authoring.Routes;

/// <summary>
/// <see cref="RoutePointResolver"/> turns each kind of route point into a position and the nav-path text the scenario loader
/// reads, on the committed navdata: a coordinate anchors an FRD on the nearest NAVAID that gives both a radial and a DME,
/// and otherwise becomes a lat/lon token. Points that need a particular geometry are searched for in that navdata, so each
/// case states the geometry it needs and fails when the data no longer has it.
/// </summary>
public class RoutePointResolverTests
{
    public RoutePointResolverTests() => TestVnasData.EnsureInitialized();

    private static NavigationDatabase NavDb => NavigationDatabase.Instance;

    private static LatLon FixPosition(string name)
    {
        (double Lat, double Lon) pos = NavDb.GetFixPosition(name) ?? throw new InvalidOperationException(name + " is not in navdata");
        return new LatLon(pos.Lat, pos.Lon);
    }

    private static bool IsPlainFix(string name) => !FrdResolver.IsFrdIdentifier(name);

    // ALD is a plain VOR (a VOR with no DME), and 2 NM south of it no DME-radial navaid's own service volume reaches, so the
    // point has to be written as a lat/lon token.
    private static LatLon AldSouthernClick()
    {
        LatLon ald = FixPosition("ALD");
        var click = new LatLon(ald.Lat - (2.0 / 60.0), ald.Lon);
        Assert.Equal(NavaidCapability.Radial, NavDb.GetNavaidCapability("ALD"));
        Assert.Null(AnchoringNavaid(click));
        return click;
    }

    private static NearbyFix? NearestDmeRadial(LatLon point) =>
        NavDb
            .FixesWithin(point, RoutePointResolver.MaxNavaidAnchorRangeNm)
            .FirstOrDefault(f => IsPlainFix(f.Name) && NavDb.IsDmeRadialNavaid(f.Name));

    // Which navaid the resolver anchors on, each candidate held to the range its own service volume gives.
    private static NearbyFix? AnchoringNavaid(LatLon point) =>
        NavDb
            .FixesWithin(point, RoutePointResolver.MaxNavaidAnchorRangeNm)
            .FirstOrDefault(f =>
                IsPlainFix(f.Name)
                && NavDb.IsDmeRadialNavaid(f.Name)
                && (f.DistanceNm <= RoutePointResolver.AnchorRangeNm(NavDb.GetNavaidServiceVolume(f.Name)))
            );

    private static bool HasNoDmeNavaidWithinAnchorRange(LatLon point) => AnchoringNavaid(point) is null;

    // A coordinate is written as a lat/lon token only where no DME navaid anchors it and no fix snaps to it.
    private static bool HasNoDmeNavaidAndNoFixInSnapRange(LatLon point) =>
        HasNoDmeNavaidWithinAnchorRange(point) && (!NavDb.FixesWithin(point, RoutePointResolver.FixSnapNm).Any());

    private static void AssertNoDmeNavaidWithinAnchorRange(LatLon point) => Assert.Null(AnchoringNavaid(point));

    private static void AssertTokenReadsBack(LatLon click, RoutePointResult result)
    {
        (double Lat, double Lon) parsed = Assert.IsType<(double, double)>(ScenarioLoader.ParseNavPathCoordinate(result.Text!));
        Assert.Equal(new LatLon(parsed.Lat, parsed.Lon), result.Position);
        Assert.True(Math.Abs(parsed.Lat - click.Lat) * 60.0 <= 0.5, "latitude moved more than half a minute");
        Assert.True(Math.Abs(parsed.Lon - click.Lon) * 60.0 <= 0.5, "longitude moved more than half a minute");
    }

    [Fact]
    public void RealFix_ResolvesToItsNavdataPosition()
    {
        RoutePointResult result = RoutePointResolver.Resolve(RoutePoint.AtFix("SUNOL"), FixResolutionContext.None, NavDb);

        Assert.Null(result.Failure);
        Assert.Equal(FixPosition("SUNOL"), result.Position);
        Assert.Equal("SUNOL", result.Text);
    }

    [Fact]
    public void UnknownFix_ReturnsAFailure()
    {
        RoutePointResult result = RoutePointResolver.Resolve(RoutePoint.AtFix("QQQQZ"), FixResolutionContext.None, NavDb);

        Assert.NotNull(result.Failure);
        Assert.Contains("QQQQZ", result.Failure);
        Assert.Null(result.Position);
    }

    [Fact]
    public void NavdataNotLoaded_ReturnsNavdataNotLoaded()
    {
        RoutePointResult result = RoutePointResolver.Resolve(RoutePoint.AtFix("SUNOL"), FixResolutionContext.None, null);

        Assert.Equal(RoutePointResolver.NavdataNotLoaded, result.Failure);
        Assert.Equal(RoutePointResolver.NavdataNotLoaded, RoutePointResolver.Anchor(FixPosition("SUNOL"), null).Failure);
        Assert.Equal(
            RoutePointResolver.NavdataNotLoaded,
            RoutePointResolver.PickFix("SUNOL", FixPosition("SUNOL"), FixResolutionContext.None, null).Failure
        );
        Assert.Equal(
            RoutePointResolver.NavdataNotLoaded,
            RoutePointResolver.NavPathText([RoutePoint.AtFix("SUNOL")], FixResolutionContext.None, null).Failure
        );
    }

    [Fact]
    public void FrdPoint_ResolvesAsFrdResolverAndItsTextReparses()
    {
        RoutePointResult result = RoutePointResolver.Resolve(RoutePoint.AtFrd("SFO", 90, 10), FixResolutionContext.None, NavDb);

        LatLon expected = FrdResolver.Resolve("SFO090010", NavDb) ?? throw new InvalidOperationException("SFO090010 unresolved");
        Assert.Equal("SFO090010", result.Text);
        Assert.Equal(expected, result.Position);
        LatLon reparsed = FrdResolver.Resolve(result.Text!, NavDb) ?? throw new InvalidOperationException("text unresolved");
        Assert.True(GeoMath.DistanceNm(reparsed, result.Position!.Value) < 0.01);
    }

    [Fact]
    public void LatLonNearAVorAndAnIntersection_AnchorsOnTheVor()
    {
        LatLon? click = null;
        int found = 0;
        for (int radial = 5; (radial <= 360) && (click is null); radial += 5)
        {
            LatLon candidate = FrdResolver.Resolve($"SFO{radial:D3}020", NavDb)!.Value;
            bool vorNearest = NavDb.NavaidsNear(candidate, "")[0].Name == "SFO";
            bool intersectionClose = NavDb.FixesWithin(candidate, 5.0).Any(f => IsPlainFix(f.Name) && !NavDb.IsRadialNavaid(f.Name));
            if (vorNearest && intersectionClose)
            {
                click = candidate;
                found = radial;
            }
        }

        Assert.NotNull(click);
        RoutePointResult result = RoutePointResolver.Resolve(RoutePoint.AtLatLon(click.Value), FixResolutionContext.None, NavDb);

        Assert.Null(result.Failure);
        Assert.Equal($"SFO{found:D3}020", result.Text);
    }

    [Fact]
    public void LatLonWithNoDmeNavaidInRange_WritesALatLonToken()
    {
        LatLon? click = null;
        for (double lat = 36.0; (lat <= 44.0) && (click is null); lat += 0.25)
        {
            for (double lon = -124.0; (lon <= -112.0) && (click is null); lon += 0.25)
            {
                var candidate = new LatLon(lat, lon);
                if (HasNoDmeNavaidAndNoFixInSnapRange(candidate))
                {
                    click = candidate;
                }
            }
        }

        Assert.NotNull(click);
        RoutePointResult result = RoutePointResolver.Anchor(click.Value, NavDb);

        Assert.Null(result.Failure);
        Assert.Matches(@"^\d{4}[NS]/\d{5}[EW]$", result.Text);
        AssertTokenReadsBack(click.Value, result);
    }

    [Fact]
    public void LatLonFarFromEveryNavaid_WritesALatLonToken_NeverAsksForAFix()
    {
        LatLon[] candidates = [new(30.0, -140.0), new(10.0, -150.0), new(-40.0, -120.0), new(-60.0, 0.0)];
        LatLon click = candidates.First(HasNoDmeNavaidWithinAnchorRange);

        RoutePointResult result = RoutePointResolver.Anchor(click, NavDb);

        Assert.Null(result.Failure);
        Assert.Matches(@"^\d{4}[NS]/\d{5}[EW]$", result.Text);
        AssertTokenReadsBack(click, result);
    }

    [Fact]
    public void LatLonTenNmFromOak_AnchorsOnTheDmeNavaid()
    {
        LatLon click = FrdResolver.Resolve("OAK090010", NavDb) ?? throw new InvalidOperationException("OAK090010 unresolved");
        Assert.True(NavDb.IsDmeRadialNavaid("OAK"));

        RoutePointResult result = RoutePointResolver.Anchor(click, NavDb);

        Assert.Null(result.Failure);
        Assert.Equal("OAK090010", result.Text);
    }

    // A click within a tenth of a mile of a fix is written as that fix, and only this snap names it: SUNOL is a waypoint,
    // not a navaid, so a click 0.3 NM from it anchors on the nearest navaid instead (SJC, SJC010015).
    [Fact]
    public void LatLonOnAFix_WritesTheFix()
    {
        RoutePointResult result = RoutePointResolver.Anchor(FixPosition("SUNOL"), NavDb);

        Assert.Null(result.Failure);
        Assert.Equal("SUNOL", result.Text);
        Assert.Equal(FixPosition("SUNOL"), result.Position);
    }

    [Fact]
    public void LatLonAFewHundredthsOfANmFromAFix_WritesTheFix()
    {
        LatLon click = GeoMath.ProjectPoint(FixPosition("SUNOL"), new TrueHeading(90), 0.05);

        RoutePointResult result = RoutePointResolver.Anchor(click, NavDb);

        Assert.Null(result.Failure);
        Assert.Equal("SUNOL", result.Text);
    }

    // Past the snap the anchor is the one a coordinate always got: the nearest NAVAID that gives both a radial and a DME.
    [Fact]
    public void LatLonThreeTenthsOfANmFromAFix_AnchorsAsACoordinate()
    {
        LatLon click = GeoMath.ProjectPoint(FixPosition("SUNOL"), new TrueHeading(90), 0.3);

        RoutePointResult result = RoutePointResolver.Anchor(click, NavDb);

        Assert.Null(result.Failure);
        Assert.Equal("SJC010015", result.Text);
    }

    [Fact]
    public void LatLonThirtyFiveNmNorthOfALowNavaid_AnchorsOnIt()
    {
        // ALW is a low-altitude VOR/DME: 35 NM north of it is beyond the old flat 30 NM range and inside the 40 NM of a
        // low or high service volume. No other navaid's own service volume reaches the point.
        Assert.Equal(NavaidServiceVolume.Low, NavDb.GetNavaidServiceVolume("ALW"));
        LatLon alw = FixPosition("ALW");
        var click = new LatLon(alw.Lat + (35.0 / 60.0), alw.Lon);
        Assert.True(GeoMath.DistanceNm(click, alw) > 30.0);
        Assert.True(GeoMath.DistanceNm(click, alw) <= RoutePointResolver.LowHighAnchorRangeNm);
        Assert.Equal("ALW", AnchoringNavaid(click)?.Name);

        RoutePointResult result = RoutePointResolver.Anchor(click, NavDb);

        Assert.Null(result.Failure);
        Assert.Matches("^ALW[0-9]{6}$", result.Text);
    }

    [Theory]
    [InlineData(NavaidServiceVolume.Terminal, 25.0)]
    [InlineData(NavaidServiceVolume.Low, 40.0)]
    [InlineData(NavaidServiceVolume.High, 40.0)]
    [InlineData(NavaidServiceVolume.Undefined, 25.0)]
    [InlineData(null, 25.0)]
    public void AnchorRangeNm_FollowsTheServiceVolume(NavaidServiceVolume? volume, double expected) =>
        Assert.Equal(expected, RoutePointResolver.AnchorRangeNm(volume));

    [Fact]
    public void LatLonTwentyFourNmFromATerminalNavaid_AnchorsOnIt()
    {
        // AHC is a terminal-class VOR/DME: 24 NM is inside the 25 NM a terminal class serves.
        Assert.Equal(NavaidServiceVolume.Terminal, NavDb.GetNavaidServiceVolume("AHC"));
        LatLon? click = null;
        for (int radial = 5; (radial <= 360) && (click is null); radial += 5)
        {
            LatLon candidate =
                FrdResolver.Resolve($"AHC{radial:D3}024", NavDb) ?? throw new InvalidOperationException($"AHC{radial:D3}024 unresolved");
            if ((NearestDmeRadial(candidate) is { Name: "AHC" } nearest) && (nearest.DistanceNm <= RoutePointResolver.TerminalAnchorRangeNm))
            {
                click = candidate;
            }
        }

        Assert.NotNull(click);
        RoutePointResult result = RoutePointResolver.Anchor(click.Value, NavDb);

        Assert.Null(result.Failure);
        Assert.Matches("^AHC[0-9]{6}$", result.Text);
    }

    [Fact]
    public void LatLonTwentySevenNmFromATerminalNavaid_WithNothingInRange_WritesALatLonToken()
    {
        // AHC is a terminal-class VOR/DME: 27 NM was inside the old flat 30 NM range and is beyond the 25 NM a terminal
        // class serves. The search takes a point no navaid's own service volume reaches.
        Assert.Equal(NavaidServiceVolume.Terminal, NavDb.GetNavaidServiceVolume("AHC"));
        LatLon? click = null;
        for (int radial = 5; (radial <= 360) && (click is null); radial += 5)
        {
            LatLon candidate =
                FrdResolver.Resolve($"AHC{radial:D3}027", NavDb) ?? throw new InvalidOperationException($"AHC{radial:D3}027 unresolved");
            if ((NearestDmeRadial(candidate) is { Name: "AHC" }) && HasNoDmeNavaidWithinAnchorRange(candidate))
            {
                click = candidate;
            }
        }

        Assert.NotNull(click);
        Assert.True(Math.Abs(GeoMath.DistanceNm(click.Value, FixPosition("AHC")) - 27.0) < 0.1);

        RoutePointResult result = RoutePointResolver.Anchor(click.Value, NavDb);

        Assert.Null(result.Failure);
        Assert.Matches(@"^\d{4}[NS]/\d{5}[EW]$", result.Text);
        AssertTokenReadsBack(click.Value, result);
    }

    [Fact]
    public void NearestNavaidBeyondItsTerminalRange_AnchorsOnAFartherLowOrHighNavaid()
    {
        // About 26 NM from AHC: AHC (terminal) is the nearest DME-radial navaid and is beyond the 25 NM its class
        // serves, while FMG is the first navaid inside the 40 NM a low or high class serves.
        var click = new LatLon(40.051, -119.66);
        NearbyFix? nearest = NearestDmeRadial(click);
        NearbyFix? anchoring = AnchoringNavaid(click);
        Assert.NotNull(nearest);
        Assert.Equal("AHC", nearest.Name);
        Assert.Equal(NavaidServiceVolume.Terminal, NavDb.GetNavaidServiceVolume(nearest.Name));
        Assert.True(nearest.DistanceNm > RoutePointResolver.TerminalAnchorRangeNm);
        Assert.NotNull(anchoring);
        Assert.Equal("FMG", anchoring.Name);
        Assert.True(NavDb.GetNavaidServiceVolume(anchoring.Name) is NavaidServiceVolume.Low or NavaidServiceVolume.High);
        Assert.True(anchoring.DistanceNm <= RoutePointResolver.LowHighAnchorRangeNm);
        Assert.True(anchoring.DistanceNm > nearest.DistanceNm);

        RoutePointResult result = RoutePointResolver.Anchor(click, NavDb);

        Assert.Null(result.Failure);
        Assert.Matches("^FMG[0-9]{6}$", result.Text);
    }

    [Fact]
    public void LatLonNearAPlainVor_WritesTheTokenForThatPoint()
    {
        LatLon click = AldSouthernClick();

        RoutePointResult result = RoutePointResolver.Anchor(click, NavDb);

        Assert.Null(result.Failure);
        Assert.Equal("3259N/08118W", result.Text);
        Assert.Equal(new LatLon(32 + (59 / 60.0), -(81 + (18 / 60.0))), result.Position);
    }

    [Fact]
    public void LatLonNearAPlainVor_AnchorsOnTheDmeNavaidFurtherAway()
    {
        // 24 NM off EDW VORTAC towards VCV, a plain VOR about 4 NM from the point: the plain VOR cannot anchor, EDW can.
        // FRD placement is flat while FixesWithin measures great-circle, so 25 NM flat reads about 25.04 NM great-circle and
        // would fall outside a terminal class's 25 NM; 24 NM flat stays inside.
        LatLon click = FrdResolver.Resolve("EDW126024", NavDb) ?? throw new InvalidOperationException("EDW126024 unresolved");
        LatLon vcv = FixPosition("VCV");
        Assert.True(GeoMath.DistanceNm(click, vcv) < GeoMath.DistanceNm(click, FixPosition("EDW")));
        Assert.True(GeoMath.DistanceNm(click, FixPosition("EDW")) <= RoutePointResolver.TerminalAnchorRangeNm);

        RoutePointResult result = RoutePointResolver.Anchor(click, NavDb);

        Assert.Null(result.Failure);
        Assert.Matches("^EDW[0-9]{6}$", result.Text);
    }

    [Fact]
    public void LatLonNearVcv_AnchorsOnPmdHighWithin40Nm()
    {
        // VCV is a plain VOR without a DME, so 2 NM south of it anchors on PMD, a high-class VORTAC about 34 NM away inside
        // the 40 NM a high service volume serves.
        LatLon vcv = FixPosition("VCV");
        var click = new LatLon(vcv.Lat - (2.0 / 60.0), vcv.Lon);
        Assert.False(NavDb.IsDmeRadialNavaid("VCV"));
        Assert.Equal(NavaidServiceVolume.High, NavDb.GetNavaidServiceVolume("PMD"));

        RoutePointResult result = RoutePointResolver.Anchor(click, NavDb);

        Assert.Null(result.Failure);
        Assert.Matches("^PMD[0-9]{6}$", result.Text);
    }

    [Fact]
    public void WrittenToken_ReadsBackThroughTheScenarioLoaderWithinHalfAMinute()
    {
        LatLon click = AldSouthernClick();

        RoutePointResult result = RoutePointResolver.Anchor(click, NavDb);

        Assert.Null(result.Failure);
        AssertTokenReadsBack(click, result);
    }

    [Theory]
    [InlineData(29.99999, -140.99999, "3000N/14100W")] // both parts carry past 60 minutes into the next degree
    [InlineData(-40.5, 151.25, "4030S/15115E")] // the southern and eastern hemispheres
    [InlineData(-0.001, -0.001, "0000S/00000W")] // a negative coordinate that rounds to zero keeps its hemisphere letter
    public void LatLonToken_RoundsToTheNearestMinute(double lat, double lon, string expected)
    {
        var click = new LatLon(lat, lon);
        AssertNoDmeNavaidWithinAnchorRange(click);

        RoutePointResult result = RoutePointResolver.Anchor(click, NavDb);

        Assert.Null(result.Failure);
        Assert.Equal(expected, result.Text);
    }

    [Fact]
    public void LatLonToken_OnExactlyHalfAMinute_RoundsAwayFromZero()
    {
        // 0.5 / 60 degrees is 0.5 minute exactly in binary, the tie a to-even round would take to 0.
        var click = new LatLon(0.5 / 60.0, 0.0);
        AssertNoDmeNavaidWithinAnchorRange(click);

        RoutePointResult result = RoutePointResolver.Anchor(click, NavDb);

        Assert.Null(result.Failure);
        Assert.Equal("0001N/00000E", result.Text);
    }

    [Fact]
    public void SavedToken_StaysAToken_WhenItsRoundedPositionFallsInsideTheAnchorRange()
    {
        // 40.25 NM north of ALW on its meridian: the click is outside the low navaid's 40 NM range, but rounding to the
        // minute moves the token to about 39.8 NM, where re-anchoring would give an FRD instead.
        LatLon alw = FixPosition("ALW");
        var click = new LatLon(alw.Lat + (40.25 / 60.0), alw.Lon);
        AssertNoDmeNavaidWithinAnchorRange(click);

        RoutePointResult written = RoutePointResolver.Anchor(click, NavDb);
        Assert.Null(written.Failure);
        Assert.Matches(@"^\d{4}[NS]/\d{5}[EW]$", written.Text);
        Assert.True(RoutePointResolver.TryParseLatLonToken(written.Text!, out LatLon tokenPosition));
        Assert.True(GeoMath.DistanceNm(tokenPosition, alw) <= RoutePointResolver.LowHighAnchorRangeNm);
        Assert.Matches("^ALW[0-9]{6}$", RoutePointResolver.Anchor(tokenPosition, NavDb).Text);

        RoutePointResult resolved = RoutePointResolver.Resolve(RoutePoint.AtLatLon(tokenPosition), FixResolutionContext.None, NavDb);
        RoutePointResult path = RoutePointResolver.NavPathText([RoutePoint.AtLatLon(tokenPosition)], FixResolutionContext.None, NavDb);

        Assert.Equal(written.Text, resolved.Text);
        Assert.Equal(tokenPosition, resolved.Position);
        Assert.Equal(written.Text, path.Text);
    }

    [Fact]
    public void DisplacementOverOneNm_Warns_AndWithinOneNmDoesNot()
    {
        LatLon sunol = FixPosition("SUNOL");
        var farther = new LatLon(sunol.Lat + (1.1 / 60.0), sunol.Lon);
        var closer = new LatLon(sunol.Lat + (0.9 / 60.0), sunol.Lon);

        Assert.NotNull(RoutePointResolver.DisplacementWarning(farther, sunol, "SUNOL"));
        Assert.Null(RoutePointResolver.DisplacementWarning(closer, sunol, "SUNOL"));
    }

    [Fact]
    public void AnchoredPointOnAnFrd_CarriesNoWarning()
    {
        LatLon click = FrdResolver.Resolve("SFO090010", NavDb)!.Value;

        RoutePointResult result = RoutePointResolver.Anchor(click, NavDb);

        Assert.Equal("OAK148010", result.Text);
        Assert.Null(result.Warning);
        Assert.True(GeoMath.DistanceNm(click, result.Position!.Value) <= 1.0);
    }

    // FAA terminal waypoint idents are unique in the committed data, so the NavData instance of a duplicated ident is the one
    // seeded entry (tests/CLAUDE.md: a case real data cannot express goes through a database of its own); the terminal
    // instance is the real KSFO waypoint ADDMM read from the committed CIFP.
    private static (NavigationDatabase Db, LatLon Terminal, LatLon NavData) DuplicatedAddmm()
    {
        Assert.True(NavDb.TryGetTerminalWaypoint("KSFO", "ADDMM", out (double Lat, double Lon) terminal));
        var navData = new LatLon(terminal.Lat + 0.5, terminal.Lon);
        var db = NavigationDatabase.ForTesting(
            fixes: new Dictionary<string, (double Lat, double Lon)> { ["ADDMM"] = (navData.Lat, navData.Lon) },
            cifpFilePath: TestVnasData.GetCifpPath()
        );
        return (db, new LatLon(terminal.Lat, terminal.Lon), navData);
    }

    [Fact]
    public void DuplicatedIdent_PicksTheNearestInstanceAndWarnsWhenTheSimResolvesTheOther()
    {
        (NavigationDatabase db, LatLon terminal, _) = DuplicatedAddmm();
        var ctx = new FixResolutionContext("KSFO", null);

        RoutePointResult result = RoutePointResolver.PickFix("ADDMM", terminal, ctx, db);

        Assert.Null(result.Failure);
        Assert.Equal("ADDMM", result.Text);
        Assert.True(GeoMath.DistanceNm(terminal, result.Position!.Value) < 0.01);
        Assert.Contains("30.0 nm", result.Warning);
    }

    [Fact]
    public void DuplicatedIdent_PickedWhereTheSimResolvesIt_CarriesNoWarning()
    {
        (NavigationDatabase db, _, LatLon navData) = DuplicatedAddmm();
        var ctx = new FixResolutionContext("KSFO", null);

        RoutePointResult result = RoutePointResolver.PickFix("ADDMM", navData, ctx, db);

        Assert.Null(result.Failure);
        Assert.True(GeoMath.DistanceNm(navData, result.Position!.Value) < 0.01);
        Assert.Null(result.Warning);
    }

    [Fact]
    public void NavPathText_JoinsFixFixFrdWithSingleSpaces()
    {
        RoutePoint[] points = [RoutePoint.AtFix("SUNOL"), RoutePoint.AtFix("SFO"), RoutePoint.AtFrd("SFO", 90, 10)];

        RoutePointResult result = RoutePointResolver.NavPathText(points, FixResolutionContext.None, NavDb);

        Assert.Null(result.Failure);
        Assert.Equal("SUNOL SFO SFO090010", result.Text);
    }

    [Fact]
    public void TerminalOnlyFix_ResolvesWithTheContextPickFixUsedAndFailsWithout()
    {
        Assert.True(NavDb.TryGetTerminalWaypoint("KSFO", "ADDMM", out (double Lat, double Lon) terminal));
        var db = NavigationDatabase.ForTesting(cifpFilePath: TestVnasData.GetCifpPath());
        var ctx = new FixResolutionContext("KSFO", null);
        RoutePointResult picked = RoutePointResolver.PickFix("ADDMM", new LatLon(terminal.Lat, terminal.Lon), ctx, db);
        Assert.Null(picked.Failure);

        RoutePointResult withContext = RoutePointResolver.Resolve(RoutePoint.AtFix(picked.Text!), ctx, db);
        RoutePointResult without = RoutePointResolver.Resolve(RoutePoint.AtFix(picked.Text!), FixResolutionContext.None, db);

        Assert.Null(withContext.Failure);
        Assert.Equal(picked.Position, withContext.Position);
        Assert.Equal("Unknown fix ADDMM.", without.Failure);
    }

    [Fact]
    public void FrdOnAnFrdShapedAnchor_IsRefused()
    {
        RoutePointResult result = RoutePointResolver.Resolve(RoutePoint.AtFrd("OAK169001", 90, 10), FixResolutionContext.None, NavDb);

        Assert.NotNull(result.Failure);
        Assert.Contains("OAK169001", result.Failure);
        Assert.Null(result.Text);
    }

    [Theory]
    [InlineData(0, 10)]
    [InlineData(361, 10)]
    [InlineData(90, 1000)]
    public void FrdOutOfRange_IsAFailure(int radial, int distanceNm)
    {
        RoutePointResult result = RoutePointResolver.Resolve(RoutePoint.AtFrd("SFO", radial, distanceNm), FixResolutionContext.None, NavDb);

        Assert.Contains("360", result.Failure, StringComparison.Ordinal);
        Assert.Contains("999", result.Failure, StringComparison.Ordinal);
    }

    [Fact]
    public void LatLonPointWithoutCoordinates_IsAFailure()
    {
        var point = new RoutePoint(RoutePointKind.LatLon, null, null, null, null, null);

        RoutePointResult result = RoutePointResolver.Resolve(point, FixResolutionContext.None, NavDb);

        Assert.Equal(RoutePointResolver.PointWithoutPositionText, result.Failure);
    }

    [Fact]
    public void UndefinedKind_IsAFailure()
    {
        var point = new RoutePoint((RoutePointKind)99, "SUNOL", null, null, null, null);

        RoutePointResult result = RoutePointResolver.Resolve(point, FixResolutionContext.None, NavDb);

        Assert.Contains("99", result.Failure, StringComparison.Ordinal);
    }

    [Fact]
    public void NavPathText_NamesTheFirstFailingPointByNumber()
    {
        RoutePoint[] points = [RoutePoint.AtFix("SUNOL"), RoutePoint.AtFix("QQQQZ"), RoutePoint.AtFix("QQQQY")];

        RoutePointResult result = RoutePointResolver.NavPathText(points, FixResolutionContext.None, NavDb);

        Assert.Equal("Point 2: Unknown fix QQQQZ.", result.Failure);
        Assert.Null(result.Text);
    }
}
