using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.Data;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Data.Airport.Pathfinding;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Ground;
using Yaat.Sim.Simulation;

namespace Yaat.Sim.Tests;

/// <summary>
/// P4.1/P4.2: E2E tests using real airport GeoJSON layouts.
/// Tests go through GroundCommandHandler with real OAK/SFO data.
/// Silently skip if yaat-server ArtccResources are not available.
/// </summary>
public class AirportE2ETests
{
    private static readonly ILogger Logger = new NullLogger<AirportE2ETests>();
    private const string TestDataDir = "TestData";

    public AirportE2ETests()
    {
        Yaat.Sim.Testing.TestVnasData.EnsureInitialized();
    }

    private static readonly Helpers.TestAirportGroundData GroundData = new();

    private static AirportGroundLayout? LoadLayout(string airportId) => GroundData.GetLayout(airportId);

    private static AircraftState MakeGroundAircraft(string departure = "OAK", LatLon? position = null)
    {
        LatLon pos = position ?? new LatLon(37.728, -122.218);
        var ac = new AircraftState
        {
            Callsign = "TEST1",
            AircraftType = "B738",
            Position = pos,
            TrueHeading = new TrueHeading(280),
            Altitude = 6,
            IndicatedAirspeed = 0,
            IsOnGround = true,
            FlightPlan = new AircraftFlightPlan { Departure = departure },
            Phases = new PhaseList(),
        };
        ac.Phases.Add(new AtParkingPhase());
        ac.Phases.Start(MinCtx(ac));
        return ac;
    }

    private static PhaseContext MinCtx(AircraftState ac) => CommandDispatcher.BuildMinimalContext(ac, ActiveRunways.Empty);

    private static GroundNode? FindParking(AirportGroundLayout layout, string name) =>
        layout.Nodes.Values.FirstOrDefault(n =>
            (n.Type == GroundNodeType.Parking || n.Type == GroundNodeType.Spot) && string.Equals(n.Name, name, StringComparison.OrdinalIgnoreCase)
        );

    // -------------------------------------------------------------------------
    // P4.1: OAK E2E — real routes verified against oak.geojson graph
    //
    // OAK taxiway connectivity (verified):
    //   D connects to: C, G, H, J, K
    //   C connects to: A, B, C1, D, E, F, G, H, J
    //   B connects to: A, B1-B5, C, R, S, T, V, W
    //   W connects to: B, U, V, W1-W7
    //   K connects to: D, F, J, L
    //   F connects to: C, K, L
    //
    // NEW7 parking (lat 37.740, lon -122.221) connects via RAMP to D.
    // D crosses runway 15/33 (lat range 37.730-37.740).
    // Route to runway 30: D → C → B → W (W serves the 30/12 threshold area).
    // -------------------------------------------------------------------------

    [Fact]
    public void OAK_TaxiFromParking_D_Succeeds()
    {
        AirportGroundLayout? layout = LoadLayout("OAK");
        if (layout is null)
        {
            return;
        }

        GroundNode? parking = FindParking(layout, "NEW7");
        Assert.NotNull(parking);

        AircraftState ac = MakeGroundAircraft(position: parking.Position);

        // TAXI D — walks south along D from NEW7 parking (via RAMP edge)
        var taxi = new TaxiCommand(["D"], [], Expedite: false);
        CommandResult result = GroundCommandHandler.TryTaxi(ac, taxi, layout);

        Assert.True(result.Success, $"Taxi should succeed: {result.Message}");
        Assert.NotNull(ac.Ground.AssignedTaxiRoute);

        // Route should start with RAMP (parking→taxiway) then have D segments
        Assert.Contains(ac.Ground.AssignedTaxiRoute!.Segments, s => string.Equals(s.TaxiwayName, "D", StringComparison.OrdinalIgnoreCase));
        Assert.IsType<TaxiingPhase>(ac.Phases!.CurrentPhase);
    }

    [Fact]
    public void OAK_TaxiFromParking_DC_ReachesC()
    {
        AirportGroundLayout? layout = LoadLayout("OAK");
        if (layout is null)
        {
            return;
        }

        GroundNode? parking = FindParking(layout, "NEW7");
        Assert.NotNull(parking);

        AircraftState ac = MakeGroundAircraft(position: parking.Position);

        // TAXI D C — taxi up D and stop at the D/C intersection. With no downstream destination and
        // C passing through the junction both ways, the route does not commit a direction along C;
        // the aircraft holds at the junction, ready to be turned either way on C by a follow-up taxi.
        var taxi = new TaxiCommand(["D", "C"], [], Expedite: false);
        CommandResult result = GroundCommandHandler.TryTaxi(ac, taxi, layout);

        Assert.True(result.Success, $"Taxi should succeed: {result.Message}");

        TaxiRoute route = ac.Ground.AssignedTaxiRoute!;
        Assert.Contains(route.Segments, s => string.Equals(s.TaxiwayName, "D", StringComparison.OrdinalIgnoreCase));

        // Reaches the D/C intersection but does not walk along C.
        GroundNode? dcJunction = layout.FindIntersectionNode("D", "C");
        Assert.NotNull(dcJunction);
        Assert.Equal(dcJunction.Id, route.Segments[^1].ToNodeId);
        Assert.DoesNotContain(route.Segments, s => string.Equals(s.TaxiwayName, "C", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void OAK_TaxiFromParking_DCBW_ToRunway30_HasHoldShortAndPhases()
    {
        AirportGroundLayout? layout = LoadLayout("OAK");
        if (layout is null)
        {
            return;
        }

        GroundNode? parking = FindParking(layout, "NEW7");
        Assert.NotNull(parking);

        AircraftState ac = MakeGroundAircraft(position: parking.Position);

        // TAXI D C B W to runway 30 — full route from NEW7 to runway 30
        var taxi = new TaxiCommand(["D", "C", "B", "W"], [], Expedite: false, DestinationRunway: "30");
        CommandResult result = GroundCommandHandler.TryTaxi(ac, taxi, layout);

        Assert.True(result.Success, $"Taxi should succeed: {result.Message}");

        // Should now be in TaxiingPhase
        Assert.IsType<TaxiingPhase>(ac.Phases!.CurrentPhase);

        // Route should have D, C, B, and W segments
        Assert.Contains(ac.Ground.AssignedTaxiRoute!.Segments, s => string.Equals(s.TaxiwayName, "D", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(ac.Ground.AssignedTaxiRoute.Segments, s => string.Equals(s.TaxiwayName, "B", StringComparison.OrdinalIgnoreCase));

        // Should end with a hold-short for runway 30 (destination)
        var destHs = ac.Ground.AssignedTaxiRoute.HoldShortPoints.Where(h => h.Reason == HoldShortReason.DestinationRunway).ToList();
        Assert.True(destHs.Count > 0, "Should have destination runway hold-short");
    }

    [Fact]
    public void OAK_TaxiDCBTUW_HasHoldShortsForBothRunways()
    {
        AirportGroundLayout? layout = LoadLayout("OAK");
        if (layout is null)
        {
            return;
        }

        GroundNode? parking = FindParking(layout, "NEW7");
        Assert.NotNull(parking);

        AircraftState ac = MakeGroundAircraft(position: parking.Position);

        var taxi = new TaxiCommand(["D", "C", "B", "T", "U", "W"], [], Expedite: false);
        CommandResult result = GroundCommandHandler.TryTaxi(ac, taxi, layout);
        Assert.True(result.Success, $"Taxi should succeed: {result.Message}");

        TaxiRoute route = ac.Ground.AssignedTaxiRoute!;

        List<HoldShortPoint> allHs = route.HoldShortPoints;
        string hsInfo = string.Join("; ", allHs.Select(h => $"node={h.NodeId} target={h.TargetName} reason={h.Reason}"));

        // Also dump all RunwayHoldShort nodes encountered in the route
        var hsNodesInRoute = route
            .Segments.Where(s => layout.Nodes.TryGetValue(s.ToNodeId, out GroundNode? n) && n.Type == GroundNodeType.RunwayHoldShort)
            .Select(s =>
            {
                GroundNode n = layout.Nodes[s.ToNodeId];
                return $"seg→{s.ToNodeId}(rwy={n.RunwayId},lat={n.Position.Lat:F6},lon={n.Position.Lon:F6})";
            })
            .ToList();
        string hsNodeInfo = string.Join("; ", hsNodesInRoute);

        // Route crosses both 28R/10L and 28L/10R on B taxiway
        bool has28R = allHs.Any(h =>
            h.Reason == HoldShortReason.RunwayCrossing && h.TargetName is not null && RunwayIdentifier.Parse(h.TargetName).Contains("28R")
        );
        bool has28L = allHs.Any(h =>
            h.Reason == HoldShortReason.RunwayCrossing && h.TargetName is not null && RunwayIdentifier.Parse(h.TargetName).Contains("28L")
        );

        Assert.True(has28R, $"Route should have hold-short for 28R. HS: [{hsInfo}]. HS nodes in route: [{hsNodeInfo}]");
        Assert.True(has28L, $"Route should have hold-short for 28L. HS: [{hsInfo}]. HS nodes in route: [{hsNodeInfo}]");
    }

    [Theory]
    [InlineData(150)] // Default — same as test without runway lookup
    [InlineData(75)] // Narrow runways (OAK 12/30, 15/33)
    [InlineData(200)] // Wide
    public void OAK_TaxiDCBTUW_HasHoldShortsForBothRunways_WithRunwayWidth(int widthFt)
    {
        AirportGroundLayout? layout = LoadLayoutWithWidth("OAK", "oak", widthFt);
        if (layout is null)
        {
            return;
        }

        GroundNode? parking = FindParking(layout, "NEW7");
        Assert.NotNull(parking);

        AircraftState ac = MakeGroundAircraft(position: parking.Position);

        var taxi = new TaxiCommand(["D", "C", "B", "T", "U", "W"], [], Expedite: false);
        CommandResult result = GroundCommandHandler.TryTaxi(ac, taxi, layout);
        Assert.True(result.Success, $"Taxi should succeed (width={widthFt}): {result.Message}");

        TaxiRoute route = ac.Ground.AssignedTaxiRoute!;
        List<HoldShortPoint> allHs = route.HoldShortPoints;
        string hsInfo = string.Join("; ", allHs.Select(h => $"node={h.NodeId} target={h.TargetName} reason={h.Reason}"));

        bool has28R = allHs.Any(h =>
            h.Reason == HoldShortReason.RunwayCrossing && h.TargetName is not null && RunwayIdentifier.Parse(h.TargetName).Contains("28R")
        );
        bool has28L = allHs.Any(h =>
            h.Reason == HoldShortReason.RunwayCrossing && h.TargetName is not null && RunwayIdentifier.Parse(h.TargetName).Contains("28L")
        );

        Assert.True(has28R, $"Route should have hold-short for 28R (width={widthFt}). HS: [{hsInfo}]");
        Assert.True(has28L, $"Route should have hold-short for 28L (width={widthFt}). HS: [{hsInfo}]");
    }

    private static AirportGroundLayout? LoadLayoutWithWidth(string airportId, string subdir, int widthFt)
    {
        string path = Path.Combine(TestDataDir, $"{subdir}.geojson");
        if (!File.Exists(path))
        {
            return null;
        }

        // OAK runways: 30/12, 28L/10R, 28R/10L, 15/33.
        // NavigationDatabase.GetRunway queries by individual designator; each RunwayInfo handles both ends via Id.Contains.
        _ = NavigationDatabase.ForTesting(
            runways:
            [
                MakeWidthRunway(airportId, "30", "12", widthFt),
                MakeWidthRunway(airportId, "28L", "10R", widthFt),
                MakeWidthRunway(airportId, "28R", "10L", widthFt),
                MakeWidthRunway(airportId, "15", "33", widthFt),
            ]
        );

        return GeoJsonParser.Parse(
            airportId,
            File.ReadAllText(path),
            airportId,
            new LayoutInputs([], VideoMap: null, SpotEdges: [], CornerFillets: CornerFilletOverrides.None)
        );
    }

    private static RunwayInfo MakeWidthRunway(string airportId, string end1, string end2, int widthFt) =>
        new()
        {
            AirportId = airportId,
            Id = new RunwayIdentifier(end1, end2),
            Designator = end1,
            Lat1 = 0,
            Lon1 = 0,
            Elevation1Ft = 0,
            TrueHeading1 = new TrueHeading(0),
            Lat2 = 0,
            Lon2 = 0,
            Elevation2Ft = 0,
            TrueHeading2 = new TrueHeading(0),
            WidthFt = widthFt,
        };

    [Fact]
    public void OAK_PushbackFromParking_FacingD_Succeeds()
    {
        AirportGroundLayout? layout = LoadLayout("OAK");
        if (layout is null)
        {
            return;
        }

        GroundNode? parking = FindParking(layout, "NEW7");
        Assert.NotNull(parking);

        AircraftState ac = MakeGroundAircraft(position: parking.Position);

        var push = new PushbackCommand(null, null, "D", null, false);
        CommandResult result = GroundCommandHandler.TryPushback(ac, push, layout, null, ActiveRunways.Empty);

        Assert.True(result.Success, $"Pushback should succeed: {result.Message}");
        Assert.IsType<PushbackPhase>(ac.Phases!.CurrentPhase);
    }

    [Fact]
    public void OAK_TaxiDF_MultipleHoldShorts_CrossesRunway15_33()
    {
        AirportGroundLayout? layout = LoadLayout("OAK");
        if (layout is null)
        {
            return;
        }

        // Start from a D node north of the 15/33 crossing (lat > 37.735)
        var dEdges = layout.Edges.Where(e => e.MatchesTaxiway("D")).ToList();
        Assert.True(dEdges.Count > 0);

        GroundNode? startNode = null;
        foreach (GroundEdge? edge in dEdges)
        {
            GroundNode node = edge.Nodes[0];
            if (node.Position.Lat > 37.735)
            {
                startNode = node;
                break;
            }
        }

        if (startNode is null)
        {
            return;
        }

        AircraftState ac = MakeGroundAircraft(position: startNode.Position);

        // D → K → F: D connects to K, K connects to F. Both D and F cross 15/33.
        var taxi = new TaxiCommand(["D", "K", "F"], [], Expedite: false);
        CommandResult result = GroundCommandHandler.TryTaxi(ac, taxi, layout);

        Assert.True(result.Success, $"Taxi D K F should succeed: {result.Message}");

        // Should have hold-short(s) for runway 15/33 crossing
        var hsRwy = ac.Ground.AssignedTaxiRoute!.HoldShortPoints.Where(h => h.Reason == HoldShortReason.RunwayCrossing).ToList();
        Assert.True(hsRwy.Count > 0, "Should have runway crossing hold-short(s)");
    }

    [Fact]
    public void OAK_TaxiDKF_AutoCrossRunway_ClearsHoldShorts()
    {
        AirportGroundLayout? layout = LoadLayout("OAK");
        if (layout is null)
        {
            return;
        }

        var dEdges = layout.Edges.Where(e => e.MatchesTaxiway("D")).ToList();

        GroundNode? startNode = null;
        foreach (GroundEdge? edge in dEdges)
        {
            GroundNode node = edge.Nodes[0];
            if (node.Position.Lat > 37.735)
            {
                startNode = node;
                break;
            }
        }

        if (startNode is null)
        {
            return;
        }

        AircraftState ac = MakeGroundAircraft(position: startNode.Position);

        // Taxi with auto-cross-runway flag
        var taxi = new TaxiCommand(["D", "K", "F"], [], Expedite: false);
        CommandResult result = GroundCommandHandler.TryTaxi(ac, taxi, layout, autoCrossRunwayMode: AutoCrossRunwayMode.All);

        Assert.True(result.Success, $"Taxi D K F (auto-cross) should succeed: {result.Message}");

        // All runway crossing hold-shorts should be pre-cleared
        var unclearedCrossings = ac
            .Ground.AssignedTaxiRoute!.HoldShortPoints.Where(h => h.Reason == HoldShortReason.RunwayCrossing && !h.IsCleared)
            .ToList();
        Assert.Empty(unclearedCrossings);
    }

    [Fact]
    public void OAK_FullTaxiToTakeoff_DCBW_HoldShort30_HasPhases()
    {
        AirportGroundLayout? layout = LoadLayout("OAK");
        if (layout is null)
        {
            return;
        }

        GroundNode? parking = FindParking(layout, "NEW7");
        Assert.NotNull(parking);

        AircraftState ac = MakeGroundAircraft(position: parking.Position);

        // Step 1: Taxi from parking to runway 30 via D C B W
        var taxi = new TaxiCommand(["D", "C", "B", "W"], [], Expedite: false, DestinationRunway: "30");
        CommandResult taxiResult = GroundCommandHandler.TryTaxi(ac, taxi, layout);
        Assert.True(taxiResult.Success, $"Taxi failed: {taxiResult.Message}");

        // Verify we're in TaxiingPhase
        Assert.IsType<TaxiingPhase>(ac.Phases!.CurrentPhase);

        // Verify route has destination hold-short for runway 30
        HoldShortPoint? destHs = ac.Ground.AssignedTaxiRoute!.HoldShortPoints.FirstOrDefault(h => h.Reason == HoldShortReason.DestinationRunway);
        Assert.NotNull(destHs);

        // The destination hold-short target should reference runway 30
        Assert.NotNull(destHs.TargetName);
        Assert.True(
            RunwayIdentifier.Parse(destHs.TargetName!).Contains("30"),
            $"Hold-short target should be for runway 30, got: {destHs.TargetName}"
        );

        // HoldingShortPhase is inserted by TaxiingPhase at runtime when the
        // aircraft reaches the hold-short position — it's not in the phase list yet.
    }

    [Fact]
    public void OAK_PushbackThenTaxi_NEW7_PushD_TaxiDC()
    {
        AirportGroundLayout? layout = LoadLayout("OAK");
        if (layout is null)
        {
            return;
        }

        GroundNode? parking = FindParking(layout, "NEW7");
        Assert.NotNull(parking);

        AircraftState ac = MakeGroundAircraft(position: parking.Position);

        // Step 1: Pushback facing D
        var push = new PushbackCommand(null, null, "D", null, false);
        CommandResult pushResult = GroundCommandHandler.TryPushback(ac, push, layout, null, ActiveRunways.Empty);
        Assert.True(pushResult.Success, $"Pushback failed: {pushResult.Message}");
        Assert.IsType<PushbackPhase>(ac.Phases!.CurrentPhase);

        // Step 2: Complete pushback by ticking until done
        for (int i = 0; i < 200; i++)
        {
            PhaseContext ctx = MinCtx(ac);
            FlightPhysics.Update(ac, ctx.DeltaSeconds);
            PhaseRunner.Tick(ac, ctx);

            if (ac.Phases.CurrentPhase is not PushbackPhase)
            {
                break;
            }
        }

        // After pushback, issue taxi via D C
        var taxi = new TaxiCommand(["D", "C"], [], Expedite: false);
        CommandResult taxiResult = GroundCommandHandler.TryTaxi(ac, taxi, layout);
        Assert.True(taxiResult.Success, $"Taxi after pushback failed: {taxiResult.Message}");
        Assert.IsType<TaxiingPhase>(ac.Phases.CurrentPhase);
    }

    [Fact]
    public void OAK_TaxiD_NeedsVariantForRunway30()
    {
        AirportGroundLayout? layout = LoadLayout("OAK");
        if (layout is null)
        {
            return;
        }

        GroundNode? parking = FindParking(layout, "NEW7");
        Assert.NotNull(parking);

        AircraftState ac = MakeGroundAircraft(position: parking.Position);

        // TAXI D to runway 30 — D doesn't reach runway 30 (it's in the 28/15-33 area).
        // Should fail because D alone can't reach the 30 threshold.
        var taxi = new TaxiCommand(["D"], [], Expedite: false, DestinationRunway: "30");
        CommandResult result = GroundCommandHandler.TryTaxi(ac, taxi, layout);

        Assert.False(result.Success, "D alone should not reach runway 30");
    }

    [Fact]
    public void OAK_HoldShortNodes_NotAtJunctions()
    {
        AirportGroundLayout? layout = LoadLayout("OAK");
        if (layout is null)
        {
            return;
        }

        var hsNodes = layout.Nodes.Values.Where(n => n.Type == GroundNodeType.RunwayHoldShort).ToList();

        Assert.True(hsNodes.Count > 0, "OAK should have hold-short nodes");

        var failures = new List<string>();
        foreach (GroundNode? hs in hsNodes)
        {
            // A junction node connects to multiple distinct non-runway taxiways.
            // Hold-short nodes should NOT be at junctions — they should be on a
            // single taxiway between the runway surface and the next intersection.
            // Membership junction arcs (a compound "C - E" turn-connector) are
            // legitimate graph structure under the fillet generator and must not
            // count as a second distinct taxiway — exclude them like the
            // membership-arc tests (Req1MembershipArcSweepTests, JunctionContinuationTests).
            var taxiwayNames = hs
                .Edges.Where(e => !e.IsRunwayCenterline && e is not GroundArc { IsMembershipTaxiwayJunctionArc: true })
                .Select(e => e.TaxiwayName)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();

            if (taxiwayNames.Count > 1)
            {
                failures.Add($"Node {hs.Id} (rwy={hs.RunwayId}): [{string.Join(", ", taxiwayNames)}]");
            }
        }

        Assert.True(failures.Count == 0, $"Hold-short nodes at junctions:\n{string.Join("\n", failures)}");
    }

    [Fact]
    public void OAK_NoDuplicateEdgesOnNodes()
    {
        AirportGroundLayout? layout = LoadLayout("OAK");
        if (layout is null)
        {
            return;
        }

        foreach ((int id, GroundNode? node) in layout.Nodes)
        {
            // Each edge should appear exactly once in the node's adjacency list
            var dupes = node.Edges.GroupBy(e => (e.Nodes[0].Id, e.Nodes[1].Id, e.TaxiwayName)).Where(g => g.Count() > 1).ToList();
            Assert.True(
                dupes.Count == 0,
                $"Node {id} has duplicate edges: {string.Join(", ", dupes.Select(g => $"{g.Key.TaxiwayName}({g.Key.Item1}->{g.Key.Item2}) x{g.Count()}"))}"
            );
        }
    }

    // -------------------------------------------------------------------------
    // Pathfinder route ranking: fewest taxiway transitions should rank first
    // -------------------------------------------------------------------------

    private static GroundNode? FindNodeOnTaxiway(AirportGroundLayout layout, string taxiwayName)
    {
        foreach (GroundNode node in layout.Nodes.Values)
        {
            if (node.Type != GroundNodeType.TaxiwayIntersection)
            {
                continue;
            }

            foreach (IGroundEdge edge in node.Edges)
            {
                if (edge.MatchesTaxiway(taxiwayName))
                {
                    return node;
                }
            }
        }

        return null;
    }

    private static GroundNode? FindHoldShortForRunway(AirportGroundLayout layout, string runway)
    {
        foreach (GroundNode node in layout.Nodes.Values)
        {
            if (node.Type == GroundNodeType.RunwayHoldShort && node.RunwayId is { } rwyId && rwyId.Contains(runway))
            {
                return node;
            }
        }

        return null;
    }

    private static List<string> GetTaxiwaySequence(TaxiRoute route)
    {
        var names = new List<string>();
        foreach (TaxiRouteSegment seg in route.Segments)
        {
            // A fillet's composite label ("W - B") is the junction, not a taxiway of its own: count it as the
            // taxiway it is entered from, exactly as the pathfinder's transition cost does.
            string name = seg.Edge.Edge is GroundArc ? RouteCostFunction.ResolveTaxiwayName(seg.Edge.Edge, seg.FromNodeId) : seg.TaxiwayName;
            if (name.StartsWith("RWY", StringComparison.OrdinalIgnoreCase) || string.Equals(name, "RAMP", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (names.Count == 0 || !string.Equals(names[^1], name, StringComparison.OrdinalIgnoreCase))
            {
                names.Add(name.ToUpperInvariant());
            }
        }

        return names;
    }

    [Fact]
    public void OAK_FindRoutes_FromC_ToRunway30_PrefersCBW()
    {
        AirportGroundLayout? layout = LoadLayout("OAK");
        if (layout is null)
        {
            return;
        }

        // Find a node on C that also connects to B (the C/B junction)
        GroundNode? startNode = null;
        foreach (GroundNode node in layout.Nodes.Values)
        {
            if (node.Type != GroundNodeType.TaxiwayIntersection)
            {
                continue;
            }

            bool hasC = false;
            bool hasB = false;
            foreach (IGroundEdge edge in node.Edges)
            {
                if (edge.MatchesTaxiway("C"))
                {
                    hasC = true;
                }

                if (edge.MatchesTaxiway("B"))
                {
                    hasB = true;
                }
            }

            if (hasC && hasB)
            {
                startNode = node;
                break;
            }
        }

        Assert.NotNull(startNode);

        GroundNode? hsNode = FindHoldShortForRunway(layout, "30");
        Assert.NotNull(hsNode);

        List<TaxiRoute> routes = TaxiPathfinder.FindRoutes(
            layout,
            startNode.Id,
            hsNode.Id,
            null,
            3,
            null,
            AircraftCategory.Jet,
            WakeTurbulenceData.WakeClass.Large
        );
        Assert.True(routes.Count > 0, "Should find at least one route from C/B junction to RWY 30");

        // The first (best) route should use B → W (with optional variant suffix
        // like W1 if the destination is a variant hold-short) — fewest taxiway transitions
        List<string> bestSeq = GetTaxiwaySequence(routes[0]);
        Assert.True(
            bestSeq.Count <= 4 && bestSeq.Contains("B") && bestSeq.Any(n => n.StartsWith("W", StringComparison.Ordinal)),
            $"Best route should go via B → W (few taxiways), got: [{string.Join(", ", bestSeq)}]"
        );

        // Should NOT route through S → T → U (many intermediate taxiways)
        Assert.DoesNotContain("S", bestSeq);
        Assert.DoesNotContain("T", bestSeq);
        Assert.DoesNotContain("U", bestSeq);
    }

    [Fact]
    public void OAK_FindRoutes_RankedByTaxiwayTransitions()
    {
        AirportGroundLayout? layout = LoadLayout("OAK");
        if (layout is null)
        {
            return;
        }

        // From a C node to a runway 30 hold-short: verify routes are ranked
        // with fewer taxiway transitions first
        GroundNode? startNode = FindNodeOnTaxiway(layout, "C");
        Assert.NotNull(startNode);

        GroundNode? hsNode = FindHoldShortForRunway(layout, "30");
        Assert.NotNull(hsNode);

        List<TaxiRoute> routes = TaxiPathfinder.FindRoutes(
            layout,
            startNode.Id,
            hsNode.Id,
            null,
            3,
            null,
            AircraftCategory.Jet,
            WakeTurbulenceData.WakeClass.Large
        );
        if (routes.Count < 2)
        {
            return; // Can't test ranking with only one route
        }

        // The first route (from penalized A*) should have the fewest taxiway
        // transitions. Alternatives from Yen's K-shortest are sorted by distance,
        // so they may have fewer or more taxiways.
        List<string> firstSeq = GetTaxiwaySequence(routes[0]);
        int minTaxiways = routes.Min(r => GetTaxiwaySequence(r).Count);
        Assert.True(
            firstSeq.Count <= minTaxiways + 1,
            $"First route [{string.Join(", ", firstSeq)}] ({firstSeq.Count} taxiways) should be among the simplest; min across all routes is {minTaxiways}"
        );
    }

    [Fact]
    public void OAK_FindRoutes_FromParking_ToRunway30_FirstRouteIsReasonable()
    {
        AirportGroundLayout? layout = LoadLayout("OAK");
        if (layout is null)
        {
            return;
        }

        GroundNode? parking = FindParking(layout, "NEW7");
        Assert.NotNull(parking);

        // Target the runway-30 hold-short nearest the parking spot — the realistic exit a taxi
        // clearance would use. (A bare first-by-iteration hold-short can land on a mid-field
        // high-speed exit like W3, which legitimately needs extra taxiways to taxi up.)
        GroundNode? hsNode = layout
            .Nodes.Values.Where(n => n.Type == GroundNodeType.RunwayHoldShort && n.RunwayId is { } r && r.Contains("30"))
            .OrderBy(n => GeoMath.DistanceNm(parking.Position, n.Position))
            .FirstOrDefault();
        Assert.NotNull(hsNode);

        List<TaxiRoute> routes = TaxiPathfinder.FindRoutes(
            layout,
            parking.Id,
            hsNode.Id,
            null,
            3,
            null,
            AircraftCategory.Jet,
            WakeTurbulenceData.WakeClass.Large
        );
        Assert.True(routes.Count > 0, "Should find route from NEW7 to RWY 30");

        List<string> bestSeq = GetTaxiwaySequence(routes[0]);

        // The canonical route is D C B W — should not be something convoluted
        // with 6+ taxiway transitions
        Assert.True(
            bestSeq.Count <= 5,
            $"Best route from NEW7 to RWY 30 should have ≤5 taxiways, got {bestSeq.Count}: [{string.Join(", ", bestSeq)}]"
        );
    }

    // -------------------------------------------------------------------------
    // P4.2: SFO E2E
    // -------------------------------------------------------------------------

    [Fact]
    public void SFO_LayoutLoads_HasMultipleRunwayHoldShorts()
    {
        AirportGroundLayout? layout = LoadLayout("SFO");
        if (layout is null)
        {
            return;
        }

        Assert.True(layout.Nodes.Count > 0);
        Assert.True(layout.Edges.Count > 0);

        // SFO has parallel runways — should have hold-shorts for multiple runways
        var holdShortRunways = layout
            .Nodes.Values.Where(n => n.Type == GroundNodeType.RunwayHoldShort && n.RunwayId is not null)
            .Select(n => n.RunwayId!.ToString())
            .Distinct()
            .ToList();

        Assert.True(holdShortRunways.Count >= 2, $"SFO should have hold-shorts for multiple runways, got: [{string.Join(", ", holdShortRunways)}]");
    }

    [Fact]
    public void SFO_TaxiRoute_HasVariantInference()
    {
        AirportGroundLayout? layout = LoadLayout("SFO");
        if (layout is null)
        {
            return;
        }

        // Check that SFO has taxiway variants (e.g., A1, A2, etc.)
        var taxiwayNames = layout.Edges.Select(e => e.TaxiwayName).Where(n => n is not null).Distinct(StringComparer.OrdinalIgnoreCase).ToList();

        // SFO should have multiple taxiway variants
        bool hasVariants = taxiwayNames.Any(n => n.Length >= 2 && char.IsLetter(n[0]) && char.IsDigit(n[^1]));
        Assert.True(hasVariants, $"SFO should have taxiway variants (e.g., A1). Found: [{string.Join(", ", taxiwayNames.Take(20))}]");
    }

    // -------------------------------------------------------------------------
    // SFO E2E: Issue #13 — SKW5966 pushback + taxi routing
    //
    // SFO T7A spur connects terminal gates (7, 7A, 7B) to taxiway A:
    //   point 0 (south dead end) → ... → point 5 (A junction, shared node)
    //   Gate 7A is a "spot" node near T7A point 4.
    //
    // SKW5966 pushed back to T7A point 2 (mid-spur, heading 284°).
    // "TAXI HERE" on gate 7A sent "TAXI T7A" which walked south to the
    // dead end instead of north toward gate 7A. The correct command should
    // include the destination spot: TAXI $7A or TAXI T7A $7A.
    // -------------------------------------------------------------------------

    /// <summary>
    /// Find the T7A/A junction node and the post-pushback node (T7A point 2).
    /// Returns (pushbackNode, junctionNode, spot7ANode) or nulls if layout unavailable.
    /// </summary>
    private static (GroundNode? pushback, GroundNode? junction, GroundNode? spot7A) FindSfoT7ANodes(AirportGroundLayout layout)
    {
        GroundNode? spot7A = layout.FindSpotByName("7A");
        if (spot7A is null)
        {
            return (null, null, null);
        }

        var t7aEdges = layout.Edges.Where(e => e.MatchesTaxiway("T7A")).ToList();
        if (t7aEdges.Count == 0)
        {
            return (null, null, null);
        }

        var t7aNodeIds = t7aEdges.SelectMany(e => new[] { e.Nodes[0].Id, e.Nodes[1].Id }).Distinct().ToHashSet();

        // Junction: T7A node that also has an A edge
        GroundNode? junction = layout.Nodes.Values.FirstOrDefault(n => t7aNodeIds.Contains(n.Id) && n.Edges.Any(e => e.MatchesTaxiway("A")));

        // Pushback node: T7A point 2 at (37.620251, -122.385900) — the node SKW5966 pushed back to
        // Find the T7A node closest to that coordinate
        GroundNode? pushback = layout
            .Nodes.Values.Where(n => t7aNodeIds.Contains(n.Id))
            .OrderBy(n => GeoMath.DistanceNm(n.Position, new LatLon(37.620251, -122.385900)))
            .FirstOrDefault();

        return (pushback, junction, spot7A);
    }

    [Fact]
    public void SFO_TaxiT7A_FromPushback_GoesWrongDirection()
    {
        // Demonstrates the bug: TAXI T7A from the pushback node walks south
        // to the dead end because WalkTaxiway has no directional context.
        AirportGroundLayout? layout = LoadLayout("SFO");
        if (layout is null)
        {
            return;
        }

        (GroundNode? pushback, GroundNode? _, GroundNode? spot7A) = FindSfoT7ANodes(layout);
        Assert.NotNull(pushback);
        Assert.NotNull(spot7A);

        AircraftState ac = MakeGroundAircraft("SFO", pushback.Position);

        // TAXI T7A — bare taxiway, no destination. This is what the buggy "TAXI HERE" sent.
        var taxi = new TaxiCommand(["T7A"], [], Expedite: false);
        CommandResult result = GroundCommandHandler.TryTaxi(ac, taxi, layout);
        Assert.True(result.Success, $"Taxi T7A should succeed: {result.Message}");

        // The route goes south (away from gate 7A and taxiway A).
        // Last segment ends at the southernmost T7A node (dead end).
        TaxiRouteSegment lastSeg = ac.Ground.AssignedTaxiRoute!.Segments[^1];
        GroundNode lastNode = layout.Nodes[lastSeg.ToNodeId];

        // The dead-end node should be further south (lower latitude) than the pushback node
        Assert.True(
            lastNode.Position.Lat < pushback.Position.Lat,
            $"TAXI T7A from pushback should go south (bug): last node lat={lastNode.Position.Lat:F6} should be < pushback lat={pushback.Position.Lat:F6}"
        );

        // The dead-end node is further from gate 7A than the pushback node is
        double pushbackToSpot = GeoMath.DistanceNm(pushback.Position, spot7A.Position);
        double deadEndToSpot = GeoMath.DistanceNm(lastNode.Position, spot7A.Position);
        Assert.True(
            deadEndToSpot > pushbackToSpot,
            $"Bug: taxi went away from gate 7A (deadEnd→7A={deadEndToSpot:F4}nm > pushback→7A={pushbackToSpot:F4}nm)"
        );
    }

    [Fact]
    public void SFO_TaxiToSpot7A_FromPushback_RoutesToGate()
    {
        // TAXI $7A — A* direct from pushback node to gate 7A.
        // Should route north along T7A toward the gate.
        AirportGroundLayout? layout = LoadLayout("SFO");
        if (layout is null)
        {
            return;
        }

        (GroundNode? pushback, GroundNode? _, GroundNode? spot7A) = FindSfoT7ANodes(layout);
        Assert.NotNull(pushback);
        Assert.NotNull(spot7A);

        AircraftState ac = MakeGroundAircraft("SFO", pushback.Position);

        // TAXI $7A — no explicit path, A* to spot
        var taxi = new TaxiCommand([], [], Expedite: false, DestinationSpot: "7A");
        CommandResult result = GroundCommandHandler.TryTaxi(ac, taxi, layout);
        Assert.True(result.Success, $"TAXI $7A should succeed: {result.Message}");

        // Route should end at or very near gate 7A
        TaxiRouteSegment lastSeg = ac.Ground.AssignedTaxiRoute!.Segments[^1];
        GroundNode lastNode = layout.Nodes[lastSeg.ToNodeId];
        double distToSpot = GeoMath.DistanceNm(lastNode.Position, spot7A.Position);
        Assert.True(distToSpot < 0.02, $"TAXI $7A should end near gate 7A: last node dist={distToSpot:F4}nm");

        // Route should go north (toward gate 7A), not south
        Assert.True(
            lastNode.Position.Lat > pushback.Position.Lat,
            $"Route should go north: last lat={lastNode.Position.Lat:F6} > pushback lat={pushback.Position.Lat:F6}"
        );
    }

    [Fact]
    public void SFO_TaxiT7A_ToSpot7A_FromPushback_RoutesToGate()
    {
        // TAXI T7A $7A — explicit T7A path extended to gate 7A.
        // ResolveExplicitPath walks T7A (south to dead end), then A* extends to 7A.
        AirportGroundLayout? layout = LoadLayout("SFO");
        if (layout is null)
        {
            return;
        }

        (GroundNode? pushback, GroundNode? _, GroundNode? spot7A) = FindSfoT7ANodes(layout);
        Assert.NotNull(pushback);
        Assert.NotNull(spot7A);

        AircraftState ac = MakeGroundAircraft("SFO", pushback.Position);

        // TAXI T7A $7A — explicit path + spot destination
        var taxi = new TaxiCommand(["T7A"], [], Expedite: false, DestinationSpot: "7A");
        CommandResult result = GroundCommandHandler.TryTaxi(ac, taxi, layout);

        if (result.Success)
        {
            // If it succeeds, verify route ends near gate 7A
            TaxiRouteSegment lastSeg = ac.Ground.AssignedTaxiRoute!.Segments[^1];
            GroundNode lastNode = layout.Nodes[lastSeg.ToNodeId];
            double distToSpot = GeoMath.DistanceNm(lastNode.Position, spot7A.Position);
            Assert.True(distToSpot < 0.02, $"TAXI T7A $7A should end near gate 7A: last node dist={distToSpot:F4}nm");
        }
        else
        {
            // Document the failure — T7A walks to dead end, then A* from dead end to 7A
            // may or may not find a route depending on graph connectivity.
            // This is acceptable: TAXI $7A (no explicit path) is the better command.
            Assert.Contains("7A", result.Message!);
        }
    }

    [Fact]
    public void SFO_TaxiT7A_RouteCompletesWithHoldingInPosition()
    {
        // Verify Bug 2 fix: after TAXI T7A completes (at dead end),
        // aircraft has HoldingInPositionPhase — not phase-less.
        AirportGroundLayout? layout = LoadLayout("SFO");
        if (layout is null)
        {
            return;
        }

        (GroundNode? pushback, GroundNode? _, GroundNode? _) = FindSfoT7ANodes(layout);
        Assert.NotNull(pushback);

        AircraftState ac = MakeGroundAircraft("SFO", pushback.Position);

        var taxi = new TaxiCommand(["T7A"], [], Expedite: false);
        CommandResult result = GroundCommandHandler.TryTaxi(ac, taxi, layout);
        Assert.True(result.Success, $"Taxi T7A should succeed: {result.Message}");

        // Route should be short (only a few segments on the spur)
        Assert.True(
            ac.Ground.AssignedTaxiRoute!.Segments.Count <= 10,
            $"T7A spur should be short, got {ac.Ground.AssignedTaxiRoute.Segments.Count} segments"
        );

        // Run taxi naturally — T7A spur is ~0.05nm. TaxiingPhase publishes heading and speed targets;
        // FlightPhysics is the only integrator of ground speed and position, so the loop runs both halves
        // in tick order (phases first, then physics) exactly as the sim's tick spine does.
        var ctx = new PhaseContext
        {
            ActiveRunways = ActiveRunways.Empty,
            Aircraft = ac,
            Targets = ac.Targets,
            Category = AircraftCategory.Jet,
            DeltaSeconds = 1.0,
            GroundLayout = layout,
            Logger = Logger,
        };

        bool reachedIdle = false;
        for (int i = 0; i < 200; i++)
        {
            if (ac.Phases!.CurrentPhase is HoldingInPositionPhase)
            {
                reachedIdle = true;
                break;
            }

            if (ac.Phases.CurrentPhase is null)
            {
                break;
            }

            PhaseRunner.Tick(ac, ctx);
            FlightPhysics.Update(ac, ctx.DeltaSeconds, null, null, simTimeSeconds: i);
        }

        Assert.True(reachedIdle, $"Taxi should complete with HoldingInPositionPhase, got: {ac.Phases!.CurrentPhase?.Name ?? "null"}");
    }

    [Fact]
    public void SFO_TaxiToSpot7A_ThenRetaxi_Succeeds()
    {
        // End-to-end: TAXI $7A completes, aircraft is in HoldingInPositionPhase,
        // then a second taxi command succeeds.
        AirportGroundLayout? layout = LoadLayout("SFO");
        if (layout is null)
        {
            return;
        }

        (GroundNode? pushback, GroundNode? _, GroundNode? spot7A) = FindSfoT7ANodes(layout);
        Assert.NotNull(pushback);
        Assert.NotNull(spot7A);

        AircraftState ac = MakeGroundAircraft("SFO", pushback.Position);

        // Step 1: TAXI $7A
        var taxi1 = new TaxiCommand([], [], Expedite: false, DestinationSpot: "7A");
        CommandResult result1 = GroundCommandHandler.TryTaxi(ac, taxi1, layout);
        Assert.True(result1.Success, $"TAXI $7A should succeed: {result1.Message}");

        // Simulate route completion: place aircraft at destination and mark route done.
        TaxiRouteSegment lastSeg = ac.Ground.AssignedTaxiRoute!.Segments[^1];
        GroundNode lastNode = layout.Nodes[lastSeg.ToNodeId];
        ac.Position = lastNode.Position;
        ac.Ground.AssignedTaxiRoute.CurrentSegmentIndex = ac.Ground.AssignedTaxiRoute.Segments.Count;
        ac.Phases = new PhaseList();
        ac.Phases.Add(new HoldingInPositionPhase());
        ac.Phases.Start(MinCtx(ac));

        Assert.IsType<HoldingInPositionPhase>(ac.Phases.CurrentPhase);

        // Step 2: Issue another taxi — should succeed because HoldingInPositionPhase accepts Taxi
        var taxi2 = new TaxiCommand(["A"], [], Expedite: false);
        CommandResult result2 = GroundCommandHandler.TryTaxi(ac, taxi2, layout);
        Assert.True(result2.Success, $"Second taxi should succeed: {result2.Message}");
        Assert.IsType<TaxiingPhase>(ac.Phases.CurrentPhase);
    }

    [Fact]
    public void SFO_TaxiToSpot_AlreadyOnSpot_HoldsInPositionInsteadOfParking()
    {
        // A taxi spot is an intermediate waypoint the aircraft waits on, not a stand. TAXI $7A issued
        // while the aircraft already stands on 7A takes the zero-segment shortcut, which must reach the
        // same terminal phase TaxiingPhase.CompleteRoute picks when the aircraft has to drive there.
        AirportGroundLayout? layout = LoadLayout("SFO");
        if (layout is null)
        {
            return;
        }

        GroundNode? spot7A = layout.FindSpotNodeByName("7A");
        Assert.NotNull(spot7A);

        AircraftState ac = MakeGroundAircraft("SFO", spot7A.Position);

        CommandResult result = GroundCommandHandler.TryTaxi(ac, new TaxiCommand([], [], Expedite: false, DestinationSpot: "7A"), layout);
        Assert.True(result.Success, $"TAXI $7A should succeed: {result.Message}");

        Assert.Empty(ac.Ground.AssignedTaxiRoute!.Segments);
        Assert.IsType<HoldingInPositionPhase>(ac.Phases!.CurrentPhase);
        Assert.Null(ac.Ground.ParkingSpot);
    }

    [Fact]
    public void SFO_TaxiToGate_AlreadyAtGate_StillParks()
    {
        // The counter-case to the spot shortcut: a gate is a stand, so the zero-segment TAXI @D3 still
        // parks the aircraft and records the stand it occupies.
        AirportGroundLayout? layout = LoadLayout("SFO");
        if (layout is null)
        {
            return;
        }

        GroundNode? gateD3 = layout.FindParkingByName("D3");
        Assert.NotNull(gateD3);

        AircraftState ac = MakeGroundAircraft("SFO", gateD3.Position);

        CommandResult result = GroundCommandHandler.TryTaxi(ac, new TaxiCommand([], [], Expedite: false, DestinationParking: "D3"), layout);
        Assert.True(result.Success, $"TAXI @D3 should succeed: {result.Message}");

        Assert.Empty(ac.Ground.AssignedTaxiRoute!.Segments);
        Assert.IsType<AtParkingPhase>(ac.Phases!.CurrentPhase);
        Assert.Equal("D3", ac.Ground.ParkingSpot);
    }

    // -------------------------------------------------------------------------
    // SFO E2E: Issue #39 — taxiways not detected as connecting to runway 28R
    //
    // `TAXI C E 28R HS E` fails with "specify connecting taxiway" because
    // taxiway E has no hold-short node for runway 28R. The error lists
    // taxiways that DO connect (C, C2, C3, D, K, L, N, P, Q, R, S1, S2, T)
    // but E is missing.
    // -------------------------------------------------------------------------

    [Fact]
    public void SFO_TaxiCE_ToRunway28R_ShouldSucceed()
    {
        AirportGroundLayout? layout = LoadLayout("SFO");
        if (layout is null)
        {
            return;
        }

        // Find a C-only node (not at C/E junction) to simulate a realistic start
        GroundNode? cOnlyNode = layout.Nodes.Values.FirstOrDefault(n =>
            n.Edges.Any(e => e.MatchesTaxiway("C")) && !n.Edges.Any(e => e.MatchesTaxiway("E")) && n.Type == GroundNodeType.TaxiwayIntersection
        );
        Assert.NotNull(cOnlyNode);

        AircraftState ac = MakeGroundAircraft("SFO", cOnlyNode.Position);

        // TAXI C E 28R — should find a route from C via E to runway 28R
        var taxi = new TaxiCommand(["C", "E"], [], Expedite: false, DestinationRunway: "28R");
        CommandResult result = GroundCommandHandler.TryTaxi(ac, taxi, layout);

        Assert.True(result.Success, $"TAXI C E 28R should succeed: {result.Message}");
    }

    [Fact]
    public void SFO_TaxiwayE_HasHoldShortFor28R()
    {
        AirportGroundLayout? layout = LoadLayout("SFO");
        if (layout is null)
        {
            return;
        }

        // Find all hold-short nodes for 28R/10L
        var hs28R = layout
            .Nodes.Values.Where(n =>
                n.Type == GroundNodeType.RunwayHoldShort && n.RunwayId is { } rId && (rId.Contains("28R") || rId.Contains("10L"))
            )
            .ToList();

        Assert.True(hs28R.Count > 0, "SFO should have hold-short nodes for 28R/10L");

        // Collect all taxiways that connect to 28R hold-short nodes
        var connectingTaxiways = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (GroundNode? hs in hs28R)
        {
            foreach (IGroundEdge edge in hs.Edges)
            {
                if (!edge.IsRunwayCenterline)
                {
                    connectingTaxiways.Add(edge.TaxiwayName);
                }
            }
        }

        // Taxiway E should be among them
        Assert.True(
            connectingTaxiways.Contains("E"),
            $"Taxiway E should connect to a 28R hold-short. Connected taxiways: [{string.Join(", ", connectingTaxiways.Order())}]"
        );
    }

    [Fact]
    public void SFO_TaxiM1_ToRunway1L_ShouldSucceed()
    {
        AirportGroundLayout? layout = LoadLayout("SFO");
        if (layout is null)
        {
            return;
        }

        // Find a node on M1 (not at a multi-taxiway junction)
        GroundNode? m1Node = layout.Nodes.Values.FirstOrDefault(n =>
            n.Edges.Any(e => e.MatchesTaxiway("M1")) && n.Type == GroundNodeType.TaxiwayIntersection
        );
        Assert.NotNull(m1Node);

        AircraftState ac = MakeGroundAircraft("SFO", m1Node.Position);

        // TAXI M1 to runway 1L — M1 connects to 1L holds-short
        var taxi = new TaxiCommand(["M1"], [], Expedite: false, DestinationRunway: "1L");
        CommandResult result = GroundCommandHandler.TryTaxi(ac, taxi, layout);

        Assert.True(result.Success, $"TAXI M1 1L should succeed: {result.Message}");
    }

    [Fact]
    public void OAK_TaxiFromPCM_B_ToRunway28L_StopsAtFirstHoldShort()
    {
        AirportGroundLayout? layout = LoadLayout("OAK");
        if (layout is null)
        {
            return;
        }

        GroundNode? parking = FindParking(layout, "PCM1");
        Assert.NotNull(parking);

        AircraftState ac = MakeGroundAircraft(position: parking.Position);

        var taxi = new TaxiCommand(["B"], [], Expedite: false, DestinationRunway: "28L");
        CommandResult result = GroundCommandHandler.TryTaxi(ac, taxi, layout);
        Assert.True(result.Success, $"Taxi should succeed: {result.Message}");

        TaxiRoute route = ac.Ground.AssignedTaxiRoute!;
        var crossings = route.HoldShortPoints.Where(h => h.Reason == HoldShortReason.RunwayCrossing).ToList();
        var destinations = route.HoldShortPoints.Where(h => h.Reason == HoldShortReason.DestinationRunway).ToList();

        string hsInfo = string.Join("; ", route.HoldShortPoints.Select(h => $"node={h.NodeId} target={h.TargetName} reason={h.Reason}"));

        // Route should stop at the first 28L/10R hold-short on B, not walk past both runways
        Assert.Single(destinations);
        Assert.Empty(crossings);
        Assert.False(
            route.HoldShortPoints.Any(h => h.TargetName is not null && h.TargetName.Contains("28R")),
            $"Route should NOT cross 28R/10L. Hold-shorts: [{hsInfo}]"
        );

        // Destination hold-short should be at a 28L/10R hold-short node
        HoldShortPoint destHs = destinations[0];
        Assert.NotNull(destHs.TargetName);
        Assert.Contains("28L", destHs.TargetName);
    }

    // -------------------------------------------------------------------------
    // SFO E2E: Push to named spot
    // -------------------------------------------------------------------------

    [Fact]
    public void SFO_PushbackToSpot_SetsDirectReversePhase()
    {
        // PUSH @A9 from parking A4: a tug move whose last planned move ends on A9, with no taxi route (a
        // pushback is towed to the stand, it does not taxi there).
        AirportGroundLayout? layout = LoadLayout("SFO");
        if (layout is null)
        {
            return;
        }

        GroundNode? a4 = FindParking(layout, "A4");
        GroundNode? a9 = FindParking(layout, "A9");
        Assert.NotNull(a4);
        Assert.NotNull(a9);

        AircraftState ac = MakeGroundAircraft("SFO", a4.Position);
        ac.TrueHeading = new TrueHeading(a4.TrueHeading?.Degrees ?? 104);

        var cmd = new PushbackCommand(null, null, null, PushDestination.AtParking("A9", null), false);
        string? startingStand = ac.Ground.ParkingSpot;
        CommandResult result = GroundCommandHandler.TryPushback(ac, cmd, layout, null, ActiveRunways.Empty);

        Assert.True(result.Success, $"PUSH @A9 should succeed: {result.Message}");
        Assert.Contains("A9", result.Message!);
        PushbackPhase phase = Assert.IsType<PushbackPhase>(ac.Phases!.CurrentPhase);
        Assert.Equal(startingStand, ac.Ground.ParkingSpot);
        Assert.Equal(new ParkingSpotChange("A9"), phase.ParkingSpotOnFirstMove);

        // No taxi route, and the last queued tug move is planned to end on A9.
        Assert.Null(ac.Ground.AssignedTaxiRoute);
        Assert.True(phase.StartsAtStand, "the first move off A4 is the stand push-off");
        PushbackPhase lastMove = ac.Phases.Phases.OfType<PushbackPhase>().Last();
        double distToA9 = GeoMath.DistanceNm(lastMove.PlannedEnd, a9.Position);
        Assert.True(distToA9 < 0.02, $"Pushback should end on A9: dist={distToA9:F4}nm");
        Assert.IsType<AtParkingPhase>(ac.Phases.Phases[^1]);
    }

    // -------------------------------------------------------------------------
    // OAK: Taxi from 28R exit on G to parking SIG1
    // -------------------------------------------------------------------------

    [Fact]
    public void OAK_TaxiGFromRunway28RExit_ToSIG1_DoesNotCrossRunway()
    {
        AirportGroundLayout? layout = LoadLayout("OAK");
        if (layout is null)
        {
            return;
        }

        GroundNode? sig1 = layout.FindHelipadByName("SIG1") ?? layout.FindParkingByName("SIG1");
        Assert.NotNull(sig1);

        // Find the 28R hold-short node on taxiway G (north side — the exit side after landing 28R).
        // SIG1 is north of 28R, so the correct hold-short is the one closer to SIG1.
        List<GroundNode> holdShortNodes = layout.GetRunwayHoldShortNodes("28R");
        GroundNode? exitHoldShort = null;
        double bestDist = double.MaxValue;
        foreach (GroundNode hs in holdShortNodes)
        {
            bool onG = hs.Edges.Any(e => e.MatchesTaxiway("G"));
            if (!onG)
            {
                continue;
            }

            // Pick the one closer to SIG1 (north side)
            double dist = GeoMath.DistanceNm(hs.Position, sig1.Position);
            if (dist < bestDist)
            {
                bestDist = dist;
                exitHoldShort = hs;
            }
        }

        Assert.NotNull(exitHoldShort);

        AircraftState ac = MakeGroundAircraft(position: exitHoldShort.Position);
        // Facing up G toward SIG1, as an exited aircraft does.
        ac.TrueHeading = new TrueHeading(
            GeoMath.BearingTo(
                exitHoldShort.Position,
                exitHoldShort
                    .Edges.OfType<GroundEdge>()
                    .Where(e => e.MatchesTaxiway("G"))
                    .Select(e => e.OtherNode(exitHoldShort))
                    .MinBy(n => GeoMath.DistanceNm(n.Position, sig1.Position))!
                    .Position
            )
        );

        var taxi = new TaxiCommand(["G"], [], Expedite: false, DestinationParking: "SIG1");
        CommandResult result = GroundCommandHandler.TryTaxi(ac, taxi, layout);

        Assert.True(result.Success, $"Taxi should succeed: {result.Message}");
        Assert.NotNull(ac.Ground.AssignedTaxiRoute);

        TaxiRoute route = ac.Ground.AssignedTaxiRoute!;
        string hsInfo = string.Join("; ", route.HoldShortPoints.Select(h => $"node={h.NodeId} target={h.TargetName} reason={h.Reason}"));

        // Route should NOT cross runway 28R — aircraft is already on the correct side
        Assert.False(
            route.HoldShortPoints.Any(h => h.Reason == HoldShortReason.RunwayCrossing),
            $"Route should not cross any runway. Hold-shorts: [{hsInfo}]"
        );

        // Route summary should mention @SIG1
        string summary = route.ToSummary();
        Assert.Contains("@SIG1", summary, StringComparison.OrdinalIgnoreCase);
    }
}
