namespace Yaat.Sim.Data.Airport;

/// <summary>
/// Validates airport ground layout geometry and reports warnings about
/// structural issues — stale node references, degenerate arcs, tangent
/// misalignment, etc. Runs after fillet generation to catch bugs.
/// </summary>
public sealed class LayoutValidator(AirportGroundLayout layout)
{
    /// <summary>A genuine turn arc rounded below this radius (ft) is treated as a degenerate bezier.</summary>
    private const double DegenerateRadiusFt = 5.0;

    private readonly AirportGroundLayout _layout = layout;
    private readonly List<ValidationWarning> _warnings = [];

    /// <summary>Runs every check over the layout and returns the warnings found, in check order.</summary>
    public List<ValidationWarning> Validate()
    {
        _warnings.Clear();
        CheckArcEndpointPositions();
        CheckArcTangentAlignment();
        CheckDegenerateArcRadius();
        CheckSelfLoopEdges();
        CheckOrphanNodes();
        CheckTaxiwayConnectivity();
        return [.. _warnings];
    }

    /// <summary>
    /// Warn if an arc's Nodes[k] position doesn't match the position stored in
    /// layout.Nodes for that ID. This catches stale object references after
    /// node repositioning (e.g., midpoint merges).
    /// </summary>
    private void CheckArcEndpointPositions()
    {
        foreach (GroundArc arc in _layout.Arcs)
        {
            for (int k = 0; k < arc.Nodes.Length; k++)
            {
                GroundNode arcNode = arc.Nodes[k];
                if (!_layout.Nodes.TryGetValue(arcNode.Id, out GroundNode? layoutNode))
                {
                    _warnings.Add(
                        About(
                            "arc-missing-node",
                            $"Arc {arc.TaxiwayName} ({arc.Nodes[0].Id}->{arc.Nodes[1].Id}): "
                                + $"Nodes[{k}] references #{arcNode.Id} which doesn't exist in layout.Nodes",
                            arc
                        )
                    );
                    continue;
                }

                double dLat = Math.Abs(arcNode.Position.Lat - layoutNode.Position.Lat);
                double dLon = Math.Abs(arcNode.Position.Lon - layoutNode.Position.Lon);
                if ((dLat > 1e-9) || (dLon > 1e-9))
                {
                    double dFt = GeoMath.DistanceNm(arcNode.Position, layoutNode.Position) * GeoMath.FeetPerNm;
                    _warnings.Add(
                        About(
                            "arc-stale-node-ref",
                            $"Arc {arc.TaxiwayName} ({arc.Nodes[0].Id}->{arc.Nodes[1].Id}): "
                                + $"Nodes[{k}] (#{arcNode.Id}) at ({arcNode.Position.Lat:F6},{arcNode.Position.Lon:F6}) "
                                + $"but layout.Nodes[{arcNode.Id}] at ({layoutNode.Position.Lat:F6},{layoutNode.Position.Lon:F6}) — "
                                + $"{dFt:F1}ft apart. Stale object reference after node reposition?",
                            arc
                        )
                    );
                }
            }
        }

        // Same check for straight edges
        foreach (GroundEdge edge in _layout.Edges)
        {
            for (int k = 0; k < edge.Nodes.Length; k++)
            {
                GroundNode edgeNode = edge.Nodes[k];
                if (!_layout.Nodes.TryGetValue(edgeNode.Id, out GroundNode? layoutNode))
                {
                    _warnings.Add(
                        About(
                            "edge-missing-node",
                            $"Edge {edge.TaxiwayName} ({edge.Nodes[0].Id}->{edge.Nodes[1].Id}): "
                                + $"Nodes[{k}] references #{edgeNode.Id} which doesn't exist in layout.Nodes",
                            edge
                        )
                    );
                    continue;
                }

                double dLat = Math.Abs(edgeNode.Position.Lat - layoutNode.Position.Lat);
                double dLon = Math.Abs(edgeNode.Position.Lon - layoutNode.Position.Lon);
                if ((dLat > 1e-9) || (dLon > 1e-9))
                {
                    double dFt = GeoMath.DistanceNm(edgeNode.Position, layoutNode.Position) * GeoMath.FeetPerNm;
                    _warnings.Add(
                        About(
                            "edge-stale-node-ref",
                            $"Edge {edge.TaxiwayName} ({edge.Nodes[0].Id}->{edge.Nodes[1].Id}): "
                                + $"Nodes[{k}] (#{edgeNode.Id}) is {dFt:F1}ft from layout.Nodes[{edgeNode.Id}]. "
                                + $"Stale object reference?",
                            edge
                        )
                    );
                }
            }
        }
    }

    /// <summary>
    /// Warn if an arc's tangent direction at an endpoint deviates significantly from
    /// the bearing of the adjacent straight edge at that node. A well-formed fillet arc
    /// should be tangent to the taxiway edge it connects to — the tangent at each endpoint
    /// should roughly align with the straight edge direction.
    /// </summary>
    private void CheckArcTangentAlignment()
    {
        foreach (GroundArc arc in _layout.Arcs)
        {
            CubicBezier bezier = arc.ToBezier();

            for (int k = 0; k < 2; k++)
            {
                // Compare the arc tangent against the stored construction bearing,
                // not adjacent edges. The stored bearing identifies the specific edge
                // the arc was built to be smooth with — scanning all same-taxiway edges
                // produces false positives at nodes with multiple same-taxiway edges
                // radiating in different directions (common in RAMP areas).
                double storedBearing = k == 0 ? arc.EdgeBearingAtNode0Deg : arc.EdgeBearingAtNode1Deg;
                if (storedBearing == 0.0)
                {
                    continue; // No construction data (e.g., manual arc)
                }

                GroundNode node = arc.Nodes[k];
                double t = k == 0 ? 0.0 : 1.0;

                (double dLat, double dLon) = bezier.Derivative(t);
                double cosLat = Math.Cos(node.Position.Lat * (Math.PI / 180.0));
                double tangentBearing = Math.Atan2(dLon * cosLat, dLat) * (180.0 / Math.PI);
                tangentBearing = ((tangentBearing % 360) + 360) % 360;

                // The arc tangent should be parallel or anti-parallel with the
                // construction edge bearing. At t=0 the tangent points toward the
                // intersection (anti-parallel); at t=1 it points away (parallel).
                double diff = GeoMath.AbsBearingDifference(tangentBearing, storedBearing);
                double misalignment = Math.Min(diff, 180.0 - diff);
                if (misalignment > 15)
                {
                    ValidationWarning warning = About(
                        "arc-tangent-misaligned",
                        $"Arc {arc.TaxiwayName} ({arc.Nodes[0].Id}->{arc.Nodes[1].Id}): "
                            + $"tangent at Nodes[{k}] (#{node.Id}) is {tangentBearing:F1}° "
                            + $"but construction edge bearing is {storedBearing:F1}° "
                            + $"(misalignment={misalignment:F1}°).",
                        arc
                    );
                    _warnings.Add(warning with { AngleDeg = Whole(misalignment) });
                }
            }
        }
    }

    /// <summary>
    /// Warn if a genuine turn arc (TurnAngleDeg &gt; 30°) has a degenerate curvature radius.
    /// Checks the radius directly: the lateral-accel speed cap is floored at SlowTurnSpeedKts, so a
    /// collapsed bezier no longer shows up as a near-zero speed. A genuine turn rounded below
    /// <see cref="DegenerateRadiusFt"/> indicates bezier corruption (e.g. a merge bug).
    /// </summary>
    private void CheckDegenerateArcRadius()
    {
        foreach (GroundArc arc in _layout.Arcs)
        {
            if (arc.TurnAngleDeg <= 30.0)
            {
                continue;
            }

            if (arc.MinRadiusOfCurvatureFt < DegenerateRadiusFt)
            {
                ValidationWarning warning = About(
                    "arc-degenerate-radius",
                    $"Arc {arc.TaxiwayName} ({arc.Nodes[0].Id}->{arc.Nodes[1].Id}): "
                        + $"turn={arc.TurnAngleDeg:F1}° but radius={arc.MinRadiusOfCurvatureFt:F1}ft "
                        + $"(< {DegenerateRadiusFt:F0}ft). Degenerate bezier for a genuine turn.",
                    arc
                );
                _warnings.Add(warning with { AngleDeg = Whole(arc.TurnAngleDeg), RadiusFt = Whole(arc.MinRadiusOfCurvatureFt) });
            }
        }
    }

    /// <summary>Warn if any edge or arc has both endpoints as the same node.</summary>
    private void CheckSelfLoopEdges()
    {
        foreach (GroundEdge edge in _layout.Edges)
        {
            if (edge.Nodes[0].Id == edge.Nodes[1].Id)
            {
                _warnings.Add(About("self-loop-edge", $"Edge {edge.TaxiwayName}: self-loop at #{edge.Nodes[0].Id}", edge));
            }
        }

        foreach (GroundArc arc in _layout.Arcs)
        {
            if (arc.Nodes[0].Id == arc.Nodes[1].Id)
            {
                _warnings.Add(About("self-loop-arc", $"Arc {arc.TaxiwayName}: self-loop at #{arc.Nodes[0].Id}", arc));
            }
        }
    }

    /// <summary>Warn about nodes with zero edges (disconnected from graph).</summary>
    private void CheckOrphanNodes()
    {
        foreach (GroundNode node in _layout.Nodes.Values)
        {
            if (node.Edges.Count == 0)
            {
                _warnings.Add(
                    new ValidationWarning(
                        "orphan-node",
                        $"Node #{node.Id} ({node.Type}) at ({node.Position.Lat:F6},{node.Position.Lon:F6}) " + $"has no edges. Origin: {node.Origin}",
                        null
                    )
                );
            }
        }
    }

    private void CheckTaxiwayConnectivity()
    {
        // The largest component is the main graph; every smaller one is reported, in the order every reader shares.
        List<HashSet<int>> components = LayoutComponents.Of(_layout);
        if (components.Count <= 1)
        {
            return;
        }

        for (int i = 1; i < components.Count; i++)
        {
            HashSet<int> comp = components[i];
            // Collect taxiway names in this component
            var taxiways = new HashSet<string>();
            foreach (int nodeId in comp)
            {
                if (!_layout.Nodes.TryGetValue(nodeId, out GroundNode? node))
                {
                    continue;
                }

                foreach (IGroundEdge edge in node.Edges)
                {
                    if (!edge.IsRunwayCenterline)
                    {
                        taxiways.Add(edge.TaxiwayName);
                    }
                }
            }

            string nodeList = string.Join(", ", comp.OrderBy(id => id).Take(10).Select(id => $"#{id}"));
            if (comp.Count > 10)
            {
                nodeList += $", ... ({comp.Count} total)";
            }

            string[] names = [.. taxiways.OrderBy(t => t)];
            _warnings.Add(
                new ValidationWarning(
                    "disconnected-subgraph",
                    $"Disconnected taxiway subgraph with {comp.Count} node(s) on [{string.Join(", ", names)}]: {nodeList}",
                    null
                )
                {
                    TaxiwayNames = names,
                    NodeCount = comp.Count,
                }
            );
        }
    }

    private static ValidationWarning About(string code, string message, IGroundEdge edge) =>
        new(code, message, edge.Origin) { TaxiwayName = edge.TaxiwayName };

    private static int Whole(double value) => (int)Math.Round(value, MidpointRounding.AwayFromZero);
}

/// <summary>
/// One warning of <see cref="LayoutValidator"/>. The members beside the message carry its values for a reader that words the
/// warning itself; each is null where the code has no such value.
/// </summary>
public sealed record ValidationWarning(string Code, string Message, string? Origin)
{
    /// <summary>Gets the taxiway of the edge or arc the warning is about.</summary>
    public string? TaxiwayName { get; init; }

    /// <summary>Gets the whole degrees of a misaligned tangent, or of a degenerate arc's turn.</summary>
    public int? AngleDeg { get; init; }

    /// <summary>Gets a degenerate arc's tightest radius, whole feet.</summary>
    public int? RadiusFt { get; init; }

    /// <summary>Gets the taxiway names of a disconnected subgraph, in name order; empty when it has none.</summary>
    public IReadOnlyList<string>? TaxiwayNames { get; init; }

    /// <summary>Gets how many nodes a disconnected subgraph has.</summary>
    public int? NodeCount { get; init; }
}
