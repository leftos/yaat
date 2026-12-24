using Microsoft.Extensions.Logging;
using Yaat.Sim.Data.Airport.Fillet;

namespace Yaat.Sim.Data.Airport;

/// <summary>
/// Builds the nodes where two runway centrelines cross and the runway-edge holding positions on each runway short of the other
/// (<see cref="GroundNode.EdgeOfRunway"/>), after the fillet pass and before the short-bar marking. At each crossing of runways
/// A and B it puts up to four bars: on A short of B on each side of B, and on B short of A on each side of A, each at the
/// protected runway's centreline standoff <c>D = S + (W_held / 2) · |cos θ|</c>, <c>D / sin θ</c> along the held runway from
/// the crossing, so the bar's painted corner lies at S. A bar past the held runway's end is not built; where the inner bars of
/// two crossings would cross, both are dropped and a merged bar stands at each outer position, one node per protected runway,
/// <see cref="MergedBarSpacingFt"/> apart. New nodes take ids after every existing node; a split runway edge is replaced at
/// its own list index.
/// </summary>
internal static class RunwayEdgeHoldBuilder
{
    /// <summary>The spacing (ft) along the held runway between the nodes of a merged outer bar, one per protected runway.</summary>
    internal const double MergedBarSpacingFt = 3.0;

    private const string OriginPrefix = "RunwayEdgeHold";

    /// <summary>The steps that refine a centreline intersection onto both centrelines from the straight-line estimate.</summary>
    private const int IntersectRefinements = 3;

    private static readonly ILogger Log = SimLog.CreateLogger("RunwayEdgeHoldBuilder");

    /// <summary>
    /// Adds the crossing nodes and runway-edge bars to <paramref name="layout"/>. Node adjacency lists are stale until the
    /// caller runs <see cref="AirportGroundLayout.RebuildAdjacencyLists"/>.
    /// </summary>
    /// <param name="layout">The layout, with its runways, runway centreline edges and fillets in place.</param>
    internal static void Apply(AirportGroundLayout layout)
    {
        List<RunwayFrame> frames = BuildFrames(layout);
        if (frames.Count < 2)
        {
            return;
        }

        var context = new BuildContext(layout);
        var byHeld = frames.ToDictionary(frame => frame, _ => new List<Crossing>());
        for (int i = 0; i < frames.Count; i++)
        {
            AddCrossingsOf(context, frames, i, byHeld);
        }

        foreach (RunwayFrame held in frames)
        {
            PlaceBars(context, held, byHeld[held]);
        }
    }

    /// <summary>The frame of every layout runway with a centreline, the first of each identifier, in layout order.</summary>
    private static List<RunwayFrame> BuildFrames(AirportGroundLayout layout)
    {
        var frames = new List<RunwayFrame>();
        var seen = new HashSet<RunwayIdentifier>();
        foreach (GroundRunway runway in layout.Runways)
        {
            if ((runway.Coordinates.Count < 2) || !seen.Add(runway.Id))
            {
                Log.RunwaySkipped(layout.AirportId, runway.Name);
                continue;
            }

            var frame = new RunwayFrame(runway);
            IEnumerable<GroundNode> chainNodes = layout
                .Edges.Where(edge => string.Equals(edge.TaxiwayName, frame.EdgeName, StringComparison.Ordinal))
                .SelectMany(edge => edge.Nodes)
                .Distinct();
            frame.Chain.AddRange(chainNodes.Select(node => (frame.AlongFt(node.Position), node)).OrderBy(entry => entry.Item1));
            frames.Add(frame);
        }

        return frames;
    }

    /// <summary>
    /// Finds where runway <paramref name="index"/> crosses each later runway, by distance along it, and gives each crossing
    /// its node on both centrelines, recorded on both runways as held.
    /// </summary>
    private static void AddCrossingsOf(BuildContext context, List<RunwayFrame> frames, int index, Dictionary<RunwayFrame, List<Crossing>> byHeld)
    {
        RunwayFrame first = frames[index];
        var hits = new List<(RunwayFrame Other, LatLon Point, double AlongFt)>();
        for (int j = index + 1; j < frames.Count; j++)
        {
            if (Intersect(first, frames[j]) is { } point)
            {
                hits.Add((frames[j], point, first.AlongFt(point)));
            }
        }

        foreach ((RunwayFrame other, LatLon point, _) in hits.OrderBy(hit => hit.AlongFt))
        {
            GroundNode node = ResolveCrossingNode(context, first, other, point);
            InsertIntoChain(context.Layout, first, node);
            InsertIntoChain(context.Layout, other, node);
            byHeld[first].Add(Crossing.Of(first, other, point, node));
            byHeld[other].Add(Crossing.Of(other, first, point, node));
        }
    }

    /// <summary>
    /// Where the straight centrelines of <paramref name="a"/> and <paramref name="b"/> cross, between both runways' ends; null
    /// when they do not.
    /// </summary>
    private static LatLon? Intersect(RunwayFrame a, RunwayFrame b)
    {
        double startFt = b.CrossFt(a.PointAt(0.0));
        double endFt = b.CrossFt(a.PointAt(a.LengthFt));
        if ((startFt * endFt) >= 0.0)
        {
            return null;
        }

        LatLon point = a.PointAt(-startFt / ((endFt - startFt) / a.LengthFt));
        for (int step = 0; step < IntersectRefinements; step++)
        {
            point = StepTowardBothCentrelines(a, b, point);
        }

        double alongBFt = b.AlongFt(point);
        return ((alongBFt > 0.0) && (alongBFt < b.LengthFt)) ? point : null;
    }

    /// <summary>
    /// Moves <paramref name="point"/> by the local plane step that puts it on both centrelines: the two cross-tracks change by
    /// the step's component along each runway's right-hand normal, a two-by-two solve.
    /// </summary>
    private static LatLon StepTowardBothCentrelines(RunwayFrame a, RunwayFrame b, LatLon point)
    {
        double aRad = a.HeadingDeg * Math.PI / 180.0;
        double bRad = b.HeadingDeg * Math.PI / 180.0;
        (double aEast, double aNorth) = (Math.Cos(aRad), -Math.Sin(aRad));
        (double bEast, double bNorth) = (Math.Cos(bRad), -Math.Sin(bRad));
        double aFt = a.CrossFt(point);
        double bFt = b.CrossFt(point);
        double det = (aEast * bNorth) - (aNorth * bEast);
        double eastFt = ((-aFt * bNorth) + (bFt * aNorth)) / det;
        double northFt = ((-bFt * aEast) + (aFt * bEast)) / det;
        var bearing = new TrueHeading(Math.Atan2(eastFt, northFt) * 180.0 / Math.PI);
        return GeoMath.ProjectPoint(point, bearing, Math.Sqrt((eastFt * eastFt) + (northFt * northFt)) / GeoMath.FeetPerNm);
    }

    /// <summary>
    /// The node at the crossing <paramref name="point"/>: an existing centreline node of either runway within
    /// <see cref="FilletConstants.CoincidentNodeThresholdFt"/>, else a new one.
    /// </summary>
    private static GroundNode ResolveCrossingNode(BuildContext context, RunwayFrame a, RunwayFrame b, LatLon point)
    {
        GroundNode? existing = a
            .Chain.Concat(b.Chain)
            .Select(entry => entry.Node)
            .Where(node => DistanceFt(node.Position, point) <= FilletConstants.CoincidentNodeThresholdFt)
            .MinBy(node => DistanceFt(node.Position, point));
        if (existing is not null)
        {
            Log.CrossingNodeReused(existing.Id, a.Id, b.Id);
            return existing;
        }

        var node = new GroundNode
        {
            Id = context.NextNodeId++,
            Position = point,
            Type = GroundNodeType.TaxiwayIntersection,
            Origin = $"{OriginPrefix}:crossing@{a.Id}x{b.Id}",
        };
        context.Layout.Nodes[node.Id] = node;
        Log.CrossingNodeMinted(node.Id, a.Id, b.Id);
        return node;
    }

    /// <summary>
    /// Puts <paramref name="node"/> on <paramref name="frame"/>'s centreline chain: splits the chain edge it falls on in place,
    /// else joins it to the chain's end node (extending the chain) or to both neighbours. A node already on the chain stays.
    /// </summary>
    private static void InsertIntoChain(AirportGroundLayout layout, RunwayFrame frame, GroundNode node)
    {
        if (frame.Chain.Exists(entry => ReferenceEquals(entry.Node, node)))
        {
            return;
        }

        double alongFt = frame.AlongFt(node.Position);
        int index = frame.Chain.FindIndex(entry => entry.AlongFt > alongFt);
        index = (index < 0) ? frame.Chain.Count : index;
        GroundNode? before = (index > 0) ? frame.Chain[index - 1].Node : null;
        GroundNode? after = (index < frame.Chain.Count) ? frame.Chain[index].Node : null;
        frame.Chain.Insert(index, (alongFt, node));
        if (ChainEdge(layout, frame, before, after) is { } edge)
        {
            SplitInPlace(layout, edge, node);
            return;
        }

        GroundNode?[] neighbours = [before, after];
        foreach (GroundNode neighbour in neighbours.OfType<GroundNode>())
        {
            layout.Edges.Add(NewEdge(neighbour, node, frame.EdgeName, $"{OriginPrefix}:extend@{frame.Id}"));
        }
    }

    /// <summary>The centreline edge of <paramref name="frame"/> joining <paramref name="a"/> and <paramref name="b"/>, or null.</summary>
    private static GroundEdge? ChainEdge(AirportGroundLayout layout, RunwayFrame frame, GroundNode? a, GroundNode? b) =>
        ((a is null) || (b is null))
            ? null
            : layout.Edges.Find(edge =>
                string.Equals(edge.TaxiwayName, frame.EdgeName, StringComparison.Ordinal)
                && (ReferenceEquals(edge.Nodes[0], a) || ReferenceEquals(edge.Nodes[1], a))
                && (ReferenceEquals(edge.Nodes[0], b) || ReferenceEquals(edge.Nodes[1], b))
            );

    /// <summary>Replaces <paramref name="edge"/> with its two halves through <paramref name="mid"/>, at its own list index.</summary>
    private static void SplitInPlace(AirportGroundLayout layout, GroundEdge edge, GroundNode mid)
    {
        int index = layout.Edges.IndexOf(edge);
        string origin = $"{OriginPrefix}:split({edge.Origin ?? edge.TaxiwayName})";
        layout.Edges[index] = NewEdge(edge.Nodes[0], mid, edge.TaxiwayName, origin);
        layout.Edges.Insert(index + 1, NewEdge(mid, edge.Nodes[1], edge.TaxiwayName, origin));
    }

    private static GroundEdge NewEdge(GroundNode from, GroundNode to, string name, string origin) =>
        new()
        {
            Nodes = [from, to],
            TaxiwayName = name,
            DistanceNm = GeoMath.DistanceNm(from.Position, to.Position),
            Origin = origin,
        };

    /// <summary>
    /// Places the bars on <paramref name="held"/> for its <paramref name="crossings"/>: each adjacent pair of crossings either
    /// merges or stays apart, and each run of merged crossings is built as one group with bars at its two ends.
    /// </summary>
    private static void PlaceBars(BuildContext context, RunwayFrame held, List<Crossing> crossings)
    {
        Crossing[] sorted = [.. crossings.OrderBy(crossing => crossing.AlongFt)];
        int start = 0;
        for (int k = 0; k < sorted.Length; k++)
        {
            bool mergesWithNext = (k < sorted.Length - 1) && ResolvePair(sorted[k], sorted[k + 1]);
            if (mergesWithNext)
            {
                Log.InnerBarsMerged(context.Layout.AirportId, held.Id, sorted[k].Protected.Id, sorted[k + 1].Protected.Id);
                continue;
            }

            Crossing[] group = sorted[start..(k + 1)];
            EmitEnd(context, held, group, sorted[start].NominalOffFt, -1.0);
            EmitEnd(context, held, [.. group.Reverse()], sorted[k].NominalOffFt, 1.0);
            start = k + 1;
        }
    }

    /// <summary>
    /// Whether the inner bars between adjacent crossings <paramref name="a"/> and <paramref name="b"/> (b farther along) would
    /// cross: true when they do, so both are dropped and a merged bar stands at each outer position, one node per protected runway.
    /// </summary>
    private static bool ResolvePair(Crossing a, Crossing b) => (a.NominalOffFt + b.NominalOffFt) >= (b.AlongFt - a.AlongFt);

    /// <summary>
    /// Builds the bars at one end of a group of merged crossings, <paramref name="ordered"/> nearest that end first: the
    /// nearest crossing's bar at <paramref name="firstOffFt"/> beyond it, then one node per farther crossing, each
    /// <see cref="MergedBarSpacingFt"/> beyond the last and never inside its own runway's D.
    /// </summary>
    private static void EmitEnd(BuildContext context, RunwayFrame held, Crossing[] ordered, double firstOffFt, double sign)
    {
        double alongFt = ordered[0].AlongFt + (sign * firstOffFt);
        for (int i = 0; i < ordered.Length; i++)
        {
            if (i > 0)
            {
                double spacedFt = alongFt + (sign * MergedBarSpacingFt);
                double outsideFt = ordered[i].AlongFt + (sign * ordered[i].NominalOffFt);
                alongFt = (sign > 0.0) ? Math.Max(spacedFt, outsideFt) : Math.Min(spacedFt, outsideFt);
            }

            AddBar(context, held, ordered[i], alongFt, held.PointFrom(ordered[0], alongFt));
        }
    }

    /// <summary>
    /// Adds the bar on <paramref name="held"/> protecting <paramref name="crossing"/>'s runway at <paramref name="alongFt"/>
    /// along it (at <paramref name="position"/>), unless that falls past either end of the held runway.
    /// </summary>
    private static void AddBar(BuildContext context, RunwayFrame held, Crossing crossing, double alongFt, LatLon position)
    {
        if ((alongFt < 0.0) || (alongFt > held.LengthFt))
        {
            Log.EdgeBarPastRunwayEnd(context.Layout.AirportId, held.Id, crossing.Protected.Id, alongFt);
            return;
        }

        var node = new GroundNode
        {
            Id = context.NextNodeId++,
            Position = position,
            Type = GroundNodeType.RunwayHoldShort,
            RunwayId = crossing.Protected.Id,
            EdgeOfRunway = held.Id,
            Origin = $"{OriginPrefix}:bar@{held.Id} for {crossing.Protected.Id}",
        };
        context.Layout.Nodes[node.Id] = node;
        InsertIntoChain(context.Layout, held, node);
        Log.EdgeBarPlaced(node.Id, held.Id, crossing.Protected.Id, alongFt);
    }

    private static double DistanceFt(LatLon a, LatLon b) => GeoMath.DistanceNm(a, b) * GeoMath.FeetPerNm;

    /// <summary>The layout being built and the next free node id.</summary>
    private sealed class BuildContext(AirportGroundLayout layout)
    {
        public AirportGroundLayout Layout { get; } = layout;

        public int NextNodeId { get; set; } = (layout.Nodes.Count == 0) ? 0 : layout.Nodes.Keys.Max() + 1;
    }

    /// <summary>
    /// A runway's straight centreline from its first to its last coordinate, its resolved standoff S and its chain of
    /// centreline nodes by distance along it.
    /// </summary>
    private sealed class RunwayFrame
    {
        private readonly LatLon _reference;
        private readonly TrueHeading _heading;

        public RunwayFrame(GroundRunway runway)
        {
            (double Lat, double Lon) first = runway.Coordinates[0];
            (double Lat, double Lon) last = runway.Coordinates[^1];
            _reference = new LatLon(first.Lat, first.Lon);
            _heading = new TrueHeading(GeoMath.BearingTo(first.Lat, first.Lon, last.Lat, last.Lon));
            Id = runway.Id;
            WidthFt = runway.WidthFt;
            LengthFt = GeoMath.DistanceNm(first.Lat, first.Lon, last.Lat, last.Lon) * GeoMath.FeetPerNm;
            StandoffFt = runway.HoldShortStandoffFt ?? runway.HoldShortDistanceFt ?? RunwayCrossingDetector.HoldShortDistanceForWidth(runway.WidthFt);
            EdgeName = $"RWY{Id}";
        }

        public RunwayIdentifier Id { get; }

        public double WidthFt { get; }

        public double LengthFt { get; }

        public double StandoffFt { get; }

        public double HeadingDeg => _heading.Degrees;

        public string EdgeName { get; }

        public List<(double AlongFt, GroundNode Node)> Chain { get; } = [];

        public double AlongFt(LatLon point) => GeoMath.AlongTrackDistanceNm(point, _reference, _heading) * GeoMath.FeetPerNm;

        public double CrossFt(LatLon point) => GeoMath.SignedCrossTrackDistanceNm(point, _reference, _heading) * GeoMath.FeetPerNm;

        public LatLon PointAt(double alongFt) => GeoMath.ProjectPoint(_reference, _heading, alongFt / GeoMath.FeetPerNm);

        /// <summary>
        /// The centreline point <paramref name="alongFt"/> along the runway, projected from <paramref name="crossing"/>'s
        /// intersection rather than the runway's first coordinate, so the projection's small scale error stays a fraction of a
        /// foot over a bar's few hundred feet.
        /// </summary>
        public LatLon PointFrom(Crossing crossing, double alongFt)
        {
            double offsetFt = alongFt - crossing.AlongFt;
            var heading = new TrueHeading((offsetFt >= 0.0) ? _heading.Degrees : _heading.Degrees + 180.0);
            return GeoMath.ProjectPoint(crossing.Point, heading, Math.Abs(offsetFt) / GeoMath.FeetPerNm);
        }
    }

    /// <summary>
    /// A crossing seen from the held runway: the protected runway, where the centrelines cross along the held runway (the
    /// geometric intersection <c>Point</c>, which a reused crossing node may miss by up to the coincidence threshold), sin θ and D,
    /// measured at the bar's painted corner (<c>S + (W_held / 2) · |cos θ|</c>).
    /// </summary>
    private sealed record Crossing(RunwayFrame Protected, LatLon Point, double AlongFt, double Sin, double DFt, GroundNode Node)
    {
        /// <summary>The bar's nominal offset along the held runway from the crossing, D / sin θ.</summary>
        public double NominalOffFt => DFt / Sin;

        public static Crossing Of(RunwayFrame held, RunwayFrame protectedRunway, LatLon point, GroundNode node)
        {
            double diffDeg = GeoMath.AbsBearingDifference(held.HeadingDeg, protectedRunway.HeadingDeg);
            double thetaRad = Math.Min(diffDeg, 180.0 - diffDeg) * Math.PI / 180.0;
            double dFt = protectedRunway.StandoffFt + (held.WidthFt / 2.0 * Math.Abs(Math.Cos(thetaRad)));
            return new Crossing(protectedRunway, point, held.AlongFt(point), Math.Sin(thetaRad), dFt, node);
        }
    }
}

internal static partial class RunwayEdgeHoldBuilderLog
{
    [LoggerMessage(Level = LogLevel.Debug, Message = "{Airport} runway {Runway}: no centreline or a duplicate identifier, no runway-edge bars")]
    internal static partial void RunwaySkipped(this ILogger logger, string airport, string runway);

    [LoggerMessage(Level = LogLevel.Debug, Message = "Runway crossing {A} x {B}: reused centreline node #{NodeId}")]
    internal static partial void CrossingNodeReused(this ILogger logger, int nodeId, RunwayIdentifier a, RunwayIdentifier b);

    [LoggerMessage(Level = LogLevel.Debug, Message = "Runway crossing {A} x {B}: minted node #{NodeId}")]
    internal static partial void CrossingNodeMinted(this ILogger logger, int nodeId, RunwayIdentifier a, RunwayIdentifier b);

    [LoggerMessage(Level = LogLevel.Debug, Message = "{Airport} runway {Held}: inner bars for {A} and {B} would cross at D; merged")]
    internal static partial void InnerBarsMerged(this ILogger logger, string airport, RunwayIdentifier held, RunwayIdentifier a, RunwayIdentifier b);

    [LoggerMessage(Level = LogLevel.Debug, Message = "{Airport} runway {Held}: bar for {Protected} at {AlongFt:F0} ft falls past the runway's end")]
    internal static partial void EdgeBarPastRunwayEnd(
        this ILogger logger,
        string airport,
        RunwayIdentifier held,
        RunwayIdentifier @protected,
        double alongFt
    );

    [LoggerMessage(Level = LogLevel.Debug, Message = "Runway-edge bar #{NodeId} on {Held} for {Protected} at {AlongFt:F0} ft along")]
    internal static partial void EdgeBarPlaced(this ILogger logger, int nodeId, RunwayIdentifier held, RunwayIdentifier @protected, double alongFt);
}
