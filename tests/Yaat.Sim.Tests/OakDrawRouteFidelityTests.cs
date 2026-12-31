using System.Globalization;
using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Data.Faa;
using Yaat.Sim.Phases;

namespace Yaat.Sim.Tests;

/// <summary>
/// Guards the server-side contract the ground draw-route tool relies on: a DENSE node-ref
/// path (every node along the drawn route) resolves to exactly the drawn geometry, and a
/// node-ref path that ends in a stand only claims that stand when the @parking / $spot token
/// is present.
///
/// The draw tool previews a route with the auto-router (FewestTurns) but used to send only
/// the sparse clicked waypoints; the server re-routed between them and could substitute a
/// parallel taxiway (drew V, taxied U) or skip a turn into parking. The fix sends the full
/// node list, which pins each leg to a single edge. These tests prove that pinning holds on
/// the real OAK graph.
/// </summary>
public class OakDrawRouteFidelityTests
{
    private readonly ITestOutputHelper _output;

    public OakDrawRouteFidelityTests(ITestOutputHelper output)
    {
        _output = output;
        TestVnasData.EnsureInitialized();
    }

    private static AirportGroundLayout? LoadOak()
    {
        string path = Path.Combine("TestData", "oak.geojson");
        return File.Exists(path)
            ? GeoJsonParser.Parse(
                "OAK",
                File.ReadAllText(path),
                null,
                new LayoutInputs([], VideoMap: null, SpotEdges: [], CornerFillets: CornerFilletOverrides.None, Helipads: [])
            )
            : null;
    }

    // The dense node list a drawn route commits: each segment's ToNodeId, consecutive-deduped
    // (the start node is the aircraft's own position, which the server resolves itself).
    private static List<int> DenseNodeIds(TaxiRoute route)
    {
        var ids = new List<int>();
        foreach (TaxiRouteSegment seg in route.Segments)
        {
            if (ids.Count == 0 || ids[^1] != seg.ToNodeId)
            {
                ids.Add(seg.ToNodeId);
            }
        }

        return ids;
    }

    private static HashSet<int> NodeIdSet(TaxiRoute route)
    {
        var set = new HashSet<int>();
        foreach (TaxiRouteSegment seg in route.Segments)
        {
            set.Add(seg.FromNodeId);
            set.Add(seg.ToNodeId);
        }

        return set;
    }

    [Fact]
    public void DenseNodePath_ReproducesPreviewRoute_OnRealGeometry()
    {
        AirportGroundLayout? layout = LoadOak();
        if (layout is null)
        {
            return;
        }

        // Route the length of taxiway V — the cross-field corridor that runs parallel to U,
        // exactly where the sparse draw tool substituted U for V.
        List<GroundNode> vNodes = layout.GetNodesOnTaxiway("V");
        if (vNodes.Count < 2)
        {
            return;
        }

        GroundNode a = vNodes[0];
        GroundNode b = vNodes[0];
        double best = -1;
        foreach (GroundNode p in vNodes)
        {
            foreach (GroundNode q in vNodes)
            {
                double d = GeoMath.DistanceNm(p.Position, q.Position);
                if (d > best)
                {
                    best = d;
                    a = p;
                    b = q;
                }
            }
        }

        const AircraftCategory cat = AircraftCategory.Jet;

        // What the draw tool previews (and what the user sees and shapes).
        TaxiRoute? preview = TaxiPathfinder.FindRoute(layout, a.Id, b.Id, cat, WakeTurbulenceData.WakeClass.Large);
        Assert.NotNull(preview);
        Assert.NotEmpty(preview!.Segments);

        // What the server executes when the full node list is committed.
        var densePath = DenseNodeIds(preview).Select(id => $"#{id}").ToList();
        TaxiRoute? resolved = TaxiPathfinder.ResolveExplicitPath(
            layout,
            a.Id,
            densePath,
            out string? fail,
            new ExplicitPathOptions
            {
                StartPose = null,
                OccupiedTaxiway = null,
                ImpliedLeadTaxiway = null,
                AircraftLengthFt = AircraftLength.ResolveFt("B738"),
            },
            new TaxiClass(cat, WakeTurbulenceData.WakeClass.Large)
        );

        Assert.True(resolved is not null, $"dense path failed to resolve: {fail}");
        // Faithful: the dense command visits exactly the previewed nodes — no parallel-taxiway
        // substitution, no skipped turns.
        Assert.True(
            NodeIdSet(preview).SetEquals(NodeIdSet(resolved!)),
            $"dense route node set differs from preview\npreview:  {string.Join(",", NodeIdSet(preview).Order())}\nresolved: {string.Join(",", NodeIdSet(resolved!).Order())}"
        );
    }

    /// <summary>
    /// The aircraft keeps taxiing while the controller draws, so by the time the dense node list is
    /// dispatched its leading nodes can already be behind the aircraft. The resolver must drop that
    /// stale prefix and fly the remaining drawn geometry — not reverse onto the passed nodes, which
    /// no admissible turn can reach and which sends the search looping a whole block to turn around
    /// (N16390 at OAK: a 48-node drawn route resolved to 544 segments across ten laps).
    /// </summary>
    [Fact]
    public void DenseNodePath_WithDriftedStart_DropsThePassedPrefix()
    {
        AirportGroundLayout? layout = LoadOak();
        if (layout is null)
        {
            return;
        }

        GroundNode? parking = layout.FindParkingByName("8B");
        List<GroundNode> holdShorts = layout.GetRunwayHoldShortNodes("28R");
        if (parking is null || holdShorts.Count == 0)
        {
            return;
        }

        const AircraftCategory cat = AircraftCategory.Jet;
        TaxiRoute? preview = TaxiPathfinder.FindRoute(layout, holdShorts[0].Id, parking.Id, cat, WakeTurbulenceData.WakeClass.Large);
        if (preview is null || preview.Segments.Count < 10)
        {
            return;
        }

        var densePath = DenseNodeIds(preview).Select(id => $"#{id}").ToList();

        // Simulate the drift: the aircraft has already reached the endpoint of segment 3 and is
        // heading along that segment, so the first four drawn nodes are behind it.
        const int DriftedSegmentIndex = 3;
        TaxiRouteSegment drifted = preview.Segments[DriftedSegmentIndex];
        GroundNode driftedNode = layout.Nodes[drifted.ToNodeId];
        double heading = GeoMath.BearingTo(layout.Nodes[drifted.FromNodeId].Position, driftedNode.Position);

        AircraftState ac = MakeGroundAircraft(driftedNode.Position.Lat, driftedNode.Position.Lon, heading);
        CommandResult result = GroundCommandHandler.TryTaxi(ac, new TaxiCommand(densePath, [], Expedite: false, DestinationParking: "8B"), layout);
        Assert.True(result.Success, result.Message);

        TaxiRoute? resolved = ac.Ground.AssignedTaxiRoute;
        Assert.NotNull(resolved);
        _output.WriteLine($"drifted to #{driftedNode.Id} hdg={heading:F0}; preview {preview.Segments.Count} segs: {preview.ToSummary()}");
        _output.WriteLine($"resolved {resolved.Segments.Count} segs: {resolved.ToSummary()}");

        // Faithful to the drawn geometry: the resolved route is exactly the tail of the drawn route
        // from wherever the aircraft got to — same edges, same order, same stand.
        var previewPairs = preview.Segments.Select(s => (s.FromNodeId, s.ToNodeId)).ToList();
        var resolvedPairs = resolved.Segments.Select(s => (s.FromNodeId, s.ToNodeId)).ToList();
        int tailStart = previewPairs.Count - resolvedPairs.Count;
        Assert.True(
            (tailStart >= 0) && previewPairs.Skip(tailStart).SequenceEqual(resolvedPairs),
            $"drifted start resolved to {resolved.Segments.Count} segments that are not the tail of the "
                + $"{preview.Segments.Count}-segment drawn route: {resolved.ToSummary()}"
        );
        Assert.True(tailStart > 0, "expected the passed prefix to be dropped");
        Assert.Equal(parking.Id, resolved.Segments[^1].ToNodeId);
    }

    /// <summary>
    /// The loud-failure net behind the two fixes above: a dense node path spells out its own geometry,
    /// so a resolution several times longer than the node list is a failed resolution, not a clearance.
    /// A sparse hand-typed node path (nodes not one edge apart) legitimately resolves long and is exempt.
    /// </summary>
    [Fact]
    public void DenseNodePath_ImplausiblyLongResolution_IsRejected()
    {
        AirportGroundLayout? layout = LoadOak();
        if (layout is null)
        {
            return;
        }

        List<GroundNode> vNodes = layout.GetNodesOnTaxiway("V");
        if (vNodes.Count < 2)
        {
            return;
        }

        TaxiRoute? preview = TaxiPathfinder.FindRoute(layout, vNodes[0].Id, vNodes[^1].Id, AircraftCategory.Jet, WakeTurbulenceData.WakeClass.Large);
        if (preview is null || preview.Segments.Count == 0)
        {
            return;
        }

        List<int> denseIds = DenseNodeIds(preview);
        var dense = new TaxiCommand([.. denseIds.Select(id => $"#{id}")], [], Expedite: false);
        Assert.True(GroundCommandHandler.IsPlausibleNodeRefResolution(layout, dense, preview));

        // Same drawn nodes, but a route that wandered twelve times as far — the block-loop signature
        // (the reported OAK case resolved 48 drawn nodes into 544 segments, about eleven laps).
        var looped = new TaxiRoute
        {
            Segments = [.. Enumerable.Repeat(preview.Segments, 12).SelectMany(segs => segs)],
            HoldShortPoints = [],
            Warnings = [],
        };
        Assert.False(GroundCommandHandler.IsPlausibleNodeRefResolution(layout, dense, looped));

        // A sparse path — the same endpoints, no intermediate nodes — carries no size expectation.
        var sparse = new TaxiCommand([$"#{denseIds[0]}", $"#{denseIds[^1]}"], [], Expedite: false);
        Assert.True(GroundCommandHandler.IsPlausibleNodeRefResolution(layout, sparse, looped));
    }

    [Fact]
    public void DenseNodePathToParking_ClaimsStandOnlyWithToken()
    {
        AirportGroundLayout? layout = LoadOak();
        if (layout is null)
        {
            return;
        }

        GroundNode? parking = layout.FindParkingByName("8B");
        if (parking is null)
        {
            return;
        }

        // Anchor the taxi at a 28R hold-short and draw a route to stand 8B.
        List<GroundNode> holdShorts = layout.GetRunwayHoldShortNodes("28R");
        if (holdShorts.Count == 0)
        {
            return;
        }

        GroundNode start = holdShorts[0];
        const AircraftCategory cat = AircraftCategory.Jet;
        TaxiRoute? preview = TaxiPathfinder.FindRoute(layout, start.Id, parking.Id, cat, WakeTurbulenceData.WakeClass.Large);
        if (preview is null || preview.Segments.Count == 0)
        {
            return;
        }

        var densePath = DenseNodeIds(preview).Select(id => $"#{id}").ToList();
        Assert.Equal(parking.Id, preview.Segments[^1].ToNodeId);

        // With the @8B token the aircraft claims the stand.
        AircraftState withToken = MakeGroundAircraft(start.Position.Lat, start.Position.Lon, 280);
        CommandResult resultWith = GroundCommandHandler.TryTaxi(
            withToken,
            new TaxiCommand(densePath, [], Expedite: false, DestinationParking: "8B"),
            layout
        );
        Assert.True(resultWith.Success, resultWith.Message);
        Assert.NotNull(withToken.Ground.AssignedTaxiRoute);
        Assert.Equal("8B", withToken.Ground.AssignedTaxiRoute!.DestinationParking);
        Assert.Equal(parking.Id, withToken.Ground.AssignedTaxiRoute.Segments[^1].ToNodeId);

        // Without the token the same path taxis to the node but does NOT claim the stand.
        AircraftState noToken = MakeGroundAircraft(start.Position.Lat, start.Position.Lon, 280);
        CommandResult resultNo = GroundCommandHandler.TryTaxi(noToken, new TaxiCommand(densePath, [], Expedite: false), layout);
        Assert.True(resultNo.Success, resultNo.Message);
        Assert.Null(noToken.Ground.AssignedTaxiRoute!.DestinationParking);
    }

    // The readable form the draw-route "Copy to command input" action pastes: clean taxiway names
    // (junction composite labels like "W - W6" decomposed) plus a terminal node-ref pin. These guard
    // that the readable command stays faithful to the drawn geometry — no parallel-taxiway
    // substitution, no overshoot past the drawn endpoint.

    [Fact]
    public void ReadableTaxiPath_CleanNamesReproduceDrawnRoute_NonCrossing()
    {
        AirportGroundLayout? layout = LoadOak();
        if (layout is null)
        {
            return;
        }

        const AircraftCategory cat = AircraftCategory.Jet;
        int multi = 0;
        int broken = 0;
        var failures = new System.Text.StringBuilder();

        var nodes = layout.Nodes.Values.Where(n => n.Type == GroundNodeType.TaxiwayIntersection).OrderBy(n => n.Id).Take(70).ToList();
        foreach (GroundNode? a in nodes)
        {
            foreach (GroundNode? b in nodes)
            {
                if (a.Id >= b.Id)
                {
                    continue;
                }

                TaxiRoute? preview = TaxiPathfinder.FindRoute(layout, a.Id, b.Id, cat, WakeTurbulenceData.WakeClass.Large);
                if (preview is null || preview.Segments.Count == 0)
                {
                    continue;
                }

                bool crosses = preview.Segments.Any(s =>
                    s.Edge.Edge.IsRunwayCenterline || s.TaxiwayName.Contains("RWY", StringComparison.OrdinalIgnoreCase)
                );
                if (crosses)
                {
                    continue;
                }

                List<string> names = TaxiRouteFormatter.CleanTaxiwaySequence(preview);
                if (names.Count < 2)
                {
                    continue; // require at least one taxiway-to-taxiway transition
                }

                multi++;

                // Composite junction labels ("W - W6") and runway names must never leak into the readable form.
                Assert.DoesNotContain(names, n => n.Contains(" - ") || n.Contains("RWY", StringComparison.OrdinalIgnoreCase) || n.Contains('#'));

                List<string> path =
                [
                    .. TaxiRouteFormatter.BuildReadableTaxiPath(preview, hasNamedTerminus: false).Split(' ', StringSplitOptions.RemoveEmptyEntries),
                ];
                TaxiRoute? resolved = TaxiPathfinder.ResolveExplicitPath(
                    layout,
                    a.Id,
                    path,
                    out string? fail,
                    new ExplicitPathOptions
                    {
                        StartPose = null,
                        OccupiedTaxiway = null,
                        ImpliedLeadTaxiway = null,
                        AircraftLengthFt = AircraftLength.ResolveFt("B738"),
                    },
                    new TaxiClass(cat, WakeTurbulenceData.WakeClass.Large)
                );
                if (resolved is null || !NodeIdSet(preview).SetEquals(NodeIdSet(resolved)))
                {
                    broken++;
                    if (broken <= 5)
                    {
                        failures.AppendLine(
                            CultureInfo.InvariantCulture,
                            $"{a.Id}->{b.Id}: TAXI {string.Join(" ", path)} -> {(resolved is null ? fail : "wrong nodes")}"
                        );
                    }
                }
            }
        }

        Assert.True(multi >= 50, $"expected many multi-taxiway OAK routes, got {multi}");
        Assert.True(broken == 0, $"{broken}/{multi} readable paths did not reproduce the drawn route:\n{failures}");
    }

    [Fact]
    public void ReadableTaxiPath_ToParking_ReachesStandWithoutOvershoot()
    {
        AirportGroundLayout? layout = LoadOak();
        if (layout is null)
        {
            return;
        }

        GroundNode? parking = layout.FindParkingByName("8B");
        if (parking is null)
        {
            return;
        }

        List<GroundNode> holdShorts = layout.GetRunwayHoldShortNodes("28R");
        if (holdShorts.Count == 0)
        {
            return;
        }

        GroundNode start = holdShorts[0];
        const AircraftCategory cat = AircraftCategory.Jet;
        TaxiRoute? preview = TaxiPathfinder.FindRoute(layout, start.Id, parking.Id, cat, WakeTurbulenceData.WakeClass.Large);
        if (preview is null || preview.Segments.Count == 0)
        {
            return;
        }

        // With a named terminus the @parking token pins the stop, so no node-ref is appended.
        List<string> path =
        [
            .. TaxiRouteFormatter.BuildReadableTaxiPath(preview, hasNamedTerminus: true).Split(' ', StringSplitOptions.RemoveEmptyEntries),
        ];
        Assert.DoesNotContain(path, t => t.Contains(" - ") || t.StartsWith('#'));

        TaxiRoute? resolved = TaxiPathfinder.ResolveExplicitPath(
            layout,
            start.Id,
            path,
            out string? fail,
            new ExplicitPathOptions
            {
                StartPose = null,
                OccupiedTaxiway = null,
                ImpliedLeadTaxiway = null,
                AircraftLengthFt = AircraftLength.ResolveFt("B738"),
                DestinationHintNode = parking,
            },
            new TaxiClass(cat, WakeTurbulenceData.WakeClass.Large)
        );
        Assert.True(resolved is not null, $"readable parking path failed: {fail}");
        Assert.Equal(parking.Id, resolved!.Segments[^1].ToNodeId);
    }

    [Fact]
    public void ReadableCommand_CrossingRoute_ReachesDrawnEndpoint()
    {
        AirportGroundLayout? layout = LoadOak();
        if (layout is null)
        {
            return;
        }

        const AircraftCategory cat = AircraftCategory.Jet;
        var nodes = layout.Nodes.Values.Where(n => n.Type == GroundNodeType.TaxiwayIntersection).OrderBy(n => n.Id).Take(90).ToList();
        foreach (GroundNode? a in nodes)
        {
            foreach (GroundNode? b in nodes)
            {
                if (a.Id >= b.Id)
                {
                    continue;
                }

                TaxiRoute? preview = TaxiPathfinder.FindRoute(layout, a.Id, b.Id, cat, WakeTurbulenceData.WakeClass.Large);
                if (preview is null || preview.Segments.Count == 0)
                {
                    continue;
                }

                var crossings = preview
                    .HoldShortPoints.Where(hs => (hs.Reason == HoldShortReason.RunwayCrossing) && (hs.TargetName is not null))
                    .Select(hs => RunwayIdentifier.Parse(hs.TargetName!).End1)
                    .ToList();
                if (crossings.Count == 0 || TaxiRouteFormatter.CleanTaxiwaySequence(preview).Count < 2)
                {
                    continue;
                }

                // The command the draw tool copies for a crossing route: readable path + CROSS authorization.
                List<string> path =
                [
                    .. TaxiRouteFormatter.BuildReadableTaxiPath(preview, hasNamedTerminus: false).Split(' ', StringSplitOptions.RemoveEmptyEntries),
                ];
                AircraftState ac = MakeGroundAircraft(a.Position.Lat, a.Position.Lon, 280);
                CommandResult result = GroundCommandHandler.TryTaxi(ac, new TaxiCommand(path, [], Expedite: false, CrossRunways: crossings), layout);

                Assert.True(result.Success, $"{a.Id}->{b.Id} TAXI {string.Join(" ", path)} CROSS {string.Join(",", crossings)}: {result.Message}");
                Assert.NotNull(ac.Ground.AssignedTaxiRoute);
                Assert.Equal(preview.Segments[^1].ToNodeId, ac.Ground.AssignedTaxiRoute!.Segments[^1].ToNodeId);
                return; // one real crossing route exercised
            }
        }
    }

    private static AircraftState MakeGroundAircraft(double lat, double lon, double trueHeadingDeg)
    {
        var ac = new AircraftState
        {
            Callsign = "TEST1",
            AircraftType = "B738",
            Position = new LatLon(lat, lon),
            TrueHeading = new TrueHeading(trueHeadingDeg),
            Altitude = 6,
            IndicatedAirspeed = 0,
            IsOnGround = true,
            FlightPlan = new AircraftFlightPlan { Departure = "OAK" },
            Phases = new PhaseList(),
        };
        return ac;
    }
}
