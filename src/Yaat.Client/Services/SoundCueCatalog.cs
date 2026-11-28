namespace Yaat.Client.Services;

/// <summary>One shipped cue sound: its id (the WAV file's name), the name the Settings list shows and the cue it belongs to.</summary>
/// <param name="Id">The sound's id, its file name under Assets/Sounds without the extension.</param>
/// <param name="DisplayName">The name shown in Settings.</param>
/// <param name="Cue">The cue the sound is offered for.</param>
public sealed record SoundCueSound(string Id, string DisplayName, SoundCue Cue);

/// <summary>
/// The sounds shipped for each cue, embedded in Yaat.Client.dll as <c>Yaat.Client.Sounds.{id}.wav</c>. Each cue's
/// default comes first.
/// </summary>
public static class SoundCueCatalog
{
    /// <summary>The sound id that selects the user's own WAV file instead of a shipped sound.</summary>
    public const string OwnFileId = "custom";

    /// <summary>Every shipped sound, SAY first, each cue's default first.</summary>
    public static IReadOnlyList<SoundCueSound> All { get; } =
    [
        new(UserPreferences.SoundCueSayDefault, "Soft tap", SoundCue.Say),
        new("say-soft-pop", "Soft pop", SoundCue.Say),
        new("say-glass-tick", "Glass tick", SoundCue.Say),
        new(UserPreferences.SoundCueWarningDefault, "Low chime", SoundCue.Warning),
        new("wrn-mid-chime", "Mid chime", SoundCue.Warning),
        new("wrn-glass-ding", "Glass ding", SoundCue.Warning),
    ];

    /// <summary>The shipped sounds offered for <paramref name="cue"/>, its default first.</summary>
    /// <param name="cue">The cue.</param>
    /// <returns>The cue's shipped sounds.</returns>
    public static IReadOnlyList<SoundCueSound> For(SoundCue cue) => [.. All.Where(s => s.Cue == cue)];

    /// <summary>The id of the sound <paramref name="cue"/> plays out of the box.</summary>
    /// <param name="cue">The cue.</param>
    /// <returns>The default sound id.</returns>
    public static string DefaultId(SoundCue cue) => cue == SoundCue.Say ? UserPreferences.SoundCueSayDefault : UserPreferences.SoundCueWarningDefault;

    /// <summary>Whether <paramref name="id"/> names a shipped sound of <paramref name="cue"/>.</summary>
    /// <param name="cue">The cue.</param>
    /// <param name="id">The sound id.</param>
    /// <returns>True for a shipped sound of the cue.</returns>
    public static bool IsShipped(SoundCue cue, string? id) => All.Any(s => (s.Cue == cue) && string.Equals(s.Id, id, StringComparison.Ordinal));

    /// <summary>The manifest resource name of the shipped sound <paramref name="id"/>.</summary>
    /// <param name="id">The sound id.</param>
    /// <returns>The embedded resource's logical name.</returns>
    public static string ResourceName(string id) => $"Yaat.Client.Sounds.{id}.wav";
}
