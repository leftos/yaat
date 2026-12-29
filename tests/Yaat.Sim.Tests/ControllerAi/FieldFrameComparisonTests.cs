using Xunit;
using Yaat.ControllerAi.Picture;
using Yaat.Sim.ControllerAi.Host;
using Yaat.Sim.Data.Airport;

namespace Yaat.Sim.Tests.ControllerAi;

/// <summary>
/// The controller core's flat geometry against the true distance, on every edge of the OAK and SFO layouts and along router routes
/// between their stands and runways. The truth is a search of its own: the least great-circle distance to the points between a
/// chord's ends. The core is within the frame's scale error of it. The ground conflict detector's clearance, which the core
/// replaces, is not: <see cref="GeoMath"/> places the foot of a perpendicular at 60 nm a degree and measures on a sphere of about
/// 60.04, so its error grows with the distance along the segment. These tests hold that error inside 0.1% of the edge's length,
/// and past a floor of it, so they turn red if <see cref="GeoMath"/> is fixed or gets worse. For the same reason the core's nearest leg
/// is now and then the neighbour of today's, near the node they share; it is then no farther than today's but for a rounding.
/// </summary>
public class FieldFrameComparisonTests
{
    private const double ToleranceFloorFt = 0.05;
    private const double ToleranceShare = 6e-4;

    /// <summary>How much of an edge's length today's clearance may be wrong by, on top of the floor.</summary>
    private const double TodayShare = 1e-3;

    /// <summary>The least that today's worst clearance is off by, while <see cref="GeoMath"/> mixes its two sizes of the Earth.</summary>
    private const double TodayWorstFloorFt = 0.5;

    /// <summary>Two legs whose true distances differ by less than this are too close to name one.</summary>
    private const double TiedFt = 0.1;

    private const double SearchResolutionFt = 0.01;

    /// <summary>Slack on the bound that rules a segment out before it is searched.</summary>
    private const double PruneMarginFt = 1;

    private const double BeyondNearFt = 20;
    private const double BeyondFarFt = 200;

    /// <summary>Every this-many-th stand is routed, from it to a runway and back, to keep the test short.</summary>
    private const int StandStride = 3;

    private static readonly double[] AsideFt = [0, 10, -10, 50, -50, 118, -118, 143, -143, 240, -240];
    private static readonly double[] OffNodeFt = [1, 10];
    private static readonly double[] CompassDegrees = [0, 90, 180, 270];

    public FieldFrameComparisonTests()
    {
        TestVnasData.EnsureInitialized();
    }

    [Theory]
    [InlineData("OAK")]
    [InlineData("SFO")]
    public void EveryEdge_BothWays_ClearanceIsTheTrueDistance(string airport)
    {
        AirportGroundLayout layout = Layout(airport);
        var frame = FieldFrame.Of(layout);
        List<IGroundEdge> edges = [.. layout.Edges, .. layout.Arcs];
        var core = new Errors("core");
        var today = new Errors("today");
        foreach (IGroundEdge edge in edges)
        {
            List<LatLon> line = PointsOf(edge);
            double lengthFt = edge.DistanceNm * GeoMath.FeetPerNm;
            List<(LatLon Point, double TrueFt)> probes = [.. ProbesAround(line).Select(point => (point, TrueDistanceFt(point, line)))];
            foreach (DirectionalEdge way in new[] { edge.Directed(edge.Nodes[0], edge.Nodes[1]), edge.Directed(edge.Nodes[1], edge.Nodes[0]) })
            {
                IReadOnlyList<FieldPoint> shape = LegsOf(layout, RouteOf([way]))[0].Shape;
                foreach ((LatLon point, double trueFt) in probes)
                {
                    double coreFt = FieldMath.DistanceToPolylineFt(frame.Project(point), shape);
                    core.Add(way, point, trueFt, coreFt, Math.Max(ToleranceFloorFt, ToleranceShare * trueFt));
                    double todayFt = GroundConflictDetector.TrackClearanceFt([way], point);
                    today.Add(way, point, trueFt, todayFt, ToleranceFloorFt + (TodayShare * lengthFt));
                }
            }
        }

        TestContext.Current.TestOutputHelper!.WriteLine(
            $"CLEARANCE {airport} straight={layout.Edges.Count} arcs={layout.Arcs.Count} {core.Summary()} {today.Summary()}"
        );
        core.AssertNoneOver();
        today.AssertNoneOver();
        today.AssertWorstAbove(TodayWorstFloorFt);
    }

    [Theory]
    [InlineData("OAK")]
    [InlineData("SFO")]
    public void RoutesBetweenStandsAndRunways_NearestLegIsTheTrueOne(string airport)
    {
        AirportGroundLayout layout = Layout(airport);
        var frame = FieldFrame.Of(layout);
        var counts = new LegCounts();
        foreach (TaxiRoute route in Routes(layout))
        {
            IReadOnlyList<RouteLeg> legs = LegsOf(layout, route);
            List<List<LatLon>> lines = [.. route.Segments.Select(segment => InTravelOrder(segment.Edge))];
            double[][] chords = [.. lines.Select(ChordLengthsFt)];
            counts.Routes++;
            foreach (
                LatLon point in route.Segments.Select(segment => segment.Edge.ToNode).Prepend(route.Segments[0].Edge.FromNode).SelectMany(Around)
            )
            {
                int today = NearestSegment(route, point);
                int flat = FieldMath.NearestLeg(frame.Project(point), legs);
                counts.Judge(route, point, (lines, chords), (flat, today));
            }
        }

        TestContext.Current.TestOutputHelper!.WriteLine($"INDEX {airport} {counts.Summary()}");
        Assert.NotEqual(0, counts.Routes);
        Assert.True(counts.Broken.Count == 0, $"{counts.Broken.Count} cases, first: {string.Join("; ", counts.Broken.Take(20))}");
    }

    /// <summary>The segment nearest the point by the ground conflict detector's clearance, the first on a tie.</summary>
    private static int NearestSegment(TaxiRoute route, LatLon position) =>
        Enumerable.Range(0, route.Segments.Count).MinBy(i => GroundConflictDetector.TrackClearanceFt([route.Segments[i].Edge], position));

    /// <summary>The least great-circle distance from the point to the line through these points, chord by chord.</summary>
    private static double TrueDistanceFt(LatLon point, List<LatLon> line)
    {
        double best = double.MaxValue;
        for (int i = 1; i < line.Count; i++)
        {
            // No point of a chord is nearer than its start less its length, so most chords of an arc need no search.
            if (DistanceFt(point, line[i - 1]) - DistanceFt(line[i - 1], line[i]) - PruneMarginFt < best)
            {
                best = Math.Min(best, TrueDistanceToChordFt(point, line[i - 1], line[i]));
            }
        }

        return best;
    }

    /// <summary>A ternary search of the points between the ends, in latitude and longitude, to the search resolution.</summary>
    private static double TrueDistanceToChordFt(LatLon point, LatLon start, LatLon end)
    {
        double lengthFt = DistanceFt(start, end);
        double low = 0;
        double high = 1;
        while ((high - low) * lengthFt > SearchResolutionFt)
        {
            double third = (high - low) / 3;
            if (DistanceFt(point, Between(start, end, low + third)) <= DistanceFt(point, Between(start, end, high - third)))
            {
                high -= third;
            }
            else
            {
                low += third;
            }
        }

        return DistanceFt(point, Between(start, end, (low + high) / 2));
    }

    private static LatLon Between(LatLon start, LatLon end, double share) =>
        new(start.Lat + (share * (end.Lat - start.Lat)), start.Lon + (share * (end.Lon - start.Lon)));

    private static double DistanceFt(LatLon from, LatLon to) => GeoMath.DistanceNm(from, to) * GeoMath.FeetPerNm;

    private static double[] ChordLengthsFt(List<LatLon> line) =>
        [.. Enumerable.Range(1, line.Count - 1).Select(i => DistanceFt(line[i - 1], line[i]))];

    private static List<LatLon> InTravelOrder(DirectionalEdge edge)
    {
        List<LatLon> line = PointsOf(edge.Edge);
        if (edge.FromNode.Id == edge.Edge.Nodes[1].Id)
        {
            line.Reverse();
        }

        return line;
    }

    private static AirportGroundLayout Layout(string airport) =>
        new TestAirportGroundData().GetLayout(airport) ?? throw new InvalidOperationException($"No {airport} layout in TestData");

    /// <summary>A departure's and an arrival's route for each sampled stand, the runway bars taken in turn.</summary>
    private static IEnumerable<TaxiRoute> Routes(AirportGroundLayout layout)
    {
        var bars = RouterRoutes.Nodes(layout, GroundNodeType.RunwayHoldShort).ToList();
        return RouterRoutes
            .Nodes(layout, GroundNodeType.Parking)
            .Where((_, i) => i % StandStride == 0)
            .SelectMany((stand, i) => new[] { (stand, bars[i % bars.Count]), (bars[(i + 1) % bars.Count], stand) })
            .Select(pair => RouterRoutes.Between(layout, pair.Item1, pair.Item2))
            .OfType<TaxiRoute>();
    }

    private static IEnumerable<LatLon> Around(GroundNode node) =>
        OffNodeFt.SelectMany(offFt => CompassDegrees, (offFt, degrees) => Offset(node.Position, degrees, offFt)).Prepend(node.Position);

    private static LatLon Offset(LatLon from, double degrees, double feet) =>
        GeoMath.ProjectPoint(from, new TrueHeading(degrees), feet / GeoMath.FeetPerNm);

    /// <summary>The points the detector walks an edge through: an arc's eight chords, a straight edge's bends.</summary>
    private static List<LatLon> PointsOf(IGroundEdge edge)
    {
        if (edge is GroundArc arc)
        {
            CubicBezier curve = arc.ToBezier();
            return
            [
                .. Enumerable
                    .Range(0, GroundConflictDetector.ArcClearanceSamples + 1)
                    .Select(i => curve.Evaluate((double)i / GroundConflictDetector.ArcClearanceSamples))
                    .Select(point => new LatLon(point.Lat, point.Lon)),
            ];
        }

        var straight = (GroundEdge)edge;
        return
        [
            straight.Nodes[0].Position,
            .. straight.IntermediatePoints.Select(point => new LatLon(point.Lat, point.Lon)),
            straight.Nodes[1].Position,
        ];
    }

    /// <summary>
    /// Each point and chord midpoint, on it and to both sides of its chord, and points short of the first end and past the last.
    /// </summary>
    private static List<LatLon> ProbesAround(List<LatLon> line)
    {
        List<LatLon> probes = [];
        for (int i = 1; i < line.Count; i++)
        {
            double bearing = GeoMath.BearingTo(line[i - 1], line[i]);
            var middle = new LatLon((line[i - 1].Lat + line[i].Lat) / 2, (line[i - 1].Lon + line[i].Lon) / 2);
            foreach (LatLon on in new[] { line[i - 1], middle, line[i] })
            {
                probes.AddRange(AsideFt.Select(asideFt => Offset(on, (bearing + 90) % 360, asideFt)));
            }
        }

        double first = GeoMath.BearingTo(line[1], line[0]);
        double last = GeoMath.BearingTo(line[^2], line[^1]);
        probes.AddRange([
            Offset(line[0], first, BeyondNearFt),
            Offset(line[0], first, BeyondFarFt),
            Offset(line[^1], last, BeyondNearFt),
            Offset(line[^1], last, BeyondFarFt),
        ]);
        return probes;
    }

    private static TaxiRoute RouteOf(IReadOnlyList<DirectionalEdge> edges) =>
        new() { Segments = [.. edges.Select(edge => new TaxiRouteSegment { Edge = edge, TaxiwayName = edge.TaxiwayName })], HoldShortPoints = [] };

    private static IReadOnlyList<RouteLeg> LegsOf(AirportGroundLayout layout, TaxiRoute route)
    {
        var aircraft = new AircraftState
        {
            Callsign = "N1",
            AircraftType = "B738",
            Position = route.Segments[0].Edge.FromNode.Position,
            IsOnGround = true,
        };
        aircraft.Ground.AssignedTaxiRoute = route;
        return RouteRows.RouteOf(aircraft, layout)!.Legs;
    }

    /// <summary>How far one measure of clearance is from the truth over the probes, and the probes past its bound.</summary>
    private sealed class Errors(string name)
    {
        private readonly List<string> _over = [];
        private double _worstFt;
        private double _worstAtFt;
        private int _probes;

        public void Add(DirectionalEdge way, LatLon point, double trueFt, double measuredFt, double boundFt)
        {
            double errorFt = Math.Abs(measuredFt - trueFt);
            _probes++;
            if (errorFt > _worstFt)
            {
                (_worstFt, _worstAtFt) = (errorFt, trueFt);
            }

            if (errorFt > boundFt)
            {
                _over.Add($"{way.FromNodeId}->{way.ToNodeId} at {point.Lat:F7},{point.Lon:F7}: {trueFt:F3} ft, off {errorFt:F3} ft");
            }
        }

        public string Summary() => $"{name}[probes={_probes} worstFt={_worstFt:F4} atClearanceFt={_worstAtFt:F2} over={_over.Count}]";

        public void AssertWorstAbove(double floorFt) =>
            Assert.True(_worstFt > floorFt, $"{name}'s worst error is {_worstFt:F3} ft, not above {floorFt} ft");

        public void AssertNoneOver() =>
            Assert.True(_over.Count == 0, $"{_over.Count} of {name}'s clearances are off, first: {string.Join("; ", _over.Take(10))}");
    }

    /// <summary>The core's nearest leg and today's, judged against the true distances to the route's segments.</summary>
    private sealed class LegCounts
    {
        private int _probes;
        private int _decided;
        private int _differ;
        private int _todayContradicted;

        public int Routes { get; set; }

        public List<string> Broken { get; } = [];

        public void Judge(TaxiRoute route, LatLon point, (List<List<LatLon>> Lines, double[][] ChordsFt) segments, (int Core, int Today) nearest)
        {
            List<(int Index, double Ft)> ranked = Ranked(point, segments.Lines, segments.ChordsFt);
            double TruthFt(int index) =>
                ranked.Where(segment => segment.Index == index).Select(segment => (double?)segment.Ft).FirstOrDefault()
                ?? TrueDistanceFt(point, segments.Lines[index]);
            double coreFt = TruthFt(nearest.Core);
            double todayFt = TruthFt(nearest.Today);
            bool decided = (ranked.Count == 1) || (ranked[1].Ft - ranked[0].Ft > TiedFt);
            bool differs = nearest.Core != nearest.Today;
            _probes++;
            _decided += decided ? 1 : 0;
            _differ += differs ? 1 : 0;
            _todayContradicted += (todayFt - ranked[0].Ft > TiedFt) ? 1 : 0;

            bool wrong = coreFt - ranked[0].Ft > TiedFt;
            bool apart = differs && ((Math.Abs(nearest.Core - nearest.Today) != 1) || (coreFt - todayFt > ToleranceFloorFt));
            if (wrong || apart)
            {
                Broken.Add(
                    $"{route.Segments[0].FromNodeId}..{route.Segments[^1].ToNodeId} at {point.Lat:F7},{point.Lon:F7}: "
                        + $"core {nearest.Core} ({coreFt:F3} ft), today {nearest.Today} ({todayFt:F3} ft), "
                        + $"truth {ranked[0].Index} ({ranked[0].Ft:F3} ft)"
                );
            }
        }

        public string Summary() =>
            $"routes={Routes} probes={_probes} decided={_decided} differFromToday={_differ} "
            + $"todayContradicted={_todayContradicted} broken={Broken.Count}";

        /// <summary>
        /// The true distance to each segment that can be nearest or second, nearest first. A segment is left out only when no point
        /// of it can come within the margin of another segment's end.
        /// </summary>
        private static List<(int Index, double Ft)> Ranked(LatLon point, List<List<LatLon>> lines, double[][] chordsFt)
        {
            double[][] toEndsFt = [.. lines.Select(line => line.Select(end => DistanceFt(point, end)).ToArray())];
            double nearestEndFt = toEndsFt.Min(ends => ends.Min());
            return
            [
                .. Enumerable
                    .Range(0, lines.Count)
                    .Where(i => LeastPossibleFt(toEndsFt[i], chordsFt[i]) <= nearestEndFt + PruneMarginFt)
                    .Select(i => (Index: i, Ft: TrueDistanceFt(point, lines[i])))
                    .OrderBy(segment => segment.Ft),
            ];
        }

        /// <summary>No point of a segment is nearer than a chord's start less that chord's length.</summary>
        private static double LeastPossibleFt(double[] toEndsFt, double[] chordsFt) => chordsFt.Select((chordFt, i) => toEndsFt[i] - chordFt).Min();
    }
}
