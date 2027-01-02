using Yaat.Client.Models;
using Yaat.Sim.Commands;

namespace Yaat.Client.Services;

/// <summary>
/// Rewrites partial callsign arguments inside command input text before it is sent
/// to the server. Mirrors the first-word partial callsign matching that MainViewModel
/// already performs on the leading callsign prefix — but applies to callsign tokens
/// at argument positions inside FOLLOW, FOLLOWG, KEEP, RTIS, RTISF, and the CVA
/// <c>FOLLOW &lt;cs&gt;</c> modifier.
///
/// Why this lives in the client: keeps the server strict (<c>SimulationEngine.FindAircraft</c>
/// stays exact-match-only) and reuses the same ambiguity error messages as
/// <see cref="CallsignMatcher"/>.
/// </summary>
internal static class CallsignArgumentResolver
{
    /// <summary>
    /// Explicit allowlist of commands where callsign arguments get partial-match resolution.
    /// Other commands whose parameters happen to have a "callsign" type hint (e.g., ACCEPT
    /// handoff) are intentionally excluded — adding them is a separate scope decision.
    /// CVA is handled as a special case because its FOLLOW modifier isn't declared via Overloads.
    /// </summary>
    private static readonly HashSet<CanonicalCommandType> GenericCallsignArgCommands =
    [
        CanonicalCommandType.Follow,
        CanonicalCommandType.FollowGround,
        CanonicalCommandType.KeepTrafficOffWing,
        CanonicalCommandType.ReportTrafficInSight,
        CanonicalCommandType.ReportTrafficInSightForced,
    ];

    /// <summary>
    /// Rewrite result. On success <see cref="Error"/> is null and <see cref="Text"/> is
    /// the possibly-rewritten input. On ambiguity <see cref="Text"/> is null,
    /// <see cref="Ambiguity"/> has the first ambiguous token's span in the input and its
    /// aircraft, and <see cref="Error"/> the user-facing message. Tokens that match zero
    /// aircraft are left untouched — the server will reject at execution time,
    /// matching current typo behavior and allowing intentional references to
    /// aircraft not yet on frequency.
    /// </summary>
    internal readonly record struct Result(string? Text, AmbiguousCallsign? Ambiguity)
    {
        internal string? Error => Ambiguity?.Message;
    }

    internal static Result TryRewrite(string input, CommandScheme scheme, IReadOnlyCollection<AircraftModel> aircraft)
    {
        if (string.IsNullOrEmpty(input) || aircraft.Count == 0)
        {
            return new Result(input, null);
        }

        // Walk the input block by block, preserving separators (, and ;) verbatim so
        // the rewritten string has identical structure. We track the positions of
        // separators in the ORIGINAL string and rebuild with rewritten block content.
        List<Block> blocks = SplitBlocks(input);
        var rebuilt = new System.Text.StringBuilder(input.Length);
        int blockStart = 0;

        foreach (Block block in blocks)
        {
            if (block.IsSeparator)
            {
                rebuilt.Append(block.Text);
                blockStart += block.Text.Length;
                continue;
            }

            Result rewrite = TryRewriteBlock(block.Text, scheme, aircraft);
            if (rewrite.Ambiguity is { } ambiguity)
            {
                return new Result(null, ambiguity.ShiftedBy(blockStart));
            }

            rebuilt.Append(rewrite.Text ?? block.Text);
            blockStart += block.Text.Length;
        }

        return new Result(rebuilt.ToString(), null);
    }

    private readonly record struct Block(string Text, bool IsSeparator);

    private static List<Block> SplitBlocks(string input)
    {
        var blocks = new List<Block>();
        int start = 0;
        for (int i = 0; i < input.Length; i++)
        {
            char c = input[i];
            if (c is ',' or ';')
            {
                if (i > start)
                {
                    blocks.Add(new Block(input[start..i], false));
                }

                blocks.Add(new Block(input[i..(i + 1)], true));
                start = i + 1;
            }
        }

        if (start < input.Length)
        {
            blocks.Add(new Block(input[start..], false));
        }

        return blocks;
    }

    private static Result TryRewriteBlock(string block, CommandScheme scheme, IReadOnlyCollection<AircraftModel> aircraft)
    {
        // Preserve any leading whitespace so formatting round-trips.
        int leadingWs = 0;
        while (leadingWs < block.Length && char.IsWhiteSpace(block[leadingWs]))
        {
            leadingWs++;
        }

        string leading = block[..leadingWs];
        string content = block[leadingWs..];
        if (content.Length == 0)
        {
            return new Result(block, null);
        }

        // Strip any condition prefix (LV/AT/AS/GIVEWAY/BEHIND). LV/AT arguments
        // aren't callsigns; AS arguments are positions. GIVEWAY/BEHIND arguments
        // ARE callsigns and the server's exact-match FindAircraft can't resolve
        // partial input — rewrite them here so typed shorthand like "BEHIND 152SP"
        // resolves to "BEHIND N152SP" before reaching the server.
        string stripped = CommandInputController.StripConditionPrefix(content, out string? conditionVerb);
        int prefixLength = content.Length - stripped.Length;
        string prefixText = content[..prefixLength];
        string body = content[prefixLength..];

        if (conditionVerb is "GIVEWAY" or "BEHIND")
        {
            Result prefixRewrite = TryRewriteConditionCallsign(prefixText, aircraft);
            if (prefixRewrite.Ambiguity is { } ambiguity)
            {
                return new Result(null, ambiguity.ShiftedBy(leadingWs));
            }

            if (prefixRewrite.Text is not null)
            {
                prefixText = prefixRewrite.Text;
            }
        }

        // Cached result for paths that don't rewrite anything in the body but
        // may still have rewritten the condition prefix above.
        var prefixOnlyResult = new Result(leading + prefixText + body, null);

        if (string.IsNullOrWhiteSpace(body))
        {
            return prefixOnlyResult;
        }

        List<string> tokens = Tokenize(body, out List<(int Start, int End)>? tokenSpans);
        if (tokens.Count == 0)
        {
            return prefixOnlyResult;
        }

        // The verb is the first token that matches a known alias.
        int verbIndex = -1;
        CanonicalCommandType? verbType = null;
        for (int i = 0; i < tokens.Count; i++)
        {
            CanonicalCommandType? type = ResolveVerb(tokens[i], scheme);
            if (type is not null)
            {
                verbIndex = i;
                verbType = type;
                break;
            }
        }

        if (verbType is null)
        {
            return prefixOnlyResult;
        }

        CommandDefinition? def = CommandRegistry.Get(verbType.Value);
        if (def is null)
        {
            return prefixOnlyResult;
        }

        // Collect the set of argument indices (within tokens, relative to the whole block body)
        // whose values should be resolved as callsigns.
        var callsignTokenIndices = new List<int>();

        if (verbType == CanonicalCommandType.ClearedVisualApproach)
        {
            // CVA 28R [LEFT|RIGHT] [FOLLOW <cs>] — custom parser. Scan for the FOLLOW keyword
            // after the verb and treat the next token as a callsign.
            for (int i = verbIndex + 1; i < tokens.Count - 1; i++)
            {
                if (string.Equals(tokens[i], "FOLLOW", StringComparison.OrdinalIgnoreCase))
                {
                    callsignTokenIndices.Add(i + 1);
                    break;
                }
            }
        }
        else if (!GenericCallsignArgCommands.Contains(verbType.Value))
        {
            return prefixOnlyResult;
        }
        else
        {
            // Generic path: inspect overload parameters. An argument position is a callsign
            // slot if an overload that can accept the typed argument count declares a
            // non-literal parameter at that index whose TypeHint contains "callsign".
            int argsAvailable = tokens.Count - verbIndex - 1;
            for (int paramIdx = 0; paramIdx < argsAvailable; paramIdx++)
            {
                if (def.Overloads.Any(o => MarksCallsignArg(o, paramIdx, argsAvailable)))
                {
                    callsignTokenIndices.Add(verbIndex + 1 + paramIdx);
                }
            }
        }

        if (callsignTokenIndices.Count == 0)
        {
            return prefixOnlyResult;
        }

        // Resolve and build the rewritten body in-place by replacing specific token spans.
        var rewrittenBody = new System.Text.StringBuilder(body.Length);
        int cursor = 0;
        foreach (int tokenIdx in callsignTokenIndices)
        {
            (int tokenStart, int tokenEnd) = tokenSpans[tokenIdx];
            string tokenText = tokens[tokenIdx];
            (AircraftModel? match, CallsignMatcher.Outcome outcome, IReadOnlyList<AircraftModel>? candidates) = CallsignMatcher.Match(
                tokenText,
                aircraft
            );

            if (outcome == CallsignMatcher.Outcome.Ambiguous)
            {
                int bodyStart = leadingWs + prefixLength;
                return new Result(null, new AmbiguousCallsign(tokenText, bodyStart + tokenStart, bodyStart + tokenEnd, candidates));
            }

            if (outcome == CallsignMatcher.Outcome.None || match is null)
            {
                // Leave untouched — the server will reject at exec time.
                continue;
            }

            if (outcome == CallsignMatcher.Outcome.Exact)
            {
                // Already canonical — no rewrite needed.
                continue;
            }

            // Copy body up to the token, append resolved callsign, skip the original token.
            rewrittenBody.Append(body, cursor, tokenStart - cursor);
            rewrittenBody.Append(match.Callsign);
            cursor = tokenEnd;
        }

        if (cursor == 0)
        {
            // No substitutions occurred in the body — but the prefix may have changed.
            return prefixOnlyResult;
        }

        rewrittenBody.Append(body, cursor, body.Length - cursor);
        return new Result(leading + prefixText + rewrittenBody, null);
    }

    private static bool MarksCallsignArg(CommandOverload overload, int argIndex, int argCount)
    {
        if (!CanAcceptArgCount(overload, argCount) || argIndex >= overload.Parameters.Length)
        {
            return false;
        }

        CommandParameter p = overload.Parameters[argIndex];
        return !p.IsLiteral && p.TypeHint.Contains("callsign", StringComparison.OrdinalIgnoreCase);
    }

    private static bool CanAcceptArgCount(CommandOverload overload, int argCount)
    {
        CommandParameter[] parameters = overload.Parameters;
        int requiredCount = parameters.Count(p => !p.IsOptional);
        if (argCount < requiredCount)
        {
            return false;
        }

        if (argCount <= parameters.Length)
        {
            return true;
        }

        return parameters.Length > 0 && parameters[^1].Repeatable;
    }

    /// <summary>
    /// Rewrites the callsign argument inside a GIVEWAY/BEHIND condition prefix
    /// (e.g. "BEHIND 152SP " → "BEHIND N152SP ") via <see cref="CallsignMatcher"/>.
    /// Trailing whitespace is preserved verbatim.
    ///
    /// The verb length is measured from the original <paramref name="prefixText"/> (its first
    /// whitespace-delimited token), not from the normalized condition keyword: the "GW" alias
    /// normalizes to "GIVEWAY", so using the keyword's length would slice into the callsign token.
    ///
    /// Returns Text=null when no rewrite was needed; Error non-null on ambiguity.
    /// </summary>
    private static Result TryRewriteConditionCallsign(string prefixText, IReadOnlyCollection<AircraftModel> aircraft)
    {
        int verbLen = 0;
        while (verbLen < prefixText.Length && !char.IsWhiteSpace(prefixText[verbLen]))
        {
            verbLen++;
        }

        if (verbLen >= prefixText.Length)
        {
            return new Result(null, null);
        }

        string afterVerb = prefixText[verbLen..];
        int leadingWs = 0;
        while (leadingWs < afterVerb.Length && char.IsWhiteSpace(afterVerb[leadingWs]))
        {
            leadingWs++;
        }

        string afterVerbTrimmed = afterVerb[leadingWs..];
        int callsignEnd = 0;
        while (callsignEnd < afterVerbTrimmed.Length && !char.IsWhiteSpace(afterVerbTrimmed[callsignEnd]))
        {
            callsignEnd++;
        }

        if (callsignEnd == 0)
        {
            return new Result(null, null);
        }

        string callsignToken = afterVerbTrimmed[..callsignEnd];
        (AircraftModel? match, CallsignMatcher.Outcome outcome, IReadOnlyList<AircraftModel>? candidates) = CallsignMatcher.Match(
            callsignToken,
            aircraft
        );

        if (outcome == CallsignMatcher.Outcome.Ambiguous)
        {
            int start = verbLen + leadingWs;
            return new Result(null, new AmbiguousCallsign(callsignToken, start, start + callsignEnd, candidates));
        }

        if (outcome != CallsignMatcher.Outcome.UniqueSubstring || match is null)
        {
            // None or Exact — nothing to rewrite.
            return new Result(null, null);
        }

        string trailing = afterVerbTrimmed[callsignEnd..];
        string rewritten = prefixText[..verbLen] + afterVerb[..leadingWs] + match.Callsign + trailing;
        return new Result(rewritten, null);
    }

    private static CanonicalCommandType? ResolveVerb(string token, CommandScheme scheme)
    {
        foreach ((CanonicalCommandType type, CommandPattern? pattern) in scheme.Patterns)
        {
            foreach (string alias in pattern.Aliases)
            {
                if (string.Equals(alias, token, StringComparison.OrdinalIgnoreCase))
                {
                    return type;
                }
            }
        }

        return null;
    }

    /// <summary>
    /// Splits <paramref name="text"/> into whitespace-separated tokens while also
    /// returning the original (start, end) char ranges of each token so the resolver
    /// can patch the source string without re-tokenizing.
    /// </summary>
    private static List<string> Tokenize(string text, out List<(int Start, int End)> spans)
    {
        var tokens = new List<string>();
        spans = [];
        int i = 0;
        while (i < text.Length)
        {
            while (i < text.Length && char.IsWhiteSpace(text[i]))
            {
                i++;
            }

            if (i >= text.Length)
            {
                break;
            }

            int start = i;
            while (i < text.Length && !char.IsWhiteSpace(text[i]))
            {
                i++;
            }

            tokens.Add(text[start..i]);
            spans.Add((start, i));
        }

        return tokens;
    }
}
