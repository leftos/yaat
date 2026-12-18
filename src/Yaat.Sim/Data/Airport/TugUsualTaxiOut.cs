namespace Yaat.Sim.Data.Airport;

/// <summary>
/// The way a stand usually taxis out: along its lead-out lane (<see cref="RampLaneReposition.LeadOutLane"/>) to the one end of
/// that lane that meets a movement-area taxiway. An end qualifies when an edge there carries a movement-area name other than
/// the lane's, or when it is a Spot node (then the taxiway is the first movement-area name at the spot or one edge beyond it).
/// </summary>
/// <param name="Lane">The stand's lead-out lane, a ramp taxilane.</param>
/// <param name="LaneEnd">The lane's end node that meets the movement area.</param>
/// <param name="Taxiway">The movement-area taxiway met there.</param>
/// <param name="BearingTrueDeg">The bearing of the lane's last straight edge into <paramref name="LaneEnd"/>, degrees true.</param>
internal sealed record UsualTaxiOut(string Lane, GroundNode LaneEnd, string Taxiway, double BearingTrueDeg)
{
    /// <summary>
    /// The usual taxi out from <paramref name="stand"/>; null, with <paramref name="whyNot"/> saying why, when there is no stand,
    /// no lead-out lane or no classification, when the lead-out lane is itself movement area, or when not exactly one of the
    /// lane's ends meets the movement area.
    /// </summary>
    /// <param name="layout">The airport's ground layout.</param>
    /// <param name="stand">The parking node the aircraft left.</param>
    /// <param name="movementArea">The airport's movement-area classification.</param>
    /// <param name="whyNot">Why there is none; empty when there is one.</param>
    /// <returns>The usual taxi out, or null.</returns>
    internal static UsualTaxiOut? Of(AirportGroundLayout layout, GroundNode? stand, MovementAreaClassification? movementArea, out string whyNot)
    {
        if (stand is null)
        {
            whyNot = "no stand";
            return null;
        }

        string? lane = RampLaneReposition.LeadOutLane(stand);
        if ((lane is null) || (movementArea is null))
        {
            whyNot = (lane is null) ? $"stand {stand.Name} has no lead-out lane" : "no movement-area classification";
            return null;
        }

        if (movementArea.IsMovementArea(lane))
        {
            whyNot = $"stand {stand.Name}'s lead-out lane {lane} is a movement-area taxiway";
            return null;
        }

        List<UsualTaxiOut> ends = [.. LaneEnds(layout, lane, movementArea)];
        if (ends.Count == 1)
        {
            whyNot = "";
            return ends[0];
        }

        whyNot =
            (ends.Count == 0)
                ? $"lane {lane} meets no movement-area taxiway at either end"
                : $"lane {lane} meets the movement area at {ends.Count} ends ({string.Join(", ", ends.Select(e => e.Taxiway))})";
        return null;
    }

    /// <summary>Every terminal of the lane's straight-edge chain that meets the movement area.</summary>
    private static IEnumerable<UsualTaxiOut> LaneEnds(AirportGroundLayout layout, string lane, MovementAreaClassification movementArea)
    {
        foreach (GroundNode node in layout.GetNodesOnTaxiway(lane).DistinctBy(n => n.Id))
        {
            if (LaneEdges(node, lane) is not [GroundEdge last])
            {
                continue;
            }

            if (MovementAreaTaxiway(node, lane, movementArea) is { } taxiway)
            {
                yield return new UsualTaxiOut(lane, node, taxiway, GeoMath.BearingTo(last.OtherNode(node).Position, node.Position));
            }
        }
    }

    /// <summary>The lane's straight edges at <paramref name="node"/>.</summary>
    private static List<GroundEdge> LaneEdges(GroundNode node, string lane) =>
        [.. node.Edges.OfType<GroundEdge>().Where(e => e.TaxiwayName.Equals(lane, StringComparison.OrdinalIgnoreCase))];

    /// <summary>
    /// The movement-area taxiway a lane end meets: a name other than the lane's on an edge there, or, at a Spot node, on an
    /// edge one beyond it; null when there is none.
    /// </summary>
    private static string? MovementAreaTaxiway(GroundNode node, string lane, MovementAreaClassification movementArea)
    {
        if (FirstMovementAreaName(node, lane, movementArea) is { } name)
        {
            return name;
        }

        return (node.Type == GroundNodeType.Spot)
            ? node.Edges.Select(e => FirstMovementAreaName(e.OtherNode(node), lane, movementArea)).FirstOrDefault(n => n is not null)
            : null;
    }

    private static string? FirstMovementAreaName(GroundNode node, string lane, MovementAreaClassification movementArea) =>
        node
            .Edges.SelectMany(RampLaneReposition.EdgeNames)
            .FirstOrDefault(n => !n.Equals(lane, StringComparison.OrdinalIgnoreCase) && movementArea.IsMovementArea(n));
}
