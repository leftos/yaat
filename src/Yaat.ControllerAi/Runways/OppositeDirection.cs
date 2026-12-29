using Yaat.ControllerAi.Picture;

namespace Yaat.ControllerAi.Runways;

/// <summary>What is judged behind traffic from the other end.</summary>
public enum JudgedOperation
{
    /// <summary>A takeoff.</summary>
    Takeoff,

    /// <summary>A landing.</summary>
    Landing,
}

/// <summary>
/// Traffic using the runway, or a parallel under <see cref="DepartureWake.CloseParallelFt"/> away, from the other end. All of it
/// blocks outright, a departure already gone until its opposite-direction wake interval has run (7110.65 3-9-6.j, .k and .m). A
/// departure off a wider parallel counts for its wake alone (3-9-6.k.2). A landing is judged as a takeoff is, but for the intervals
/// that only a takeoff owes (3-9-6.m and 3-9-7.a.1).
/// </summary>
public static class OppositeDirection
{
    /// <summary>The paragraph for opposite-direction traffic no narrower one covers.</summary>
    private const string AnyOppositeRule = "3-9-6.j";

    /// <summary>
    /// The block the leader makes by using the runway or a close parallel from the other end, with no opening time, or by the wake it left
    /// departing from there, until its interval has run; null when it makes neither.
    /// </summary>
    /// <param name="leader">The other aircraft.</param>
    /// <param name="judged">What is judged behind it.</param>
    /// <param name="nowSeconds">The time now, on the host's clock.</param>
    /// <returns>The block, or null.</returns>
    public static GateBlock? BlockBy(LeaderRow leader, JudgedOperation judged, double nowSeconds)
    {
        if (leader.UsesFromOtherEnd == OtherEndUse.None)
        {
            return DepartedWakeBlockBy(leader.Wake, judged, nowSeconds);
        }

        bool sameRunway = leader.UsesFromOtherEnd == OtherEndUse.SameRunway;
        WakeInterval? wake = CloseInterval(leader.Wake, judged, sameRunway, sameRunway ? null : CloseParallelOf(leader.Wake));
        return new GateBlock(GateBlockKind.OppositeDirection, leader.AircraftId, wake?.Rule ?? AnyOppositeRule, null);
    }

    /// <summary>
    /// The wake block alone that the leader makes as a departure from the other end: with no opening time while it is cleared for takeoff
    /// there and not rolling, and by the wake it left once it has departed, until the interval has run. Null when it makes none.
    /// </summary>
    /// <param name="leader">The other aircraft and the one judged behind it.</param>
    /// <param name="judged">What is judged behind it.</param>
    /// <param name="nowSeconds">The time now, on the host's clock.</param>
    /// <returns>The block, or null.</returns>
    public static GateBlock? WakeBlockBy(LeaderWake leader, JudgedOperation judged, double nowSeconds)
    {
        if ((leader.AwaitedFromOtherEnd is { } awaited) && (IntervalBehind(leader, judged, awaited) is { } owed))
        {
            return new GateBlock(GateBlockKind.OppositeDirection, leader.AircraftId, owed.Rule, null);
        }

        return DepartedWakeBlockBy(leader, judged, nowSeconds);
    }

    /// <summary>
    /// The close parallel the leader is cleared for takeoff on at the other end, or departed from; null when the record holds neither,
    /// as for one lined up without a takeoff clearance or arriving.
    /// </summary>
    private static LeaderRunway? CloseParallelOf(LeaderWake leader)
    {
        LeaderRunway? runway = leader.AwaitedFromOtherEnd ?? ((leader.Departed is { FromOtherEnd: true } departed) ? departed.Runway : null);
        return runway is { SamePavement: false, CentrelineFt: < DepartureWake.CloseParallelFt } ? runway : null;
    }

    /// <summary>
    /// Whether 3-9-6.k applies: a category I behind a category E on the same runway, on a parallel under 700 ft, or where the flight
    /// paths cross. With the runway not known they are taken to cross.
    /// </summary>
    private static bool IsCategoryIBehindE(LeaderWake leader, LeaderRunway? runway)
    {
        bool categories = (leader.Category == WakeCategory.E) && (leader.DepartureCategory == WakeCategory.I);
        return categories && ((runway is null) || runway.SamePavement || (runway.CentrelineFt < DepartureWake.NearParallelFt) || runway.PathsCross);
    }

    /// <summary>The block by a departure already made from the other end; with its liftoff not known yet it has no opening time.</summary>
    private static GateBlock? DepartedWakeBlockBy(LeaderWake leader, JudgedOperation judged, double nowSeconds)
    {
        if ((leader.Departed is not { FromOtherEnd: true } departed) || (IntervalBehind(leader, judged, departed.Runway) is not { } wake))
        {
            return null;
        }

        double? opensAt = departed.AirborneAtSeconds + wake.Seconds;
        return opensAt <= nowSeconds ? null : new GateBlock(GateBlockKind.OppositeDirection, leader.AircraftId, wake.Rule, opensAt);
    }

    /// <summary>
    /// The interval behind the leader once it has left <paramref name="runway"/> from the other end, from its liftoff; null when none is owed.
    /// On a parallel closer than <see cref="DepartureWake.CloseParallelFt"/> a heavier lead counts whatever the flight paths do (3-9-6.j).
    /// Farther out only a category E lead counts, and only when they cross (3-9-6.k.2).
    /// </summary>
    private static WakeInterval? IntervalBehind(LeaderWake leader, JudgedOperation judged, LeaderRunway runway)
    {
        if (runway.SamePavement || (runway.CentrelineFt < DepartureWake.CloseParallelFt))
        {
            return CloseInterval(leader, judged, runway.SamePavement, runway);
        }

        return IsCategoryIBehindE(leader, runway) ? new WakeInterval(DepartureWake.SmallBehindLargeSeconds, "3-9-6.k") : null;
    }

    /// <summary>
    /// A minute more than the same-direction interval (3-9-6.j and .k), and on the same runway 3 minutes for a category I taking off behind a
    /// category F or G (3-9-6.m), or behind a category H when it starts from an intersection (3-9-7.a.1).
    /// </summary>
    private static WakeInterval? CloseInterval(LeaderWake leader, JudgedOperation judged, bool sameRunway, LeaderRunway? runway)
    {
        bool asOneRunway = sameRunway || IsCategoryIBehindE(leader, runway);
        if (WakeIntervals.BehindDeparture(leader.Category, leader.DepartureCategory, asOneRunway) is { } interval)
        {
            return new WakeInterval(
                interval.Seconds + DepartureWake.LongIntervalExtraSeconds,
                (leader.Category == WakeCategory.E) ? "3-9-6.k" : AnyOppositeRule
            );
        }

        return (sameRunway && (judged == JudgedOperation.Takeoff)) ? HeadOnIntervalBehindLight(leader) : null;
    }

    /// <summary>What a category I taking off, and nobody else, waits behind a category F, G or H off the other end of its own runway.</summary>
    private static WakeInterval? HeadOnIntervalBehindLight(LeaderWake leader) =>
        leader.Category switch
        {
            _ when leader.DepartureCategory != WakeCategory.I => null,
            WakeCategory.F or WakeCategory.G => new WakeInterval(DepartureWake.SmallBehindLargeSeconds, "3-9-6.m"),
            WakeCategory.H when leader.FromIntersection => new WakeInterval(DepartureWake.SmallBehindLargeSeconds, "3-9-7.a.1"),
            _ => null,
        };
}
