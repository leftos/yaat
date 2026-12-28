using System.Runtime.CompilerServices;
using Yaat.ControllerAi.Picture;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Phases.Ground;
using Yaat.Sim.Phases.Tower;

namespace Yaat.Sim.ControllerAi.Host;

/// <summary>Fills in where an aircraft is and the taxi route it is assigned.</summary>
internal static class RouteRows
{
    /// <summary>
    /// The legs of each route, built once. A route's segments never change, except that a crossing past its last bar is appended,
    /// so legs of the same count are still the route's.
    /// </summary>
    private static readonly ConditionalWeakTable<TaxiRoute, IReadOnlyList<RouteLeg>> LegsByRoute = [];

    /// <summary>Where the aircraft is, by its phase.</summary>
    /// <param name="aircraft">The aircraft.</param>
    /// <returns>Its place, with the bar it holds short at.</returns>
    public static Place PlaceOf(AircraftState aircraft) =>
        new(KindOf(aircraft), (aircraft.Phases?.CurrentPhase is HoldingShortPhase { HoldShort: { } bar }) ? BarOf(bar) : null);

    /// <summary>
    /// The aircraft's assigned route. How much of it is driven is the end of the segment in progress less the straight distance
    /// from the aircraft to there.
    /// </summary>
    /// <param name="aircraft">The aircraft.</param>
    /// <param name="layout">The ground layout it is on; null when there is none.</param>
    /// <returns>Null without a route or a layout.</returns>
    public static FieldRoute? RouteOf(AircraftState aircraft, AirportGroundLayout? layout)
    {
        if ((aircraft.Ground.AssignedTaxiRoute is not { Segments.Count: > 0 } route) || (layout is null))
        {
            return null;
        }

        IReadOnlyList<RouteLeg> legs = LegsOf(route);
        int driven = Math.Clamp(route.CurrentSegmentIndex, 0, legs.Count);
        double leftOfLegFt =
            (driven < legs.Count) ? GeoMath.DistanceNm(aircraft.Position, route.Segments[driven].Edge.ToNode.Position) * GeoMath.FeetPerNm : 0;
        return new FieldRoute(legs, BarsOf(route), driven, legs[Math.Min(driven, legs.Count - 1)].EndFt - leftOfLegFt);
    }

    private static PlaceKind KindOf(AircraftState aircraft) =>
        aircraft.Phases?.CurrentPhase switch
        {
            AtParkingPhase => PlaceKind.Stand,
            PushbackPhase or TugReleasePhase => PlaceKind.Pushing,
            HoldingAfterPushbackPhase => PlaceKind.HoldingAfterPush,
            TaxiingPhase => PlaceKind.Taxiing,
            FollowingPhase => PlaceKind.Following,
            HoldingInPositionPhase => PlaceKind.HoldingInPosition,
            HoldingShortPhase => PlaceKind.HoldingShort,
            CrossingRunwayPhase => PlaceKind.CrossingRunway,
            RunwayExitPhase or HoldingAfterExitPhase or ClearRunwayPhase => PlaceKind.OnRunwayExit,
            _ when !aircraft.IsOnGround => PlaceKind.Airborne,
            LineUpPhase
            or LinedUpAndWaitingPhase
            or TakeoffPhase
            or RejectedTakeoffPhase
            or RunwayHoldingPhase
            or LandingPhase
            or StopAndGoPhase
            or TouchAndGoPhase => PlaceKind.OnRunway,
            _ => PlaceKind.Other,
        };

    private static IReadOnlyList<RouteLeg> LegsOf(TaxiRoute route)
    {
        if (LegsByRoute.TryGetValue(route, out IReadOnlyList<RouteLeg>? built) && (built.Count == route.Segments.Count))
        {
            return built;
        }

        var legs = new List<RouteLeg>(route.Segments.Count);
        double endNm = 0;
        foreach (TaxiRouteSegment segment in route.Segments)
        {
            endNm += segment.Edge.DistanceNm;
            legs.Add(new RouteLeg(segment.ToNodeId, endNm * GeoMath.FeetPerNm));
        }

        LegsByRoute.AddOrUpdate(route, legs);
        return legs;
    }

    private static List<RouteBar> BarsOf(TaxiRoute route)
    {
        var bars = new List<RouteBar>(route.HoldShortPoints.Count);
        for (int leg = 0; leg < route.Segments.Count; leg++)
        {
            if (route.GetHoldShortAt(route.Segments[leg].ToNodeId) is { } bar)
            {
                bars.Add(new RouteBar(leg, BarOf(bar)));
            }
        }

        return bars;
    }

    private static HoldBar BarOf(HoldShortPoint bar) => new(bar.NodeId, KindOf(bar.Reason), bar.IsCleared);

    private static BarKind KindOf(HoldShortReason reason) =>
        reason switch
        {
            HoldShortReason.RunwayCrossing => BarKind.RunwayCrossing,
            HoldShortReason.DestinationRunway => BarKind.DepartureRunway,
            HoldShortReason.ExplicitHoldShort or HoldShortReason.RouteIncomplete => BarKind.Taxiway,
            _ => throw new ArgumentOutOfRangeException(nameof(reason), reason, "Not a defined HoldShortReason value"),
        };
}
