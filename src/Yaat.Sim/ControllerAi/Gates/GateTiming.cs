namespace Yaat.Sim.ControllerAi.Gates;

/// <summary>
/// The times the tower gates predict with, in seconds from the moment a clearance is issued (the roll start) or from the start
/// of the takeoff roll (airborne, a distance down the runway).
/// </summary>
internal static class GateTiming
{
    /// <summary>Earliest start of the roll for an aircraft in position on the runway.</summary>
    public const double EarliestRollInPositionSeconds = 0;

    /// <summary>Earliest start of the roll for an aircraft at the hold short.</summary>
    public const double EarliestRollFromHoldShortSeconds = 10;

    /// <summary>What taxiing into position adds, at the latest, to the roll start of an aircraft at the hold short.</summary>
    public const double LatestLineUpSeconds = 26;

    /// <summary>How long before the follower's earliest roll start the preceding traffic must already meet its separation.</summary>
    public const double PrecedingTrafficSpareSeconds = 5;

    /// <summary>How long before the next arrival reaches the landing threshold the departure must already have its separation from it.</summary>
    public const double NextArrivalSpareSeconds = 10;

    /// <summary>
    /// What the climb-out over the first mile adds to rotation speed. It stands for the acceleration from Vr to the initial climb
    /// speed, which is higher: the times it gives are the later, safer ones.
    /// </summary>
    public const double ClimbOutOverRotationKts = 10;

    /// <summary>kt·s to ft.</summary>
    public const double KtSecondsToFt = GeoMath.FeetPerNm / 3600.0;

    /// <summary>The earliest the takeoff roll starts: what must be gone when it does is judged at this time.</summary>
    /// <param name="inPosition">Whether the aircraft is on the runway already, not at the hold short.</param>
    public static double EarliestRollStartSeconds(bool inPosition) => inPosition ? EarliestRollInPositionSeconds : EarliestRollFromHoldShortSeconds;

    /// <summary>The latest the takeoff roll starts: what arrives behind the departure is judged from this time.</summary>
    /// <param name="inPosition">Whether the aircraft is on the runway already, not at the hold short.</param>
    /// <param name="lagSeconds">The readback and reaction lag (<see cref="GateInputs.LagSeconds"/>).</param>
    public static double LatestRollStartSeconds(bool inPosition, double lagSeconds) => inPosition ? lagSeconds : lagSeconds + LatestLineUpSeconds;

    /// <summary>Seconds from the start of the roll until <paramref name="aircraftType"/> is airborne, from a standing start.</summary>
    /// <param name="aircraftType">The type designator.</param>
    /// <param name="headwindKts">The headwind along the runway; negative for a tailwind.</param>
    public static double SecondsToAirborne(string aircraftType, double headwindKts)
    {
        AircraftCategory category = AircraftCategorization.Categorize(aircraftType);
        double liftoffGroundSpeedKts = AircraftPerformance.RotationSpeed(aircraftType, category) - headwindKts;
        return GroundRollProfile.For(aircraftType, category).TimeAtSpeed(liftoffGroundSpeedKts);
    }

    /// <summary>Feet of runway <paramref name="aircraftType"/> uses until it is airborne, from a standing start.</summary>
    /// <param name="aircraftType">The type designator.</param>
    /// <param name="headwindKts">The headwind along the runway; negative for a tailwind.</param>
    public static double GroundRunFt(string aircraftType, double headwindKts)
    {
        AircraftCategory category = AircraftCategorization.Categorize(aircraftType);
        double airborneSeconds = SecondsToAirborne(aircraftType, headwindKts);
        return GroundRollProfile.For(aircraftType, category).DistanceKtSecondsAt(airborneSeconds) * KtSecondsToFt;
    }

    /// <summary>
    /// Seconds from the start of the roll until <paramref name="aircraftType"/> is <paramref name="distanceFt"/> down the runway:
    /// on the ground run up to its liftoff, and beyond it at rotation speed plus <see cref="ClimbOutOverRotationKts"/> less the
    /// headwind. Positive infinity when the headwind leaves it no ground speed.
    /// </summary>
    /// <param name="aircraftType">The type designator.</param>
    /// <param name="distanceFt">Feet from where the roll starts, within about the first mile.</param>
    /// <param name="headwindKts">The headwind along the runway; negative for a tailwind.</param>
    public static double SecondsToDistance(string aircraftType, double distanceFt, double headwindKts)
    {
        AircraftCategory category = AircraftCategorization.Categorize(aircraftType);
        double groundRunFt = GroundRunFt(aircraftType, headwindKts);
        if (distanceFt <= groundRunFt)
        {
            return GroundRollProfile.For(aircraftType, category).TimeToCoverKtSeconds(0, distanceFt / KtSecondsToFt);
        }

        double climbOutKts = AircraftPerformance.RotationSpeed(aircraftType, category) + ClimbOutOverRotationKts - headwindKts;
        return climbOutKts <= 0
            ? double.PositiveInfinity
            : SecondsToAirborne(aircraftType, headwindKts) + ((distanceFt - groundRunFt) / (climbOutKts * KtSecondsToFt));
    }

    /// <summary>
    /// Feet <paramref name="aircraftType"/> is down the runway <paramref name="seconds"/> after the start of its roll: the inverse of
    /// <see cref="SecondsToDistance"/>. It gains nothing past its liftoff when the headwind leaves it no ground speed.
    /// </summary>
    /// <param name="aircraftType">The type designator.</param>
    /// <param name="seconds">Seconds from the start of the roll.</param>
    /// <param name="headwindKts">The headwind along the runway; negative for a tailwind.</param>
    public static double DistanceFtAfter(string aircraftType, double seconds, double headwindKts)
    {
        AircraftCategory category = AircraftCategorization.Categorize(aircraftType);
        double airborneSeconds = SecondsToAirborne(aircraftType, headwindKts);
        if (seconds <= airborneSeconds)
        {
            return GroundRollProfile.For(aircraftType, category).DistanceKtSecondsAt(seconds) * KtSecondsToFt;
        }

        double climbOutKts = AircraftPerformance.RotationSpeed(aircraftType, category) + ClimbOutOverRotationKts - headwindKts;
        return GroundRunFt(aircraftType, headwindKts) + (Math.Max(0, climbOutKts) * (seconds - airborneSeconds) * KtSecondsToFt);
    }
}
