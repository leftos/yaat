using Yaat.Sim.ControllerAi.Rules;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Phases.Ground;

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

    /// <summary>
    /// Whether the reservation holds <paramref name="aircraft"/> at this hold decision: never the holder itself, never an aircraft
    /// its push reaches from its direct waits through any chain of waits as they stand now, the edges of <paramref name="waits"/>
    /// and each reached aircraft's physical yield in <paramref name="snapshot"/> (<see cref="GroundWaitGraph.Reach"/>; holding
    /// that one would close a cycle of waits), and never an aircraft already standing inside the reserved alley and not parked,
    /// whose leaving frees the alley.
    /// </summary>
    public bool CanHold(AircraftState aircraft, GroundWaitGraph waits, IReadOnlyList<AircraftState> snapshot) =>
        !ReferenceEquals(aircraft, Holder) && !waits.Reach(WaitsOn, snapshot).Contains(aircraft.Callsign) && !StandsInAlleyUnparked(aircraft);

    private bool StandsInAlleyUnparked(AircraftState aircraft) =>
        (aircraft.Phases?.CurrentPhase is not AtParkingPhase) && (Layout.FindNearestNode(aircraft.Position) is { } node) && InAlley(node);

    /// <summary>Whether <paramref name="node"/> is in the reserved alley (with no alley, within the ramp-area radius of the stand).</summary>
    private bool InAlley(GroundNode node) =>
        (Alley is null)
            ? (GeoMath.DistanceNm(StandNode.Position, node.Position) * GeoMath.FeetPerNm <= PushOffStandRule.RampAreaRadiusFt)
            : Alley.Contains(node.Id);

    /// <summary>
    /// Whether <paramref name="route"/> reaches a node of the reserved alley anywhere along it (with no alley, a node within
    /// <see cref="PushOffStandRule.RampAreaRadiusFt"/> of the stand).
    /// </summary>
    public bool RouteEntersAlley(TaxiRoute route)
    {
        foreach (TaxiRouteSegment segment in route.Segments)
        {
            if (InAlley(segment.Edge.ToNode))
            {
                return true;
            }
        }

        return false;
    }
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

    /// <summary>The reservations made so far this tick, earliest entry first.</summary>
    public IReadOnlyList<GroundReservation> Held => _held;

    /// <summary>Records <paramref name="reservation"/> for the hold decisions made after it on this tick.</summary>
    public void Reserve(GroundReservation reservation) => _held.Add(reservation);

    /// <summary>
    /// The first reservation on <paramref name="layout"/> that can hold <paramref name="aircraft"/> and whose alley the route it
    /// would taxi enters; null when none does. No reservation holds a taxi request whose base tier, before any age promotion, is
    /// the most urgent (a tail still inside a runway, <see cref="GroundRequestQueue.TaxiTier"/>), nor an arrival stopped on its
    /// runway exit (<see cref="GroundRequestQueue.HeldOnTheRunwayExit"/>); an age-promoted request is judged on its base tier.
    /// Each reservation decides on <paramref name="waits"/> and <paramref name="snapshot"/> as they stand now. The route is built
    /// only when such a reservation exists, and a null route (no route found) is held by none.
    /// </summary>
    public GroundReservation? TakenBy(
        AircraftState aircraft,
        AirportGroundLayout layout,
        GroundWaitGraph waits,
        IReadOnlyList<AircraftState> snapshot,
        Func<TaxiRoute?> wouldTaxi
    )
    {
        if (NeverHeld(aircraft, layout))
        {
            return null;
        }

        List<GroundReservation> candidates =
        [
            .. _held.Where(held => ReferenceEquals(held.Layout, layout) && held.CanHold(aircraft, waits, snapshot)),
        ];
        if ((candidates.Count == 0) || (wouldTaxi() is not { } route))
        {
            return null;
        }

        return candidates.FirstOrDefault(held => held.RouteEntersAlley(route));
    }

    /// <summary>The base tier of a taxi request whose tail is still inside a runway: never held by a reservation.</summary>
    private const int TailInsideARunwayTier = 1;

    private static bool NeverHeld(AircraftState aircraft, AirportGroundLayout layout) =>
        (GroundRequestQueue.TaxiTier(aircraft, layout) == TailInsideARunwayTier) || GroundRequestQueue.HeldOnTheRunwayExit(aircraft);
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
    private readonly Dictionary<string, WaitEdges> _edges = new(StringComparer.Ordinal);

    /// <summary>
    /// Records what <paramref name="waiter"/> waits on now, written by the rule named <paramref name="owner"/>: the edges replace
    /// the waiter's earlier ones (an aircraft has one request, so one rule waits for it); an empty set clears the owner's edges.
    /// The graph keeps a copy of <paramref name="waitsOn"/>, so a later change to the caller's set never changes the edges.
    /// </summary>
    public void Set(string owner, string waiter, IReadOnlySet<string> waitsOn)
    {
        if (waitsOn.Count == 0)
        {
            Clear(owner, waiter);
            return;
        }

        _edges[waiter] = new WaitEdges(owner, new HashSet<string>(waitsOn, StringComparer.Ordinal));
    }

    /// <summary>
    /// Records that <paramref name="waiter"/> waits on <paramref name="holder"/> alone, written by the rule named
    /// <paramref name="owner"/>.
    /// </summary>
    public void Set(string owner, string waiter, string holder) => Set(owner, waiter, new HashSet<string>(StringComparer.Ordinal) { holder });

    /// <summary>
    /// Clears <paramref name="waiter"/>'s edges when the rule named <paramref name="owner"/> wrote them: its request is answered,
    /// withdrawn or no longer held. Edges another rule wrote stay.
    /// </summary>
    public void Clear(string owner, string waiter)
    {
        if (_edges.TryGetValue(waiter, out WaitEdges? edges) && string.Equals(edges.Owner, owner, StringComparison.Ordinal))
        {
            _edges.Remove(waiter);
        }
    }

    /// <summary>
    /// Clears the edges the rule named <paramref name="owner"/> wrote for every waiter not in <paramref name="stillItsOwn"/>: its
    /// request no longer applies, or it left the position's jurisdiction.
    /// </summary>
    public void KeepOwned(string owner, IReadOnlySet<string> stillItsOwn)
    {
        List<string> dropped = [.. _edges.Where(kv => IsOwnedBy(kv.Value, owner) && !stillItsOwn.Contains(kv.Key)).Select(kv => kv.Key)];
        foreach (string waiter in dropped)
        {
            _edges.Remove(waiter);
        }
    }

    private static bool IsOwnedBy(WaitEdges edges, string owner) => string.Equals(edges.Owner, owner, StringComparison.Ordinal);

    /// <summary>Drops the edges of every waiter not in <paramref name="present"/> (an aircraft that left the world).</summary>
    public void KeepOnly(IReadOnlySet<string> present)
    {
        foreach (string gone in _edges.Keys.Where(waiter => !present.Contains(waiter)).ToList())
        {
            _edges.Remove(gone);
        }
    }

    /// <summary>Forgets every edge: a snapshot restore resets the brain.</summary>
    public void Reset() => _edges.Clear();

    /// <summary>
    /// Every aircraft reached from <paramref name="direct"/> through any chain of waits, <paramref name="direct"/> included: the
    /// recorded edges, and each reached aircraft's yields as <paramref name="snapshot"/> shows them: an aircraft the ground conflict
    /// detector holds for another (<see cref="AircraftGroundOps.AutoYieldTarget"/>) or one ordered to give way to another
    /// (<see cref="HoldDirective.YieldTarget"/>, <see cref="DeferredDispatch.GiveWayTarget"/>) waits on it.
    /// Walked breadth first in ordinal callsign order with a visited set, so the set is the same on every run and a cycle ends
    /// the walk.
    /// </summary>
    public HashSet<string> Reach(IReadOnlySet<string> direct, IReadOnlyList<AircraftState> snapshot)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var pending = new Queue<string>(direct.Order(StringComparer.Ordinal));
        while (pending.TryDequeue(out string? next))
        {
            if (!seen.Add(next))
            {
                continue;
            }

            foreach (string callsign in WaitsOf(next, snapshot).Where(callsign => !seen.Contains(callsign)).Order(StringComparer.Ordinal))
            {
                pending.Enqueue(callsign);
            }
        }

        return seen;
    }

    /// <summary>
    /// What <paramref name="waiter"/> waits on now: its recorded edges, and the aircraft it yields to in
    /// <paramref name="snapshot"/>.
    /// </summary>
    private IEnumerable<string> WaitsOf(string waiter, IReadOnlyList<AircraftState> snapshot)
    {
        if (_edges.TryGetValue(waiter, out WaitEdges? edges))
        {
            foreach (string callsign in edges.WaitsOn)
            {
                yield return callsign;
            }
        }

        foreach (string yieldsTo in YieldTargetsOf(waiter, snapshot))
        {
            yield return yieldsTo;
        }
    }

    /// <summary>
    /// The callsigns <paramref name="callsign"/> yields to as <paramref name="snapshot"/> shows it: the ground conflict detector's
    /// yield, its give-way hold's target, then each deferred order's, in that order.
    /// </summary>
    private static IEnumerable<string> YieldTargetsOf(string callsign, IReadOnlyList<AircraftState> snapshot)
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

    /// <summary>One waiter's edges: the rule that wrote them and the callsigns it waits on.</summary>
    private sealed record WaitEdges(string Owner, IReadOnlySet<string> WaitsOn);
}
