using Microsoft.Extensions.Logging;
using Yaat.Sim.Data.Airspace;

namespace Yaat.Sim;

/// <summary>
/// How an aircraft enters and leaves a turn, airborne and, under <see cref="Ramp"/>, rolling on the ground at 3 kt or more
/// (a non-helicopter's nose wheel ramps in and out the same way). <see cref="Instant"/> turns at the full rate from the first tick and
/// stops dead on the target heading (the model every session recorded before the ramp flies, and the value wherever none
/// is recorded); <see cref="Ramp"/> rolls in and out, ramping the applied turn rate up to the full rate and easing it out so
/// the wings are level exactly at the target heading. Carried by the scenario (<see cref="Simulation.SimScenarioState.TurnModel"/>).
/// </summary>
public enum TurnModel
{
    Instant = 0,
    Ramp = 1,
}

/// <summary>
/// Per-tick scenario inputs <see cref="FlightPhysics.Update(AircraftState, double, Func{string, AircraftState?}?, WeatherProfile?, double, PhysicsTickOptions)"/>
/// needs beyond the aircraft itself: the pilot-transmission routing flags, the session's magnetic-model day
/// (<see cref="Simulation.SimScenarioState.MagneticModelDateUtc"/>) for the declination refresh, the session's
/// <see cref="Sim.TurnModel"/>, and the 14 CFR 91.117(b) cylinders of the room's Class C and towered airports
/// (<see cref="TerminalSpeedCylinders"/>).
/// </summary>
public readonly record struct PhysicsTickOptions(
    bool SoloTrainingMode,
    bool RpoShowPilotSpeech,
    DateTime MagneticModelDateUtc,
    TurnModel TurnModel,
    TerminalSpeedCylinders SpeedCylinders
)
{
    /// <summary>
    /// Instructor topology, no RPO speech, process-day magnetic model, instant turns, no 91.117(b) cylinders — the
    /// standalone/test default.
    /// </summary>
    public static PhysicsTickOptions Default =>
        new(false, false, MagneticDeclination.EvaluationDateUtc, TurnModel.Instant, TerminalSpeedCylinders.Empty);
}

public static partial class FlightPhysics
{
    private static readonly ILogger Log = SimLog.CreateLogger("FlightPhysics");

    internal const double HeadingSnapDeg = 0.5;

    /// <summary>Altitude capture tolerance in feet — inside this band the aircraft is "at" its goal.</summary>
    internal const double AltitudeSnapFt = 10.0;

    /// <summary>AIM 4-4-10.d level-off band: within this many feet of the assigned altitude the rate tapers.</summary>
    private const double LevelOffBandFt = 1000.0;

    /// <summary>Minimum vertical rate (fpm) inside the level-off band, per the AIM's 500–1,500 fpm guidance.</summary>
    private const double LevelOffMinFpm = 500.0;

    /// <summary>Vertical rate (fpm) entering the level-off band — the top of the AIM's 500–1,500 fpm guidance.</summary>
    private const double LevelOffMaxFpm = 1500.0;

    /// <summary>Within this many feet of its top altitude, a climb via counts as reached and ends.</summary>
    private const double ClimbViaTopReachedToleranceFt = 20.0;

    private const double SpeedSnapKts = 2.0;
    internal const double NavArrivalNm = 0.5;
    private const double FrdArrivalNm = 1.5;
    private const double GroundArrivalNm = 0.05;
    private const double RadialInterceptDeg = 3.0;
    private const double FrdMissThresholdNm = 5.0;
    private const double FrdMissDepartureNm = 0.5;
    private const double DegToRad = Math.PI / 180.0;

    /// <summary>Feet per minute per knot: one NM (<see cref="GeoMath.FeetPerNm"/>) per hour.</summary>
    private const double FpmPerKt = GeoMath.FeetPerNm / 60.0;

    /// <summary>The lowest the normal-angle descent cap goes for a fixed-wing aircraft (AIM 4-4-10.d).</summary>
    private const double NormalDescentCapFloorFpm = 500.0;
    private const double NmPerDegLat = 60.0;

    public static void Update(AircraftState aircraft, double deltaSeconds) =>
        Update(aircraft, deltaSeconds, aircraftLookup: null, weather: null, simTimeSeconds: 0, PhysicsTickOptions.Default);

    public static void Update(AircraftState aircraft, double deltaSeconds, Func<string, AircraftState?>? aircraftLookup) =>
        Update(aircraft, deltaSeconds, aircraftLookup, weather: null, simTimeSeconds: 0, PhysicsTickOptions.Default);

    public static void Update(
        AircraftState aircraft,
        double deltaSeconds,
        Func<string, AircraftState?>? aircraftLookup,
        WeatherProfile? weather,
        double simTimeSeconds
    ) => Update(aircraft, deltaSeconds, aircraftLookup, weather, simTimeSeconds, PhysicsTickOptions.Default);

    public static void Update(
        AircraftState aircraft,
        double deltaSeconds,
        Func<string, AircraftState?>? aircraftLookup,
        WeatherProfile? weather,
        double simTimeSeconds,
        PhysicsTickOptions options
    )
    {
        bool soloTrainingMode = options.SoloTrainingMode;
        bool rpoShowPilotSpeech = options.RpoShowPilotSpeech;
        AircraftCategory cat = AircraftCategorization.Categorize(aircraft.AircraftType);

        RefreshDeclinationCache(aircraft, options.MagneticModelDateUtc);

        // Backward compat: airborne aircraft without IAS initialized derive it from GS.
        if (!aircraft.IsOnGround && aircraft.IndicatedAirspeed <= 0 && aircraft.GroundSpeed > 0)
        {
            aircraft.IndicatedAirspeed = aircraft.GroundSpeed;
        }

        double windPhaseSeconds = WindVariation.PhaseSecondsFor(aircraft.Callsign);
        UpdateNavigation(aircraft, weather, simTimeSeconds, options.TurnModel);
        aircraft.Targets.PlannedVerticalRate = null;
        UpdateDescentPlanning(aircraft, cat);
        UpdateClimbPlanning(aircraft, cat);
        UpdateSpeedPlanning(aircraft, cat);
        UpdateHeading(aircraft, cat, deltaSeconds, options.TurnModel);
        UpdateAltitude(aircraft, cat, deltaSeconds);
        UpdateSpeed(aircraft, cat, deltaSeconds, options.SpeedCylinders);
        AutoCancelSpeedAtFinal(aircraft);
        UpdatePosition(aircraft, deltaSeconds, weather, simTimeSeconds, windPhaseSeconds);
        aircraft.WindComponentsAreTrue = weather?.WindDirectionsAreTrue ?? false;
        UpdateCommandQueue(aircraft, deltaSeconds, aircraftLookup, options.SpeedCylinders);
        UpdateGroundStationaryTimer(aircraft, deltaSeconds);
        UpdateTaxierTowHoldTimer(aircraft, deltaSeconds);
        UpdateGiveWayResume(aircraft, aircraftLookup, deltaSeconds);
        PilotObservationUpdater.Update(aircraft, aircraftLookup, weather, simTimeSeconds, options);
    }

    /// <summary>
    /// Recomputes the cached magnetic declination when the aircraft has moved materially. WMM is a
    /// degree-12 spherical-harmonic evaluation (~0.06 ms/call) — at 4 Hz per aircraft this dominates
    /// per-tick physics. Declination changes ~0.01°/km IRL, so reusing a cached value for sub-nm
    /// motion is invisible for heading/wind use. Shared with the live-traffic kinematics, which
    /// bypass <see cref="Update"/> but still need magnetic readouts.
    /// </summary>
    public static void RefreshDeclinationCache(AircraftState aircraft, DateTime magneticModelDateUtc)
    {
        const double DeclinationCacheThresholdDeg = 0.02;
        if (
            aircraft.DeclinationCachePosition is not { } cached
            || (Math.Abs(aircraft.Position.Lat - cached.Lat) > DeclinationCacheThresholdDeg)
            || (Math.Abs(aircraft.Position.Lon - cached.Lon) > DeclinationCacheThresholdDeg)
        )
        {
            // Skip declination update if position is non-finite or out of range. Geo.Coordinate's
            // ctor would throw, crashing the tick. Logging the bad state lets the upstream cause
            // be investigated without taking down the sim. Keep the previously cached value.
            if (
                !double.IsFinite(aircraft.Position.Lat)
                || !double.IsFinite(aircraft.Position.Lon)
                || Math.Abs(aircraft.Position.Lat) > 90
                || Math.Abs(aircraft.Position.Lon) > 180
            )
            {
                Log.AircraftPositionOutOfRangeSkipping(
                    aircraft.Callsign,
                    aircraft.Position.Lat,
                    aircraft.Position.Lon,
                    aircraft.Phases?.CurrentPhase?.Name ?? "(none)"
                );
            }
            else
            {
                aircraft.Declination = MagneticDeclination.GetDeclination(aircraft.Position, magneticModelDateUtc);
                aircraft.DeclinationCachePosition = aircraft.Position;
            }
        }
    }

    // --- Math helpers ---

    internal static double ResolveDirection(double diff, TurnDirection? preferred)
    {
        if (preferred == TurnDirection.Left)
        {
            return -1.0;
        }

        if (preferred == TurnDirection.Right)
        {
            return 1.0;
        }

        return diff > 0 ? 1.0 : -1.0;
    }

    internal static double NormalizeAngle(double angle)
    {
        angle %= 360.0;
        if (angle > 180.0)
        {
            angle -= 360.0;
        }

        if (angle < -180.0)
        {
            angle += 360.0;
        }

        return angle;
    }

    /// <summary>Normalize a raw angle to [0,360). For headings, prefer constructing TrueHeading/MagneticHeading directly.</summary>
    private static double NormalizeBearing(double bearing)
    {
        bearing = ((bearing % 360.0) + 360.0) % 360.0;
        return bearing;
    }

    /// <summary>Display-format a raw bearing angle as 001..360. For headings, use TrueHeading/MagneticHeading.ToDisplayInt().</summary>
    internal static int BearingToDisplayInt(double bearing)
    {
        double normalized = ((bearing % 360.0) + 360.0) % 360.0;
        return normalized < 0.5 ? 360 : (int)Math.Round(normalized);
    }
}

internal static partial class FlightPhysicsLog
{
    [LoggerMessage(
        Level = LogLevel.Error,
        Message = "Aircraft position out of range, skipping declination update: callsign={CS} pos=({Lat},{Lon}) phase={Phase}"
    )]
    internal static partial void AircraftPositionOutOfRangeSkipping(this ILogger logger, string cS, double lat, double lon, string phase);
}
