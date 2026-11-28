using Xunit;
using Yaat.Client.Services;

namespace Yaat.Client.UI.Tests;

// Covers the SAY and WRN sound cue preferences: both cues on with their shipped default sounds, no own file, volume 60,
// clamped to 0-100. UserPreferences writes to this test's own preferences file; a fresh instance proves the disk round-trip.
public class UserPreferencesSoundCueTests
{
    private static string PreferencesPath => UserPreferences.FilePath;

    [Fact]
    public void Defaults_BothCuesOnWithShippedSounds()
    {
        var defaults = UserPreferences.CreateDefaults();

        Assert.True(defaults.SoundCueSayEnabled);
        Assert.Equal("say-soft-tap", defaults.SoundCueSaySound);
        Assert.Null(defaults.SoundCueSayFile);
        Assert.True(defaults.SoundCueWarningEnabled);
        Assert.Equal("wrn-low-chime", defaults.SoundCueWarningSound);
        Assert.Null(defaults.SoundCueWarningFile);
        Assert.Equal(60, defaults.SoundCueVolume);
    }

    [Fact]
    public void Setters_PersistAcrossInstances()
    {
        var prefs = new UserPreferences();

        prefs.SetSoundCueSay(false, "custom", @"C:\sounds\say.wav");
        prefs.SetSoundCueWarning(false, "wrn-glass-ding", null);
        prefs.SetSoundCueVolume(35);

        var reloaded = new UserPreferences();
        Assert.False(reloaded.SoundCueSayEnabled);
        Assert.Equal("custom", reloaded.SoundCueSaySound);
        Assert.Equal(@"C:\sounds\say.wav", reloaded.SoundCueSayFile);
        Assert.False(reloaded.SoundCueWarningEnabled);
        Assert.Equal("wrn-glass-ding", reloaded.SoundCueWarningSound);
        Assert.Null(reloaded.SoundCueWarningFile);
        Assert.Equal(35, reloaded.SoundCueVolume);
    }

    [Fact]
    public void SetSoundCueVolume_ClampsToRange()
    {
        var prefs = new UserPreferences();

        prefs.SetSoundCueVolume(250);
        Assert.Equal(100, prefs.SoundCueVolume);
        prefs.SetSoundCueVolume(-5);
        Assert.Equal(0, prefs.SoundCueVolume);
    }

    /// <summary>A preferences.json written before the fields existed carries no keys; the loader falls back to the defaults.</summary>
    [Fact]
    public void FileWithoutTheKeys_ReadsDefaults()
    {
        WithPreferencesFile(
            """{"preferencesVersion": 1, "pilotVoiceVolume": 40}""",
            () =>
            {
                var prefs = new UserPreferences();
                Assert.True(prefs.SoundCueSayEnabled);
                Assert.Equal("say-soft-tap", prefs.SoundCueSaySound);
                Assert.True(prefs.SoundCueWarningEnabled);
                Assert.Equal("wrn-low-chime", prefs.SoundCueWarningSound);
                Assert.Equal(60, prefs.SoundCueVolume);
            }
        );
    }

    /// <summary>A hand-written volume outside the slider's range loads clamped.</summary>
    [Fact]
    public void FileWithOutOfRangeVolume_ReadsClamped() =>
        WithPreferencesFile("""{"preferencesVersion": 1, "soundCueVolume": 400}""", () => Assert.Equal(100, new UserPreferences().SoundCueVolume));

    /// <summary>Runs <paramref name="body"/> against a preferences.json holding exactly <paramref name="json"/>.</summary>
    private static void WithPreferencesFile(string json, Action body)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(PreferencesPath)!);
        File.WriteAllText(PreferencesPath, json);
        body();
    }
}
