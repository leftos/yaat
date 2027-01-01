using Yaat.Sim.Data.Airport;
using Yaat.Sim.Phases.Ground;
using Yaat.Sim.Simulation;

namespace Yaat.Sim.Commands;

public static partial class GroundCommandHandler
{
    /// <summary>
    /// The route on which a bare <c>RES</c> pre-clears the next hold short ahead (<see cref="TryPreClearNextTaxiwayHoldShort"/>): the one
    /// an aircraft rolling free drives (<see cref="FollowingPhase.DrivenRouteOf"/>), a FOLLOWG follower's follow or clearing route, never the
    /// assigned route FOLLOWG leaves stale. Null for an aircraft standing at a hold short, held, stalled by the ground conflict detector or
    /// with no active route: there the RES releases something else.
    /// </summary>
    /// <param name="aircraft">The aircraft.</param>
    /// <returns>The route, or null.</returns>
    internal static TaxiRoute? RouteABareResPreClearsOn(AircraftState aircraft) =>
        (aircraft.Phases?.CurrentPhase is not HoldingShortPhase)
        && aircraft.IsOnGround
        && !aircraft.Ground.IsImmobile
        && !IsDetectorStalled(aircraft)
        && (FollowingPhase.DrivenRouteOf(aircraft) is { IsComplete: false } route)
            ? route
            : null;

    /// <summary>
    /// The readback of a bare <c>RES</c> that is to release the aircraft's next stop, a hold short of a taxiway, before it has: what
    /// <see cref="RouteContinuationReadback"/> reads once it has.
    /// </summary>
    /// <param name="aircraft">The aircraft.</param>
    /// <param name="layout">The ground it is on.</param>
    /// <param name="activeRunways">The room's active runways, which pick the end a runway ahead is read as.</param>
    /// <returns>Null when it stops at no such hold next; the readback then comes from the command.</returns>
    internal static HandlerReadback? BareResumeReadback(AircraftState aircraft, AirportGroundLayout? layout, ActiveRunways activeRunways)
    {
        TaxiRoute? route = aircraft.Ground.AssignedTaxiRoute;
        HoldShortPoint? next = (aircraft.Phases?.CurrentPhase as HoldingShortPhase)?.HoldShort ?? route?.NextUnclearedHoldShortAhead();
        if ((next is not { Reason: HoldShortReason.ExplicitHoldShort }) || HoldingShortPhase.ProtectsRunway(next))
        {
            return null;
        }

        var clearance = new ContinuationClearance(CanonicalCommandType.Resume, [], false, activeRunways);
        return RouteContinuationReadback(aircraft, route, next, clearance, layout);
    }
}
