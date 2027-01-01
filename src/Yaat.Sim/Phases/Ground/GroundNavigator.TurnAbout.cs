using Microsoft.Extensions.Logging;
using Yaat.Sim.Data.Airport;

namespace Yaat.Sim.Phases.Ground;

/// <summary>Plans and plays taxiway turn-abouts: solves them from rest or rolling, and brakes, holds or reports unable.</summary>
public sealed partial class GroundNavigator
{
    /// <summary>
    /// A reversal on a taxiway (<see cref="TurnAboutTaxiwayEdge"/>), built as a turn about that stays inside the taxiway
    /// (<see cref="SolveTaxiwayTurnAbout"/>), with the aim bookkeeping committed and the reversal parked in
    /// <see cref="_pendingTurnAboutArc"/> while the jog plays. Returns the primitive to play first — the jog, or the
    /// reversal alone when no jog is needed — or null, leaving the comfortable-radius aims to run.
    ///
    /// <para>
    /// An aircraft still rolling faster than its pivot speed (plus <see cref="TurnSpeedOvershootKts"/>) brakes first, its
    /// heading held straight along the edge, and the turn about is solved from the pose where that braking ends
    /// (<see cref="PlanRollingTurnAbout"/>); the brake leg plays ahead of the returned primitive (<see cref="_turnAboutBrake"/>).
    /// When it has no room for a turn about anywhere, it stops, holds and says unable instead (<see cref="HoldUnableToTurnAbout"/>),
    /// and this returns null with <see cref="_turnAboutHold"/> set.
    /// </para>
    /// </summary>
    private (PathPrimitiveSlowTurn Arc, string Aim, bool ReversalFlip)? BuildTaxiwayTurnAbout(TaxiRoute route, TaxiRouteSegment seg, PhaseContext ctx)
    {
        if (SolveTurnAboutForEntry(route, seg, ctx) is not { } chosen)
        {
            return null;
        }

        TaxiwayTurnAboutPlan plan = chosen.Plan;
        _turnAboutBrake = chosen.Brake;
        bool reAimed = plan.AimSegmentIndex >= 0;
        _alignmentRoute = reAimed ? route : null;
        _nodeAimSegmentIndex = plan.AimSegmentIndex;
        _aimedPastThroughSegmentIndex = reAimed ? plan.AimSegmentIndex : -1;
        _entryArcAimedAtNodeOffRealLeg = reAimed && !_segmentFromIsVirtual;
        _pendingTurnAboutArc = plan.Jog is null ? null : plan.Reversal;
        _turnAboutReversalPlaying = plan.Jog is null;
        _turnAboutRollsOutAlongEdge = plan.RollsOutAlongEdge;
        _turnAboutReversalOnEdgeBearing = !reAimed;
        LogTaxiwayTurnAbout(ctx, plan, reAimed);
        return (plan.Jog ?? plan.Reversal, reAimed ? "turn-about-reaimed" : "turn-about", plan.ReversalFlip);
    }

    /// <summary>
    /// The turn about <see cref="BuildTaxiwayTurnAbout"/> commits, and its brake leg when the aircraft is rolling: solved where
    /// it stands when it is at or under its pivot speed (plus <see cref="TurnSpeedOvershootKts"/>), else planned from where its
    /// braking ends (<see cref="PlanRollingTurnAbout"/>), with the stop it holds at set instead when it has no room
    /// (<see cref="HoldUnableToTurnAbout"/>). An aircraft at its pivot speed whose turn about would carry a part past a runway's
    /// hold line holds where it stands instead (<see cref="HoldUnableFromRest"/>). Null then, when nothing solves, or when the
    /// segment arrives off a runway leg.
    /// </summary>
    private (TaxiwayTurnAboutPlan Plan, TurnAboutBrakeLeg? Brake)? SolveTurnAboutForEntry(TaxiRoute route, TaxiRouteSegment seg, PhaseContext ctx)
    {
        // A corner arriving straight off a runway leg — an exit onto an acute crossing taxiway (its virtual approach edge
        // down the runway, or a real runway centreline edge) — is rounded, never turned about: the aircraft is still on the
        // runway centreline there, a few feet off the crossing taxiway, and ReversalTaxiwayEdge's occupied-edge band would
        // read it as standing inside that taxiway and plan the turn about on the runway. BuildEntryAlignmentArc's
        // comfortable-radius reversal aim rounds the corner instead.
        if ((route.CurrentSegmentIndex > 0) && route.Segments[route.CurrentSegmentIndex - 1].Edge.Edge.IsRunwayCenterline)
        {
            return null;
        }

        if (RampLaneTurnAboutSite(route, seg, ctx) is { } ramp)
        {
            return (SolveTurnAboutAt(route, seg, ctx, ramp.Site) is { } onRamp) ? (onRamp, ramp.Brake) : null;
        }

        if (IsAtPivotSpeed(ctx))
        {
            return (SolveTurnAboutFromRest(route, seg, ctx) is { } fromRest) ? (fromRest, null) : null;
        }

        if (RollingTurnAboutEdge(route, seg, ctx) is not { } edge)
        {
            return null;
        }

        var rolling = new RollingTurnAbout(edge, PivotKts(ctx), FootprintFrom(route, ctx));
        (TaxiwayTurnAboutPlan Plan, TurnAboutBrakeLeg? Brake)? solved = PlanRollingTurnAbout(route, seg, ctx, rolling);
        if (solved is null)
        {
            HoldUnableToTurnAbout(route, seg, ctx, rolling);
        }

        return solved;
    }

    /// <summary>
    /// The turn about an aircraft at rest (<see cref="IsAtPivotSpeed"/>) makes from where it stands
    /// (<see cref="SolveTaxiwayTurnAbout"/>). When that turn about would carry a part past a runway's hold line
    /// (<see cref="PlanCrossing"/>), the same turn about mirrored, turning the other way, is taken instead when it keeps every
    /// part short of every line; when it does not either, the aircraft holds where it stands and says unable, naming the first
    /// direction's crossing (<see cref="HoldUnableFromRest"/>). Null then, or when nothing solves.
    /// </summary>
    private TaxiwayTurnAboutPlan? SolveTurnAboutFromRest(TaxiRoute route, TaxiRouteSegment seg, PhaseContext ctx)
    {
        if (SolveTaxiwayTurnAbout(route, seg, ctx, CurrentPose(ctx), mirror: false) is not { } plan)
        {
            return null;
        }

        if ((FootprintFrom(route, ctx) is not { } footprint) || (PlanCrossing(footprint, seg, plan, null) is not { } crossing))
        {
            return plan;
        }

        TaxiwayTurnAboutPlan? mirrored = SolveTaxiwayTurnAbout(route, seg, ctx, CurrentPose(ctx), mirror: true);
        HoldLineCrossing? mirroredCrossing = (mirrored is { } other) ? PlanCrossing(footprint, seg, other, null) : null;
        if (Log.IsEnabled(LogLevel.Debug))
        {
            Log.NavFromRestWouldPassRunway(
                ctx.Aircraft.Callsign,
                AircraftBody.Describe(crossing.Part),
                crossing.Runway.Id,
                plan.Reversal.RightTurn ? "right" : "left",
                (mirrored, mirroredCrossing) switch
                {
                    (null, _) => "does not solve",
                    (_, { } c) => $"its {AircraftBody.Describe(c.Part)} would pass runway {c.Runway.Id} hold line",
                    _ => "clears every line; turns about that way",
                }
            );
        }
        if ((mirrored is { } clear) && (mirroredCrossing is null))
        {
            return clear;
        }

        HoldUnableFromRest(ctx, footprint, crossing);
        return null;
    }

    /// <summary>The aircraft's turn-about pivot speed (kts) on its turn-about radius (<see cref="CategoryPerformance.TurnAboutSpeedKts"/>).</summary>
    internal static double PivotKts(PhaseContext ctx) => CategoryPerformance.TurnAboutSpeedKts(ctx.Category, TurnAboutFitOf(ctx).RadiusFt);

    /// <summary>
    /// Whether the aircraft is at or under its pivot speed (plus <see cref="TurnSpeedOvershootKts"/>): it turns about from where
    /// it stands, with no brake leg first.
    /// </summary>
    private static bool IsAtPivotSpeed(PhaseContext ctx) => ctx.Aircraft.IndicatedAirspeed <= (PivotKts(ctx) + TurnSpeedOvershootKts);

    /// <summary>
    /// A rolling aircraft's turn about being planned (<see cref="PlanRollingTurnAbout"/>): the edge it turns about on, its pivot
    /// speed, and the hold-line footprint check each candidate must pass (<see cref="Clears"/>), with the first crossing that
    /// refused one. A null footprint (no layout) checks nothing.
    /// </summary>
    private sealed class RollingTurnAbout(GroundEdge edge, double pivotKts, HoldLineFootprint? footprint)
    {
        /// <summary>The taxiway edge the aircraft turns about on (<see cref="RollingTurnAboutEdge"/>).</summary>
        public GroundEdge Edge => edge;

        /// <summary>The turn about's pivot speed (kts).</summary>
        public double PivotKts => pivotKts;

        /// <summary>The first crossing of a runway's hold line that refused a candidate; null while none has.</summary>
        public HoldLineCrossing? FirstCrossing { get; private set; }

        /// <summary>
        /// Whether <paramref name="plan"/> after <paramref name="brake"/> keeps every part of the aircraft short of every runway's
        /// hold line (<see cref="PlanCrossing"/>); its crossing is kept as <see cref="FirstCrossing"/> when it is the first.
        /// </summary>
        public bool Clears(TaxiRouteSegment seg, TaxiwayTurnAboutPlan plan, TurnAboutBrakeLeg brake)
        {
            if ((footprint is null) || (PlanCrossing(footprint, seg, plan, brake) is not { } crossing))
            {
                return true;
            }

            FirstCrossing ??= crossing;
            return false;
        }

        /// <summary>The hold-line footprint check of a manoeuvre begun where the aircraft stands; null with no layout.</summary>
        public HoldLineFootprint? Footprint => footprint;

        /// <summary>
        /// The first part of the aircraft past a runway's hold line over <paramref name="plan"/>, begun at rest; null when none is.
        /// </summary>
        public HoldLineCrossing? TurnAboutCrossing(TaxiRouteSegment seg, TaxiwayTurnAboutPlan plan) =>
            (footprint is null) ? null : PlanCrossing(footprint, seg, plan, null);
    }

    /// <summary>
    /// The hold-line footprint check of a manoeuvre the aircraft begins where it stands (<see cref="HoldLineFootprint"/>): its
    /// body (<see cref="AircraftBody.Of"/>), every runway of the layout but those <paramref name="route"/> is cleared onto or
    /// across (<see cref="RouteClearsRunway"/>) and the one its phase is cleared to line up on or take off from
    /// (<see cref="PhaseClearedRunway"/>). Null with no ground layout.
    /// </summary>
    private static HoldLineFootprint? FootprintFrom(TaxiRoute route, PhaseContext ctx)
    {
        if (ctx.GroundLayout is not { } layout)
        {
            return null;
        }

        RunwayInfo? phaseRunway = PhaseClearedRunway(ctx);
        return new HoldLineFootprint(
            layout,
            AircraftBody.Of(ctx.Aircraft.AircraftType),
            (ctx.Aircraft.Position, ctx.Aircraft.TrueHeading.Degrees),
            runway => RouteClearsRunway(route, runway) || ((phaseRunway is not null) && phaseRunway.Id.Overlaps(runway.Id))
        );
    }

    /// <summary>
    /// The runway the aircraft's phase holds a line-up or takeoff clearance onto: its departure runway (else the phase's runway)
    /// while it lines up (<see cref="Tower.LineUpPhase"/>), whose graph route carries no hold short of it; null otherwise.
    /// </summary>
    private static RunwayInfo? PhaseClearedRunway(PhaseContext ctx) =>
        (ctx.Aircraft.Phases is { CurrentPhase: Tower.LineUpPhase } phases) ? (phases.DepartureRunway ?? ctx.Runway) : null;

    /// <summary>Whether <paramref name="route"/> holds a cleared crossing of, or entry onto, <paramref name="runway"/>.</summary>
    private static bool RouteClearsRunway(TaxiRoute route, RunwayInfo runway) =>
        route.HoldShortPoints.Any(hs =>
            hs.IsCleared
            && (hs.Reason is HoldShortReason.RunwayCrossing or HoldShortReason.DestinationRunway)
            && (hs.TargetName is { } target)
            && RunwayIdentifier.Parse(target).Overlaps(runway.Id)
        );

    /// <summary>
    /// The first part of the aircraft past a runway's hold line over a turn about (<see cref="HoldLineFootprint"/>), sampled in
    /// flying order: where its brake leg ends (nose and wingtips; the tail trails), when it has one; the jog and the reversal
    /// (<see cref="ArcCrossing"/>); then the straight it holds on the reversal's bearing to abeam the segment's to-node, when it
    /// holds one (<see cref="StraightCrossing"/>). Every part counts on the arcs and the straight. Null when none passes.
    /// </summary>
    private static HoldLineCrossing? PlanCrossing(
        HoldLineFootprint footprint,
        TaxiRouteSegment seg,
        TaxiwayTurnAboutPlan plan,
        TurnAboutBrakeLeg? brake
    )
    {
        if ((brake is not null) && (footprint.FirstCrossing(brake.EndPoint, brake.BearingDeg, AircraftBody.LeadingParts) is { } braking))
        {
            return braking;
        }

        if ((plan.Jog is { } jog) && (ArcCrossing(footprint, jog) is { } jogging))
        {
            return jogging;
        }

        if (ArcCrossing(footprint, plan.Reversal) is { } reversing)
        {
            return reversing;
        }

        if (!plan.RollsOutAlongEdge)
        {
            return null;
        }

        (LatLon exit, double exitDeg) = PathPrimitiveBuilder.ExitPose(plan.Reversal);
        double rollOutFt = GeoMath.AlongTrackDistanceNm(seg.Edge.ToNode.Position, exit, new TrueHeading(exitDeg)) * GeoMath.FeetPerNm;
        return StraightCrossing(footprint, (exit, exitDeg), rollOutFt);
    }

    /// <summary>
    /// The first part of the aircraft past a runway's hold line on <paramref name="arc"/>: every part at poses no more than
    /// <see cref="FootprintSampleDeg"/> of turn apart, both ends included. Null when none passes.
    /// </summary>
    private static HoldLineCrossing? ArcCrossing(HoldLineFootprint footprint, PathPrimitiveSlowTurn arc)
    {
        int steps = Math.Max(1, (int)Math.Ceiling(arc.SweepDeg / FootprintSampleDeg));
        for (int step = 0; step <= steps; step++)
        {
            (LatLon position, double headingDeg) = PathPrimitiveBuilder.PoseAtSweep(arc, arc.SweepDeg * step / steps);
            if (footprint.FirstCrossing(position, headingDeg, AircraftBody.AllParts) is { } crossing)
            {
                return crossing;
            }
        }

        return null;
    }

    /// <summary>
    /// The first part of the aircraft past a runway's hold line on the straight <paramref name="lengthFt"/> on from
    /// <paramref name="start"/> along its heading: every part at poses no more than <see cref="FootprintSampleFt"/> apart, both
    /// ends included. Null when none passes, or the straight has no length.
    /// </summary>
    private static HoldLineCrossing? StraightCrossing(HoldLineFootprint footprint, (LatLon Position, double HeadingDeg) start, double lengthFt)
    {
        if (lengthFt <= 0.0)
        {
            return null;
        }

        var bearing = new TrueHeading(start.HeadingDeg);
        int steps = Math.Max(1, (int)Math.Ceiling(lengthFt / FootprintSampleFt));
        for (int step = 0; step <= steps; step++)
        {
            LatLon position = GeoMath.ProjectPoint(start.Position, bearing, lengthFt * step / steps / GeoMath.FeetPerNm);
            if (footprint.FirstCrossing(position, start.HeadingDeg, AircraftBody.AllParts) is { } crossing)
            {
                return crossing;
            }
        }

        return null;
    }

    private static void LogTaxiwayTurnAbout(PhaseContext ctx, TaxiwayTurnAboutPlan plan, bool reAimed)
    {
        double jogDeg = plan.Jog?.SweepDeg ?? 0.0;
        string sense = plan.Reversal.RightTurn ? "right" : "left";
        string aim = reAimed ? "re-aimed past the bend" : "rolled out on the edge's bearing";
        if (Log.IsEnabled(LogLevel.Debug))
        {
            Log.NavTurnAboutOnEdgeR(
                ctx.Aircraft.Callsign,
                plan.Edge.TaxiwayName,
                plan.Edge.Nodes[0].Id,
                plan.Edge.Nodes[1].Id,
                plan.Reversal.RadiusFt,
                plan.Reversal.MaxSpeedKts,
                jogDeg,
                plan.Reversal.SweepDeg,
                sense,
                aim,
                plan.AimSegmentIndex,
                plan.RollsOutAlongEdge
            );
        }
    }

    /// <summary>
    /// The arcs of a turn about on a taxiway (<see cref="SolveTaxiwayTurnAbout"/>) and what they were solved against.
    /// </summary>
    private readonly record struct TaxiwayTurnAboutPlan
    {
        /// <summary>The taxiway edge the turn about is made on.</summary>
        public required GroundEdge Edge { get; init; }

        /// <summary>The jog played before the reversal, or null for none.</summary>
        public required PathPrimitiveSlowTurn? Jog { get; init; }

        /// <summary>The reversal arc itself, played after the jog.</summary>
        public required PathPrimitiveSlowTurn Reversal { get; init; }

        /// <summary>The segment whose to-node a re-aimed reversal is aimed at, or -1 for one rolled out on the edge's own bearing.</summary>
        public required int AimSegmentIndex { get; init; }

        /// <summary>Whether the tie-break swept the reversal against its short way.</summary>
        public required bool ReversalFlip { get; init; }

        /// <summary>The plan's <see cref="_turnAboutRollsOutAlongEdge"/>.</summary>
        public required bool RollsOutAlongEdge { get; init; }
    }

    /// <summary>A pose a turn about is solved from: the aircraft's own, or the one a rolling aircraft's brake leg ends at.</summary>
    private readonly record struct TurnAboutPose(LatLon Position, double HeadingDeg);

    /// <summary>The aircraft's own pose.</summary>
    private static TurnAboutPose CurrentPose(PhaseContext ctx) => new(ctx.Aircraft.Position, ctx.Aircraft.TrueHeading.Degrees);

    /// <summary>Where and on what a turn about is solved (<see cref="SolveTurnAboutAt"/>).</summary>
    private readonly record struct TurnAboutSite
    {
        /// <summary>The taxiway edge whose centreline the jog is measured against and whose bearing the reversal rolls out on.</summary>
        public required GroundEdge Edge { get; init; }

        /// <summary>The end node of <see cref="Edge"/> the reversal rolls out facing.</summary>
        public required int ReturnNodeId { get; init; }

        /// <summary>The pose the turn about starts from.</summary>
        public required TurnAboutPose Pose { get; init; }

        /// <summary>
        /// The centrelines and corner fillets a turn about at a junction node must keep its jog and reversal near
        /// (<see cref="JunctionPavement"/>, <see cref="ArcsStayOnPavement"/>); null inside an edge, where the edge-end clearance
        /// has already placed the turn on the edge.
        /// </summary>
        public required List<(LatLon A, LatLon B)>? Pavement { get; init; }

        /// <summary>Whether the reversal may be re-aimed past the bend (<see cref="ReAimPastTheBend"/>): only inside the occupied edge.</summary>
        public required bool MayReAim { get; init; }

        /// <summary>
        /// Whether the turn about turns the other way from the one the tie-break chose (<see cref="ShouldReverseAgainstShortWay"/>):
        /// an aircraft at rest whose own way would pass a runway's hold line (<see cref="SolveTurnAboutFromRest"/>).
        /// </summary>
        public required bool Mirror { get; init; }
    }

    /// <summary>Where a turn about's reversal starts and how it turns.</summary>
    private readonly record struct TurnAboutStart
    {
        /// <summary>The taxiway edge the turn about is made on.</summary>
        public required GroundEdge Edge { get; init; }

        /// <summary>The end node of <see cref="Edge"/> the reversal rolls out facing.</summary>
        public required int ReturnNodeId { get; init; }

        /// <summary>The jog played before the reversal, or null for none.</summary>
        public required PathPrimitiveSlowTurn? Jog { get; init; }

        /// <summary>Where the reversal starts.</summary>
        public required LatLon From { get; init; }

        /// <summary>The heading (deg true) the reversal starts on.</summary>
        public required double FromHdgDeg { get; init; }

        /// <summary>The reversal's turning radius (ft), the tight-turn floor for the category.</summary>
        public required double RadiusFt { get; init; }

        /// <summary>Whether the reversal turns right.</summary>
        public required bool RightTurn { get; init; }

        /// <summary>Whether the tie-break swept the reversal against its short way.</summary>
        public required bool ReversalFlip { get; init; }
    }

    /// <summary>
    /// Solve a reversal on a taxiway as a turn about that stays inside the taxiway: both arcs at the type's turn-about radius
    /// (<see cref="TurnAboutFit"/>) and played at <see cref="CategoryPerformance.TurnAboutSpeedKts"/> on it,
    /// a jog against the reversal's sense (<see cref="PathPrimitiveBuilder.TurnAboutJogDeg"/>) that puts the reversal's
    /// turning circle on the centreline, then the reversal itself, in the direction the tie-break chose
    /// (<see cref="ShouldReverseAgainstShortWay"/>), rolled out on the edge's own bearing back toward the node the route
    /// reverses to (<see cref="BuildRolledOutTurnAbout"/>). A half turn begun on the centreline ends a whole diameter off it —
    /// at the comfortable radius a C172 swung 30 ft off a 25 ft-wide taxiway — where this one spans about one radius either
    /// side of it and ends a radius off it, parallel. A helicopter takes no jog: the reversal arc alone, which ends a
    /// diameter off.
    ///
    /// <para>
    /// When the route bends at the first node a turning diameter from the jog's exit (<see cref="FindAimNode"/>) against the
    /// reversal's sense, and cutting straight onto the leg out of that bend keeps the main gear on the taxiways' pavement,
    /// the reversal is aimed past the bend instead, with no jog (<see cref="ReAimPastTheBend"/>).
    /// </para>
    ///
    /// <para>
    /// Null when the aircraft is not standing inside a taxiway edge it reverses over, no route node lies a turning diameter
    /// from the jog's exit, or the reversal from the jog's exit has no tangent through that node
    /// (<see cref="ReversalReachesAimNode"/>). Reads navigator state; changes none.
    /// </para>
    ///
    /// <para>
    /// Everything is judged at <paramref name="pose"/>: the aircraft's own, or the pose a rolling aircraft's brake leg ends at
    /// (<see cref="PlanRollingTurnAbout"/>) — the edge it stands inside and its clearance from the edge's ends, the jog, and
    /// the aim node a turning diameter from the jog's exit.
    /// </para>
    /// </summary>
    private TaxiwayTurnAboutPlan? SolveTaxiwayTurnAbout(TaxiRoute route, TaxiRouteSegment seg, PhaseContext ctx, TurnAboutPose pose, bool mirror)
    {
        double radiusFt = TurnAboutFitOf(ctx).RadiusFt;
        if (TurnAboutTaxiwayEdge(route, seg, ctx, radiusFt, pose.Position) is not { } edge)
        {
            return null;
        }

        var site = new TurnAboutSite
        {
            Edge = edge,
            ReturnNodeId = seg.ToNodeId,
            Pose = pose,
            Pavement = null,
            MayReAim = true,
            Mirror = mirror,
        };
        return SolveTurnAboutAt(route, seg, ctx, site);
    }

    /// <summary>
    /// The turn about of <see cref="SolveTaxiwayTurnAbout"/> solved at <paramref name="site"/>: the jog against the
    /// reversal's sense from the site's pose, measured against the site edge's centreline, then the reversal rolled out on
    /// that edge's bearing toward the site's return node, or re-aimed past the bend where the site allows it. Null when no
    /// route node lies a turning diameter from the jog's exit, the reversal has no tangent through it, or, at a junction, the
    /// jog or the reversal leaves the junction's pavement.
    /// </summary>
    private static TaxiwayTurnAboutPlan? SolveTurnAboutAt(TaxiRoute route, TaxiRouteSegment seg, PhaseContext ctx, TurnAboutSite site)
    {
        double radiusFt = TurnAboutFitOf(ctx).RadiusFt;
        GroundEdge edge = site.Edge;
        TurnAboutPose pose = site.Pose;
        double dthetaDeg = GeoMath.SignedBearingDifference(pose.HeadingDeg, seg.Edge.DepartureBearing);
        double nextTurnDeg = SignedTurnAfterEntry(route, seg);
        bool rightTurn = ReversalTurnsRight(route, seg, ctx, pose, radiusFt) != site.Mirror;
        bool reversalFlip = rightTurn != (dthetaDeg > 0);

        PathPrimitiveSlowTurn? jog =
            (ctx.Category == AircraftCategory.Helicopter) ? null : BuildTurnAboutJog(edge, ctx, pose, seg.FromNodeId, rightTurn);
        (LatLon reversalFrom, double reversalFromHdgDeg) = jog is null ? (pose.Position, pose.HeadingDeg) : PathPrimitiveBuilder.ExitPose(jog);
        var start = new TurnAboutStart
        {
            Edge = edge,
            ReturnNodeId = site.ReturnNodeId,
            Jog = jog,
            From = reversalFrom,
            FromHdgDeg = reversalFromHdgDeg,
            RadiusFt = radiusFt,
            RightTurn = rightTurn,
            ReversalFlip = reversalFlip,
        };
        if (
            (FindAimNode(route, ctx, route.CurrentSegmentIndex, reversalFrom, 2.0 * radiusFt) is not { } aimNode)
            || !ReversalReachesAimNode(ctx, start, seg.FromNodeId, new LatLon(aimNode.Lat, aimNode.Lon))
        )
        {
            return null;
        }

        if (site.MayReAim && (ReAimPastTheBend(route, ctx, edge, (aimNode.SegmentIndex, rightTurn), pose) is { } reAimed))
        {
            return new TaxiwayTurnAboutPlan
            {
                Edge = edge,
                Jog = null,
                Reversal = reAimed.Arc,
                AimSegmentIndex = reAimed.SegmentIndex,
                ReversalFlip = reversalFlip,
                RollsOutAlongEdge = false,
            };
        }

        TaxiwayTurnAboutPlan plan = BuildRolledOutTurnAbout(route, seg, ctx, start, nextTurnDeg);
        return ((site.Pavement is { } centrelines) && !ArcsStayOnPavement(ctx, plan, centrelines)) ? null : plan;
    }

    /// <summary>
    /// The taxiway edge a rolling aircraft turns about on (<see cref="PlanRollingTurnAbout"/>). On the route's first segment, a
    /// clearance issued while rolling, the edge the route reverses over whatever the aircraft's distance from its ends
    /// (<see cref="ReversalTaxiwayEdge"/>), so an aircraft within a turning radius of the edge's end still brakes first and
    /// its edge-end clearance is judged where the braking ends. Mid-route, that edge only when the aircraft stands more than
    /// a turning radius from both its ends (<see cref="TurnAboutTaxiwayEdge"/>). Null, leaving the comfortable-radius aims to
    /// run, otherwise: no turn-about taxiway edge reversed over, or a mid-route reversal at a junction, rounded at its corner
    /// speed.
    /// </summary>
    private GroundEdge? RollingTurnAboutEdge(TaxiRoute route, TaxiRouteSegment seg, PhaseContext ctx) =>
        (route.CurrentSegmentIndex == 0)
            ? ReversalTaxiwayEdge(route, seg, ctx, ctx.Aircraft.Position)
            : TurnAboutTaxiwayEdge(route, seg, ctx, TurnAboutFitOf(ctx).RadiusFt, ctx.Aircraft.Position);

    /// <summary>
    /// The turn about of a rolling aircraft on <paramref name="edge"/> (<see cref="RollingTurnAboutEdge"/>) and the brake leg
    /// ahead of it: braking along the edge, heading held straight, at each of <see cref="RollingTurnAboutBrakeRates"/> in turn
    /// to the pivot speed, with the turn about solved from the pose where that braking ends (<see cref="SolveTaxiwayTurnAbout"/>).
    /// When no rate leaves room before the node ahead, the aircraft turns about at that node or past it
    /// (<see cref="PlanTurnAboutAtNodeAhead"/>).
    ///
    /// <para>
    /// A rolling turn about never carries any part of the aircraft past a runway's hold line: each candidate, its brake leg's
    /// end and its jog, reversal and roll-out, must pass the hold-line footprint check (<see cref="RollingTurnAbout.Clears"/>).
    /// Once one has failed it, the firm rate is tried whatever the category (<see cref="ShortOfBarBrakeRates"/>), and neither
    /// the node ahead nor anything past it is tried.
    /// </para>
    ///
    /// <para>Null, leaving the aircraft to stop, hold and say unable (<see cref="HoldUnableToTurnAbout"/>), when no turn about solves.</para>
    /// </summary>
    private (TaxiwayTurnAboutPlan Plan, TurnAboutBrakeLeg? Brake)? PlanRollingTurnAbout(
        TaxiRoute route,
        TaxiRouteSegment seg,
        PhaseContext ctx,
        RollingTurnAbout rolling
    )
    {
        double forwardDeg = ForwardBearingDeg(rolling.Edge, ctx.Aircraft.TrueHeading.Degrees);
        double speedKts = ctx.Aircraft.IndicatedAirspeed;
        foreach (double rate in ShortOfBarBrakeRates(ctx.Category))
        {
            if (!MayBrakeAt(ctx, rolling, rate))
            {
                continue;
            }

            double brakeFt = BrakeToPivotFt(speedKts, rolling.PivotKts, rate);
            LatLon end = GeoMath.ProjectPoint(ctx.Aircraft.Position, new TrueHeading(forwardDeg), brakeFt / GeoMath.FeetPerNm);
            var brake = new TurnAboutBrakeLeg(end, forwardDeg, rolling.PivotKts, rate);
            if (
                (SolveTaxiwayTurnAbout(route, seg, ctx, new TurnAboutPose(end, forwardDeg), mirror: false) is { } plan)
                && rolling.Clears(seg, plan, brake)
            )
            {
                if (Log.IsEnabled(LogLevel.Debug))
                {
                    Log.NavRollingAtKtIntoA(ctx.Aircraft.Callsign, speedKts, rolling.Edge.TaxiwayName, brakeFt, rate, rolling.PivotKts);
                }
                return (plan, brake);
            }
        }

        if (rolling.FirstCrossing is { } crossing)
        {
            if (Log.IsEnabled(LogLevel.Debug))
            {
                Log.NavRollingAtKtNoRoom(ctx.Aircraft.Callsign, speedKts, rolling.PivotKts, AircraftBody.Describe(crossing.Part), crossing.Runway.Id);
            }
            return null;
        }

        return PlanTurnAboutAtNodeAhead(route, seg, ctx, rolling);
    }

    /// <summary>
    /// The brake rates (kts/s) a rolling turn about may try, gentlest first: the taxi rate, then the firm rate
    /// (<see cref="CategoryPerformance.ExpediteExitDecelRate"/>). Every category but a jet tries both
    /// (<see cref="RollingTurnAboutBrakeRates"/>); a jet brakes firmly for a turn about only to keep every part short of a
    /// runway's hold line (<see cref="MayBrakeAt"/>).
    /// </summary>
    private static double[] ShortOfBarBrakeRates(AircraftCategory category) =>
        [CategoryPerformance.TaxiDecelRate(category), CategoryPerformance.ExpediteExitDecelRate(category)];

    /// <summary>
    /// Whether a rolling turn about may brake at <paramref name="rate"/>: one of <see cref="RollingTurnAboutBrakeRates"/>, or
    /// any rate once a gentler candidate has passed a runway's hold line (<see cref="RollingTurnAbout.FirstCrossing"/>).
    /// </summary>
    private static bool MayBrakeAt(PhaseContext ctx, RollingTurnAbout rolling, double rate)
    {
        bool isFirm = rate > CategoryPerformance.TaxiDecelRate(ctx.Category);
        // More than one routine rate means the category may brake firmly for any turn about (every category but a jet).
        bool firmAllowed = (rolling.FirstCrossing is not null) || (RollingTurnAboutBrakeRates(ctx.Category).Length > 1);
        return !isFirm || firmAllowed;
    }

    /// <summary>How far (ft) <paramref name="node"/> lies ahead of the aircraft along <paramref name="forwardDeg"/>.</summary>
    private static double ToNodeAheadFt(PhaseContext ctx, GroundNode node, double forwardDeg) =>
        GeoMath.AlongTrackDistanceNm(node.Position, ctx.Aircraft.Position, new TrueHeading(forwardDeg)) * GeoMath.FeetPerNm;

    /// <summary>
    /// The brake rates (kts/s) a rolling turn about tries, gentlest first: the taxi rate
    /// (<see cref="CategoryPerformance.TaxiDecelRate"/>), then, for every category but a jet, the firm rate
    /// (<see cref="CategoryPerformance.ExpediteExitDecelRate"/>). A jet never brakes firmly for a routine turn about.
    /// </summary>
    private static double[] RollingTurnAboutBrakeRates(AircraftCategory category) =>
        (category == AircraftCategory.Jet)
            ? [CategoryPerformance.TaxiDecelRate(category)]
            : [CategoryPerformance.TaxiDecelRate(category), CategoryPerformance.ExpediteExitDecelRate(category)];

    /// <summary>
    /// The turn about of a rolling aircraft with no room to brake to its pivot speed and turn about before the node ahead at
    /// any of <see cref="RollingTurnAboutBrakeRates"/>: it rolls on along the occupied edge, braking to arrive at that node at
    /// its pivot speed (at the gentlest rate that does), and turns about at the node on its own tight radius, its jog and
    /// reversal on the junction's pavement (<see cref="ArcsStayOnPavement"/>), back through the node onto the reversed route.
    /// Every turn about tried here must keep every part short of every runway's hold line too (<see cref="RollingTurnAbout.Clears"/>).
    ///
    /// <para>
    /// When no rate reaches the pivot speed by the node, it rolls on past the node onto the edge's straight continuation and
    /// turns about inside that (<see cref="PlanTurnAboutOnContinuation"/>), and with no room there it has none: it never turns
    /// about at a node it has overrun, which would slide it back to the node. When the turn about at the node leaves the
    /// junction's pavement, its corner fillets counted (<see cref="JunctionPavement"/>), it tries the continuation too, and
    /// with no room there it has none: it never turns about off the pavement. Null when none of these solves.
    /// </para>
    /// </summary>
    private static (TaxiwayTurnAboutPlan Plan, TurnAboutBrakeLeg? Brake)? PlanTurnAboutAtNodeAhead(
        TaxiRoute route,
        TaxiRouteSegment seg,
        PhaseContext ctx,
        RollingTurnAbout rolling
    )
    {
        GroundEdge edge = rolling.Edge;
        double pivotKts = rolling.PivotKts;
        double forwardDeg = ForwardBearingDeg(edge, ctx.Aircraft.TrueHeading.Degrees);
        GroundNode nodeAhead = NodeAhead(edge, forwardDeg);
        double speedKts = ctx.Aircraft.IndicatedAirspeed;
        double toNodeFt = ToNodeAheadFt(ctx, nodeAhead, forwardDeg);
        double[] stopsByTheNode = [.. RollingTurnAboutBrakeRates(ctx.Category).Where(r => BrakeToPivotFt(speedKts, pivotKts, r) <= toNodeFt)];
        if (stopsByTheNode.Length == 0)
        {
            return PlanTurnAboutOnContinuation(route, seg, ctx, (edge, nodeAhead), rolling);
        }

        double rate = stopsByTheNode[0];
        var atNode = new TurnAboutSite
        {
            Edge = edge,
            ReturnNodeId = seg.ToNodeId,
            Pose = new TurnAboutPose(nodeAhead.Position, forwardDeg),
            Pavement = JunctionPavement(nodeAhead),
            MayReAim = false,
            Mirror = false,
        };
        var brake = new TurnAboutBrakeLeg(nodeAhead.Position, forwardDeg, pivotKts, rate);
        if ((SolveTurnAboutAt(route, seg, ctx, atNode) is { } plan) && rolling.Clears(seg, plan, brake))
        {
            Log.NavRollingAtKtFtShort(ctx.Aircraft.Callsign, speedKts, toNodeFt, nodeAhead.Id, rate);
            return (plan, brake);
        }

        if (PlanTurnAboutOnContinuation(route, seg, ctx, (edge, nodeAhead), rolling) is { } onContinuation)
        {
            return onContinuation;
        }

        Log.NavNoRoomToTurnAbout(ctx.Aircraft.Callsign, nodeAhead.Id, edge.TaxiwayName);
        return null;
    }

    /// <summary>
    /// The turn about of a rolling aircraft that cannot reach its pivot speed by the node ahead, or whose node pose there
    /// leaves the junction's pavement (<see cref="PlanTurnAboutAtNodeAhead"/>): it rolls on past the node onto the straight
    /// edge continuing the occupied one (a turn-about taxiway within <see cref="ContinuationMaxBendDeg"/> of its bearing),
    /// braking at the gentlest of <see cref="RollingTurnAboutBrakeRates"/> whose braking still ends inside that edge (its
    /// chord on the pavement, below), and
    /// turns about inside it two turning radii past the node, or where its braking ends when that is further, rolling out
    /// facing back through the node. The brake leg's chord, from the aircraft to where its braking ends, must stay on the
    /// junction's pavement as a turn about at the node must (<see cref="ChordStaysOnPavement"/>), checked for each rate in
    /// turn: the gentlest rate whose braking ends inside the edge with its chord on the pavement wins. When that turn about
    /// would carry a part past a runway's hold line (<see cref="RollingTurnAbout.Clears"/>), the next rate is tried, the firm
    /// rate whatever the category (<see cref="MayBrakeAt"/>). Null when no such edge continues the occupied one, no rate's
    /// braking ends inside it with its chord on the pavement, the turn about does not solve there, or none keeps every part
    /// short of the hold lines.
    /// </summary>
    private static (TaxiwayTurnAboutPlan Plan, TurnAboutBrakeLeg? Brake)? PlanTurnAboutOnContinuation(
        TaxiRoute route,
        TaxiRouteSegment seg,
        PhaseContext ctx,
        (GroundEdge Occupied, GroundNode NodeAhead) junction,
        RollingTurnAbout rolling
    )
    {
        (GroundEdge occupied, GroundNode nodeAhead) = junction;
        double forwardDeg = ForwardBearingDeg(occupied, ctx.Aircraft.TrueHeading.Degrees);
        if (TurnAboutContinuation(ctx, junction, forwardDeg) is not { } next)
        {
            return null;
        }

        double nextDeg = GeoMath.BearingTo(nodeAhead.Position, next.OtherNode(nodeAhead).Position);
        double radiusFt = TurnAboutFitOf(ctx).RadiusFt;
        double toNodeFt = ToNodeAheadFt(ctx, nodeAhead, forwardDeg);
        double nextFt = next.DistanceNm * GeoMath.FeetPerNm;
        double PastNodeFt(double rate) => Math.Max(2.0 * radiusFt, BrakeToPivotFt(ctx.Aircraft.IndicatedAirspeed, rolling.PivotKts, rate) - toNodeFt);
        LatLon EndOf(double rate) => GeoMath.ProjectPoint(nodeAhead.Position, new TrueHeading(nextDeg), PastNodeFt(rate) / GeoMath.FeetPerNm);
        foreach (double rate in ShortOfBarBrakeRates(ctx.Category))
        {
            if (!MayBrakeAt(ctx, rolling, rate) || ((PastNodeFt(rate) + radiusFt) >= nextFt) || !ChordStaysOnPavement(ctx, nodeAhead, EndOf(rate)))
            {
                continue;
            }

            LatLon end = EndOf(rate);
            double chordDeg = GeoMath.BearingTo(ctx.Aircraft.Position, end);
            var site = new TurnAboutSite
            {
                Edge = next,
                ReturnNodeId = nodeAhead.Id,
                Pose = new TurnAboutPose(end, chordDeg),
                Pavement = null,
                MayReAim = false,
                Mirror = false,
            };
            if (SolveTurnAboutAt(route, seg, ctx, site) is not { } plan)
            {
                continue;
            }

            var brake = new TurnAboutBrakeLeg(end, chordDeg, rolling.PivotKts, rate);
            if (!rolling.Clears(seg, plan, brake))
            {
                continue;
            }

            if (Log.IsEnabled(LogLevel.Debug))
            {
                Log.NavNoTurnAboutAtNode(
                    ctx.Aircraft.Callsign,
                    nodeAhead.Id,
                    PastNodeFt(rate),
                    next.TaxiwayName,
                    next.Nodes[0].Id,
                    next.Nodes[1].Id,
                    rate
                );
            }
            return (plan, brake);
        }

        return null;
    }

    /// <summary>
    /// The straight edge continuing <paramref name="junction"/>'s occupied edge past its node ahead that a rolling turn about
    /// may roll on to (<see cref="PlanTurnAboutOnContinuation"/>): the turn-about taxiway (<see cref="IsTurnAboutTaxiway"/>) at
    /// that node, other than the occupied edge, nearest <paramref name="forwardDeg"/>, when it lies within
    /// <see cref="ContinuationMaxBendDeg"/> of it; null otherwise.
    /// </summary>
    private static GroundEdge? TurnAboutContinuation(PhaseContext ctx, (GroundEdge Occupied, GroundNode NodeAhead) junction, double forwardDeg)
    {
        (GroundEdge occupied, GroundNode nodeAhead) = junction;
        if (ctx.GroundLayout is not { } layout)
        {
            return null;
        }

        GroundEdge? next = nodeAhead
            .Edges.OfType<GroundEdge>()
            .Where(e => !ReferenceEquals(e, occupied) && IsTurnAboutTaxiway(e, layout))
            .MinBy(e => BendDeg(nodeAhead, e, forwardDeg));
        return ((next is not null) && (BendDeg(nodeAhead, next, forwardDeg) <= ContinuationMaxBendDeg)) ? next : null;
    }

    /// <summary>
    /// Whether the brake leg's chord from the aircraft to <paramref name="end"/>, on the straight edge beyond
    /// <paramref name="nodeAhead"/>, stays on that junction's pavement (<see cref="ChordStaysOnJunctionPavement"/>) within
    /// <see cref="JunctionPavementBoundFt"/>, the samples at a node with no fillet judged from one turn-about radius past the
    /// aircraft; logged when it does not.
    /// </summary>
    private static bool ChordStaysOnPavement(PhaseContext ctx, GroundNode nodeAhead, LatLon end)
    {
        double boundFt = JunctionPavementBoundFt(ctx);
        if (ChordStaysOnJunctionPavement(nodeAhead, ctx.Aircraft.Position, end, boundFt, TurnAboutFitOf(ctx).RadiusFt))
        {
            return true;
        }

        if (Log.IsEnabled(LogLevel.Debug))
        {
            Log.NavNoTurnAboutPastNode(
                ctx.Aircraft.Callsign,
                nodeAhead.Id,
                boundFt,
                JunctionPavement(nodeAhead).Min(l => GeoMath.DistanceToSegmentFt(ctx.Aircraft.Position, l.A, l.B))
            );
        }
        return false;
    }

    /// <summary>
    /// A rolling aircraft with no room to turn about on <paramref name="edge"/> (<see cref="PlanRollingTurnAbout"/> found none):
    /// it brakes to a stop straight ahead along the edge and holds there (<see cref="_turnAboutHold"/>), and says the turn-about
    /// refusal once (<see cref="SayUnableToTurnAbout"/>). It brakes at the taxi rate when that stops it short of the node ahead
    /// with its nose and wingtips short of every runway's hold line (<see cref="ProjectTurnAboutStop"/>; the tail
    /// trails). Otherwise it brakes at the firm rate, except a jet whose taxi-rate stop past the node, its nose and wingtips
    /// short of the hold lines, ends on the straight edge beyond, on its pavement (<see cref="TaxiRateStopStaysOnTheContinuation"/>),
    /// which keeps its taxi rate and stops past the node: a jet brakes firmly only to stop short of a hold line or where its
    /// stop straight ahead would not end on that edge. A firm stop that still carries a part past a hold line is logged as an
    /// overrun. The unable names a runway only when that runway's hold line governs the stop: the taxi-rate stop would carry a
    /// part past it, or a turn about from where the stop ends would (<see cref="HoldingShortOf"/>); never after an overrun.
    /// Logged as a warning.
    /// </summary>
    private void HoldUnableToTurnAbout(TaxiRoute route, TaxiRouteSegment seg, PhaseContext ctx, RollingTurnAbout rolling)
    {
        GroundEdge edge = rolling.Edge;
        double forwardDeg = ForwardBearingDeg(edge, ctx.Aircraft.TrueHeading.Degrees);
        GroundNode nodeAhead = NodeAhead(edge, forwardDeg);
        double roomFt = ToNodeAheadFt(ctx, nodeAhead, forwardDeg);
        bool TaxiStopFits(double taxiStopFt) =>
            ((ctx.Category == AircraftCategory.Jet) && TaxiRateStopStaysOnTheContinuation(ctx, (edge, nodeAhead), forwardDeg, taxiStopFt))
            || (taxiStopFt <= roomFt);
        TurnAboutStop stop = ProjectTurnAboutStop(ctx, rolling.Footprint, forwardDeg, TaxiStopFits);
        HoldLineCrossing? governing =
            (stop.Overrun is null) ? HoldingShortOf(route, seg, ctx, rolling, (stop.Point, forwardDeg), stop.TaxiStopCrossing) : null;
        string? runway = (governing is { } bar) ? RunwayNamed(ctx, bar.Runway) : null;
        _turnAboutHold = new TurnAboutHold(stop.Point, forwardDeg, stop.Rate, edge.TaxiwayName, runway, UnableSaid: false);
        Log.NavNoRoomToTurnAbout2(
            ctx.Aircraft.Callsign,
            edge.TaxiwayName,
            ctx.Aircraft.IndicatedAirspeed,
            stop.DistanceFt,
            stop.Rate,
            roomFt,
            nodeAhead.Id,
            runway ?? "none"
        );
        LogOverrun(ctx, stop);
    }

    /// <summary>
    /// The stop an aircraft with no room to turn about makes straight ahead on <see cref="TurnAboutStop.Point"/>'s bearing
    /// (<see cref="ProjectTurnAboutStop"/>).
    /// </summary>
    /// <param name="Point">Where it comes to rest.</param>
    /// <param name="DistanceFt">How far (ft) ahead of where it stands that is.</param>
    /// <param name="Rate">The brake rate (kts/s): the taxi rate, or the firm rate when the taxi-rate stop does not do.</param>
    /// <param name="TaxiStopCrossing">The first leading part past a runway's hold line where the taxi-rate stop ends; null when none.</param>
    /// <param name="Overrun">
    /// The first leading part past a runway's hold line where a firm stop still ends; null when none, or at the taxi rate.
    /// </param>
    private readonly record struct TurnAboutStop(
        LatLon Point,
        double DistanceFt,
        double Rate,
        HoldLineCrossing? TaxiStopCrossing,
        HoldLineCrossing? Overrun
    );

    /// <summary>
    /// Where an aircraft with no room to turn about stops, braking straight ahead on <paramref name="forwardDeg"/> from its
    /// speed to rest (<see cref="BrakeToPivotFt"/>), shared by the rolling stop (<see cref="HoldUnableToTurnAbout"/>) and the
    /// one from rest (<see cref="HoldUnableFromRest"/>): at the taxi rate when that stop keeps its nose and wingtips short of
    /// every runway's hold line in <paramref name="footprint"/> (the tail trails) and <paramref name="taxiStopFits"/> its
    /// distance, else at the firm rate (<see cref="CategoryPerformance.ExpediteExitDecelRate"/>), whose stop is an overrun
    /// when a leading part still ends past a hold line.
    /// </summary>
    private static TurnAboutStop ProjectTurnAboutStop(
        PhaseContext ctx,
        HoldLineFootprint? footprint,
        double forwardDeg,
        Func<double, bool> taxiStopFits
    )
    {
        LatLon from = ctx.Aircraft.Position;
        double speedKts = ctx.Aircraft.IndicatedAirspeed;
        double taxiRate = CategoryPerformance.TaxiDecelRate(ctx.Category);
        double taxiStopFt = BrakeToPivotFt(speedKts, 0.0, taxiRate);
        HoldLineCrossing? taxiStopCrossing = LeadingPartsCrossing(footprint, from, forwardDeg, taxiStopFt);
        bool fits = taxiStopFits(taxiStopFt);
        bool taxiRateStops = (taxiStopCrossing is null) && fits;
        double rate = taxiRateStops ? taxiRate : CategoryPerformance.ExpediteExitDecelRate(ctx.Category);
        double stopFt = BrakeToPivotFt(speedKts, 0.0, rate);
        LatLon stopPoint = GeoMath.ProjectPoint(from, new TrueHeading(forwardDeg), stopFt / GeoMath.FeetPerNm);
        HoldLineCrossing? overrun = taxiRateStops ? null : LeadingPartsCrossing(footprint, from, forwardDeg, stopFt);
        return new TurnAboutStop(stopPoint, stopFt, rate, taxiStopCrossing, overrun);
    }

    /// <summary>
    /// The first part of the aircraft past a runway's hold line in <paramref name="footprint"/> when it stops
    /// <paramref name="stopFt"/> straight ahead of <paramref name="from"/> on <paramref name="bearingDeg"/>, its nose and
    /// wingtips judged where it stops (the tail trails); null when none is, or with no footprint.
    /// </summary>
    private static HoldLineCrossing? LeadingPartsCrossing(HoldLineFootprint? footprint, LatLon from, double bearingDeg, double stopFt)
    {
        LatLon stop = GeoMath.ProjectPoint(from, new TrueHeading(bearingDeg), stopFt / GeoMath.FeetPerNm);
        return footprint?.FirstCrossing(stop, bearingDeg, AircraftBody.LeadingParts);
    }

    /// <summary>Logs <paramref name="stop"/>'s overrun, when it has one, as a warning.</summary>
    private static void LogOverrun(PhaseContext ctx, TurnAboutStop stop)
    {
        if (stop.Overrun is { } past)
        {
            Log.NavOverrunEvenAtTheFirm(ctx.Aircraft.Callsign, AircraftBody.Describe(past.Part), past.Runway.Id);
        }
    }

    /// <summary>
    /// The runway hold line a rolling aircraft's stop with no room to turn about holds short of (<see cref="HoldUnableToTurnAbout"/>):
    /// the one its taxi-rate stop would carry a part past (<paramref name="taxiStopCrossing"/>), else the one a turn about solved
    /// from where it stops (<paramref name="stop"/>) would; null when neither line governs the stop, so a line that refused
    /// only a candidate further on is not named.
    /// </summary>
    private HoldLineCrossing? HoldingShortOf(
        TaxiRoute route,
        TaxiRouteSegment seg,
        PhaseContext ctx,
        RollingTurnAbout rolling,
        (LatLon Point, double BearingDeg) stop,
        HoldLineCrossing? taxiStopCrossing
    )
    {
        if (taxiStopCrossing is not null)
        {
            return taxiStopCrossing;
        }

        return (SolveTaxiwayTurnAbout(route, seg, ctx, new TurnAboutPose(stop.Point, stop.BearingDeg), mirror: false) is { } plan)
            ? rolling.TurnAboutCrossing(seg, plan)
            : null;
    }

    /// <summary>
    /// An aircraft at rest, or still creeping at up to its pivot speed (<see cref="IsAtPivotSpeed"/>), whose turn about, or
    /// entry arc, would carry <paramref name="crossing"/>'s part past a runway's hold line: it brakes to a stop straight ahead
    /// on its own heading and holds there (<see cref="_turnAboutHold"/>), and says the turn-about refusal once
    /// (<see cref="SayUnableToTurnAbout"/>), naming the taxiway it stands on (<see cref="TaxiwayStoodOn"/>), if any. The stop
    /// is judged where it ends, as the rolling one is (<see cref="ProjectTurnAboutStop"/>): at the taxi rate when its nose and
    /// wingtips end short of every hold line in <paramref name="footprint"/>, else at the firm rate. The unable names the
    /// runway whose line the taxi-rate stop would pass, else <paramref name="crossing"/>'s; none after an overrun, which holds
    /// short of no runway. Logged as a warning.
    /// </summary>
    private void HoldUnableFromRest(PhaseContext ctx, HoldLineFootprint footprint, HoldLineCrossing crossing)
    {
        string? taxiway = TaxiwayStoodOn(ctx);
        double headingDeg = ctx.Aircraft.TrueHeading.Degrees;
        TurnAboutStop stop = ProjectTurnAboutStop(ctx, footprint, headingDeg, static _ => true);
        RunwayInfo? governing = (stop.Overrun is null) ? (stop.TaxiStopCrossing ?? crossing).Runway : null;
        string? runway = (governing is not null) ? RunwayNamed(ctx, governing) : null;
        _turnAboutHold = new TurnAboutHold(stop.Point, headingDeg, stop.Rate, taxiway, runway, UnableSaid: false);
        Log.NavFromRestWouldPassRunway2(
            ctx.Aircraft.Callsign,
            AircraftBody.Describe(crossing.Part),
            RunwayNamed(ctx, crossing.Runway),
            taxiway ?? "no taxiway",
            stop.DistanceFt,
            stop.Rate,
            runway ?? "none"
        );
        LogOverrun(ctx, stop);
    }

    /// <summary>
    /// A turn about's jog has finished: engage the reversal parked behind it (<see cref="_pendingTurnAboutArc"/>), which
    /// starts on the jog's exit tangent, and report the jog's arrival as internal, as the entry-alignment swap does. False,
    /// changing nothing, when no reversal is parked.
    /// </summary>
    private bool TryEngagePendingTurnAbout(PhaseContext ctx)
    {
        if (_pendingTurnAboutArc is not { } reversal)
        {
            return false;
        }

        _pendingTurnAboutArc = null;
        _turnAboutReversalPlaying = true;
        _currentPrimitive = reversal;
        BeginPrimitive(reversal);
        PrevDistToTarget = double.MaxValue;
        Log.NavTurnAboutJogCompleteEngaging(ctx.Aircraft.Callsign, reversal.SweepDeg);
        return true;
    }

    /// <summary>
    /// One tick of a rolling aircraft's brake leg before its turn about (<see cref="_turnAboutBrake"/>): the heading held
    /// straight on the leg's bearing, the speed on the braking curve at the leg's rate that reaches the pivot speed at its end
    /// point, read where this tick's travel leaves the aircraft, never above the speed it has and never below the pivot speed.
    /// Once the aircraft is at its pivot speed (plus <see cref="TurnSpeedOvershootKts"/>) at the end point, or past it, the
    /// leg ends and the turn about already current plays from this same tick.
    /// </summary>
    private NavigatorResult TickTurnAboutBrake(PhaseContext ctx, TurnAboutBrakeLeg brake)
    {
        ResetDiagCaps();
        var bearing = new TrueHeading(brake.BearingDeg);
        double toEndFt = GeoMath.AlongTrackDistanceNm(brake.EndPoint, ctx.Aircraft.Position, bearing) * GeoMath.FeetPerNm;
        double speedKts = ctx.Aircraft.IndicatedAirspeed;
        double thisTickFt = speedKts * GroundStopBraking.FeetPerSecondPerKt * ctx.DeltaSeconds;
        if ((speedKts <= (brake.PivotKts + TurnSpeedOvershootKts)) && (toEndFt <= Math.Max(BrakeEndToleranceFt, thisTickFt)))
        {
            _turnAboutBrake = null;
            Log.NavBrakeLegDoneAtKt(ctx.Aircraft.Callsign, speedKts, toEndFt);
            return _currentPrimitive is PathPrimitiveSlowTurn arc ? TickSlowTurn(ctx, arc) : NavigatorResult.Navigating;
        }

        double toCurveEndNm = Math.Max(0.0, toEndFt - thisTickFt) / GeoMath.FeetPerNm;
        double curveKts = Math.Sqrt((brake.PivotKts * brake.PivotKts) + (2.0 * brake.DecelRateKts * toCurveEndNm * 3600.0));
        double targetKts = Math.Max(brake.PivotKts, Math.Min(curveKts, speedKts));
        ctx.Targets.TargetTrueHeading = bearing;
        PublishSpeed(ctx, targetKts);
        ctx.Targets.DesiredDecelRate = brake.DecelRateKts;
        double distToNodeNm = GeoMath.DistanceNm(ctx.Aircraft.Position, new LatLon(TargetLat, TargetLon));
        UpdateDiag(ctx, distToNodeNm, brake.BearingDeg, targetKts, onArc: false);
        return NavigatorResult.Navigating;
    }

    /// <summary>
    /// Says the turn-about refusal of <see cref="_turnAboutHold"/> (<see cref="SayUnableToTurnAbout"/>) when it has not been
    /// said yet, and marks it said: the first tick of the stop says it, and so does a hold that takes the aircraft over before
    /// that tick (<see cref="TaxiingPhase"/>'s hold at the route's start node), which would otherwise drop it.
    /// </summary>
    internal void SayPendingTurnAboutUnable(PhaseContext ctx)
    {
        if (_turnAboutHold is not { UnableSaid: false } hold)
        {
            return;
        }

        SayUnableToTurnAbout(ctx, hold);
        _turnAboutHold = hold with { UnableSaid = true };
    }

    /// <summary>
    /// One tick of an aircraft's stop when it has no room to turn about, rolling or at rest (<see cref="_turnAboutHold"/>): the heading held
    /// straight on the stop's bearing, the speed on the braking curve at the stop's rate that reaches zero at its stop point,
    /// read where this tick's travel leaves the aircraft, never above the speed it has. Once stopped it stays stopped: the
    /// stop never ends, and no node is ever reported reached, until a new clearance replaces the route. The first tick says
    /// unable (<see cref="SayUnableToTurnAbout"/>), once.
    /// </summary>
    private NavigatorResult TickTurnAboutHold(PhaseContext ctx, TurnAboutHold hold)
    {
        ResetDiagCaps();
        SayPendingTurnAboutUnable(ctx);
        var bearing = new TrueHeading(hold.BearingDeg);
        double toStopFt = GeoMath.AlongTrackDistanceNm(hold.StopPoint, ctx.Aircraft.Position, bearing) * GeoMath.FeetPerNm;
        double speedKts = ctx.Aircraft.IndicatedAirspeed;
        double thisTickFt = speedKts * GroundStopBraking.FeetPerSecondPerKt * ctx.DeltaSeconds;
        double toCurveEndNm = Math.Max(0.0, toStopFt - thisTickFt) / GeoMath.FeetPerNm;
        double targetKts = Math.Min(speedKts, Math.Sqrt(2.0 * hold.DecelRateKts * toCurveEndNm * 3600.0));
        ctx.Targets.TargetTrueHeading = bearing;
        PublishSpeed(ctx, targetKts);
        ctx.Targets.DesiredDecelRate = hold.DecelRateKts;
        UpdateDiag(ctx, Math.Max(0.0, toStopFt) / GeoMath.FeetPerNm, hold.BearingDeg, targetKts, onArc: false);
        return NavigatorResult.Navigating;
    }

    /// <summary>
    /// Lay the straight after a turn-about reversal that rolled out on its edge's bearing
    /// (<see cref="_turnAboutReversalOnEdgeBearing"/>). When the straight ends in a stop, it is laid on the centreline
    /// through the stop, from abeam the aircraft (<see cref="LayStraightSquareToStop"/>), so the aircraft stops on the
    /// centreline square to the bar. Otherwise, when the plan holds the roll-out bearing
    /// (<see cref="_turnAboutRollsOutAlongEdge"/>), it is laid along that bearing from the aircraft to abeam the segment's
    /// to-node: the reversal ends off the centreline on the side the route turns to at the node
    /// (<see cref="HoldsRollOutBearing"/>), so the aircraft holds its heading into that turn. Returns false, changing
    /// nothing, when <paramref name="completed"/> was no such reversal; returns false with the flags cleared, leaving the
    /// line re-centred as after any other reversal, when the plan does not hold the bearing or the node or the stop is not
    /// ahead of the aircraft.
    /// </summary>
    private bool TryLayTurnAboutRollOutLine(PhaseContext ctx, PathPrimitive? completed)
    {
        if (!_turnAboutReversalOnEdgeBearing || (completed is not PathPrimitiveSlowTurn reversal))
        {
            return false;
        }

        bool holdsBearing = _turnAboutRollsOutAlongEdge;
        _turnAboutReversalOnEdgeBearing = false;
        _turnAboutRollsOutAlongEdge = false;
        LatLon from = ctx.Aircraft.Position;
        var bearing = new TrueHeading(reversal.ExitTangentBearingDeg);
        if (_currentNodeRequiredSpeed <= 0.0)
        {
            TrueHeading centreline = (_currentPrimitive is PathPrimitiveStraight edgeLine) ? new TrueHeading(edgeLine.BearingDeg) : bearing;
            Log.NavTurnAboutRolledOutToward(ctx.Aircraft.Callsign, TargetNodeId, centreline.Degrees, bearing.Degrees);
            return LayStraightSquareToStop(new LatLon(TargetLat, TargetLon), from, centreline);
        }

        if (!holdsBearing)
        {
            return false;
        }

        double aheadNm = GeoMath.AlongTrackDistanceNm(new LatLon(TargetLat, TargetLon), from, bearing);
        if (aheadNm <= 0.0)
        {
            Log.NavTurnAboutRolledOutPast(ctx.Aircraft.Callsign, TargetNodeId, bearing.Degrees);
            return false;
        }

        LatLon abeam = GeoMath.ProjectPoint(from, bearing, aheadNm);
        _turnAboutRollOutOffsetFt = GeoMath.DistanceNm(abeam, new LatLon(TargetLat, TargetLon)) * GeoMath.FeetPerNm;
        _segmentFromLat = from.Lat;
        _segmentFromLon = from.Lon;
        TargetLat = abeam.Lat;
        TargetLon = abeam.Lon;
        if (Log.IsEnabled(LogLevel.Debug))
        {
            Log.NavTurnAboutRolledOutOn(ctx.Aircraft.Callsign, bearing.Degrees, aheadNm * GeoMath.FeetPerNm, TargetNodeId, _turnAboutRollOutOffsetFt);
        }
        return true;
    }
}

internal static partial class GroundNavigatorTurnAboutLog
{
    [LoggerMessage(
        Level = LogLevel.Debug,
        Message = "[Nav] {Callsign}: from rest, {Part} would pass runway {Runway} hold line turning about {Sense}; the other way {Other}"
    )]
    internal static partial void NavFromRestWouldPassRunway(
        this ILogger logger,
        string callsign,
        string part,
        RunwayIdentifier runway,
        string sense,
        string other
    );

    [LoggerMessage(
        Level = LogLevel.Debug,
        Message = "[Nav] {Callsign}: turn about on {Taxiway} edge {A}-{B}: r={R:F0}ft at {Speed:F2}kt, "
            + "jog {Jog:F0}° then reversal {Sweep:F0}° {Sense} "
            + "({Aim}, aimed at segment {AimSegment}'s node, holding the edge's bearing after it: {AlongEdge})"
    )]
    internal static partial void NavTurnAboutOnEdgeR(
        this ILogger logger,
        string callsign,
        string taxiway,
        int a,
        int b,
        double r,
        double speed,
        double jog,
        double sweep,
        string sense,
        string aim,
        int aimSegment,
        bool alongEdge
    );

    [LoggerMessage(
        Level = LogLevel.Debug,
        Message = "[Nav] {Callsign}: rolling at {Speed:F1} kt into a turn about on {Taxiway}; "
            + "brakes {Brake:F0} ft at {Rate:F1} kt/s to {Pivot:F2} kt first"
    )]
    internal static partial void NavRollingAtKtIntoA(
        this ILogger logger,
        string callsign,
        double speed,
        string taxiway,
        double brake,
        double rate,
        double pivot
    );

    [LoggerMessage(
        Level = LogLevel.Debug,
        Message = "[Nav] {Callsign}: rolling at {Speed:F1} kt: no room to brake to {Pivot:F2} kt and turn about with its {Part} short of "
            + "runway {Runway} hold line"
    )]
    internal static partial void NavRollingAtKtNoRoom(
        this ILogger logger,
        string callsign,
        double speed,
        double pivot,
        string part,
        RunwayIdentifier runway
    );

    [LoggerMessage(
        Level = LogLevel.Debug,
        Message = "[Nav] {Callsign}: rolling at {Speed:F1} kt, {ToNode:F0} ft short of node {Node}: no room to turn about before it; "
            + "rolls on to it at {Rate:F1} kt/s and turns about there"
    )]
    internal static partial void NavRollingAtKtFtShort(this ILogger logger, string callsign, double speed, double toNode, int node, double rate);

    [LoggerMessage(
        Level = LogLevel.Debug,
        Message = "[Nav] {Callsign}: no room to turn about before node {Node} on {Taxiway}, at it on its pavement, or on a straight edge beyond it"
    )]
    internal static partial void NavNoRoomToTurnAbout(this ILogger logger, string callsign, int node, string taxiway);

    [LoggerMessage(
        Level = LogLevel.Debug,
        Message = "[Nav] {Callsign}: no turn about at node {Node}; rolls on {Past:F0} ft past it onto {Taxiway} edge {A}-{B} "
            + "at {Rate:F1} kt/s and turns about there"
    )]
    internal static partial void NavNoTurnAboutAtNode(
        this ILogger logger,
        string callsign,
        int node,
        double past,
        string taxiway,
        int a,
        int b,
        double rate
    );

    [LoggerMessage(
        Level = LogLevel.Debug,
        Message = "[Nav] {Callsign}: no turn about past node {Node}: the brake leg's chord onto the edge beyond leaves its pavement ({Bound:F1} ft), "
            + "from {Offset:F1} ft off it"
    )]
    internal static partial void NavNoTurnAboutPastNode(this ILogger logger, string callsign, int node, double bound, double offset);

    [LoggerMessage(
        Level = LogLevel.Warning,
        Message = "[Nav] {Callsign}: no room to turn about on {Taxiway} rolling at {Speed:F1} kt; stops in {Stop:F0} ft at {Rate:F1} kt/s "
            + "with {Room:F0} ft of room to node {Node} (runway hold line: {Runway}), holds and says unable"
    )]
    internal static partial void NavNoRoomToTurnAbout2(
        this ILogger logger,
        string callsign,
        string taxiway,
        double speed,
        double stop,
        double rate,
        double room,
        int node,
        string runway
    );

    [LoggerMessage(
        Level = LogLevel.Warning,
        Message = "[Nav] {Callsign}: overrun: even at the firm rate its {Part} stops past runway {Runway} hold line"
    )]
    internal static partial void NavOverrunEvenAtTheFirm(this ILogger logger, string callsign, string part, RunwayIdentifier runway);

    [LoggerMessage(
        Level = LogLevel.Warning,
        Message = "[Nav] {Callsign}: from rest, {Part} would pass runway {Runway} hold line turning about on {Taxiway}; stops in {Stop:F1} ft "
            + "at {Rate:F1} kt/s (runway hold line: {Named}), holds and says unable"
    )]
    internal static partial void NavFromRestWouldPassRunway2(
        this ILogger logger,
        string callsign,
        string part,
        string runway,
        string taxiway,
        double stop,
        double rate,
        string named
    );

    [LoggerMessage(Level = LogLevel.Debug, Message = "[Nav] {Callsign}: turn-about jog complete; engaging the {Sweep:F0}° reversal")]
    internal static partial void NavTurnAboutJogCompleteEngaging(this ILogger logger, string callsign, double sweep);

    [LoggerMessage(
        Level = LogLevel.Debug,
        Message = "[Nav] {Callsign}: brake leg done at {Speed:F2} kt, {ToEnd:F1} ft from its end point; turning about"
    )]
    internal static partial void NavBrakeLegDoneAtKt(this ILogger logger, string callsign, double speed, double toEnd);

    [LoggerMessage(
        Level = LogLevel.Debug,
        Message = "[Nav] {Callsign}: turn about rolled out toward a stop at node {Node}; re-centring on the centreline {Centreline:F1}° "
            + "through it instead of holding {Bearing:F1}°"
    )]
    internal static partial void NavTurnAboutRolledOutToward(this ILogger logger, string callsign, int node, double centreline, double bearing);

    [LoggerMessage(
        Level = LogLevel.Debug,
        Message = "[Nav] {Callsign}: turn about rolled out past abeam node {Node}; re-centring instead of holding {Bearing:F1}°"
    )]
    internal static partial void NavTurnAboutRolledOutPast(this ILogger logger, string callsign, int node, double bearing);

    [LoggerMessage(
        Level = LogLevel.Debug,
        Message = "[Nav] {Callsign}: turn about rolled out on {Bearing:F1}°; holding it {Ahead:F0} ft to abeam node {Node}, "
            + "{Offset:F1} ft inside the turn there"
    )]
    internal static partial void NavTurnAboutRolledOutOn(this ILogger logger, string callsign, double bearing, double ahead, int node, double offset);
}
