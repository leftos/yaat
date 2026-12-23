using Microsoft.Extensions.Logging;
using Yaat.Sim.Data.Airport;

namespace Yaat.Sim.Phases.Ground;

/// <summary>Builds the entry-alignment arc and roll-in line onto a segment, and hands over onto the aimed line.</summary>
public sealed partial class GroundNavigator
{
    /// <summary>
    /// The free-space entry arc's aim, moved past a painted straight the arc rolls out more than
    /// <see cref="EntryAlignmentThresholdDeg"/> across. <see cref="FindAimNode"/> picks its node by distance alone, so a
    /// just-pushed aircraft nearly reversed from its route aims at the far end of a short first straight: once the arc has
    /// retired the legs before it (<see cref="TryRetireLegsTheArcAimedPast"/>), the straight's own setup turns again onto
    /// its bearing, arrives tens of feet abeam its end node and starts the next fillet that far off its curve (OAK stand 4:
    /// the 62 ft RAMP straight 907→906 before the 15 ft <c>TC - RAMP</c> fillet). The walk moves on to the next node
    /// <see cref="FindAimNode"/> would pick after it, until the aimed segment is a fillet (flown as the aimed line by
    /// <see cref="InstallAimedLineOverFillet"/>) or a straight the arc rolls out along.
    ///
    /// <para>
    /// It keeps <see cref="FindAimNode"/>'s stops: never past a bar, never inside the turning diameter, never an arc
    /// sweeping past <see cref="PathPrimitiveBuilder.MaxAimSweepDeg"/>. A bar is kept as the aim only when the arc rolls out
    /// along the straight ending at it. It walks at most <see cref="MaxAimWalkCandidates"/> nodes, since every leg it cuts
    /// across is retired without a node arrival. When a stop, the cap or the route's end ends it before a node qualifies,
    /// <paramref name="aim"/> and <paramref name="arc"/> are returned unchanged. An aim on the current free-space leg itself
    /// is never walked: it hands over through the ordinary swap.
    /// </para>
    /// </summary>
    private static ((int SegmentIndex, double Lat, double Lon) Aim, PathPrimitiveSlowTurn Arc) AimPastAStraightTheArcCannotFly(
        TaxiRoute route,
        PhaseContext ctx,
        (int SegmentIndex, double Lat, double Lon) aim,
        PathPrimitiveSlowTurn arc,
        double radiusFt
    )
    {
        (int SegmentIndex, double Lat, double Lon) candidate = aim;
        PathPrimitiveSlowTurn candidateArc = arc;
        int walked = 0;
        while (ExitOffAimedStraightDeg(candidate.SegmentIndex, candidateArc) > EntryAlignmentThresholdDeg)
        {
            // A bar is never walked past, and an off-angle straight ending at one is no aim to keep: today's aim stands.
            if (
                IsBarNode(route, ctx, route.Segments[candidate.SegmentIndex].ToNodeId)
                || (walked >= MaxAimWalkCandidates)
                || (FindAimNode(route, ctx, candidate.SegmentIndex + 1, ctx.Aircraft.Position, 2.0 * radiusFt) is not { } next)
                || (
                    PathPrimitiveBuilder.SlowTurnToPoint(
                        fromLat: ctx.Aircraft.Position.Lat,
                        fromLon: ctx.Aircraft.Position.Lon,
                        fromHdgDeg: ctx.Aircraft.TrueHeading.Degrees,
                        radiusFt: radiusFt,
                        targetLat: next.Lat,
                        targetLon: next.Lon,
                        maxSpeedKts: arc.MaxSpeedKts,
                        toNodeId: arc.ToNodeId
                    )
                    is not { } nextArc
                )
            )
            {
                return (aim, arc);
            }

            candidate = next;
            candidateArc = nextArc;
            walked++;
        }

        if (candidate.SegmentIndex != aim.SegmentIndex)
        {
            if (Log.IsEnabled(LogLevel.Debug))
            {
                Log.NavEntryArcAimMovedPast(
                    ctx.Aircraft.Callsign,
                    route.Segments[aim.SegmentIndex].ToNodeId,
                    route.Segments[candidate.SegmentIndex].ToNodeId,
                    ExitOffAimedStraightDeg(aim.SegmentIndex, arc)
                );
            }
        }

        return (candidate, candidateArc);

        // How far the arc's exit is off the aimed segment's straight; zero for the current leg and for a fillet.
        double ExitOffAimedStraightDeg(int segmentIndex, PathPrimitiveSlowTurn solved)
        {
            TaxiRouteSegment aimed = route.Segments[segmentIndex];
            bool walkable = (segmentIndex > route.CurrentSegmentIndex) && (aimed.Edge.Edge is not GroundArc);
            return walkable ? new TrueHeading(solved.ExitTangentBearingDeg).AbsAngleTo(new TrueHeading(aimed.Edge.DepartureBearing)) : 0.0;
        }
    }

    /// <summary>
    /// The entry-alignment slow-turn for a segment the aircraft begins <paramref name="headingDelta"/>° off its
    /// first tangent, which aim built it ("node", "node-ahead", "node-reversal" or "bearing"), and whether the
    /// reversal tie-break turned it against its short way.
    ///
    /// <para>
    /// A segment starting at a virtual node is a free-space leg: no painted centerline runs out of its
    /// from-node, so an arc that merely ends on the leg's BEARING rolls out up to a diameter abeam the line to
    /// the leg's node and leaves pure pursuit to re-acquire from there. That arc is solved instead to exit on
    /// the line through the node (<see cref="PathPrimitiveBuilder.SlowTurnToPoint"/>) at the comfortable
    /// main-gear turn radius — there is no shorter outgoing leg for the adaptive fit to protect. When no such
    /// tangent exists (the point sits inside the turning circle, or reaching it needs more than
    /// <see cref="PathPrimitiveBuilder.MaxAimSweepDeg"/>),
    /// the bearing aim below is the fallback.
    /// </para>
    ///
    /// <para>
    /// A REVERSAL onto a painted leg (<see cref="ReversalEntryThresholdDeg"/>) is aimed at a node for the same
    /// reason, in the direction the tie-break has already chosen
    /// (<see cref="PathPrimitiveBuilder.SlowTurnToPointDirected"/>). A half turn ends exactly one diameter abeam
    /// the outgoing centerline — a semicircle finishes on a line PARALLEL to the one it aimed at, never on it —
    /// and pure pursuit then steers tens of degrees off the tangent to re-acquire, which is rotation on top of
    /// the reversal the operator sees as part of the same loop. A sub-threshold entry is an ordinary corner: it
    /// keeps the bearing aim, whose exit the adaptive rounding radius already fits to the outgoing leg.
    /// </para>
    ///
    /// <para>
    /// A reversal on a taxiway — free-space leg or painted edge alike — is built ahead of both as a turn about centred on
    /// the centreline (<see cref="BuildTaxiwayTurnAbout"/>), at the tight-turn radius and its own pivot speed; a same-edge
    /// reversal on a ramp taxilane is turned about at the reversal node when the room allows
    /// (<see cref="RampLaneTurnAboutSite"/>); the comfortable-radius arcs above stay for other reversals on ramps, aprons and
    /// stand lead-ins, and for a ramp-lane reversal the turn about cannot be solved for.
    /// </para>
    ///
    /// <para>
    /// <paramref name="heldLine"/> is the bearing of the line the straight before this segment was held on off the
    /// centreline, which a node turn laid from a turn about's offset line measures the node's distance along
    /// (<see cref="OffsetLineNodeTurnRadiusFt"/>); null when that straight was not held off the centreline.
    /// </para>
    ///
    /// <para>
    /// Null when a rolling aircraft has no room to turn about on its taxiway: it stops and holds instead, and says unable
    /// (<see cref="HoldUnableToTurnAbout"/>). A rolling turn about on a taxiway never falls back to the arcs below. Null too when an
    /// aircraft at rest would carry a part past a runway's hold line on its turn about or on the arc built here: it holds where
    /// it stands and says unable (<see cref="HoldUnableFromRest"/>).
    /// </para>
    /// </summary>
    private (PathPrimitiveSlowTurn Arc, string Aim, bool ReversalFlip)? BuildEntryAlignmentArc(
        TaxiRoute route,
        TaxiRouteSegment seg,
        PhaseContext ctx,
        double headingDelta,
        TrueHeading? heldLine
    )
    {
        if (headingDelta >= ReversalEntryThresholdDeg)
        {
            (PathPrimitiveSlowTurn Arc, string Aim, bool ReversalFlip)? turnAbout = BuildTaxiwayTurnAbout(route, seg, ctx);
            if ((turnAbout is not null) || (_turnAboutHold is not null))
            {
                return turnAbout;
            }
        }

        if (_segmentFromIsVirtual)
        {
            double freeSpaceRadiusFt = MainGearRadiusFt(ctx);
            if (FindAimNode(route, ctx, route.CurrentSegmentIndex, ctx.Aircraft.Position, 2.0 * freeSpaceRadiusFt) is { } firstAim)
            {
                PathPrimitiveSlowTurn? aimed = PathPrimitiveBuilder.SlowTurnToPoint(
                    fromLat: ctx.Aircraft.Position.Lat,
                    fromLon: ctx.Aircraft.Position.Lon,
                    fromHdgDeg: ctx.Aircraft.TrueHeading.Degrees,
                    radiusFt: freeSpaceRadiusFt,
                    targetLat: firstAim.Lat,
                    targetLon: firstAim.Lon,
                    maxSpeedKts: CategoryPerformance.ArcSpeedForRadiusKts(ctx.Category, freeSpaceRadiusFt),
                    toNodeId: seg.FromNodeId
                );

                if (aimed is not null)
                {
                    ((int SegmentIndex, double Lat, double Lon) aimNode, aimed) = AimPastAStraightTheArcCannotFly(
                        route,
                        ctx,
                        firstAim,
                        aimed,
                        freeSpaceRadiusFt
                    );
                    if (HeldAtAHoldLine(route, ctx, aimed, headingDelta))
                    {
                        return null;
                    }

                    bool aimedPast = aimNode.SegmentIndex > route.CurrentSegmentIndex;
                    _alignmentRoute = route;
                    _nodeAimSegmentIndex = aimNode.SegmentIndex;
                    _aimedPastThroughSegmentIndex = aimedPast ? aimNode.SegmentIndex : -1;
                    return (aimed, aimedPast ? "node-ahead" : "node", false);
                }
            }
        }

        // Adaptive rounding radius: tighten toward the tight-turn floor when the incoming leg (the
        // segment the aircraft is turning off) or the outgoing leg (this segment) is shorter than the
        // comfortable main-gear tangent length, so the arc still exits on this segment's centerline
        // rather than finishing wide and forcing a pure-pursuit re-acquisition (the SfoM2 M2→A spin:
        // B and A crossings only ~22 ft apart). Computed from the route here (restore-safe).
        double incomingRunFt =
            route.CurrentSegmentIndex > 0 ? route.Segments[route.CurrentSegmentIndex - 1].Edge.DistanceNm * GeoMath.FeetPerNm : double.MaxValue;
        double outgoingRunFt = seg.Edge.DistanceNm * GeoMath.FeetPerNm;
        double roundingRadiusFt = AdaptiveCornerRadiusFt(ctx.Category, ctx.Aircraft.AircraftType, headingDelta, incomingRunFt, outgoingRunFt);
        if (heldLine is { } line)
        {
            roundingRadiusFt = OffsetLineNodeTurnRadiusFt(ctx, seg, headingDelta, roundingRadiusFt, line);
        }
        else if (RollInLineTurnRadiusFt(route, seg, ctx, headingDelta, roundingRadiusFt) is { } rollInRadiusFt)
        {
            roundingRadiusFt = rollInRadiusFt;
        }

        // Which way round to turn. The short way is right for anything that is really a corner; a reversal
        // whose short way runs into the route's own next turn is taken the other way instead, so the two
        // sweeps cancel rather than compounding into one loop round the compass.
        double dthetaDeg = GeoMath.SignedBearingDifference(ctx.Aircraft.TrueHeading.Degrees, seg.Edge.DepartureBearing);
        bool rightTurn = ReversalTurnsRight(route, seg, ctx, CurrentPose(ctx), roundingRadiusFt);
        bool reversalFlip = rightTurn != (dthetaDeg > 0);

        // A reversal is aimed at a node, in that chosen direction: its half turn cannot end ON the outgoing
        // centerline, only parallel to it a diameter away.
        if (
            Math.Abs(dthetaDeg) >= ReversalEntryThresholdDeg
            && FindAimNode(route, ctx, route.CurrentSegmentIndex, ctx.Aircraft.Position, 2.0 * roundingRadiusFt) is { } reversalAim
        )
        {
            PathPrimitiveSlowTurn? aimedReversal = PathPrimitiveBuilder.SlowTurnToPointDirected(
                fromLat: ctx.Aircraft.Position.Lat,
                fromLon: ctx.Aircraft.Position.Lon,
                fromHdgDeg: ctx.Aircraft.TrueHeading.Degrees,
                radiusFt: roundingRadiusFt,
                targetLat: reversalAim.Lat,
                targetLon: reversalAim.Lon,
                maxSpeedKts: CategoryPerformance.ArcSpeedForRadiusKts(ctx.Category, roundingRadiusFt),
                toNodeId: seg.FromNodeId,
                rightTurn: rightTurn
            );

            if (aimedReversal is not null)
            {
                if (HeldAtAHoldLine(route, ctx, aimedReversal, headingDelta))
                {
                    return null;
                }

                bool reversalAimedPast = reversalAim.SegmentIndex > route.CurrentSegmentIndex;
                _alignmentRoute = route;
                _nodeAimSegmentIndex = reversalAim.SegmentIndex;
                _aimedPastThroughSegmentIndex = reversalAimedPast ? reversalAim.SegmentIndex : -1;
                _entryArcAimedAtNodeOffRealLeg = true;
                return (aimedReversal, reversalAimedPast ? "node-reversal-ahead" : "node-reversal", reversalFlip);
            }
        }

        PathPrimitiveSlowTurn arc = PathPrimitiveBuilder.SlowTurnDirected(
            fromLat: ctx.Aircraft.Position.Lat,
            fromLon: ctx.Aircraft.Position.Lon,
            fromHdgDeg: ctx.Aircraft.TrueHeading.Degrees,
            toHdgDeg: seg.Edge.DepartureBearing,
            radiusFt: roundingRadiusFt,
            // Round at the fastest speed the gear-limited turn rate can track this radius (v = ω·r),
            // not a flat 3 kt creep — a jet rounds a sharp corner at its 25 ft main-gear radius at
            // 3.10 kt (12 °/s × 25 ft; aviation-reviewed). Not floored at SlowTurnSpeedKts: an adapted or fitted radius tighter than the one
            // the gear can track at 3 kt runs at its own, slower ω·r, so the nose stays on the arc.
            maxSpeedKts: CategoryPerformance.ArcSpeedForRadiusKts(ctx.Category, roundingRadiusFt),
            toNodeId: seg.FromNodeId,
            rightTurn: rightTurn
        );

        return HeldAtAHoldLine(route, ctx, arc, headingDelta) ? null : (arc, "bearing", reversalFlip);
    }

    /// <summary>
    /// Whether an aircraft at rest (<see cref="IsAtPivotSpeed"/>) refuses <paramref name="arc"/>, an entry arc generated off the
    /// centreline (BuildEntryAlignmentArc's aims) for a reversal, an entry whose <paramref name="headingDelta"/> is at least
    /// <see cref="ReversalEntryThresholdDeg"/>: some part of it would pass a runway's hold line on the arc
    /// (<see cref="ArcCrossing"/>). It then holds where it stands and says unable (<see cref="HoldUnableFromRest"/>). An
    /// ordinary corner is never refused here (the route's own hold-short stop governs it), nor is a rolling aircraft's arc.
    /// </summary>
    private bool HeldAtAHoldLine(TaxiRoute route, PhaseContext ctx, PathPrimitiveSlowTurn arc, double headingDelta)
    {
        if (
            (headingDelta < ReversalEntryThresholdDeg)
            || !IsAtPivotSpeed(ctx)
            || (FootprintFrom(route, ctx) is not { } footprint)
            || (ArcCrossing(footprint, arc) is not { } crossing)
        )
        {
            return false;
        }

        HoldUnableFromRest(ctx, footprint, crossing);
        return true;
    }

    /// <summary>
    /// For the stand roll-in — the route's last segment, a virtual edge into a parking or helipad node — the radius that
    /// makes the entry arc tangent to the roll-in line from the aircraft's live pose: T′ = |cross-track| / |sin(heading −
    /// line)|, r = T′ / tan(δ/2), clamped between the category's tight-turn floor and the planned radius. Null for any
    /// other segment, a reversal, or an aircraft not closing on the line.
    /// </summary>
    private static double? RollInLineTurnRadiusFt(
        TaxiRoute route,
        TaxiRouteSegment seg,
        PhaseContext ctx,
        double deflectionDeg,
        double plannedRadiusFt
    )
    {
        bool isRollIn = (route.CurrentSegmentIndex == route.Segments.Count - 1) && IsRollInEdge(seg);
        if (!isRollIn || (deflectionDeg >= ReversalEntryThresholdDeg))
        {
            return null;
        }

        return RollInFitRadiusFt(
            ctx.Aircraft.Position,
            ctx.Aircraft.TrueHeading.Degrees,
            new RollInLine(seg.Edge.FromNode.Position, seg.Edge.DepartureBearing),
            deflectionDeg,
            (CategoryPerformance.TightTurnFloorRadiusFt(ctx.Category), plannedRadiusFt)
        );
    }

    /// <summary>Whether <paramref name="seg"/> is a stand roll-in: a virtual edge into a parking or helipad node.</summary>
    private static bool IsRollInEdge(TaxiRouteSegment seg) =>
        VirtualNode.IsVirtualEdge(seg.Edge.Edge) && (seg.Edge.ToNode.Type is GroundNodeType.Parking or GroundNodeType.Helipad);

    /// <summary>A stand roll-in line: the point it starts from and its bearing (degrees true).</summary>
    internal readonly record struct RollInLine(LatLon From, double BearingDeg);

    /// <summary>
    /// The tangent length (ft) T′ = |cross-track| / |sin(heading − line)| from <paramref name="position"/>, heading
    /// <paramref name="headingDeg"/>, to where that heading meets <paramref name="line"/>. Null when the aircraft is not closing
    /// on the line.
    /// </summary>
    private static double? RollInTangentFt(LatLon position, double headingDeg, RollInLine line)
    {
        double offFt = GeoMath.SignedCrossTrackDistanceNm(position, line.From, new TrueHeading(line.BearingDeg)) * GeoMath.FeetPerNm;
        double closingSin = Math.Sin(GeoMath.SignedBearingDifference(line.BearingDeg, headingDeg) * Math.PI / 180.0);
        return ((offFt * closingSin) >= 0.0) ? null : Math.Abs(offFt / closingSin);
    }

    /// <summary>
    /// The radius (ft) that makes an arc turning <paramref name="deflectionDeg"/> (δ) from <paramref name="position"/>, heading
    /// <paramref name="headingDeg"/>, tangent to the roll-in <paramref name="line"/>: r = T′ / tan(δ/2)
    /// (<see cref="RollInTangentFt"/>), clamped to <paramref name="bounds"/> (the category's tight-turn floor and the planned
    /// radius). Null when the aircraft is not closing on the line. Pure — extracted for unit testing.
    /// </summary>
    internal static double? RollInFitRadiusFt(
        LatLon position,
        double headingDeg,
        RollInLine line,
        double deflectionDeg,
        (double FloorFt, double PlannedFt) bounds
    )
    {
        if (RollInTangentFt(position, headingDeg, line) is not { } tangentFt)
        {
            return null;
        }

        double fitFt = tangentFt / Math.Tan(deflectionDeg * 0.5 * Math.PI / 180.0);
        return Math.Clamp(fitFt, bounds.FloorFt, bounds.PlannedFt);
    }

    /// <summary>
    /// The radius (ft) of the node turn laid onto <paramref name="seg"/> from the offset line a turn about held
    /// (<see cref="_turnAboutRollOutOffsetFt"/>, d), turning <paramref name="deflectionDeg"/> (δ): the arc tangent to the
    /// outgoing centreline from where the aircraft actually stands. <see cref="OffsetLineArrivalThresholdNm"/> ends the
    /// straight at the tangent point for <paramref name="plannedRadiusFt"/>, but a sub-tick of travel at taxi speed overruns
    /// that point by up to several feet, and an arc of the planned radius begun late crosses the centreline by the overrun
    /// times sin δ (N152SP: 5 ft off H). From the actual start the tangent length is T' = d·cot δ + a, a being how far the
    /// node is still ahead along the line (its foot on the line is the abeam point, beyond which the offset line meets the
    /// outgoing centreline d·cot δ on), so the arc tangent to both lines has radius T' / tan(δ/2): never wider than planned,
    /// never tighter than <see cref="CategoryPerformance.TightTurnFloorRadiusFt"/>. a is measured along
    /// <paramref name="heldLine"/>, the bearing of the offset line itself, not the aircraft's heading, which the straight's
    /// steering may have left a little off it.
    /// </summary>
    private double OffsetLineNodeTurnRadiusFt(
        PhaseContext ctx,
        TaxiRouteSegment seg,
        double deflectionDeg,
        double plannedRadiusFt,
        TrueHeading heldLine
    )
    {
        double deltaRad = deflectionDeg * Math.PI / 180.0;
        double aheadFt = GeoMath.AlongTrackDistanceNm(seg.Edge.FromNode.Position, ctx.Aircraft.Position, heldLine) * GeoMath.FeetPerNm;
        double tangentFt = (_turnAboutRollOutOffsetFt / Math.Tan(deltaRad)) + aheadFt;
        double fitFt = tangentFt / Math.Tan(deltaRad / 2.0);
        double radiusFt = Math.Clamp(fitFt, CategoryPerformance.TightTurnFloorRadiusFt(ctx.Category), plannedRadiusFt);
        if (Log.IsEnabled(LogLevel.Debug))
        {
            Log.NavNodeTurnFromTheOffset(
                ctx.Aircraft.Callsign,
                seg.FromNodeId,
                aheadFt,
                _turnAboutRollOutOffsetFt,
                tangentFt,
                radiusFt,
                plannedRadiusFt
            );
        }
        return radiusFt;
    }

    /// <summary>
    /// The entry-alignment slow-turn has finished: retire the legs it was aimed past, or hand a fillet it was aimed
    /// at the end of over on the aimed line, or else engage the deferred segment primitive. Whichever it does, the offset
    /// line a turn about held (<see cref="_turnAboutRollOutOffsetFt"/>) ends with the turn it was kept for, before any
    /// segment set-up the retirement runs could carry it on.
    /// </summary>
    private void CompleteEntryAlignment(PhaseContext ctx, Func<int, bool> isHoldShortCleared)
    {
        // The alignment arc's end-of-arc nudge aimed at the segment after the one set up here: drop it, so the straight
        // taking over starts from the heading the arc left rather than turning toward a segment it does not fly.
        _nudgedThisTick = false;
        _turnAboutRollOutOffsetFt = 0.0;
        if (TryRetireLegsTheArcAimedPast(ctx, isHoldShortCleared) || TryHandOverOnAimedLine(ctx, isHoldShortCleared))
        {
            return;
        }

        PathPrimitive? completed = _currentPrimitive;
        PathPrimitive seg = _pendingSegmentPrimitive!;
        _pendingSegmentPrimitive = null;
        _currentPrimitive = seg;
        ReleaseHeadingHold(ctx, seg);
        if (!TryLayTurnAboutRollOutLine(ctx, completed))
        {
            ReanchorFreeSpaceLine(ctx);
        }

        BeginPrimitive(seg);
        PrevDistToTarget = double.MaxValue;
        // A new primitive begins — give it its own full-circle budget so a legitimate
        // entry-alignment turn plus the segment's own turn don't sum across the swap.
        _cumulativeTurnSinceAdvanceDeg = 0.0;
        Log.NavEntryAlignmentCompleteEngagingReal(seg.Kind);
    }

    /// <summary>
    /// Hand an alignment arc aimed at the current segment's OWN to-node over on the line it rolled out on, when that
    /// segment is a fillet: the arc's exit tangent passes through the fillet's far end, not along its curve, so the
    /// fillet is flown as that line (<see cref="InstallAimedLineOverFillet"/>). The counterpart of
    /// <see cref="TryRetireLegsTheArcAimedPast"/> for an arc aimed at its own segment's end. Returns false (leaving the
    /// ordinary swap to run) when the arc was aimed at a bearing, past the current segment, or onto a segment that is
    /// not a fillet.
    /// </summary>
    private bool TryHandOverOnAimedLine(PhaseContext ctx, Func<int, bool> isHoldShortCleared)
    {
        if (
            (_pendingSegmentPrimitive is not PathPrimitiveBezier)
            || (_alignmentRoute is not { } aimedRoute)
            || (_nodeAimSegmentIndex != aimedRoute.CurrentSegmentIndex)
            || (aimedRoute.CurrentSegment is not { Edge.Edge: GroundArc } aimedFillet)
        )
        {
            return false;
        }

        InstallAimedLineOverFillet(aimedRoute, aimedFillet, ctx, isHoldShortCleared, ctx.Aircraft.Position);
        return true;
    }

    /// <summary>
    /// Retire the legs an aimed entry-alignment arc rolled out past, when one has just completed. The arc is
    /// aimed at the first route node it cannot overshoot (<see cref="FindAimNode"/>), so any leg between the
    /// segment being aligned onto and that node is behind the aircraft by the time the arc ends. Leaving one of
    /// them current would send the straight that follows back to a node the aircraft has already driven past —
    /// at SFO gate G10 that is a 21 ft ramp leg the 169° arc ends 50 ft beyond, and chasing it cost another 84°
    /// of turn away from the route. Setting up the aimed segment instead leaves the aircraft already pointing
    /// down the leg it has to drive. Returns false (leaving the ordinary swap to run) when the active arc was
    /// aimed at its own segment's to-node or at a bearing.
    /// </summary>
    private bool TryRetireLegsTheArcAimedPast(PhaseContext ctx, Func<int, bool> isHoldShortCleared)
    {
        if (_alignmentRoute is not { } route || _aimedPastThroughSegmentIndex <= route.CurrentSegmentIndex)
        {
            return false;
        }

        if (Log.IsEnabled(LogLevel.Debug))
        {
            Log.NavEntryAlignmentCompleteRetiringSegments(route.CurrentSegmentIndex, _aimedPastThroughSegmentIndex - 1);
        }

        _pendingSegmentPrimitive = null;
        route.CurrentSegmentIndex = _aimedPastThroughSegmentIndex;

        if (route.CurrentSegment is { Edge.Edge: GroundArc } aimedFillet)
        {
            GroundNode filletEnd = aimedFillet.Edge.ToNode;
            TargetNodeId = aimedFillet.ToNodeId;
            TargetLat = filletEnd.Position.Lat;
            TargetLon = filletEnd.Position.Lon;
            InstallAimedLineOverFillet(route, aimedFillet, ctx, isHoldShortCleared, ctx.Aircraft.Position);
            return true;
        }

        // SetupSegment clears the aim bookkeeping before it builds anything, so this retirement cannot cascade:
        // the arc has rolled out on the line to the aimed segment's own to-node, and whatever that segment
        // installs is a fresh aim solved from where the aircraft now stands.
        SetupSegment(route, ctx, isHoldShortCleared);
        return true;
    }

    /// <summary>
    /// Hand a node-aimed alignment arc over to the fillet segment <paramref name="fillet"/> it was aimed at the far end
    /// of, on the straight line it rolled out on rather than on the fillet's curve. The arc's exit tangent passes
    /// through the fillet's to-node, so the aircraft now points straight at it from somewhere off the curve — at SFO
    /// gate E2 ~50 ft from the fillet's start and ~27 ft abeam it. Played as its Bézier from the nearest curve point,
    /// that offset would be bled off over the few feet of arc left, far faster than the aircraft drives (invariant
    /// I8). The straight runs from the live position onto the to-node, which is where the route's next segment starts,
    /// and arrives there through the ordinary straight arrival, so the owning phase's node arrival still fires.
    ///
    /// <para>
    /// <paramref name="lineFrom"/> anchors the line: the live position when an alignment arc hands over, the line's
    /// original anchor when a snapshot restored mid-way along it rebuilds it. The target node is the caller's.
    /// </para>
    /// </summary>
    private void InstallAimedLineOverFillet(
        TaxiRoute route,
        TaxiRouteSegment fillet,
        PhaseContext ctx,
        Func<int, bool> isHoldShortCleared,
        LatLon lineFrom
    )
    {
        GroundNode filletEnd = fillet.Edge.ToNode;
        var straight = new PathPrimitiveStraight
        {
            Kind = PathPrimitiveKind.Straight,
            LengthFt = GeoMath.DistanceNm(lineFrom, filletEnd.Position) * GeoMath.FeetPerNm,
            ToNodeId = fillet.ToNodeId,
            FromLat = lineFrom.Lat,
            FromLon = lineFrom.Lon,
            ToLat = filletEnd.Position.Lat,
            ToLon = filletEnd.Position.Lon,
            BearingDeg = GeoMath.BearingTo(lineFrom, filletEnd.Position),
        };

        _pendingSegmentPrimitive = null;
        _currentPrimitive = straight;
        _segmentFromLat = lineFrom.Lat;
        _segmentFromLon = lineFrom.Lon;
        _segmentFromIsVirtual = false;
        ResetAimAndTurnAboutState();
        _onAimedLineOverFillet = true;
        _aimedLineFilletFromNodeId = fillet.FromNodeId;
        _segmentFromNodeId = fillet.FromNodeId;
        PrevDistToTarget = double.MaxValue;
        _cumulativeTurnSinceAdvanceDeg = 0.0;
        ReleaseHeadingHold(ctx, straight);
        BeginPrimitive(straight);
        BuildSpeedConstraints(route, ctx, isHoldShortCleared);
        if (Log.IsEnabled(LogLevel.Debug))
        {
            Log.NavSegFilletFlownAsThe(
                route.CurrentSegmentIndex,
                route.Segments.Count,
                fillet.FromNodeId,
                fillet.ToNodeId,
                straight.LengthFt,
                lineFrom.Lat,
                lineFrom.Lon
            );
        }
    }
}

internal static partial class GroundNavigatorEntryAlignmentLog
{
    [LoggerMessage(
        Level = LogLevel.Debug,
        Message = "[Nav] {Callsign}: entry arc aim moved past a straight it cannot fly, {OldNode} → {NewNode} ({Delta:F0}° off it)"
    )]
    internal static partial void NavEntryArcAimMovedPast(this ILogger logger, string callsign, int oldNode, int newNode, double delta);

    [LoggerMessage(
        Level = LogLevel.Debug,
        Message = "[Nav] {Callsign}: node turn from the offset line: node {Node} {Ahead:F1} ft ahead, {Offset:F1} ft inside; "
            + "tangent {Tangent:F1} ft, r={R:F1}ft (planned {Planned:F0}ft)"
    )]
    internal static partial void NavNodeTurnFromTheOffset(
        this ILogger logger,
        string callsign,
        int node,
        double ahead,
        double offset,
        double tangent,
        double r,
        double planned
    );

    [LoggerMessage(Level = LogLevel.Debug, Message = "[Nav] Entry alignment complete; engaging real segment primitive {Kind}")]
    internal static partial void NavEntryAlignmentCompleteEngagingReal(this ILogger logger, PathPrimitiveKind kind);

    [LoggerMessage(Level = LogLevel.Debug, Message = "[Nav] Entry alignment complete; retiring segments {From}..{To} the aimed arc rolled out past")]
    internal static partial void NavEntryAlignmentCompleteRetiringSegments(this ILogger logger, int from, int to);

    [LoggerMessage(
        Level = LogLevel.Debug,
        Message = "[Nav] seg={SegIdx}/{Total}: fillet {FromId}->{ToId} flown as the aimed line ({LengthFt:F0} ft from ({Lat:F6},{Lon:F6}))"
    )]
    internal static partial void NavSegFilletFlownAsThe(
        this ILogger logger,
        int segIdx,
        int total,
        int fromId,
        int toId,
        double lengthFt,
        double lat,
        double lon
    );
}
