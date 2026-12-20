using System.Text.RegularExpressions;
using Microsoft.Extensions.Logging;
using Yaat.Sim.Data;
using Yaat.Sim.Data.Odps;
using Yaat.Sim.Data.Vnas;

namespace Yaat.Sim.Commands;

/// <summary>
/// The legs a clause flies once its group is chosen: the shared legs and the chosen group's, whether they end on course and the
/// turn onto course, and each leg's at-or-above altitude in feet (its own until <see cref="OdpMinimumAltitudes"/> resolves the
/// symbols and the route altitudes).
/// </summary>
internal sealed record OdpPath(IReadOnlyList<OdpLegEntry> Legs, bool OnCourse, string? OnCourseTurn, IReadOnlyList<int?> Altitudes)
{
    /// <summary>A path of <paramref name="legs"/> at their own at-or-above altitudes.</summary>
    internal static OdpPath Of(IReadOnlyList<OdpLegEntry> legs, bool onCourse, string? onCourseTurn) =>
        new(legs, onCourse, onCourseTurn, [.. legs.Select(l => l.Altitude?.AtOrAbove?.Feet)]);

    /// <summary>The legs whose MEA/MCA resolved to the rounded MVA at their fix (<see cref="OdpMinimumAltitudes"/>), in order.</summary>
    internal IReadOnlyList<OdpMvaClimb> MvaClimbs { get; init; } = [];

    /// <summary>Each leg's speed limit, in leg order (<see cref="OdpSpeedLimits.Assign"/>); empty, or null at a leg, for none.</summary>
    internal IReadOnlyList<ProcedureSpeedLimit?> SpeedLimits { get; init; } = [];

    /// <summary>
    /// The altitude a climb hold at a fix climbs to for the filed route by the clause's sector altitudes (the sector holding the
    /// course of flight from the fix, <see cref="OdpGroupSelector.Select"/>), in place of its own; null for none.
    /// </summary>
    internal OdpSectorHold? SectorHold { get; init; }

    /// <summary>The clause's crossings at their altitudes for the filed route (<see cref="OdpMinimumAltitudes.ResolveCrossings"/>).</summary>
    internal IReadOnlyList<OdpResolvedCrossing> Crossings { get; init; } = [];

    /// <summary>The MEA floor in feet at the path's last fix when the clause climbs to the MEA; null for none.</summary>
    internal int? MeaFloorFt { get; init; }

    /// <summary>
    /// Whether the clause (or the VCOA, or its clause) carries a <c>conditional</c> note: its HA leg is never left out by
    /// <see cref="OdpRouteResolver.HoldMetEarlier"/> and leaves at its own resolved altitude (<see cref="OdpRouteResolver.HoldExitAltitude"/>).
    /// </summary>
    internal bool Conditional { get; init; }

    /// <summary>
    /// Each leg's crossing floor, in leg order: the crossing at the fix of the last leg ending there, null at every other leg and
    /// wherever a climb hold at that fix is flown (<see cref="OdpRouteResolver.WithHoldCrossings(IReadOnlyList{OdpResolvedCrossing}, OdpPath)"/>).
    /// </summary>
    internal IReadOnlyList<int?> CrossingFloors { get; init; } = [];

    /// <summary>
    /// Each leg's airway line, in leg order (<see cref="OdpAirwayIntercepts.Resolve"/>): set at a leg that intercepts an airway
    /// and flies it, null at every other leg and at an airway leg left out; empty before resolution.
    /// </summary>
    internal IReadOnlyList<OdpAirwayLine?> AirwayLines { get; init; } = [];
}

/// <summary>The altitude in feet a climb hold at <paramref name="Fix"/> climbs to, picked by radial sector.</summary>
internal sealed record OdpSectorHold(string Fix, int Feet);

/// <summary>
/// A course of flight (whole magnetic degrees) outside every group of a legs clause, opened by the clause's climb gradient
/// (<see cref="OdpRouteResolver.GradientCovering"/>): flown when the type's still-air climb on it meets the gradient.
/// </summary>
internal sealed record OdpCourseOpening(int Course, OdpClimbGradient Gradient);

/// <summary>
/// Chooses the group (branch) of an obstacle departure clause by the course of flight: the magnetic bearing from the
/// group's anchor (the fix of the last shared leg, else the airport) to the first fix of the filed route ahead of that anchor.
/// A group with a sector matches a course inside it, clockwise from its first bearing to its last, both included; a group naming a
/// direction ("westbound") matches a course within 90 degrees of it; "all others" is the fallback. On TEX 27 a group naming an
/// airway ("V-382 southeast bound") matches only a route that leaves the anchor on that airway bound that way. A course that
/// matches no group is opened by the clause's climb gradient covering it, else flies the shared legs then the filed route when
/// there are shared legs, else is refused (<see cref="NoMatchPath"/>). A clause with sector altitudes
/// (<see cref="OdpSectorAltitudes"/>) takes its course from the note's fix, to the first route fix after it, else to the
/// destination, and its climb hold at that fix climbs to the altitude of the sector holding that course (<see cref="OdpPath.SectorHold"/>).
/// </summary>
internal static partial class OdpGroupSelector
{
    private static readonly ILogger Log = SimLog.CreateLogger("OdpGroupSelector");

    [GeneratedRegex(
        @"\b(northeast|northwest|southeast|southwest|north|south|east|west)\s?bound\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant
    )]
    private static partial Regex DirectionWord();

    [GeneratedRegex(@"\b([VJTQ])-?(\d+)\b", RegexOptions.CultureInvariant)]
    private static partial Regex AirwayName();

    /// <summary>The clauses (airport, runway) whose airway-named groups match on the airway the filed route leaves the anchor by.</summary>
    private static readonly HashSet<(string Airport, string Runway)> AirwayTested = [("TEX", "27")];

    /// <summary>The course of flight from the groups' anchor, with what a group's match needs.</summary>
    /// <param name="Request">The departure request, for the filed route.</param>
    /// <param name="AnchorName">The anchor fix's name; null for the airport.</param>
    /// <param name="Anchor">The anchor's position; null when it has none.</param>
    /// <param name="Course">The magnetic course of flight from the anchor; null when the route and destination give none.</param>
    /// <param name="AirwayTest">Whether an airway-named group matches on the airway (<see cref="AirwayTested"/>).</param>
    private sealed record CourseFrom(OdpRequest Request, string? AnchorName, LatLon? Anchor, double? Course, bool AirwayTest);

    /// <summary>
    /// The path the clause flies for the aircraft's filed route; null with <paramref name="unreadable"/> set (the feature YAAT does
    /// not fly yet) when a group that is not the fallback has neither a sector nor a direction word. When no group matches and none
    /// is the fallback (<see cref="NoMatchPath"/>): a course the clause's climb gradient covers flies the filed route with
    /// <paramref name="opened"/> set, for the caller to judge the gradient; else the shared legs then the filed route, when there are
    /// shared legs; else null alone (no branch for the route), as with no course of flight, and when a clause with sector altitudes
    /// has no course from the note's fix (no route fix after it, no destination position). A clause with no groups flies all its legs.
    /// </summary>
    internal static OdpPath? Select(OdpRequest request, OdpProcedure clause, string airport, out string? unreadable, out OdpCourseOpening? opened)
    {
        unreadable = null;
        opened = null;
        var note = OdpSectorAltitudes.From(clause.Notes);
        if ((clause.Groups.Count == 0) && (note is null))
        {
            return OdpPath.Of(clause.Legs, clause.OnCourse, clause.OnCourseTurn);
        }

        if (clause.Groups.FirstOrDefault(g => (!IsFallback(g)) && (!HasSector(g)) && (DirectionBearing(g.When) is null)) is { } bad)
        {
            unreadable = $"a branch YAAT cannot read (\"{bad.When}\")";
            return null;
        }

        return SelectByCourse(request, clause, airport, note, out opened);
    }

    /// <summary>
    /// The path for the course of flight from the anchor (<see cref="PathFor"/>), with a clause's sector altitudes applied to its
    /// climb hold (<see cref="WithSectorHold"/>); null when no group serves the course, or the note's fix gives no course.
    /// </summary>
    private static OdpPath? SelectByCourse(
        OdpRequest request,
        OdpProcedure clause,
        string airport,
        OdpSectorAltitudes? note,
        out OdpCourseOpening? opened
    )
    {
        opened = null;
        int shared = (clause.Groups.Count == 0) ? clause.Legs.Count : LegRanges(GroupLegs(clause), clause.Legs.Count, 0).Shared;
        (string? name, LatLon? anchor) = Anchor(clause.Legs, shared, airport);
        double? course = CourseOfFlight(request, name, anchor, toDestination: note is not null);
        var from = new CourseFrom(request, name, anchor, course, AirwayTested.Contains((airport.ToUpperInvariant(), clause.Runway)));
        if (note is null)
        {
            return PathFor(from, clause, shared, out opened);
        }

        if (NoteCourse(request, note, name, course) is not { } noteCourse)
        {
            if (Log.IsEnabled(LogLevel.Debug))
            {
                Log.LogDebug("{Callsign} ODP: no course from {Fix}: no route fix after it, no destination", request.Callsign, note.Fix);
            }

            return null;
        }

        OdpPath? path = PathFor(from, clause, shared, out opened);
        return (path is null) ? null : WithSectorHold(path, note, noteCourse, clause, airport);
    }

    /// <summary>
    /// The path of the group the course matches (<see cref="Choose"/>), else the path for a course no group matches
    /// (<see cref="NoMatchPath"/>), or of every leg for a clause with no groups.
    /// </summary>
    private static OdpPath? PathFor(CourseFrom from, OdpProcedure clause, int shared, out OdpCourseOpening? opened)
    {
        opened = null;
        if (clause.Groups.Count == 0)
        {
            return OdpPath.Of(clause.Legs, clause.OnCourse, clause.OnCourseTurn);
        }

        int chosen = Choose(from, clause.Groups);
        if (Log.IsEnabled(LogLevel.Debug))
        {
            Log.LogDebug("{Callsign} ODP: course of flight {Course}, group {Group}", from.Request.Callsign, from.Course, chosen);
        }

        return (chosen < 0) ? NoMatchPath(from, clause, shared, out opened) : GroupPath(clause, chosen, shared);
    }

    /// <summary>
    /// The path for a course of flight no group matches: with no course, null (no branch for the route); a course the clause's
    /// climb gradient covers (<see cref="OdpRouteResolver.GradientCovering"/>) flies no clause leg and joins the filed route, with
    /// <paramref name="opened"/> set for the gradient to be judged; else the shared legs then the filed route, when there are shared
    /// legs; else null.
    /// </summary>
    private static OdpPath? NoMatchPath(CourseFrom from, OdpProcedure clause, int shared, out OdpCourseOpening? opened)
    {
        opened = null;
        string outcome = "refused, no branch";
        OdpPath? path = null;
        if (from.Course is { } c)
        {
            int course = Whole(c);
            if (OdpRouteResolver.GradientCovering(clause, course) is { } gradient)
            {
                opened = new OdpCourseOpening(course, gradient);
                outcome = $"opened by {gradient.FtPerNm} ft/NM to {gradient.ToFt}, flies the filed route";
                path = OdpPath.Of([], onCourse: true, clause.OnCourseTurn);
            }
            else if (shared > 0)
            {
                outcome = $"flies the {shared} shared legs then the filed route";
                path = OdpPath.Of([.. clause.Legs.Take(shared)], onCourse: true, clause.OnCourseTurn);
            }
        }

        if (Log.IsEnabled(LogLevel.Debug))
        {
            Log.LogDebug("{Callsign} ODP: course of flight {Course} matches no group: {Outcome}", from.Request.Callsign, from.Course, outcome);
        }

        return path;
    }

    /// <summary>
    /// The course of flight from the note's fix: the group course when the groups' anchor is that fix, so the two never disagree,
    /// else the course from the fix itself (<see cref="CourseOfFlight"/>, to the destination when the route gives no fix after it).
    /// </summary>
    private static double? NoteCourse(OdpRequest request, OdpSectorAltitudes note, string? anchorName, double? anchorCourse)
    {
        if (string.Equals(note.Fix, anchorName, StringComparison.OrdinalIgnoreCase))
        {
            return anchorCourse;
        }

        (double Lat, double Lon)? pos = NavigationDatabase.Instance.GetFixPosition(note.Fix);
        return CourseOfFlight(request, note.Fix, (pos is { } p) ? new LatLon(p.Lat, p.Lon) : null, toDestination: true);
    }

    /// <summary>
    /// The path with the altitude of the sector holding <paramref name="course"/> (the highest when sectors overlap) as its
    /// <see cref="OdpPath.SectorHold"/>, which <see cref="OdpMinimumAltitudes.Resolve"/> writes onto the climb hold at the note's fix;
    /// unchanged when no hold at that fix is flown, and when no sector with a numeric altitude holds the course (a gap in the data:
    /// the hold keeps its own altitude, the highest sector's, and the gap is logged).
    /// </summary>
    private static OdpPath WithSectorHold(OdpPath path, OdpSectorAltitudes note, double course, OdpProcedure clause, string airport)
    {
        string fix = note.Fix;
        if (!path.Legs.Any(l => IsHoldAt(l, fix)))
        {
            return path;
        }

        int? feet = note.Sectors.Where(s => OdpRouteResolver.InRange(s.From, s.To, true, Whole(course))).Select(s => s.AtOrAbove?.Feet).Max();
        if (feet is not { } f)
        {
            LogGap(airport, clause.Runway, course, fix);
            return path;
        }

        return path with
        {
            SectorHold = new OdpSectorHold(fix, f),
        };
    }

    private static void LogGap(string airport, string runway, double course, string fix)
    {
        if (Log.IsEnabled(LogLevel.Debug))
        {
            Log.LogDebug("ODP {Airport} runway {Runway}: course {Course} from {Fix} is in no sector altitude", airport, runway, course, fix);
        }
    }

    private static bool IsHoldAt(OdpLegEntry leg, string fix) =>
        string.Equals(leg.Type, "HA", StringComparison.OrdinalIgnoreCase) && string.Equals(leg.Fix?.Ident, fix, StringComparison.OrdinalIgnoreCase);

    private static bool HasSector(OdpGroupEntry group) => (group.Sector is not null) || (group.Sectors is { Count: > 0 });

    /// <summary>
    /// The magnetic bearing of the first direction word in <paramref name="text"/> ("westbound" 270, "southeast bound" 135); null
    /// when it names none.
    /// </summary>
    internal static double? DirectionBearing(string? text)
    {
        Match match = DirectionWord().Match(text ?? "");
        if (!match.Success)
        {
            return null;
        }

        return match.Groups[1].Value.ToLowerInvariant() switch
        {
            "north" => 360,
            "northeast" => 45,
            "east" => 90,
            "southeast" => 135,
            "south" => 180,
            "southwest" => 225,
            "west" => 270,
            _ => 315,
        };
    }

    /// <summary>Whether the course lies within 90 degrees of the direction's bearing, both ends included.</summary>
    internal static bool WithinNinety(double course, double? bearing) => (bearing is { } b) && (GeoMath.AbsBearingDifference(course, b) <= 90.0);

    /// <summary>The magnetic bearing from the named fix at <paramref name="from"/> to <paramref name="to"/>.</summary>
    internal static double MagneticBearing(string? fromName, LatLon from, LatLon to)
    {
        double bearing = GeoMath.BearingTo(from, to);
        return string.IsNullOrEmpty(fromName)
            ? MagneticDeclination.TrueToMagnetic(bearing, from)
            : RadialConversion.ToMagnetic(NavigationDatabase.Instance, fromName, from, new TrueHeading(bearing)).Degrees;
    }

    private static bool IsFallback(OdpGroupEntry group) => string.Equals(group.When?.Trim(), "all others", StringComparison.OrdinalIgnoreCase);

    private static int?[] GroupLegs(OdpProcedure clause) => [.. clause.Groups.Select(g => g.Leg)];

    /// <summary>
    /// The leg ranges of a clause's groups, from each group's leg index in note order (<paramref name="groupLegs"/>, null where a
    /// group names none) over <paramref name="legCount"/> legs: the count of shared legs (the smallest group leg; every leg when no
    /// group names one), and the legs of group <paramref name="chosen"/> from <c>Start</c> up to <c>End</c> (from its leg to the leg
    /// of the next group in note order that names one, else the clause end; empty when it names none).
    /// </summary>
    internal static (int Shared, int Start, int End) LegRanges(IReadOnlyList<int?> groupLegs, int legCount, int chosen)
    {
        int shared = Math.Clamp(groupLegs.Min() ?? legCount, 0, legCount);
        if (groupLegs[chosen] is not { } leg)
        {
            return (shared, shared, shared);
        }

        int start = Math.Clamp(leg, 0, legCount);
        int? next = groupLegs.Skip(chosen + 1).FirstOrDefault(l => l is not null);
        return (shared, start, Math.Max(start, Math.Clamp(next ?? legCount, 0, legCount)));
    }

    /// <summary>
    /// The course of flight from the anchor (the last of the shared legs with a fix, else the airport, <see cref="Anchor"/>; or a
    /// sector altitude note's fix): the magnetic bearing to the first fix of the filed route ahead of it, else, when
    /// <paramref name="toDestination"/>, to the destination; null when there is neither or the anchor has no position.
    /// </summary>
    private static double? CourseOfFlight(OdpRequest request, string? name, LatLon? anchor, bool toDestination)
    {
        if (anchor is not { } from)
        {
            return null;
        }

        List<NavigationTarget> ahead = OdpRouteResolver.RouteFixesAhead(request, name, out _);
        LatLon? to = (ahead.Count > 0) ? ahead[0].Position : (toDestination ? DestinationPosition(request) : null);
        return (to is { } target) ? MagneticBearing(name, from, target) : null;
    }

    private static LatLon? DestinationPosition(OdpRequest request) =>
        (!string.IsNullOrEmpty(request.Destination) && (NavigationDatabase.Instance.GetAirportPosition(request.Destination) is { } p))
            ? new LatLon(p.Lat, p.Lon)
            : null;

    private static (string? Name, LatLon? Position) Anchor(IReadOnlyList<OdpLegEntry> legs, int shared, string airport)
    {
        for (int i = shared - 1; i >= 0; i--)
        {
            if (!Enum.TryParse(legs[i].Type, ignoreCase: true, out CifpPathTerminator terminator))
            {
                continue;
            }

            (string name, (double Lat, double Lon)? pos) = OdpRouteResolver.ResolveLegFix(legs[i], terminator);
            if (pos is { } p)
            {
                return (name, new LatLon(p.Lat, p.Lon));
            }
        }

        return (NavigationDatabase.Instance.GetAirportPosition(airport) is { } apt) ? (null, new LatLon(apt.Lat, apt.Lon)) : (null, null);
    }

    /// <summary>The index of the first group in note order the course matches, else the fallback's; -1 when neither.</summary>
    private static int Choose(CourseFrom from, IReadOnlyList<OdpGroupEntry> groups)
    {
        int fallback = -1;
        for (int i = 0; i < groups.Count; i++)
        {
            if (IsFallback(groups[i]))
            {
                fallback = (fallback < 0) ? i : fallback;
            }
            else if ((from.Course is { } c) && Matches(from, groups[i], c))
            {
                return i;
            }
        }

        return fallback;
    }

    private static bool Matches(CourseFrom from, OdpGroupEntry group, double course)
    {
        if (HasSector(group))
        {
            return ((group.Sector is { } s) && InSector(s, course)) || (group.Sectors ?? []).Any(sector => InSector(sector, course));
        }

        return (from.AirwayTest && (AirwayIn(group.When) is { } airway))
            ? LeavesByAirway(from, airway, group.When)
            : WithinNinety(course, DirectionBearing(group.When));
    }

    /// <summary>The airway a group's "when" names ("V-382" read as V382); null when it names none.</summary>
    private static string? AirwayIn(string? when) =>
        (AirwayName().Match(when ?? "") is { Success: true } match) ? $"{match.Groups[1].Value}{match.Groups[2].Value}" : null;

    /// <summary>
    /// Whether the filed route leaves the anchor by <paramref name="airway"/> (<see cref="OdpMinimumAltitudes.AfterFix"/>) toward a fix
    /// whose magnetic bearing from the anchor lies within 90 degrees of the direction word in <paramref name="when"/>.
    /// </summary>
    private static bool LeavesByAirway(CourseFrom from, string airway, string? when)
    {
        (string? filed, string? toward) = OdpMinimumAltitudes.AfterFix(OdpRouteResolver.FiledRouteTokens(from.Request), from.AnchorName);
        (double Lat, double Lon)? towardPos = (toward is null) ? null : NavigationDatabase.Instance.GetFixPosition(toward);
        bool matches =
            string.Equals(filed, airway, StringComparison.OrdinalIgnoreCase)
            && (from.Anchor is { } anchor)
            && (towardPos is { } t)
            && WithinNinety(MagneticBearing(from.AnchorName, anchor, new LatLon(t.Lat, t.Lon)), DirectionBearing(when));
        if (Log.IsEnabled(LogLevel.Debug))
        {
            Log.LogDebug(
                "{Callsign} ODP: route leaves {Anchor} by {Filed} toward {Toward}; group needs {Airway} \"{When}\": {Verdict}",
                from.Request.Callsign,
                from.AnchorName,
                filed,
                toward,
                airway,
                when,
                matches ? "matches" : "no match"
            );
        }

        return matches;
    }

    private static bool InSector(OdpSectorEntry sector, double course) =>
        OdpRouteResolver.InRange(Whole(sector.From), Whole(sector.To), sector.Clockwise, Whole(course));

    private static int Whole(double degrees) => (int)Math.Round(degrees);

    /// <summary>
    /// The shared legs, then the group's legs (<see cref="LegRanges"/>), with the group's on-course and turn onto course in place
    /// of the clause's.
    /// </summary>
    private static OdpPath GroupPath(OdpProcedure clause, int chosen, int shared)
    {
        OdpGroupEntry group = clause.Groups[chosen];
        (_, int start, int end) = LegRanges(GroupLegs(clause), clause.Legs.Count, chosen);
        OdpLegEntry[] legs = [.. clause.Legs.Take(shared), .. clause.Legs.Skip(start).Take(end - start)];
        return OdpPath.Of(legs, group.OnCourse ?? clause.OnCourse, group.TurnOnCourse ?? clause.OnCourseTurn);
    }
}
