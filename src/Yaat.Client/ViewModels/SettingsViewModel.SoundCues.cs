using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;
using Yaat.Client.Services;

namespace Yaat.Client.ViewModels;

/// <summary>One item of a sound cue's drop-down: a shipped sound, or the user's own WAV file.</summary>
public sealed partial class SoundCueChoice(string id, string label) : ObservableObject
{
    /// <summary>The sound id, or <see cref="SoundCueCatalog.OwnFileId"/> for the own-file item.</summary>
    public string Id { get; } = id;

    /// <summary>The text the list shows; the own-file item names its file once one is picked.</summary>
    [ObservableProperty]
    private string _label = label;
}

/// <summary>
/// The Terminal section's Sounds group: the SAY and WRN cue switches, each cue's sound (a shipped sound or the user's own
/// WAV file, picked when "Own file..." is chosen or with the "Choose file..." button; a cancelled or failed pick goes back to
/// the previous choice), the shared cue volume and the Play buttons, which preview the unapplied choice at the slider's volume.
/// </summary>
public partial class SettingsViewModel
{
    internal const string OwnSoundFileLabel = "Own file...";
    internal const string SoundCueFilePickerTitle = "Select a WAV sound";

    private static readonly FilePickerFilter WavFilter = new("WAV audio (*.wav)", ["*.wav"]);

    [ObservableProperty]
    private bool _soundCueSayEnabled = true;

    [ObservableProperty]
    private bool _soundCueWarningEnabled = true;

    [ObservableProperty]
    private int _soundCueVolume = UserPreferences.SoundCueVolumeDefault;

    [ObservableProperty]
    private int _selectedSoundCueSayIndex;

    [ObservableProperty]
    private int _selectedSoundCueWarningIndex;

    private string? _soundCueSayFile;
    private string? _soundCueWarningFile;
    private bool _revertingSoundCueChoice;
    private SoundCueService? _soundCuePreview;

    /// <summary>The SAY cue's drop-down: its shipped sounds, then the own-file item.</summary>
    public IReadOnlyList<SoundCueChoice> SoundCueSayChoices { get; } = BuildSoundCueChoices(SoundCue.Say);

    /// <summary>The WRN cue's drop-down: its shipped sounds, then the own-file item.</summary>
    public IReadOnlyList<SoundCueChoice> SoundCueWarningChoices { get; } = BuildSoundCueChoices(SoundCue.Warning);

    /// <summary>The picker "Own file..." opens; the Settings window sets it. With none, a pick reads as cancelled.</summary>
    internal IFilePickerService? FilePicker { get; set; }

    internal string? SoundCueSayFile => _soundCueSayFile;

    internal string? SoundCueWarningFile => _soundCueWarningFile;

    internal string SoundCueSaySoundId => ChoiceId(SoundCueSayChoices, SelectedSoundCueSayIndex);

    internal string SoundCueWarningSoundId => ChoiceId(SoundCueWarningChoices, SelectedSoundCueWarningIndex);

    private static List<SoundCueChoice> BuildSoundCueChoices(SoundCue cue) =>
        [.. SoundCueCatalog.For(cue).Select(s => new SoundCueChoice(s.Id, s.DisplayName)), new(SoundCueCatalog.OwnFileId, OwnSoundFileLabel)];

    private static string ChoiceId(IReadOnlyList<SoundCueChoice> choices, int index) =>
        (index >= 0) && (index < choices.Count) ? choices[index].Id : choices[0].Id;

    // A sound id's place in the list; the own-file item only when a file is set, else (and for an unknown id) the default.
    private static int IndexOfSound(IReadOnlyList<SoundCueChoice> choices, string id, string? file)
    {
        if (string.Equals(id, SoundCueCatalog.OwnFileId, StringComparison.Ordinal) && string.IsNullOrEmpty(file))
        {
            return 0;
        }

        int index = choices.ToList().FindIndex(c => string.Equals(c.Id, id, StringComparison.Ordinal));
        return Math.Max(0, index);
    }

    private IReadOnlyList<SoundCueChoice> ChoicesFor(SoundCue cue) => cue == SoundCue.Say ? SoundCueSayChoices : SoundCueWarningChoices;

    private string? FileFor(SoundCue cue) => cue == SoundCue.Say ? _soundCueSayFile : _soundCueWarningFile;

    private void LoadSoundCues()
    {
        SoundCueSayEnabled = _preferences.SoundCueSayEnabled;
        SoundCueWarningEnabled = _preferences.SoundCueWarningEnabled;
        SoundCueVolume = _preferences.SoundCueVolume;
        SetSoundCueFile(SoundCue.Say, _preferences.SoundCueSayFile);
        SetSoundCueFile(SoundCue.Warning, _preferences.SoundCueWarningFile);
        StageSoundCueSound(SoundCue.Say, _preferences.SoundCueSaySound);
        StageSoundCueSound(SoundCue.Warning, _preferences.SoundCueWarningSound);
    }

    private void ApplySoundCues()
    {
        _preferences.SetSoundCueSay(SoundCueSayEnabled, SoundCueSaySoundId, _soundCueSayFile);
        _preferences.SetSoundCueWarning(SoundCueWarningEnabled, SoundCueWarningSoundId, _soundCueWarningFile);
        _preferences.SetSoundCueVolume(SoundCueVolume);
    }

    private void ResetSoundCues(UserPreferences defaults)
    {
        SoundCueSayEnabled = defaults.SoundCueSayEnabled;
        SoundCueWarningEnabled = defaults.SoundCueWarningEnabled;
        SoundCueVolume = defaults.SoundCueVolume;
        SetSoundCueFile(SoundCue.Say, defaults.SoundCueSayFile);
        SetSoundCueFile(SoundCue.Warning, defaults.SoundCueWarningFile);
        StageSoundCueSound(SoundCue.Say, defaults.SoundCueSaySound);
        StageSoundCueSound(SoundCue.Warning, defaults.SoundCueWarningSound);
    }

    /// <summary>Selects <paramref name="id"/> in the cue's list without opening the picker (an import or a reset).</summary>
    private void StageSoundCueSound(SoundCue cue, string id) => SelectWithoutPicking(cue, IndexOfSound(ChoicesFor(cue), id, FileFor(cue)));

    private void SelectWithoutPicking(SoundCue cue, int index)
    {
        _revertingSoundCueChoice = true;
        try
        {
            if (cue == SoundCue.Say)
            {
                SelectedSoundCueSayIndex = index;
            }
            else
            {
                SelectedSoundCueWarningIndex = index;
            }
        }
        finally
        {
            _revertingSoundCueChoice = false;
        }
    }

    private void SetSoundCueFile(SoundCue cue, string? path)
    {
        if (cue == SoundCue.Say)
        {
            _soundCueSayFile = path;
        }
        else
        {
            _soundCueWarningFile = path;
        }

        ChoicesFor(cue)[^1].Label = string.IsNullOrEmpty(path) ? OwnSoundFileLabel : $"Own file: {Path.GetFileName(path)}";
    }

    partial void OnSelectedSoundCueSayIndexChanged(int oldValue, int newValue) => OnSoundCueChoiceChanged(SoundCue.Say, oldValue, newValue);

    partial void OnSelectedSoundCueWarningIndexChanged(int oldValue, int newValue) => OnSoundCueChoiceChanged(SoundCue.Warning, oldValue, newValue);

    private void OnSoundCueChoiceChanged(SoundCue cue, int oldValue, int newValue)
    {
        if (_revertingSoundCueChoice || (newValue != (ChoicesFor(cue).Count - 1)))
        {
            return;
        }

        _ = PickSoundCueFileAsync(cue, Math.Max(0, oldValue));
    }

    // A picked file selects the own-file item with it; a cancelled or failed pick goes back to previousIndex. Never throws.
    private async Task PickSoundCueFileAsync(SoundCue cue, int previousIndex)
    {
        try
        {
            string? path = FilePicker is null ? null : await FilePicker.OpenFileAsync(new OpenFileOptions(SoundCueFilePickerTitle, [WavFilter]));
            if (string.IsNullOrEmpty(path))
            {
                SelectWithoutPicking(cue, previousIndex);
                return;
            }

            SetSoundCueFile(cue, path);
            SelectWithoutPicking(cue, ChoicesFor(cue).Count - 1);
        }
        catch (Exception ex)
        {
            Log.ChoosingASoundFileFailed(ex, cue);
            SelectWithoutPicking(cue, previousIndex);
        }
    }

    [RelayCommand]
    private Task ChooseSoundCueSayFile() => PickSoundCueFileAsync(SoundCue.Say, SelectedSoundCueSayIndex);

    [RelayCommand]
    private Task ChooseSoundCueWarningFile() => PickSoundCueFileAsync(SoundCue.Warning, SelectedSoundCueWarningIndex);

    [RelayCommand]
    private void PreviewSoundCueSay() => PreviewSoundCue(SoundCue.Say, SoundCueSaySoundId, _soundCueSayFile);

    [RelayCommand]
    private void PreviewSoundCueWarning() => PreviewSoundCue(SoundCue.Warning, SoundCueWarningSoundId, _soundCueWarningFile);

    private void PreviewSoundCue(SoundCue cue, string id, string? file)
    {
        _soundCuePreview ??= SoundCueService.CreateDefault(_preferences);
        _soundCuePreview.Preview(cue, new SoundCueSource(id, file), SoundCueVolume);
    }
}

internal static partial class SettingsViewModelSoundCuesLog
{
    [LoggerMessage(Level = LogLevel.Warning, Message = "Choosing a {Cue} sound file failed")]
    internal static partial void ChoosingASoundFileFailed(this ILogger logger, Exception ex, SoundCue cue);
}
