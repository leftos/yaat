using Yaat.ControllerAi.Picture;

namespace Yaat.ControllerAi.Runways;

/// <summary>
/// Wake turbulence intervals behind an earlier departure from the same runway or a parallel, both used in the same direction:
/// from its start of takeoff roll (7110.65 3-9-6.f to .h), or from its liftoff where the intersection interval is owed (3-9-7): from
/// an intersection, or between close parallels with offset thresholds. Behind one that made no takeoff roll either interval runs from
/// its liftoff.
/// </summary>
public static class DepartureWake
{
    /// <summary>Parallels closer than this share the wake intervals of one runway (3-9-6.f).</summary>
    public const double CloseParallelFt = 2500;

    /// <summary>What an intersection departure, or one in the opposite direction, adds to the full-length interval (3-9-7.a, 3-9-6.j).</summary>
    public const double LongIntervalExtraSeconds = 60;

    /// <summary>The interval behind a category F or lighter lead, which only a category I needs and only off an intersection or head-on.</summary>
    public const double SmallBehindLargeSeconds = 180;

    /// <summary>Parallels closer than this count as one runway for a category I behind a category E (3-9-6.g).</summary>
    internal const double NearParallelFt = 700;

    /// <summary>
    /// The wake block the leader makes by its departure in the same direction, or null. The interval runs to the clearance, not to the
    /// follower's roll (3-9-6.e NOTE 2). With the time it runs from not known yet the block has no opening time.
    /// </summary>
    /// <param name="leader">The aircraft ahead and the judged departure.</param>
    /// <param name="nowSeconds">The time now, on the host's clock.</param>
    /// <returns>The block, or null.</returns>
    public static GateBlock? BlockBehind(LeaderWake leader, double nowSeconds)
    {
        if (SameDirectionDeparture(leader) is not { } departure)
        {
            return null;
        }

        LeaderRunway runway = departure.Runway;
        bool madeNoRoll = (leader.Awaited is null) && (departure.RollStartedAtSeconds is null);
        bool intersection = IsIntersectionPair(leader, runway, madeNoRoll);
        bool fromLiftoff = madeNoRoll || intersection;
        if ((intersection ? LiftoffInterval(leader, runway) : RollInterval(leader, runway)) is not { } owed)
        {
            return null;
        }

        double? opensAt = (fromLiftoff ? departure.AirborneAtSeconds : departure.RollStartedAtSeconds) + owed.Seconds;
        if (opensAt <= nowSeconds)
        {
            return null;
        }

        bool byItsOwnStart = runway.SamePavement && intersection && !madeNoRoll;
        return new GateBlock(byItsOwnStart ? GateBlockKind.IntersectionDeparture : GateBlockKind.Wake, leader.AircraftId, owed.Rule, opensAt);
    }

    /// <summary>The takeoff the leader awaits in the departure's direction, with no times, else the one it made; null when it is neither.</summary>
    private static LeaderDeparture? SameDirectionDeparture(LeaderWake leader)
    {
        if (leader.Awaited is { } awaited)
        {
            return new LeaderDeparture(awaited, FromOtherEnd: false, RollStartedAtSeconds: null, AirborneAtSeconds: null);
        }

        return leader.Departed is { FromOtherEnd: false } departed ? departed : null;
    }

    /// <summary>
    /// Whether 3-9-7 applies behind a takeoff. Never when both start at the same place (b.2), which a lead that made no roll cannot.
    /// Behind a category E, and on the lead's own runway, only when the departure starts from an intersection (a.1, a.2); behind the
    /// rest on a parallel under 2,500 ft, then and also with offset thresholds (a.3).
    /// </summary>
    private static bool IsIntersectionPair(LeaderWake leader, LeaderRunway runway, bool madeNoRoll)
    {
        if (!runway.StartsApart && !madeNoRoll)
        {
            return false;
        }

        if (runway.SamePavement || (leader.Category == WakeCategory.E))
        {
            return leader.FromIntersection;
        }

        return (runway.CentrelineFt < CloseParallelFt) && (leader.FromIntersection || runway.ThresholdsOffset);
    }

    /// <summary>The interval from the lead's start of takeoff roll (3-9-6.f to .h); null when none is owed.</summary>
    private static WakeInterval? RollInterval(LeaderWake leader, LeaderRunway runway)
    {
        if (!runway.SamePavement && (runway.CentrelineFt >= CloseParallelFt) && !runway.PathsCross)
        {
            return null;
        }

        bool asOneRunway = IsNear(runway) || runway.PathsCross;
        return WakeIntervals.BehindDeparture(leader.Category, leader.DepartureCategory, asOneRunway) is { } interval
            ? interval with
            {
                Rule = RollRuleOf(leader, runway),
            }
            : null;
    }

    /// <summary>The interval from the lead's liftoff (3-9-7.a); null when none is owed.</summary>
    private static WakeInterval? LiftoffInterval(LeaderWake leader, LeaderRunway runway)
    {
        if (RollInterval(leader, runway) is { } interval)
        {
            return new WakeInterval(interval.Seconds + LongIntervalExtraSeconds, (leader.Category == WakeCategory.E) ? "3-9-7.a.2" : "3-9-7.a.3");
        }

        bool smallBehindLarge =
            runway.SamePavement
            && (leader.DepartureCategory == WakeCategory.I)
            && (leader.Category is WakeCategory.F or WakeCategory.G or WakeCategory.H);
        return smallBehindLarge ? new WakeInterval(SmallBehindLargeSeconds, "3-9-7.a.1") : null;
    }

    private static string RollRuleOf(LeaderWake leader, LeaderRunway runway)
    {
        if (leader.Category == WakeCategory.E)
        {
            return IsNear(runway) ? "3-9-6.g.1" : "3-9-6.g.2";
        }

        return (runway.SamePavement || (runway.CentrelineFt < CloseParallelFt)) ? "3-9-6.f" : "3-9-6.h";
    }

    private static bool IsNear(LeaderRunway runway) => runway.SamePavement || (runway.CentrelineFt < NearParallelFt);
}
