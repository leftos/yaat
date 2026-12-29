using Yaat.ControllerAi.Picture;
using Yaat.Sim.ControllerAi.Gates;
using Yaat.Sim.Phases.Tower;
using Yaat.Sim.Simulation;

namespace Yaat.Sim.ControllerAi.Host;

/// <summary>
/// The wake turbulence an aircraft leaves where the path it took off or flew on over a crossing runway meets the departure's (7110.65 3-9-8.b.4).
/// </summary>
internal static class CrossingWakeRows
{
    /// <summary>The longest interval on crossing runways: a wake older than this holds nobody.</summary>
    private const double LongestIntervalSeconds = 180;

    /// <summary>
    /// The wake of <paramref name="other"/> on the crossing runway, wherever it flies now; null when it has neither begun a takeoff there nor
    /// flown over it, or that was too long ago. One only cleared for takeoff has none: it is ahead, and two departures that have not rolled
    /// would otherwise each wait for the other's wake.
    /// </summary>
    /// <param name="other">The other aircraft.</param>
    /// <param name="runway">The crossing runway.</param>
    public static CrossingWake? Of(AircraftState other, CrossedRunway runway)
    {
        if (
            HasNotFlown(other, runway)
            || (LeadDeparture.MadeBy(other, runway.Inputs) is not { } made)
            || !GateTraffic.IsSameEnd(made.Runway, runway.Runway)
            || BeganPastThePath(other, made, runway)
        )
        {
            return null;
        }

        double? clock = made.RollStartedAtSeconds ?? made.AirborneAtSeconds;
        return runway.Inputs.NowSeconds - clock >= LongestIntervalSeconds
            ? null
            : new CrossingWake(
                CoreCategories.Of(RunwayDepartureSeparation.CwtCategoryOf(other.AircraftType)),
                CoreCategories.Of(RunwayDepartureSeparation.CwtCategoryOf(runway.Departure.Aircraft.AircraftType)),
                clock,
                IsOnGroundAtCrossing(other, made, runway)
            );
    }

    /// <summary>Cleared for takeoff with no roll recorded, or giving its takeoff up.</summary>
    private static bool HasNotFlown(AircraftState other, CrossedRunway runway) =>
        (other.Phases?.CurrentPhase is RejectedTakeoffPhase)
        || ((other.LastRunwayUse is null or { IsBrokenOff: true }) && RunwayClearance.IsClearedForTakeoff(other, runway.Runway));

    /// <summary>One that made no takeoff roll flew in over the path, wherever that lies.</summary>
    private static bool BeganPastThePath(AircraftState other, LeadDeparture made, CrossedRunway runway) =>
        !FlewIn(other) && (made.RollStartedAlongFt > runway.Crossing.AlongOtherFt);

    /// <summary>Whether it came to the runway in the air: by its record, or with none by its phase.</summary>
    private static bool FlewIn(AircraftState other) =>
        other.LastRunwayUse is { IsBrokenOff: false } use
            ? use.RollStartedAtSeconds is null
            : other.Phases?.CurrentPhase is GoAroundPhase or LowApproachPhase or TouchAndGoPhase or StopAndGoPhase;

    /// <summary>
    /// Whether it was or will be on the ground where the paths cross. A touch-and-go or stop-and-go that touched down past the crossing flew
    /// over it, whatever it does now. Otherwise its recorded liftoff decides (<see cref="LiftoffPlaceFt"/>); with none, where it is seen now,
    /// else its type's ground run from where its roll began. False for one with neither a recorded liftoff nor a roll, whose liftoff nothing
    /// places.
    /// </summary>
    private static bool IsOnGroundAtCrossing(AircraftState other, LeadDeparture made, CrossedRunway runway)
    {
        double crossingFt = runway.Crossing.AlongOtherFt;
        if (other.LastRunwayUse?.TouchedDownAlongFt > crossingFt)
        {
            return false;
        }

        if (LiftoffPlaceFt(other) is { } liftoffFt)
        {
            return liftoffFt >= crossingFt;
        }

        bool reachedIt = GateTraffic.AlongFt(other.Position, runway.Runway) >= crossingFt;
        if (other.IsOnGround && reachedIt)
        {
            return true;
        }

        bool airborneShortOfIt = !reachedIt && GateTraffic.IsDepartingOver(other, runway.Runway, runway.Inputs);
        if (airborneShortOfIt || (made.RollStartedAtSeconds is null))
        {
            return false;
        }

        double headwindKts = GateTraffic.HeadwindKts(other, runway.Inputs);
        return made.RollStartedAlongFt + GateTiming.GroundRunFt(other.AircraftType, headwindKts) >= crossingFt;
    }

    /// <summary>
    /// Where its recorded use says it lifted off; null when not recorded, and for a use with neither a takeoff roll nor a touchdown place,
    /// since nothing then says it was on the runway short of there.
    /// </summary>
    private static double? LiftoffPlaceFt(AircraftState other) =>
        other.LastRunwayUse is { } use && ((use.RollStartedAtSeconds is not null) || (use.TouchedDownAlongFt is not null))
            ? use.AirborneAlongFt
            : null;
}
