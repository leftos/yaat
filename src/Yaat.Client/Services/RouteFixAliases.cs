using System.Diagnostics.CodeAnalysis;
using System.Text.RegularExpressions;
using Yaat.Client.Models;
using Yaat.Sim.Commands;
using Yaat.Sim.Data;
using Yaat.Sim.Data.Vnas;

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

        List<string> fixes = FiledFixes(aircraft, navDb);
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

    /// <summary>
    /// Every fix of the filed route in order, its airways, SID and STAR expanded. With the expected approach known, a
    /// filed STAR's branch for that approach's runway follows the STAR's fixes, and the approach's own fixes come last, STAR or
    /// not. The departure and destination airports are left out.
    /// </summary>
    private static List<string> FiledFixes(AircraftModel aircraft, NavigationDatabase navDb)
    {
        string route = WithoutDirects(aircraft.Route);
        List<string> fixes = RouteExpander.Expand(route, navDb, includeAllTransitionsOnMismatch: false);
        if (fixes.Count == 0)
        {
            return fixes;
        }

        if (ExpectedApproach(aircraft, navDb) is { } approach)
        {
            if (FiledStar(route, navDb) is { } star)
            {
                int afterStar = RouteExpander.Expand(star.RouteThroughStar, navDb, includeAllTransitionsOnMismatch: false).Count;
                InsertNew(fixes, afterStar, StarBranch(aircraft.Destination, star.Id, approach.Runway, navDb));
            }

            InsertNew(fixes, fixes.Count, ApproachFixes(approach, fixes));
        }

        return WithoutAirports(fixes, aircraft, navDb);
    }

    /// <summary>The route without its literal <c>DCT</c> tokens, which say how two fixes are joined and name none.</summary>
    private static string WithoutDirects(string route) =>
        string.Join(
            ' ',
            route.Split(' ', StringSplitOptions.RemoveEmptyEntries).Where(token => !token.Equals("DCT", StringComparison.OrdinalIgnoreCase))
        );

    /// <summary>The first STAR the route names and the route up to and including it, read as the route expander reads tokens.</summary>
    private static (string Id, string RouteThroughStar)? FiledStar(string route, NavigationDatabase navDb)
    {
        string[] tokens = route.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        for (int i = 0; i < tokens.Length; i++)
        {
            string name = tokens[i].Split('.')[0];
            if ((navDb.ResolveSidId(name) is null) && (navDb.ResolveStarId(name) is { } starId))
            {
                return (starId, string.Join(' ', tokens[..(i + 1)]));
            }
        }

        return null;
    }

    private static CifpApproachProcedure? ExpectedApproach(AircraftModel aircraft, NavigationDatabase navDb)
    {
        if (string.IsNullOrWhiteSpace(aircraft.Destination) || string.IsNullOrWhiteSpace(aircraft.ExpectedApproach))
        {
            return null;
        }

        string? id = navDb.ResolveApproachId(aircraft.Destination, aircraft.ExpectedApproach);
        return (id is null) ? null : navDb.GetApproach(aircraft.Destination, id);
    }

    /// <summary>
    /// The STAR's fixes for <paramref name="runway"/> alone; none when the STAR does not split. The CIFP files a branch that
    /// parallel runways share once, under <c>B</c> for both, so that one is read when the runway has none of its own.
    /// </summary>
    private static IReadOnlyList<string> StarBranch(string airport, string starId, string? runway, NavigationDatabase navDb)
    {
        if (string.IsNullOrEmpty(runway))
        {
            return [];
        }

        return navDb.GetStarRunwayTransitions(airport, starId, runway)
            ?? navDb.GetStarRunwayTransitions(airport, starId, runway.TrimEnd('L', 'R', 'C') + "B")
            ?? [];
    }

    /// <summary>
    /// The approach's fixes before its missed approach point: the transition starting at a fix of <paramref name="route"/> (the
    /// one furthest along it when several do), then the common legs.
    /// </summary>
    private static List<string> ApproachFixes(CifpApproachProcedure approach, List<string> route)
    {
        List<string> transition =
            approach
                .Transitions.Values.Select(t => FixNames(t.Legs))
                .Where(names => (names.Count > 0) && (IndexOf(route, names[0]) >= 0))
                .MaxBy(names => IndexOf(route, names[0]))
            ?? [];
        return [.. transition, .. FixNames(approach.CommonLegs.TakeWhile(leg => leg.FixRole != CifpFixRole.MAP))];
    }

    private static List<string> FixNames(IEnumerable<CifpLeg> legs) =>
        [.. legs.Select(leg => leg.FixIdentifier).Where(name => !string.IsNullOrEmpty(name))];

    private static int IndexOf(List<string> fixes, string name) =>
        fixes.FindIndex(fix => string.Equals(fix, name, StringComparison.OrdinalIgnoreCase));

    /// <summary>Inserts the names <paramref name="fixes"/> does not hold yet at <paramref name="index"/>, in order.</summary>
    private static void InsertNew(List<string> fixes, int index, IReadOnlyList<string> names)
    {
        foreach (string name in names)
        {
            if (IndexOf(fixes, name) < 0)
            {
                fixes.Insert(index, name);
                index++;
            }
        }
    }

    /// <summary>
    /// <paramref name="fixes"/> without the aircraft's departure and destination airports, and without the adjacent repeats that
    /// leaves. A navaid named like an airport's FAA id (the OAK VORTAC) is a fix of the route and stays.
    /// </summary>
    private static List<string> WithoutAirports(List<string> fixes, AircraftModel aircraft, NavigationDatabase navDb)
    {
        var kept = new List<string>();
        foreach (string fix in fixes)
        {
            bool isAirport =
                (navDb.GetNavaidCapability(fix) is null)
                && (NavigationDatabase.AirportIdsMatch(fix, aircraft.Departure) || NavigationDatabase.AirportIdsMatch(fix, aircraft.Destination));
            bool repeats = (kept.Count > 0) && string.Equals(kept[^1], fix, StringComparison.OrdinalIgnoreCase);
            if (!isAirport && !repeats)
            {
                kept.Add(fix);
            }
        }

        return kept;
    }
}
