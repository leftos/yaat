using Yaat.Sim.Commands;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Phases.Tower;

namespace Yaat.Sim.Phases.Ground;

/// <summary>The takeoff refused at a departure bar just past the crossing, and the slice planned again to end there.</summary>
public sealed partial class CrossingRunwayPhase
{
    /// <summary>
    /// The refusal the taxi makes (<see cref="TaxiingPhase"/>) when the departure bar lies so near past the crossing that the aircraft must brake
    /// for it here: within the taxi-rate stopping distance, and while the firm rate still stops it there. The slice was planned through the bar,
    /// so it is planned again to end at it.
    /// </summary>
    private void RefuseTakeoffNearTheBar(PhaseContext ctx)
    {
        if (
            (_navigator is { } navigator)
            && (_crossingRoute is { IsComplete: false } slice)
            && (ctx.Aircraft.Ground.AssignedTaxiRoute is { } route)
            && (DepartureBarItGoesThrough(ctx.Aircraft, route) is { } bar)
            && CanStillStopAt(ctx, route, bar)
            && DepartureBarRefusal.RefusesOnTheWay(ctx, route, bar)
        )
        {
            RePlanSlice(ctx, navigator, slice);
        }
    }

    /// <summary>
    /// The bar the aircraft will leave for its takeoff without stopping; null when it has no clearance to, is held, or leaves its route.
    /// </summary>
    private HoldShortPoint? DepartureBarItGoesThrough(AircraftState aircraft, TaxiRoute route) =>
        ((_ownPath is null) && !aircraft.Ground.IsImmobile && DepartureBarRefusal.IsClearedOnTheWay(aircraft))
            ? DepartureClearanceHandler.DepartureHoldShort(route)
            : null;

    /// <summary>Whether <paramref name="bar"/>'s stop past the crossing is near enough to brake for now and still far enough to stop at.</summary>
    private bool CanStillStopAt(PhaseContext ctx, TaxiRoute route, HoldShortPoint bar)
    {
        int barSegment = route.Segments.FindIndex(Math.Max(0, _exitRouteIndex), segment => segment.ToNodeId == bar.NodeId);
        if ((barSegment < 0) || (StopCapRemainingFt(ctx.Aircraft.Position) is not { } remainingFt))
        {
            return false;
        }

        double stopRouteFt = route.PrefixDistanceFt(barSegment + 1) - (route.HoldShortSetbackNm(barSegment, bar) * GeoMath.FeetPerNm);
        double toStopFt = remainingFt + stopRouteFt - _sliceEndRouteFt;
        double firmStopFt =
            TaxiingPhase.MovedStopDistanceFt(ctx.Aircraft.GroundSpeed, ctx.Category, ctx.DeltaSeconds) + GroundNavigator.SetBackStopMarginFt;
        return (toStopFt <= StopCapActivationFt(ctx.Aircraft.IndicatedAirspeed, ctx.Category)) && (firmStopFt <= toStopFt);
    }

    /// <summary>
    /// Builds the slice again where the crossing has got to, from the route's holds as they stand now; one that cannot be built leaves the one it
    /// had, with a warning. An aircraft already past the new slice's end has nothing left of it to drive.
    /// </summary>
    private void RePlanSlice(PhaseContext ctx, GroundNavigator navigator, TaxiRoute crossingRoute)
    {
        BuiltSlice kept = KeepBuiltSlice(navigator, crossingRoute);
        TearDownSlice(navigator, crossingRoute);
        TryBuildCrossingRoute(ctx, replan: true);
        if (!_initialized)
        {
            PutBackBuiltSlice(kept);
            Log.CrossingCouldNotRePlanThe(ctx.Aircraft.Callsign, _runwayId ?? "?");
            return;
        }

        if ((_crossingRoute is { IsComplete: false } slice) && (StopCapRemainingFt(ctx.Aircraft.Position) is < 0.0))
        {
            Log.CrossingAlreadyPastTheRePlanned(ctx.Aircraft.Callsign);
            slice.CurrentSegmentIndex = slice.Segments.Count;
        }
    }
}
