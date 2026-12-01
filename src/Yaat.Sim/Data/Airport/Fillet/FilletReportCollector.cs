using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;

namespace Yaat.Sim.Data.Airport.Fillet;

/// <summary>
/// Records what one fillet pass did at each junction and corner it visited, as the pass decides it, and builds the pass's
/// <see cref="FilletReport"/>. Recording never changes a decision: every call is made after the decision it records.
/// </summary>
internal sealed class FilletReportCollector
{
    private readonly SortedDictionary<int, JunctionRows> _junctions = [];
    private readonly Dictionary<ResolvedCorner, PinRefusal> _pinRefusals = [];
    private readonly Dictionary<ResolvedCorner, FilletSkipReason> _planPinRefusals = [];

    /// <summary>Records that the planner refused the pinned tangents of the arm pair, for <paramref name="refusal"/>.</summary>
    public void PinRefused(ResolvedCorner corner, PinRefusal refusal) => _pinRefusals[corner] = refusal;

    /// <summary>Why the planner refused the arm pair's pinned tangents, or null when it refused none.</summary>
    public PinRefusal? PinRefusalOf(ResolvedCorner corner) => _pinRefusals.GetValueOrDefault(corner);

    /// <summary>
    /// Records that a later stage of the plan refused a pinned cut of the planned corner, for <paramref name="reason"/>; the
    /// first reason recorded for the corner is kept. The pass is planned again without the corner's pins.
    /// </summary>
    public void PlanPinRefused(int junctionNodeId, int cornerId, FilletSkipReason reason)
    {
        if (TryCorner(junctionNodeId, cornerId, out PairRow? row))
        {
            _planPinRefusals.TryAdd(KeyOf(junctionNodeId, row), reason);
        }
    }

    /// <summary>Why a later stage of the plan refused a pinned cut of the arm pair, or null when none did.</summary>
    public FilletSkipReason? PlanPinRefusalOf(ResolvedCorner corner) =>
        _planPinRefusals.TryGetValue(corner, out FilletSkipReason reason) ? reason : null;

    /// <summary>
    /// Records that the post-execute normalizer removed the built arc of a pinned corner (its sampled radius is under the
    /// radius floor): the corner has no arc after all.
    /// </summary>
    public void PinnedArcDropped(int junctionNodeId, int cornerId)
    {
        if (TryCorner(junctionNodeId, cornerId, out PairRow? row))
        {
            row.Outcome = FilletCornerOutcome.Skipped;
            row.Skip = FilletSkipReason.DegenerateRadius;
            row.AchievedRadiusFt = null;
        }
    }

    /// <summary>
    /// Records the arcs the post-execute normalizer kept: a built corner whose arc it removed keeps its outcome but gives no
    /// tangent points, since no arc of the layout ends there.
    /// </summary>
    public void ArcsKept(IReadOnlySet<GroundArc> kept)
    {
        foreach (PairRow row in _junctions.Values.SelectMany(rows => rows.Pairs).Where(row => (row.Arc is { } arc) && (!kept.Contains(arc))))
        {
            row.Arc = null;
        }
    }

    /// <summary>
    /// Records that the pass skipped <paramref name="node"/> whole, for <paramref name="reason"/>, when it is a place an
    /// override could name (a taxiway intersection with two or more edges, as <see cref="FilletOverrideResolver"/> searches);
    /// any other node is left out of the report.
    /// </summary>
    public void JunctionSkipped(GroundNode node, FilletSkipReason reason)
    {
        if ((node.Type == GroundNodeType.TaxiwayIntersection) && (node.Edges.Count >= 2))
        {
            JunctionRows rows = RowsOf(node);
            rows.JunctionSkip = reason;
            rows.Arms = ArmsOf(node);
        }
    }

    /// <summary>Records that the planner emitted no corner for the arm pair, for <paramref name="reason"/>.</summary>
    public void PairSkipped(GroundNode junction, TaxiwayArm armA, TaxiwayArm armB, FilletSkipReason reason, double? requestedRadiusFt) =>
        RowsOf(junction).Pairs.Add(new PairRow(armA, armB, cornerId: null) { Skip = reason, RequestedRadiusFt = requestedRadiusFt });

    /// <summary>Records that the planner emitted <paramref name="corner"/> for the arm pair; its outcome comes later.</summary>
    public void CornerPlanned(GroundNode junction, TaxiwayArm armA, TaxiwayArm armB, CornerSpec corner)
    {
        JunctionRows rows = RowsOf(junction);
        var row = new PairRow(armA, armB, corner.CornerId) { RequestedRadiusFt = corner.RequestedRadiusFt };
        rows.Pairs.Add(row);
        rows.ByCorner[corner.CornerId] = row;
    }

    /// <summary>Records that a planned corner was dropped, for <paramref name="reason"/>, unless an earlier stage already did.</summary>
    public void CornerDropped(int junctionNodeId, int cornerId, FilletSkipReason reason)
    {
        if (TryCorner(junctionNodeId, cornerId, out PairRow? row) && (row.Outcome is null))
        {
            row.Outcome = FilletCornerOutcome.Skipped;
            row.Skip = reason;
        }
    }

    /// <summary>
    /// Records that a planned corner gets no arc and its tangent cuts are joined by a straight connector instead, for
    /// <paramref name="reason"/>, unless an earlier stage already decided its outcome.
    /// </summary>
    public void CornerStraightened(int junctionNodeId, int cornerId, FilletSkipReason reason)
    {
        if (TryCorner(junctionNodeId, cornerId, out PairRow? row) && (row.Outcome is null))
        {
            row.Outcome = FilletCornerOutcome.ChordDegraded;
            row.Skip = reason;
        }
    }

    /// <summary>Records every corner arc in <paramref name="before"/> that <paramref name="after"/> no longer holds as dropped.</summary>
    public void CornerOpsDropped(IReadOnlyList<CornerArcOp> before, IReadOnlyList<CornerArcOp> after, FilletSkipReason reason)
    {
        var kept = after.Select(op => (op.JunctionNodeId, op.CornerId)).ToHashSet();
        foreach (CornerArcOp op in before.Where(op => !kept.Contains((op.JunctionNodeId, op.CornerId))))
        {
            CornerDropped(op.JunctionNodeId, op.CornerId, reason);
        }
    }

    /// <summary>
    /// Records that the executor built the corner's arc, of minimum radius <paramref name="radiusFt"/>; the arc's endpoints
    /// are the corner's tangent points, read when the report is built.
    /// </summary>
    public void ArcBuilt(int junctionNodeId, int cornerId, double radiusFt, GroundArc arc)
    {
        if (SetOutcome(junctionNodeId, cornerId, FilletCornerOutcome.Built, radiusFt) is { } row)
        {
            row.Arc = arc;
        }
    }

    /// <summary>
    /// Records that the executor joined the corner's tangent cuts, <paramref name="tangentA"/> on arm A and
    /// <paramref name="tangentB"/> on arm B, with a straight chord.
    /// </summary>
    public void ChordDegraded(int junctionNodeId, int cornerId, GroundNode tangentA, GroundNode tangentB)
    {
        if (SetOutcome(junctionNodeId, cornerId, FilletCornerOutcome.ChordDegraded, null) is { } row)
        {
            row.Chord = (tangentA, tangentB);
        }
    }

    /// <summary>The arm pair's outcome as the report gives it, or null when the pass never visited it.</summary>
    public FilletCornerOutcome? OutcomeOf(ResolvedCorner corner) => PairOf(corner) is { } row ? (row.Outcome ?? FilletCornerOutcome.Skipped) : null;

    /// <summary>The corner id the planner gave the arm pair, or null when it planned no corner for it.</summary>
    public int? CornerIdOf(ResolvedCorner corner) => PairOf(corner)?.CornerId;

    /// <summary>True when the planner visited the arm pair of <paramref name="corner"/> (it has a row).</summary>
    public bool Visited(ResolvedCorner corner) => PairOf(corner) is not null;

    /// <summary>
    /// Why the arm pair of <paramref name="corner"/> has no arc so far: the planner's skip, or the reason a later stage
    /// dropped its corner; null while its corner is planned, built or straightened, and when the pass never visited it.
    /// </summary>
    public FilletSkipReason? SkipOf(ResolvedCorner corner) =>
        PairOf(corner) switch
        {
            { CornerId: null } row => row.Skip,
            { Outcome: FilletCornerOutcome.Skipped } row => row.Skip,
            _ => null,
        };

    /// <summary>
    /// The report: junctions by node id, each junction's own row first and then its arm pairs in planner order. A row with a
    /// corner id carries its junction's and its own warnings; a junction-level row its junction's; a pair the planner
    /// skipped none. A pair row carries the index of the override in <paramref name="overrideCorners"/> (one per
    /// <paramref name="overrides"/> row, null for one that matched no single corner) that names its arm pair, and a
    /// junction-level row the index of the first such override that names a pair of its junction.
    /// </summary>
    public FilletReport Build(
        IReadOnlyList<PlanWarning> warnings,
        IReadOnlyList<FilletOverrideReport> overrides,
        IReadOnlyList<ResolvedCorner?> overrideCorners
    )
    {
        ILookup<(int?, int?), string> byKey = warnings.ToLookup(w => (w.JunctionNodeId, w.CornerId), w => $"{w.Code}: {w.Message}");
        Debug.Assert(overrideCorners.Count == overrides.Count, "one override corner per override row");
        Dictionary<ResolvedCorner, int> overrideIndexes = IndexOverrides(overrideCorners);
        Dictionary<int, int> junctionOverrideIndexes = IndexJunctionOverrides(overrideCorners);
        var corners = new List<FilletCornerReport>();
        foreach ((int junctionId, JunctionRows rows) in _junctions)
        {
            IReadOnlyList<string> junctionWarnings = [.. byKey[(junctionId, null)]];
            if (rows.JunctionSkip is { } skip)
            {
                corners.Add(
                    JunctionRow(rows.Node, skip, junctionWarnings) with
                    {
                        Arms = rows.Arms,
                        AppliedOverrideIndex = junctionOverrideIndexes.TryGetValue(junctionId, out int junctionIndex) ? junctionIndex : null,
                    }
                );
            }

            foreach (PairRow row in rows.Pairs)
            {
                IReadOnlyList<string> rowWarnings = (row.CornerId is { } id) ? [.. junctionWarnings, .. byKey[(junctionId, id)]] : [];
                corners.Add(
                    PairReport(rows.Node, row, rowWarnings) with
                    {
                        AppliedOverrideIndex = overrideIndexes.TryGetValue(KeyOf(junctionId, row), out int index) ? index : null,
                    }
                );
            }
        }

        return new FilletReport(corners, overrides);
    }

    private static FilletCornerReport JunctionRow(GroundNode node, FilletSkipReason skip, IReadOnlyList<string> warnings) =>
        new(node.Id, node.Position.Lat, node.Position.Lon, null, null, null, null, FilletCornerOutcome.Skipped, skip, null, null, warnings);

    private static FilletCornerReport PairReport(GroundNode node, PairRow row, IReadOnlyList<string> warnings)
    {
        FilletCornerOutcome outcome = row.Outcome ?? FilletCornerOutcome.Skipped;
        (LatLon A, LatLon B)? tangents = TangentPoints(row, outcome);
        return new FilletCornerReport(
            node.Id,
            node.Position.Lat,
            node.Position.Lon,
            row.ArmA.TaxiwayName,
            row.ArmB.TaxiwayName,
            row.ArmA.BearingFromJunctionDeg,
            row.ArmB.BearingFromJunctionDeg,
            outcome,
            (outcome == FilletCornerOutcome.Built) ? null : row.Skip,
            row.RequestedRadiusFt,
            row.AchievedRadiusFt,
            warnings
        )
        {
            TangentA = (tangents is { } onA) ? TangentOn(row.ArmA, node, onA.A) : null,
            TangentB = (tangents is { } onB) ? TangentOn(row.ArmB, node, onB.B) : null,
            PinRangeA = PinRangeOf(row.ArmA),
            PinRangeB = PinRangeOf(row.ArmB),
        };
    }

    // The tangent points of a built or executor-degraded corner, read now so a later merge's moved node is the one given.
    private static (LatLon A, LatLon B)? TangentPoints(PairRow row, FilletCornerOutcome outcome) =>
        outcome switch
        {
            FilletCornerOutcome.Built when row.Arc is { } arc => (arc.Nodes[0].Position, arc.Nodes[1].Position),
            FilletCornerOutcome.ChordDegraded when row.Chord is { } chord => (chord.A.Position, chord.B.Position),
            _ => null,
        };

    // The arm's pin range, or null when it is empty: an arm that meets another taxiway, or ends, too near the apex takes no pin.
    internal static FilletPinRange? PinRangeOf(TaxiwayArm arm)
    {
        (double minFt, double maxFt) = CornerPlanner.PinBounds(arm);
        return (maxFt < minFt) ? null : new FilletPinRange(minFt, maxFt);
    }

    /// <summary>
    /// <paramref name="at"/> as a tangent point on <paramref name="arm"/>: its distance from the apex along the arm is where
    /// it projects onto the nearest leg of the arm's walk.
    /// </summary>
    private static FilletTangent TangentOn(TaxiwayArm arm, GroundNode apex, LatLon at)
    {
        LatLon from = apex.Position;
        double legStartFt = 0.0;
        double bestOffFt = double.MaxValue;
        double alongFt = 0.0;
        foreach (TaxiwayWalk.WalkStep step in arm.Walk.Steps)
        {
            (double fraction, double offFt) = ProjectOntoLeg(from, step.FarNode.Position, at);
            if (offFt < bestOffFt)
            {
                bestOffFt = offFt;
                alongFt = legStartFt + (fraction * (step.CumulativeDistFt - legStartFt));
            }

            from = step.FarNode.Position;
            legStartFt = step.CumulativeDistFt;
        }

        return new FilletTangent(at.Lat, at.Lon, alongFt);
    }

    // Where at projects onto the leg from..to, as the fraction of the leg (clamped to it) and the feet off it, on a local
    // flat-earth plane: a leg is a few hundred feet at most, where the plane's error is far under a foot.
    private static (double Fraction, double OffFt) ProjectOntoLeg(LatLon from, LatLon to, LatLon at)
    {
        double ftPerDegLat = 60.0 * GeoMath.FeetPerNm;
        double ftPerDegLon = ftPerDegLat * Math.Cos(from.Lat * Math.PI / 180.0);
        double legX = (to.Lon - from.Lon) * ftPerDegLon;
        double legY = (to.Lat - from.Lat) * ftPerDegLat;
        double atX = (at.Lon - from.Lon) * ftPerDegLon;
        double atY = (at.Lat - from.Lat) * ftPerDegLat;
        double lengthSq = (legX * legX) + (legY * legY);
        double fraction = (lengthSq > 0.0) ? Math.Clamp(((atX * legX) + (atY * legY)) / lengthSq, 0.0, 1.0) : 0.0;
        double offX = atX - (fraction * legX);
        double offY = atY - (fraction * legY);
        return (fraction, Math.Sqrt((offX * offX) + (offY * offY)));
    }

    // Every arm of a junction the pass skips whole, as the arm builder and the override resolver find them, with its bearing
    // from the junction.
    private static List<FilletArm> ArmsOf(GroundNode node)
    {
        return
        [
            .. TaxiwayArmBuilder
                .CollectEdges(node)
                .Select(e => new FilletArm(e.TaxiwayName, FilletGeometry.InitialBearing(node, e.OtherNode(node), e))),
        ];
    }

    // Each junction a matched override names, by the index of the first override that names it.
    private static Dictionary<int, int> IndexJunctionOverrides(IReadOnlyList<ResolvedCorner?> overrideCorners)
    {
        var indexes = new Dictionary<int, int>();
        for (int i = 0; i < overrideCorners.Count; i++)
        {
            if (overrideCorners[i] is { } corner)
            {
                indexes.TryAdd(corner.JunctionNodeId, i);
            }
        }

        return indexes;
    }

    // Each matched override's arm pair, by its index; the first override wins a pair two name (the resolver marks both
    // ambiguous, so neither has a corner).
    private static Dictionary<ResolvedCorner, int> IndexOverrides(IReadOnlyList<ResolvedCorner?> overrideCorners)
    {
        var indexes = new Dictionary<ResolvedCorner, int>();
        for (int i = 0; i < overrideCorners.Count; i++)
        {
            if (overrideCorners[i] is { } corner)
            {
                indexes.TryAdd(corner, i);
            }
        }

        return indexes;
    }

    private static ResolvedCorner KeyOf(int junctionId, PairRow row) =>
        new(junctionId, Math.Min(row.ArmA.Id, row.ArmB.Id), Math.Max(row.ArmA.Id, row.ArmB.Id));

    private PairRow? SetOutcome(int junctionNodeId, int cornerId, FilletCornerOutcome outcome, double? achievedRadiusFt)
    {
        if (!TryCorner(junctionNodeId, cornerId, out PairRow? row))
        {
            return null;
        }

        row.Outcome = outcome;
        row.AchievedRadiusFt = achievedRadiusFt;
        return row;
    }

    private bool TryCorner(int junctionNodeId, int cornerId, [NotNullWhen(true)] out PairRow? row)
    {
        row = null;
        return _junctions.TryGetValue(junctionNodeId, out JunctionRows? rows) && rows.ByCorner.TryGetValue(cornerId, out row);
    }

    private PairRow? PairOf(ResolvedCorner corner) =>
        _junctions.TryGetValue(corner.JunctionNodeId, out JunctionRows? rows)
            ? rows.Pairs.FirstOrDefault(p => (p.ArmA.Id == corner.ArmIdA) && (p.ArmB.Id == corner.ArmIdB))
            : null;

    private JunctionRows RowsOf(GroundNode node)
    {
        if (!_junctions.TryGetValue(node.Id, out JunctionRows? rows))
        {
            rows = new JunctionRows(node);
            _junctions[node.Id] = rows;
        }

        return rows;
    }

    private sealed class JunctionRows(GroundNode node)
    {
        public GroundNode Node { get; } = node;

        public FilletSkipReason? JunctionSkip { get; set; }

        public List<PairRow> Pairs { get; } = [];

        public Dictionary<int, PairRow> ByCorner { get; } = [];

        public IReadOnlyList<FilletArm> Arms { get; set; } = [];
    }

    private sealed class PairRow(TaxiwayArm armA, TaxiwayArm armB, int? cornerId)
    {
        public TaxiwayArm ArmA { get; } = armA;

        public TaxiwayArm ArmB { get; } = armB;

        public int? CornerId { get; } = cornerId;

        public FilletCornerOutcome? Outcome { get; set; }

        public FilletSkipReason? Skip { get; set; }

        public double? RequestedRadiusFt { get; set; }

        public double? AchievedRadiusFt { get; set; }

        public GroundArc? Arc { get; set; }

        public (GroundNode A, GroundNode B)? Chord { get; set; }
    }
}
