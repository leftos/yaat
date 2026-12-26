using System.Globalization;
using Microsoft.Extensions.Logging;
using Yaat.Sim.Commands;

namespace Yaat.Sim.Speech;

/// <summary>
/// Converts a natural-language ATC phraseology transcript into a canonical command string
/// for the YAAT command pipeline. This is the rule-based layer of the hybrid NLU described in
/// <c>docs/speech-recognition-pipeline.md</c>; if the rules don't match, the LLM fallback in
/// <c>Yaat.Client.Services.LocalLlmCommandMapper</c> takes over.
/// </summary>
/// <remarks>
/// Pipeline per transcript:
/// <list type="number">
///   <item><description>Normalize spoken numbers via <see cref="AtcNumberParser.NormalizeDigits"/>.</description></item>
///   <item><description>Tokenize and strip filler words ("uh", "please", "sir").</description></item>
///   <item><description>Extract callsign from the leading or trailing tokens via <see cref="CallsignParser"/>.</description></item>
///   <item><description>Extract condition prefix ("at <c>{fix}</c>", "when level at <c>{alt}</c>").</description></item>
///   <item><description>Greedy left-to-right longest-match against <see cref="PhraseologyRules.All"/>.</description></item>
///   <item><description>Skip compound connectors ("and", "then") between matched clauses.</description></item>
/// </list>
/// </remarks>
public static class PhraseologyMapper
{
    private static readonly ILogger Log = SimLog.CreateLogger("PhraseologyMapper");

    // Filler words stripped before matching. Kept conservative so real command words stay intact.
    private static readonly HashSet<string> FillerWords = new(StringComparer.OrdinalIgnoreCase)
    {
        "uh",
        "um",
        "er",
        "please",
        "sir",
        "maam",
        "ma'am",
        "okay",
        "ok",
        "alright",
        "thanks",
        "thank",
        "you",
    };

    // "Soft" filler words that are stripped only on a SECOND matching pass, if the first pass
    // didn't match any rule that uses them as a literal. This lets rules that legitimately use
    // these words (e.g. "cleared for takeoff") match on pass 1, while transcripts that use the
    // same words as conversational fillers ("enter right downwind FOR runway 28R") still resolve
    // by stripping the filler and retrying. See <see cref="Map"/> for the two-pass logic.
    private static readonly HashSet<string> SecondPassFillers = new(StringComparer.OrdinalIgnoreCase) { "for" };

    // Connector words skipped between clauses in compound commands.
    private static readonly HashSet<string> CompoundConnectors = new(StringComparer.OrdinalIgnoreCase) { "and", "then", "also" };

    // Capture names that should be post-processed through PhoneticFixMatcher — these are
    // the navigation fix names Whisper most often mistranscribes as English words.
    private static readonly HashSet<string> FixLikeCaptureNames = new(StringComparer.OrdinalIgnoreCase) { "fix", "current" };

    // Capture names that hold a runway designator (e.g. "28R"). The runway-validation post-pass
    // in TryMatchRule cross-checks each capture against MapContext.AvailableRunways and fails
    // the rule if the captured token isn't a real runway in any scenario airport. This catches
    // Whisper mishears like "288" (instead of "28R") so the rule mapper gives up cleanly and the
    // LLM fallback gets a chance to recover the intended runway from scenario context.
    private static readonly HashSet<string> RunwayLikeCaptureNames = new(StringComparer.OrdinalIgnoreCase) { "rwy" };

    // Capture names that hold a spoken cardinal direction ("north", "east", "south", "west").
    // The post-pass in TryMatchRule rewrites the capture to its canonical letter form via
    // AtcNumberParser.TryResolveCardinalLetter so ground rules like "pushback approved facing
    // {cardinal}" emit "PUSH FACE N" without any template-side gymnastics. Non-cardinal captures
    // fail the rule match cleanly so "facing south-east" falls through to the LLM fallback.
    private static readonly HashSet<string> CardinalCaptureNames = new(StringComparer.OrdinalIgnoreCase) { "cardinal" };

    // Capture names that hold a SID or STAR procedure name. After SidStarNameNormalizer collapses
    // spoken procedure names ("eagul five" → "EAGUL5"), the post-pass in TryMatchRule validates
    // that the captured token is a known procedure of the matching kind from MapContext.Procedures.
    // Skipped when context.Procedures is empty (tests, headless) — mirrors the runway-validation
    // skip behavior so existing test fixtures don't have to populate procedures to exercise unrelated
    // rules. Production callers populate Procedures from the active aircraft's filed dep/dest CIFP.
    private static readonly Dictionary<string, ProcedureKind> ProcedureLikeCaptureNames = new(StringComparer.OrdinalIgnoreCase)
    {
        ["sid"] = ProcedureKind.Sid,
        ["star"] = ProcedureKind.Star,
    };

    // Capture names that hold a taxiway identifier. The post-pass in TryMatchRule validates that
    // the captured token is in MapContext.TaxiwayNames so rules like "turn left {taxiway}" don't
    // false-positive on arbitrary words ("turn left harriet" would otherwise emit "EL harriet").
    // Skipped when context.TaxiwayNames is empty (tests, headless) — same skip behavior as runway
    // and procedure validation. Production callers populate TaxiwayNames from the active aircraft's
    // ground layout.
    // "hson" is the located hold-short's location taxiway ("hold short of charlie AT JULIETT" →
    // HS C@J) — always a taxiway, so it takes the same layout validation.
    private static readonly HashSet<string> TaxiwayLikeCaptureNames = new(StringComparer.OrdinalIgnoreCase) { "taxiway", "hson" };

    /// <summary>
    /// Captures that hold a parking / spot name. The variadic capture arrives space-joined ("B 12",
    /// "cargo 1", "41 dash 10") and is re-joined into the layout's name form.
    /// </summary>
    private static readonly HashSet<string> DestinationNameCaptureNames = new(StringComparer.OrdinalIgnoreCase) { "parking", "spot" };

    /// <summary>
    /// Route words that can never be part of a destination name. A greedy <c>{parking...}</c> capture
    /// that swallowed one of these ("B 12 via A") is a mis-parse, not a name.
    /// </summary>
    private static readonly HashSet<string> DestinationNameStopWords = new(StringComparer.OrdinalIgnoreCase)
    {
        "via",
        "to",
        "taxi",
        "then",
        "hold",
        "short",
        "cross",
        "runway",
        "and",
    };

    /// <summary>
    /// Words that can never be the garbled SID word after "climb via": the clearance's own
    /// keywords, the words that continue the same clearance, and the flight-level words. A
    /// <c>{viaword}</c> capture landing on one of these is a mis-parse — the rule fails and the
    /// LLM fallback gets the transcript. Numeric captures are rejected separately by
    /// <see cref="IsDigitString"/>.
    /// </summary>
    private static readonly HashSet<string> ClimbViaWordStopWords = new(StringComparer.OrdinalIgnoreCase)
    {
        "the",
        "except",
        "maintain",
        "departure",
        "and",
        "to",
        "flight",
        "level",
        "fl",
    };

    /// <summary>
    /// Map a transcript to a canonical YAAT command. Returns null when no rule matched any part
    /// of the transcript. Equivalent to <see cref="MapWithTrace"/> with the trace discarded —
    /// callers that need to display or persist per-stage diagnostics should call
    /// <see cref="MapWithTrace"/> directly.
    /// </summary>
    public static MapResult? Map(string transcript, MapContext context) => MapWithTrace(transcript, context).Result;

    /// <summary>
    /// Same matching as <see cref="Map"/>, but also returns a <see cref="RuleMapperTrace"/>
    /// capturing the post-normalization token list, the recovered condition prefix, the rule
    /// patterns that matched (one per emitted clause), and a short failure reason when no rule
    /// matched. Used by the speech debug pipeline so a user can post-mortem misrecognitions
    /// without scraping the log file.
    /// </summary>
    public static (MapResult? Result, RuleMapperTrace Trace) MapWithTrace(string transcript, MapContext context)
    {
        if (string.IsNullOrWhiteSpace(transcript))
        {
            return (null, RuleMapperTrace.Empty with { FailureReason = "empty transcript" });
        }

        // Step 1: normalize spoken numbers to digits.
        string normalized = AtcNumberParser.NormalizeDigits(transcript);
        if (!string.Equals(normalized, transcript, StringComparison.Ordinal) && Log.IsEnabled(LogLevel.Debug))
        {
            Log.SpeechNumberNormalize(transcript, normalized);
        }

        // Step 2: tokenize, strip filler, collapse custom fix names. Runway designator collapse
        // already happened inside AtcNumberParser.NormalizeDigits above so the canonical "28R"
        // form is visible to both this rule engine and the LLM fallback in
        // SpeechRecognitionService.MapTranscriptAsync.
        List<string> tokens = Tokenize(normalized);
        var strippedFillers = tokens.Where(t => FillerWords.Contains(t)).ToList();
        if (strippedFillers.Count > 0)
        {
            if (Log.IsEnabled(LogLevel.Debug))
            {
                Log.SpeechFillerStripRemoved(string.Join(", ", strippedFillers));
            }
            tokens = [.. tokens.Where(t => !FillerWords.Contains(t))];
        }
        if (context.CustomFixPatterns.Count > 0)
        {
            List<string> beforeCustomFix = tokens;
            tokens = CollapseCustomFixNames(tokens, context.CustomFixPatterns);
            if (!beforeCustomFix.SequenceEqual(tokens) && Log.IsEnabled(LogLevel.Debug))
            {
                Log.SpeechCustomFixCollapse(string.Join(' ', beforeCustomFix), string.Join(' ', tokens));
            }
        }

        if (tokens.Count == 0)
        {
            return (null, new RuleMapperTrace(string.Empty, null, [], null, "no tokens after filler-strip"));
        }

        // Step 2b: rewrite known Whisper mishears of NATO phonetic words ("tingo" → "tango",
        // "gulf" → "golf") to their canonical form. Runs BEFORE callsign extraction so a
        // mispronounced suffix letter in a GA tail number gets fixed in time for
        // CallsignParser to recover the N-number. Protected against overwriting programmed
        // fix names that happen to resemble NATO words — see NatoNearMissResolver remarks.
        // We rebuild the protection set locally to guarantee the OrdinalIgnoreCase comparer
        // regardless of what the caller supplied in MapContext.ProgrammedFixes.
        var protectedFixes = new HashSet<string>(context.ProgrammedFixes, StringComparer.OrdinalIgnoreCase);
        List<string> beforeNearMiss = tokens;
        tokens = NatoNearMissResolver.Resolve(tokens, protectedFixes);
        LogTokenRewrites("NatoNearMiss", beforeNearMiss, tokens);

        // Step 3: extract callsign from leading or trailing tokens.
        string? callsign = ExtractCallsign(tokens, context.ActiveCallsigns, out int callsignStart, out int callsignEnd);
        if (callsign is not null)
        {
            List<string> consumedTokens = tokens.GetRange(callsignStart, callsignEnd - callsignStart);
            if (Log.IsEnabled(LogLevel.Debug))
            {
                Log.SpeechCallsignExtract(string.Join(' ', consumedTokens), callsign);
            }
            // Remove the callsign tokens from the list.
            tokens = RemoveRange(tokens, callsignStart, callsignEnd - callsignStart);
        }

        // Step 3b: collapse a spoken traffic callsign after "follow" / "behind" / "give way to" into
        // one ICAO token, so the single-token {callsign} slot sees the whole telephony. Runs before
        // the NATO collapse, which would otherwise eat the "november" of an N-number.
        tokens = TrafficCallsignNormalizer.Normalize(tokens, context.ActiveCallsigns);

        // Step 4: extract condition prefix ("at {fix}", "when level at {alt}", "when {condition}").
        string? conditionPrefix = ExtractConditionPrefix(tokens, out int conditionConsumed);
        if (conditionPrefix is not null)
        {
            var consumedTokens = tokens.Take(conditionConsumed).ToList();
            if (Log.IsEnabled(LogLevel.Debug))
            {
                Log.SpeechConditionPrefix(string.Join(' ', consumedTokens), conditionPrefix);
            }
            tokens = [.. tokens.Skip(conditionConsumed)];
        }

        // Step 4b: collapse NATO phonetic letter runs into taxiway-name tokens. Uses the
        // airport-scoped taxiway set from MapContext to disambiguate multi-letter names from
        // adjacent single-letter taxiways (see NatoLetterNormalizer for the full rationale).
        // Runs AFTER callsign extraction so "November 346 Golf, taxi via tango" still parses
        // the callsign correctly, and BEFORE rule matching so rules use plain single-token
        // captures against already-collapsed tokens.
        List<string> beforeNatoCollapse = tokens;
        tokens = CollapseNatoKeepingAliasFixes(tokens, context);
        if (!beforeNatoCollapse.SequenceEqual(tokens) && Log.IsEnabled(LogLevel.Debug))
        {
            Log.SpeechNatoCollapseTopologyAwareTaxiwayNames(
                string.Join(' ', beforeNatoCollapse),
                string.Join(' ', tokens),
                context.TaxiwayNames.Count
            );
        }

        // Step 4c: collapse multi-token spoken SID/STAR procedure names into the canonical
        // single-token form. Disambiguates by the trailing "arrival" / "departure" keyword so
        // "the eagul five arrival" matches only against STAR procedures and "the suzan two
        // departure" matches only against SID procedures.
        if (context.Procedures.Count > 0)
        {
            List<string> beforeProcedureCollapse = tokens;
            tokens = SidStarNameNormalizer.Collapse(tokens, context.Procedures);
            if (!beforeProcedureCollapse.SequenceEqual(tokens) && Log.IsEnabled(LogLevel.Debug))
            {
                Log.SpeechSidStarCollapseProcedures(string.Join(' ', beforeProcedureCollapse), string.Join(' ', tokens), context.Procedures.Count);
            }
        }

        // Normalized tokens snapshot for the trace — captured here so the matcher's local mutations
        // below don't influence what the trace reports as the "post-normalization" view.
        string normalizedJoined = string.Join(' ', tokens);

        // Step 5: greedy left-to-right longest-match — two-pass over the token list.
        //
        // Pass 1 runs against the tokens as-is, so rules that use SecondPassFillers as literals
        // (e.g. "cleared for takeoff") match cleanly. If pass 1 doesn't end up using any such
        // rule but the input does contain a second-pass filler — the user said something like
        // "enter right downwind for runway 28R", where "for" is conversational filler between
        // two rule literals — pass 2 strips the filler and retries. Pass 2 is preferred when it
        // produces strictly more outputs or consumes strictly more input tokens than pass 1,
        // so a "for"-rule match in pass 1 always beats an equivalent pass 2 result.
        //
        // The runwayInvalid flag is tracked per pass. It's set whenever a rule pattern-matches
        // and produces a digit-bearing {rwy} capture that isn't in MapContext.AvailableRunways and
        // can't be fuzzy-recovered (see TryMatchRule). When it holds, Map returns null — even if
        // some shorter rule still matched — because the user explicitly mentioned a runway and
        // downgrading to a runway-less rule (e.g. "ERD" instead of "ERD 28R") would silently strip
        // that mention. Returning null lets the LLM fallback recover the intended runway from
        // scenario context. A {rwy} capture with no digit ("runway", "for") is no runway mention:
        // that rule simply does not match, so a shorter or longer rule may win and nothing escalates.
        //
        // Whenever pass 2 runs, ITS flag is authoritative — win or lose. Pass 2's de-fillered
        // token stream is the truer view of the transcript, so a pass 1 artifact must not poison
        // a pass 2 that resolved the real runway. Since digit-less captures stopped flagging, no
        // known transcript sets the flag in pass 1 alone; the live direction is the veto: a pass 2
        // invalid still vetoes a tying pass 1 result ("enter right downwind for runway 274"
        // downgrades to a bare ERD in both passes — only pass 2's rule attempt ever reaches the
        // 274 capture; RunwayCapture_InvalidRunway_NoFuzzyRecovery_FailsRule pins it).
        var matchedRulesPass1 = new List<PhraseologyRule>();
        bool runwayInvalidPass1 = false;
        (List<string>? outputs, int consumedPass1) = MatchTokens(tokens, context, matchedRulesPass1, ref runwayInvalidPass1);
        List<PhraseologyRule> winningMatchedRules = matchedRulesPass1;
        bool runwayInvalid = runwayInvalidPass1;

        bool pass1UsedSecondPassFiller = matchedRulesPass1.Any(r => r.Pattern.Any(p => SecondPassFillers.Contains(p)));
        bool inputContainsSecondPassFiller = tokens.Any(t => SecondPassFillers.Contains(t));
        if (inputContainsSecondPassFiller && !pass1UsedSecondPassFiller)
        {
            var pass2Stripped = tokens.Where(t => SecondPassFillers.Contains(t)).ToList();
            if (Log.IsEnabled(LogLevel.Debug))
            {
                Log.SpeechPass2FillerStripRetryingWithRemovedPass(string.Join(", ", pass2Stripped));
            }
            var strippedTokens = tokens.Where(t => !SecondPassFillers.Contains(t)).ToList();
            var matchedRulesPass2 = new List<PhraseologyRule>();
            bool runwayInvalidPass2 = false;
            (List<string>? outputsPass2, int consumedPass2) = MatchTokens(strippedTokens, context, matchedRulesPass2, ref runwayInvalidPass2);
            runwayInvalid = runwayInvalidPass2;

            // Pass 2 wins on more outputs OR same outputs but more raw tokens consumed. Comparing
            // raw consumed counts is fair here because pass 2's input is a subset of pass 1's
            // (only the filler tokens were removed); if pass 2 consumed more, it must have matched
            // additional non-filler tokens beyond what pass 1 reached.
            if (outputsPass2.Count > outputs.Count || (outputsPass2.Count == outputs.Count && consumedPass2 > consumedPass1))
            {
                Log.SpeechPass2WinsOutputsOutputs(outputs.Count, outputsPass2.Count);
                outputs = outputsPass2;
                winningMatchedRules = matchedRulesPass2;
            }
        }

        if (runwayInvalid)
        {
            return (null, new RuleMapperTrace(normalizedJoined, conditionPrefix, [], null, "runway not in scenario"));
        }

        if (outputs.Count == 0)
        {
            return (null, new RuleMapperTrace(normalizedJoined, conditionPrefix, [], null, "no rule matched"));
        }

        string canonical = string.Join(", ", outputs);
        if (conditionPrefix is not null)
        {
            canonical = conditionPrefix + " " + canonical;
        }

        var patterns = winningMatchedRules.Select(r => string.Join(' ', r.Pattern)).ToList();
        return (new MapResult(callsign, canonical, outputs.Count), new RuleMapperTrace(normalizedJoined, conditionPrefix, patterns, canonical, null));
    }

    /// <summary>
    /// Log per-index token rewrites between two same-length lists. Used for passes like
    /// <see cref="NatoNearMissResolver"/> that produce a token-for-token rewritten output so
    /// the user can see exactly which tokens changed and what they became, rather than just
    /// a whole-list before/after diff. No-op when the lists are identical.
    /// </summary>
    private static void LogTokenRewrites(string step, List<string> before, List<string> after)
    {
        if (before.Count != after.Count)
        {
            return;
        }
        for (int i = 0; i < before.Count; i++)
        {
            if (!string.Equals(before[i], after[i], StringComparison.Ordinal) && Log.IsEnabled(LogLevel.Debug))
            {
                Log.Speech(step, before[i], after[i]);
            }
        }
    }

    /// <summary>
    /// Greedy left-to-right matching loop. Walks <paramref name="tokens"/> from start to end,
    /// emitting one canonical clause per longest-match. Mutates <paramref name="matchedRules"/>
    /// in place with the rule that produced each output (the two-pass logic in <see cref="Map"/>
    /// uses this to detect whether any matched rule literally referenced a second-pass filler).
    /// Sets <paramref name="runwayInvalid"/> to true (never resets it to false) when any rule
    /// attempt encountered an invalid <c>{rwy}</c> capture — see <see cref="TryMatchRule"/>.
    /// Returns the output list and the total number of input tokens consumed by successful
    /// matches (skipped tokens via the no-match advance and connector skip don't count).
    /// </summary>
    private static (List<string> Outputs, int TotalConsumed) MatchTokens(
        List<string> tokens,
        MapContext context,
        List<PhraseologyRule> matchedRules,
        ref bool runwayInvalid
    )
    {
        var outputs = new List<string>();
        int totalConsumed = 0;
        int idx = 0;
        while (idx < tokens.Count)
        {
            // "disregard" — controller cancels every instruction issued earlier in the same
            // transmission. Clear whatever we've parsed so far and keep going; anything after
            // "disregard" is the new, active instruction set.
            if (string.Equals(tokens[idx], "disregard", StringComparison.OrdinalIgnoreCase))
            {
                outputs.Clear();
                matchedRules.Clear();
                totalConsumed = 0;
                // Also clear the runway veto: a garbled {rwy} in a retracted clause must not null
                // out the valid instruction that follows "disregard".
                runwayInvalid = false;
                idx++;
                continue;
            }

            // Skip compound connectors between clauses.
            if (CompoundConnectors.Contains(tokens[idx]))
            {
                idx++;
                continue;
            }

            // "i say again" is the controller repeating its own message (7110.65 PCG "I SAY
            // AGAIN": "The message will be repeated"), not a request to the pilot: skip it like a
            // connector so it emits nothing and the repeated instruction that follows still matches.
            if (IsISayAgain(tokens, idx))
            {
                idx += 3;
                continue;
            }

            (string Output, int Consumed, PhraseologyRule Rule)? best = FindLongestMatch(tokens, idx, context, ref runwayInvalid);
            if (best is null)
            {
                // No rule matches here — advance one token and keep trying.
                idx++;
                continue;
            }

            outputs.Add(best.Value.Output);
            matchedRules.Add(best.Value.Rule);
            totalConsumed += best.Value.Consumed;
            if (Log.IsEnabled(LogLevel.Debug))
            {
                Log.SpeechRuleMatchConsumedTokens(string.Join(' ', best.Value.Rule.Pattern), best.Value.Output, best.Value.Consumed);
            }
            idx += best.Value.Consumed;
        }
        return (outputs, totalConsumed);
    }

    /// <summary>True when the three tokens at <paramref name="index"/> are the phrase "i say again".</summary>
    private static bool IsISayAgain(List<string> tokens, int index) =>
        (index + 2 < tokens.Count)
        && string.Equals(tokens[index], "i", StringComparison.OrdinalIgnoreCase)
        && string.Equals(tokens[index + 1], "say", StringComparison.OrdinalIgnoreCase)
        && string.Equals(tokens[index + 2], "again", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Find the best-matching rule starting at <paramref name="start"/>. "Best" prefers:
    /// <list type="number">
    ///   <item><description>More tokens consumed (longest match).</description></item>
    ///   <item><description>More literal (non-capture) tokens in the pattern — the more specific
    ///     rule wins the tie. For two rules of equal pattern length this reduces to "fewer
    ///     captures wins" (so <c>squawk vfr → SQVFR</c> beats <c>squawk {code} → SQ vfr</c>).
    ///     For a bare variadic (<c>taxi via {path...}</c>) vs. a literal-richer variadic
    ///     (<c>taxi via {path...} cross runway {crossrwy}</c>) that both greedy-consume the same
    ///     input, the literal-richer rule wins — matching on "cross runway {crossrwy}" encodes
    ///     more information about the transcript than the open-ended trailing capture does.</description></item>
    /// </list>
    /// Returns null if no rule matches. The matched rule itself is returned alongside the output
    /// + consumed count so callers (the two-pass loop) can inspect which rule fired without
    /// re-running the matcher. Sets <paramref name="runwayInvalid"/> to true (never resets to
    /// false) when any rule attempt fails the <c>{rwy}</c> validation post-pass.
    /// </summary>
    private static (string Output, int Consumed, PhraseologyRule Rule)? FindLongestMatch(
        List<string> tokens,
        int start,
        MapContext context,
        ref bool runwayInvalid
    )
    {
        (string Output, int Consumed, int LiteralCount, PhraseologyRule Rule)? best = null;
        foreach (PhraseologyRule rule in PhraseologyRules.All)
        {
            if (TryMatchRule(rule, tokens, start, context, out int consumed, out string? output, ref runwayInvalid))
            {
                int captureCount = rule.Pattern.Count(p => p.StartsWith('{') && p.EndsWith('}'));
                int literalCount = rule.Pattern.Length - captureCount;
                (string output, int consumed, int literalCount, PhraseologyRule rule) candidate = (output, consumed, literalCount, rule);
                if (best is null || consumed > best.Value.Consumed || (consumed == best.Value.Consumed && literalCount > best.Value.LiteralCount))
                {
                    best = candidate;
                }
            }
        }
        return best is null ? null : (best.Value.Output, best.Value.Consumed, best.Value.Rule);
    }

    /// <summary>
    /// Attempt to match a single rule against <paramref name="tokens"/> starting at
    /// <paramref name="start"/>. Optional tokens (<c>literal?</c>) are tried both present and
    /// absent — the first successful path wins. After captures are collected, fix-like ones
    /// are post-processed through <see cref="PhoneticFixMatcher"/> against the context's
    /// programmed fix set, and the final filled template is validated by <see cref="CommandParser"/>
    /// so noisy captures (e.g. <c>CM main</c> from "climb to main aim ...") are rejected.
    /// Sets <paramref name="runwayInvalid"/> to true (never resets it to false) when a digit-bearing
    /// <c>{rwy}</c> capture pattern-matched but failed validation against
    /// <see cref="MapContext.AvailableRunways"/>. This signal escalates all the way to
    /// <see cref="Map"/> so a shorter runway-less rule cannot silently mask a misheard runway.
    /// A <c>{rwy}</c> capture with no digit is not a runway mention: the rule fails to match
    /// without setting the flag, so another rule may win and no LLM escalation happens.
    /// </summary>
    private static bool TryMatchRule(
        PhraseologyRule rule,
        List<string> tokens,
        int start,
        MapContext context,
        out int consumed,
        out string output,
        ref bool runwayInvalid
    )
    {
        var captures = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (TryMatchPattern(rule.Pattern, 0, tokens, start, captures, out consumed))
        {
            // Post-pass: correct fix-like captures using the phonetic matcher. Runs only for
            // capture names we know represent fix references (e.g. {fix}, {current}).
            foreach (string name in FixLikeCaptureNames)
            {
                if (captures.TryGetValue(name, out string? rawValue))
                {
                    string? matched = CorrectFix(rawValue, context);
                    if (matched is not null)
                    {
                        // Only log on non-trivial rewrites — case-normalization ("cepin" →
                        // "CEPIN") is routine and doesn't need a log line per call.
                        if (!string.Equals(matched, rawValue, StringComparison.OrdinalIgnoreCase) && Log.IsEnabled(LogLevel.Debug))
                        {
                            Log.SpeechFixCorrectPhoneticMatchToProgrammed(rawValue, matched);
                        }
                        captures[name] = matched;
                    }
                }
            }

            // Post-pass: validate runway-like captures against the scenario runway list. Skipped
            // when context.AvailableRunways is empty (tests, headless, NavDb not yet loaded).
            // First try deterministic fuzzy recovery (TryRecoverRunway): catches the most common
            // Whisper mishears like "288" → "28R" (trailing 8 is a misheard "right") without
            // having to involve the LLM at all. If recovery fails, escalate runwayInvalid so Map
            // returns null and the LLM fallback gets a chance to recover with full transcript
            // context. Captures are stored case-sensitive ("28R") because runway tokens are
            // emitted by AtcNumberParser.NormalizeDigits with intentional uppercase suffixes;
            // the membership check inside TryRecoverRunway is case-insensitive to be safe.
            if (context.AvailableRunways.Count > 0)
            {
                foreach (string name in RunwayLikeCaptureNames)
                {
                    if (captures.TryGetValue(name, out string? rawValue))
                    {
                        // A word with no digit ("runway" in "cleared visual approach runway 28R") is
                        // not a runway mention at all, so this candidate simply does not match. Only
                        // a digit-bearing mishear ("274") vetoes the transcript below.
                        if (!rawValue.Any(char.IsDigit))
                        {
                            output = "";
                            return false;
                        }
                        string? recovered = TryRecoverRunway(rawValue, context.AvailableRunways);
                        if (recovered is null)
                        {
                            Log.SpeechRunwayRecoverFailedNotInScenario(rawValue);
                            runwayInvalid = true;
                            output = "";
                            return false;
                        }
                        if (!string.Equals(recovered, rawValue, StringComparison.Ordinal))
                        {
                            Log.SpeechRunwayRecoverFuzzyMatchedToScenario(rawValue, recovered);
                            captures[name] = recovered;
                        }
                    }
                }
            }

            // Post-pass: a traffic {callsign} capture names an aircraft, and every callsign the
            // pipeline produces carries a flight number or tail digits (TrafficCallsignNormalizer has
            // already collapsed a spoken telephony into one ICAO token). A word with no digit ("the"
            // in "behind the landing traffic") is not a callsign, so the rule does not match.
            if (captures.TryGetValue("callsign", out string? callsignCapture) && !callsignCapture.Any(char.IsDigit))
            {
                Log.SpeechCallsignCaptureHasNoDigitNot(callsignCapture);
                output = "";
                return false;
            }

            // Post-pass: rewrite cardinal-direction captures to their canonical letter form (N/S/E/W).
            // Failing the rule (instead of emitting the raw word) lets the greedy matcher skip
            // the nonsense combination and the LLM fallback get a shot at it.
            foreach (string name in CardinalCaptureNames)
            {
                if (captures.TryGetValue(name, out string? rawValue))
                {
                    string? letter = AtcNumberParser.TryResolveCardinalLetter(rawValue);
                    if (letter is null)
                    {
                        Log.SpeechCardinalResolveFailedNotACardinal(rawValue);
                        output = "";
                        return false;
                    }
                    Log.SpeechCardinalResolve(rawValue, letter);
                    captures[name] = letter;
                }
            }

            // Post-pass: validate taxiway captures.
            //   Always-on length+alphanumeric sanity check (rejects regular English words like
            //     "hitting" / "harriet" — real taxiway names are 1-4 alphanumeric chars).
            //   Set-membership check against MapContext.TaxiwayNames when populated — skipped
            //     for empty-context tests (mirrors runway/procedure validation skip behavior).
            foreach (string name in TaxiwayLikeCaptureNames)
            {
                if (captures.TryGetValue(name, out string? rawValue))
                {
                    if (!IsPlausibleTaxiwayName(rawValue))
                    {
                        Log.SpeechTaxiwayValidateFailedLengthCharsetSanity(rawValue);
                        output = "";
                        return false;
                    }
                    string upper = rawValue.ToUpperInvariant();
                    if (context.TaxiwayNames.Count > 0 && !context.TaxiwayNames.Contains(upper))
                    {
                        Log.SpeechTaxiwayValidateFailedNotInScenario(rawValue);
                        output = "";
                        return false;
                    }
                    captures[name] = upper;
                }
            }

            // Post-pass: the "climb via {viaword}" catch-all takes one arbitrary word to recover a
            // garbled SID name. Reject it when that word is a clearance keyword or a numeric /
            // flight-level token ("climb via except maintain ..." and "climb via one zero thousand"
            // are not cab climb-via instructions), and when "departure" follows within two tokens —
            // the SID-name form ("climb via the OSHEN one departure") keeps its procedure validation
            // and falls through to the LLM when the spoken name is not a known SID.
            if (captures.TryGetValue("viaword", out string? viaWord))
            {
                int next = start + consumed;
                bool followedByDeparture =
                    ((next < tokens.Count) && string.Equals(tokens[next], "departure", StringComparison.OrdinalIgnoreCase))
                    || (((next + 1) < tokens.Count) && string.Equals(tokens[next + 1], "departure", StringComparison.OrdinalIgnoreCase));
                if (ClimbViaWordStopWords.Contains(viaWord) || IsDigitString(viaWord) || followedByDeparture)
                {
                    Log.SpeechClimbViaWordIsAClearanceKeyword(viaWord);
                    output = "";
                    return false;
                }
            }

            // Post-pass: re-join parking / spot names and validate them against the loaded layout
            // (or, with no layout, against the shape of a real name). Anything else rejects the
            // rule so the LLM fallback gets the transcript.
            foreach (string name in DestinationNameCaptureNames)
            {
                if (captures.TryGetValue(name, out string? rawValue))
                {
                    string? resolved = ResolveDestinationName(rawValue, name, context.DestinationNames);
                    if (resolved is null)
                    {
                        Log.SpeechDestinationNameIsNotAParking(rawValue);
                        output = "";
                        return false;
                    }
                    captures[name] = resolved;
                }
            }

            // Post-pass: validate SID/STAR procedure captures against MapContext.Procedures.
            // SidStarNameNormalizer collapses spoken procedure names into the canonical token
            // before rule matching; any {sid}/{star} capture that didn't come from that collapse
            // (raw token like "apple") would otherwise produce nonsense canonicals like "JARR APPLE"
            // because ParseJarr doesn't validate the STAR ID. Rejecting the rule lets the LLM
            // fallback recover from procedure mishears.
            if (context.Procedures.Count > 0)
            {
                foreach ((string? name, ProcedureKind expectedKind) in ProcedureLikeCaptureNames)
                {
                    if (captures.TryGetValue(name, out string? rawValue))
                    {
                        string upper = rawValue.ToUpperInvariant();
                        bool isKnown = false;
                        foreach (ProcedurePattern p in context.Procedures)
                        {
                            if (p.Kind == expectedKind && p.CanonicalName.Equals(upper, StringComparison.OrdinalIgnoreCase))
                            {
                                isKnown = true;
                                break;
                            }
                        }
                        if (!isKnown)
                        {
                            Log.SpeechProcedureValidateFailedNotAKnown(rawValue, expectedKind);
                            output = "";
                            return false;
                        }
                        captures[name] = upper;
                    }
                }
            }

            string filled = FillTemplate(rule.OutputTemplate, LowApproachAltitudeToken(rule.Type, captures));
            // Validate the filled canonical via the same compound parser the terminal input uses.
            // ParseCompound expands shorthand forms (SPD X UNTIL Y → SPD X; AT Y RNS) and handles
            // ;/, separators, so compound rule outputs validate the same way the dispatcher
            // will see them. Single-clause outputs work too — ParseCompound delegates to Parse
            // when there are no separators. Catches Whisper mistranscriptions like "climb to main
            // aim flight level tree five zero" where "{alt}" would capture "main" and produce
            // the nonsense canonical "CM main".
            if (!CommandParser.ParseCompound(filled).IsSuccess)
            {
                output = "";
                return false;
            }
            output = filled;
            return true;
        }
        output = "";
        return false;
    }

    /// <summary>
    /// The fix a captured word names, or null to keep the word. A stand-in fix (<see cref="MapContext.StandInFixes"/>) is itself
    /// without asking <see cref="PhoneticFixMatcher"/>, and a word the matcher would correct to one is kept as it was typed.
    /// </summary>
    private static string? CorrectFix(string word, MapContext context)
    {
        if (context.StandInFixes.Contains(word))
        {
            return word.ToUpperInvariant();
        }

        string? matched = PhoneticFixMatcher.TryMatch(word, context.ProgrammedFixes);
        return ((matched is not null) && context.StandInFixes.Contains(matched)) ? null : matched;
    }

    /// <summary>
    /// Test-only wrapper around <see cref="TryMatchPattern"/>. Returns the captures dictionary
    /// when the pattern matches from position 0, or null on failure. Allows unit tests to
    /// exercise the variadic / optional-literal matcher in isolation without constructing a
    /// full rule + token pipeline.
    /// </summary>
    internal static Dictionary<string, string>? TryMatchPatternForTests(string[] pattern, List<string> tokens)
    {
        var captures = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        return TryMatchPattern(pattern, 0, tokens, 0, captures, out _) ? captures : null;
    }

    /// <summary>
    /// Recursive pattern matcher. Handles optional-token branching by trying both present-and-absent
    /// paths. Depth is bounded by pattern length, so recursion is cheap.
    /// </summary>
    private static bool TryMatchPattern(
        string[] pattern,
        int patternIdx,
        List<string> tokens,
        int tokenIdx,
        Dictionary<string, string> captures,
        out int consumed
    )
    {
        consumed = 0;
        int startTokenIdx = tokenIdx;

        while (patternIdx < pattern.Length)
        {
            string p = pattern[patternIdx];

            // Variadic capture group {name...} — consumes one-or-more consecutive tokens into
            // a single space-joined capture. When the variadic is the last token in the pattern,
            // it greedy-consumes all remaining input. When followed by another pattern token,
            // that next token MUST be a required literal (no captures, no optional) — the matcher
            // walks forward to the first occurrence of that literal and captures up to but not
            // including it. Minimum consumed tokens: 1. A variadic must match at least one token.
            if (p.StartsWith('{') && p.EndsWith("...}", StringComparison.Ordinal))
            {
                string name = p[1..^4];
                if (tokenIdx >= tokens.Count)
                {
                    return false;
                }

                if (patternIdx + 1 >= pattern.Length)
                {
                    // Last pattern token — greedy-consume all remaining input tokens.
                    List<string> collected = tokens.GetRange(tokenIdx, tokens.Count - tokenIdx);
                    captures[name] = string.Join(' ', collected);
                    tokenIdx = tokens.Count;
                    patternIdx++;
                    continue;
                }

                string next = pattern[patternIdx + 1];
                if (next.StartsWith('{') || next.EndsWith('?'))
                {
                    throw new InvalidOperationException($"Variadic capture '{p}' must be followed by a required literal, got '{next}'.");
                }

                // Scan forward for the first token matching the next literal — must be AFTER
                // tokenIdx to guarantee at least one captured token.
                int scan = tokenIdx + 1;
                while (scan < tokens.Count && !string.Equals(tokens[scan], next, StringComparison.OrdinalIgnoreCase))
                {
                    scan++;
                }
                if (scan >= tokens.Count)
                {
                    return false;
                }

                List<string> captured = tokens.GetRange(tokenIdx, scan - tokenIdx);
                captures[name] = string.Join(' ', captured);
                tokenIdx = scan;
                patternIdx++;
                continue;
            }

            // Capture group {name}
            if (p.StartsWith('{') && p.EndsWith('}'))
            {
                if (tokenIdx >= tokens.Count)
                {
                    return false;
                }
                string name = p[1..^1];
                captures[name] = tokens[tokenIdx];
                tokenIdx++;
                patternIdx++;
                continue;
            }

            // Optional literal: literal?
            if (p.EndsWith('?'))
            {
                string literal = p[..^1];
                // Try matching the optional token present first. If it matches, we consume
                // it; if not, we skip it. In both branches we recurse on the remaining pattern.
                if (tokenIdx < tokens.Count && string.Equals(tokens[tokenIdx], literal, StringComparison.OrdinalIgnoreCase))
                {
                    // Present branch
                    var captureSnapshot = new Dictionary<string, string>(captures, StringComparer.OrdinalIgnoreCase);
                    if (TryMatchPattern(pattern, patternIdx + 1, tokens, tokenIdx + 1, captureSnapshot, out int subConsumed))
                    {
                        foreach (KeyValuePair<string, string> kvp in captureSnapshot)
                        {
                            captures[kvp.Key] = kvp.Value;
                        }
                        consumed = tokenIdx + 1 + subConsumed - startTokenIdx;
                        return true;
                    }
                }
                // Absent branch — fall through to next pattern token without consuming.
                patternIdx++;
                continue;
            }

            // Required literal
            if (tokenIdx >= tokens.Count || !string.Equals(tokens[tokenIdx], p, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }
            tokenIdx++;
            patternIdx++;
        }

        consumed = tokenIdx - startTokenIdx;
        return true;
    }

    /// <summary>
    /// A restricted low approach's spoken altitude ("at or above six hundred", captured as feet) as the token LA reads back
    /// as those feet (<see cref="AltitudeResolver.FormatFeetToken"/>: LA 006, LA 1500); every other rule's captures unchanged.
    /// </summary>
    private static Dictionary<string, string> LowApproachAltitudeToken(CanonicalCommandType type, Dictionary<string, string> captures)
    {
        if (
            (type != CanonicalCommandType.LowApproach)
            || !captures.TryGetValue("alt", out string? alt)
            || !int.TryParse(alt, NumberStyles.None, CultureInfo.InvariantCulture, out int feet)
        )
        {
            return captures;
        }

        return new Dictionary<string, string>(captures) { ["alt"] = AltitudeResolver.FormatFeetToken(feet) };
    }

    private static string FillTemplate(string template, Dictionary<string, string> captures)
    {
        string result = template;
        foreach (KeyValuePair<string, string> kvp in captures)
        {
            result = result.Replace("{" + kvp.Key + "}", kvp.Value, StringComparison.OrdinalIgnoreCase);
        }
        return result;
    }

    /// <summary>
    /// Try to find a callsign in either the leading or trailing tokens. Returns the ICAO form
    /// and the token index range (exclusive end) to remove from the working token list.
    /// </summary>
    private static string? ExtractCallsign(List<string> tokens, IReadOnlyCollection<string> activeCallsigns, out int start, out int end)
    {
        start = 0;
        end = 0;

        // Reassemble the token list as a space-separated string so CallsignParser can tokenize
        // it the same way it does standalone transcripts. This keeps both extractors in sync.
        string joined = string.Join(' ', tokens);
        CallsignParser.ParsedCallsign? leading = CallsignParser.TryParseLeading(joined, activeCallsigns);
        if (leading is not null)
        {
            start = 0;
            end = leading.TokensConsumed;
            return leading.IcaoCallsign;
        }

        CallsignParser.ParsedCallsign? trailing = CallsignParser.TryParseTrailing(joined, activeCallsigns);
        if (trailing is not null)
        {
            int trailingStart = tokens.Count - trailing.TokensConsumed;

            // "taxi to parking bravo one two" / "… parking sierra bravo echo four": the tokens after
            // "parking" / "spot" are the position's name, which an airline telephony plus digits also
            // spells ("Bravo" = BRV, "Echo" = ECS, "Delta" = DAL). Directly after the noun the name
            // reading always wins — a bare noun with no name is never a valid clearance. Deeper in the
            // name the callsign reading wins only when that callsign is actually on frequency.
            if (IsInsideDestinationName(tokens, trailingStart, out bool directlyAfterNoun))
            {
                bool onFrequency = activeCallsigns.Contains(trailing.IcaoCallsign, StringComparer.OrdinalIgnoreCase);
                if (directlyAfterNoun || !onFrequency)
                {
                    LogPositionNameNotCallsign(tokens, trailingStart, trailing.IcaoCallsign);
                    return null;
                }
            }

            start = trailingStart;
            end = tokens.Count;
            return trailing.IcaoCallsign;
        }

        return null;
    }

    private static void LogPositionNameNotCallsign(List<string> tokens, int trailingStart, string callsign)
    {
        if (Log.IsEnabled(LogLevel.Debug))
        {
            Log.SpeechCallsignExtractAfterParkingSpotRead(string.Join(' ', tokens.Skip(trailingStart)), callsign);
        }
    }

    /// <summary>
    /// True when <paramref name="index"/> lies inside a destination name: walking back from it reaches
    /// one of <see cref="PhraseologyRules.DestinationNouns"/> before any route word. A name runs to the
    /// end of the transcript or to the next "via", so anything between the noun and the index is name.
    /// </summary>
    private static bool IsInsideDestinationName(List<string> tokens, int index, out bool directlyAfterNoun)
    {
        directlyAfterNoun = false;
        for (int i = index - 1; i >= 0; i--)
        {
            if (PhraseologyRules.DestinationNouns.Contains(tokens[i]))
            {
                directlyAfterNoun = i == index - 1;
                return true;
            }

            if (DestinationNameStopWords.Contains(tokens[i]))
            {
                return false;
            }
        }

        return false;
    }

    /// <summary>
    /// Parse condition prefixes at the start of the token list. Supported:
    /// <list type="bullet">
    ///   <item><description><c>at {fix}</c> → <c>AT {fix}</c></description></item>
    ///   <item><description><c>when level at? {alt}</c> → <c>LV {alt}</c></description></item>
    /// </list>
    /// </summary>
    private static string? ExtractConditionPrefix(List<string> tokens, out int consumed)
    {
        consumed = 0;
        if (tokens.Count < 2)
        {
            return null;
        }

        // "at {fix}" — but be careful: "at" is a short, common word and we want to avoid false
        // matches in non-condition contexts. Only match if the next token is not a digit string
        // (digit strings signal a normalized number, which would mean "at 5000" = level condition
        // not fix condition — handled by the other branch).
        if (string.Equals(tokens[0], "at", StringComparison.OrdinalIgnoreCase))
        {
            string next = tokens[1];
            if (next.Length > 0 && !char.IsDigit(next[0]))
            {
                consumed = 2;
                return $"AT {next.ToUpperInvariant()}";
            }
        }

        // "when level {alt}" or "when level at {alt}"
        if (
            tokens.Count >= 3
            && string.Equals(tokens[0], "when", StringComparison.OrdinalIgnoreCase)
            && string.Equals(tokens[1], "level", StringComparison.OrdinalIgnoreCase)
        )
        {
            int altIdx = 2;
            if (altIdx < tokens.Count && string.Equals(tokens[altIdx], "at", StringComparison.OrdinalIgnoreCase))
            {
                altIdx++;
            }
            if (altIdx < tokens.Count && IsDigitString(tokens[altIdx]))
            {
                consumed = altIdx + 1;
                return $"LV {tokens[altIdx]}";
            }
        }

        return null;
    }

    /// <summary>
    /// Membership check across the union of every airport's runway list in
    /// <see cref="MapContext.AvailableRunways"/>. Returns true if <paramref name="runway"/> appears
    /// in any airport's list (case-insensitive). Called from the runway-validation post-pass in
    /// <see cref="TryMatchRule"/> to drop rule matches that captured a Whisper mishear.
    /// </summary>
    private static bool IsKnownRunway(string runway, IReadOnlyDictionary<string, IReadOnlyList<string>> availableRunways)
    {
        if (string.IsNullOrEmpty(runway))
        {
            return false;
        }

        foreach (IReadOnlyList<string> runwayList in availableRunways.Values)
        {
            foreach (string candidate in runwayList)
            {
                if (string.Equals(candidate, runway, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }
        }

        return false;
    }

    /// <summary>
    /// Try to deterministically snap a captured runway token to a real runway in
    /// <paramref name="availableRunways"/>. Returns the captured value unchanged if it's already
    /// real, the recovered value if a high-confidence fuzzy match is found, or null when no
    /// recovery is possible (in which case the rule mapper escalates to the LLM fallback).
    ///
    /// Recovery patterns, in order:
    /// <list type="number">
    ///   <item>Exact membership — already a real runway, no change needed.</item>
    ///   <item><b>3-digit "NNX" → "NN" + suffix.</b> Whisper mishears "right" as "eight"
    ///     (both rhyme with /aɪt/ ~ /eɪt/), so a 3-digit runway with trailing 8 almost
    ///     always means an R-suffixed runway — strongest signal. Trailing 0 weakly suggests
    ///     L (sometimes "left" is mis-transcribed as "oh") with C as a secondary fallback.
    ///     Other trailing digits have no reliable phonetic mapping; we still try the bare
    ///     base ("NN") in case the airport has a suffix-less runway at that number.</item>
    ///   <item><b>"NL" (single digit + letter) → "0NL".</b> Single-digit padding for cases
    ///     where AtcNumberParser produced a digit-only token before the suffix (mostly
    ///     covered by CollapseRunwayDesignators, but defence-in-depth).</item>
    ///   <item><b>"N" (single digit, no suffix) → "0N".</b> Same as above for bare numbers.</item>
    /// </list>
    /// Designed to be conservative: returns null instead of making a low-confidence guess, so
    /// the LLM fallback (which has the full transcript) can take over for ambiguous cases.
    /// </summary>
    internal static string? TryRecoverRunway(string captured, IReadOnlyDictionary<string, IReadOnlyList<string>> availableRunways)
    {
        if (string.IsNullOrEmpty(captured))
        {
            return null;
        }

        string upper = captured.ToUpperInvariant();
        if (IsKnownRunway(upper, availableRunways))
        {
            return upper;
        }

        // Pattern 1: 3-digit token (e.g. "288") — likely a misheard "NN" + suffix letter.
        if (upper.Length == 3 && upper.All(char.IsDigit))
        {
            string basePart = upper[..2];
            char trailing = upper[2];

            // Phonetic suffix hints, ordered by confidence. The 8 → R mapping is the load-bearing
            // case (right/eight rhyme); the 0 → L/C mapping is a much weaker fallback for the
            // rare case where Whisper drops the suffix word into a digit slot.
            char[] suffixHints = trailing switch
            {
                '8' => ['R'],
                '0' => ['L', 'C'],
                _ => [],
            };

            foreach (char hint in suffixHints)
            {
                string candidate = basePart + hint;
                if (IsKnownRunway(candidate, availableRunways))
                {
                    return candidate;
                }
            }

            // Last resort: try the bare base ("30" from "300") in case the airport has a
            // suffix-less runway at that number.
            if (IsKnownRunway(basePart, availableRunways))
            {
                return basePart;
            }

            return null;
        }

        // Pattern 2: single digit + suffix letter (e.g. "9R") — pad to "09R".
        if (upper.Length == 2 && char.IsDigit(upper[0]) && (upper[1] == 'L' || upper[1] == 'C' || upper[1] == 'R'))
        {
            string padded = "0" + upper;
            if (IsKnownRunway(padded, availableRunways))
            {
                return padded;
            }
            return null;
        }

        // Pattern 3: single bare digit (e.g. "9") — pad to "09".
        if (upper.Length == 1 && char.IsDigit(upper[0]))
        {
            string padded = "0" + upper;
            if (IsKnownRunway(padded, availableRunways))
            {
                return padded;
            }
            return null;
        }

        return null;
    }

    /// <summary>
    /// "B 12" → "B12", "cargo 1" → "CARGO1", "41 dash 10" → "41-10", then validated. With a loaded layout
    /// the joined name must be one of its parking / spot / helipad names — "spot seven" also resolves to a
    /// layout's "SPOT7" (PHL names its spots that way). With no layout, the name must merely look like a
    /// code: 1-9 letters, digits and dashes, and not a letters-only English word longer than a ramp code
    /// ("GA", "FBO"). Null when the capture swallowed a route word or fails validation.
    /// </summary>
    public static string? ResolveDestinationName(string spokenName, string captureName, IReadOnlySet<string> layoutNames)
    {
        string[] parts = spokenName.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (parts.Any(DestinationNameStopWords.Contains))
        {
            return null;
        }

        string joined = string.Concat(parts.Select(p => string.Equals(p, "dash", StringComparison.OrdinalIgnoreCase) ? "-" : p)).ToUpperInvariant();
        if (joined.Length is < 1 or > 9 || !joined.Any(char.IsLetterOrDigit) || !joined.All(c => char.IsLetterOrDigit(c) || c == '-'))
        {
            return null;
        }

        if (layoutNames.Count > 0)
        {
            if (layoutNames.Contains(joined))
            {
                return joined;
            }

            string nounPrefixed = captureName.ToUpperInvariant() + joined;
            return layoutNames.Contains(nounPrefixed) ? nounPrefixed : null;
        }

        return (!joined.Any(char.IsDigit) && joined.Length > 3) ? null : joined;
    }

    /// <summary>
    /// Sanity-check that a captured taxiway token looks like a real taxiway identifier. Real
    /// taxiway names are 1-2 short letters ("A", "Y", "CC", "AY") OR letter+digit alphanumerics
    /// up to 4 chars ("B5", "A12", "GA13"). Pure-letter tokens of 3-4 chars are almost always
    /// Whisper transcribing a regular English word into the slot ("when", "able", "look"), so we
    /// reject them — real NATO-spoken taxiway letters get collapsed by NatoLetterNormalizer to
    /// 1-2 chars before reaching this validation.
    /// </summary>
    private static bool IsPlausibleTaxiwayName(string token)
    {
        if (token.Length is < 1 or > 4)
        {
            return false;
        }
        bool hasDigit = false;
        foreach (char c in token)
        {
            if (!char.IsLetterOrDigit(c))
            {
                return false;
            }
            if (char.IsDigit(c))
            {
                hasDigit = true;
            }
        }
        // Pure-letter taxiway names are constrained to 1-2 chars (post-NATO-collapse). Anything
        // 3+ chars must contain at least one digit to be plausible.
        return hasDigit || token.Length <= 2;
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
        // Tokens are NOT lowercased: AtcNumberParser.NormalizeDigits already emits lowercase
        // input, and the only mixed-case tokens are runway designators (e.g. "28R") that
        // CollapseRunwayDesignators inserted with intentional uppercase suffixes. Re-lowercasing
        // here would clobber those, breaking {rwy} captures that flow through to canonical
        // output. Pattern matching, filler matching, and connector matching all use
        // OrdinalIgnoreCase comparisons so case preservation here is safe.
        var tokens = new List<string>();
        int start = -1;
        for (int i = 0; i < transcript.Length; i++)
        {
            char c = transcript[i];
            if (char.IsLetterOrDigit(c))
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
                    tokens.Add(transcript[start..i]);
                    start = -1;
                }
            }
        }
        if (start != -1)
        {
            tokens.Add(transcript[start..]);
        }
        return tokens;
    }

    private static List<string> RemoveRange(List<string> tokens, int start, int count)
    {
        var copy = new List<string>(tokens.Count - count);
        for (int i = 0; i < tokens.Count; i++)
        {
            if (i < start || i >= start + count)
            {
                copy.Add(tokens[i]);
            }
        }
        return copy;
    }

    /// <summary>
    /// Collapse "NN left/right/center" into "NNL/NNR/NNC" so rules can capture a single runway
    /// designator token. Also handles "NN l" / "NN r" / "NN c" short forms.
    /// </summary>
    /// <summary>
    /// Collapses split runway designator tokens into single canonical tokens: <c>["28", "right"]</c>
    /// → <c>["28R"]</c>, <c>["18", "left"]</c> → <c>["18L"]</c>, <c>["27", "center"]</c> → <c>["27C"]</c>.
    /// Internal so <see cref="AtcNumberParser.NormalizeDigits"/> can call this as part of its
    /// pipeline; that way both the rule engine path and the LLM fallback see the canonical
    /// runway form ("runway 28R") rather than the split form ("runway 28 right").
    /// </summary>
    internal static List<string> CollapseRunwayDesignators(List<string> tokens)
    {
        var output = new List<string>(tokens.Count);
        int i = 0;
        while (i < tokens.Count)
        {
            if (i + 1 < tokens.Count && IsDigitString(tokens[i]))
            {
                char? suffix = MatchRunwaySuffixWord(tokens[i + 1]);
                if (suffix is not null)
                {
                    // Zero-pad single-digit runway numbers: real-world designators are always
                    // two digits ("01R" not "1R", "09L" not "9L"). Whisper transcribes "one right"
                    // as ["one", "right"] → ["1", "right"], and we need to emit "01R" so the
                    // {rwy} capture matches the airport's actual runway list.
                    string digits = tokens[i].Length == 1 ? "0" + tokens[i] : tokens[i];
                    // Trim 3+ digit prefixes back to 2 digits: real runway numbers are 01-36, so
                    // any longer digit token followed by a suffix word is a Whisper mishear. The
                    // load-bearing case is "two eight right" → Whisper doubles up the eight/right
                    // homophone and emits "two eight eight right" → AtcNumberParser concatenates
                    // to "288" → without this trim we'd emit "288R" which fails all runway
                    // validation. Real runways max at 36, so the trim is unconditionally correct
                    // in the controller-facing suffix context — no heuristic guessing required.
                    if (digits.Length > 2)
                    {
                        digits = digits[..2];
                    }
                    output.Add(digits + suffix);
                    i += 2;
                    continue;
                }
            }
            output.Add(tokens[i]);
            i++;
        }
        return output;
    }

    /// <summary>
    /// Maps a post-digit token to a runway suffix letter, including common Whisper mishears.
    /// Only invoked when the previous token is a digit string, so the collision risk with
    /// non-runway uses of these words is low — almost any word after a number in spoken ATC
    /// is a runway suffix. We use suffix-string matching ("ight" / "ite" / "ate" / "eft") rather
    /// than an exact vocabulary because Whisper produces a long tail of mishears that all share
    /// the same rime as the original word: "right" rhymes with tight/kite/bright/light/might/
    /// sight (-ight), with bite/rite/site/white (-ite), and — in practice — with rate/gate/late
    /// (-ate) when Whisper swaps the /aɪ/ diphthong for /eɪ/. "left" rhymes with deft/weft/
    /// cleft/theft (-eft). Anchoring on the rhyming suffix catches the whole tail without us
    /// having to maintain a static list. "center" / "centre" stays as an exact match because no
    /// common Whisper mishears share its ending.
    /// </summary>
    private static char? MatchRunwaySuffixWord(string token)
    {
        // Exact short forms first — these are the production cases the rule engine has always
        // accepted. "left", "right", "center", and their single-letter aliases.
        switch (token)
        {
            case "left":
            case "l":
                return 'L';
            case "right":
            case "r":
                return 'R';
            case "center":
            case "centre":
            case "c":
                return 'C';
        }

        // EndsWith-based fuzzy matching for Whisper mishears. Token must be 3-6 chars: at least 3
        // ("ight" is 4, "eft"/"ite"/"ate" are 3) to avoid trivial collisions on single letters,
        // and at most 6 because every real runway-suffix mishear is a short one-syllable word
        // (right/bright/tight/light/sight/might, kite/bite/rite/white, rate/gate/late, cleft/theft —
        // all <= 6). Longer words that happen to share the rime are normal ATC vocabulary, not
        // mishears: "expedite" (8, "climb and maintain five thousand, expedite") and "tonight" (7)
        // must NOT be eaten as a suffix and fused with the preceding altitude into a bogus runway.
        // The "ight" / "ite" / "ate" / "eft" rimes are not naturally produced by spoken ATC
        // after a number, so within the length bound the false-positive risk is negligible.
        //   "ite"  catches kite/bite/mite/rite/site/white — Whisper sometimes drops the trailing
        //          "gh" from "right" before the "t", producing "rite" / "kite".
        //   "ate"  catches rate/gate/late/mate — Whisper swaps the vowel from /aɪt/ (right) to
        //          /eɪt/ (rate) when the audio is noisy or the speaker clips the diphthong.
        //          The matcher only fires after a digit token, so English words ending in -ate
        //          (late, state, great, create) essentially never appear in that position in
        //          ATC phraseology.
        if (token.Length is >= 3 and <= 6)
        {
            if (
                token.EndsWith("ight", StringComparison.Ordinal)
                || token.EndsWith("ite", StringComparison.Ordinal)
                || token.EndsWith("ate", StringComparison.Ordinal)
            )
            {
                return 'R';
            }
            if (token.EndsWith("eft", StringComparison.Ordinal))
            {
                return 'L';
            }
        }

        return null;
    }

    /// <summary>
    /// Runs <see cref="NatoLetterNormalizer.Collapse"/> around any programmed fix spelled like a NATO
    /// input alias ("alfa", "juliet"): the alias collapses to its letter everywhere else, but a fix of
    /// that name stays the fix. Canonical NATO words collapse as before, programmed or not.
    /// </summary>
    private static List<string> CollapseNatoKeepingAliasFixes(List<string> tokens, MapContext context)
    {
        var aliasFixes = new HashSet<string>(
            context.ProgrammedFixes.Where(f => NatoPhoneticAlphabet.TryGetLetter(f, out _) && !NatoPhoneticAlphabet.WordSet.Contains(f)),
            StringComparer.OrdinalIgnoreCase
        );
        if (aliasFixes.Count == 0)
        {
            return NatoLetterNormalizer.Collapse(tokens, context.TaxiwayNames);
        }

        var result = new List<string>(tokens.Count);
        int segmentStart = 0;
        for (int i = 0; i <= tokens.Count; i++)
        {
            if ((i < tokens.Count) && !aliasFixes.Contains(tokens[i]))
            {
                continue;
            }
            result.AddRange(NatoLetterNormalizer.Collapse(tokens.GetRange(segmentStart, i - segmentStart), context.TaxiwayNames));
            if (i < tokens.Count)
            {
                result.Add(tokens[i]);
            }
            segmentStart = i + 1;
        }
        return result;
    }

    /// <summary>
    /// Greedy longest-match substitution of custom-fix spoken phrases into canonical-alias
    /// tokens. At each position in the transcript, try every registered pattern and substitute
    /// the longest one that matches. Patterns are pre-sorted longest-first by
    /// <c>NavigationDatabase.LoadCustomFixes</c> so the first hit is always the greediest.
    ///
    /// After this pass, the transcript's natural-language phrase ("the runway 30 numbers") has
    /// been replaced with a single token ("OAK30NUM") that downstream <c>{fix}</c> rule captures
    /// treat like any other fix identifier.
    /// </summary>
    internal static List<string> CollapseCustomFixNames(List<string> tokens, IReadOnlyList<CustomFixSpeechPattern> patterns)
    {
        if (patterns.Count == 0)
        {
            return tokens;
        }

        var output = new List<string>(tokens.Count);
        int i = 0;
        while (i < tokens.Count)
        {
            CustomFixSpeechPattern? matched = null;
            foreach (CustomFixSpeechPattern pattern in patterns)
            {
                if (pattern.Tokens.Count == 0 || i + pattern.Tokens.Count > tokens.Count)
                {
                    continue;
                }

                bool allMatch = true;
                for (int k = 0; k < pattern.Tokens.Count; k++)
                {
                    if (!string.Equals(tokens[i + k], pattern.Tokens[k], StringComparison.OrdinalIgnoreCase))
                    {
                        allMatch = false;
                        break;
                    }
                }

                if (allMatch)
                {
                    matched = pattern;
                    break;
                }
            }

            if (matched is not null)
            {
                output.Add(matched.CanonicalAlias);
                i += matched.Tokens.Count;
                continue;
            }

            output.Add(tokens[i]);
            i++;
        }

        return output;
    }
}

internal static partial class PhraseologyMapperLog
{
    [LoggerMessage(Level = LogLevel.Debug, Message = "[Speech] NumberNormalize: \"{Before}\" → \"{After}\"")]
    internal static partial void SpeechNumberNormalize(this ILogger logger, string before, string after);

    [LoggerMessage(Level = LogLevel.Debug, Message = "[Speech] FillerStrip: removed [{Fillers}]")]
    internal static partial void SpeechFillerStripRemoved(this ILogger logger, string fillers);

    [LoggerMessage(Level = LogLevel.Debug, Message = "[Speech] CustomFixCollapse: \"{Before}\" → \"{After}\"")]
    internal static partial void SpeechCustomFixCollapse(this ILogger logger, string before, string after);

    [LoggerMessage(Level = LogLevel.Debug, Message = "[Speech] CallsignExtract: \"{Spoken}\" → {Icao}")]
    internal static partial void SpeechCallsignExtract(this ILogger logger, string spoken, string icao);

    [LoggerMessage(Level = LogLevel.Debug, Message = "[Speech] ConditionPrefix: \"{Spoken}\" → {Canonical}")]
    internal static partial void SpeechConditionPrefix(this ILogger logger, string spoken, string canonical);

    [LoggerMessage(Level = LogLevel.Debug, Message = "[Speech] NatoCollapse: \"{Before}\" → \"{After}\" (topology-aware, {Count} taxiway names)")]
    internal static partial void SpeechNatoCollapseTopologyAwareTaxiwayNames(this ILogger logger, string before, string after, int count);

    [LoggerMessage(Level = LogLevel.Debug, Message = "[Speech] SidStarCollapse: \"{Before}\" → \"{After}\" ({Count} procedures)")]
    internal static partial void SpeechSidStarCollapseProcedures(this ILogger logger, string before, string after, int count);

    [LoggerMessage(Level = LogLevel.Debug, Message = "[Speech] Pass2FillerStrip: retrying with [{Fillers}] removed (pass 1 did not consume them)")]
    internal static partial void SpeechPass2FillerStripRetryingWithRemovedPass(this ILogger logger, string fillers);

    [LoggerMessage(Level = LogLevel.Debug, Message = "[Speech] Pass2Wins: {Pass1Count} outputs → {Pass2Count} outputs")]
    internal static partial void SpeechPass2WinsOutputsOutputs(this ILogger logger, int pass1Count, int pass2Count);

    [LoggerMessage(Level = LogLevel.Debug, Message = "[Speech] {Step}: \"{Before}\" → \"{After}\"")]
    internal static partial void Speech(this ILogger logger, string step, string before, string after);

    [LoggerMessage(Level = LogLevel.Debug, Message = "[Speech] RuleMatch: {Pattern} → {Canonical} (consumed {Consumed} tokens)")]
    internal static partial void SpeechRuleMatchConsumedTokens(this ILogger logger, string pattern, string canonical, int consumed);

    [LoggerMessage(Level = LogLevel.Debug, Message = "[Speech] FixCorrect: \"{Before}\" → \"{After}\" (phonetic match to programmed fix)")]
    internal static partial void SpeechFixCorrectPhoneticMatchToProgrammed(this ILogger logger, string before, string after);

    [LoggerMessage(Level = LogLevel.Debug, Message = "[Speech] RunwayRecover: \"{Raw}\" failed — not in scenario runway list, rule rejected")]
    internal static partial void SpeechRunwayRecoverFailedNotInScenario(this ILogger logger, string raw);

    [LoggerMessage(Level = LogLevel.Debug, Message = "[Speech] RunwayRecover: \"{Raw}\" → \"{Recovered}\" (fuzzy-matched to scenario runway)")]
    internal static partial void SpeechRunwayRecoverFuzzyMatchedToScenario(this ILogger logger, string raw, string recovered);

    [LoggerMessage(Level = LogLevel.Debug, Message = "[Speech] CallsignCapture: \"{Raw}\" has no digit, not a callsign, rule rejected")]
    internal static partial void SpeechCallsignCaptureHasNoDigitNot(this ILogger logger, string raw);

    [LoggerMessage(Level = LogLevel.Debug, Message = "[Speech] CardinalResolve: \"{Raw}\" failed — not a cardinal direction, rule rejected")]
    internal static partial void SpeechCardinalResolveFailedNotACardinal(this ILogger logger, string raw);

    [LoggerMessage(Level = LogLevel.Debug, Message = "[Speech] CardinalResolve: \"{Raw}\" → {Letter}")]
    internal static partial void SpeechCardinalResolve(this ILogger logger, string raw, string letter);

    [LoggerMessage(Level = LogLevel.Debug, Message = "[Speech] TaxiwayValidate: \"{Raw}\" failed length/charset sanity, rule rejected")]
    internal static partial void SpeechTaxiwayValidateFailedLengthCharsetSanity(this ILogger logger, string raw);

    [LoggerMessage(Level = LogLevel.Debug, Message = "[Speech] TaxiwayValidate: \"{Raw}\" failed — not in scenario taxiway list, rule rejected")]
    internal static partial void SpeechTaxiwayValidateFailedNotInScenario(this ILogger logger, string raw);

    [LoggerMessage(
        Level = LogLevel.Debug,
        Message = "[Speech] ClimbViaWord: \"{Raw}\" is a clearance keyword, number, or followed by \"departure\", rule rejected"
    )]
    internal static partial void SpeechClimbViaWordIsAClearanceKeyword(this ILogger logger, string raw);

    [LoggerMessage(Level = LogLevel.Debug, Message = "[Speech] DestinationName: \"{Raw}\" is not a parking/spot name, rule rejected")]
    internal static partial void SpeechDestinationNameIsNotAParking(this ILogger logger, string raw);

    [LoggerMessage(Level = LogLevel.Debug, Message = "[Speech] ProcedureValidate: \"{Raw}\" failed — not a known {Kind} in scenario, rule rejected")]
    internal static partial void SpeechProcedureValidateFailedNotAKnown(this ILogger logger, string raw, ProcedureKind kind);

    [LoggerMessage(
        Level = LogLevel.Debug,
        Message = "[Speech] CallsignExtract: \"{Spoken}\" after parking/spot read as the position name, not {Callsign}"
    )]
    internal static partial void SpeechCallsignExtractAfterParkingSpotRead(this ILogger logger, string spoken, string callsign);
}
