using System.Globalization;
using Yaat.Sim;
using Yaat.Sim.Commands;
using Yaat.Sim.Data;
using Yaat.Sim.Data.Vnas;
using Yaat.Sim.LiveTraffic;

namespace Yaat.Client.ContextMenus;

/// <summary>
/// The fix list the fix flyouts share: the aircraft's remaining route (<see cref="DirectToRoute"/>), each fix's distance and
/// magnetic bearing from the aircraft (<see cref="DistanceAndBearing"/>), the other fixes matching what is typed, nearest first
/// (<see cref="Matches"/>), whether a typed fix is known (<see cref="IsKnownFix"/>) and whether it is a fix-radial-distance
/// (<see cref="IsFrd"/>). Every lookup reads
/// <see cref="NavigationDatabase.InstanceOrNull"/> and answers without it. It also holds the one reading of the filed route
/// with its expected approach (<see cref="FiledRoute"/>), which the route-fix aliases and <see cref="RemainingRoute"/> share.
/// </summary>
public static class FixList
{
    /// <summary>The most matches <see cref="Matches"/> lists.</summary>
    public const int MaxMatches = 50;

    /// <summary>
    /// The aircraft's route from the fix it is navigating to on. Without a navigating-to fix the list is the whole route
    /// (<see cref="IMenuAircraft.RouteFixNames"/>); otherwise it is the navigation route from that fix on, then the filed
    /// route's fixes after the last of them, then the destination — each fix once, in order, ignoring case, and with the
    /// departure airport never listed. It expands the filed route, so a caller reads it once and keeps it rather than on each
    /// refresh; without the navigation data the filed route adds nothing.
    /// </summary>
    public static IReadOnlyList<string> DirectToRoute(IMenuAircraft aircraft)
    {
        if (string.IsNullOrEmpty(aircraft.NavigatingTo))
        {
            return aircraft.RouteFixNames();
        }

        bool expands = !string.IsNullOrWhiteSpace(aircraft.Route) && (NavigationDatabase.InstanceOrNull is not null);
        IReadOnlyList<string> filed = expands ? NavigationDatabase.Instance.ExpandRoute(aircraft.Route) : [];
        List<string> fixes = RouteFrom(aircraft.NavigationRoute, aircraft.NavigatingTo, filed);
        InsertNew(fixes, fixes.Count, string.IsNullOrWhiteSpace(aircraft.Destination) ? [] : [aircraft.Destination]);
        return fixes;
    }

    /// <summary>
    /// The navigation route from <paramref name="next"/> on, then the fixes of <paramref name="filed"/> after the last of them,
    /// each once ignoring case.
    /// </summary>
    private static List<string> RouteFrom(IReadOnlyList<string> navRoute, string next, IReadOnlyList<string> filed)
    {
        var fixes = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void TryAdd(string fix)
        {
            if (!string.IsNullOrWhiteSpace(fix) && seen.Add(fix))
            {
                fixes.Add(fix);
            }
        }

        AddNavRouteFromNext(navRoute, next, TryAdd);
        AddFiledRouteAfter((navRoute.Count > 0) ? navRoute[^1] : next, filed, TryAdd);
        return fixes;
    }

    /// <summary>
    /// The fix the aircraft flies to: its navigating-to fix unless that is a synthetic arc or pattern point name, else the
    /// first named fix of its navigation route that is not one; empty when it flies to none, as on a heading.
    /// </summary>
    public static string NextFix(IMenuAircraft aircraft)
    {
        if (!string.IsNullOrEmpty(aircraft.NavigatingTo) && !IsSyntheticPoint(aircraft.NavigatingTo))
        {
            return aircraft.NavigatingTo;
        }

        foreach (string name in aircraft.NavigationRoute)
        {
            if (!IsSyntheticPoint(name))
            {
                return name;
            }
        }

        return "";
    }

    /// <summary>The fixes the aircraft still flies, next first; none while it flies to no fix.</summary>
    public static IReadOnlyList<string> FlownFixes(IMenuAircraft aircraft) =>
        (NextFix(aircraft) is { Length: > 0 } next) ? RouteFrom(RealRoute(aircraft.NavigationRoute), next, []) : [];

    /// <summary>The navigation route without the synthetic arc and pattern point names, which no direct can name.</summary>
    private static IReadOnlyList<string> RealRoute(IReadOnlyList<string> navRoute) => [.. navRoute.Where(name => !IsSyntheticPoint(name))];

    private static bool IsSyntheticPoint(string name) => NavigationTarget.IsSyntheticArcName(name) || NavigationTarget.IsPatternPointName(name);

    /// <summary>
    /// The fixes ahead, the departure and destination airports left out: those the aircraft still flies, next first, then the
    /// filed route's (<see cref="FiledRoute"/>) after the last of them, then the expected approach's own still ahead. Flying to
    /// no fix, it is the filed route and the approach from the first fix still ahead (<see cref="FixesAhead"/>). Each fix is
    /// listed once, where it comes first. Without the navigation data only the flown fixes are listed.
    /// </summary>
    public static IReadOnlyList<string> RemainingRoute(IMenuAircraft aircraft, NavigationDatabase? navDb)
    {
        IReadOnlyList<string> flown = FlownFixes(aircraft);
        if (navDb is null)
        {
            return
            [
                .. flown.Where(fix =>
                    !NavigationDatabase.AirportIdsMatch(fix, aircraft.Destination) && !NavigationDatabase.AirportIdsMatch(fix, aircraft.Departure)
                ),
            ];
        }

        List<string> filed = FiledRoute(aircraft, navDb);
        List<string> fixes = (flown.Count == 0) ? filed : RouteFrom(RealRoute(aircraft.NavigationRoute), flown[0], filed);
        if (ExpectedApproach(aircraft, navDb) is { } approach)
        {
            InsertNew(fixes, fixes.Count, ApproachFixesAhead(approach, fixes, flown));
        }

        IEnumerable<string> ahead = (flown.Count == 0) ? FixesAhead(aircraft, fixes, navDb) : fixes;
        return
        [
            .. ahead
                .Where(fix => !IsAirport(fix, aircraft.Destination, navDb) && !IsAirport(fix, aircraft.Departure, navDb))
                .Distinct(StringComparer.OrdinalIgnoreCase),
        ];
    }

    /// <summary>
    /// <paramref name="route"/> from the fix a proceed on course would rejoin it at
    /// (<see cref="LiveTrafficAssumer.NextFixAlongRoute(LatLon, double, IReadOnlyList{ResolvedFix})"/>), the departure airport
    /// standing before its first fix so that one counts while it is still ahead. The destination airport is appended after the
    /// last fix only for the search a behind fix makes (<see cref="StartWhenBehind"/>), as the end of its leg; both airports are
    /// points only, left out of the returned names by index. None when every fix is behind.
    /// </summary>
    private static IEnumerable<string> FixesAhead(IMenuAircraft aircraft, List<string> route, NavigationDatabase navDb)
    {
        var resolved = new List<ResolvedFix>();
        if (navDb.GetAirportPosition(aircraft.Departure) is { } departure)
        {
            resolved.Add(new ResolvedFix(aircraft.Departure, departure.Lat, departure.Lon));
        }

        int fixesFrom = resolved.Count;
        foreach (string name in route)
        {
            if (navDb.ResolveFixOrFrd(name) is { } position)
            {
                resolved.Add(new ResolvedFix(name, position.Lat, position.Lon));
            }
        }

        int nameCount = resolved.Count;
        int next = LiveTrafficAssumer.NextFixAlongRoute(aircraft.Position, aircraft.GroundSpeedKnots, resolved);
        if (next < 0)
        {
            return [];
        }

        if (navDb.GetAirportPosition(aircraft.Destination) is { } destination)
        {
            resolved.Add(new ResolvedFix(aircraft.Destination, destination.Lat, destination.Lon));
        }

        int from = Math.Max(StartWhenBehind(aircraft, resolved, next), fixesFrom);
        return (from >= nameCount) ? [] : resolved.Skip(from).Take(nameCount - from).Select(fix => fix.Name);
    }

    /// <summary>
    /// <paramref name="next"/> unless the fix there lies 90 degrees or more off the aircraft's true heading; then the end of
    /// the closest leg within <see cref="LiveTrafficAssumer.RejoinMinDistanceNm"/> of the aircraft and aligned with its heading,
    /// skipping any point there that is passed or too close as the shared rule does, or <paramref name="next"/> when no later
    /// leg qualifies.
    /// </summary>
    private static int StartWhenBehind(IMenuAircraft aircraft, List<ResolvedFix> resolved, int next)
    {
        if ((next + 1 >= resolved.Count) || !IsBehind(aircraft, Point(resolved[next])))
        {
            return next;
        }

        int leg = ClosestAlignedLeg(aircraft, resolved, next);
        return (leg < 0) ? next : FirstPointNotPassed(aircraft, resolved, leg + 1);
    }

    private static bool IsBehind(IMenuAircraft aircraft, LatLon fix) =>
        new TrueHeading(GeoMath.BearingTo(aircraft.Position, fix)).AbsAngleTo(new TrueHeading(aircraft.HeadingDegrees)) >= 90;

    private static int ClosestAlignedLeg(IMenuAircraft aircraft, List<ResolvedFix> resolved, int next)
    {
        var heading = new TrueHeading(aircraft.HeadingDegrees);
        int closest = -1;
        double closestFt = double.MaxValue;
        for (int j = next; j < resolved.Count - 1; j++)
        {
            LatLon from = Point(resolved[j]);
            LatLon to = Point(resolved[j + 1]);
            double ft = GeoMath.DistanceToSegmentFt(aircraft.Position, from, to);
            bool within = ft <= (LiveTrafficAssumer.RejoinMinDistanceNm * GeoMath.FeetPerNm);
            bool aligned = new TrueHeading(GeoMath.BearingTo(from, to)).AbsAngleTo(heading) < 90;
            if (within && aligned && (ft < closestFt))
            {
                closestFt = ft;
                closest = j;
            }
        }

        return closest;
    }

    private static int FirstPointNotPassed(IMenuAircraft aircraft, List<ResolvedFix> resolved, int k)
    {
        while (k < resolved.Count)
        {
            IReadOnlyList<ResolvedFix> pair = [resolved[k - 1], resolved[k]];
            if (LiveTrafficAssumer.NextFixAlongRoute(aircraft.Position, aircraft.GroundSpeedKnots, pair) >= 0)
            {
                return k;
            }

            k++;
        }

        return resolved.Count;
    }

    private static LatLon Point(ResolvedFix fix) => new(fix.Lat, fix.Lon);

    /// <summary>
    /// <paramref name="fix"/>'s distance and magnetic bearing from <paramref name="from"/>, <c>31 NM · 184°</c>: the distance to
    /// the whole mile, the bearing made magnetic by the declination at <paramref name="from"/> (so it reads as the heading the
    /// aircraft would fly there), 001 to 360. <paramref name="fix"/> may be a fix-radial-distance. Null when it has no position
    /// or the navigation data is not loaded.
    /// </summary>
    public static string? DistanceAndBearing(LatLon from, string fix)
    {
        if (Position(fix) is not { } position)
        {
            return null;
        }

        double distance = GeoMath.DistanceNm(from, position);
        double bearing = MagneticDeclination.TrueToMagnetic(GeoMath.BearingTo(from, position), from);
        string miles = Math.Round(distance, MidpointRounding.AwayFromZero).ToString("0", CultureInfo.InvariantCulture);
        return $"{miles} NM · {HeadingFlyout.WholeHeading(bearing).ToString("D3", CultureInfo.InvariantCulture)}°";
    }

    /// <summary>
    /// Every fix whose name starts with <paramref name="prefix"/>, nearest to <paramref name="from"/> first, leaving out
    /// <paramref name="excluded"/> (ignoring case), at most <see cref="MaxMatches"/>; none for a blank prefix or without the
    /// navigation data.
    /// </summary>
    public static IReadOnlyList<string> Matches(string prefix, LatLon from, IReadOnlyCollection<string> excluded)
    {
        if (string.IsNullOrWhiteSpace(prefix) || (NavigationDatabase.InstanceOrNull is not { } db))
        {
            return [];
        }

        var skip = new HashSet<string>(excluded, StringComparer.OrdinalIgnoreCase);
        return [.. db.FixesNear(from, prefix.Trim()).Select(fix => fix.Name).Where(name => !skip.Contains(name)).Take(MaxMatches)];
    }

    /// <summary>
    /// Whether <paramref name="text"/> names a fix or a fix-radial-distance the direct-to parser resolves for a typed command
    /// (an FRD off a navaid that cannot give it, such as a plain VOR or a DME, is not: <see cref="NavaidCapabilities.FrdRefusal"/>);
    /// true without the navigation data, which cannot tell.
    /// </summary>
    public static bool IsKnownFix(string text)
    {
        if (NavigationDatabase.InstanceOrNull is not { } db)
        {
            return true;
        }

        return (db.GetFixPosition(text) is not null) || IsTypeableFrd(text, db);
    }

    private static bool IsTypeableFrd(string text, NavigationDatabase db) =>
        (NavaidCapabilities.FrdRefusal(db, text) is null) && (FrdResolver.Resolve(text, db) is not null);

    /// <summary>
    /// The one fix or fix-radial-distance a fix box's <paramref name="text"/> names, trimmed and upper-cased, when the navigation
    /// data knows it (<see cref="IsKnownFix"/>); null for a blank box, several words or an unknown fix.
    /// </summary>
    public static string? TypedFixOrFrd(string text)
    {
        string fix = text.Trim().ToUpperInvariant();
        return ((fix.Length == 0) || fix.Any(char.IsWhiteSpace) || !IsKnownFix(fix)) ? null : fix;
    }

    /// <summary>
    /// The one place or place-anchored fix-radial-distance a place box's <paramref name="text"/> names (the Warp flyout's, read as
    /// the typed WARP reads it), trimmed and upper-cased: what <see cref="TypedFixOrFrd"/> takes, plus a bare airport id
    /// (<c>PAO</c>) and an FRD anchored on one (<c>PAO090005</c>). Null for a blank box, several words or an unknown place.
    /// </summary>
    public static string? TypedPlaceOrFrd(string text)
    {
        string place = text.Trim().ToUpperInvariant();
        return ((place.Length == 0) || place.Any(char.IsWhiteSpace) || !IsKnownPlace(place)) ? null : place;
    }

    /// <summary>
    /// Whether the navigation data knows <paramref name="text"/> as a place: a fix or an airport by any of its ids
    /// (<see cref="NavigationDatabase.GetFixOrAirportPosition"/>), or an FRD on one; true without the navigation data, which cannot tell.
    /// </summary>
    private static bool IsKnownPlace(string text)
    {
        if (NavigationDatabase.InstanceOrNull is not { } db)
        {
            return true;
        }

        return (db.GetFixOrAirportPosition(text) is not null) || IsTypeablePlaceFrd(text, db);
    }

    private static bool IsTypeablePlaceFrd(string text, NavigationDatabase db) =>
        (NavaidCapabilities.FrdRefusal(db, text) is null) && (FrdResolver.ResolveLocation(text, db) is not null);

    /// <summary>
    /// Whether <paramref name="text"/> is a fix-radial-distance anchored on a place (<see cref="TypedPlaceOrFrd"/>) rather than a
    /// fix's or an airport's own name; false without the navigation data.
    /// </summary>
    public static bool IsPlaceFrd(string text) =>
        (NavigationDatabase.InstanceOrNull is { } db) && (db.GetFixOrAirportPosition(text) is null) && IsTypeablePlaceFrd(text, db);

    /// <summary>The typed <paramref name="prefix"/>'s own list row when it is a fix-radial-distance, upper-cased; none otherwise.</summary>
    public static IReadOnlyList<string> FrdRow(string prefix)
    {
        string typed = prefix.ToUpperInvariant();
        return ((typed.Length > 0) && IsFrd(typed)) ? [typed] : [];
    }

    /// <summary>
    /// Whether <paramref name="text"/> is a fix-radial-distance (<c>RBL184031</c>) the direct-to parser resolves for a typed
    /// command rather than a fix's own name; false without the navigation data.
    /// </summary>
    public static bool IsFrd(string text) =>
        (NavigationDatabase.InstanceOrNull is { } db) && (db.GetFixPosition(text) is null) && IsTypeableFrd(text, db);

    /// <summary>
    /// <paramref name="fix"/>'s position, a fix's own or a fix-radial-distance's point; null when it has none or the navigation
    /// data is not loaded.
    /// </summary>
    public static LatLon? Position(string fix)
    {
        if (NavigationDatabase.InstanceOrNull is not { } db)
        {
            return null;
        }

        return (db.GetFixPosition(fix) is { } position) ? new LatLon(position.Lat, position.Lon) : FrdResolver.Resolve(fix, db);
    }

    /// <summary>
    /// Adds the navigation route from the first entry equal to <paramref name="navigatingTo"/> on, or that fix alone
    /// when the route does not carry it.
    /// </summary>
    private static void AddNavRouteFromNext(IReadOnlyList<string> navRoute, string navigatingTo, Action<string> tryAdd)
    {
        int start = IndexOfFix(navRoute, navigatingTo);
        if (start < 0)
        {
            tryAdd(navigatingTo);
            return;
        }

        for (int i = start; i < navRoute.Count; i++)
        {
            tryAdd(navRoute[i]);
        }
    }

    /// <summary>
    /// Adds the fixes of the filed route <paramref name="expanded"/> after <paramref name="last"/>, or nothing when it does not
    /// carry that fix.
    /// </summary>
    private static void AddFiledRouteAfter(string last, IReadOnlyList<string> expanded, Action<string> tryAdd)
    {
        int lastIndex = LastIndexOfFix(expanded, last);
        if (lastIndex < 0)
        {
            return;
        }

        for (int i = lastIndex + 1; i < expanded.Count; i++)
        {
            tryAdd(expanded[i]);
        }
    }

    /// <summary>The index of the first entry of <paramref name="fixes"/> equal to <paramref name="fix"/> ignoring case, or -1.</summary>
    private static int IndexOfFix(IReadOnlyList<string> fixes, string fix)
    {
        for (int i = 0; i < fixes.Count; i++)
        {
            if (string.Equals(fixes[i], fix, StringComparison.OrdinalIgnoreCase))
            {
                return i;
            }
        }

        return -1;
    }

    /// <summary>The index of the last entry of <paramref name="fixes"/> equal to <paramref name="fix"/> ignoring case, or -1.</summary>
    private static int LastIndexOfFix(IReadOnlyList<string> fixes, string fix)
    {
        for (int i = fixes.Count - 1; i >= 0; i--)
        {
            if (string.Equals(fixes[i], fix, StringComparison.OrdinalIgnoreCase))
            {
                return i;
            }
        }

        return -1;
    }

    /// <summary>
    /// Every fix of the filed route in order, its airways, SID and STAR expanded. With the expected approach known, a
    /// filed STAR's branch for that approach's runway follows the STAR's fixes, and the approach's own fixes come last, STAR or
    /// not. The departure and destination airports are left out.
    /// </summary>
    public static List<string> FiledRoute(IMenuAircraft aircraft, NavigationDatabase navDb)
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
    internal static string WithoutDirects(string route) =>
        string.Join(
            ' ',
            route.Split(' ', StringSplitOptions.RemoveEmptyEntries).Where(token => !token.Equals("DCT", StringComparison.OrdinalIgnoreCase))
        );

    /// <summary>The first STAR the route names and the route up to and including it, read as the route expander reads tokens.</summary>
    internal static (string Id, string RouteThroughStar)? FiledStar(string route, NavigationDatabase navDb)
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

    /// <summary>The approach the aircraft expects at its destination; null when it expects none the navigation data knows.</summary>
    internal static CifpApproachProcedure? ExpectedApproach(IMenuAircraft aircraft, NavigationDatabase navDb)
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
    internal static IReadOnlyList<string> StarBranch(string airport, string starId, string? runway, NavigationDatabase navDb)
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
                .Where(names => (names.Count > 0) && (IndexOfFix(route, names[0]) >= 0))
                .MaxBy(names => IndexOfFix(route, names[0]))
            ?? [];
        return [.. transition, .. FixNames(approach.CommonLegs.TakeWhile(leg => leg.FixRole != CifpFixRole.MAP))];
    }

    /// <summary>The fixes <paramref name="legs"/> name, in order.</summary>
    internal static List<string> FixNames(IEnumerable<CifpLeg> legs) =>
        [.. legs.Select(leg => leg.FixIdentifier).Where(name => !string.IsNullOrEmpty(name))];

    /// <summary>
    /// The approach's fixes the aircraft has not flown: all of them, or those after the last it still flies; none when it flies
    /// to the missed approach point.
    /// </summary>
    private static List<string> ApproachFixesAhead(CifpApproachProcedure approach, List<string> route, IReadOnlyList<string> flown)
    {
        bool IsFlown(string name) => IndexOfFix(flown, name) >= 0;

        List<string> names = ApproachFixes(approach, route);
        bool atItsEnd = FixNames(approach.CommonLegs.Where(leg => leg.FixRole == CifpFixRole.MAP)).Any(IsFlown);
        return atItsEnd ? [] : names[(names.FindLastIndex(IsFlown) + 1)..];
    }

    /// <summary>Inserts the names <paramref name="fixes"/> does not hold yet at <paramref name="index"/>, in order.</summary>
    private static void InsertNew(List<string> fixes, int index, IReadOnlyList<string> names)
    {
        foreach (string name in names)
        {
            if (IndexOfFix(fixes, name) < 0)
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
    private static List<string> WithoutAirports(List<string> fixes, IMenuAircraft aircraft, NavigationDatabase navDb)
    {
        var kept = new List<string>();
        foreach (string fix in fixes)
        {
            bool isAirport = IsAirport(fix, aircraft.Departure, navDb) || IsAirport(fix, aircraft.Destination, navDb);
            bool repeats = (kept.Count > 0) && string.Equals(kept[^1], fix, StringComparison.OrdinalIgnoreCase);
            if (!isAirport && !repeats)
            {
                kept.Add(fix);
            }
        }

        return kept;
    }

    /// <summary>Whether <paramref name="fix"/> is the airport <paramref name="airport"/> rather than a navaid sharing its FAA id.</summary>
    private static bool IsAirport(string fix, string airport, NavigationDatabase navDb) =>
        (navDb.GetNavaidCapability(fix) is null) && NavigationDatabase.AirportIdsMatch(fix, airport);
}
