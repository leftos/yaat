using Yaat.ControllerAi.Picture;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Tower;
using Yaat.Sim.Simulation;
using Yaat.Sim.Training;

namespace Yaat.Sim.ControllerAi.Gates;

/// <summary>
/// Which aircraft is a departure ahead on the runway in use, and when its projection has the same-runway distance from a departure
/// (7110.65 3-9-6.a) or an arrival (3-10-3.a.2). What a departure then waits for is the controller core's to say
/// (<see cref="Yaat.ControllerAi.Runways.DepartureSpacing"/>), and so is what an arrival does (<see cref="Yaat.ControllerAi.Runways.LandingGate"/>).
/// </summary>
internal static class DepartureSpacing
{
    /// <summary>How far past the time the core needs the distance at it is looked for; for an arrival, how far past now.</summary>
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

    /// <summary>
    /// Seconds from now until <paramref name="leader"/> has 3-10-3.a.2 from an arrival of category <paramref name="arrival"/>, measured from
    /// the landing threshold: the first whole second at which the projection from where it is and how fast it goes now meets it, 0 when it
    /// does already or has turned away. Null past the horizon, and for an option still on the ground, whose roll is not projected.
    /// </summary>
    /// <param name="leader">The departure ahead (<see cref="IsDepartureAhead"/>), in the arrival's direction.</param>
    /// <param name="arrival">The arrival's same-runway separation category.</param>
    /// <param name="inputs">The gate's inputs.</param>
    public static double? SecondsToArrivalSpacing(AircraftState leader, SrsCategory arrival, GateInputs inputs)
    {
        if (IsOptionOnTheGround(leader, inputs))
        {
            return null;
        }

        if (GateTraffic.HasTurnedAway(leader, inputs.Runway))
        {
            return 0;
        }

        double displacementFt = LandingThreshold.DisplacementFt(inputs.Runway, inputs.Layout);
        SrsCategory own = SameRunwaySeparation.ResolveSrsCategory(leader);
        for (int wait = 0; wait <= HorizonSeconds; wait++)
        {
            Projection then = Projected(leader, inputs.Runway, wait);
            if (SameRunwaySeparation.ArrivalBehindDepartureSatisfied(then.CrossedEnd, then.Airborne, then.AlongFt - displacementFt, own, arrival))
            {
                return wait;
            }
        }

        return null;
    }

    private static bool IsSatisfied(AircraftState leader, AircraftState departure, RollStart start, RunwayInfo runway, double aheadSeconds)
    {
        if (GateTraffic.HasTurnedAway(leader, runway))
        {
            return true;
        }

        Projection then = Projected(leader, runway, aheadSeconds);
        return SameRunwaySeparation.DepartureBehindDepartureSatisfied(
            then.CrossedEnd,
            then.Airborne,
            then.AlongFt - start.AlongFt,
            SameRunwaySeparation.ResolveSrsCategory(leader),
            SameRunwaySeparation.ResolveSrsCategory(departure)
        );
    }

    /// <summary>Where the leader will be in <paramref name="aheadSeconds"/>, and whether it flies then.</summary>
    private static Projection Projected(AircraftState leader, RunwayInfo runway, double aheadSeconds)
    {
        double alongFt = GateTraffic.AlongFt(leader.Position, runway) + ProjectedFt(leader, aheadSeconds);
        bool airborne = SameRunwaySeparation.WillBeFlying(leader, Math.Max(0, aheadSeconds));
        return new Projection(alongFt, airborne, CrossedEnd: airborne && (alongFt >= runway.PavementLengthFt));
    }

    /// <summary>
    /// How far the leader moves in <paramref name="seconds"/>, back when negative: at its present ground speed once flying, else on
    /// its takeoff roll up to liftoff speed. Both are slower than the climb-out it will fly.
    /// A flying leader is moved along the runway whatever its track, so for one turned by less than <see cref="GateTraffic.TurnedAwayDeg"/>
    /// the time can be up to 6 s early. The landing gate's spare of 10 s covers that; the takeoff gate's of 5 s does not cover all of it.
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

    /// <summary>A leader at a time to come: feet from the pavement end in use, whether it flies, and whether it has crossed the far end.</summary>
    private readonly record struct Projection(double AlongFt, bool Airborne, bool CrossedEnd);
}
