using Yaat.Sim.Commands;

namespace Yaat.Sim.Speech;

/// <summary>
/// Rewrites phrases the speech models mishear or split ("squawk v f r", "cleared r nav", "hinder left down wind") into the
/// words <see cref="PhraseologyRules"/> knows, so no rule needs a misheard twin. Runs in
/// <see cref="PhraseologyMapper.MapWithTrace"/> once the callsign and the condition prefix are gone, on normalized tokens.
/// </summary>
/// <remarks>
/// Every row says where it applies, because most of these words are right somewhere else ("report down wind", "clear of the
/// runway"). "In the right downwind, cleared to land" says where the aircraft is, so "in the" is taken for "enter" before a base
/// alone. Rows run in table order and each sees what the rows above it wrote.
/// </remarks>
internal static class SpokenPhraseRepair
{
    /// <summary>Whether a row applies to the heard words at tokens [start, end).</summary>
    private delegate bool Place(IReadOnlyList<string> tokens, int start, int end);

    private sealed record Row(string Heard, string Becomes, Place Applies)
    {
        public string[] HeardWords { get; } = Heard.Split(' ');
        public string[] NewWords { get; } = Becomes.Split(' ');
    }

    private static readonly string[] EntryLegs =
    [
        "left downwind",
        "right downwind",
        "left crosswind",
        "right crosswind",
        "left upwind",
        "right upwind",
        "left base",
        "right base",
    ];

    private static readonly string[] ClearedForWords = ["the approach", "approach", "low approach", "the option", "touch and go", "stop and go"];

    private static readonly Place Anywhere = (_, _, _) => true;
    private static readonly Place AtEnd = (tokens, _, end) => end == tokens.Count;
    private static readonly Place BeforeNumber = (tokens, _, end) => (end < tokens.Count) && char.IsAsciiDigit(tokens[end][0]);

    // The runway leads a pattern entry (7110.65 3-10-4), so the command's own words start after it.
    private static readonly Place AtStart = (tokens, start, _) =>
        (start == 0) || ((start == 2) && IsWord(tokens[0], "runway") && char.IsAsciiDigit(tokens[1][0]));

    private static readonly Place InPatternLeg = Any(After("left", "right", "enter", "extend", "turn"), Before("enter", "extend", "make", "turn"));

    private static readonly Place BesidePushDirection = After("face", "facing", "tail");

    private static readonly Row[] Rows =
    [
        new("r nav", "rnav", Anywhere),
        new("r av", "rnav", Anywhere),
        new("v f r", "vfr", Anywhere),
        new("stand by", "standby", After("squawk")),
        new("down wind", "downwind", InPatternLeg),
        new("cross wind", "crosswind", InPatternLeg),
        new("up wind", "upwind", InPatternLeg),
        new("in the", "enter", All(AtStart, Before("left base", "right base"))),
        new("into", "enter", All(AtStart, Before(EntryLegs))),
        new("hinder", "enter", Before(EntryLegs)),
        new("clear for", "cleared for", Before([.. ClearedForWords, .. ApproachTypes()])),
        new("cancel takeoff clear", "cancel takeoff clearance", Not(Before(ClearanceWords()))),
        new("push back", "pushback", Any(AtEnd, Before("face", "facing", "tail", "approved", "onto"))),
        new("push", "pushback", Before("onto")),
        new("hitting", "heading", All(After("turn left", "turn right", "fly"), BeforeNumber)),
        new("north east", "northeast", BesidePushDirection),
        new("south east", "southeast", BesidePushDirection),
        new("south west", "southwest", BesidePushDirection),
        new("north west", "northwest", BesidePushDirection),
    ];

    /// <summary>The tokens with every row of the table applied.</summary>
    /// <param name="tokens">Normalized command tokens, the callsign and any condition prefix removed.</param>
    /// <returns>A new list when a row applied; the input is not modified.</returns>
    public static List<string> Apply(List<string> tokens)
    {
        foreach (Row row in Rows)
        {
            tokens = ApplyRow(row, tokens);
        }
        return tokens;
    }

    private static List<string> ApplyRow(Row row, List<string> tokens)
    {
        List<string>? result = null;
        int copied = 0;
        int i = 0;
        while (i < tokens.Count)
        {
            int end = i + row.HeardWords.Length;
            if (!StandsAt(tokens, i, row.HeardWords) || !row.Applies(tokens, i, end))
            {
                i++;
                continue;
            }

            result ??= [];
            result.AddRange(tokens.GetRange(copied, i - copied));
            result.AddRange(row.NewWords);
            copied = end;
            i = end;
        }

        result?.AddRange(tokens.GetRange(copied, tokens.Count - copied));
        return result ?? tokens;
    }

    /// <summary>The approach types a clearance rule names after "cleared" ("ils", "visual", "straight" of "straight in").</summary>
    private static IEnumerable<string> ApproachTypes() =>
        PhraseologyRules
            .All.Where(rule =>
                rule.Type
                    is CanonicalCommandType.ClearedApproach
                        or CanonicalCommandType.ClearedApproachStraightIn
                        or CanonicalCommandType.ClearedVisualApproach
            )
            .SelectMany(rule => WordsAfterCleared(rule.Pattern))
            .Where(word => word != "for")
            .Distinct();

    /// <summary>The words that go on with a clearance after "clear" or "cleared", and "of" ("clear of the runway").</summary>
    private static string[] ClearanceWords() => [.. PhraseologyRules.All.SelectMany(rule => WordsAfterCleared(rule.Pattern)).Append("of").Distinct()];

    private static IEnumerable<string> WordsAfterCleared(string[] pattern) =>
        pattern.Zip(pattern.Skip(1)).Where(pair => (pair.First is "clear" or "cleared") && !pair.Second.StartsWith('{')).Select(pair => pair.Second);

    private static Place After(params string[] phrases)
    {
        string[][] words = Split(phrases);
        return (tokens, start, _) => words.Any(phrase => StandsAt(tokens, start - phrase.Length, phrase));
    }

    private static Place Before(params string[] phrases)
    {
        string[][] words = Split(phrases);
        return (tokens, _, end) => words.Any(phrase => StandsAt(tokens, end, phrase));
    }

    private static Place Any(params Place[] places) => (tokens, start, end) => places.Any(place => place(tokens, start, end));

    private static Place All(params Place[] places) => (tokens, start, end) => places.All(place => place(tokens, start, end));

    private static Place Not(Place place) => (tokens, start, end) => !place(tokens, start, end);

    private static string[][] Split(string[] phrases) => [.. phrases.Select(phrase => phrase.Split(' '))];

    private static bool StandsAt(IReadOnlyList<string> tokens, int start, string[] words) =>
        (start >= 0) && (start + words.Length <= tokens.Count) && !words.Where((word, i) => !IsWord(tokens[start + i], word)).Any();

    private static bool IsWord(string token, string word) => string.Equals(token, word, StringComparison.OrdinalIgnoreCase);
}
