using Yaat.ControllerAi.Picture;
using Yaat.ControllerAi.Rules;
using Yaat.ControllerAi.Waits;
using Yaat.Sim.ControllerAi.Host;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Phases.Ground;
using Yaat.Sim.Pilot;
using CoreDeferrals = Yaat.ControllerAi.Rules.TaxiDeferrals;

namespace Yaat.Sim.ControllerAi.Rules;

/// <summary>One taxi request a taxi rule is about to answer: the aircraft, its memo, its open request and the rule's name.</summary>
public readonly record struct TaxiAsk(AircraftState Aircraft, AiAircraftMemo Memo, PilotPendingRequest Request, string Rule);

/// <summary>
/// A taxi request held for a reservation (<see cref="GroundReservations"/>): when the route the answer would give enters the
/// alley of a held push (decided before the walk serves any entry, wherever the push stands in the queue), the request is
/// not answered, and the crew is told to stand by with the traffic it waits for — once per asking, as a pushback standby is.
/// A request whose tail is still inside a runway (its base tier, before any age promotion) and an arrival on its runway exit
/// (holding after the exit, or the CLRWY hold) are never held (<see cref="Reservations.TakenBy"/>). The core decides it
/// (<see cref="ReservedHold"/>) from the tick's picture (<see cref="AiRuleScope.Picture"/>); the rough route, the words and the sending
/// stay here.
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
        HeldRequest? held = ReservedHold.Judge(QuestionOf(scope, ask), scope.Pacing.CanTransmit(scope.Now), () => RouteOn(scope, ask, wouldTaxi));
        if (held is null)
        {
            return false;
        }

        Send(scope, ask, held.Standby, scope.Reservations.MadeFrom(held.By));
        return true;
    }

    /// <summary>
    /// Records the asker's wait on the holder of <paramref name="held"/> and tells the crew to stand by for its push, once per asking.
    /// </summary>
    internal static void StandBy(AiRuleScope scope, TaxiAsk ask, GroundReservation held) =>
        Send(scope, ask, ReservedHold.StandBy(QuestionOf(scope, ask), held.Row), held);

    /// <summary>
    /// The reservation that holds <paramref name="ask"/> on <paramref name="route"/>, another than the first it was checked on; null when
    /// none does.
    /// </summary>
    internal static GroundReservation? ReservationOn(AiRuleScope scope, TaxiAsk ask, TaxiRoute route) =>
        (ReservedHold.ReservationOn(QuestionOf(scope, ask), () => RouteOn(scope, ask, _ => route)) is { } taken)
            ? scope.Reservations.MadeFrom(taken)
            : null;

    private static HoldQuestion QuestionOf(AiRuleScope scope, TaxiAsk ask) =>
        new()
        {
            Asker = scope.Picture.AircraftOf(ask.Aircraft.Callsign),
            Rule = ask.Rule,
            Reservations = scope.Reservations.Core,
            Waits = scope.Waits.Core,
            YieldsOf = callsign => GroundWaitGraph.YieldTargetsOf(callsign, scope.Tick.Snapshot),
        };

    /// <summary>The route <paramref name="wouldTaxi"/> gives on the asker's layout, as the core reads one; null when there is none.</summary>
    private static FieldRoute? RouteOn(AiRuleScope scope, TaxiAsk ask, Func<AirportGroundLayout, TaxiRoute?> wouldTaxi) =>
        ((scope.Tick.LayoutFor(ask.Aircraft) is { } layout) && (wouldTaxi(layout) is { } route)) ? RouteRows.NotDriven(route, layout) : null;

    private static void Send(AiRuleScope scope, TaxiAsk ask, StandbyAnswer? standby, GroundReservation held)
    {
        if (standby is not null)
        {
            SaidReason? said = InstructionWords.ReasonOf(standby.Instruction, ask.Aircraft, held.Holder);
            scope.TryStandBy(ask.Aircraft, ask.Memo, said, new AiIntent(standby.Why.Rule, standby.Why.Detail), ask.Request);
        }
    }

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
/// (<see cref="UnansweredPilotRequestRule"/>). One instance per rule. The core keeps them and decides
/// (<see cref="CoreDeferrals"/>); the sending stays here.
/// </summary>
public sealed class TaxiDeferrals
{
    private readonly CoreDeferrals _core = new();

    /// <summary>
    /// After an answer that did not go out: notes the request deferred when its think time had run and the position could not
    /// transmit.
    /// </summary>
    public void NoteUnanswered(AiRuleScope scope, TaxiAsk ask) =>
        _core.NoteUnanswered(AskerOf(scope, ask), ask.Rule, scope.Now, scope.Pacing.CanTransmit(scope.Now));

    /// <summary>A plain <c>STBY</c> for a deferred request that still cannot be answered (<paramref name="why"/>), once per asking.</summary>
    public void StandbyIfDeferred(AiRuleScope scope, TaxiAsk ask, string why)
    {
        AircraftPicture asker = AskerOf(scope, ask);
        if (_core.StandbyIfDeferred(asker, ask.Rule, why) is not { } standby)
        {
            return;
        }

        SaidReason? said = InstructionWords.ReasonOf(standby.Instruction, ask.Aircraft, holder: null);
        if (scope.TryStandBy(ask.Aircraft, ask.Memo, said, new AiIntent(standby.Why.Rule, standby.Why.Detail), ask.Request))
        {
            _core.NoteSaid(asker);
        }
    }

    /// <summary>
    /// Forgets every aircraft not in <paramref name="answered"/>, the aircraft the rule answers on this pass: one whose request
    /// is no longer the rule's, one that left the position's jurisdiction, and one gone from the world.
    /// </summary>
    public void KeepOnly(IReadOnlySet<string> answered) => _core.KeepOnly(answered);

    /// <summary>Whether a deferral, or the plain standby said for one, is still kept for <paramref name="callsign"/>.</summary>
    internal bool Remembers(string callsign) => _core.Remembers(callsign);

    /// <summary>Forgets every deferral: a snapshot restore resets the brain.</summary>
    public void Clear() => _core.Clear();

    private static AircraftPicture AskerOf(AiRuleScope scope, TaxiAsk ask) => scope.Picture.AircraftOf(ask.Aircraft.Callsign);
}
