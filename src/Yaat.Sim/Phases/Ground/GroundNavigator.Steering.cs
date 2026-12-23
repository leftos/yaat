using System.Globalization;
using Microsoft.Extensions.Logging;
using Yaat.Sim.Data.Airport;

namespace Yaat.Sim.Phases.Ground;

/// <summary>Steers the nose: pure pursuit, pre-turn blend, chord chains, lone bends, the route walk, nudges and the orbit guard.</summary>
public sealed partial class GroundNavigator
{
    /// <summary>
    /// Anchor a free-space leg's line on the aircraft's own position. The leg runs from a virtual node fixed
    /// where the aircraft stood when the route was built, not from a painted node the layout holds: by the time
    /// the straight takes over the aircraft is at the alignment arc's exit, and after a snapshot restore it is
    /// wherever it now stands while <see cref="TaxiRoute.FromSnapshot"/> has rebuilt the virtual node at its
    /// ORIGINAL position. Steering to the line through that stale origin chases a line the aircraft left;
    /// anchored here, the line runs from the aircraft straight onto the leg's node.
    ///
    /// <para>
    /// A painted leg entered off a node-aimed REVERSAL (<see cref="_entryArcAimedAtNodeOffRealLeg"/>) is
    /// anchored the same way and for the same reason: the arc has turned the aircraft around a turning circle
    /// clear of the leg's from-node and rolled out pointing at its to-node, so the leg's own line now runs
    /// BEHIND the aircraft and pure pursuit would swing back toward it.
    /// </para>
    /// </summary>
    private void ReanchorFreeSpaceLine(PhaseContext ctx)
    {
        if (!_segmentFromIsVirtual && !_entryArcAimedAtNodeOffRealLeg)
        {
            return;
        }

        _segmentFromLat = ctx.Aircraft.Position.Lat;
        _segmentFromLon = ctx.Aircraft.Position.Lon;
    }

    /// <summary>
    /// A fillet or slow-turn primitive mirrors its tangent into <see cref="ControlTargets.TargetTrueHeading"/> so
    /// physics does not fight the closed-form playback; a straight is steered by pure pursuit writing the heading
    /// directly. The target is persistent on the aircraft, so it must be released when a straight takes over:
    /// otherwise physics turns the nose back toward the stale tangent every substep, the navigator nudges it out
    /// again, the aircraft drifts off a straight that leaves the fillet a fraction of a degree off its exit
    /// tangent, and the orbit guard (which sees only the navigator's half of the tug-of-war) declares a full
    /// circle on an aircraft that never turned.
    /// </summary>
    /// <remarks>
    /// Where physics steers the straight (<see cref="RampSteers"/>), the target is not cleared, which would drop the yaw rate
    /// for a tick. A steer the arrival published this tick (<see cref="_nudgedThisTick"/>: a nudge toward the next segment's
    /// bearing, or a lone bend's arc steer) is left for physics to turn toward; any other target is set to the heading the
    /// aircraft has, so physics leaves the nose where it is and bleeds the yaw rate it carries by one rate step. The straight's
    /// own steer replaces the target on its first tick.
    /// </remarks>
    private void ReleaseHeadingHold(PhaseContext ctx, PathPrimitive primitive)
    {
        if (primitive is not PathPrimitiveStraight)
        {
            return;
        }

        if (!RampSteers(ctx))
        {
            ctx.Targets.TargetTrueHeading = null;
            return;
        }

        if (!_nudgedThisTick)
        {
            ctx.Targets.TargetTrueHeading = new TrueHeading(ctx.Aircraft.TrueHeading.Degrees);
        }
    }

    /// <summary>
    /// An end-of-segment nudge toward the next segment's bearing (<see cref="SteerToward"/>); where physics steers it marks the
    /// published target as this tick's (<see cref="_nudgedThisTick"/>), so the next straight's set-up keeps it.
    /// </summary>
    private void Nudge(PhaseContext ctx, double nextBrg, double maxTurnDeg)
    {
        SteerToward(ctx, nextBrg, maxTurnDeg);
        _nudgedThisTick = RampSteers(ctx);
    }

    /// <summary>
    /// Whether physics turns the nose on the navigator's free steering: under <see cref="TurnModel.Ramp"/>, for every
    /// category but a helicopter (which pedal-turns on its wheels). There the navigator publishes its steer as the target
    /// heading and physics ramps the yaw rate toward it; otherwise the navigator writes the heading itself at the instant
    /// v/R rate.
    /// </summary>
    private static bool RampSteers(PhaseContext ctx) => (ctx.TurnModel == TurnModel.Ramp) && (ctx.Category != AircraftCategory.Helicopter);

    /// <summary>
    /// Steer toward <paramref name="bearingDeg"/>: publish it as the target heading where physics turns the nose
    /// (<see cref="RampSteers"/>), clearing any preferred turn direction left over (a ground steer never goes the long way
    /// round), otherwise turn the heading toward it by at most <paramref name="maxTurnDeg"/>.
    /// </summary>
    private static void SteerToward(PhaseContext ctx, double bearingDeg, double maxTurnDeg)
    {
        if (RampSteers(ctx))
        {
            ctx.Targets.TargetTrueHeading = new TrueHeading(bearingDeg);
            ctx.Targets.PreferredTurnDirection = null;
            return;
        }

        ctx.Aircraft.TrueHeading = GeoMath.TurnHeadingToward(ctx.Aircraft.TrueHeading, bearingDeg, maxTurnDeg);
    }

    /// <summary>
    /// The end-of-arc nudge of a slow turn toward <paramref name="nextBrg"/>. A completing turn-about reversal writes the
    /// heading at the yaw its own tight radius gives (ω·r on that radius) under every turn model, since the comfortable-radius
    /// ceiling physics steers at is far below it; where physics steers, the written heading is then its target, so the creep
    /// turn does not pull the nose back toward the reversal's tangent. Every other slow turn nudges (<see cref="Nudge"/>) at
    /// the comfortable main-gear rate.
    /// </summary>
    private void NudgeAtSlowTurnEnd(PhaseContext ctx, PathPrimitiveSlowTurn prim, double nextBrg)
    {
        if (!_turnAboutReversalPlaying)
        {
            Nudge(ctx, nextBrg, GroundYawRateNow(ctx) * ctx.DeltaSeconds);
            return;
        }

        double reversalYaw = CategoryPerformance.GroundYawRateOnRadius(ctx.Category, ctx.Aircraft.GroundSpeed, prim.RadiusFt);
        ctx.Aircraft.TrueHeading = GeoMath.TurnHeadingToward(ctx.Aircraft.TrueHeading, nextBrg, reversalYaw * ctx.DeltaSeconds);
        if (RampSteers(ctx))
        {
            ctx.Targets.TargetTrueHeading = new TrueHeading(ctx.Aircraft.TrueHeading.Degrees);
        }
    }

    /// <summary>
    /// Where physics steers (<see cref="RampSteers"/>), record the yaw rate a closed-form pose write turned the nose at this
    /// tick, so the straight after the arc starts from it rather than from a standstill nose-wheel. Not on the primitive's
    /// entry tick (<paramref name="entryTick"/>), whose pose write also takes up the heading the aircraft brought in; and
    /// never above the ground steer ceiling (<see cref="CategoryPerformance.GroundSteerRateCeilingDegPerSec"/>).
    /// The rate is also held to what the nose-wheel can still unwind to zero before the arc ends, α ·
    /// <paramref name="remainingArcSeconds"/> with α the category's yaw acceleration (<see cref="CategoryPerformance.GroundTurnRate"/>
    /// over <see cref="CategoryPerformance.GroundSteerRampSeconds"/>), so the nose-wheel is centred as the closed-form arc ends
    /// on the line and the straight after it does not carry the arc's rate past it. Mid-arc the arc's real rate passes; an arc
    /// left part-way hands its recorded rate, capped only when it is left within rate / α seconds of its end.
    /// </summary>
    private static void RecordClosedFormYawRate(PhaseContext ctx, double headingBeforeDeg, bool entryTick, double remainingArcSeconds)
    {
        if (entryTick || !RampSteers(ctx) || (ctx.DeltaSeconds <= 0))
        {
            return;
        }

        double ceiling = CategoryPerformance.GroundSteerRateCeilingDegPerSec(
            ctx.Category,
            ctx.Aircraft.AircraftType,
            ctx.Aircraft.GroundSpeed,
            ctx.Targets.TurnRateOverride
        );
        double rate = GeoMath.SignedBearingDifference(headingBeforeDeg, ctx.Aircraft.TrueHeading.Degrees) / ctx.DeltaSeconds;
        double alpha = CategoryPerformance.GroundTurnRate(ctx.Category) / CategoryPerformance.GroundSteerRampSeconds(ctx.Category);
        double unwindCap = alpha * remainingArcSeconds;
        rate = Math.Clamp(rate, -unwindCap, unwindCap);
        ctx.Aircraft.AppliedTurnRateDegPerSec = Math.Clamp(rate, -ceiling, ceiling);
    }

    /// <summary>
    /// The straight steer's pure-pursuit look-ahead (ft) for a wanted <paramref name="reachFt"/>: <see cref="LookAheadFt"/>,
    /// and where physics steers (<see cref="RampSteers"/>) at least <see cref="RampLagFt"/>. That is the same as clamping the
    /// reach raised to the lag between the floor and the cap raised to the lag.
    /// </summary>
    private static double StraightLookAheadFt(PhaseContext ctx, double reachFt, double speedFtPerSec)
    {
        double lookAheadFt = LookAheadFt(ctx.Category, ctx.Aircraft.AircraftType, reachFt);
        return RampSteers(ctx) ? Math.Max(lookAheadFt, RampLagFt(ctx.Category, speedFtPerSec)) : lookAheadFt;
    }

    /// <summary>
    /// The distance (ft) the aircraft travels at <paramref name="speedFtPerSec"/> while the nose-wheel ramps to its full yaw
    /// rate (<see cref="CategoryPerformance.GroundSteerRampSeconds"/>). The look-ahead must cover it: aimed at a nearer
    /// point, pure pursuit commands each correction after the nose can follow it, and limit-cycles across the line.
    /// </summary>
    private static double RampLagFt(AircraftCategory category, double speedFtPerSec) =>
        speedFtPerSec * CategoryPerformance.GroundSteerRampSeconds(category);

    /// <summary>
    /// The steer in a straight's last look-ahead window, where the look-ahead point is clamped onto the target node. Where
    /// physics steers (<see cref="RampSteers"/>), a stop target holds the segment bearing, so the nose is not swung onto the
    /// node in the last few feet, and a pass-through node with a walk whose first corner is within
    /// <see cref="EntryAlignmentThresholdDeg"/> of the line flown (<paramref name="segBearingDeg"/>) is steered past
    /// (<see cref="PastNodeSteerDeg"/>), <paramref name="leftoverNm"/> being the look-ahead's reach beyond the node;
    /// otherwise the steer is the bearing to the node.
    /// </summary>
    private double FinalWindowSteerDeg(
        PhaseContext ctx,
        bool isStopTarget,
        double segBearingDeg,
        double leftoverNm,
        Func<int, bool> isHoldShortCleared
    )
    {
        LatLon node = new(TargetLat, TargetLon);
        if (!RampSteers(ctx))
        {
            return GeoMath.BearingTo(ctx.Aircraft.Position, node);
        }

        if (isStopTarget)
        {
            return segBearingDeg;
        }

        return PastNodeSteerDeg(ctx, segBearingDeg, leftoverNm, isHoldShortCleared) ?? GeoMath.BearingTo(ctx.Aircraft.Position, node);
    }

    /// <summary>
    /// The steer past a pass-through node: the bearing to the point <paramref name="leftoverNm"/> (the look-ahead's reach
    /// beyond the target node) walked along the route past it (<see cref="_routeWalkLegs"/>, <see cref="PointAlongRoute"/>):
    /// round its bends and fillets, never past an uncleared bar's painted stop or the route end. So the look-ahead keeps its
    /// full length across the node instead of shrinking onto it: aimed at the node itself, the steer of an aircraft off the
    /// line swings toward 90 deg off it as the node comes abeam, which the ramped nose cannot take back in time, and it
    /// crosses the line. Null when there is no walk (a stop target, the route end) or when the walk's first leg leaves more
    /// than <see cref="EntryAlignmentThresholdDeg"/> off <paramref name="segBearingDeg"/>, the line flown this tick (an aimed
    /// line over a fillet, a virtual first segment re-anchored after its alignment arc): there entry alignment and the
    /// sharp-corner arrival keep the bearing to the node.
    /// </summary>
    internal double? PastNodeSteerDeg(PhaseContext ctx, double segBearingDeg, double leftoverNm, Func<int, bool> isHoldShortCleared) =>
        (_routeWalkLegs is { Count: > 0 } legs) && (GeoMath.AbsBearingDifference(segBearingDeg, legs[0].BearingDeg) <= EntryAlignmentThresholdDeg)
            ? GeoMath.BearingTo(ctx.Aircraft.Position, PointAlongRoute(legs, leftoverNm * GeoMath.FeetPerNm, isHoldShortCleared))
            : null;

    /// <summary>
    /// The point <paramref name="leftoverFt"/> along <paramref name="legs"/> from the first leg's start: a straight leg along its
    /// bearing, a fillet along its curve (<see cref="GroundArc.PointAtFt"/>). The walk stops at the painted stop of the first leg
    /// end whose bar is not cleared (<paramref name="isHoldShortCleared"/>, read each tick), at the walk's start when that stop
    /// lies behind it, and at the last leg's end.
    /// </summary>
    internal static LatLon PointAlongRoute(IReadOnlyList<RouteWalkLeg> legs, double leftoverFt, Func<int, bool> isHoldShortCleared)
    {
        double reachFt = Math.Clamp(leftoverFt, 0.0, ClearedWalkFt(legs, isHoldShortCleared));
        foreach (RouteWalkLeg leg in legs)
        {
            if (reachFt < leg.LengthFt)
            {
                return leg.Arc is { } arc
                    ? arc.PointAtFt(leg.From, reachFt)
                    : GeoMath.ProjectPointRaw(leg.From.Position, leg.BearingDeg, reachFt / GeoMath.FeetPerNm);
            }

            reachFt -= leg.LengthFt;
        }

        return legs[^1].To.Position;
    }

    /// <summary>
    /// How far (ft) along <paramref name="legs"/> the walk may go: to the painted stop of the first leg end whose bar is not
    /// cleared (never below zero), else to the last leg's end.
    /// </summary>
    private static double ClearedWalkFt(IReadOnlyList<RouteWalkLeg> legs, Func<int, bool> isHoldShortCleared)
    {
        double nodeFt = 0.0;
        foreach (RouteWalkLeg leg in legs)
        {
            nodeFt += leg.LengthFt;
            if (!isHoldShortCleared(leg.To.Id))
            {
                return Math.Max(0.0, nodeFt - leg.StopBeforeToNodeFt);
            }
        }

        return nodeFt;
    }

    /// <summary>
    /// The walk legs past the current segment's far node (<see cref="_routeWalkLegs"/>): one per later segment, up to
    /// <see cref="RouteWalkMaxFt"/>, ending at the route end or before the first corner sharper than
    /// <see cref="EntryAlignmentThresholdDeg"/> between two route segments beyond the target (the slow-turn corner, which keeps
    /// the bearing to its node). It reads the route alone, so every rebuild (set-up, restore, refresh) gives the same legs; the
    /// corner at the target itself is judged each tick against the line flown (<see cref="PastNodeSteerDeg"/>). Null when
    /// there is none.
    /// </summary>
    private static List<RouteWalkLeg>? BuildRouteWalkLegs(TaxiRoute route)
    {
        List<RouteWalkLeg>? legs = null;
        double walkedFt = 0.0;
        for (int i = route.CurrentSegmentIndex + 1; (i < route.Segments.Count) && (walkedFt < RouteWalkMaxFt); i++)
        {
            DirectionalEdge edge = route.Segments[i].Edge;
            bool laterCorner = i > route.CurrentSegmentIndex + 1;
            if (
                laterCorner
                && (GeoMath.AbsBearingDifference(route.Segments[i - 1].Edge.ArrivalBearing, edge.DepartureBearing) > EntryAlignmentThresholdDeg)
            )
            {
                break;
            }

            double lengthFt =
                (edge.Edge is GroundArc ? edge.DistanceNm : GeoMath.DistanceNm(edge.FromNode.Position, edge.ToNode.Position)) * GeoMath.FeetPerNm;
            double stopBeforeFt = route.GetHoldShortAt(edge.ToNodeId) is { } bar ? StopDistanceBeforeNodeNm(route, i, bar) * GeoMath.FeetPerNm : 0.0;
            (legs ??= []).Add(
                new RouteWalkLeg
                {
                    From = edge.FromNode,
                    To = edge.ToNode,
                    Arc = edge.Edge as GroundArc,
                    BearingDeg = edge.DepartureBearing,
                    LengthFt = lengthFt,
                    StopBeforeToNodeFt = stopBeforeFt,
                }
            );
            walkedFt += lengthFt;
        }

        return legs;
    }

    /// <summary>
    /// One segment of the route the look-ahead walks past the target node (<see cref="_routeWalkLegs"/>): its ends, its fillet
    /// (null for a straight, which runs along <see cref="BearingDeg"/>), its length, and how far before its far node the
    /// painted stop of a bar there lies (0 without one).
    /// </summary>
    internal sealed record RouteWalkLeg
    {
        public required GroundNode From { get; init; }
        public required GroundNode To { get; init; }
        public GroundArc? Arc { get; init; }
        public required double BearingDeg { get; init; }
        public required double LengthFt { get; init; }
        public required double StopBeforeToNodeFt { get; init; }
    }

    /// <summary>
    /// Orbit invariant: accumulate net signed heading change within the current primitive and hard-fail
    /// if it reaches a full circle without advancing. No legitimate single-segment maneuver nets 360°
    /// (an arc sweeps &lt;180° by admissibility, a straight ~0°, and a slow-turn &lt;180° except a point-aimed
    /// alignment arc, which may sweep up to PathPrimitiveBuilder.MaxAimSweepDeg), so crossing it means
    /// the navigator is circling a node it cannot converge on — a pure-pursuit orbit that would otherwise
    /// crawl indefinitely at the slow-turn floor. Surfacing it as a throw makes every such case a hard
    /// test failure with an actionable message instead of a silent slow taxi. Returns true when the shipping
    /// app has logged the breach and the tick is to report an arrival past the node.
    /// </summary>
    private bool OrbitLimitReached(PhaseContext ctx, double headingBeforeDeg)
    {
        _cumulativeTurnSinceAdvanceDeg += GeoMath.SignedBearingDifference(ctx.Aircraft.TrueHeading.Degrees, headingBeforeDeg);
        AccumulatePhysicsTurn(ctx, headingBeforeDeg);
        if (Math.Abs(_cumulativeTurnSinceAdvanceDeg) < OrbitTurnLimitDeg)
        {
            return false;
        }

        string message =
            $"[Nav] pure-pursuit orbit: {ctx.Aircraft.Callsign} accumulated {_cumulativeTurnSinceAdvanceDeg:F0}° of net turn on "
            + $"segment→node {TargetNodeId} ({_currentPrimitive?.Kind}) without advancing — it is circling a node it cannot "
            + $"converge on. pos=({ctx.Aircraft.Position.Lat:F6},{ctx.Aircraft.Position.Lon:F6}) gs={ctx.Aircraft.GroundSpeed:F1}kt.";

        if (ThrowOnOrbit)
        {
            throw new InvalidOperationException(message);
        }

        // Shipping app: never crash a live session. Log the invariant breach and recover by
        // advancing past the node the navigator cannot converge on (the advance-on-pass guard in
        // TickStraight should already prevent reaching here; this is the belt-and-suspenders path).
        Log.Log2(message);
        _cumulativeTurnSinceAdvanceDeg = 0.0;
        return true;
    }

    /// <summary>
    /// Where physics steers (<see cref="RampSteers"/>), add to the net turn the turn physics made between the end of the
    /// previous navigator tick and the start of this one (<paramref name="headingBeforeDeg"/>), in the same sense as the
    /// navigator's own; then remember the heading this tick ends on. Elsewhere remember none, so a snapshot taken where the
    /// navigator writes the heading itself carries no remembered heading.
    /// </summary>
    private void AccumulatePhysicsTurn(PhaseContext ctx, double headingBeforeDeg)
    {
        if (!RampSteers(ctx))
        {
            _headingAfterLastTickDeg = null;
            return;
        }

        if (_headingAfterLastTickDeg is { } lastDeg)
        {
            _cumulativeTurnSinceAdvanceDeg += GeoMath.SignedBearingDifference(headingBeforeDeg, lastDeg);
        }

        _headingAfterLastTickDeg = ctx.Aircraft.TrueHeading.Degrees;
    }

    /// <summary>
    /// The pre-turn blend: <paramref name="bearingToSteerDeg"/> blended toward the out-bearing of the corner ahead
    /// (<see cref="PreTurnCorner"/>), weighted by how close the corner is (<paramref name="distNm"/> is the distance to the target
    /// node). On a chord chain (<see cref="OnChordChain"/>) the corner is the first real one past collinear splits (none past an
    /// uncleared hold-short bar, where the walk stops and the blend stands down) and the window
    /// the shorter of <see cref="PreTurnBlendMaxNm"/> and <see cref="PreTurnBlendSeconds"/> at the current ground speed; elsewhere
    /// the corner is the target node and the window <see cref="PreTurnBlendMaxNm"/>. Scaled by turn angle: full at 30 deg or less,
    /// none by 90 deg, so sharp turns (synthesis or entry alignment owns them) get little or none and the tail isn't yanked early.
    /// On a chain it stands down at a stop target (<paramref name="isStopTarget"/>), as the chain lead does (<see cref="ChainAimFt"/>):
    /// the taxi never turns the corner past a node it stops at. Recomputed from the route each tick.
    /// </summary>
    private double PreTurnBlendSteerDeg(
        PhaseContext ctx,
        double bearingToSteerDeg,
        double distNm,
        bool isStopTarget,
        Func<int, bool> isHoldShortCleared
    )
    {
        double segBearingDeg = GeoMath.BearingTo(new LatLon(_segmentFromLat, _segmentFromLon), new LatLon(TargetLat, TargetLon));
        bool onChain = OnChordChain(ctx, segBearingDeg);
        if (onChain && isStopTarget)
        {
            return bearingToSteerDeg;
        }

        if (PreTurnCorner(segBearingDeg, distNm, onChain, isHoldShortCleared) is not { } corner)
        {
            return bearingToSteerDeg;
        }

        double windowNm = onChain
            ? Math.Min(PreTurnBlendMaxNm, Math.Max(0.0, ctx.Aircraft.GroundSpeed) * PreTurnBlendSeconds / 3600.0)
            : PreTurnBlendMaxNm;
        double turnAngle = GeoMath.AbsBearingDifference(bearingToSteerDeg, corner.OutBearingDeg);
        double angleScale = Math.Clamp(1.0 - ((turnAngle - 30.0) / 60.0), 0.0, 1.0);
        if ((corner.DistNm >= windowNm) || (angleScale <= 0.01))
        {
            return bearingToSteerDeg;
        }

        double blend = (1.0 - (corner.DistNm / windowNm)) * angleScale;
        double blendedDeg = GeoMath.BlendBearings(bearingToSteerDeg, corner.OutBearingDeg, blend);
        LastPreTurnBlendDeg = GeoMath.SignedBearingDifference(bearingToSteerDeg, blendedDeg);
        return blendedDeg;
    }

    /// <summary>
    /// The corner ahead for the pre-turn blend, with its out-bearing and its distance (nm) from the aircraft: the target node
    /// (<paramref name="distNm"/> away), or with <paramref name="pastSplits"/>, past collinear splits there (each turning at most
    /// <see cref="NearCollinearAngleDeg"/> from the straight before it, starting from <paramref name="segBearingDeg"/>, and straight
    /// on both sides) the first node beyond that turns more, or the last walked leg's start where the walk ends first,
    /// <paramref name="distNm"/> plus the straights walked. The walk stops before an uncleared hold-short bar
    /// (<paramref name="isHoldShortCleared"/>, read as <see cref="ClearedWalkFt"/> reads it): null, as the aircraft stops there and
    /// never turns the corner. Null with no next segment.
    /// </summary>
    private (double OutBearingDeg, double DistNm)? PreTurnCorner(
        double segBearingDeg,
        double distNm,
        bool pastSplits,
        Func<int, bool> isHoldShortCleared
    )
    {
        if (_nextSegmentBearing is not { } nextBearingDeg)
        {
            return null;
        }

        if ((_routeWalkLegs is not { Count: > 0 } legs) || (pastSplits is false))
        {
            return (nextBearingDeg, distNm);
        }

        double inBearingDeg = segBearingDeg;
        double cornerNm = distNm;
        int k = 0;
        while ((k + 1 < legs.Count) && IsCollinearSplitLeg(legs[k], inBearingDeg))
        {
            if (!isHoldShortCleared(legs[k].To.Id))
            {
                return null;
            }

            cornerNm += legs[k].LengthFt / GeoMath.FeetPerNm;
            inBearingDeg = legs[k].BearingDeg;
            k++;
        }

        return (legs[k].BearingDeg, cornerNm);
    }

    /// <summary>
    /// Whether <paramref name="leg"/> is a straight turning at most <see cref="NearCollinearAngleDeg"/> from
    /// <paramref name="inBearingDeg"/>.
    /// </summary>
    private static bool IsCollinearSplitLeg(RouteWalkLeg leg, double inBearingDeg) =>
        (leg.Arc is null) && (GeoMath.AbsBearingDifference(inBearingDeg, leg.BearingDeg) <= NearCollinearAngleDeg);

    /// <summary>
    /// The pure-pursuit steer (deg) on a straight of non-zero length: toward a look-ahead point on the segment line from the
    /// aircraft's foot (<paramref name="foot"/>), the last look-ahead window's steer (<see cref="FinalWindowSteerDeg"/>), and the
    /// chord chain's lead taken off it (<see cref="ChordChainSteerDeg"/>).
    /// </summary>
    private double PurePursuitSteerDeg(PhaseContext ctx, StraightFoot foot, bool isStopTarget, Func<int, bool> isHoldShortCleared)
    {
        double alongNm = foot.AlongNm;
        double crossTrackOffsetFt = foot.CrossTrackOffsetFt;
        double edgeLengthNm = foot.EdgeLengthNm;
        double bearingToSteerDeg;
        // Look-ahead scales with speed AND with the current cross-track
        // offset: re-acquiring a large offset (e.g. the from-rest spot-exit
        // pivot, which finishes ~30 ft off the line) with the short
        // speed-only floor steers too hard at the near point and overshoots
        // the line. Reaching toward a point ~1.5× the offset ahead bounds
        // the re-acquisition steer angle (atan(offset / lookAhead)) and
        // converges asymptotically. No effect once on-line (offset ≈ 0).
        // The clamped-foot offset is kept here, not the line offset: short of
        // the segment's start it only stretches the look-ahead along the same
        // line, and LookAheadCapFt (50 ft) bounds that. Under the ramp the look-ahead
        // rises to at least the ramp lag (RampLagFt), the cap with it.
        double speedFtPerSec = ctx.Aircraft.IndicatedAirspeed * GeoMath.FeetPerNm / 3600.0;
        double lookAheadFt = StraightLookAheadFt(ctx, Math.Max(2.0 * speedFtPerSec * ctx.DeltaSeconds, 1.5 * crossTrackOffsetFt), speedFtPerSec);
        double lookAheadNm = lookAheadFt / GeoMath.FeetPerNm;
        double lookAheadAlongNm = Math.Min(edgeLengthNm, alongNm + lookAheadNm);

        // Look-ahead point = segment start projected forward by
        // lookAheadAlongNm along the segment bearing. Clamping to the
        // target when we'd run past preserves arrival detection semantics;
        // the last look-ahead window's steer is FinalWindowSteerDeg's (the
        // bearing to the target unless physics steers).
        double segBearingDeg = GeoMath.BearingTo(new LatLon(_segmentFromLat, _segmentFromLon), new LatLon(TargetLat, TargetLon));
        if (_turnAboutSquareStopLine && isStopTarget && (lookAheadAlongNm >= edgeLengthNm - 1e-9))
        {
            (double pastLat, double pastLon) = GeoMath.ProjectPointRaw(
                new LatLon(_segmentFromLat, _segmentFromLon),
                segBearingDeg,
                alongNm + lookAheadNm
            );
            bearingToSteerDeg = GeoMath.BearingTo(ctx.Aircraft.Position, new LatLon(pastLat, pastLon));
        }
        else if (lookAheadAlongNm >= edgeLengthNm - 1e-9)
        {
            bearingToSteerDeg = FinalWindowSteerDeg(ctx, isStopTarget, segBearingDeg, alongNm + lookAheadNm - edgeLengthNm, isHoldShortCleared);
        }
        else
        {
            (double lookLat, double lookLon) = GeoMath.ProjectPointRaw(new LatLon(_segmentFromLat, _segmentFromLon), segBearingDeg, lookAheadAlongNm);
            bearingToSteerDeg = GeoMath.BearingTo(ctx.Aircraft.Position, new LatLon(lookLat, lookLon));
        }

        double chainAimFt = ChainAimFt(lookAheadFt, (edgeLengthNm - alongNm) * GeoMath.FeetPerNm, isStopTarget, isHoldShortCleared);
        bearingToSteerDeg = ChordChainSteerDeg(ctx, bearingToSteerDeg, segBearingDeg, alongNm * GeoMath.FeetPerNm, chainAimFt);

        return bearingToSteerDeg;
    }

    /// <summary>
    /// Whether the establish-straight gate arms for the segment being set up: the aircraft reached it through a pivot or a
    /// sharp corner (the turn at its from-node at or above <see cref="EntryAlignmentThresholdDeg"/>, or an entry-alignment
    /// turn built onto it), or it starts the straight at or below <see cref="ReacquireSpeedKts"/>, which a start from rest is.
    /// A rollout exit at speed onto its first segment and a gentle node taken at speed never arm it.
    /// </summary>
    private bool ReacquireGateArms(TaxiRoute route, PhaseContext ctx)
    {
        int index = route.CurrentSegmentIndex;
        bool pivotedIn = (index > 0) && (SingleCornerTurnAngle(route, index - 1) >= EntryAlignmentThresholdDeg);
        return pivotedIn || (_pendingSegmentPrimitive is not null) || (ctx.Aircraft.GroundSpeed <= ReacquireSpeedKts);
    }

    /// <summary>
    /// The chord chain around the current straight, where its lead applies: the previous segment where it is straight and the
    /// current segment's from-node, the node joining them, leads (<see cref="ChordChainPursuit.LeadNodes"/>), the current
    /// straight, then <paramref name="walk"/>'s straight legs through leading nodes and collinear splits
    /// (<see cref="AppendChainWalk"/>). Null, with index zero, when the current segment is an arc, its to-node is a bar not
    /// cleared, or the first node past it that is not a collinear split does not lead: an isolated bend, a reversal or a
    /// tightening tail is flown by plain pure pursuit.
    /// </summary>
    private static (List<ChordChainPursuit.Chord>? Chain, int Current) BuildChordChain(
        TaxiRoute route,
        IReadOnlyList<RouteWalkLeg>? walk,
        Func<int, bool> isHoldShortCleared
    )
    {
        int index = route.CurrentSegmentIndex;
        if ((route.Segments[index].Edge is not { Edge: not GroundArc } current) || !isHoldShortCleared(current.ToNodeId))
        {
            return (null, 0);
        }

        bool[] leads = ChordChainPursuit.LeadNodes(route);
        if (!LeadsAhead(route, leads, index))
        {
            return (null, 0);
        }

        List<ChordChainPursuit.Chord> chain = [];
        if ((index > 0) && leads[index - 1] && (route.Segments[index - 1].Edge is { Edge: not GroundArc } previous))
        {
            chain.Add(ChordOf(previous.FromNode.Position, previous.ToNode.Position));
        }

        int currentIndex = chain.Count;
        chain.Add(ChordOf(current.FromNode.Position, current.ToNode.Position));
        AppendChainWalk(chain, walk, (route, leads, index), isHoldShortCleared);
        return (chain, currentIndex);
    }

    /// <summary>
    /// Whether the first node at or past the end of segment <paramref name="index"/> that is not a collinear split
    /// (<see cref="NearCollinearAngleDeg"/>), short of an arc, leads (<paramref name="leads"/>).
    /// </summary>
    private static bool LeadsAhead(TaxiRoute route, bool[] leads, int index)
    {
        int k = index;
        while (
            (k < leads.Length)
            && !leads[k]
            && (route.Segments[k + 1].Edge.Edge is not GroundArc)
            && (SingleCornerTurnAngle(route, k) <= NearCollinearAngleDeg)
        )
        {
            k++;
        }

        return (k < leads.Length) && leads[k];
    }

    /// <summary>
    /// Appends <paramref name="walk"/>'s straight legs to <paramref name="chain"/> through nodes that lead or are collinear splits
    /// (<paramref name="at"/>: the route, its lead nodes and the current segment's index; walk leg m starts at the node where
    /// segment index + m ends), up to the first fillet, the first other node, or the first leg whose far node carries a bar not
    /// cleared (<paramref name="isHoldShortCleared"/>, read as <see cref="ClearedWalkFt"/> reads it), which stays out of the chain.
    /// </summary>
    private static void AppendChainWalk(
        List<ChordChainPursuit.Chord> chain,
        IReadOnlyList<RouteWalkLeg>? walk,
        (TaxiRoute Route, bool[] Leads, int Index) at,
        Func<int, bool> isHoldShortCleared
    )
    {
        if (walk is null)
        {
            return;
        }

        for (int m = 0; m < walk.Count; m++)
        {
            RouteWalkLeg leg = walk[m];
            int node = at.Index + m;
            bool joins = at.Leads[node] || (SingleCornerTurnAngle(at.Route, node) <= NearCollinearAngleDeg);
            if ((leg.Arc is not null) || !joins || !isHoldShortCleared(leg.To.Id))
            {
                break;
            }

            chain.Add(new ChordChainPursuit.Chord(leg.BearingDeg, leg.LengthFt));
        }
    }

    /// <summary>The summed length (ft) of <paramref name="chain"/>'s chords before index <paramref name="current"/>; zero off a chain.</summary>
    private static double ChainStartFt(List<ChordChainPursuit.Chord>? chain, int current)
    {
        double startFt = 0.0;
        for (int i = 0; (chain is not null) && (i < current); i++)
        {
            startFt += chain[i].LengthFt;
        }

        return startFt;
    }

    private static ChordChainPursuit.Chord ChordOf(LatLon from, LatLon to) =>
        new(GeoMath.BearingTo(from, to), GeoMath.DistanceNm(from, to) * GeoMath.FeetPerNm);

    /// <summary>
    /// How far (ft) ahead of the aircraft's foot the chord chain's lead is measured: <paramref name="lookAheadFt"/>, held to the live
    /// cleared walk, the rest of the current straight (<paramref name="remainingFt"/>) and the walk past its node up to the first
    /// uncleared bar's painted stop or the route end (<see cref="ClearedWalkFt"/>), so the lead and the aim refer to the same point.
    /// Zero, so no lead, in a stop target's final window (the look-ahead reaching the target, <see cref="FinalWindowSteerDeg"/>),
    /// where the steer holds the segment bearing.
    /// </summary>
    private double ChainAimFt(double lookAheadFt, double remainingFt, bool isStopTarget, Func<int, bool> isHoldShortCleared)
    {
        if (isStopTarget && (lookAheadFt >= remainingFt))
        {
            return 0.0;
        }

        double walkFt = (_routeWalkLegs is { Count: > 0 } legs) ? ClearedWalkFt(legs, isHoldShortCleared) : 0.0;
        return Math.Min(lookAheadFt, Math.Max(0.0, remainingFt) + walkFt);
    }

    /// <summary>
    /// The straight steer on a chord chain: <paramref name="bearingToAimDeg"/> less the chain's lead between the aircraft's foot
    /// (<paramref name="footFt"/> along the current chord) and the point <paramref name="aimFt"/> beyond it (<see cref="ChainAimFt"/>,
    /// <see cref="ChordChainPursuit.LeadDeg"/>), so on a curve the nose follows the chain's tangent instead of chasing a point
    /// inside it; none in a stop target's final window, where <see cref="ChainAimFt"/> is zero. Only where physics steers
    /// (<see cref="RampSteers"/>), on the route's own chord, off any turn-about line, and never while lining up onto a runway
    /// (<see cref="Tower.LineUpPhase"/>, the taxi and exit behaviour stops at the hold-short); unchanged off a chain
    /// (<see cref="BuildChordChain"/>).
    /// </summary>
    private double ChordChainSteerDeg(PhaseContext ctx, double bearingToAimDeg, double segBearingDeg, double footFt, double aimFt)
    {
        if ((OnChordChain(ctx, segBearingDeg) is false) || (_chordChain is not { } chain))
        {
            LastChordChainSteer = null;
            return bearingToAimDeg;
        }

        double startFt = _chordChainCurrentStartFt + footFt;
        double leadDeg = ChordChainPursuit.LeadDeg(chain, startFt, startFt + aimFt);
        LastChordChainSteer = new ChordChainPursuit.ChainSteer(startFt, aimFt, leadDeg);
        double steerDeg = (bearingToAimDeg - leadDeg) % 360.0;
        return steerDeg < 0.0 ? steerDeg + 360.0 : steerDeg;
    }

    /// <summary>
    /// Whether the aircraft is on a chord chain this tick: a chain is built for the current straight (<see cref="BuildChordChain"/>)
    /// and its lead applies (<see cref="LeadApplies"/>), for the line <paramref name="segBearingDeg"/>. Judges both the chain's lead
    /// (<see cref="ChordChainSteerDeg"/>) and the chain's pre-turn blend (<see cref="PreTurnBlendSteerDeg"/>).
    /// </summary>
    private bool OnChordChain(PhaseContext ctx, double segBearingDeg) =>
        (_chordChain is { Count: > 1 } chain) && LeadApplies(ctx, segBearingDeg, chain);

    /// <summary>
    /// Whether the chain's lead applies this tick (<see cref="ChordChainSteerDeg"/>): physics steers, no line-up, no turn-about
    /// line, and the line flown within <see cref="ChordChainLineToleranceDeg"/> of the current chord.
    /// </summary>
    private bool LeadApplies(PhaseContext ctx, double segBearingDeg, List<ChordChainPursuit.Chord> chain) =>
        RampSteers(ctx)
        && (ctx.Aircraft.Phases is not { CurrentPhase: Tower.LineUpPhase })
        && !_turnAboutSquareStopLine
        && (_turnAboutRollOutOffsetFt <= 0.0)
        && (GeoMath.AbsBearingDifference(segBearingDeg, chain[_chordChainCurrent].BearingDeg) <= ChordChainLineToleranceDeg);

    /// <summary>
    /// The steering geometry the current straight's set-up derives from <paramref name="route"/>: the chord chain
    /// (<see cref="BuildChordChain"/>) and the lone bends at either end (<see cref="_loneBendAhead"/>, none where the to-node
    /// <paramref name="endsAtTarget"/>, a stop or the route end; <see cref="_loneBendBehind"/>).
    /// </summary>
    private void BuildSteeringGeometry(TaxiRoute route, Func<int, bool> isHoldShortCleared, bool endsAtTarget)
    {
        (_chordChain, _chordChainCurrent) = BuildChordChain(route, _routeWalkLegs, isHoldShortCleared);
        _chordChainCurrentStartFt = ChainStartFt(_chordChain, _chordChainCurrent);
        _loneBendAhead = endsAtTarget ? null : LoneBendArc.At(route, route.CurrentSegmentIndex);
        _loneBendBehind = LoneBendArc.At(route, route.CurrentSegmentIndex - 1);
        if (Log.IsEnabled(LogLevel.Debug) && ((_loneBendAhead is not null) || (_loneBendBehind is not null)))
        {
            Log.NavSegLoneBendAheadR(
                route.CurrentSegmentIndex,
                _loneBendAhead?.RadiusFt.ToString("F0", CultureInfo.InvariantCulture) ?? "(none)",
                _loneBendBehind?.RadiusFt.ToString("F0", CultureInfo.InvariantCulture) ?? "(none)"
            );
        }
    }

    /// <summary>
    /// <paramref name="bend"/> where its arc is flown this tick: physics steers, no line-up, no turn-about line, and the line flown
    /// within <see cref="ChordChainLineToleranceDeg"/> of the bend's in-leg (<paramref name="ahead"/>, the bend at the straight's
    /// to-node) or out-leg (the bend at its from-node). Null otherwise.
    /// </summary>
    private LoneBendArc? FlownLoneBend(PhaseContext ctx, LoneBendArc? bend, bool ahead)
    {
        if ((bend is not { } arc) || !RampSteers(ctx) || (ctx.Aircraft.Phases is { CurrentPhase: Tower.LineUpPhase }))
        {
            return null;
        }

        double segBearingDeg = GeoMath.BearingTo(new LatLon(_segmentFromLat, _segmentFromLon), new LatLon(TargetLat, TargetLon));
        double legBearingDeg = ahead ? arc.InBearingDeg : arc.OutBearingDeg;
        bool onLeg = GeoMath.AbsBearingDifference(segBearingDeg, legBearingDeg) <= ChordChainLineToleranceDeg;
        return (onLeg && !_turnAboutSquareStopLine && (_turnAboutRollOutOffsetFt <= 0.0)) ? arc : null;
    }

    /// <summary>
    /// The steer on the tick a straight is arrived at: a corrective nudge toward the next segment's bearing, bounded by the
    /// turn rate; none for a sharp upcoming corner, whose entry-alignment slow-turn must start at the incoming heading to round
    /// tangent; and on a lone bend's arc (<see cref="StraightArrival.OnLoneBend"/>) the arc's own steer, so the nose keeps the
    /// yaw rate it is turning at across the node instead of bleeding it off for a tick.
    /// </summary>
    private void SteerOnArrival(PhaseContext ctx, StraightArrival arrival)
    {
        double maxTurn = GroundYawRateNow(ctx) * ctx.DeltaSeconds;
        if (arrival.OnLoneBend)
        {
            SteerToward(ctx, LoneBendSteerDeg(ctx, ctx.Aircraft.TrueHeading.Degrees), maxTurn);
            _nudgedThisTick = RampSteers(ctx);
        }
        else if (!arrival.SharpCornerAhead && _nextSegmentBearing is { } nextBrg)
        {
            Nudge(ctx, nextBrg, maxTurn);
        }
    }

    /// <summary>
    /// The straight steer on a lone bend's arc (<see cref="LoneBendArc.SteerDeg"/>), at the straight's pure-pursuit look-ahead
    /// for this speed (<see cref="StraightLookAheadFt"/>) and led by a share of the nose wheel's lag
    /// (<see cref="LoneBendEntryLeadShare"/>, <see cref="LoneBendExitLeadShare"/>): along the bend behind until the foot passes its
    /// exit tangent point, then toward the bend ahead once the look-ahead or the lead reaches its entry tangent point;
    /// <paramref name="bearingDeg"/> otherwise.
    /// </summary>
    private double LoneBendSteerDeg(PhaseContext ctx, double bearingDeg)
    {
        double speedFtPerSec = ctx.Aircraft.IndicatedAirspeed * GeoMath.FeetPerNm / 3600.0;
        double lookAheadFt = StraightLookAheadFt(ctx, 2.0 * speedFtPerSec * ctx.DeltaSeconds, speedFtPerSec);
        LatLon position = ctx.Aircraft.Position;
        if ((FlownLoneBend(ctx, _loneBendBehind, ahead: false) is { } behind) && (behind.FootFt(position) < behind.ArcFt))
        {
            return behind.SteerDeg(position, lookAheadFt, LoneBendExitLeadShare * behind.LagFt(ctx.Category, speedFtPerSec));
        }

        if (FlownLoneBend(ctx, _loneBendAhead, ahead: true) is { } ahead)
        {
            double leadFt = LoneBendEntryLeadShare * ahead.LagFt(ctx.Category, speedFtPerSec);
            return (ahead.FootFt(position) + Math.Max(lookAheadFt, leadFt) > 0.0) ? ahead.SteerDeg(position, lookAheadFt, leadFt) : bearingDeg;
        }

        return bearingDeg;
    }
}

internal static partial class GroundNavigatorSteeringLog
{
    [LoggerMessage(Level = LogLevel.Error, Message = "{OrbitMessage}")]
    internal static partial void Log2(this ILogger logger, string orbitMessage);

    [LoggerMessage(Level = LogLevel.Debug, Message = "[Nav] seg={SegIdx}: lone bend ahead R={AheadR} ft, behind R={BehindR} ft")]
    internal static partial void NavSegLoneBendAheadR(this ILogger logger, int segIdx, string aheadR, string behindR);
}
