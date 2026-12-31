using System.Text.RegularExpressions;

namespace Yaat.Sim.Speech;

/// <summary>
/// What tells a frequency transfer from other uses of "contact" and "monitor" ("radar contact", "cleared contact approach",
/// "stand by to contact tower", "when airborne contact departure"), and how the frequency after the facility is read.
/// </summary>
public static partial class PhraseologyRules
{
    /// <summary>How far before the verb a word that makes the transfer conditional is looked for.</summary>
    private const int ConditionReach = 6;

    /// <summary>
    /// Whether the "contact" or "monitor" at <paramref name="start"/> sends the pilot to another frequency now. It does not when a
    /// frequency was said that cannot be read: the facility word would then send the pilot somewhere else than was said.
    /// </summary>
    private static bool IsTransferAt(IReadOnlyList<string> tokens, int start) =>
        (Word(tokens, start) is "contact" or "monitor")
        && !(Word(tokens, start - 1) is "radar" or "visual" or "lost" or "negative" or "in")
        && !IsContactApproach(tokens, start)
        && !IsWithheld(tokens, start)
        && !IsConditional(tokens, start)
        && !IsFrequencyUnreadable(tokens, start);

    /// <summary>The token in lower case; empty before the first and after the last.</summary>
    private static string Word(IReadOnlyList<string> tokens, int index) =>
        ((index >= 0) && (index < tokens.Count)) ? tokens[index].ToLowerInvariant() : "";

    /// <summary>The contact approach (7110.65 7-4-7), an approach clearance or the talk about one: "cleared for the contact approach".</summary>
    private static bool IsContactApproach(IReadOnlyList<string> tokens, int start)
    {
        if (Word(tokens, start + 1) != "approach")
        {
            return false;
        }

        int before = start - 1;
        while (Word(tokens, before) is "for" or "a" or "an" or "the")
        {
            before--;
        }

        return Word(tokens, before) is "clear" or "cleared" or "unable" or "negative" or "request" or "requesting" or "expect";
    }

    /// <summary>A transfer the pilot is told not to make, or not yet: "do not contact tower", "stand by to contact tower".</summary>
    private static bool IsWithheld(IReadOnlyList<string> tokens, int start)
    {
        int before = start - 1;
        while (Word(tokens, before) is "to" or "you" or "can" or "be" or "yet")
        {
            before--;
        }

        return Word(tokens, before) switch
        {
            "not" or "dont" or "standby" or "expect" or "unable" => true,
            // The tokenizer splits "don't" at its apostrophe.
            "t" => Word(tokens, before - 1) == "don",
            "by" => Word(tokens, before - 1) == "stand",
            _ => false,
        };
    }

    /// <summary>
    /// A transfer for later: "when airborne contact departure". "When able" and "if able" leave the time to the pilot and are one
    /// now, and "until" delays it only in "until advised" and "until further advised": "maintain two thousand until established"
    /// ends the altitude, not the wait for the tower.
    /// </summary>
    private static bool IsConditional(IReadOnlyList<string> tokens, int start)
    {
        for (int i = start - ConditionReach; i < start; i++)
        {
            string word = Word(tokens, i);
            bool waits = word switch
            {
                "once" or "after" => true,
                "when" or "if" => Word(tokens, i + 1) != "able",
                "until" => Word(tokens, i + 1) is "advised" or "further",
                _ => false,
            };
            if (waits)
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsFrequencyUnreadable(IReadOnlyList<string> tokens, int start)
    {
        int noun = start + 1;
        while ((noun <= start + 3) && !IsFacilityNoun(Word(tokens, noun)))
        {
            noun++;
        }

        if (noun > start + 3)
        {
            return false;
        }

        string[] said = FrequencyWords(tokens, noun + ((Word(tokens, noun + 1) == "on") ? 2 : 1));
        if (!said.Any(word => word != "point"))
        {
            return false;
        }

        // 2-1-17.b lets the digits before the decimal go unsaid for a ground frequency in the 121 MHz band, and for no other.
        return (FrequencySaid(said) is null) || ((said[0] == "point") && (Word(tokens, noun) != "ground"));
    }

    /// <summary>The run of numbers and "point" at <paramref name="start"/>.</summary>
    private static string[] FrequencyWords(IReadOnlyList<string> tokens, int start) =>
        [.. tokens.Skip(start).Select(SpokenTenThousand.Plain).TakeWhile(word => (word == "point") || word.All(char.IsAsciiDigit))];

    /// <summary>
    /// The VHF frequency a run of words says, once or twice in a row: "120 point 2", or "1209" with "point" unsaid. "Point 7" alone
    /// is 121.7. Null when the words are none.
    /// </summary>
    private static string? FrequencySaid(string[] words)
    {
        string said = string.Concat(words.Select(word => (word == "point") ? "." : word));
        Match match = VhfFrequency().Match(said);
        return match.Success ? $"{(match.Groups["mhz"] is { Success: true } mhz ? mhz.Value : "121")}.{match.Groups["khz"].Value}" : null;
    }

    [GeneratedRegex(@"^(?:(?<mhz>11[89]|12[0-9]|13[0-6])\.?(?<khz>[0-9]{1,3})(?:\k<mhz>\.?\k<khz>)?|\.(?<khz>[0-9]{1,3})(?:\.\k<khz>)?)$")]
    private static partial Regex VhfFrequency();
}
