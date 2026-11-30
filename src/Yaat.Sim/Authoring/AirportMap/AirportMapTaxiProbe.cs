using Microsoft.Extensions.Logging;
using Yaat.Sim.Data.Airport;

namespace Yaat.Sim.Authoring.AirportMap;

/// <summary>
/// The Airport Editor's two-point taxi probe: the route the pathfinder gives an aircraft from one layout node to another,
/// as the node ids the editor draws.
/// </summary>
public static class AirportMapTaxiProbe
{
    private static readonly ILogger Log = SimLog.CreateLogger("AirportMapTaxiProbe");

    /// <summary>
    /// Finds the route between two layout nodes, with the same FewestTurns strategy, avoidance passes and aircraft data the
    /// sim's TAXI uses.
    /// </summary>
    /// <param name="layout">The airport's ground layout.</param>
    /// <param name="fromNodeId">The node the route starts at.</param>
    /// <param name="toNodeId">The node the route ends at.</param>
    /// <param name="category">The aircraft's performance category, for geometric admissibility and costs.</param>
    /// <param name="wakeClass">The aircraft's wake-turbulence class.</param>
    /// <returns>The route's nodes in taxi order, starting at <paramref name="fromNodeId"/>; null when no route exists.</returns>
    public static IReadOnlyList<int>? Route(
        AirportGroundLayout layout,
        int fromNodeId,
        int toNodeId,
        AircraftCategory category,
        WakeTurbulenceData.WakeClass wakeClass
    )
    {
        ArgumentNullException.ThrowIfNull(layout);
        if (TaxiPathfinder.FindRoute(layout, fromNodeId, toNodeId, category, wakeClass) is not { } route)
        {
            if (Log.IsEnabled(LogLevel.Debug))
            {
                Log.LogDebug("The editor's map has no taxi route from #{From} to #{To}", fromNodeId, toNodeId);
            }

            return null;
        }

        return [fromNodeId, .. route.Segments.Select(segment => segment.ToNodeId)];
    }
}
