using Yaat.ControllerAi.Picture;

namespace Yaat.ControllerAi.Waits;

/// <summary>
/// What one held push reserves for a tick: the alley out of the stand it waits to push off (for a stand with no alley, the ramp area
/// round it), so that nothing takes it before the push does.
/// </summary>
/// <param name="HolderId">The id of the aircraft whose push is held.</param>
/// <param name="StandName">The name of the stand it waits to push off.</param>
/// <param name="StandPoint">Where that stand is in its field's frame.</param>
/// <param name="FieldId">The field the stand is at, as <see cref="AircraftPicture.FieldId"/> names it.</param>
public sealed record Reservation(string HolderId, string StandName, FieldPoint StandPoint, string FieldId)
{
    /// <summary>The numbers of the alley's nodes; null for a stand with no lead-out lane, which is judged by distance.</summary>
    public required IReadOnlySet<int>? Alley { get; init; }

    /// <summary>The distance from the stand that stands for the alley when it has none, in feet.</summary>
    public required double RadiusFt { get; init; }

    /// <summary>The ids of the aircraft the held push waits on directly.</summary>
    public required IReadOnlySet<string> WaitsOn { get; init; }

    /// <summary>
    /// Whether the reservation holds <paramref name="asker"/>: never the holder itself, never an aircraft the push reaches through any
    /// chain of waits (holding it would close a circle of waits), and never one standing in the alley without being parked, whose
    /// leaving frees the alley.
    /// </summary>
    /// <param name="asker">The aircraft that asks.</param>
    /// <param name="waits">The waits recorded now.</param>
    /// <param name="yieldsOf">The ids an aircraft yields to by itself or was told to wait for.</param>
    /// <returns>True when the asker can be held.</returns>
    public bool CanHold(AircraftPicture asker, WaitGraph waits, Func<string, IEnumerable<string>> yieldsOf) =>
        !string.Equals(asker.Id, HolderId, StringComparison.Ordinal)
        && !waits.Reach(WaitsOn, yieldsOf).Contains(asker.Id)
        && !StandsInAlleyUnparked(asker);

    /// <summary>Whether any leg ends at a node of the alley (with no alley, within <see cref="RadiusFt"/> of the stand).</summary>
    /// <param name="legs">The legs of a route on the stand's field, each with its shape.</param>
    /// <returns>True when the route enters the alley.</returns>
    public bool EntersAlley(IReadOnlyList<RouteLeg> legs) => legs.Any(leg => (Alley is null) ? IsNear(leg.Shape[^1]) : Alley.Contains(leg.To));

    private bool StandsInAlleyUnparked(AircraftPicture asker) =>
        (asker.Place.Kind != PlaceKind.Stand) && (asker.NearestNode.Value is { } node) && InAlley(node);

    private bool InAlley(MapNode node) => (Alley is null) ? IsNear(node.Point) : Alley.Contains(node.Number);

    private bool IsNear(FieldPoint point) => FieldMath.DistanceFt(StandPoint, point) <= RadiusFt;
}

/// <summary>
/// The reservations of one tick, in the order they were made, which is the order of the queue: a request is held by the first one
/// whose alley its route enters. Filled afresh each tick.
/// </summary>
public sealed class Reservations
{
    private readonly List<Reservation> _held = [];

    /// <summary>The reservations, earliest first.</summary>
    public IReadOnlyList<Reservation> Held => _held;

    /// <summary>Adds a reservation behind those already made.</summary>
    /// <param name="reservation">The reservation.</param>
    public void Add(Reservation reservation) => _held.Add(reservation);

    /// <summary>
    /// The first reservation at the asker's field that can hold it (<see cref="Reservation.CanHold"/>) and whose alley the route it
    /// would taxi enters. None holds an aircraft with its tail inside a runway, or an arrival stopped on its runway exit: it has to get
    /// off the runway.
    /// </summary>
    /// <param name="asker">The aircraft that asks to taxi.</param>
    /// <param name="waits">The waits recorded now.</param>
    /// <param name="yieldsOf">The ids an aircraft yields to by itself or was told to wait for.</param>
    /// <param name="wouldTaxi">Finds the route it would taxi, or null when there is none; called only when some reservation can hold it.</param>
    /// <returns>The reservation that holds it; null when none does.</returns>
    public Reservation? TakenBy(AircraftPicture asker, WaitGraph waits, Func<string, IEnumerable<string>> yieldsOf, Func<FieldRoute?> wouldTaxi)
    {
        if (asker.TailInsideRunway || asker.StoppedOnRunwayExit)
        {
            return null;
        }

        List<Reservation> candidates =
        [
            .. _held.Where(held => string.Equals(held.FieldId, asker.FieldId, StringComparison.Ordinal) && held.CanHold(asker, waits, yieldsOf)),
        ];
        if ((candidates.Count == 0) || (wouldTaxi() is not { } route))
        {
            return null;
        }

        return candidates.FirstOrDefault(held => held.EntersAlley(route.Legs));
    }
}
