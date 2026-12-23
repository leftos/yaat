using Microsoft.Extensions.Logging;
using Yaat.Sim.Data.Airport;

namespace Yaat.Sim.Phases.Ground;

/// <summary>Sets up each route segment: compiles its primitive, gates entry alignment and logs the setup.</summary>
public sealed partial class GroundNavigator
{
    public void SetupSegment(TaxiRoute route, PhaseContext ctx, Func<int, bool> isHoldShortCleared)
    {
        TaxiRouteSegment? seg = route.CurrentSegment;
        if (seg is null)
        {
            return;
        }

        _segmentFromNodeId = seg.FromNodeId;
        if (TryResumeRestoredPlayback(route, seg, ctx, isHoldShortCleared))
        {
            return;
        }

        if (TryRebuildAimedLine(route, seg, ctx, isHoldShortCleared))
        {
            return;
        }

        PathPrimitive segmentPrimitive = PathPrimitiveBuilder.FromSegment(seg);

        // The line the straight just ended was held on, read before the set-up re-anchors it: a node turn laid from a turn
        // about's offset line measures where the node lies along it. Null when the straight was not held off the centreline.
        double offsetLineFt = _turnAboutRollOutOffsetFt;
        TrueHeading? heldLine = HeldOffsetLineBearing();
        GroundNode from = seg.Edge.FromNode;
        GroundNode to = seg.Edge.ToNode;
        TargetNodeId = seg.ToNodeId;
        TargetLat = to.Position.Lat;
        TargetLon = to.Position.Lon;
        _segmentFromLat = from.Position.Lat;
        _segmentFromLon = from.Position.Lon;
        _segmentFromIsVirtual = (route.CurrentSegmentIndex == 0) && (seg.FromNodeId < 0) && VirtualNode.IsVirtualEdge(seg.Edge.Edge);
        PrevDistToTarget = double.MaxValue;
        _cumulativeTurnSinceAdvanceDeg = 0.0;
        ResetAimAndTurnAboutState();

        // Corner rounding: when the aircraft heading is significantly off the segment's first tangent,
        // build a slow-turn from its current pose to the segment's start direction and stash the real
        // segment primitive for swap-in when the slow-turn completes. The aircraft taxis forward through
        // the arc at the turn-rate-limited speed for the main-gear turn radius (TurnRateLimitedSpeedKts —
        // v = ω·r, 3.10 kt for a jet's 25 ft radius at 12 °/s), rounding the corner at the main-gear turn radius instead of snapping to
        // the tangent.
        //
        // Fires for any corner sharper than EntryAlignmentThresholdDeg regardless of segment length. A bend
        // tighter than the main-gear turn radius — common in ramp clusters the fillet generator cannot widen —
        // cannot be tracked by pure-pursuit at any allowed speed: the orbit radius v/ω exceeds the
        // short-segment scale even at the SlowTurnSpeedKts floor, so the aircraft would circle the corner
        // node forever. It MUST be rounded. The speed planner (see CornerSpeed / BuildSpeedConstraints) has
        // already slowed the aircraft to the corner speed before it arrives, so the rounding begins from a
        // near-crawl and any overshoot of a very short segment is small and recovered by the normal
        // arrival/overshoot advance on the (near-collinear) segments that follow.
        double segDepartureBearing = seg.Edge.DepartureBearing;
        double entryBearing = MidCurveEntryBearing(segmentPrimitive, ctx.Aircraft.Position) ?? segDepartureBearing;
        double headingDelta = new TrueHeading(entryBearing).AbsAngleTo(ctx.Aircraft.TrueHeading);
        bool roundedByLoneBend = FlownLoneBend(ctx, LoneBendArc.At(route, route.CurrentSegmentIndex - 1), ahead: false) is not null;
        if (headingDelta > EntryAlignmentGateDeg(route, segDepartureBearing, roundedByLoneBend))
        {
            _turnAboutRollOutOffsetFt = offsetLineFt;
            if (BuildEntryAlignmentArc(route, seg, ctx, headingDelta, heldLine) is { } alignment)
            {
                _pendingSegmentPrimitive = segmentPrimitive;
                _currentPrimitive = alignment.Arc;
                BeginPrimitive(alignment.Arc);
                LogEntryAlignment(route, seg, ctx, alignment.Arc, alignment.Aim, alignment.ReversalFlip);
            }
            else
            {
                // No room to turn about (rolling, or at rest with a part that would pass a runway's hold line): the segment's
                // own primitive stays current, unplayed, behind the stop the aircraft holds at (_turnAboutHold), so a snapshot
                // has a primitive to carry the stop on. No offset line is held behind the stop.
                _turnAboutRollOutOffsetFt = 0.0;
                _pendingSegmentPrimitive = null;
                _currentPrimitive = segmentPrimitive;
                BeginPrimitive(segmentPrimitive);
            }
        }
        else
        {
            _pendingSegmentPrimitive = null;
            _currentPrimitive = segmentPrimitive;
            ReleaseHeadingHold(ctx, segmentPrimitive);
            ReanchorFreeSpaceLine(ctx);
            BeginPrimitive(segmentPrimitive);
        }

        _reacquireArmed = ReacquireGateArms(route, ctx);
        BuildSpeedConstraints(route, ctx, isHoldShortCleared);
        LogSegmentSetup(route, seg, ctx);
    }

    /// <summary>
    /// The bearing of the offset line the current straight is held on after a turn about (<see cref="_turnAboutRollOutOffsetFt"/>),
    /// from the line's start to abeam the node; null when the straight is not held off the centreline.
    /// </summary>
    private TrueHeading? HeldOffsetLineBearing() =>
        (_turnAboutRollOutOffsetFt > 0.0)
            ? new TrueHeading(GeoMath.BearingTo(new LatLon(_segmentFromLat, _segmentFromLon), new LatLon(TargetLat, TargetLon)))
            : null;

    /// <summary>
    /// Clear the aim and turn-about bookkeeping a primitive carried, before a new segment or an aimed line over a fillet is
    /// laid: no arc aim, no pending turn-about arc, no reversal flags, no offset or square-stop line, not on an aimed line.
    /// </summary>
    private void ResetAimAndTurnAboutState()
    {
        _alignmentRoute = null;
        _aimedPastThroughSegmentIndex = -1;
        _nodeAimSegmentIndex = -1;
        _entryArcAimedAtNodeOffRealLeg = false;
        _pendingTurnAboutArc = null;
        _turnAboutReversalPlaying = false;
        _turnAboutRollsOutAlongEdge = false;
        _turnAboutReversalOnEdgeBearing = false;
        _turnAboutSquareStopLine = false;
        _turnAboutRollOutOffsetFt = 0.0;
        _turnAboutBrake = null;
        _turnAboutHold = null;
        _onAimedLineOverFillet = false;
        _aimedLineFilletFromNodeId = null;
    }

    /// <summary>
    /// Where a segment that starts partway round a curve enters it: the curve's tangent at the aircraft's closest point on
    /// it, when the segment is a fillet Bézier and the aircraft is off its start point. The start-point test
    /// (<see cref="FromCurveStartFt"/> above <see cref="AirportGroundLayout.AtNodeToleranceFt"/>) is the one
    /// <see cref="ResumeBezierFromPosition"/> uses to start playback at that closest point, and the braking distance counts
    /// the arc length left from it (<see cref="BezierRemainingNm"/>), so the entry-alignment check reads the heading against
    /// that tangent rather than the curve's start. Two filters are this check's own: the closest point lies strictly
    /// between the curve's ends, and the aircraft is within <see cref="TaxiEdgeLocator.OnTaxiwayMaxOffsetFt"/> of it
    /// (playback refuses an offset only beyond its own limit). Null for every other segment start, which keeps the
    /// departure bearing.
    /// </summary>
    private static double? MidCurveEntryBearing(PathPrimitive primitive, LatLon position)
    {
        if (primitive is not PathPrimitiveBezier bezier)
        {
            return null;
        }

        if (FromCurveStartFt(bezier, position) <= AirportGroundLayout.AtNodeToleranceFt)
        {
            return null;
        }

        if (TaxiEdgeLocator.InsideClosestPoint(bezier.Curve, position) is not { } closest)
        {
            return null;
        }

        return (closest.OffFt <= TaxiEdgeLocator.OnTaxiwayMaxOffsetFt) ? bezier.Curve.TangentBearing(closest.T) : null;
    }

    /// <summary>How far <paramref name="position"/> is from the start point of <paramref name="bezier"/>'s curve, in feet.</summary>
    private static double FromCurveStartFt(PathPrimitiveBezier bezier, LatLon position) =>
        GeoMath.DistanceNm(position, new LatLon(bezier.Curve.P0Lat, bezier.Curve.P0Lon)) * GeoMath.FeetPerNm;

    /// <summary>
    /// The heading difference (deg) from the segment's first tangent above which <see cref="SetupSegment"/> rounds the
    /// corner with an entry-alignment slow turn. Unfilleted-kink rounding: a sharp angle between this segment and a
    /// STRAIGHT incoming segment is a dogleg the fillet generator left unsmoothed (a GeoJSON shape-point or a non-arcable
    /// junction). Pure-pursuit orbits such a kink at the low corner speed, so the gate is lowered to round it with a
    /// closed-form slow-turn. A filleted corner has a Bézier (arc) incoming segment and a chord-chain bend stays far below
    /// the geometry threshold, so neither lowers the gate. (Issue #213.) Nor does a lone bend whose arc is flown
    /// (<paramref name="roundedByLoneBend"/>, <see cref="LoneBendArc"/>): the aircraft arrives mid-arc, about half the turn
    /// off the segment, and the arc rounds the rest.
    /// </summary>
    private static double EntryAlignmentGateDeg(TaxiRoute route, double segDepartureBearing, bool roundedByLoneBend)
    {
        int index = route.CurrentSegmentIndex;
        double incomingKinkDeg =
            (!roundedByLoneBend && (index > 0) && (route.Segments[index - 1].Edge.Edge is not GroundArc))
                ? GeoMath.AbsBearingDifference(route.Segments[index - 1].Edge.ArrivalBearing, segDepartureBearing)
                : 0.0;
        return (incomingKinkDeg > UnfilletedKinkGeometryThresholdDeg) ? UnfilletedKinkAlignmentThresholdDeg : EntryAlignmentThresholdDeg;
    }

    /// <summary>
    /// Trace the entry-alignment slow-turn just installed for <paramref name="seg"/>: the heading it starts
    /// from, the tangent it aligns to, the arc solved to get there, the sense it sweeps, and whether the
    /// reversal tie-break (<see cref="ShouldReverseAgainstShortWay"/>) turned it against its short way.
    /// Recomputes the heading delta from the same two headings the caller gated on, so the line reports what
    /// was actually installed.
    /// </summary>
    private static void LogEntryAlignment(
        TaxiRoute route,
        TaxiRouteSegment seg,
        PhaseContext ctx,
        PathPrimitiveSlowTurn alignmentArc,
        string aim,
        bool reversalFlip
    )
    {
        double segDepartureBearing = seg.Edge.DepartureBearing;
        if (Log.IsEnabled(LogLevel.Debug))
        {
            Log.NavSetupSegmentSegEntryAlignSlow(
                route.CurrentSegmentIndex,
                route.Segments.Count,
                ctx.Aircraft.TrueHeading.Degrees,
                segDepartureBearing,
                new TrueHeading(segDepartureBearing).AbsAngleTo(ctx.Aircraft.TrueHeading),
                alignmentArc.RadiusFt,
                alignmentArc.SweepDeg,
                alignmentArc.RightTurn ? "right" : "left",
                reversalFlip,
                aim
            );
        }
    }

    /// <summary>
    /// Trace the segment now current: its endpoints, the primitive playing it, and whether an entry-alignment
    /// arc is holding the real primitive back. The one line a taxi trace is read from, so it carries both
    /// node positions verbatim.
    /// </summary>
    private void LogSegmentSetup(TaxiRoute route, TaxiRouteSegment seg, PhaseContext ctx)
    {
        GroundNode from = seg.Edge.FromNode;
        GroundNode to = seg.Edge.ToNode;
        double segDepartureBearing = seg.Edge.DepartureBearing;
        if (Log.IsEnabled(LogLevel.Debug))
        {
            // Kind is pre-formatted: the generator would print a null as empty, and the log text reads "(null)" with no current primitive.
            Log.NavSetupSegmentSegTargetKind(
                route.CurrentSegmentIndex,
                route.Segments.Count,
                TargetNodeId,
                _currentPrimitive?.Kind.ToString() ?? "(null)",
                seg.Edge.DistanceNm,
                seg.FromNodeId,
                from.Position.Lat,
                from.Position.Lon,
                seg.ToNodeId,
                to.Position.Lat,
                to.Position.Lon,
                seg.TaxiwayName,
                segDepartureBearing,
                ctx.Aircraft.TrueHeading.Degrees,
                new TrueHeading(segDepartureBearing).AbsAngleTo(ctx.Aircraft.TrueHeading),
                _pendingSegmentPrimitive is not null,
                _pendingSegmentPrimitive?.Kind.ToString() ?? "none"
            );
        }
    }
}

internal static partial class GroundNavigatorSetupLog
{
    [LoggerMessage(
        Level = LogLevel.Debug,
        Message = "[Nav] SetupSegment seg={SegIdx}/{Total} target={NodeId} kind={Kind} dist={Dist:F4}nm "
            + "fromNode={FromId}@({FromLat:F6},{FromLon:F6}) toNode={ToId}@({ToLat:F6},{ToLon:F6}) "
            + "twy={Twy} segBrg={SegBrg:F1} acHdg={Hdg:F1} hdgDelta={HdgDelta:F1} entryAlign={EntryAlign} pendingSeg={Pending}"
    )]
    internal static partial void NavSetupSegmentSegTargetKind(
        this ILogger logger,
        int segIdx,
        int total,
        int nodeId,
        string kind,
        double dist,
        int fromId,
        double fromLat,
        double fromLon,
        int toId,
        double toLat,
        double toLon,
        string twy,
        double segBrg,
        double hdg,
        double hdgDelta,
        bool entryAlign,
        string pending
    );

    [LoggerMessage(
        Level = LogLevel.Debug,
        Message = "[Nav] SetupSegment seg={SegIdx}/{Total}: entry-align slow-turn "
            + "(hdgFrom={From:F0} -> hdgTo={To:F0}, delta={Delta:F0}, r={R:F0}ft, sweep={Sweep:F0}, "
            + "sense={Sense}, reversalFlip={Flip}, aim={Aim})"
    )]
    internal static partial void NavSetupSegmentSegEntryAlignSlow(
        this ILogger logger,
        int segIdx,
        int total,
        double from,
        double to,
        double delta,
        double r,
        double sweep,
        string sense,
        bool flip,
        string aim
    );
}
