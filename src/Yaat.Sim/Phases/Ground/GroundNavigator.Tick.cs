using System.Globalization;
using Microsoft.Extensions.Logging;
using Yaat.Sim.Data.Airport;

namespace Yaat.Sim.Phases.Ground;

/// <summary>Plays the current straight, Bézier or slow-turn primitive each tick and resolves its arrival at the node.</summary>
public sealed partial class GroundNavigator
{
    /// <summary>
    /// Start playing <paramref name="primitive"/>: reset the playback state it advances and arm the
    /// entry capture, which happens on the primitive's first tick (<see cref="_arcEntryPending"/>) rather
    /// than here. Called wherever a primitive becomes current — both <see cref="SetupSegment"/> branches and
    /// the entry-alignment swap in <see cref="Tick"/>.
    /// </summary>
    private void BeginPrimitive(PathPrimitive primitive)
    {
        _arcEntryTravelledFt = 0.0;
        _arcEntryOffsetLatDeg = 0.0;
        _arcEntryOffsetLonDeg = 0.0;
        _arcEntryBlendFt = ArcEntryBlendFt;
        _bezierLeadInRemainingFt = 0.0;
        _arcUnplayedFt = 0.0;

        switch (primitive)
        {
            case PathPrimitiveSlowTurn slowTurn:
                _arcBearingFromCenterDeg = slowTurn.StartBearingFromCenterDeg;
                _arcRemainingSweepDeg = slowTurn.SweepDeg;
                _arcEntryPending = true;
                break;

            case PathPrimitiveBezier:
                _bezierT = 0.0;
                _bezierTraveledFt = 0.0;
                _arcEntryPending = true;
                break;

            default:
                _arcRemainingSweepDeg = 0.0;
                _arcEntryPending = false;
                break;
        }
    }

    /// <summary>
    /// Capture a slow-turn's entry offset on its first tick: the arc was solved from the aircraft's pose, so
    /// its progress needs no re-projection — only the displacement accumulated since the solve (the physics
    /// step between the install and this tick) is carried, and bled off over the entry blend.
    /// </summary>
    private void CaptureSlowTurnEntry(PhaseContext ctx, PathPrimitiveSlowTurn prim)
    {
        LatLon entry = GeoMath.ProjectPoint(new LatLon(prim.CenterLat, prim.CenterLon), new TrueHeading(_arcBearingFromCenterDeg), prim.RadiusNm);
        _arcEntryTravelledFt = 0.0;
        CaptureArcEntryOffset(ctx, entry.Lat, entry.Lon, prim.Kind, prim.LengthFt);
    }

    /// <summary>
    /// Set a Bézier primitive's playback progress from where the aircraft actually stands, on the primitive's
    /// first tick. A curve whose playback restarted at <c>t = 0</c> wrote the aircraft back onto its start
    /// point on that tick — a rewind of the whole distance already covered whenever the primitive is rebuilt
    /// mid-curve (a snapshot written before the navigator carried its playback state, so
    /// <c>TaxiingPhase</c> rebuilds the primitive from the route's segment index). Standing within
    /// <see cref="AirportGroundLayout.AtNodeToleranceFt"/> of the curve's start point is the normal entry,
    /// which starts at <c>t = 0</c> with the residual cross-track as the entry offset.
    ///
    /// <para>
    /// An aircraft still <em>short of</em> the start point along the entry tangent is the third case: the
    /// projection lands on (or beside) <c>t = 0</c> and the shortfall is distance it has yet to drive, not a
    /// displacement to bleed off. That part becomes the lead-in (<see cref="_bezierLeadInRemainingFt"/>) and
    /// only the cross-track remainder is captured as the entry offset.
    /// </para>
    /// </summary>
    private void ResumeBezierFromPosition(PhaseContext ctx, PathPrimitiveBezier bezier)
    {
        double fromStartFt = FromCurveStartFt(bezier, ctx.Aircraft.Position);

        if (fromStartFt > AirportGroundLayout.AtNodeToleranceFt)
        {
            _bezierT = bezier.Curve.ClosestT(ctx.Aircraft.Position, BezierResumeIterations);
            _bezierTraveledFt = bezier.Curve.ArcLengthToNm(_bezierT, BezierResumeArcLengthSteps) * GeoMath.FeetPerNm;
        }
        else
        {
            _bezierT = 0.0;
            _bezierTraveledFt = 0.0;
        }

        _arcEntryTravelledFt = 0.0;
        _bezierLeadInRemainingFt = LeadInShortfallFt(ctx.Aircraft.Position, bezier);
        (double lat, double lon, double _) = BezierPlaybackPose(bezier);
        double remainingArcLengthFt = _bezierLeadInRemainingFt + Math.Max(0.0, bezier.LengthFt - _bezierTraveledFt);
        CaptureArcEntryOffset(ctx, lat, lon, bezier.Kind, remainingArcLengthFt);

        if ((fromStartFt > AirportGroundLayout.AtNodeToleranceFt) || (_bezierLeadInRemainingFt > 0.0))
        {
            Log.NavBezierEntryCsTTraveled(ctx.Aircraft.Callsign, _bezierT, _bezierTraveledFt, _bezierLeadInRemainingFt, fromStartFt);
        }
    }

    /// <summary>
    /// How far short of the curve's start point the aircraft is along the entry tangent, in feet — 0 unless
    /// the playback is starting at (or beside) that start point and the aircraft is still measurably behind
    /// it. Anything at or below <see cref="TeleportToleranceFt"/> is rounding, not a drive.
    /// </summary>
    private double LeadInShortfallFt(LatLon position, PathPrimitiveBezier bezier)
    {
        (double Lat, double Lon) playbackStart = bezier.Curve.Evaluate(_bezierT);
        var curveStart = new LatLon(bezier.Curve.P0Lat, bezier.Curve.P0Lon);
        double fromPlaybackStartFt = GeoMath.DistanceNm(new LatLon(playbackStart.Lat, playbackStart.Lon), curveStart) * GeoMath.FeetPerNm;
        if (fromPlaybackStartFt > AirportGroundLayout.AtNodeToleranceFt)
        {
            return 0.0;
        }

        double entryTangentDeg = bezier.Curve.TangentBearing(0.0);
        double distFt = FromCurveStartFt(bezier, position);
        double deltaDeg = GeoMath.SignedBearingDifference(GeoMath.BearingTo(position, curveStart), entryTangentDeg);
        double alongFt = distFt * Math.Cos(deltaDeg * (Math.PI / 180.0));

        return alongFt > TeleportToleranceFt ? alongFt : 0.0;
    }

    /// <summary>
    /// Record how far the aircraft stands from the point an arc primitive is about to play from, as a
    /// constant lat/lon offset the playback adds to every position it writes until the blend distance
    /// (<see cref="_arcEntryBlendFt"/>, sized here from the offset) has bled it off. The blend never outlasts
    /// <paramref name="remainingArcLengthFt"/>, the travel the primitive has left, so playback still reaches
    /// the to-node on the painted line. An offset past <see cref="MaxArcEntryOffsetFt"/> is refused with its
    /// own message before the blend is set up: at that distance the route handed the playback a curve the
    /// aircraft is not on, which no blend rate repairs.
    /// </summary>
    private void CaptureArcEntryOffset(PhaseContext ctx, double curveLat, double curveLon, PathPrimitiveKind kind, double remainingArcLengthFt)
    {
        _arcEntryOffsetLatDeg = ctx.Aircraft.Position.Lat - curveLat;
        _arcEntryOffsetLonDeg = ctx.Aircraft.Position.Lon - curveLon;

        double offsetFt = GeoMath.DistanceNm(ctx.Aircraft.Position, new LatLon(curveLat, curveLon)) * GeoMath.FeetPerNm;
        double rateCappedFt = Math.Max(ArcEntryBlendFt, offsetFt / Math.Tan(MaxBlendTrackDeg * (Math.PI / 180.0)));
        _arcEntryBlendFt = remainingArcLengthFt > 0.0 ? Math.Min(rateCappedFt, remainingArcLengthFt) : rateCappedFt;

        if (offsetFt <= MaxArcEntryOffsetFt)
        {
            return;
        }

        string message =
            $"[Nav] arc entry: {ctx.Aircraft.Callsign} is {offsetFt:F1} ft from the {kind} it was told to play — "
            + "the route started a curve the aircraft is not on";

        if (ThrowOnTeleport)
        {
            throw new InvalidOperationException(message);
        }

        Log.Log3(message);
    }

    /// <summary>
    /// The fraction of the captured arc-entry offset still applied after <paramref name="traveledSinceEntryFt"/>
    /// of travel along the primitive: 1 at the entry, falling linearly to 0 over the blend distance sized at
    /// the entry (<see cref="_arcEntryBlendFt"/>). Position stays a pure function of playback progress plus
    /// one constant captured at the entry, so invariant I2 (position and heading cannot drift apart) holds.
    /// </summary>
    private double ArcEntryBlendFactor(double traveledSinceEntryFt) => Math.Max(0.0, 1.0 - (traveledSinceEntryFt / _arcEntryBlendFt));

    /// <summary>
    /// Assert that closed-form arc playback wrote the aircraft no further than it drove this sub-tick.
    /// <paramref name="dsFt"/> is the arc-length the integrator advanced; anything materially beyond it is a
    /// position the aircraft did not taxi to — an offset applied whole rather than bled off, a restore
    /// resuming at the wrong progress, or a primitive built from the wrong pose. Throws under
    /// <see cref="ThrowOnTeleport"/> (tests), logs an error otherwise (the shipping app).
    /// </summary>
    internal static void CheckNoTeleport(string callsign, LatLon before, LatLon after, double dsFt, PathPrimitiveKind kind)
    {
        double movedFt = GeoMath.DistanceNm(before, after) * GeoMath.FeetPerNm;
        if (movedFt <= dsFt + TeleportToleranceFt)
        {
            return;
        }

        string message =
            $"[Nav] teleport: {callsign} moved {movedFt:F1} ft in one sub-tick on a {kind} that advanced {dsFt:F1} ft — "
            + $"closed-form playback wrote the aircraft somewhere it did not drive to. "
            + $"from=({before.Lat:F6},{before.Lon:F6}) to=({after.Lat:F6},{after.Lon:F6}).";

        if (ThrowOnTeleport)
        {
            throw new InvalidOperationException(message);
        }

        Log.Log4(message);
    }

    public NavigatorResult Tick(PhaseContext ctx, bool isLastSegment, Func<int, bool> isHoldShortCleared)
    {
        _restoredPlayback = null;
        _restoredForReplan = false;
        double headingBeforeDeg = ctx.Aircraft.TrueHeading.Degrees;
        _stopCurveBinds = false;
        _nudgedThisTick = false;
        LastPreTurnBlendDeg = 0.0;
        LastChordChainSteer = null;

        NavigatorResult result =
            (_turnAboutHold is { } hold) ? TickTurnAboutHold(ctx, hold)
            : (_turnAboutBrake is { } brake) ? TickTurnAboutBrake(ctx, brake)
            : _currentPrimitive switch
            {
                PathPrimitiveStraight s => TickStraight(ctx, s, isLastSegment, isHoldShortCleared),
                PathPrimitiveBezier b => TickBezier(ctx, b, isHoldShortCleared),
                PathPrimitiveSlowTurn t => TickSlowTurn(ctx, t),
                _ => NavigatorResult.ArrivedAtNode,
            };

        if (!_isDryRun && OrbitLimitReached(ctx, headingBeforeDeg))
        {
            return NavigatorResult.ArrivedAtNode;
        }

        if ((result == NavigatorResult.ArrivedAtNode) && TryEngagePendingTurnAbout(ctx))
        {
            return NavigatorResult.Navigating;
        }

        // When the entry-alignment slow-turn finishes, swap in the deferred
        // segment primitive and continue navigating in the same tick. The
        // synthetic arrival is internal — the route's own segment counter
        // hasn't advanced yet.
        if (result == NavigatorResult.ArrivedAtNode && _pendingSegmentPrimitive is not null)
        {
            CompleteEntryAlignment(ctx, isHoldShortCleared);
            return NavigatorResult.Navigating;
        }

        return result;
    }

    /// <summary>
    /// Corner-rounding radius (ft) for a turn of <paramref name="deflectionDeg"/> whose approach and
    /// departure legs are <paramref name="incomingRunFt"/> / <paramref name="outgoingRunFt"/> long.
    /// Tightens from the comfortable main-gear turn radius of <paramref name="aircraftType"/>
    /// (<see cref="CategoryPerformance.MainGearTurnRadiusFt(AircraftCategory, string?)"/>) toward the category's tight-turn
    /// floor when the shorter leg can't contain the comfortable tangent length (the radius whose tangent T = r·tan(δ/2) fits
    /// the shorter leg), so the rounding arc exits on the outgoing centerline rather than finishing wide.
    /// Returns the comfortable radius for a near-straight turn. Pure.
    /// </summary>
    internal static double AdaptiveCornerRadiusFt(
        AircraftCategory category,
        string? aircraftType,
        double deflectionDeg,
        double incomingRunFt,
        double outgoingRunFt
    )
    {
        double comfortable = CategoryPerformance.MainGearTurnRadiusFt(category, aircraftType);
        double halfTan = Math.Tan(deflectionDeg * 0.5 * Math.PI / 180.0);
        if (halfTan <= 1e-6)
        {
            return comfortable;
        }

        double fit = Math.Min(incomingRunFt, outgoingRunFt) / halfTan;
        return Math.Clamp(fit, CategoryPerformance.TightTurnFloorRadiusFt(category), comfortable);
    }

    /// <summary>
    /// The tangent length (nm) of a corner rounded at <paramref name="radiusFt"/> through <paramref name="turnDeg"/>: the arc
    /// starts r·tan(δ/2) short of the node. Zero for a corner that is not turned (δ ≤ 0) or one that cannot be rounded tangent
    /// to both legs (δ ≥ 180°). Pure — extracted for unit testing.
    /// </summary>
    internal static double RoundedCornerTangentNm(double radiusFt, double turnDeg)
    {
        if ((turnDeg <= 0.0) || (turnDeg >= 180.0))
        {
            return 0.0;
        }

        return radiusFt * Math.Tan(turnDeg * 0.5 * Math.PI / 180.0) / GeoMath.FeetPerNm;
    }

    /// <summary>
    /// Arrival threshold (nm) for a straight segment. When a sharp turn onto the next straight leg is
    /// coming up, applies tangent corner-rounding — arrive at the tangent point T = r·tan(δ/2)
    /// (r = <paramref name="roundingRadiusFt"/>, δ = corner deflection) and report
    /// <paramref name="roundingActive"/> true. Normally T is capped at 0.45·leg so rounding can't start
    /// before the midpoint; on a leg shorter than the COMFORTABLE tangent length (the tangent of
    /// <paramref name="comfortableRadiusFt"/>, the aircraft type's main-gear radius; two close junctions —
    /// e.g. SFO M2 between the B and A crossings) the cap is relaxed to the whole leg so the tightened
    /// arc can begin at the leg start and still exit on the outgoing centerline. Floored at the
    /// final-node threshold; on a leg with no room it falls back to the standard threshold and reports
    /// <paramref name="roundingActive"/> false (never an inverted [min, max] clamp, which would throw).
    /// A target carrying a hold-short (<paramref name="targetHasHoldShort"/>, cleared or not) is arrived at
    /// exactly, as a stop target is: no rounding, final-node threshold.
    /// Pure — extracted for unit testing.
    /// </summary>
    internal static double StraightArrivalThresholdNm(
        double cornerTurnDeg,
        double edgeLengthNm,
        double comfortableRadiusFt,
        double roundingRadiusFt,
        bool isLastSegment,
        bool isStopTarget,
        bool targetHasHoldShort,
        bool shortEdge,
        bool nextSegmentIsArc,
        bool nextSegmentIsShort,
        out bool roundingActive
    )
    {
        double halfTan = Math.Tan(cornerTurnDeg * 0.5 * Math.PI / 180.0);
        double comfortableTangentNm = comfortableRadiusFt * halfTan / GeoMath.FeetPerNm;
        bool tightLeg = edgeLengthNm < comfortableTangentNm;
        double maxRoundingNm = tightLeg ? edgeLengthNm : 0.45 * edgeLengthNm;
        roundingActive =
            !isLastSegment
            && !isStopTarget
            && !targetHasHoldShort
            && (cornerTurnDeg > EntryAlignmentThresholdDeg)
            && (maxRoundingNm > FinalNodeArrivalThresholdNm);

        if (roundingActive)
        {
            double tFt = roundingRadiusFt * halfTan;
            return Math.Clamp(tFt / GeoMath.FeetPerNm, FinalNodeArrivalThresholdNm, maxRoundingNm);
        }

        return (isLastSegment || shortEdge || isStopTarget || targetHasHoldShort || nextSegmentIsArc || nextSegmentIsShort)
            ? FinalNodeArrivalThresholdNm
            : NodeArrivalThresholdNm;
    }

    /// <summary>
    /// Arrival threshold (nm) for the straight a turn about holds on its roll-out bearing <paramref name="offsetFt"/> (d)
    /// inside the coming turn of <paramref name="cornerTurnDeg"/> (δ) onto a straight leg: the tangent length that lays the
    /// node turn of radius <paramref name="roundingRadiusFt"/> (R) tangent to both the offset line and the outgoing
    /// centreline, so the arc exits on that centreline with no offset left for pure pursuit to steer out.
    ///
    /// <para>
    /// Derivation. Put the node at the origin, the incoming centreline along +x and the outgoing centreline leaving the
    /// node at δ toward the inside, where the offset line runs at y = d. An arc of radius R tangent to both lines has its
    /// centre R from each: at y = d + R, and R inside the outgoing line, so x_c·sin δ = (d + R)·cos δ − R. The arc leaves
    /// the offset line at x = x_c = −R·tan(δ/2) + d·cot δ, which is R·tan(δ/2) − d·cot δ short of abeam the node: the
    /// plain tangent length R·tan(δ/2) when d = 0, shorter for a bend under 90° (the inside line meets the outgoing one
    /// sooner) and longer for one over 90°. It joins the outgoing centreline R·tan(δ/2) + d / sin δ beyond the node and
    /// sweeps δ. With the plain tangent length instead, the arc ends d·cos δ off the outgoing centreline, inside it for a
    /// bend under 90° and across it for one over 90° (N152SP at KOAK: 8 ft inside a 104° bend, 2 ft across H's line, then
    /// steered 15° past H's bearing to get back). Clamped to the final-node floor and to <paramref name="edgeLengthNm"/>,
    /// the held line itself, which begins where the aircraft rolled out.
    /// </para>
    /// </summary>
    internal static double OffsetLineArrivalThresholdNm(double cornerTurnDeg, double edgeLengthNm, double roundingRadiusFt, double offsetFt)
    {
        double deltaRad = cornerTurnDeg * Math.PI / 180.0;
        double tangentFt = (roundingRadiusFt * Math.Tan(deltaRad / 2.0)) - (offsetFt / Math.Tan(deltaRad));
        return Math.Clamp(tangentFt / GeoMath.FeetPerNm, FinalNodeArrivalThresholdNm, Math.Max(FinalNodeArrivalThresholdNm, edgeLengthNm));
    }

    /// <summary>
    /// The arrival of the straight held on a turn about's offset line (<see cref="OffsetLineArrivalThresholdNm"/>): its
    /// threshold (nm) and the tangent length (nm) the braking curve aims the corner's speed at. The node turn begins where
    /// the straight arrives, so the corner's speed is aimed at the threshold itself, where the turn's fit equals
    /// <paramref name="radiusFt"/>. Pure — extracted for unit testing.
    /// </summary>
    internal static (double ThresholdNm, double TangentNm) OffsetLineArrival(
        double cornerTurnDeg,
        double edgeLengthNm,
        double radiusFt,
        double offsetFt
    )
    {
        double thresholdNm = OffsetLineArrivalThresholdNm(cornerTurnDeg, edgeLengthNm, radiusFt, offsetFt);
        return (thresholdNm, thresholdNm);
    }

    /// <summary>
    /// Perpendicular distance (ft) from <paramref name="position"/> to the infinite line through the current segment's
    /// from-point and target, read by the establish-straight gate. Zero for a zero-length segment, which has no line.
    /// </summary>
    private double OffsetFromSegmentLineFt(LatLon position, double edgeLengthNm)
    {
        if (edgeLengthNm < 1e-9)
        {
            return 0.0;
        }

        var segmentFrom = new LatLon(_segmentFromLat, _segmentFromLon);
        var segmentHeading = new TrueHeading(GeoMath.BearingTo(segmentFrom, new LatLon(TargetLat, TargetLon)));
        return Math.Abs(GeoMath.SignedCrossTrackDistanceNm(position, segmentFrom, segmentHeading)) * GeoMath.FeetPerNm;
    }

    /// <summary>
    /// The arrival threshold (nm) of a stop planned on the sub-ticked curve (<see cref="PlansStopsOnSubTicks"/>): half a
    /// sub-tick's braking distance, a·dt²/2. On that curve the stop is a·dt² away when the aircraft starts the sub-tick
    /// that brings it there at one sub-tick of braking, so <see cref="FinalNodeArrivalThresholdNm"/> (1.8 ft, more than
    /// a·dt² for every category) would take the hold a sub-tick early, from twice the speed the curve arrives at.
    /// </summary>
    private double SubTickStopArrivalThresholdNm(PhaseContext ctx)
    {
        double decelRate = DecelRateKts ?? CategoryPerformance.TaxiDecelRate(ctx.Category);
        return decelRate * ctx.DeltaSeconds * ctx.DeltaSeconds / 2.0 / 3600.0;
    }

    private NavigatorResult TickStraight(PhaseContext ctx, PathPrimitiveStraight prim, bool isLastSegment, Func<int, bool> isHoldShortCleared)
    {
        ResetDiagCaps();
        double distNm = GeoMath.DistanceNm(ctx.Aircraft.Position, new LatLon(TargetLat, TargetLon));
        double edgeLengthNm = GeoMath.DistanceNm(new LatLon(_segmentFromLat, _segmentFromLon), new LatLon(TargetLat, TargetLon));

        // Foot-of-perpendicular along the segment line: along-track progress (alongNm) and cross-track
        // offset (crossTrackOffsetFt). Computed once here for both the segment-advance test below and the
        // pure-pursuit steering further down. A zero-length segment has nothing to project onto.
        double alongNm = 0.0;
        double crossTrackOffsetFt = 0.0;
        if (edgeLengthNm >= 1e-9)
        {
            (LatLon foot, double along, bool _) = GeoMath.FootOfPerpendicular(
                ctx.Aircraft.Position,
                new LatLon(_segmentFromLat, _segmentFromLon),
                new LatLon(TargetLat, TargetLon)
            );
            alongNm = along;
            crossTrackOffsetFt = GeoMath.DistanceNm(ctx.Aircraft.Position, foot) * GeoMath.FeetPerNm;
        }

        StraightArrival arrival = ResolveStraightArrival(ctx, prim, edgeLengthNm, isLastSegment);
        bool isStopTarget = _currentNodeRequiredSpeed <= 0.0;
        double arrivalThresholdNm = arrival.ThresholdNm;
        bool overshot = distNm > PrevDistToTarget && PrevDistToTarget < OvershootDetectionNm;
        bool stalledAtThreshold = ctx.Aircraft.GroundSpeed < 0.5 && distNm < arrivalThresholdNm + 0.001;
        bool straightArrived = distNm <= arrivalThresholdNm;

        // Advance-on-pass: the aircraft's along-track projection has reached/passed the to-node. On the
        // centerline this coincides with normal arrival; off the centerline (a pure-pursuit overshoot of a
        // short segment) it advances instead of circling the node it can no longer converge on — the
        // orbit the invariant in Tick() backstops. Excluded for stop targets and the last segment, where
        // the aircraft must arrive precisely at the node rather than pass it.
        bool passedAlongTrack = (edgeLengthNm >= 1e-9) && (alongNm >= edgeLengthNm) && !isStopTarget && !isLastSegment;

        // A stop target the aircraft has already passed along-track cannot be reached without
        // reversing ~180°. Arrive in place (stop here) instead of steering backward onto it. This
        // fires only once the aircraft is past the stop — a normal approach (alongNm < edgeLengthNm)
        // still arrives precisely at the hold-short line via straightArrived. (Issue #172.)
        bool stopTargetBehind = isStopTarget && (edgeLengthNm >= 1e-9) && (alongNm >= edgeLengthNm);

        if (straightArrived || overshot || stalledAtThreshold || passedAlongTrack || stopTargetBehind)
        {
            SteerOnArrival(ctx, arrival);
            PrevDistToTarget = double.MaxValue;
            return NavigatorResult.ArrivedAtNode;
        }

        // Pure-pursuit steering on straight segments: steer toward a look-ahead
        // point on the segment line, not toward the target node directly.
        //
        // Why: if the aircraft is off-segment (e.g. spawned at Coordinates
        // slightly off a taxiway, or nudged by a prior corner), bearing-to-
        // target cuts diagonally across terrain rather than re-acquiring the
        // segment line. The look-ahead projects the aircraft's foot-of-
        // perpendicular forward along the segment, so the steering target
        // sits on the segment — convergence onto the line is first-class
        // instead of implicit-on-arrival.
        //
        // Fallback: a zero-length segment means we have nothing to project
        // onto. Steer at the target directly (matches pre-change behaviour).
        double bearingToSteerDeg =
            edgeLengthNm < 1e-9
                ? GeoMath.BearingTo(ctx.Aircraft.Position, new LatLon(TargetLat, TargetLon))
                : PurePursuitSteerDeg(ctx, new StraightFoot(alongNm, crossTrackOffsetFt, edgeLengthNm), isStopTarget, isHoldShortCleared);

        bearingToSteerDeg = PreTurnBlendSteerDeg(ctx, bearingToSteerDeg, distNm, isStopTarget, isHoldShortCleared);
        bearingToSteerDeg = LoneBendSteerDeg(ctx, bearingToSteerDeg);
        double maxTurnDeg = GroundYawRateNow(ctx) * ctx.DeltaSeconds;
        SteerToward(ctx, bearingToSteerDeg, maxTurnDeg);

        double lineOffsetFt = OffsetFromSegmentLineFt(ctx.Aircraft.Position, edgeLengthNm);
        _reacquireArmed &= (lineOffsetFt > ReacquireOffsetFt);
        double targetSpeed = Math.Min(
            StraightTargetSpeed(ctx, new StraightApproach(distNm, arrival.TangentNm, lineOffsetFt), isLastSegment, isHoldShortCleared),
            LoneBendSpeedCapKts(ctx)
        );
        PublishSpeed(ctx, targetSpeed);

        PrevDistToTarget = distNm;
        UpdateDiag(ctx, distNm, bearingToSteerDeg, targetSpeed, onArc: false);

        if (Log.IsEnabled(LogLevel.Debug))
        {
            double hdgErr = GeoMath.SignedBearingDifference(ctx.Aircraft.TrueHeading.Degrees, bearingToSteerDeg);
            double segBearingDeg = GeoMath.BearingTo(new LatLon(_segmentFromLat, _segmentFromLon), new LatLon(TargetLat, TargetLon));
            Log.NavTickStraightCsSegPosHdg(
                ctx.Aircraft.Callsign,
                TargetNodeId,
                ctx.Aircraft.Position.Lat,
                ctx.Aircraft.Position.Lon,
                ctx.Aircraft.TrueHeading.Degrees,
                bearingToSteerDeg,
                hdgErr,
                distNm * GeoMath.FeetPerNm,
                edgeLengthNm * GeoMath.FeetPerNm,
                segBearingDeg,
                ctx.Aircraft.IndicatedAirspeed,
                targetSpeed,
                crossTrackOffsetFt,
                lineOffsetFt,
                ctx.Aircraft.Ground.SpeedLimit?.ToString("F1", CultureInfo.InvariantCulture) ?? "(none)",
                arrivalThresholdNm,
                LastPreTurnBlendDeg,
                stalledAtThreshold,
                _nextSegmentBearing?.ToString("F1", CultureInfo.InvariantCulture) ?? "(none)"
            );
        }

        return NavigatorResult.Navigating;
    }

    /// <summary>
    /// The aircraft's foot on the current straight: <see cref="AlongNm"/> along it, <see cref="CrossTrackOffsetFt"/> off it to the
    /// clamped foot, and the straight's <see cref="EdgeLengthNm"/>.
    /// </summary>
    private readonly record struct StraightFoot(double AlongNm, double CrossTrackOffsetFt, double EdgeLengthNm);

    /// <summary>
    /// Where a straight ends: its arrival threshold (nm), whether a sharp corner is rounded at its tangent point, the tangent
    /// length (nm) the braking curve aims the corner's speed at (zero where the node itself is the aim; on the offset line a
    /// turn about holds, the arrival threshold, where the node turn begins), and whether the straight ends on a lone bend's
    /// arc (<see cref="LoneBendArc"/>), whose entry tangent point the braking curve then aims the bend's speed at.
    /// </summary>
    private readonly record struct StraightArrival(double ThresholdNm, bool SharpCornerAhead, double TangentNm, bool OnLoneBend);

    /// <summary>
    /// The straight's own approach to its to-node: <see cref="DistNm"/> to the node, the corner's <see cref="TangentNm"/> short
    /// of it where the arc begins, and the aircraft's <see cref="LineOffsetFt"/> off the segment line.
    /// </summary>
    private readonly record struct StraightApproach(double DistNm, double TangentNm, double LineOffsetFt);

    /// <summary>
    /// The distances a braking limit is measured over: <see cref="ToEndpointNm"/> to the current node, the rounded corner's
    /// <see cref="TangentNm"/> short of it (zero where the node itself is the aim), and <see cref="LookaheadNm"/>, this tick's
    /// travel. An arc's entry speed (a rounded slow-turn corner, a future slow-turn corner, a painted fillet's profile sample)
    /// is planned from where the aircraft will be after this tick, so it is still on its braking curve when the arc begins;
    /// every other term (a gentle corner's speed, the route-end hand-off, a bar, a connector, a stop) keeps its exact distance.
    /// </summary>
    private readonly record struct BrakingDistances(double ToEndpointNm, double TangentNm, double LookaheadNm)
    {
        /// <summary>
        /// The distance to the current node's speed: to a rounded corner's tangent point, one tick ahead; the node itself
        /// otherwise.
        /// </summary>
        public double NodeNm(double reqSpeed) =>
            ((TangentNm > 0.0) && (reqSpeed > 0.0)) ? Math.Max(0.0, ToEndpointNm - TangentNm - LookaheadNm) : ToEndpointNm;

        /// <summary>The distance to a future constraint <paramref name="pathDist"/> past the node, one tick ahead for an arc's entry speed.</summary>
        public double FutureNm(double pathDist, double reqSpeed, bool isArcEntry) =>
            Math.Max(0.0, ToEndpointNm + pathDist - ((isArcEntry && (reqSpeed > 0.0)) ? LookaheadNm : 0.0));
    }

    /// <summary>The distance (nm) the aircraft covers in one tick at its current ground speed.</summary>
    private static double OneTickTravelNm(PhaseContext ctx) => Math.Max(0.0, ctx.Aircraft.GroundSpeed) / 3600.0 * ctx.DeltaSeconds;

    /// <summary>
    /// The arrival of the straight <paramref name="prim"/>. Tight arrival threshold when any of:
    /// <list type="bullet">
    /// <item>last segment of the route (always stop precisely);</item>
    /// <item>the current target is a stop (<see cref="_currentNodeRequiredSpeed"/> &lt;= 0);</item>
    /// <item>the current target carries a hold-short, cleared or not (a cleared crossing hands off to CrossingRunwayPhase at
    /// the bar, not short of it);</item>
    /// <item>the next segment is an arc — TickBezier writes position directly from curve state at engagement (invariant I2),
    /// so the loose 91 ft threshold would teleport the aircraft up to 91 ft to the arc entry node on the first TickBezier
    /// call; the tight threshold bounds the teleport to &lt;2 ft (imperceptible);</item>
    /// <item>the effective edge (segment start to current TargetLat/Lon) is shorter than 1.5× the loose threshold. This
    /// handles the hold-short override — TaxiingPhase moves the target from the graph to-node to a virtual HS position closer
    /// to the aircraft, which makes the effective edge short even when the underlying segment is long. Without this check,
    /// the loose 91 ft arrival threshold can fire 10-80 ft short of a hold-short stop, leaving the aircraft parked well behind
    /// the painted line.</item>
    /// </list>
    /// <para>
    /// Tangent corner-rounding: when a SHARP turn onto the next (straight) segment is coming up, arrive at the tangent point
    /// T = r·tan(δ/2) before the vertex (r = main-gear radius, δ = corner deflection) instead of at the vertex. The next
    /// segment's entry-alignment slow-turn then anchors at that tangent point, so its main-gear-turn-radius arc is tangent to
    /// BOTH legs and exits ON the outgoing centerline (aligned, no lateral offset) — eliminating the pure-pursuit
    /// re-acquisition that otherwise overshoots ~40° per corner. This is judgmental oversteer / corner-cutting
    /// (aviation-reviewed: T is the tangent length of a simple circular curve, AC 150/5300-13). Skipped when the next segment
    /// is itself an arc (the arc rounds the corner) or the target is a stop / route end / a node carrying a hold-short
    /// (cleared or not), which the aircraft arrives at exactly. T is clamped into the current leg so the arc start can't
    /// precede the segment. The braking curve aims the corner's speed at that tangent point.
    /// </para>
    /// </summary>
    private StraightArrival ResolveStraightArrival(PhaseContext ctx, PathPrimitiveStraight prim, double edgeLengthNm, bool isLastSegment)
    {
        bool shortEdge = edgeLengthNm < NodeArrivalThresholdNm * 1.5;
        bool isStopTarget = _currentNodeRequiredSpeed <= 0.0;
        if (FlownLoneBend(ctx, _loneBendAhead, ahead: true) is { } bend)
        {
            return new StraightArrival(FinalNodeArrivalThresholdNm, SharpCornerAhead: false, bend.TangentFt / GeoMath.FeetPerNm, OnLoneBend: true);
        }

        double cornerTurnDeg = (!_nextSegmentIsArc && _nextSegmentBearing is { } nb) ? GeoMath.AbsBearingDifference(prim.BearingDeg, nb) : 0.0;
        double thresholdNm = StraightArrivalThresholdNm(
            cornerTurnDeg,
            edgeLengthNm,
            MainGearRadiusFt(ctx),
            _cornerRoundingRadiusFt,
            isLastSegment,
            isStopTarget,
            _targetHasHoldShort,
            shortEdge,
            _nextSegmentIsArc,
            _nextSegmentIsShort,
            out bool sharpCornerAhead
        );
        if (sharpCornerAhead && (_turnAboutRollOutOffsetFt > 0.0))
        {
            (double offsetThresholdNm, double offsetTangentNm) = OffsetLineArrival(
                cornerTurnDeg,
                edgeLengthNm,
                _cornerRoundingRadiusFt,
                _turnAboutRollOutOffsetFt
            );
            return new StraightArrival(offsetThresholdNm, SharpCornerAhead: true, TangentNm: offsetTangentNm, OnLoneBend: false);
        }

        if (isStopTarget && PlansStopsOnSubTicks)
        {
            thresholdNm = SubTickStopArrivalThresholdNm(ctx);
        }

        double tangentNm = sharpCornerAhead ? Math.Min(RoundedCornerTangentNm(_cornerRoundingRadiusFt, cornerTurnDeg), thresholdNm) : 0.0;
        return new StraightArrival(thresholdNm, sharpCornerAhead, tangentNm, OnLoneBend: false);
    }

    /// <summary>
    /// The target speed (kts) on a straight <see cref="StraightApproach.DistNm"/> short of its to-node: the braking-curve target
    /// (<see cref="ComputeTargetSpeed"/>, the corner's speed aimed at its tangent point), held to <see cref="ReacquireSpeedKts"/>
    /// while the establish-straight gate is armed (<see cref="_reacquireArmed"/>) and <see cref="StraightApproach.LineOffsetFt"/>
    /// puts the aircraft more than <see cref="ReacquireOffsetFt"/> off the segment line (within it the gate disarms), and
    /// capped so one step covers no more than 80 % of the remaining distance where the aircraft must arrive at the node
    /// precisely.
    /// </summary>
    private double StraightTargetSpeed(PhaseContext ctx, StraightApproach approach, bool isLastSegment, Func<int, bool> isHoldShortCleared)
    {
        double distNm = approach.DistNm;
        double lineOffsetFt = approach.LineOffsetFt;
        double targetSpeed = ComputeTargetSpeed(ctx, distNm, approach.TangentNm, isHoldShortCleared);

        // Establish-straight gate (Boeing FCTM "roll straight, then add thrust"):
        // armed only after a pivot, a sharp corner
        // or a start from rest (ReacquireGateArms); while displaced off the segment
        // centerline, hold a slow re-acquire speed instead of accelerating. The
        // from-rest spot-exit pivot has no incoming leg to round tangent and so
        // finishes off the outgoing centerline. A straight entered at speed through
        // a gentle node (a chord-chain curve, an early arrival at a gentle bend)
        // or off a rollout is steered back at taxi speed (AC 150/5300-13B ch.1;
        // AIM 4-3-21). The offset is measured from the segment's unclamped line,
        // not the clamped foot. Back within ReacquireOffsetFt the gate disarms (TickStraight).
        if (_reacquireArmed)
        {
            targetSpeed = Math.Min(targetSpeed, ReacquireSpeedKts);
        }

        bool isStopTarget = _currentNodeRequiredSpeed <= 0.0;

        // Safety backstop: cap target speed so the aircraft cannot cover more
        // than ~80% of the remaining distance in a single tick. It applies only
        // where the aircraft must arrive at the node PRECISELY rather than merely
        // pass it:
        //   - a stop target (the hold-short bar it has to come to rest on),
        //   - the last segment of the route (same),
        //   - an arc entry — TickBezier writes position from curve state at
        //     engagement (invariant I2), so arriving late here teleports the
        //     aircraft up to the arrival threshold onto the arc's start point.
        // A pass-through node on a straight polyline needs none of that:
        // TickStraight's advance-on-pass rule retires the segment as soon as the
        // along-track projection passes the node, and the overshoot watchdog
        // backstops the rest. Applying it there instead ratchets the speed down
        // a chord chain — every chord of the SFO 28R taxiway-T exit is short
        // enough to arrive on the tight 1.8 ft threshold, so the cap (~1.9 kt per
        // remaining foot at Δt = 0.25 s) slashed the target over the last ~16 ft
        // of each one, and physics could not recover the loss at the 1.0 kt/s
        // taxi accel rate before the next node (SKW3398: 37 kt down to 17, 39 s
        // of runway occupancy over 1,242 ft).
        if (ctx.DeltaSeconds > 0 && distNm > 0 && (isStopTarget || isLastSegment || _nextSegmentIsArc))
        {
            double maxSpeedForDist = distNm * 0.8 / ctx.DeltaSeconds * 3600.0;
            targetSpeed = Math.Min(targetSpeed, maxSpeedForDist);
        }

        return targetSpeed;
    }

    /// <summary>
    /// Play a fillet's true cubic Bézier by arc-length. Each tick advances the curve parameter by
    /// Δt = ds / |B'(t)| (ds = v·dt) and writes position + tangent heading directly from the curve
    /// (invariant I2). Because the curve's endpoints are the segment's graph nodes, playback ends
    /// exactly on the to-node — there is no circle-approximation undershoot, so the next segment
    /// starts on-centerline rather than tripping the re-acquire speed gate.
    /// </summary>
    private NavigatorResult TickBezier(PhaseContext ctx, PathPrimitiveBezier prim, Func<int, bool> isHoldShortCleared)
    {
        ResetDiagCaps();
        LatLon positionBefore = ctx.Aircraft.Position;

        // First tick of this primitive: resolve where along the curve the aircraft stands and capture the
        // entry offset from its live position — after the physics step the install could not see.
        bool entryTick = _arcEntryPending;
        if (_arcEntryPending)
        {
            ResumeBezierFromPosition(ctx, prim);
            _arcEntryPending = false;
        }

        // Speed floor (I7: no pivot-in-place). If effectively stopped or held this pass, hold the current tangent
        // and target speed and bail — physics re-accelerates before the curve can advance.
        double vKts = ctx.Aircraft.IndicatedAirspeed;
        if (ArcStepFt(ctx) is not { } dsFt)
        {
            double tang = prim.Curve.TangentBearing(_bezierT);
            ctx.Targets.TargetTrueHeading = new TrueHeading(tang);
            PublishSpeed(ctx, ComputeTargetSpeed(ctx, BezierRemainingNm(prim), 0.0, isHoldShortCleared));
            return NavigatorResult.Navigating;
        }

        // Advance arc-length ds (this pass's v·dt plus any travel a held pass left unplayed): down the lead-in first (a
        // shortfall the aircraft has still to drive), then along the curve, stepping the parameter by ds / |B'(t)|.
        double vFtPerSec = vKts * GeoMath.FeetPerNm / 3600.0;
        AdvanceBezier(prim, dsFt);
        _arcEntryTravelledFt += dsFt;

        // Write position + heading directly from the playback state (invariant I2), plus what is left of the
        // entry offset — the aircraft converges onto the painted curve over ArcEntryBlendFt of travel
        // instead of being written onto it in one sub-tick.
        (double lat, double lon, double tangentDeg) = BezierPlaybackPose(prim);
        double entryBlend = ArcEntryBlendFactor(_arcEntryTravelledFt);
        ctx.Aircraft.Position = new LatLon(lat + (_arcEntryOffsetLatDeg * entryBlend), lon + (_arcEntryOffsetLonDeg * entryBlend));
        double headingBeforeDeg = ctx.Aircraft.TrueHeading.Degrees;
        ctx.Aircraft.TrueHeading = new TrueHeading(tangentDeg);
        double remainingNm = BezierRemainingNm(prim);
        double remainingArcSeconds = (_bezierT >= 1.0 - 1e-9) ? 0.0 : (remainingNm * GeoMath.FeetPerNm / vFtPerSec);
        RecordClosedFormYawRate(ctx, headingBeforeDeg, entryTick, remainingArcSeconds);
        if (!_isDryRun)
        {
            CheckNoTeleport(ctx.Aircraft.Callsign, positionBefore, ctx.Aircraft.Position, dsFt, prim.Kind);
        }

        // Mirror into targets so physics does not fight the closed-form state.
        ctx.Targets.TargetTrueHeading = new TrueHeading(tangentDeg);
        double targetSpeed = ComputeTargetSpeed(ctx, remainingNm, 0.0, isHoldShortCleared);
        PublishSpeed(ctx, targetSpeed);

        double distToNode = GeoMath.DistanceNm(ctx.Aircraft.Position, new LatLon(TargetLat, TargetLon));
        PrevDistToTarget = distToNode;
        UpdateDiag(ctx, distToNode, tangentDeg, targetSpeed, onArc: true);

        if (Log.IsEnabled(LogLevel.Debug))
        {
            Log.NavTickBezierCsSegPosTan(
                ctx.Aircraft.Callsign,
                TargetNodeId,
                ctx.Aircraft.Position.Lat,
                ctx.Aircraft.Position.Lon,
                tangentDeg,
                _bezierT,
                dsFt,
                vKts,
                _bezierTraveledFt,
                distToNode * GeoMath.FeetPerNm
            );
        }

        if (_bezierT >= 1.0 - 1e-9)
        {
            if (_nextSegmentBearing is { } nextBrg)
            {
                double maxTurnArc = GroundYawRateNow(ctx) * ctx.DeltaSeconds;
                Nudge(ctx, nextBrg, maxTurnArc);
            }
            PrevDistToTarget = double.MaxValue;
            return NavigatorResult.ArrivedAtNode;
        }

        return NavigatorResult.Navigating;
    }

    /// <summary>
    /// Spend one sub-tick's <paramref name="dsFt"/> of travel on the primitive: the lead-in comes first (the
    /// aircraft is still rolling up to the curve's start point), and whatever is left of the step advances the
    /// curve parameter, so no distance is created or lost at the hand-over.
    /// </summary>
    private void AdvanceBezier(PathPrimitiveBezier prim, double dsFt)
    {
        double remainingFt = dsFt;
        if (_bezierLeadInRemainingFt > 0.0)
        {
            double consumedFt = Math.Min(remainingFt, _bezierLeadInRemainingFt);
            _bezierLeadInRemainingFt -= consumedFt;
            remainingFt -= consumedFt;
            if (_bezierLeadInRemainingFt > 0.0)
            {
                return;
            }

            _bezierLeadInRemainingFt = 0.0;
        }

        double paramSpeedFt = prim.Curve.DerivativeMagnitudeFt(_bezierT);
        _bezierT = paramSpeedFt > 1e-6 ? Math.Min(1.0, _bezierT + (remainingFt / paramSpeedFt)) : 1.0;
        _bezierTraveledFt += remainingFt;
    }

    /// <summary>
    /// Where the Bézier playback currently sits, before the entry offset is added: on the lead-in, back along
    /// the entry tangent from the curve's start point; otherwise on the curve itself.
    /// </summary>
    private (double Lat, double Lon, double TangentDeg) BezierPlaybackPose(PathPrimitiveBezier prim)
    {
        if (_bezierLeadInRemainingFt <= 0.0)
        {
            (double curveLat, double curveLon) = prim.Curve.Evaluate(_bezierT);
            return (curveLat, curveLon, prim.Curve.TangentBearing(_bezierT));
        }

        double entryTangentDeg = prim.Curve.TangentBearing(0.0);
        LatLon lead = GeoMath.ProjectPoint(
            new LatLon(prim.Curve.P0Lat, prim.Curve.P0Lon),
            new TrueHeading((entryTangentDeg + 180.0) % 360.0),
            _bezierLeadInRemainingFt / GeoMath.FeetPerNm
        );
        return (lead.Lat, lead.Lon, entryTangentDeg);
    }

    /// <summary>
    /// Remaining distance (nm) to the end of the current Bézier, for the braking-curve distance-to-endpoint:
    /// the lead-in still to be driven plus the arc length still to be played.
    /// </summary>
    private double BezierRemainingNm(PathPrimitiveBezier prim) =>
        (Math.Max(0.0, prim.LengthFt - _bezierTraveledFt) + _bezierLeadInRemainingFt) / GeoMath.FeetPerNm;

    /// <summary>
    /// The travel (ft) this pass's arc playback advances by, or null when it plays none. A pass whose speed limit holds the
    /// aircraft (below <see cref="ArcSpeedFloorKts"/>) plays none and keeps what it owes — this sub-tick's v·dt, which physics
    /// drove on the sub-tick before — in <see cref="_arcUnplayedFt"/>; an aircraft below the floor plays none and leaves the
    /// carry as it is; otherwise the step is v·dt plus the carry, which it spends.
    /// </summary>
    private double? ArcStepFt(PhaseContext ctx)
    {
        double vKts = ctx.Aircraft.IndicatedAirspeed;
        double owedFt = _arcUnplayedFt + (vKts * GeoMath.FeetPerNm / 3600.0 * ctx.DeltaSeconds);
        if (ctx.Aircraft.Ground.SpeedLimit is < ArcSpeedFloorKts)
        {
            _arcUnplayedFt = owedFt;
            return null;
        }

        if (vKts < ArcSpeedFloorKts)
        {
            return null;
        }

        _arcUnplayedFt = 0.0;
        return owedFt;
    }

    private double CurrentSlowTurnTangentDeg(PathPrimitiveSlowTurn prim)
    {
        double tangent = prim.RightTurn ? _arcBearingFromCenterDeg + 90.0 : _arcBearingFromCenterDeg - 90.0;
        return ((tangent % 360.0) + 360.0) % 360.0;
    }

    private NavigatorResult TickSlowTurn(PhaseContext ctx, PathPrimitiveSlowTurn prim)
    {
        ResetDiagCaps();
        LatLon positionBefore = ctx.Aircraft.Position;

        // First tick of this primitive: capture the entry offset from the live position (see TickBezier).
        bool entryTick = _arcEntryPending;
        if (_arcEntryPending)
        {
            CaptureSlowTurnEntry(ctx, prim);
            _arcEntryPending = false;
        }

        // I7 speed floor — aircraft must be moving forward, and not held this pass, before the arc can advance.
        // Target speed is held at the primitive's cap so physics re-accelerates us.
        double vKts = ctx.Aircraft.IndicatedAirspeed;
        double cappedTarget = ClampBySpeedLimit(ctx, prim.MaxSpeedKts);
        if (ArcStepFt(ctx) is not { } dsFt)
        {
            double currentTangent = CurrentSlowTurnTangentDeg(prim);
            ctx.Targets.TargetTrueHeading = new TrueHeading(currentTangent);
            PublishSpeed(ctx, prim.MaxSpeedKts);
            return NavigatorResult.Navigating;
        }

        // Advance the arc by ds (this pass's v·dt plus any travel a held pass left unplayed), clamped to remaining sweep.
        double vFtPerSec = vKts * GeoMath.FeetPerNm / 3600.0;
        double dAngleRad = dsFt / prim.RadiusFt;
        double dAngleDeg = dAngleRad * (180.0 / Math.PI);
        dAngleDeg = Math.Min(dAngleDeg, _arcRemainingSweepDeg);

        double signed = prim.RightTurn ? +dAngleDeg : -dAngleDeg;
        _arcBearingFromCenterDeg = (((_arcBearingFromCenterDeg + signed) % 360.0) + 360.0) % 360.0;
        _arcRemainingSweepDeg = Math.Max(0.0, _arcRemainingSweepDeg - dAngleDeg);

        // Write position + heading directly from playback state (invariant I2), plus what is left of the
        // entry offset (zero for an arc built from the aircraft's own pose, which is the common case).
        (double lat, double lon) = GeoMath.ProjectPoint(
            new LatLon(prim.CenterLat, prim.CenterLon),
            new TrueHeading(_arcBearingFromCenterDeg),
            prim.RadiusNm
        );
        _arcEntryTravelledFt += dAngleDeg * (Math.PI / 180.0) * prim.RadiusFt;
        double entryBlend = ArcEntryBlendFactor(_arcEntryTravelledFt);
        double tangentDeg = CurrentSlowTurnTangentDeg(prim);
        ctx.Aircraft.Position = new LatLon(lat + (_arcEntryOffsetLatDeg * entryBlend), lon + (_arcEntryOffsetLonDeg * entryBlend));
        double headingBeforeDeg = ctx.Aircraft.TrueHeading.Degrees;
        ctx.Aircraft.TrueHeading = new TrueHeading(tangentDeg);
        double remainingArcSeconds = _arcRemainingSweepDeg * (Math.PI / 180.0) * prim.RadiusFt / vFtPerSec;
        RecordClosedFormYawRate(ctx, headingBeforeDeg, entryTick, remainingArcSeconds);
        if (!_isDryRun)
        {
            CheckNoTeleport(ctx.Aircraft.Callsign, positionBefore, ctx.Aircraft.Position, dsFt, prim.Kind);
        }

        // Speed policy: cap to the primitive's own MaxSpeedKts — no
        // ComputeTargetSpeed braking-curve logic because SlowTurn primitives
        // don't participate in the multi-segment speed constraint system.
        ctx.Targets.TargetTrueHeading = new TrueHeading(tangentDeg);
        PublishSpeed(ctx, prim.MaxSpeedKts);

        double distToNode = GeoMath.DistanceNm(ctx.Aircraft.Position, new LatLon(TargetLat, TargetLon));
        PrevDistToTarget = distToNode;
        UpdateDiag(ctx, distToNode, tangentDeg, cappedTarget, onArc: true);

        if (_arcRemainingSweepDeg <= 0.01)
        {
            // A turn-about jog hands straight on to its reversal, which starts on the jog's own exit tangent, so no nudge
            // plays between them. A completing turn-about reversal re-acquires the next bearing at the yaw its own tight
            // radius gives (ω·r on that radius); every other slow turn keeps the comfortable main-gear rate. A reversal whose
            // straight holds its roll-out bearing to abeam the node takes no nudge: that bearing is the one it keeps. Nor does
            // the node turn laid from that offset line: it exits on the outgoing centreline, which the nudge would turn it off.
            if (TakesEndOfArcNudge() && (_nextSegmentBearing is { } nextBrg))
            {
                NudgeAtSlowTurnEnd(ctx, prim, nextBrg);
            }
            _turnAboutReversalPlaying = false;
            PrevDistToTarget = double.MaxValue;
            return NavigatorResult.ArrivedAtNode;
        }

        return NavigatorResult.Navigating;
    }

    /// <summary>
    /// Whether a completing slow turn takes the end-of-arc nudge toward the next segment's bearing: not a turn-about jog
    /// handing on to its reversal, not a reversal whose straight holds its roll-out bearing, not the node turn laid from
    /// that offset line.
    /// </summary>
    private bool TakesEndOfArcNudge() => (_pendingTurnAboutArc is null) && !_turnAboutRollsOutAlongEdge && (_turnAboutRollOutOffsetFt <= 0.0);
}

internal static partial class GroundNavigatorTickLog
{
    [LoggerMessage(
        Level = LogLevel.Debug,
        Message = "[Nav] Bezier entry: cs={Callsign} t={T:F3} traveled={Trav:F1}ft leadIn={LeadIn:F1}ft "
            + "(aircraft {Dist:F1}ft from the curve start)"
    )]
    internal static partial void NavBezierEntryCsTTraveled(this ILogger logger, string callsign, double t, double trav, double leadIn, double dist);

    [LoggerMessage(Level = LogLevel.Error, Message = "{ArcEntryMessage}")]
    internal static partial void Log3(this ILogger logger, string arcEntryMessage);

    [LoggerMessage(Level = LogLevel.Error, Message = "{TeleportMessage}")]
    internal static partial void Log4(this ILogger logger, string teleportMessage);

    [LoggerMessage(
        Level = LogLevel.Debug,
        Message = "[Nav] TickStraight cs={Callsign} seg→{Target} pos=({Lat:F6},{Lon:F6}) hdg={Hdg:F1} steer={Steer:F1} hdgErr={HdgErr:F1} "
            + "distFt={DistFt:F1} edgeFt={EdgeFt:F1} segBrg={SegBrg:F1} ias={Ias:F1} tgt={Tgt:F1} xTrkFt={XTrk:F1} lineOffFt={LineOff:F1} "
            + "extLimit={ExtLimit} "
            + "thrArrNm={ThrArr:F4} preTurnBlendDeg={Preturn:F2} stalledThr={Stalled} nextBrg={NextBrg}"
    )]
    internal static partial void NavTickStraightCsSegPosHdg(
        this ILogger logger,
        string callsign,
        int target,
        double lat,
        double lon,
        double hdg,
        double steer,
        double hdgErr,
        double distFt,
        double edgeFt,
        double segBrg,
        double ias,
        double tgt,
        double xTrk,
        double lineOff,
        string extLimit,
        double thrArr,
        double preturn,
        bool stalled,
        string nextBrg
    );

    [LoggerMessage(
        Level = LogLevel.Debug,
        Message = "[Nav] TickBezier cs={Callsign} seg→{Target} pos=({Lat:F6},{Lon:F6}) tan={Tan:F1} t={T:F3} "
            + "ds={Ds:F2}ft v={V:F1}kt traveledFt={Trav:F1} distFt={Dist:F1}"
    )]
    internal static partial void NavTickBezierCsSegPosTan(
        this ILogger logger,
        string callsign,
        int target,
        double lat,
        double lon,
        double tan,
        double t,
        double ds,
        double v,
        double trav,
        double dist
    );
}
