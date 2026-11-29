using System.Text.Json.Nodes;
using Xunit;
using Yaat.Client.Services;

namespace Yaat.Client.UI.Tests;

/// <summary>
/// The three Scope bar scale preferences (STARS DCB, ERAM toolbar, YAAT Scope bar): their 100 % defaults, the 50-300 % range
/// in 10 % steps on set and on load (a bundle value outside them is ignored), the round trip through the preferences file and the settings
/// bundle, and the one change event. Each test runs on its own empty preferences file.
/// </summary>
public class UserPreferencesBarScaleTests
{
    [Fact]
    public void EachScale_DefaultsTo100()
    {
        var preferences = new UserPreferences();

        Assert.Equal(100, preferences.StarsDcbScalePercent);
        Assert.Equal(100, preferences.EramToolbarScalePercent);
        Assert.Equal(100, preferences.ScopeBarScalePercent);
        Assert.Equal(new ScopeBarScales(100, 100, 100), UserPreferences.CreateDefaults().BarScales);
    }

    [Fact]
    public void SetScopeBarScales_ClampsTo50To300_AndSnapsToTenPercentSteps()
    {
        var preferences = new UserPreferences();

        preferences.SetScopeBarScales(new ScopeBarScales(40, 310, 155));
        Assert.Equal(new ScopeBarScales(50, 300, 160), preferences.BarScales);

        preferences.SetScopeBarScales(new ScopeBarScales(154, 144, 145));
        Assert.Equal(new ScopeBarScales(150, 140, 150), preferences.BarScales);
    }

    [Fact]
    public void Scales_RoundTripThroughThePreferencesFile()
    {
        new UserPreferences().SetScopeBarScales(new ScopeBarScales(200, 130, 250));

        var reloaded = new UserPreferences();
        Assert.Equal(200, reloaded.StarsDcbScalePercent);
        Assert.Equal(130, reloaded.EramToolbarScalePercent);
        Assert.Equal(250, reloaded.ScopeBarScalePercent);
    }

    [Fact]
    public void AnOutOfRangeOrOffStepStoredScale_IsClampedAndSnappedOnLoad()
    {
        var file = new JsonObject
        {
            ["starsDcbScalePercent"] = 40,
            ["eramToolbarScalePercent"] = 310,
            ["scopeBarScalePercent"] = 155,
        };
        File.WriteAllText(UserPreferences.FilePath, file.ToJsonString());

        Assert.Equal(new ScopeBarScales(50, 300, 160), new UserPreferences().BarScales);
    }

    [Fact]
    public void Scales_TravelInTheSettingsBundle_TellingListenersOnce()
    {
        var preferences = new UserPreferences();
        preferences.SetScopeBarScales(new ScopeBarScales(200, 130, 250));
        JsonObject exported = preferences.ExportBundlePreferences();
        Assert.Equal(200, exported["starsDcbScalePercent"]!.GetValue<int>());
        Assert.Equal(130, exported["eramToolbarScalePercent"]!.GetValue<int>());
        Assert.Equal(250, exported["scopeBarScalePercent"]!.GetValue<int>());

        preferences.SetScopeBarScales(new ScopeBarScales(100, 100, 100));
        int raised = 0;
        preferences.BarScalesChanged += () => raised++;
        PreferencesImportResult result = preferences.ImportBundlePreferences(
            new JsonObject
            {
                ["starsDcbScalePercent"] = exported["starsDcbScalePercent"]!.DeepClone(),
                ["eramToolbarScalePercent"] = exported["eramToolbarScalePercent"]!.DeepClone(),
                ["scopeBarScalePercent"] = exported["scopeBarScalePercent"]!.DeepClone(),
            }
        );

        Assert.Equal(["starsDcbScalePercent", "eramToolbarScalePercent", "scopeBarScalePercent"], result.AppliedKeys);
        Assert.Equal(1, raised);
        Assert.Equal(new ScopeBarScales(200, 130, 250), preferences.BarScales);
        Assert.Equal(new ScopeBarScales(200, 130, 250), new UserPreferences().BarScales);
    }

    [Fact]
    public void ABundleScale_OutsideTheRangeOrOffItsSteps_IsIgnored()
    {
        var preferences = new UserPreferences();

        PreferencesImportResult outOfRange = preferences.ImportBundlePreferences(new JsonObject { ["starsDcbScalePercent"] = 400 });
        Assert.Empty(outOfRange.AppliedKeys);
        Assert.Equal(100, preferences.StarsDcbScalePercent);

        PreferencesImportResult offStep = preferences.ImportBundlePreferences(new JsonObject { ["starsDcbScalePercent"] = 155 });
        Assert.Empty(offStep.AppliedKeys);
        Assert.Equal(100, preferences.StarsDcbScalePercent);
    }

    [Theory]
    [InlineData(40, false)]
    [InlineData(50, true)]
    [InlineData(300, true)]
    [InlineData(310, false)]
    public void ABundleScale_IsAcceptedOnlyInsideIts50To300Range(int percent, bool accepted)
    {
        var preferences = new UserPreferences();

        PreferencesImportResult result = preferences.ImportBundlePreferences(new JsonObject { ["eramToolbarScalePercent"] = percent });

        Assert.Equal(accepted, result.AppliedKeys.Contains("eramToolbarScalePercent"));
        Assert.Equal(accepted ? percent : 100, preferences.EramToolbarScalePercent);
    }

    [Fact]
    public void SetScopeBarScales_UnchangedOnes_WriteNoFile()
    {
        var preferences = new UserPreferences();
        preferences.SetScopeBarScales(new ScopeBarScales(200, 130, 250));
        DateTime marker = File.GetLastWriteTimeUtc(UserPreferences.FilePath).AddHours(-1);
        File.SetLastWriteTimeUtc(UserPreferences.FilePath, marker);

        preferences.SetScopeBarScales(new ScopeBarScales(200, 130, 250));

        Assert.Equal(marker, File.GetLastWriteTimeUtc(UserPreferences.FilePath));

        // A set that does change one writes the file, which shows its time is what tells a save apart from none.
        preferences.SetScopeBarScales(new ScopeBarScales(200, 130, 260));
        Assert.NotEqual(marker, File.GetLastWriteTimeUtc(UserPreferences.FilePath));
        Assert.Equal(new ScopeBarScales(200, 130, 260), new UserPreferences().BarScales);
    }

    [Fact]
    public void SetScopeBarScales_RaisesBarScalesChanged_OnlyWhenAScaleChanged()
    {
        var preferences = new UserPreferences();
        int raised = 0;
        preferences.BarScalesChanged += () => raised++;

        preferences.SetScopeBarScales(new ScopeBarScales(200, 100, 100));
        Assert.Equal(1, raised);

        preferences.SetScopeBarScales(new ScopeBarScales(204, 100, 100));
        Assert.Equal(1, raised);

        preferences.SetScopeBarScales(new ScopeBarScales(200, 100, 90));
        Assert.Equal(2, raised);
    }
}
