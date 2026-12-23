using Microsoft.Extensions.Logging;
using Yaat.Sim.Data;

namespace Yaat.Sim.Commands;

public static class RouteChainer
{
    private static readonly ILogger Log = SimLog.CreateLogger("RouteChainer");

    /// <summary>
    /// If the last resolved fix is a token of the aircraft's filed route, appends all subsequent route fixes. This is how
    /// "DCT SUNOL" automatically picks up the rest of the filed route after SUNOL, with the whole STAR transition, airway
    /// or military route SUNOL enters (<see cref="ExpandBeyondToken"/>). The first matching token wins.
    /// </summary>
    public static void AppendRouteRemainder(List<ResolvedFix> resolved, string aircraftRoute)
    {
        if (resolved.Count == 0)
        {
            return;
        }

        string[] routeTokens = aircraftRoute.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        int matchIndex = FindRouteToken(routeTokens, resolved[^1].Name);
        if (matchIndex < 0 || matchIndex >= routeTokens.Length - 1)
        {
            return;
        }

        NavigationDatabase navDb = NavigationDatabase.Instance;
        AppendResolvedFixes(resolved, ExpandBeyondToken(routeTokens, matchIndex, resolved[^1].Name, navDb), navDb);
    }

    /// <summary>
    /// The route fixes beyond the token at <paramref name="matchIndex"/>, which names <paramref name="fixName"/>. The
    /// expansion starts at that token, so the procedure or airway after it is joined at the fix; a token that expands as
    /// something other than the fix (a procedure or route of the same name) is left out and only the tokens after it expand.
    /// </summary>
    private static IEnumerable<string> ExpandBeyondToken(string[] routeTokens, int matchIndex, string fixName, NavigationDatabase navDb)
    {
        // Flight-plan context: no fabricated SID transitions.
        List<string> fromFix = RouteExpander.Expand(string.Join(' ', routeTokens[matchIndex..]), navDb, includeAllTransitionsOnMismatch: false);
        if ((fromFix.Count > 0) && fromFix[0].Equals(fixName, StringComparison.OrdinalIgnoreCase))
        {
            return fromFix.Skip(1);
        }

        return RouteExpander.Expand(string.Join(' ', routeTokens[(matchIndex + 1)..]), navDb, includeAllTransitionsOnMismatch: false);
    }

    /// <summary>
    /// Like <see cref="AppendRouteRemainder"/>, the transition or airway a literal token enters included, but when the last
    /// resolved fix is not a literal token of the filed route, finds it in the fully expanded route — a fix of a filed SID or
    /// STAR, or in the middle of an airway — and appends the fixes after its last occurrence. Nothing is appended when the
    /// route does not contain the fix.
    /// </summary>
    public static void AppendFiledRouteRemainder(List<ResolvedFix> resolved, string aircraftRoute)
    {
        if (resolved.Count == 0)
        {
            return;
        }

        string lastFix = resolved[^1].Name;
        string[] routeTokens = aircraftRoute.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (FindRouteToken(routeTokens, lastFix) >= 0)
        {
            AppendRouteRemainder(resolved, aircraftRoute);
            return;
        }

        NavigationDatabase navDb = NavigationDatabase.Instance;
        List<string> expanded = RouteExpander.Expand(aircraftRoute, navDb, includeAllTransitionsOnMismatch: false);
        int matchIndex = FindLastOccurrence(expanded, lastFix);
        if (matchIndex < 0 || matchIndex >= expanded.Count - 1)
        {
            return;
        }

        AppendResolvedFixes(resolved, expanded.Skip(matchIndex + 1), navDb);
    }

    private static int FindRouteToken(string[] routeTokens, string fixName)
    {
        for (int i = 0; i < routeTokens.Length; i++)
        {
            // Route entries may have altitude/speed constraints like "FIX.A50"
            string fixPart = routeTokens[i].Split('.')[0].ToUpperInvariant();
            if (fixPart == fixName)
            {
                return i;
            }
        }

        return -1;
    }

    private static int FindLastOccurrence(List<string> expanded, string fixName)
    {
        for (int i = expanded.Count - 1; i >= 0; i--)
        {
            if (expanded[i].Equals(fixName, StringComparison.OrdinalIgnoreCase))
            {
                return i;
            }
        }

        return -1;
    }

    private static void AppendResolvedFixes(List<ResolvedFix> resolved, IEnumerable<string> fixNames, NavigationDatabase navDb)
    {
        foreach (string fixName in fixNames)
        {
            if (resolved.Count > 0 && fixName.Equals(resolved[^1].Name, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            // ResolveFixOrFrd so fix/radial/distance tokens in the filed route chain like any other
            // fix, matching ArrivalRouteResolver. Unresolvable names are logged rather than dropped
            // in silence — this path previously discarded them with no trace at all.
            (double Lat, double Lon)? pos = navDb.ResolveFixOrFrd(fixName);
            if (pos is null)
            {
                Log.CouldNotResolveNavFixWhile(fixName);
                continue;
            }

            resolved.Add(new ResolvedFix(fixName, pos.Value.Lat, pos.Value.Lon));
        }
    }
}

internal static partial class RouteChainerLog
{
    [LoggerMessage(Level = LogLevel.Warning, Message = "Could not resolve nav fix '{Fix}' while chaining the filed route; skipping")]
    internal static partial void CouldNotResolveNavFixWhile(this ILogger logger, string fix);
}
