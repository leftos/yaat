using System.Text.Json.Nodes;
using Xunit;
using Yaat.Client.Services;
using Yaat.Client.UI.Tests.Helpers;

namespace Yaat.Client.UI.Tests;

// UserPreferences writes to this test's own preferences file. A fresh UserPreferences instance reads preferences.json from disk and proves
// the round-trip. Unique scope keys keep tests independent of ordering.
public class UserPreferencesFavoriteVideoMapsTests
{
    [Fact]
    public void GetFavoriteVideoMaps_NoSavedValue_ReturnsEmpty()
    {
        var prefs = new UserPreferences();

        Assert.Empty(prefs.GetFavoriteVideoMaps(FavoriteMapScope.Artcc, "TEST-fav-unknown-ZZZ"));
        Assert.False(prefs.IsFavoriteVideoMap(FavoriteMapScope.Artcc, "TEST-fav-unknown-ZZZ", "map-1"));
    }

    [Fact]
    public void SetFavoriteVideoMap_PersistsAcrossInstances()
    {
        const string artcc = "TEST-fav-roundtrip-ZOA";
        var prefs = new UserPreferences();
        prefs.SetFavoriteVideoMap(FavoriteMapScope.Artcc, artcc, "map-alpha", true);

        Assert.True(prefs.IsFavoriteVideoMap(FavoriteMapScope.Artcc, artcc, "map-alpha"));

        var reader = new UserPreferences();
        Assert.True(reader.IsFavoriteVideoMap(FavoriteMapScope.Artcc, artcc, "map-alpha"));
        Assert.Equal(["map-alpha"], reader.GetFavoriteVideoMaps(FavoriteMapScope.Artcc, artcc));
    }

    [Fact]
    public void SetFavoriteVideoMap_ScopesAreIndependent()
    {
        const string key = "TEST-fav-scope-key-KEY";
        var prefs = new UserPreferences();
        prefs.SetFavoriteVideoMap(FavoriteMapScope.Artcc, key, "map-shared", true);

        // Same key string under different scopes must not bleed into one another.
        Assert.True(prefs.IsFavoriteVideoMap(FavoriteMapScope.Artcc, key, "map-shared"));
        Assert.False(prefs.IsFavoriteVideoMap(FavoriteMapScope.Airport, key, "map-shared"));
        Assert.False(prefs.IsFavoriteVideoMap(FavoriteMapScope.Position, key, "map-shared"));
    }

    [Fact]
    public void SetFavoriteVideoMap_RemovingLastFavorite_DropsEntry()
    {
        const string airport = "TEST-fav-cleanup-KSFO";
        var prefs = new UserPreferences();
        prefs.SetFavoriteVideoMap(FavoriteMapScope.Airport, airport, "map-only", true);
        prefs.SetFavoriteVideoMap(FavoriteMapScope.Airport, airport, "map-only", false);

        Assert.Empty(prefs.GetFavoriteVideoMaps(FavoriteMapScope.Airport, airport));

        var reader = new UserPreferences();
        Assert.Empty(reader.GetFavoriteVideoMaps(FavoriteMapScope.Airport, airport));
    }

    [Fact]
    public void SetFavoriteVideoMap_MultipleMapsPerKey_AreTracked()
    {
        const string position = "TEST-FAV-MULTI-POSITION_XYZ";
        var prefs = new UserPreferences();
        prefs.SetFavoriteVideoMap(FavoriteMapScope.Position, position, "map-1", true);
        prefs.SetFavoriteVideoMap(FavoriteMapScope.Position, position, "map-2", true);

        Assert.True(prefs.IsFavoriteVideoMap(FavoriteMapScope.Position, position, "map-1"));
        Assert.True(prefs.IsFavoriteVideoMap(FavoriteMapScope.Position, position, "map-2"));

        // Removing one leaves the other and keeps the entry alive.
        prefs.SetFavoriteVideoMap(FavoriteMapScope.Position, position, "map-1", false);
        Assert.Equal(["map-2"], prefs.GetFavoriteVideoMaps(FavoriteMapScope.Position, position));
    }

    [Fact]
    public void SetFavoriteVideoMap_FavoritingTwice_DoesNotDuplicate()
    {
        const string artcc = "TEST-fav-dupe-ZLA";
        var prefs = new UserPreferences();
        prefs.SetFavoriteVideoMap(FavoriteMapScope.Artcc, artcc, "map-dup", true);
        prefs.SetFavoriteVideoMap(FavoriteMapScope.Artcc, artcc, "map-dup", true);

        Assert.Equal(["map-dup"], prefs.GetFavoriteVideoMaps(FavoriteMapScope.Artcc, artcc));
    }

    [Fact]
    public void AdoptScenarioFavorites_PositionWithNone_TakesTheScenariosMaps_AndTheScenarioEntryIsDropped()
    {
        OldFavoritesFile.Write(metars: [], maps: new JsonObject { ["S1"] = new JsonArray("map-1") });
        var prefs = new UserPreferences();

        prefs.AdoptScenarioFavorites("S1", "SJC_APP");

        Assert.Equal(["map-1"], prefs.GetFavoriteVideoMaps(FavoriteMapScope.Position, "SJC_APP"));
        Assert.Equal(["map-1"], new UserPreferences().GetFavoriteVideoMaps(FavoriteMapScope.Position, "SJC_APP"));
        prefs.AdoptScenarioFavorites("S1", "OAK_GND");
        Assert.Empty(prefs.GetFavoriteVideoMaps(FavoriteMapScope.Position, "OAK_GND"));
    }

    [Fact]
    public void AdoptScenarioFavorites_PositionWithMaps_KeepsItsOwn()
    {
        OldFavoritesFile.Write(metars: [], maps: new JsonObject { ["S1"] = new JsonArray("map-1") });
        var prefs = new UserPreferences();
        prefs.SetFavoriteVideoMap(FavoriteMapScope.Position, "SJC_APP", "map-2", true);

        prefs.AdoptScenarioFavorites("S1", "SJC_APP");

        Assert.Equal(["map-2"], prefs.GetFavoriteVideoMaps(FavoriteMapScope.Position, "SJC_APP"));
    }
}
