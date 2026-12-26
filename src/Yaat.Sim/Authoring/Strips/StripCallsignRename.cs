using System.Text;
using Microsoft.Extensions.Logging;
using Yaat.Sim.Commands;
using Yaat.Sim.Scenarios;
using Yaat.Sim.Simulation.Strips;

namespace Yaat.Sim.Authoring.Strips;

/// <summary>
/// Carries the strip references keyed to an aircraft's callsign across a rename: the <c>ARRIVAL_{callsign}</c> and
/// <c>STRIP_{callsign}</c> ids and the half-strip lookup keys (<c>HSO</c>, <c>HSS</c>, <c>HSD</c>, <c>HSM</c>) that name
/// the old callsign, in the strip commands of every aircraft's presets. <see cref="StripPresets"/> derives ownership from
/// the callsign on every read, so a rename without this rewrite silently turns an aircraft's owned steps into external
/// steps keyed to a strip that no longer exists.
/// </summary>
public static class StripCallsignRename
{
    private static readonly ILogger Log = SimLog.CreateLogger("StripCallsignRename");

    /// <summary>
    /// Rewrites the strip references keyed to <paramref name="oldCallsign"/> in every aircraft's preset commands, as one
    /// rename. A free-text token that merely contains the callsign, an id or callsign the old one is a prefix of, and a rename
    /// to the same callsign (ignoring case) or to or from an empty one are left alone.
    /// </summary>
    /// <param name="scenario">The scenario whose aircraft's presets are rewritten in place.</param>
    /// <param name="oldCallsign">The callsign the strip references are keyed to, as it stands before the rename.</param>
    /// <param name="newCallsign">The callsign they are keyed to after the rename.</param>
    /// <returns>The number of presets whose text changed.</returns>
    public static int Rename(Scenario scenario, string oldCallsign, string newCallsign)
    {
        ArgumentNullException.ThrowIfNull(oldCallsign);
        ArgumentNullException.ThrowIfNull(newCallsign);
        return Rename(scenario, new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { [oldCallsign] = newCallsign });
    }

    /// <summary>
    /// Rewrites the strip references keyed to any of <paramref name="renames"/> in every aircraft's preset commands. Each
    /// token is looked up once against the map as it stood before the call, so one rename's new callsign is never rewritten
    /// again as another rename's old one. Pairs that rename nothing (an empty callsign either side, or the same callsign
    /// ignoring case) are skipped.
    /// </summary>
    /// <param name="scenario">The scenario whose aircraft's presets are rewritten in place.</param>
    /// <param name="renames">The old callsign of each rename to its new callsign, matched ignoring case.</param>
    /// <returns>The number of presets whose text changed.</returns>
    public static int Rename(Scenario scenario, IReadOnlyDictionary<string, string> renames)
    {
        ArgumentNullException.ThrowIfNull(scenario);
        ArgumentNullException.ThrowIfNull(renames);
        Dictionary<string, string> pairs = Pairs(renames);
        if (pairs.Count == 0)
        {
            return 0;
        }

        int rewritten = 0;
        foreach (ScenarioAircraft aircraft in scenario.Aircraft)
        {
            foreach (PresetCommand preset in aircraft.PresetCommands)
            {
                if (Rewrite(aircraft, preset.Command, pairs) is not { } text)
                {
                    continue;
                }

                preset.Command = text;
                rewritten++;
            }
        }

        Log.RewrotePresetsForRenameS(rewritten, pairs.Count);

        return rewritten;
    }

    // The usable pairs, trimmed and matched ignoring case; a rename to the same callsign or to or from an empty one is dropped.
    private static Dictionary<string, string> Pairs(IReadOnlyDictionary<string, string> renames)
    {
        var pairs = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach ((string oldName, string newName) in renames)
        {
            string old = (oldName ?? "").Trim();
            string next = (newName ?? "").Trim();
            if ((old.Length == 0) || (next.Length == 0) || string.Equals(old, next, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            pairs[old] = next;
        }

        return pairs;
    }

    // The preset text with its strip references rewritten, or null when none is.
    private static string? Rewrite(ScenarioAircraft aircraft, string text, Dictionary<string, string> renames)
    {
        (string? route, FixResolutionContext context) = Parsing(aircraft);
        var rename = new RenameContext(renames, route, context);
        List<Replacement> replacements = [];
        foreach (List<PresetToken> segment in Segments(text))
        {
            AddReplacements(segment, text, rename, replacements);
        }

        return (replacements.Count == 0) ? null : Replaced(text, replacements);
    }

    // Adds the replacements a segment's strip command calls for: the id it names itself by, and the half-strip lookup key
    // that names one of the old callsigns. A segment that is not exactly one command is left alone.
    private static void AddReplacements(List<PresetToken> segment, string text, RenameContext rename, List<Replacement> replacements)
    {
        if ((segment.Count == 0) || (!HoldsReference(segment, rename.Renames)))
        {
            return;
        }

        string command = text[segment[0].Start..(segment[^1].Start + segment[^1].Length)];
        ParseResult<CompoundCommand> parsed = CommandParser.ParseCompound(command, rename.Route, null, rename.Context);
        if ((parsed.Value is not { Blocks: [ParsedBlock block] }) || (block.Commands.Count != 1))
        {
            return;
        }

        ParsedCommand single = block.Commands[0];
        if (IdToken(segment, single) is { } id)
        {
            AddIdReplacement(id, rename.Renames, replacements);
        }

        if (KeyHit(segment, single, rename.Renames) is { } key)
        {
            PresetToken token = segment[key.Index];
            replacements.Add(new Replacement(token.Start, token.Length, key.NewCallsign));
        }
    }

    // A full-strip command's own id, rewritten when a rename keys that id: only that one token, so a note spelling the id
    // elsewhere in the command stays.
    private static void AddIdReplacement(PresetToken id, IReadOnlyDictionary<string, string> renames, List<Replacement> replacements)
    {
        string? newId =
            MappedId(StripMutations.ArrivalStripIdPrefix, id.Text, renames) ?? MappedId(StripMutations.DepartureStripIdPrefix, id.Text, renames);
        if (newId is not null)
        {
            replacements.Add(new Replacement(id.Start, id.Length, newId));
        }
    }

    // The segment token a full-strip command names itself by: its StripId, or a move's leading id. The first token equal to
    // it, so the id is rewritten and the same text later in the command (an annotation's note) is not.
    private static PresetToken? IdToken(List<PresetToken> segment, ParsedCommand command)
    {
        string? id = command switch
        {
            StripAnnotateCommand annotate => annotate.StripId,
            StripOffsetCommand offset => offset.StripId,
            StripDeleteCommand delete => delete.StripId,
            StripMoveCommand move when (move.Tokens.Count > 0) && StripPreconditions.IsFullStripId(move.Tokens[0]) => move.Tokens[0],
            _ => null,
        };
        if (id is null)
        {
            return null;
        }

        int index = segment.FindIndex(token => string.Equals(token.Text, id, StringComparison.OrdinalIgnoreCase));
        return (index < 0) ? null : segment[index];
    }

    // An id's new form when the callsign after its prefix is one the map renames; null for any other token.
    private static string? MappedId(string prefix, string token, IReadOnlyDictionary<string, string> renames) =>
        token.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) && renames.TryGetValue(token[prefix.Length..], out string? next)
            ? prefix + next
            : null;

    // The segment token holding the half-strip lookup key one of the renames names, and its new callsign; null when none does.
    private static KeyMatch? KeyHit(List<PresetToken> segment, ParsedCommand command, IReadOnlyDictionary<string, string> renames) =>
        command switch
        {
            HalfStripOffsetCommand offset => TrailingKey(segment, offset.LookupKey, renames),
            HalfStripSlideCommand slide => TrailingKey(segment, slide.LookupKey, renames),
            HalfStripDeleteCommand delete => (delete.Tokens.Count == 1) ? TrailingKey(segment, delete.Tokens[0], renames) : null,
            HalfStripMoveCommand move => MoveKey(segment, move, renames),
            _ => null,
        };

    // HSO, HSS and HSD carry the lookup key as their last token.
    private static KeyMatch? TrailingKey(List<PresetToken> segment, string? key, IReadOnlyDictionary<string, string> renames) =>
        (segment.Count > 0)
        && (key is not null)
        && string.Equals(segment[^1].Text, key, StringComparison.OrdinalIgnoreCase)
        && renames.TryGetValue(key, out string? next)
            ? new KeyMatch(segment.Count - 1, next)
            : null;

    // HSM carries the lookup key first, before the destination's tokens.
    private static KeyMatch? MoveKey(List<PresetToken> segment, HalfStripMoveCommand move, IReadOnlyDictionary<string, string> renames) =>
        (move.Tokens.Count >= 2) && (segment.Count > move.Tokens.Count) && renames.TryGetValue(move.Tokens[0], out string? next)
            ? new KeyMatch(segment.Count - move.Tokens.Count, next)
            : null;

    // True when the segment holds a whole token that could name a renamed callsign: the callsign itself or one of its ids.
    private static bool HoldsReference(List<PresetToken> segment, IReadOnlyDictionary<string, string> renames) =>
        segment.Any(token => Names(token.Text, renames));

    private static bool Names(string token, IReadOnlyDictionary<string, string> renames) =>
        renames.ContainsKey(token)
        || (MappedId(StripMutations.ArrivalStripIdPrefix, token, renames) is not null)
        || (MappedId(StripMutations.DepartureStripIdPrefix, token, renames) is not null);

    // The text's whole tokens, grouped by its command separators: ';', ',', and their word aliases.
    private static List<List<PresetToken>> Segments(string text)
    {
        List<List<PresetToken>> segments =
        [
            [],
        ];
        int at = 0;
        while (at < text.Length)
        {
            if (IsSeparator(text[at]))
            {
                segments.Add([]);
                at++;
                continue;
            }

            if (char.IsWhiteSpace(text[at]))
            {
                at++;
                continue;
            }

            PresetToken token = NextToken(text, at);
            at = token.Start + token.Length;
            if (IsSeparatorAlias(token.Text))
            {
                segments.Add([]);
                continue;
            }

            segments[^1].Add(token);
        }

        return segments;
    }

    private static bool IsSeparator(char value) => (value == ';') || (value == ',');

    // The whole token starting at the text's first non-space character at or after start.
    private static PresetToken NextToken(string text, int start)
    {
        int at = start;
        while ((at < text.Length) && !char.IsWhiteSpace(text[at]) && !IsSeparator(text[at]))
        {
            at++;
        }

        return new PresetToken(start, at - start, text[start..at]);
    }

    private static bool IsSeparatorAlias(string token) =>
        CommandSchemeParser.SeparatorAliases.Any(alias => string.Equals(alias.Word, token, StringComparison.OrdinalIgnoreCase));

    // The text with each replacement written in its token's place; the rest of the text stays byte for byte.
    private static string Replaced(string text, List<Replacement> replacements)
    {
        var builder = new StringBuilder(text.Length + 8);
        int at = 0;
        foreach (Replacement replacement in replacements.OrderBy(r => r.Start))
        {
            builder.Append(text, at, replacement.Start - at).Append(replacement.Text);
            at = replacement.Start + replacement.Length;
        }

        return builder.Append(text, at, text.Length - at).ToString();
    }

    private static (string? Route, FixResolutionContext Context) Parsing(ScenarioAircraft aircraft) =>
        aircraft.FlightPlan is { } plan
            ? (plan.Route, new FixResolutionContext(plan.Destination, plan.Departure))
            : (null, FixResolutionContext.None);

    private readonly record struct PresetToken(int Start, int Length, string Text);

    private readonly record struct Replacement(int Start, int Length, string Text);

    private readonly record struct KeyMatch(int Index, string NewCallsign);

    // A rename carried through a preset: the pairs, and the route and fix context the preset parses with.
    private readonly record struct RenameContext(IReadOnlyDictionary<string, string> Renames, string? Route, FixResolutionContext Context);
}

internal static partial class StripCallsignRenameLog
{
    [LoggerMessage(Level = LogLevel.Debug, Message = "Rewrote {Count} presets for {Renames} rename(s)")]
    internal static partial void RewrotePresetsForRenameS(this ILogger logger, int count, int renames);
}
