using Yaat.ControllerAi.Waits;
using Yaat.Sim.ControllerAi.Host;
using Yaat.Sim.ControllerAi.Rules;
using Yaat.Sim.Data.Airport;

namespace Yaat.Sim.ControllerAi;

/// <summary>
/// What one held entry of the queue reserves on this tick: the asking aircraft, the stand it waits to push off, that stand's
/// layout and node (its ramp area), the stand's alley (null for a stand with no lead-out lane, which is compared by distance
/// instead, <see cref="PushOffStandRule.RampAreaRadiusFt"/>), and the callsigns its push waits on directly. What the push
/// reaches beyond them is read from the wait graph and the tick's snapshot at each hold decision, never kept here.
/// </summary>
public sealed record GroundReservation
{
    /// <summary>The asking aircraft, whose push is held.</summary>
    public required AircraftState Holder { get; init; }

    /// <summary>The stand it waits to push off: the layout node's own name.</summary>
    public required string Stand { get; init; }

    /// <summary>The stand's layout node, whose ramp area is reserved.</summary>
    public required GroundNode StandNode { get; init; }

    /// <summary>The ground layout the stand is on.</summary>
    public required AirportGroundLayout Layout { get; init; }

    /// <summary>The ids of the stand's alley nodes, or null for a stand with no lead-out lane.</summary>
    public required IReadOnlySet<int>? Alley { get; init; }

    /// <summary>
    /// The callsigns the push waits on directly, in a set of the reservation's own: its wait edges, and on a ramp or alley hold
    /// also the target blockers its last target pass found, which it waits on again once the ramp is free.
    /// </summary>
    public required IReadOnlySet<string> WaitsOn { get; init; }

    /// <summary>The core's row of this reservation, which judges what it holds.</summary>
    internal Reservation Row =>
        new(Holder.Callsign, Stand, FieldFrame.Of(Layout).Project(StandNode.Position), PictureBuilder.FieldIdOf(Layout))
        {
            Alley = Alley,
            RadiusFt = PushOffStandRule.RampAreaRadiusFt,
            WaitsOn = WaitsOn,
        };

    /// <summary>
    /// Whether the reservation holds <paramref name="aircraft"/> at this hold decision (<see cref="Reservation.CanHold"/>), on the edges
    /// of <paramref name="waits"/> as they stand now and each reached aircraft's physical yield in <paramref name="snapshot"/>
    /// (<see cref="GroundWaitGraph.Reach"/>).
    /// </summary>
    public bool CanHold(AircraftState aircraft, GroundWaitGraph waits, IReadOnlyList<AircraftState> snapshot) =>
        Row.CanHold(PictureBuilder.SurfaceRowOf(aircraft, Layout), waits.Core, callsign => GroundWaitGraph.YieldTargetsOf(callsign, snapshot));

    /// <summary>Whether <paramref name="route"/> enters the reserved alley (<see cref="Reservation.EntersAlley"/>).</summary>
    public bool RouteEntersAlley(TaxiRoute route) => Row.EntersAlley(RouteRows.NotDriven(route, Layout).Legs);
}

/// <summary>
/// The reservations made so far on this tick, in queue order: a held push reserves what it waits for, and the pushback answers
/// are decided before the walk serves any entry, so every later pushback entry and every taxi request a reservation can hold
/// (<see cref="TakenBy"/>) sees the reservation, wherever it stands in the queue, and is held when it would take or delay that
/// resource. Built afresh each tick with the rule scope, never stored.
/// </summary>
public sealed class GroundReservations
{
    private readonly List<GroundReservation> _held = [];

    /// <summary>The core's list, which judges which reservation is taken; each row keeps the record it was made from.</summary>
    private readonly Reservations _rows = new();

    private readonly Dictionary<Reservation, GroundReservation> _madeFrom = new(ReferenceEqualityComparer.Instance);

    /// <summary>The reservations made so far this tick, earliest entry first.</summary>
    public IReadOnlyList<GroundReservation> Held => _held;

    /// <summary>Records <paramref name="reservation"/> for the hold decisions made after it on this tick.</summary>
    public void Reserve(GroundReservation reservation)
    {
        Reservation row = reservation.Row;
        _held.Add(reservation);
        _rows.Add(row);
        _madeFrom.Add(row, reservation);
    }

    /// <summary>
    /// The first reservation on <paramref name="layout"/> that can hold <paramref name="aircraft"/> and whose alley the route it
    /// would taxi enters; null when none does (<see cref="Reservations.TakenBy"/>). Each reservation decides on
    /// <paramref name="waits"/> and <paramref name="snapshot"/> as they stand now. A null route (no route found) is held by none.
    /// </summary>
    public GroundReservation? TakenBy(
        AircraftState aircraft,
        AirportGroundLayout layout,
        GroundWaitGraph waits,
        IReadOnlyList<AircraftState> snapshot,
        Func<TaxiRoute?> wouldTaxi
    )
    {
        if (_held.Count == 0)
        {
            return null;
        }

        Reservation? taken = _rows.TakenBy(
            PictureBuilder.SurfaceRowOf(aircraft, layout),
            waits.Core,
            callsign => GroundWaitGraph.YieldTargetsOf(callsign, snapshot),
            () => (wouldTaxi() is { } route) ? RouteRows.NotDriven(route, layout) : null
        );
        return (taken is null) ? null : _madeFrom[taken];
    }
}

/// <summary>
/// The wait edges of every hold AI Ground makes, waiter to the aircraft it waits on, kept tick to tick by the brain: a push held
/// for a resource waits on its target blockers, same-ramp pushers or inbound alley taxiers; a push held by a ramp reservation,
/// and a taxi request held by an alley reservation, wait on the reservation's holder; a push waiting silently behind an earlier
/// asker still inside its think time waits on that asker. Each waiter's edges belong to the rule that wrote them, and only that
/// rule clears them (its request answered, withdrawn, no longer held or no longer applying), so no rule's pass hides another's
/// waits. Every hold decision of a reservation reads the graph as it stands, with each aircraft's physical yield as the tick's
/// snapshot shows it (implicit edges: <see cref="AircraftGroundOps.AutoYieldTarget"/>, a give-way hold's
/// <see cref="HoldDirective.YieldTarget"/> and a deferred order's <see cref="DeferredDispatch.GiveWayTarget"/>), to find each aircraft its push
/// reaches through any chain of waits (<see cref="Reach"/>), and never holds one of them, so no hold closes a cycle of waits.
/// Brain memory: never snapshotted, cleared on reset.
/// </summary>
public sealed class GroundWaitGraph
{
    private readonly WaitGraph _graph = new();

    /// <summary>The core's graph, which holds the edges.</summary>
    internal WaitGraph Core => _graph;

    /// <inheritdoc cref="WaitGraph.Set(string, string, IReadOnlySet{string})"/>
    public void Set(string owner, string waiter, IReadOnlySet<string> waitsOn) => _graph.Set(owner, waiter, waitsOn);

    /// <inheritdoc cref="WaitGraph.Set(string, string, string)"/>
    public void Set(string owner, string waiter, string holder) => _graph.Set(owner, waiter, holder);

    /// <inheritdoc cref="WaitGraph.Clear"/>
    public void Clear(string owner, string waiter) => _graph.Clear(owner, waiter);

    /// <inheritdoc cref="WaitGraph.KeepOwned"/>
    public void KeepOwned(string owner, IReadOnlySet<string> stillItsOwn) => _graph.KeepOwned(owner, stillItsOwn);

    /// <inheritdoc cref="WaitGraph.KeepOnly"/>
    public void KeepOnly(IReadOnlySet<string> present) => _graph.KeepOnly(present);

    /// <inheritdoc cref="WaitGraph.WaitsOf"/>
    public IEnumerable<string> WaitsOf(string waiter) => _graph.WaitsOf(waiter);

    /// <summary>Forgets every edge: a snapshot restore resets the brain.</summary>
    public void Reset() => _graph.Reset();

    /// <summary>
    /// Every aircraft reached from <paramref name="direct"/> through any chain of waits, <paramref name="direct"/> included: the
    /// recorded edges, and each reached aircraft's yields as <paramref name="snapshot"/> shows them: an aircraft the ground conflict
    /// detector holds for another (<see cref="AircraftGroundOps.AutoYieldTarget"/>) or one ordered to give way to another
    /// (<see cref="HoldDirective.YieldTarget"/>, <see cref="DeferredDispatch.GiveWayTarget"/>) waits on it
    /// (<see cref="WaitGraph.Reach"/>).
    /// </summary>
    public HashSet<string> Reach(IReadOnlySet<string> direct, IReadOnlyList<AircraftState> snapshot) =>
        _graph.Reach(direct, callsign => YieldTargetsOf(callsign, snapshot));

    /// <summary>
    /// The callsigns <paramref name="callsign"/> yields to as <paramref name="snapshot"/> shows it: the ground conflict detector's
    /// yield, its give-way hold's target, then each deferred order's, in that order.
    /// </summary>
    internal static IEnumerable<string> YieldTargetsOf(string callsign, IReadOnlyList<AircraftState> snapshot)
    {
        AircraftState? aircraft = snapshot.FirstOrDefault(other => string.Equals(other.Callsign, callsign, StringComparison.Ordinal));
        if (aircraft is null)
        {
            return [];
        }

        return new[] { aircraft.Ground.AutoYieldTarget, aircraft.Ground.Hold?.YieldTarget }
            .Concat(aircraft.DeferredDispatches.Select(deferral => deferral.GiveWayTarget))
            .Where(target => !string.IsNullOrEmpty(target))
            .Select(target => target!);
    }
}
