using Yaat.ControllerAi.Picture;
using Yaat.ControllerAi.Rules;
using Yaat.ControllerAi.Waits;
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
/// (holding after the exit, or the CLRWY hold) are never held (<see cref="Reservations.TakenBy"/>). The core decides it
/// (<see cref="ReservedHold"/>) from the tick's picture (<see cref="AiRuleScope.Picture"/>); the rough route stays here, and
/// <see cref="TaxiChooser"/> words and sends the standby.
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
        TaxiTurn turn = new TaxiAnswerHost(scope).TurnOf(ask);
        if (ReservedHold.Judge(turn.HoldUnder(ask.Rule), turn.CanTransmit, () => RouteOn(scope, ask.Aircraft, wouldTaxi)) is not { } held)
        {
            return false;
        }

        if (held.Standby is { } standby)
        {
            TaxiChooser.TrySayStandby(scope, ask, standby, held.By);
        }

        return true;
    }

    /// <summary>The route <paramref name="wouldTaxi"/> gives on the aircraft's layout, as the core reads one; null when there is none.</summary>
    internal static FieldRoute? RouteOn(AiRuleScope scope, AircraftState aircraft, Func<AirportGroundLayout, TaxiRoute?> wouldTaxi) =>
        ((scope.Tick.LayoutFor(aircraft) is { } layout) && (wouldTaxi(layout) is { } route)) ? RouteRows.NotDriven(route, layout) : null;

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
