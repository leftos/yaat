using Xunit;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Data.Faa;

namespace Yaat.Sim.Tests.Data.Airport;

/// <summary>
/// Which side of which crossing each runway bar on a route is, on real layouts. Bars are found by taxiway and runway: their ids
/// change with the graph.
/// </summary>
public sealed class RouteRunwayBarsTests(ITestOutputHelper output)
{
    private static readonly TaxiClass Jet = new(AircraftCategory.Jet, WakeTurbulenceData.WakeClass.Large);

    private static AirportGroundLayout Layout(string airport)
    {
        TestVnasData.EnsureInitialized();
        return new TestAirportGroundData().GetLayout(airport) ?? throw new InvalidOperationException($"no {airport} test layout");
    }

    private static List<GroundNode> Bars(AirportGroundLayout layout, string runway, string taxiway) =>
        TestLayoutNodes.RunwayHoldShortsOnTaxiway(layout, runway, taxiway);

    private static double Ft(GroundNode a, GroundNode b) => GeoMath.DistanceNm(a.Position, b.Position) * GeoMath.FeetPerNm;

    private IReadOnlyList<RouteRunwayBar> Judge(AirportGroundLayout layout, IReadOnlyList<TaxiRouteSegment> segments)
    {
        IReadOnlyList<RouteRunwayBar> rows = RouteRunwayBars.Of(layout, segments);
        foreach (RouteRunwayBar row in rows)
        {
            output.WriteLine($"segment {row.SegmentIndex}: #{row.NodeId} {row.RunwayId} {row.Role}, partner row {row.PartnerRow}");
        }

        return rows;
    }

    /// <summary>The route over the graph edges between consecutive <paramref name="nodes"/>.</summary>
    private static List<TaxiRouteSegment> Through(params GroundNode[] nodes)
    {
        var segments = new List<TaxiRouteSegment>();
        for (int i = 0; i + 1 < nodes.Length; i++)
        {
            GroundNode from = nodes[i];
            GroundNode to = nodes[i + 1];
            IGroundEdge edge = from.Edges.First(e => e.OtherNode(from) == to);
            segments.Add(new TaxiRouteSegment { TaxiwayName = edge.TaxiwayName, Edge = edge.Directed(from, to) });
        }

        return segments;
    }

    /// <summary>One straight line between two nodes, as a route that goes straight over a runway drives.</summary>
    private static List<TaxiRouteSegment> Chord(GroundNode from, GroundNode to)
    {
        GroundEdge edge = VirtualNode.CreateEdge(from, to, "H");
        return [new TaxiRouteSegment { TaxiwayName = "H", Edge = edge.Directed(from, to) }];
    }

    private static void AssertCrossing(IReadOnlyList<RouteRunwayBar> rows, int entryRow, int entryNode, int exitNode)
    {
        RouteRunwayBar entry = rows[entryRow];
        Assert.Equal(entryNode, entry.NodeId);
        Assert.Equal(RunwayBarRole.Entry, entry.Role);
        Assert.True(entry.IsHoldPoint);
        RouteRunwayBar exit = rows[Assert.NotNull(entry.PartnerRow)];
        Assert.Equal(exitNode, exit.NodeId);
        Assert.Equal(RunwayBarRole.Exit, exit.Role);
        Assert.Equal(entryRow, exit.PartnerRow);
        Assert.False(exit.IsHoldPoint);
    }

    /// <summary>
    /// KOAK, off 28R at G, along C and back over 28R at B to 28L: the bar on G is where the route leaves 28R, the near bar on B
    /// is the entry of a crossing of its own, and 28L's bar ends the route.
    /// </summary>
    [Fact]
    public void LeavingTheRunwayThenCrossingItLater_TheLaterNearBarIsAnEntry()
    {
        AirportGroundLayout layout = Layout("OAK");
        GroundNode onRunway = layout.Nodes.Values.First(n =>
            n.Edges.Any(e => e.MatchesTaxiway("G")) && n.Edges.Any(e => e.IsRunwayCenterline && e.MatchesRunway("28R"))
        );
        TaxiRoute? route = TaxiPathfinder.ResolveExplicitPath(
            layout,
            onRunway.Id,
            ["G", "C", "B"],
            out string? failReason,
            new ExplicitPathOptions
            {
                StartPose = null,
                OccupiedTaxiway = null,
                ImpliedLeadTaxiway = null,
                AircraftLengthFt = AircraftLength.ResolveFt("C172"),
                DestinationRunway = "28L",
            },
            Jet
        );
        Assert.Null(failReason);
        Assert.NotNull(route);

        IReadOnlyList<RouteRunwayBar> rows = Judge(layout, route.Segments);

        List<GroundNode> onB = Bars(layout, "28R", "B");
        GroundNode bar28L = layout.Nodes[route.Segments[^1].ToNodeId];
        GroundNode near = onB.MaxBy(n => Ft(n, bar28L))!;
        GroundNode far = onB.MinBy(n => Ft(n, bar28L))!;
        Assert.Equal(4, rows.Count);
        Assert.Contains(rows[0].NodeId, Bars(layout, "28R", "G").Select(n => n.Id));
        Assert.Equal(RunwayBarRole.Exit, rows[0].Role);
        Assert.True(rows[0].LeavesStartRunway);
        Assert.True(rows[0].IsHoldPoint);
        AssertCrossing(rows, 1, near.Id, far.Id);
        Assert.Equal(bar28L.Id, rows[3].NodeId);
        Assert.Equal(RunwayBarRole.Entry, rows[3].Role);
        Assert.Null(rows[3].PartnerRow);
    }

    /// <summary>
    /// The far bar of every bar of a KOAK route is the partner <see cref="RouteRunwayBars.Of"/> gives its entry, and none for a bar the
    /// route only leaves a runway by, though a later bar of the same runway follows it.
    /// </summary>
    [Theory]
    [InlineData("G", "G C B", 1)]
    [InlineData("C1", "C1 C B", 2)]
    [InlineData("G", "G", 0)]
    [InlineData("B", "B", 0)]
    public void FarBarOf_IsThePartnerOfAnEntryOnly(string onRunwayAt, string path, int crossings)
    {
        AirportGroundLayout layout = Layout("OAK");
        GroundNode onRunway = layout.Nodes.Values.First(n =>
            n.Edges.Any(e => e.MatchesTaxiway(onRunwayAt)) && n.Edges.Any(e => e.IsRunwayCenterline && e.MatchesRunway("28R"))
        );
        TaxiRoute? route = TaxiPathfinder.ResolveExplicitPath(
            layout,
            onRunway.Id,
            [.. path.Split(' ')],
            out string? failReason,
            new ExplicitPathOptions
            {
                StartPose = null,
                OccupiedTaxiway = null,
                ImpliedLeadTaxiway = null,
                AircraftLengthFt = AircraftLength.ResolveFt("C172"),
                DestinationRunway = "28L",
            },
            Jet
        );
        Assert.Null(failReason);
        Assert.NotNull(route);

        IReadOnlyList<RouteRunwayBar> rows = Judge(layout, route.Segments);

        Assert.Equal(RunwayBarRole.Exit, rows[0].Role);
        Assert.Null(RouteRunwayBars.FarBarOf(rows, rows[0].SegmentIndex));
        foreach (RouteRunwayBar row in rows)
        {
            RouteRunwayBar? partner = (row.IsEntry && (row.PartnerRow is { } index)) ? rows[index] : null;
            Assert.Same(partner, RouteRunwayBars.FarBarOf(rows, row.SegmentIndex));
        }

        Assert.Equal(crossings, rows.Count(row => RouteRunwayBars.FarBarOf(rows, row.SegmentIndex) is not null));
    }

    /// <summary>
    /// KSFO H over 19R touches no node on the centreline, and its two bars lie at different distances from it. The same two bars
    /// are one crossing in both directions, along the taxiway and on a straight line over.
    /// </summary>
    [Theory]
    [InlineData("19R", "H", "H", false)]
    [InlineData("19R", "H", "H", true)]
    [InlineData("28R", "Q", "K", false)]
    public void CrossingWithBarsAtUnequalDistances_IsOneCrossingBothWays(string runway, string nearTaxiway, string farTaxiway, bool straightOver)
    {
        AirportGroundLayout layout = Layout("SFO");
        GroundNode a = Bars(layout, runway, nearTaxiway)[0];
        GroundNode b = Bars(layout, runway, farTaxiway).Where(n => n.Id != a.Id).MaxBy(n => n.Position.Lat)!;
        foreach ((GroundNode from, GroundNode to) in new[] { (a, b), (b, a) })
        {
            List<TaxiRouteSegment> segments = straightOver
                ? Chord(from, to)
                : TaxiPathfinder.FindRoute(layout, from.Id, to.Id, AircraftCategory.Jet, WakeTurbulenceData.WakeClass.Large)?.Segments ?? [];
            Assert.NotEmpty(segments);

            IReadOnlyList<RouteRunwayBar> rows = [.. Judge(layout, segments).Where(row => row.RunwayId.Contains(runway))];

            AssertCrossing(rows, 0, from.Id, to.Id);
            Assert.Equal(RouteRunwayBar.StartSegmentIndex, rows[0].SegmentIndex);
        }
    }

    /// <summary>KSFO D at 28R's north bar: the graph neighbour on the runway's side of the bar, and the one outside.</summary>
    private static (AirportGroundLayout Layout, GroundNode Bar, GroundNode Inside, GroundNode Outside) SfoBarOnD()
    {
        AirportGroundLayout layout = Layout("SFO");
        List<GroundNode> bars = Bars(layout, "28R", "D");
        GroundNode bar = bars.MaxBy(n => n.Position.Lat)!;
        GroundNode opposite = bars.MinBy(n => n.Position.Lat)!;
        List<GroundNode> neighbours = [.. bar.Edges.Select(e => e.OtherNode(bar))];
        return (layout, bar, neighbours.MinBy(n => Ft(n, opposite))!, neighbours.MaxBy(n => Ft(n, opposite))!);
    }

    [Fact]
    public void StartingOnABar_LeadingAway_IsAnExit()
    {
        (AirportGroundLayout layout, GroundNode bar, GroundNode _, GroundNode outside) = SfoBarOnD();

        RouteRunwayBar row = Assert.Single(Judge(layout, Through(bar, outside)));

        Assert.Equal(RunwayBarRole.Exit, row.Role);
        Assert.True(row.LeavesStartRunway);
    }

    [Fact]
    public void StartingOnABar_LeadingIn_IsAnEntryWithNoExit()
    {
        (AirportGroundLayout layout, GroundNode bar, GroundNode inside, GroundNode _) = SfoBarOnD();

        RouteRunwayBar row = Assert.Single(Judge(layout, Through(bar, inside)));

        Assert.Equal(RunwayBarRole.Entry, row.Role);
        Assert.Null(row.PartnerRow);
    }

    [Fact]
    public void EndingAtABarFromOutside_IsAnEntry()
    {
        (AirportGroundLayout layout, GroundNode bar, GroundNode _, GroundNode outside) = SfoBarOnD();

        Assert.Equal(RunwayBarRole.Entry, Assert.Single(Judge(layout, Through(outside, bar))).Role);
    }

    [Fact]
    public void TurningAboutAtTheBar_IsBothAndPairsWithTheNextExit()
    {
        (AirportGroundLayout layout, GroundNode bar, GroundNode inside, GroundNode outside) = SfoBarOnD();

        IReadOnlyList<RouteRunwayBar> rows = Judge(layout, Through(inside, bar, inside, bar, outside));

        Assert.Equal([RunwayBarRole.Both, RunwayBarRole.Exit], rows.Select(row => row.Role));
        Assert.True(rows[0].IsHoldPoint);
        Assert.Equal(1, rows[0].PartnerRow);
        Assert.Equal(0, rows[1].PartnerRow);
    }

    [Fact]
    public void InAndBackOutOnTheSameSide_IsAnEntryAndItsExit()
    {
        (AirportGroundLayout layout, GroundNode bar, GroundNode inside, GroundNode outside) = SfoBarOnD();

        IReadOnlyList<RouteRunwayBar> rows = Judge(layout, Through(outside, bar, inside, bar, outside));

        AssertCrossing(rows, 0, bar.Id, bar.Id);
    }

    /// <summary>The bars painted on a KSFO runway either side of one that crosses it are one crossing of the protected runway.</summary>
    [Fact]
    public void BarsPaintedOnACrossingRunway_AreOneCrossingOfTheProtectedRunway()
    {
        AirportGroundLayout layout = Layout("SFO");
        List<List<GroundNode>> pairs =
        [
            .. layout
                .Nodes.Values.Where(n => (n.Type == GroundNodeType.RunwayHoldShort) && (n.EdgeOfRunway is not null) && (n.RunwayId is not null))
                .GroupBy(n => (n.RunwayId, n.EdgeOfRunway))
                .Select(g => g.ToList())
                .Where(g => g.Count == 2),
        ];
        Assert.NotEmpty(pairs);
        foreach (List<GroundNode> pair in pairs)
        {
            AssertCrossing(Judge(layout, Chord(pair[0], pair[1])), 0, pair[0].Id, pair[1].Id);
        }
    }

    [Fact]
    public void NoSegments_NoRows() => Assert.Empty(RouteRunwayBars.Of(Layout("SFO"), []));

    /// <summary>
    /// A route that leaves a runway by one taxiway and crosses it later on another holds short at the later crossing's near bar and
    /// lists no hold at its far bar, from the route builder and from the annotator alike.
    /// </summary>
    [Theory]
    [InlineData("OAK", "28R", "G", "C", "B")]
    [InlineData("OAK", "28L", "G", "C", "B")]
    [InlineData("PVD", "16", "B", "N", "F")]
    [InlineData("ROC", "04", "A1", "A", "E")]
    [InlineData("ROC", "28", "B", "C", "A")]
    [InlineData("CDW", "04", "N", "B", "P")]
    [InlineData("MKE", "25L", "T", "A", "R")]
    public void LaterCrossingOfTheRunwayLeft_IsHeldAtItsNearBar(string airport, string runway, string exit, string along, string back)
    {
        AirportGroundLayout layout = Layout(airport);
        GroundNode onRunway = layout.Nodes.Values.First(n =>
            n.Edges.Any(e => e.MatchesTaxiway(exit)) && n.Edges.Any(e => e.IsRunwayCenterline && e.MatchesRunway(runway))
        );
        TaxiRoute? route = TaxiPathfinder.ResolveExplicitPath(
            layout,
            onRunway.Id,
            [exit, along, back],
            out string? failReason,
            new ExplicitPathOptions
            {
                StartPose = null,
                OccupiedTaxiway = null,
                ImpliedLeadTaxiway = null,
                AircraftLengthFt = AircraftLength.ResolveFt("C172"),
                ExplicitHoldShorts = [HoldShortTarget.Parse(runway)],
            },
            Jet
        );
        Assert.Null(failReason);
        Assert.NotNull(route);
        List<int> met =
        [
            .. route
                .Segments.Select(s => layout.Nodes[s.ToNodeId])
                .Where(n => (n.Type == GroundNodeType.RunwayHoldShort) && (n.RunwayId?.Contains(runway) == true))
                .Select(n => n.Id),
        ];
        var annotated = new List<HoldShortPoint>();
        HoldShortAnnotator.AddImplicitRunwayHoldShorts(layout, route.Segments, annotated, startPose: null);
        output.WriteLine($"bars met {string.Join(" ", met)}; route holds {Ids(route.HoldShortPoints)}; annotator holds {Ids(annotated)}");

        Assert.True(met.Count >= 3, $"the route meets {met.Count} bars of {runway}");
        foreach (List<HoldShortPoint> holds in new[] { route.HoldShortPoints, annotated })
        {
            Assert.Contains(holds, h => h.NodeId == met[0]);
            Assert.Contains(holds, h => h.NodeId == met[1]);
            Assert.DoesNotContain(holds, h => h.NodeId == met[2]);
        }
    }

    private static string Ids(IEnumerable<HoldShortPoint> holds) => string.Join(" ", holds.Select(h => $"#{h.NodeId}"));
}
