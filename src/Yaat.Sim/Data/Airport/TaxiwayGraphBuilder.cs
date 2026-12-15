namespace Yaat.Sim.Data.Airport;

/// <summary>
/// Builds the taxiway graph from processed taxiway LineStrings.
/// Handles intersection detection, node chain management, and edge construction.
/// </summary>
internal static class TaxiwayGraphBuilder
{
    internal static ProcessedTaxiway ProcessTaxiway(
        GeoJsonParser.TaxiwayFeature tw,
        AirportGroundLayout layout,
        CoordinateIndex coordIndex,
        ref int nextNodeId
    )
    {
        var nodeIds = new List<int>();

        for (int i = 0; i < tw.Coords.Count; i++)
        {
            (double lat, double lon) = tw.Coords[i];

            int? existing = coordIndex.FindNearest(lat, lon);
            if (existing is not null)
            {
                nodeIds.Add(existing.Value);
            }
            else
            {
                int id = nextNodeId++;
                var node = new GroundNode
                {
                    Id = id,
                    Position = new LatLon(lat, lon),
                    Type = GroundNodeType.TaxiwayIntersection,
                    Origin = "TaxiwayGraphBuilder:intermediate",
                };
                layout.Nodes[id] = node;
                coordIndex.Add(lat, lon, id);
                nodeIds.Add(id);
            }
        }

        return new ProcessedTaxiway(tw.Name, nodeIds, tw.Coords);
    }

    internal static void DetectIntersections(
        List<ProcessedTaxiway> taxiways,
        AirportGroundLayout layout,
        CoordinateIndex coordIndex,
        ref int nextNodeId
    )
    {
        for (int i = 0; i < taxiways.Count; i++)
        {
            for (int j = i + 1; j < taxiways.Count; j++)
            {
                FindLineStringIntersections(taxiways[i], taxiways[j], layout, coordIndex, ref nextNodeId);
            }
        }

        foreach (ProcessedTaxiway tw in taxiways)
        {
            tw.ApplyQueuedCrossings();
        }
    }

    internal static void BuildEdgesFromTaxiway(ProcessedTaxiway tw, AirportGroundLayout layout)
    {
        for (int i = 0; i < tw.NodeIds.Count - 1; i++)
        {
            int fromId = tw.NodeIds[i];
            int toId = tw.NodeIds[i + 1];

            if (fromId == toId)
            {
                continue;
            }

            if (!layout.Nodes.TryGetValue(fromId, out GroundNode? fromNode) || !layout.Nodes.TryGetValue(toId, out GroundNode? toNode))
            {
                continue;
            }

            // Check for duplicate edge
            bool exists = false;
            foreach (GroundEdge e in layout.Edges)
            {
                if (e.HasNode(fromId) && e.HasNode(toId))
                {
                    if (e.MatchesTaxiway(tw.Name))
                    {
                        exists = true;
                        break;
                    }
                }
            }

            if (exists)
            {
                continue;
            }

            double dist = GeoMath.DistanceNm(fromNode.Position, toNode.Position);

            var edge = new GroundEdge
            {
                Nodes = [fromNode, toNode],
                TaxiwayName = tw.Name,
                DistanceNm = dist,
                Origin = "TaxiwayGraphBuilder:edge",
            };

            layout.Edges.Add(edge);
        }
    }

    private static void FindLineStringIntersections(
        ProcessedTaxiway tw1,
        ProcessedTaxiway tw2,
        AirportGroundLayout layout,
        CoordinateIndex coordIndex,
        ref int nextNodeId
    )
    {
        // Check each segment pair; a crossing that snaps to an existing node adds a point to the scan lines as they are walked
        for (int a = 0; a < tw1.ScanLine.Count - 1; a++)
        {
            for (int b = 0; b < tw2.ScanLine.Count - 1; b++)
            {
                (LatLon Point, double T, double U)? result = GeoMath.SegmentsIntersect(
                    tw1.ScanLine[a].Position,
                    tw1.ScanLine[a + 1].Position,
                    tw2.ScanLine[b].Position,
                    tw2.ScanLine[b + 1].Position
                );

                if (result is null)
                {
                    continue;
                }

                LatLon crossing = result.Value.Point;

                // Check if there's already a node at this location
                int? existing = coordIndex.FindNearest(crossing);
                if (existing is not null)
                {
                    LatLon snapped = layout.Nodes[existing.Value].Position;
                    QueueSnappedCrossing(tw1, existing.Value, a, snapped);
                    QueueSnappedCrossing(tw2, existing.Value, b, snapped);
                    continue;
                }

                int id = nextNodeId++;
                var node = new GroundNode
                {
                    Id = id,
                    Position = crossing,
                    Type = GroundNodeType.TaxiwayIntersection,
                    Origin = $"TaxiwayGraphBuilder:intersection({tw1.Name}/{tw2.Name})",
                };
                layout.Nodes[id] = node;
                coordIndex.Add(crossing, id);

                tw1.TryQueueCrossing(id, a, crossing);
                tw2.TryQueueCrossing(id, b, crossing);
            }
        }
    }

    private static void QueueSnappedCrossing(ProcessedTaxiway tw, int nodeId, int scanIndex, LatLon position)
    {
        if (tw.TryQueueCrossing(nodeId, scanIndex, position))
        {
            tw.BendScanLine(scanIndex, position);
        }
    }
}

/// <summary>
/// A taxiway LineString after initial node processing. Intersection detection walks <see cref="ScanLine"/> and queues the nodes it
/// finds; <see cref="ApplyQueuedCrossings"/> then puts them into <see cref="NodeIds"/> in travel order.
/// </summary>
internal sealed class ProcessedTaxiway(string name, List<int> nodeIds, IReadOnlyList<(double Lat, double Lon)> coords)
{
    private readonly List<QueuedCrossing> _queue = [];

    public string Name { get; } = name;

    /// <summary>The node chain: one node per drawn vertex until the queued crossings are applied.</summary>
    public List<int> NodeIds { get; } = nodeIds;

    /// <summary>The drawn line.</summary>
    public IReadOnlyList<(double Lat, double Lon)> Coords { get; } = coords;

    /// <summary>
    /// The line crossings are looked for on: a copy of the drawn line that also passes through every existing node a crossing
    /// snapped to. Each point carries the index of the drawn segment that starts at it or that it was added to.
    /// </summary>
    public List<ScanPoint> ScanLine { get; } = [.. coords.Select((c, i) => new ScanPoint(new LatLon(c.Lat, c.Lon), i))];

    /// <summary>Queues a node for the chain unless the chain or the queue already holds it.</summary>
    /// <param name="nodeId">The crossing's node.</param>
    /// <param name="scanIndex">The scan-line segment the crossing was found on.</param>
    /// <param name="position">The node's position.</param>
    /// <returns>True when the node was queued.</returns>
    public bool TryQueueCrossing(int nodeId, int scanIndex, LatLon position)
    {
        if (NodeIds.Contains(nodeId) || _queue.Exists(q => q.NodeId == nodeId))
        {
            return false;
        }

        int segment = ScanLine[scanIndex].SegmentIndex;
        _queue.Add(new QueuedCrossing(segment, FractionAlongSegment(segment, position), nodeId));
        return true;
    }

    /// <summary>Makes the scan line pass through a node a crossing snapped to.</summary>
    /// <param name="scanIndex">The scan-line segment the crossing was found on.</param>
    /// <param name="position">The node's position.</param>
    public void BendScanLine(int scanIndex, LatLon position) =>
        ScanLine.Insert(scanIndex + 1, new ScanPoint(position, ScanLine[scanIndex].SegmentIndex));

    /// <summary>Puts the queued nodes between the end vertices of their drawn segments, in travel order, and empties the queue.</summary>
    public void ApplyQueuedCrossings()
    {
        ILookup<int, int> bySegment = _queue.OrderBy(q => q.Along).ToLookup(q => q.SegmentIndex, q => q.NodeId);
        List<int> chain = [.. NodeIds.SelectMany((vertexId, i) => bySegment[i].Prepend(vertexId))];
        NodeIds.Clear();
        NodeIds.AddRange(chain);
        _queue.Clear();
    }

    /// <summary>
    /// Where a position projects onto a drawn segment, 0 at its start and 1 at its end. Not clamped, so nodes snapped just past an
    /// end still order among themselves.
    /// </summary>
    private double FractionAlongSegment(int segment, LatLon position)
    {
        (double startLat, double startLon) = Coords[segment];
        (double endLat, double endLon) = Coords[segment + 1];
        double lonScale = Math.Cos(startLat * Math.PI / 180.0);
        double dLat = endLat - startLat;
        double dLon = (endLon - startLon) * lonScale;
        double along = ((position.Lat - startLat) * dLat) + ((position.Lon - startLon) * lonScale * dLon);
        return along / ((dLat * dLat) + (dLon * dLon));
    }

    /// <summary>A point of the scan line and the drawn segment it belongs to.</summary>
    internal readonly record struct ScanPoint(LatLon Position, int SegmentIndex);

    private readonly record struct QueuedCrossing(int SegmentIndex, double Along, int NodeId);
}
