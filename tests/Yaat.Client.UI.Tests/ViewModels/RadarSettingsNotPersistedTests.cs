using System.Text.Json.Nodes;
using Xunit;
using Yaat.Client.Logging;
using Yaat.Client.Services;

namespace Yaat.Client.UI.Tests.ViewModels;

/// <summary>
/// An earlier build's per-scenario Radar settings (radarSettings) are dropped, not migrated: an old preferences file holding
/// them loads cleanly and loses them at its next save, while the favourites of a scenario with no student position
/// (favoriteVideoMapsByScenario, favoriteMetarStationsByScenario) are kept; a settings bundle naming any of them imports with
/// them ignored, as view state a bundle does not carry.
/// </summary>
public class RadarSettingsNotPersistedTests
{
    private static readonly string[] OldKeyNames = ["radarSettings", "favoriteVideoMapsByScenario", "favoriteMetarStationsByScenario"];

    [Fact]
    public void AnOldFilesRadarSettings_LoadCleanly_AndAreGoneAfterTheNextSave_WhileItsScenarioFavouritesStay()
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
        Assert.False(written.ContainsKey("radarSettings"));
        Assert.Equal("map-1", written["favoriteVideoMapsByScenario"]!["old-scenario"]![0]!.GetValue<string>());
        Assert.Equal("OAK", written["favoriteMetarStationsByScenario"]!["old-scenario"]![0]!.GetValue<string>());
        Assert.Equal("Old scenario", written["scenarioNames"]!["old-scenario"]!.GetValue<string>());
    }

    [Fact]
    public void ABundleNamingTheOldKeys_ImportsCleanly_WithThemIgnored()
    {
        var prefs = new UserPreferences();

        PreferencesImportResult result = prefs.ImportBundlePreferences(OldKeys([]));

        Assert.Empty(result.AppliedKeys);
        Assert.Equal(OldKeyNames, result.IgnoredKeys);
    }

    private static JsonObject OldKeys(JsonObject file)
    {
        file["radarSettings"] = new JsonObject { ["old-scenario"] = new JsonObject { ["rangeNm"] = 55 } };
        file["favoriteVideoMapsByScenario"] = new JsonObject { ["old-scenario"] = new JsonArray("map-1") };
        file["favoriteMetarStationsByScenario"] = new JsonObject { ["old-scenario"] = new JsonArray("OAK") };
        return file;
    }
}
