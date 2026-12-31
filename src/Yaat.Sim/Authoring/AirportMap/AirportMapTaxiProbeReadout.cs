using System.Globalization;
using Microsoft.Extensions.Logging;
using Yaat.Sim.Data.Airport;

namespace Yaat.Sim.Authoring.AirportMap;

/// <summary>
/// The Airport Editor's Properties panel readout for a taxi probe: the words for a node, a hold-short, a route's length
/// and taxiways, and the message a route that finds no taxiway shows.
/// </summary>
public static class AirportMapTaxiProbeReadout
{
    private static readonly ILogger Log = SimLog.CreateLogger("AirportMapTaxiProbeReadout");

    /// <summary>
    /// The editor's name for a layout node: a stand, spot or helipad by its name, a runway hold-short by its runway and the
    /// taxiway that reaches it, and any other node by the taxiways that meet there.
    /// </summary>
    /// <param name="layout">The airport's ground layout.</param>
    /// <param name="nodeId">The node to label.</param>
    /// <returns>The node's label; <c>Node {id}</c> for a node the layout does not hold or one whose edges name no taxiway.</returns>
    public static string NodeLabel(AirportGroundLayout layout, int nodeId)
    {
        ArgumentNullException.ThrowIfNull(layout);
        if (!layout.Nodes.TryGetValue(nodeId, out GroundNode? node))
        {
            Log.TheEditorSMapHasNo2(nodeId);

            return $"Node {nodeId}";
        }

        return node.Type switch
        {
            GroundNodeType.Parking => NamedLabel("Stand", node),
            GroundNodeType.Spot => NamedLabel("Spot", node),
            GroundNodeType.Helipad => NamedLabel("Helipad", node),
            GroundNodeType.RunwayHoldShort => RunwayHoldShortLabel(node),
            _ => IntersectionLabel(node),
        };
    }

    /// <summary>
    /// The editor's name for a hold-short on a probe route: a runway crossing or destination runway as <c>Rwy 12/30 at B</c>,
    /// an explicit hold-short or the route's incomplete end as <c>C at B</c>, each naming the taxiway of the route segment
    /// at the hold's node. A runway hold that names no runway takes the node's runway, or else reads as the node's label.
    /// </summary>
    /// <param name="route">The probe route the hold belongs to.</param>
    /// <param name="hold">The hold-short to label.</param>
    /// <param name="layout">The airport's ground layout, which a route that reaches no segment at the node is labelled from.</param>
    /// <returns>The hold-short's label.</returns>
    public static string HoldShortLabel(AirportMapTaxiProbeRoute route, HoldShortPoint hold, AirportGroundLayout layout)
    {
        ArgumentNullException.ThrowIfNull(route);
        ArgumentNullException.ThrowIfNull(hold);
        ArgumentNullException.ThrowIfNull(layout);

        string node = NodeLabel(layout, hold.NodeId);
        string taxiway = SegmentTaxiway(route, hold.NodeId) ?? node;
        bool runwayHold = hold.Reason is HoldShortReason.RunwayCrossing or HoldShortReason.DestinationRunway;
        if (!string.IsNullOrWhiteSpace(hold.TargetName))
        {
            return runwayHold ? $"Rwy {hold.TargetName} at {taxiway}" : $"{hold.TargetName} at {taxiway}";
        }

        if (!runwayHold)
        {
            return $"{node} at {taxiway}";
        }

        // A runway hold that names no runway: the node's runway, or else the node's own label, which already says where.
        return (layout.Nodes.TryGetValue(hold.NodeId, out GroundNode? held)) && (held.RunwayId is { } runway) ? $"Rwy {runway} at {taxiway}" : node;
    }

    /// <summary>Formats a length in feet the panel's way: whole feet, grouped, invariant.</summary>
    /// <param name="lengthFt">The length in feet.</param>
    /// <returns>The length as text, e.g. <c>6,840 ft</c>.</returns>
    public static string LengthText(double lengthFt) => lengthFt.ToString("N0", CultureInfo.InvariantCulture) + " ft";

    /// <summary>The message a probe shows when the pathfinder finds no route between its two nodes.</summary>
    /// <param name="from">The from node's label.</param>
    /// <param name="to">The to node's label.</param>
    /// <returns>The not-found message.</returns>
    public static string NotFoundText(string from, string to) =>
        $"No taxi route from {from} to {to} (as shipped with YAAT; your unwritten sidecar edits are not used)";

    /// <summary>Formats a probe route's taxiways as the panel shows them: one space-separated line.</summary>
    /// <param name="route">The probe route.</param>
    /// <returns>The taxiways, joined by single spaces; empty when the route names none.</returns>
    public static string TaxiwaysText(AirportMapTaxiProbeRoute route)
    {
        ArgumentNullException.ThrowIfNull(route);
        return string.Join(" ", route.Taxiways);
    }

    private static string NamedLabel(string kind, GroundNode node) =>
        string.IsNullOrWhiteSpace(node.Name) ? $"Node {node.Id}" : $"{kind} {node.Name}";

    // The runway hold-short's runway, and the first taxiway by name order among the edges that are not runway surface.
    private static string RunwayHoldShortLabel(GroundNode node)
    {
        if (node.RunwayId is not { } runway)
        {
            return IntersectionLabel(node);
        }

        string taxiway = FirstTaxiwayName(node) ?? $"Node {node.Id}";
        return $"Rwy {runway} hold short at {taxiway}";
    }

    private static string IntersectionLabel(GroundNode node)
    {
        List<string> names = TaxiwayNamesOf(node);
        return names.Count == 0 ? $"Node {node.Id}" : string.Join('/', names);
    }

    // The node's edges' taxiway names, distinct and in ordinal order, the runway-named edges' names dropped.
    private static List<string> TaxiwayNamesOf(GroundNode node) =>
        [.. node.Edges.SelectMany(NamesOf).Where(IsTaxiwayName).Distinct(StringComparer.Ordinal).OrderBy(name => name, StringComparer.Ordinal)];

    private static string[] NamesOf(IGroundEdge edge) => edge is GroundArc arc ? arc.TaxiwayNames : [edge.TaxiwayName];

    private static bool IsTaxiwayName(string name) =>
        (!string.IsNullOrWhiteSpace(name)) && (!name.StartsWith("RWY", StringComparison.OrdinalIgnoreCase));

    private static string? FirstTaxiwayName(GroundNode node) => TaxiwayNamesOf(node).FirstOrDefault();

    // The taxiway of the route segment that ends at the hold's node, else one that starts there, else none.
    private static string? SegmentTaxiway(AirportMapTaxiProbeRoute route, int nodeId)
    {
        TaxiRouteSegment? segment =
            route.Segments.FirstOrDefault(candidate => candidate.ToNodeId == nodeId)
            ?? route.Segments.FirstOrDefault(candidate => candidate.FromNodeId == nodeId);
        return string.IsNullOrWhiteSpace(segment?.TaxiwayName) ? null : segment.TaxiwayName;
    }
}

internal static partial class AirportMapTaxiProbeReadoutLog
{
    [LoggerMessage(Level = LogLevel.Debug, Message = "The editor's map has no node #{NodeId} to label")]
    internal static partial void TheEditorSMapHasNo2(this ILogger logger, int nodeId);
}
