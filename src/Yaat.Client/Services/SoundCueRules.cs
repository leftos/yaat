using Yaat.Client.Models;

namespace Yaat.Client.Services;

/// <summary>The two terminal sound cues: one for SAY and pilot-speech entries, one for warnings.</summary>
public enum SoundCue
{
    /// <summary>A SAY or RPO pilot-speech entry shown as text and not spoken aloud.</summary>
    Say,

    /// <summary>A WRN (warning) entry.</summary>
    Warning,
}

/// <summary>Whether each cue's on/off switch is on.</summary>
/// <param name="SayEnabled">The SAY cue's switch.</param>
/// <param name="WarningEnabled">The WRN cue's switch.</param>
public readonly record struct SoundCueSettings(bool SayEnabled, bool WarningEnabled);

/// <summary>
/// Decides which sound cue, if any, a terminal entry plays. Only live entries on a shown channel cue; a SAY or pilot-speech
/// entry cues only when the transmission is not spoken aloud, so a spoken transmission never gets a second cue.
/// </summary>
public static class SoundCueRules
{
    /// <summary>The cue a terminal entry plays, or null when it plays none.</summary>
    /// <param name="kind">The entry's channel.</param>
    /// <param name="isHistory">True for an entry replayed from a recording's history.</param>
    /// <param name="visible">True when the terminal shows the entry (its channel is not hidden).</param>
    /// <param name="spokenAloud">True when the pilot voice speaks the transmission (see <see cref="IsSpokenAloud"/>).</param>
    /// <param name="settings">The cues' on/off switches.</param>
    /// <returns>The cue to play, or null.</returns>
    public static SoundCue? Decide(TerminalEntryKind kind, bool isHistory, bool visible, bool spokenAloud, SoundCueSettings settings)
    {
        if (isHistory || !visible)
        {
            return null;
        }

        return kind switch
        {
            TerminalEntryKind.Say or TerminalEntryKind.PilotSpeech when (settings.SayEnabled && !spokenAloud) => SoundCue.Say,
            TerminalEntryKind.Warning when settings.WarningEnabled => SoundCue.Warning,
            _ => null,
        };
    }

    /// <summary>
    /// Whether an entry's transmission is spoken aloud: the pilot voice speaks, at a volume above zero, and the server voiced
    /// the entry (its <c>Voiced</c> flag). A muted voice (volume 0) is heard by no one, so its entries cue.
    /// </summary>
    /// <param name="pilotVoiceSpeaks">True when the solo pilot voice is on, in a solo session, with a voice pack and an output device.</param>
    /// <param name="pilotVoiceVolume">The pilot voice volume, 0-100.</param>
    /// <param name="voiced">True when the server also voiced the entry with a pilot transmission.</param>
    /// <returns>True when the transmission is spoken aloud.</returns>
    public static bool IsSpokenAloud(bool pilotVoiceSpeaks, int pilotVoiceVolume, bool voiced) =>
        pilotVoiceSpeaks && (pilotVoiceVolume > 0) && voiced;

    /// <summary>
    /// Whether a pilot line was spoken on the student's frequency, the only one a solo client voices or cues: its frequency key
    /// is the student's side (null or "") or the student's own position callsign (compared ignoring case). With no student
    /// position known, only the student's side is.
    /// </summary>
    /// <param name="frequency">The line's frequency key: a position callsign, "" for the student's side, null when untagged.</param>
    /// <param name="studentPositionKey">The scenario's student position callsign, or null when none is known.</param>
    /// <returns>True when the student hears the line.</returns>
    public static bool IsOnTheStudentsFrequency(string? frequency, string? studentPositionKey) =>
        string.IsNullOrEmpty(frequency)
        || ((studentPositionKey is not null) && string.Equals(frequency, studentPositionKey, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// Whether the client voices a pilot transmission: the pilot voice speaks, the transmission belongs to the loaded scenario,
    /// and it went out on the student's frequency (<see cref="IsOnTheStudentsFrequency"/>).
    /// </summary>
    /// <param name="pilotVoiceSpeaks">True when the solo pilot voice is on, in a solo session, with a voice pack and an output device.</param>
    /// <param name="scenarioId">The transmission's scenario.</param>
    /// <param name="activeScenarioId">The loaded scenario, or null when none is.</param>
    /// <param name="frequency">The transmission's frequency key: a position callsign, "" for the student's side.</param>
    /// <param name="studentPositionKey">The scenario's student position callsign, or null when none is known.</param>
    /// <returns>True when the transmission is voiced.</returns>
    public static bool IsVoiced(bool pilotVoiceSpeaks, string scenarioId, string? activeScenarioId, string? frequency, string? studentPositionKey) =>
        pilotVoiceSpeaks
        && string.Equals(scenarioId, activeScenarioId, StringComparison.Ordinal)
        && IsOnTheStudentsFrequency(frequency, studentPositionKey);

    /// <summary>
    /// Whether a line may cue at all: outside a solo session every line may, as before; in one, only a line on the student's
    /// frequency (<see cref="IsOnTheStudentsFrequency"/>), since the student does not hear another position's frequency.
    /// </summary>
    /// <param name="soloSession">True in a solo-training session.</param>
    /// <param name="frequency">The line's frequency key: a position callsign, "" for the student's side, null when untagged.</param>
    /// <param name="studentPositionKey">The scenario's student position callsign, or null when none is known.</param>
    /// <returns>True when the line may play a cue.</returns>
    public static bool IsHeard(bool soloSession, string? frequency, string? studentPositionKey) =>
        !soloSession || IsOnTheStudentsFrequency(frequency, studentPositionKey);
}
