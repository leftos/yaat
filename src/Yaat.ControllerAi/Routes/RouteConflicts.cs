using Yaat.ControllerAi.Picture;

namespace Yaat.ControllerAi.Routes;

/// <summary>How a taxi route about to be issued meets another aircraft.</summary>
internal enum RouteConflictKind
{
    /// <summary>Both drive the same pavement in opposite directions at overlapping times.</summary>
    HeadOn,

    /// <summary>The routes meet at a place about the same time, each from its own side.</summary>
    Junction,

    /// <summary>The other aircraft stands on the route's pavement, facing against it, with nothing saying when it moves.</summary>
    Occupied,
}

/// <summary>One other aircraft on the ground as the route check sees it: a route still ahead of it, or where it stands.</summary>
/// <param name="Aircraft">The aircraft.</param>
/// <param name="Route">The route it drives or is about to drive, with when it starts; null when it stands with none.</param>
internal sealed record RouteTraffic(AircraftPicture Aircraft, FieldRoute? Route);

/// <summary>Where a route about to be issued meets one other aircraft.</summary>
/// <param name="AircraftId">The other aircraft.</param>
/// <param name="Kind">How they meet.</param>
/// <param name="AlongFt">How far along the route the meeting begins, in feet.</param>
/// <param name="Leg">
/// The index of the leg it is about: the first one driven the other way, the one the standing aircraft is nearest, or the one that
/// enters the place both pass.
/// </param>
internal sealed record RouteConflict(string AircraftId, RouteConflictKind Kind, double AlongFt, int Leg);

/// <summary>A taxi the controller issued, as long as it may not be the route the aircraft drives.</summary>
/// <param name="Route">The route issued, none of it driven; each leg with its shape. How far the aircraft is from it is not read.</param>
/// <param name="IssuedAtSeconds">When it was issued, on the host's clock.</param>
/// <param name="InFlight">Nothing has been reported on that very instruction yet.</param>
internal sealed record IssuedRoute(FieldRoute Route, double IssuedAtSeconds, bool InFlight);

/// <summary>
/// Compares a taxi route about to be issued with what is left of every other ground aircraft's route. Times are distance over the
/// aircraft's taxi speed, with no allowance for corners.
/// </summary>
internal static class RouteConflicts
{
    /// <summary>Two aircraft reaching a junction within this many seconds of each other conflict there.</summary>
    private const double JunctionWindowSeconds = 60;

    /// <summary>Margin past the time the first aircraft needs to pull its own length clear of a junction, seconds.</summary>
    private const double JunctionClearMarginSeconds = 30;

    /// <summary>Two opposite passages of one stretch less than this many seconds apart overlap.</summary>
    private const double HeadOnMarginSeconds = 60;

    /// <summary>Opposing legs with less than this between them along the candidate are one stretch, feet.</summary>
    private const double StretchGapFt = 300;

    /// <summary>The room a wingtip needs beside another, feet.</summary>
    private const double WingtipBufferFt = 25;

    /// <summary>
    /// Every other aircraft on the ground of the asker's field, in the picture's order: one entry for the route it drives, one for a
    /// taxi the controller issued that it does not drive yet, the driven one first, or one with no route for an aircraft off its stand
    /// with neither. An aircraft told to wait for the asker gives only the entry with no route (none from its stand). An aircraft at its
    /// stand with nothing issued gives none, and neither does one using a runway (<see cref="AircraftPicture.UsingRunway"/>).
    /// </summary>
    /// <param name="picture">The traffic.</param>
    /// <param name="asker">The aircraft a route is looked for.</param>
    /// <param name="issuedTo">The taxi last issued to the aircraft with that id; null when there is none.</param>
    /// <returns>The entries.</returns>
    public static IReadOnlyList<RouteTraffic> TrafficFor(TrafficPicture picture, AircraftPicture asker, Func<string, IssuedRoute?> issuedTo) =>
        [
            .. picture
                .Aircraft.Where(other =>
                    !string.Equals(other.Id, asker.Id, StringComparison.Ordinal)
                    && (other.Position is not null)
                    && !other.UsingRunway
                    && string.Equals(other.FieldId, asker.FieldId, StringComparison.Ordinal)
                )
                .SelectMany(other => EntriesOf(picture, asker, other, issuedTo(other.Id))),
        ];

    /// <summary>
    /// Where the candidate meets the traffic: at most one conflict per aircraft (a head-on before an occupied taxiway before a
    /// junction), the nearest along the candidate first, then by id.
    /// </summary>
    /// <param name="asker">The aircraft the candidate is for.</param>
    /// <param name="candidate">The route it would drive from where it stands; at least one leg.</param>
    /// <param name="traffic">The other aircraft (<see cref="TrafficFor"/>).</param>
    /// <param name="askerStartsInSeconds">When the asker starts to move, seconds from now.</param>
    /// <returns>The conflicts.</returns>
    public static IReadOnlyList<RouteConflict> Find(
        AircraftPicture asker,
        FieldRoute candidate,
        IReadOnlyList<RouteTraffic> traffic,
        double askerStartsInSeconds
    )
    {
        var route = TimedRoute.OfCandidate(asker, candidate, askerStartsInSeconds);
        return
        [
            .. traffic
                .GroupBy(entry => entry.Aircraft.Id, StringComparer.Ordinal)
                .Select(entries =>
                    First(entries.Select(entry => HeadOn(route, entry)))
                    ?? First(entries.Select(entry => Occupied(route, entry)))
                    ?? First(entries.Select(entry => Junction(route, entry)))
                )
                .OfType<RouteConflict>()
                .OrderBy(conflict => conflict.AlongFt)
                .ThenBy(conflict => conflict.AircraftId, StringComparer.Ordinal),
        ];
    }

    /// <summary>How long the aircraft takes to drive the route from where it stands.</summary>
    /// <param name="aircraft">The aircraft.</param>
    /// <param name="route">The route.</param>
    /// <returns>Seconds.</returns>
    public static double TaxiSeconds(AircraftPicture aircraft, FieldRoute route)
    {
        var timed = TimedRoute.OfCandidate(aircraft, route, 0);
        return timed.SecondsAtFt(timed.StartFt(route.Legs.Count));
    }

    private static RouteConflict? First(IEnumerable<RouteConflict?> conflicts) =>
        conflicts.OfType<RouteConflict>().MinBy(conflict => conflict.AlongFt);

    /// <summary>Whether the aircraft was told to wait for the asker, and holds for it or has yet to begin what comes after.</summary>
    private static bool IsToldToWaitFor(AircraftPicture other, string askerId) =>
        other.HeldUpBy.Any(held => (held.Cause == HoldCause.ToldToGiveWay) && string.Equals(held.By, askerId, StringComparison.Ordinal))
        || other.Told.Any(order => string.Equals(order.WaitsForAircraft, askerId, StringComparison.Ordinal));

    private static List<RouteTraffic> EntriesOf(TrafficPicture picture, AircraftPicture asker, AircraftPicture other, IssuedRoute? issued)
    {
        // One told to wait stands where it is until the asker has passed, whatever it has to drive after that.
        FieldRoute?[] routes = IsToldToWaitFor(other, asker.Id) ? [] : [StillDriven(other), StillIssued(picture, other, issued)];
        bool isParked = other.Place.Kind == PlaceKind.Stand;
        if (isParked && (routes.LastOrDefault() is null))
        {
            return [];
        }

        List<RouteTraffic> entries = [.. routes.OfType<FieldRoute>().Select(route => new RouteTraffic(other, route))];
        return (entries.Count > 0) ? entries : [new RouteTraffic(other, null)];
    }

    private static FieldRoute? StillDriven(AircraftPicture other) =>
        (other.Route is { } route) && (route.LegsDriven < route.Legs.Count) ? route : null;

    /// <summary>
    /// The issued route while the aircraft does not drive it yet: nothing has been reported on that very instruction, or the pilot's
    /// reaction or a condition still defers a taxi of the AI's. Null once neither stands, the issued route then out of date. The aircraft
    /// may have moved since it was issued, so what the route says is left of its first leg is dropped, to be measured from where the
    /// aircraft is now. The distance to a corner is read of the asker's route alone, so none is needed here.
    /// </summary>
    private static FieldRoute? StillIssued(TrafficPicture picture, AircraftPicture other, IssuedRoute? issued)
    {
        PendingOrder? deferred = other.Told.FirstOrDefault(order => order.FromAi && (order.Kind == OrderKind.Taxi));
        if ((issued is null) || (!issued.InFlight && (deferred is null)))
        {
            return null;
        }

        double startsInSeconds = Math.Max(0, issued.IssuedAtSeconds + picture.ReactionSeconds - picture.NowSeconds);
        return issued.Route with
        {
            StartsInSeconds = (deferred?.WaitsForAircraft is null) ? startsInSeconds : null,
            LegLeftFt = null,
            CornerLeftFt = null,
        };
    }

    /// <summary>The first stretch the candidate and the traffic drive in opposite directions at overlapping times.</summary>
    private static RouteConflict? HeadOn(TimedRoute asker, RouteTraffic entry)
    {
        if (TimedRoute.OfTraffic(entry) is not { } traffic)
        {
            return null;
        }

        foreach (Stretch stretch in StretchesOf(asker, OpposingLegs(asker, traffic)))
        {
            double alongFt = asker.StartFt(stretch.AskerFirst);
            (double In, double Out) askerSeconds = (asker.SecondsAtFt(alongFt), asker.SecondsAtFt(asker.StartFt(stretch.AskerLast + 1)));
            if (Overlap(askerSeconds, (traffic.SecondsAtStart(stretch.TrafficFirst), traffic.SecondsAtStart(stretch.TrafficLast + 1))))
            {
                return new RouteConflict(entry.Aircraft.Id, RouteConflictKind.HeadOn, alongFt, stretch.AskerFirst);
            }
        }

        return null;
    }

    /// <summary>
    /// Whether two passages come within <see cref="HeadOnMarginSeconds"/> of each other; assumed when a time of the traffic's is
    /// unknown.
    /// </summary>
    private static bool Overlap((double In, double Out) asker, (double? In, double? Out) traffic) =>
        (traffic.In is not { } trafficIn)
        || (traffic.Out is not { } trafficOut)
        || ((asker.In < trafficOut + HeadOnMarginSeconds) && (trafficIn < asker.Out + HeadOnMarginSeconds));

    /// <summary>The legs of the candidate the traffic drives the other way, each with the traffic's own leg, in candidate order.</summary>
    private static List<(int Asker, int Traffic)> OpposingLegs(TimedRoute asker, TimedRoute traffic)
    {
        var driven = new Dictionary<(int From, int To), int>();
        for (int j = traffic.First; j < traffic.Legs.Count; j++)
        {
            driven.TryAdd((traffic.Legs[j].From, traffic.Legs[j].To), j);
        }

        var opposing = new List<(int Asker, int Traffic)>();
        for (int i = asker.First; i < asker.Legs.Count; i++)
        {
            if (driven.TryGetValue((asker.Legs[i].To, asker.Legs[i].From), out int j))
            {
                opposing.Add((i, j));
            }
        }

        return opposing;
    }

    private static List<Stretch> StretchesOf(TimedRoute asker, List<(int Asker, int Traffic)> opposing)
    {
        var stretches = new List<Stretch>();
        foreach ((int i, int j) in opposing)
        {
            if ((stretches.Count > 0) && (asker.StartFt(i) - asker.StartFt(stretches[^1].AskerLast + 1) < StretchGapFt))
            {
                Stretch open = stretches[^1];
                stretches[^1] = new Stretch(open.AskerFirst, i, Math.Min(open.TrafficFirst, j), Math.Max(open.TrafficLast, j));
                continue;
            }

            stretches.Add(new Stretch(i, i, j, j));
        }

        return stretches;
    }

    /// <summary>
    /// The traffic standing on the candidate's pavement with nothing saying when it moves, facing against it. One facing the
    /// candidate's way is a queue, and one on the ramp is not on the movement area; neither is a conflict.
    /// </summary>
    private static RouteConflict? Occupied(TimedRoute asker, RouteTraffic entry)
    {
        AircraftPicture other = entry.Aircraft;
        if (entry.Route is { StartsInSeconds: not null } || !IsOnMovementArea(other) || (other.Position is not { } position))
        {
            return null;
        }

        int index = FieldMath.NearestLeg(position, asker.Legs);
        IReadOnlyList<FieldPoint> shape = asker.Legs[index].Shape;
        double halfSpansFt = (asker.Aircraft.Kind.WingspanFt + other.Kind.WingspanFt) / 2;
        bool isClear = FieldMath.DistanceToPolylineFt(position, shape) >= halfSpansFt + WingtipBufferFt;
        return (isClear || !FacesAgainst(other, shape)) ? null : new RouteConflict(other.Id, RouteConflictKind.Occupied, asker.StartFt(index), index);
    }

    private static bool IsOnMovementArea(AircraftPicture standing) =>
        standing.OnMovementArea
        ?? throw new ArgumentException($"{standing.Id} may be in the way where it is; say whether it is on the movement area", nameof(standing));

    /// <summary>Whether the aircraft's nose points more than a right angle off the way from the line's start to its end.</summary>
    private static bool FacesAgainst(AircraftPicture aircraft, IReadOnlyList<FieldPoint> line)
    {
        FieldDirection facing =
            aircraft.Facing ?? throw new ArgumentException($"{aircraft.Id} has a position and no facing; give both", nameof(aircraft));
        var way = new FieldDirection(line[^1].EastFt - line[0].EastFt, line[^1].NorthFt - line[0].NorthFt);
        return FieldMath.Dot(facing, way) < 0;
    }

    /// <summary>The first place both pass at about the same time, each entering it from its own side, with no head-on there.</summary>
    private static RouteConflict? Junction(TimedRoute asker, RouteTraffic entry)
    {
        if (TimedRoute.OfTraffic(entry) is not { } traffic)
        {
            return null;
        }

        HashSet<int> opposed = [.. OpposingLegs(asker, traffic).SelectMany(pair => new[] { asker.Legs[pair.Asker].From, asker.Legs[pair.Asker].To })];
        var passes = new Dictionary<int, (int EnteredFrom, double? Seconds)>();
        for (int j = traffic.First; j < traffic.Legs.Count; j++)
        {
            passes.TryAdd(traffic.Legs[j].To, (traffic.Legs[j].From, traffic.SecondsAtStart(j + 1)));
        }

        foreach (NodePass pass in asker.NodePasses().Where(pass => !opposed.Contains(pass.Node)))
        {
            if (
                passes.TryGetValue(pass.Node, out (int EnteredFrom, double? Seconds) other)
                && (other.EnteredFrom != pass.EnteredFrom)
                && (other.Seconds is { } trafficSeconds)
                && MeetsAt(asker, asker.SecondsAtFt(pass.AlongFt), traffic, trafficSeconds)
            )
            {
                return new RouteConflict(entry.Aircraft.Id, RouteConflictKind.Junction, pass.AlongFt, pass.Leg);
            }
        }

        return null;
    }

    private static bool MeetsAt(TimedRoute asker, double askerSeconds, TimedRoute traffic, double trafficSeconds)
    {
        TimedRoute first = (askerSeconds <= trafficSeconds) ? asker : traffic;
        double clearSeconds = first.Aircraft.Kind.LengthFt / first.FeetPerSecond;
        return Math.Abs(askerSeconds - trafficSeconds) <= Math.Max(JunctionWindowSeconds, clearSeconds + JunctionClearMarginSeconds);
    }

    /// <summary>A run of pavement both drive, in opposite directions: its first and last leg on each route.</summary>
    private readonly record struct Stretch(int AskerFirst, int AskerLast, int TrafficFirst, int TrafficLast);
}
