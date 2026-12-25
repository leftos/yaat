using Microsoft.Extensions.Logging;

namespace Yaat.Sim.Simulation;

/// <summary>
/// Rewrites recorded consolidation text written before snapshot schema <see cref="ConsVerbSchemaVersion"/>, when
/// consolidation's verbs were <c>CON</c> and <c>CON+</c>, so it replays as the consolidation it was under the current
/// grammar: <c>CON 1T 1F</c> becomes <c>CONS 1T 1F</c> and <c>CON+ 1N 1R</c> becomes <c>CONS+ 1N 1R</c>. Every chained unit is
/// rewritten, after any <c>AS</c>, wait or condition prefix.
///
/// <para>Not safe on text written from that schema on, where <c>CON</c> is an alias of Contact (a refused two-word
/// <c>CON a b</c> contact is recorded as typed): callers gate it on <see cref="PredatesConsVerb"/> of the schema the tape's
/// snapshot was written at. Its own output is left unchanged, so a second pass over a rewritten recording is a no-op.</para>
/// </summary>
public static class ConsolidationVerbCanonicalRewriter
{
    /// <summary>The snapshot schema from which consolidation's verbs are <c>CONS</c> / <c>CONS+</c> and <c>CON</c> is a contact.</summary>
    private const int ConsVerbSchemaVersion = 66;

    private static readonly ILogger Log = SimLog.CreateLogger("ConsolidationVerbCanonicalRewriter");

    /// <summary>Prefixes that take one argument before the command they qualify (<c>AS 2B</c>, <c>WAIT 10</c>, <c>AT SUNOL</c>).</summary>
    private static readonly string[] OneArgumentPrefixes = ["AS", "WAIT", "DELAY", "WAITD", "AT", "LV", "ATFN", "GIVEWAY", "BEHIND", "GW"];

    /// <summary>Condition prefixes that take no argument.</summary>
    private static readonly string[] BarePrefixes = ["ONHO", "ONH", "ONHS", "OTG"];

    /// <summary>
    /// Whether text recorded beside a snapshot written at <paramref name="schemaVersion"/> predates the CONS / CONS+ verbs,
    /// so it must go through <see cref="RewriteRecordedCommands"/> before it replays.
    /// </summary>
    public static bool PredatesConsVerb(int schemaVersion) => schemaVersion < ConsVerbSchemaVersion;

    /// <summary>Rewrites every pre-schema-66 CON and CON+ unit of a possibly-compound canonical.</summary>
    public static string Rewrite(string canonical) => CompoundCanonical.RewriteUnits(canonical, RewriteUnit);

    /// <summary>
    /// Rewrites each <see cref="RecordedCommand"/> of a pre-schema-66 recording in place, logging every change. Returns
    /// whether any command changed.
    /// </summary>
    public static bool RewriteRecordedCommands(List<RecordedAction> actions)
    {
        bool changed = false;
        for (int i = 0; i < actions.Count; i++)
        {
            if (actions[i] is not RecordedCommand command)
            {
                continue;
            }

            string rewritten = Rewrite(command.Command);
            if (string.Equals(rewritten, command.Command, StringComparison.Ordinal))
            {
                continue;
            }

            Log.PreCONSRecordedCommandRewrittenAs(command.Command, rewritten);
            actions[i] = command with { Command = rewritten };
            changed = true;
        }

        return changed;
    }

    private static string RewriteUnit(string unit)
    {
        string[] tokens = unit.Split(' ');
        int[] words = [.. Enumerable.Range(0, tokens.Length).Where(i => tokens[i].Length > 0)];
        int verbWord = SkipPrefixes(tokens, words);
        if (verbWord >= words.Length)
        {
            return unit;
        }

        int verbToken = words[verbWord];
        if (RenamedVerb(tokens[verbToken]) is not { } renamed)
        {
            return unit;
        }

        tokens[verbToken] = renamed;
        return string.Join(' ', tokens);
    }

    /// <summary>The index into <paramref name="words"/> of the unit's verb, past any prefixes.</summary>
    private static int SkipPrefixes(string[] tokens, int[] words)
    {
        int word = 0;
        while (word < words.Length)
        {
            string token = tokens[words[word]];
            if (BarePrefixes.Contains(token, StringComparer.OrdinalIgnoreCase))
            {
                word += 1;
            }
            else if (OneArgumentPrefixes.Contains(token, StringComparer.OrdinalIgnoreCase))
            {
                word += 2;
            }
            else
            {
                break;
            }
        }

        return word;
    }

    /// <summary>The current consolidation verb for a pre-schema-66 one, or null for any other verb.</summary>
    private static string? RenamedVerb(string verb)
    {
        if (verb.Equals("CON", StringComparison.OrdinalIgnoreCase))
        {
            return "CONS";
        }

        return verb.Equals("CON+", StringComparison.OrdinalIgnoreCase) ? "CONS+" : null;
    }
}

internal static partial class ConsolidationVerbCanonicalRewriterLog
{
    [LoggerMessage(Level = LogLevel.Debug, Message = "Pre-CONS recorded command '{Old}' rewritten as '{New}'")]
    internal static partial void PreCONSRecordedCommandRewrittenAs(this ILogger logger, string old, string @new);
}
