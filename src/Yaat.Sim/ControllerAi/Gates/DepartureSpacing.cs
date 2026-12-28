using Yaat.ControllerAi.Picture;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Tower;
using Yaat.Sim.Simulation;
using Yaat.Sim.Training;

namespace Yaat.Sim.ControllerAi.Gates;

/// <summary>
/// Which aircraft is a departure ahead on the runway in use, and when its projection has the same-runway distance (7110.65 3-9-6.a). What a
/// departure then waits for is the controller core's to say (<see cref="Yaat.ControllerAi.Runways.DepartureSpacing"/>).
/// </summary>
internal static class DepartureSpacing
{
    /// <summary>How far past the time the core needs the distance at it is looked for.</summary>
    private const int HorizonSeconds = 180;

    /// <summary>
    /// Whether <paramref name="other"/>, using the runway from the same end as <paramref name="kind"/> says, is a departure ahead:
    /// rolling, lifted off and still along the runway, or an option on the ground that counts as a departure (3-8-2).
    /// </summary>
    public static bool IsDepartureAhead(AircraftState other, RunwayUseKind? kind, GateInputs inputs) =>
        (kind == RunwayUseKind.Departing) || GateTraffic.IsDepartingOver(other, inputs.Runway, inputs) || IsOptionOnTheGround(other, inputs);

    /// <summary>
    /// When <paramref name="leader"/> has 3-9-6.a from <paramref name="departure"/>: the first whole second, counted from the time the core
    /// needs it at, at which the projection meets it. Null past the horizon, and for an option still on the ground, whose roll is not
    /// projected.
    /// </summary>
    public static LeaderSpacing SpacingOf(AircraftState leader, AircraftState departure, RollStart start, GateInputs inputs)
    {
        if (IsOptionOnTheGround(leader, inputs))
        {
            return new LeaderSpacing(null);
        }

        double neededAtSeconds = Yaat.ControllerAi.Runways.DepartureSpacing.NeededAtSeconds(start.InPosition);
        for (int wait = 0; wait <= HorizonSeconds; wait++)
        {
            if (IsSatisfied(leader, departure, start, inputs.Runway, neededAtSeconds + wait))
            {
                return new LeaderSpacing(neededAtSeconds + wait);
            }
        }

        return new LeaderSpacing(null);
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
