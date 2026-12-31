using static Yaat.Sim.Commands.CanonicalCommandType;

namespace Yaat.Sim.Speech;

/// <summary>
/// Ground wordings heard on frequency beside the taxi and pushback rows: a push approved onto a taxiway with the way to face,
/// and the route of a taxi that waits for traffic.
/// </summary>
public static partial class PhraseologyRules
{
    /// <summary>"Push onto alfa approved, face southwest": the approval stands between the taxiway and the direction.</summary>
    private static PhraseologyRule[] PushApprovedFacingRules() =>
        [
            new(["pushback", "onto", "{taxiway}", "approved", "face", "{cardinal}"], "PUSH {taxiway} FACE {cardinal}", Pushback, SttOnly: true),
            new(["pushback", "onto", "{taxiway}", "approved", "facing", "{cardinal}"], "PUSH {taxiway} FACE {cardinal}", Pushback, SttOnly: true),
            new(["pushback", "onto", "{taxiway}", "approved", "tail", "{cardinal}"], "PUSH {taxiway} TAIL {cardinal}", Pushback, SttOnly: true),
        ];

    /// <summary>
    /// Whether a word can be a taxiway of a route: a letter or two with an optional number, and no short word of English.
    /// </summary>
    /// <param name="word">The token.</param>
    /// <returns>True when it can.</returns>
    internal static bool IsTaxiwayInPath(string word) =>
        char.IsAsciiLetter(word[0])
        && (word.TrimEnd('0', '1', '2', '3', '4', '5', '6', '7', '8', '9') is { Length: 1 or 2 } letters)
        && letters.All(char.IsAsciiLetter)
        && !(letters.ToLowerInvariant() is "to" or "of" or "on" or "at" or "in" or "by");
}
