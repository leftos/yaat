namespace Yaat.Sim.Speech;

/// <summary>
/// "One zero zero zero" said as four digit words. A controller says 1,000 ft as "one thousand" (7110.65 2-4-17), and the
/// speech models write "one zero thousand" this way, so an altitude slot reads it as 10,000 while a squawk, a speed or a
/// callsign keeps 1000. Digits alone cannot tell it from "one thousand", so the four words travel through the mapper as
/// <see cref="Token"/> until the slot that takes them is known.
/// </summary>
internal static class SpokenTenThousand
{
    /// <summary>The marked token. The mark is no letter or digit, so every re-tokenizer still reads one "1000".</summary>
    public const string Token = "1000*";

    private const string Digits = "1000";
    private const string Feet = "10000";
    private static readonly string[] Words = ["one", "zero", "zero", "zero"];

    /// <summary>The rule captures that hold an altitude in feet.</summary>
    private static readonly HashSet<string> AltitudeCaptureNames = new(StringComparer.OrdinalIgnoreCase) { "alt", "floor", "ceiling" };

    /// <summary>Whether the number run of <paramref name="length"/> words at <paramref name="start"/> is exactly the four words.</summary>
    public static bool IsSaidAt(List<string> words, int start, int length) =>
        (length == Words.Length) && words.GetRange(start, length).SequenceEqual(Words, StringComparer.OrdinalIgnoreCase);

    /// <summary>The token as digits, for everything that is not an altitude.</summary>
    public static string Plain(string token) => (token == Token) ? Digits : token;

    /// <summary>The token as an altitude in feet.</summary>
    public static string Altitude(string token) => (token == Token) ? Feet : token;

    /// <summary>The tokens as the text a user reads.</summary>
    public static string Join(IEnumerable<string> tokens) => string.Join(' ', tokens.Select(Plain));

    /// <summary>The value a rule's capture takes from the token.</summary>
    public static string Capture(string captureName, string token) => AltitudeCaptureNames.Contains(captureName) ? Altitude(token) : Plain(token);

    /// <summary>
    /// Marks the tokens of a command text whose numbers were already digits, from the transmission it was cut from. The
    /// command text is that transmission without one run of words, the callsign, so its tokens pair up with the transmission's
    /// from both ends. A command text that does not pair up is returned as it is.
    /// </summary>
    /// <param name="tokens">The normalized tokens of the command text.</param>
    /// <param name="spokenText">The transmission as transcribed, or null when the command text is it.</param>
    /// <returns>The tokens, each "1000" that was said as the four words replaced by <see cref="Token"/>.</returns>
    public static List<string> Restore(List<string> tokens, string? spokenText)
    {
        if (spokenText is null)
        {
            return tokens;
        }

        List<string> spoken = AtcNumberParser.NormalizeTokens(spokenText);
        int removed = spoken.Count - tokens.Count;
        if (removed < 0)
        {
            return tokens;
        }

        int head = tokens.TakeWhile((token, i) => IsSame(token, spoken[i])).Count();
        int tail = tokens.AsEnumerable().Reverse().TakeWhile((token, i) => IsSame(token, spoken[^(i + 1)])).Count();
        if (head + tail < tokens.Count)
        {
            return tokens;
        }

        // A tail that covers the whole command means the callsign came first; otherwise the head runs up to the callsign.
        int cut = (tail == tokens.Count) ? 0 : head;
        return [.. tokens.Select((token, i) => (spoken[(i < cut) ? i : (i + removed)] == Token) ? Token : token)];
    }

    private static bool IsSame(string token, string spoken) => string.Equals(Plain(token), Plain(spoken), StringComparison.OrdinalIgnoreCase);
}
