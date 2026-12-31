using Microsoft.Extensions.Logging;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Data.Airport.Fillet;

namespace Yaat.Sim.Phases.Ground;

/// <summary>Computes the target speed from corner, arc and braking limits and from the speed constraints along the route.</summary>
public sealed partial class GroundNavigator
{
    /// <summary>
    /// Publishes the speed plan of the segment just set up, without steering or moving: the braking-curve target to the current
    /// straight's to-node or along the current arc's remaining length. A phase that sets up the next segment on an arrival calls
    /// it so physics flies that sub-tick on the new segment's plan rather than on the plan the arrival sub-tick left behind.
    /// A straight publishes what <see cref="TickStraight"/> would (<see cref="StraightTargetSpeed"/>), a slow turn its own
    /// <see cref="PathPrimitiveSlowTurn.MaxSpeedKts"/> as <see cref="TickSlowTurn"/> does. Does nothing while a turn-about
    /// hold or brake is playing, which publishes its own speed.
    /// </summary>
    public void PublishSegmentSpeed(PhaseContext ctx, bool isLastSegment, Func<int, bool> isHoldShortCleared)
    {
        if ((_turnAboutHold is not null) || (_turnAboutBrake is not null))
        {
            return;
        }

        switch (_currentPrimitive)
        {
            case PathPrimitiveBezier bezier:
                PublishSpeed(ctx, ComputeTargetSpeed(ctx, BezierRemainingNm(bezier), 0.0, isHoldShortCleared));
                break;
            case PathPrimitiveStraight straight:
                double distNm = GeoMath.DistanceNm(ctx.Aircraft.Position, new LatLon(TargetLat, TargetLon));
                double edgeLengthNm = GeoMath.DistanceNm(new LatLon(_segmentFromLat, _segmentFromLon), new LatLon(TargetLat, TargetLon));
                double lineOffsetFt = OffsetFromSegmentLineFt(ctx.Aircraft.Position, edgeLengthNm);
                double tangentNm = ResolveStraightArrival(ctx, straight, edgeLengthNm, isLastSegment).TangentNm;
                PublishSpeed(ctx, StraightTargetSpeed(ctx, new StraightApproach(distNm, tangentNm, lineOffsetFt), isLastSegment, isHoldShortCleared));
                break;
            case PathPrimitiveSlowTurn slowTurn:
                PublishSpeed(ctx, slowTurn.MaxSpeedKts);
                break;
        }
    }

    /// <summary>
    /// The target speed (kts) <paramref name="distToEndpointNm"/> short of the current endpoint, the corner's speed aimed
    /// <paramref name="tangentNm"/> short of it (zero where the node itself is the aim), every braking limit planned one tick
    /// ahead (<see cref="BrakingDistances"/>).
    /// </summary>
    private double ComputeTargetSpeed(PhaseContext ctx, double distToEndpointNm, double tangentNm, Func<int, bool> isHoldShortCleared)
    {
        double decelRate = DecelRateKts ?? CategoryPerformance.TaxiDecelRate(ctx.Category);
        bool stopCurveBinds = false;
        var distances = new BrakingDistances(distToEndpointNm, tangentNm, OneTickTravelNm(ctx));
        double brakingLimit = SlowdownDecelRateKts is { } slowdownRate
            ? SplitRateBrakingLimit(
                distances,
                isHoldShortCleared,
                (decelRate, slowdownRate),
                PlansStopsOnSubTicks ? ctx.DeltaSeconds : null,
                out stopCurveBinds
            )
            : SingleRateBrakingLimit(distances, isHoldShortCleared, decelRate, PlansStopsOnSubTicks ? ctx.DeltaSeconds : null);
        decelRate = SlowdownDecelRateKts ?? decelRate;

        // Quadratic scaling by heading error so the aircraft slows during
        // large re-alignments. On a Bézier this is ~1 (we write the exact
        // tangent heading each tick) so it is a no-op.
        double bearingDeg = HeadingScaleBearingDeg(ctx);
        double angleDiff = ctx.Aircraft.TrueHeading.AbsAngleTo(new TrueHeading(bearingDeg));
        double speedFraction = HeadingSpeedFraction(angleDiff);

        double headingCap = MaxSpeedKts * speedFraction;
        double target = Math.Min(headingCap, brakingLimit);

        // Short-connector transit: hold a steady low speed across a short straight bracketed by two fillet
        // corner arcs (a lane change like SFO A→F1→B) instead of accelerating up to the braking-curve ceiling
        // on the connector and slamming back down for the next turn — a real crew flows through as one
        // continuous low-speed maneuver (issue #236; aviation-reviewed).
        double connectorCap = _onShortConnector ? _connectorFlowSpeedKts : double.MaxValue;
        target = Math.Min(target, connectorCap);

        // Cap on the current corner arc: the local cornering speed ahead along the curve on the braking curve.
        double arcCap = BezierArcCapKts(decelRate);
        target = Math.Min(target, arcCap);

        // The stop rate is published only while the stop's curve is what sets the target.
        _stopCurveBinds = stopCurveBinds && (brakingLimit <= target);

        _diagBrakingLimitKts = brakingLimit;
        _diagArcCapKts = arcCap;

        if (Log.IsEnabled(LogLevel.Debug))
        {
            LogSpeedCaps(ctx, distToEndpointNm, target, headingCap, angleDiff, speedFraction, brakingLimit, connectorCap, arcCap);
        }

        return target;
    }

    /// <summary>
    /// The bearing (deg) the heading-error speed scaling measures the nose against: a Bézier's tangent, a flown lone bend's
    /// path tangent at the aircraft's foot (<see cref="LoneBendTangentDeg"/>), otherwise the bearing to the target node.
    /// </summary>
    private double HeadingScaleBearingDeg(PhaseContext ctx)
    {
        if (_currentPrimitive is PathPrimitiveBezier bezPrim)
        {
            return bezPrim.Curve.TangentBearing(_bezierT);
        }

        return LoneBendTangentDeg(ctx) ?? GeoMath.BearingTo(ctx.Aircraft.Position, new LatLon(TargetLat, TargetLon));
    }

    /// <summary>
    /// The path tangent (deg) at the aircraft's foot on a lone bend whose arc is flown this tick and whose arc the foot has
    /// reached and not passed (<see cref="LoneBendArc.TangentDegAt"/>); null otherwise. The bend behind comes first, until the
    /// foot passes its exit tangent point, then the bend ahead (the order <see cref="LoneBendSteerDeg"/> steers in). On the arc
    /// the target node swings abeam, so the bearing to it is no measure of the nose's error.
    /// </summary>
    private double? LoneBendTangentDeg(PhaseContext ctx)
    {
        if (_currentPrimitive is not PathPrimitiveStraight)
        {
            return null;
        }

        LatLon position = ctx.Aircraft.Position;
        return ArcTangentDegAt(FlownLoneBend(ctx, _loneBendBehind, ahead: false), position)
            ?? ArcTangentDegAt(FlownLoneBend(ctx, _loneBendAhead, ahead: true), position);
    }

    /// <summary>The path tangent (deg) of <paramref name="bend"/> at the foot of <paramref name="position"/> while that foot is on its arc.</summary>
    private static double? ArcTangentDegAt(LoneBendArc? bend, LatLon position) =>
        (bend is { } arc) && (arc.FootFt(position) is var footFt and >= 0.0) && (footFt <= arc.ArcFt) ? arc.TangentDegAt(footFt) : null;

    /// <summary>
    /// The fraction of <see cref="MaxSpeedKts"/> the heading-error speed scaling allows with the nose
    /// <paramref name="headingErrorDeg"/> off the bearing it measures against: 1 - (error / 90)², never below 3 %.
    /// </summary>
    internal static double HeadingSpeedFraction(double headingErrorDeg)
    {
        double normalized = Math.Clamp(headingErrorDeg / 90.0, 0.0, 1.0);
        return Math.Max(0.03, 1.0 - (normalized * normalized));
    }

    /// <summary>
    /// The braking-curve ceiling (kts) at <paramref name="decelRate"/> to the current node's required speed and every future
    /// constraint, which <see cref="BuildSpeedConstraints"/> back-propagated at the same rate. With
    /// <paramref name="subTickSeconds"/> set, each stop's curve is the sub-ticked one (<see cref="PlansStopsOnSubTicks"/>).
    /// </summary>
    private double SingleRateBrakingLimit(BrakingDistances distances, Func<int, bool> isHoldShortCleared, double decelRate, double? subTickSeconds)
    {
        double brakingLimit = CurveKts(_currentNodeRequiredSpeed, distances.NodeNm(_currentNodeRequiredSpeed), decelRate, subTickSeconds);

        foreach ((double pathDist, double reqSpeed, int nodeId, bool isBarStop, bool isArcEntry) in _speedConstraints)
        {
            if (isBarStop && isHoldShortCleared(nodeId))
            {
                continue;
            }
            double totalDist = distances.FutureNm(pathDist, reqSpeed, isArcEntry);
            double limit = CurveKts(reqSpeed, totalDist, decelRate, subTickSeconds);
            brakingLimit = Math.Min(brakingLimit, limit);
        }

        return brakingLimit;
    }

    /// <summary>
    /// The braking-curve speed (kts) <paramref name="distNm"/> before a point to be reached at <paramref name="reqSpeed"/>, at
    /// <paramref name="decelRate"/>: the continuous √(v² + 2ad), or, for a stop with <paramref name="subTickSeconds"/> set,
    /// the speed whose sub-ticked stop v²/2a + v·dt/2 is <paramref name="distNm"/> (<see cref="PlansStopsOnSubTicks"/>).
    /// </summary>
    internal static double CurveKts(double reqSpeed, double distNm, double decelRate, double? subTickSeconds)
    {
        if ((reqSpeed > 0.0) || (subTickSeconds is not { } dt))
        {
            return Math.Sqrt(reqSpeed * reqSpeed + 2.0 * decelRate * distNm * 3600.0);
        }

        double distKtSec = Math.Max(0.0, distNm) * 3600.0;
        double brakePerSubTick = decelRate * dt;
        return (-brakePerSubTick + Math.Sqrt((brakePerSubTick * brakePerSubTick) + (8.0 * decelRate * distKtSec))) / 2.0;
    }

    /// <summary>
    /// The braking-curve ceiling (kts) with <see cref="SlowdownDecelRateKts"/> set: each stop (a zero required speed) on its own
    /// curve at <paramref name="rates"/>' stop rate and each slowdown on its own curve at its slowdown rate.
    /// <see cref="BuildSpeedConstraints"/> skips its back-propagation in this mode, so every constraint keeps its own speed and
    /// the minimum over the individual curves is the plan. With <paramref name="subTickSeconds"/> set, each stop's curve is the
    /// sub-ticked one (<see cref="PlansStopsOnSubTicks"/>); the slowdowns keep the continuous curve.
    /// <paramref name="stopBinds"/> says whether a stop's curve set it.
    /// </summary>
    private double SplitRateBrakingLimit(
        BrakingDistances distances,
        Func<int, bool> isHoldShortCleared,
        (double Stop, double Slowdown) rates,
        double? subTickSeconds,
        out bool stopBinds
    )
    {
        double ConstraintCurveKts(double reqSpeed, double distNm) =>
            reqSpeed == 0
                ? CurveKts(0.0, Math.Max(0.0, distNm), rates.Stop, subTickSeconds)
                : CurveKts(reqSpeed, Math.Max(0.0, distNm), rates.Slowdown, null);

        double brakingLimit = ConstraintCurveKts(_currentNodeRequiredSpeed, distances.NodeNm(_currentNodeRequiredSpeed));
        stopBinds = _currentNodeRequiredSpeed <= 0.0;

        foreach ((double pathDist, double reqSpeed, int nodeId, bool isBarStop, bool isArcEntry) in _speedConstraints)
        {
            if (isBarStop && isHoldShortCleared(nodeId))
            {
                continue;
            }

            double limit = ConstraintCurveKts(reqSpeed, distances.FutureNm(pathDist, reqSpeed, isArcEntry));
            if (limit < brakingLimit)
            {
                brakingLimit = limit;
                stopBinds = reqSpeed == 0;
            }
        }

        return brakingLimit;
    }

    /// <summary>
    /// Per-tick speed-cap attribution: the target the navigator published and each of the four ceilings that
    /// could have produced it — the heading-error scaling of <see cref="MaxSpeedKts"/>, the back-propagated
    /// braking curve, the short-connector flow speed, and the current fillet arc's profile. <c>bind</c> names
    /// the one that won. Note that <see cref="TickStraight"/> clamps this target again afterwards (the
    /// re-acquire speed and the one-tick overshoot backstop), so its own <c>tgt</c> is the number that reaches
    /// <see cref="FlightPhysics"/>.
    /// </summary>
    private void LogSpeedCaps(
        PhaseContext ctx,
        double distToEndpointNm,
        double target,
        double headingCap,
        double angleDiff,
        double speedFraction,
        double brakingLimit,
        double connectorCap,
        double arcCap
    )
    {
        if (Log.IsEnabled(LogLevel.Debug))
        {
            Log.NavTNodeDistFtTarget(
                ctx.Aircraft.Callsign,
                ctx.ScenarioElapsedSeconds,
                TargetNodeId,
                distToEndpointNm * GeoMath.FeetPerNm,
                target,
                BindingCapName(headingCap, brakingLimit, connectorCap, arcCap),
                headingCap,
                MaxSpeedKts,
                angleDiff,
                speedFraction,
                brakingLimit,
                _currentNodeRequiredSpeed,
                CapText(connectorCap),
                CapText(arcCap)
            );
        }
    }

    /// <summary>A speed ceiling for the per-tick diagnostic, or <c>none</c> when that ceiling is not in play this tick.</summary>
    private static string CapText(double kts) => kts >= 1e6 ? "none" : kts.ToString("F1", System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>
    /// Which of the four per-tick speed ceilings produced the target this tick — the heading-error scaling of
    /// <see cref="MaxSpeedKts"/>, the back-propagated braking curve, the short-connector flow speed, or the
    /// current fillet arc's profile. Diagnostic only; ties resolve in that order.
    /// </summary>
    private static string BindingCapName(double headingCap, double brakingLimit, double connectorCap, double arcCap)
    {
        double min = Math.Min(Math.Min(headingCap, brakingLimit), Math.Min(connectorCap, arcCap));
        return min >= headingCap ? "heading"
            : min >= brakingLimit ? "braking"
            : min >= connectorCap ? "connector"
            : "arc";
    }

    /// <summary>
    /// The tightest of the braking curves onto the arc's remaining samples: each sample's local cornering
    /// speed, reachable from the aircraft's arc-length position at <paramref name="decelRateKtsPerSec"/>.
    /// The sample just behind the aircraft is included so the cap between two samples is the local one.
    /// </summary>
    private static double ArcProfileLimitKts(IReadOnlyList<GroundArc.SpeedSample> profile, double traveledFt, double decelRateKtsPerSec)
    {
        int first = 0;
        while (first + 1 < profile.Count && profile[first + 1].LengthFt <= traveledFt)
        {
            first++;
        }

        double limit = double.MaxValue;
        for (int i = first; i < profile.Count; i++)
        {
            double aheadNm = Math.Max(0.0, profile[i].LengthFt - traveledFt) / GeoMath.FeetPerNm;
            double reachKts = Math.Sqrt((profile[i].SpeedKts * profile[i].SpeedKts) + (2.0 * decelRateKtsPerSec * aheadNm * 3600.0));
            limit = Math.Min(limit, reachKts);
        }

        return limit;
    }

    /// <summary>
    /// The arc's <see cref="GroundArc.SpeedProfile"/> measured from the segment's from-node: the stored
    /// profile runs from <c>Nodes[0]</c>, so a reversed traversal mirrors it.
    /// </summary>
    private static IReadOnlyList<GroundArc.SpeedSample> OrientedProfile(GroundArc arc, DirectionalEdge edge, AircraftCategory category)
    {
        IReadOnlyList<GroundArc.SpeedSample> stored = arc.SpeedProfile(category);
        if (edge.FromNodeId == arc.Nodes[0].Id)
        {
            return stored;
        }

        double totalFt = stored[^1].LengthFt;
        var reversed = new GroundArc.SpeedSample[stored.Count];
        for (int i = 0; i < stored.Count; i++)
        {
            GroundArc.SpeedSample mirror = stored[stored.Count - 1 - i];
            reversed[i] = new GroundArc.SpeedSample(totalFt - mirror.LengthFt, mirror.SpeedKts);
        }

        return reversed;
    }

    /// <summary>
    /// Detect a <em>short connector</em>: the current straight segment sits in a straight run bracketed on
    /// both ends by a turn (a fillet <see cref="GroundArc"/> or a &gt; <see cref="ConnectorCornerThresholdDeg"/>
    /// heading change between straights) whose total length is at most <see cref="ShortConnectorMaxLenFt"/> —
    /// a lane change across parallel taxiways via a short cross taxiway (SFO A→F1→B). Sets
    /// <see cref="_onShortConnector"/> and <see cref="_connectorFlowSpeedKts"/> (the higher of the two
    /// bracketing corners' comfortable speeds) so the aircraft flows through at a steady low speed rather than
    /// accelerating on the short straight and braking back down for the next turn (issue #236).
    ///
    /// <para>
    /// Only straight segments qualify — an arc already self-caps via its own max-safe-speed. The cap is
    /// self-limiting: a gentle bracketing turn yields a high (no-op) flow speed, so the length window alone
    /// never slows a run; only genuinely sharp corners (the ~90° lane-change turns) pull the cap down. Both
    /// ends must be a turn, so a single corner or a from-rest spot-exit pivot (one turn, then a long straight)
    /// is unaffected. Direction-agnostic — an S-turn (lane change) and a compounding turn both benefit.
    /// Recomputed each call, so it round-trips through a snapshot for free.
    /// </para>
    /// </summary>
    private void DetectShortConnector(TaxiRoute route, PhaseContext ctx, TaxiRouteSegment seg)
    {
        _onShortConnector = false;
        _connectorFlowSpeedKts = double.MaxValue;

        if (seg.Edge.Edge is GroundArc)
        {
            return;
        }

        double runFt = seg.Edge.DistanceNm * GeoMath.FeetPerNm;

        double? behindSpeed = FindBracketingCornerSpeed(route, ctx, route.CurrentSegmentIndex, dir: -1, ref runFt);
        if (behindSpeed is null)
        {
            return;
        }

        double? aheadSpeed = FindBracketingCornerSpeed(route, ctx, route.CurrentSegmentIndex, dir: +1, ref runFt);
        if (aheadSpeed is null)
        {
            return;
        }

        _onShortConnector = true;
        _connectorFlowSpeedKts = Math.Max(behindSpeed.Value, aheadSpeed.Value);

        Log.NavShortConnectorTransitSegRunFt(route.CurrentSegmentIndex, route.Segments.Count, runFt, _connectorFlowSpeedKts);
    }

    /// <summary>
    /// Walk from <paramref name="idx"/> in direction <paramref name="dir"/> (-1 behind, +1 ahead) over
    /// straight continuation segments, adding their length to <paramref name="runFt"/>, until the bracketing
    /// turn: a <see cref="GroundArc"/> neighbor (→ its <see cref="GroundArc.MaxSafeSpeedKts"/>) or a
    /// &gt; <see cref="ConnectorCornerThresholdDeg"/> heading change at the intervening node
    /// (→ <see cref="CategoryPerformance.CornerSpeedForAngle"/>). Returns that corner's comfortable speed, or
    /// null when the run runs off the route (no bracketing turn) or exceeds <see cref="ShortConnectorMaxLenFt"/>.
    /// </summary>
    private static double? FindBracketingCornerSpeed(TaxiRoute route, PhaseContext ctx, int idx, int dir, ref double runFt)
    {
        int i = idx;
        while (true)
        {
            // The run is already longer than a connector, so whatever brackets it no longer matters: a genuine straight
            // segment exists and the normal accelerate-then-brake profile is correct. This has to be tested BEFORE the
            // bracket lookups below, each of which returns a corner speed directly — testing only after extending the
            // run let a single long segment bracketed by two corners escape the window entirely, pinning the whole leg
            // at cornering speed.
            if (runFt > ShortConnectorMaxLenFt)
            {
                return null;
            }

            int next = i + dir;
            if (next < 0 || next >= route.Segments.Count)
            {
                return null;
            }

            TaxiRouteSegment neighbor = route.Segments[next];
            if (neighbor.Edge.Edge is GroundArc arc)
            {
                return arc.MaxSafeSpeedKts(ctx.Category);
            }

            // Turn angle at the node between segment i and its neighbor. SingleCornerTurnAngle(route, k) reads
            // the turn at the node ending segment k, so index by the lower of the two segments.
            double turn = SingleCornerTurnAngle(route, dir < 0 ? next : i);
            if (turn > ConnectorCornerThresholdDeg)
            {
                // A sharp corner (over the entry-alignment threshold) is rounded by a main-gear-turn-radius
                // slow-turn at ~TurnRateLimitedSpeedKts (3.10 kt for a jet's 25 ft radius), well below the angle-only comfort
                // cap; a gentler one is taken at the angle comfort speed. Use the actual traversal speed so
                // the whole connector holds one steady low speed rather than surging between the turns.
                return turn > EntryAlignmentThresholdDeg
                    ? CategoryPerformance.TurnRateLimitedSpeedKts(ctx.Category, MainGearRadiusFt(ctx))
                    : CategoryPerformance.CornerSpeedForAngle(ctx.Category, turn);
            }

            // Straight continuation — extend the run and keep walking outward. The loop head re-tests the length.
            runFt += neighbor.Edge.DistanceNm * GeoMath.FeetPerNm;
            i = next;
        }
    }

    /// <summary>
    /// Re-plan the speed profile for the segment already in progress, after the owning phase changed an input to
    /// it — a takeoff clearance that arrives mid-segment clears the bar the route ends at, and the stop planned
    /// for it has to go now rather than at the next node. Deliberately narrower than <see cref="SetupSegment"/>,
    /// which would rebuild the path primitive and rewind arc playback to the segment start.
    /// </summary>
    internal void RefreshSpeedConstraints(TaxiRoute route, PhaseContext ctx, Func<int, bool> isHoldShortCleared) =>
        BuildSpeedConstraints(route, ctx, isHoldShortCleared);

    /// <summary>
    /// The current target's own bar. The owning phase aims the target at a stop that lies on this segment; one set back
    /// past the segment's start is not aimed at, so brake for it here, at its (negative) distance before the node.
    /// </summary>
    private void AddSetBackStopAtTarget(TaxiRoute route, TaxiRouteSegment seg)
    {
        if (
            (seg.ToNodeId == TargetNodeId)
            && (route.HoldAtNextPass(TargetNodeId) is { } bar)
            && !route.StopLiesOnSegment(route.CurrentSegmentIndex, bar)
        )
        {
            _speedConstraints.Add((-StopDistanceBeforeNodeNm(route, route.CurrentSegmentIndex, bar), 0, TargetNodeId, true, false));
        }
    }

    /// <summary>
    /// The zero for the first uncleared bar ahead, the far node of segment <paramref name="barSegmentIndex"/> at
    /// <paramref name="nodeDistNm"/>. The stop is the bar's painted position, which can sit several segments back from the
    /// junction it protects, so it may land before constraints already collected — or before the current segment's end,
    /// at a negative distance — and the list is re-sorted for the backward propagation.
    /// </summary>
    private void AddStopAtFutureBar(TaxiRoute route, int barSegmentIndex, double nodeDistNm)
    {
        int nodeId = route.Segments[barSegmentIndex].ToNodeId;
        double beforeNodeNm = route.HoldAtSegmentEnd(barSegmentIndex) is { } bar ? StopDistanceBeforeNodeNm(route, barSegmentIndex, bar) : 0.0;
        _speedConstraints.Add((nodeDistNm - beforeNodeNm, 0, nodeId, true, false));
        _speedConstraints.Sort((a, b) => a.PathDistNm.CompareTo(b.PathDistNm));
    }

    /// <summary>
    /// Where the braking curve for <paramref name="bar"/> reaches zero, in nm before its node: the stop itself when it lies
    /// on the bar's own segment (the phase aims there and takes the hold on arrival), else the stop less
    /// <see cref="SetBackStopMarginFt"/>.
    /// </summary>
    private static double StopDistanceBeforeNodeNm(TaxiRoute route, int barSegmentIndex, HoldShortPoint bar)
    {
        double setbackNm = route.HoldShortSetbackNm(barSegmentIndex, bar);
        return route.StopLiesOnSegment(barSegmentIndex, bar) ? setbackNm : setbackNm + (SetBackStopMarginFt / GeoMath.FeetPerNm);
    }

    /// <summary>
    /// The lone bend behind's curve speed (<see cref="LoneBendArc.CapKts"/>) while the foot is still on its arc, so the arc's
    /// second half is flown at the speed its first half was entered at; unbounded otherwise.
    /// </summary>
    private double LoneBendSpeedCapKts(PhaseContext ctx) =>
        (FlownLoneBend(ctx, _loneBendBehind, ahead: false) is { } behind) && (behind.FootFt(ctx.Aircraft.Position) < behind.ArcFt)
            ? behind.CapKts(ctx.Category)
            : double.MaxValue;

    /// <summary>
    /// The curve speed cap (kts) at the node where segment <paramref name="turnNodeSegIdx"/> ends, between two straight
    /// segments: a lone bend's arc speed (<see cref="LoneBendArc.CapKts"/>) at a lone bend, else the 3-node curve cap
    /// (<see cref="ChordChainPursuit.NodeCapKts"/>); unbounded at the route end, beside an arc, or at a node that is not gentle.
    /// </summary>
    private static double GentleNodeCapKts(TaxiRoute route, int turnNodeSegIdx, AircraftCategory category)
    {
        if (turnNodeSegIdx + 1 >= route.Segments.Count)
        {
            return double.MaxValue;
        }

        if (LoneBendArc.At(route, turnNodeSegIdx) is { } bend)
        {
            return bend.CapKts(category);
        }

        DirectionalEdge into = route.Segments[turnNodeSegIdx].Edge;
        DirectionalEdge outOf = route.Segments[turnNodeSegIdx + 1].Edge;
        return (into.Edge is GroundArc) || (outOf.Edge is GroundArc)
            ? double.MaxValue
            : ChordChainPursuit.NodeCapKts(
                into.FromNode.Position,
                into.ToNode.Position,
                outOf.ToNode.Position,
                SingleCornerTurnAngle(route, turnNodeSegIdx)
            );
    }

    private void BuildSpeedConstraints(TaxiRoute route, PhaseContext ctx, Func<int, bool> isHoldShortCleared)
    {
        _speedConstraints.Clear();
        _targetHasHoldShort = route.HoldOfNode(TargetNodeId) is not null;

        TaxiRouteSegment? seg = route.CurrentSegment;
        if (seg is null)
        {
            return;
        }

        bool isLastSegment = route.CurrentSegmentIndex + 1 >= route.Segments.Count;

        _cornerRoundingRadiusFt = MainGearRadiusFt(ctx);

        // A corner arc must never be flown faster than its local cornering speed anywhere along it — the
        // braking curve only treats it as a future approach limit, so hold the current arc to its own profile.
        _currentArcProfile = seg.Edge.Edge is GroundArc currentArc ? OrientedProfile(currentArc, seg.Edge, ctx.Category) : null;

        DetectShortConnector(route, ctx, seg);

        bool stopsAtTarget = !isHoldShortCleared(TargetNodeId);
        if (stopsAtTarget)
        {
            _currentNodeRequiredSpeed = 0;
            _nextSegmentBearing = null;
            _routeWalkLegs = null;
            _nextSegmentIsArc = false;
            _nextSegmentIsShort = false;
            AddSetBackStopAtTarget(route, seg);
        }
        else if (!isLastSegment)
        {
            int nextIdx = route.CurrentSegmentIndex + 1;
            TaxiRouteSegment nextSeg = route.Segments[nextIdx];
            double turnAngle = SingleCornerTurnAngle(route, route.CurrentSegmentIndex);
            (double intoNm, double outNm) = CornerLegsNm(route, route.CurrentSegmentIndex, turnAngle);
            _nextSegmentBearing = nextSeg.Edge.DepartureBearing;
            _routeWalkLegs = BuildRouteWalkLegs(route);
            _nextSegmentIsArc = nextSeg.Edge.Edge is GroundArc;
            _nextSegmentIsShort = nextSeg.Edge.DistanceNm < NodeArrivalThresholdNm;

            // Adaptive rounding radius for the corner at this segment's end (matches the entry-alignment
            // radius the next segment's setup will use): tighten when the approach/departure legs are
            // shorter than the comfortable tangent so the rounding arc exits on the outgoing centerline.
            if (!_nextSegmentIsArc)
            {
                double deflectionDeg = GeoMath.AbsBearingDifference(seg.Edge.DepartureBearing, nextSeg.Edge.DepartureBearing);
                _cornerRoundingRadiusFt = AdaptiveCornerRadiusFt(
                    ctx.Category,
                    ctx.Aircraft.AircraftType,
                    deflectionDeg,
                    seg.Edge.DistanceNm * GeoMath.FeetPerNm,
                    nextSeg.Edge.DistanceNm * GeoMath.FeetPerNm
                );
            }

            _currentNodeRequiredSpeed = Math.Min(
                CurrentCornerSpeedKts(ctx.Category, turnAngle, intoNm, outNm),
                GentleNodeCapKts(route, route.CurrentSegmentIndex, ctx.Category)
            );
        }
        else
        {
            _currentNodeRequiredSpeed = RouteEndSpeedKts;
            _nextSegmentBearing = null;
            _routeWalkLegs = null;
            _nextSegmentIsArc = false;
            _nextSegmentIsShort = false;
        }

        BuildSteeringGeometry(route, isHoldShortCleared, stopsAtTarget || isLastSegment);

        // Forward walk: collect future speed constraints. Nothing past a target the aircraft must stop at is planned: the
        // owning phase aims the target at the bar's painted stop, which sits back from the node, so a later stop measured
        // from the node lands behind it and brakes the aircraft short of the bar it must hold at. Skipping it is safe:
        // every constraint at or past a zero at the target is dominated by that zero, so only the frame-mismatched stops
        // this guards against could ever bind.
        if (stopsAtTarget)
        {
            Log.NavTargetNodeIsAStop(ctx.Aircraft.Callsign, TargetNodeId);
        }
        else
        {
            AddForwardConstraints(route, ctx, isHoldShortCleared);
        }

        // With a separate slowdown rate each constraint keeps its own speed: SplitRateBrakingLimit plans every one on its own
        // curve at its own rate, which is what back-propagating at one rate would otherwise compute.
        if (SlowdownDecelRateKts is not null)
        {
            return;
        }

        BackPropagateConstraints(DecelRateKts ?? CategoryPerformance.TaxiDecelRate(ctx.Category));
    }

    /// <summary>
    /// The speed (kts) of the corner at the current segment's end, turning <paramref name="turnAngleDeg"/> between legs
    /// <paramref name="intoNm"/> and <paramref name="outNm"/> long. A slow-turn corner (<see cref="IsSlowTurnCorner"/>) is
    /// entered at its arc's own turn-rate-limited speed for the radius it will be rounded on
    /// (<see cref="_cornerRoundingRadiusFt"/>), which the straight's braking curve aims at the tangent point where the arc
    /// begins; any other corner keeps <see cref="CornerSpeed"/>. A reversal keeps the corner speed here: on a taxiway it is
    /// flown as a turn about at its own pivot speed, and on a ramp, apron or stand lead-in it is rounded (its entry speed is
    /// booked separately).
    /// </summary>
    private double CurrentCornerSpeedKts(AircraftCategory category, double turnAngleDeg, double intoNm, double outNm) =>
        IsSlowTurnCorner(turnAngleDeg, _nextSegmentIsArc)
            ? CategoryPerformance.ArcSpeedForRadiusKts(category, _cornerRoundingRadiusFt)
            : CornerSpeed(category, turnAngleDeg, intoNm, outNm);

    /// <summary>
    /// Whether a corner turning <paramref name="turnAngleDeg"/> is a slow-turn corner, entered at its arc's turn-rate-limited
    /// speed: over <see cref="EntryAlignmentThresholdDeg"/>, under <see cref="ReversalEntryThresholdDeg"/>, and onto a
    /// straight rather than an arc (<paramref name="nextIsArc"/>).
    /// </summary>
    private static bool IsSlowTurnCorner(double turnAngleDeg, bool nextIsArc) =>
        (turnAngleDeg > EntryAlignmentThresholdDeg) && (turnAngleDeg < ReversalEntryThresholdDeg) && !nextIsArc;

    /// <summary>
    /// The backward propagation of <see cref="BuildSpeedConstraints"/>: a kinematic decel curve between adjacent constraints,
    /// then the first future constraint folded back into the current node's required speed.
    /// </summary>
    private void BackPropagateConstraints(double decelRate)
    {
        for (int i = _speedConstraints.Count - 2; i >= 0; i--)
        {
            (double dist, double speed, int nodeId, bool isBarStop, bool isArcEntry) = _speedConstraints[i];
            (double nextDist, double nextSpeed, int _, bool _, bool _) = _speedConstraints[i + 1];
            double legDist = nextDist - dist;
            double backProp = Math.Sqrt(nextSpeed * nextSpeed + 2.0 * decelRate * legDist * 3600.0);
            if (backProp < speed)
            {
                _speedConstraints[i] = (dist, backProp, nodeId, isBarStop, isArcEntry);
            }
        }

        if (_speedConstraints.Count > 0)
        {
            (double firstDist, double firstSpeed, int _, bool _, bool _) = _speedConstraints[0];
            double backProp = Math.Sqrt(firstSpeed * firstSpeed + 2.0 * decelRate * Math.Max(0.0, firstDist) * 3600.0);
            if (backProp < _currentNodeRequiredSpeed)
            {
                _currentNodeRequiredSpeed = backProp;
            }
        }
    }

    /// <summary>
    /// The forward walk of <see cref="BuildSpeedConstraints"/>: one constraint per profile sample of each future arc, one per
    /// future node's corner speed, and 0 at the first uncleared hold-short's painted stop (then the walk ends). Only run when
    /// the target itself is not a stop (see <see cref="BuildSpeedConstraints"/>).
    /// </summary>
    private void AddForwardConstraints(TaxiRoute route, PhaseContext ctx, Func<int, bool> isHoldShortCleared)
    {
        double cumulativeDistNm = 0;
        for (int i = route.CurrentSegmentIndex + 1; i < route.Segments.Count; i++)
        {
            TaxiRouteSegment futureSeg = route.Segments[i];
            cumulativeDistNm += futureSeg.Edge.DistanceNm;

            if (futureSeg.Edge.Edge is GroundArc futureArc)
            {
                // One constraint per profile sample, so the braking curve targets the arc's local cornering
                // speed where the curve is actually tight rather than its tightest point at the entry.
                double arcStartDist = cumulativeDistNm - futureSeg.Edge.DistanceNm;
                foreach (GroundArc.SpeedSample sample in OrientedProfile(futureArc, futureSeg.Edge, ctx.Category))
                {
                    if (sample.SpeedKts < MaxSpeedKts)
                    {
                        _speedConstraints.Add(
                            (arcStartDist + (sample.LengthFt / GeoMath.FeetPerNm), sample.SpeedKts, futureSeg.Edge.FromNodeId, false, true)
                        );
                    }
                }
            }

            if (!isHoldShortCleared(futureSeg.ToNodeId))
            {
                AddStopAtFutureBar(route, i, cumulativeDistNm);
                break;
            }

            (double reqSpeed, double atNm, bool isArcEntry) =
                (i + 1 < route.Segments.Count)
                    ? FutureCornerConstraint(route, ctx, i, cumulativeDistNm)
                    : (RouteEndSpeedKts, cumulativeDistNm, false);
            if (reqSpeed < MaxSpeedKts)
            {
                _speedConstraints.Add((atNm, reqSpeed, futureSeg.ToNodeId, false, isArcEntry));
            }
        }
    }

    /// <summary>
    /// The speed (kts) of the future corner where segment <paramref name="segIdx"/> ends, <paramref name="nodeDistNm"/> along
    /// the route, and the distance it applies at. A slow-turn corner (over <see cref="EntryAlignmentThresholdDeg"/> and under
    /// <see cref="ReversalEntryThresholdDeg"/>, onto a straight) is entered at its arc's turn-rate-limited speed for the planned
    /// adaptive radius, at the tangent point short of the node where that arc begins when a straight leads into it; any other
    /// corner keeps <see cref="CornerSpeed"/> at the node. A reversal keeps the corner speed here: on a taxiway it is flown as
    /// a turn about at its own pivot speed, and on a ramp, apron or stand lead-in it is rounded (its entry speed is booked
    /// separately). <c>IsArcEntry</c> says it is the slow-turn arc's entry speed, which the braking curve plans one tick ahead.
    /// </summary>
    private static (double SpeedKts, double AtNm, bool IsArcEntry) FutureCornerConstraint(
        TaxiRoute route,
        PhaseContext ctx,
        int segIdx,
        double nodeDistNm
    )
    {
        TaxiRouteSegment seg = route.Segments[segIdx];
        TaxiRouteSegment next = route.Segments[segIdx + 1];
        double turnAngle = SingleCornerTurnAngle(route, segIdx);
        if (!IsSlowTurnCorner(turnAngle, next.Edge.Edge is GroundArc))
        {
            (double intoNm, double outNm) = CornerLegsNm(route, segIdx, turnAngle);
            double loneBendTangentNm = (LoneBendArc.At(route, segIdx)?.TangentFt ?? 0.0) / GeoMath.FeetPerNm;
            return (
                Math.Min(CornerSpeed(ctx.Category, turnAngle, intoNm, outNm), GentleNodeCapKts(route, segIdx, ctx.Category)),
                nodeDistNm - loneBendTangentNm,
                false
            );
        }

        double deflectionDeg = GeoMath.AbsBearingDifference(seg.Edge.DepartureBearing, next.Edge.DepartureBearing);
        double radiusFt = AdaptiveCornerRadiusFt(
            ctx.Category,
            ctx.Aircraft.AircraftType,
            deflectionDeg,
            seg.Edge.DistanceNm * GeoMath.FeetPerNm,
            next.Edge.DistanceNm * GeoMath.FeetPerNm
        );
        bool roundedFromAStraight = (seg.Edge.Edge is not GroundArc) && (route.HoldOfNode(seg.ToNodeId) is null);
        double tangentNm = roundedFromAStraight ? Math.Min(RoundedCornerTangentNm(radiusFt, deflectionDeg), seg.Edge.DistanceNm) : 0.0;
        return (CategoryPerformance.ArcSpeedForRadiusKts(ctx.Category, radiusFt), nodeDistNm - tangentNm, true);
    }

    /// <summary>
    /// Apply the <see cref="MinSpeedKts"/> floor then clamp by the conflict/airport
    /// <see cref="AircraftState.GroundSpeedLimit"/> ceiling. The ceiling always wins (a conflict-imposed
    /// stop overrides the crossing floor); the floor only lifts the requested speed when no ceiling binds.
    ///
    /// <para>The floor is itself capped by <see cref="CurrentCurveCapKts"/>: a runway crossing's 15 kt no-stop
    /// floor is not licence to corner, and the tail-clearance extension past the exit bar routinely takes a whole
    /// fillet. Driving a 22-72 ft corner at 15 kt is several times the lateral-acceleration budget
    /// <see cref="GroundArc.SafeSpeedForRadiusKts"/> allows, so on a curve the floor never exceeds what the curve
    /// itself permits.</para>
    /// </summary>
    private double ClampBySpeedLimit(PhaseContext ctx, double requested)
    {
        double floored = Math.Max(requested, Math.Min(MinSpeedKts, CurrentCurveCapKts(ctx)));
        return ctx.Aircraft.Ground.SpeedLimit is { } limit ? Math.Min(floored, limit) : floored;
    }

    /// <summary>
    /// The cornering cap (kts) of the primitive being played right now: the active Bézier's arc-speed profile
    /// limit at the distance travelled along it (the same limit <see cref="ComputeTargetSpeed"/> applies), a
    /// slow turn's own <see cref="PathPrimitiveSlowTurn.MaxSpeedKts"/>, and <see cref="double.MaxValue"/> on a
    /// straight, which has no curvature to cap anything.
    /// </summary>
    private double CurrentCurveCapKts(PhaseContext ctx)
    {
        if (_currentPrimitive is PathPrimitiveBezier)
        {
            return BezierArcCapKts(SlowdownDecelRateKts ?? DecelRateKts ?? CategoryPerformance.TaxiDecelRate(ctx.Category));
        }

        return _currentPrimitive is PathPrimitiveSlowTurn slowTurn ? slowTurn.MaxSpeedKts : double.MaxValue;
    }

    /// <summary>
    /// The arc-speed profile limit (kts) of the Bézier being played, at the distance travelled along it; <see cref="double.MaxValue"/>
    /// when the current primitive is not a Bézier or its segment carries no profile. The profile belongs to the curve:
    /// a fillet flown as the straight an aimed alignment arc rolled out on (<see cref="InstallAimedLineOverFillet"/>)
    /// corners nowhere, so its profile caps nothing.
    /// </summary>
    private double BezierArcCapKts(double decelRateKtsPerSec) =>
        (_currentPrimitive is PathPrimitiveBezier) && (_currentArcProfile is { } arcProfile)
            ? ArcProfileLimitKts(arcProfile, _bezierTraveledFt, decelRateKtsPerSec)
            : double.MaxValue;

    /// <summary>
    /// The navigator's only speed-publishing site: physics owns ground speed, and it needs the braking
    /// rate alongside the target or it closes the gap at the category default. Routing every tick path
    /// through here is what stops a future site from publishing a target without its rate. Clamping is
    /// idempotent, so a caller that already capped by the speed limit may pass the capped value.
    /// </summary>
    private void PublishSpeed(PhaseContext ctx, double targetKts)
    {
        RequestedSpeedKts = targetKts;
        ctx.Targets.TargetSpeed = ClampBySpeedLimit(ctx, targetKts);
        ctx.Targets.DesiredDecelRate = ((SlowdownDecelRateKts is { } slowdownRate) && !_stopCurveBinds) ? slowdownRate : DecelRateKts;
    }

    /// <summary>
    /// Comfortable taxi speed (kts) through a single corner of <paramref name="turnAngleDeg"/> between legs
    /// of <paramref name="intoNm"/> and <paramref name="outNm"/>. The lower of an angle-based comfort cap
    /// (<see cref="CategoryPerformance.CornerSpeedForAngle"/>) and a turn-rate-feasibility cap: rotating
    /// <c>θ</c>° across distance <c>L</c> at the gear-limited ground turn rate <c>ω</c> needs
    /// <c>θ·v/L ≤ ω</c>, i.e. <c>v ≤ ω·L/θ</c>; the <c>½·L</c> centres the rounding on the vertex.
    ///
    /// <para>
    /// The feasibility cap is what gives a chord-chain ramp curve (a polyline of shallow per-bend kinks the
    /// fillet generator could not widen into one arc) a realistic aggregate speed: each kink's short leg
    /// drives the cap down even though its angle is gentle, so the chain self-limits to the curve's true
    /// safe speed. It MUST therefore apply across the whole shallow-angle range, not just sharp corners —
    /// a 50 ft-radius / 90° apron curve subdivided into ~10° chords is comfortable at ~9 kt
    /// (0.13 g lateral-accel), not the 30 kt the angle cap alone would allow. On a real arc-derived chain the
    /// cap reduces to <c>v = ω·r</c> (chord length <c>L ≈ R·θ</c> cancels <c>θ</c>), so it is invariant to
    /// chord count and converges on the same physical limit a genuine arc carries via
    /// <see cref="GroundArc.MaxSafeSpeedKts"/>. On an isolated gentle kink over a long leg the cap is a no-op
    /// (<c>ω·½L/θ</c> ≫ taxi speed, so the <c>min</c> keeps taxi speed).
    /// </para>
    /// </summary>
    public static double CornerSpeed(AircraftCategory cat, double turnAngleDeg, double intoNm, double outNm)
    {
        double angleCap = CategoryPerformance.CornerSpeedForAngle(cat, turnAngleDeg);

        // Near-collinear chords (arc tessellation, dead-straight legs): no meaningful turn, and dividing by
        // a near-zero angle would blow up. Everything above this gets the feasibility cap — including the
        // shallow (sub-30°) bends a chord-chain ramp curve is built from.
        if (turnAngleDeg <= NearCollinearAngleDeg)
        {
            return angleCap;
        }

        double lFt = Math.Min(intoNm, outNm) * GeoMath.FeetPerNm;
        double feasibleFtPerSec = CategoryPerformance.GroundTurnRate(cat) * (0.5 * lFt) / turnAngleDeg;
        double feasibleKts = feasibleFtPerSec * 3600.0 / GeoMath.FeetPerNm;
        return Math.Max(Math.Min(angleCap, feasibleKts), CategoryPerformance.SlowTurnSpeedKts);
    }

    /// <summary>
    /// Turn angle (deg) at the node where <paramref name="turnNodeSegIdx"/> ends — the single corner
    /// between this segment's arrival bearing and the next segment's departure bearing. The fillet generator
    /// emits proper arcs for real corners, so there is no fillet chord-chain to aggregate: the corner the
    /// aircraft actually turns is the one between the two adjacent segments.
    /// </summary>
    private static double SingleCornerTurnAngle(TaxiRoute route, int turnNodeSegIdx)
    {
        int nextIdx = turnNodeSegIdx + 1;
        if (nextIdx >= route.Segments.Count)
        {
            return 0;
        }

        TaxiRouteSegment thisSeg = route.Segments[turnNodeSegIdx];
        TaxiRouteSegment nextSeg = route.Segments[nextIdx];
        return GeoMath.AbsBearingDifference(thisSeg.Edge.ArrivalBearing, nextSeg.Edge.DepartureBearing);
    }

    /// <summary>
    /// The legs a gentle bend's turn-rate cap is sized from: the straight run either side of the bend, so a
    /// split node (a fillet tangent cut) a few feet off the bend does not read as the bend's whole room. A bend
    /// at or above the fillet collinearity threshold, or one whose adjacent segment is an arc, keeps its raw legs.
    /// </summary>
    private static (double IntoNm, double OutNm) CornerLegsNm(TaxiRoute route, int turnNodeSegIdx, double turnAngleDeg)
    {
        int nextIdx = turnNodeSegIdx + 1;
        double intoNm = route.Segments[turnNodeSegIdx].Edge.DistanceNm;
        if (nextIdx >= route.Segments.Count)
        {
            return (intoNm, 0);
        }

        double outNm = route.Segments[nextIdx].Edge.DistanceNm;
        if (turnAngleDeg >= FilletConstants.CollinearThresholdDeg)
        {
            return (intoNm, outNm);
        }

        if ((route.Segments[turnNodeSegIdx].Edge.Edge is GroundArc) || (route.Segments[nextIdx].Edge.Edge is GroundArc))
        {
            return (intoNm, outNm);
        }

        return (intoNm + CollinearRunNm(route, turnNodeSegIdx - 1, -1), outNm + CollinearRunNm(route, nextIdx + 1, 1));
    }

    /// <summary>
    /// Straight run (nm) from segment <paramref name="startIdx"/>, walking by <paramref name="step"/> (+1 forward
    /// along the route, −1 backward): it sums each straight segment until the node it crosses turns more than
    /// <see cref="NearCollinearAngleDeg"/>, the segment is an arc, or the route ends.
    /// </summary>
    private static double CollinearRunNm(TaxiRoute route, int startIdx, int step)
    {
        double nm = 0;
        for (int j = startIdx; (j >= 0) && (j < route.Segments.Count); j += step)
        {
            int nodeIdx = step < 0 ? j : j - 1;
            if (route.Segments[j].Edge.Edge is GroundArc)
            {
                break;
            }

            if (SingleCornerTurnAngle(route, nodeIdx) > NearCollinearAngleDeg)
            {
                break;
            }

            nm += route.Segments[j].Edge.DistanceNm;
        }

        return nm;
    }

    /// <summary>
    /// Clears the per-tick speed-cap diagnostics, so a tick whose path computes no ceiling reports it unset
    /// (<see cref="double.MaxValue"/>) rather than the value the previous tick left. Called at the start of every
    /// tick path that publishes a <see cref="NavTickDiag"/>.
    /// </summary>
    private void ResetDiagCaps()
    {
        _diagBrakingLimitKts = double.MaxValue;
        _diagArcCapKts = double.MaxValue;
    }

    private void UpdateDiag(PhaseContext ctx, double distNm, double bearingDeg, double targetSpeed, bool onArc)
    {
        double angleDiff = ctx.Aircraft.TrueHeading.AbsAngleTo(new TrueHeading(bearingDeg));
        var diag = new NavTickDiag(
            TargetNodeId: TargetNodeId,
            DistToTargetNm: distNm,
            BearingToTargetDeg: bearingDeg,
            AngleDiffDeg: angleDiff,
            TargetSpeedKts: targetSpeed,
            BrakingLimitKts: _diagBrakingLimitKts,
            ArcSpeedLimitKts: _diagArcCapKts,
            OnArc: onArc,
            NodeRequiredSpeedKts: _currentNodeRequiredSpeed,
            PathDeviationFt: 0.0,
            SegFromLat: _segmentFromLat,
            SegFromLon: _segmentFromLon
        );
        LastTickDiag = diag;
        ctx.Aircraft.Ground.LastNavDiag = diag;
    }
}

internal static partial class GroundNavigatorSpeedLog
{
    [LoggerMessage(
        Level = LogLevel.Debug,
        Message = "[Nav] {Callsign} t={Elapsed:F2}: node={Node} dist={DistFt:F0}ft target={Target:F1} bind={Bind} "
            + "heading={HeadingCap:F1} (max={Max:F1} err={AngleDiff:F0}deg frac={Frac:F2}) "
            + "braking={Braking:F1} (nodeReq={NodeReq:F1}) connector={Connector} arc={Arc}"
    )]
    internal static partial void NavTNodeDistFtTarget(
        this ILogger logger,
        string callsign,
        double elapsed,
        int node,
        double distFt,
        double target,
        string bind,
        double headingCap,
        double max,
        double angleDiff,
        double frac,
        double braking,
        double nodeReq,
        string connector,
        string arc
    );

    [LoggerMessage(Level = LogLevel.Debug, Message = "[Nav] short-connector transit seg={SegIdx}/{Total} runFt={Run:F0} flowKts={Flow:F1}")]
    internal static partial void NavShortConnectorTransitSegRunFt(this ILogger logger, int segIdx, int total, double run, double flow);

    [LoggerMessage(Level = LogLevel.Debug, Message = "[Nav] {Callsign}: target node {Node} is a stop; no constraint past it is planned")]
    internal static partial void NavTargetNodeIsAStop(this ILogger logger, string callsign, int node);
}
