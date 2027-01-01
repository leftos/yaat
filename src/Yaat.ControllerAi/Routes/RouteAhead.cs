using Yaat.ControllerAi.Picture;

namespace Yaat.ControllerAi.Routes;

/// <summary>The bar an aircraft stops at next.</summary>
/// <param name="Bar">The bar.</param>
/// <param name="DistanceFt">How far away it is along the route.</param>
internal sealed record BarAhead(HoldBar Bar, double DistanceFt);

/// <summary>
/// What lies ahead on a taxi route. Only the first uncleared bar counts: the aircraft has to stop there before any bar beyond it
/// matters.
/// </summary>
internal static class RouteAhead
{
    /// <summary>The runway crossing the aircraft stops at next; one it has stopped at already is at distance zero.</summary>
    /// <param name="place">Where the aircraft is.</param>
    /// <param name="route">Its route; null when it has none.</param>
    /// <returns>Null when another kind of bar comes first or none does, and for an aircraft neither taxiing nor at a crossing.</returns>
    public static BarAhead? NextCrossing(Place place, FieldRoute? route) => NextStop(place, route, BarKind.RunwayCrossing);

    /// <summary>The hold short of a taxiway the aircraft stops at next; one it has stopped at already is at distance zero.</summary>
    /// <param name="place">Where the aircraft is.</param>
    /// <param name="route">Its route; null when it has none.</param>
    /// <returns>Null when another kind of bar comes first or none does, and for an aircraft neither taxiing nor at such a hold.</returns>
    public static BarAhead? NextTaxiwayHold(Place place, FieldRoute? route) => NextStop(place, route, BarKind.Taxiway);

    /// <summary>The bar of the departure runway, when the aircraft stops there next.</summary>
    /// <param name="place">Where the aircraft is.</param>
    /// <param name="route">Its route; null when it has none.</param>
    /// <returns>Null when another kind of bar comes first or none does, and for an aircraft not taxiing.</returns>
    public static BarAhead? DepartureBar(Place place, FieldRoute? route) => FirstUncleared(place, route, BarKind.DepartureRunway);

    private static BarAhead? NextStop(Place place, FieldRoute? route, BarKind wanted) =>
        ((place is { Kind: PlaceKind.HoldingShort, Bar: { IsCleared: false } bar }) && (bar.Kind == wanted))
            ? new BarAhead(bar, 0)
            : FirstUncleared(place, route, wanted);

    private static BarAhead? FirstUncleared(Place place, FieldRoute? route, BarKind wanted)
    {
        if ((place.Kind != PlaceKind.Taxiing) || (route is null))
        {
            return null;
        }

        RouteBar? first = route.Bars.FirstOrDefault(bar => (bar.Leg >= route.LegsDriven) && !bar.Bar.IsCleared);
        return (first?.Bar.Kind == wanted) ? new BarAhead(first.Bar, route.Legs[first.Leg].EndFt - route.DrivenFt) : null;
    }
}
