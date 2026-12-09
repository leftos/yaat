using System.Globalization;
using SkiaSharp;
using Yaat.Client.Models;
using Yaat.Client.Services;
using Yaat.Client.ViewModels;
using Yaat.Client.Views.Map;
using Yaat.Sim;
using Yaat.Sim.Data;

namespace Yaat.Client.Views.Scope;

/// <summary>One track's intent path in screen points, as the pilot lens draws it.</summary>
/// <param name="Segments">The route polyline: the flown route, or the heading tail of a vectored aircraft; empty for neither.</param>
/// <param name="Shapes">
/// The server's shapes (holds, procedure turns, coded legs, corridors, orbits, route-end courses, heading vectors, final
/// approach courses, queued vectors).
/// </param>
public sealed record ScopeIntentPath(IReadOnlyList<ScopeIntentSegment> Segments, IReadOnlyList<ScopeIntentShape> Shapes);

/// <summary>One route polyline of an intent path.</summary>
/// <param name="LeaderFrom">The symbol's point a dashed leader runs from to the first point; null for no leader.</param>
/// <param name="Points">The polyline's points, synthetic arc vertices included.</param>
/// <param name="Fixes">The named fixes on it, each drawn as a diamond with its name and crossing-restriction lines.</param>
/// <param name="Tail">The heading tail from the symbol of a vectored aircraft with no route fixes; null for none.</param>
public sealed record ScopeIntentSegment(
    SKPoint? LeaderFrom,
    IReadOnlyList<SKPoint> Points,
    IReadOnlyList<ScopeIntentFix> Fixes,
    ScopeIntentTail? Tail
);

/// <summary>A named fix on an intent path.</summary>
/// <param name="At">The fix's screen point.</param>
/// <param name="Name">The fix's name.</param>
/// <param name="Restrictions">Its crossing-restriction lines, each its tokens left to right; null when unrestricted.</param>
public sealed record ScopeIntentFix(SKPoint At, string Name, IReadOnlyList<IReadOnlyList<NavRouteRestrictionToken>>? Restrictions);

/// <summary>
/// A vector tail: the aircraft's turn onto its heading as a dashed arc from the symbol, then a dashed line with an arrowhead at
/// <paramref name="To"/>.
/// </summary>
/// <param name="From">Where the arrow starts: the arc's end, or the symbol when there is no arc.</param>
/// <param name="To">Where its arrowhead points.</param>
/// <param name="Arc">The turn arc's points from the symbol to <paramref name="From"/>; empty for none.</param>
public sealed record ScopeIntentTail(SKPoint From, SKPoint To, IReadOnlyList<SKPoint> Arc);

/// <summary>A vector tail in latitudes and longitudes: the turn arc (empty for none), then the arrow.</summary>
/// <param name="Arc">The turn arc's points from the aircraft, densified; empty when the tail draws no arc.</param>
/// <param name="ArrowFrom">Where the arrow starts: the arc's end, or the aircraft.</param>
/// <param name="ArrowTo">Where the arrow ends, its length along the assigned heading.</param>
internal readonly record struct ScopeIntentTailGeometry(IReadOnlyList<LatLon> Arc, LatLon ArrowFrom, LatLon ArrowTo);

/// <summary>One active-procedure shape of an intent path.</summary>
/// <param name="Points">The shape's points, drawn as one path.</param>
/// <param name="Dashed">
/// Whether it draws dashed (<see cref="NavRouteShapeLook.For"/>): expected, pending and open-ended shapes do; a hold, procedure
/// turn or cleared final approach course being flown draws solid.
/// </param>
/// <param name="Arrow">Whether an arrowhead marks its last point, pointing along its last segment, as on a vector tail.</param>
/// <param name="LabelAt">Where its label lines start, or null for none.</param>
/// <param name="Labels">Its label lines, top to bottom; empty for none.</param>
public sealed record ScopeIntentShape(IReadOnlyList<SKPoint> Points, bool Dashed, bool Arrow, SKPoint? LabelAt, IReadOnlyList<string> Labels);

/// <summary>
/// The route polyline of an intent path, in latitudes and longitudes: what <see cref="ScopeIntentPathCache"/> keeps between
/// frames. A dashed leader runs from the symbol to its first point.
/// </summary>
/// <param name="Waypoints">Its waypoints, synthetic arc vertices included.</param>
/// <param name="Tail">
/// The heading tail of a vectored aircraft with no route fixes; null for none. It starts at the aircraft, so each projection
/// starts it where the aircraft is then.
/// </param>
internal sealed record ScopeIntentRoute(IReadOnlyList<DrawnWaypoint> Waypoints, VectorTail? Tail);

/// <summary>
/// Pure: one track's intent path for the pilot lens, from the nav route and the heading tail as
/// <see cref="ShownRouteBuilder"/> builds them and the shapes the server sends: straight legs between fixes, a heading tail
/// that draws the aircraft's predicted turn arc onto its assigned heading (the side and rate the server reports), and
/// nothing re-derived from CIFP. <see cref="Routes"/> builds its route in latitudes and longitudes and
/// <see cref="Project"/> puts it and the shapes on screen.
/// </summary>
internal static class ScopeIntentPaths
{
    /// <summary>Degrees of turn between two points of a drawn turn arc.</summary>
    private const double ArcStepDeg = 5.0;

    /// <summary>
    /// The intent path's route for <paramref name="ac"/> in latitudes and longitudes: the flown route (with a leader from
    /// the symbol), or the heading tail of a vectored aircraft; empty when there is neither or no <paramref name="navDb"/>
    /// is loaded yet.
    /// </summary>
    internal static IReadOnlyList<ScopeIntentRoute> Routes(AircraftModel ac, NavigationDatabase? navDb)
    {
        if (navDb is null)
        {
            return [];
        }

        (List<DrawnWaypoint> waypoints, VectorTail? tail) = ShownRouteBuilder.BuildPrimary(ac);
        return ((waypoints.Count > 0) || (tail is not null)) ? [new ScopeIntentRoute(waypoints, tail)] : [];
    }

    /// <summary>
    /// The intent path of <paramref name="ac"/> in <paramref name="vp"/>'s screen points: <paramref name="routes"/>, their
    /// leader and a heading tail starting where <paramref name="ac"/> is now, and the aircraft's shapes as they are now;
    /// null when there are neither routes nor shapes.
    /// </summary>
    internal static ScopeIntentPath? Project(IReadOnlyList<ScopeIntentRoute> routes, AircraftModel ac, MapViewport vp)
    {
        if ((routes.Count == 0) && (ac.NavRouteShapes.Count == 0))
        {
            return null;
        }

        SKPoint aircraft = Screen(vp, ac.Position.Lat, ac.Position.Lon);
        return new ScopeIntentPath(
            [.. routes.Select(route => SegmentOf(route, ac, aircraft, vp))],
            [.. ac.NavRouteShapes.Select(shape => ShapeOf(shape, vp))]
        );
    }

    /// <summary>
    /// The scalar inputs <see cref="ShownRouteBuilder"/> reads, as the Scope's intent-path cache keys them: the assigned
    /// heading, and with a turn side also the side, ground speed, present heading and turn rate the turn arc is built from;
    /// the cache keys the fix list by identity beside them.
    /// </summary>
    internal static string RouteScalars(AircraftModel ac)
    {
        string assigned = ac.AssignedHeading?.Degrees.ToString("F1", CultureInfo.InvariantCulture) ?? "";
        return ac.AssignedTurnSide is { } side
            ? string.Create(CultureInfo.InvariantCulture, $"{assigned}|{side}|{ac.GroundSpeed:F0}|{ac.Heading.Degrees:F1}|{ac.TurnRateDegPerSec:F2}")
            : assigned;
    }

    private static ScopeIntentSegment SegmentOf(ScopeIntentRoute route, AircraftModel ac, SKPoint aircraft, MapViewport vp)
    {
        SKPoint[] points = [.. route.Waypoints.Select(wp => Screen(vp, wp.Lat, wp.Lon))];
        VectorTail? tail = route.Tail is { } built ? built with { FromLat = ac.Position.Lat, FromLon = ac.Position.Lon } : null;
        SKPoint? leader = (points.Length > 0) ? aircraft : null;
        return new ScopeIntentSegment(leader, points, FixesOf(route.Waypoints, points), tail is null ? null : TailOf(tail, vp));
    }

    private static List<ScopeIntentFix> FixesOf(IReadOnlyList<DrawnWaypoint> waypoints, SKPoint[] points)
    {
        List<ScopeIntentFix> fixes = [];
        for (int i = 0; i < waypoints.Count; i++)
        {
            // Synthetic arc vertices (no name) are polyline points only: no diamond, label or restriction.
            if (!string.IsNullOrEmpty(waypoints[i].ResolvedName))
            {
                fixes.Add(new ScopeIntentFix(points[i], waypoints[i].ResolvedName, waypoints[i].RestrictionTokens));
            }
        }

        return fixes;
    }

    /// <summary>The tail in screen points: its turn arc and its arrow (<see cref="TailGeometry"/>).</summary>
    private static ScopeIntentTail TailOf(VectorTail tail, MapViewport vp)
    {
        ScopeIntentTailGeometry geometry = TailGeometry(tail);
        return new ScopeIntentTail(
            Screen(vp, geometry.ArrowFrom.Lat, geometry.ArrowFrom.Lon),
            Screen(vp, geometry.ArrowTo.Lat, geometry.ArrowTo.Lon),
            [.. geometry.Arc.Select(p => Screen(vp, p.Lat, p.Lon))]
        );
    }

    /// <summary>
    /// The tail in latitudes and longitudes: the turn arc onto the assigned heading (its magnetic heading turned true at the
    /// tail's start) when the tail carries a turn, then the arrow its length along that heading from the arc's end.
    /// </summary>
    internal static ScopeIntentTailGeometry TailGeometry(VectorTail tail)
    {
        var from = new LatLon(tail.FromLat, tail.FromLon);
        double assignedTrue = MagneticDeclination.MagneticToTrue(tail.HeadingMag, tail.FromLat, tail.FromLon);
        List<LatLon> arc = TurnArc(from, tail.Turn, assignedTrue);
        LatLon arrowFrom = (arc.Count > 0) ? arc[^1] : from;
        LatLon arrowTo = GeoMath.ProjectPoint(arrowFrom, new TrueHeading(assignedTrue), tail.LengthNm);
        return new ScopeIntentTailGeometry(arc, arrowFrom, arrowTo);
    }

    /// <summary>
    /// The aircraft's turn from <paramref name="from"/> onto <paramref name="assignedTrue"/>: a pure arc (no roll-in lead)
    /// leaving on the present heading, turning to the reported side by the change measured that way (a commanded long-way turn
    /// draws the long way), at the radius of its ground speed and turn rate, one point every <see cref="ArcStepDeg"/>; empty
    /// when <see cref="DrawsArc"/> says the straight arrow alone draws.
    /// </summary>
    private static List<LatLon> TurnArc(LatLon from, VectorTailTurn? turn, double assignedTrue)
    {
        if (turn is null)
        {
            return [];
        }

        double changeDeg = ChangeOnSide(turn.HeadingTrue, assignedTrue, turn.Side);
        if (!DrawsArc(turn, changeDeg))
        {
            return [];
        }

        double radiusNm = TurnShape.RadiusNm(turn.GroundSpeedKts, turn.RateDegPerSec);
        LatLon center = GeoMath.ProjectPoint(from, new TrueHeading(turn.HeadingTrue + (90.0 * turn.Side)), radiusNm);
        double startRadial = turn.HeadingTrue - (90.0 * turn.Side);
        int steps = Math.Max(2, (int)Math.Ceiling(changeDeg / ArcStepDeg));
        var points = new List<LatLon>(steps + 1) { from };
        for (int i = 1; i <= steps; i++)
        {
            double radial = startRadial + (turn.Side * changeDeg * i / steps);
            points.Add(GeoMath.ProjectPoint(center, new TrueHeading(radial), radiusNm));
        }

        return points;
    }

    /// <summary>
    /// Whether the turn draws an arc: a side of +1 or -1, a change of at least <see cref="ScopeHeadingVectorState.MinArcChangeDeg"/>
    /// either way round (so a heading a hair past its target on the reported side never draws a full circle), over
    /// <see cref="ScopeHeadingVectorState.MinArcGroundSpeedKts"/>, and a positive turn rate.
    /// </summary>
    internal static bool DrawsArc(VectorTailTurn turn, double changeDeg) =>
        (Math.Abs(turn.Side) == 1)
        && (changeDeg >= ScopeHeadingVectorState.MinArcChangeDeg)
        && (changeDeg < (360.0 - ScopeHeadingVectorState.MinArcChangeDeg))
        && (turn.GroundSpeedKts > ScopeHeadingVectorState.MinArcGroundSpeedKts)
        && (turn.RateDegPerSec > 0);

    /// <summary>
    /// The heading change from <paramref name="headingTrue"/> to <paramref name="assignedTrue"/> turning to
    /// <paramref name="side"/>, in [0, 360).
    /// </summary>
    private static double ChangeOnSide(double headingTrue, double assignedTrue, int side)
    {
        double change = ((side > 0) ? (assignedTrue - headingTrue) : (headingTrue - assignedTrue)) % 360.0;
        return (change < 0) ? change + 360.0 : change;
    }

    private static ScopeIntentShape ShapeOf(NavRouteShapeDto shape, MapViewport vp)
    {
        SKPoint[] points = [.. shape.Points.Where(p => p.Length >= 2).Select(p => Screen(vp, p[0], p[1]))];
        (bool dashed, bool arrow) = NavRouteShapeLook.For(shape.Kind);
        return (shape is { Labels: { Count: > 0 } labels, LabelLat: { } lat, LabelLon: { } lon })
            ? new ScopeIntentShape(points, dashed, arrow, Screen(vp, lat, lon), [.. labels])
            : new ScopeIntentShape(points, dashed, arrow, null, []);
    }

    private static SKPoint Screen(MapViewport vp, double lat, double lon)
    {
        (float x, float y) = vp.LatLonToScreen(lat, lon);
        return new SKPoint(x, y);
    }
}

/// <summary>
/// The Scope canvas's intent-path routes per drawn track, so a frame whose inputs are unchanged only projects them. An
/// entry is keyed by the identity of the aircraft's fix list (<c>AircraftModel</c> replaces the list on every update), the
/// route scalars (<see cref="ScopeIntentPaths.RouteScalars"/>) and the navigation database it was built with; a new list
/// with the same fixes rebuilds. A turning track's arc inputs (side, ground speed, present heading, rate) are route scalars,
/// so its entry rebuilds as it turns and its arc is projected each frame; only the selected and toggled tracks ask for a
/// path. UI thread only.
/// </summary>
public sealed class ScopeIntentPathCache
{
    private readonly Func<AircraftModel, NavigationDatabase?, IReadOnlyList<ScopeIntentRoute>> _build;
    private readonly Dictionary<string, Entry> _entries = new(StringComparer.Ordinal);
    private readonly HashSet<string> _asked = new(StringComparer.Ordinal);

    /// <summary>A cache that builds with <see cref="ScopeIntentPaths.Routes"/>.</summary>
    public ScopeIntentPathCache()
        : this(ScopeIntentPaths.Routes) { }

    /// <summary>A cache that builds with <paramref name="build"/>: the seam a test counts builds through.</summary>
    internal ScopeIntentPathCache(Func<AircraftModel, NavigationDatabase?, IReadOnlyList<ScopeIntentRoute>> build) => _build = build;

    /// <summary>
    /// <paramref name="ac"/>'s intent path in <paramref name="vp"/>'s screen points (<see cref="ScopeIntentPaths.Project"/>);
    /// its routes are rebuilt only when the fix list, a route scalar or <paramref name="navDb"/> changed. With no
    /// <paramref name="navDb"/> (not loaded yet) only the shapes draw.
    /// </summary>
    internal ScopeIntentPath? PathFor(AircraftModel ac, NavigationDatabase? navDb, MapViewport vp)
    {
        _asked.Add(ac.Callsign);
        string scalars = ScopeIntentPaths.RouteScalars(ac);
        if (!_entries.TryGetValue(ac.Callsign, out Entry? entry) || !entry.Matches(ac.NavRouteFixes, scalars, navDb))
        {
            entry = new Entry(ac.NavRouteFixes, scalars, navDb, _build(ac, navDb));
            _entries[ac.Callsign] = entry;
        }

        return ScopeIntentPaths.Project(entry.Routes, ac, vp);
    }

    /// <summary>Ends a frame: drops every track no <see cref="PathFor"/> asked for since the last sweep.</summary>
    internal void Sweep()
    {
        foreach (string callsign in _entries.Keys.Where(c => !_asked.Contains(c)).ToList())
        {
            _entries.Remove(callsign);
        }

        _asked.Clear();
    }

    private sealed record Entry(List<NavRouteFixDto> Fixes, string Scalars, NavigationDatabase? NavDb, IReadOnlyList<ScopeIntentRoute> Routes)
    {
        public bool Matches(List<NavRouteFixDto> fixes, string scalars, NavigationDatabase? navDb) =>
            ReferenceEquals(Fixes, fixes) && (Scalars == scalars) && ReferenceEquals(NavDb, navDb);
    }
}
