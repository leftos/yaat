using System.Runtime.CompilerServices;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Ground;

namespace Yaat.Sim;

/// <summary>
/// Holds each push off a stand on its stand while an aircraft off its stand is in the way of its whole path.
/// </summary>
public static partial class GroundConflictDetector
{
    /// <summary>How far apart a route's centreline is sampled when the route is swept against a push's path, feet.</summary>
    private const double RouteSampleSpacingFt = 10.0;

    /// <summary>The path each waiting push was simulated along, rebuilt when its pose or its moves change; never in a snapshot.</summary>
    private static readonly ConditionalWeakTable<PushbackPhase, PushStandWaitPath> PushStandWaitPaths = [];

    /// <summary>A push off a stand as one pass judged it: the aircraft in its way, in ordinal callsign order.</summary>
    private readonly record struct PushStandWaitVerdict(AircraftState Aircraft, IReadOnlyList<AircraftState> WaitsFor);

    /// <summary>
    /// A pose an aircraft is judged at against a push's path, and whether it is towed nose first there, so its tug and towbar
    /// lead its nose.
    /// </summary>
    private readonly record struct JudgedPose(PushbackPose Pose, bool TowedNoseFirst);

    /// <summary>
    /// A waiting push's whole path from where it stands: every move it has left, simulated from its live pose, and what each
    /// remaining route segment of an aircraft it waits for was found to do against that path.
    /// </summary>
    private sealed class PushStandWaitPath
    {
        public required PushbackPose Pose { get; init; }

        public required IReadOnlyList<TugMove> Moves { get; init; }

        public required IReadOnlyList<TugMoveTrace> Traces { get; init; }

        public required AircraftFootprint Footprint { get; init; }

        public required string AircraftType { get; init; }

        /// <summary>
        /// Whether a route segment, by the callsign and type of the aircraft that taxies it and its nodes, comes into the path.
        /// </summary>
        public Dictionary<(string Callsign, string AircraftType, int FromNodeId, int ToNodeId), bool> SegmentFouls { get; } = [];
    }

    /// <summary>
    /// The aircraft waiting on their stand: a taxi whose first turn a parked aircraft blocks (<see cref="JudgeStandWaits"/>), and a
    /// push off a stand with an aircraft in its way (<see cref="JudgePushStandWaits"/>). Both are judged against the state the
    /// pass began with before either applies its verdicts, so the order of the list changes nothing.
    /// </summary>
    private static void HoldAircraftWaitingOnStands(List<AircraftState> aircraft)
    {
        List<StandWaitVerdict> standWaits = JudgeStandWaits(aircraft);
        List<PushStandWaitVerdict> pushWaits = JudgePushStandWaits(aircraft);
        foreach (StandWaitVerdict verdict in standWaits)
        {
            ApplyStandWait(verdict);
        }

        foreach (PushStandWaitVerdict verdict in pushWaits)
        {
            ApplyPushStandWait(verdict);
        }
    }

    /// <summary>
    /// Every push off a stand that has not moved (<see cref="StandPresence.PushWaitsOnStand"/>), judged for what is in its way;
    /// a forced tow (<see cref="AircraftGroundOps.ForcedTowIgnoresParked"/>) is not. One scan when there is none.
    /// </summary>
    private static List<PushStandWaitVerdict> JudgePushStandWaits(List<AircraftState> aircraft)
    {
        List<PushStandWaitVerdict> verdicts = [];
        foreach (AircraftState ac in aircraft)
        {
            if (
                StandPresence.PushWaitsOnStand(ac)
                && !ac.Ground.ForcedTowIgnoresParked
                && ac.IsOnGround
                && (ac.Phases?.CurrentPhase is PushbackPhase push)
            )
            {
                verdicts.Add(new PushStandWaitVerdict(ac, PushStandWaitsFor(ac, push, aircraft)));
            }
        }

        return verdicts;
    }

    /// <summary>
    /// The aircraft a push off a stand waits for: each on the ground, off its stand and not itself pushing off one, whose outline
    /// comes inside the floor of the push's whole path (<see cref="FoulsPushPath"/>), and each that parked on a stand inside it
    /// after the push was accepted (<see cref="IsLateParkedOnStand"/>), which the push waits for as for any other until it
    /// leaves or the push is given a new command. One already waited for
    /// (<see cref="AircraftGroundOps.TowWaitsFor"/>) is also kept while what is left of its path comes into the path
    /// (<see cref="RemainingPathFoulsPushPath"/>). In ordinal callsign order.
    /// </summary>
    private static List<AircraftState> PushStandWaitsFor(AircraftState pusher, PushbackPhase push, List<AircraftState> aircraft)
    {
        PushStandWaitPath path = PushStandWaitPathOf(pusher, push, QueuedTugMoves(pusher));
        List<AircraftState> waitsFor = [];
        foreach (AircraftState other in aircraft)
        {
            var live = new JudgedPose(new PushbackPose(other.Position, other.TrueHeading.Degrees), IsBeingPulled(other));
            if (IsLateParkedOnStand(pusher, other) && FoulsPushPath(pusher, path, other, live, useRow: true))
            {
                waitsFor.Add(other);
                continue;
            }

            if (!CanKeepPushOnStand(pusher, other))
            {
                continue;
            }

            bool listed = pusher.Ground.TowWaitsFor.Contains(other.Callsign);
            if (FoulsPushPath(pusher, path, other, live, useRow: true))
            {
                waitsFor.Add(other);
            }
            else if (listed && RemainingPathFoulsPushPath(pusher, path, other))
            {
                waitsFor.Add(other);
            }
        }

        waitsFor.Sort(static (a, b) => string.CompareOrdinal(a.Callsign, b.Callsign));
        return waitsFor;
    }

    /// <summary>
    /// Whether <paramref name="other"/> can keep a push on its stand: another aircraft on the ground, not at its own stand
    /// (<see cref="StandPresence.IsStillOnStand"/>, a taxi waiting there included), not itself pushing off one, and not a
    /// live-traffic shadow at rest (parked as <see cref="Classify"/> sees it), whatever its phase or speed otherwise. Told
    /// apart by callsign: a dry-run dispatch pushes a clone.
    /// </summary>
    private static bool CanKeepPushOnStand(AircraftState pusher, AircraftState other) =>
        other.IsOnGround
        && !string.Equals(other.Callsign, pusher.Callsign, StringComparison.OrdinalIgnoreCase)
        && !StandPresence.IsStillOnStand(other)
        && !StandPresence.PushWaitsOnStand(other)
        && !IsShadowAtRest(other);

    /// <summary>
    /// Whether <paramref name="other"/> parked on its stand after the push's tow was accepted (<see cref="IsLateParked"/>): another
    /// aircraft on the ground, still on its stand (<see cref="StandPresence.IsStillOnStand"/>: at parking, or cleared to taxi and
    /// waiting there), and not a live-traffic shadow at rest. The planner never judged it, so where it comes inside the push's path
    /// the push waits for it rather than pushing into it. A taxi waiting on its stand for the push still counts: both stay on their
    /// stands until the RPO gives one of them a new PUSH.
    /// </summary>
    private static bool IsLateParkedOnStand(AircraftState pusher, AircraftState other) =>
        other.IsOnGround
        && !string.Equals(other.Callsign, pusher.Callsign, StringComparison.OrdinalIgnoreCase)
        && StandPresence.IsStillOnStand(other)
        && !IsShadowAtRest(other)
        && IsLateParked(pusher, other);

    /// <summary>
    /// Whether the aircraft is a live-traffic shadow at rest, matching <see cref="Classify"/>'s shadow branch: a stopped
    /// shadow is parked as far as a push off a stand is concerned, while one rolling, and any other aircraft with no current
    /// phase, is waited for.
    /// </summary>
    private static bool IsShadowAtRest(AircraftState aircraft) => (aircraft.IsShadow) && (aircraft.GroundSpeed <= 0);

    /// <summary>
    /// Whether an aircraft of <paramref name="other"/>'s type at the pose <paramref name="judged"/> names comes inside the floor of
    /// the push's path: the sweep and the floor the planner accepted the push with (<see cref="TugNeighbourSweep.FirstFoulAlongFt"/>),
    /// the tug ahead of the nose included where the pose is judged towed nose first (<see cref="JudgedPose.TowedNoseFirst"/>). The
    /// row the tow began in counts for the aircraft where it stands (<paramref name="useRow"/>); a pose along its route is judged
    /// by the floor alone.
    /// </summary>
    private static bool FoulsPushPath(AircraftState pusher, PushStandWaitPath path, AircraftState other, JudgedPose judged, bool useRow)
    {
        var footprint = AircraftFootprint.FromType(other.AircraftType);
        PushbackPose pose = judged.Pose;
        if (!TugParkedNeighbours.IsWithinReachOfPath(path.Footprint, path.Traces, pose.Position, footprint, judged.TowedNoseFirst))
        {
            return false;
        }

        var neighbour = new TugParkedNeighbour
        {
            Callsign = other.Callsign,
            Position = pose.Position,
            TrueHeadingDeg = pose.NoseTrueDeg,
            Footprint = footprint,
            StandName = null,
            AtStand = false,
            TowedNoseFirst = judged.TowedNoseFirst,
        };
        double? rowFt = useRow
            ? TugNeighbourSweep.RowClearanceFt(pusher.Ground.TowRowClearances, pusher.Ground.TowRowAnchor, path.Footprint, neighbour)
            : null;
        return TugNeighbourSweep.FirstFoulAlongFt(path.Traces, neighbour, path.Pose.Position, path.Footprint, rowFt) is not null;
    }

    /// <summary>Whether <paramref name="other"/> is on a tug pull, so its tug and towbar lead its nose.</summary>
    private static bool IsBeingPulled(AircraftState other) => other.Phases?.CurrentPhase is PushbackPhase { Move.Kind: PushbackLegKind.Pull };

    /// <summary>
    /// Whether what is left of <paramref name="other"/>'s driven taxi route (<see cref="FollowingPhase.DrivenRouteOf"/>) comes
    /// into the push's path: its outline swept along the centreline, the segment it is on from where it stands, every later one
    /// whole (each remembered per push path, the current one's whole-segment verdict included).
    /// </summary>
    private static bool RouteFoulsPushPath(AircraftState pusher, PushStandWaitPath path, AircraftState other)
    {
        if (FollowingPhase.DrivenRouteOf(other) is not { IsComplete: false } route)
        {
            return false;
        }

        int current = Math.Max(0, route.CurrentSegmentIndex);
        for (int i = current; i < route.Segments.Count; i++)
        {
            DirectionalEdge edge = route.Segments[i].Edge;
            bool wholeFouls = SegmentFoulsPushPath(pusher, path, other, edge);
            if (i == current)
            {
                if (wholeFouls && StretchFoulsPushPath(pusher, path, other, EdgeSamples(other.Position, edge, skipFirst: true)))
                {
                    return true;
                }
            }
            else if (wholeFouls)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Whether what is left of the path of <paramref name="other"/>, an aircraft the push already waits for, comes into the push's
    /// path: its remaining taxi route (<see cref="RouteFoulsPushPath"/>) or, on a tow, its remaining tug moves
    /// (<see cref="TowFoulsPushPath"/>).
    /// </summary>
    private static bool RemainingPathFoulsPushPath(AircraftState pusher, PushStandWaitPath path, AircraftState other) =>
        RouteFoulsPushPath(pusher, path, other)
        || ((other.Phases?.CurrentPhase is PushbackPhase otherPush) && TowFoulsPushPath(pusher, path, other, otherPush));

    /// <summary>
    /// Whether what is left of <paramref name="other"/>'s tow comes into the push's path: the moves it still owes
    /// (<see cref="TowMovesOwed"/>), simulated from its live pose as the push's own path is (<see cref="PushStandWaitPathOf"/>),
    /// each pose along them judged by the floor alone (<see cref="FoulsPushPath"/>) with the kind of the move it lies on, so a
    /// pull queued behind a push has its tug and towbar ahead of the nose. The live pose itself is left out, having been judged
    /// already with the row, as <see cref="RouteFoulsPushPath"/> leaves it out of a route.
    /// </summary>
    private static bool TowFoulsPushPath(AircraftState pusher, PushStandWaitPath path, AircraftState other, PushbackPhase otherPush)
    {
        PushStandWaitPath towPath = PushStandWaitPathOf(other, otherPush, TowMovesOwed(other, otherPush));
        for (int i = 0; i < towPath.Traces.Count; i++)
        {
            IReadOnlyList<PushbackPose> samples = towPath.Traces[i].Samples;
            bool pulled = towPath.Traces[i].Move.Kind == PushbackLegKind.Pull;
            for (int j = (i == 0) ? 1 : 0; j < samples.Count; j++)
            {
                if (FoulsPushPath(pusher, path, other, new JudgedPose(samples[j], pulled), useRow: false))
                {
                    return true;
                }
            }
        }

        return false;
    }

    private static bool SegmentFoulsPushPath(AircraftState pusher, PushStandWaitPath path, AircraftState other, DirectionalEdge edge)
    {
        (string Callsign, string AircraftType, int FromNodeId, int ToNodeId) key = (
            other.Callsign.ToUpperInvariant(),
            other.AircraftType.ToUpperInvariant(),
            edge.FromNodeId,
            edge.ToNodeId
        );
        if (!path.SegmentFouls.TryGetValue(key, out bool fouls))
        {
            fouls = StretchFoulsPushPath(pusher, path, other, EdgeSamples(edge.FromNode.Position, edge, skipFirst: false));
            path.SegmentFouls[key] = fouls;
        }

        return fouls;
    }

    private static bool StretchFoulsPushPath(AircraftState pusher, PushStandWaitPath path, AircraftState other, IReadOnlyList<PushbackPose> poses)
    {
        bool pulled = IsBeingPulled(other);
        foreach (PushbackPose pose in poses)
        {
            if (FoulsPushPath(pusher, path, other, new JudgedPose(pose, pulled), useRow: false))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// The poses of <paramref name="other"/>'s outline swept along <paramref name="edge"/> from <paramref name="from"/>,
    /// <see cref="RouteSampleSpacingFt"/> apart: a curved edge is followed along its Bézier and an edge with intermediate
    /// points along those points, each pose heading along the travel direction there, as <see cref="EdgeClearanceFt"/> reads
    /// the same edges. With <paramref name="skipFirst"/> the sample at <paramref name="from"/> itself is left out, the live
    /// pose having been judged already.
    /// </summary>
    private static List<PushbackPose> EdgeSamples(LatLon from, DirectionalEdge edge, bool skipFirst)
    {
        List<(LatLon Position, double HeadingDeg)> samples = edge.Edge switch
        {
            GroundArc arc => ArcEdgeSamples(arc, edge.FromNode),
            GroundEdge { IntermediatePoints.Count: > 0 } straight => PolylineEdgeSamples(straight, edge.FromNode),
            _ => StraightEdgeSamples(from, edge),
        };
        if (!skipFirst)
        {
            return [.. samples.Select(s => new PushbackPose(s.Position, s.HeadingDeg))];
        }

        int nearest = 0;
        double nearestFt = double.MaxValue;
        for (int i = 0; i < samples.Count; i++)
        {
            double distFt = GeoMath.DistanceNm(samples[i].Position, from) * FtPerNm;
            if (distFt < nearestFt)
            {
                nearestFt = distFt;
                nearest = i;
            }
        }

        return [.. samples.Skip(nearest + 1).Select(s => new PushbackPose(s.Position, s.HeadingDeg))];
    }

    private static List<(LatLon Position, double HeadingDeg)> StraightEdgeSamples(LatLon from, DirectionalEdge edge)
    {
        LatLon to = edge.ToNode.Position;
        double lengthFt = GeoMath.DistanceNm(from, to) * FtPerNm;
        double headingDeg = (lengthFt > 0.0) ? GeoMath.BearingTo(from, to) : edge.DepartureBearing;
        int steps = Math.Max(1, (int)Math.Ceiling(lengthFt / RouteSampleSpacingFt));
        var samples = new List<(LatLon, double)>();
        for (int step = 0; step <= steps; step++)
        {
            double fraction = (double)step / steps;
            var position = new LatLon(from.Lat + ((to.Lat - from.Lat) * fraction), from.Lon + ((to.Lon - from.Lon) * fraction));
            samples.Add((position, headingDeg));
        }

        return samples;
    }

    private static List<(LatLon Position, double HeadingDeg)> ArcEdgeSamples(GroundArc arc, GroundNode fromNode)
    {
        CubicBezier curve = arc.ToBezier();
        bool forward = fromNode.Id == arc.Nodes[0].Id;
        double lengthFt = arc.DistanceNm * FtPerNm;
        int steps = Math.Max(ArcClearanceSamples, (int)Math.Ceiling(lengthFt / RouteSampleSpacingFt));
        var samples = new List<(LatLon, double)>();
        for (int i = 0; i <= steps; i++)
        {
            double fraction = (double)i / steps;
            double t = forward ? fraction : 1.0 - fraction;
            (double Lat, double Lon) raw = curve.Evaluate(t);
            double headingDeg = curve.TangentBearing(t) + (forward ? 0.0 : 180.0);
            samples.Add((new LatLon(raw.Lat, raw.Lon), headingDeg % 360.0));
        }

        return samples;
    }

    private static List<(LatLon Position, double HeadingDeg)> PolylineEdgeSamples(GroundEdge edge, GroundNode fromNode)
    {
        bool forward = fromNode.Id == edge.Nodes[0].Id;
        var points = new List<LatLon> { fromNode.Position };
        IEnumerable<(double Lat, double Lon)> intermediate = forward ? edge.IntermediatePoints : edge.IntermediatePoints.AsEnumerable().Reverse();
        points.AddRange(intermediate.Select(p => new LatLon(p.Lat, p.Lon)));
        points.Add(edge.OtherNode(fromNode).Position);
        var samples = new List<(LatLon, double)>();
        for (int segment = 1; segment < points.Count; segment++)
        {
            LatLon start = points[segment - 1];
            LatLon end = points[segment];
            double lengthFt = GeoMath.DistanceNm(start, end) * FtPerNm;
            if (lengthFt <= 0.0)
            {
                continue;
            }

            double headingDeg = GeoMath.BearingTo(start, end);
            int steps = Math.Max(1, (int)Math.Ceiling(lengthFt / RouteSampleSpacingFt));
            for (int step = (segment == 1) ? 0 : 1; step <= steps; step++)
            {
                double fraction = (double)step / steps;
                var position = new LatLon(start.Lat + ((end.Lat - start.Lat) * fraction), start.Lon + ((end.Lon - start.Lon) * fraction));
                samples.Add((position, headingDeg));
            }
        }

        return samples;
    }

    /// <summary>
    /// The whole path of a push, or of a tow a push waits for (<see cref="TowFoulsPushPath"/>), from its live pose:
    /// <paramref name="moves"/>, reversals included, simulated as the planner simulates them (<see cref="TugKinematics.Simulate"/>),
    /// for a push every move it has left (<see cref="QueuedTugMoves"/>) and for a tow the moves it still owes
    /// (<see cref="TowMovesOwed"/>). Kept while its pose and moves stay the same.
    /// </summary>
    private static PushStandWaitPath PushStandWaitPathOf(AircraftState pusher, PushbackPhase push, IReadOnlyList<TugMove> moves)
    {
        var pose = new PushbackPose(pusher.Position, pusher.TrueHeading.Degrees);
        if (
            PushStandWaitPaths.TryGetValue(push, out PushStandWaitPath? cached)
            && (cached.Pose == pose)
            && cached.Moves.SequenceEqual(moves)
            && string.Equals(cached.AircraftType, pusher.AircraftType, StringComparison.OrdinalIgnoreCase)
        )
        {
            return cached;
        }

        var footprint = AircraftFootprint.FromType(pusher.AircraftType);
        var path = new PushStandWaitPath
        {
            Pose = pose,
            Moves = moves,
            Traces = TugKinematics.Simulate(pose, moves, footprint, TugMovePlanner.StepFt).Moves,
            Footprint = footprint,
            AircraftType = pusher.AircraftType,
        };
        PushStandWaitPaths.AddOrUpdate(push, path);
        return path;
    }

    /// <summary>The move the aircraft's current tug phase flies and those of every tug phase queued straight behind it, in order.</summary>
    private static List<TugMove> QueuedTugMoves(AircraftState aircraft)
    {
        List<TugMove> moves = [];
        if (aircraft.Phases is not { } phases)
        {
            return moves;
        }

        for (int i = Math.Max(0, phases.CurrentIndex); (i < phases.Phases.Count) && (phases.Phases[i] is PushbackPhase queued); i++)
        {
            moves.Add(queued.Move);
        }

        return moves;
    }

    /// <summary>
    /// The moves a tow still owes: what is left of its current move (<see cref="PushbackPhase.RemainingMove"/>), left out once
    /// that move is complete, then the move of every tug phase queued straight behind it (<see cref="QueuedTugMoves"/>), in order.
    /// </summary>
    private static List<TugMove> TowMovesOwed(AircraftState other, PushbackPhase otherPush)
    {
        TugMove remaining = otherPush.RemainingMove;
        bool complete = (otherPush.Status == PhaseStatus.Completed) || (remaining is { Shape: TugMoveShape.Straight, StraightDistanceFt: <= 0.0 });
        IEnumerable<TugMove> queued = QueuedTugMoves(other).Skip(1);
        return complete ? [.. queued] : [remaining, .. queued];
    }

    /// <summary>
    /// Records what a push off a stand waits for (<see cref="AircraftGroundOps.TowWaitsFor"/>) and, while it waits for anything,
    /// holds it at 0 naming the first in ordinal order, unless the push itself was told to break. Each aircraft it waits for
    /// that parked in its path after it was accepted is warned of once (<see cref="WarnWaitsForLateParked"/>). The first pass
    /// that finds its way clear lets it start.
    /// </summary>
    private static void ApplyPushStandWait(PushStandWaitVerdict verdict)
    {
        (AircraftState ac, IReadOnlyList<AircraftState> waitsFor) = verdict;
        if (ac.Ground.ConflictBreakRemainingSeconds > 0)
        {
            ac.Ground.SetTowWaitsFor([]);
            return;
        }

        ac.Ground.SetTowWaitsFor(waitsFor.Select(other => other.Callsign));
        if (waitsFor.Count == 0)
        {
            return;
        }

        foreach (AircraftState other in waitsFor)
        {
            if (IsLateParkedOnStand(ac, other))
            {
                WarnWaitsForLateParked(ac, other);
            }
        }

        AircraftState first = waitsFor[0];
        double distFt = GeoMath.DistanceNm(ac.Position, first.Position) * FtPerNm;
        ApplyMinLimit(ac, 0, new LimitCause("waits on the stand", first, distFt, RoomFt: null, StopClosure.None));
        ac.Ground.AutoYieldTarget = first.Callsign;
        ac.Ground.AutoYieldIsFollowing = false;
    }

    /// <summary>
    /// Warns the RPO, once per tow (<see cref="AircraftGroundOps.TowHeldWarnings"/>), that a push waiting on its stand is held for
    /// <paramref name="parked"/>, which parked in its push path after the push was accepted: the push is not planned again, so it
    /// waits there until the aircraft leaves or it is given a new PUSH.
    /// </summary>
    private static void WarnWaitsForLateParked(AircraftState pusher, AircraftState parked)
    {
        if (pusher.Ground.TowHeldWarnings.Contains(parked.Callsign))
        {
            return;
        }

        pusher.Ground.SetTowHeldWarnings([.. pusher.Ground.TowHeldWarnings, parked.Callsign]);
        string pusherStand = pusher.Ground.ParkingSpot ?? "its gate";
        string parkedStand = parked.Ground.ParkingSpot ?? "a stand";
        string callsign = pusher.Callsign;
        pusher.PendingWarnings.Add(
            $"{callsign} is held at {pusherStand} for {parked.Callsign}, which parked at {parkedStand} in its push path: give {callsign} a new PUSH"
        );
    }
}
