using System.Diagnostics;
using System.Globalization;
using Microsoft.Extensions.Logging;
using Yaat.Sim.Data.Airport.Fillet;
using Yaat.Sim.Data.Airport.Pathfinding;

namespace Yaat.Sim.Data.Airport;

/// <summary>Plan-then-execute fillet generator.</summary>
public sealed class FilletArcGenerator : IFilletArcGenerator
{
    private static readonly ILogger Log = SimLog.CreateLogger("FilletArcGenerator");

    public string Id => "standard";

    public string DisplayName => "Standard (plan-then-execute)";

    /// <summary>
    /// Fillets every eligible corner of <paramref name="layout"/>, applying each of <paramref name="overrides"/> that matches
    /// one pre-fillet corner (suppress, radius, force and pinned tangents), and reports each corner's
    /// outcome and each override's match and effect (<see cref="FilletStatistics.Report"/>).
    /// </summary>
    public FilletStatistics Apply(AirportGroundLayout layout, CornerFilletOverrides overrides)
    {
        HashSet<int> manualArcNodes = ManualArcDetector.Detect(layout);
        int maxNodeId = layout.Nodes.Keys.DefaultIfEmpty(0).Max();
        var idCounter = new FilletPlanExecutor.NextNodeIdCounter { Next = maxNodeId + 1 };

        layout.RebuildAdjacencyLists();
        IReadOnlyList<ResolvedOverride> resolved = FilletOverrideResolver.ResolveCorners(layout, manualArcNodes, overrides);
        HonouredPass honoured = PlanHonouringEdits(layout, manualArcNodes, FilletCornerEdits.From(resolved), maxNodeId);
        PlannedPass pass = honoured.Pass;

        FilletPlan plan = pass.Plan;
        FilletPlanExecutor.ExecuteResult exec = FilletPlanExecutor.Execute(layout, plan, pass.Junctions, idCounter, pass.Report);
        int structuralCleanups = FilletGraphNormalizer.Normalize(layout);
        ReportDroppedArcs(layout, exec, pass.Report);
        IReadOnlyList<PlanWarning> warnings = [.. plan.Warnings, .. PinnedCornerCheck.BuiltWarnings(pass.Junctions, honoured.PinRadii, pass.Report)];

        var stats = new FilletStatistics(
            FilletedNodes: exec.FilletedNodes,
            ArcsCreated: exec.ArcsCreated,
            CollinearMerges: exec.CollinearMerges,
            CoincidentNodesMerged: 0,
            OrphansRescued: 0,
            RedundantPreserveEdgesRemoved: 0,
            DuplicateCornerArcsRemoved: 0,
            ParallelBypassEdgesRemoved: 0,
            DirectShortensAdded: 0
        )
        {
            Warnings = warnings,
            Report = pass.Report.Build(
                warnings,
                [.. resolved.Select(r => WithEffect(r, pass.Report, honoured))],
                [.. resolved.Select(r => r.Corner)]
            ),
        };

        Log.FilletFilletedArcsCollinearStructuralCleanups(
            stats.FilletedNodes,
            stats.ArcsCreated,
            stats.CollinearMerges,
            structuralCleanups,
            stats.Warnings.Count
        );

        return stats;
    }

    /// <summary>
    /// Reports each pinned corner's arc the normalizer removed (its sampled radius under the floor), so none goes silently, and
    /// drops the tangent points of every corner whose arc it removed.
    /// </summary>
    private static void ReportDroppedArcs(AirportGroundLayout layout, FilletPlanExecutor.ExecuteResult exec, FilletReportCollector report)
    {
        var kept = layout.Arcs.ToHashSet();
        report.ArcsKept(kept);
        foreach ((int junctionNodeId, int cornerId, GroundArc arc) in exec.PinnedArcs.Where(p => !kept.Contains(p.Arc)))
        {
            report.PinnedArcDropped(junctionNodeId, cornerId);
            Log.PinnedCornerJTheNormalizerDropped(junctionNodeId, cornerId);
        }
    }

    /// <summary>One planned pass: the plan, the junctions it fillets and the report of what it decided.</summary>
    private sealed record PlannedPass(FilletPlan Plan, List<JunctionPlan> Junctions, FilletReportCollector Report);

    /// <summary>The pass the generator builds, with the forces and the pins it refused on the way.</summary>
    private sealed record HonouredPass(
        PlannedPass Pass,
        Dictionary<ResolvedCorner, ForceRefusal> RejectedForces,
        Dictionary<ResolvedCorner, PinRefusal> RejectedPins,
        IReadOnlyDictionary<ResolvedCorner, double> PinRadii
    );

    /// <summary>
    /// Plans the pass with <paramref name="edits"/>. A pin the plan itself refuses (the planner's bounds and node checks, and
    /// the plan's <see cref="FilletSkipReason.PinOverlapsNeighbour"/> and <see cref="FilletSkipReason.PinConflict"/>) is
    /// rejected first and the pass planned again without it, so forces are judged only on a plan with no such refusal. A
    /// forced corner the plan refuses (<see cref="ForcedCornerCheck.Refusal"/>: a check force never bypasses, or an arc too
    /// tight to steer) is then rejected, with the reason, and the pass is planned again without its force, so a rejected
    /// force leaves the layout as the unforced pass builds it. Once every force left stands, a pinned corner whose built arc
    /// the plan refuses (<see cref="PinnedCornerCheck.Refusal"/>) is rejected the same way and the pass planned again without
    /// its pins. Each round withdraws at least one force or pin, so the loop ends. A refused force or pin is not retried.
    /// </summary>
    private static HonouredPass PlanHonouringEdits(AirportGroundLayout layout, HashSet<int> manualArcNodes, FilletCornerEdits edits, int maxNodeId)
    {
        var rejectedForces = new Dictionary<ResolvedCorner, ForceRefusal>();
        var rejectedPins = new Dictionary<ResolvedCorner, PinRefusal>();
        while (true)
        {
            PlannedPass pass = PlanPass(layout, manualArcNodes, edits, maxNodeId);
            Dictionary<ResolvedCorner, PinRefusal> planned = PlanTimePinRefusals(edits, pass.Report);
            if (planned.Count > 0)
            {
                Record(planned, rejectedPins, "Pinned corner", r => r.Reason);
                edits = edits.WithoutPins(planned.Keys);
                continue;
            }

            Dictionary<ResolvedCorner, ForceRefusal> forces = ForceRefusals(layout, pass, edits);
            if (forces.Count > 0)
            {
                Record(forces, rejectedForces, "Forced corner", r => r.Reason);
                edits = edits.WithoutForce(forces.Keys);
                continue;
            }

            (Dictionary<ResolvedCorner, PinRefusal> pins, Dictionary<ResolvedCorner, double> pinRadii) = BuiltPinRefusals(layout, pass, edits);
            if (pins.Count == 0)
            {
                return new HonouredPass(pass, rejectedForces, rejectedPins, pinRadii);
            }

            Record(pins, rejectedPins, "Pinned corner", r => r.Reason);
            edits = edits.WithoutPins(pins.Keys);
        }
    }

    /// <summary>
    /// Why a force of one corner of a map would be refused, or null when forcing it would build it: the map is parsed with
    /// no fillet pass and the corner judged as <see cref="ForceRefusal(AirportGroundLayout, CornerFilletOverrides, FilletCornerReport)"/>
    /// judges it, with <paramref name="inputs"/>' corner fillet overrides.
    /// </summary>
    /// <param name="airportId">The layout's airport id.</param>
    /// <param name="geoJson">The map's GeoJSON FeatureCollection.</param>
    /// <param name="runwayAirportCode">The airport code runway widths are looked up by, or null for the default width.</param>
    /// <param name="inputs">The airport's per-airport inputs, as the map's report was built with them.</param>
    /// <param name="corner">The corner's row in the map's report.</param>
    /// <returns>The refusal, or null.</returns>
    public static FilletSkipReason? ForceRefusal(
        string airportId,
        string geoJson,
        string? runwayAirportCode,
        LayoutInputs inputs,
        FilletCornerReport corner
    )
    {
        ArgumentNullException.ThrowIfNull(corner);
        if (PreJudgeForce(corner, out FilletSkipReason? early))
        {
            return early;
        }

        var probe = new ForceProbe(corner);
        GeoJsonParser.Parse(airportId, geoJson, runwayAirportCode, inputs, probe);
        return probe.Refusal;
    }

    /// <summary>
    /// Why a force of one corner would be refused, or null when forcing it would build it, the one judge of a force before it
    /// is made: a corner the pass did not skip is null; a skip a force never bypasses (<see cref="FilletCornerReport.ForceBypasses"/>)
    /// is that skip; a pair that turns too little is <see cref="FilletSkipReason.NoTurn"/>; any other is planned again with
    /// the corner forced on top of <paramref name="overrides"/> as the pass honours them, and
    /// <see cref="ForcedCornerCheck.Refusal"/> judges it. No arc is built and the layout's geometry is left as it is.
    /// </summary>
    /// <param name="preFillet">The layout before any fillet pass.</param>
    /// <param name="overrides">The corner fillet overrides the corner's report was built with.</param>
    /// <param name="corner">The corner's report row.</param>
    /// <returns>The refusal, or null.</returns>
    public static FilletSkipReason? ForceRefusal(AirportGroundLayout preFillet, CornerFilletOverrides overrides, FilletCornerReport corner)
    {
        ArgumentNullException.ThrowIfNull(preFillet);
        ArgumentNullException.ThrowIfNull(overrides);
        ArgumentNullException.ThrowIfNull(corner);
        return PreJudgeForce(corner, out FilletSkipReason? early) ? early : ProbedRefusal(preFillet, overrides, corner);
    }

    /// <summary>
    /// The verdict on a force of a corner that needs no plan, or undecided: a corner the pass did not skip has none to make
    /// (null); a junction-level row, or a skip no force bypasses (<see cref="FilletCornerReport.ForceBypasses"/>), is that
    /// skip; a pair that turns too little to round is <see cref="FilletSkipReason.NoTurn"/>. Any other corner is for
    /// <see cref="ForceRefusal(AirportGroundLayout, CornerFilletOverrides, FilletCornerReport)"/> to probe.
    /// </summary>
    /// <param name="corner">The corner's report row.</param>
    /// <param name="refusal">The verdict when one is made: the refusal, or null when a force has nothing to refuse.</param>
    /// <returns>True when the verdict is made; false when only a probe can decide.</returns>
    public static bool PreJudgeForce(FilletCornerReport corner, out FilletSkipReason? refusal)
    {
        ArgumentNullException.ThrowIfNull(corner);
        refusal = corner.SkipReason;
        if ((corner.Outcome != FilletCornerOutcome.Skipped) || (corner.SkipReason is not { } reason))
        {
            refusal = null;
            return true;
        }

        if (
            (!FilletCornerReport.ForceBypasses(reason))
            || (corner is not { TaxiwayA: not null, TaxiwayB: not null, BearingA: { } a, BearingB: { } b })
        )
        {
            return true;
        }

        refusal = FilletSkipReason.NoTurn;
        return FilletCornerReport.IsNoTurn(a, b);
    }

    // The probe proper: the pass honouring the overrides is planned, then planned again with the corner forced.
    private static FilletSkipReason? ProbedRefusal(AirportGroundLayout layout, CornerFilletOverrides overrides, FilletCornerReport corner)
    {
        if (corner is not { TaxiwayA: { } taxiwayA, TaxiwayB: { } taxiwayB, BearingA: { } bearingA, BearingB: { } bearingB })
        {
            return corner.SkipReason;
        }

        HashSet<int> manualArcNodes = ManualArcDetector.Detect(layout);
        int maxNodeId = layout.Nodes.Keys.DefaultIfEmpty(0).Max();
        layout.RebuildAdjacencyLists();
        CornerFilletOverride keyed = NoEdit with
        {
            ApexLat = corner.ApexLat,
            ApexLon = corner.ApexLon,
            TaxiwayA = taxiwayA,
            TaxiwayB = taxiwayB,
            BearingA = bearingA,
            BearingB = bearingB,
        };
        if (FilletOverrideResolver.ResolveCorners(layout, manualArcNodes, new CornerFilletOverrides([keyed]))[0].Corner is not { } resolvedCorner)
        {
            return corner.SkipReason;
        }

        IReadOnlyList<ResolvedOverride> resolved = FilletOverrideResolver.ResolveCorners(layout, manualArcNodes, overrides);
        HonouredPass honoured = PlanHonouringEdits(layout, manualArcNodes, FilletCornerEdits.From(resolved), maxNodeId);
        PlannedPass probe = PlanPass(layout, manualArcNodes, ForcedEdits(resolved, honoured, resolvedCorner), maxNodeId);
        return ForcedCornerCheck.Refusal(layout, probe.Plan, probe.Junctions, probe.Report, resolvedCorner)?.Reason;
    }

    /// <summary>
    /// A fillet "pass" that fillets nothing: handed the pre-fillet layout by the parser, it probes one corner's force
    /// (<see cref="ProbedRefusal"/>) and leaves the layout unfilleted.
    /// </summary>
    private sealed class ForceProbe(FilletCornerReport corner) : IFilletArcGenerator
    {
        public string Id => "force-probe";

        public string DisplayName => "Force probe (no fillet)";

        public FilletSkipReason? Refusal { get; private set; }

        public FilletStatistics Apply(AirportGroundLayout layout, CornerFilletOverrides overrides)
        {
            Refusal = ProbedRefusal(layout, overrides, corner);
            return FilletStatistics.Empty;
        }
    }

    /// <summary>
    /// The honoured pass's edits (every override, less the forces and pins it refused) with <paramref name="corner"/> forced,
    /// keeping any other edit its override asks for.
    /// </summary>
    private static FilletCornerEdits ForcedEdits(IReadOnlyList<ResolvedOverride> resolved, HonouredPass honoured, ResolvedCorner corner)
    {
        List<ResolvedOverride> entries = [.. resolved.Where(r => r.Corner != corner)];
        CornerFilletOverride named = resolved.FirstOrDefault(r => r.Corner == corner).Row?.Override ?? NoEdit;
        var forced = new FilletOverrideReport(named with { Force = true }, FilletOverrideMatch.Matched, corner.JunctionNodeId, "", null, null, null);
        entries.Add(new ResolvedOverride(forced, corner));
        return FilletCornerEdits
            .From(entries)
            .WithoutPins([.. honoured.RejectedPins.Keys])
            .WithoutForce([.. honoured.RejectedForces.Keys.Where(c => c != corner)]);
    }

    // An override with no edit; only its edits reach the plan, so its key fields are never read.
    private static readonly CornerFilletOverride NoEdit = new(
        ApexLat: 0,
        ApexLon: 0,
        TaxiwayA: "",
        TaxiwayB: "",
        BearingA: 0,
        BearingB: 0,
        Suppress: false,
        RadiusFt: null,
        Force: false,
        TangentAFt: null,
        TangentBFt: null
    );

    /// <summary>
    /// The pins of <paramref name="edits"/> the plan itself refused: the planner's (<see cref="FilletReportCollector.PinRefusalOf"/>)
    /// and a later stage's (<see cref="FilletReportCollector.PlanPinRefusalOf"/>), by corner.
    /// </summary>
    private static Dictionary<ResolvedCorner, PinRefusal> PlanTimePinRefusals(FilletCornerEdits edits, FilletReportCollector report)
    {
        var refused = new Dictionary<ResolvedCorner, PinRefusal>();
        foreach (ResolvedCorner corner in edits.PinnedCorners)
        {
            if (report.PinRefusalOf(corner) is { } planner)
            {
                refused[corner] = planner;
            }
            else if (report.PlanPinRefusalOf(corner) is { } reason)
            {
                refused[corner] = new PinRefusal(reason, null, null);
            }
        }

        return refused;
    }

    /// <summary>The forces of <paramref name="edits"/> the planned <paramref name="pass"/> refuses, by corner.</summary>
    private static Dictionary<ResolvedCorner, ForceRefusal> ForceRefusals(AirportGroundLayout layout, PlannedPass pass, FilletCornerEdits edits)
    {
        var forces = new Dictionary<ResolvedCorner, ForceRefusal>();
        foreach (ResolvedCorner corner in edits.ForcedCorners)
        {
            if (ForcedCornerCheck.Refusal(layout, pass.Plan, pass.Junctions, pass.Report, corner) is { } refusal)
            {
                forces[corner] = refusal;
            }
        }

        return forces;
    }

    /// <summary>
    /// The pins of <paramref name="edits"/> whose arc, built as the planned <paramref name="pass"/> builds it, is refused, and
    /// the built tightest radius of every pin that stands, by corner.
    /// </summary>
    private static (Dictionary<ResolvedCorner, PinRefusal> Refusals, Dictionary<ResolvedCorner, double> Radii) BuiltPinRefusals(
        AirportGroundLayout layout,
        PlannedPass pass,
        FilletCornerEdits edits
    )
    {
        var pins = new Dictionary<ResolvedCorner, PinRefusal>();
        var radii = new Dictionary<ResolvedCorner, double>();
        foreach (ResolvedCorner corner in edits.PinnedCorners)
        {
            (PinRefusal? refusal, double? radiusFt) = PinnedCornerCheck.Refusal(layout, pass.Plan, pass.Junctions, pass.Report, corner);
            if (refusal is not null)
            {
                pins[corner] = refusal;
            }
            else if (radiusFt is { } built)
            {
                radii[corner] = built;
            }
        }

        return (pins, radii);
    }

    private static void Record<T>(
        Dictionary<ResolvedCorner, T> refused,
        Dictionary<ResolvedCorner, T> rejected,
        string what,
        Func<T, FilletSkipReason> reasonOf
    )
    {
        foreach ((ResolvedCorner corner, T refusal) in refused)
        {
            rejected[corner] = refusal;
            if (Log.IsEnabled(LogLevel.Debug))
            {
                Log.JArmsRejected(what, corner.JunctionNodeId, corner.ArmIdA, corner.ArmIdB, reasonOf(refusal));
            }
        }
    }

    /// <summary>Plans every junction of <paramref name="layout"/> in node id order, without changing the layout.</summary>
    private static PlannedPass PlanPass(AirportGroundLayout layout, HashSet<int> manualArcNodes, FilletCornerEdits edits, int maxNodeId)
    {
        var report = new FilletReportCollector();
        var junctionPlans = new List<JunctionPlan>();
        var cutResults = new List<ArmCutResolver.JunctionCutResult>();

        // Start cut IDs well above the maximum possible node ID (both pre-existing and new
        // tangent-cut nodes) so CutId values never collide with node IDs. Pre-existing nodes are
        // 0..maxNodeId; new tangent-cut nodes start at maxNodeId+1 and there are at most one
        // per cut, so the largest new-node ID is ~maxNodeId + maxCuts. Using a 1_000_000
        // offset guarantees no overlap for any airport that fits in int32. The CutId type wrapper
        // enforces this namespace separation at compile time. Forced-only cuts are numbered from
        // a second 1_000_000 above, so every other cut is numbered below them (ArmCutResolver.CutIds).
        var cutIds = new ArmCutResolver.CutIds(new CutId(maxNodeId + 1_000_000), new CutId(maxNodeId + 2_000_000));

        foreach (GroundNode node in layout.Nodes.Values.OrderBy(n => n.Id))
        {
            if (PlanJunction(node, manualArcNodes, edits, report) is not { } junction)
            {
                continue;
            }

            ArmCutResolver.JunctionCutResult cutResult = ArmCutResolver.Resolve(junction, cutIds, report);
            if ((cutResult.CornerArcs.Count == 0) && (junction.CollinearPairs.Count == 0) && (junction.SuppressedPairs.Count == 0))
            {
                report.JunctionSkipped(node, FilletSkipReason.NoCornerPairs);
                continue;
            }

            junctionPlans.Add(junction);
            cutResults.Add(cutResult);
        }

        FilletPlan plan = FilletPlanBuilder.Build(layout, junctionPlans, cutResults, report);
        return new PlannedPass(plan, junctionPlans, report);
    }

    /// <summary>The junction plan of <paramref name="node"/>, or null when the pass skips the node whole.</summary>
    private static JunctionPlan? PlanJunction(GroundNode node, HashSet<int> manualArcNodes, FilletCornerEdits edits, FilletReportCollector report)
    {
        if (manualArcNodes.Contains(node.Id))
        {
            report.JunctionSkipped(node, FilletSkipReason.ShapePoint);
            return null;
        }

        bool eligible = FilletEligibility.IsEligible(node, out bool preserve);
        if ((!eligible) && !(edits.ForcesAt(node.Id) && FilletEligibility.IsForceable(node)))
        {
            report.JunctionSkipped(node, FilletSkipReason.Ineligible);
            return null;
        }

        if (node.Edges.Count < 2)
        {
            return null;
        }

        JunctionPlan junction = JunctionClassifier.Classify(node, preserve, manualArcNodes, edits, report);
        if (junction.Kind == JunctionKind.Skip)
        {
            report.JunctionSkipped(node, FilletSkipReason.JunctionSkipped);
            return null;
        }

        return junction;
    }

    /// <summary><paramref name="resolved"/>'s report row with what applying its override did; unmatched rows unchanged.</summary>
    private static FilletOverrideReport WithEffect(ResolvedOverride resolved, FilletReportCollector report, HonouredPass honoured)
    {
        if (resolved.Corner is not { } corner)
        {
            return resolved.Row;
        }

        PinRefusal? pinRefusal = report.PinRefusalOf(corner) ?? honoured.RejectedPins.GetValueOrDefault(corner);
        ForceRefusal? forceRefusal = honoured.RejectedForces.TryGetValue(corner, out ForceRefusal refusedForce) ? refusedForce : null;
        FilletOverrideReport row = resolved.Row with { Warnings = IgnoredEditWarnings(resolved.Row.Override, pinRefusal, forceRefusal) };
        CornerFilletOverride edit = resolved.Row.Override.AsApplied();
        if (IsEditFree(edit))
        {
            return row with { Effect = FilletOverrideEffect.Applied };
        }

        if (forceRefusal is { } refusal)
        {
            return Rejected(row, refusal);
        }

        if (!report.Visited(corner))
        {
            return row with { Effect = FilletOverrideEffect.NotReachable };
        }

        return (EditRefusal(edit, report, corner, pinRefusal) is { } edited)
            ? Rejected(row, edited)
            : row with
            {
                Effect = FilletOverrideEffect.Applied,
            };
    }

    /// <summary>
    /// Why the pass refused an edit of a visited corner, or null when it applied them: a force that built no arc, a pin alone
    /// on a pair the pass skips (with the pair's skip reason), or a refused pin.
    /// </summary>
    private static ForceRefusal? EditRefusal(CornerFilletOverride edit, FilletReportCollector report, ResolvedCorner corner, PinRefusal? pinRefusal)
    {
        if ((edit.Force ? UnbuiltForceReason(report, corner) : PinAloneSkip(edit, report, corner)) is { } reason)
        {
            return new ForceRefusal(reason, null);
        }

        return (pinRefusal is null) ? null : new ForceRefusal(pinRefusal.Reason, pinRefusal.RadiusFt);
    }

    /// <summary>The skip reason of the pair when <paramref name="edit"/> only pins tangents and the pass planned no corner for it.</summary>
    private static FilletSkipReason? PinAloneSkip(CornerFilletOverride edit, FilletReportCollector report, ResolvedCorner corner)
    {
        bool pinOnly = ((edit.TangentAFt is not null) || (edit.TangentBFt is not null)) && (edit.RadiusFt is null) && (!edit.Force);
        return (pinOnly && (report.CornerIdOf(corner) is null)) ? report.SkipOf(corner) : null;
    }

    /// <summary>Why the forced corner got no arc, or null when it was built.</summary>
    private static FilletSkipReason? UnbuiltForceReason(FilletReportCollector report, ResolvedCorner corner)
    {
        if (report.OutcomeOf(corner) == FilletCornerOutcome.Built)
        {
            return null;
        }

        return report.SkipOf(corner)
            ?? throw new UnreachableException($"Forced corner at J{corner.JunctionNodeId} was built with no arc and no reason");
    }

    /// <summary>
    /// The warnings an override row carries: the edits of <paramref name="edit"/> the pass ignores, what a refused pin hit,
    /// and a requested radius under what any aircraft, or a jet, can steer.
    /// </summary>
    private static List<string> IgnoredEditWarnings(CornerFilletOverride edit, PinRefusal? pinRefusal, ForceRefusal? forceRefusal)
    {
        if (edit.SuppressIgnoredEditsWarning() is { } suppressWins)
        {
            return [suppressWins];
        }

        List<string> warnings = [];
        if (PinIgnoredWarning(edit, pinRefusal) is { } pinWarning)
        {
            warnings.Add(pinWarning);
        }

        if (RadiusAdvisory(edit, forceRefusal) is { } radiusWarning)
        {
            warnings.Add(radiusWarning);
        }

        return warnings;
    }

    /// <summary>
    /// The warning for the pinned tangents <paramref name="edit"/> asks for: what a refused pin hit, or the radius the
    /// honoured pins ignore (both tangents pinned, or one pinned and mirrored onto the other arm).
    /// </summary>
    private static string? PinIgnoredWarning(CornerFilletOverride edit, PinRefusal? pinRefusal)
    {
        if (pinRefusal is not null)
        {
            return pinRefusal.Detail;
        }

        bool anyPinned = (edit.TangentAFt is not null) || (edit.TangentBFt is not null);
        if ((edit.RadiusFt is null) || (!anyPinned))
        {
            return null;
        }

        return (edit.TangentAFt, edit.TangentBFt) is ({ }, { })
            ? "both tangents pinned: radiusFt ignored"
            : "one tangent pinned and mirrored: radiusFt ignored";
    }

    /// <summary>
    /// The advisory for a requested radius under the smallest category's or the jet category's main-gear turn radius, or
    /// null when the entry asks for no radius, pins both tangents (which ignore it), or forces a corner whose rejection
    /// already reports its arc too tight.
    /// </summary>
    private static string? RadiusAdvisory(CornerFilletOverride edit, ForceRefusal? forceRefusal)
    {
        if ((edit.RadiusFt is not { } radiusFt) || RadiusAdvisoryIsMoot(edit, forceRefusal))
        {
            return null;
        }

        return (radiusFt < GeometricAdmissibility.MinSteerableArcRadiusFt) ? UnsteerableRadiusWarning(radiusFt) : JetRadiusWarning(radiusFt);
    }

    /// <summary>True when the entry's radius reaches no arc the pass builds, or the refused force already names it.</summary>
    private static bool RadiusAdvisoryIsMoot(CornerFilletOverride edit, ForceRefusal? forceRefusal) =>
        ((edit.TangentAFt is not null) && (edit.TangentBFt is not null)) || (forceRefusal is { Reason: FilletSkipReason.Unsteerable });

    /// <summary>
    /// The advisory for a requested radius under the smallest category's main-gear turn radius, which no aircraft can steer
    /// round: taxi routing skips the arc for every category.
    /// </summary>
    private static string UnsteerableRadiusWarning(double radiusFt) =>
        $"RadiusFt {FormatRadiusFt(radiusFt)} ft is below {FormatRadiusFt(GeometricAdmissibility.MinSteerableArcRadiusFt)} ft, "
        + "the smallest main-gear turn radius of any aircraft category; taxi routing skips this arc for every aircraft.";

    /// <summary>
    /// The advisory for a requested radius under the jet category's main-gear turn radius, or null when it reaches it: jets
    /// taxi such a corner as a slow tight turn, and larger jets need more.
    /// </summary>
    private static string? JetRadiusWarning(double radiusFt)
    {
        double jetRadiusFt = CategoryPerformance.MainGearTurnRadiusFt(AircraftCategory.Jet);
        return (radiusFt < jetRadiusFt)
            ? $"RadiusFt {FormatRadiusFt(radiusFt)} ft is below the jet category's {FormatRadiusFt(jetRadiusFt)} ft main-gear turn radius; "
                + "jets taxi this corner as a slow tight turn, and larger jets need more."
            : null;
    }

    /// <summary>The radius as the advisory prints it: at most two decimals, invariant culture.</summary>
    private static string FormatRadiusFt(double radiusFt) => radiusFt.ToString("0.##", CultureInfo.InvariantCulture);

    private static FilletOverrideReport Rejected(FilletOverrideReport row, ForceRefusal refusal) =>
        row with
        {
            Effect = FilletOverrideEffect.Rejected,
            RejectedReason = refusal.Reason,
            RejectedRadiusFt = refusal.RadiusFt,
        };

    /// <summary>True when <paramref name="edit"/> asks for none of suppress, radius, force or pinned tangents.</summary>
    private static bool IsEditFree(CornerFilletOverride edit) =>
        (!edit.Suppress) && (edit.RadiusFt is null) && (!edit.Force) && (edit.TangentAFt is null) && (edit.TangentBFt is null);
}

internal static partial class FilletArcGeneratorLog
{
    [LoggerMessage(
        Level = LogLevel.Information,
        Message = "Fillet: {Nodes} filleted, {Arcs} arcs, {Merged} collinear, {Cleanups} structural cleanups, {Warnings} warnings"
    )]
    internal static partial void FilletFilletedArcsCollinearStructuralCleanups(
        this ILogger logger,
        int nodes,
        int arcs,
        int merged,
        int cleanups,
        int warnings
    );

    [LoggerMessage(Level = LogLevel.Debug, Message = "Pinned corner J{Junction}/{Corner}: the normalizer dropped its arc")]
    internal static partial void PinnedCornerJTheNormalizerDropped(this ILogger logger, int junction, int corner);

    [LoggerMessage(Level = LogLevel.Debug, Message = "{What} J{Junction} arms {A}/{B} rejected: {Reason}")]
    internal static partial void JArmsRejected(this ILogger logger, string what, int junction, int a, int b, FilletSkipReason reason);
}
