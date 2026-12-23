using System.Text.RegularExpressions;
using Microsoft.Extensions.Logging;
using Yaat.Sim.Data;
using Yaat.Sim.Data.Odps;

namespace Yaat.Sim.Commands;

/// <summary>
/// The airway line an obstacle departure leg flies (`interceptAirway`): the airway segment's great circle through the fix ahead in
/// the direction flown (<paramref name="AnchorFix"/>), as a magnetic course made true with <paramref name="DeclinationDeg"/>.
/// </summary>
/// <param name="Airway">The airway id the line lies on ("V23").</param>
/// <param name="AnchorFix">The fix ahead on the airway in the direction flown.</param>
/// <param name="Anchor">The anchor fix's position.</param>
/// <param name="CourseMagnetic">The line's course at the anchor, magnetic with <paramref name="DeclinationDeg"/>.</param>
/// <param name="DeclinationDeg">The declination the course is made true with (east positive).</param>
internal sealed record OdpAirwayLine(string Airway, string AnchorFix, LatLon Anchor, double CourseMagnetic, double DeclinationDeg)
{
    /// <summary>The line's true course at the anchor.</summary>
    internal TrueHeading CourseTrue => new MagneticHeading(CourseMagnetic).ToTrue(DeclinationDeg);
}

/// <summary>
/// Resolves, when the clearance is judged, each leg of an obstacle departure path that intercepts an airway into the line it flies
/// (<see cref="OdpPath.AirwayLines"/>): an FM/CA leg after a heading flies the airway segment that heading meets first, in the
/// filed route's direction when the route uses the airway, else toward the course of flight when the segment lies near
/// perpendicular to the heading, else within 90 degrees of the heading; a CF leg takes the airway's course into its fix. An FM/CA
/// leg whose own altitude an earlier leg already climbs to is left out.
/// </summary>
internal static partial class OdpAirwayIntercepts
{
    private static readonly ILogger Log = SimLog.CreateLogger("OdpAirwayIntercepts");

    /// <summary>The band, in degrees from the intercept heading, in which the course of flight picks the airway direction.</summary>
    private const double BandLowDeg = 75;

    private const double BandHighDeg = 105;

    private const string FiledWhy = "the filed route's direction";
    private const string NinetyWhy = "within 90 degrees of the heading";

    [GeneratedRegex(@"^([VJTQ])-?(\d+)((?:-\d+)*)$", RegexOptions.CultureInvariant)]
    private static partial Regex AirwayPart();

    /// <summary>The resolution's inputs: the request, the path, the prediction start, the airport and the filed route's tokens.</summary>
    private sealed record Resolving(OdpRequest Request, OdpPath Path, OdpPredictionStart Start, string Airport, string[] Route);

    /// <summary>The airway segment a heading meets: its airway id and fixes, the pair's indices and the crossing's along-track distance.</summary>
    private sealed record Met(string Airway, IReadOnlyList<string> Ids, IReadOnlyList<string> Fixes, int From, int To, double AlongNm);

    /// <summary>
    /// The airway ids of a leg's `interceptAirway` text: each `/` part read as a letter (V, J, T or Q), an optional hyphen and
    /// digit groups, a further digit group after a hyphen repeating the letter ("V-23/T-261" is V23 and T261, "V20-35" is V20 and V35).
    /// A part that reads as none (a radial, a navaid) gives nothing.
    /// </summary>
    internal static IReadOnlyList<string> AirwayIds(string text)
    {
        var ids = new List<string>();
        foreach (string part in text.Split('/', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            Match match = AirwayPart().Match(part);
            if (!match.Success)
            {
                continue;
            }

            string letter = match.Groups[1].Value;
            ids.Add(letter + match.Groups[2].Value);
            ids.AddRange(match.Groups[3].Value.Split('-', StringSplitOptions.RemoveEmptyEntries).Select(digits => letter + digits));
        }

        return ids;
    }

    /// <summary>
    /// The first airway segment (consecutive fixes with positions) a ray from <paramref name="start"/> on
    /// <paramref name="heading"/> crosses: the pair's indices and the crossing's distance along the ray; null when it crosses none
    /// ahead.
    /// </summary>
    internal static (int From, int To, double AlongNm)? FirstSegmentMet(IReadOnlyList<string> fixes, LatLon start, TrueHeading heading)
    {
        (int From, int To, double AlongNm)? first = null;
        for (int i = 0; i + 1 < fixes.Count; i++)
        {
            if ((Position(fixes[i]) is not { } a) || (Position(fixes[i + 1]) is not { } b) || (Crossing(a, b, start, heading) is not { } along))
            {
                continue;
            }

            if ((first is null) || (along < first.Value.AlongNm))
            {
                first = (i, i + 1, along);
            }
        }

        return first;
    }

    /// <summary>The distance along the ray at which it crosses the segment from a to b; null when it does not cross it ahead.</summary>
    private static double? Crossing(LatLon a, LatLon b, LatLon start, TrueHeading heading)
    {
        double sideA = GeoMath.SignedCrossTrackDistanceNm(a, start, heading);
        double sideB = GeoMath.SignedCrossTrackDistanceNm(b, start, heading);
        if (((sideA > 0) && (sideB > 0)) || ((sideA < 0) && (sideB < 0)))
        {
            return null;
        }

        double t = (sideA == sideB) ? 0 : sideA / (sideA - sideB);
        double alongA = GeoMath.AlongTrackDistanceNm(a, start, heading);
        double along = alongA + (t * (GeoMath.AlongTrackDistanceNm(b, start, heading) - alongA));
        return (along > 0) ? along : null;
    }

    /// <summary>
    /// Resolves the path's airway legs: true with <paramref name="path"/> unchanged when it has none; else true with each airway
    /// leg's line (<see cref="OdpPath.AirwayLines"/>, null for a leg left out), each FM/CA airway leg's altitude the highest
    /// at-or-above of the legs before it, and the path ending on course when its last leg flies a line. False when an airway leg
    /// cannot be resolved (the refusal "an airway intercept").
    /// </summary>
    internal static bool Resolve(OdpRequest request, OdpDeparture odp, string airport, ref OdpPath path)
    {
        if (!path.Legs.Any(l => l.InterceptAirway is not null))
        {
            return true;
        }

        if (OdpPredictionStart.At(airport, odp.Runway, request.DeclinationDeg) is not { } start)
        {
            NotResolved(request, path.Legs.First(l => l.InterceptAirway is not null).InterceptAirway!, "no runway for the prediction start");
            return false;
        }

        var resolving = new Resolving(request, path, start, airport, OdpRouteResolver.FiledRouteTokens(request));
        var lines = new OdpAirwayLine?[path.Legs.Count];
        int?[] altitudes = [.. path.Altitudes];
        for (int i = 0; i < path.Legs.Count; i++)
        {
            if ((path.Legs[i].InterceptAirway is not null) && (!ResolveLeg(resolving, i, lines, altitudes)))
            {
                return false;
            }
        }

        path = path with { AirwayLines = lines, Altitudes = altitudes, OnCourse = (path.OnCourse) || (lines[^1] is not null) };
        return true;
    }

    /// <summary>
    /// One airway leg: a CF's course into its fix (<see cref="CfLine"/>); an FM/CA leg left out when an earlier leg already climbs
    /// to its own altitude, else its intercept line (<see cref="InterceptLine"/>) at the highest earlier altitude. False when unresolvable.
    /// </summary>
    private static bool ResolveLeg(Resolving r, int index, OdpAirwayLine?[] lines, int?[] altitudes)
    {
        OdpLegEntry leg = r.Path.Legs[index];
        string text = leg.InterceptAirway!;
        IReadOnlyList<string> ids = AirwayIds(text);
        if (string.Equals(leg.Type, "CF", StringComparison.OrdinalIgnoreCase))
        {
            lines[index] = CfLine(r, leg, ids, text);
            return lines[index] is not null;
        }

        int? earlier = r.Path.Altitudes.Take(index).Max();
        if ((r.Path.Altitudes[index] is { } own) && (earlier >= own))
        {
            Log.ODPTheLegIsLeftOut(r.Request.Callsign, text, earlier);

            return true;
        }

        lines[index] = InterceptLine(r, index, ids, text);
        altitudes[index] = new[] { earlier, r.Path.Altitudes[index] }.Max();
        return lines[index] is not null;
    }

    /// <summary>
    /// The line of an FM/CA airway leg: the segment the heading leg before it meets first (<see cref="MetSegment"/>), from the
    /// runway's departure end when that heading leg is the path's first, else from the predicted end of the legs before it
    /// (<see cref="RayStart"/>), flown in the direction <see cref="Direction"/> picks; null when unresolvable.
    /// </summary>
    private static OdpAirwayLine? InterceptLine(Resolving r, int index, IReadOnlyList<string> ids, string text)
    {
        if ((index == 0) || (r.Path.Legs[index - 1].Type is not ("VI" or "VA")))
        {
            NotResolved(r.Request, text, "no heading leg before it");
            return null;
        }

        double headingMagnetic = r.Path.Legs[index - 1].Heading ?? RunwayMagnetic(r.Start);
        TrueHeading heading = new MagneticHeading(headingMagnetic).ToTrue(r.Start.DeclinationDeg);
        LatLon from = RayStart(r, index - 1);
        if (MetSegment(r, ids, from, heading) is not { } met)
        {
            NotResolved(r.Request, text, "the heading meets no segment");
            return null;
        }

        LatLon crossing = GeoMath.ProjectPoint(from, heading, met.AlongNm);
        (bool forward, string why) = Direction(r, met, heading, crossing);
        OdpAirwayLine line = LineToward(met.Airway, met.Fixes, forward ? met.To : met.From, forward ? met.From : met.To, r.Start.DeclinationDeg);
        if (Log.IsEnabled(LogLevel.Debug))
        {
            Log.ODPMetOnHeadingBetweenAnd(
                r.Request.Callsign,
                met.Airway,
                headingMagnetic,
                met.Fixes[met.From],
                met.Fixes[met.To],
                line.AnchorFix,
                line.CourseTrue.Degrees,
                why
            );
        }

        return line;
    }

    /// <summary>
    /// Where the ray of the heading leg at <paramref name="headingIndex"/> starts: the runway's departure end when it is the path's
    /// first leg; else the predicted end of the legs before it (<see cref="OdpClimbPredictor.AltitudeAlongTrack"/> for the type),
    /// the distance flown laid along the last of them.
    /// </summary>
    private static LatLon RayStart(Resolving r, int headingIndex)
    {
        if (headingIndex == 0)
        {
            return r.Start.Der;
        }

        var before = new OdpPath([.. r.Path.Legs.Take(headingIndex)], false, null, [.. r.Path.Altitudes.Take(headingIndex)]);
        List<ProcedureLeg> legs = OdpRouteResolver.ProcedureLegsFor(before, RunwayMagnetic(r.Start), r.Airport, null);
        string type = AircraftState.NormalizedBaseType(r.Request.AircraftType);
        List<OdpClimbSample> samples = OdpClimbPredictor.AltitudeAlongTrack(legs, r.Start, type, AircraftCategorization.Categorize(type));
        TrueHeading last =
            (legs.LastOrDefault()?.CourseMagnetic is { } course)
                ? new MagneticHeading(course).ToTrue(r.Start.DeclinationDeg)
                : new TrueHeading(r.Start.RunwayTrueDeg);
        return GeoMath.ProjectPoint(r.Start.Der, last, samples[^1].DistanceNm);
    }

    /// <summary>
    /// The segment the ray meets first on the airway the filed route uses, else the nearest met across the leg's airway ids; an id
    /// the navigation data does not carry is skipped. Null when none is met.
    /// </summary>
    private static Met? MetSegment(Resolving r, IReadOnlyList<string> ids, LatLon from, TrueHeading heading)
    {
        Met? nearest = null;
        foreach (string id in FiledFirst(r.Route, ids))
        {
            if (MetOnAirway(id, ids, from, heading) is not { } found)
            {
                continue;
            }

            if (FiledIndex(r.Route, [id]) >= 0)
            {
                return found;
            }

            nearest = ((nearest is null) || (found.AlongNm < nearest.AlongNm)) ? found : nearest;
        }

        return nearest;
    }

    /// <summary>
    /// The segment the ray meets first on one airway id, over every fragment the navigation data holds for it (fragments are never
    /// spliced): the crossing nearest the ray start, a tie going to the earlier fragment in file order; null when none is met.
    /// </summary>
    private static Met? MetOnAirway(string id, IReadOnlyList<string> ids, LatLon from, TrueHeading heading)
    {
        Met? nearest = null;
        foreach (IReadOnlyList<string> fixes in NavigationDatabase.Instance.GetAirwayFragments(id))
        {
            if ((FirstSegmentMet(fixes, from, heading) is { } met) && ((nearest is null) || (met.AlongNm < nearest.AlongNm)))
            {
                nearest = new Met(id, ids, fixes, met.From, met.To, met.AlongNm);
            }
        }

        return nearest;
    }

    /// <summary>
    /// Whether the line is flown forward along the airway (toward its later fixes), and why: the filed route's direction when the
    /// route uses the airway and its exit fix is on it; else, with the segment 75-105 degrees from the heading, the direction closer
    /// to the course of flight from the crossing (<see cref="CourseOfFlight"/>) unless that is itself 75-105 degrees from both;
    /// else the direction within 90 degrees of the heading.
    /// </summary>
    private static (bool Forward, string Why) Direction(Resolving r, Met met, TrueHeading heading, LatLon crossing)
    {
        if (FiledDirection(r.Route, met) is { } filed)
        {
            return (filed, FiledWhy);
        }

        double forwardTrue = GeoMath.BearingTo(Position(met.Fixes[met.From])!.Value, Position(met.Fixes[met.To])!.Value);
        double off = GeoMath.AbsBearingDifference(forwardTrue, heading.Degrees);
        if ((InBand(off)) && (CourseOfFlight(r, crossing) is { } target) && (!InBand(GeoMath.AbsBearingDifference(forwardTrue, target.Bearing))))
        {
            bool closerForward = GeoMath.AbsBearingDifference(forwardTrue, target.Bearing) < 90;
            return (closerForward, $"closer to the course of flight to {target.Name}");
        }

        return (off <= 90, NinetyWhy);
    }

    private static bool InBand(double degrees) => (degrees >= BandLowDeg) && (degrees <= BandHighDeg);

    /// <summary>
    /// The filed route's direction on the met airway: the token after the first route token naming one of the leg's airway ids is
    /// the exit fix; forward when it lies on the airway beyond the met segment, reverse when at or before it; null when the route
    /// names none of the ids or the exit fix is not on the airway.
    /// </summary>
    private static bool? FiledDirection(string[] route, Met met)
    {
        int index = FiledIndex(route, met.Ids);
        if ((index < 0) || (index + 1 >= route.Length))
        {
            return null;
        }

        int exit = IndexOf(met.Fixes, route[index + 1]);
        return (exit < 0) ? null : (exit >= met.To);
    }

    /// <summary>
    /// The course of flight from the crossing: the bearing to the first filed fix with a position (an airway id is not a fix),
    /// else to the destination; null when there is neither.
    /// </summary>
    private static (string Name, double Bearing)? CourseOfFlight(Resolving r, LatLon crossing)
    {
        NavigationDatabase navDb = NavigationDatabase.Instance;
        foreach (string token in r.Route)
        {
            if ((!navDb.IsAirway(token)) && (Position(token) is { } fix))
            {
                return (token.ToUpperInvariant(), GeoMath.BearingTo(crossing, fix));
            }
        }

        string? destination = r.Request.Destination;
        return ((destination is not null) && (navDb.GetAirportPosition(destination) is { } pos))
            ? (destination, GeoMath.BearingTo(crossing, new LatLon(pos.Lat, pos.Lon)))
            : null;
    }

    /// <summary>
    /// The line of a CF leg onto an airway: the course into its fix from the fix's neighbour on the airway nearest the runway's
    /// departure end, on the airway the filed route uses, else the first of the leg's ids that carries the fix; null when none does.
    /// </summary>
    private static OdpAirwayLine? CfLine(Resolving r, OdpLegEntry leg, IReadOnlyList<string> ids, string text)
    {
        string fix = leg.Fix?.Ident ?? "";
        foreach (string id in FiledFirst(r.Route, ids))
        {
            if (
                (NavigationDatabase.Instance.GetAirwayFragmentWith(id, fix) is not { } fixes)
                || (NeighbourToward(fixes, fix, r.Start.Der) is not { } neighbour)
            )
            {
                continue;
            }

            OdpAirwayLine line = LineToward(id, fixes, IndexOf(fixes, fix), neighbour, r.Start.DeclinationDeg);
            if (Log.IsEnabled(LogLevel.Debug))
            {
                Log.ODPIntoFromOnTrue(r.Request.Callsign, id, line.AnchorFix, fixes[neighbour], line.CourseTrue.Degrees);
            }

            return line;
        }

        NotResolved(r.Request, text, "the CF fix is not on the airway");
        return null;
    }

    /// <summary>The index of the fix's neighbour on the airway nearest <paramref name="der"/>; null when the fix is not on it.</summary>
    private static int? NeighbourToward(IReadOnlyList<string> fixes, string fix, LatLon der)
    {
        int at = IndexOf(fixes, fix);
        if (at < 0)
        {
            return null;
        }

        int[] near = [.. new[] { at - 1, at + 1 }.Where(i => (i >= 0) && (i < fixes.Count) && (Position(fixes[i]) is not null))];
        return (near.Length == 0) ? null : near.MinBy(i => GeoMath.DistanceNm(Position(fixes[i])!.Value, der));
    }

    /// <summary>The line through the fix at <paramref name="anchor"/>, on the course into it from the fix at <paramref name="other"/>.</summary>
    private static OdpAirwayLine LineToward(string airway, IReadOnlyList<string> fixes, int anchor, int other, double declinationDeg)
    {
        LatLon at = Position(fixes[anchor])!.Value;
        double courseTrue = Normalized(GeoMath.BearingTo(at, Position(fixes[other])!.Value) + 180);
        return new OdpAirwayLine(airway, fixes[anchor], at, Normalized(courseTrue - declinationDeg), declinationDeg);
    }

    /// <summary>The ids with those the filed route names first, in their order otherwise.</summary>
    private static IEnumerable<string> FiledFirst(string[] route, IReadOnlyList<string> ids) =>
        ids.OrderBy(id => (FiledIndex(route, [id]) >= 0) ? 0 : 1);

    /// <summary>The index of the first route token naming one of <paramref name="ids"/>; -1 for none.</summary>
    private static int FiledIndex(string[] route, IReadOnlyList<string> ids) =>
        Array.FindIndex(route, token => ids.Any(id => string.Equals(id, token, StringComparison.OrdinalIgnoreCase)));

    private static int IndexOf(IReadOnlyList<string> fixes, string fix)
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

    private static LatLon? Position(string fix) => (NavigationDatabase.Instance.GetFixPosition(fix) is { } pos) ? new LatLon(pos.Lat, pos.Lon) : null;

    private static double RunwayMagnetic(OdpPredictionStart start) => new TrueHeading(start.RunwayTrueDeg).ToMagnetic(start.DeclinationDeg).Degrees;

    private static double Normalized(double degrees) => ((degrees % 360) + 360) % 360;

    private static void NotResolved(OdpRequest request, string airway, string reason) => Log.ODPNotResolved(request.Callsign, airway, reason);
}

internal static partial class OdpAirwayInterceptsLog
{
    [LoggerMessage(Level = LogLevel.Debug, Message = "{Callsign} ODP: the {Airway} leg is left out: an earlier leg already climbs to {Altitude}")]
    internal static partial void ODPTheLegIsLeftOut(this ILogger logger, string callsign, string airway, int? altitude);

    [LoggerMessage(
        Level = LogLevel.Debug,
        Message = "{Callsign} ODP: {Airway} met on heading {Heading:000} between {From} and {To}; flown toward {Anchor} on {Course:F1} true ({Why})"
    )]
    internal static partial void ODPMetOnHeadingBetweenAnd(
        this ILogger logger,
        string callsign,
        string airway,
        double heading,
        string from,
        string to,
        string anchor,
        double course,
        string why
    );

    [LoggerMessage(Level = LogLevel.Debug, Message = "{Callsign} ODP: {Airway} into {Anchor} from {From} on {Course:F1} true")]
    internal static partial void ODPIntoFromOnTrue(this ILogger logger, string callsign, string airway, string anchor, string from, double course);

    [LoggerMessage(Level = LogLevel.Debug, Message = "{Callsign} ODP: {Airway} not resolved: {Reason}")]
    internal static partial void ODPNotResolved(this ILogger logger, string callsign, string airway, string reason);
}
