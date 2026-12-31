using Microsoft.Extensions.Logging;
using Yaat.Sim.Commands;

namespace Yaat.Sim.Speech;

/// <summary>
/// The walk over a transmission's tokens that turns it into clauses, the taxi that waits for traffic ("behind delta five twelve,
/// taxi via alfa"), which is one clause made of two phrases, and the text the clauses are joined into.
/// </summary>
public static partial class PhraseologyMapper
{
    /// <summary>
    /// How many words can name traffic that is no callsign ("behind the company triple seven, taxi ...") before the taxi
    /// phrase is taken to stand on its own.
    /// </summary>
    private const int MostTrafficWords = 4;

    /// <summary>
    /// How far after the traffic's callsign a taxi phrase with unread words before it ("on your right") is still taken to
    /// belong to the traffic.
    /// </summary>
    private const int TaxiReachAfterCallsign = 5;

    /// <summary>What the walk takes at one place. The output is null for a phrase that is consumed and gives no command.</summary>
    private readonly record struct Clause(string? Output, int Consumed, PhraseologyRule? Rule);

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

            int skipped = WordsBetweenClauses(tokens, idx);
            if (skipped > 0)
            {
                idx += skipped;
                continue;
            }

            if (MatchClause(tokens, idx, context, ref runwayInvalid) is not { } clause)
            {
                // No rule matches here — advance one token and keep trying.
                idx++;
                continue;
            }

            if (clause is { Output: { } output, Rule: { } rule })
            {
                outputs.Add(output);
                matchedRules.Add(rule);
                totalConsumed += clause.Consumed;
                LogRuleMatch(rule, output, clause.Consumed);
            }

            idx += clause.Consumed;
        }

        return (outputs, totalConsumed);
    }

    private static void LogRuleMatch(PhraseologyRule rule, string output, int consumed)
    {
        if (Log.IsEnabled(LogLevel.Debug))
        {
            Log.SpeechRuleMatchConsumedTokens(string.Join(' ', rule.Pattern), output, consumed);
        }
    }

    /// <summary>
    /// The number of tokens at <paramref name="index"/> that only join clauses: a connector, or "i say again", which is the
    /// controller repeating its own message (7110.65 PCG "I SAY AGAIN": "The message will be repeated"), not a request to the
    /// pilot, so it emits nothing and the repeated instruction that follows still matches.
    /// </summary>
    private static int WordsBetweenClauses(List<string> tokens, int index)
    {
        if (CompoundConnectors.Contains(tokens[index]))
        {
            return 1;
        }

        return IsAt(tokens, index, "i", "say", "again") ? 3 : 0;
    }

    private static bool IsAt(List<string> tokens, int index, params ReadOnlySpan<string> words)
    {
        if (index + words.Length > tokens.Count)
        {
            return false;
        }

        for (int i = 0; i < words.Length; i++)
        {
            if (!string.Equals(tokens[index + i], words[i], StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }
        }

        return true;
    }

    private static Clause? MatchClause(List<string> tokens, int start, MapContext context, ref bool runwayInvalid)
    {
        if (MatchTaxiBehindTraffic(tokens, start, context, ref runwayInvalid) is { } behind)
        {
            return behind;
        }

        return FindLongestMatch(tokens, start, context, ref runwayInvalid) is { } best ? new Clause(best.Output, best.Consumed, best.Rule) : null;
    }

    /// <summary>
    /// "Behind (traffic), taxi ..." and "give way to (traffic), taxi ...": the condition form, wait for the traffic and then
    /// taxi, whose output is the taxi phrase's own behind the condition. A taxi that cannot be read, or whose traffic cannot, is
    /// consumed whole and gives nothing, since the taxi alone would send the aircraft off without its restriction.
    /// </summary>
    /// <returns>The clause, or null when no such phrase starts here.</returns>
    private static Clause? MatchTaxiBehindTraffic(List<string> tokens, int start, MapContext context, ref bool runwayInvalid)
    {
        int cueLength = TrafficCueLength(tokens, start);
        if (cueLength == 0)
        {
            return null;
        }

        int traffic = start + cueLength + (IsAt(tokens, start + cueLength, "the") ? 1 : 0);
        if (TaxiPhraseAfter(tokens, traffic) is not { } taxi)
        {
            return TaxiBeyondUnreadWords(tokens, start, traffic);
        }

        var unread = new Clause(null, taxi + PhraseologyRules.TrailingCaptureLength("path", tokens, taxi) - start, null);
        if (!IsTrafficCallsign(tokens[traffic]))
        {
            return unread;
        }

        (string Output, int Consumed, PhraseologyRule Rule)? alone =
            FindLongestMatch(tokens, taxi, context, ref runwayInvalid) ?? MatchTaxiWithoutVia(tokens, taxi, context, ref runwayInvalid);
        if (alone is not { } match)
        {
            return unread;
        }

        string output = $"GIVEWAY {tokens[traffic].ToUpperInvariant()} {match.Output}";
        if (!IsOneConditionalBlock(output))
        {
            return unread;
        }

        var rule = new PhraseologyRule(
            [.. tokens.GetRange(start, cueLength), "the?", "{callsign}", .. match.Rule.Pattern],
            "GIVEWAY {callsign} " + match.Rule.OutputTemplate,
            CanonicalCommandType.GiveWay,
            SttOnly: true
        );
        return new Clause(output, taxi + match.Consumed - start, rule);
    }

    private static int TrafficCueLength(List<string> tokens, int start)
    {
        if (IsAt(tokens, start, "behind"))
        {
            return 1;
        }

        return IsAt(tokens, start, "give", "way", "to") ? 3 : 0;
    }

    // Every callsign the pipeline produces carries a digit; words without one describe the traffic ("the cessna").
    private static bool IsTrafficCallsign(string token) => token.Any(char.IsDigit);

    /// <summary>
    /// A taxi phrase that follows the traffic's callsign with words between that are not read. Those words may hold the
    /// restriction, so the whole phrase is consumed and gives nothing.
    /// </summary>
    /// <returns>The clause, or null when no taxi phrase is in reach.</returns>
    private static Clause? TaxiBeyondUnreadWords(List<string> tokens, int start, int traffic)
    {
        if ((traffic >= tokens.Count) || !IsTrafficCallsign(tokens[traffic]))
        {
            return null;
        }

        // "Disregard" takes back the traffic too, so the taxi after it stands on its own.
        for (int i = traffic + 1; (i <= traffic + TaxiReachAfterCallsign) && (i < tokens.Count) && !IsAt(tokens, i, "disregard"); i++)
        {
            if (IsTaxiPhraseAt(tokens, i))
            {
                return new Clause(null, i + PhraseologyRules.TrailingCaptureLength("path", tokens, i) - start, null);
            }
        }

        return null;
    }

    /// <summary>
    /// Where the taxi phrase of the traffic named at <paramref name="traffic"/> starts: directly after a callsign and its wake
    /// category, or within a few words of traffic that is described. Null when none does.
    /// </summary>
    private static int? TaxiPhraseAfter(List<string> tokens, int traffic)
    {
        if (traffic >= tokens.Count)
        {
            return null;
        }

        bool isCallsign = IsTrafficCallsign(tokens[traffic]);
        int first = isCallsign ? LastWordOfCallsign(tokens, traffic) : traffic;
        int words = isCallsign ? 1 : MostTrafficWords;
        for (int i = first; (i < first + words) && (i < tokens.Count) && !CompoundConnectors.Contains(tokens[i]); i++)
        {
            int next = AfterConnectors(tokens, i + 1);
            if (IsTaxiPhraseAt(tokens, next))
            {
                return next;
            }
        }

        return null;
    }

    // "Heavy" and "super" are said as part of the callsign (7110.65 2-4-20).
    private static int LastWordOfCallsign(List<string> tokens, int traffic)
    {
        int last = traffic;
        while (IsAt(tokens, last + 1, "heavy") || IsAt(tokens, last + 1, "super"))
        {
            last++;
        }

        return last;
    }

    private static int AfterConnectors(List<string> tokens, int index)
    {
        int next = index;
        while ((next < tokens.Count) && CompoundConnectors.Contains(tokens[next]))
        {
            next++;
        }

        return next;
    }

    private static bool IsTaxiPhraseAt(List<string> tokens, int index) =>
        IsAt(tokens, index, "proceed", "via")
        || IsAt(tokens, index, "continue", "taxiing")
        || (IsAt(tokens, index, "runway") && IsAt(tokens, index + 2, "taxi"))
        || (IsAt(tokens, index, "taxi") && !(tokens[index - 1].ToLowerInvariant() is "resume" or "continue" or "air"));

    /// <summary>
    /// "Taxi alfa charlie", with "via" unsaid. It is a phrase after the traffic alone: elsewhere nothing tells its taxiways from
    /// other words, so here every word of the route must look like one.
    /// </summary>
    private static (string Output, int Consumed, PhraseologyRule Rule)? MatchTaxiWithoutVia(
        List<string> tokens,
        int start,
        MapContext context,
        ref bool runwayInvalid
    )
    {
        int route = tokens.FindIndex(start, token => token.Equals("taxi", StringComparison.OrdinalIgnoreCase)) + 1;
        if (route == 0)
        {
            return null;
        }

        List<string> withVia = [.. tokens.Take(route), "via", .. tokens.Skip(route)];
        if (FindLongestMatch(withVia, start, context, ref runwayInvalid) is not { } match)
        {
            return null;
        }

        int consumed = match.Consumed - 1;
        IEnumerable<string> path = tokens.Take(start + consumed).Skip(route).TakeWhile(t => !(t.ToLowerInvariant() is "hold" or "cross"));
        List<string> taxiways = [.. path];
        return (taxiways.Count > 0) && taxiways.TrueForAll(PhraseologyRules.IsTaxiwayInPath) ? (match.Output, consumed, match.Rule) : null;
    }

    private static bool IsOneConditionalBlock(string canonical) =>
        CommandParser.ParseCompound(canonical) is { IsSuccess: true, Value.Blocks: [{ Condition: GiveWayCondition }] };

    /// <summary>
    /// The clauses as one command text. They run in parallel, except round a taxi that waits for traffic: its condition holds for
    /// its whole block, so it starts a block of its own, and a change of frequency, which waits for nothing, goes in front.
    /// </summary>
    private static string JoinClauses(List<string> clauses)
    {
        var blocks = new List<List<string>> { new() };
        foreach (string clause in clauses)
        {
            if (IsTaxiBehindTraffic(clause))
            {
                blocks.Add([clause]);
            }
            else
            {
                blocks[IsTransfer(clause) ? 0 : ^1].Add(clause);
            }
        }

        return string.Join("; ", blocks.Where(b => b.Count > 0).Select(b => string.Join(", ", b)));
    }

    // A give-way with no taxi behind it is the two words GIVEWAY and the callsign.
    private static bool IsTaxiBehindTraffic(string clause) =>
        clause.StartsWith("GIVEWAY ", StringComparison.Ordinal) && (clause.Count(c => c == ' ') > 1);

    private static bool IsTransfer(string clause) =>
        clause.StartsWith("CT ", StringComparison.Ordinal) || clause.StartsWith("MON ", StringComparison.Ordinal);
}
