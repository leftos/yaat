using Yaat.Sim.Data.Airport;
using Yaat.Sim.Phases.Ground;

namespace Yaat.Sim;

/// <summary>
/// Where the goer of a mutual stop stops. Its nose turns with its speed, so the path it flies while it brakes runs beside the
/// one it flies free, and near a bend only one of the two may meet the other aircraft's outline: a goer is judged on both and
/// stops at the nearer crossing. The stop it brakes for is the one the last pass gave it, so a free path that jumps from pass
/// to pass does not move the braking path with it. <see cref="GoerStopFt"/> is the one place that answers, and <see cref="GoerStopKts"/> the one
/// speed it brakes by.
/// </summary>
public static partial class GroundConflictDetector
{
    /// <summary>How far before the crossing a goer stops, feet, so it comes to rest with more than the contact slack left.</summary>
    private const double GoerStopMarginFt = 2.0;

    /// <summary>
    /// The stops the pass in flight gave each goer, carried to <see cref="AircraftGroundOps.GoerStopsLastPass"/> when the pass
    /// closes. Opened and dropped with <see cref="_brakingWays"/>.
    /// </summary>
    [ThreadStatic]
    private static Dictionary<AircraftState, List<AircraftGroundOps.GoerStopNote>>? _goerStops;

    /// <summary>A goer's path while it brakes for a crossing, and how far along that crossing lies, feet.</summary>
    private readonly record struct BrakingWay(double CrossingFt, RemainingSweep Sweep);

    /// <summary>
    /// Each goer's braking path for the pass in flight, built once; built again only for a nearer crossing, which is then the one
    /// the goer brakes for. Opened and dropped with <see cref="_taxierAheadSweeps"/>; outside a pass each call builds afresh.
    /// </summary>
    [ThreadStatic]
    private static Dictionary<AircraftState, BrakingWay>? _brakingWays;

    /// <summary>
    /// How far ahead the goer of <paramref name="stop"/> stops, feet: <see cref="GoerStopMarginFt"/> before the nearer of the
    /// crossing <paramref name="free"/> found on its free path and the one on the path it flies while braking for that crossing,
    /// never past its near holding-position marking (<see cref="NearMarkingRoomFt"/>); 0 when it is fouled where it stands.
    /// </summary>
    private static double GoerStopFt(MutualStop stop, PathFoul free)
    {
        if (free.Foul is not { SampleIndex: > 0 } foul)
        {
            return 0.0;
        }

        // The crossing, not the sample before it: that one steps by the sample spacing, a sub-tick's travel, as the samples shift.
        double crossingFt = foul.CrossingAlongFt;
        if (FirstFoulOnto(stop.Goer, BrakingWayOf(stop.Goer, crossingFt), stop.Holder) is { Foul: { } braking })
        {
            crossingFt = (braking.SampleIndex > 0) ? Math.Min(crossingFt, braking.CrossingAlongFt) : 0.0;
        }

        return Math.Max(Math.Min(crossingFt - GoerStopMarginFt, NearMarkingRoomFt(stop.Goer)), 0.0);
    }

    /// <summary>
    /// The path <paramref name="goer"/>'s navigator flies while it brakes to its present stop (<see cref="PresentStopFt"/>), on to
    /// a crossing <paramref name="crossingFt"/> ahead (<see cref="GroundNavigator.BrakingPathFrom"/>). Null for an aircraft no taxi
    /// navigator drives along a route: its path does not depend on its speed.
    /// </summary>
    private static RemainingSweep? BrakingWayOf(AircraftState goer, double crossingFt)
    {
        if ((TaxierRouteOf(goer) is not { } taxi) || (goer.Ground.Layout is not { } layout) || (taxi.Route.CurrentSegment is null))
        {
            return null;
        }

        if ((_brakingWays is { } cache) && cache.TryGetValue(goer, out BrakingWay cached) && (cached.CrossingFt <= crossingFt))
        {
            return cached.Sweep;
        }

        IReadOnlyList<PursuitPose> poses = taxi.Phase.Navigator.BrakingPathFrom(
            taxi.Route,
            FirstTurnStartOf(goer, layout),
            goer.GroundSpeed,
            new DryRunStop(PresentStopFt(goer, crossingFt), crossingFt, GoerStopKts)
        );
        List<(PushbackPose Pose, double AlongFt)> path =
        [
            (new PushbackPose(goer.Position, goer.TrueHeading.Degrees), 0.0),
            .. poses.Select(static pose => (new PushbackPose(pose.Position, pose.HeadingTrueDeg), pose.AlongFt)),
        ];
        var sweep = new RemainingSweep(
            path.AsReadOnly(),
            [],
            [],
            TowedNoseFirst: false,
            path[^1].AlongFt,
            SweepKind.Taxi,
            Started: false,
            goer.Ground.IsImmobile
        );
        if (_brakingWays is { } ways)
        {
            ways[goer] = new BrakingWay(crossingFt, sweep);
        }

        return sweep;
    }

    /// <summary>
    /// How far ahead <paramref name="goer"/> is braking to now, feet along its path: the nearest stop the last pass gave it, less
    /// what it has rolled since (its speed over one pass, which physics moves it by on a straight and in a bend alike), and never
    /// past <see cref="GoerStopMarginFt"/> before the crossing <paramref name="crossingFt"/> ahead, which is all there is on the
    /// first pass that stops it.
    /// </summary>
    internal static double PresentStopFt(AircraftState goer, double crossingFt)
    {
        double beforeCrossingFt = crossingFt - GoerStopMarginFt;
        if (goer.Ground.GoerStopsLastPass is not { Count: > 0 } stops)
        {
            return beforeCrossingFt;
        }

        double rolledFt = goer.GroundSpeed * GroundStopBraking.FeetPerSecondPerKt * DetectorIntervalSeconds;
        return Math.Min(beforeCrossingFt, stops.Min(static stop => stop.AheadFt) - rolledFt);
    }

    /// <summary>
    /// Notes that the pass in flight stops <paramref name="goer"/> <paramref name="stopFt"/> ahead, short of
    /// <paramref name="other"/>. Nothing outside a pass, and nothing for an aircraft with no braking path
    /// (<see cref="BrakingWayOf"/>).
    /// </summary>
    private static void NoteGoerStop(AircraftState goer, AircraftState other, double stopFt)
    {
        if ((_goerStops is not { } stops) || (TaxierRouteOf(goer) is null))
        {
            return;
        }

        if (!stops.TryGetValue(goer, out List<AircraftGroundOps.GoerStopNote>? notes))
        {
            notes = [];
            stops[goer] = notes;
        }

        notes.RemoveAll(note => string.Equals(note.Other, other.Callsign, StringComparison.Ordinal));
        notes.Add(new AircraftGroundOps.GoerStopNote(other.Callsign, stopFt));
    }

    /// <summary>Replaces every aircraft's <see cref="AircraftGroundOps.GoerStopsLastPass"/> with the stops the pass gave it, or null.</summary>
    private static void CarryGoerStops(List<AircraftState> aircraft)
    {
        foreach (AircraftState ac in aircraft)
        {
            ac.Ground.GoerStopsLastPass = ((ProbeMode & 16) != 0) ? null : _goerStops?.GetValueOrDefault(ac);
        }
    }

    /// <summary>
    /// The speed (kt) a goer that is no tow may go with <paramref name="holdFt"/> left to its stop: the curve of its taxi braking
    /// rate, never under what it can brake to in one pass.
    /// </summary>
    private static double GoerStopKts(AircraftState goer, double holdFt) =>
        FlooredLimitKts(goer, StopCurveKts(goer.GroundSpeed, StopClosure.None, TaxierDecelRate(goer), holdFt), holdFt, StopClosure.None);
}
