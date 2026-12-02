using System.Text.Json.Nodes;
using Xunit;
using Yaat.Client.Logging;
using Yaat.Client.Services;

namespace Yaat.Client.UI.Tests.ViewModels;

/// <summary>
/// An earlier build's per-scenario Radar settings and favourites (radarSettings, favoriteVideoMapsByScenario,
/// favoriteMetarStationsByScenario) are dropped, not migrated: an old preferences file holding them loads cleanly and loses
/// them at its next save, and a settings bundle naming them imports with them ignored.
/// </summary>
public class RadarSettingsNotPersistedTests
{
    private static readonly string[] DroppedKeys = ["radarSettings", "favoriteVideoMapsByScenario", "favoriteMetarStationsByScenario"];

    [Fact]
    public void AnOldFilesRadarSettingsAndScenarioFavourites_LoadCleanly_AndAreGoneAfterTheNextSave()
    {
        File.WriteAllText(UserPreferences.FilePath, OldKeys(new JsonObject { ["preferencesVersion"] = 1 }).ToJsonString());
        long before = AppLog.RecentErrors.LastSequence;

        var prefs = new UserPreferences();

        Assert.Empty(prefs.GetSavedViewScenarioIds());
        Assert.DoesNotContain(
            AppLog.RecentErrors.Since(before, 50),
            entry => entry.Message.Contains("preferences", StringComparison.OrdinalIgnoreCase)
        );

        prefs.SetScenarioName("old-scenario", "Old scenario");

        JsonObject written = JsonNode.Parse(File.ReadAllText(UserPreferences.FilePath))!.AsObject();
        Assert.All(DroppedKeys, key => Assert.False(written.ContainsKey(key), key));
        Assert.Equal("Old scenario", written["scenarioNames"]!["old-scenario"]!.GetValue<string>());
    }

    [Fact]
    public void ABundleNamingTheDroppedKeys_ImportsCleanly_WithThemIgnored()
    {
        var prefs = new UserPreferences();

        PreferencesImportResult result = prefs.ImportBundlePreferences(OldKeys([]));

        Assert.Empty(result.AppliedKeys);
        Assert.Equal(DroppedKeys, result.IgnoredKeys);
    }

    private static JsonObject OldKeys(JsonObject file)
    {
        file["radarSettings"] = new JsonObject { ["old-scenario"] = new JsonObject { ["rangeNm"] = 55 } };
        file["favoriteVideoMapsByScenario"] = new JsonObject { ["old-scenario"] = new JsonArray("map-1") };
        file["favoriteMetarStationsByScenario"] = new JsonObject { ["old-scenario"] = new JsonArray("OAK") };
        return file;
    }
}
