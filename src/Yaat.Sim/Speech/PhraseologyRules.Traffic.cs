using static Yaat.Sim.Commands.CanonicalCommandType;

namespace Yaat.Sim.Speech;

/// <summary>
/// Wordings about traffic and about the ground, heard on frequency beside the main rows: a push approved onto a taxiway with the
/// way to face, the route of a taxi that waits for traffic, and traffic to keep off a wing.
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
    /// "Keep traffic off your left wing", with the traffic named or not. All are heard only: the readback has its own words.
    /// </summary>
    private static PhraseologyRule[] KeepOffWingRules() => [.. KeepOffWingRules("left", "KEEP L"), .. KeepOffWingRules("right", "KEEP R")];

    private static PhraseologyRule[] KeepOffWingRules(string side, string command) =>
        [
            KeepOffWing(["keep", "the?", "that?", "traffic", "off", "your", side, "wing?"], command),
            KeepOffWing(["keep", "the?", "that?", "traffic", "to", "your", side, "wing?"], command),
            KeepOffWing(["keep", "the?", "{callsign}", "heavy?", "super?", "off", "your", side, "wing?"], command + " {callsign}") with
            {
                FinishOutput = RefuseBareTypeNumber,
            },
        ];

    /// <summary>A type said as a bare number ("keep the one seventy two off your left wing") names no callsign.</summary>
    private static string? RefuseBareTypeNumber(string output) => output[(output.LastIndexOf(' ') + 1)..].All(char.IsAsciiDigit) ? null : output;

    private static PhraseologyRule KeepOffWing(string[] pattern, string canonical) =>
        new(pattern, canonical, KeepTrafficOffWing, SttOnly: true) { StartsAt = IsNoTrafficPositionAfterSide };

    /// <summary>
    /// False when the side word goes on to place traffic ("off your left three miles", "off your left and slightly behind"),
    /// which is a traffic advisory and no order to keep it off a wing.
    /// </summary>
    private static bool IsNoTrafficPositionAfterSide(IReadOnlyList<string> tokens, int start)
    {
        int next = start + 1;
        while ((next < tokens.Count) && (tokens[next - 1] is not ("left" or "right")))
        {
            next++;
        }

        while ((next < tokens.Count) && (tokens[next] is "and" or "slightly"))
        {
            next++;
        }

        return (next >= tokens.Count) || !(char.IsAsciiDigit(tokens[next][0]) || (tokens[next] == "behind"));
    }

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
