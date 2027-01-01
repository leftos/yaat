using Yaat.ControllerAi.Picture;

namespace Yaat.ControllerAi.Services;

/// <summary>A route to look for.</summary>
/// <param name="AircraftId">The aircraft to taxi.</param>
/// <param name="Goal">Where it is to taxi.</param>
/// <param name="ForbiddenMoves">
/// The moves the route never makes, each from one place to another by number; empty unless <paramref name="BetweenEndsOf"/> is given.
/// </param>
/// <param name="BetweenEndsOf">
/// The ticket of an earlier route of the aircraft to the same goal, from the same search: the route looked for then runs from where
/// that one starts to where it ends. Null for a route from where the aircraft stands.
/// </param>
public sealed record RouteQuery(string AircraftId, TaxiGoal Goal, IReadOnlySet<(int From, int To)> ForbiddenMoves, int? BetweenEndsOf);

/// <summary>A route the host found. It is not one to issue: only the route its words give is.</summary>
/// <param name="Ticket">The host's number for it, good only with the search that gave it, never given twice and never saved.</param>
/// <param name="Route">The route, none of it driven; no legs when the aircraft already stands where it goes.</param>
public sealed record RouteInMind(int Ticket, FieldRoute Route);

/// <summary>A route as a controller says it, with the route those words give, which may be another than the one put into words.</summary>
public sealed record WordedRoute
{
    /// <summary>
    /// The host's number for the route the words give, good only with the search that gave it, never given twice and never saved.
    /// </summary>
    public required int Ticket { get; init; }

    /// <summary>The taxiways said, in order; empty when the goal alone is said.</summary>
    public required IReadOnlyList<string> Taxiways { get; init; }

    /// <summary>The route the words give, none of it driven; no legs when the aircraft already stands where it goes.</summary>
    public required FieldRoute Route { get; init; }

    /// <summary>It drives a one-way taxiway against its direction.</summary>
    public required bool AgainstTheFlow { get; init; }

    /// <summary>
    /// The taxiways the field avoids that it drives, said or not, each once in the order driven. Names are compared ignoring case.
    /// </summary>
    public required IReadOnlyList<string> AvoidedTaxiways { get; init; }

    /// <summary>The direction it sets out in; null when it has no legs.</summary>
    public required FieldDirection? LeavesToward { get; init; }

    /// <summary>
    /// The taxiway the words tell the aircraft to hold short of, since a stretch past it belongs to another position; null when they tell
    /// it of none.
    /// </summary>
    public required string? HoldShortOf { get; init; }
}

/// <summary>
/// The host's search for taxi routes. It answers for the picture's instant and changes nothing a later answer could differ by: the
/// same question gives the same route, under a ticket of its own.
/// </summary>
public interface IRouteSearch
{
    /// <summary>The host router's route.</summary>
    /// <param name="query">The route to look for.</param>
    /// <returns>The route, or null when the picture has no such aircraft, the host has no map of the field or it finds no route.</returns>
    /// <exception cref="ArgumentException">
    /// The goal is not exactly one of a runway end and a stand; the query forbids moves without naming an earlier route; or the ticket it
    /// names is not one this search gave, is another aircraft's or is of a route to another goal.
    /// </exception>
    RouteInMind? Find(RouteQuery query);

    /// <summary>Puts a route into words.</summary>
    /// <param name="route">A route from <see cref="Find"/> of this search, as it was given.</param>
    /// <returns>The words and the route they give, or null when no taxi instruction names a route that ends where this one does.</returns>
    /// <exception cref="ArgumentException">This search gave no such ticket, or gave it with another route.</exception>
    WordedRoute? Word(RouteInMind route);
}
