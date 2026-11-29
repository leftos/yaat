using Xunit;
using Yaat.Client.Services;

namespace Yaat.Client.UI.Tests;

// UserPreferences writes to this test's own preferences file; a fresh instance reads it back from disk.
public class UserPreferencesNNumberFinderTests
{
    [Fact]
    public void Defaults_Are25Nm_400Rows_HelicoptersHidden()
    {
        var prefs = new UserPreferences();

        Assert.Equal(25, prefs.NNumberFinderRadiusNm);
        Assert.Equal(400, prefs.NNumberFinderMaxRows);
        Assert.True(prefs.NNumberFinderExcludeHelicopters);
    }

    [Fact]
    public void Settings_SurviveSaveAndLoad()
    {
        var prefs = new UserPreferences();
        prefs.SetNNumberFinderRadiusNm(40);
        prefs.SetNNumberFinderMaxRows(150);
        prefs.SetNNumberFinderExcludeHelicopters(false);

        var reloaded = new UserPreferences();
        Assert.Equal(40, reloaded.NNumberFinderRadiusNm);
        Assert.Equal(150, reloaded.NNumberFinderMaxRows);
        Assert.False(reloaded.NNumberFinderExcludeHelicopters);
    }

    [Theory]
    [InlineData(0, 1, 0, 1)]
    [InlineData(9999, 250, 9999, 2000)]
    public void Setters_Clamp(int radius, int keptRadius, int rows, int keptRows)
    {
        var prefs = new UserPreferences();
        prefs.SetNNumberFinderRadiusNm(radius);
        prefs.SetNNumberFinderMaxRows(rows);

        Assert.Equal(keptRadius, prefs.NNumberFinderRadiusNm);
        Assert.Equal(keptRows, prefs.NNumberFinderMaxRows);
        Assert.Equal(keptRadius, new UserPreferences().NNumberFinderRadiusNm);
        Assert.Equal(keptRows, new UserPreferences().NNumberFinderMaxRows);
    }

    [Theory]
    [InlineData(0, 1, 0, 1)]
    [InlineData(9999, 250, 9999, 2000)]
    public void Load_ClampsAFileOutOfRange(int radius, int keptRadius, int rows, int keptRows)
    {
        File.WriteAllText(UserPreferences.FilePath, $"{{\"nNumberFinderRadiusNm\": {radius}, \"nNumberFinderMaxRows\": {rows}}}");

        var prefs = new UserPreferences();

        Assert.Equal(keptRadius, prefs.NNumberFinderRadiusNm);
        Assert.Equal(keptRows, prefs.NNumberFinderMaxRows);
    }
}
