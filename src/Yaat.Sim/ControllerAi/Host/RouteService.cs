using Microsoft.Extensions.Logging;
using Yaat.ControllerAi.Picture;
using Yaat.ControllerAi.Routes;
using Yaat.ControllerAi.Services;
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

        TaxiRoute? route =
            (earlier is null) ? TaxiInstruction.PreviewAuto(scope, aircraft, layout, to) : BetweenTheEndsOf(earlier, query.ForbiddenMoves);
        if (route is null)
        {
            return null;
        }

        FieldRoute found = RouteRows.CandidateOf(route, aircraft.Position, layout);
        return new RouteInMind(
            TicketFor(new TicketedRoute(aircraft, layout, new PlannedTaxi(route, to), found) { IsRoutersOwn = earlier is null }),
            found
        );
    }

    public WordedRoute? Word(RouteInMind route)
    {
        TicketedRoute asked = Given(route.Ticket);
        if (!ReferenceEquals(route.Route, asked.Route))
        {
            throw new ArgumentException($"Route ticket {route.Ticket} was given with another route than this one", nameof(route));
        }

        (AircraftState aircraft, AirportGroundLayout layout, PlannedTaxi planned, FieldRoute inMind) = asked;
        if (TaxiInstruction.For(scope, aircraft, layout, planned) is not { } worded)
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
            Ticket = TicketFor(new TicketedRoute(aircraft, layout, planned with { Route = resolved }, said) { Canonical = worded.Canonical }),
            Taxiways = worded.Taxiways,
            Route = said,
            AgainstTheFlow = IsAgainstTheFlow(asked, resolved),
            AvoidedTaxiways = AvoidedOn(layout, resolved),
            LeavesToward = (resolved.Segments is [var first, ..]) ? PictureBuilder.DirectionOf(new TrueHeading(first.Edge.DepartureBearing)) : null,
        };
    }

    /// <summary>The taxi route a ticket was given for.</summary>
    /// <param name="ticket">A ticket of this service.</param>
    /// <returns>The route.</returns>
    /// <exception cref="ArgumentException">This service gave no such ticket.</exception>
    internal TaxiRoute RouteOf(int ticket) => Given(ticket).Planned.Route;

    /// <summary>The command whose words give the route a ticket was given for.</summary>
    /// <param name="ticket">A ticket of a route in words (<see cref="Word"/>) of this service.</param>
    /// <returns>The command.</returns>
    /// <exception cref="ArgumentException">This service gave no such ticket, or gave it for a route not in words.</exception>
    internal string CanonicalOf(int ticket) =>
        Given(ticket).Canonical ?? throw new ArgumentException($"Route ticket {ticket} is of a route not put into words", nameof(ticket));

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
    /// when there is none. Between the ends of a route with nothing to drive lies that route itself.
    /// </summary>
    private static TaxiRoute? BetweenTheEndsOf(TicketedRoute earlier, IReadOnlySet<(int From, int To)> forbidden)
    {
        TaxiRoute route = earlier.Planned.Route;
        if (route.Segments.Count == 0)
        {
            return route;
        }

        var request = new NearestGoalRequest(new HashSet<int> { route.Segments[^1].ToNodeId }, null, null, forbidden);
        int from = route.Segments[0].FromNodeId;
        return TaxiPathfinder.FindRouteToNearestGoal(earlier.Layout, from, earlier.Category, earlier.WakeClass, request)?.Route;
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
        /// <summary>The router's route from where the aircraft stands, as it was found: neither a reroute nor what words give.</summary>
        public bool IsRoutersOwn { get; init; }

        /// <summary>The command whose words give the route; null for a route not put into words.</summary>
        public string? Canonical { get; init; }

        public AircraftCategory Category => AircraftCategorization.Categorize(Aircraft.AircraftType);

        public WakeTurbulenceData.WakeClass WakeClass => WakeTurbulenceData.WakeClassForType(Aircraft.AircraftType, Category);
    }
}

internal static partial class RouteServiceLog
{
    [LoggerMessage(
        Level = LogLevel.Debug,
        Message = "{Callsign}: the route of {Canonical} is {WordedFt:F0} ft, the router's {RouterFt:F0} ft: over the reroute cost bound"
    )]
    internal static partial void WordsTakeALongerRoute(this ILogger logger, string callsign, string canonical, double wordedFt, double routerFt);
}
