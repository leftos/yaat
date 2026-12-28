using Yaat.ControllerAi.Runways;
using Yaat.Sim.Phases;
using Yaat.Sim.Simulation;

namespace Yaat.Sim.ControllerAi.Gates;

/// <summary>
/// Wake turbulence intervals behind an earlier departure from the same runway or a parallel, both used in the same direction:
/// from its start of takeoff roll (7110.65 3-9-6.f to .h), or from its liftoff behind an intersection departure, behind one that
/// made no takeoff roll, and between close parallels whose starts are offset (3-9-7).
/// </summary>
internal static class DepartureWake
{
    /// <summary>Parallels closer than this share the wake intervals of one runway (3-9-6.f).</summary>
    public const double CloseParallelFt = 2500;

    /// <summary>What an intersection departure, or one in the opposite direction, adds to the full-length interval (3-9-7.a, 3-9-6.j).</summary>
    public const double LongIntervalExtraSeconds = 60;

    /// <summary>The interval behind a category F or lighter lead, which only a category I needs and only off an intersection or head-on.</summary>
    public const double SmallBehindLargeSeconds = 180;

    /// <summary>Parallels closer than this count as one runway for a category I behind a category E (3-9-6.g).</summary>
    private const double NearParallelFt = 700;

    /// <summary>
    /// The wake block <paramref name="lead"/> makes, or null. The interval runs to the clearance, not to the follower's roll
    /// (3-9-6.e NOTE 2). With the time it runs from not known yet the block has no opening time.
    /// </summary>
    /// <param name="lead">The aircraft ahead.</param>
    /// <param name="departure">The judged departure.</param>
    /// <param name="start">Where the judged departure's roll starts.</param>
    /// <param name="pavements">The runway in use and its close parallels (<see cref="OppositeDirection.PavementsOf"/>).</param>
    /// <param name="inputs">The gate's inputs.</param>
    public static GateBlock? BlockBehind(
        AircraftState lead,
        AircraftState departure,
        RollStart start,
        IReadOnlyList<RunwayInfo> pavements,
        GateInputs inputs
    )
    {
        if ((LeadDeparture.Of(lead, pavements, inputs) is not { } use) || (PairOf(lead, use, departure, start, inputs) is not { } pair))
        {
            return null;
        }

        bool madeNoRoll = !use.AwaitsRoll && (use.RollStartedAtSeconds is null);
        bool fromLiftoff = madeNoRoll || IsIntersectionPair(pair);
        if ((fromLiftoff ? LiftoffInterval(pair) : RollInterval(pair)) is not { } owed)
        {
            return null;
        }

        double? opensAt = (fromLiftoff ? use.AirborneAtSeconds : use.RollStartedAtSeconds) + owed.Seconds;
        if (opensAt <= inputs.NowSeconds)
        {
            return null;
        }

        bool byItsOwnStart = pair.SameRunway && fromLiftoff && !madeNoRoll;
        return new GateBlock(byItsOwnStart ? GateBlockKind.IntersectionDeparture : GateBlockKind.Wake, lead.Callsign, owed.Rule, opensAt);
    }

    /// <summary>
    /// How the two runways and starts lie; null when the lead's runway is neither the one in use, from the same end, nor parallel.
    /// </summary>
    private static RunwayPair? PairOf(AircraftState lead, LeadDeparture use, AircraftState departure, RollStart start, GateInputs inputs)
    {
        RunwayInfo runway = inputs.Runway;
        RunwayInfo leadRunway = use.Runway;
        CwtCategory leadCategory = RunwayDepartureSeparation.CwtCategoryOf(lead.AircraftType);
        CwtCategory category = RunwayDepartureSeparation.CwtCategoryOf(departure.AircraftType);
        bool fromIntersection = start.IsFromIntersection(runway);
        bool startsApart = RollStart.AreApart(leadRunway, use.RollStartedAlongFt, runway, start.AlongFt);
        if (GateTraffic.IsSamePavement(leadRunway, runway))
        {
            return leadRunway.IsActiveEnd(runway.Designator)
                ? new RunwayPair(leadCategory, category, true, 0, true, fromIntersection, startsApart)
                : null;
        }

        if (!RunwayGeometry.AreParallelRunways(leadRunway, runway))
        {
            return null;
        }

        double separationFt = RunwayGeometry.CenterlineSeparationNm(leadRunway, runway) * GeoMath.FeetPerNm;
        bool pathsCross = DepartureTurn.PathsCross(lead, leadRunway, departure, runway, inputs.Intended);
        return new RunwayPair(leadCategory, category, false, separationFt, pathsCross, fromIntersection, startsApart);
    }

    /// <summary>
    /// Whether 3-9-7 applies behind a takeoff. Never when both start at the same place (b.2). Otherwise it does on the lead's own
    /// runway, and behind a category E on a parallel under 700 ft, when the departure starts from an intersection (a.1, a.2(a), a.3);
    /// behind a category E on any other parallel (a.2(b)); and behind the rest on a parallel under 2,500 ft (a.3).
    /// </summary>
    private static bool IsIntersectionPair(RunwayPair pair)
    {
        if (!pair.StartsApart)
        {
            return false;
        }

        bool behindE = pair.Lead == CwtCategory.E;
        if (pair.SameRunway || (behindE && (pair.SeparationFt < NearParallelFt)))
        {
            return pair.FromIntersection;
        }

        return behindE || (pair.SeparationFt < CloseParallelFt);
    }

    /// <summary>The interval from the lead's start of takeoff roll (3-9-6.f to .h); null when none is owed.</summary>
    private static OwedInterval? RollInterval(RunwayPair pair)
    {
        if ((pair.SeparationFt >= CloseParallelFt) && !pair.PathsCross)
        {
            return null;
        }

        bool asOneRunway = (pair.SeparationFt < NearParallelFt) || pair.PathsCross;
        return (RunwayDepartureSeparation.DepartureWakeIntervalFor(pair.Lead, pair.Follower, asOneRunway) is { } interval)
            ? new OwedInterval(interval.Seconds, RollRuleOf(pair))
            : null;
    }

    /// <summary>The interval from the lead's liftoff (3-9-7.a); null when none is owed.</summary>
    private static OwedInterval? LiftoffInterval(RunwayPair pair)
    {
        if (RollInterval(pair) is { } interval)
        {
            return new OwedInterval(interval.Seconds + LongIntervalExtraSeconds, (pair.Lead == CwtCategory.E) ? "3-9-7.a.2" : "3-9-7.a.3");
        }

        bool smallBehindLarge =
            pair.SameRunway && (pair.Follower == CwtCategory.I) && RunwayDepartureSeparation.IsCategoryRange(pair.Lead, CwtCategory.F, CwtCategory.H);
        return smallBehindLarge ? new OwedInterval(SmallBehindLargeSeconds, "3-9-7.a.1") : null;
    }

    private static string RollRuleOf(RunwayPair pair)
    {
        if (pair.Lead == CwtCategory.E)
        {
            return pair.SeparationFt < NearParallelFt ? "3-9-6.g.1" : "3-9-6.g.2";
        }

        return pair.SeparationFt < CloseParallelFt ? "3-9-6.f" : "3-9-6.h";
    }

    /// <summary>A wake turbulence interval and the paragraph that sets it.</summary>
    private readonly record struct OwedInterval(double Seconds, string Rule);

    /// <summary>The two wake categories, and how the lead's runway and start lie to the departure's.</summary>
    /// <param name="Lead">The lead's category.</param>
    /// <param name="Follower">The judged departure's category.</param>
    /// <param name="SameRunway">The same runway end; otherwise a parallel.</param>
    /// <param name="SeparationFt">Feet between the centrelines; 0 on the same runway.</param>
    /// <param name="PathsCross">Whether the flight paths cross.</param>
    /// <param name="FromIntersection">
    /// The judged departure starts away from its runway's full length (<see cref="RollStart.IsFromIntersection"/>).
    /// </param>
    /// <param name="StartsApart">The two rolls start apart along the runways (<see cref="RollStart.AreApart"/>).</param>
    private readonly record struct RunwayPair(
        CwtCategory Lead,
        CwtCategory Follower,
        bool SameRunway,
        double SeparationFt,
        bool PathsCross,
        bool FromIntersection,
        bool StartsApart
    );
}
