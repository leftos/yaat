using Microsoft.Extensions.Logging;

namespace Yaat.Sim.Data.Airport;

/// <summary>
/// Factory for creating virtual ground nodes — navigation targets that exist along graph edges
/// but aren't part of the airport layout. Virtual nodes are first-class <see cref="GroundNode"/>
/// instances with negative ids derived from the position, so the same point yields the same id in
/// every process and after a snapshot restore, and virtual edges connecting them to real nodes.
/// </summary>
public static class VirtualNode
{
    private static readonly ILogger Log = SimLog.CreateLogger("VirtualNode");

    /// <summary>The least negative id a position can hash to — below every layout node id and the small negative sentinels.</summary>
    private const int FirstId = -101;

    /// <summary>Positions are quantised to this many degrees before hashing: two points inside one cell are ~1 cm apart.</summary>
    private const double PositionQuantumDeg = 1e-7;

    private const ulong FnvOffsetBasis = 14695981039346656037UL;

    private const ulong FnvPrime = 1099511628211UL;

    /// <summary>
    /// Create a <see cref="GroundNode"/> at the given position with a negative id derived from that position.
    /// </summary>
    public static GroundNode Create(double latitude, double longitude)
    {
        return new GroundNode
        {
            Id = IdFor(latitude, longitude),
            Position = new LatLon(latitude, longitude),
            Type = GroundNodeType.TaxiwayIntersection,
            Origin = "VirtualNode:created",
        };
    }

    /// <summary>
    /// The id for a position: FNV-1a 64 over the latitude and longitude quantised to
    /// <see cref="PositionQuantumDeg"/>, folded into <c>[0, int.MaxValue - 101)</c> and reflected below
    /// <see cref="FirstId"/>. A pure function of the position, and of nothing else: a free-space leg's
    /// negative from-node id is serialised into every snapshot, so an id minted from a process-global
    /// counter makes two same-seed runs disagree byte-for-byte and makes a restore rebuild the same point
    /// under a different id. <c>string.GetHashCode</c> and <c>HashCode.Combine</c> are randomised per
    /// process and cannot be used here.
    ///
    /// <para>
    /// Unique per POSITION, not per node: two virtual nodes created at the same point share one id, which is
    /// the design — the same point is the same navigation target however many times it is minted. Stability
    /// across a snapshot therefore rests on the latitude and longitude round-tripping exactly as doubles,
    /// which the JSON and MessagePack serialisers in use do; a serialiser that rounded them would re-mint the
    /// point under a different id.
    /// </para>
    /// </summary>
    private static int IdFor(double latitude, double longitude)
    {
        ulong hash = HashInt64(FnvOffsetBasis, (long)Math.Round(latitude / PositionQuantumDeg));
        hash = HashInt64(hash, (long)Math.Round(longitude / PositionQuantumDeg));

        uint folded = (uint)(hash ^ (hash >> 32));
        int index = (int)(folded % (uint)(int.MaxValue + FirstId));
        return FirstId - index;
    }

    /// <summary>Fold the eight bytes of <paramref name="value"/> into <paramref name="hash"/> (FNV-1a 64).</summary>
    private static ulong HashInt64(ulong hash, long value)
    {
        ulong bits = (ulong)value;
        for (int i = 0; i < 8; i++)
        {
            hash ^= (bits >> (i * 8)) & 0xFF;
            hash *= FnvPrime;
        }

        return hash;
    }

    private const string EdgeOrigin = "VirtualNode:edge";

    /// <summary>
    /// Create a virtual edge connecting two nodes with populated node references.
    /// </summary>
    public static GroundEdge CreateEdge(GroundNode nodeA, GroundNode nodeB, string taxiwayName)
    {
        double dist = GeoMath.DistanceNm(nodeA.Position, nodeB.Position);
        return new GroundEdge
        {
            Nodes = [nodeA, nodeB],
            TaxiwayName = taxiwayName,
            DistanceNm = dist,
            Origin = EdgeOrigin,
        };
    }

    /// <summary>True for an edge made by <see cref="CreateEdge"/> — a free-space leg the layout never held.</summary>
    public static bool IsVirtualEdge(IGroundEdge edge) => string.Equals(edge.Origin, EdgeOrigin, StringComparison.Ordinal);

    /// <summary>True for a node <see cref="Create"/> made, outside the layout graph: its id is negative.</summary>
    public static bool IsVirtualNode(GroundNode node) => node.Id < 0;

    /// <summary>
    /// Create a <see cref="TaxiRouteSegment"/> from <paramref name="fromNode"/> to
    /// <paramref name="toNode"/> with a virtual edge. The segment carries full node references
    /// so the navigator can resolve coordinates without layout lookups.
    /// </summary>
    public static TaxiRouteSegment CreateSegment(GroundNode fromNode, GroundNode toNode, string taxiwayName)
    {
        GroundEdge edge = CreateEdge(fromNode, toNode, taxiwayName);
        return new TaxiRouteSegment { TaxiwayName = taxiwayName, Edge = edge.Directed(fromNode, toNode) };
    }

    /// <summary>
    /// Offset BACKWARD from a node along the route toward the approach direction.
    /// Walks route segments in reverse if the offset exceeds the immediate approach edge.
    /// Used for hold-short setbacks where the aircraft stops before reaching the node.
    ///
    /// The two clamps the walk applies — at a runway hold-short line and at the route's virtual start — come from
    /// <paramref name="stopKind"/>, which names the kind of bar the caller is placing a stop for; see
    /// <see cref="HoldShortStopKind"/> for what each kind does and why.
    /// </summary>
    public static GroundNode OffsetBefore(AirportGroundLayout layout, TaxiRoute route, int nodeId, double offsetNm, HoldShortStopKind stopKind)
    {
        if (!layout.Nodes.TryGetValue(nodeId, out GroundNode? node))
        {
            return Create(0, 0);
        }

        bool stopAtRunwayHoldShort = stopKind is HoldShortStopKind.TaxiwayJustPastRunway;
        bool clampToVirtualStart = stopKind is not HoldShortStopKind.Runway;

        double remaining = offsetNm;
        int currentId = nodeId;
        GroundNode currentNode = node;
        double lastBearing = double.NaN;
        int? segmentIndex = PassAfterExit(route, nodeId);

        while (remaining > 0)
        {
            if (ApproachEdgeOf(route, currentId, segmentIndex) is not { } approachEdge)
            {
                break;
            }

            segmentIndex--;

            GroundNode approachNode = approachEdge.FromNode;
            var arc = approachEdge.Edge as GroundArc;
            double edgeLen = ApproachLengthNm(arc, currentNode, approachNode);
            lastBearing = GeoMath.BearingTo(currentNode.Position, approachNode.Position);

            if (edgeLen < 1e-9)
            {
                currentId = approachNode.Id;
                currentNode = approachNode;
                continue;
            }

            if ((stopAtRunwayHoldShort) && (approachNode.Type == GroundNodeType.RunwayHoldShort) && (remaining > edgeLen))
            {
                // Stopping farther back would land on the runway just crossed. Clamp at the
                // runway hold-short line: the aircraft holds at the downstream taxiway line with
                // its tail over the bars instead of reversing onto the runway.
                return Create(approachNode.Position.Lat, approachNode.Position.Lon);
            }

            if (remaining <= edgeLen)
            {
                return PointBack(arc, currentNode, lastBearing, remaining);
            }

            remaining -= edgeLen;
            currentId = approachNode.Id;
            currentNode = approachNode;
        }

        // The walk ran back to the route's virtual start (a free-space leg shorter than the offset): that is where the
        // aircraft stands, so a taxiway stop goes there. Projecting on behind it would put the stop behind the aircraft.
        // A runway stop instead falls through to the projection below, keeping its setback behind the aircraft.
        if (clampToVirtualStart && IsVirtualNode(currentNode))
        {
            Log.VirtualNodeOffsetBeforeNodeOffsetRanNm(nodeId, remaining);
            return Create(currentNode.Position.Lat, currentNode.Position.Lon);
        }

        // Ran out of route edges — project remaining distance along last known bearing,
        // or fall back to the current node position.
        if ((remaining > 0) && !double.IsNaN(lastBearing))
        {
            (double lat, double lon) = GeoMath.ProjectPointRaw(currentNode.Position.Lat, currentNode.Position.Lon, lastBearing, remaining);
            return Create(lat, lon);
        }

        Log.VirtualNodeOffsetBeforeNoApproachEdgeFor(nodeId);
        return Create(currentNode.Position.Lat, currentNode.Position.Lon);
    }

    /// <summary>
    /// The length (nm) of the route edge from <paramref name="from"/> back to <paramref name="approachNode"/>: a fillet
    /// <paramref name="arc"/> is measured along the curve (<see cref="GroundArc.Locate"/>), since its chord is shorter than the
    /// painted arc; a straight edge is the distance between its nodes.
    /// </summary>
    private static double ApproachLengthNm(GroundArc? arc, GroundNode from, GroundNode approachNode) =>
        arc is not null
            ? arc.Locate(from, approachNode.Position).AlongFt / GeoMath.FeetPerNm
            : GeoMath.DistanceNm(approachNode.Position, from.Position);

    /// <summary>
    /// The stop <paramref name="remainingNm"/> back from <paramref name="from"/> on the edge toward the approach node: along a
    /// fillet <paramref name="arc"/> (<see cref="GroundArc.PointAtFt"/>), so the stop lies on the painted curve, not its chord;
    /// on a straight edge, projected along <paramref name="bearing"/>.
    /// </summary>
    private static GroundNode PointBack(GroundArc? arc, GroundNode from, double bearing, double remainingNm)
    {
        if (arc is not null)
        {
            LatLon onArc = arc.PointAtFt(from, remainingNm * GeoMath.FeetPerNm);
            return Create(onArc.Lat, onArc.Lon);
        }

        (double lat, double lon) = GeoMath.ProjectPointRaw(from.Position.Lat, from.Position.Lon, bearing, remainingNm);
        return Create(lat, lon);
    }

    /// <summary>
    /// Offset FORWARD past a node along the graph, away from the approach direction.
    /// Infers the continuation edge from the graph (prefers same taxiway, falls back to best-aligned).
    /// Used for tail clearance past intersections and hold-short lines.
    /// </summary>
    public static GroundNode OffsetPast(AirportGroundLayout layout, GroundNode node, GroundNode approachFrom, double offsetNm) =>
        OffsetPastCore(layout, node, approachFrom.Position.Lat, approachFrom.Position.Lon, offsetNm);

    /// <summary>
    /// Overload for when the approach direction is a position rather than a node
    /// (e.g., aircraft on runway centerline approaching an exit).
    /// </summary>
    public static GroundNode OffsetPast(
        AirportGroundLayout layout,
        GroundNode node,
        double approachFromLat,
        double approachFromLon,
        double offsetNm
    ) => OffsetPastCore(layout, node, approachFromLat, approachFromLon, offsetNm);

    /// <summary>The runway an aircraft is clearing and its length, which <see cref="OffsetPastShortOfOtherRunways"/> stops the nose by.</summary>
    /// <param name="ClearedRunway">The runway the aircraft is pulling clear of; its own bars never stop the walk.</param>
    /// <param name="AircraftLengthFt">The aircraft's length (ft); its nose is half of it ahead of the reference point.</param>
    public readonly record struct NoseClamp(RunwayIdentifier ClearedRunway, double AircraftLengthFt);

    /// <summary>Where <see cref="OffsetPastShortOfOtherRunways"/> put the reference point.</summary>
    /// <param name="Target">The virtual node the reference point stops at.</param>
    /// <param name="OffsetNm">How far past the start node it stops, along the graph (nm): the offset asked for, or less when clamped.</param>
    /// <param name="HeldShortOfBar">The other runway's hold-short node the nose stops at; null when the offset asked for fits.</param>
    public readonly record struct ClampedOffset(GroundNode Target, double OffsetNm, GroundNode? HeldShortOfBar);

    /// <summary>
    /// <see cref="OffsetPast(AirportGroundLayout, GroundNode, GroundNode, double)"/> for a runway exit or a <c>CLRWY</c> stop: the
    /// offset is cut back so the aircraft's nose stays at or short of the holding position marking of any runway other than
    /// <see cref="NoseClamp.ClearedRunway"/> met on the walk, hold line or short bar (AIM 4-3-21.a/b; 7110.65 3-10-9.b NOTE 1). The
    /// marking is square to the taxiway axis through the bar node (<see cref="RunwayHoldBars.DepthPastMarkingFt"/>), so a nose on the
    /// axis is at the marking when it reaches the node; the stop is aimed <see cref="Phases.Ground.GroundNavigator.SetBackStopMarginFt"/>
    /// short of it, as the navigator aims a set-back bar's stop, so the aircraft comes to rest with its nose at or behind the
    /// marking. The nose comes first: the offset is cut whatever that leaves behind the tail.
    /// </summary>
    public static ClampedOffset OffsetPastShortOfOtherRunways(
        AirportGroundLayout layout,
        GroundNode node,
        GroundNode approachFrom,
        double offsetNm,
        NoseClamp clamp
    )
    {
        double noseReachNm = ((clamp.AircraftLengthFt / 2.0) + Phases.Ground.GroundNavigator.SetBackStopMarginFt) / GeoMath.FeetPerNm;
        double allowedNm = offsetNm;
        GroundNode? heldShortOf = null;
        if (
            (FirstOtherRunwayBarAhead(node, approachFrom.Position, offsetNm + noseReachNm, clamp.ClearedRunway) is { } ahead)
            && ((ahead.DistanceNm - noseReachNm) < offsetNm)
        )
        {
            allowedNm = Math.Max(0.0, ahead.DistanceNm - noseReachNm);
            heldShortOf = ahead.Bar;
        }

        GroundNode target = OffsetPastCore(layout, node, approachFrom.Position.Lat, approachFrom.Position.Lon, allowedNm);
        return new ClampedOffset(target, allowedNm, heldShortOf);
    }

    /// <summary>
    /// The first hold-short node of a runway other than <paramref name="clearedRunway"/> on the walk forward from
    /// <paramref name="node"/> (the walk <see cref="OffsetPastCore"/> takes), with its distance along the graph; null when none lies
    /// within <paramref name="maxNm"/> or the walk ends first.
    /// </summary>
    /// <param name="node">The node the walk starts from.</param>
    /// <param name="approach">Where the walk comes from (defines "forward").</param>
    /// <param name="maxNm">How far to walk (nm).</param>
    /// <param name="clearedRunway">The runway whose own bars never end the walk.</param>
    /// <returns>The bar and its distance along the graph (nm), or null.</returns>
    public static (GroundNode Bar, double DistanceNm)? FirstOtherRunwayBarAhead(
        GroundNode node,
        LatLon approach,
        double maxNm,
        RunwayIdentifier clearedRunway
    )
    {
        const int maxSteps = 64;
        GroundNode currentNode = node;
        LatLon previous = approach;
        double walkedNm = 0.0;
        for (int step = 0; (step < maxSteps) && (walkedNm <= maxNm); step++)
        {
            if (FindContinuationNode(currentNode, previous.Lat, previous.Lon) is not { } nextNode)
            {
                return null;
            }

            walkedNm += GeoMath.DistanceNm(currentNode.Position, nextNode.Position);
            if (
                (walkedNm <= maxNm)
                && (nextNode.Type == GroundNodeType.RunwayHoldShort)
                && (nextNode.RunwayId is { } runway)
                && !runway.Overlaps(clearedRunway)
            )
            {
                return (nextNode, walkedNm);
            }

            previous = currentNode.Position;
            currentNode = nextNode;
        }

        return null;
    }

    private static GroundNode OffsetPastCore(AirportGroundLayout _, GroundNode node, double approachLat, double approachLon, double offsetNm)
    {
        double remaining = offsetNm;
        GroundNode currentNode = node;
        double prevLat = approachLat;
        double prevLon = approachLon;

        while (remaining > 0)
        {
            GroundNode? nextNode = FindContinuationNode(currentNode, prevLat, prevLon);
            if (nextNode is null)
            {
                double forwardBearing = GeoMath.BearingTo(prevLat, prevLon, currentNode.Position.Lat, currentNode.Position.Lon);
                (double lat, double lon) = GeoMath.ProjectPointRaw(currentNode.Position.Lat, currentNode.Position.Lon, forwardBearing, remaining);
                return Create(lat, lon);
            }

            double edgeLen = GeoMath.DistanceNm(currentNode.Position, nextNode.Position);
            if (edgeLen < 1e-9)
            {
                prevLat = currentNode.Position.Lat;
                prevLon = currentNode.Position.Lon;
                currentNode = nextNode;
                continue;
            }

            if (remaining <= edgeLen)
            {
                double bearing = GeoMath.BearingTo(currentNode.Position, nextNode.Position);
                (double lat, double lon) = GeoMath.ProjectPointRaw(currentNode.Position.Lat, currentNode.Position.Lon, bearing, remaining);
                return Create(lat, lon);
            }

            remaining -= edgeLen;
            prevLat = currentNode.Position.Lat;
            prevLon = currentNode.Position.Lon;
            currentNode = nextNode;
        }

        return Create(currentNode.Position.Lat, currentNode.Position.Lon);
    }

    /// <summary>
    /// Finds the next node to continue along from <paramref name="currentNode"/>, away from the
    /// previous position. Prefers edges on the same taxiway; falls back to best-aligned bearing.
    /// Uses <see cref="GroundEdge.OtherNode"/> — requires populated node references.
    /// </summary>
    private static GroundNode? FindContinuationNode(GroundNode currentNode, double prevLat, double prevLon)
    {
        double forwardBearing = GeoMath.BearingTo(prevLat, prevLon, currentNode.Position.Lat, currentNode.Position.Lon);

        // Find the approach edge's taxiway name
        string? approachTaxiway = null;
        double bestApproachAlignment = double.MaxValue;
        double approachBearing = GeoMath.BearingTo(currentNode.Position.Lat, currentNode.Position.Lon, prevLat, prevLon);

        foreach (IGroundEdge edge in currentNode.Edges)
        {
            GroundNode other = edge.OtherNode(currentNode);
            if (other is null)
            {
                continue;
            }

            double edgeBearing = GeoMath.BearingTo(currentNode.Position, other.Position);
            double alignment = GeoMath.AbsBearingDifference(approachBearing, edgeBearing);
            if (alignment < bestApproachAlignment)
            {
                bestApproachAlignment = alignment;
                approachTaxiway = edge.TaxiwayName;
            }
        }

        GroundNode? bestSameTaxiway = null;
        double bestSameTaxiwayAlignment = double.MaxValue;
        GroundNode? bestAny = null;
        double bestAnyAlignment = double.MaxValue;

        foreach (IGroundEdge edge in currentNode.Edges)
        {
            GroundNode otherNode = edge.OtherNode(currentNode);
            if (otherNode is null)
            {
                continue;
            }

            double edgeBearing = GeoMath.BearingTo(currentNode.Position, otherNode.Position);
            double alignment = GeoMath.AbsBearingDifference(forwardBearing, edgeBearing);

            // Skip edges that point back toward where we came from (>90° off forward)
            if (alignment > 90)
            {
                continue;
            }

            if (approachTaxiway is not null && edge.TaxiwayName == approachTaxiway)
            {
                if (alignment < bestSameTaxiwayAlignment)
                {
                    bestSameTaxiwayAlignment = alignment;
                    bestSameTaxiway = otherNode;
                }
            }

            if (alignment < bestAnyAlignment)
            {
                bestAnyAlignment = alignment;
                bestAny = otherNode;
            }
        }

        return bestSameTaxiway ?? bestAny;
    }

    /// <summary>
    /// The segment that reaches <paramref name="nodeId"/> on the pass its hold short binds, when the route first leaves a runway
    /// over that bar (<see cref="HoldShortPoint.ExemptFromNodeId"/>); null for every other node.
    /// </summary>
    private static int? PassAfterExit(TaxiRoute route, int nodeId)
    {
        if (route.HoldOfNode(nodeId)?.ExemptFromNodeId is not { } exemptFrom)
        {
            return null;
        }

        int index = route.Segments.FindIndex(seg => (seg.ToNodeId == nodeId) && (seg.FromNodeId != exemptFrom));
        return index >= 0 ? index : null;
    }

    /// <summary>
    /// The edge a setback walk goes back along from <paramref name="nodeId"/>. A walk on a pass after an exit follows the route's
    /// segments (<paramref name="segmentIndex"/>), since the nodes next to the bar are passed twice too and the first arrival at
    /// them is the exit's.
    /// </summary>
    private static DirectionalEdge? ApproachEdgeOf(TaxiRoute route, int nodeId, int? segmentIndex)
    {
        if (segmentIndex is not { } index)
        {
            return FindApproachEdge(route, nodeId);
        }

        return index >= 0 ? route.Segments[index].Edge : null;
    }

    /// <summary>
    /// The edge the route reaches <paramref name="nodeId"/> along, taken from the route's own segment rather than
    /// <see cref="AirportGroundLayout.Nodes"/>: a free-space approach leg or a ramp-lane cut starts at a virtual node the layout
    /// never holds, and the segment's edge says whether it is a fillet arc.
    /// </summary>
    private static DirectionalEdge? FindApproachEdge(TaxiRoute route, int nodeId)
    {
        foreach (TaxiRouteSegment seg in route.Segments)
        {
            if (seg.ToNodeId == nodeId)
            {
                return seg.Edge;
            }
        }

        return null;
    }
}

/// <summary>
/// What kind of hold-short bar a <see cref="VirtualNode.OffsetBefore"/> walk is placing a stop for. It names the two
/// clamps the walk applies: at a <see cref="GroundNodeType.RunwayHoldShort"/> line, and at the route's virtual start.
/// </summary>
public enum HoldShortStopKind
{
    /// <summary>
    /// A runway crossing, a destination runway, a <see cref="GroundNodeType.RunwayHoldShort"/> node or a spot bar: the
    /// walk is clamped neither to a runway hold-short nor to the route's virtual start. Its half-fuselage setback is
    /// kept projected on behind the aircraft even where the walk overruns the route's free-space start, because a stop
    /// placed on the aircraft itself reads as zero distance ahead of it, and which side of zero that falls is rounding:
    /// the taxi phase would read the line as made on one platform and lost on another.
    /// </summary>
    Runway,

    /// <summary>
    /// A taxiway bar: the walk clamps at the route's virtual start — a free-space leg shorter than the offset ends at
    /// the leg's start, where the aircraft stands, so the stop goes there and the aircraft holds with its tail over the
    /// bars, never projected on behind it — but not at a runway hold-short.
    /// </summary>
    Taxiway,

    /// <summary>
    /// A taxiway bar within a fuselage length past a runway the route crosses: the walk clamps both at the runway
    /// hold-short line, since stopping farther back would land on the runway just crossed and hold the aircraft there
    /// with its tail over the bars instead, and at the route's virtual start.
    /// </summary>
    TaxiwayJustPastRunway,
}

internal static partial class VirtualNodeLog
{
    [LoggerMessage(
        Level = LogLevel.Debug,
        Message = "[VirtualNode] OffsetBefore: node {NodeId} offset ran {RemainingNm:F4} nm past the route's virtual start"
    )]
    internal static partial void VirtualNodeOffsetBeforeNodeOffsetRanNm(this ILogger logger, int nodeId, double remainingNm);

    [LoggerMessage(Level = LogLevel.Debug, Message = "[VirtualNode] OffsetBefore: no approach edge for node {NodeId}")]
    internal static partial void VirtualNodeOffsetBeforeNoApproachEdgeFor(this ILogger logger, int nodeId);
}
