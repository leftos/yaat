using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.Data;

namespace Yaat.Sim.Tests.Commands;

/// <summary>The fixes a flown-route alias names, read off an aircraft's route, and the words that refuse one naming none.</summary>
public class FlownRouteFixesTests
{
    public FlownRouteFixesTests() => TestVnasData.EnsureInitialized();

    private static ControlTargets Flying(params string[] names)
    {
        var targets = new ControlTargets();
        foreach (string name in names)
        {
            (double Lat, double Lon) at = NavigationDatabase.Instance.GetFixPosition(name) ?? (37.7, -122.2);
            targets.NavigationRoute.Add(new NavigationTarget { Name = name, Position = new LatLon(at.Lat, at.Lon) });
        }

        return targets;
    }

    [Fact]
    public void NamesOf_LeavesOutArcVerticesAndUnnamedPoints() =>
        Assert.Equal(["OAK", "SAC"], FlownRouteFixes.NamesOf(Flying("OAK", "ARC01", "", "ARC02", "SAC")));

    [Fact]
    public void Pick_OnlyArcVerticesLeft_IsNotFlyingARoute()
    {
        AliasPick pick = FlownRouteFixes.Pick("&NAV1", 1, FlownRouteFixes.NamesOf(Flying("ARC01", "ARC02")), "SWA100");

        Assert.Equal("&NAV1: SWA100 is not flying a route", pick.Refusal);
    }

    [Theory]
    [InlineData(1, "OAK")]
    [InlineData(2, "SAC")]
    [InlineData(null, "OAK SAC")]
    public void Pick_NamesTheFixOrTheWholeRoute(int? position, string expected)
    {
        AliasPick pick = FlownRouteFixes.Pick("&nav", position, ["OAK", "SAC"], "SWA100");

        Assert.Null(pick.Refusal);
        Assert.Equal(expected, pick.Fixes);
    }

    [Theory]
    [InlineData("&nav0", 0, "OAK SAC", "&nav0: fixes count from 1")]
    [InlineData("&nav0", 0, "", "&nav0: fixes count from 1")]
    [InlineData("&nav3", 3, "OAK SAC", "&nav3: SWA100 has 2 fixes left to fly")]
    [InlineData("&nav2", 2, "OAK", "&nav2: SWA100 has 1 fix left to fly")]
    [InlineData("&nav", null, "", "&nav: SWA100 is not flying a route")]
    public void Pick_WithNothingToName_SaysWhy(string alias, int? position, string route, string expected) =>
        Assert.Equal(expected, FlownRouteFixes.Pick(alias, position, route.Split(' ', StringSplitOptions.RemoveEmptyEntries), "SWA100").Refusal);

    [Theory]
    [InlineData("&rte0", 0, "", "&rte0: fixes count from 1")]
    [InlineData("&nav3", 3, "OAK SAC", "&nav3: SWA100's filed route has 2 fixes")]
    [InlineData("&rte2", 2, "OAK", "&rte2: SWA100's filed route has 1 fix")]
    [InlineData("&rte", null, "", "&rte: SWA100 has no filed route")]
    public void PickFiled_WithNothingToName_SaysWhy(string alias, int? position, string route, string expected) =>
        Assert.Equal(expected, FlownRouteFixes.PickFiled(alias, position, route.Split(' ', StringSplitOptions.RemoveEmptyEntries), "SWA100").Refusal);

    [Theory]
    [InlineData("&NAV2", true)]
    [InlineData("&nav", true)]
    [InlineData("&RTE2", false)]
    [InlineData("NAV2", false)]
    [InlineData("&NAV2X", false)]
    [InlineData("", false)]
    public void IsFlown_IsTheWholeFlownRouteToken(string token, bool expected) => Assert.Equal(expected, RouteFixAliasNames.IsFlown(token));
}
