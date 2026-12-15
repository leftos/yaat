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
/// name refuses the whole text.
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

    /// <summary>What one alias came to: the fixes it names, or why it names none.</summary>
    private readonly record struct Answer(string Fixes, string? Refusal);

    /// <summary>Whether any alias stands in <paramref name="text"/>.</summary>
    public static bool ContainsAlias(string text) => AliasesIn(text).Any();

    /// <summary>Replaces every alias in <paramref name="text"/> with the fixes it names for <paramref name="aircraft"/>.</summary>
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
            Answer answer = Resolve(match, aircraft, navDb);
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
    /// <paramref name="text"/> with a fix name in place of each alias, to parse with no aircraft: a different one for each alias,
    /// and none the text holds already.
    /// </summary>
    public static string WithPlaceholders(string text)
    {
        Dictionary<string, string> placeholders = PlaceholdersFor(text);
        return ReplaceAliases(text, match => placeholders[match.Value]);
    }

    /// <summary>
    /// <paramref name="canonical"/>, parsed from <see cref="WithPlaceholders"/> of <paramref name="text"/>, with each alias back
    /// wherever its placeholder stands, however often the parse repeated it.
    /// </summary>
    public static string RestoreAliases(string canonical, string text) =>
        PlaceholdersFor(text).Aggregate(canonical, (restored, pair) => restored.Replace(pair.Value, pair.Key, StringComparison.OrdinalIgnoreCase));

    /// <summary>The placeholder of each alias in <paramref name="text"/>; aliases past the last free name share it.</summary>
    private static Dictionary<string, string> PlaceholdersFor(string text)
    {
        string[] unused = [.. PlaceholderFixes.Where(fix => !text.Contains(fix, StringComparison.OrdinalIgnoreCase))];
        string[] free = (unused.Length > 0) ? unused : PlaceholderFixes;
        return AliasesIn(text)
            .Select(match => match.Value)
            .Distinct(StringComparer.Ordinal)
            .Select((alias, index) => (Alias: alias, Fix: free[Math.Min(index, free.Length - 1)]))
            .ToDictionary(pair => pair.Alias, pair => pair.Fix, StringComparer.Ordinal);
    }

    private static IEnumerable<Match> AliasesIn(string text) =>
        MacroDefinition.ParamSlotRegex.Matches(text).Where(match => RouteFixAliasNames.IsAlias(match.Groups[1].Value));

    private static string ReplaceAliases(string text, Func<Match, string> replacement) =>
        MacroDefinition.ParamSlotRegex.Replace(text, match => RouteFixAliasNames.IsAlias(match.Groups[1].Value) ? replacement(match) : match.Value);

    private static Answer Resolve(Match match, AircraftModel? aircraft, NavigationDatabase? navDb)
    {
        string alias = match.Value;
        if (aircraft is null)
        {
            return Refused($"{alias}: no aircraft selected");
        }

        RouteFixAlias parsed = RouteFixAliasNames.Parse(match.Groups[1].Value)!.Value;
        if (parsed.Position == 0)
        {
            return Refused($"{alias}: fixes count from 1");
        }

        return parsed.IsFiled ? ResolveFiled(alias, parsed.Position, aircraft, navDb) : ResolveFlown(alias, parsed.Position, aircraft);
    }

    private static Answer ResolveFiled(string alias, int? position, AircraftModel aircraft, NavigationDatabase? navDb)
    {
        string noRoute = $"{alias}: {aircraft.Callsign} has no filed route";
        if (string.IsNullOrWhiteSpace(aircraft.Route))
        {
            return Refused(noRoute);
        }

        if (navDb is null)
        {
            return Refused($"{alias}: navigation data is not loaded");
        }

        List<string> fixes = FixList.FiledRoute(aircraft, navDb);
        return (fixes.Count == 0)
            ? Refused(noRoute)
            : Pick(fixes, position, $"{alias}: {aircraft.Callsign}'s filed route has {FixCount(fixes.Count)}");
    }

    private static Answer ResolveFlown(string alias, int? position, AircraftModel aircraft)
    {
        List<string> fixes = aircraft.NavigationRoute;
        return (fixes.Count == 0)
            ? Refused($"{alias}: {aircraft.Callsign} is not flying a route")
            : Pick(fixes, position, $"{alias}: {aircraft.Callsign} has {FixCount(fixes.Count)} left to fly");
    }

    private static Answer Pick(List<string> fixes, int? position, string pastTheEnd)
    {
        if (position is not { } number)
        {
            return new Answer(string.Join(' ', fixes), null);
        }

        return (number > fixes.Count) ? Refused(pastTheEnd) : new Answer(fixes[number - 1], null);
    }

    private static Answer Refused(string reason) => new("", reason);

    private static string FixCount(int count) => (count == 1) ? "1 fix" : $"{count} fixes";
}
