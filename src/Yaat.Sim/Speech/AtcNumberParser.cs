using System.Globalization;
using System.Text;

namespace Yaat.Sim.Speech;

/// <summary>
/// Converts between spoken ATC number forms and digit strings.
/// Used in two directions by the speech pipeline:
/// <list type="bullet">
///   <item>
///     <description>
///       <see cref="NormalizeDigits"/>: transcript → digit form, consumed by the phraseology rule engine.
///       E.g. "climb and maintain five thousand" → "climb and maintain 5000".
///     </description>
///   </item>
///   <item>
///     <description>
///       <see cref="FlightNumberToWords"/> / <see cref="AltitudeToWords"/>: digit → spoken form,
///       consumed by the Whisper <c>initial_prompt</c> seeder so transcription is primed for the
///       natural-English form pilots actually speak.
///     </description>
///   </item>
/// </list>
/// </summary>
/// <summary>Which English number word a token is, as classified by <see cref="AtcNumberParser.TryGetNumberWord"/>.</summary>
internal enum NumberWordKind
{
    /// <summary>A single-digit word ("three", "niner").</summary>
    Digit,

    /// <summary>A teen word ("sixteen").</summary>
    Teen,

    /// <summary>A tens word ("ninety").</summary>
    Tens,

    /// <summary>"Hundred".</summary>
    Hundred,

    /// <summary>"Thousand".</summary>
    Thousand,

    /// <summary>"Oh" or "o", a zero between number words.</summary>
    Oh,
}

public static class AtcNumberParser
{
    /// <summary>The longest digit run read as a number; nine digits always fit an <see cref="int"/>.</summary>
    private const int MaxNumericDigits = 9;

    /// <summary>A flight level has at most three digits (FL600 and below).</summary>
    private const int MaxFlightLevelDigits = 3;

    // ATC uses "niner", "tree", "fife" to disambiguate from "nine", "three", "five" on poor
    // radios. Whisper may transcribe either form, so we accept both. We deliberately do NOT add
    // every Whisper mistranscription (e.g. "diner" for "niner") here — the LLM callsign resolver
    // handles disambiguation for noisy transcripts instead.
    private static readonly Dictionary<string, int> DigitWords = new(StringComparer.OrdinalIgnoreCase)
    {
        ["zero"] = 0,
        ["one"] = 1,
        ["two"] = 2,
        ["three"] = 3,
        ["tree"] = 3,
        ["four"] = 4,
        ["five"] = 5,
        ["fife"] = 5,
        ["six"] = 6,
        ["seven"] = 7,
        ["eight"] = 8,
        ["nine"] = 9,
        ["niner"] = 9,
    };

    private static readonly Dictionary<string, int> TeenWords = new(StringComparer.OrdinalIgnoreCase)
    {
        ["ten"] = 10,
        ["eleven"] = 11,
        ["twelve"] = 12,
        ["thirteen"] = 13,
        ["fourteen"] = 14,
        ["fifteen"] = 15,
        ["sixteen"] = 16,
        ["seventeen"] = 17,
        ["eighteen"] = 18,
        ["nineteen"] = 19,
    };

    private static readonly Dictionary<string, int> TensWords = new(StringComparer.OrdinalIgnoreCase)
    {
        ["twenty"] = 20,
        ["thirty"] = 30,
        ["forty"] = 40,
        ["fifty"] = 50,
        ["sixty"] = 60,
        ["seventy"] = 70,
        ["eighty"] = 80,
        ["ninety"] = 90,
    };

    private static readonly string[] DigitToWord = ["zero", "one", "two", "three", "four", "five", "six", "seven", "eight", "nine"];

    // Cardinal-direction → letter form used by the canonical PUSH ... FACE C / TAIL C syntax.
    // Used by PhraseologyMapper for phrases like "pushback approved facing north" (→ PUSH FACE N).
    // Intercardinals (NE/SE/SW/NW) are out of scope because their spoken forms collide with
    // compass-point fix names and callsign telephonies — the rule mapper falls through to the
    // LLM for those cases.
    private static readonly Dictionary<string, string> CardinalToLetter = new(StringComparer.OrdinalIgnoreCase)
    {
        ["north"] = "N",
        ["south"] = "S",
        ["east"] = "E",
        ["west"] = "W",
    };

    /// <summary>
    /// Resolves a spoken cardinal direction ("north", "south", "east", "west") to its canonical
    /// single-letter form (N/S/E/W). Returns null for anything else so the caller can fail
    /// the rule match cleanly.
    /// </summary>
    public static string? TryResolveCardinalLetter(string word) => CardinalToLetter.TryGetValue(word, out string? letter) ? letter : null;

    /// <summary>
    /// Classify a single word as an English number word, over the same tables
    /// <see cref="NormalizeDigits"/> reads. <paramref name="value"/> is the number the word stands
    /// for (0-9, 10-19, 20-90, 100, 1000, or 0 for a spoken zero).
    /// </summary>
    internal static bool TryGetNumberWord(string word, out NumberWordKind kind, out int value)
    {
        if (DigitWords.TryGetValue(word, out value))
        {
            kind = NumberWordKind.Digit;
            return true;
        }
        if (TeenWords.TryGetValue(word, out value))
        {
            kind = NumberWordKind.Teen;
            return true;
        }
        if (TensWords.TryGetValue(word, out value))
        {
            kind = NumberWordKind.Tens;
            return true;
        }
        if (string.Equals(word, "hundred", StringComparison.OrdinalIgnoreCase))
        {
            kind = NumberWordKind.Hundred;
            value = 100;
            return true;
        }
        if (string.Equals(word, "thousand", StringComparison.OrdinalIgnoreCase))
        {
            kind = NumberWordKind.Thousand;
            value = 1000;
            return true;
        }
        if (string.Equals(word, "oh", StringComparison.OrdinalIgnoreCase) || string.Equals(word, "o", StringComparison.OrdinalIgnoreCase))
        {
            kind = NumberWordKind.Oh;
            value = 0;
            return true;
        }

        kind = default;
        value = 0;
        return false;
    }

    /// <summary>
    /// Scan a transcript and replace spoken number phrases with digit-form substrings.
    /// Non-number tokens are passed through unchanged. Lowercase output.
    /// </summary>
    public static string NormalizeDigits(string transcript)
    {
        if (string.IsNullOrWhiteSpace(transcript))
        {
            return transcript ?? "";
        }

        // Strip thousand-separator commas before tokenization. Whisper formats spoken numbers
        // using English conventions ("two thousand" → "2,000") when the model recognizes the word
        // but emits its numeric form. Without this pre-pass the tokenizer splits "2,000" into
        // ["2", "000"] and the rule engine's {alt} capture grabs only the first token, producing
        // "CM 2" instead of "CM 2000". Only commas that have a digit on BOTH sides are removed —
        // sentence punctuation ("hello, world") stays untouched.
        transcript = StripThousandSeparators(transcript);

        List<string> tokens = Tokenize(transcript);
        var output = new List<string>(tokens.Count);

        int i = 0;
        while (i < tokens.Count)
        {
            // "flight level N N N" → NNN00 (e.g. "flight level three five zero" → "35000")
            if (TryReadFlightLevel(tokens, i, out int flValue, out int flConsumed))
            {
                output.Add(flValue.ToString(CultureInfo.InvariantCulture));
                i += flConsumed;
                continue;
            }

            // Digit / compound number run
            if (TryReadNumberRun(tokens, i, out string? numberStr, out int numConsumed))
            {
                output.Add(numberStr);
                i += numConsumed;
                continue;
            }

            output.Add(tokens[i]);
            i++;
        }

        // Coalesce runs of length-1 digit tokens into a single multi-digit token. Whisper
        // frequently emits hyphenated per-digit strings for short codes — "Runway 3-0" tokenizes
        // to ["3", "0"], "2-8-Right" to ["2", "8", "right"], "squawk 1-2-0-0" to
        // ["1", "2", "0", "0"]. TryReadNumberRun above only recognizes spoken digit-words
        // ("three zero" → "30"), so already-digitized tokens fall through unchanged. Merging
        // strictly length-1 runs is unambiguous: multi-digit tokens like "30" are left alone,
        // and non-digit tokens break the run.
        output = MergeSingleDigitRuns(output);

        // Whisper's two/to homophone inside headings: "fly heading two seven zero" is heard as
        // "fly heading to 7-0", which after digit merging reads "heading to 70". Headings are
        // always three digits, so the split is unambiguous: "heading to <2-digit>" means the
        // "to" was the spoken digit "two" and belongs to the value; "heading to <3-digit>"
        // means the "to" was filler. Runs AFTER MergeSingleDigitRuns so the digit token is
        // already coalesced, and BEFORE runway collapse (which doesn't look at headings).
        output = RecoverHeadingTwoMishears(output);

        // Collapse split runway designators ("28", "right" → "28R") AFTER number normalization
        // so the canonical runway form is visible to both downstream consumers: the rule engine
        // (which needs "28R" to match {rwy} captures) and the LLM fallback (which sees this
        // string as the userPrompt and would otherwise have to guess that "28 right" means
        // "28R"). Lives behind PhraseologyMapper.CollapseRunwayDesignators because that's where
        // the IsDigitString helper is — the cross-file call is fine within Yaat.Sim.
        output = PhraseologyMapper.CollapseRunwayDesignators(output);

        return string.Join(' ', output);
    }

    private static List<string> RecoverHeadingTwoMishears(List<string> tokens)
    {
        var result = new List<string>(tokens.Count);
        int i = 0;
        while (i < tokens.Count)
        {
            bool isHeadingTo =
                (i + 2 < tokens.Count)
                && string.Equals(tokens[i], "heading", StringComparison.OrdinalIgnoreCase)
                && string.Equals(tokens[i + 1], "to", StringComparison.OrdinalIgnoreCase)
                && tokens[i + 2].All(char.IsDigit);
            if (isHeadingTo)
            {
                string digits = tokens[i + 2];
                if (digits.Length == 2)
                {
                    // "heading to 70" — the "to" was the spoken digit "two": heading 270.
                    result.Add(tokens[i]);
                    result.Add("2" + digits);
                    i += 3;
                    continue;
                }
                if (digits.Length == 3)
                {
                    // "heading to 070" — three digits are already a complete heading; drop the filler "to".
                    result.Add(tokens[i]);
                    result.Add(digits);
                    i += 3;
                    continue;
                }
            }

            result.Add(tokens[i]);
            i++;
        }
        return result;
    }

    private static List<string> MergeSingleDigitRuns(List<string> tokens)
    {
        var merged = new List<string>(tokens.Count);
        int i = 0;
        while (i < tokens.Count)
        {
            if (tokens[i].Length == 1 && char.IsDigit(tokens[i][0]))
            {
                var sb = new StringBuilder();
                while (i < tokens.Count && tokens[i].Length == 1 && char.IsDigit(tokens[i][0]))
                {
                    sb.Append(tokens[i]);
                    i++;
                }
                merged.Add(sb.ToString());
                continue;
            }
            merged.Add(tokens[i]);
            i++;
        }
        return merged;
    }

    /// <summary>
    /// Convert a flight number to its spoken ATC form, digit-by-digit.
    /// E.g. 123 → "one two three", 4500 → "four five zero zero".
    /// This is the unambiguous alternate form. For the natural pilot-speak form
    /// (pair-wise English cardinals), see <see cref="FlightNumberToPairedWords"/>.
    /// Used alongside the paired form to seed Whisper's <c>initial_prompt</c>.
    /// </summary>
    public static string FlightNumberToWords(int flightNumber)
    {
        if (flightNumber < 0)
        {
            return "";
        }
        string digits = flightNumber.ToString(CultureInfo.InvariantCulture);
        return string.Join(' ', digits.Select(c => DigitToWord[c - '0']));
    }

    /// <summary>
    /// Convert a flight number to its spoken ATC form, paired right-to-left.
    /// This is the natural form pilots use on the radio for airline flights:
    /// <list type="bullet">
    ///   <item><description>1 digit: "5" → "five"</description></item>
    ///   <item><description>2 digits: "42" → "forty two", "12" → "twelve"</description></item>
    ///   <item><description>3 digits: "123" → "one twenty three" (1 leader + pair 23)</description></item>
    ///   <item><description>4 digits: "1234" → "twelve thirty four" (pair 12 + pair 34)</description></item>
    ///   <item><description>5 digits: "12345" → "one twenty three forty five"</description></item>
    /// </list>
    /// Pairs with a leading zero fall back to digit-by-digit ("05" → "zero five"), since
    /// there is no English cardinal for a zero-leading pair.
    /// </summary>
    public static string FlightNumberToPairedWords(int flightNumber)
    {
        if (flightNumber < 0)
        {
            return "";
        }
        string digits = flightNumber.ToString(CultureInfo.InvariantCulture);
        var parts = new List<string>();
        int i = 0;
        if (digits.Length % 2 == 1)
        {
            parts.Add(DigitToWord[digits[0] - '0']);
            i = 1;
        }
        while (i < digits.Length)
        {
            parts.Add(PairToWords(digits[i], digits[i + 1]));
            i += 2;
        }
        return string.Join(' ', parts);
    }

    private static string PairToWords(char d1, char d2)
    {
        int tens = d1 - '0';
        int ones = d2 - '0';

        // Leading-zero pair: no English cardinal, fall back to digit-by-digit.
        if (tens == 0)
        {
            return DigitToWord[0] + " " + DigitToWord[ones];
        }

        if (tens == 1)
        {
            return ones switch
            {
                0 => "ten",
                1 => "eleven",
                2 => "twelve",
                3 => "thirteen",
                4 => "fourteen",
                5 => "fifteen",
                6 => "sixteen",
                7 => "seventeen",
                8 => "eighteen",
                9 => "nineteen",
                _ => "",
            };
        }

        string tensWord = tens switch
        {
            2 => "twenty",
            3 => "thirty",
            4 => "forty",
            5 => "fifty",
            6 => "sixty",
            7 => "seventy",
            8 => "eighty",
            9 => "ninety",
            _ => "",
        };
        return ones == 0 ? tensWord : tensWord + " " + DigitToWord[ones];
    }

    /// <summary>Whether an altitude is spoken as a flight level: at least 18000 ft and a multiple of 100.</summary>
    /// <param name="feet">The altitude in feet MSL.</param>
    /// <returns>True for a flight level.</returns>
    public static bool IsFlightLevel(int feet) => (feet >= 18000) && (feet % 100 == 0);

    /// <summary>
    /// Convert an altitude (in feet MSL) to its spoken ATC form.
    /// Below 18000: "five thousand", "eleven thousand five hundred".
    /// At or above 18000: "flight level three five zero".
    /// </summary>
    public static string AltitudeToWords(int altitudeFeet)
    {
        if (altitudeFeet <= 0)
        {
            return "";
        }

        // Flight level form for FL180+. FL is altitudeFeet / 100, spoken digit-by-digit.
        if (IsFlightLevel(altitudeFeet))
        {
            int fl = altitudeFeet / 100;
            string digits = fl.ToString("D3", CultureInfo.InvariantCulture);
            return "flight level " + string.Join(' ', digits.Select(c => DigitToWord[c - '0']));
        }

        // Sub-FL form: N thousand [M hundred]
        int thousands = altitudeFeet / 1000;
        int hundreds = (altitudeFeet % 1000) / 100;
        var parts = new List<string>();
        if (thousands > 0)
        {
            parts.Add(DigitsToSpokenDigits(thousands));
            parts.Add("thousand");
        }
        if (hundreds > 0)
        {
            parts.Add(DigitToWord[hundreds]);
            parts.Add("hundred");
        }
        return parts.Count == 0 ? "" : string.Join(' ', parts);
    }

    private static string DigitsToSpokenDigits(int value) =>
        string.Join(' ', value.ToString(CultureInfo.InvariantCulture).Select(c => DigitToWord[c - '0']));

    /// <summary>
    /// Cardinal word for a small non-negative integer: 5 → "five", 21 → "twenty one".
    /// Used for spoken procedure version numbers ("RAZRR Five"). Values ≥ 100 (and negatives)
    /// fall back to digit-by-digit spelling.
    /// </summary>
    public static string CardinalWord(int value)
    {
        if (value is < 0 or >= 100)
        {
            return string.Join(' ', value.ToString(System.Globalization.CultureInfo.InvariantCulture).Select(c => DigitToWord[c - '0']));
        }
        if (value < 10)
        {
            return DigitToWord[value];
        }
        return PairToWords((char)('0' + (value / 10)), (char)('0' + (value % 10)));
    }

    /// <summary>
    /// Removes any comma that has a digit on both sides — i.e. English thousand-separator
    /// commas like the one in <c>2,000</c>. Walks the string character-by-character so we don't
    /// pull in a regex dependency for what is essentially a one-line transformation. Sentence
    /// commas (<c>"hello, world"</c>) are left alone because they don't have digits on the
    /// adjacent positions.
    /// </summary>
    private static string StripThousandSeparators(string transcript)
    {
        if (transcript.IndexOf(',') < 0)
        {
            return transcript;
        }

        var sb = new StringBuilder(transcript.Length);
        for (int i = 0; i < transcript.Length; i++)
        {
            char c = transcript[i];
            if (c == ',' && i > 0 && i + 1 < transcript.Length && char.IsDigit(transcript[i - 1]) && char.IsDigit(transcript[i + 1]))
            {
                continue;
            }
            sb.Append(c);
        }
        return sb.ToString();
    }

    private static List<string> Tokenize(string transcript)
    {
        // Split on whitespace + simple punctuation. Commas and periods become token boundaries.
        var tokens = new List<string>();
        int start = -1;
        for (int idx = 0; idx < transcript.Length; idx++)
        {
            char c = transcript[idx];
            bool isWord = char.IsLetterOrDigit(c);
            if (isWord)
            {
                if (start == -1)
                {
                    start = idx;
                }
            }
            else
            {
                if (start != -1)
                {
                    tokens.Add(transcript[start..idx].ToLowerInvariant());
                    start = -1;
                }
            }
        }
        if (start != -1)
        {
            tokens.Add(transcript[start..].ToLowerInvariant());
        }
        return tokens;
    }

    private static bool TryReadFlightLevel(List<string> tokens, int start, out int value, out int consumed)
    {
        value = 0;
        consumed = 0;

        if (start + 1 >= tokens.Count)
        {
            return false;
        }
        if (!(tokens[start] == "flight" && tokens[start + 1] == "level"))
        {
            // Allow "fl" shorthand too — some transcripts produce it.
            if (tokens[start] != "fl")
            {
                return false;
            }
        }

        int prefixLen = tokens[start] == "fl" ? 1 : 2;
        if (!TryReadDigitSequence(tokens, start + prefixLen, out string? digits, out _))
        {
            return false;
        }
        if (digits.Length == 0)
        {
            return false;
        }

        // A flight level is at most three digits; any further digit words start a number of their own.
        int levelDigits = Math.Min(digits.Length, MaxFlightLevelDigits);
        value = int.Parse(digits[..levelDigits], CultureInfo.InvariantCulture) * 100;
        consumed = prefixLen + levelDigits;
        return true;
    }

    private static bool TryReadNumberRun(List<string> tokens, int start, out string result, out int consumed)
    {
        result = "";
        consumed = 0;

        // Read the leading digit / teen / tens sequence into an integer.
        if (!TryReadCompoundValue(tokens, start, out CompoundValue leadValue, out int leadConsumed))
        {
            return false;
        }

        if (leadValue.Value is not int leadNumber)
        {
            // Too long to be a number a controller says: keep the digits as spoken, with no
            // multiplier or trailing pair.
            result = leadValue.DigitString;
            consumed = leadConsumed;
            return true;
        }

        int i = start + leadConsumed;
        long total = leadNumber;
        var pairedDigits = new StringBuilder(leadNumber.ToString(CultureInfo.InvariantCulture));
        int used = leadConsumed;
        bool hasMultiplier = false;
        bool thousandApplied = false;

        // Optional "thousand" scale.
        if (i < tokens.Count && tokens[i] == "thousand")
        {
            total *= 1000;
            i++;
            used++;
            hasMultiplier = true;
            thousandApplied = true;

            // Optional "<compound> hundred" suffix, e.g. "five thousand five hundred" → 5500.
            if (TryReadCompoundValue(tokens, i, out CompoundValue afterThousand, out int atcConsumed) && afterThousand.Value is int hundreds)
            {
                if (i + atcConsumed < tokens.Count && tokens[i + atcConsumed] == "hundred")
                {
                    total += hundreds * 100L;
                    i += atcConsumed + 1;
                    used += atcConsumed + 1;
                }
            }
        }
        else if (i < tokens.Count && tokens[i] == "hundred")
        {
            total *= 100;
            i++;
            used++;
            hasMultiplier = true;
        }

        // Trailing 2-digit pair coalescing. Inverse of FlightNumberToPairedWords: pilots speak
        // flight numbers as paired-cardinal words ("United two thirty four" = UAL234, "Delta
        // twelve thirty four" = DAL1234), and natural English cardinals also have trailing pairs
        // after a hundred multiplier ("two hundred thirty four" = 234). Without this loop, the
        // parser emits a separate run per compound and downstream code (callsign extractor,
        // {alt} captures, etc.) sees split tokens. Combinable when:
        //   - the lead is a single isolated digit word (e.g. "two"), OR
        //   - the lead is a 2-digit teen / tens compound (e.g. "twelve", "twenty five"), OR
        //   - the lead has a hundred / thousand multiplier already applied.
        // A 2- or 3-digit pure digit-by-digit run like "two seven" (=27) or "two seven zero"
        // (=270) is NOT combinable — it's already complete on its own.
        bool combinable = !leadValue.IsPureDigitSequence || leadValue.DigitString.Length == 1 || hasMultiplier;
        if (combinable)
        {
            while (i < tokens.Count)
            {
                // Optional "and" filler: "two hundred and thirty four" → 234.
                int pairStart = tokens[i] == "and" ? i + 1 : i;
                if (!TryReadTwoDigitPair(tokens, pairStart, allowDigitWords: !thousandApplied, out int pairValue, out int pairConsumed))
                {
                    break;
                }

                if (hasMultiplier)
                {
                    // After a hundred / thousand multiplier the running total is already at the
                    // correct magnitude — just add the trailing pair arithmetically.
                    total += pairValue;
                }
                else
                {
                    // Pair-spoken flight number: append the pair as two digits. 12 + 34 →
                    // "1234", 2 + 34 → "234", 1 + 23 + 45 (two iterations) → "12345". Kept as
                    // text so a long chain from a garbled transmission cannot overflow.
                    pairedDigits.Append(pairValue.ToString("00", CultureInfo.InvariantCulture));
                }

                int advance = pairStart - i + pairConsumed;
                i += advance;
                used += advance;

                // Cardinal arithmetic ("two hundred and thirty four") only takes ONE trailing
                // pair — the magnitude is fixed by the multiplier and additional pairs would be
                // a different number entirely. Pair-spoken flight numbers can chain multiple
                // pairs ("one twenty three forty five" → 12345).
                if (hasMultiplier)
                {
                    break;
                }
            }
        }

        if (!hasMultiplier && leadValue.IsPureDigitSequence && used == leadConsumed)
        {
            // Pure digit run with no multiplier and no trailing pair: emit the concatenated
            // digits verbatim so "two seven zero" → "270", preserving leading zeros in
            // "zero niner zero" → "090". This preserves leading-zero fidelity that
            // total.ToString() would lose.
            result = leadValue.DigitString;
            consumed = used;
            return true;
        }

        if (hasMultiplier)
        {
            result = total.ToString(CultureInfo.InvariantCulture);
        }
        else
        {
            // A "zero" lead ("zero twenty" → 20) drops its leading zero, as the number would.
            string digits = pairedDigits.ToString().TrimStart('0');
            result = digits.Length == 0 ? "0" : digits;
        }
        consumed = used;
        return true;
    }

    /// <summary>
    /// Read exactly one 2-digit paired-cardinal value (10..99) from the token stream. Used by
    /// the trailing-pair coalescing loop in <see cref="TryReadNumberRun"/>. Recognizes:
    /// <list type="bullet">
    ///   <item><description>a teen word ("twelve" → 12) — 1 token,</description></item>
    ///   <item><description>a tens word optionally followed by a non-zero ones digit
    ///     ("twenty", "twenty five" → 20, 25) — 1 or 2 tokens,</description></item>
    ///   <item><description>two consecutive digit-by-digit words ("zero zero" → 0,
    ///     "zero five" → 5) — 2 tokens. Used for non-leading pairs in flight numbers like 1500
    ///     ("fifteen zero zero").</description></item>
    /// </list>
    /// Does NOT recurse into <see cref="TryReadCompoundValue"/> / <see cref="TryReadDigitSequence"/>
    /// because those are greedy — a digit-by-digit reader called on "zero zero zero" would
    /// consume all three, but a pair must be exactly 2.
    /// </summary>
    /// <param name="allowDigitWords">
    /// When false, a pair of bare digit-words does not match — only a teen or tens word does. The
    /// caller passes false after a "thousand" multiplier, so "one four thousand two four zero" is
    /// altitude 14000 followed by speed 240 rather than the single 14024, while "...thousand fifty
    /// five" still joins to 5055.
    /// </param>
    private static bool TryReadTwoDigitPair(List<string> tokens, int start, bool allowDigitWords, out int value, out int consumed)
    {
        value = 0;
        consumed = 0;

        if (start >= tokens.Count)
        {
            return false;
        }

        string first = tokens[start];

        // Teen (10..19): exactly one token.
        if (TeenWords.TryGetValue(first, out int teen))
        {
            value = teen;
            consumed = 1;
            return true;
        }

        // Tens (20, 30, ..., 90), optionally followed by a non-zero ones digit. We require
        // ones > 0 because "twenty zero" would just be 20 + a leftover "zero" token, not 20.
        if (TensWords.TryGetValue(first, out int tens))
        {
            if (start + 1 < tokens.Count && DigitWords.TryGetValue(tokens[start + 1], out int d) && d is > 0 and < 10)
            {
                value = tens + d;
                consumed = 2;
                return true;
            }
            value = tens;
            consumed = 1;
            return true;
        }

        // Two consecutive digit-by-digit words. Any pair of digits is fair game here, including
        // leading-zero pairs ("zero five" → 5) and double-zero pairs ("zero zero" → 0). Suppressed
        // after a thousand multiplier (allowDigitWords false) so bare digit words start a new number.
        if (
            allowDigitWords
            && (start + 1 < tokens.Count)
            && DigitWords.TryGetValue(first, out int d1)
            && DigitWords.TryGetValue(tokens[start + 1], out int d2)
        )
        {
            value = (d1 * 10) + d2;
            consumed = 2;
            return true;
        }

        return false;
    }

    /// <summary>
    /// Read a compound value: either a pure digit-word sequence ("two seven zero" → 270),
    /// a teen ("eleven" → 11), or a tens + optional digit ("twenty five" → 25).
    /// </summary>
    private static bool TryReadCompoundValue(List<string> tokens, int start, out CompoundValue result, out int consumed)
    {
        result = default;
        consumed = 0;

        if (start >= tokens.Count)
        {
            return false;
        }

        string first = tokens[start];

        if (TeenWords.TryGetValue(first, out int teen))
        {
            result = new CompoundValue(teen, IsPureDigitSequence: false, DigitString: teen.ToString(CultureInfo.InvariantCulture));
            consumed = 1;
            return true;
        }

        if (TensWords.TryGetValue(first, out int tens))
        {
            // Optional trailing digit: "twenty five" → 25
            if (start + 1 < tokens.Count && DigitWords.TryGetValue(tokens[start + 1], out int d) && d < 10)
            {
                int v = tens + d;
                result = new CompoundValue(v, IsPureDigitSequence: false, DigitString: v.ToString(CultureInfo.InvariantCulture));
                consumed = 2;
                return true;
            }
            result = new CompoundValue(tens, IsPureDigitSequence: false, DigitString: tens.ToString(CultureInfo.InvariantCulture));
            consumed = 1;
            return true;
        }

        if (TryReadDigitSequence(tokens, start, out string? digits, out int digitsConsumed))
        {
            // A run too long for an int (a garbled or stepped-on transmission) has no numeric value;
            // it stays a literal digit string.
            int? value = digits.Length <= MaxNumericDigits ? int.Parse(digits, CultureInfo.InvariantCulture) : null;
            result = new CompoundValue(value, IsPureDigitSequence: true, DigitString: digits);
            consumed = digitsConsumed;
            return digitsConsumed > 0;
        }

        return false;
    }

    /// <summary>Read 1+ digit words and concatenate them as a literal digit string.</summary>
    private static bool TryReadDigitSequence(List<string> tokens, int start, out string digits, out int consumed)
    {
        var sb = new System.Text.StringBuilder();
        int i = start;
        while (i < tokens.Count && DigitWords.TryGetValue(tokens[i], out int d))
        {
            sb.Append(d);
            i++;
        }
        digits = sb.ToString();
        consumed = i - start;
        return consumed > 0;
    }

    /// <summary>A compound read from the token stream; <see cref="Value"/> is null for a digit run longer than <see cref="MaxNumericDigits"/>.</summary>
    private readonly record struct CompoundValue(int? Value, bool IsPureDigitSequence, string DigitString);
}
