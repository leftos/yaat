using System.Text.Json.Nodes;
using Yaat.Client.Services;

namespace Yaat.Client.UI.Tests.Helpers;

/// <summary>A preferences file holding an earlier build's per-scenario favourites, for the tests of what a load does with them.</summary>
internal static class OldFavoritesFile
{
    /// <summary>Writes the preferences file with <paramref name="metars"/> and <paramref name="maps"/> as the per-scenario favourites.</summary>
    /// <param name="metars">The favoriteMetarStationsByScenario entries, scenario id to station ids.</param>
    /// <param name="maps">The favoriteVideoMapsByScenario entries, scenario id to map ids.</param>
    public static void Write(JsonObject metars, JsonObject maps) =>
        File.WriteAllText(
            UserPreferences.FilePath,
            new JsonObject
            {
                ["preferencesVersion"] = 1,
                ["favoriteMetarStationsByScenario"] = metars,
                ["favoriteVideoMapsByScenario"] = maps,
            }.ToJsonString()
        );

    /// <summary>The ids the saved preferences file holds under <paramref name="key"/> in its <paramref name="field"/>; empty when none.</summary>
    public static string[] Saved(string field, string key) =>
        JsonNode.Parse(File.ReadAllText(UserPreferences.FilePath))?[field]?[key]?.AsArray().Select(n => n!.GetValue<string>()).ToArray() ?? [];
}
