using Xunit;
using Yaat.Client.Services;

namespace Yaat.Client.UI.Tests;

// Covers the defaults for a new room's "Pilots say when they need to start down" setting, one for each radar position a student
// may work. UserPreferences writes to this test's own preferences file; a fresh instance proves the disk round-trip.
public class UserPreferencesRpoPilotSettingsTests
{
    [Theory]
    [InlineData("APP", false)]
    [InlineData("CTR", true)]
    [InlineData("ctr", true)]
    [InlineData("TWR", false)]
    [InlineData("GND", false)]
    [InlineData(null, false)]
    public void Default_ByStudentPosition(string? positionType, bool expected) =>
        Assert.Equal(expected, UserPreferences.CreateDefaults().GetPilotsSayWhenToDescend(positionType));

    [Fact]
    public void SavedValues_ComeBack_EachForItsPosition()
    {
        new UserPreferences().SetPilotsSayWhenToDescend(app: true, ctr: false);

        var preferences = new UserPreferences();

        Assert.True(preferences.GetPilotsSayWhenToDescend("APP"));
        Assert.False(preferences.GetPilotsSayWhenToDescend("CTR"));
        Assert.False(preferences.GetPilotsSayWhenToDescend("TWR"));
    }

    [Fact]
    public void FileWithoutTheKeys_ReadsTheDefaults()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(UserPreferences.FilePath)!);
        File.WriteAllText(UserPreferences.FilePath, """{"preferencesVersion": 1, "pilotVoiceVolume": 40}""");

        var preferences = new UserPreferences();

        Assert.Equal(40, preferences.PilotVoiceVolume);
        Assert.False(preferences.PilotsSayWhenToDescendApp);
        Assert.True(preferences.PilotsSayWhenToDescendCtr);
    }
}
