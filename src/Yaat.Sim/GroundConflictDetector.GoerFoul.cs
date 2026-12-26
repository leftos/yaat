using Yaat.Sim.Data.Airport;
using Yaat.Sim.Phases.Ground;

namespace Yaat.Sim;

/// <summary>
/// The release of a mutual stop (a crossing hold, a convergence merge hold, a head-on hold): the aircraft the order lets go must
/// not drive its outline into the one it holds. When the goer's remaining path comes into contact with the holder's outline the
/// pair swaps (the holder goes when its own path never touches the goer, no relation chose it and no controller HOLD or GIVEWAY
/// holds it), or the goer stops short too (an outline stop, both held);
/// a runway crosser past its near holding-position marking is never stopped there, and any other crosser's stop comes no later
/// than that marking.
/// </summary>
public static partial class GroundConflictDetector
{
    /// <summary>A convergence's pick: the aircraft that goes first and the key that chose the other as the yielder.</summary>
    /// <param name="Winner">The aircraft that proceeds.</param>
    /// <param name="Reason">The reason <see cref="ConvergenceHolder"/> gave for holding the other.</param>
    private readonly record struct ConvergenceCall(AircraftState Winner, string Reason);

    /// <summary>A mutual stop's pick, as one handler made it.</summary>
    /// <param name="Holder">The aircraft the order holds.</param>
    /// <param name="Goer">The aircraft it releases.</param>
    /// <param name="HolderReason">The key that chose <paramref name="Holder"/>.</param>
    /// <param name="HoldReason">The reason the hold is logged with.</param>
    /// <param name="DistFt">The pair's distance, feet.</param>
    private readonly record struct MutualStop(AircraftState Holder, AircraftState Goer, string HolderReason, string HoldReason, double DistFt);

    /// <summary>What a mutual stop's release comes to once the goer's path is judged.</summary>
    private enum GoerFoulOutcome
    {
        /// <summary>The pick stands: the holder holds, the goer goes.</summary>
        AsChosen,

        /// <summary>The roles swap: the goer holds, the holder goes.</summary>
        Swap,

        /// <summary>Both are held: the holder by the mutual stop, the goer by an outline stop short of the holder.</summary>
        BothStop,
    }

    /// <summary>Where a swept path first fouls an aircraft's outline: the path, and the first fouled sample's index, or null when clear.</summary>
    private readonly record struct PathFoul(IReadOnlyList<(PushbackPose Pose, double AlongFt)> Path, int? Index);

    /// <summary>
    /// Holds one aircraft of a mutual stop and releases the other, as <see cref="GoerFoulOutcomeOf"/> rules: the pick as chosen, the
    /// roles swapped, or both held with the goer stopped short of the holder (an outline stop, a hard edge, so the pair's wait cycle
    /// shows).
    /// </summary>
    private static void HoldOneReleaseOther(MutualStop stop, Action<string>? diagnosticLog)
    {
        (GoerFoulOutcome outcome, double holdFt) = GoerFoulOutcomeOf(stop);
        if (outcome == GoerFoulOutcome.Swap)
        {
            diagnosticLog?.Invoke($"  [GoerFoul] {stop.Goer.Callsign} fouls {stop.Holder.Callsign}: swap, {stop.Goer.Callsign} holds");
            ApplyMinLimit(stop.Goer, 0, new LimitCause(stop.HoldReason, stop.Holder, stop.DistFt, RoomFt: null, StopClosure.None), EdgeKind.Priority);
            return;
        }

        ApplyMinLimit(stop.Holder, 0, new LimitCause(stop.HoldReason, stop.Goer, stop.DistFt, RoomFt: null, StopClosure.None), EdgeKind.Priority);
        if (outcome == GoerFoulOutcome.BothStop)
        {
            AircraftState goer = stop.Goer;
            double limitKts = StopCurveKts(goer.GroundSpeed, StopClosure.None, TaxierDecelRate(goer), holdFt);
            diagnosticLog?.Invoke(
                $"  [GoerFoul] {goer.Callsign} fouls {stop.Holder.Callsign}: both held, {goer.Callsign} stops {holdFt:F1}ft ahead at {limitKts:F2}kt"
            );
            ApplyHolderLimit(goer, (limitKts, OutlineStopReason, holdFt, StopClosure.None), stop.Holder, stop.DistFt, EdgeKind.Hard);
        }
    }

    /// <summary>
    /// The release of <paramref name="stop"/>, with how far ahead the goer stops when both are held: the pick as chosen when the
    /// goer has no swept path, when its path never comes into contact with the holder's outline, when it already touches it where
    /// it stands (the first foul at its own pose) and its path from the next sample on leads clear
    /// (<see cref="TouchingGoerLeadsClear"/>), or when it is a runway crosser past its near marking; else swapped when the holder
    /// may go (<see cref="HolderMayGo"/>); else both held, the goer stopped at its last clear sample, no later than its near
    /// marking, or where it stands when it already touches.
    /// </summary>
    private static (GoerFoulOutcome Outcome, double HoldFt) GoerFoulOutcomeOf(MutualStop stop)
    {
        if ((FirstFoulOnto(stop.Goer, stop.Holder, PathCrossFloor.Contact) is not { Index: { } index } foul) || IsCrosserPastNearMarking(stop.Goer))
        {
            return (GoerFoulOutcome.AsChosen, 0.0);
        }

        if ((index == 0) && TouchingGoerLeadsClear(stop, foul.Path))
        {
            return (GoerFoulOutcome.AsChosen, 0.0);
        }

        if (HolderMayGo(stop))
        {
            return (GoerFoulOutcome.Swap, 0.0);
        }

        double holdFt = (index == 0) ? 0.0 : Math.Min(foul.Path[index - 1].AlongFt, NearMarkingRoomFt(stop.Goer));
        return (GoerFoulOutcome.BothStop, Math.Max(holdFt, 0.0));
    }

    /// <summary>
    /// Whether a goer whose outline already touches the holder's where it stands (under <see cref="PathCrossFloor.Contact"/>) moves
    /// only away from it: its swept path, from the first sample that has moved off the goer's own position (the in-place
    /// samples at no distance along are where it stands), never comes under that floor of the holder's outline. A path with no
    /// such sample leads nowhere and so clear.
    /// </summary>
    private static bool TouchingGoerLeadsClear(MutualStop stop, IReadOnlyList<(PushbackPose Pose, double AlongFt)> path)
    {
        List<(PushbackPose Pose, double AlongFt)> moved = [.. path.SkipWhile(sample => sample.AlongFt <= 0.0)];
        return (moved.Count == 0) || (FirstFoulAlong(stop.Goer, moved, stop.Holder, PathCrossFloor.Contact) is null);
    }

    /// <summary>
    /// Whether the holder of <paramref name="stop"/> may go in the goer's place: always for a runway crosser past its near marking;
    /// otherwise when no relation chose it (<see cref="IsHeldByRelation"/>), no controller HOLD or GIVEWAY holds it
    /// (<see cref="AircraftGroundOps.IsImmobile"/>), and its own swept path never comes into contact with the goer's outline.
    /// </summary>
    private static bool HolderMayGo(MutualStop stop) =>
        IsCrosserPastNearMarking(stop.Holder)
        || (
            !IsHeldByRelation(stop.HolderReason)
            && !stop.Holder.Ground.IsImmobile
            && (FirstFoulOnto(stop.Holder, stop.Goer, PathCrossFloor.Contact) is { Index: null })
        );

    /// <summary>
    /// Where <paramref name="mover"/>'s remaining path (<see cref="MoverSweepOf"/>: a crosser's path ahead, a taxier's route, a
    /// routeless mover's straight line) first brings its outline under <paramref name="floor"/> of <paramref name="other"/>'s outline
    /// where it stands now (<see cref="FirstTaxierFoul"/>), into contact with it under <see cref="PathCrossFloor.Contact"/>; null
    /// when the mover has no swept path.
    /// </summary>
    private static PathFoul? FirstFoulOnto(AircraftState mover, AircraftState other, PathCrossFloor floor)
    {
        (MovementState state, double? dir) = Classify(mover);
        if ((MoverSweepOf(new PushbackParty(mover, state, dir)) is not { } sweep) || (sweep.Path.Count == 0))
        {
            return null;
        }

        return new PathFoul(sweep.Path, FirstFoulAlong(mover, sweep.Path, other, floor));
    }

    /// <summary>
    /// The index of the first sample of <paramref name="path"/> where <paramref name="mover"/>'s outline comes under
    /// <paramref name="floor"/> of <paramref name="other"/>'s outline where it stands now (<see cref="FirstTaxierFoul"/>); null when
    /// the whole path keeps it.
    /// </summary>
    private static int? FirstFoulAlong(
        AircraftState mover,
        IReadOnlyList<(PushbackPose Pose, double AlongFt)> path,
        AircraftState other,
        PathCrossFloor floor
    ) => FirstTaxierFoul(mover, path, other, RestingSweep(new PushbackPose(other.Position, other.TrueHeading.Degrees)), floor);

    /// <summary>Whether <paramref name="ac"/> is crossing a runway with its nose past the near holding-position marking.</summary>
    private static bool IsCrosserPastNearMarking(AircraftState ac) =>
        (ac.Phases?.CurrentPhase is CrossingRunwayPhase crossing) && (crossing.NosePastNearMarkingFt(ac, ac.Ground.Layout) is > 0.0);

    /// <summary>
    /// How far <paramref name="ac"/> may still roll before its nose reaches the near holding-position marking, feet, when it is
    /// crossing a runway short of that marking; unbounded otherwise.
    /// </summary>
    private static double NearMarkingRoomFt(AircraftState ac) =>
        (ac.Phases?.CurrentPhase is CrossingRunwayPhase crossing) && (crossing.NosePastNearMarkingFt(ac, ac.Ground.Layout) is { } nosePastFt)
            ? -nosePastFt
            : double.PositiveInfinity;
}
