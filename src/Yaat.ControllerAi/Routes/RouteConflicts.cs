using Yaat.ControllerAi.Picture;

namespace Yaat.ControllerAi.Routes;

/// <summary>How a taxi route about to be issued meets another aircraft.</summary>
internal enum RouteConflictKind
{
    /// <summary>Both drive the same pavement in opposite directions at overlapping times.</summary>
    HeadOn,

    /// <summary>The routes meet at a place about the same time, each from its own side.</summary>
    Junction,

    /// <summary>
    /// The other aircraft stands on the route's pavement with nothing saying when it moves: facing against it, or put there by a tug
    /// whichever way it faces.
    /// </summary>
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
/// <param name="LastLeg">
/// The index of the last leg driven the other way in that one stretch; <paramref name="Leg"/> where they are not head-on.
/// </param>
/// <param name="MeetingNode">The number of the place both pass, for a junction; null where they are head-on or one stands in the way.</param>
internal sealed record RouteConflict(string AircraftId, RouteConflictKind Kind, double AlongFt, int Leg, int LastLeg, int? MeetingNode);

/// <summary>A taxi the controller issued, as long as it may not be the route the aircraft drives.</summary>
/// <param name="Route">The route issued, none of it driven; each leg with its shape. How far the aircraft is from it is not read.</param>
/// <param name="IssuedAtSeconds">When it was issued, on the host's clock.</param>
/// <param name="InFlight">Nothing has been reported on that very instruction yet.</param>
/// <param name="WaitsFor">The id of the aircraft the taxi says has to pass first; null for a plain taxi.</param>
internal sealed record IssuedRoute(FieldRoute Route, double IssuedAtSeconds, bool InFlight, string? WaitsFor)
{
    /// <summary>
    /// The one aircraft the taxi waits for while the picture does not show it yet; none once a report has come, since the order or the hold
    /// then shows who is waited for.
    /// </summary>
    public IEnumerable<string> WaitsNotYetSeen => (InFlight && (WaitsFor is { } waitsFor)) ? [waitsFor] : [];
}

/// <summary>
/// Compares a taxi route about to be issued with what is left of every other ground aircraft's route. Times are distance over the
/// aircraft's taxi speed, with no allowance for corners.
/// </summary>
internal static class RouteConflicts
{
    /// <summary>An asker that reaches a junction within this many seconds behind the other aircraft conflicts with it there.</summary>
    private const double JunctionWindowSeconds = 60;

    /// <summary>Margin past the time the first aircraft needs to pull its own length clear of a junction, seconds.</summary>
    private const double JunctionClearMarginSeconds = 30;

    /// <summary>
    /// A junction the asker reaches later than this many seconds from now is no conflict: by then the field looks different. The figure is
    /// a judgement call, no publication gives one.
    /// </summary>
    private const double JunctionLookAheadSeconds = 120;

    /// <summary>Two opposite passages of one stretch less than this many seconds apart overlap.</summary>
    private const double HeadOnMarginSeconds = 60;

    /// <summary>Opposing legs with less than this between them along the candidate are one stretch, feet.</summary>
    private const double StretchGapFt = 300;

    /// <summary>The room a wingtip needs beside another, feet.</summary>
    private const double WingtipBufferFt = 25;

    /// <summary>
    /// An aircraft this near the point its route starts at stands at it, so it has no way to that start, feet. The host takes an
    /// aircraft that near a map point as standing at it.
    /// </summary>
    private const double AtStartFt = 15;

    /// <summary>
    /// Every other aircraft on the ground of the asker's field, in the picture's order: one entry for the route it drives, one for a
    /// taxi the controller issued that it does not drive yet, the driven one first, or one with no route for an aircraft off its stand
    /// with neither. One that stands for the asker gives only the entry with no route (none from its stand); one told to wait for it and
    /// still rolling gives the route it drives, and no issued taxi. An aircraft at its stand with nothing issued gives none, and neither
    /// does one using a runway (<see cref="AircraftPicture.UsingRunway"/>).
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

    /// <summary>Whether what is left of the traffic's route runs any leg of the candidate the other way, at whatever time.</summary>
    /// <param name="asker">The aircraft the candidate is for.</param>
    /// <param name="candidate">The route it would drive from where it stands.</param>
    /// <param name="entry">The other aircraft.</param>
    /// <returns>False for one that stands with no route.</returns>
    public static bool RunsAgainst(AircraftPicture asker, FieldRoute candidate, RouteTraffic entry) =>
        (TimedRoute.OfTraffic(entry) is { } traffic) && (OpposingLegs(TimedRoute.OfCandidate(asker, candidate, 0), traffic).Count > 0);

    /// <summary>
    /// Whether the other aircraft stands farther than the two wingtips need from every leg left of the asker's route, whichever way it
    /// faces; false when its position is not known.
    /// </summary>
    public static bool StandsClearOf(AircraftPicture asker, FieldRoute route, AircraftPicture other) =>
        (other.Position is { } position)
        && Enumerable
            .Range(route.LegsDriven, route.Legs.Count - route.LegsDriven)
            .All(leg => FieldMath.DistanceToPolylineFt(position, ShapeLeft(asker, route.Legs, route.LegsDriven, leg)) > RoomFt(asker, other));

    /// <summary>
    /// Whether a wider aircraft than the named one is held up (<see cref="HasAWiderOneHeldUpBefore"/>) on the way to the first place of the
    /// asker's route that the named one is still to enter; false when it enters none.
    /// </summary>
    public static bool MeetsAWiderOneHeldUpWith(AircraftPicture asker, FieldRoute route, string namedId, IReadOnlyList<RouteTraffic> traffic)
    {
        HashSet<int> entered =
        [
            .. traffic
                .Where(entry => string.Equals(entry.Aircraft.Id, namedId, StringComparison.Ordinal))
                .Select(entry => entry.Route)
                .OfType<FieldRoute>()
                .SelectMany(left => left.Legs.Skip(left.LegsDriven))
                .Select(leg => leg.To),
        ];
        int? meeting = TimedRoute
            .OfCandidate(asker, route, 0)
            .NodePasses()
            .Where(pass => entered.Contains(pass.Node))
            .Select(pass => (int?)pass.Node)
            .FirstOrDefault();
        return (meeting is { } node) && HasAWiderOneHeldUpBefore(node, namedId, traffic);
    }

    /// <summary>
    /// Whether an aircraft wider than the named one, for which nothing says when it drives, comes to the place before it does, entering it
    /// from the same side. It cannot pass an asker that stopped clear of the named one's wings alone.
    /// </summary>
    /// <param name="node">The number of the place where the asker's route and the named aircraft's meet.</param>
    /// <param name="namedId">The aircraft the asker would give way to; one of its routes in the traffic enters the place.</param>
    /// <param name="traffic">The other aircraft (<see cref="TrafficFor"/>).</param>
    /// <returns>True when there is one.</returns>
    public static bool HasAWiderOneHeldUpBefore(int node, string namedId, IReadOnlyList<RouteTraffic> traffic)
    {
        (AircraftPicture Aircraft, int From, double AlongFt) named = traffic
            .Where(entry => string.Equals(entry.Aircraft.Id, namedId, StringComparison.Ordinal))
            .Select(entry => ApproachTo(node, entry))
            .OfType<(AircraftPicture, int, double)>()
            .First();
        return traffic
            .Where(entry =>
                !string.Equals(entry.Aircraft.Id, namedId, StringComparison.Ordinal)
                && (entry.Route is { StartsInSeconds: null })
                && (entry.Aircraft.Kind.WingspanFt > named.Aircraft.Kind.WingspanFt)
            )
            .Any(entry => (ApproachTo(node, entry) is { } other) && (other.From == named.From) && (other.AlongFt < named.AlongFt));
    }

    /// <summary>
    /// Where what is left of the traffic's route first enters the place: from which place, and how far along; null when it never does.
    /// </summary>
    private static (AircraftPicture Aircraft, int From, double AlongFt)? ApproachTo(int node, RouteTraffic entry)
    {
        if (TimedRoute.OfTraffic(entry) is not { } route)
        {
            return null;
        }

        for (int leg = route.First; leg < route.Legs.Count; leg++)
        {
            if (route.Legs[leg].To == node)
            {
                return (entry.Aircraft, route.Legs[leg].From, route.StartFt(leg + 1));
            }
        }

        return null;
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

    /// <summary>Whether a tug pushes the aircraft, or it still stands where its push ended.</summary>
    /// <param name="aircraft">The aircraft.</param>
    /// <returns>True for one pushing or holding after its push.</returns>
    public static bool IsPushed(AircraftPicture aircraft) => aircraft.Place.Kind is PlaceKind.Pushing or PlaceKind.HoldingAfterPush;

    private static RouteConflict? First(IEnumerable<RouteConflict?> conflicts) =>
        conflicts.OfType<RouteConflict>().MinBy(conflict => conflict.AlongFt);

    /// <summary>
    /// Whether the aircraft stands for the asker: it holds for it, or it was told to wait for it, has not begun to and does not roll. One
    /// still rolling drives on until its order takes effect.
    /// </summary>
    private static bool StandsForTheAsker(AircraftPicture other, string askerId) =>
        IsToldToWaitFor(other, askerId) && (!other.Rolling || HoldsFor(other, askerId));

    private static bool HoldsFor(AircraftPicture other, string askerId) =>
        other.HeldUpBy.Any(held => (held.Cause == HoldCause.ToldToGiveWay) && string.Equals(held.By, askerId, StringComparison.Ordinal));

    /// <summary>Whether the aircraft was told to wait for the asker, and holds for it or has yet to begin what comes after.</summary>
    private static bool IsToldToWaitFor(AircraftPicture other, string askerId) =>
        HoldsFor(other, askerId) || other.Told.Any(order => string.Equals(order.WaitsForAircraft, askerId, StringComparison.Ordinal));

    /// <summary>Whether the aircraft stays where it is for the asker: it was told to wait for it, or yields to it by itself.</summary>
    private static bool WaitsFor(AircraftPicture other, string askerId) =>
        StandsForTheAsker(other, askerId) || other.HeldUpBy.Any(held => string.Equals(held.By, askerId, StringComparison.Ordinal));

    private static List<RouteTraffic> EntriesOf(TrafficPicture picture, AircraftPicture asker, AircraftPicture other, IssuedRoute? issued)
    {
        // One told to wait stands where it is until the asker has passed, whatever it has to drive after that. One whose wait has not begun
        // still drives what it drives now, and nothing issued to it after that.
        FieldRoute?[] routes =
            StandsForTheAsker(other, asker.Id) ? []
            : IsToldToWaitFor(other, asker.Id) ? [StillDriven(other)]
            : [StillDriven(other), StillIssued(picture, other, issued)];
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
                return new RouteConflict(entry.Aircraft.Id, RouteConflictKind.HeadOn, alongFt, stretch.AskerFirst, stretch.AskerLast, null);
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
    /// candidate's way is a queue, and one on the ramp is not on the movement area; neither is a conflict. A pushed one is judged by
    /// <see cref="PushedOccupied"/> instead.
    /// </summary>
    private static RouteConflict? Occupied(TimedRoute asker, RouteTraffic entry)
    {
        AircraftPicture other = entry.Aircraft;
        bool isPushed = IsPushed(other);
        if (entry.Route is { StartsInSeconds: not null } || (!isPushed && !IsOnMovementArea(other)) || (other.Position is not { } position))
        {
            return null;
        }

        if (isPushed)
        {
            return PushedOccupied(asker, other, position);
        }

        (int index, double asideFt) = Enumerable
            .Range(asker.First, asker.Legs.Count - asker.First)
            .Select(leg => (Leg: leg, AsideFt: AsideOfWhatIsLeftFt(asker, position, leg)))
            .MinBy(near => near.AsideFt);
        // The way of the leg is the whole leg's: what is left of it may be a single point.
        bool isInTheWay = (asideFt < RoomFt(asker.Aircraft, other)) && FacesAgainst(other, asker.Legs[index].Shape);
        return isInTheWay ? OccupiedAt(asker, other, index) : null;
    }

    /// <summary>
    /// A pushed aircraft on the candidate's pavement. It is no queue and counts on the ramp too, whichever way it faces: it needs its own
    /// taxi before it moves, and often turns about for it. It is out of the way while it waits for the asker. Between the asker and a
    /// route that starts ahead of it, it is in the way of the first leg. Otherwise the leading legs whose start it stands behind are
    /// behind the point the asker sets out from, and the nearest of the legs after them within its wingtips is the one it stands in.
    /// </summary>
    private static RouteConflict? PushedOccupied(TimedRoute asker, AircraftPicture other, FieldPoint position)
    {
        if (WaitsFor(other, asker.Aircraft.Id))
        {
            return null;
        }

        IReadOnlyList<FieldPoint> firstLeg = asker.Legs[asker.First].Shape;
        double roomFt = RoomFt(asker.Aircraft, other);
        if (IsOnTheWayToStart(asker.Aircraft, position, firstLeg, roomFt))
        {
            return OccupiedAt(asker, other, asker.First);
        }

        int? nearest = Enumerable
            .Range(asker.First, asker.Legs.Count - asker.First)
            .SkipWhile(leg => IsBehindStart(position, ShapeLeft(asker.Aircraft, asker.Legs, asker.First, leg)))
            .Select(leg => (Leg: leg, AsideFt: AsideOfWhatIsLeftFt(asker, position, leg)))
            .Where(near => near.AsideFt < roomFt)
            .OrderBy(near => near.AsideFt)
            .Select(near => (int?)near.Leg)
            .FirstOrDefault();
        return (nearest is { } index) ? OccupiedAt(asker, other, index) : null;
    }

    private static double AsideOfWhatIsLeftFt(TimedRoute asker, FieldPoint position, int leg) =>
        FieldMath.DistanceToPolylineFt(position, ShapeLeft(asker.Aircraft, asker.Legs, asker.First, leg));

    /// <summary>
    /// What is left of one leg's line: from the asker's position on for the leg it is on (<paramref name="first"/>), the whole line for a
    /// later one.
    /// </summary>
    private static IReadOnlyList<FieldPoint> ShapeLeft(AircraftPicture asker, IReadOnlyList<RouteLeg> legs, int first, int leg)
    {
        if (leg != first)
        {
            return legs[leg].Shape;
        }

        FieldPoint position =
            asker.Position ?? throw new ArgumentException($"{asker.Id} has a route to check and no position; give it", nameof(asker));
        return FieldMath.LineFrom(position, legs[leg].Shape);
    }

    /// <summary>How near the two come before a wingtip lacks its room: half of both spans and the buffer, feet.</summary>
    private static double RoomFt(AircraftPicture asker, AircraftPicture other) =>
        ((asker.Kind.WingspanFt + other.Kind.WingspanFt) / 2) + WingtipBufferFt;

    private static RouteConflict OccupiedAt(TimedRoute asker, AircraftPicture other, int leg) =>
        new(other.Id, RouteConflictKind.Occupied, asker.StartFt(leg), leg, leg, null);

    /// <summary>
    /// Whether the line's start is its nearest point to the position, which lies more than a right angle off the way from the line's
    /// start to its end.
    /// </summary>
    private static bool IsBehindStart(FieldPoint position, IReadOnlyList<FieldPoint> line) =>
        (FieldMath.DistanceFt(position, line[0]) <= FieldMath.DistanceToPolylineFt(position, line))
        && (FieldMath.Dot(Toward(line[0], position), WayOf(line)) < 0);

    /// <summary>
    /// Whether the line starts ahead of the asker, farther than <see cref="AtStartFt"/> from it, and the position lies on that side of
    /// the asker, nearer than <paramref name="roomFt"/> to the straight way to that start.
    /// </summary>
    private static bool IsOnTheWayToStart(AircraftPicture asker, FieldPoint position, IReadOnlyList<FieldPoint> line, double roomFt)
    {
        FieldPoint from = asker.Position ?? throw new ArgumentException($"{asker.Id} has a route to check and no position; give it", nameof(asker));
        FieldDirection toStart = Toward(from, line[0]);
        return (FieldMath.DistanceFt(from, line[0]) > AtStartFt)
            && (FieldMath.Dot(toStart, WayOf(line)) > 0)
            && (FieldMath.Dot(Toward(from, position), toStart) > 0)
            && (FieldMath.DistanceToPolylineFt(position, [from, line[0]]) < roomFt);
    }

    private static bool IsOnMovementArea(AircraftPicture standing) =>
        standing.OnMovementArea
        ?? throw new ArgumentException($"{standing.Id} may be in the way where it is; say whether it is on the movement area", nameof(standing));

    /// <summary>Whether the aircraft's nose points more than a right angle off the way from the line's start to its end.</summary>
    private static bool FacesAgainst(AircraftPicture aircraft, IReadOnlyList<FieldPoint> line)
    {
        FieldDirection facing =
            aircraft.Facing ?? throw new ArgumentException($"{aircraft.Id} has a position and no facing; give both", nameof(aircraft));
        return FieldMath.Dot(facing, WayOf(line)) < 0;
    }

    /// <summary>The way from the line's start to its end; not a unit vector, its length is the distance between the two in feet.</summary>
    private static FieldDirection WayOf(IReadOnlyList<FieldPoint> line) => Toward(line[0], line[^1]);

    /// <summary>The way from one point to another, its length the distance between them in feet.</summary>
    private static FieldDirection Toward(FieldPoint from, FieldPoint to) => new(to.EastFt - from.EastFt, to.NorthFt - from.NorthFt);

    /// <summary>
    /// The first place on the movement area both pass at about the same time, each entering it from its own side, with no head-on there,
    /// unless the traffic only leads there (<see cref="RejoinsInTrail"/>) or the asker comes to it after
    /// <see cref="JunctionLookAheadSeconds"/>. Off it, the ramp is the crews' and its operator's to sort out (7110.65 3-7-2 NOTE 2).
    /// </summary>
    private static RouteConflict? Junction(TimedRoute asker, RouteTraffic entry)
    {
        if (TimedRoute.OfTraffic(entry) is not { } traffic)
        {
            return null;
        }

        HashSet<int> opposed = [.. OpposingLegs(asker, traffic).SelectMany(pair => new[] { asker.Legs[pair.Asker].From, asker.Legs[pair.Asker].To })];
        var legsInto = new Dictionary<int, int>();
        for (int j = traffic.First; j < traffic.Legs.Count; j++)
        {
            legsInto.TryAdd(traffic.Legs[j].To, j);
        }

        foreach (NodePass pass in asker.NodePasses().Where(pass => !pass.OffMovementArea && !opposed.Contains(pass.Node)))
        {
            if (legsInto.TryGetValue(pass.Node, out int leg) && CrossesAt(asker, pass, traffic, leg) && !RejoinsInTrail(asker, pass, traffic, leg))
            {
                return new RouteConflict(entry.Aircraft.Id, RouteConflictKind.Junction, pass.AlongFt, pass.Leg, pass.Leg, pass.Node);
            }
        }

        return null;
    }

    /// <summary>
    /// Whether the traffic, whose leg <paramref name="leg"/> enters the place the asker passes, enters it from another side and at about
    /// the same time, and the asker comes there soon enough to count.
    /// </summary>
    private static bool CrossesAt(TimedRoute asker, NodePass pass, TimedRoute traffic, int leg)
    {
        double askerSeconds = asker.SecondsAtFt(pass.AlongFt);
        return (askerSeconds <= JunctionLookAheadSeconds)
            && (traffic.Legs[leg].From != pass.EnteredFrom)
            && (traffic.SecondsAtStart(leg + 1) is { } trafficSeconds)
            && MeetsAt(asker, askerSeconds, traffic, trafficSeconds);
    }

    /// <summary>
    /// Whether the traffic, in trail ahead of the asker, only took another way between two places of the asker's route (the square corner
    /// where the asker takes the curve): it leaves the place for the one the asker leaves it for, and the last place before it that both
    /// share, driven by the traffic already or not, is one the asker reaches first and both enter from the same place. The simulation's
    /// release of a give-way leaves the same place out, so no condition on it could be released there.
    /// </summary>
    private static bool RejoinsInTrail(TimedRoute asker, NodePass pass, TimedRoute traffic, int leg)
    {
        int next = LegEndedBy(asker, pass) + 1;
        bool leavesTheSameWay = (next < asker.Legs.Count) && (leg + 1 < traffic.Legs.Count) && (asker.Legs[next].To == traffic.Legs[leg + 1].To);
        if (!leavesTheSameWay)
        {
            return false;
        }

        ILookup<int, NodePass> passes = asker.NodePasses().ToLookup(each => each.Node);
        int shared = Enumerable.Range(0, leg).LastOrDefault(each => passes.Contains(traffic.Legs[each].To), -1);
        return (shared >= 0)
            && (passes[traffic.Legs[shared].To].First() is var before)
            && (LegEndedBy(asker, before) < LegEndedBy(asker, pass))
            && (before.EnteredFrom == traffic.Legs[shared].From);
    }

    /// <summary>The index of the leg that ends at the place passed; of the one before the curve for the corner a curve cuts.</summary>
    private static int LegEndedBy(TimedRoute asker, NodePass pass) => (asker.Legs[pass.Leg].To == pass.Node) ? pass.Leg : pass.Leg - 1;

    /// <summary>
    /// Whether the two conflict at a place they reach at these times: an asker there first, until it is clear with the margin to spare
    /// when the traffic comes; one there second, within the window or until the traffic is clear, whichever is longer.
    /// </summary>
    private static bool MeetsAt(TimedRoute asker, double askerSeconds, TimedRoute traffic, double trafficSeconds) =>
        (askerSeconds <= trafficSeconds)
            ? trafficSeconds - askerSeconds <= ClearSeconds(asker)
            : askerSeconds - trafficSeconds <= Math.Max(JunctionWindowSeconds, ClearSeconds(traffic));

    /// <summary>The time an aircraft needs to pull its own length clear of a place, and the margin.</summary>
    private static double ClearSeconds(TimedRoute route) => (route.Aircraft.Kind.LengthFt / route.FeetPerSecond) + JunctionClearMarginSeconds;

    /// <summary>A run of pavement both drive, in opposite directions: its first and last leg on each route.</summary>
    private readonly record struct Stretch(int AskerFirst, int AskerLast, int TrafficFirst, int TrafficLast);
}
