using System.Globalization;
using Microsoft.Extensions.Logging;
using Yaat.Sim.Data.Airport.Pathfinding;

namespace Yaat.Sim.Data.Airport.Fillet;

/// <summary>Why the pass refuses a corner fillet override's pinned tangents.</summary>
/// <param name="Reason">The check the pin fails.</param>
/// <param name="RadiusFt">
/// The tightest radius of the arc built with the pinned tangents, feet (0 for a chord), set only for
/// <see cref="FilletSkipReason.Unsteerable"/>.
/// </param>
/// <param name="Detail">A sentence for the override report naming what the pin hit (a node, a mirrored arm), or null.</param>
internal sealed record PinRefusal(FilletSkipReason Reason, double? RadiusFt, string? Detail)
{
    /// <summary>What the refusal names for a log line: its <see cref="Detail"/>, or its <see cref="Reason"/> when it has none.</summary>
    public string DetailOrReason => Detail ?? Reason.ToString();
}

/// <summary>
/// Decides, from a plan and before the executor changes the layout, whether a pinned corner keeps its pins: the one check of
/// the arc built with the pinned tangents, run for every pinned corner of every planned pass (a plain pin, and a pin whose
/// corner is planned again after its force was refused).
/// </summary>
internal static class PinnedCornerCheck
{
    private static readonly ILogger Log = SimLog.CreateLogger("PinnedCornerCheck");

    /// <summary>
    /// The refusal of <paramref name="corner"/>'s pins and the tightest radius of the arc they build, feet: a null refusal
    /// when the pins stand (or the planner already refused them, or planned no corner) and a null radius when the pins are
    /// refused or the plan holds no arc. The refusal is an arc, built as <see cref="FilletPlanExecutor.CornerBezier"/> builds
    /// it, that degrades to a chord or whose tightest radius is under
    /// <see cref="GeometricAdmissibility.MinSteerableArcRadiusFt"/> (<see cref="FilletSkipReason.Unsteerable"/>). A pin a later
    /// stage of the plan refused (<see cref="FilletSkipReason.PinOverlapsNeighbour"/>,
    /// <see cref="FilletSkipReason.PinConflict"/>) is withdrawn and the pass planned again before this check runs.
    /// </summary>
    public static (PinRefusal? Refusal, double? BuiltRadiusFt) Refusal(
        AirportGroundLayout layout,
        FilletPlan plan,
        IReadOnlyList<JunctionPlan> junctions,
        FilletReportCollector report,
        ResolvedCorner corner
    )
    {
        if ((report.CornerIdOf(corner) is not { } cornerId) || (report.PinRefusalOf(corner) is not null))
        {
            return (null, null);
        }

        if (report.OutcomeOf(corner) == FilletCornerOutcome.ChordDegraded)
        {
            return (Logged(corner, Unsteerable(0.0)), null);
        }

        if (report.SkipOf(corner) is not null)
        {
            return (null, null);
        }

        (PinRefusal? refusal, double? radiusFt) = BuiltArcRefusal(layout, plan, junctions, corner.JunctionNodeId, cornerId);
        return (refusal is null) ? (null, radiusFt) : (Logged(corner, refusal), null);
    }

    /// <summary>
    /// The refusal of a planned pinned arc that would be a chord or too tight to steer, or null, with the tightest radius of
    /// the arc its pins build, feet (null when the plan holds none).
    /// </summary>
    private static (PinRefusal? Refusal, double? BuiltRadiusFt) BuiltArcRefusal(
        AirportGroundLayout layout,
        FilletPlan plan,
        IReadOnlyList<JunctionPlan> junctions,
        int junctionNodeId,
        int cornerId
    )
    {
        (JunctionPlan junction, CornerSpec spec, CornerArcOp op) = ForcedCornerCheck.PlannedArc(plan, junctions, junctionNodeId, cornerId);
        double? radiusFt = PinnedArcRadiusFt(layout, plan, junction, spec, op);
        if ((!spec.IsPinned) || (radiusFt is not { } built))
        {
            return (null, null);
        }

        if ((!spec.IsForced) && (built < FilletConstants.RadiusFloorFt))
        {
            return (Unsteerable(0.0), null);
        }

        return (built >= GeometricAdmissibility.MinSteerableArcRadiusFt) ? (null, built) : (Unsteerable(built), null);
    }

    /// <summary>
    /// The tightest radius, feet, of the arc <paramref name="spec"/> builds between the planned endpoints of
    /// <paramref name="op"/>, or null when they do not resolve to two distinct points.
    /// </summary>
    private static double? PinnedArcRadiusFt(AirportGroundLayout layout, FilletPlan plan, JunctionPlan junction, CornerSpec spec, CornerArcOp op)
    {
        LatLon? tanA = FilletPlanExecutor.PlannedPosition(layout, plan, op.EndpointAtArmA);
        LatLon? tanB = FilletPlanExecutor.PlannedPosition(layout, plan, op.EndpointAtArmB);
        if ((tanA is not { } a) || (tanB is not { } b) || (op.EndpointAtArmA == op.EndpointAtArmB))
        {
            return null;
        }

        return FilletPlanExecutor.CornerBezier(spec, junction.JunctionNode.Position, a, b).MinRadiusFt;
    }

    /// <summary>
    /// The warnings a built pinned corner earns: a tightest radius under the jet category's main-gear turn radius, and both
    /// pins more than <see cref="FilletConstants.AsymmetryThreshold"/> apart. Only a corner the pass built gets one:
    /// <paramref name="radiiFt"/> holds the built radius of every pin that stood, by corner, and a corner the pass refused,
    /// dropped or degraded is not <see cref="FilletCornerOutcome.Built"/>.
    /// </summary>
    public static IReadOnlyList<PlanWarning> BuiltWarnings(
        IReadOnlyList<JunctionPlan> junctions,
        IReadOnlyDictionary<ResolvedCorner, double> radiiFt,
        FilletReportCollector report
    )
    {
        var warnings = new List<PlanWarning>();
        foreach ((ResolvedCorner corner, double radiusFt) in radiiFt)
        {
            if ((report.OutcomeOf(corner) != FilletCornerOutcome.Built) || (SpecOf(junctions, corner) is not { } spec))
            {
                continue;
            }

            AddTightRadius(spec, radiusFt, warnings);
            AddLopsided(spec, warnings);
        }

        return warnings;
    }

    /// <summary>The planned corner the pair <paramref name="corner"/> names, or null when the plan holds none.</summary>
    private static CornerSpec? SpecOf(IReadOnlyList<JunctionPlan> junctions, ResolvedCorner corner)
    {
        JunctionPlan? junction = junctions.FirstOrDefault(j => j.JunctionNodeId == corner.JunctionNodeId);
        return junction?.Corners.FirstOrDefault(c => (c.ArmIdA == corner.ArmIdA) && (c.ArmIdB == corner.ArmIdB));
    }

    /// <summary>Warns on <paramref name="corner"/> when its built radius is under the jet category's main-gear turn radius.</summary>
    private static void AddTightRadius(CornerSpec corner, double radiusFt, List<PlanWarning> warnings)
    {
        double jetRadiusFt = CategoryPerformance.MainGearTurnRadiusFt(AircraftCategory.Jet);
        if ((radiusFt < GeometricAdmissibility.MinSteerableArcRadiusFt) || (radiusFt >= jetRadiusFt))
        {
            return;
        }

        warnings.Add(
            new PlanWarning(
                corner.JunctionNodeId,
                corner.CornerId,
                PlanWarning.PinnedTightRadius,
                $"Pinned corner's tightest radius is {Num(radiusFt)} ft, under the jet category's {Num(jetRadiusFt)} ft main-gear turn radius; "
                    + "jets slow right down to take it, and larger jets need a wider radius."
            )
        );
    }

    /// <summary>Warns on <paramref name="corner"/> when its two pins are more than the asymmetry threshold apart in length.</summary>
    private static void AddLopsided(CornerSpec corner, List<PlanWarning> warnings)
    {
        if ((corner.PinAFt is not { } pinA) || (corner.PinBFt is not { } pinB))
        {
            return;
        }

        double longer = Math.Max(pinA, pinB);
        double shorter = Math.Min(pinA, pinB);
        if ((longer / Math.Max(shorter, 1e-6)) <= FilletConstants.AsymmetryThreshold)
        {
            return;
        }

        warnings.Add(
            new PlanWarning(
                corner.JunctionNodeId,
                corner.CornerId,
                PlanWarning.PinnedLopsided,
                $"Pinned tangents {Num(longer)} ft and {Num(shorter)} ft differ by more than {Num(FilletConstants.AsymmetryThreshold)}x; "
                    + $"no circular arc meets both, so the turn tightens at the {Num(shorter)} ft end. "
                    + "Pin both arms at the same distance, or pin one arm and let it mirror."
            )
        );
    }

    private static string Num(double value) => value.ToString("0.#", CultureInfo.InvariantCulture);

    private static PinRefusal Unsteerable(double radiusFt) => new(FilletSkipReason.Unsteerable, radiusFt, null);

    /// <summary><paramref name="refusal"/>, logged at Debug for <paramref name="corner"/> when there is one.</summary>
    private static PinRefusal? Logged(ResolvedCorner corner, PinRefusal? refusal)
    {
        if ((refusal is not null) && Log.IsEnabled(LogLevel.Debug))
        {
            Log.PinnedCornerJArmsBuiltArc(corner.JunctionNodeId, corner.ArmIdA, corner.ArmIdB, refusal.Reason, refusal.RadiusFt);
        }

        return refusal;
    }
}

internal static partial class PinnedCornerCheckLog
{
    [LoggerMessage(
        Level = LogLevel.Debug,
        Message = "Pinned corner J{Junction} arms {A}/{B}: built arc refused ({Reason}, tightest radius {Radius:F2} ft)"
    )]
    internal static partial void PinnedCornerJArmsBuiltArc(this ILogger logger, int junction, int a, int b, FilletSkipReason reason, double? radius);
}
