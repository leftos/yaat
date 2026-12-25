using Microsoft.Extensions.Logging;
using Yaat.Sim.Data.Airport;

namespace Yaat.Sim.Authoring.AirportMap;

/// <summary>
/// The Airport Editor's two-point taxi probe: the route the pathfinder gives an aircraft from one layout node to another,
/// as the node ids the editor draws and the taxiways, hold-shorts and length its readout names.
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
    /// <returns>The route, its node ids starting at <paramref name="fromNodeId"/>; null when no route exists.</returns>
    public static AirportMapTaxiProbeRoute? Route(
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
            Log.TheEditorSMapHasNo(fromNodeId, toNodeId);

            return null;
        }

        return new AirportMapTaxiProbeRoute(
            [fromNodeId, .. route.Segments.Select(segment => segment.ToNodeId)],
            TaxiwaysOf(route.Segments),
            [.. route.HoldShortPoints],
            route.TotalDistanceFt,
            route.Segments
        );
    }

    // The segments' taxiway names in route order: blank names skipped, consecutive duplicates collapsed.
    private static List<string> TaxiwaysOf(IReadOnlyList<TaxiRouteSegment> segments)
    {
        List<string> taxiways = [];
        foreach (TaxiRouteSegment segment in segments)
        {
            if (string.IsNullOrWhiteSpace(segment.TaxiwayName))
            {
                continue;
            }

            if ((taxiways.Count > 0) && string.Equals(taxiways[^1], segment.TaxiwayName, StringComparison.Ordinal))
            {
                continue;
            }

            taxiways.Add(segment.TaxiwayName);
        }

        return taxiways;
    }
}

/// <summary>
/// One taxi probe route as the Airport Editor reads it: the node ids it draws, the taxiways it names, the hold-shorts it
/// meets, its length, and the segments behind them.
/// </summary>
/// <param name="NodeIds">The route's nodes in taxi order, starting at the from node.</param>
/// <param name="Taxiways">The segments' taxiway names in route order, blank names skipped and consecutive duplicates collapsed.</param>
/// <param name="HoldShorts">The route's hold-short points in order.</param>
/// <param name="LengthFt">The route's length in feet.</param>
/// <param name="Segments">The route's segments in order, which the readout's hold-short labels read for their taxiway.</param>
public sealed record AirportMapTaxiProbeRoute(
    IReadOnlyList<int> NodeIds,
    IReadOnlyList<string> Taxiways,
    IReadOnlyList<HoldShortPoint> HoldShorts,
    double LengthFt,
    IReadOnlyList<TaxiRouteSegment> Segments
);

internal static partial class AirportMapTaxiProbeLog
{
    [LoggerMessage(Level = LogLevel.Debug, Message = "The editor's map has no taxi route from #{From} to #{To}")]
    internal static partial void TheEditorSMapHasNo(this ILogger logger, int from, int to);
}
