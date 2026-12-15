using Yaat.Sim.Commands;
using Yaat.Sim.Data;
using Yaat.Sim.Data.MilitaryRoutes;
using Yaat.Sim.Data.Vnas;

namespace Yaat.Sim;

public static class ProgrammedFixResolver
{
    public static HashSet<string> Resolve(
        string? route,
        string? expectedApproach,
        string? destination,
        string? departure,
        IReadOnlyList<string>? activeApproachFixNames,
        string? activeStarId,
        string? destinationRunway
    )
    {
        var fixes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        NavigationDatabase navDb = NavigationDatabase.Instance;

        if (!string.IsNullOrEmpty(route))
        {
            ExpandRouteInto(fixes, route);
            foreach (string name in RouteExpander.Expand(route, navDb, includeAllTransitionsOnMismatch: false))
            {
                fixes.Add(name);
            }
        }

        string? resolvedRunway = destinationRunway;

        if (!string.IsNullOrEmpty(expectedApproach))
        {
            string airport = !string.IsNullOrEmpty(destination) ? destination : (departure ?? "");
            if (!string.IsNullOrEmpty(airport))
            {
                string resolvedId = navDb.ResolveApproachId(airport, expectedApproach) ?? expectedApproach;
                CifpApproachProcedure? procedure = navDb.GetApproach(airport, resolvedId);
                if (procedure is not null)
                {
                    foreach (string name in ApproachCommandHandler.GetApproachFixNames(procedure))
                    {
                        fixes.Add(name);
                    }

                    // Derive runway from approach if not explicitly set
                    if (resolvedRunway is null && procedure.Runway is not null)
                    {
                        resolvedRunway = procedure.Runway;
                    }
                }
            }
        }

        if (activeApproachFixNames is not null)
        {
            foreach (string name in activeApproachFixNames)
            {
                fixes.Add(name);
            }
        }

        // Expand STAR runway transition fixes if we have both a STAR and a runway
        if (!string.IsNullOrEmpty(activeStarId) && resolvedRunway is not null)
        {
            string airport = !string.IsNullOrEmpty(destination) ? destination : (departure ?? "");
            if (!string.IsNullOrEmpty(airport))
            {
                IReadOnlyList<string>? rwFixes = navDb.GetStarRunwayTransitions(airport, activeStarId, resolvedRunway);
                if (rwFixes is not null)
                {
                    foreach (string name in rwFixes)
                    {
                        fixes.Add(name);
                    }
                }
            }
        }

        return fixes;
    }

    /// <summary>
    /// Adds the fix names a filed route string contributes without procedure expansion: dot-notation (FIX.AIRWAY), bare
    /// airways and military routes, with every other token — a procedure name included — as it stands. The fixes of a
    /// filed SID or STAR are added by <see cref="Resolve"/> through <see cref="RouteExpander.Expand"/>.
    /// </summary>
    private static void ExpandRouteInto(HashSet<string> fixes, string route)
    {
        NavigationDatabase navDb = NavigationDatabase.Instance;
        string[] tokens = route.Split(' ', StringSplitOptions.RemoveEmptyEntries);

        for (int i = 0; i < tokens.Length; i++)
        {
            string token = tokens[i];

            // Skip numeric-only tokens (altitude/speed constraints)
            if (double.TryParse(token.Split('.')[0], out _))
            {
                continue;
            }

            // Military training route. Checked before the dot branch below, which treats *any*
            // dotted token as FIX.AIRWAY without consulting IsAirway and would mangle a dotted
            // military route token. This mirrors RouteExpander's branch so a filed IR/VR route
            // highlights its points on the scope instead of being drawn as a single pseudo-fix.
            if (navDb.IsMilitaryRoute(token))
            {
                string? entryAnchor = i > 0 ? tokens[i - 1].Split('.')[0] : null;
                string? exitAnchor = i + 1 < tokens.Length ? tokens[i + 1].Split('.')[0] : null;
                foreach (string name in MilitaryRouteExpander.Expand(token, entryAnchor, exitAnchor, navDb))
                {
                    fixes.Add(name);
                }

                continue;
            }

            // Dot-notation: FIX.AIRWAY (e.g., "PORTE.V25")
            int dotIndex = token.IndexOf('.');
            if (dotIndex >= 0)
            {
                string fixName = token[..dotIndex];
                string airwayId = token[(dotIndex + 1)..];
                if (!string.IsNullOrEmpty(fixName))
                {
                    fixes.Add(fixName);
                }

                // Expand airway segment from this fix to the next token (exit fix)
                if (!string.IsNullOrEmpty(airwayId) && i + 1 < tokens.Length)
                {
                    string nextToken = tokens[i + 1];
                    int nextDot = nextToken.IndexOf('.');
                    string exitFix = nextDot >= 0 ? nextToken[..nextDot] : nextToken;
                    IReadOnlyList<string> segment = navDb.ExpandAirwaySegment(airwayId, fixName, exitFix);
                    foreach (string segFix in segment)
                    {
                        fixes.Add(segFix);
                    }
                }

                continue;
            }

            // Bare airway token: "ENTRY AIRWAY EXIT" format
            if (navDb.IsAirway(token) && i > 0 && i + 1 < tokens.Length)
            {
                string prevToken = tokens[i - 1];
                int prevDot = prevToken.IndexOf('.');
                string entryFix = prevDot >= 0 ? prevToken[..prevDot] : prevToken;
                string nextToken = tokens[i + 1];
                int nextDot = nextToken.IndexOf('.');
                string exitFix = nextDot >= 0 ? nextToken[..nextDot] : nextToken;
                IReadOnlyList<string> segment = navDb.ExpandAirwaySegment(token, entryFix, exitFix);
                foreach (string segFix in segment)
                {
                    fixes.Add(segFix);
                }

                continue;
            }

            // Plain fix or procedure name — add as-is
            fixes.Add(token);
        }
    }
}
