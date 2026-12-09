using System.Globalization;

namespace Yaat.Sim.Speech;

/// <summary>
/// Bidirectional conversion between spoken callsigns and ICAO-format callsigns.
/// Used by the speech pipeline in both directions:
/// <list type="bullet">
///   <item>
///     <description>
///       <see cref="TryParseLeading"/> / <see cref="TryParseTrailing"/>: transcript → ICAO form.
///       E.g. "southwest one two three climb and maintain 5000" → <c>SWA123</c>.
///     </description>
///   </item>
///   <item>
///     <description>
///       <see cref="IcaoToSpoken"/>: <c>SWA123</c> → "southwest one two three", used to seed
///       Whisper's <c>initial_prompt</c> so transcription is primed for the telephony form.
///     </description>
///   </item>
/// </list>
/// When multiple airlines share a telephony (e.g. VIRGIN → VIR, VOZ), the parser prefers the
/// ICAO whose flight number matches an entry in <c>activeCallsigns</c>. Exact match beats fuzzy
/// match; ambiguity falls through to the first airline in insertion order.
/// </summary>
public static class CallsignParser
{
    // GA aircraft registrations are pronounced letter-by-letter, prefixed with a country word.
    // "November one two three four five" → "N12345" (US). Currently handles November only;
    // other country prefixes (C-, G-, etc.) can be added later.
    private const string NovemberWord = "november";

    public sealed record ParsedCallsign(string IcaoCallsign, int TokensConsumed)
    {
        /// <summary>
        /// Letters the unique-extension snap appended to the heard GA tail ("N9225" → active "N9225L" adds 1);
        /// 0 when nothing was snapped. Bounds how many mangled suffix tokens a trailing parse may absorb.
        /// Only the phonetic GA form ("november 9225 …") sets it; the hybrid ("november N9225") and bare-token
        /// ("N9225") forms snap too but always leave it 0, so a trailing parse of those never absorbs a token.
        /// </summary>
        public int SnapAddedLetters { get; init; }
    }

    /// <summary>
    /// Try to parse a callsign from the leading tokens of a transcript.
    /// </summary>
    /// <param name="transcript">
    /// Transcript with digits normalized (see <see cref="AtcNumberParser.NormalizeDigits"/>),
    /// e.g. "southwest 123 climb and maintain 5000".
    /// </param>
    /// <param name="activeCallsigns">
    /// Callsigns of aircraft currently in the scenario, used as a tiebreaker when multiple
    /// airlines share a telephony. Pass an empty list if no context is available.
    /// </param>
    /// <returns>Parsed callsign + number of leading tokens consumed, or null on no match.</returns>
    public static ParsedCallsign? TryParseLeading(string transcript, IReadOnlyCollection<string> activeCallsigns)
    {
        List<string> tokens = Tokenize(transcript);
        return TryParseAt(tokens, startIndex: 0, forward: true, activeCallsigns);
    }

    /// <summary>
    /// Try to parse a callsign from the trailing tokens of a transcript.
    /// Used when pilots put the callsign at the end: "climb and maintain 5000 southwest 123".
    /// A candidate directly after a traffic cue (<see cref="TrafficCallsignNormalizer.IsPrecededByCue"/>)
    /// is skipped: in "… follow american 2231" that callsign is the traffic, not the addressed aircraft.
    /// </summary>
    public static ParsedCallsign? TryParseTrailing(string transcript, IReadOnlyCollection<string> activeCallsigns)
    {
        List<string> tokens = Tokenize(transcript);
        // Scan backward looking for a telephony start. We try each position from the end,
        // attempting a forward parse from there. The first full match wins. A callsign directly
        // after a traffic cue ("give way to american 2231") names the traffic, not the addressee,
        // and so does every shorter parse inside it ("cargo 8160" in "give way to lufthansa cargo 8160").
        int trafficTailStart = TrafficTailStart(tokens, activeCallsigns);
        for (int i = trafficTailStart - 1; i >= 0; i--)
        {
            if (TrafficCallsignNormalizer.IsPrecededByCue(tokens, i))
            {
                continue;
            }
            ParsedCallsign? match = TryParseAt(tokens, i, forward: true, activeCallsigns);
            if ((match is not null) && TryReachEnd(tokens, i, match, out int consumed))
            {
                return new ParsedCallsign(match.IcaoCallsign, consumed);
            }
        }
        return null;
    }

    /// <summary>
    /// True when <paramref name="match"/>, parsed from <paramref name="start"/>, runs to the end of the transcript.
    /// A snapped GA tail also reaches the end when the tokens left after it are the mangled suffix the snap
    /// stands in for: at most one per added letter, the k-th starting with the k-th added letter, each
    /// alphabetic and not a NATO letter word ("november 9225 lien" with active N9225L; "november 514 rain mic"
    /// with active N514RM). <paramref name="consumed"/> then counts those tokens too, so a trailing caller
    /// strips them with the callsign.
    /// </summary>
    private static bool TryReachEnd(List<string> tokens, int start, ParsedCallsign match, out int consumed)
    {
        consumed = match.TokensConsumed;
        int leftover = tokens.Count - (start + match.TokensConsumed);
        if (leftover == 0)
        {
            return true;
        }
        if (leftover > match.SnapAddedLetters)
        {
            return false;
        }
        string addedLetters = match.IcaoCallsign[^match.SnapAddedLetters..];
        int firstLeftover = tokens.Count - leftover;
        for (int k = 0; k < leftover; k++)
        {
            if (!IsMangledSuffixToken(tokens[firstLeftover + k], addedLetters[k]))
            {
                return false;
            }
        }
        consumed += leftover;
        return true;
    }

    private static bool IsMangledSuffixToken(string token, char addedLetter) =>
        (char.ToUpperInvariant(token[0]) == char.ToUpperInvariant(addedLetter))
        && token.All(char.IsAsciiLetter)
        && !NatoPhoneticAlphabet.TryGetLetter(token, out _);

    /// <summary>
    /// The start of the earliest callsign that directly follows a traffic cue and runs to the end of
    /// the transcript, or <c>tokens.Count</c> when there is none. Everything from there on is traffic.
    /// </summary>
    private static int TrafficTailStart(List<string> tokens, IReadOnlyCollection<string> activeCallsigns)
    {
        for (int j = 0; j < tokens.Count; j++)
        {
            if (!TrafficCallsignNormalizer.IsPrecededByCue(tokens, j))
            {
                continue;
            }
            ParsedCallsign? traffic = TryParseAt(tokens, j, forward: true, activeCallsigns);
            if ((traffic is not null) && TryReachEnd(tokens, j, traffic, out _))
            {
                return j;
            }
        }
        return tokens.Count;
    }

    /// <summary>
    /// Convert an ICAO-format callsign to its primary spoken ATC form.
    /// <list type="bullet">
    ///   <item>
    ///     <description>
    ///       Airline (3 letters + digits): paired right-to-left flight number. "SWA123" →
    ///       "southwest one twenty three". This matches pilot phrasing on the radio.
    ///     </description>
    ///   </item>
    ///   <item>
    ///     <description>
    ///       US GA (N-prefix + digit): full digit-by-digit + NATO phonetic for trailing letters.
    ///       "N12345" → "november one two three four five", "N123BS" → "november one two three bravo sierra".
    ///     </description>
    ///   </item>
    ///   <item>
    ///     <description>
    ///       Foreign GA / unknown: full NATO phonetic. "CPZXA" → "charlie papa zulu xray alpha".
    ///     </description>
    ///   </item>
    /// </list>
    /// For alternate spoken forms (digit-by-digit for airlines, shortened GA, type-based for GA),
    /// see <see cref="GetSpokenVariants"/>.
    /// </summary>
    public static string IcaoToSpoken(string icaoCallsign)
    {
        if (string.IsNullOrWhiteSpace(icaoCallsign))
        {
            return "";
        }

        string upper = icaoCallsign.Trim().ToUpperInvariant();

        // US GA: N + digit, spelled digit-by-digit + NATO phonetic for trailing letters.
        if (IsUsGa(upper))
        {
            return "november " + string.Join(' ', upper[1..].Select(SpellChar));
        }

        // Airline: 3-letter ICAO + digits. Use paired flight number (pilot phrasing).
        if (TrySplitAirline(upper, out string? icao, out string? flightNumber))
        {
            if (AirlineTelephony.TryGetTelephony(icao, out string? telephony))
            {
                return telephony.ToLowerInvariant() + " " + PairedFlightNumberSpoken(flightNumber);
            }
        }

        // Foreign GA / unknown — spell every character in NATO phonetic.
        return string.Join(' ', upper.Select(SpellChar));
    }

    /// <summary>
    /// The abbreviated spoken form of an FAA N-number: "november" and its last three characters, spelled as
    /// <see cref="GetSpokenVariants"/> spells its last-three form ("N123AB" → "november three alpha bravo"), which a pilot
    /// may use once the controller has abbreviated it (AIM 4-2-4.a.2). Null for any callsign that is not an N-number of at
    /// least five characters: airline, military and other callsigns are never abbreviated this way.
    /// </summary>
    public static string? ShortenedNNumberSpoken(string icaoCallsign)
    {
        string upper = icaoCallsign.Trim().ToUpperInvariant();
        if (!IsUsGa(upper) || (upper.Length < 5))
        {
            return null;
        }

        return "november " + string.Join(' ', upper[^3..].Select(SpellChar));
    }

    /// <summary>
    /// Return every reasonable spoken form of a callsign for Whisper <c>initial_prompt</c> seeding.
    /// Caller pumps the full list into the prompt so transcription is primed for any form a pilot
    /// might use.
    /// <list type="bullet">
    ///   <item>
    ///     <description>
    ///       Airline: paired flight number + digit-by-digit alternate. "SWA123" →
    ///       ["southwest one twenty three", "southwest one two three"].
    ///     </description>
    ///   </item>
    ///   <item>
    ///     <description>
    ///       US GA: full "november" form + type-based forms (if <paramref name="aircraftType"/>
    ///       is known) + shortened last-3 forms when unambiguous against <paramref name="activeCallsigns"/>.
    ///       "N12345" with C172 → ["november one two three four five", "skyhawk one two three four five",
    ///       "cessna one two three four five", "november three four five", "skyhawk three four five",
    ///       "cessna three four five"].
    ///     </description>
    ///   </item>
    ///   <item>
    ///     <description>
    ///       Foreign GA / unknown: the single NATO phonetic form (no variants).
    ///     </description>
    ///   </item>
    /// </list>
    /// </summary>
    /// <param name="icaoCallsign">ICAO-format callsign (airline or tail number).</param>
    /// <param name="aircraftType">Optional ICAO type designator (e.g. "C172"). Drives type-based variants.</param>
    /// <param name="activeCallsigns">Other active callsigns; used to check if the shortened GA form is unambiguous.</param>
    public static IReadOnlyList<string> GetSpokenVariants(string icaoCallsign, string? aircraftType, IReadOnlyCollection<string> activeCallsigns)
    {
        if (string.IsNullOrWhiteSpace(icaoCallsign))
        {
            return [];
        }

        string upper = icaoCallsign.Trim().ToUpperInvariant();
        var variants = new List<string>(6);

        // US GA path
        if (IsUsGa(upper))
        {
            string tail = upper[1..]; // everything after 'N'
            string fullDigitSpoken = string.Join(' ', tail.Select(SpellChar));

            // Collect the prefixes pilots might use: "november" + type-based names
            var prefixes = new List<string> { "november" };
            foreach (string typeName in AircraftTypeNames.GetSpokenNames(aircraftType))
            {
                if (!prefixes.Contains(typeName))
                {
                    prefixes.Add(typeName);
                }
            }

            // Full forms: prefix + full tail
            foreach (string prefix in prefixes)
            {
                AddIfNew(variants, $"{prefix} {fullDigitSpoken}");
            }

            // Shortened forms: last 3 chars, only if unambiguous and longer than 3
            if (tail.Length > 3 && IsShortenedGaUnambiguous(upper, activeCallsigns))
            {
                string shortTail = tail[^3..];
                string shortSpoken = string.Join(' ', shortTail.Select(SpellChar));
                foreach (string prefix in prefixes)
                {
                    AddIfNew(variants, $"{prefix} {shortSpoken}");
                }
            }
            return variants;
        }

        // Airline path
        if (TrySplitAirline(upper, out string? icao, out string? flightNumber))
        {
            if (AirlineTelephony.TryGetTelephony(icao, out string? telephony))
            {
                string telLower = telephony.ToLowerInvariant();
                AddIfNew(variants, $"{telLower} {PairedFlightNumberSpoken(flightNumber)}");
                AddIfNew(variants, $"{telLower} {string.Join(' ', flightNumber.Select(SpellChar))}");
                return variants;
            }
        }

        // Foreign GA / unknown: single NATO phonetic form.
        AddIfNew(variants, string.Join(' ', upper.Select(SpellChar)));
        return variants;
    }

    private static bool IsUsGa(string upper) => upper.Length >= 2 && upper[0] == 'N' && char.IsDigit(upper[1]);

    private static bool TrySplitAirline(string upper, out string icao, out string flightNumber)
    {
        icao = "";
        flightNumber = "";
        if (upper.Length < 4)
        {
            return false;
        }
        if (!char.IsLetter(upper[0]) || !char.IsLetter(upper[1]) || !char.IsLetter(upper[2]))
        {
            return false;
        }
        if (!char.IsDigit(upper[3]))
        {
            return false;
        }
        icao = upper[..3];
        flightNumber = upper[3..];
        return true;
    }

    /// <summary>
    /// Paired spoken form of a flight number string. Trailing non-digit characters (e.g. "SWA123A")
    /// are appended as NATO phonetic: paired digits + " " + spelled letters.
    /// </summary>
    private static string PairedFlightNumberSpoken(string flightNumber)
    {
        // Split into leading digit run and trailing non-digit characters.
        int digitEnd = 0;
        while (digitEnd < flightNumber.Length && char.IsDigit(flightNumber[digitEnd]))
        {
            digitEnd++;
        }
        string digits = flightNumber[..digitEnd];
        string tail = flightNumber[digitEnd..];

        var parts = new List<string>();
        if (digits.Length > 0)
        {
            parts.Add(AtcNumberParser.FlightNumberToPairedWords(int.Parse(digits, CultureInfo.InvariantCulture)));
        }
        if (tail.Length > 0)
        {
            parts.Add(string.Join(' ', tail.Select(SpellChar)));
        }
        return string.Join(' ', parts);
    }

    /// <summary>
    /// Check whether a GA callsign's last 3 characters are unique across other active US GA
    /// callsigns. If no other active N-number shares the same last-3, the shortened form
    /// ("november three four five") is unambiguous.
    /// </summary>
    private static bool IsShortenedGaUnambiguous(string callsign, IReadOnlyCollection<string> activeCallsigns)
    {
        if (callsign.Length < 5)
        {
            return false;
        }
        string last3 = callsign[^3..];
        foreach (string other in activeCallsigns)
        {
            if (string.IsNullOrEmpty(other))
            {
                continue;
            }
            string otherUpper = other.Trim().ToUpperInvariant();
            if (otherUpper == callsign)
            {
                continue;
            }
            if (otherUpper.Length >= 5 && otherUpper[0] == 'N' && otherUpper.EndsWith(last3, StringComparison.Ordinal))
            {
                return false;
            }
        }
        return true;
    }

    private static void AddIfNew(List<string> list, string item)
    {
        if (!string.IsNullOrWhiteSpace(item) && !list.Contains(item))
        {
            list.Add(item);
        }
    }

    // NATO phonetic alphabet lives in NatoPhoneticAlphabet (single source); spell-char + reverse
    // map delegates go through that class so every Speech/ consumer shares the same data.
    private static string SpellChar(char c) => NatoPhoneticAlphabet.SpellChar(c);

    private static ParsedCallsign? TryParseAt(List<string> tokens, int startIndex, bool forward, IReadOnlyCollection<string> activeCallsigns)
    {
        _ = forward; // Currently only parses forward; parameter kept for future backwards parsing.
        if (startIndex >= tokens.Count)
        {
            return null;
        }

        // GA: "november <digits> [<letter>]" (fully phonetic) OR "november N9225L" (hybrid —
        // Whisper saw N9225L in its initial_prompt and normalized the tail but kept the word
        // "november" the speaker said in front of it).
        if (string.Equals(tokens[startIndex], NovemberWord, StringComparison.OrdinalIgnoreCase))
        {
            // Phonetic form: consume one or more adjacent digit tokens (e.g. after NormalizeDigits
            // Whisper's partial normalization may produce ["9", "225"] rather than a single
            // "9225"), then optionally consume trailing NATO phonetic letters so
            // "november 9 225 lima" → N9225L and "november 123 bravo sierra" → N123BS.
            int digitStart = startIndex + 1;
            if (digitStart < tokens.Count && IsDigitString(tokens[digitStart]))
            {
                var sb = new System.Text.StringBuilder("N");
                int scan = digitStart;
                while (scan < tokens.Count && IsDigitString(tokens[scan]))
                {
                    sb.Append(tokens[scan]);
                    scan++;
                }
                while (scan < tokens.Count && TryNatoLetterOrNearMiss(tokens[scan], out char letter))
                {
                    sb.Append(letter);
                    scan++;
                }
                string callsign = sb.ToString();
                (string resolved, int addedLetters) = FuzzyResolve(callsign, activeCallsigns);
                return new ParsedCallsign(resolved, scan - startIndex) { SnapAddedLetters = addedLetters };
            }
            // Hybrid: "november N9225L" where Whisper already emitted the canonical form.
            if (digitStart < tokens.Count && IsUsGaIcaoToken(tokens[digitStart]))
            {
                string callsign = tokens[digitStart].ToUpperInvariant();
                string resolved = FuzzyResolve(callsign, activeCallsigns).Resolved;
                return new ParsedCallsign(resolved, 2);
            }
            return null;
        }

        // Bare ICAO US GA token (Whisper fully normalized "november niner two two five lima"
        // into the canonical "N9225L" form because its initial_prompt was seeded with the ICAO
        // form). The regex N<digit>[A-Z0-9]* is distinctive enough that a false positive against
        // an English word is impossible, so we accept it regardless of activeCallsigns.
        if (IsUsGaIcaoToken(tokens[startIndex]))
        {
            string callsign = tokens[startIndex].ToUpperInvariant();
            string resolved = FuzzyResolve(callsign, activeCallsigns).Resolved;
            return new ParsedCallsign(resolved, 1);
        }

        // Bare ICAO airline token (e.g. "SWA123") — only accept when it matches an active
        // callsign, because otherwise random 3-letter+digits tokens in transcripts could
        // produce false positives (e.g. pilots reading back runway + squawk sequences).
        string leadingUpper = tokens[startIndex].ToUpperInvariant();
        if (TrySplitAirline(leadingUpper, out _, out _))
        {
            foreach (string active in activeCallsigns)
            {
                if (string.Equals(active, leadingUpper, StringComparison.OrdinalIgnoreCase))
                {
                    return new ParsedCallsign(active, 1);
                }
            }
        }

        // Airline: try 3-word, 2-word, 1-word telephony prefix (longest-first for greedy match).
        for (int phraseLen = 3; phraseLen >= 1; phraseLen--)
        {
            if (startIndex + phraseLen > tokens.Count)
            {
                continue;
            }
            string phrase = string.Join(' ', tokens.GetRange(startIndex, phraseLen)).ToUpperInvariant();
            if (!AirlineTelephony.TryGetIcaos(phrase, out IReadOnlyList<string>? candidates) || candidates.Count == 0)
            {
                continue;
            }

            // Flight number: next token must be digits.
            int flightTokenIdx = startIndex + phraseLen;
            if (flightTokenIdx >= tokens.Count || !IsDigitString(tokens[flightTokenIdx]))
            {
                continue;
            }
            string flightNumber = tokens[flightTokenIdx];
            int consumed = phraseLen + 1;

            // Pick the ICAO that matches an active callsign; otherwise first.
            string chosenIcao = candidates[0];
            foreach (string icao in candidates)
            {
                if (activeCallsigns.Contains(icao + flightNumber, StringComparer.OrdinalIgnoreCase))
                {
                    chosenIcao = icao;
                    break;
                }
            }

            string callsign = chosenIcao + flightNumber;
            string resolved = FuzzyResolve(callsign, activeCallsigns).Resolved;
            return new ParsedCallsign(resolved, consumed);
        }

        return null;
    }

    /// <summary>
    /// Resolves a parsed candidate against the active-callsign list. Exact match (case-insensitive)
    /// wins outright. Otherwise, a <b>unique-extension snap</b>: when exactly one active callsign
    /// extends the candidate by 1-2 trailing LETTERS, return that active callsign. This recovers
    /// GA tail numbers whose spoken NATO suffix Whisper mangled beyond
    /// <see cref="NatoNearMissResolver"/>'s distance-1 envelope ("november 9225 lima" heard as
    /// "november 9225 lien" parses to N9225; the unique active N9225L is what the controller
    /// meant). Letter-only extensions keep airline flight numbers out of the snap — a digit
    /// extension would mean the STT dropped part of the number itself, which is too risky to
    /// guess. Two or more active extensions → ambiguous → return the candidate unchanged.
    /// <c>AddedLetters</c> is how many letters the snap appended, 0 when it did not snap.
    /// </summary>
    private static (string Resolved, int AddedLetters) FuzzyResolve(string candidate, IReadOnlyCollection<string> activeCallsigns)
    {
        foreach (string active in activeCallsigns)
        {
            if (string.Equals(active, candidate, StringComparison.OrdinalIgnoreCase))
            {
                return (active, 0);
            }
        }

        string? uniqueExtension = null;
        foreach (string active in activeCallsigns)
        {
            if (!active.StartsWith(candidate, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }
            string extension = active[candidate.Length..];
            if (extension.Length is < 1 or > 2 || !extension.All(char.IsAsciiLetter))
            {
                continue;
            }
            if (uniqueExtension is not null)
            {
                return (candidate, 0);
            }
            uniqueExtension = active;
        }
        return (uniqueExtension is null) ? (candidate, 0) : (uniqueExtension, uniqueExtension.Length - candidate.Length);
    }

    /// <summary>
    /// Try to interpret <paramref name="token"/> as a NATO phonetic letter word. "lima" → 'L',
    /// "bravo" → 'B', etc. "november" deliberately returns false because it's also the US GA
    /// prefix word — letting it match here would consume "november" after digits as if it were
    /// a suffix letter, breaking the caller's parse. The underlying word → letter map lives in
    /// <see cref="NatoPhoneticAlphabet"/>; this wrapper adds the November guard.
    /// </summary>
    private static bool TryNatoToLetter(string token, out char letter)
    {
        if (string.Equals(token, NovemberWord, StringComparison.OrdinalIgnoreCase))
        {
            letter = '\0';
            return false;
        }
        return NatoPhoneticAlphabet.TryGetLetter(token, out letter);
    }

    /// <summary>
    /// Like <see cref="TryNatoToLetter"/>, but also accepts Whisper near-misses ("gulf" → "golf").
    /// Used in the GA tail-number suffix scan because Whisper most often mishears single-syllable
    /// suffix letters there — stopping at the first non-canonical token (current behavior) cut
    /// "november 346 gulf" off at "N346" and dropped the suffix entirely.
    /// </summary>
    private static bool TryNatoLetterOrNearMiss(string token, out char letter)
    {
        if (TryNatoToLetter(token, out letter))
        {
            return true;
        }
        string? rewritten = NatoNearMissResolver.TryResolveSingle(token);
        if (rewritten is not null && TryNatoToLetter(rewritten, out letter))
        {
            return true;
        }
        letter = '\0';
        return false;
    }

    /// <summary>
    /// True when <paramref name="token"/> is shaped like a US GA ICAO callsign: leading 'N',
    /// followed by a digit, then any mix of letters/digits. Matches "N9225L", "N12345", "N7AB".
    /// Distinctive enough that no English word collides, so callers can accept it without a
    /// tiebreaker against active callsigns.
    /// </summary>
    private static bool IsUsGaIcaoToken(string token)
    {
        if (token.Length < 2)
        {
            return false;
        }
        if (token[0] != 'n' && token[0] != 'N')
        {
            return false;
        }
        if (!char.IsDigit(token[1]))
        {
            return false;
        }
        for (int i = 2; i < token.Length; i++)
        {
            if (!char.IsLetterOrDigit(token[i]))
            {
                return false;
            }
        }
        return true;
    }

    private static bool IsDigitString(string s)
    {
        if (string.IsNullOrEmpty(s))
        {
            return false;
        }
        foreach (char c in s)
        {
            if (c < '0' || c > '9')
            {
                return false;
            }
        }
        return true;
    }

    private static List<string> Tokenize(string transcript)
    {
        var tokens = new List<string>();
        int start = -1;
        for (int i = 0; i < transcript.Length; i++)
        {
            char c = transcript[i];
            bool isWord = char.IsLetterOrDigit(c);
            if (isWord)
            {
                if (start == -1)
                {
                    start = i;
                }
            }
            else
            {
                if (start != -1)
                {
                    tokens.Add(transcript[start..i].ToLowerInvariant());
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
}
