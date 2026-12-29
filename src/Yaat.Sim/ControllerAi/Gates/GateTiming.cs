namespace Yaat.Sim.ControllerAi.Gates;

/// <summary>
/// What an aircraft type does on its takeoff roll, in seconds from its start: when it is airborne, and how far down the runway it is.
/// When the roll starts is the controller core's to say (<see cref="Yaat.ControllerAi.Runways.TakeoffTiming"/>).
/// </summary>
internal static class GateTiming
{
    /// <summary>
    /// What the climb-out over the first mile adds to rotation speed. It stands for the acceleration from Vr to the initial climb
    /// speed, which is higher: the times it gives are the later, safer ones.
    /// </summary>
    public const double ClimbOutOverRotationKts = 10;

    /// <summary>kt·s to ft.</summary>
    public const double KtSecondsToFt = GeoMath.FeetPerNm / 3600.0;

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
