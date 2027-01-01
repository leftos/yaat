using Yaat.ControllerAi.Desks;
using Yaat.ControllerAi.Picture;
using Yaat.ControllerAi.Routes;
using Yaat.ControllerAi.Services;

namespace Yaat.ControllerAi.Rules;

/// <summary>
/// The answer to a taxi request as the ground stands. A route that meets another aircraft head-on, or runs into one stopped facing it
/// or left on it by a tug, is not issued: the asker gets a clear reroute when one costs little more, else it stands by.
/// </summary>
internal abstract record TaxiChoice
{
    /// <summary>A request that waits is judged again this long after its last judgement.</summary>
    public const double HeldRecheckSeconds = 5.0;

    private TaxiChoice() { }

    /// <summary>Issue the taxi.</summary>
    /// <param name="Route">The route, in words; no legs for an aircraft that already stands where it goes.</param>
    /// <param name="Why">What to add to the reason, for the developer; empty for the first choice.</param>
    public sealed record Issue(WordedRoute Route, string Why) : TaxiChoice;

    /// <summary>Stand by: every route within the bounds meets other traffic, or no route can be put into words.</summary>
    public sealed record Standby : TaxiChoice
    {
        /// <summary>Why, as far as the crew is told.</summary>
        public required StandbyCause Cause { get; init; }

        /// <summary>The ids of the aircraft waited for, the nearest along the route first, then by id; empty when it waits for none.</summary>
        public required IReadOnlyList<string> Blockers { get; init; }

        /// <summary>The one aircraft waited for has a route to drive; false when there is not exactly one.</summary>
        public required bool BlockerHasRoute { get; init; }

        /// <summary>The reason by id, for the developer.</summary>
        public required string Logged { get; init; }

        /// <summary>Why nothing the controller does ends the wait, for the developer; null for a wait that ends.</summary>
        public required string? NeverEnds { get; init; }
    }

    /// <summary>
    /// Stand by for a held push whose reserved alley the first choice enters. It is never remembered: a reservation may be gone at the
    /// next look.
    /// </summary>
    public sealed record Reserved : TaxiChoice;

    /// <summary>
    /// The standby last decided for this very request while it is not due to be judged again, else a new choice, remembered when it is a
    /// standby.
    /// </summary>
    /// <param name="question">What to choose from.</param>
    /// <param name="firstAskedAtSeconds">When the request was first made: another time is another request.</param>
    /// <param name="memory">What is remembered of the asker.</param>
    /// <returns>The choice.</returns>
    public static TaxiChoice ForRequest(TaxiQuestion question, double firstAskedAtSeconds, AircraftMemory memory)
    {
        double nowSeconds = question.Traffic.NowSeconds;
        if (
            (memory.HeldTaxi is { } held)
            && (held.FirstAskedAtSeconds == firstAskedAtSeconds)
            && (held.Goal == question.Goal)
            && (nowSeconds < held.JudgedAtSeconds + HeldRecheckSeconds)
        )
        {
            return held.Standby;
        }

        TaxiChoice choice = Of(question);
        memory.HeldTaxi = (choice is Standby standby) ? new RememberedStandby(firstAskedAtSeconds, question.Goal, nowSeconds, standby) : null;
        return choice;
    }

    /// <summary>
    /// The first choice, the host router's route in words, when it has nothing to drive or no traffic blocks it; else a clear reroute
    /// within the bounds; else a standby. When the traffic waits, through any chain, on the asker, what breaks that circle.
    /// </summary>
    /// <param name="question">What to choose from.</param>
    /// <returns>The choice.</returns>
    public static TaxiChoice Of(TaxiQuestion question)
    {
        if (Worded(question, new HashSet<(int From, int To)>(), betweenEndsOf: null) is not { } first)
        {
            return NoRouteInWords(question.Goal);
        }

        if (first.Route.Legs.Count == 0)
        {
            return new Issue(first, "");
        }

        return question.EntersReservedAlley(first)
            ? new Reserved()
            : AgainstTraffic(new RouteCheck(question, RouteConflicts.TrafficFor(question.Traffic, question.Asker, question.IssuedTo)), first);
    }

    /// <summary>
    /// The aircraft that one is held up by, by itself or as told, and those an order of its waits for unless it rolls. A rolling one drives
    /// on: a GIVEWAY makes it hold only when it takes effect, and a BEHIND lets only its own command wait. None for an aircraft the picture
    /// does not hold.
    /// </summary>
    /// <param name="traffic">The traffic.</param>
    /// <param name="aircraftId">The id of the aircraft that yields.</param>
    /// <returns>The ids of the others; one may come twice.</returns>
    private static IEnumerable<string> YieldsOf(TrafficPicture traffic, string aircraftId) =>
        (traffic.Aircraft.FirstOrDefault(other => string.Equals(other.Id, aircraftId, StringComparison.Ordinal)) is { } aircraft)
            ? aircraft
                .HeldUpBy.Select(held => held.By)
                .Concat(aircraft.Rolling ? [] : aircraft.Told.Select(order => order.WaitsForAircraft).OfType<string>())
            : [];

    private static TaxiChoice AgainstTraffic(RouteCheck check, WordedRoute first)
    {
        IReadOnlyList<RouteConflict> blockers = check.BlockersOf(first);
        if (blockers.Count == 0)
        {
            return new Issue(first, "");
        }

        WordedRoute? reroute = Reroute(check, first, blockers);
        if ((reroute is not null) && IsWithinBounds(check.Question.Asker, first, reroute))
        {
            return new Issue(reroute, ClearOf(blockers));
        }

        Standby standby = StandbyFor(check, blockers);
        if (!ReachesTheAsker(check.Question, standby.Blockers))
        {
            return standby;
        }

        return (BreakCircle(check, first, reroute, blockers) is { } issue)
            ? issue
            : standby with
            {
                NeverEnds = $"Taxi request held in a circle of waits: {standby.Logged}",
            };
    }

    private static WordedRoute? Worded(TaxiQuestion question, IReadOnlySet<(int From, int To)> forbidden, int? betweenEndsOf) =>
        (question.Routes.Find(new RouteQuery(question.Asker.Id, question.Goal, forbidden, betweenEndsOf)) is { } found)
            ? question.Routes.Word(found)
            : null;

    private static Standby NoRouteInWords(TaxiGoal goal)
    {
        string logged = $"no taxi route in words to {goal.RunwayEnd ?? $"@{goal.Stand}"}";
        return new Standby
        {
            Cause = StandbyCause.NoRoute,
            Blockers = [],
            BlockerHasRoute = false,
            Logged = logged,
            NeverEnds = $"Taxi request has {logged}",
        };
    }

    private static Standby StandbyFor(RouteCheck check, IReadOnlyList<RouteConflict> blockers) =>
        new()
        {
            Cause = (blockers.Count == 1) ? StandbyCause.TrafficOnRoute : StandbyCause.SeveralOnRoute,
            Blockers = [.. blockers.Select(blocker => blocker.AircraftId)],
            BlockerHasRoute = (blockers.Count == 1) && check.RoutesOf(blockers[0].AircraftId).Any(),
            Logged = string.Join(
                ", ",
                blockers.Select(blocker =>
                    $"{blocker.AircraftId} {((blocker.Kind == RouteConflictKind.HeadOn) ? "head-on" : "stopped")} on the route"
                )
            ),
            NeverEnds = null,
        };

    /// <summary>
    /// The answer when a blocker waits on the asker, so that standing by would never end: the reroute whatever it costs and however it
    /// starts; else the first choice, when every blocker only stands in the way, was not left there by a tug, asks for no taxi that
    /// could be answered first, and itself waits through some chain on the asker; else null, a circle nothing breaks.
    /// </summary>
    private static Issue? BreakCircle(RouteCheck check, WordedRoute first, WordedRoute? reroute, IReadOnlyList<RouteConflict> blockers)
    {
        if (reroute is not null)
        {
            return new Issue(reroute, $"{ClearOf(blockers)}; circle of waits");
        }

        return blockers.All(blocker => StandsIdle(check.Question, blocker)) ? new Issue(first, "") : null;
    }

    private static bool StandsIdle(TaxiQuestion question, RouteConflict blocker)
    {
        AircraftPicture aircraft = question.Traffic.AircraftOf(blocker.AircraftId);
        return (blocker.Kind == RouteConflictKind.Occupied)
            && !RouteConflicts.IsPushed(aircraft)
            && (aircraft.Ask is not { Kind: AskKind.TaxiOut or AskKind.TaxiIn })
            && ReachesTheAsker(question, [aircraft.Id]);
    }

    private static bool ReachesTheAsker(TaxiQuestion question, IReadOnlyList<string> waitsOn) =>
        question.Waits.Reach(waitsOn.ToHashSet(StringComparer.Ordinal), id => YieldsOf(question.Traffic, id)).Contains(question.Asker.Id);

    private static string ClearOf(IReadOnlyList<RouteConflict> blockers) =>
        $"rerouted clear of {string.Join(", ", blockers.Select(blocker => blocker.AircraftId))}";

    /// <summary>
    /// The cheapest route between the ends of the first choice that never drives against a head-on blocker's route nor over the leg a
    /// stopped one stands on, in words, whatever it costs; null when there is none, or it may not be issued.
    /// </summary>
    private static WordedRoute? Reroute(RouteCheck check, WordedRoute first, IReadOnlyList<RouteConflict> blockers) =>
        ((Worded(check.Question, ForbiddenMoves(check, first, blockers), first.Ticket) is { } reroute) && IsIssuable(check, first, reroute))
            ? reroute
            : null;

    private static HashSet<(int From, int To)> ForbiddenMoves(RouteCheck check, WordedRoute first, IReadOnlyList<RouteConflict> blockers)
    {
        var forbidden = new HashSet<(int From, int To)>();
        foreach (RouteConflict blocker in blockers)
        {
            if (blocker.Kind == RouteConflictKind.Occupied)
            {
                RouteLeg under = first.Route.Legs[blocker.Leg];
                forbidden.Add((under.From, under.To));
                forbidden.Add((under.To, under.From));
                continue;
            }

            IEnumerable<RouteLeg> ahead = check.RoutesOf(blocker.AircraftId).SelectMany(route => route.Legs.Skip(route.LegsDriven));
            forbidden.UnionWith(ahead.Select(leg => (leg.To, leg.From)));
        }

        return forbidden;
    }

    /// <summary>
    /// Whether the reroute has something to drive, keeps to the field's taxi flow, meets no blocker of its own and enters no reserved
    /// alley. The host's router relaxes the flow when the forbidden moves leave it nothing else.
    /// </summary>
    private static bool IsIssuable(RouteCheck check, WordedRoute first, WordedRoute reroute) =>
        (reroute.Route.Legs.Count > 0)
        && !reroute.AgainstTheFlow
        && reroute.AvoidedTaxiways.All(name => first.AvoidedTaxiways.Contains(name, StringComparer.OrdinalIgnoreCase))
        && (check.BlockersOf(reroute).Count == 0)
        && !check.Question.EntersReservedAlley(reroute);

    private static bool IsWithinBounds(AircraftPicture asker, WordedRoute first, WordedRoute reroute) =>
        !RerouteBounds.CostsTooMuchLonger(RouteConflicts.TaxiSeconds(asker, first.Route), RouteConflicts.TaxiSeconds(asker, reroute.Route))
        && ((asker.Place.Kind == PlaceKind.Stand) || !TurnsAbout(asker, reroute));

    private static bool TurnsAbout(AircraftPicture asker, WordedRoute reroute)
    {
        FieldDirection facing = asker.Facing ?? throw new ArgumentException($"{asker.Id} asks to taxi and has no facing; give it", nameof(asker));
        FieldDirection leavesToward =
            reroute.LeavesToward
            ?? throw new ArgumentException($"Route ticket {reroute.Ticket} has legs and no direction it sets out in; give it", nameof(reroute));
        return RerouteBounds.TurnsAbout(facing, leavesToward);
    }

    /// <summary>One request's route check: the traffic every route of the asker's is compared with.</summary>
    private sealed record RouteCheck(TaxiQuestion Question, IReadOnlyList<RouteTraffic> Traffic)
    {
        /// <summary>The conflicts that keep a route from being issued: a head-on, or a stopped aircraft in its way.</summary>
        public IReadOnlyList<RouteConflict> BlockersOf(WordedRoute route) =>
            [
                .. RouteConflicts
                    .Find(Question.Asker, route.Route, Traffic, Question.Traffic.ReactionSeconds)
                    .Where(conflict => conflict.Kind is RouteConflictKind.HeadOn or RouteConflictKind.Occupied),
            ];

        /// <summary>The routes the aircraft with that id has ahead of it.</summary>
        public IEnumerable<FieldRoute> RoutesOf(string aircraftId) =>
            Traffic
                .Where(entry => string.Equals(entry.Aircraft.Id, aircraftId, StringComparison.Ordinal))
                .Select(entry => entry.Route)
                .OfType<FieldRoute>();
    }
}
