namespace Yaat.Sim.Phases.Tower;

/// <summary>
/// Whether an aircraft can fly a VCOA's climb over the airport within the distance its published visibility allows: the orbit
/// banks at most 30 degrees (AIM 5-3-8's holding bank), slows to fit within 0.869 x the visibility, never below the type's
/// minimum departure speed (<see cref="AircraftPerformance.MinimumDepartureSpeedKts"/>), and is refused when it still cannot fit.
/// </summary>
internal static class VcoaOrbitFit
{
    internal const double MaxBankDeg = 30.0;

    private const double StandardRateFactor = 1091.0;

    private static readonly double TanMaxBank = Math.Tan(MaxBankDeg * Math.PI / 180.0);

    /// <summary>The distance within the airport a VCOA's visibility allows the orbit, NM: 0.869 x <paramref name="visibilitySm"/>.</summary>
    internal static double RemainWithinNm(double visibilitySm) => VcoaClimbSteering.NmPerSm * visibilitySm;

    /// <summary>
    /// The greatest turn rate, degrees per second, at <paramref name="tasKts"/> with the bank capped at 30 degrees: 1091 x tan(30)
    /// / TAS.
    /// </summary>
    internal static double MaxTurnRate(double tasKts) => (StandardRateFactor * TanMaxBank) / Math.Max(tasKts, 1.0);

    /// <summary>
    /// The true airspeed whose 30-degree turn radius is half <paramref name="remainWithinNm"/>: the speed that solves
    /// <see cref="TurnShape.RadiusNm"/> at <see cref="MaxTurnRate"/> equal to L/2. It uses TurnShape's own radius divisor
    /// (<see cref="TurnShape.RadiusDivisor"/>, 20 pi), so the fit speed and the orbit's steering agree.
    /// </summary>
    internal static double FitTasKts(double remainWithinNm) =>
        Math.Sqrt((remainWithinNm / 2.0) * TurnShape.RadiusDivisor * StandardRateFactor * TanMaxBank);

    /// <summary>
    /// The type's minimum departure speed, V2+10 (<see cref="AircraftPerformance.MinimumDepartureSpeedKts"/>), rounded up to
    /// whole KIAS.
    /// </summary>
    internal static int FloorKias(string type, AircraftCategory cat) => (int)Math.Ceiling(AircraftPerformance.MinimumDepartureSpeedKts(type, cat));

    /// <summary>What the fit is judged for: the type and category, the distance limit L in NM, and the VCOA altitude in feet.</summary>
    internal sealed record VcoaFit(string Type, AircraftCategory Category, double RemainWithinNm, double AltitudeFt);

    /// <summary>
    /// Whether the type's minimum departure speed, as true airspeed at the VCOA altitude, fits within the speed the orbit can fly
    /// at 30 degrees of bank with <paramref name="windKts"/> of wind: TAS_fit - wind &gt;= floor TAS.
    /// </summary>
    internal static bool Fits(VcoaFit fit, double windKts) =>
        (FitTasKts(fit.RemainWithinNm) - windKts) >= WindInterpolator.IasToTas(FloorKias(fit.Type, fit.Category), fit.AltitudeFt);

    /// <summary>
    /// The speed ceiling, whole KIAS, that keeps a climb-over-airport leg's orbit within its distance limit at 30 degrees of bank: the
    /// fit speed less the steady wind at the aircraft's altitude, as indicated airspeed at the leg's altitude, never below the type's
    /// minimum departure speed (<see cref="FloorKias"/>). Null on any other leg, on one without its limit or altitude, once the
    /// aircraft is at or above that altitude (AIM 5-2-9.e.7: the distance binds only until then), and when the ceiling is not below
    /// the type's climb speed at that altitude, which then fits unslowed.
    /// </summary>
    internal static int? CeilingKias(PhaseContext ctx, ProcedureLeg leg)
    {
        if (
            (leg.Type != ProcedureLegType.ClimbOverAirport)
            || (leg.RemainWithinNm is not { } limitNm)
            || (leg.TargetAltitudeFt is not { } altitudeFt)
            || (ctx.Aircraft.Altitude >= altitudeFt)
        )
        {
            return null;
        }

        double tasKts = Math.Max(FitTasKts(limitNm) - WindAtAircraftKts(ctx), 0.0);
        int kias = Math.Max(FloorKias(ctx.AircraftType, ctx.Category), (int)Math.Floor(WindInterpolator.TasToIas(tasKts, altitudeFt)));
        return (kias < AircraftPerformance.ClimbSpeed(ctx.AircraftType, ctx.Category, altitudeFt)) ? kias : null;
    }

    /// <summary>
    /// The steady wind speed at the aircraft's altitude, knots, without gusts or variation: the mean over the aircraft's position
    /// in weather that flies its stations' winds, else (no station usable included) the layers' mean.
    /// </summary>
    private static double WindAtAircraftKts(PhaseContext ctx)
    {
        AircraftState aircraft = ctx.Aircraft;
        WindAtAltitude? overPosition =
            (ctx.Weather is { } weather) && (weather.SurfaceWindAt(aircraft.Position) is not null)
                ? WindInterpolator.GetGriddedMeanWindTrueAt(weather, new WindSamplePoint(aircraft.Position, aircraft.Declination), aircraft.Altitude)
                : null;
        return (overPosition ?? WindInterpolator.GetMeanWindAt(ctx.Weather, aircraft.Altitude)).SpeedKts;
    }
}
