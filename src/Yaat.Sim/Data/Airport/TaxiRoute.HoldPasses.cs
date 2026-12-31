namespace Yaat.Sim.Data.Airport;

/// <summary>
/// Which pass of a hold-short bar binds. A route keeps one <see cref="HoldShortPoint"/> per node, yet can meet a runway's bar
/// twice: leaving the runway, and coming back to cross it. Only the second holds the aircraft
/// (<see cref="HoldShortPoint.ExemptFromNodeId"/>).
/// </summary>
public sealed partial class TaxiRoute
{
    /// <summary>The hold short at <paramref name="nodeId"/>, whichever pass it binds on; null when the route has none there.</summary>
    public HoldShortPoint? HoldOfNode(int nodeId)
    {
        // A loop, not Find: this is read several times a tick, and a capturing lambda would allocate each time.
        foreach (HoldShortPoint hold in HoldShortPoints)
        {
            if (hold.NodeId == nodeId)
            {
                return hold;
            }
        }

        return null;
    }

    /// <summary>
    /// The hold short that binds an aircraft reaching the end of segment <paramref name="segmentIndex"/>; null when there is none,
    /// or when the segment leaves the runway over the bar.
    /// </summary>
    public HoldShortPoint? HoldAtSegmentEnd(int segmentIndex)
    {
        TaxiRouteSegment segment = Segments[segmentIndex];
        return (HoldOfNode(segment.ToNodeId) is { } hold) && (hold.ExemptFromNodeId != segment.FromNodeId) ? hold : null;
    }

    /// <summary>
    /// The hold short that binds an aircraft standing on the route's start node; null when there is none, or when the route starts
    /// by leaving the runway over the bar.
    /// </summary>
    public HoldShortPoint? HoldAtStart()
    {
        if (Segments.Count == 0)
        {
            return null;
        }

        int startNodeId = Segments[0].FromNodeId;
        return (HoldOfNode(startNodeId) is { } hold) && (hold.ExemptFromNodeId != startNodeId) ? hold : null;
    }

    /// <summary>
    /// The hold short that binds the next time the route, from <see cref="CurrentSegmentIndex"/> on, reaches
    /// <paramref name="nodeId"/>; null when there is none, or when that next pass leaves the runway over the bar. The hold itself
    /// when no segment ahead ends there.
    /// </summary>
    public HoldShortPoint? HoldAtNextPass(int nodeId)
    {
        if (HoldOfNode(nodeId) is not { ExemptFromNodeId: { } exemptFrom } hold)
        {
            return HoldOfNode(nodeId);
        }

        for (int i = Math.Max(0, CurrentSegmentIndex); i < Segments.Count; i++)
        {
            if (Segments[i].ToNodeId == nodeId)
            {
                return Segments[i].FromNodeId == exemptFrom ? null : hold;
            }
        }

        return hold;
    }

    /// <summary>
    /// Whether the route has a hold short at <paramref name="nodeId"/> that does not hold the aircraft the next time it gets there: it
    /// is cleared, or that pass leaves the runway over the bar.
    /// </summary>
    public bool PassesHoldFreely(int nodeId) => (HoldOfNode(nodeId) is { } hold) && (hold.IsCleared || (HoldAtNextPass(nodeId) is null));

    /// <summary>
    /// The first segment that leaves the bar <paramref name="approachNodeId"/> into a crossing, and the first at or after it that ends
    /// at <paramref name="targetNodeId"/>; null when the route lacks either. A segment that leaves the bar on the way out of the
    /// runway (<see cref="IsExitPass"/>) starts no crossing: the route comes back over that bar later.
    /// </summary>
    internal (int EntryIndex, int ExitIndex)? CrossingSegments(int approachNodeId, int targetNodeId)
    {
        int entryIndex = -1;
        for (int i = 0; i < Segments.Count; i++)
        {
            if ((entryIndex < 0) && (Segments[i].FromNodeId == approachNodeId) && !IsExitPass(i - 1))
            {
                entryIndex = i;
            }

            if ((entryIndex >= 0) && (Segments[i].ToNodeId == targetNodeId))
            {
                return (entryIndex, i);
            }
        }

        return null;
    }

    /// <summary>
    /// Whether segment <paramref name="segmentIndex"/> ends at <paramref name="bar"/>'s node on a pass that does not leave the runway
    /// over it. Read by node, so a bar that is not one of the route's own hold shorts is judged too.
    /// </summary>
    public bool ReachesBarAtSegmentEnd(int segmentIndex, HoldShortPoint bar) =>
        (Segments[segmentIndex].ToNodeId == bar.NodeId) && !IsExitPass(segmentIndex);

    /// <summary>
    /// Whether the route leaves a runway over the bar at the end of segment <paramref name="segmentIndex"/>
    /// (<see cref="RouteRunwayBar.StartSegmentIndex"/> for the bar it starts on) and its hold short is exempt on that pass.
    /// </summary>
    public bool IsExitPass(int segmentIndex)
    {
        if (segmentIndex == RouteRunwayBar.StartSegmentIndex)
        {
            int startNodeId = Segments[0].FromNodeId;
            return HoldOfNode(startNodeId)?.ExemptFromNodeId == startNodeId;
        }

        TaxiRouteSegment segment = Segments[segmentIndex];
        return HoldOfNode(segment.ToNodeId)?.ExemptFromNodeId == segment.FromNodeId;
    }

    /// <summary>
    /// The hold short at <paramref name="nodeId"/> when a pass from <see cref="CurrentSegmentIndex"/> on binds, null otherwise.
    /// </summary>
    public HoldShortPoint? HoldAhead(int nodeId) =>
        (HoldOfNode(nodeId) is { } hold) && (BindingSegmentIndexAhead(hold) != int.MaxValue) ? hold : null;

    /// <summary>
    /// The index of the first segment from <see cref="CurrentSegmentIndex"/> on that ends at <paramref name="hold"/> and does not
    /// leave the runway over it, or <see cref="int.MaxValue"/> when none does.
    /// </summary>
    public int BindingSegmentIndexAhead(HoldShortPoint hold)
    {
        for (int i = Math.Max(0, CurrentSegmentIndex); i < Segments.Count; i++)
        {
            if ((Segments[i].ToNodeId == hold.NodeId) && (Segments[i].FromNodeId != hold.ExemptFromNodeId))
            {
                return i;
            }
        }

        return int.MaxValue;
    }

    /// <summary>
    /// Sets each hold short's <see cref="HoldShortPoint.ExemptFromNodeId"/> from the whole route. Only for a route being built: a
    /// preview or a cut shares its hold shorts with the route it came from, and would judge them on part of the way.
    /// </summary>
    /// <param name="layout">The airport's ground layout.</param>
    public void StampExitPasses(AirportGroundLayout layout)
    {
        IReadOnlyList<RouteRunwayBar> rows = RouteRunwayBars.Of(layout, Segments);
        foreach (HoldShortPoint hold in HoldShortPoints)
        {
            // A departure holds at its runway's bar whichever side it comes from.
            hold.ExemptFromNodeId = hold.Reason == HoldShortReason.DestinationRunway ? null : ExitPassArrival(rows, hold.NodeId);
        }
    }

    /// <summary>
    /// The node the exit pass over the bar <paramref name="nodeId"/> arrives from. Null when the route does not both leave the
    /// runway and enter it there, or when an entry arrives from that same node, which an exemption would let through.
    /// </summary>
    private int? ExitPassArrival(IReadOnlyList<RouteRunwayBar> rows, int nodeId)
    {
        List<RouteRunwayBar> passes = [.. rows.Where(row => row.NodeId == nodeId)];
        if (passes.Find(row => row.Role == RunwayBarRole.Exit) is not { } exit)
        {
            return null;
        }

        int arrival = ArrivalNode(exit);
        List<RouteRunwayBar> entries = passes.FindAll(row => row.IsEntry);
        return (entries.Count > 0) && entries.TrueForAll(entry => ArrivalNode(entry) != arrival) ? arrival : null;
    }

    private int ArrivalNode(RouteRunwayBar pass) =>
        pass.SegmentIndex == RouteRunwayBar.StartSegmentIndex ? pass.NodeId : Segments[pass.SegmentIndex].FromNodeId;
}
