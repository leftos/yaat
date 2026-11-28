using Xunit;
using Yaat.Client.Services;

namespace Yaat.Client.UI.Tests;

// Covers the Scenario Editor's backup count: how many backups of a working copy the scenario store keeps per scenario.
// UserPreferences writes to this test's own preferences file; a fresh instance proves the disk round-trip.
public class UserPreferencesScenarioBackupsTests
{
    [Fact]
    public void FreshInstall_KeepsTen()
    {
        Assert.Equal(10, new UserPreferences().ScenarioBackupsKept);
        Assert.Equal(10, UserPreferences.CreateDefaults().ScenarioBackupsKept);
    }

    [Fact]
    public void StoredPrefsWithoutTheKey_KeepTen()
    {
        File.WriteAllText(UserPreferences.FilePath, """{ "autoAcceptDelaySeconds": 7 }""");

        Assert.Equal(10, new UserPreferences().ScenarioBackupsKept);
    }

    [Theory]
    [InlineData(0, 0)]
    [InlineData(25, 25)]
    [InlineData(100, 100)]
    [InlineData(-4, 0)]
    [InlineData(500, 100)]
    public void SetScenarioBackupsKept_PersistsAcrossInstances_ClampedToZeroToAHundred(int set, int kept)
    {
        new UserPreferences().SetScenarioBackupsKept(set);

        Assert.Equal(kept, new UserPreferences().ScenarioBackupsKept);
    }

    [Fact]
    public void AStoredCountOutsideTheRange_ReadsClamped()
    {
        File.WriteAllText(UserPreferences.FilePath, """{ "scenarioBackupsKept": 250 }""");

        Assert.Equal(100, new UserPreferences().ScenarioBackupsKept);
    }
}
