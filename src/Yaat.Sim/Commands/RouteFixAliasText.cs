using System.Diagnostics.CodeAnalysis;
using System.Text;
using System.Text.RegularExpressions;
using Yaat.Sim.Simulation;

namespace Yaat.Sim.Commands;

/// <summary>A line whose conditions wait for made-up fixes in place of their aliases.</summary>
/// <param name="Text">The line with the made-up fixes.</param>
/// <param name="StandIns">Each made-up fix and the alias, as typed, it stands for.</param>
internal readonly record struct ConditionStandIns(string Text, IReadOnlyList<(string StandIn, string Alias)> StandIns)
{
    /// <summary>A part of <see cref="Text"/> with its aliases back, as it was sent.</summary>
    internal string Restore(string part) =>
        StandIns.Aggregate(part, static (text, pair) => text.Replace(pair.StandIn, pair.Alias, StringComparison.Ordinal));
}

/// <summary>How a command line is read when its aliases are picked.</summary>
/// <param name="Scheme">The command scheme the line is written in.</param>
/// <param name="Fixes">
/// The airports of the aircraft the line is for: a terminal waypoint of them splits the line where the simulator's router splits it.
/// </param>
public readonly record struct AliasLineContext(CommandScheme Scheme, FixResolutionContext Fixes);

/// <summary>The route-fix aliases (<see cref="RouteFixAliasNames"/>) standing in command text, and their replacement by fixes.</summary>
public static partial class RouteFixAliasText
{
    [GeneratedRegex(@"&([A-Za-z_]\w*)", RegexOptions.CultureInvariant)]
    private static partial Regex SlotToken();

    /// <summary>
    /// Replaces every alias of <paramref name="text"/> that is picked when the line is sent and leaves standing those that wait
    /// for their part to run (<see cref="CommandSchemeParser.StaysForItsPart"/>). A line that runs at once outside the aviation arm
    /// (a strip, track or coordination command) has all of them picked and its words kept.
    /// </summary>
    /// <param name="text">The command text, its macros expanded and its callsign prefix off.</param>
    /// <param name="context">The scheme the text is written in and the airports of its aircraft.</param>
    /// <param name="pick">
    /// Picks one alias: the alias as typed, and what to read for it. A flown-route alias in a takeoff clearance is passed as one of
    /// the filed route, since no route is flown before takeoff.
    /// </param>
    /// <param name="picked">The text to go on with; <paramref name="text"/> itself when it holds no alias or is refused.</param>
    /// <param name="refusal">Why the first alias that names nothing was refused; null on success.</param>
    /// <returns>False when an alias picked now names nothing, so nothing may be sent.</returns>
    public static bool TryPickOnSending(
        string text,
        AliasLineContext context,
        Func<string, RouteFixAlias, AliasPick> pick,
        out string picked,
        [NotNullWhen(false)] out string? refusal
    )
    {
        CommandScheme scheme = context.Scheme;
        picked = text;
        refusal = null;
        if (!AliasesIn(text).Any())
        {
            return true;
        }

        bool isPicked = RunsWhole(text, context)
            ? TryPickEach(text, static (_, alias) => alias, pick, out string result, out refusal)
            : TryPickEach(CommandSchemeParser.SeparateParts(text, scheme), ReadNow, pick, out result, out refusal);
        picked = isPicked ? result : text;
        return isPicked;

        RouteFixAlias? ReadNow((string Line, int Index) place, RouteFixAlias alias)
        {
            bool isFiled = alias.IsFiled || CommandSchemeParser.IsInTakeoffClearance(place.Line, place.Index, scheme);
            RouteFixAlias read = alias with { IsFiled = isFiled };
            return CommandSchemeParser.StaysForItsPart(place.Line, place.Index, read, scheme) ? null : read;
        }
    }

    /// <summary>
    /// <see cref="TryPickOnSending(string, AliasLineContext, Func{string, RouteFixAlias, AliasPick}, out string, out string?)"/> for a
    /// line with no aircraft, so with no airports. Internal: a caller with an aircraft at hand passes that aircraft's airports.
    /// </summary>
    internal static bool TryPickOnSending(
        string text,
        CommandScheme scheme,
        Func<string, RouteFixAlias, AliasPick> pick,
        out string picked,
        [NotNullWhen(false)] out string? refusal
    ) => TryPickOnSending(text, new AliasLineContext(scheme, FixResolutionContext.None), pick, out picked, out refusal);

    /// <summary>
    /// Replaces each alias of <paramref name="line"/> that <paramref name="read"/> says what to read for, and leaves standing those it
    /// answers null for.
    /// </summary>
    private static bool TryPickEach(
        string line,
        Func<(string Line, int Index), RouteFixAlias, RouteFixAlias?> read,
        Func<string, RouteFixAlias, AliasPick> pick,
        out string picked,
        [NotNullWhen(false)] out string? refusal
    )
    {
        picked = line;
        refusal = null;
        var result = new StringBuilder(line.Length);
        int copied = 0;
        foreach ((Match match, RouteFixAlias alias) in AliasesIn(line))
        {
            if (read((line, match.Index), alias) is not { } now)
            {
                continue;
            }

            AliasPick answer = pick(match.Value, now);
            if (answer.Refusal is not null)
            {
                refusal = answer.Refusal;
                return false;
            }

            result.Append(line, copied, match.Index - copied).Append(answer.Fixes);
            copied = match.Index + match.Length;
        }

        picked = result.Append(line, copied, line.Length - copied).ToString();
        return true;
    }

    /// <summary>
    /// Whether <paramref name="text"/> is one strip, track, coordination or other line the simulator runs at once, outside the
    /// aviation arm: its words are no conditions, waits or separators, so every alias in it is picked and its text is kept. A line
    /// the router splits into units is not one, and it is split here with the same airports as there.
    /// </summary>
    private static bool RunsWhole(string text, AliasLineContext context)
    {
        (string remainder, string? _) = TrackResolver.ExtractAsPrefix(text);

        // The parser takes a flown-route alias but no filed-route one, and which of the two it is changes nothing here.
        string flown = SlotToken().Replace(remainder, static match => IsFiled(match) ? $"&nav{match.Value[4..]}" : match.Value);
        string typed = StandInForConditions(flown, context.Scheme).Text;
        FixResolutionContext fixes = context.Fixes with { AcceptsFlownAliases = true };
        string canonical = CommandSchemeParser.ParseCompound(typed, context.Scheme, out _, fixes)?.CanonicalString ?? typed;
        return (!CompoundPolicy.TrySplitSpecialCompound(canonical, out _, fixes))
            && (RecordedCommandClassifier.Classify(canonical).Kind is not (RecordedCommandKind.Compound or RecordedCommandKind.Say));
    }

    private static bool IsFiled(Match match) => RouteFixAliasNames.Parse(match.Groups[1].Value) is { IsFiled: true };

    /// <summary>
    /// <see cref="TryPickOnSending(string, AliasLineContext, Func{string, RouteFixAlias, AliasPick}, out string, out string?)"/> as the
    /// simulator picks for <paramref name="aircraft"/>: off the route it flies now, the line read with its airports. A
    /// filed-route alias has no reader here and is left standing for the parser to refuse.
    /// </summary>
    public static bool TryPickOnSending(
        string text,
        CommandScheme scheme,
        AircraftState aircraft,
        out string picked,
        [NotNullWhen(false)] out string? refusal
    )
    {
        var context = new AliasLineContext(scheme, FixResolutionContext.From(aircraft.FlightPlan));
        return TryPickOnSending(text, context, Pick, out picked, out refusal);

        AliasPick Pick(string alias, RouteFixAlias read) =>
            read.IsFiled
                ? new AliasPick(alias, null)
                : FlownRouteFixes.Pick(alias, read.Position, FlownRouteFixes.NamesOf(aircraft.Targets), aircraft.Callsign);
    }

    /// <summary>
    /// <paramref name="text"/> as the checks on its structure read it, with a made-up fix in place of each alias a condition waits
    /// for, so the line parts where it would with a typed fix. It is never parsed to be run.
    /// </summary>
    internal static ConditionStandIns StandInForConditions(string text, CommandScheme scheme)
    {
        var standIns = new List<(string StandIn, string Alias)>();
        var result = new StringBuilder(text.Length);
        int copied = 0;
        int next = 0;
        foreach ((Match match, RouteFixAlias _) in AliasesIn(text))
        {
            if (!CommandSchemeParser.IsFixOfACondition(text, match.Index, scheme))
            {
                continue;
            }

            string standIn = UnusedName(text, ref next);
            standIns.Add((standIn, match.Value));
            result.Append(text, copied, match.Index - copied).Append(standIn);
            copied = match.Index + match.Length;
        }

        return new ConditionStandIns(result.Append(text, copied, text.Length - copied).ToString(), standIns);
    }

    /// <summary>The next five-letter name, the shape of a fix, that <paramref name="text"/> does not hold.</summary>
    private static string UnusedName(string text, ref int next)
    {
        string name;
        do
        {
            name = $"QQ{(char)('A' + (next / 676 % 26))}{(char)('A' + (next / 26 % 26))}{(char)('A' + (next % 26))}";
            next++;
        } while (text.Contains(name, StringComparison.OrdinalIgnoreCase));

        return name;
    }

    /// <summary>The first flown-route alias standing in <paramref name="text"/>, in capitals; null when there is none.</summary>
    internal static string? FirstFlownAlias(string text) =>
        AliasesIn(text).Where(found => !found.Alias.IsFiled).Select(found => found.Match.Value.ToUpperInvariant()).FirstOrDefault();

    /// <summary>
    /// Replaces every flown-route alias of one command's <paramref name="text"/> with the fixes it names among
    /// <paramref name="fixes"/>: the pick of a part that runs.
    /// </summary>
    /// <param name="text">The command's text.</param>
    /// <param name="fixes">The fixes left to fly.</param>
    /// <param name="callsign">The aircraft, for the refusal.</param>
    /// <returns>The picked text, or why the first alias that names nothing was refused.</returns>
    internal static AliasPick PickFlown(string text, IReadOnlyList<string> fixes, string callsign)
    {
        string? refusal = null;
        string picked = SlotToken()
            .Replace(
                text,
                match =>
                {
                    if (RouteFixAliasNames.Parse(match.Groups[1].Value) is not { IsFiled: false } alias)
                    {
                        return match.Value;
                    }

                    AliasPick answer = FlownRouteFixes.Pick(match.Value.ToUpperInvariant(), alias.Position, fixes, callsign);
                    refusal ??= answer.Refusal;
                    return answer.Fixes;
                }
            );
        return (refusal is null) ? new AliasPick(picked, null) : AliasPick.Refused(refusal);
    }

    private static IEnumerable<(Match Match, RouteFixAlias Alias)> AliasesIn(string text)
    {
        foreach (Match match in SlotToken().Matches(text))
        {
            if (RouteFixAliasNames.Parse(match.Groups[1].Value) is { } alias)
            {
                yield return (match, alias);
            }
        }
    }
}
