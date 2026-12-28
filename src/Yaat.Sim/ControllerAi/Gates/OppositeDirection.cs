using Yaat.ControllerAi.Runways;
using Yaat.Sim.Phases;
using Yaat.Sim.Simulation;

namespace Yaat.Sim.ControllerAi.Gates;

/// <summary>
/// Traffic using the runway, or a parallel under <see cref="DepartureWake.CloseParallelFt"/> away, from the other end. All of it
/// blocks outright, a departure already gone until its opposite-direction wake interval has run (7110.65 3-9-6.j, .k and .m). A
/// departure off a wider parallel counts for its wake alone (3-9-6.k.2).
/// </summary>
internal static class OppositeDirection
{
    /// <summary>The paragraph for opposite-direction traffic no narrower one covers.</summary>
    private const string AnyOppositeRule = "3-9-6.j";

    /// <summary>How far out on final an arrival to the other end counts, cleared to land or not.</summary>
    private const double FinalNm = 10;

    /// <summary>Height above the runway under which an aircraft with no assigned runway, on the other end's final, is taken for an arrival.</summary>
    private const double UnassignedFinalMaxAglFt = 4000;

    /// <summary>The runway in use and its close parallels, each oriented to the end the runway in use is used from.</summary>
    public static IReadOnlyList<RunwayInfo> PavementsOf(GateInputs inputs)
    {
        List<RunwayInfo> pavements = [inputs.Runway];
        foreach (RunwayInfo candidate in inputs.AirportRunways)
        {
            RunwayInfo oriented = RunwayOccupancy.AlignedEnd(inputs.Runway.TrueHeading.Degrees, candidate);
            bool close =
                RunwayGeometry.AreParallelRunways(oriented, inputs.Runway) && (SeparationFt(inputs.Runway, oriented) < DepartureWake.CloseParallelFt);
            if (close && !pavements.Exists(listed => GateTraffic.IsSamePavement(listed, oriented)))
            {
                pavements.Add(oriented);
            }
        }

        return pavements;
    }

    /// <summary>
    /// The block <paramref name="other"/> makes by using one of <paramref name="pavements"/> from the other end, with no opening
    /// time, or by the wake it left departing from there, until its interval has run; null when it makes neither.
    /// </summary>
    /// <param name="other">The other aircraft.</param>
    /// <param name="departure">The judged departure.</param>
    /// <param name="start">Where the judged departure's roll starts.</param>
    /// <param name="pavements">The runway in use and its close parallels (<see cref="PavementsOf"/>).</param>
    /// <param name="inputs">The gate's inputs.</param>
    public static GateBlock? BlockBy(
        AircraftState other,
        AircraftState departure,
        RollStart start,
        IReadOnlyList<RunwayInfo> pavements,
        GateInputs inputs
    )
    {
        if (pavements.FirstOrDefault(pavement => IsUsing(other, pavement, inputs)) is { } used)
        {
            string rule = WakeBehind(other, departure, start, used, inputs)?.Rule ?? AnyOppositeRule;
            return new GateBlock(GateBlockKind.OppositeDirection, other.Callsign, rule, null);
        }

        return RecordedWakeBlockBy(other, departure, start, inputs);
    }

    /// <summary>
    /// The wake block <paramref name="other"/> makes as a departure from the other end of one of <paramref name="pavements"/>: with
    /// no opening time while it is cleared for takeoff there and not rolling, and by the wake it left once it has departed, until
    /// the interval has run. Null when it makes none.
    /// </summary>
    /// <param name="other">The other aircraft.</param>
    /// <param name="departure">The judged departure.</param>
    /// <param name="start">Where the judged departure's roll starts.</param>
    /// <param name="pavements">The runway in use and its close parallels (<see cref="PavementsOf"/>).</param>
    /// <param name="inputs">The gate's inputs.</param>
    public static GateBlock? WakeBlockBy(
        AircraftState other,
        AircraftState departure,
        RollStart start,
        IReadOnlyList<RunwayInfo> pavements,
        GateInputs inputs
    )
    {
        foreach (RunwayInfo pavement in pavements)
        {
            RunwayInfo otherEnd = RunwayClearance.OtherEndOf(pavement);
            if (RunwayClearance.IsClearedForTakeoff(other, otherEnd) && (WakeBehind(other, departure, start, otherEnd, inputs) is { } owed))
            {
                return new GateBlock(GateBlockKind.OppositeDirection, other.Callsign, owed.Rule, null);
            }
        }

        return RecordedWakeBlockBy(other, departure, start, inputs);
    }

    /// <summary>
    /// The block <paramref name="other"/>'s recorded departure from the other end makes until its interval has run; with its
    /// liftoff not recorded yet it has no opening time.
    /// </summary>
    private static GateBlock? RecordedWakeBlockBy(AircraftState other, AircraftState departure, RollStart start, GateInputs inputs)
    {
        if (
            (other.LastRunwayUse is not { } use)
            || (OppositeRunwayOf(use, inputs) is not { } own)
            || (WakeBehind(other, departure, start, own, inputs) is not { } wake)
        )
        {
            return null;
        }

        double? opensAt = use.AirborneAtSeconds + wake.Seconds;
        return opensAt <= inputs.NowSeconds ? null : new GateBlock(GateBlockKind.OppositeDirection, other.Callsign, wake.Rule, opensAt);
    }

    private static bool IsUsing(AircraftState other, RunwayInfo pavement, GateInputs inputs)
    {
        if (IsClearedToLandFromTheOtherEnd(other, pavement))
        {
            return true;
        }

        if ((GateTraffic.EndInUse(other, pavement, inputs) is not { } end) || end.IsActiveEnd(pavement.Designator))
        {
            return false;
        }

        return IsUsingSurface(other, end, inputs)
            || RunwayClearance.IsLiningUp(other, end)
            || GateTraffic.IsDepartingOver(other, end, inputs)
            || IsArriving(other, end, inputs);
    }

    /// <summary>
    /// An airborne aircraft cleared to land on <paramref name="pavement"/>'s other end counts from the clearance on, also while a low
    /// approach or go-around keeps it over another runway.
    /// </summary>
    private static bool IsClearedToLandFromTheOtherEnd(AircraftState other, RunwayInfo pavement) =>
        !other.IsOnGround
        && (other.Phases is { LandingClearance: not null, CurrentPhaseRunway: { } cleared })
        && GateTraffic.IsSamePavement(cleared, pavement)
        && !cleared.IsActiveEnd(pavement.Designator);

    private static bool IsUsingSurface(AircraftState other, RunwayInfo end, GateInputs inputs)
    {
        RunwayUseKind? kind = RunwayOccupancy.Classify(other, end, inputs.Layout)?.Kind;
        return RunwayOccupancy.OccupiesSurface(kind) || (kind == RunwayUseKind.ShortFinal);
    }

    private static bool IsArriving(AircraftState other, RunwayInfo end, GateInputs inputs)
    {
        if (other.IsOnGround)
        {
            return false;
        }

        if (GateTraffic.NamedRunway(other, inputs) is not null)
        {
            return (other.Phases?.LandingClearance is not null) || RunwayOccupancy.IsOnFinal(other, end, inputs.Layout, FinalNm);
        }

        return (other.Altitude - end.ElevationFt <= UnassignedFinalMaxAglFt)
            && (RunwayOccupancy.ClosestFinal(other, inputs.AirportRunways, inputs.Layout, FinalNm) is { } final)
            && GateTraffic.IsSameEnd(final, end);
    }

    /// <summary>
    /// The runway <paramref name="use"/> names when it is the other end of the runway in use or of a parallel at any spacing; null when
    /// it is neither.
    /// </summary>
    private static RunwayInfo? OppositeRunwayOf(LastRunwayUse use, GateInputs inputs)
    {
        if (GateTraffic.RecordedRunway(use, inputs) is not { } own)
        {
            return null;
        }

        RunwayInfo oriented = RunwayOccupancy.AlignedEnd(inputs.Runway.TrueHeading.Degrees, own);
        bool parallel = GateTraffic.IsSamePavement(own, inputs.Runway) || RunwayGeometry.AreParallelRunways(oriented, inputs.Runway);
        return (parallel && !own.IsActiveEnd(oriented.Designator)) ? own : null;
    }

    private static double SeparationFt(RunwayInfo a, RunwayInfo b) => RunwayGeometry.CenterlineSeparationNm(a, b) * GeoMath.FeetPerNm;

    /// <summary>
    /// The interval behind <paramref name="other"/> once it has left <paramref name="own"/> from the other end, from its liftoff, and its
    /// paragraph: a minute more than the same-direction interval (3-9-6.j and .k), and on the same runway 3 minutes for a category I
    /// behind a category F or G (3-9-6.m), or behind a category H when it starts from an intersection (3-9-7.a.1). Null when none is owed.
    /// </summary>
    private static (double Seconds, string Rule)? WakeBehind(
        AircraftState other,
        AircraftState departure,
        RollStart start,
        RunwayInfo own,
        GateInputs inputs
    )
    {
        RunwayInfo runway = inputs.Runway;
        CwtCategory lead = RunwayDepartureSeparation.CwtCategoryOf(other.AircraftType);
        CwtCategory follower = RunwayDepartureSeparation.CwtCategoryOf(departure.AircraftType);
        bool sameRunway = GateTraffic.IsSamePavement(own, runway);

        // Head-on flight paths off a parallel closer than this are taken to cross. Farther out only a category E lead counts, and only
        // when they do (3-9-6.k.2).
        if (!sameRunway && (SeparationFt(runway, own) >= DepartureWake.CloseParallelFt))
        {
            bool smallBehindE = (lead == CwtCategory.E) && (follower == CwtCategory.I);
            return smallBehindE && DepartureTurn.PathsCross(other, own, departure, runway, inputs.Intended)
                ? (DepartureWake.SmallBehindLargeSeconds, "3-9-6.k")
                : null;
        }

        if (RunwayDepartureSeparation.DepartureWakeIntervalFor(lead, follower, sameRunwayOrParallelUnder700Ft: true) is { } interval)
        {
            return (interval.Seconds + DepartureWake.LongIntervalExtraSeconds, (lead == CwtCategory.E) ? "3-9-6.k" : AnyOppositeRule);
        }

        return sameRunway ? HeadOnWakeBehindLight(lead, follower, start.IsFromIntersection(runway)) : null;
    }

    /// <summary>What a category I, and nobody else, waits behind a category F, G or H off the other end of its own runway.</summary>
    private static (double Seconds, string Rule)? HeadOnWakeBehindLight(CwtCategory lead, CwtCategory follower, bool fromIntersection) =>
        lead switch
        {
            _ when follower != CwtCategory.I => null,
            CwtCategory.F or CwtCategory.G => (DepartureWake.SmallBehindLargeSeconds, "3-9-6.m"),
            CwtCategory.H when fromIntersection => (DepartureWake.SmallBehindLargeSeconds, "3-9-7.a.1"),
            _ => null,
        };
}
