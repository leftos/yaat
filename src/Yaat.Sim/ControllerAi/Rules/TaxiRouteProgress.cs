using Yaat.ControllerAi.Picture;
using Yaat.ControllerAi.Routes;
using Yaat.Sim.Commands;
using Yaat.Sim.ControllerAi.Host;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Phases.Ground;
using Yaat.Sim.Simulation;

namespace Yaat.Sim.ControllerAi.Rules;

/// <summary>An uncleared hold-short bar ahead on the taxi route and how far along the route it is.</summary>
public sealed record PendingHoldShort(HoldShortPoint Point, double DistanceFt);

/// <summary>
/// What the Ground brain reads off a taxi route: the next uncleared runway-crossing bar (and whether the aircraft is
/// already stopped at it), the distance left to the departure-runway bar, and which end of a crossed runway to name.
/// The core reads the route (<see cref="RouteAhead"/>) from the rows made for the one aircraft (<see cref="RouteRows"/>). Distances
/// are along the route: straight to the end of the segment in progress, then each later segment's length.
/// </summary>
public static class TaxiRouteProgress
{
    /// <summary>
    /// The first uncleared runway-crossing bar ahead, or null when there is none — or when an uncleared hold-short of
    /// another kind (an explicit taxiway hold, the departure-runway bar) comes first, since the aircraft stops there
    /// before any crossing beyond it matters. An aircraft holding short at a crossing reports that bar at distance 0.
    /// </summary>
    public static PendingHoldShort? NextUnclearedCrossing(AircraftState aircraft, AirportGroundLayout? layout)
    {
        if (
            (aircraft.Phases?.CurrentPhase is HoldingShortPhase { HoldShort: { } heldAt })
            && GroundCommandHandler.IsHeldByHoldShortOnFollow(aircraft, heldAt)
        )
        {
            return null;
        }

        BarAhead? ahead = RouteAhead.NextCrossing(RouteRows.PlaceOf(aircraft), RouteRows.RouteOf(aircraft, layout));
        return (ahead is null) ? null : new PendingHoldShort(PointOf(aircraft, ahead.Bar), ahead.DistanceFt);
    }

    /// <summary>
    /// The controller's uncleared hold short of a taxiway the aircraft stops at next, or null when there is none or another hold comes
    /// first. An aircraft standing at it reports it at distance 0.
    /// </summary>
    public static PendingHoldShort? NextUnclearedTaxiwayHold(AircraftState aircraft, AirportGroundLayout? layout) =>
        (
            (RouteAhead.NextTaxiwayHold(RouteRows.PlaceOf(aircraft), RouteRows.RouteOf(aircraft, layout)) is { } ahead)
            && (PointOf(aircraft, ahead.Bar) is { Reason: HoldShortReason.ExplicitHoldShort } point)
        )
            ? new PendingHoldShort(point, ahead.DistanceFt)
            : null;

    /// <summary>Along-route distance to the departure-runway bar, or null when the route has none or the aircraft is not taxiing toward it.</summary>
    public static double? DistanceToDestinationBarFt(AircraftState aircraft, AirportGroundLayout? layout) =>
        RouteAhead.DepartureBar(RouteRows.PlaceOf(aircraft), RouteRows.RouteOf(aircraft, layout))?.DistanceFt;

    /// <summary>
    /// The end of a crossed runway to name in <c>CROSS</c>: its active end when the room lists one, else the end nearest the
    /// aircraft (<see cref="RunwayCrossingEnd.Spoken"/>).
    /// </summary>
    public static string CrossingEnd(AircraftState aircraft, string combinedTarget, AirportGroundLayout? layout, ActiveRunways activeRunways) =>
        RunwayCrossingEnd.Spoken(aircraft, combinedTarget, layout, activeRunways);

    /// <summary>The host's bar for the core's: the one the aircraft has stopped at, else the route's at that node.</summary>
    private static HoldShortPoint PointOf(AircraftState aircraft, HoldBar bar)
    {
        if ((aircraft.Phases?.CurrentPhase is HoldingShortPhase { HoldShort: { } stoppedAt }) && (stoppedAt.NodeId == bar.Node))
        {
            return stoppedAt;
        }

        return aircraft.Ground.AssignedTaxiRoute?.HoldOfNode(bar.Node)
            ?? throw new InvalidOperationException($"{aircraft.Callsign} has no bar at node {bar.Node} on its taxi route");
    }
}
