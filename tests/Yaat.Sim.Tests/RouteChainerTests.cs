using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.Data;

namespace Yaat.Sim.Tests;

[Collection("NavDbMutator")]
public class RouteChainerTests
{
    public RouteChainerTests()
    {
        TestVnasData.EnsureInitialized();
    }

    [Fact]
    public void EmptyResolvedList_IsNoOp()
    {
        var resolved = new List<ResolvedFix>();
        NavigationDatabase fixes = TestNavDbFactory.WithFixes(("SUNOL", 37.5, -121.8));
        using IDisposable _ = NavigationDatabase.ScopedOverride(fixes);

        RouteChainer.AppendRouteRemainder(resolved, "SUNOL MODESTO");

        Assert.Empty(resolved);
    }

    [Fact]
    public void LastFixMatchesMidRoute_AppendSubsequentFixes()
    {
        var resolved = new List<ResolvedFix> { new("SUNOL", 37.5, -121.8) };
        NavigationDatabase fixes = TestNavDbFactory.WithFixes(("SUNOL", 37.5, -121.8), ("MODESTO", 37.6, -121.0), ("OXNARD", 34.2, -119.2));
        using IDisposable _ = NavigationDatabase.ScopedOverride(fixes);

        RouteChainer.AppendRouteRemainder(resolved, "SUNOL MODESTO OXNARD");

        Assert.Equal(3, resolved.Count);
        Assert.Equal("SUNOL", resolved[0].Name);
        Assert.Equal("MODESTO", resolved[1].Name);
        Assert.Equal("OXNARD", resolved[2].Name);
    }

    [Fact]
    public void LastFixMatchesEndOfRoute_NothingAppended()
    {
        var resolved = new List<ResolvedFix> { new("OXNARD", 34.2, -119.2) };
        NavigationDatabase fixes = TestNavDbFactory.WithFixes(("SUNOL", 37.5, -121.8), ("MODESTO", 37.6, -121.0), ("OXNARD", 34.2, -119.2));
        using IDisposable _ = NavigationDatabase.ScopedOverride(fixes);

        RouteChainer.AppendRouteRemainder(resolved, "SUNOL MODESTO OXNARD");

        Assert.Single(resolved);
        Assert.Equal("OXNARD", resolved[0].Name);
    }

    [Fact]
    public void LastFixNotInRoute_NothingAppended()
    {
        var resolved = new List<ResolvedFix> { new("BRIXX", 37.7, -121.9) };
        NavigationDatabase fixes = TestNavDbFactory.WithFixes(("SUNOL", 37.5, -121.8), ("MODESTO", 37.6, -121.0));
        using IDisposable _ = NavigationDatabase.ScopedOverride(fixes);

        RouteChainer.AppendRouteRemainder(resolved, "SUNOL MODESTO");

        Assert.Single(resolved);
        Assert.Equal("BRIXX", resolved[0].Name);
    }

    [Fact]
    public void RouteTokenWithAltitudeConstraint_StripsConstraintAndMatches()
    {
        var resolved = new List<ResolvedFix> { new("SUNOL", 37.5, -121.8) };
        NavigationDatabase fixes = TestNavDbFactory.WithFixes(("SUNOL", 37.5, -121.8), ("MODESTO", 37.6, -121.0));
        using IDisposable _ = NavigationDatabase.ScopedOverride(fixes);

        RouteChainer.AppendRouteRemainder(resolved, "SUNOL.A50 MODESTO");

        Assert.Equal(2, resolved.Count);
        Assert.Equal("SUNOL", resolved[0].Name);
        Assert.Equal("MODESTO", resolved[1].Name);
    }

    [Fact]
    public void UnknownFixInRemainder_Skipped()
    {
        var resolved = new List<ResolvedFix> { new("SUNOL", 37.5, -121.8) };
        NavigationDatabase fixes = TestNavDbFactory.WithFixes(("SUNOL", 37.5, -121.8), ("OXNARD", 34.2, -119.2));
        using IDisposable _ = NavigationDatabase.ScopedOverride(fixes);

        RouteChainer.AppendRouteRemainder(resolved, "SUNOL UNKNOWN OXNARD");

        Assert.Equal(2, resolved.Count);
        Assert.Equal("SUNOL", resolved[0].Name);
        Assert.Equal("OXNARD", resolved[1].Name);
    }

    [Fact]
    public void EmptyRouteString_NothingAppended()
    {
        var resolved = new List<ResolvedFix> { new("SUNOL", 37.5, -121.8) };
        NavigationDatabase fixes = TestNavDbFactory.WithFixes(("SUNOL", 37.5, -121.8));
        using IDisposable _ = NavigationDatabase.ScopedOverride(fixes);

        RouteChainer.AppendRouteRemainder(resolved, "");

        Assert.Single(resolved);
    }

    [Fact]
    public void CaseInsensitiveMatch_MixedCaseRouteToken_StillMatches()
    {
        var resolved = new List<ResolvedFix> { new("SUNOL", 37.5, -121.8) };
        NavigationDatabase fixes = TestNavDbFactory.WithFixes(("SUNOL", 37.5, -121.8), ("MODESTO", 37.6, -121.0));
        using IDisposable _ = NavigationDatabase.ScopedOverride(fixes);

        RouteChainer.AppendRouteRemainder(resolved, "Sunol MODESTO");

        Assert.Equal(2, resolved.Count);
        Assert.Equal("SUNOL", resolved[0].Name);
        Assert.Equal("MODESTO", resolved[1].Name);
    }

    private const string FatDepartureRoute = "BULL3 NTELL FRAME TTE HIHWY IVINS2";

    [Theory]
    [InlineData("MAIDD", "MAIDD PEPRZ HEVVY ROKKR ZEPPE IVINS")]
    [InlineData("FRAME", "FRAME TTE HIHWY MAIDD PEPRZ HEVVY ROKKR ZEPPE IVINS")]
    [InlineData("IVINS", "IVINS")]
    [InlineData("SUNOL", "SUNOL")]
    public void AppendFiledRouteRemainder_KeepsTheRouteBeyondTheFix(string fixName, string expected)
    {
        var resolved = new List<ResolvedFix> { new(fixName, 37.0, -121.0) };

        RouteChainer.AppendFiledRouteRemainder(resolved, FatDepartureRoute);

        Assert.Equal(expected.Split(' '), resolved.Select(f => f.Name));
    }

    [Fact]
    public void AppendRouteRemainder_FixInsideNamedStar_AppendsNothing()
    {
        var resolved = new List<ResolvedFix> { new("MAIDD", 37.0, -121.0) };

        RouteChainer.AppendRouteRemainder(resolved, FatDepartureRoute);

        Assert.Equal(["MAIDD"], resolved.Select(f => f.Name));
    }

    [Fact]
    public void AppendFiledRouteRemainder_FixMidAirway_AppendsTheRestOfTheSegment()
    {
        IReadOnlyList<string> segment = NavigationDatabase.Instance.ExpandAirwaySegment("V6", "OAK", "SAC");
        int midIndex = segment.Count / 2;
        string midFix = segment[midIndex];
        Assert.NotEqual("OAK", midFix);
        Assert.NotEqual("SAC", midFix);
        var resolved = new List<ResolvedFix> { new(midFix, 37.0, -121.0) };

        RouteChainer.AppendFiledRouteRemainder(resolved, "OAK V6 SAC");

        Assert.Equal(segment.Skip(midIndex), resolved.Select(f => f.Name));
    }

    /// <summary>The remainder beyond a fix the route names keeps the STAR transition that fix enters.</summary>
    [Fact]
    public void AppendRouteRemainder_StarEntryFix_KeepsTheTransition() => AssertChainsStarTransition(RouteChainer.AppendRouteRemainder);

    /// <inheritdoc cref="AppendRouteRemainder_StarEntryFix_KeepsTheTransition"/>
    [Fact]
    public void AppendFiledRouteRemainder_StarEntryFix_KeepsTheTransition() => AssertChainsStarTransition(RouteChainer.AppendFiledRouteRemainder);

    /// <summary>The remainder beyond the fix an airway is joined at keeps the airway's fixes up to its exit.</summary>
    [Fact]
    public void AppendRouteRemainder_AirwayEntryFix_KeepsTheSegment() =>
        AssertChainsAirway(RouteChainer.AppendRouteRemainder, "OAK V6 SAC", "V6", "OAK", "SAC");

    /// <inheritdoc cref="AppendRouteRemainder_AirwayEntryFix_KeepsTheSegment"/>
    [Fact]
    public void AppendFiledRouteRemainder_AirwayEntryFix_KeepsTheSegment() =>
        AssertChainsAirway(RouteChainer.AppendFiledRouteRemainder, "OAK V6 SAC", "V6", "OAK", "SAC");

    /// <summary>A filed FIX.AIRWAY token is the airway's join fix too.</summary>
    [Fact]
    public void AppendRouteRemainder_DottedAirwayToken_KeepsTheSegment() =>
        AssertChainsAirway(RouteChainer.AppendRouteRemainder, "OAK.V6 SAC", "V6", "OAK", "SAC");

    private static void AssertChainsStarTransition(Action<List<ResolvedFix>, string> append)
    {
        var resolved = new List<ResolvedFix> { new("HIHWY", 37.0, -121.0) };

        append(resolved, FatDepartureRoute);

        Assert.Equal(["HIHWY", "MAIDD", "PEPRZ", "HEVVY", "ROKKR", "ZEPPE", "IVINS"], resolved.Select(f => f.Name));
    }

    private static void AssertChainsAirway(Action<List<ResolvedFix>, string> append, string route, string airway, string from, string to)
    {
        IReadOnlyList<string> segment = NavigationDatabase.Instance.ExpandAirwaySegment(airway, from, to);
        Assert.True(segment.Count > 2, $"premise: {airway} has fixes between {from} and {to}");
        var resolved = new List<ResolvedFix> { new(from, 37.0, -121.0) };

        append(resolved, route);

        Assert.Equal(segment, resolved.Select(f => f.Name));
    }
}
