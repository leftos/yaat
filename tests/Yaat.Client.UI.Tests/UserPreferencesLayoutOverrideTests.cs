using Xunit;
using Yaat.Client.Services;
using Yaat.Sim;

namespace Yaat.Client.UI.Tests;

// The layout override files the Load Scenario window last loaded with, remembered on this machine; UserPreferences
// writes to this test's own preferences file and a fresh instance reads it back from disk.
public class UserPreferencesLayoutOverrideTests
{
    [Fact]
    public void LayoutOverrideFiles_NoSavedValue_IsEmpty()
    {
        var prefs = new UserPreferences();

        Assert.Empty(prefs.LayoutOverrideFiles);
    }

    [Fact]
    public void SetLayoutOverrideFiles_SurvivesSaveAndLoad()
    {
        LayoutOverrideFile[] files =
        [
            new("OAK", YaatPaths.Combine("layouts", "oak.geojson")),
            new("SFO", YaatPaths.Combine("layouts", "sfo-edited.geojson")),
        ];
        var prefs = new UserPreferences();
        prefs.SetLayoutOverrideFiles(files);

        Assert.Equal(files, prefs.LayoutOverrideFiles);
        Assert.Equal(files, new UserPreferences().LayoutOverrideFiles);
    }

    [Fact]
    public void SetLayoutOverrideFiles_Empty_ForgetsThem()
    {
        var prefs = new UserPreferences();
        prefs.SetLayoutOverrideFiles([new LayoutOverrideFile("OAK", YaatPaths.Combine("layouts", "oak.geojson"))]);
        prefs.SetLayoutOverrideFiles([]);

        Assert.Empty(new UserPreferences().LayoutOverrideFiles);
    }
}
