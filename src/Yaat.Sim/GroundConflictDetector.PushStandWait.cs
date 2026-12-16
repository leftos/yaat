using System.Runtime.CompilerServices;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Ground;

namespace Yaat.Sim;

/// <summary>Holds each push off a stand on its stand while an aircraft off its stand is in the way of its whole path.</summary>
public static partial class GroundConflictDetector
{
    /// <summary>How far apart a route's centreline is sampled when the route is swept against a push's path, feet.</summary>
    private const double RouteSampleSpacingFt = 10.0;

    /// <summary>The path each waiting push was simulated along, rebuilt when its pose or its moves change; never in a snapshot.</summary>
    private static readonly ConditionalWeakTable<PushbackPhase, PushStandWaitPath> PushStandWaitPaths = [];

    /// <summary>A push off a stand as one pass judged it: the aircraft in its way, in ordinal callsign order.</summary>
    private readonly record struct PushStandWaitVerdict(AircraftState Aircraft, IReadOnlyList<AircraftState> WaitsFor);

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

        /// <summary>Whether a route segment, by the callsign of the aircraft that taxies it and its nodes, comes into the path.</summary>
        public Dictionary<(string Callsign, int FromNodeId, int ToNodeId), bool> SegmentFouls { get; } = [];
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
    /// comes inside the floor of the push's whole path (<see cref="FoulsPushPath"/>). One already waited for
    /// (<see cref="AircraftGroundOps.TowWaitsFor"/>) is also kept while its remaining taxi route comes into the path
    /// (<see cref="RouteFoulsPushPath"/>). In ordinal callsign order.
    /// </summary>
    private static List<AircraftState> PushStandWaitsFor(AircraftState pusher, PushbackPhase push, List<AircraftState> aircraft)
    {
        PushStandWaitPath path = PushStandWaitPathOf(pusher, push);
        List<AircraftState> waitsFor = [];
        foreach (AircraftState other in aircraft)
        {
            if (!CanKeepPushOnStand(pusher, other))
            {
                continue;
            }

            bool listed = pusher.Ground.TowWaitsFor.Contains(other.Callsign);
            if (FoulsPushPath(pusher, path, other, new PushbackPose(other.Position, other.TrueHeading.Degrees), useRow: true))
            {
                waitsFor.Add(other);
            }
            else if (listed && RouteFoulsPushPath(pusher, path, other))
            {
                waitsFor.Add(other);
            }
        }

        waitsFor.Sort(static (a, b) => string.CompareOrdinal(a.Callsign, b.Callsign));
        return waitsFor;
    }

    /// <summary>
    /// Whether <paramref name="other"/> can keep a push on its stand: another aircraft on the ground, not at its own stand
    /// (<see cref="StandPresence.IsStillOnStand"/>, a taxi waiting there included), not itself pushing off one, and not an
    /// aircraft with no phase at rest (a live-traffic shadow standing parked), whatever its phase or speed otherwise. Told apart
    /// by callsign: a dry-run dispatch pushes a clone.
    /// </summary>
    private static bool CanKeepPushOnStand(AircraftState pusher, AircraftState other) =>
        other.IsOnGround
        && !string.Equals(other.Callsign, pusher.Callsign, StringComparison.OrdinalIgnoreCase)
        && !StandPresence.IsStillOnStand(other)
        && !StandPresence.PushWaitsOnStand(other)
        && !IsPhaselessAtRest(other);

    /// <summary>
    /// Whether the aircraft has no phase (a live-traffic shadow) and is at rest by ground speed
    /// (<see cref="HeldStationarySpeedKts"/>): parked as far as a push off a stand is concerned. One rolling is waited for.
    /// </summary>
    private static bool IsPhaselessAtRest(AircraftState aircraft) =>
        (aircraft.Phases?.CurrentPhase is null) && (aircraft.GroundSpeed < HeldStationarySpeedKts);

    /// <summary>
    /// Whether an aircraft of <paramref name="other"/>'s type at <paramref name="pose"/> comes inside the floor of the push's
    /// path: the sweep and the floor the planner accepted the push with (<see cref="TugNeighbourSweep.FirstFoulAlongFt"/>), the tug
    /// ahead of the nose on a pull included. The row the tow began in counts for the aircraft where it stands
    /// (<paramref name="useRow"/>); a pose along its route is judged by the floor alone.
    /// </summary>
    private static bool FoulsPushPath(AircraftState pusher, PushStandWaitPath path, AircraftState other, PushbackPose pose, bool useRow)
    {
        var footprint = AircraftFootprint.FromType(other.AircraftType);
        if (!TugParkedNeighbours.IsWithinReachOfPath(path.Footprint, path.Traces, pose.Position, footprint))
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
        };
        double? rowFt = useRow
            ? TugNeighbourSweep.RowClearanceFt(pusher.Ground.TowRowClearances, pusher.Ground.TowRowAnchor, path.Footprint, neighbour)
            : null;
        return TugNeighbourSweep.FirstFoulAlongFt(path.Traces, neighbour, path.Pose.Position, path.Footprint, rowFt) is not null;
    }

    /// <summary>
    /// Whether what is left of <paramref name="other"/>'s assigned taxi route comes into the push's path: its outline swept
    /// along the centreline, the segment it is on from where it stands, every later one whole (each remembered per push path).
    /// </summary>
    private static bool RouteFoulsPushPath(AircraftState pusher, PushStandWaitPath path, AircraftState other)
    {
        if (other.Ground.AssignedTaxiRoute is not { IsComplete: false } route)
        {
            return false;
        }

        int current = Math.Max(0, route.CurrentSegmentIndex);
        for (int i = current; i < route.Segments.Count; i++)
        {
            DirectionalEdge edge = route.Segments[i].Edge;
            if ((i == current) ? StretchFoulsPushPath(pusher, path, other, other.Position, edge) : SegmentFoulsPushPath(pusher, path, other, edge))
            {
                return true;
            }
        }

        return false;
    }

    private static bool SegmentFoulsPushPath(AircraftState pusher, PushStandWaitPath path, AircraftState other, DirectionalEdge edge)
    {
        (string Callsign, int FromNodeId, int ToNodeId) key = (other.Callsign.ToUpperInvariant(), edge.FromNodeId, edge.ToNodeId);
        if (!path.SegmentFouls.TryGetValue(key, out bool fouls))
        {
            fouls = StretchFoulsPushPath(pusher, path, other, edge.FromNode.Position, edge);
            path.SegmentFouls[key] = fouls;
        }

        return fouls;
    }

    /// <summary>
    /// Whether the outline of <paramref name="other"/>, taxiing straight from <paramref name="from"/> to the end of
    /// <paramref name="edge"/>, comes into the push's path at any point <see cref="RouteSampleSpacingFt"/> apart.
    /// </summary>
    private static bool StretchFoulsPushPath(AircraftState pusher, PushStandWaitPath path, AircraftState other, LatLon from, DirectionalEdge edge)
    {
        LatLon to = edge.ToNode.Position;
        double lengthFt = GeoMath.DistanceNm(from, to) * FtPerNm;
        double headingDeg = (lengthFt > 0.0) ? GeoMath.BearingTo(from, to) : other.TrueHeading.Degrees;
        int steps = (int)Math.Ceiling(lengthFt / RouteSampleSpacingFt);
        for (int step = 0; step <= steps; step++)
        {
            double fraction = (steps == 0) ? 1.0 : (double)step / steps;
            var position = new LatLon(from.Lat + ((to.Lat - from.Lat) * fraction), from.Lon + ((to.Lon - from.Lon) * fraction));
            if (FoulsPushPath(pusher, path, other, new PushbackPose(position, headingDeg), useRow: false))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// The push's whole path from its live pose: the current move and every queued one, reversals included, simulated as the
    /// planner simulates them (<see cref="TugKinematics.Simulate"/>). Kept for the push while its pose and moves stay the same.
    /// </summary>
    private static PushStandWaitPath PushStandWaitPathOf(AircraftState pusher, PushbackPhase push)
    {
        var pose = new PushbackPose(pusher.Position, pusher.TrueHeading.Degrees);
        List<TugMove> moves = QueuedTugMoves(pusher);
        if (PushStandWaitPaths.TryGetValue(push, out PushStandWaitPath? cached) && (cached.Pose == pose) && cached.Moves.SequenceEqual(moves))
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
    /// Records what a push off a stand waits for (<see cref="AircraftGroundOps.TowWaitsFor"/>) and, while it waits for anything,
    /// holds it at 0 naming the first in ordinal order, unless the push itself was told to break. The first pass that finds its
    /// way clear lets it start.
    /// </summary>
    private static void ApplyPushStandWait(PushStandWaitVerdict verdict)
    {
        (AircraftState ac, IReadOnlyList<AircraftState> waitsFor) = verdict;
        ac.Ground.SetTowWaitsFor(waitsFor.Select(other => other.Callsign));
        if ((waitsFor.Count == 0) || (ac.Ground.ConflictBreakRemainingSeconds > 0))
        {
            return;
        }

        AircraftState first = waitsFor[0];
        double distFt = GeoMath.DistanceNm(ac.Position, first.Position) * FtPerNm;
        ApplyMinLimit(ac, 0, new LimitCause("waits on the stand", first, distFt, RoomFt: null, StopClosure.None));
        ac.Ground.AutoYieldTarget = first.Callsign;
        ac.Ground.AutoYieldIsFollowing = false;
    }
}
