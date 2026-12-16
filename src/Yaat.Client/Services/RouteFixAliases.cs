using System.Diagnostics.CodeAnalysis;
using System.Text.RegularExpressions;
using Yaat.Client.ContextMenus;
using Yaat.Client.Models;
using Yaat.Sim.Commands;
using Yaat.Sim.Data;

namespace Yaat.Client.Services;

/// <summary>
/// Replaces the route-fix aliases in command text (<see cref="RouteFixAliasNames"/>) with an aircraft's fixes: <c>&amp;rte</c>
/// and <c>&amp;rteN</c> from the filed route, <c>&amp;nav</c> and <c>&amp;navN</c> from the route being flown. One alias with nothing to
/// name refuses the whole text. In a command for an aircraft, a flown-route alias in a part that waits is left for the simulator
/// to pick when that part runs (<see cref="TryPickOnSending"/>).
/// </summary>
public static class RouteFixAliases
{
    /// <summary>
    /// The fixes that stand in for aliases where text is checked with no aircraft to read: published five-letter names, which
    /// the parser takes as fixes whether or not navigation data is loaded.
    /// </summary>
    private static readonly string[] PlaceholderFixes =
    [
        "SUNOL",
        "ALTAM",
        "RGOOD",
        "EMZOH",
        "CEDES",
        "FAITH",
        "ARCHI",
        "BRIXX",
        "MENLO",
        "DUMBA",
        "BOLDR",
        "EDDYY",
        "SERFR",
        "EPICK",
        "PIRAT",
        "PORTE",
        "TRUKN",
        "GNNRR",
        "SSTIK",
        "NIITE",
        "STINS",
        "HYPEE",
        "DYAMD",
        "COLLI",
    ];

    /// <summary>What the aliases of a command are read from.</summary>
    /// <param name="Aircraft">The aircraft the command is for; null for none, which refuses every alias.</param>
    /// <param name="NavDb">The navigation data the filed route is expanded with; null while it is not loaded.</param>
    /// <param name="Scheme">The command scheme the text is written in, which says where its parts wait.</param>
    public readonly record struct AliasReader(AircraftModel? Aircraft, NavigationDatabase? NavDb, CommandScheme Scheme);

    /// <summary>The fixes chosen to stand in for the aliases of one text, carried through its mapping.</summary>
    /// <param name="Text">The text with a stand-in fix in place of each alias.</param>
    /// <param name="FixOf">The stand-in fix of each alias, as typed.</param>
    public sealed record AliasPlaceholders(string Text, IReadOnlyDictionary<string, string> FixOf)
    {
        /// <summary>The fix names put in the text; empty when it holds no alias.</summary>
        public IReadOnlySet<string> Fixes => FixOf.Values.ToHashSet(StringComparer.OrdinalIgnoreCase);

        /// <summary>
        /// <paramref name="canonical"/>, parsed or mapped from <see cref="Text"/>, with each alias back wherever its stand-in is,
        /// however often the parse repeated it.
        /// </summary>
        public string Restore(string canonical) =>
            FixOf.Aggregate(canonical, (restored, pair) => restored.Replace(pair.Value, pair.Key, StringComparison.OrdinalIgnoreCase));

        /// <summary>
        /// The first alias whose stand-in is fewer times in <paramref name="canonical"/>, mapped from <see cref="Text"/>, than in
        /// <see cref="Text"/> itself; null when none was lost.
        /// </summary>
        public string? FirstLost(string canonical) =>
            FixOf.Where(pair => CountOf(pair.Value, canonical) < CountOf(pair.Value, Text)).Select(pair => pair.Key).FirstOrDefault();
    }

    /// <summary>Whether any alias stands in <paramref name="text"/>.</summary>
    public static bool ContainsAlias(string text) => AliasesIn(text).Any();

    /// <summary>
    /// Replaces the aliases in a command for an aircraft that are picked when it is sent, and leaves standing the flown-route ones of
    /// a part that waits (<see cref="RouteFixAliasText"/>). With no aircraft any alias is refused, one that would stay included.
    /// </summary>
    /// <param name="text">The command text, its macros expanded and its callsign prefix off.</param>
    /// <param name="reader">What the aliases are read from.</param>
    /// <param name="picked">The text to send; <paramref name="text"/> itself when it holds no alias or is refused.</param>
    /// <param name="refusal">Why the first alias that names nothing was refused; null on success.</param>
    /// <returns>False when an alias picked now names nothing, so nothing may be sent.</returns>
    public static bool TryPickOnSending(string text, AliasReader reader, out string picked, [NotNullWhen(false)] out string? refusal)
    {
        if ((reader.Aircraft is null) && (AliasesIn(text).FirstOrDefault() is { } first))
        {
            picked = text;
            refusal = NoAircraft(first.Value);
            return false;
        }

        var fixes = new FixResolutionContext(reader.Aircraft?.Destination, reader.Aircraft?.Departure);
        return RouteFixAliasText.TryPickOnSending(
            text,
            new AliasLineContext(reader.Scheme, fixes),
            (alias, read) => Resolve(alias, read, reader.Aircraft, reader.NavDb),
            out picked,
            out refusal
        );
    }

    /// <summary>
    /// Replaces every alias in <paramref name="text"/> with the fixes it names for <paramref name="aircraft"/>, whatever part it
    /// stands in: for a global verb, which no aircraft runs later.
    /// </summary>
    /// <param name="text">The command text, its macros expanded and its callsign prefix off.</param>
    /// <param name="aircraft">The aircraft the command is for; null for none.</param>
    /// <param name="navDb">The navigation data the filed route is expanded with; null while it is not loaded.</param>
    /// <param name="substituted">The text to send; <paramref name="text"/> itself when it holds no alias or is refused.</param>
    /// <param name="refusal">Why the first alias that names nothing was refused; null on success.</param>
    /// <returns>False when an alias names nothing, so nothing may be sent.</returns>
    public static bool TrySubstitute(
        string text,
        AircraftModel? aircraft,
        NavigationDatabase? navDb,
        out string substituted,
        [NotNullWhen(false)] out string? refusal
    )
    {
        substituted = text;
        refusal = null;
        var fixes = new Queue<string>();
        foreach (Match match in AliasesIn(text))
        {
            RouteFixAlias alias = RouteFixAliasNames.Parse(match.Groups[1].Value)!.Value;
            AliasPick answer = Resolve(match.Value, alias, aircraft, navDb);
            if (answer.Refusal is not null)
            {
                refusal = answer.Refusal;
                return false;
            }

            fixes.Enqueue(answer.Fixes);
        }

        substituted = ReplaceAliases(text, _ => fixes.Dequeue());
        return true;
    }

    /// <summary>
    /// <see cref="TypedCommandText.TryPrepare"/> for text whose aircraft is not known yet: text holding an alias once its macros
    /// are expanded is checked with a placeholder fix for each, and comes back expanded with its aliases standing.
    /// </summary>
    public static bool TryPrepare(
        string text,
        IReadOnlyList<MacroDefinition> macros,
        CommandScheme scheme,
        out string prepared,
        [NotNullWhen(false)] out string? problem
    )
    {
        if (!TypedCommandText.TryExpandMacros(text.Trim(), macros, out prepared, out problem))
        {
            return false;
        }

        return ContainsAlias(prepared)
            ? TypedCommandText.TryPrepare(WithPlaceholders(prepared), [], scheme, out _, out problem)
            : TypedCommandText.TryPrepare(text, macros, scheme, out prepared, out problem);
    }

    /// <summary>
    /// Chooses a fix to stand in for each alias of <paramref name="text"/>: a different one for each, none the text holds already,
    /// and one of <paramref name="programmedFixes"/> only when no other is left. Aliases past the last free name share it.
    /// </summary>
    /// <param name="text">The text whose aliases need stand-ins.</param>
    /// <param name="programmedFixes">
    /// The fixes a mistyped word of the text may be corrected to, which a stand-in must not be taken for; empty with no aircraft.
    /// </param>
    public static AliasPlaceholders ChoosePlaceholders(string text, IReadOnlyCollection<string> programmedFixes)
    {
        var programmed = programmedFixes.ToHashSet(StringComparer.OrdinalIgnoreCase);
        string[] unused =
        [
            .. PlaceholderFixes.Where(fix => !text.Contains(fix, StringComparison.OrdinalIgnoreCase)).OrderBy(fix => programmed.Contains(fix)),
        ];
        string[] free = (unused.Length > 0) ? unused : PlaceholderFixes;
        var fixOf = AliasesIn(text)
            .Select(match => match.Value)
            .Distinct(StringComparer.Ordinal)
            .Select((alias, index) => (Alias: alias, Fix: free[Math.Min(index, free.Length - 1)]))
            .ToDictionary(pair => pair.Alias, pair => pair.Fix, StringComparer.Ordinal);
        return new AliasPlaceholders(ReplaceAliases(text, match => fixOf[match.Value]), fixOf);
    }

    /// <summary>
    /// <paramref name="text"/> with a fix name in place of each alias, to parse with no aircraft: a different one for each alias,
    /// and none the text holds already.
    /// </summary>
    public static string WithPlaceholders(string text) => ChoosePlaceholders(text, []).Text;

    /// <summary>
    /// <paramref name="canonical"/>, parsed from <see cref="WithPlaceholders"/> of <paramref name="text"/>, with each alias back
    /// wherever its placeholder stands, however often the parse repeated it.
    /// </summary>
    public static string RestoreAliases(string canonical, string text) => ChoosePlaceholders(text, []).Restore(canonical);

    private static int CountOf(string fix, string text) =>
        Regex.Count(text, Regex.Escape(fix), RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private static IEnumerable<Match> AliasesIn(string text) =>
        MacroDefinition.ParamSlotRegex.Matches(text).Where(match => RouteFixAliasNames.IsAlias(match.Groups[1].Value));

    private static string ReplaceAliases(string text, Func<Match, string> replacement) =>
        MacroDefinition.ParamSlotRegex.Replace(text, match => RouteFixAliasNames.IsAlias(match.Groups[1].Value) ? replacement(match) : match.Value);

    private static AliasPick Resolve(string alias, RouteFixAlias read, AircraftModel? aircraft, NavigationDatabase? navDb)
    {
        if (aircraft is null)
        {
            return AliasPick.Refused(NoAircraft(alias));
        }

        return read.IsFiled
            ? ResolveFiled(alias, read.Position, aircraft, navDb)
            : FlownRouteFixes.Pick(alias, read.Position, aircraft.NavigationRoute, aircraft.Callsign);
    }

    private static AliasPick ResolveFiled(string alias, int? position, AircraftModel aircraft, NavigationDatabase? navDb)
    {
        if ((position == 0) || string.IsNullOrWhiteSpace(aircraft.Route))
        {
            return FlownRouteFixes.PickFiled(alias, position, [], aircraft.Callsign);
        }

        return (navDb is null)
            ? AliasPick.Refused($"{alias}: navigation data is not loaded")
            : FlownRouteFixes.PickFiled(alias, position, FixList.FiledRoute(aircraft, navDb), aircraft.Callsign);
    }

    private static string NoAircraft(string alias) => $"{alias}: no aircraft selected";
}
