using Xunit;
using Yaat.Client.Services;
using Yaat.Client.UI.Tests.Helpers;

namespace Yaat.Client.UI.Tests;

// UserPreferences writes to this test's own preferences file. A fresh UserPreferences instance reads preferences.json from disk and proves
// the round-trip. Unique position and facility keys keep tests independent of ordering.
public class UserPreferencesFavoriteMetarStationsTests
{
    [Fact]
    public void IsFavoriteMetarStation_NoSavedValue_ReturnsFalse()
    {
        var prefs = new UserPreferences();

        Assert.False(prefs.IsFavoriteMetarStation(FavoriteMetarScope.Position, "TEST-metar-unknown-ZZZ", "OAK"));
    }

    [Fact]
    public void SetFavoriteMetarStation_PersistsAcrossInstances()
    {
        const string scenario = "TEST-metar-roundtrip-scenario";
        var prefs = new UserPreferences();
        prefs.SetFavoriteMetarStation(FavoriteMetarScope.Position, scenario, "SFO", true);

        Assert.True(prefs.IsFavoriteMetarStation(FavoriteMetarScope.Position, scenario, "SFO"));

        var reader = new UserPreferences();
        Assert.True(reader.IsFavoriteMetarStation(FavoriteMetarScope.Position, scenario, "SFO"));
        Assert.False(reader.IsFavoriteMetarStation(FavoriteMetarScope.Position, scenario, "OAK"));
    }

    [Fact]
    public void SetFavoriteMetarStation_PositionsAreIndependent()
    {
        const string scenarioA = "TEST-metar-indep-A";
        const string scenarioB = "TEST-metar-indep-B";
        var prefs = new UserPreferences();
        prefs.SetFavoriteMetarStation(FavoriteMetarScope.Position, scenarioA, "OAK", true);

        Assert.True(prefs.IsFavoriteMetarStation(FavoriteMetarScope.Position, scenarioA, "OAK"));
        Assert.False(prefs.IsFavoriteMetarStation(FavoriteMetarScope.Position, scenarioB, "OAK"));
    }

    [Fact]
    public void SetFavoriteMetarStation_RemovingLastFavorite_DropsEntry()
    {
        const string scenario = "TEST-metar-cleanup-scenario";
        var prefs = new UserPreferences();
        prefs.SetFavoriteMetarStation(FavoriteMetarScope.Position, scenario, "HAF", true);
        prefs.SetFavoriteMetarStation(FavoriteMetarScope.Position, scenario, "HAF", false);

        Assert.False(prefs.IsFavoriteMetarStation(FavoriteMetarScope.Position, scenario, "HAF"));

        var reader = new UserPreferences();
        Assert.False(reader.IsFavoriteMetarStation(FavoriteMetarScope.Position, scenario, "HAF"));
    }

    [Fact]
    public void SetFavoriteMetarStation_FavoritingTwice_ThenRemovingOnce_ClearsIt()
    {
        const string scenario = "TEST-metar-dupe-scenario";
        var prefs = new UserPreferences();
        prefs.SetFavoriteMetarStation(FavoriteMetarScope.Position, scenario, "NUQ", true);
        prefs.SetFavoriteMetarStation(FavoriteMetarScope.Position, scenario, "NUQ", true);
        prefs.SetFavoriteMetarStation(FavoriteMetarScope.Position, scenario, "NUQ", false);

        Assert.False(prefs.IsFavoriteMetarStation(FavoriteMetarScope.Position, scenario, "NUQ"));
    }

    [Fact]
    public void SetFavoriteMetarStation_UnderACallsign_SavesAndLoads()
    {
        var prefs = new UserPreferences();
        prefs.SetFavoriteMetarStation(FavoriteMetarScope.Position, "OAK_TWR", "OAK", true);

        Assert.True(new UserPreferences().IsFavoriteMetarStation(FavoriteMetarScope.Position, "OAK_TWR", "OAK"));
        Assert.False(new UserPreferences().IsFavoriteMetarStation(FavoriteMetarScope.Position, "SFO_TWR", "OAK"));
        Assert.Equal(["OAK"], OldFavoritesFile.Saved("favoriteMetarStationsByPosition", "OAK_TWR"));
    }

    [Fact]
    public void SetFavoriteMetarStation_UnderAScenario_SavesAndLoads_ApartFromThePositionScope()
    {
        const string key = "TEST-METAR-SCOPE-KEY";
        var prefs = new UserPreferences();
        prefs.SetFavoriteMetarStation(FavoriteMetarScope.Scenario, key, "OAK", true);

        Assert.True(prefs.IsFavoriteMetarStation(FavoriteMetarScope.Scenario, key, "OAK"));
        Assert.False(prefs.IsFavoriteMetarStation(FavoriteMetarScope.Position, key, "OAK"));
        Assert.True(new UserPreferences().IsFavoriteMetarStation(FavoriteMetarScope.Scenario, key, "OAK"));
        Assert.Equal(["OAK"], OldFavoritesFile.Saved("favoriteMetarStationsByScenario", key));
        Assert.Empty(OldFavoritesFile.Saved("favoriteMetarStationsByPosition", key));
    }
}
