using System.Text.Json;
using Yaat.Sim.Data;
using Yaat.Sim.Data.Mva;
using Yaat.Sim.Data.Odps;

namespace Yaat.Sim.Commands;

/// <summary>
/// The altitudes an obstacle departure's legs climb to for the filed route: a route altitude whose route matches the route after
/// the leg's fix (airway, then direction by the 90 degree rule), else the leg's own, a symbol (MEA, MCA, MOCA) resolved by the
/// MEA rule from the airway minimums of the segment the route leaves the fix by, an MCA-bearing symbol taking that segment's MCA
/// when one is published, else its MEA. A leg's MEA/MCA no airway gives (a direct route) stands in as the altitude the clearance
/// gives, else the MVA at the leg's fix rounded up to the next 1,000 ft; a number beside the symbol is a floor under it. A
/// clause's crossings resolve by the same rule; a symbolic route altitude is not resolved. A clause that climbs to the MEA
/// (<see cref="ClimbsToMea"/>) gets the MEA at its last fix as <see cref="OdpPath.MeaFloorFt"/>.
/// </summary>
internal static class OdpMinimumAltitudes
{
    /// <summary>
    /// <paramref name="path"/> with every leg's at-or-above altitude resolved; null with <paramref name="unknown"/> naming the
    /// symbol and its fix when one is not known for the route (no airway, no altitude given, no MVA at the fix), a crossing's is
    /// not (<see cref="ResolveCrossings"/>), or a route altitude is symbolic. The legs resolved from the MVA are the path's
    /// <see cref="OdpPath.MvaClimbs"/>, in order; its crossings are <see cref="OdpPath.Crossings"/>.
    /// </summary>
    internal static OdpPath? Resolve(OdpProcedure clause, OdpPath path, OdpAltitudeQuery query, out (string Symbol, string? Fix)? unknown)
    {
        unknown = null;
        List<OdpMvaClimb> mvaClimbs = [];
        int?[] altitudes = new int?[path.Legs.Count];
        for (int i = 0; i < path.Legs.Count; i++)
        {
            OdpLegEntry leg = path.Legs[i];
            string? fix = leg.Fix?.Ident ?? leg.Navaid;
            (string? airway, string? toward) = AfterFix(query.Route, fix);
            int? sectorFeet =
                (IsHold(leg) && (path.SectorHold is { } held) && string.Equals(held.Fix, fix, StringComparison.OrdinalIgnoreCase)) ? held.Feet : null;
            altitudes[i] = RouteAltitude(clause.RouteAltitudes, fix, airway, toward) ?? LegAltitude(clause, leg, fix, (airway, toward), sectorFeet);
            if (altitudes[i] is null)
            {
                (altitudes[i], OdpMvaClimb? climb) = StandIn(leg, fix, i, query);
                if (climb is not null)
                {
                    mvaClimbs.Add(climb);
                }
            }

            string? symbol = leg.Altitude?.AtOrBelow?.Symbol ?? ((altitudes[i] is null) ? leg.Altitude?.AtOrAbove?.Symbol : null);
            if (symbol is not null)
            {
                unknown = (symbol, fix);
                return null;
            }
        }

        return Completed(clause, path with { Altitudes = altitudes, MvaClimbs = mvaClimbs }, query, out unknown);
    }

    /// <summary>
    /// <paramref name="path"/> with the clause's crossings resolved (<see cref="ResolveCrossings"/>), and with the MEA floor at
    /// its last fix when the query climbs to the MEA (<see cref="WithMeaFloor"/>); null with <paramref name="unknown"/> naming a
    /// symbolic route altitude, which nothing resolves yet, or a crossing or an MEA no rule gives.
    /// </summary>
    private static OdpPath? Completed(OdpProcedure clause, OdpPath path, OdpAltitudeQuery query, out (string Symbol, string? Fix)? unknown)
    {
        unknown = SymbolicElsewhere(clause);
        IReadOnlyList<OdpResolvedCrossing>? crossings = (unknown is null) ? ResolveCrossings(clause, query, out unknown) : null;
        if (crossings is null)
        {
            return null;
        }

        OdpPath completed = path with { Crossings = crossings };
        return query.ClimbsToMea ? WithMeaFloor(clause, completed, query, out unknown) : completed;
    }

    /// <summary>
    /// <paramref name="path"/> with the MEA at its last fix as its floor (<see cref="OdpPath.MeaFloorFt"/>); null with
    /// <paramref name="unknown"/> naming MEA and the fix when the path has no fix or no MEA is known there.
    /// </summary>
    private static OdpPath? WithMeaFloor(OdpProcedure clause, OdpPath path, OdpAltitudeQuery query, out (string Symbol, string? Fix)? unknown)
    {
        string? fix = path.Legs.Select(leg => leg.Fix?.Ident ?? leg.Navaid).LastOrDefault(name => name is not null);
        if ((fix is null) || (SymbolAltitude(clause, "MEA", fix, query) is not { } floor))
        {
            unknown = ("MEA", fix);
            return null;
        }

        unknown = null;
        return path with { MeaFloorFt = floor };
    }

    /// <summary>
    /// The altitude standing in for a leg's at-or-above MEA/MCA that no airway gives: the altitude the clearance gives, else the
    /// MVA at the leg's fix rounded up to the next 1,000 ft (with the climb it makes, unless a number beside the symbol raises the
    /// altitude above the rounded MVA, where the climb did not come from the MVA); at least the number the symbol writes. Nulls
    /// for any other leg, or no MVA there.
    /// </summary>
    private static (int? Feet, OdpMvaClimb? Climb) StandIn(OdpLegEntry leg, string? fix, int index, OdpAltitudeQuery query)
    {
        if ((leg.Altitude?.AtOrAbove?.Symbol is not { } symbol) || (fix is null) || (!NamesMeaOrMca(symbol)))
        {
            return (null, null);
        }

        if (query.GivenAltitudeFt is { } given)
        {
            return (AtLeastNumericPart(given, symbol), null);
        }

        if (MvaAtFix(fix, query.Airport) is not { } mva)
        {
            return (null, null);
        }

        return MvaStandIn(index, fix, symbol, mva);
    }

    /// <summary>The rounded MVA at a leg's fix at least the number beside its symbol; the climb only when the number did not raise it.</summary>
    private static (int? Feet, OdpMvaClimb? Climb) MvaStandIn(int index, string fix, string symbol, int mva)
    {
        int rounded = RoundUpToThousand(mva);
        int altitude = AtLeastNumericPart(rounded, symbol);
        return (altitude, (altitude == rounded) ? new OdpMvaClimb(index, fix, mva, rounded) : null);
    }

    /// <summary>The MVA at the fix (<see cref="MvaAt"/>); null when the fix is not known or no MVA is charted there.</summary>
    private static int? MvaAtFix(string fix, string airport)
    {
        NavigationDatabase navDb = NavigationDatabase.Instance;
        return (navDb.ResolveFixOrFrd(fix) is { } at) ? MvaAt(new LatLon(at.Lat, at.Lon), airport) : null;
    }

    /// <summary>
    /// The clause's crossings at their altitudes for the filed route, by the rule a leg's altitude is resolved by: a crossing's
    /// feet, else its symbol from the airway minimums of the segment the route leaves its fix by, else for an MEA/MCA the altitude
    /// the clearance gives, else the MVA at its fix rounded up to the next 1,000 ft (<see cref="StandIn"/>, with no climb of its
    /// own: a leg's climb at the same fix is the one notice). Null with <paramref name="unknown"/> naming the first symbol none
    /// of these gives, and its fix.
    /// </summary>
    internal static IReadOnlyList<OdpResolvedCrossing>? ResolveCrossings(
        OdpProcedure clause,
        OdpAltitudeQuery query,
        out (string Symbol, string? Fix)? unknown
    )
    {
        unknown = null;
        List<OdpResolvedCrossing> resolved = [];
        foreach (OdpCrossingEntry crossing in clause.Crossings)
        {
            if ((crossing.Fix is not { } fix) || (crossing.AtOrAbove is not { } above))
            {
                continue;
            }

            if ((above.Feet ?? SymbolAltitude(clause, above.Symbol, fix, query)) is not { } feet)
            {
                unknown = (above.Symbol ?? "MEA", fix);
                return null;
            }

            resolved.Add(new OdpResolvedCrossing(fix, feet));
        }

        return resolved;
    }

    /// <summary>
    /// A crossing's symbol at <paramref name="fix"/>: the airway minimum it names for the filed route, else the same minimum in
    /// another clause of the airport's file, else for an MEA/MCA the altitude the clearance gives, else the MVA at the fix rounded
    /// up; null when none is known.
    /// </summary>
    private static int? SymbolAltitude(OdpProcedure clause, string? symbol, string fix, OdpAltitudeQuery query)
    {
        if (symbol is null)
        {
            return null;
        }

        (string? airway, string? toward) = AfterFix(query.Route, fix);
        int? minimum = Minimum(clause.MinimumAltitudes, fix, symbol, airway, toward) ?? AirportMinimum(query.Airport, fix, symbol, airway, toward);
        if (minimum is { } feet)
        {
            return feet;
        }

        if (!NamesMeaOrMca(symbol))
        {
            return null;
        }

        return StandInFeet(symbol, fix, query);
    }

    /// <summary>
    /// The minimum <paramref name="symbol"/> names for the segment of <paramref name="airway"/> from <paramref name="fix"/>
    /// toward <paramref name="toward"/> in any clause of <paramref name="airport"/>'s file; null when none gives one.
    /// </summary>
    private static int? AirportMinimum(string airport, string fix, string symbol, string? airway, string? toward) =>
        NavigationDatabase
            .Instance.Odps.For(airport)
            ?.Procedures.Select(clause => Minimum(clause.MinimumAltitudes, fix, symbol, airway, toward))
            .FirstOrDefault(minimum => minimum is not null);

    private static int? StandInFeet(string symbol, string fix, OdpAltitudeQuery query) =>
        (StandInRaw(fix, query) is { } feet) ? AtLeastNumericPart(feet, symbol) : null;

    private static int? StandInRaw(string fix, OdpAltitudeQuery query) =>
        query.GivenAltitudeFt ?? ((MvaAtFix(fix, query.Airport) is { } mva) ? RoundUpToThousand(mva) : null);

    private static bool NamesMeaOrMca(string symbol) => symbol.Split('/').Any(part => (Same(part.Trim(), "MEA")) || (Same(part.Trim(), "MCA")));

    /// <summary>
    /// Whether any of <paramref name="notes"/> has a <c>climb_to</c> string value one of whose "/"-separated parts is MEA
    /// (case-insensitive, parts trimmed); false when none does.
    /// </summary>
    internal static bool ClimbsToMea(IEnumerable<IReadOnlyDictionary<string, JsonElement>>? notes) =>
        (notes ?? []).Any(note =>
            note.TryGetValue("climb_to", out JsonElement value)
            && (value.ValueKind == JsonValueKind.String)
            && (value.GetString() ?? "").Split('/').Any(part => Same(part.Trim(), "MEA"))
        );

    /// <summary>
    /// The MVA floor in feet MSL at <paramref name="position"/> on the airport's chart (<see cref="AirportChart"/>), else the
    /// highest floor at the position where that chart has no sector; null with no MVA there.
    /// </summary>
    internal static int? MvaAt(LatLon position, string airport)
    {
        MvaDatabase mvas = MvaDatabase.Default;
        return mvas.GetFloorFtMsl(position, AirportChart(mvas, airport));
    }

    /// <summary>
    /// The facility whose MVA chart is the airport's own: the chart whose id is the airport's FAA id (FAT for KFAT), else the
    /// chart with the lowest floor among those covering the airport; null when none covers it.
    /// </summary>
    private static string? AirportChart(MvaDatabase mvas, string airport)
    {
        NavigationDatabase navDb = NavigationDatabase.Instance;
        string faaId = navDb.TryResolveFaaId(airport, out string resolved) ? resolved : airport;
        if (mvas.Sectors.Any(s => Same(s.Facility, faaId)))
        {
            return faaId;
        }

        return (navDb.GetAirportPosition(airport) is { } arp)
            ? mvas.Sectors.Where(s => s.Contains(new LatLon(arp.Lat, arp.Lon))).MinBy(s => s.FloorFtMsl)?.Facility
            : null;
    }

    /// <summary>The altitude rounded up to the next 1,000 ft; an exact thousand stays.</summary>
    internal static int RoundUpToThousand(int feet) => (feet + 999) / 1000 * 1000;

    /// <summary>The first symbolic route altitude, which nothing resolves yet; null when there is none.</summary>
    private static (string Symbol, string? Fix)? SymbolicElsewhere(OdpProcedure clause)
    {
        foreach (OdpRouteAltitudeEntry entry in clause.RouteAltitudes)
        {
            if (entry.AtOrAbove?.Symbol is { } symbol)
            {
                return (symbol, entry.Fix);
            }
        }

        return null;
    }

    /// <summary>
    /// The leg's own at-or-above altitude: its feet, or its symbol by the MEA rule; null when neither is known. An HA leg's feet are
    /// raised to the MCA at its fix for the route's direction out of it (<see cref="HoldFeet"/>); a climb hold the clause's sector
    /// altitudes pick an altitude for (<paramref name="sectorFeet"/>, <see cref="OdpPath.SectorHold"/>) climbs to that in place of its own.
    /// </summary>
    private static int? LegAltitude(OdpProcedure clause, OdpLegEntry leg, string? fix, (string? Airway, string? Toward) after, int? sectorFeet)
    {
        if (leg.Altitude?.AtOrAbove is not { } above)
        {
            return null;
        }

        if ((sectorFeet ?? above.Feet) is { } feet)
        {
            return IsHold(leg) ? HoldFeet(clause, feet, fix, after.Airway, after.Toward) : feet;
        }

        return (above.Symbol is { } symbol) ? Minimum(clause.MinimumAltitudes, fix, symbol, after.Airway, after.Toward) : null;
    }

    /// <summary>
    /// A climb hold's numeric altitude, raised to the MCA the clause's airway minimums give at <paramref name="fix"/> for the
    /// segment the filed route leaves it by; the altitude itself when they give none. No committed ZOA HA leg with a numeric
    /// altitude has an MCA at its fix, so this term is exercised only when such data appears.
    /// </summary>
    private static int HoldFeet(OdpProcedure clause, int feet, string? fix, string? airway, string? toward) =>
        (Minimum(clause.MinimumAltitudes, fix, "MCA", airway, toward) is { } mca) ? Math.Max(feet, mca) : feet;

    private static bool IsHold(OdpLegEntry leg) => string.Equals(leg.Type, "HA", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// The airway the filed route leaves <paramref name="fix"/> by (the token after it, when it is an airway) and the fix after
    /// it on that airway in the expanded route; nulls when the route does not name the fix or leaves it by no airway.
    /// </summary>
    internal static (string? Airway, string? Toward) AfterFix(string[] route, string? fix)
    {
        NavigationDatabase navDb = NavigationDatabase.Instance;
        int at = (fix is null) ? -1 : Array.FindIndex(route, t => string.Equals(t, fix, StringComparison.OrdinalIgnoreCase));
        if ((at < 0) || (at + 1 >= route.Length) || (!navDb.IsAirway(route[at + 1])))
        {
            return (null, null);
        }

        string airway = route[at + 1];
        if (at + 2 >= route.Length)
        {
            return (airway, null);
        }

        List<string> expanded = RouteExpander.Expand($"{route[at]} {airway} {route[at + 2]}", navDb);
        int from = expanded.FindIndex(f => string.Equals(f, fix, StringComparison.OrdinalIgnoreCase));
        return (airway, ((from >= 0) && (from + 1 < expanded.Count)) ? expanded[from + 1] : null);
    }

    /// <summary>
    /// The minimum the symbol names on the segment of <paramref name="airway"/> from <paramref name="fix"/> toward
    /// <paramref name="toward"/>: a symbol with an MCA part (<c>MEA/MCA</c>, <c>n/MCA</c>) takes the MCA published for the segment
    /// when there is one, else its MEA, and at least the number a part gives; any other symbol is the highest known part (MEA, MCA
    /// or MOCA); null when the airway, the next fix or the segment is missing, or no part is known.
    /// </summary>
    internal static int? Minimum(IReadOnlyList<OdpMinimumAltitudeEntry> minimums, string? fix, string symbol, string? airway, string? toward)
    {
        if ((airway is null) || (toward is null))
        {
            return null;
        }

        OdpSegmentEntry? segment = SegmentAt(minimums, fix, airway, toward);
        if (segment is null)
        {
            return null;
        }

        return NamesMca(symbol) ? McaOf(segment, symbol) : symbol.Split('/').Select(part => PartOf(segment, part)).Max();
    }

    private static OdpSegmentEntry? SegmentAt(IReadOnlyList<OdpMinimumAltitudeEntry> minimums, string? fix, string? airway, string? toward) =>
        minimums
            .Where(m => string.Equals(m.Fix, fix, StringComparison.OrdinalIgnoreCase))
            .SelectMany(m => m.Segments ?? [])
            .FirstOrDefault(s => Same(s.Airway, airway) && Same(s.Toward, toward));

    private static bool NamesMca(string symbol) => symbol.Split('/').Any(part => Same(part.Trim(), "MCA"));

    private static int? McaOf(OdpSegmentEntry segment, string symbol)
    {
        int? mca = segment.Mca ?? segment.Mea;
        return (NumericPart(symbol) is { } number) ? Math.Max(mca ?? number, number) : mca;
    }

    /// <summary>The largest whole number a part of <paramref name="symbol"/> gives ("6500/MCA" gives 6500); null when it gives none.</summary>
    private static int? NumericPart(string symbol)
    {
        int? largest = null;
        foreach (string part in symbol.Split('/'))
        {
            if (int.TryParse(part.Trim(), out int feet))
            {
                largest = (largest is { } was) ? Math.Max(was, feet) : feet;
            }
        }

        return largest;
    }

    /// <summary><paramref name="feet"/>, or the number <paramref name="symbol"/> gives when higher ("6500/MCA" flies at least 6500).</summary>
    private static int AtLeastNumericPart(int feet, string symbol) => (NumericPart(symbol) is { } number) ? Math.Max(feet, number) : feet;

    private static int? PartOf(OdpSegmentEntry segment, string part) =>
        part.Trim().ToUpperInvariant() switch
        {
            "MEA" => segment.Mea,
            "MCA" => segment.Mca,
            "MOCA" => segment.Moca,
            var feet => int.TryParse(feet, out int value) ? value : null,
        };

    /// <summary>
    /// The altitude of the first route altitude at <paramref name="fix"/> whose route matches the filed route after it; null when
    /// none does.
    /// </summary>
    private static int? RouteAltitude(IReadOnlyList<OdpRouteAltitudeEntry> entries, string? fix, string? airway, string? toward)
    {
        if (airway is null)
        {
            return null;
        }

        double? course = CourseAfter(fix, toward);
        OdpRouteAltitudeEntry? match = entries.FirstOrDefault(e =>
            Same(e.Fix, fix) && (e.AtOrAbove?.Feet is not null) && RouteMatches(e.Route, airway, course)
        );
        return match?.AtOrAbove?.Feet;
    }

    /// <summary>
    /// Whether one of the route's parts (split on " or ") names the airway and, when it names a direction, the course after the
    /// fix lies within 90 degrees of it.
    /// </summary>
    private static bool RouteMatches(string? route, string airway, double? course) =>
        (route ?? "")
            .Split(" or ", StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Any(part =>
                Same(part.Split(' ')[0], airway)
                && ((OdpGroupSelector.DirectionBearing(part) is not { } bearing) || ((course is { } c) && OdpGroupSelector.WithinNinety(c, bearing)))
            );

    private static double? CourseAfter(string? fix, string? toward)
    {
        NavigationDatabase navDb = NavigationDatabase.Instance;
        if ((fix is null) || (toward is null) || (navDb.ResolveFixOrFrd(fix) is not { } from) || (navDb.ResolveFixOrFrd(toward) is not { } to))
        {
            return null;
        }

        return OdpGroupSelector.MagneticBearing(fix, new LatLon(from.Lat, from.Lon), new LatLon(to.Lat, to.Lon));
    }

    private static bool Same(string? a, string? b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
}

/// <summary>
/// What a path's altitudes are resolved for: the filed route with its leading SID token dropped, the altitude the clearance
/// gives (null for none) and the airport, whose MVA chart a fallback climb reads.
/// </summary>
internal sealed record OdpAltitudeQuery(string[] Route, int? GivenAltitudeFt, string Airport)
{
    /// <summary>Whether the clause climbs to the MEA, which adds the MEA at the path's last fix as a floor.</summary>
    internal bool ClimbsToMea { get; init; }
}

/// <summary>
/// A leg's MEA/MCA no airway gives, flown as the MVA at its fix rounded up: the leg's index on the path, the fix, the MVA and
/// the altitude climbed to.
/// </summary>
internal sealed record OdpMvaClimb(int LegIndex, string Fix, int MvaFt, int AltitudeFt);

/// <summary>A clause crossing at its altitude for the filed route: the fix, and the feet it is crossed at or above.</summary>
internal sealed record OdpResolvedCrossing(string Fix, int AltitudeFt);
