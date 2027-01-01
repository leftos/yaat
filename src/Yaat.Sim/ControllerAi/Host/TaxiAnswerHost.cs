using Yaat.ControllerAi;
using Yaat.ControllerAi.Picture;
using Yaat.ControllerAi.Routes;
using Yaat.ControllerAi.Rules;
using Yaat.ControllerAi.Services;
using Yaat.Sim.ControllerAi.Rules;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Pilot;

namespace Yaat.Sim.ControllerAi.Host;

/// <summary>
/// What the core asks while it serves one taxi request: the runway in use, a free stand, the rough route and the routes in words. Each is
/// worked out when it is asked for and not before, since the first question about a field's runway settles it for the tick.
/// </summary>
/// <param name="scope">The rule evaluation it answers for.</param>
internal sealed class TaxiAnswerHost(AiRuleScope scope) : ITaxiAnswerHost
{
    private readonly RouteService _routes = new(scope);

    public IRouteSearch Routes => _routes;

    public DepartureRunway? DepartureRunwayOf(string aircraftId)
    {
        AircraftState aircraft = AircraftOf(aircraftId);
        string? airport = PilotContactRoster.SurfaceAirportOf(aircraft);
        if (string.IsNullOrWhiteSpace(airport) || scope.Tick.RunwayInUse.For(airport, scope.Tick, scope.Position.PositionId) is not { } decision)
        {
            return null;
        }

        return new DepartureRunway(scope.Tick.RunwayInUse.DepartureRunwayFor(aircraft, decision, scope.Tick), decision.Rationale);
    }

    public ArrivalStand ArrivalStandOf(string aircraftId)
    {
        AircraftState aircraft = AircraftOf(aircraftId);
        string requested =
            aircraft.PendingPilotRequest?.ParkingName ?? throw new ArgumentException($"{aircraftId} asks for no parking spot", nameof(aircraftId));
        if (!ArrivalParkingPicker.TakenSpots(scope.Tick.Snapshot, aircraft.Callsign).Contains(requested))
        {
            return new ArrivalStand(requested, $"taxi-in request answered with the parking the pilot asked for, {requested}");
        }

        string? other = ArrivalParkingPicker.Pick(aircraft, scope.Tick.LayoutFor(aircraft), scope.Tick.Snapshot, 1, scope.Tick.NavDb.AirportSidecars);
        return new ArrivalStand(other, (other is null) ? $"{requested} is taken and no other spot fits" : $"{requested} is taken; re-picked {other}");
    }

    public FieldRoute? RoughRoute(string aircraftId, TaxiGoal goal)
    {
        AircraftState aircraft = AircraftOf(aircraftId);
        return ReservedTaxiHold.RouteOn(
            scope,
            aircraft,
            layout =>
                goal switch
                {
                    { RunwayEnd: { } runway, Stand: null } => ReservedTaxiHold.RouteToRunway(scope, aircraft, layout, runway),
                    { RunwayEnd: null, Stand: { } stand } => ReservedTaxiHold.RouteToParking(scope, aircraft, layout, stand),
                    _ => throw new ArgumentException($"{aircraftId}: a taxi goes to a runway end or to a stand, exactly one of them", nameof(goal)),
                }
        );
    }

    public TrafficConditionForm? ConditionFor(ConditionQuery query)
    {
        AircraftState asker = AircraftOf(query.AircraftId);
        AircraftState traffic = AircraftOf(query.TrafficId);
        TaxiRoute route = _routes.RouteOf(query.Ticket);
        if (
            (GroundConflictDetector.GiveWayRouteVerdictOf(asker, traffic, route) is not { Clear: false } verdict)
            || !PlacesOf(route, query).Contains(verdict.Junction.NodeId)
            || !GroundConflictDetector.ClearsGiveWayWhereItStops(asker, route, traffic)
            || (StopFt(asker, traffic, route, query.IsHeadOn) is not { } toStopFt)
            || !GroundConflictDetector.LeavesRoomStoppedAt(asker, route, toStopFt, traffic)
        )
        {
            return null;
        }

        return (toStopFt > 0) ? TrafficConditionForm.GiveWay : TrafficConditionForm.Behind;
    }

    /// <summary>
    /// How far the asker may move up before it waits for the traffic; 0 where it stands, as for a head-on, whose stretch it must not
    /// enter; null when the give-way has nowhere to stop it.
    /// </summary>
    private static double? StopFt(AircraftState asker, AircraftState traffic, TaxiRoute route, bool isHeadOn) =>
        isHeadOn ? 0 : GroundConflictDetector.GiveWayStop(asker, route, traffic, out _)?.ToStopFt;

    /// <summary>
    /// The nodes that are the conflict's own place: the one its leg enters and the corner that leg cuts; for a head-on every node of the
    /// stretch both drive, and the corner cut on the way there. The release names the first of them the traffic has still to clear: the
    /// far end while it is on its way to the stretch, the near end once it is on it.
    /// </summary>
    private static IEnumerable<int> PlacesOf(TaxiRoute route, ConditionQuery query)
    {
        int from = query.IsHeadOn ? Math.Max(query.Leg - 1, 0) : query.Leg;
        IEnumerable<TaxiRouteSegment> legs = route.Segments[from..(query.LastLeg + 1)];
        IEnumerable<int> entered = legs.SelectMany(leg =>
            ((leg.Edge.Edge is GroundArc arc) && (arc.Corner() is { } corner)) ? new[] { corner.Node.Id, leg.ToNodeId } : [leg.ToNodeId]
        );
        return query.IsHeadOn ? entered.Append(route.Segments[query.Leg].FromNodeId) : entered;
    }

    /// <summary>The taxi route a ticket of <see cref="Routes"/> was given for.</summary>
    internal TaxiRoute RouteOf(int ticket) => _routes.RouteOf(ticket);

    /// <summary>The request as the core serves it, with this host to answer its questions.</summary>
    internal TaxiTurn TurnOf(TaxiAsk ask) =>
        new()
        {
            Asker = scope.Picture.AircraftOf(ask.Aircraft.Callsign),
            Traffic = scope.Picture,
            Desk = scope.Desk,
            Memory = ask.Memo.Memory,
            CanTransmit = scope.Pacing.CanTransmit(scope.Now),
            Reservations = scope.Reservations.Core,
            Waits = scope.Waits.Core,
            YieldsOf = callsign => GroundWaitGraph.YieldTargetsOf(callsign, scope.Tick.Snapshot).Concat(IssuedTo(callsign)?.WaitsNotYetSeen ?? []),
            IssuedTo = IssuedTo,
            Host = this,
        };

    private IssuedRoute? IssuedTo(string aircraftId) => scope.Memos.GetValueOrDefault(aircraftId)?.Memory.IssuedRoute;

    private AircraftState AircraftOf(string aircraftId) =>
        scope.Tick.Snapshot.FirstOrDefault(aircraft => string.Equals(aircraft.Callsign, aircraftId, StringComparison.Ordinal))
        ?? throw new ArgumentException($"{aircraftId} is not in the tick's traffic", nameof(aircraftId));
}
