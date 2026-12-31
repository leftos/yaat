using Yaat.Sim.Commands;

namespace Yaat.Sim.Speech;

/// <summary>
/// The frequency transfers (FAA 7110.65 2-1-17.b and .e): "contact" and "monitor" with a facility, its name and a frequency.
/// A frequency decides when one is said (<c>CT 120.2</c>), else a facility with its name is the radio name
/// (<c>CT HAYWARD TOWER</c>) and a facility alone is the word that means the aircraft's own airport (<c>CT TWR</c>).
/// </summary>
/// <remarks>Nothing here is a static field: <see cref="All"/> is built before a field of another part of the class is set.</remarks>
public static partial class PhraseologyRules
{
    private static List<PhraseologyRule> ContactRules()
    {
        (string Noun, string Word)[] facilities = [("tower", "TWR"), ("ground", "GND"), ("departure", "DEP"), ("approach", "APP"), ("center", "CTR")];
        var rules = new List<PhraseologyRule>();
        foreach ((string noun, string word) in facilities)
        {
            rules.AddRange(Transfer([noun], word));
            rules.AddRange(Transfer(["{site}", noun], "{site} " + noun));
            rules.AddRange(Transfer(["{site}", "{site2}", noun], "{site} {site2} " + noun));
        }

        rules.AddRange(Transfer(["the?", "other?", "ground"], "GND"));
        return rules;
    }

    /// <summary>The rows of one facility phrase, with and without a frequency after it.</summary>
    private static IEnumerable<PhraseologyRule> Transfer(string[] facility, string target) =>
        [.. BothVerbs(facility, target, FinishFacility), .. BothVerbs([.. facility, "on?", "{frequency...}"], "{frequency}", FinishFrequency)];

    private static PhraseologyRule[] BothVerbs(string[] words, string target, Func<string, string?> finish) =>
        [
            TransferRow(["contact", .. words], "CT " + target, CanonicalCommandType.Contact, finish),
            TransferRow(["monitor", .. words], "MON " + target, CanonicalCommandType.Monitor, finish),
        ];

    private static PhraseologyRule TransferRow(string[] pattern, string output, CanonicalCommandType type, Func<string, string?> finish) =>
        new(pattern, output, type, SttOnly: true) { StartsAt = IsTransferAt, FinishOutput = finish };

    /// <summary>
    /// The filled transfer in capitals; null when what was taken for a facility's name is an ordinary word ("contact the tower").
    /// </summary>
    private static string? FinishFacility(string filled)
    {
        string[] parts = filled.Split(' ');
        return ((parts.Length == 2) || parts[1..^1].All(IsPlaceName)) ? filled.ToUpperInvariant() : null;
    }

    /// <summary>The filled transfer with its frequency as digits; null when the words after the facility are none.</summary>
    private static string? FinishFrequency(string filled)
    {
        string[] parts = filled.Split(' ');
        return FrequencySaid(parts[1..]) is { } mhz ? $"{parts[0]} {mhz}" : null;
    }

    private static bool IsPlaceName(string word) =>
        (word.Length >= 2)
        && word.All(char.IsAsciiLetter)
        && !(
            word.ToLowerInvariant()
            is "the"
                or "other"
                or "me"
                or "us"
                or "them"
                or "your"
                or "my"
                or "on"
                or "in"
                or "at"
                or "to"
                or "with"
                or "by"
                or "for"
                or "of"
                or "and"
                or "or"
                or "then"
                or "when"
                or "frequency"
        )
        && !IsFacilityNoun(word);

    private static bool IsFacilityNoun(string word) => word.ToLowerInvariant() is "tower" or "ground" or "departure" or "approach" or "center";

    /// <summary>
    /// How many tokens a capture that ends its pattern takes from <paramref name="start"/>: all that are left, or those before
    /// a transfer to a facility, which is an instruction of its own ("taxi via alfa charlie, contact ground"). The words a
    /// "say again all after ..." quotes are never an instruction.
    /// </summary>
    /// <param name="captureName">The capture's name.</param>
    /// <param name="tokens">The transcript's tokens.</param>
    /// <param name="start">The capture's first token.</param>
    /// <returns>The number of tokens, at least one.</returns>
    internal static int TrailingCaptureLength(string captureName, List<string> tokens, int start)
    {
        if (captureName == "rest")
        {
            return tokens.Count - start;
        }

        if (captureName == "frequency")
        {
            return Math.Max(1, FrequencyWords(tokens, start).Length);
        }

        int end = tokens.FindIndex(start + 1, token => token.ToLowerInvariant() is "contact" or "monitor");
        if ((end < 0) || !tokens.Skip(end + 1).Take(3).Any(IsFacilityNoun))
        {
            return tokens.Count - start;
        }

        while ((end > start + 1) && (tokens[end - 1].ToLowerInvariant() is "and" or "then" or "also"))
        {
            end--;
        }

        return end - start;
    }
}
