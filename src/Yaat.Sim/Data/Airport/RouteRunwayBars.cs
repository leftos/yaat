namespace Yaat.Sim.Data.Airport;

/// <summary>Which way a route passes a runway's hold-short bar.</summary>
public enum RunwayBarRole
{
    /// <summary>The route meets the bar from outside its runway: the holding position before the runway.</summary>
    Entry,

    /// <summary>The route leaves the runway at the bar, which marks where the aircraft is clear of it (AIM 2-3-5.a.1).</summary>
    Exit,

    /// <summary>The route comes off the runway to the bar and turns back over it: the exit of one pass and the entry of the next.</summary>
    Both,
}

/// <summary>One time a route meets a runway's hold-short bar.</summary>
/// <param name="SegmentIndex">The segment that ends at the bar, or <see cref="StartSegmentIndex"/> for the bar the route starts on.</param>
/// <param name="NodeId">The bar's node.</param>
/// <param name="RunwayId">The runway the bar protects.</param>
/// <param name="Role">Which way the route passes the bar.</param>
public sealed record RouteRunwayBar(int SegmentIndex, int NodeId, RunwayIdentifier RunwayId, RunwayBarRole Role)
{
    /// <summary>The <see cref="SegmentIndex"/> of the bar the route starts on, which no segment ends at.</summary>
    public const int StartSegmentIndex = -1;

    /// <summary>
    /// The row, in the same list, of the other bar of the crossing: for an entry (a <see cref="RunwayBarRole.Both"/> included) the
    /// bar the route leaves the runway by, for an exit the bar it entered by. Null for an entry the route ends on the runway
    /// after, and for an exit from a runway the route started on.
    /// </summary>
    public int? PartnerRow { get; internal set; }

    /// <summary>Whether the route enters the runway at the bar.</summary>
    public bool IsEntry => Role is RunwayBarRole.Entry or RunwayBarRole.Both;

    /// <summary>Whether the route leaves the runway at the bar.</summary>
    public bool IsExit => Role is RunwayBarRole.Exit or RunwayBarRole.Both;

    /// <summary>Whether the route starts on the bar's runway and leaves it here: an exit with no entry before it.</summary>
    public bool LeavesStartRunway => (Role == RunwayBarRole.Exit) && (PartnerRow is null);

    /// <summary>
    /// Whether the bar, met along the route, is one of the route's hold-short points: an entry, or the bar a route that starts on
    /// the runway leaves it by. The far bar of a crossing is none, so the aircraft never stops on the runway it is crossing.
    /// </summary>
    public bool IsHoldPoint => IsEntry || LeavesStartRunway;
}

/// <summary>
/// Says which side of which crossing each runway hold-short bar on a route is, from where the route's nodes lie against the runway's
/// centreline and not from the order the bars come in. Everything that pairs a route's bars reads it. Computed on demand from the
/// layout and the segments; nothing is stored. A runway the layout has no geometry for is paired by order.
/// </summary>
public static class RouteRunwayBars
{
    /// <summary>How much nearer (ft) the centreline than the bar a node must lie to be on the runway's side of the bar.</summary>
    private const double SideToleranceFt = 0.5;

    /// <summary>A route node this close (ft) to the bar tells no direction: the walk goes on to the next one.</summary>
    private const double AtBarFt = 1.0;

    /// <summary>An aircraft this close (ft) to the centreline stands on it, on neither side of the runway.</summary>
    private const double OnCentrelineFt = 10.0;

    /// <summary>Every bar <paramref name="segments"/> meets, in route order, the bar the route starts on first.</summary>
    /// <param name="layout">The airport's ground layout.</param>
    /// <param name="segments">The route's segments.</param>
    /// <returns>One row per time the route meets a bar: a bar met twice has two rows.</returns>
    public static IReadOnlyList<RouteRunwayBar> Of(AirportGroundLayout layout, IReadOnlyList<TaxiRouteSegment> segments)
    {
        var rows = new List<RouteRunwayBar>();
        var openEntries = new Dictionary<RunwayIdentifier, int>();
        for (int i = RouteRunwayBar.StartSegmentIndex; i < segments.Count; i++)
        {
            if (BarAfter(layout, segments, i) is { RunwayId: { } runwayId } bar)
            {
                AddRow(new Walk(layout, segments, rows, openEntries), i, bar, runwayId);
            }
        }

        return rows;
    }

    /// <summary>
    /// The far bar of the crossing a route enters by the bar it meets at the end of segment <paramref name="segmentIndex"/>
    /// (<see cref="RouteRunwayBar.StartSegmentIndex"/> for the one it starts on). Null when it meets no bar there, only leaves a
    /// runway by it, or ends on the runway.
    /// </summary>
    /// <param name="rows">The route's bars (<see cref="Of"/>).</param>
    /// <param name="segmentIndex">The segment that ends at the near bar.</param>
    /// <returns>The far bar's row, or null.</returns>
    public static RouteRunwayBar? FarBarOf(IReadOnlyList<RouteRunwayBar> rows, int segmentIndex) =>
        (rows.FirstOrDefault(row => row.SegmentIndex == segmentIndex) is { IsEntry: true, PartnerRow: { } far }) ? rows[far] : null;

    /// <summary>
    /// The role of <paramref name="bar"/> between the point a route comes from and the one it goes to, null where it starts or ends
    /// at the bar. Null when the layout has no geometry for the bar's runway.
    /// </summary>
    internal static RunwayBarRole? RoleAt(AirportGroundLayout layout, GroundNode bar, LatLon? previous, LatLon? next)
    {
        if (MeasurableRunwayOf(layout, bar) is not { } runway)
        {
            return null;
        }

        bool nextInward = (next is { } to) && IsInward(runway, bar.Position, to);
        if (previous is not { } from)
        {
            return LeadsAway(runway, bar.Position, next) ? RunwayBarRole.Exit : RunwayBarRole.Entry;
        }

        if (!IsInward(runway, bar.Position, from))
        {
            return RunwayBarRole.Entry;
        }

        return nextInward ? RunwayBarRole.Both : RunwayBarRole.Exit;
    }

    /// <summary>
    /// Whether <paramref name="point"/> lies on the other side of the bar's runway from the bar, more than
    /// <see cref="OnCentrelineFt"/> off the centreline, so the way from it to the bar goes over the runway. False when the layout has
    /// no geometry for the runway.
    /// </summary>
    internal static bool IsAcrossRunwayFrom(AirportGroundLayout layout, GroundNode bar, LatLon point)
    {
        if (MeasurableRunwayOf(layout, bar) is not { } runway)
        {
            return false;
        }

        RunwayRectangle rect = RunwayCrossingDetector.BuildRunwayRectangle(runway);
        var threshold = new LatLon(rect.RefLat, rect.RefLon);
        double pointCross = GeoMath.SignedCrossTrackDistanceNm(point, threshold, rect.TrueHeading);
        double barCross = GeoMath.SignedCrossTrackDistanceNm(bar.Position, threshold, rect.TrueHeading);
        return ((pointCross * barCross) < 0.0) && ((Math.Abs(pointCross) * GeoMath.FeetPerNm) > OnCentrelineFt);
    }

    /// <summary>The runway the bar protects, when the layout has it with a centreline to measure against; null otherwise.</summary>
    private static GroundRunway? MeasurableRunwayOf(AirportGroundLayout layout, GroundNode bar) =>
        (bar.RunwayId is { } runwayId) && (layout.FindRunway(runwayId.End1) is { } runway) && HasCentreline(runway) ? runway : null;

    /// <summary>
    /// Whether the runway has a centreline to measure against. A layout read back from a recording can carry runway points with no
    /// coordinates in them, all the same.
    /// </summary>
    private static bool HasCentreline(GroundRunway runway) => (runway.Coordinates.Count >= 2) && (runway.Coordinates[0] != runway.Coordinates[^1]);

    /// <summary>Whether <paramref name="point"/> lies on the runway's side of the bar: nearer the centreline, or over the runway.</summary>
    private static bool IsInward(GroundRunway runway, LatLon bar, LatLon point) =>
        (CentrelineFt(runway, point) < CentrelineFt(runway, bar) - SideToleranceFt)
        || LegCrossesRunway(RunwayCrossingDetector.BuildRunwayRectangle(runway), bar, point);

    /// <summary>
    /// Whether a route that starts on the bar leads away from the runway, leaving the bar behind. One that keeps level with the
    /// runway does not.
    /// </summary>
    private static bool LeadsAway(GroundRunway runway, LatLon bar, LatLon? next) =>
        (next is { } to) && !IsInward(runway, bar, to) && (CentrelineFt(runway, to) > CentrelineFt(runway, bar) + SideToleranceFt);

    /// <summary>
    /// Whether the straight line from <paramref name="from"/> to <paramref name="to"/> has its ends on opposite sides of the
    /// runway's centreline and crosses it inside the runway's length.
    /// </summary>
    internal static bool LegCrossesRunway(RunwayRectangle rect, LatLon from, LatLon to)
    {
        var threshold = new LatLon(rect.RefLat, rect.RefLon);
        double fromCross = GeoMath.SignedCrossTrackDistanceNm(from, threshold, rect.TrueHeading);
        double toCross = GeoMath.SignedCrossTrackDistanceNm(to, threshold, rect.TrueHeading);
        if ((fromCross * toCross) >= 0.0)
        {
            return false;
        }

        double fromAlong = GeoMath.AlongTrackDistanceNm(from, threshold, rect.TrueHeading);
        double toAlong = GeoMath.AlongTrackDistanceNm(to, threshold, rect.TrueHeading);
        double crossingAlong = fromAlong + ((toAlong - fromAlong) * fromCross / (fromCross - toCross));
        return (crossingAlong >= 0.0) && (crossingAlong <= rect.LengthNm);
    }

    /// <summary>What <see cref="Of"/> walks with: the route, the rows so far and, per runway, the entry row still awaiting its exit.</summary>
    private readonly record struct Walk(
        AirportGroundLayout Layout,
        IReadOnlyList<TaxiRouteSegment> Segments,
        List<RouteRunwayBar> Rows,
        Dictionary<RunwayIdentifier, int> OpenEntries
    );

    /// <summary>The runway bar segment <paramref name="index"/> ends at (the route's start node for the start index), or null.</summary>
    private static GroundNode? BarAfter(AirportGroundLayout layout, IReadOnlyList<TaxiRouteSegment> segments, int index)
    {
        if (segments.Count == 0)
        {
            return null;
        }

        int nodeId = (index < 0) ? segments[0].FromNodeId : segments[index].ToNodeId;
        return (layout.Nodes.TryGetValue(nodeId, out GroundNode? node) && (node.Type == GroundNodeType.RunwayHoldShort)) ? node : null;
    }

    private static void AddRow(Walk walk, int index, GroundNode bar, RunwayIdentifier runwayId)
    {
        RunwayBarRole? measured = RoleAt(walk.Layout, bar, NeighbourBefore(walk, index, bar), NeighbourAfter(walk, index, bar));
        bool metBefore = walk.Rows.Exists(row => row.NodeId == bar.Id);
        var row = new RouteRunwayBar(index, bar.Id, runwayId, measured ?? RoleByOrder(walk, bar, runwayId));
        int rowIndex = walk.Rows.Count;
        walk.Rows.Add(row);
        if ((measured is null) && metBefore)
        {
            return;
        }

        PairWithOpenEntry(walk, row, rowIndex);
        bool awaitsExit = (measured is not null) || (index >= 0) || CrossesAfterStart(walk.Segments, walk.Layout, bar.Id, runwayId);
        if (row.IsEntry && awaitsExit)
        {
            walk.OpenEntries[runwayId] = rowIndex;
        }
    }

    /// <summary>Makes <paramref name="row"/>, a bar the route leaves its runway by, the partner of the entry still awaiting its exit.</summary>
    private static void PairWithOpenEntry(Walk walk, RouteRunwayBar row, int rowIndex)
    {
        if ((row.Role == RunwayBarRole.Entry) || !walk.OpenEntries.Remove(row.RunwayId, out int entry))
        {
            return;
        }

        walk.Rows[entry].PartnerRow = rowIndex;
        if (row.Role == RunwayBarRole.Exit)
        {
            row.PartnerRow = entry;
        }
    }

    private static LatLon? NeighbourBefore(Walk walk, int index, GroundNode bar)
    {
        for (int i = index; i >= 0; i--)
        {
            LatLon position = walk.Segments[i].Edge.FromNode.Position;
            if (!IsAtBar(bar, position))
            {
                return position;
            }
        }

        return null;
    }

    private static LatLon? NeighbourAfter(Walk walk, int index, GroundNode bar)
    {
        for (int i = index + 1; i < walk.Segments.Count; i++)
        {
            LatLon position = walk.Segments[i].Edge.ToNode.Position;
            if (!IsAtBar(bar, position))
            {
                return position;
            }
        }

        return null;
    }

    private static bool IsAtBar(GroundNode bar, LatLon position) => (GeoMath.DistanceNm(bar.Position, position) * GeoMath.FeetPerNm) < AtBarFt;

    /// <summary>
    /// The role of a bar of a runway with no geometry: the first bar of the runway is an entry and the next one its exit, and a bar
    /// met again keeps the role it had.
    /// </summary>
    private static RunwayBarRole RoleByOrder(Walk walk, GroundNode bar, RunwayIdentifier runwayId)
    {
        if (walk.Rows.Find(row => row.NodeId == bar.Id) is { } earlier)
        {
            return earlier.Role;
        }

        return walk.OpenEntries.ContainsKey(runwayId) ? RunwayBarRole.Exit : RunwayBarRole.Entry;
    }

    /// <summary>
    /// Whether a route starting at <paramref name="startNodeId"/>, a bar of <paramref name="runwayId"/>, passes over the runway (along
    /// it, or through a node on its centreline) before it meets the runway's next bar, so the two are one crossing. For a runway
    /// with no geometry only. The scan does not stop where the taxiway name changes: a crossing point that is also a taxiway
    /// junction has a bar of another taxiway on its far side.
    /// </summary>
    private static bool CrossesAfterStart(
        IReadOnlyList<TaxiRouteSegment> segments,
        AirportGroundLayout layout,
        int startNodeId,
        RunwayIdentifier runwayId
    )
    {
        bool traversed = false;
        foreach (TaxiRouteSegment segment in segments.Where(s => s.ToNodeId != startNodeId))
        {
            traversed = traversed || IsAlong(segment.Edge.Edge, runwayId);
            if (!layout.Nodes.TryGetValue(segment.ToNodeId, out GroundNode? node))
            {
                continue;
            }

            if ((node.Type == GroundNodeType.RunwayHoldShort) && (node.RunwayId is { } barRunway) && barRunway.Equals(runwayId))
            {
                return traversed;
            }

            traversed = traversed || node.Edges.Exists(edge => IsAlong(edge, runwayId));
        }

        return false;
    }

    private static bool IsAlong(IGroundEdge edge, RunwayIdentifier runwayId) =>
        edge.IsRunwayCenterline && (edge.MatchesRunway(runwayId.End1) || edge.MatchesRunway(runwayId.End2));

    /// <summary>The distance (ft) from <paramref name="point"/> to <paramref name="runway"/>'s centreline polyline.</summary>
    private static double CentrelineFt(GroundRunway runway, LatLon point)
    {
        double best = double.PositiveInfinity;
        for (int i = 0; i + 1 < runway.Coordinates.Count; i++)
        {
            (double lat1, double lon1) = runway.Coordinates[i];
            (double lat2, double lon2) = runway.Coordinates[i + 1];
            best = Math.Min(best, GeoMath.DistanceToSegmentFt(point, new LatLon(lat1, lon1), new LatLon(lat2, lon2)));
        }

        return best;
    }
}
