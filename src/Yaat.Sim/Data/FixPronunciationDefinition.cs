using System.Text.Json.Serialization;

namespace Yaat.Sim.Data;

/// <summary>
/// Author-facing JSON shape for a single fix pronunciation hint. Each entry names a fix (by its
/// canonical name or any alias the navdb knows) and lists one or more phonetic spellings of how it is said.
///
/// Example: <c>{"fix": "SYRAH", "pronunciations": ["see rah"]}</c> — a controller saying "see rah" means
/// SYRAH, and a pilot reading the fix back says "see rah".
///
/// The optional <c>displayName</c> marks an entry as a genuine human-readable name (e.g. a visual
/// reporting point: <c>{"fix": "VPCBT", "pronunciations": ["Lake Chabot"], "displayName": "Lake Chabot"}</c>)
/// rather than a pure phonetic spelling hint. Only entries with a <c>displayName</c> surface in
/// operator-facing terminal text — phonetic-only entries like SYRAH stay hidden from the display,
/// so "see rah" never leaks into a command readback. Display names may also differ from
/// pronunciations: <c>VPCOL</c> displays the corrected "Oakland Coliseum" while its pronunciations
/// retain the common misspelling for STT robustness.
/// </summary>
public sealed class FixPronunciationDefinition
{
    [JsonPropertyName("fix")]
    public string Fix { get; set; } = "";

    [JsonPropertyName("pronunciations")]
    public List<string> Pronunciations { get; set; } = [];

    [JsonPropertyName("displayName")]
    public string? DisplayName { get; set; }

    /// <summary>
    /// True for an entry <c>tools/generate-speech-lexicon.py apply</c> wrote from a model proposal. Its one-word forms stay
    /// TTS and speech-to-text context forms but are not transcript collapse patterns; its multi-word forms collapse as usual.
    /// </summary>
    [JsonPropertyName("generated")]
    public bool Generated { get; set; }
}
