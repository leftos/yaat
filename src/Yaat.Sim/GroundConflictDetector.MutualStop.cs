using Yaat.Sim.Phases.Ground;

namespace Yaat.Sim;

/// <summary>
/// The tests that say whether a pair stops for each other and which of the two the order picks: the runway rank's yield, the
/// head-on and merge holds that stand from pass to pass, and the mutual stop's pick. What becomes of the pick is
/// <see cref="HoldOneReleaseOther"/>.
/// </summary>
public static partial class GroundConflictDetector
{
    /// <summary>Two aircraft judged for a head-on: each with the direction it moves in, degrees true, and their distance, feet.</summary>
    private readonly record struct HeadOnPair(AircraftState A, double DirA, AircraftState B, double DirB, double DistFt);

    /// <summary>Whether either aircraft of a Rule 1 pair closes on the other into conflict (<see cref="IsClosingConflict"/>).</summary>
    private static bool IsRankYieldConflict(CrossingSide priority, CrossingSide yielder, double yielderDir, double distFt) =>
        (
            (priority.Dir is { } priorityDir)
            && IsClosingConflict(new ClosingPair(priority.Ac, priority.Ac.Position, priorityDir, yielder.Ac, yielder.State, distFt))
        ) || IsClosingConflict(new ClosingPair(yielder.Ac, yielder.Ac.Position, yielderDir, priority.Ac, priority.State, distFt));

    /// <summary>
    /// Whether <paramref name="priority"/> is at rest and <paramref name="yielder"/>'s own swept path (<see cref="TaxiSweepOf"/>) keeps
    /// the contact floor (<see cref="PathCrossFloor.Contact"/>) from its outline all the way: the rank yield then does not hold it,
    /// and the pair takes the normal closing treatment. A priority aircraft that moves will not be where the path was judged
    /// against, so it keeps its priority. A yielder with no swept path is not shown clear.
    /// </summary>
    private static bool YielderPathKeepsContactFloor(CrossingSide priority, CrossingSide yielder, Action<string>? diagnosticLog)
    {
        if (
            (priority.Ac.GroundSpeed > TugReleasePhase.AtRestKts)
            || (FirstFoulOnto(yielder.Ac, TaxiSweepOf(yielder.Ac), priority.Ac) is not { Index: null })
        )
        {
            return false;
        }

        diagnosticLog?.Invoke($"  [Crossing] {yielder.Ac.Callsign}'s path keeps clear of {priority.Ac.Callsign}: no rank yield");
        return true;
    }

    /// <summary>Holds <paramref name="yielder"/> at 0 for <paramref name="priority"/>, a runway user or an aircraft vacating the runway.</summary>
    private static void ApplyRankYield(CrossingSide priority, CrossingSide yielder, double distFt, Action<string>? diagnosticLog)
    {
        bool onRunway = priority.Rank == RunwayRank.RunwayUser;
        diagnosticLog?.Invoke($"  [Crossing] {priority.Ac.Callsign} {(onRunway ? "on runway" : "vacating runway")} → {yielder.Ac.Callsign} yields");
        string reason = onRunway ? "yield to runway aircraft" : "yield to aircraft vacating the runway";
        ApplyMinLimit(yielder.Ac, 0, new LimitCause(reason, priority.Ac, distFt, RoomFt: null, StopClosure.None), EdgeKind.Priority);
    }

    /// <summary>
    /// Whether a pair counts for the head-on check: both are moving, or the last pass held one by a head-on hold for the other
    /// (<see cref="AircraftGroundOps.MutualStopHeldForLastPass"/>) while the other still moves, so the hold is judged again on the
    /// passes its holder stands still instead of being let go while the head-on stands.
    /// </summary>
    private static bool HeadOnSidesInPlay(AircraftState a, AircraftState b)
    {
        bool aMoves = a.GroundSpeed > 0;
        bool bMoves = b.GroundSpeed > 0;
        return (aMoves && bMoves)
            || (bMoves && WasMutualStopHeldFor(a, b, HeadOnHoldReason))
            || (aMoves && WasMutualStopHeldFor(b, a, HeadOnHoldReason));
    }

    /// <summary>
    /// Whether a convergence's merge mutual-stop holds <paramref name="yielder"/> so <paramref name="winner"/> proceeds: the winner's
    /// closing limit stops it, and the yielder's own limit stops it too or the last pass held either of them by a merge hold for the
    /// other (<see cref="AircraftGroundOps.MutualStopHeldForLastPass"/>), so the hold stands while the winner is still stopped for the
    /// yielder: the yielder is not let go on every pass it has come to rest, nor, once the roles have swapped, held again on every pass
    /// it drives clear.
    /// </summary>
    private static bool MergeHoldStands(AircraftState yielder, AircraftState winner, double? winnerLimitKts, double? yielderLimitKts) =>
        (winnerLimitKts is <= 0.0)
        && (
            (yielderLimitKts is <= 0.0)
            || WasMutualStopHeldFor(yielder, winner, MergeHoldReason)
            || WasMutualStopHeldFor(winner, yielder, MergeHoldReason)
        );

    /// <summary>
    /// The holder <see cref="ChooseMutualStopHolder"/> picks, with the key that picked it (<see cref="ShadowReason"/> for the shadow
    /// relation, <see cref="OffNoseReason"/> for the one with the other on its nose, else the reason the order gives).
    /// </summary>
    private static PriorityCall MutualStopCall(AircraftState a, double dirA, AircraftState b, double dirB)
    {
        // A shadow cannot be held (it moves as the real aircraft did): the simulated aircraft is always the holder.
        if (a.IsShadow != b.IsShadow)
        {
            return new PriorityCall(a.IsShadow ? b : a, ShadowReason);
        }

        double offNoseA = HeadingDifference(dirA, GeoMath.BearingTo(a.Position, b.Position));
        double offNoseB = HeadingDifference(dirB, GeoMath.BearingTo(b.Position, a.Position));

        if (Math.Abs(offNoseA - offNoseB) >= FollowerLeadOffNoseMarginDeg)
        {
            return new PriorityCall(offNoseA < offNoseB ? a : b, OffNoseReason);
        }

        // Below the relations, the ground priority order: the global keys (runway rank, the follower keeping its place, ...),
        // then nearer where the two tracks meet by ETA, the right-hand rule and the callsign.
        (PriorityParty partyA, PriorityParty partyB) = MutualStopParties(a, dirA, b, dirB);
        return PriorityHolder(partyA, partyB, PriorityRules.MutualStop);
    }

    /// <summary>The reason of the mutual stop's nose relation: the holder has the other aircraft nearer its nose.</summary>
    private const string OffNoseReason = "other on its nose";
}
