using Yaat.ControllerAi.Runways;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Tower;
using Yaat.Sim.Simulation;
using Yaat.Sim.Training;

namespace Yaat.Sim.ControllerAi.Gates;

/// <summary>
/// Same-runway separation behind a preceding departure (7110.65 3-9-6.a), with the leader projected forward to the moment the
/// follower's roll can start.
/// </summary>
internal static class DepartureSpacing
{
    /// <summary>How far ahead the opening time is looked for.</summary>
    private const int HorizonSeconds = 180;

    /// <summary>
    /// Whether <paramref name="other"/>, using the runway from the same end as <paramref name="kind"/> says, is a departure ahead:
    /// rolling, lifted off and still along the runway, or an option on the ground that counts as a departure (3-8-2).
    /// </summary>
    public static bool IsDepartureAhead(AircraftState other, RunwayUseKind? kind, GateInputs inputs) =>
        (kind == RunwayUseKind.Departing) || GateTraffic.IsDepartingOver(other, inputs.Runway, inputs) || IsOptionOnTheGround(other, inputs);

    /// <summary>
    /// The block <paramref name="leader"/> makes, or null when it meets 3-9-6.a at the earliest roll start with
    /// <see cref="TakeoffTiming.PrecedingTrafficSpareSeconds"/> to spare. The opening time is the first whole second from now at which
    /// the same projection meets it; null past the horizon, and for an option still on the ground, whose roll is not projected.
    /// </summary>
    public static GateBlock? BlockBehind(AircraftState leader, AircraftState departure, RollStart start, GateInputs inputs)
    {
        bool projectable = !IsOptionOnTheGround(leader, inputs);
        double aheadSeconds = start.EarliestSeconds - TakeoffTiming.PrecedingTrafficSpareSeconds;
        double? opensAt = null;
        for (int wait = 0; projectable && (wait <= HorizonSeconds); wait++)
        {
            if (!IsSatisfied(leader, departure, start, inputs.Runway, aheadSeconds + wait))
            {
                continue;
            }

            if (wait == 0)
            {
                return null;
            }

            opensAt = inputs.NowSeconds + wait;
            break;
        }

        return new GateBlock(GateBlockKind.PrecedingDeparture, leader.Callsign, "3-9-6.a", opensAt);
    }

    private static bool IsSatisfied(AircraftState leader, AircraftState departure, RollStart start, RunwayInfo runway, double aheadSeconds)
    {
        if (GateTraffic.HasTurnedAway(leader, runway))
        {
            return true;
        }

        double alongFt = GateTraffic.AlongFt(leader.Position, runway) + ProjectedFt(leader, aheadSeconds);
        bool airborne = SameRunwaySeparation.WillBeFlying(leader, Math.Max(0, aheadSeconds));
        return SameRunwaySeparation.DepartureBehindDepartureSatisfied(
            precedingCrossedRunwayEnd: airborne && (alongFt >= runway.PavementLengthFt),
            precedingAirborne: airborne,
            alongFt - start.AlongFt,
            SameRunwaySeparation.ResolveSrsCategory(leader),
            SameRunwaySeparation.ResolveSrsCategory(departure)
        );
    }

    /// <summary>
    /// How far the leader moves in <paramref name="seconds"/>, back when negative: at its present ground speed once flying, else on
    /// its takeoff roll up to liftoff speed. Both are slower than the climb-out it will fly, so the opening time is not early.
    /// </summary>
    private static double ProjectedFt(AircraftState leader, double seconds)
    {
        if (!leader.IsOnGround)
        {
            return leader.GroundSpeed * seconds * GateTiming.KtSecondsToFt;
        }

        return seconds <= 0 ? 0 : PrecedingDepartureBlock.ProjectedGroundRunFt(leader, seconds);
    }

    private static bool IsOptionOnTheGround(AircraftState other, GateInputs inputs) =>
        SameRunwaySeparation.IsOptionDepartingOnTheGround(other.Phases?.CurrentPhase)
        && (GateTraffic.NamedRunway(other, inputs) is { } own)
        && GateTraffic.IsSamePavement(own, inputs.Runway);
}
