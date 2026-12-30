using Yaat.Sim.ControllerAi.Host;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Phases.Ground;
using Yaat.Sim.Pilot;

namespace Yaat.Sim.ControllerAi.Rules;

/// <summary>One taxi request a taxi rule is about to answer: the aircraft, its memo, its open request and the rule's name.</summary>
public readonly record struct TaxiAsk(AircraftState Aircraft, AiAircraftMemo Memo, PilotPendingRequest Request, string Rule);

/// <summary>
/// A taxi request held for a reservation (<see cref="GroundReservations"/>): when the route the answer would give enters the
/// alley of a held push (decided before the walk serves any entry, wherever the push stands in the queue), the request is
/// not answered, and the crew is told to stand by with the traffic it waits for — once per asking, as a pushback standby is.
/// A request whose tail is still inside a runway (its base tier, before any age promotion) and an arrival on its runway exit
/// (holding after the exit, or the CLRWY hold) are never held (<see cref="GroundReservations.TakenBy"/>).
/// </summary>
public static class ReservedTaxiHold
{
    /// <summary>
    /// Whether a reservation holds <paramref name="ask"/>: the route <paramref name="wouldTaxi"/> builds on the aircraft's
    /// layout enters a reserved alley. A request whose tail is still inside a runway, judged on its base tier, and an
    /// arrival on its runway exit are never held. A held request still waiting for its first answer gets <c>STBY {traffic}
    /// pushing off {stand} ahead of you</c>. The check (and its route) is skipped when it could change nothing: the tick's
    /// transmission is already used and the request has had its standby for this asking; its wait edge then stays as it was.
    /// A held request records its wait on the holder as its rule's edge (<see cref="AiRuleScope.Waits"/>); one not held
    /// clears that edge.
    /// </summary>
    public static bool Holds(AiRuleScope scope, TaxiAsk ask, Func<AirportGroundLayout, TaxiRoute?> wouldTaxi)
    {
        if (NothingToSay(scope, ask))
        {
            return false;
        }

        if (HeldBy(scope, ask, wouldTaxi) is not { } held)
        {
            scope.Waits.Clear(ask.Rule, ask.Aircraft.Callsign);
            return false;
        }

        StandBy(scope, ask, held);
        return true;
    }

    /// <summary>
    /// Records the asker's wait on the holder of <paramref name="held"/> and tells the crew to stand by for its push, once per asking.
    /// </summary>
    internal static void StandBy(AiRuleScope scope, TaxiAsk ask, GroundReservation held)
    {
        scope.Waits.Set(ask.Rule, ask.Aircraft.Callsign, held.Holder.Callsign);
        if (ask.Request.ResponseState == PilotPendingRequestResponseState.None)
        {
            SaidReason said = PushOffStandRule.PushingAheadSaid(ask.Aircraft, held.Holder, held.Stand);
            string why = $"taxi requested; standby: {held.Holder.Callsign} pushing off {held.Stand} ahead of you (it holds the alley)";
            scope.TryStandBy(ask.Aircraft, ask.Memo, said, new AiIntent(ask.Rule, why), ask.Request);
        }
    }

    /// <summary>The reservation whose alley the request's route would enter, or null when none holds it.</summary>
    private static GroundReservation? HeldBy(AiRuleScope scope, TaxiAsk ask, Func<AirportGroundLayout, TaxiRoute?> wouldTaxi)
    {
        if ((scope.Reservations.Held.Count == 0) || (scope.Tick.LayoutFor(ask.Aircraft) is not { } layout))
        {
            return null;
        }

        return scope.Reservations.TakenBy(ask.Aircraft, layout, scope.Waits, scope.Tick.Snapshot, () => wouldTaxi(layout));
    }

    /// <summary>
    /// The reservation that holds <paramref name="ask"/> on <paramref name="route"/>, another than the first it was checked on; null when
    /// none does.
    /// </summary>
    internal static GroundReservation? ReservationOn(AiRuleScope scope, TaxiAsk ask, TaxiRoute route) => HeldBy(scope, ask, _ => route);

    private static bool NothingToSay(AiRuleScope scope, TaxiAsk ask) =>
        !scope.Pacing.CanTransmit(scope.Now) && (ask.Request.ResponseState != PilotPendingRequestResponseState.None);

    /// <summary>
    /// The rough first choice (<see cref="TaxiFlow.FirstChoice"/>) to <paramref name="runway"/> from where the aircraft stands, or null
    /// when none is found.
    /// </summary>
    public static TaxiRoute? RouteToRunway(AiRuleScope scope, AircraftState aircraft, AirportGroundLayout layout, string runway)
    {
        if (StartNodeOf(aircraft, layout) is not { } start)
        {
            return null;
        }

        AircraftCategory category = AircraftCategorization.Categorize(aircraft.AircraftType);
        WakeTurbulenceData.WakeClass wakeClass = WakeTurbulenceData.WakeClassForType(aircraft.AircraftType, category);
        TaxiRoute? routers = TaxiPathfinder.FindRunwayRoute(layout, start, runway, category, wakeClass);
        return TaxiFlow.FirstChoice(scope, aircraft, layout, routers);
    }

    /// <summary>
    /// The rough first choice (<see cref="TaxiFlow.FirstChoice"/>) to <paramref name="parking"/> from where the aircraft stands, or null
    /// when none is found.
    /// </summary>
    public static TaxiRoute? RouteToParking(AiRuleScope scope, AircraftState aircraft, AirportGroundLayout layout, string parking)
    {
        if ((StartNodeOf(aircraft, layout) is not { } start) || (layout.FindParkingByName(parking) is not { } destination))
        {
            return null;
        }

        AircraftCategory category = AircraftCategorization.Categorize(aircraft.AircraftType);
        WakeTurbulenceData.WakeClass wakeClass = WakeTurbulenceData.WakeClassForType(aircraft.AircraftType, category);
        return TaxiFlow.FirstChoice(scope, aircraft, layout, TaxiPathfinder.FindRoute(layout, start.Id, destination.Id, category, wakeClass));
    }

    /// <summary>The node a route starts from: the stand of an aircraft parked on one, else the layout node nearest the aircraft.</summary>
    private static GroundNode? StartNodeOf(AircraftState aircraft, AirportGroundLayout layout)
    {
        if (
            (aircraft.Phases?.CurrentPhase is AtParkingPhase)
            && (aircraft.Ground.ParkingSpot is { } spot)
            && (layout.FindParkingByName(spot) is { } stand)
        )
        {
            return stand;
        }

        return layout.FindNearestNode(aircraft.Position);
    }
}

/// <summary>
/// The taxi requests one taxi rule passed over: its think time had run, but the position could not transmit (the tick's
/// transmission, or the gap after it, went to another entry). When such a request is next reached and still cannot be
/// answered, it gets a plain <c>STBY</c>, once per asking, so the crew's re-ask is an acknowledged wait
/// (<see cref="UnansweredPilotRequestRule"/>). One instance per rule; kept by callsign and first ask.
/// </summary>
public sealed class TaxiDeferrals
{
    private readonly Dictionary<string, double> _deferred = new(StringComparer.Ordinal);

    /// <summary>The asking (by first ask) each aircraft last got its plain standby for.</summary>
    private readonly Dictionary<string, double> _stoodBy = new(StringComparer.Ordinal);

    /// <summary>
    /// After an answer that did not go out: notes the request deferred when its think time had run and the position could not
    /// transmit.
    /// </summary>
    public void NoteUnanswered(AiRuleScope scope, TaxiAsk ask)
    {
        bool thought = scope.Now >= ask.Request.ControllerHeardAtSeconds + AiPacing.ThinkTimeSeconds(ask.Aircraft.Callsign, ask.Rule);
        if (thought && !scope.Pacing.CanTransmit(scope.Now))
        {
            _deferred[ask.Aircraft.Callsign] = ask.Request.FirstRequestedAtSeconds;
        }
    }

    /// <summary>A plain <c>STBY</c> for a deferred request that still cannot be answered (<paramref name="why"/>), once per asking.</summary>
    public void StandbyIfDeferred(AiRuleScope scope, TaxiAsk ask, string why)
    {
        bool deferred = _deferred.TryGetValue(ask.Aircraft.Callsign, out double firstAsk) && (firstAsk == ask.Request.FirstRequestedAtSeconds);
        bool alreadySaid = _stoodBy.TryGetValue(ask.Aircraft.Callsign, out double saidFor) && (saidFor == firstAsk);
        if (!deferred || alreadySaid || (ask.Request.ResponseState != PilotPendingRequestResponseState.None))
        {
            return;
        }

        var intent = new AiIntent(ask.Rule, $"taxi requested; standby: passed over earlier, {why}");
        if (scope.TryStandBy(ask.Aircraft, ask.Memo, null, intent, ask.Request))
        {
            _stoodBy[ask.Aircraft.Callsign] = firstAsk;
        }
    }

    /// <summary>
    /// Forgets every aircraft not in <paramref name="answered"/>, the aircraft the rule answers on this pass: one whose request
    /// is no longer the rule's, one that left the position's jurisdiction, and one gone from the world.
    /// </summary>
    public void KeepOnly(IReadOnlySet<string> answered)
    {
        foreach (string callsign in _deferred.Keys.Concat(_stoodBy.Keys).Where(callsign => !answered.Contains(callsign)).ToList())
        {
            _deferred.Remove(callsign);
            _stoodBy.Remove(callsign);
        }
    }

    /// <summary>Whether a deferral, or the plain standby said for one, is still kept for <paramref name="callsign"/>.</summary>
    internal bool Remembers(string callsign) => _deferred.ContainsKey(callsign) || _stoodBy.ContainsKey(callsign);

    /// <summary>Forgets every deferral: a snapshot restore resets the brain.</summary>
    public void Clear()
    {
        _deferred.Clear();
        _stoodBy.Clear();
    }
}
