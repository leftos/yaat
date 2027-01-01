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
    /// <param name="Yield">The limit the convergence asks of the yielder, not yet written; null when it asks none.</param>
    private readonly record struct ConvergenceCall(AircraftState Winner, string Reason, ConvergenceYield? Yield);

    /// <summary>The limit (kt) a convergence asks of its yielder, with its cause: the winner, the distances and the reason.</summary>
    private readonly record struct ConvergenceYield(double LimitKts, LimitCause Cause);

    /// <summary>The reason of a convergence's plain slowdown or stop, which names the winner as what the yielder yields to.</summary>
    private const string ConvergenceReason = "convergence";

    /// <summary>A mutual stop's pick, as one handler made it.</summary>
    /// <param name="Holder">The aircraft the order holds.</param>
    /// <param name="Goer">The aircraft it releases.</param>
    /// <param name="HolderReason">The key that chose <paramref name="Holder"/>.</param>
    /// <param name="HoldReason">The reason the hold is logged with.</param>
    /// <param name="DistFt">The pair's distance, feet.</param>
    private readonly record struct MutualStop(AircraftState Holder, AircraftState Goer, string HolderReason, string HoldReason, double DistFt);

    /// <summary>The reason a head-on's mutual stop holds one of its pair with.</summary>
    private const string HeadOnHoldReason = "head-on hold";

    /// <summary>The reason a convergence merge mutual-stop holds the yielder with.</summary>
    private const string MergeHoldReason = "convergence merge hold";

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

    /// <summary>Where a swept way first fouls an aircraft's outline: the sweep, and the foul, or null when clear.</summary>
    private readonly record struct PathFoul(RemainingSweep Sweep, GroundOutlineFoul? Foul)
    {
        /// <summary>The first fouled sample's index, or null when clear.</summary>
        public int? Index => Foul?.SampleIndex;
    }

    /// <summary>
    /// Holds one aircraft of a mutual stop and releases the other, as <see cref="GoerFoulOutcomeOf"/> rules: the pick as chosen, the
    /// roles swapped, or both held with the goer stopped short of the holder (an outline stop, a hard edge, so the pair's wait cycle
    /// shows).
    /// </summary>
    private static void HoldOneReleaseOther(MutualStop stop, Action<string>? diagnosticLog) =>
        ApplyMutualStop(stop, GoerFoulOutcomeOf(stop), diagnosticLog);

    /// <summary>
    /// A merge's mutual stop: who holds is judged first, then the limit the convergence asks of its yielder is written
    /// (<see cref="ApplyConvergenceYield"/>), unless the roles swap. The convergence then turns round with them: the former winner is
    /// the one held and shown yielding, and the former yielder gets no limit from this pair, so it can drive clear.
    /// </summary>
    private static void HoldOneOfAMerge(MutualStop stop, ConvergenceYield? yield, Action<string>? diagnosticLog)
    {
        (GoerFoulOutcome Outcome, double HoldFt) verdict = GoerFoulOutcomeOf(stop);
        if (verdict.Outcome == GoerFoulOutcome.Swap)
        {
            stop.Goer.Ground.AutoYieldTarget = stop.Holder.Callsign;
        }
        else
        {
            ApplyConvergenceYield(stop.Holder, yield);
        }

        ApplyMutualStop(stop, verdict, diagnosticLog);
    }

    /// <summary>
    /// Writes the limit a convergence asks of <paramref name="yielder"/>, if any, and names the winner as what it yields to; a
    /// runway crosser's stop curve names nobody.
    /// </summary>
    private static void ApplyConvergenceYield(AircraftState yielder, ConvergenceYield? yield)
    {
        if (yield is not { } asked)
        {
            return;
        }

        ApplyMinLimit(yielder, asked.LimitKts, asked.Cause, EdgeKind.Priority);
        if (asked.Cause.Reason == ConvergenceReason)
        {
            yielder.Ground.AutoYieldTarget = asked.Cause.Other.Callsign;
        }
    }

    /// <summary>Writes the holds <paramref name="verdict"/> rules for <paramref name="stop"/>.</summary>
    private static void ApplyMutualStop(MutualStop stop, (GoerFoulOutcome Outcome, double HoldFt) verdict, Action<string>? diagnosticLog)
    {
        if (verdict.Outcome == GoerFoulOutcome.Swap)
        {
            diagnosticLog?.Invoke($"  [GoerFoul] {stop.Goer.Callsign} fouls {stop.Holder.Callsign}: swap, {stop.Goer.Callsign} holds");
            ApplyMinLimit(stop.Goer, 0, new LimitCause(stop.HoldReason, stop.Holder, stop.DistFt, RoomFt: null, StopClosure.None), EdgeKind.Priority);
            NoteMutualStopHold(stop.Goer, stop.Holder, stop.HoldReason);
            return;
        }

        ApplyMinLimit(stop.Holder, 0, new LimitCause(stop.HoldReason, stop.Goer, stop.DistFt, RoomFt: null, StopClosure.None), EdgeKind.Priority);
        NoteMutualStopHold(stop.Holder, stop.Goer, stop.HoldReason);
        if (verdict.Outcome == GoerFoulOutcome.BothStop)
        {
            StopGoerShort(stop, verdict.HoldFt, diagnosticLog);
        }
    }

    /// <summary>
    /// Stops the goer of <paramref name="stop"/>, the holder held too, <paramref name="holdFt"/> ahead on its way: a tow at the
    /// towbar rate, any other aircraft at its taxi braking rate.
    /// </summary>
    private static void StopGoerShort(MutualStop stop, double holdFt, Action<string>? diagnosticLog)
    {
        AircraftState goer = stop.Goer;
        double limitKts =
            (RunningTugMove(goer) is not null)
                ? TowStopKts(goer, holdFt)
                : StopCurveKts(goer.GroundSpeed, StopClosure.None, TaxierDecelRate(goer), holdFt);
        diagnosticLog?.Invoke(
            $"  [GoerFoul] {goer.Callsign} fouls {stop.Holder.Callsign}: both held, {goer.Callsign} stops {holdFt:F1}ft ahead at {limitKts:F2}kt"
        );
        NoteBothStopped(stop.Holder, goer);
        ApplyHolderLimit(goer, (limitKts, OutlineStopReason, holdFt, StopClosure.None), stop.Holder, stop.DistFt, EdgeKind.Hard);
    }

    /// <summary>
    /// The speed (kt) a tow may go with <paramref name="holdFt"/> left to its stop: the towbar braking curve, never under what the
    /// tug can shed in one pass, and 0 with no room left.
    /// </summary>
    private static double TowStopKts(AircraftState tow, double holdFt) =>
        (holdFt <= 0.0) ? 0.0 : Math.Max(TugMoveBrakingLimitKts(tow, holdFt), TowbarBrakingFloorKts(tow));

    /// <summary>
    /// The release of <paramref name="stop"/>, with how far ahead the goer stops when both are held: the pick as chosen when the
    /// simulation knows no way for the goer (<see cref="KnownWayOf"/>), when its way leads clear of the holder
    /// (<see cref="LeadsClear"/>), or when it is a runway crosser past its near marking; else swapped when the holder
    /// may go (<see cref="HolderMayGo"/>); else both held, the goer stopped where its way meets the contact floor, no later than its near
    /// marking, or where it stands when it already touches.
    /// </summary>
    private static (GoerFoulOutcome Outcome, double HoldFt) GoerFoulOutcomeOf(MutualStop stop)
    {
        if (
            IsCrosserPastNearMarking(stop.Goer)
            || (FirstFoulOnto(stop.Goer, KnownWayOf(stop.Goer), stop.Holder) is not { } way)
            || LeadsClear(stop.Goer, way, stop.Holder)
        )
        {
            return (GoerFoulOutcome.AsChosen, 0.0);
        }

        if (HolderMayGo(stop))
        {
            return (GoerFoulOutcome.Swap, 0.0);
        }

        // The crossing, not the sample before it: that one steps by the sample spacing, a sub-tick's travel, as the samples shift.
        double holdFt = (way.Foul is { SampleIndex: > 0 } foul) ? Math.Min(foul.CrossingAlongFt, NearMarkingRoomFt(stop.Goer)) : 0.0;
        return (GoerFoulOutcome.BothStop, Math.Max(holdFt, 0.0));
    }

    /// <summary>
    /// Whether <paramref name="way"/> leads <paramref name="mover"/> clear of <paramref name="other"/>: it never comes into contact
    /// with the other's outline, or it touches it where the mover stands and leads only away
    /// (<see cref="TouchingWayLeadsClear"/>).
    /// </summary>
    private static bool LeadsClear(AircraftState mover, PathFoul way, AircraftState other) =>
        way.Index switch
        {
            null => true,
            0 => TouchingWayLeadsClear(mover, way.Sweep, other),
            _ => false,
        };

    /// <summary>
    /// Whether an aircraft whose outline already touches <paramref name="other"/>'s where it stands (under
    /// <see cref="PathCrossFloor.Contact"/>) moves only away from it: from the first sample that has moved off its own position (the
    /// in-place samples at no distance along are where it stands), each sample of its way still under that floor is further from
    /// the other's outline than the one before, and once past the floor the way never comes back under it. An aircraft setting off
    /// from rest has its first samples inches apart, so the first one need not be past the floor. A way with no moved sample leads
    /// nowhere and so clear.
    /// </summary>
    private static bool TouchingWayLeadsClear(AircraftState mover, RemainingSweep way, AircraftState other)
    {
        List<(PushbackPose Pose, double AlongFt)> moved = [.. way.Path.SkipWhile(sample => sample.AlongFt <= 0.0)];
        double lastFt = ClearanceFrom(other, mover, way.Path[0].Pose, way.TowedNoseFirst);
        for (int i = 0; i < moved.Count; i++)
        {
            double nowFt = ClearanceFrom(other, mover, moved[i].Pose, way.TowedNoseFirst);
            if (nowFt >= GroundOutlineSweep.OutlineClearanceSlackFt)
            {
                return FirstFoulOnto(mover, way with { Path = moved[i..] }, other) is { Index: null };
            }

            if (nowFt <= lastFt)
            {
                return false;
            }

            lastFt = nowFt;
        }

        return true;
    }

    /// <summary>
    /// The clearance (ft) <paramref name="mover"/>'s outline would have from <paramref name="other"/>'s with the mover at
    /// <paramref name="at"/>.
    /// </summary>
    private static double ClearanceFrom(AircraftState other, AircraftState mover, PushbackPose at, bool towedNoseFirst) =>
        GroundOutline.ClearanceBetween(
            at,
            AircraftFootprint.FromType(mover.AircraftType),
            towedNoseFirst,
            new PushbackPose(other.Position, other.TrueHeading.Degrees),
            AircraftFootprint.FromType(other.AircraftType)
        );

    /// <summary>
    /// Whether the holder of <paramref name="stop"/> may go in the goer's place: always for a runway crosser past its near marking;
    /// otherwise when no relation chose it (<see cref="IsHeldByRelation"/>), no controller HOLD or GIVEWAY holds it
    /// (<see cref="AircraftGroundOps.IsImmobile"/>), and it has a way to go that leads clear of the goer (<see cref="LeadsClear"/>).
    /// </summary>
    private static bool HolderMayGo(MutualStop stop) =>
        IsCrosserPastNearMarking(stop.Holder)
        || (
            !IsHeldByRelation(stop.HolderReason)
            && !stop.Holder.Ground.IsImmobile
            && (FirstFoulOnto(stop.Holder, KnownWayOf(stop.Holder), stop.Goer) is { Sweep.RemainingFt: > 0.0 } way)
            && LeadsClear(stop.Holder, way, stop.Goer)
        );

    /// <summary>
    /// The way the simulation knows <paramref name="mover"/> will go, as its mutual stop is judged by: its taxi sweep
    /// (<see cref="TaxiSweepOf"/>); without one, the whole remaining path of the tow it is on (<see cref="TowSweep"/>) or the rest
    /// of its runway exit (<see cref="RunwayExitPhase.RouteAhead"/>). Null for any other aircraft.
    /// </summary>
    private static RemainingSweep? KnownWayOf(AircraftState mover) =>
        TaxiSweepOf(mover)
        ?? mover.Phases?.CurrentPhase switch
        {
            PushbackPhase => TowSweep(mover),
            RunwayExitPhase { RouteAhead: { } exit } => RouteAheadSweep(mover, exit, exit.CurrentSegmentIndex, onward: null),
            _ => null,
        };

    /// <summary>
    /// The swept path a tug move would judge <paramref name="mover"/> by (<see cref="MoverSweepOf"/>: a crosser's path ahead, a
    /// taxier's route, a routeless mover's straight line), or null when it has none.
    /// </summary>
    private static RemainingSweep? TaxiSweepOf(AircraftState mover)
    {
        (MovementState state, double? dir) = Classify(mover);
        return MoverSweepOf(new PushbackParty(mover, state, dir));
    }

    /// <summary>
    /// Where <paramref name="way"/> first brings <paramref name="mover"/>'s outline, a tug ahead of its nose on a pull, into contact
    /// (<see cref="PathCrossFloor.Contact"/>) with <paramref name="other"/>'s where it stands now; null when there is no way to sweep.
    /// </summary>
    private static PathFoul? FirstFoulOnto(AircraftState mover, RemainingSweep? way, AircraftState other)
    {
        if (way is not { Path.Count: > 0 } sweep)
        {
            return null;
        }

        var moverSize = GroundOutlineSize.Of(AircraftFootprint.FromType(mover.AircraftType), sweep.TowedNoseFirst);
        var otherSize = GroundOutlineSize.Of(AircraftFootprint.FromType(other.AircraftType), towedNoseFirst: false);
        var otherPose = new PushbackPose(other.Position, other.TrueHeading.Degrees);
        var crossing = new PathCrossMover(sweep.Path, moverSize, PathCrossFloor.Contact, Frame: null);
        return new PathFoul(sweep, GroundOutlineSweep.PathCrossPoses(crossing, [otherPose], otherSize).Foul);
    }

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
