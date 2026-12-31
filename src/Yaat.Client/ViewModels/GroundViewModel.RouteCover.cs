using Avalonia;
using Yaat.Sim.Data.Airport;

namespace Yaat.Client.ViewModels;

/// <summary>
/// Where the views showing this model draw a route: a menu asks whether it covers the route it previews, which only a view
/// knows. The docked view and its popped-out window share one model, so several views may answer.
/// </summary>
public partial class GroundViewModel
{
    private readonly List<Func<TaxiRoute, IReadOnlyList<PixelRect>, bool>> _routeCovers = [];

    /// <summary>Adds a loaded view's answer to <see cref="IsRouteUnder"/>.</summary>
    /// <param name="isRouteUnder">Whether the view draws the route under one of the screen areas.</param>
    public void AddRouteCover(Func<TaxiRoute, IReadOnlyList<PixelRect>, bool> isRouteUnder) => _routeCovers.Add(isRouteUnder);

    /// <summary>Removes the answer of a view that unloads or shows another model.</summary>
    /// <param name="isRouteUnder">The answer given to <see cref="AddRouteCover"/>.</param>
    public void RemoveRouteCover(Func<TaxiRoute, IReadOnlyList<PixelRect>, bool> isRouteUnder) => _routeCovers.Remove(isRouteUnder);

    /// <summary>Whether a view showing this model draws <paramref name="route"/> under one of <paramref name="screenAreas"/>.</summary>
    /// <param name="route">The previewed route.</param>
    /// <param name="screenAreas">Rectangles in screen pixels.</param>
    public bool IsRouteUnder(TaxiRoute route, IReadOnlyList<PixelRect> screenAreas) => _routeCovers.Any(isUnder => isUnder(route, screenAreas));
}
