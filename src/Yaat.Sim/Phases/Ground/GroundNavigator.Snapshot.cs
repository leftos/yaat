using Microsoft.Extensions.Logging;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Simulation.Snapshots;

namespace Yaat.Sim.Phases.Ground;

/// <summary>Saves and restores the navigator's playback state through snapshots, and builds a navigator for a replan.</summary>
public sealed partial class GroundNavigator
{
    /// <summary>
    /// A navigator restored from <paramref name="dto"/> (<see cref="FromSnapshot"/>), the owning phase's own navigator captured for a
    /// re-plan of the route it plays (a crossing that is made to end at rest, <see cref="CrossingRunwayPhase.EndAtRest"/>): it resumes
    /// the saved primitive where the re-planned route still has its segment, and drops it quietly where it does not.
    /// </summary>
    public static GroundNavigator ForReplan(GroundNavigatorDto dto)
    {
        GroundNavigator navigator = FromSnapshot(dto);
        navigator._restoredForReplan = true;
        return navigator;
    }

    /// <summary>
    /// Resume the primitive a snapshot was taken in the middle of, when <paramref name="seg"/> is the segment it was playing:
    /// the primitive itself, its playback progress and arc-entry blend, the line anchor and the entry-alignment bookkeeping,
    /// all as the snapshot held them, so the restored aircraft goes on along the same curve as the run that was never
    /// interrupted. Rebuilding instead would start a different curve: an entry-alignment turn is solved from the pose the
    /// aircraft had when it began, which it no longer has. The speed plan is rebuilt from the route, as for any set-up.
    /// Returns false, leaving the ordinary set-up to run, when no playback was restored or the segment is not the one it
    /// was saved on (its to-node is not the saved target, or its from-node is not the saved one).
    /// </summary>
    private bool TryResumeRestoredPlayback(TaxiRoute route, TaxiRouteSegment seg, PhaseContext ctx, Func<int, bool> isHoldShortCleared)
    {
        if (_restoredPlayback is not { } saved)
        {
            return false;
        }

        bool forReplan = _restoredForReplan;
        _restoredPlayback = null;
        _restoredForReplan = false;
        if (!WasPlaybackSavedOnSegment(seg, saved))
        {
            Log.NavRestoredPlaybackDroppedAfter(
                forReplan ? LogLevel.Debug : LogLevel.Warning,
                ctx.Aircraft.Callsign,
                forReplan ? "re-plan" : "restore",
                saved.FromNodeId,
                TargetNodeId,
                seg.FromNodeId,
                seg.ToNodeId
            );
            return false;
        }

        _currentPrimitive = FromPrimitiveDto(saved.Primitive);
        _pendingSegmentPrimitive = saved.HasPendingSegmentPrimitive ? PathPrimitiveBuilder.FromSegment(seg) : null;
        _segmentFromIsVirtual = (route.CurrentSegmentIndex == 0) && (seg.FromNodeId < 0) && VirtualNode.IsVirtualEdge(seg.Edge.Edge);
        _alignmentRoute = saved.AimedAtRouteNode ? route : null;
        _nodeAimSegmentIndex = saved.NodeAimSegmentIndex;
        _aimedPastThroughSegmentIndex = saved.AimedPastThroughSegmentIndex;
        _entryArcAimedAtNodeOffRealLeg = saved.EntryArcAimedAtNodeOffRealLeg;
        _pendingTurnAboutArc = saved.PendingTurnAboutArc is { } pendingTurnAbout ? FromSlowTurnDto(pendingTurnAbout) : null;
        _turnAboutReversalPlaying = saved.TurnAboutReversalPlaying == true;
        _turnAboutRollsOutAlongEdge = saved.TurnAboutRollsOutAlongEdge == true;
        _turnAboutReversalOnEdgeBearing = saved.TurnAboutReversalOnEdgeBearing == true;
        _turnAboutSquareStopLine = saved.TurnAboutSquareStopLine == true;
        _turnAboutRollOutOffsetFt = saved.TurnAboutRollOutOffsetFt ?? 0.0;
        RestoreTurnAboutStops(saved);
        RestorePlaybackProgress(saved);
        BuildSpeedConstraints(route, ctx, isHoldShortCleared);
        if (Log.IsEnabled(LogLevel.Debug))
        {
            Log.NavSegResumedTheRestoredToward(
                route.CurrentSegmentIndex,
                route.Segments.Count,
                _currentPrimitive.Kind,
                TargetNodeId,
                _pendingSegmentPrimitive is not null
            );
        }
        return true;
    }

    /// <summary>
    /// The brake leg ahead of a rolling turn about (<see cref="_turnAboutBrake"/>) and the stop a rolling aircraft with no room
    /// to turn about holds at (<see cref="_turnAboutHold"/>), as <paramref name="saved"/> held them.
    /// </summary>
    private void RestoreTurnAboutStops(GroundNavigatorPlaybackDto saved)
    {
        _turnAboutBrake = saved.TurnAboutBrake is { } brake
            ? new TurnAboutBrakeLeg(new LatLon(brake.EndLat, brake.EndLon), brake.BearingDeg, brake.PivotKts, brake.DecelRateKts)
            : null;
        _turnAboutHold = saved.TurnAboutHold is { } hold
            ? new TurnAboutHold(
                new LatLon(hold.StopLat, hold.StopLon),
                hold.BearingDeg,
                hold.DecelRateKts,
                hold.Taxiway,
                hold.Runway,
                hold.UnableSaid
            )
            : null;
    }

    /// <summary>
    /// Rebuild the line an aimed alignment arc rolled out on when <paramref name="seg"/> is the fillet being flown as it
    /// (a snapshot restored mid-way along it, or the owning phase re-running setup on the same segment), from the line's
    /// own anchor. The fillet is recognised by both its ends — the to-node the line runs to and the from-node recorded
    /// when it was laid — so a different fillet into the same node is never rebuilt as this one's line. Its Bézier would
    /// write the aircraft onto a curve it is not standing on. Returns false, leaving the ordinary setup to run, otherwise.
    /// </summary>
    private bool TryRebuildAimedLine(TaxiRoute route, TaxiRouteSegment seg, PhaseContext ctx, Func<int, bool> isHoldShortCleared)
    {
        if (
            !_onAimedLineOverFillet
            || (seg.Edge.Edge is not GroundArc)
            || (seg.ToNodeId != TargetNodeId)
            || (seg.FromNodeId != _aimedLineFilletFromNodeId)
        )
        {
            return false;
        }

        GroundNode filletEnd = seg.Edge.ToNode;
        TargetLat = filletEnd.Position.Lat;
        TargetLon = filletEnd.Position.Lon;
        InstallAimedLineOverFillet(route, seg, ctx, isHoldShortCleared, new LatLon(_segmentFromLat, _segmentFromLon));
        return true;
    }

    /// <summary>
    /// The slow turn the navigator plays, or the one a restored navigator resumes at its first set-up; null when it is on any other
    /// primitive, or on none.
    /// </summary>
    internal PathPrimitiveSlowTurn? CurrentSlowTurn =>
        (_currentPrimitive ?? ((_restoredPlayback is { } saved) ? FromPrimitiveDto(saved.Primitive) : null)) as PathPrimitiveSlowTurn;

    /// <summary>
    /// The reversal arc of a taxiway turn about held while its jog plays (<see cref="_pendingTurnAboutArc"/>); null when no jog
    /// is playing.
    /// </summary>
    internal PathPrimitiveSlowTurn? PendingTurnAboutArc => _pendingTurnAboutArc;

    /// <summary>
    /// The brake leg a rolling aircraft flies before its turn about (<see cref="_turnAboutBrake"/>); null on every other
    /// primitive.
    /// </summary>
    internal TurnAboutBrakeLeg? TurnAboutBrake => _turnAboutBrake;

    /// <summary>Whether the navigator has a primitive to fly: set up, or restored with the one it was playing.</summary>
    internal bool HasPrimitive => (_currentPrimitive is not null) || (_restoredPlayback is not null);

    // ---- Snapshot ----
    // The snapshot carries the active primitive and its playback state (GroundNavigatorDto.Playback). FromSnapshot holds it
    // back, and the owning phase's first SetupSegment after the restore resumes it (TryResumeRestoredPlayback) instead of
    // building a new primitive from the aircraft's pose, so a restore mid-curve goes on along the same curve. The speed plan
    // and the chord chain are rebuilt from the route by that set-up, as for any other; the establish-straight gate is not
    // re-decided there: its decision (ReacquireGateArmed) is carried and restored as it stood.

    public GroundNavigatorDto ToSnapshot() =>
        new()
        {
            TargetNodeId = TargetNodeId,
            TargetLat = TargetLat,
            TargetLon = TargetLon,
            SegmentFromLat = _segmentFromLat,
            SegmentFromLon = _segmentFromLon,
            PrevDistToTarget = PrevDistToTarget,
            CurrentNodeRequiredSpeed = _currentNodeRequiredSpeed,
            MaxSpeedKts = MaxSpeedKts,
            DecelRateKts = DecelRateKts,
            NextSegmentBearing = _nextSegmentBearing,
            OnAimedLineOverFillet = _onAimedLineOverFillet,
            AimedLineFilletFromNodeId = _aimedLineFilletFromNodeId,
            // A restored navigator not yet set up still holds the playback it was restored with.
            Playback = _currentPrimitive is { } primitive ? CapturePlayback(primitive) : _restoredPlayback,
            ReacquireGateArmed = _reacquireArmed,
        };

    public static GroundNavigator FromSnapshot(GroundNavigatorDto dto) =>
        new()
        {
            TargetNodeId = dto.TargetNodeId,
            TargetLat = dto.TargetLat,
            TargetLon = dto.TargetLon,
            _segmentFromLat = dto.SegmentFromLat,
            _segmentFromLon = dto.SegmentFromLon,
            PrevDistToTarget = dto.PrevDistToTarget,
            _currentNodeRequiredSpeed = dto.CurrentNodeRequiredSpeed,
            MaxSpeedKts = dto.MaxSpeedKts,
            DecelRateKts = dto.DecelRateKts,
            _nextSegmentBearing = dto.NextSegmentBearing,
            _onAimedLineOverFillet = dto.OnAimedLineOverFillet,
            _aimedLineFilletFromNodeId = dto.AimedLineFilletFromNodeId,
            _restoredPlayback = dto.Playback,
            _reacquireArmed = dto.ReacquireGateArmed,
        };

    /// <summary>
    /// Whether <paramref name="seg"/> is the segment <paramref name="saved"/> was captured on: its to-node is the saved
    /// target, and its from-node is the saved one. A virtual from-node (negative id) is not compared: its id is a hash of its
    /// position (<c>VirtualNode.IdFor</c>), but it sits at the aircraft's pose when the route is built (the approach
    /// leg <see cref="RunwayExitPhase"/> builds from where the aircraft stands), so a rebuild puts it elsewhere.
    /// </summary>
    private bool WasPlaybackSavedOnSegment(TaxiRouteSegment seg, GroundNavigatorPlaybackDto saved) =>
        (seg.ToNodeId == TargetNodeId) && ((saved.FromNodeId < 0) || (seg.FromNodeId < 0) || (seg.FromNodeId == saved.FromNodeId));

    private GroundNavigatorPlaybackDto CapturePlayback(PathPrimitive primitive) =>
        new()
        {
            Primitive = ToPrimitiveDto(primitive),
            FromNodeId = _segmentFromNodeId,
            HasPendingSegmentPrimitive = _pendingSegmentPrimitive is not null,
            ArcBearingFromCenterDeg = _arcBearingFromCenterDeg,
            ArcRemainingSweepDeg = _arcRemainingSweepDeg,
            BezierT = _bezierT,
            BezierTraveledFt = _bezierTraveledFt,
            BezierLeadInRemainingFt = _bezierLeadInRemainingFt,
            ArcEntryOffsetLatDeg = _arcEntryOffsetLatDeg,
            ArcEntryOffsetLonDeg = _arcEntryOffsetLonDeg,
            ArcEntryTravelledFt = _arcEntryTravelledFt,
            ArcEntryBlendFt = _arcEntryBlendFt,
            ArcEntryPending = _arcEntryPending,
            CumulativeTurnSinceAdvanceDeg = _cumulativeTurnSinceAdvanceDeg,
            HeadingAfterLastTickDeg = _headingAfterLastTickDeg,
            ArcUnplayedFt = (_arcUnplayedFt > 0.0) ? _arcUnplayedFt : null,
            AimedAtRouteNode = _alignmentRoute is not null,
            NodeAimSegmentIndex = _nodeAimSegmentIndex,
            AimedPastThroughSegmentIndex = _aimedPastThroughSegmentIndex,
            EntryArcAimedAtNodeOffRealLeg = _entryArcAimedAtNodeOffRealLeg,
            PendingTurnAboutArc = _pendingTurnAboutArc is null ? null : ToSlowTurnDto(_pendingTurnAboutArc),
            TurnAboutReversalPlaying = _turnAboutReversalPlaying ? true : null,
            TurnAboutRollsOutAlongEdge = _turnAboutRollsOutAlongEdge ? true : null,
            TurnAboutRollOutOffsetFt = (_turnAboutRollOutOffsetFt > 0.0) ? _turnAboutRollOutOffsetFt : null,
            TurnAboutReversalOnEdgeBearing = _turnAboutReversalOnEdgeBearing ? true : null,
            TurnAboutSquareStopLine = _turnAboutSquareStopLine ? true : null,
            TurnAboutBrake = _turnAboutBrake is { } brake
                ? new TurnAboutBrakeDto
                {
                    EndLat = brake.EndPoint.Lat,
                    EndLon = brake.EndPoint.Lon,
                    BearingDeg = brake.BearingDeg,
                    PivotKts = brake.PivotKts,
                    DecelRateKts = brake.DecelRateKts,
                }
                : null,
            TurnAboutHold = _turnAboutHold is { } hold
                ? new TurnAboutHoldDto
                {
                    StopLat = hold.StopPoint.Lat,
                    StopLon = hold.StopPoint.Lon,
                    BearingDeg = hold.BearingDeg,
                    DecelRateKts = hold.DecelRateKts,
                    Taxiway = hold.Taxiway,
                    Runway = hold.Runway,
                    UnableSaid = hold.UnableSaid,
                }
                : null,
        };

    private void RestorePlaybackProgress(GroundNavigatorPlaybackDto saved)
    {
        _arcBearingFromCenterDeg = saved.ArcBearingFromCenterDeg;
        _arcRemainingSweepDeg = saved.ArcRemainingSweepDeg;
        _bezierT = saved.BezierT;
        _bezierTraveledFt = saved.BezierTraveledFt;
        _bezierLeadInRemainingFt = saved.BezierLeadInRemainingFt;
        _arcEntryOffsetLatDeg = saved.ArcEntryOffsetLatDeg;
        _arcEntryOffsetLonDeg = saved.ArcEntryOffsetLonDeg;
        _arcEntryTravelledFt = saved.ArcEntryTravelledFt;
        _arcEntryBlendFt = saved.ArcEntryBlendFt;
        _arcEntryPending = saved.ArcEntryPending;
        _cumulativeTurnSinceAdvanceDeg = saved.CumulativeTurnSinceAdvanceDeg;
        _headingAfterLastTickDeg = saved.HeadingAfterLastTickDeg;
        _arcUnplayedFt = saved.ArcUnplayedFt ?? 0.0;
    }

    private static PathPrimitiveDto ToPrimitiveDto(PathPrimitive primitive) =>
        primitive switch
        {
            PathPrimitiveStraight s => new StraightPrimitiveDto
            {
                LengthFt = s.LengthFt,
                ToNodeId = s.ToNodeId,
                FromLat = s.FromLat,
                FromLon = s.FromLon,
                ToLat = s.ToLat,
                ToLon = s.ToLon,
                BearingDeg = s.BearingDeg,
            },
            PathPrimitiveBezier b => new BezierPrimitiveDto
            {
                LengthFt = b.LengthFt,
                ToNodeId = b.ToNodeId,
                P0Lat = b.Curve.P0Lat,
                P0Lon = b.Curve.P0Lon,
                P1Lat = b.Curve.P1Lat,
                P1Lon = b.Curve.P1Lon,
                P2Lat = b.Curve.P2Lat,
                P2Lon = b.Curve.P2Lon,
                P3Lat = b.Curve.P3Lat,
                P3Lon = b.Curve.P3Lon,
                EntryTangentBearingDeg = b.EntryTangentBearingDeg,
                ExitTangentBearingDeg = b.ExitTangentBearingDeg,
            },
            PathPrimitiveSlowTurn t => ToSlowTurnDto(t),
            _ => throw new InvalidOperationException($"[Nav] snapshot: no DTO for path primitive {primitive.GetType().Name}"),
        };

    private static SlowTurnPrimitiveDto ToSlowTurnDto(PathPrimitiveSlowTurn t) =>
        new()
        {
            LengthFt = t.LengthFt,
            ToNodeId = t.ToNodeId,
            CenterLat = t.CenterLat,
            CenterLon = t.CenterLon,
            RadiusFt = t.RadiusFt,
            StartBearingFromCenterDeg = t.StartBearingFromCenterDeg,
            SweepDeg = t.SweepDeg,
            RightTurn = t.RightTurn,
            EntryTangentBearingDeg = t.EntryTangentBearingDeg,
            ExitTangentBearingDeg = t.ExitTangentBearingDeg,
            MaxSpeedKts = t.MaxSpeedKts,
        };

    private static PathPrimitiveSlowTurn FromSlowTurnDto(SlowTurnPrimitiveDto t) =>
        new()
        {
            Kind = PathPrimitiveKind.SlowTurn,
            LengthFt = t.LengthFt,
            ToNodeId = t.ToNodeId,
            CenterLat = t.CenterLat,
            CenterLon = t.CenterLon,
            RadiusFt = t.RadiusFt,
            StartBearingFromCenterDeg = t.StartBearingFromCenterDeg,
            SweepDeg = t.SweepDeg,
            RightTurn = t.RightTurn,
            EntryTangentBearingDeg = t.EntryTangentBearingDeg,
            ExitTangentBearingDeg = t.ExitTangentBearingDeg,
            MaxSpeedKts = t.MaxSpeedKts,
        };

    private static PathPrimitive FromPrimitiveDto(PathPrimitiveDto dto) =>
        dto switch
        {
            StraightPrimitiveDto s => new PathPrimitiveStraight
            {
                Kind = PathPrimitiveKind.Straight,
                LengthFt = s.LengthFt,
                ToNodeId = s.ToNodeId,
                FromLat = s.FromLat,
                FromLon = s.FromLon,
                ToLat = s.ToLat,
                ToLon = s.ToLon,
                BearingDeg = s.BearingDeg,
            },
            BezierPrimitiveDto b => new PathPrimitiveBezier
            {
                Kind = PathPrimitiveKind.Bezier,
                LengthFt = b.LengthFt,
                ToNodeId = b.ToNodeId,
                Curve = new CubicBezier(b.P0Lat, b.P0Lon, b.P1Lat, b.P1Lon, b.P2Lat, b.P2Lon, b.P3Lat, b.P3Lon),
                EntryTangentBearingDeg = b.EntryTangentBearingDeg,
                ExitTangentBearingDeg = b.ExitTangentBearingDeg,
            },
            SlowTurnPrimitiveDto t => FromSlowTurnDto(t),
            _ => throw new InvalidOperationException($"[Nav] snapshot restore: unknown path primitive DTO {dto.GetType().Name}"),
        };
}

internal static partial class GroundNavigatorSnapshotLog
{
    [LoggerMessage(
        Message = "[Nav] {Callsign}: restored playback dropped after a {Cause} — saved on segment {SavedFrom}→{SavedTo}, set-up is for {From}→{To}"
    )]
    internal static partial void NavRestoredPlaybackDroppedAfter(
        this ILogger logger,
        LogLevel level,
        string callsign,
        string cause,
        int savedFrom,
        int savedTo,
        int from,
        int to
    );

    [LoggerMessage(
        Level = LogLevel.Debug,
        Message = "[Nav] seg={SegIdx}/{Total}: resumed the restored {Kind} toward node {NodeId} (pendingSeg={Pending})"
    )]
    internal static partial void NavSegResumedTheRestoredToward(
        this ILogger logger,
        int segIdx,
        int total,
        PathPrimitiveKind kind,
        int nodeId,
        bool pending
    );
}
