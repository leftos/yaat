using Microsoft.Extensions.Logging;
using Yaat.ControllerAi.Picture;
using Yaat.ControllerAi.Routes;
using Yaat.ControllerAi.Services;
using Yaat.Sim.ControllerAi.Knowledge;
using Yaat.Sim.ControllerAi.Rules;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Data.Airport.Pathfinding;

namespace Yaat.Sim.ControllerAi.Host;

/// <summary>
/// The core's route search on one tick, over the router and the wording of <see cref="TaxiInstruction"/>. It keeps the routes it gave
/// tickets to, so it is made for a tick and dropped after it.
/// </summary>
/// <param name="scope">The rule evaluation it answers for.</param>
internal sealed class RouteService(AiRuleScope scope) : IRouteSearch
{
    private static readonly ILogger Log = SimLog.CreateLogger("RouteService");

    /// <summary>One count for every service, so a ticket from another tick or another service is never one given here.</summary>
    private static int _lastTicket;

    /// <summary>The routes given out, by ticket.</summary>
    private readonly Dictionary<int, TicketedRoute> _given = [];

    public RouteInMind? Find(RouteQuery query)
    {
        TaxiDestination to = DestinationOf(query);
        TicketedRoute? earlier = EarlierOf(query, to);
        AircraftState? aircraft = scope.Tick.Snapshot.FirstOrDefault(other =>
            string.Equals(other.Callsign, query.AircraftId, StringComparison.Ordinal)
        );
        if ((aircraft is null) || (scope.Tick.LayoutFor(aircraft) is not { } layout))
        {
            return null;
        }

        (TaxiRoute? route, bool keepsOff) =
            (earlier is null)
                ? (TaxiFlow.FirstChoice(scope, aircraft, layout, TaxiInstruction.PreviewAuto(scope, aircraft, layout, to)), false)
                : Rerouted(earlier, query.ForbiddenMoves);
        if (route is null)
        {
            return null;
        }

        FieldRoute found = RouteRows.CandidateOf(route, aircraft.Position, layout);
        var given = new TicketedRoute(aircraft, layout, new PlannedTaxi(route, to), found)
        {
            IsRoutersOwn = earlier is null,
            KeepsOffTheRunways = keepsOff,
        };
        return new RouteInMind(TicketFor(given), found);
    }

    public WordedRoute? Word(RouteInMind route)
    {
        TicketedRoute asked = Given(route.Ticket);
        if (!ReferenceEquals(route.Route, asked.Route))
        {
            throw new ArgumentException($"Route ticket {route.Ticket} was given with another route than this one", nameof(route));
        }

        (AircraftState aircraft, AirportGroundLayout layout, PlannedTaxi planned, FieldRoute inMind) = asked;
        if ((WordsFor(asked) is not { } plain) || (HoldingShortOfAStretch(asked, plain) is not { } worded))
        {
            return null;
        }

        TaxiRoute resolved = worded.Resolved;
        FieldRoute said = RouteRows.CandidateOf(resolved, aircraft.Position, layout);
        if (asked.IsRoutersOwn && (inMind.Legs.Count > 0) && CostsTooMuchLonger(aircraft, inMind, said))
        {
            Log.WordsTakeALongerRoute(aircraft.Callsign, worded.Canonical, resolved.TotalDistanceFt, planned.Route.TotalDistanceFt);
        }

        return new WordedRoute
        {
            Ticket = TicketFor(new TicketedRoute(aircraft, layout, planned with { Route = resolved }, said)),
            Taxiways = worded.Taxiways,
            Route = said,
            AgainstTheFlow = IsAgainstTheFlow(asked, resolved),
            AvoidedTaxiways = AvoidedOn(layout, resolved),
            LeavesToward = (resolved.Segments is [var first, ..]) ? PictureBuilder.DirectionOf(new TrueHeading(first.Edge.DepartureBearing)) : null,
            HoldShortOf = worded.HoldShortOf,
        };
    }

    /// <summary>Where the route comes to the first stretch it runs that belongs to another position now; null when it runs none.</summary>
    private StretchEntry? BorrowedOn(AirportGroundLayout layout, TaxiRoute route)
    {
        List<BorrowedStretch> borrowed = [.. StretchRows.KnownAt(layout).Where(stretch => StretchRows.IsBorrowed(scope, layout, stretch))];
        return (StretchRows.EntriesOf(layout, route, borrowed) is [var first, ..]) ? first : null;
    }

    /// <summary>
    /// <paramref name="plain"/> with a hold short of the first borrowed stretch its route runs; itself when it runs none. The hold is added
    /// last, so it never changes the route. Null when the command would hold elsewhere: an aircraft is not sent through unasked.
    /// </summary>
    private ExplicitTaxi? HoldingShortOfAStretch(TicketedRoute asked, ExplicitTaxi plain)
    {
        if (BorrowedOn(asked.Layout, plain.Resolved) is not { } entry)
        {
            return plain;
        }

        var wording = new TaxiWording(scope, asked.Aircraft, asked.Layout, asked.Planned);
        ExplicitTaxi? held = TaxiInstruction.HoldingShort(wording, plain, entry.HoldShortOf, entry.HoldNode);
        if (held is null)
        {
            Log.HoldBindsElsewhere(asked.Aircraft.Callsign, plain.Canonical, entry.HoldShortOf, entry.HoldNode, entry.Stretch.Name);
        }

        return held;
    }

    /// <summary>The taxi route a ticket was given for.</summary>
    /// <param name="ticket">A ticket of this service.</param>
    /// <returns>The route.</returns>
    /// <exception cref="ArgumentException">This service gave no such ticket.</exception>
    internal TaxiRoute RouteOf(int ticket) => Given(ticket).Planned.Route;

    /// <summary>
    /// The words for a route given out; null when there are none, and when the route is held off the runways and what the words say drives
    /// onto a runway's bar, since the pilot drives what is said.
    /// </summary>
    private ExplicitTaxi? WordsFor(TicketedRoute asked) =>
        (TaxiInstruction.For(scope, asked.Aircraft, asked.Layout, asked.Planned) is { } worded)
        && !(asked.KeepsOffTheRunways && TaxiFlow.DrivesOntoABar(asked.Layout, worded.Resolved))
            ? worded
            : null;

    /// <summary>
    /// The route between the ends of <paramref name="earlier"/> that makes none of the forbidden moves, and whether it is held off the
    /// runways as <paramref name="earlier"/> was (<see cref="TaxiFlow.KeepsOffTheRunways"/>): then no move onto a runway's bar is made.
    /// </summary>
    private (TaxiRoute? Route, bool KeepsOff) Rerouted(TicketedRoute earlier, IReadOnlySet<(int From, int To)> forbidden)
    {
        if (!TaxiFlow.KeepsOffTheRunways(scope, earlier.Aircraft, earlier.Layout, earlier.Planned.Route))
        {
            return (BetweenTheEndsOf(earlier, forbidden), false);
        }

        HashSet<(int From, int To)> held = [.. forbidden, .. TaxiFlow.MovesOntoABar(earlier.Layout)];
        return (BetweenTheEndsOf(earlier, held), true);
    }

    private bool CostsTooMuchLonger(AircraftState aircraft, FieldRoute routers, FieldRoute said)
    {
        AircraftPicture row = scope.Picture.AircraftOf(aircraft.Callsign);
        return RerouteBounds.CostsTooMuchLonger(RouteConflicts.TaxiSeconds(row, routers), RouteConflicts.TaxiSeconds(row, said));
    }

    private static TaxiDestination DestinationOf(RouteQuery query) =>
        ((query.Goal.RunwayEnd is null) != (query.Goal.Stand is null))
            ? new TaxiDestination(query.Goal.RunwayEnd, query.Goal.Stand)
            : throw new ArgumentException($"{query.AircraftId}: a taxi goes to a runway end or to a stand, exactly one of them", nameof(query));

    /// <summary>The earlier route the query names; null when it names none.</summary>
    private TicketedRoute? EarlierOf(RouteQuery query, TaxiDestination to)
    {
        if (query.BetweenEndsOf is not { } ticket)
        {
            return (query.ForbiddenMoves.Count == 0)
                ? null
                : throw new ArgumentException($"{query.AircraftId}: moves are forbidden only between the ends of an earlier route", nameof(query));
        }

        TicketedRoute earlier = Given(ticket);
        if (!string.Equals(earlier.Aircraft.Callsign, query.AircraftId, StringComparison.Ordinal))
        {
            throw new ArgumentException($"Route ticket {ticket} is {earlier.Aircraft.Callsign}'s, not {query.AircraftId}'s", nameof(query));
        }

        return (earlier.Planned.Destination == to)
            ? earlier
            : throw new ArgumentException($"Route ticket {ticket} goes to {earlier.Planned.Destination.Token}, not to {to.Token}", nameof(query));
    }

    /// <summary>
    /// The cheapest route from the first node of <paramref name="earlier"/> to its last that makes none of the forbidden moves; null
    /// when there is none. Between the ends of a route with nothing to drive lies that route itself. A route that starts off the map is
    /// searched as <see cref="SearchStart"/> says, from the first map node it drives from.
    /// </summary>
    private static TaxiRoute? BetweenTheEndsOf(TicketedRoute earlier, IReadOnlySet<(int From, int To)> forbidden)
    {
        TaxiRoute route = earlier.Planned.Route;
        if (route.Segments.Count == 0)
        {
            return route;
        }

        var request = new NearestGoalRequest(
            new HashSet<int> { route.Segments[^1].ToNodeId },
            null,
            null,
            forbidden,
            NearestGoalRequest.NoCostedStretches
        );
        int from = route.Segments[0].FromNodeId;
        if (earlier.Layout.Nodes.ContainsKey(from))
        {
            return TaxiPathfinder.FindRouteToNearestGoal(earlier.Layout, from, earlier.Category, earlier.WakeClass, request)?.Route;
        }

        return (SearchStart.FirstOnTheMap(earlier.Layout, route) is { } first)
            ? SearchStart.From(earlier.Aircraft, earlier.Layout, route, first).Search(earlier.Aircraft, earlier.Layout, request)
            : null;
    }

    private static bool IsAgainstTheFlow(TicketedRoute asked, TaxiRoute route)
    {
        IReadOnlySet<(int From, int To)> againstTheFlow = OneWayResolver.GetForbiddenMoves(asked.Layout, asked.WakeClass);
        return route.Segments.Exists(segment => againstTheFlow.Contains((segment.FromNodeId, segment.ToNodeId)));
    }

    private List<string> AvoidedOn(AirportGroundLayout layout, TaxiRoute route)
    {
        IReadOnlySet<string> avoided = scope.Tick.NavDb.AirportSidecars.GetAvoidedTaxiways(layout.AirportId);
        return [.. TaxiRouteFormatter.CleanTaxiwaySequence(route).Where(avoided.Contains).Distinct(StringComparer.OrdinalIgnoreCase)];
    }

    private int TicketFor(TicketedRoute route)
    {
        int ticket = Interlocked.Increment(ref _lastTicket);
        _given.Add(ticket, route);
        return ticket;
    }

    private TicketedRoute Given(int ticket) =>
        _given.TryGetValue(ticket, out TicketedRoute? route)
            ? route
            : throw new ArgumentException($"This service gave no route ticket {ticket}; it gave {_given.Count}", nameof(ticket));

    /// <summary>A route given out: whose it is, where it goes, and what the core was handed with its ticket.</summary>
    private sealed record TicketedRoute(AircraftState Aircraft, AirportGroundLayout Layout, PlannedTaxi Planned, FieldRoute Route)
    {
        /// <summary>The first choice from where the aircraft stands, as the router found it: neither a reroute nor what words give.</summary>
        public bool IsRoutersOwn { get; init; }

        /// <summary>A reroute that may drive onto no runway's bar, in its search or in its words.</summary>
        public bool KeepsOffTheRunways { get; init; }

        public AircraftCategory Category => AircraftCategorization.Categorize(Aircraft.AircraftType);

        public WakeTurbulenceData.WakeClass WakeClass => WakeTurbulenceData.WakeClassForType(Aircraft.AircraftType, Category);
    }
}

internal static partial class RouteServiceLog
{
    [LoggerMessage(
        Level = LogLevel.Warning,
        Message = "{Callsign}: {Canonical} HS {Taxiway} does not hold at node {Node}, short of {Stretch}; the taxi is not given"
    )]
    internal static partial void HoldBindsElsewhere(this ILogger logger, string callsign, string canonical, string taxiway, int node, string stretch);

    [LoggerMessage(
        Level = LogLevel.Debug,
        Message = "{Callsign}: the route of {Canonical} is {WordedFt:F0} ft, the router's {RouterFt:F0} ft: over the reroute cost bound"
    )]
    internal static partial void WordsTakeALongerRoute(this ILogger logger, string callsign, string canonical, double wordedFt, double routerFt);
}
