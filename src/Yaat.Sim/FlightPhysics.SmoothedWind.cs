namespace Yaat.Sim;

/// <summary>The wind correction angle for the wind of the last seconds.</summary>
public static partial class FlightPhysics
{
    /// <summary>How many whole seconds before the present one <see cref="SmoothedWindCorrectionAngleDeg"/> samples: a judgement.</summary>
    private const int SmoothedWindLookbackSeconds = 6;

    /// <summary>The largest angle <see cref="SmoothedWindCorrectionAngleDeg"/> gives, either way: a judgement.</summary>
    internal const double MaxSmoothedWindCorrectionDeg = 25.0;

    /// <summary>
    /// <see cref="WindCorrectionAngleDeg"/> for the wind a pilot has felt over the last seconds, which a gust of a second
    /// hardly moves: the wind vectors at the aircraft's present position and altitude, now and at each of the
    /// <see cref="SmoothedWindLookbackSeconds"/> whole seconds before (none before time 0), averaged, then turned into the
    /// angle at the present airspeed, at most <see cref="MaxSmoothedWindCorrectionDeg"/> either way. The window and the clamp
    /// are judgements, taken from no reference. The wind is a function of simulation time, so no state is kept. Zero with no
    /// weather.
    /// </summary>
    internal static double SmoothedWindCorrectionAngleDeg(
        AircraftState aircraft,
        WeatherProfile? weather,
        double courseTrueDeg,
        double simTimeSeconds
    )
    {
        if (weather is null)
        {
            return 0;
        }

        var at = new WindSamplePoint(aircraft.Position, aircraft.Declination);
        SteadyWind steady = WindInterpolator.GetSteadyWindAt(weather, at, aircraft.Altitude);
        double windPhaseSeconds = WindVariation.PhaseSecondsFor(aircraft.Callsign);
        double northKts = 0;
        double eastKts = 0;
        int samples = 0;
        for (int back = 0; (back <= SmoothedWindLookbackSeconds) && ((back == 0) || (simTimeSeconds - back >= 0)); back++)
        {
            (double north, double east) = WindInterpolator.GetWindComponents(steady, simTimeSeconds - back, windPhaseSeconds);
            northKts += north;
            eastKts += east;
            samples++;
        }

        northKts /= samples;
        eastKts /= samples;

        // The components point where the wind blows to; the correction angle takes the direction it blows from.
        double fromDeg = (Math.Atan2(-eastKts, -northKts) * 180.0 / Math.PI + 360.0) % 360.0;
        double speedKts = Math.Sqrt((northKts * northKts) + (eastKts * eastKts));
        double tas = WindInterpolator.IasToTas(aircraft.IndicatedAirspeed, aircraft.Altitude);
        double angleDeg = WindInterpolator.ComputeWindCorrectionAngle(courseTrueDeg, tas, fromDeg, speedKts);
        return Math.Clamp(angleDeg, -MaxSmoothedWindCorrectionDeg, MaxSmoothedWindCorrectionDeg);
    }

    /// <summary>
    /// The heading whose track over the ground is <paramref name="trackTrueDeg"/> in the wind of the last seconds: the track
    /// plus <see cref="SmoothedWindCorrectionAngleDeg"/> for it. The track itself with no weather.
    /// </summary>
    internal static TrueHeading CrabbedHeading(AircraftState aircraft, WeatherProfile? weather, double trackTrueDeg, double simTimeSeconds) =>
        new(trackTrueDeg + SmoothedWindCorrectionAngleDeg(aircraft, weather, trackTrueDeg, simTimeSeconds));
}
