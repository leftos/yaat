using System.Collections.Concurrent;
using Xunit;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Data.Airport.Pathfinding;

namespace Yaat.Sim.Tests.Fillet;

/// <summary>Rounding the junctions leaves every stand on a route: real layouts and sidecars.</summary>
public class FilletStandReachTests(ITestOutputHelper output)
{
    /// <summary>The only corner onto each of these stands is an arc too tight for any aircraft to steer, and its junction's node is gone.</summary>
    private static readonly string[] LostToTightArcs =
    [
        "AGS GA14",
        "BCT GA2",
        "CMH C56",
        "DTW A35",
        .. new[] { 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 14, 15, 16, 17, 20, 21, 22, 23, 24, 25, 26, 27 }.Select(n => $"EWR A{n}"),
        "PHX B1A",
        "PHX D1",
        "PHX D1",
        "PHX E1",
        "PHX E1",
        "PWM GA6",
        "SDF A1",
        "SJU SE4",
    ];

    /// <summary>
    /// No corner is left that a jet can turn through onto these stands: the pass dropped the one from the taxiway, or two
    /// junctions' cuts overlap on a short edge.
    /// </summary>
    private static readonly string[] LostToBrokenChains = ["EWR H1", "JLN GA17", .. Enumerable.Range(1, 10).Select(n => $"LEX SA{n}")];

    /// <summary>The shipping KSFO graph: a taxi route joins one bar of each runway to every stand.</summary>
    [Fact]
    public void EveryStand_IsReachedFromEveryLandingRunwayBar()
    {
        TestVnasData.EnsureInitialized();
        AirportGroundLayout layout = Assert.IsType<AirportGroundLayout>(new TestAirportGroundData().GetLayout("SFO"));
        AircraftCategory category = AircraftCategorization.Categorize("B738");
        WakeTurbulenceData.WakeClass wake = WakeTurbulenceData.WakeClassForType("B738", category);
        List<GroundNode> bars =
        [
            .. layout
                .Nodes.Values.Where(n => (n.Type == GroundNodeType.RunwayHoldShort) && (n.RunwayId is not null))
                .GroupBy(n => n.RunwayId!.Value.ToString())
                .Select(g => g.MinBy(n => n.Id)!),
        ];
        List<GroundNode> stands = [.. Stands(layout)];
        output.WriteLine($"{stands.Count} stands, bars {string.Join(", ", bars.Select(b => $"{b.Id} ({b.RunwayId})"))}");
        Assert.NotEmpty(bars);
        Assert.NotEmpty(stands);

        List<string?> unreached =
        [
            .. stands.Where(s => bars.Any(b => TaxiPathfinder.FindRoute(layout, b.Id, s.Id, category, wake) is null)).Select(s => s.Name),
        ];

        Assert.Empty(unreached);
    }

    /// <summary>
    /// Over every committed layout, a stand a jet can taxi to from some runway bar before the junctions are rounded is one it
    /// can taxi to after, but for the known losses: a new loss fails here, and so does a known one that no longer happens.
    /// </summary>
    [Fact]
    public void StandsReachableBeforeRounding_StayReachable_ButForTheKnownLosses()
    {
        TestVnasData.EnsureInitialized();
        string[] paths = [.. Directory.EnumerateFiles("TestData", "*.geojson").Order(StringComparer.Ordinal)];
        Assert.NotEmpty(paths);
        var lost = new ConcurrentBag<(string Airport, int Reached, string[] Lost)>();

        Parallel.ForEach(paths, path => lost.Add(LostStands(path)));

        List<string> actual =
        [
            .. lost.SelectMany(l => l.Lost.Select(stand => $"{l.Airport.ToUpperInvariant()} {stand}")).Order(StringComparer.Ordinal),
        ];
        output.WriteLine($"{paths.Length} layouts, {lost.Sum(l => l.Reached)} stands reachable before, {actual.Count} lost after");
        IEnumerable<string> known = LostToTightArcs.Concat(LostToBrokenChains).Order(StringComparer.Ordinal);
        Assert.Equal(string.Join('\n', known), string.Join('\n', actual));
    }

    /// <summary>
    /// Over every committed layout, how many corners the pass planned an arc for a jet cannot turn through, by cause: a stand
    /// can stay reachable from one side and lose the turn from the other. A new loss fails here, and so does a repair.
    /// </summary>
    [Fact]
    public void CornersPlannedAnArc_CanBeTurned_ButForTheKnownCount()
    {
        TestVnasData.EnsureInitialized();
        string[] airports =
        [
            .. Directory.EnumerateFiles("TestData", "*.geojson").Order(StringComparer.Ordinal).Select(p => Path.GetFileNameWithoutExtension(p)),
        ];
        Assert.NotEmpty(airports);

        var turns = airports.AsParallel().AsOrdered().Select(a => (Airport: a, Turns: LostTurns(a))).ToList();

        var lost = turns.SelectMany(t => t.Turns.Lost.Select(l => (t.Airport, l.Corner, l.Cause))).ToList();
        output.WriteLine($"{turns.Sum(t => t.Turns.Judged)} corners judged, {lost.Count} cannot be turned");
        foreach ((string airport, FilletCornerReport corner, LostTurnCause cause) in lost)
        {
            output.WriteLine(
                $"{cause} {airport} J{corner.JunctionNodeId} {corner.TaxiwayA} {corner.BearingA:F0}/{corner.TaxiwayB} {corner.BearingB:F0}"
            );
        }

        IEnumerable<string> counts = Enum.GetValues<LostTurnCause>().Select(cause => $"{cause} {lost.Count(l => l.Cause == cause)}");
        Assert.Equal(
            "45640 corners: TightArc 32, OverlappingCuts 39, ArmGone 0, Other 31",
            $"{turns.Sum(t => t.Turns.Judged)} corners: {string.Join(", ", counts)}"
        );
    }

    private static (string Airport, int Reached, string[] Lost) LostStands(string path)
    {
        string airport = Path.GetFileNameWithoutExtension(path);
        string geoJson = File.ReadAllText(path);
        AirportGroundLayout before = GeoJsonParser.Parse(airport, geoJson, null, TestLayoutInputs.For(airport, videoMap: null), FilletMode.None);
        AirportGroundLayout after = GeoJsonParser.Parse(airport, geoJson, null, TestLayoutInputs.For(airport, videoMap: null), FilletMode.Standard);
        HashSet<int> reachedBefore = ReachedStands(before);
        HashSet<int> reachedAfter = ReachedStands(after);
        return (airport, reachedBefore.Count, [.. reachedBefore.Except(reachedAfter).Order().Select(id => before.Nodes[id].Name ?? $"node {id}")]);
    }

    private static IEnumerable<GroundNode> Stands(AirportGroundLayout layout) =>
        layout.Nodes.Values.Where(n => (n.Type == GroundNodeType.Parking) && (n.Edges.Count > 0));

    /// <summary>The stands a jet taxiing from any runway bar can arrive at, turning within its limit at every node.</summary>
    private static HashSet<int> ReachedStands(AirportGroundLayout layout)
    {
        var stands = new HashSet<int>();
        var seen = new HashSet<(IGroundEdge Edge, int To, int Bearing)>();
        var queue = new Queue<(GroundNode At, double Bearing)>();

        void Take(GroundNode from, IGroundEdge edge, double bearingOnNoOp)
        {
            GroundNode to = edge.OtherNode(from);
            double bearing = GeometricAdmissibility.IsNoOpEdge(edge) ? bearingOnNoOp : GeometricAdmissibility.GetArrivalBearing(edge, from, to);
            if (!seen.Add((edge, to.Id, (int)bearing)))
            {
                return;
            }

            if (to.Type == GroundNodeType.Parking)
            {
                stands.Add(to.Id);
            }

            queue.Enqueue((to, bearing));
        }

        foreach (GroundNode bar in layout.Nodes.Values.Where(n => n.Type == GroundNodeType.RunwayHoldShort))
        {
            foreach (IGroundEdge edge in bar.Edges)
            {
                Take(bar, edge, GeometricAdmissibility.GetDepartureBearing(edge, bar, edge.OtherNode(bar)));
            }
        }

        while (queue.TryDequeue(out (GroundNode At, double Bearing) state))
        {
            foreach (IGroundEdge edge in state.At.Edges)
            {
                double departure = GeometricAdmissibility.GetDepartureBearing(edge, state.At, edge.OtherNode(state.At));
                if (GeometricAdmissibility.AdmitsTurn(state.Bearing, edge, departure, AircraftCategory.Jet))
                {
                    Take(state.At, edge, state.Bearing);
                }
            }
        }

        return stands;
    }

    /// <summary>The longest a turn may be over its two arms, feet, and still be the corner's own and not a way round.</summary>
    private const double TurnSlackFt = 50.0;

    /// <summary>How near an arm's line a node lies to be on it, feet.</summary>
    private const double OnArmFt = 3.0;

    /// <summary>What stops a jet from turning a rounded corner.</summary>
    private enum LostTurnCause
    {
        /// <summary>The corner's only arc is too tight for any aircraft to steer.</summary>
        TightArc,

        /// <summary>A neighbouring junction's cut lies nearer than the junction's own last cut on an arm, so the line folds back.</summary>
        OverlappingCuts,

        /// <summary>One of the corner's arms keeps no node of the original map and no cut, so nothing of it is left to turn onto.</summary>
        ArmGone,

        /// <summary>
        /// None of these: mostly a chain of junctions under 60 ft apart that leaves an arm no cut of its own (AVL F and G, TCL D1), or a
        /// map point drawn far off the airport (ANC K).
        /// </summary>
        Other,
    }

    /// <summary>How many points past the junction's cuts a turn may start from or end at on one arm.</summary>
    private const int EndsPerArm = 4;

    /// <summary>Where a turn starts or ends on an arm: past every cut of its junction there.</summary>
    private sealed record ArmEnd(GroundNode Node, double InboundDeg, double Feet);

    /// <summary>The points of an arm a turn may start from or end at, and whether a neighbour's cut lies among its junction's.</summary>
    private sealed record ArmEnds(List<ArmEnd> Ends, bool Overlapped);

    /// <summary>
    /// The corners the pass planned an arc for, within a jet's turn limit, that a jet can no longer turn through from any
    /// point past the junction's last cut on one arm to any past its last cut on the other, each with its cause.
    /// </summary>
    private static (int Judged, List<(FilletCornerReport Corner, LostTurnCause Cause)> Lost) LostTurns(string airport)
    {
        LayoutInputs inputs = TestLayoutInputs.For(airport, videoMap: null);
        string geoJson = File.ReadAllText(Path.Combine("TestData", $"{airport}.geojson"));
        AirportGroundLayout before = GeoJsonParser.Parse(airport, geoJson, null, inputs, FilletMode.None);
        AirportGroundLayout after = LayoutCloner.DeepClone(before);
        FilletReport report = new FilletArcGenerator().Apply(after, inputs.CornerFillets ?? CornerFilletOverrides.None).Report;
        ILookup<(double, double), int> idsAt = before.Nodes.Values.ToLookup(n => (n.Position.Lat, n.Position.Lon), n => n.Id);
        ILookup<string, GroundNode> cutsOf = after
            .Nodes.Values.Where(n => n.Origin?.StartsWith("tangent-cut@J", StringComparison.Ordinal) == true)
            .ToLookup(n => n.Origin!["tangent-cut@J".Length..].Split('/')[0]);
        int judged = 0;
        List<(FilletCornerReport, LostTurnCause)> lost = [];
        foreach (FilletCornerReport corner in report.Corners.Where(IsPlannedTurn))
        {
            ArmEnds from = EndsOf(corner.JunctionNodeId, corner.ArmPathA!, (idsAt, cutsOf, after));
            ArmEnds to = EndsOf(corner.JunctionNodeId, corner.ArmPathB!, (idsAt, cutsOf, after));
            judged++;
            if ((from.Ends.Count == 0) || (to.Ends.Count == 0))
            {
                lost.Add((corner, LostTurnCause.ArmGone));
                continue;
            }

            if (!TurnsAnywhere(from, to, allowTightArcs: false))
            {
                bool overlapped = from.Overlapped || to.Overlapped;
                lost.Add(
                    (
                        corner,
                        TurnsAnywhere(from, to, allowTightArcs: true) ? LostTurnCause.TightArc
                        : overlapped ? LostTurnCause.OverlappingCuts
                        : LostTurnCause.Other
                    )
                );
            }
        }

        return (judged, lost);
    }

    private static bool IsPlannedTurn(FilletCornerReport corner) =>
        (corner.ArmPathA is not null)
        && (corner.ArmPathB is not null)
        && (
            (corner.Outcome != FilletCornerOutcome.Skipped) || (corner.SkipReason is FilletSkipReason.Deduplicated or FilletSkipReason.CoincidentCuts)
        )
        && (
            RouteCostFunction.HeadingDelta(corner.BearingA!.Value + 180.0, corner.BearingB!.Value)
            <= CategoryLimits.MaxHeadingChangeDeg(AircraftCategory.Jet)
        );

    /// <summary>
    /// The first nodes on an arm past the junction's own cuts there, else its outermost cut; none when the arm keeps no node.
    /// </summary>
    private static ArmEnds EndsOf(
        int junctionId,
        IReadOnlyList<FilletArmPoint> path,
        (ILookup<(double, double), int> IdsAt, ILookup<string, GroundNode> CutsOf, AirportGroundLayout After) graph
    )
    {
        List<int> pathIds = [.. path.Skip(1).SelectMany(p => graph.IdsAt[(p.Lat, p.Lon)]).Distinct()];
        List<(GroundNode Node, double Feet)> own = OnArm(path, graph.CutsOf[$"{junctionId}"]);
        List<(GroundNode Node, double Feet)> foreign = OnArm(path, pathIds.SelectMany(id => graph.CutsOf[$"{id}"]));
        IEnumerable<GroundNode> kept = pathIds.Where(graph.After.Nodes.ContainsKey).Select(id => graph.After.Nodes[id]);
        double lastFt = own.Select(o => o.Feet).DefaultIfEmpty(0.0).Max();
        List<(GroundNode Node, double Feet)> ends =
        [
            .. foreign.Concat(OnArm(path, kept)).Where(n => n.Feet > lastFt).OrderBy(n => n.Feet).Take(EndsPerArm),
        ];
        if ((ends.Count == 0) && (own.Count > 0))
        {
            ends.Add(own.MaxBy(o => o.Feet));
        }

        return new ArmEnds([.. ends.Select(e => new ArmEnd(e.Node, InboundDeg(path, e), e.Feet))], foreign.Any(f => f.Feet < lastFt));
    }

    /// <summary>The bearing toward the junction along the arm at a node on it.</summary>
    private static double InboundDeg(IReadOnlyList<FilletArmPoint> path, (GroundNode Node, double Feet) at) =>
        GeoMath.BearingTo(at.Node.Position, FilletArmPath.PointAt(path, Math.Max(0.0, at.Feet - 5.0)));

    private static List<(GroundNode Node, double Feet)> OnArm(IReadOnlyList<FilletArmPoint> path, IEnumerable<GroundNode> nodes) =>
        [
            .. nodes
                .Select(n => (Node: n, Feet: FilletArmPath.ProjectFeet(path, n.Position)))
                .Where(n =>
                    (n.Feet > 0.0) && ((GeoMath.DistanceNm(FilletArmPath.PointAt(path, n.Feet), n.Node.Position) * GeoMath.FeetPerNm) <= OnArmFt)
                ),
        ];

    private static bool TurnsAnywhere(ArmEnds from, ArmEnds to, bool allowTightArcs) =>
        from.Ends.Any(f => to.Ends.Any(t => Turns(f, t, allowTightArcs)));

    private static bool Turns(ArmEnd from, ArmEnd to, bool allowTightArcs)
    {
        double limitFt = from.Feet + to.Feet + TurnSlackFt;
        var seen = new HashSet<(IGroundEdge Edge, int To)>();
        var queue = new PriorityQueue<(GroundNode At, double Bearing), double>();
        queue.Enqueue((from.Node, from.InboundDeg), 0.0);
        while (queue.TryDequeue(out (GroundNode At, double Bearing) state, out double feet))
        {
            if ((state.At == to.Node) && (RouteCostFunction.HeadingDelta(state.Bearing, to.InboundDeg + 180.0) < 90.0))
            {
                return true;
            }

            foreach (IGroundEdge edge in state.At.Edges)
            {
                GroundNode next = edge.OtherNode(state.At);
                double departure = GeometricAdmissibility.GetDepartureBearing(edge, state.At, next);
                double nextFeet = feet + (edge.DistanceNm * GeoMath.FeetPerNm);
                bool leavesInbound = (feet > 0.0) || (RouteCostFunction.HeadingDelta(state.Bearing, departure) < 90.0);
                if ((nextFeet <= limitFt) && leavesInbound && Admits(state.Bearing, edge, departure, allowTightArcs) && seen.Add((edge, next.Id)))
                {
                    double arrival = GeometricAdmissibility.GetArrivalBearing(edge, state.At, next);
                    queue.Enqueue((next, GeometricAdmissibility.IsNoOpEdge(edge) ? state.Bearing : arrival), nextFeet);
                }
            }
        }

        return false;
    }

    private static bool Admits(double arrival, IGroundEdge edge, double departure, bool allowTightArcs) =>
        GeometricAdmissibility.AdmitsTurn(arrival, edge, departure, AircraftCategory.Jet)
        || (
            allowTightArcs
            && (edge is GroundArc)
            && (RouteCostFunction.HeadingDelta(arrival, departure) <= CategoryLimits.MaxHeadingChangeDeg(AircraftCategory.Jet))
        );
}
