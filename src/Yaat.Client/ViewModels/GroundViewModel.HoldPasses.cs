using Yaat.Sim.Data.Airport;

namespace Yaat.Client.ViewModels;

/// <summary>
/// The hold shorts of a route that can pass one hold line twice, first leaving the runway over it and later coming back to cross:
/// the line holds only on the later pass (<see cref="HoldShortPoint.ExemptFromNodeId"/>).
/// </summary>
public partial class GroundViewModel
{
    /// <summary>
    /// The hold shorts of <paramref name="route"/> in the order the aircraft is held at them. The route's own list has a line where it
    /// is first met, which can be on the way out of a runway, before the crossings made ahead of the way back.
    /// </summary>
    private static IEnumerable<HoldShortPoint> HoldsInRouteOrder(TaxiRoute route)
    {
        HoldShortPoint? atStart = route.HoldAtStart();
        return route.HoldShortPoints.OrderBy(hold => ReferenceEquals(hold, atStart) ? -1 : route.BindingSegmentIndexAhead(hold));
    }

    /// <summary>
    /// The legs drawn so far as one route, with one hold short per node. Each leg was routed alone, so which pass of a line binds is
    /// judged again on the whole route.
    /// </summary>
    private TaxiRoute MergeSubRoutes()
    {
        var merged = new TaxiRoute
        {
            Segments = [.. _drawSubRoutes.SelectMany(sub => sub.Segments)],
            HoldShortPoints = [.. _drawSubRoutes.SelectMany(sub => sub.HoldShortPoints).DistinctBy(hold => hold.NodeId)],
        };
        if (_domainLayout is { } layout)
        {
            merged.StampExitPasses(layout);
        }

        return merged;
    }
}
