using Xunit;
using Yaat.Client.Models;
using Yaat.Client.Services;

namespace Yaat.Client.UI.Tests;

// Covers the speech-recognition engine and mode preferences. UserPreferences writes to this test's own preferences file; a
// fresh instance proves the disk round-trip.
public class UserPreferencesSttSettingsTests
{
    [Fact]
    public void FreshInstall_DefaultsToRasrFp32AccurateCpu()
    {
        var prefs = new UserPreferences();

        Assert.Equal(SttEngine.RasrV2Fp32, prefs.SttEngine);
        Assert.Equal(SttMode.Accurate, prefs.SttMode);
        Assert.Equal(SttDevice.Cpu, prefs.SttDevice);
    }

    [Fact]
    public void StoredPrefsWithoutSttKeys_DefaultToRasrFp32AndAccurate()
    {
        File.WriteAllText(UserPreferences.FilePath, """{ "speechEnabled": true }""");

        var prefs = new UserPreferences();

        Assert.True(prefs.SpeechEnabled);
        Assert.Equal(SttEngine.RasrV2Fp32, prefs.SttEngine);
        Assert.Equal(SttMode.Accurate, prefs.SttMode);
    }

    [Fact]
    public void UnrecognisedStoredValues_FallBackToDefaults()
    {
        File.WriteAllText(UserPreferences.FilePath, """{ "sttEngine": "Parakeet", "sttMode": "Turbo" }""");

        var prefs = new UserPreferences();

        Assert.Equal(SttEngine.RasrV2Fp32, prefs.SttEngine);
        Assert.Equal(SttMode.Accurate, prefs.SttMode);
    }

    /// <summary>A file that names the Whisper engine YAAT once had reads as the default model; its other settings stay.</summary>
    [Fact]
    public void StoredWhisperEngine_ReadsAsRasrFp32_AndKeepsTheOtherSettings()
    {
        File.WriteAllText(UserPreferences.FilePath, """{ "speechEnabled": true, "sttEngine": "Whisper", "sttMode": "Fast", "sttDevice": "Gpu" }""");

        var prefs = new UserPreferences();

        Assert.Equal(SttEngine.RasrV2Fp32, prefs.SttEngine);
        Assert.Equal(SttMode.Fast, prefs.SttMode);
        Assert.Equal(SttDevice.Gpu, prefs.SttDevice);
        Assert.True(prefs.SpeechEnabled);
    }

    /// <summary>The key that sized the Whisper model leaves the file at the next change of the speech settings.</summary>
    [Fact]
    public void StoredWhisperSizeKey_IsDroppedByTheNextSetSpeechSettings()
    {
        File.WriteAllText(UserPreferences.FilePath, """{ "sttEngine": "Whisper", "whisperModelSize": "medium" }""");
        var prefs = new UserPreferences();

        prefs.SetSpeechSettings(true, prefs.AutoFocusInputAfterSpeech, prefs.SttEngine, prefs.SttMode, prefs.SttDevice);

        Assert.DoesNotContain("whisper", File.ReadAllText(UserPreferences.FilePath), StringComparison.OrdinalIgnoreCase);
        Assert.True(new UserPreferences().SpeechEnabled);
    }

    [Fact]
    public void SetSpeechSettings_PersistsEngineModeAndDeviceAcrossInstances()
    {
        var prefs = new UserPreferences();

        prefs.SetSpeechSettings(prefs.SpeechEnabled, prefs.AutoFocusInputAfterSpeech, SttEngine.RasrV2Int8, SttMode.Fast, SttDevice.Gpu);

        var reloaded = new UserPreferences();
        Assert.Equal(SttEngine.RasrV2Int8, reloaded.SttEngine);
        Assert.Equal(SttMode.Fast, reloaded.SttMode);
        Assert.Equal(SttDevice.Gpu, reloaded.SttDevice);
    }

    /// <summary>
    /// A file saved while a language model could be chosen still loads with its other speech settings, and the next save
    /// drops the two keys that chose the model.
    /// </summary>
    [Fact]
    public void StoredLanguageModelKeys_LoadAndAreDroppedByTheNextSave()
    {
        File.WriteAllText(UserPreferences.FilePath, """{ "llmModelPath": "gemma4:e4b", "llmGpuLayers": 12, "autoFocusInputAfterSpeech": false }""");

        var prefs = new UserPreferences();
        prefs.SetSpeechEnabled(true);

        string saved = File.ReadAllText(UserPreferences.FilePath);
        Assert.DoesNotContain("llmModelPath", saved, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("llmGpuLayers", saved, StringComparison.OrdinalIgnoreCase);
        var reloaded = new UserPreferences();
        Assert.True(reloaded.SpeechEnabled);
        Assert.False(reloaded.AutoFocusInputAfterSpeech);
    }

    [Fact]
    public void ManifestModelId_MapsEachEngine()
    {
        Assert.Equal("rasr-parakeet-v2-fp32", SttEngine.RasrV2Fp32.ManifestModelId());
        Assert.Equal("rasr-parakeet-v2-int8", SttEngine.RasrV2Int8.ManifestModelId());
    }
}
