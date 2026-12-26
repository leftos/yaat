namespace Yaat.LayoutInspector;

public sealed class TextFormatter(TextWriter w) : IFormatter
{
    public void WriteOverview(OverviewResult result)
    {
        w.WriteLine($"Airport: {result.AirportId}");
        w.WriteLine();
        if (result.RunwayWidths.Count > 0)
        {
            w.Write("Runway widths: ");
            w.WriteLine(string.Join(", ", result.RunwayWidths.Select(rw => $"{rw.Name}={rw.WidthFt:F0}ft")));
        }

        w.WriteLine();
        w.WriteLine($"Nodes: {result.NodeCount} total");
        foreach ((string? type, int count) in result.NodeCountsByType.OrderBy(kv => kv.Key))
        {
            w.WriteLine($"  {type}: {count}");
        }

        w.WriteLine();
        w.WriteLine($"Edges: {result.EdgeCount} straight, {result.ArcCount} arcs");
        w.WriteLine();
        w.WriteLine($"Taxiways: {string.Join(", ", result.TaxiwayNames)}");
        w.WriteLine($"Runways: {string.Join(", ", result.RunwayNames)}");
    }

    public void WriteTaxiway(TaxiwayResult result)
    {
        w.WriteLine($"Taxiway {result.Name}: {result.Nodes.Count} nodes, {result.HoldShortCount} hold-shorts");
        if (result.ConnectedTaxiways.Count > 0)
        {
            w.WriteLine($"  Connects to: {string.Join(", ", result.ConnectedTaxiways)}");
        }

        if (result.Intersections.Count > 0)
        {
            w.WriteLine();
            w.WriteLine("  Intersections:");
            foreach (TaxiwayIntersectionInfo ix in result.Intersections)
            {
                w.WriteLine($"    {result.Name}/{ix.OtherTaxiway} at #{ix.NodeId}");
            }
        }

        w.WriteLine();
        foreach (NodeInfo node in result.Nodes)
        {
            WriteNodeCompact(node);
        }
    }

    public void WriteRunway(RunwayResult result)
    {
        w.WriteLine($"Runway {result.Designator}:");
        w.WriteLine($"  Centerline nodes: {result.CenterlineNodes.Count}");
        w.WriteLine($"  Hold-short nodes: {result.HoldShortNodes.Count}");
        w.WriteLine();
        w.WriteLine("  Centerline:");
        foreach (NodeInfo node in result.CenterlineNodes)
        {
            WriteNodeCompact(node, "    ");
        }

        w.WriteLine();
        w.WriteLine("  Hold-shorts:");
        foreach (NodeInfo node in result.HoldShortNodes)
        {
            WriteNodeCompact(node, "    ");
        }
    }

    public void WriteNode(NodeInfo node)
    {
        w.WriteLine($"Node {node.Id}: {node.Type}");
        w.WriteLine($"  Lat: {node.Latitude:F6}  Lon: {node.Longitude:F6}");
        w.WriteLine($"  Name: {node.Name ?? "(none)"}");
        w.WriteLine($"  RunwayId: {node.RunwayId ?? "(none)"}");
        if (node.HeadingDeg is not null)
        {
            w.WriteLine($"  Heading: {node.HeadingDeg:F0}°");
        }

        if (node.Origin is not null)
        {
            w.WriteLine($"  Origin: {node.Origin}");
        }

        w.WriteLine();
        w.WriteLine($"  Edges ({node.Edges.Count}):");
        foreach (EdgeInfo e in node.Edges)
        {
            string neighbor = $"[{e.NeighborType}";
            if (e.NeighborName is not null)
            {
                neighbor += $" \"{e.NeighborName}\"";
            }

            if (e.NeighborRunwayId is not null)
            {
                neighbor += $" rwy={e.NeighborRunwayId}";
            }

            neighbor += "]";
            string edgeType = e.IsArc ? " [arc]" : "";
            string bearingStr = $" bearing={e.BearingDeg:F1}°";

            string arcStr = "";
            if (e.Arc is { } a)
            {
                arcStr =
                    $"\n      arc: names=[{string.Join(",", a.TaxiwayNames)}] radius={a.MinRadiusOfCurvatureFt:F0}ft"
                    + $" maxSafe={a.MaxSafeSpeedKts:F1}kt tangent={a.TangentAtParentDeg:F1}°"
                    + $" len={a.ArcLengthNm:F4}nm";
            }

            string originStr = (e.Origin is not null) ? $"\n      origin: {e.Origin}" : "";
            w.WriteLine($"    -> Node {e.NeighborId} via {e.TaxiwayName} ({e.DistanceNm:F4}nm){edgeType}{bearingStr}  {neighbor}{arcStr}{originStr}");
        }
    }

    public void WriteNodeAngles(NodeAnglesResult result)
    {
        w.WriteLine($"  Edge-pair angles ({result.Pairs.Count}, tightest turn first):");
        foreach (EdgePairAngle p in result.Pairs)
        {
            string bridge;
            if (p.Bridge is null)
            {
                bridge = "bridge=none (connected only through this node)";
            }
            else if (p.Bridge.BridgeTaxiways.Count == 0)
            {
                bridge = $"bridge=direct ({p.Bridge.Hops} hop, {p.Bridge.DistanceFt:F0}ft)";
            }
            else
            {
                bridge =
                    $"bridge via [{string.Join(",", p.Bridge.BridgeTaxiways)}] "
                    + $"({p.Bridge.Hops} hops, {p.Bridge.DistanceFt:F0}ft, nodes {string.Join("->", p.Bridge.NodeIds)})";
            }

            w.WriteLine(
                $"    {p.TaxiwayA}(->{p.NeighborA}) / {p.TaxiwayB}(->{p.NeighborB}): "
                    + $"fan={p.FanAngleDeg:F1}° turn={p.TurnAngleDeg:F1}°  {bridge}"
            );
        }

        w.WriteLine();
    }

    public void WriteExits(ExitsResult result)
    {
        w.WriteLine($"Exits for runway {result.Designator}: {result.Exits.Count} found");
        w.WriteLine();
        foreach (ExitCandidate e in result.Exits)
        {
            string angle = (e.AngleDeg is not null) ? $"{e.AngleDeg:F0}°" : "?";
            string hs = e.IsHighSpeed ? "  [high-speed]" : "";
            w.WriteLine(
                $"  Centerline {e.CenterlineNodeId} -> HS {e.HoldShortNodeId} via {e.Taxiway, -3} angle={angle, -5} side={e.Side, -5}{hs}  dist={e.TotalDistanceNm:F4}nm"
            );
        }

        w.WriteLine();
        w.WriteLine($"High-speed exits: {result.HighSpeedLeft} Left, {result.HighSpeedRight} Right");
        w.WriteLine($"Avg parking dist: Left={result.AvgParkingDistLeft:F4}nm, Right={result.AvgParkingDistRight:F4}nm");
        w.WriteLine($"Reachable parking: Left={result.ReachableParkingLeft}, Right={result.ReachableParkingRight}");
        if (result.ParallelHsSide is not null)
        {
            w.WriteLine($"Parallel runway HS side: {result.ParallelHsSide}");
        }

        w.WriteLine($"Inferred default side: {result.InferredDefaultSide ?? "(none)"}");
    }

    public void WriteBfsPath(BfsPathResult result)
    {
        w.WriteLine($"BFS from node {result.FromNodeId}, taxiway={result.Taxiway}, looking for RunwayHoldShort");
        w.WriteLine();
        for (int i = 0; i < result.Steps.Count; i++)
        {
            BfsStep step = result.Steps[i];
            w.WriteLine($"  Step {i + 1}: Node {step.NodeId} -- {step.NodeType} (depth {step.Depth})");
            foreach (BfsEdgeExplored e in step.EdgesExplored)
            {
                w.WriteLine($"    Edge -> {e.NeighborId} via {e.TaxiwayName} ({e.DistanceNm:F4}nm) [{e.NeighborType}] -- {e.Action} ({e.Reason})");
            }

            w.WriteLine();
        }

        if (result.FoundPath is not null)
        {
            w.WriteLine("  Result: PATH FOUND");
            w.WriteLine($"    {string.Join(" -> ", result.FoundPath)} (RunwayHoldShort, rwy={result.HoldShortRunwayId})");
            w.WriteLine($"    Total distance: {result.TotalDistanceNm:F4}nm");
        }
        else
        {
            w.WriteLine("  Result: NO PATH FOUND");
        }
    }

    public void WriteNodeList(string title, List<NodeInfo> nodes)
    {
        w.WriteLine($"{title}: {nodes.Count}");
        w.WriteLine();
        foreach (NodeInfo node in nodes)
        {
            WriteNodeCompact(node);
        }
    }

    public void WriteIntersection(IntersectionResult result)
    {
        w.WriteLine($"Intersection {result.Taxiway1}/{result.Taxiway2}: {result.Nodes.Count} node(s)");
        w.WriteLine();
        foreach (NodeInfo node in result.Nodes)
        {
            WriteNode(node);
            w.WriteLine();
        }
    }

    public void WriteNodeDistance(NodeDistanceResult result)
    {
        w.WriteLine(
            $"Distance #{result.FromNodeId} → #{result.ToNodeId}: {result.StraightLineFt:F1} ft ({result.StraightLineNm:F4} nm) straight-line, "
                + $"bearing {result.BearingDeg:F1}°"
        );
    }

    public void WritePathDistance(PathDistanceResult result)
    {
        w.WriteLine(
            $"Path distance [{string.Join(" → ", result.NodeIds.Select(n => $"#{n}"))}]: {result.TotalFt:F1} ft ({result.TotalNm:F4} nm), "
                + $"heading range {result.HeadingRangeDeg:F1}°, total turn {result.TotalTurnDeg:F1}°"
        );
        foreach (PathDistanceLeg leg in result.Legs)
        {
            string note = leg.Mode == "straight" ? "  (no direct edge — straight-line)" : "";
            w.WriteLine($"  #{leg.FromNodeId, 5} → #{leg.ToNodeId, -5} {leg.Ft, 8:F1} ft  brg {leg.BearingDeg, 5:F1}°  [{leg.Mode}]{note}");
        }
    }

    public void WriteValidation(ValidationResult result)
    {
        w.WriteLine($"Validation: {result.WarningCount} warning(s)");
        foreach (ValidationWarningDto warning in result.Warnings)
        {
            string origin = (warning.Origin is not null) ? $" (origin: {warning.Origin})" : "";
            w.WriteLine($"  [{warning.Code}] {warning.Message}{origin}");
        }
    }

    public void WritePathfinder(PathfinderResult result)
    {
        w.WriteLine($"Pathfinder: from node {result.FromNodeId}, taxiways [{string.Join(" ", result.Taxiways)}]");
        w.WriteLine();
        foreach (string line in result.DiagnosticLog)
        {
            w.WriteLine(line);
        }

        w.WriteLine();
        if (result.Segments is null)
        {
            w.WriteLine($"RESULT: no route (reason: {result.FailReason ?? "null"})");
        }
        else
        {
            w.WriteLine($"RESULT: {result.Segments.Count} segments");
            foreach (PathfinderSegment seg in result.Segments)
            {
                w.WriteLine($"  {seg.TaxiwayName}: {seg.FromNodeId} -> {seg.ToNodeId}");
            }
        }

        if (result.HoldShorts is not null)
        {
            w.WriteLine();
            w.WriteLine($"HOLD-SHORTS: {result.HoldShorts.Count}");
            foreach (PathfinderHoldShort hs in result.HoldShorts)
            {
                string cleared = hs.IsCleared ? " cleared" : "";
                w.WriteLine($"  #{hs.NodeId} {hs.TargetName ?? "(none)"} ({hs.Reason}){cleared}");
            }
        }

        // The route's own warnings — the connector notifications, unauthorized-taxiway warnings and
        // turn-hint advisories the controller's TAXI echo carries. Printed last so the segment list
        // and the warning that explains it stay together.
        if (result.Warnings is not null)
        {
            w.WriteLine();
            w.WriteLine($"WARNINGS: {result.Warnings.Count}");
            foreach (string warning in result.Warnings)
            {
                w.WriteLine($"  {warning}");
            }
        }
    }

    private void WriteNodeCompact(NodeInfo n, string indent = "  ")
    {
        string label = (n.Name is not null) ? $" \"{n.Name}\"" : "";
        string rwy = (n.RunwayId is not null) ? $" rwy={n.RunwayId}" : "";
        string heading = (n.HeadingDeg is not null) ? $" hdg={n.HeadingDeg:F0}" : "";
        string arcs = (n.ArcCount > 0) ? $" arcs={n.ArcCount}" : "";
        w.WriteLine($"{indent}#{n.Id} {n.Type}{label}{rwy}{heading} ({n.Latitude:F6}, {n.Longitude:F6}) -- {n.Edges.Count} edges{arcs}");
    }
}
