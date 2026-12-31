using System.IO.Compression;
using System.Text.Json.Nodes;
using Xunit;
using Yaat.Client.Models;
using Yaat.Client.Services;
using Yaat.Client.Views.Settings;
using Yaat.Sim.Authoring.AirportMap;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Phases.Tower;

namespace Yaat.Client.Tests;

/// <summary>
/// The preferences entry of a settings bundle carries only the allowlisted Settings fields: never the admin password,
/// servers, folders, devices or window geometry, and every preference key is placed in the allowlist or the named
/// exclusion list. These tests use the per-process preferences.json and touch only fields no other test here reads.
/// </summary>
public class SettingsBundlePreferencesTests
{
    [Fact]
    public void PreferencesBundle_NeverContainsExcludedFields()
    {
        var preferences = new UserPreferences();
        preferences.SetAdminSettings(isAdmin: true, "bundle-secret-password");
        preferences.SetSavedServers([new SavedServer("Bundle Test", "https://bundle-test-server.example")], "https://bundle-test-server.example");
        preferences.SetLastScenarioFolder(@"C:\bundle-test-scenarios");
        preferences.SetCrcAliasDirectory(@"C:\bundle-test-aliases");
        preferences.SetAudioSettings("Bundle Test Microphone", "Bundle Test Speakers");
        preferences.SetWindowGeometry(
            "Main",
            new SavedWindowGeometry
            {
                X = 4321,
                Y = 1234,
                Width = 999,
                Height = 777,
            }
        );

        using var buffer = new MemoryStream();
        SettingsBundleFile.Write([SettingsBundleItems.Preferences(preferences)], "YAAT test", buffer);
        string text = AllEntryText(buffer.ToArray());

        string[] forbidden =
        [
            "bundle-secret-password",
            "bundle-test-server",
            "bundle-test-scenarios",
            "bundle-test-aliases",
            "Bundle Test Microphone",
            "Bundle Test Speakers",
            "4321",
            "adminPassword",
            "isAdminMode",
            "savedServers",
            "lastUsedServerUrl",
            "lastScenarioFolder",
            "crcAliasDirectory",
            "audioInputDevice",
            "audioOutputDevice",
            "mainWindowGeometry",
            "windowGeometries",
        ];
        Assert.All(forbidden, value => Assert.DoesNotContain(value, text, StringComparison.OrdinalIgnoreCase));
        Assert.Contains("showAtpa", text, StringComparison.Ordinal);
    }

    [Fact]
    public void EverySettingsSectionPreference_IsAllowlistedOrNamedExcluded()
    {
        IReadOnlyList<string> all = UserPreferences.PreferenceKeys;
        IReadOnlyList<string> bundled = UserPreferences.BundledPreferenceKeys;
        IReadOnlyDictionary<string, string> unbundled = UserPreferences.UnbundledPreferenceKeys;

        // Materialized so a failure lists the offending keys.
        List<string> unplaced = [.. all.Where(key => !bundled.Contains(key) && !unbundled.ContainsKey(key))];
        List<string> placedTwice = [.. bundled.Where(unbundled.ContainsKey)];
        List<string> notPreferences = [.. bundled.Concat(unbundled.Keys).Where(key => !all.Contains(key))];

        Assert.Empty(unplaced);
        Assert.Empty(placedTwice);
        Assert.Empty(notPreferences);
        Assert.Equal(bundled.Count, bundled.Distinct(StringComparer.Ordinal).Count());
        Assert.All(unbundled, pair => Assert.False(string.IsNullOrWhiteSpace(pair.Value)));
    }

    [Fact]
    public void ShowQuickCommandIcons_DefaultsOn_AndRoundTripsThroughTheBundle()
    {
        var preferences = new UserPreferences();
        Assert.True(preferences.ShowQuickCommandIcons);
        Assert.Contains("showQuickCommandIcons", UserPreferences.BundledPreferenceKeys);
        Assert.True(preferences.ExportBundlePreferences()["showQuickCommandIcons"]!.GetValue<bool>());

        try
        {
            PreferencesImportResult result = preferences.ImportBundlePreferences(new JsonObject { ["showQuickCommandIcons"] = false });

            Assert.Equal(["showQuickCommandIcons"], result.AppliedKeys);
            Assert.False(preferences.ShowQuickCommandIcons);
            Assert.False(preferences.ExportBundlePreferences()["showQuickCommandIcons"]!.GetValue<bool>());
            Assert.False(new UserPreferences().ShowQuickCommandIcons);
        }
        finally
        {
            preferences.SetShowQuickCommandIcons(true);
        }
    }

    [Fact]
    public void AppTheme_DefaultsDark_AndRoundTripsThroughTheBundle()
    {
        var preferences = new UserPreferences();
        Assert.Equal(AppThemeMode.Dark, preferences.AppTheme);
        Assert.Contains("appTheme", UserPreferences.BundledPreferenceKeys);
        Assert.Equal("Dark", preferences.ExportBundlePreferences()["appTheme"]!.GetValue<string>());

        try
        {
            PreferencesImportResult result = preferences.ImportBundlePreferences(new JsonObject { ["appTheme"] = "Light" });

            Assert.Equal(["appTheme"], result.AppliedKeys);
            Assert.Equal(AppThemeMode.Light, preferences.AppTheme);
            Assert.Equal(AppThemeMode.Light, new UserPreferences().AppTheme);

            PreferencesImportResult bogus = preferences.ImportBundlePreferences(new JsonObject { ["appTheme"] = "Bogus" });
            Assert.Equal(["appTheme"], bogus.IgnoredKeys);
            Assert.Equal(AppThemeMode.Light, preferences.AppTheme);
        }
        finally
        {
            preferences.SetAppTheme(AppThemeMode.Dark);
        }
    }

    [Fact]
    public void TdlsTheme_DefaultsFollowApp_AndRoundTripsThroughTheBundle()
    {
        var preferences = new UserPreferences();
        Assert.Equal(TdlsThemeMode.FollowApp, preferences.TdlsTheme);
        Assert.Contains("tdlsTheme", UserPreferences.BundledPreferenceKeys);
        Assert.Equal("FollowApp", preferences.ExportBundlePreferences()["tdlsTheme"]!.GetValue<string>());

        try
        {
            PreferencesImportResult result = preferences.ImportBundlePreferences(new JsonObject { ["tdlsTheme"] = "Dark" });

            Assert.Equal(["tdlsTheme"], result.AppliedKeys);
            Assert.Equal(TdlsThemeMode.Dark, preferences.TdlsTheme);
            Assert.Equal(TdlsThemeMode.Dark, new UserPreferences().TdlsTheme);

            PreferencesImportResult bogus = preferences.ImportBundlePreferences(new JsonObject { ["tdlsTheme"] = "Bogus" });
            Assert.Equal(["tdlsTheme"], bogus.IgnoredKeys);
            Assert.Equal(TdlsThemeMode.Dark, preferences.TdlsTheme);
        }
        finally
        {
            preferences.SetTdlsTheme(TdlsThemeMode.FollowApp);
        }
    }

    [Fact]
    public void AirportEditorImagery_RoundTripsThroughTheBundle_AndIsSaved()
    {
        var preferences = new UserPreferences();
        Assert.Contains("airportEditorShowImagery", UserPreferences.BundledPreferenceKeys);
        Assert.Contains("airportEditorImageryBrightness", UserPreferences.BundledPreferenceKeys);
        bool show = preferences.AirportEditorShowImagery;
        int brightness = preferences.AirportEditorImageryBrightness;
        Assert.Equal(show, preferences.ExportBundlePreferences()["airportEditorShowImagery"]!.GetValue<bool>());
        Assert.Equal(brightness, preferences.ExportBundlePreferences()["airportEditorImageryBrightness"]!.GetValue<int>());

        try
        {
            PreferencesImportResult result = preferences.ImportBundlePreferences(
                new JsonObject { ["airportEditorShowImagery"] = !show, ["airportEditorImageryBrightness"] = 0 }
            );

            Assert.Equal(["airportEditorImageryBrightness", "airportEditorShowImagery"], result.AppliedKeys.Order(StringComparer.Ordinal));
            Assert.Equal(!show, preferences.AirportEditorShowImagery);
            Assert.Equal(0, preferences.AirportEditorImageryBrightness);
            Assert.Equal(!show, new UserPreferences().AirportEditorShowImagery);
            Assert.Equal(0, new UserPreferences().AirportEditorImageryBrightness);
            Assert.Equal(
                ["airportEditorImageryBrightness"],
                preferences.ImportBundlePreferences(new JsonObject { ["airportEditorImageryBrightness"] = 101 }).IgnoredKeys
            );
        }
        finally
        {
            preferences.SetAirportEditorShowImagery(show);
            preferences.SetAirportEditorImageryBrightness(brightness);
        }
    }

    [Fact]
    public void AirportEditorSnap_DefaultsTo10FtAndEveryKind_RoundTripsThroughTheBundle_AndIsSaved()
    {
        Assert.Equal(SnapOptions.Default, UserPreferences.CreateDefaults().AirportEditorSnapOptions);
        Assert.All(SnapKeys, key => Assert.Contains(key, UserPreferences.BundledPreferenceKeys));
        var preferences = new UserPreferences();
        SnapOptions before = preferences.AirportEditorSnapOptions;

        try
        {
            PreferencesImportResult result = preferences.ImportBundlePreferences(
                new JsonObject
                {
                    ["airportEditorSnapThresholdFt"] = 25,
                    ["airportEditorSnapTaxiwayVertices"] = false,
                    ["airportEditorSnapRunwayVertices"] = false,
                    ["airportEditorSnapParking"] = false,
                    ["airportEditorSnapSpot"] = false,
                    ["airportEditorSnapHelipad"] = false,
                }
            );

            var imported = new SnapOptions(25, false, false, false, false, false);
            Assert.Equal(SnapKeys.Order(StringComparer.Ordinal), result.AppliedKeys.Order(StringComparer.Ordinal));
            Assert.Equal(imported, preferences.AirportEditorSnapOptions);
            Assert.Equal(imported, new UserPreferences().AirportEditorSnapOptions);
            Assert.Equal(25, preferences.ExportBundlePreferences()["airportEditorSnapThresholdFt"]!.GetValue<int>());
            Assert.False(preferences.ExportBundlePreferences()["airportEditorSnapHelipad"]!.GetValue<bool>());
            Assert.Equal(
                ["airportEditorSnapThresholdFt"],
                preferences.ImportBundlePreferences(new JsonObject { ["airportEditorSnapThresholdFt"] = 101 }).IgnoredKeys
            );

            SnapOptions saved = SnapOptions.Default with { ThresholdFt = 40, Spot = false };
            preferences.SetAirportEditorSnap(saved);

            Assert.Equal(saved, new UserPreferences().AirportEditorSnapOptions);
        }
        finally
        {
            preferences.SetAirportEditorSnap(before);
        }
    }

    [Fact]
    public void EachAirportEditorSnapSetting_HasACatalogEntry()
    {
        string[] keys =
        [
            "AirportEditorSnapThresholdFt",
            "AirportEditorSnapTaxiwayVertices",
            "AirportEditorSnapRunwayVertices",
            "AirportEditorSnapParking",
            "AirportEditorSnapSpot",
            "AirportEditorSnapHelipad",
        ];

        Assert.All(keys, key => Assert.Single(SettingsSearchCatalog.Entries, e => e.Key == key));
    }

    private static readonly string[] SnapKeys =
    [
        "airportEditorSnapThresholdFt",
        "airportEditorSnapTaxiwayVertices",
        "airportEditorSnapRunwayVertices",
        "airportEditorSnapParking",
        "airportEditorSnapSpot",
        "airportEditorSnapHelipad",
    ];

    [Fact]
    public void ScopeText_DefaultsToCompact()
    {
        var defaults = UserPreferences.CreateDefaults();
        Assert.Equal(ScopeTextStyle.Compact, defaults.StarsScopeTextStyle);
        Assert.Equal(2, defaults.StarsScopeTextSize);
        Assert.Equal(ScopeTextStyle.Compact, defaults.EramScopeTextStyle);
        Assert.Equal(1, defaults.EramScopeTextSize);
    }

    [Fact]
    public void ScopeText_RoundTripsThroughTheBundle_TellingListenersOnce()
    {
        var preferences = new UserPreferences();
        (ScopeTextStyle StarsStyle, int StarsSize, ScopeTextStyle EramStyle, int EramSize) before = ScopeTextOf(preferences);
        int raised = 0;
        preferences.ScopeTextChanged += () => raised++;
        try
        {
            preferences.SetScopeText(ScopeTextStyle.Compact, 0, ScopeTextStyle.Compact, 0);
            raised = 0;
            PreferencesImportResult result = preferences.ImportBundlePreferences(
                new JsonObject
                {
                    ["starsScopeTextStyle"] = "Realistic",
                    ["starsScopeTextSize"] = 6,
                    ["eramScopeTextStyle"] = "Realistic",
                    ["eramScopeTextSize"] = 4,
                }
            );

            Assert.Equal(["starsScopeTextStyle", "starsScopeTextSize", "eramScopeTextStyle", "eramScopeTextSize"], result.AppliedKeys);
            Assert.Equal(1, raised);
            var reloaded = new UserPreferences();
            Assert.Equal(ScopeTextStyle.Realistic, reloaded.StarsScopeTextStyle);
            Assert.Equal(6, reloaded.StarsScopeTextSize);
            Assert.Equal(ScopeTextStyle.Realistic, reloaded.EramScopeTextStyle);
            Assert.Equal(4, reloaded.EramScopeTextSize);

            JsonObject exported = preferences.ExportBundlePreferences();
            Assert.Equal("Realistic", exported["starsScopeTextStyle"]!.GetValue<string>());
            Assert.Equal(6, exported["starsScopeTextSize"]!.GetValue<int>());
            Assert.Equal("Realistic", exported["eramScopeTextStyle"]!.GetValue<string>());
            Assert.Equal(4, exported["eramScopeTextSize"]!.GetValue<int>());

            raised = 0;
            Assert.Equal(["starsScopeTextSize"], preferences.ImportBundlePreferences(new JsonObject { ["starsScopeTextSize"] = 6 }).AppliedKeys);
            Assert.Equal(0, raised);
        }
        finally
        {
            preferences.SetScopeText(before.StarsStyle, before.StarsSize, before.EramStyle, before.EramSize);
        }
    }

    [Fact]
    public void ScopeText_TheBundleIgnoresAnUnknownStyle_AndAnOutOfRangeSize()
    {
        var preferences = new UserPreferences();
        (ScopeTextStyle, int, ScopeTextStyle, int) before = ScopeTextOf(preferences);

        PreferencesImportResult outOfRange = preferences.ImportBundlePreferences(
            new JsonObject
            {
                ["starsScopeTextStyle"] = "Fancy",
                ["starsScopeTextSize"] = 7,
                ["eramScopeTextSize"] = 5,
            }
        );

        Assert.Equal(["starsScopeTextStyle", "starsScopeTextSize", "eramScopeTextSize"], outOfRange.IgnoredKeys);
        Assert.Empty(outOfRange.AppliedKeys);
        Assert.Equal(before, ScopeTextOf(preferences));
    }

    private static (ScopeTextStyle, int, ScopeTextStyle, int) ScopeTextOf(UserPreferences preferences) =>
        (preferences.StarsScopeTextStyle, preferences.StarsScopeTextSize, preferences.EramScopeTextStyle, preferences.EramScopeTextSize);

    [Fact]
    public void PreferencesImport_AppliesAllowlistedKeys_AndIgnoresEverythingElse()
    {
        var preferences = new UserPreferences();
        bool atpaBefore = preferences.ShowAtpa;
        string passwordBefore = preferences.AdminPassword;
        string whisperBefore = preferences.WhisperModelSize;
        var incoming = new JsonObject
        {
            ["showAtpa"] = !atpaBefore,
            ["adminPassword"] = "imported-secret",
            ["llmModelPath"] = "gemma4:e4b",
            ["whisperModelSize"] = "C:\\models\\local.bin",
            ["euroScopeMode"] = "not a boolean",
            ["noSuchPreference"] = 1,
        };

        PreferencesImportResult result = preferences.ImportBundlePreferences(incoming);

        Assert.Equal(["showAtpa"], result.AppliedKeys);
        Assert.Equal(["adminPassword", "llmModelPath", "whisperModelSize", "euroScopeMode", "noSuchPreference"], result.IgnoredKeys);
        Assert.Equal(!atpaBefore, preferences.ShowAtpa);
        Assert.Equal(passwordBefore, preferences.AdminPassword);
        Assert.Equal(whisperBefore, preferences.WhisperModelSize);
        preferences.SetShowAtpa(atpaBefore);
    }

    /// <summary>
    /// A bundle exported before the three-state auto-cross carries the on/off <c>autoCrossRunway</c>: on imports as All runways,
    /// off as Off, and the key reports as applied.
    /// </summary>
    [Theory]
    [InlineData(true, AutoCrossRunwayMode.All)]
    [InlineData(false, AutoCrossRunwayMode.Off)]
    public void AutoCrossRunway_FromABundleBeforeTheMode_ImportsAsTheMode(bool autoCrossRunway, AutoCrossRunwayMode expected)
    {
        var preferences = new UserPreferences();
        AutoCrossRunwayMode before = preferences.AutoCrossRunwayMode;
        try
        {
            preferences.ImportBundlePreferences(new JsonObject { ["autoCrossRunwayMode"] = nameof(AutoCrossRunwayMode.InactiveOnly) });

            PreferencesImportResult result = preferences.ImportBundlePreferences(new JsonObject { ["autoCrossRunway"] = autoCrossRunway });

            Assert.Equal(["autoCrossRunway"], result.AppliedKeys);
            Assert.Empty(result.IgnoredKeys);
            Assert.Equal(expected, new UserPreferences().AutoCrossRunwayMode);
        }
        finally
        {
            preferences.ImportBundlePreferences(new JsonObject { ["autoCrossRunwayMode"] = before.ToString() });
        }
    }

    /// <summary>A bundle carrying both keys imports the mode and ignores the older switch.</summary>
    [Fact]
    public void AutoCrossRunway_BundleWithBothKeys_ImportsTheMode()
    {
        var preferences = new UserPreferences();
        AutoCrossRunwayMode before = preferences.AutoCrossRunwayMode;
        try
        {
            PreferencesImportResult result = preferences.ImportBundlePreferences(
                new JsonObject { ["autoCrossRunway"] = true, ["autoCrossRunwayMode"] = nameof(AutoCrossRunwayMode.InactiveOnly) }
            );

            Assert.Equal(["autoCrossRunwayMode"], result.AppliedKeys);
            Assert.Equal(["autoCrossRunway"], result.IgnoredKeys);
            Assert.Equal(AutoCrossRunwayMode.InactiveOnly, new UserPreferences().AutoCrossRunwayMode);
        }
        finally
        {
            preferences.ImportBundlePreferences(new JsonObject { ["autoCrossRunwayMode"] = before.ToString() });
        }
    }

    /// <summary>
    /// A bundle exported before the automatic go-around reasons carries the on/off <c>autoGoAroundOnOccupiedRunway</c>: on imports
    /// as every reason, off as traffic spacing and approach quality, and the key reports as applied.
    /// </summary>
    [Theory]
    [InlineData(true, AutoGoAroundReasonsExtensions.All)]
    [InlineData(false, AutoGoAroundReasonsExtensions.SimDefault)]
    public void AutoGoAroundOnOccupiedRunway_FromABundleBeforeTheReasons_ImportsAsTheReasons(bool legacySwitch, AutoGoAroundReasons expected)
    {
        var preferences = new UserPreferences();
        AutoGoAroundReasons before = preferences.AutoGoArounds;
        try
        {
            preferences.ImportBundlePreferences(new JsonObject { ["autoGoArounds"] = nameof(AutoGoAroundReasons.None) });

            PreferencesImportResult result = preferences.ImportBundlePreferences(new JsonObject { ["autoGoAroundOnOccupiedRunway"] = legacySwitch });

            Assert.Equal(["autoGoAroundOnOccupiedRunway"], result.AppliedKeys);
            Assert.Empty(result.IgnoredKeys);
            Assert.Equal(expected, new UserPreferences().AutoGoArounds);
        }
        finally
        {
            preferences.ImportBundlePreferences(new JsonObject { ["autoGoArounds"] = before.ToString() });
        }
    }

    /// <summary>A bundle carrying both keys imports the reasons and ignores the older switch.</summary>
    [Fact]
    public void AutoGoArounds_BundleWithBothKeys_ImportsTheReasons()
    {
        var preferences = new UserPreferences();
        AutoGoAroundReasons before = preferences.AutoGoArounds;
        try
        {
            PreferencesImportResult result = preferences.ImportBundlePreferences(
                new JsonObject { ["autoGoAroundOnOccupiedRunway"] = true, ["autoGoArounds"] = nameof(AutoGoAroundReasons.ApproachQuality) }
            );

            Assert.Equal(["autoGoArounds"], result.AppliedKeys);
            Assert.Equal(["autoGoAroundOnOccupiedRunway"], result.IgnoredKeys);
            Assert.Equal(AutoGoAroundReasons.ApproachQuality, new UserPreferences().AutoGoArounds);
        }
        finally
        {
            preferences.ImportBundlePreferences(new JsonObject { ["autoGoArounds"] = before.ToString() });
        }
    }

    /// <summary>Two reasons travel in a bundle as their names and come back as the same reasons.</summary>
    [Fact]
    public void AutoGoArounds_TwoReasons_RoundTripThroughABundle()
    {
        var preferences = new UserPreferences();
        AutoGoAroundReasons before = preferences.AutoGoArounds;
        try
        {
            PreferencesImportResult result = preferences.ImportBundlePreferences(
                new JsonObject { ["autoGoArounds"] = "RunwayOccupied, ApproachQuality" }
            );

            Assert.Equal(["autoGoArounds"], result.AppliedKeys);
            Assert.Equal(AutoGoAroundReasons.RunwayOccupied | AutoGoAroundReasons.ApproachQuality, new UserPreferences().AutoGoArounds);
            Assert.Equal("RunwayOccupied, ApproachQuality", new UserPreferences().ExportBundlePreferences()["autoGoArounds"]!.GetValue<string>());
        }
        finally
        {
            preferences.ImportBundlePreferences(new JsonObject { ["autoGoArounds"] = before.ToString() });
        }
    }

    [Fact]
    public void ShowReplayCommandBubbles_IsAViewToggleOutsideTheBundle_AndPersists()
    {
        const string Key = "showReplayCommandBubbles";
        Assert.Contains(Key, UserPreferences.PreferenceKeys);
        Assert.True(UserPreferences.UnbundledPreferenceKeys.ContainsKey(Key));
        Assert.DoesNotContain(Key, UserPreferences.BundledPreferenceKeys);

        var preferences = new UserPreferences();
        bool before = preferences.ShowReplayCommandBubbles;
        try
        {
            preferences.SetShowReplayCommandBubbles(!before);

            Assert.Equal(!before, new UserPreferences().ShowReplayCommandBubbles);
        }
        finally
        {
            preferences.SetShowReplayCommandBubbles(before);
        }
    }

    [Fact]
    public void ClearTerminalOnScenarioLoad_TravelsInABundle()
    {
        const string Key = "clearTerminalOnScenarioLoad";
        Assert.Contains(Key, UserPreferences.BundledPreferenceKeys);

        var preferences = new UserPreferences();
        bool before = preferences.ClearTerminalOnScenarioLoad;
        try
        {
            Assert.Equal(before, preferences.ExportBundlePreferences()[Key]?.GetValue<bool>());

            PreferencesImportResult result = preferences.ImportBundlePreferences(new JsonObject { [Key] = !before });

            Assert.Equal([Key], result.AppliedKeys);
            Assert.Equal(!before, new UserPreferences().ClearTerminalOnScenarioLoad);
            Assert.Equal([Key], preferences.ImportBundlePreferences(new JsonObject { [Key] = "yes" }).IgnoredKeys);
        }
        finally
        {
            preferences.SetClearTerminalOnScenarioLoad(before);
        }
    }

    [Fact]
    public void OtherRpoTint_TravelsInABundle()
    {
        const string EnabledKey = "otherRpoTintEnabled";
        const string ColorKey = "otherRpoTintColor";
        Assert.Contains(EnabledKey, UserPreferences.BundledPreferenceKeys);
        Assert.Contains(ColorKey, UserPreferences.BundledPreferenceKeys);

        var preferences = new UserPreferences();
        bool beforeEnabled = preferences.OtherRpoTintEnabled;
        string beforeColor = preferences.OtherRpoTintColor;
        try
        {
            JsonObject exported = preferences.ExportBundlePreferences();
            Assert.Equal(beforeEnabled, exported[EnabledKey]?.GetValue<bool>());
            Assert.Equal(beforeColor, exported[ColorKey]?.GetValue<string>());

            PreferencesImportResult result = preferences.ImportBundlePreferences(
                new JsonObject { [EnabledKey] = !beforeEnabled, [ColorKey] = "#123456" }
            );

            string[] applied = [ColorKey, EnabledKey];
            Assert.Equal(applied, result.AppliedKeys.Order(StringComparer.Ordinal));
            var reloaded = new UserPreferences();
            Assert.Equal(!beforeEnabled, reloaded.OtherRpoTintEnabled);
            Assert.Equal("#123456", reloaded.OtherRpoTintColor);
        }
        finally
        {
            preferences.SetOtherRpoTint(beforeEnabled, beforeColor);
        }
    }

    [Fact]
    public void ScenarioEditorAircraftGrid_RoundTripsThroughTheFile_AndStaysOutOfABundle()
    {
        const string Key = "scenarioEditorAircraftGrid";
        Assert.Equal("per-machine view state of the Scenario Editor's aircraft grid", UserPreferences.UnbundledPreferenceKeys[Key]);
        Assert.DoesNotContain(Key, UserPreferences.BundledPreferenceKeys);

        var preferences = new UserPreferences();
        SavedGridLayout? before = preferences.ScenarioEditorAircraftGrid;
        try
        {
            preferences.SetScenarioEditorAircraftGrid(
                new SavedGridLayout
                {
                    ColumnOrder = ["Type", "Callsign"],
                    ColumnWidths = new Dictionary<string, double> { ["Callsign"] = 123.5 },
                    SortColumn = "Type",
                    SortDirection = System.ComponentModel.ListSortDirection.Descending,
                }
            );

            SavedGridLayout? read = new UserPreferences().ScenarioEditorAircraftGrid;
            Assert.NotNull(read);
            Assert.Equal(["Type", "Callsign"], read.ColumnOrder);
            Assert.Equal(123.5, read.ColumnWidths?["Callsign"]);
            Assert.Equal("Type", read.SortColumn);
            Assert.Equal(System.ComponentModel.ListSortDirection.Descending, read.SortDirection);
            Assert.Null(read.HiddenColumns);
            Assert.False(preferences.ExportBundlePreferences().ContainsKey(Key));

            preferences.SetScenarioEditorAircraftGrid(null);
            Assert.Null(new UserPreferences().ScenarioEditorAircraftGrid);
        }
        finally
        {
            preferences.SetScenarioEditorAircraftGrid(before);
        }
    }

    [Fact]
    public void SidecarCheckoutFolder_IsAPathOnThisMachine_SavedButNeverBundled()
    {
        const string Key = "sidecarCheckoutFolder";
        Assert.Equal("a path on this machine", UserPreferences.UnbundledPreferenceKeys[Key]);
        Assert.DoesNotContain(Key, UserPreferences.BundledPreferenceKeys);

        var preferences = new UserPreferences();
        string? before = preferences.SidecarCheckoutFolder;
        try
        {
            preferences.SetSidecarCheckoutFolder(@"  C:\bundle-test-checkout  ");

            Assert.Equal(@"C:\bundle-test-checkout", new UserPreferences().SidecarCheckoutFolder);
            Assert.False(preferences.ExportBundlePreferences().ContainsKey(Key));

            preferences.SetSidecarCheckoutFolder(" ");
            Assert.Null(new UserPreferences().SidecarCheckoutFolder);
        }
        finally
        {
            preferences.SetSidecarCheckoutFolder(before);
        }
    }

    private static string AllEntryText(byte[] bundle)
    {
        using var zip = new ZipArchive(new MemoryStream(bundle), ZipArchiveMode.Read);
        var text = new List<string>();
        foreach (ZipArchiveEntry entry in zip.Entries)
        {
            using var reader = new StreamReader(entry.Open());
            text.Add(reader.ReadToEnd());
        }

        return string.Join("\n", text);
    }
}
