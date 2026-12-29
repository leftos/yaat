using System.Text.RegularExpressions;

namespace Yaat.Sim.Commands;

public static partial class CommandSchemeParser
{
    /// <summary>
    /// Where an alias stands: its part of the line (between <c>;</c>), whether that is the first one, and its piece of the part
    /// (between <c>,</c>; a part that opens with a free-text verb is one piece).
    /// </summary>
    /// <param name="Part">The text of the part.</param>
    /// <param name="IsFirst">Whether no other part stands ahead of it.</param>
    /// <param name="Piece">The words of the piece the alias stands in.</param>
    /// <param name="Ahead">How many of those words stand ahead of the one holding the alias.</param>
    private readonly record struct AliasPlace(string Part, bool IsFirst, string[] Piece, int Ahead);

    /// <summary>
    /// <paramref name="text"/> with the separators that divide it into parts written as <c>;</c> and <c>,</c>: THEN and AND, and
    /// the comma ahead of a condition. The words of a free-text verb are no condition, so a part that opens with one keeps its
    /// commas. A note or message line has no parts and comes back as it is.
    /// </summary>
    internal static string SeparateParts(string text, CommandScheme scheme) =>
        IsNoteLine(text) ? text : string.Join(';', NormalizeSeparatorAliases(text).Split(';').Select(part => PromoteCommas(part, scheme)));

    /// <summary><paramref name="part"/> with each comma ahead of a condition written as <c>;</c>, up to a part that is free text.</summary>
    private static string PromoteCommas(string part, CommandScheme scheme)
    {
        var promoted = new System.Text.StringBuilder(part.Length);
        string rest = part;
        while (!IsFreeText(WordsOf(rest), scheme) && (FirstCommaBeforeACondition(rest) is { } comma))
        {
            promoted.Append(rest, 0, comma.Index).Append(';');
            rest = rest[(comma.Index + comma.Length)..];
        }

        return promoted.Append(rest).ToString();
    }

    private static Match? FirstCommaBeforeACondition(string text)
    {
        Match condition = CommaBeforeCondition().Match(text);
        Match giveWay = CommaBeforeGiveWayCondition.Match(text);
        if (condition.Success && giveWay.Success)
        {
            return (condition.Index < giveWay.Index) ? condition : giveWay;
        }

        return condition.Success ? condition : (giveWay.Success ? giveWay : null);
    }

    /// <summary>
    /// Whether the alias at <paramref name="index"/> of <paramref name="line"/> is picked when its part runs rather than when the
    /// line is sent: a flown-route alias in a part behind another, or in a first part that a condition or a WAIT holds. The fix of
    /// a condition, of a WAIT or of a speed's limit is what the part waits for, so it is picked on sending, as is
    /// <c>&amp;nav0</c>, which never names a fix.
    /// </summary>
    /// <param name="line">The line, its parts separated (<see cref="SeparateParts"/>).</param>
    /// <param name="index">Where the alias starts.</param>
    /// <param name="alias">The alias, filed when it stands in a takeoff clearance (<see cref="IsInTakeoffClearance"/>).</param>
    /// <param name="scheme">The command scheme the line is written in.</param>
    internal static bool StaysForItsPart(string line, int index, RouteFixAlias alias, CommandScheme scheme)
    {
        if (alias.IsFiled || (alias.Position == 0) || IsNoteLine(line))
        {
            return false;
        }

        AliasPlace place = PlaceOf(line, index, scheme);
        if (IsFixOfACondition(place, scheme))
        {
            return false;
        }

        return (!place.IsFirst) || IsHeldPart(place.Part, scheme);
    }

    /// <summary>
    /// Whether the alias at <paramref name="index"/> of <paramref name="line"/> belongs to a takeoff clearance: a CTO or CTOPP
    /// piece, or a piece beside one in the same part.
    /// </summary>
    internal static bool IsInTakeoffClearance(string line, int index, CommandScheme scheme) =>
        (!IsNoteLine(line)) && PiecesOf(PlaceOf(line, index, scheme).Part, scheme).Any(piece => IsTakeoffVerb(VerbOf(piece, scheme), scheme));

    /// <summary>
    /// Whether the alias at <paramref name="index"/> of <paramref name="line"/> is what a condition, a WAIT or a speed's limit waits
    /// for.
    /// </summary>
    internal static bool IsFixOfACondition(string line, int index, CommandScheme scheme) =>
        (!IsNoteLine(line)) && IsFixOfACondition(PlaceOf(line, index, scheme), scheme);

    private static AliasPlace PlaceOf(string line, int index, CommandScheme scheme)
    {
        int partStart = line.LastIndexOf(';', index) + 1;
        int partEnd = line.IndexOf(';', index);
        string part = line[partStart..((partEnd < 0) ? line.Length : partEnd)];
        bool isFirst = line.AsSpan(0, partStart).Trim("; \t").IsEmpty;

        int at = index - partStart;
        int pieceStart = IsFreeText(WordsOf(part), scheme) ? 0 : (part.LastIndexOf(',', at) + 1);
        int pieceEnd = IsFreeText(WordsOf(part), scheme) ? -1 : part.IndexOf(',', at);
        string[] piece = WordsOf(part[pieceStart..((pieceEnd < 0) ? part.Length : pieceEnd)]);

        // The alias may stand inside its word (DCTF &nav2/050), so a word is ahead only when space parts it from the alias.
        string before = part[pieceStart..at];
        int ahead = WordsOf(before).Length - (((before.Length > 0) && !char.IsWhiteSpace(before[^1])) ? 1 : 0);
        return new AliasPlace(part, isFirst, piece, ahead);
    }

    private static string[] WordsOf(string text) => text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);

    /// <summary>The pieces of a part, each as its words: one for a part that opens with a free-text verb, whose commas are text.</summary>
    private static IEnumerable<string[]> PiecesOf(string part, CommandScheme scheme) =>
        IsFreeText(WordsOf(part), scheme) ? [WordsOf(part)] : part.Split(',').Select(WordsOf);

    /// <summary>Whether the line is one note or message, whose words are no conditions and whose separators part nothing.</summary>
    private static bool IsNoteLine(string line)
    {
        string[] words = WordsOf(line);
        int first = IsActingAs(words, 0) ? 2 : 0;
        return (words.Length > first) && (words[first].ToUpperInvariant() is "NOTE" or "FLAG" or "REMARKS" or "REM" or "RDTXT");
    }

    private static bool IsActingAs(string[] words, int at) => words[at].Equals("AS", StringComparison.OrdinalIgnoreCase);

    /// <summary>Where a piece's command verb stands, past AS, its conditions and its waits; its length when it has none.</summary>
    private static int VerbIndexOf(string[] words, CommandScheme scheme)
    {
        int at = 0;
        while ((at < words.Length) && (PrefixLengthAt(words, at, scheme) is > 0 and int length))
        {
            at += length;
        }

        return Math.Min(at, words.Length);
    }

    /// <summary>How many words the prefix at <paramref name="at"/> takes, its own included; 0 when a command starts there.</summary>
    private static int PrefixLengthAt(string[] words, int at, CommandScheme scheme)
    {
        if (IsWaitWord(words[at], scheme))
        {
            bool spacedMiles = (words.Length > at + 2) && words[at + 2].Equals("NM", StringComparison.OrdinalIgnoreCase);
            return spacedMiles ? 3 : 2;
        }

        return IsActingAs(words, at) ? 2 : ((TransparentPrefixArgCount(words[at]) + 1) ?? 0);
    }

    private static string? VerbOf(string[] words, CommandScheme scheme)
    {
        int at = VerbIndexOf(words, scheme);
        return (at < words.Length) ? words[at] : null;
    }

    private static bool IsFreeText(string[] words, CommandScheme scheme) => VerbOf(words, scheme) is { } verb && IsFreeTextArgVerb(verb);

    private static bool IsWaitWord(string word, CommandScheme scheme) =>
        (word.ToUpperInvariant() is "WAIT" or "WAITD" or "DELAY")
        || IsSchemeAlias(word, GetAliases(scheme, CanonicalCommandType.Wait))
        || IsSchemeAlias(word, GetAliases(scheme, CanonicalCommandType.WaitDistance));

    /// <summary>Whether <paramref name="verb"/> clears for takeoff, the merged forms the registry does not list included.</summary>
    private static bool IsTakeoffVerb(string? verb, CommandScheme scheme) =>
        (verb is not null)
        && (
            (verb.ToUpperInvariant() is "CTOMRT" or "CTOMLT" or "CTORH")
            || IsSchemeAlias(verb, GetAliases(scheme, CanonicalCommandType.ClearedForTakeoff))
            || IsSchemeAlias(verb, GetAliases(scheme, CanonicalCommandType.ClearedTakeoffPresent))
        );

    /// <summary>
    /// Whether the alias is what a condition, a WAIT or a speed's limit names, by the words ahead of it. Words inside a message
    /// (<c>SAY hold at &amp;nav1</c>) are no conditions.
    /// </summary>
    private static bool IsFixOfACondition(AliasPlace place, CommandScheme scheme)
    {
        if ((place.Ahead == 0) || (IsFreeText(place.Piece, scheme) && (VerbIndexOf(place.Piece, scheme) < place.Ahead)))
        {
            return false;
        }

        ReadOnlySpan<string> ahead = place.Piece.AsSpan(0, place.Ahead);
        return ahead[^1].ToUpperInvariant() switch
        {
            "UNTIL" => true,
            "AT" => !NamesApproachFix(ahead, scheme),
            _ => IsWaitWord(ahead[^1], scheme) || IsSpeedLimit(ahead, scheme),
        };
    }

    /// <summary>Whether the words end in an approach clearance's own <c>AT</c> (<c>CAPP AT SUNOL I28R</c>), which is no condition.</summary>
    private static bool NamesApproachFix(ReadOnlySpan<string> ahead, CommandScheme scheme) =>
        (ahead.Length > 1)
        && (
            IsSchemeAlias(ahead[^2], GetAliases(scheme, CanonicalCommandType.ClearedApproach))
            || IsSchemeAlias(ahead[^2], GetAliases(scheme, CanonicalCommandType.ClearedApproachForce))
        );

    /// <summary>Whether the words end in a speed assignment (<c>SPD 210 SUNOL</c>), and not in the speed of a descend via.</summary>
    private static bool IsSpeedLimit(ReadOnlySpan<string> ahead, CommandScheme scheme) =>
        (ahead.Length > 1)
        && IsSpeedToken(ahead[^1])
        && IsSchemeAlias(ahead[^2], GetAliases(scheme, CanonicalCommandType.Speed))
        && !((ahead.Length > 2) && IsSchemeAlias(ahead[^3], GetAliases(scheme, CanonicalCommandType.DescendVia)));

    /// <summary>Whether a first part waits: a condition leads it, or one of its pieces holds a WAIT outside a message.</summary>
    private static bool IsHeldPart(string part, CommandScheme scheme)
    {
        string[] words = WordsOf(part);
        string[] instruction = IsActingAs(words, 0) ? words[2..] : words;
        string led = string.Join(' ', instruction);
        return IsConditionLedBlock(led)
            || led.StartsWith("ONH ", StringComparison.OrdinalIgnoreCase)
            || PiecesOf(part, scheme).Any(piece => HoldsWait(piece, scheme));
    }

    /// <summary>
    /// Whether a piece holds a WAIT: ahead of its verb, or behind it with the number it counts, so that the words of a strip
    /// annotation (<c>AN 3 wait for &amp;nav1</c>) are none.
    /// </summary>
    private static bool HoldsWait(string[] piece, CommandScheme scheme)
    {
        int verb = VerbIndexOf(piece, scheme);
        return piece.Take(verb).Any(word => IsWaitWord(word, scheme))
            || (!IsFreeText(piece, scheme) && piece.Skip(verb).Zip(piece.Skip(verb + 1)).Any(pair => IsCountedWait(pair.First, pair.Second, scheme)));
    }

    private static bool IsCountedWait(string word, string argument, CommandScheme scheme) =>
        IsWaitWord(word, scheme) && (char.IsAsciiDigit(argument[0]) || (argument[0] == '.'));
}
